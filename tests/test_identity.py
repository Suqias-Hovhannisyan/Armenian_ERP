"""Run email/password Identity and point-of-sale authorization tests against an isolated SQL database."""
from functools import partial
from datetime import datetime, timedelta, timezone
import secrets
import sys
import uuid

from test_marking import api_request


def new_credentials():
    return {"email": f"cashier-{uuid.uuid4().hex}@example.test", "password": "Aa1!" + secrets.token_hex(16)}


def verify(base):
    api = partial(api_request, base, role=None)
    auth = "/api/auth"
    credentials = new_credentials()
    accounts = auth + "/accounts"
    api("GET", "/api/products", expected=(401,))
    api("GET", accounts, expected=(401,))
    api("POST", auth + "/register", dict(credentials, password="weak"), (400,))
    api("POST", auth + "/register", credentials)
    api("POST", auth + "/register", credentials, (400,))
    api("POST", auth + "/login", dict(credentials, password="incorrect"), (401,))
    pair = api("POST", auth + "/login", credentials)
    assert pair["tokenType"] == "Bearer" and pair["expiresIn"] > 0
    api("POST", auth + "/refresh", {"refreshToken": "invalid"}, (401,))
    refreshed = api("POST", auth + "/refresh", {"refreshToken": pair["refreshToken"]})
    assert refreshed["accessToken"] and refreshed["refreshToken"]
    user = partial(api, token=refreshed["accessToken"])
    assert user("GET", auth + "/me")["role"] is None
    user("GET", "/api/products", expected=(403,))
    user("GET", accounts, expected=(403,))

    admin = partial(api_request, base, role="Admin")
    account = next(row for row in admin("GET", accounts) if row["email"] == credentials["email"])
    assert account["role"] is None
    assignment = f"{accounts}/{account['id']}/role"
    user("PUT", assignment, {"role": "Admin"}, (403,))
    admin("PUT", assignment, {"role": "Cashier"}, (204,))
    assert user("GET", auth + "/me")["role"] == "Cashier"
    user("GET", accounts, expected=(403,))
    user("GET", "/api/model-editor/products", expected=(403,))

    item = {"requestId": str(uuid.uuid4()), "sku": uuid.uuid4().hex, "name": "QA cashier item", "unitPriceAmd": 45}
    user("POST", "/api/products", item, (403,))
    product = admin("POST", "/api/products", item, (201,))["id"]
    receipt = {"requestId": str(uuid.uuid4()), "productId": product, "quantity": 2}
    user("POST", "/api/receipts", receipt, (403,))
    admin("POST", "/api/receipts", receipt, (201,))
    basket = {"requestId": str(uuid.uuid4()), "lines": [{"productId": product, "quantity": 1}]}
    sale = user("POST", "/api/sales/cart", basket, (201,))
    assert sale["totalAmd"] == 45 and sale["lines"][0]["stock"] == 1

    assert admin("POST", "/api/sales/cart", basket, (201,)) == sale
    order = next(row for row in admin("GET", "/api/sales")["orders"] if row["id"] == sale["id"])
    assert order["cashierEmail"] == credentials["email"]
    direct = user("POST", "/api/sales", dict(receipt, quantity=1, requestId=str(uuid.uuid4())), (201,))
    order = next(row for row in admin("GET", "/api/sales")["orders"] if row["id"] == direct["id"])
    assert order["cashierEmail"] == credentials["email"]

    user("POST", f"/api/sales/{direct['id']}/returns",
         {"requestId": str(uuid.uuid4()), "quantity": 1, "reason": "Report attribution test"}, (201,))
    today = datetime.now(timezone(timedelta(hours=4))).date().isoformat()
    reports = admin("GET", f"/api/reports/employee-sales?from={today}&to={today}")
    employee, = [row for row in reports if row["employee"] == credentials["email"]]
    assert (employee["receiptCount"], employee["salesAmd"], employee["returnsAmd"], employee["netAmd"]) == (2, 90, 45, 45)
    user("POST", "/api/sales", dict(receipt, quantity=1, requestId=str(uuid.uuid4())), (201,))

    # The same access token must see promotions, demotions and revocation immediately.
    admin("PUT", assignment, {"role": "Manager"}, (204,))
    assert user("GET", "/api/model-editor/products")["canGrant"] is False
    user("GET", accounts, expected=(403,))
    admin("PUT", assignment, {"role": "Admin"}, (204,))
    assert any(row["id"] == account["id"] for row in user("GET", accounts))
    admin("PUT", assignment, {"role": "Cashier"}, (204,))
    user("GET", accounts, expected=(403,))
    admin("PUT", assignment, {"role": None}, (204,))
    assert user("GET", auth + "/me")["role"] is None
    user("POST", "/api/sales/cart", dict(basket, requestId=str(uuid.uuid4())), (403,))
    assert admin("GET", f"/api/products/{product}/stock")["quantity"] == 0
    print("PASS: Identity registration, login, refresh, approval, cashier checkout, role changes and revocation.")


if __name__ == "__main__":
    verify(sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5080")
