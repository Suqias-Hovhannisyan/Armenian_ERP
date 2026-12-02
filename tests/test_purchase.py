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
    path = "/api/purchase/lines/" + line()["lineId"] + "/receive"
    settings = "/api/purchase/settings"
    original = call("GET", settings)
    receipt = body(productId=product["id"], quantity=2)
    try:
        call("PUT", settings, {"allowPartialReceipts": False}, (403,), "Manager")
        call("PUT", settings, {"allowPartialReceipts": False}, (204,), "Admin")
        call("POST", path, receipt, (409,))
        assert line()["received"] == 0
        assert call("GET", "/api/products/" + product["id"] + "/stock")["quantity"] == 0
        call("PUT", settings, {"allowPartialReceipts": True}, (204,), "Admin")
        recorded = call("POST", path, receipt, (201,))
        assert call("POST", path, receipt, (201,)) == recorded
        assert line()["received"] == 2
        call("POST", path, body(productId=product["id"], quantity=3), (409,))
        call("POST", path, body(productId=product["id"], quantity=2), (201,))
        assert line()["received"] == 4
    finally:
        call("PUT", settings, original, (204,), "Admin")


if __name__ == "__main__":
    verify(sys.argv[1])
