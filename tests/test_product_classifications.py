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
    plain = call("POST", "/api/products", body, (201,))
    assert call("POST", "/api/products", body, (201,)) == plain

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
    post(f"/api/sales/{sale['lines'][0]['id']}/returns", quantity=0.5)
    assert call("GET", f"/api/products/{item['id']}/stock")["quantity"] == 1.75
    print("PASS: catalog units/categories, role checks, legacy create, replay, classification updates, fractional stock and returns.")


if __name__ == "__main__":
    verify(sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5080")
