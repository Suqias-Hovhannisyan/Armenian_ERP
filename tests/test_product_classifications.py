"""Exercise product classification, role boundaries, and movement quantities on SQL Server."""
from functools import partial
import sys
import uuid

from test_marking import api_request


def verify(base):
    call = partial(api_request, base)
    suffix = uuid.uuid4().hex[:12]
    catalog = "/api/catalog"
    refs = call("GET", catalog + "/classifications", role="Cashier")
    assert {"UNIT", "KG", "L"} <= {unit["code"] for unit in refs["units"]}
    call("GET", catalog + "/classifications", expected=(401,), role=None)

    fields_path = "/api/catalog/view-fields"
    fields = call("GET", fields_path, role="Cashier")
    original = next(field for field in fields if field["key"] == "stock")
    changed = dict(original, canGroup=not original["canGroup"])
    call("PUT", fields_path, [changed], (403,), "Manager")
    try:
        call("PUT", fields_path, [changed], (204,), "Admin")
        assert changed in call("GET", fields_path, role="Cashier")
    finally:
        call("PUT", fields_path, [original], (204,), "Admin")

    views = "/api/list-views/"
    categories_view = call("GET", views + "categories", role="Cashier")
    units_view = call("GET", views + "units", role="Cashier")
    modified = [dict(field, canGroup=not field["canGroup"], canSort=True) for field in categories_view]
    call("GET", views + "categories", expected=(401,), role=None)
    call("GET", views + "unspecified", expected=(404,), role="Admin")
    call("PUT", views + "categories", modified, (403,), "Manager")
    call("PUT", views + "categories", [dict(modified[0], key="Unknown")], (400,), "Admin")
    try:
        call("PUT", views + "categories", modified, (204,), "Admin")
        assert call("GET", views + "categories", role="Cashier") == modified
        assert call("GET", views + "units", role="Cashier") == units_view
    finally:
        call("PUT", views + "categories", categories_view, (204,), "Admin")

    print_path = "/api/print-settings/"
    models = {item["key"]: item for item in call("GET", print_path + "models", role="Admin")}
    assert {"Name", "CostPriceAmd"} <= {field["key"] for field in models["products"]["fields"]}
    assert "PasswordHash" not in {field["key"] for field in models["accounts"]["fields"]}
    call("GET", print_path + "models", expected=(403,), role="Manager")
    call("PUT", print_path + "products/hidden", ["CostPriceAmd"], (403,), "Manager")
    call("PUT", print_path + "products/hidden", ["invalid"], (400,), "Admin")
    original_print = call("GET", print_path + "products/hidden", role="Admin")
    original_units = call("GET", print_path + "units/hidden", role="Cashier")
    try:
        call("PUT", print_path + "products/hidden", ["CostPriceAmd"], (204,), "Admin")
        assert call("GET", print_path + "products/hidden", role="Cashier") == ["CostPriceAmd"]
        assert call("GET", print_path + "units/hidden", role="Cashier") == original_units
    finally:
        call("PUT", print_path + "products/hidden", original_print, (204,), "Admin")

    category_data = {"name": "QA goods " + suffix}
    unit_data = {"name": "QA pack " + suffix, "code": "P" + suffix.upper()}
    call("POST", catalog + "/categories", category_data, (403,), "Cashier")
    call("POST", catalog + "/units", unit_data, (403,), "Cashier")
    category = call("POST", catalog + "/categories", category_data, (201,))
    unit = call("POST", catalog + "/units", unit_data, (201,))
    call("POST", catalog + "/categories", category_data, (409,))
    call("POST", catalog + "/units", unit_data, (409,))
    call("POST", catalog + "/units", dict(unit_data, code="invalid /code"), (400,))
    refs = call("GET", catalog + "/classifications")
    assert category in refs["categories"] and unit in refs["units"]
    defaults = next(u for u in refs["units"] if u["code"] == "UNIT")
    body = {"requestId": str(uuid.uuid4()), "sku": "SKU-" + suffix, "name": "Test", "unitPriceAmd": 100}
    call("POST", "/api/products", dict(body, costPriceAmd=-1), (400,))
    body["costPriceAmd"] = 63
    plain = call("POST", "/api/products", body, (201,))
    supplier_path = "/api/purchase/suppliers"
    supplier_input = {"requestId": str(uuid.uuid4()), "name": "Contact " + suffix,
                      "phone": "+37499123456", "email": "sales@example.test", "address": "Yerevan"}
    contact = call("POST", supplier_path, supplier_input, (201,))
    assert contact["email"] == "sales@example.test"
    updated = call("PUT", f"{supplier_path}/{contact['id']}",
                   dict(supplier_input, requestId=str(uuid.uuid4()), phone="+37477123456"))
    assert updated["phone"] == "+37477123456"
    assert any(item.get("address") == "Yerevan" and item["id"].lower() == contact["id"].lower() for item in call("GET", supplier_path))
    links = "/api/purchase/product-suppliers"
    call("PUT", f"{links}/{plain['id']}", [contact["id"]], (204,))
    assert any(item["productId"].lower() == plain["id"].lower()
               and item["supplierId"].lower() == contact["id"].lower() for item in call("GET", links))
    call("PUT", f"{links}/{plain['id']}", [str(uuid.uuid4())], (400,))
    assert any(item["productId"].lower() == plain["id"].lower()
               and item["supplierId"].lower() == contact["id"].lower() for item in call("GET", links))
    order_product = call("POST", "/api/products", {
        "requestId": str(uuid.uuid4()), "sku": "UNASSIGNED-" + suffix, "name": "Unassigned purchase " + suffix, "unitPriceAmd": 100
    }, (201,))
    without_supplier = call("POST", "/api/purchase/orders", {
        "requestId": str(uuid.uuid4()), "lines": [{"productId": order_product["id"], "quantity": 1, "unitPriceAmd": 63}]
    }, (201,))
    assert any(item["number"] == without_supplier["number"] and item.get("supplier") is None
               for item in call("GET", "/api/purchase/orders"))
    mixed_suppliers = call("POST", "/api/purchase/orders", {
        "requestId": str(uuid.uuid4()), "lines": [
            {"productId": order_product["id"], "quantity": 1, "unitPriceAmd": 63, "supplierId": contact["id"]},
        ]
    }, (201,))
    assert any(item["number"] == mixed_suppliers["number"] and item.get("supplier") == supplier_input["name"]
               for item in call("GET", "/api/purchase/orders"))
    assert plain["costPriceAmd"] == 63 and plain["unitPriceAmd"] == 100
    call("POST", "/api/products", dict(body, costPriceAmd=62), (409,))
    assert call("POST", "/api/products", body, (201,)) == plain

    stem = str(uuid.uuid4().int)[:13]
    check = -sum(int(ch) * (3 if i % 2 == 0 else 1) for i, ch in enumerate(stem)) % 10
    gtin = stem + str(check)
    raw = "]d201" + gtin + "21QA" + suffix + "\x1d91TEST"
    create_marked = dict(body, requestId=str(uuid.uuid4()), sku="FORM-" + suffix,
                         identifiers=dict(atgCode="0123456789", dataMatrix=raw, requiresMarking=True))
    call("POST", "/api/products", create_marked, (403,), "Manager")
    call("POST", "/api/products", dict(create_marked, identifiers={"atgCode": "123"}), (400,), "Admin")
    new_item = call("POST", "/api/products", create_marked, (201,), "Admin")
    assert (new_item["dataMatrix"], new_item["atgCode"], new_item["gtin"]) == (raw, "0123456789", gtin)
    edit_path = "/api/products/" + new_item["id"]
    edit = dict(body, requestId=str(uuid.uuid4()), sku="EDIT-" + suffix, name="Updated", costPriceAmd=72, unitPriceAmd=130)
    call("PUT", edit_path, edit, (403,), "Cashier")
    call("PUT", edit_path, dict(edit, identifiers=create_marked["identifiers"]), (403,), "Manager")
    updated = call("PUT", edit_path, edit)
    assert (updated["sku"], updated["name"], updated["unitPriceAmd"], updated["costPriceAmd"]) == (edit["sku"], "Updated", 130, 72)
    assert updated["dataMatrix"] == raw and updated["atgCode"] == "0123456789"
    assert call("PUT", edit_path, edit) == updated
    call("DELETE", "/api/products/" + new_item["id"], expected=(204,))
    marked = dict(sku="CSV-" + suffix, name="CSV test", unitPriceAmd=120,
                  barcode="00" + suffix, dataMatrix=raw, atgCode="0123456789", requiresMarking=True)
    plain_row = dict(sku="BASIC-" + suffix, name="CSV basic", unitPriceAmd=110)
    batch = dict(requestId=str(uuid.uuid4()), rows=[plain_row, marked])
    call("POST", "/api/products/import", batch, (403,), "Manager")
    invalid = dict(batch, rows=[plain_row, dict(marked, atgCode="123")])
    call("POST", "/api/products/import", invalid, (400,), "Admin")
    assert call("POST", "/api/products/import", batch, (200,), "Admin") == {"created": 2, "skipped": 0}
    exported = {p["sku"]: p for p in call("GET", "/api/products")}
    stored = exported[marked["sku"]]
    assert (stored["barcode"], stored["dataMatrix"], stored["atgCode"], stored["gtin"], stored["stock"]) == (
        marked["barcode"], raw, "0123456789", gtin, 0)
    assert exported[plain_row["sku"]]["dataMatrix"] is None

    def product(id):
        return next(p for p in call("GET", "/api/products", role="Cashier") if p["id"] == id)

    def classification(p):
        return p["categoryId"], p["categoryName"], p["unitId"], p["unitCode"], p["unitName"]

    expected_default = (None, None, defaults["id"], "UNIT", defaults["name"])
    assert classification(product(plain["id"])) == expected_default
    body = dict(body, requestId=str(uuid.uuid4()), sku="CLS-" + suffix,
                unitId=unit["id"], categoryId=category["id"])
    call("POST", "/api/products", dict(body, categoryId=str(uuid.uuid4())), (400,))
    item = call("POST", "/api/products", body, (201,))
    assert call("POST", "/api/products", body, (201,)) == item
    call("POST", "/api/products", dict(body, unitId=defaults["id"]), (409,))
    expected = (category["id"], category["name"], unit["id"], unit["code"], unit["name"])
    assert classification(product(item["id"])) == expected
    endpoint = f"/api/products/{plain['id']}/classification"
    selection = {"categoryId": category["id"], "unitId": unit["id"]}
    call("PUT", endpoint, selection, (403,), "Cashier")
    call("PUT", endpoint, selection, (204,))
    assert classification(product(plain["id"])) == expected
    call("PUT", endpoint, dict(selection, unitId=str(uuid.uuid4())), (400,))
    assert classification(product(plain["id"])) == expected
    call("PUT", endpoint, {"categoryId": None, "unitId": None}, (204,))
    assert classification(product(plain["id"])) == expected_default

    def post(path, **payload):
        return call("POST", path, dict(payload, requestId=str(uuid.uuid4())), (201,))

    post("/api/receipts", productId=item["id"], quantity=2.5)
    sale = post("/api/sales/cart", lines=[{"productId": item["id"], "quantity": 1.25}])
    line_id = sale["lines"][0]["id"]
    scoped = f"/api/sales/orders/{sale['id']}/lines/{line_id}/returns"
    body_return = {"requestId": str(uuid.uuid4()), "quantity": 0.5}
    call("POST", scoped.replace(sale["id"], str(uuid.uuid4()), 1), body_return, (404,))
    returned = call("POST", scoped, body_return, (201,))
    assert call("POST", scoped, body_return, (201,)) == returned
    history_entry = next(row for row in call("GET", "/api/returns")["items"] if row["id"] == returned["id"])
    assert (history_entry["orderId"], history_entry["saleId"], history_entry["quantity"]) == (sale["id"], line_id, 0.5)
    assert call("GET", f"/api/products/{item['id']}/stock")["quantity"] == 1.75
    for path in (f"/api/products/{item['id']}", catalog + "/categories/" + category["id"],
                 catalog + "/units/" + unit["id"], catalog + "/units/" + defaults["id"]):
        call("DELETE", path, expected=(403,), role="Cashier")
        call("DELETE", path, expected=(409,))

    scanned_path = "/api/purchase/scanned-products"
    scanned_input = {"requestId": str(uuid.uuid4()), "sku": "SCAN-" + suffix, "name": "Scanned item",
                     "barcode": "000" + suffix, "unitPriceAmd": 300, "costPriceAmd": 200}
    call("POST", scanned_path, scanned_input, (403,), "Cashier")
    scanned = call("POST", scanned_path, scanned_input, (201,), "Manager")
    assert scanned["barcode"] == scanned_input["barcode"]
    assert call("POST", scanned_path, scanned_input, (201,), "Manager")["id"] == scanned["id"]
    assert call("GET", "/api/products/by-barcode/" + scanned_input["barcode"])["id"] == scanned["id"]
    plain_path = f"/api/products/{plain['id']}"
    discounts = catalog + "/discounts"
    discount_input = {"name": "Retail " + suffix, "percent": 12.5}
    call("POST", discounts, discount_input, (403,), "Cashier")
    call("POST", discounts, dict(discount_input, percent=101), (400,))
    discount = call("POST", discounts, discount_input, (201,))
    discount_path = discounts + "/" + discount["id"]
    assigned = {"id": discount["id"]}
    batch_path = "/api/products/discount"
    batch = {"discountId": discount["id"], "productIds": [plain["id"], item["id"]]}
    call("PUT", batch_path, batch, (403,), "Cashier")
    call("PUT", batch_path, dict(batch, productIds=[plain["id"], str(uuid.uuid4())]), (409,))
    assert product(plain["id"])["discountId"] is None
    call("PUT", batch_path, batch, (204,), "Manager")
    assert all(product(pid)["discountId"] == discount["id"] for pid in batch["productIds"])
    call("PUT", "/api/products/" + item["id"] + "/discount", {"id": None}, (204,))
    call("PUT", plain_path + "/discount", assigned, (403,), "Cashier")
    call("PUT", plain_path + "/discount", assigned, (204,))
    assert product(plain["id"])["discountPercent"] == 12.5
    call("PUT", discount_path, dict(discount_input, percent=15))
    assert product(plain["id"])["discountPercent"] == 15
    call("DELETE", discount_path, expected=(409,))
    call("PUT", plain_path + "/discount", {"id": None}, (204,))
    assert product(plain["id"])["discountPercent"] == 0
    call("DELETE", discount_path, expected=(204,))

    removable_category = call("POST", catalog + "/categories", {"name": "Remove " + suffix}, (201,))
    removable_unit = call("POST", catalog + "/units", {"name": "Remove " + suffix, "code": "D" + suffix}, (201,))
    for path in (plain_path, catalog + "/categories/" + removable_category["id"], catalog + "/units/" + removable_unit["id"]):
        call("DELETE", path, expected=(204,))
        call("DELETE", path, expected=(404,))
    post("/api/sales/cart", lines=[{"productId": item["id"], "quantity": 1.75}])
    call("DELETE", f"/api/products/{item['id']}", expected=(409,))
    from test_purchase import verify as verify_purchase
    verify_purchase(base)
    print("PASS: catalog units/categories, role checks, legacy create, replay, classification updates, fractional stock and returns.")


if __name__ == "__main__":
    verify(sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5080")
