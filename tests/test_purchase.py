"""Verify order-linked receipts and purchase settings on the integration database."""
from functools import partial
import sys
import uuid
from test_marking import api_request


def verify(base):
    call = partial(api_request, base)
    def body(**fields):
        return dict(requestId=str(uuid.uuid4()), **fields)

    supplier = call("POST", "/api/purchase/suppliers", body(name=uuid.uuid4().hex), (201,))
    product = call("POST", "/api/products", body(sku=uuid.uuid4().hex, name="Purchase test", unitPriceAmd=900), (201,))
    order = body(supplierId=supplier["id"], lines=[dict(productId=product["id"], quantity=4, unitPriceAmd=500, discountPercent=10)])
    call("POST", "/api/purchase/orders", order, (403,), "Cashier")
    created = call("POST", "/api/purchase/orders", order, (201,))
    assert created == call("POST", "/api/purchase/orders", order, (201,))
    def line():
        return next(l for l in call("GET", "/api/purchase/orders") if l["number"] == created["number"])
    assert line()["discountPercent"] == 10 and line()["unitPriceAmd"] == 500
    def current_cost():
        return next(p for p in call("GET", "/api/products") if p["id"] == product["id"])["costPriceAmd"]
    assert current_cost() is None
    path = "/api/purchase/lines/" + line()["lineId"] + "/receive"
    settings = "/api/purchase/settings"
    original = call("GET", settings)
    receipt = body(productId=product["id"], quantity=2)
    try:
        call("PUT", settings, {"allowPartialReceipts": False}, (403,), "Manager")
        call("PUT", settings, {"allowPartialReceipts": False}, (204,), "Admin")
        call("POST", path, receipt, (409,))
        assert current_cost() is None
        assert line()["received"] == 0
        assert call("GET", "/api/products/" + product["id"] + "/stock")["quantity"] == 0
        call("PUT", settings, {"allowPartialReceipts": True}, (204,), "Admin")
        recorded = call("POST", path, receipt, (201,))
        assert call("POST", path, receipt, (201,)) == recorded
        assert line()["received"] == 2
        call("POST", path, body(productId=product["id"], quantity=3), (409,))
        call("POST", path, body(productId=product["id"], quantity=2), (201,))
        assert line()["received"] == 4 and current_cost() == 450
        next_order = body(supplierId=supplier["id"], lines=[dict(productId=product["id"], quantity=4, unitPriceAmd=600)])
        second = call("POST", "/api/purchase/orders", next_order, (201,))
        assert current_cost() == 450
        next_line = next(l for l in call("GET", "/api/purchase/orders") if l["number"] == second["number"])
        next_path = "/api/purchase/lines/" + next_line["lineId"] + "/receive"
        partial_receipt = body(productId=product["id"], quantity=3)
        for _ in range(2):
            call("POST", next_path, partial_receipt, (201,))
            assert current_cost() == 514.285714
        call("POST", next_path, body(productId=product["id"], quantity=2), (409,))
        assert current_cost() == 514.285714
        old = call("POST", "/api/products", body(sku=uuid.uuid4().hex, name="Opening stock", unitPriceAmd=1200), (201,))
        call("POST", "/api/receipts", body(productId=old["id"], quantity=10), (201,))
        po = call("POST", "/api/purchase/orders", body(supplierId=supplier["id"], lines=[
            dict(productId=old["id"], quantity=5, unitPriceAmd=1000, discountPercent=10)]), (201,))
        opening_path = "/api/purchase/lines/" + next(l["lineId"] for l in call("GET", "/api/purchase/orders")
                                                     if l["number"] == po["number"]) + "/receive"
        opening = body(productId=old["id"], quantity=5)
        call("POST", opening_path, opening, (409,))
        opening["openingUnitCostAmd"] = 800
        saved = call("POST", opening_path, opening, (201,))
        assert call("POST", opening_path, opening, (201,)) == saved
        stored = next(p for p in call("GET", "/api/products") if p["id"] == old["id"])
        assert stored["stock"] == 15 and stored["costPriceAmd"] == 833.333333
    finally:
        call("PUT", settings, original, (204,), "Admin")


if __name__ == "__main__":
    verify(sys.argv[1])
