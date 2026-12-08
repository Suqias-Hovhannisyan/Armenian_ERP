"""Integration test for a mixed POS sale against an isolated API and SQL Server."""
from concurrent.futures import ThreadPoolExecutor
from functools import partial
from datetime import datetime, timedelta, timezone
import os
import sys
import uuid

from test_marking import api_request, gtin


def request_body(**values):
    return {"requestId": str(uuid.uuid4()), **values}


def verify(base):
    call = partial(api_request, base)

    def product(name, price):
        body = request_body(sku="POS-" + uuid.uuid4().hex, name=name,
                             unitPriceAmd=price, costPriceAmd=80)
        return call("POST", "/api/products", body, (201,))["id"]

    def sell(body, status=201, role="Manager"):
        return call("POST", "/api/sales/cart", body, (status,), role=role)

    inventory_path = "/api/reports/inventory-valuation"
    today = datetime.now(timezone(timedelta(hours=4))).date().isoformat()
    sales_path = f"/api/reports/employee-sales?from={today}&to={today}"
    call("GET", inventory_path, expected=(403,), role="Cashier")
    call("GET", sales_path, expected=(403,), role="Cashier")
    call("GET", "/api/reports/employee-sales?from=2026-02-02&to=2026-02-01", expected=(400,), role="Manager")
    call("GET", "/api/model-editor/built-in-models", expected=(403,), role="Manager")
    system_models = call("GET", "/api/model-editor/built-in-models", role="Admin")
    assert {"products", "discounts", "sales", "suppliers"} <= {item["key"] for item in system_models}
    product_schema = call("GET", "/api/model-editor/built-in-models/products", role="Admin")
    assert {"Sku", "Stock", "CostPriceAmd"} <= {field["key"] for field in product_schema["fields"]}
    account_schema = call("GET", "/api/model-editor/built-in-models/accounts", role="Admin")
    assert "PasswordHash" not in {field["key"] for field in account_schema["fields"]}
    initial_stock = call("GET", inventory_path, role="Manager")

    def sales_totals():
        rows = call("GET", sales_path, role="Manager")
        return tuple(sum(row[key] for row in rows) for key in ("receiptCount", "salesAmd", "returnsAmd", "netAmd"))

    initial_sales = sales_totals()
    plain = product("Weighted ordinary item", 151)
    marked = product("Marked item", 450)
    manager_products = call("GET", "/api/products", role="Manager")
    cashier_products = call("GET", "/api/products", role="Cashier")
    manager_plain = next(item for item in manager_products if item["id"] == plain)
    cashier_plain = next(item for item in cashier_products if item["id"] == plain)
    assert manager_plain["costPriceAmd"] == 80
    assert "costPriceAmd" not in cashier_plain
    assert cashier_plain["unitPriceAmd"] == 151
    marked_gtin = gtin()
    marked_barcode = "POS" + uuid.uuid4().hex
    call("PUT", f"/api/products/{marked}/identifiers", {
        "barcode": marked_barcode, "gtin": marked_gtin,
        "atgCode": "2201100000", "requiresMarking": True,
    }, (200, 204), "Admin")
    cashier_lookup = call("GET", f"/api/products/by-barcode/{marked_barcode}", role="Cashier")
    assert "costPriceAmd" not in cashier_lookup
    assert cashier_lookup["unitPriceAmd"] == 450

    def unit(serial):
        return f"01{marked_gtin}21{serial}\x1d91ABCD"

    first, second, third = (unit(serial) for serial in ("A", "B", "C"))
    call("POST", "/api/receipts", request_body(productId=plain, quantity=5), (201,))
    call("POST", "/api/receipts", request_body(productId=marked, quantity=3,
                                              markingCodes=[first, second, third]), (201,))

    stocked = call("GET", inventory_path, role="Manager")
    assert stocked["stockedProducts"] - initial_stock["stockedProducts"] == 2
    assert round(stocked["knownCostAmd"] - initial_stock["knownCostAmd"], 6) == 640, (initial_stock, stocked)
    assert round(stocked["saleValueAmd"] - initial_stock["saleValueAmd"], 6) == 2105, (initial_stock, stocked)
    assert round(stocked["estimatedGrossProfitAmd"] - initial_stock["estimatedGrossProfitAmd"], 6) == 1465, (initial_stock, stocked)

    def stocks():
        return tuple(call("GET", f"/api/products/{p}/stock")["quantity"] for p in (plain, marked))

    plain_line = {"productId": plain, "quantity": 1.5}
    marked_line = {"productId": marked, "quantity": 2, "markingCodes": [first, second]}
    for bad_line, status in (
        (dict(marked_line, markingCodes=[first, unit("UNKNOWN")]), 409),
        (dict(marked_line, markingCodes=[first, first]), 400),
        (dict(marked_line, markingCodes=[first]), 400),
    ):
        sell(request_body(lines=[plain_line, bad_line]), status)
        assert stocks() == (5, 3), "A rejected basket changed stock"

    register = "CI-" + uuid.uuid4().hex[:16]
    cash_path = f"/api/reports/business-assistant/cash/{today}?startHour=0&endHour=24&registerCode={register}"
    basket = request_body(lines=[plain_line, marked_line], paymentMethod="cash", registerCode=register)
    with ThreadPoolExecutor(max_workers=2) as pool:
        receipt, replay = pool.map(sell, (basket, basket))
    assert replay == receipt and sell(basket) == receipt
    assert receipt["totalAmd"] == 1127  # 1.5 x 151 rounds to 227, plus 2 x 450.
    ordinary_sale, marked_sale = receipt["lines"]
    assert len({receipt["id"], ordinary_sale["id"], marked_sale["id"]}) == 3
    for line, expected in (
        (ordinary_sale, (plain, 1.5, 3.5, 151, 227)),
        (marked_sale, (marked, 2, 1, 450, 900)),
    ):
        assert tuple(line[k] for k in ("productId", "quantity", "stock", "unitPriceAmd", "totalAmd")) == expected
    assert stocks() == (3.5, 1)
    sell(dict(basket, lines=[marked_line]), 409)
    sell(request_body(lines=[plain_line, dict(marked_line, quantity=1, markingCodes=[first])]), 409)
    assert stocks() == (3.5, 1)

    def order_status():
        page = call("GET", "/api/sales?page=1")
        order, = [item for item in page["orders"] if item["id"] == receipt["id"]]
        assert order["cashierEmail"] is None  # Shared role key has no employee identity.
        assert order["totalAmd"] == 1127
        assert [line["saleId"] for line in order["lines"]] == [ordinary_sale["id"], marked_sale["id"]]
        return order["status"]

    assert order_status() == "Completed"

    def refund(line, body, status, role="Manager"):
        return call("POST", f"/api/sales/{line['id']}/returns", body, (status,), role=role)

    refund(marked_sale, request_body(quantity=1, markingCodes=[third]), 409)
    refund(marked_sale, request_body(quantity=1, markingCodes=[first], refundPaymentMethod="card"), 201)
    refund(ordinary_sale, request_body(quantity=0.25), 403, role="Cashier")
    assert stocks() == (3.5, 2)
    assert order_status() == "PartiallyReturned"
    refund_body = request_body(quantity=1, refundPaymentMethod="cash")
    returned = refund(ordinary_sale, refund_body, 201)
    assert refund(ordinary_sale, refund_body, 201) == returned
    original_reference = receipt.get("testFiscalReference")
    if os.getenv("RETAIL_EXPECT_TEST_FISCAL") == "1":
        assert original_reference, "The test server did not enable fiscal simulation"
    if original_reference:
        assert original_reference == f"TEST-{uuid.UUID(receipt['id']).hex}"
        assert returned["testFiscalReference"] == f"TEST-R-{uuid.UUID(returned['id']).hex}"
        assert returned["originalTestFiscalReference"] == original_reference
        history = call("GET", "/api/returns?page=1")["items"]
        entry, = [item for item in history if item["id"] == returned["id"]]
        assert entry["testFiscalReference"] == returned["testFiscalReference"]
        assert entry["originalTestFiscalReference"] == original_reference
    assert stocks() == (4.5, 2)
    refund(ordinary_sale, request_body(quantity=0.5), 201)
    refund(marked_sale, request_body(quantity=1, markingCodes=[second]), 201)
    assert order_status() == "Returned"
    shift = call("GET", cash_path, role="Manager")
    assert shift["cashSalesAmd"] == 1127
    assert shift["returnsAmd"] == 1127
    assert shift["cashReturnsAmd"] == 151  # Card and unclassified refunds stay outside cash.
    counted = shift["cashSalesAmd"] - shift["cashReturnsAmd"]
    call("POST", cash_path, {"openingAmd": 0, "cashAdjustmentAmd": 0, "countedCashAmd": counted}, (200,), role="Manager")
    closed = call("GET", cash_path, role="Manager")
    assert closed["cashReturnsAmd"] == 151
    assert closed["closure"]["countedCashAmd"] == 976

    minute_path = f"/api/reports/business-assistant/cash/{today}?registerCode={register}"
    assert call("GET", minute_path + "&startMinute=0&endMinute=1440", role="Manager") == closed
    call("GET", minute_path + "&startMinute=570&endMinute=570", expected=(400,), role="Manager")
    call("GET", minute_path + "&startMinute=570&endMinute=1441", expected=(400,), role="Manager")

    return_history = call("GET", "/api/returns?page=1")["items"]
    cash_return, = [item for item in return_history if item["id"] == returned["id"]]
    recorded_at = datetime.fromisoformat(cash_return["createdAtUtc"]).astimezone(timezone(timedelta(hours=4)))
    refund_minute = recorded_at.hour * 60 + recorded_at.minute
    exact_path = f"/api/reports/business-assistant/cash/{recorded_at.date()}?registerCode={register}"
    exact_window = call("GET", exact_path + f"&startMinute={refund_minute}&endMinute={refund_minute + 1}", role="Manager")
    assert exact_window["cashReturnsAmd"] == 151
    if refund_minute > 0:
        prior_minute = call("GET", exact_path + f"&startMinute={refund_minute - 1}&endMinute={refund_minute}", role="Manager")
        assert prior_minute["cashReturnsAmd"] == 0
    assert tuple(current - prior for current, prior in zip(sales_totals(), initial_sales)) == (1, 1127, 1127, 0)
    manual_discount_line = dict(plain_line, discountPercent=12.5)
    sell(request_body(lines=[dict(plain_line, discountPercent=12.5)]), 400)
    sell(request_body(lines=[manual_discount_line], manualDiscountReason="Manager approval"), 403, role="Cashier")
    discounted = request_body(
        lines=[manual_discount_line], manualDiscountReason="Manager approved seasonal discount")
    net = sell(discounted)
    assert net["totalAmd"] == 198 and sell(discounted) == net
    pricing = net["lines"][0]["pricing"]
    assert (pricing["grossAmd"], pricing["discountPercent"], pricing["discountAmd"]) == (227, 12.5, 29)
    assert pricing["unitCode"] and pricing["unitName"]
    assert ordinary_sale["pricing"]["discountAmd"] == 0
    sell(dict(discounted, lines=[dict(plain_line, discountPercent=10)]), 409)
    first_part = refund(net["lines"][0], request_body(quantity=1), 201)
    last_part = refund(net["lines"][0], request_body(quantity=0.5), 201)
    assert first_part["totalAmd"] + last_part["totalAmd"] == 198

    promoted = product("Configured discount item", 100)
    active_discount = call("POST", "/api/catalog/discounts", {"name": "Promo " + uuid.uuid4().hex, "percent": 10}, (201,))
    call("PUT", f"/api/products/{promoted}/discount", {"id": active_discount["id"]}, (204,))
    call("POST", "/api/receipts", request_body(productId=promoted, quantity=1), (201,))
    automatic_sale = call("POST", "/api/sales", request_body(productId=promoted, quantity=1), (201,))
    assert automatic_sale["totalAmd"] == 90
    assert automatic_sale["pricing"]["discountPercent"] == 10

    reason_sale = sell(request_body(lines=[{"productId": plain, "quantity": 0.5}]))
    reason_return = request_body(quantity=0.5, reason="Customer returned unopened item")
    result = call("POST", f"/api/sales/{reason_sale['lines'][0]['id']}/returns",
                  reason_return, (201,), role="Cashier")
    assert result["quantity"] == 0.5
    if call("GET", "/api/pos/test-terminal")["enabled"]:
        test_product = product("Terminal simulation", 150)
        call("POST", "/api/receipts", request_body(productId=test_product, quantity=2), (201,))
        test_line = {"productId": test_product, "quantity": 1}
        sell(request_body(lines=[test_line], testCardOutcome="declined"), 409)
        assert call("GET", f"/api/products/{test_product}/stock")["quantity"] == 2
        interrupted = request_body(lines=[test_line], testCardOutcome="timeout")
        sell(interrupted, 503)
        recovered = sell(interrupted)
        assert recovered["paymentMethod"] == "test_card" and recovered["totalAmd"] == 150
        assert sell(interrupted) == recovered
        assert call("GET", f"/api/products/{test_product}/stock")["quantity"] == 1
        assert sell(request_body(lines=[test_line], testCardOutcome="approved"))["paymentMethod"] == "test_card"

    competing = product("Competing stock item", 100)
    call("POST", "/api/receipts", request_body(productId=competing, quantity=1), (201,))
    competing_sales = [
        request_body(productId=competing, quantity=1),
        request_body(productId=competing, quantity=1),
    ]
    with ThreadPoolExecutor(max_workers=2) as pool:
        competing_results = list(pool.map(
            lambda body: call("POST", "/api/sales", body, (201, 409)), competing_sales))
    assert sum("id" in result for result in competing_results) == 1
    assert call("GET", f"/api/products/{competing}/stock")["quantity"] == 0

    tracked = product("Lot-tracked food", 300)
    tomorrow = (datetime.now(timezone(timedelta(hours=4))).date() + timedelta(days=1)).isoformat()
    later = (datetime.now(timezone(timedelta(hours=4))).date() + timedelta(days=5)).isoformat()
    call("POST", "/api/receipts", request_body(productId=tracked, quantity=2, lotCode="LATER", expiryDate=later), (201,))
    call("POST", "/api/receipts", request_body(productId=tracked, quantity=1, lotCode="SOON", expiryDate=tomorrow), (201,))
    call("POST", "/api/receipts", request_body(productId=tracked, quantity=1), (400,))

    tracked_sku = next(item["sku"] for item in call("GET", "/api/products", role="Manager") if item["id"] == tracked)

    def lot_stock():
        return {row["lotCode"]: row["remainingQuantity"] for row in call("GET", "/api/inventory/lots", role="Manager")
                if row["sku"] == tracked_sku}

    lot_sale = sell(request_body(lines=[{"productId": tracked, "quantity": 1.5}]))
    assert lot_stock() == {"SOON": 0, "LATER": 1.5}
    lot_return = request_body(quantity=0.5)
    refund(lot_sale["lines"][0], lot_return, 201)
    refund(lot_sale["lines"][0], lot_return, 201)
    assert lot_stock() == {"SOON": 0.5, "LATER": 1.5}

    soon_lot, = [row for row in call("GET", "/api/inventory/lots", role="Manager")
                 if row["sku"] == tracked_sku and row["lotCode"] == "SOON"]
    lot_sales_path = f"/api/inventory/lots/{soon_lot['id']}/sales"
    call("GET", lot_sales_path, expected=(403,), role="Cashier")
    allocation, = call("GET", lot_sales_path, role="Manager")
    assert allocation["saleId"] == lot_sale["lines"][0]["id"]
    assert allocation["orderId"] == lot_sale["id"]
    assert (allocation["quantity"], allocation["returnedQuantity"], allocation["netQuantity"]) == (1, 0.5, 0.5)

    later_lot, = [row for row in call("GET", "/api/inventory/lots", role="Manager")
                  if row["sku"] == tracked_sku and row["lotCode"] == "LATER"]
    writeoff_path = f"/api/inventory/lots/{later_lot['id']}/write-offs"
    call("POST", writeoff_path, request_body(quantity=0.5, expectedRemaining=1.5, reason="Fractional unit"), (400,), role="Manager")
    writeoff_body = request_body(quantity=1, expectedRemaining=1.5, reason="Damaged lot")
    call("POST", writeoff_path, writeoff_body, (403,), role="Cashier")
    saved = call("POST", writeoff_path, writeoff_body, (201,), role="Manager")
    assert call("POST", writeoff_path, writeoff_body, (201,), role="Manager") == saved
    call("POST", writeoff_path, request_body(quantity=1, expectedRemaining=1.5, reason="Stale count"), (409,), role="Manager")
    assert lot_stock() == {"SOON": 0.5, "LATER": 0.5}
    later_balance = call("GET", f"/api/inventory/lots/{later_lot['id']}/balance", role="Manager")
    assert (later_balance["receivedQuantity"], later_balance["soldQuantity"], later_balance["returnedQuantity"],
            later_balance["writtenOffQuantity"], later_balance["remainingQuantity"], later_balance["balanceDifference"]) == (2, 0.5, 0, 1, 0.5, 0)
    assert later_balance["purchaseOrderNumber"] is None
    assert call("GET", f"/api/products/{tracked}/stock")["quantity"] == 1

    packaged = product("Packaged product", 100)
    other = product("Product with a primary barcode", 100)
    primary_barcode = "ITEM-" + uuid.uuid4().hex
    package_barcode = "PACK-" + uuid.uuid4().hex
    call("PUT", f"/api/products/{other}/identifiers", {"barcode": primary_barcode, "requiresMarking": False}, (204,), role="Admin")
    package_path = "/api/products/packages"
    package_body = request_body(productId=packaged, name="Box of 12", barcode=package_barcode, unitsPerPackage=12)
    call("POST", package_path, package_body, (403,), role="Cashier")
    package = call("POST", package_path, package_body, (201,), role="Admin")
    assert call("POST", package_path, package_body, (201,), role="Admin") == package
    call("POST", package_path, dict(package_body, requestId=str(uuid.uuid4())), (409,), role="Admin")
    call("POST", package_path, dict(package_body, requestId=str(uuid.uuid4()), barcode=primary_barcode), (409,), role="Admin")
    call("PUT", f"/api/products/{other}/identifiers", {"barcode": package_barcode, "requiresMarking": False}, (409,), role="Admin")
    lookup = call("GET", f"/api/products/by-barcode/{primary_barcode}", role="Cashier")
    assert lookup["id"] == other
    cashier_packages = call("GET", package_path, role="Cashier")
    record, = [item for item in cashier_packages if item["barcode"] == package_barcode]
    assert record["productId"] == packaged and record["unitsPerPackage"] == 12
    assert "costPriceAmd" not in record

    purchase = "/api/purchase"
    supplier = call("POST", purchase + "/suppliers", request_body(name="Return " + uuid.uuid4().hex), (201,), role="Manager")
    purchase_item = product("Supplier return lot", 150)
    order = call("POST", purchase + "/orders", request_body(supplierId=supplier["id"], lines=[
        {"productId": purchase_item, "quantity": 4, "unitPriceAmd": 100, "discountPercent": 10}
    ]), (201,), role="Manager")
    line = next(row for row in call("GET", purchase + "/orders", role="Manager") if row["number"] == order["number"])
    call("POST", purchase + f"/lines/{line['lineId']}/receive", request_body(productId=purchase_item,
         quantity=4, lotCode="RETURN", expiryDate="2099-01-01"), (201,), role="Manager")
    payables = purchase + "/payables"
    receipt = next(row for row in call("GET", payables + "/", role="Manager")["receipts"] if row["supplierId"] == supplier["id"])
    assert receipt["receiptValueAmd"] == 360
    invoice = call("POST", payables + "/invoices", request_body(supplierId=supplier["id"], invoiceNumber="INV-1",
                   invoiceDate=today, totalAmd=370, receiptIds=[receipt["id"]]), (201,), role="Manager")
    invoice_path = payables + f"/invoices/{invoice['id']}"
    call("POST", invoice_path + "/payments", request_body(paymentDate=today, amountAmd=370, reference="paid"), (201,), role="Manager")
    return_path = invoice_path + f"/receipts/{receipt['id']}/returns"
    body = request_body(quantity=2, reason="Damaged delivery")
    call("POST", return_path, body, (403,), role="Cashier")
    posted = call("POST", return_path, body, (201,), role="Manager")
    assert posted["creditAmd"] == 180
    assert call("POST", return_path, body, (201,), role="Manager") == posted
    call("POST", return_path, request_body(quantity=3, reason="Too many"), (409,), role="Manager")
    detail = call("GET", invoice_path, role="Manager")
    assert detail["receipts"][0]["receiptValueAmd"] == 360
    assert detail["invoice"]["balanceAmd"] == -180 and detail["invoice"]["paidAmd"] == 370
    summary = next(row for row in call("GET", payables + "/", role="Manager")["invoices"] if row["id"] == invoice["id"])
    assert summary["varianceAmd"] == detail["invoice"]["varianceAmd"] == 10
    assert detail["receipts"][0]["lotRemainingQuantity"] == 2
    assert call("GET", f"/api/products/{purchase_item}/stock")["quantity"] == 2

    print("PASS: mixed receipt, returns, atomic rejection, idempotent retry, competing stock sales, and product packaging.")


if __name__ == "__main__":
    verify(sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5080")
