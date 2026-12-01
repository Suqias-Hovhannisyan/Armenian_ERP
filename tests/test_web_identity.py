"""Check registration and approval from the Admin forms in separate browser sessions."""
from html import unescape
import os
import sys
from http.cookiejar import CookieJar
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import build_opener, HTTPCookieProcessor, Request

from test_editor_session import PageForms
from test_identity import new_credentials
from test_marking import api_request


class Browser:
    def __init__(self, base):
        self.base = base.rstrip("/")
        self.open = build_opener(HTTPCookieProcessor(CookieJar())).open

    def page(self, path, fields=None, status=200):
        req = Request(self.base + path, data=None if fields is None else urlencode(fields).encode())
        try:
            response = self.open(req, timeout=20)
        except HTTPError as error:
            response = error
        with response:
            assert response.status == status, (path, response.status)
            return response.read().decode()

    def submit(self, page, action, fields):
        form = PageForms(self.page(page)).forms[action]
        assert "__RequestVerificationToken" in form, action
        return self.page(action, {**form, **fields})


def verify(base, api):
    customer, approver = Browser(base), Browser(base)
    credentials = new_credentials()
    # Invalid or missing CSRF tokens must never create a new account.
    customer.page("/account/register", credentials, status=400)
    customer.submit("/register", "/account/register", credentials)
    customer.submit("/login", "/account/login", credentials)
    token = api_request(api, "POST", "/api/auth/login", credentials, role=None)["accessToken"]
    assert api_request(api, "GET", "/api/auth/me", token=token)["role"] is None

    approver.submit("/model-editor", "/editor-session/login", {"accessKey": os.environ["RetailAccess__AdminToken"]})
    for lang, title in (("en", "Warehouse"), ("ru", "Склад"), ("hy", "Պահեստ")):
        approver.submit("/warehouse", "/language", {"culture": lang, "returnUrl": "/warehouse"})
        html = unescape(approver.page("/warehouse"))
        assert f'lang="{lang}"' in html and f"<h1>{title}</h1>" in html, lang
        for path in ("/products", "/warehouse/categories", "/warehouse/units", "/warehouse", "/returns"):
            assert f'href="{path}"' in html, path
        assert 'href="/products/new"' not in html

    accounts = approver.page("/accounts")
    assert credentials["email"] in accounts
    account_id = next(x["id"] for x in api_request(api, "GET", "/api/auth/accounts", role="Admin")
                      if x["email"] == credentials["email"])
    role_change = {"id": account_id, "role": "Cashier"}
    customer.page("/account/role", role_change, status=400)
    # Ensure a logged-in unprivileged session cannot submit an otherwise valid role-change form.
    forms = PageForms(customer.page("/model-editor")).forms
    token_field = next(fields["__RequestVerificationToken"] for fields in forms.values()
                       if "__RequestVerificationToken" in fields)
    customer.page("/account/role", {**role_change, "__RequestVerificationToken": token_field}, status=403)
    assert api_request(api, "GET", "/api/auth/me", token=token)["role"] is None
    approver.submit("/accounts", "/account/role", role_change)
    assert api_request(api, "GET", "/api/auth/me", token=token)["role"] == "Cashier"
    history = customer.page("/sales")
    assert 'href="/sales"' in history and 'aria-current="page"' in history
    orders = api_request(api, "GET", "/api/sales", token=token)["orders"]
    if orders:
        assert orders[0]["id"] in history
        for order in orders:
            for line in order["lines"]:
                assert f'<code>{line["saleId"]}</code>' in history
    second = customer.page("/sales?page=2")
    assert 'href="/sales?page=1"' in second
    if orders:
        assert orders[0]["id"] not in second
    pos = customer.page("/pos")
    assert '/account/login' not in PageForms(pos).forms
    print("PASS: web registration, login, protected role assignment, administrator approval and POS access.")


if __name__ == "__main__":
    verify(sys.argv[1], sys.argv[2])
