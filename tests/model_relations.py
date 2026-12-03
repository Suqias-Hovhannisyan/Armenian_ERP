"""Exercise model definitions, records, product relations, and grants on an isolated API/SQL database."""
import argparse
import json
import os
import urllib.error
import urllib.request
import uuid


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("base_url", nargs="?", default="http://localhost:5080")
    base_url = parser.parse_args().base_url.rstrip("/")
    tokens = {role: os.environ[f"RetailAccess__{role}Token"] for role in ("Admin", "Manager", "Cashier")}

    def request(method, path, role="Admin", body=None, expected=200):
        headers = {"Content-Type": "application/json"}
        if role:
            headers["Authorization"] = "Bearer " + tokens[role]
        req = urllib.request.Request(base_url + path, method=method, headers=headers,
                                     data=None if body is None else json.dumps(body).encode())
        try:
            with urllib.request.urlopen(req, timeout=20) as response:
                status, raw = response.status, response.read()
        except urllib.error.HTTPError as error:
            status, raw = error.code, error.read()
        assert status == expected, f"{role} {method} {path}: HTTP {status}, expected {expected}; {raw!r}"
        return json.loads(raw) if raw else None

    suffix = uuid.uuid4().hex[:12]
    category = request("POST", "/api/catalog/categories", body={"name": "QA category " + suffix}, expected=201)
    built_in = "/api/model-editor/built-in-models/categories"
    revision_path = "/api/model-editor/schema-revision"
    original_revision = request("GET", revision_path)["revision"]
    request("GET", revision_path, "Cashier", expected=403)
    category_field = "notes_" + suffix
    definition = {"key": category_field, "label": "Notes", "typeKey": "text", "position": 10}
    request("POST", built_in + "/fields", "Manager", definition, 403)
    request("POST", built_in + "/fields", body=definition, expected=201)
    updated_revision = request("GET", revision_path)["revision"]
    assert original_revision != updated_revision
    placed = "/api/model-editor/built-in-models/placed?path=%2Fwarehouse%2Fcategories"
    assert [model["key"] for model in request("GET", placed)] == ["categories"]
    field_key_print = "extra." + category_field
    category_page = request("GET", built_in)
    assert field_key_print in {field["key"] for field in category_page["fields"]}
    row_index = next(index for index, row in enumerate(category_page["records"]) if row["Id"] == category["id"])
    row_key = category_page["rowKeys"][row_index]
    request("PUT", f"{built_in}/records/{row_key}/fields/{category_field}", body={"value": "Sample note"}, expected=204)
    current = request("GET", built_in)
    assert next(row for row in current["records"] if row["Id"] == category["id"])[field_key_print] == "Sample note"
    request("PUT", f"{built_in}/fields/{category_field}/placement", body={"position": None}, expected=204)
    assert request("GET", revision_path)["revision"] != updated_revision
    assert request("GET", placed) == []
    request("PUT", f"{built_in}/fields/{category_field}/placement", body={"position": 10}, expected=204)
    for settings_path, model_key in (("/api/print-settings/models", "categories"), ("/api/list-views/models", "system-categories")):
        model_definition = next(item for item in request("GET", settings_path) if item["key"] == model_key)
        assert field_key_print in {field["key"] for field in model_definition["fields"]}
    models = "/api/model-editor/models"
    editor = "/api/model-editor/products"
    fields = f"{editor}/fields"
    form = "/api/products/form"
    key = f"brand_{suffix}"
    other = f"supplier_{suffix}"
    field_key = f"brand_ref_{suffix}"
    records = f"{models}/{key}/records"
    grant = f"{fields}/{field_key}/permissions/manager"
    placement = f"{fields}/{field_key}/placement"
    options = f"{form}/{field_key}/options"

    for role, denied in ((None, 401), ("Manager", 403), ("Cashier", 403)):
        request("GET", models, role, expected=denied)
        request("POST", models, role, {"key": key, "label": "Brand"}, denied)

    for model_key, label in ((key, "Ապրանքանիշ"), (other, "Supplier")):
        result = request("POST", models, body={"key": model_key, "label": label}, expected=201)
        assert result["key"] == model_key and result["label"] == label
    assert key in {model["key"] for model in request("GET", models)}
    request("POST", models, body={"key": key, "label": "Duplicate"}, expected=409)
    menu = f"{models}/{key}/menu"
    request("PUT", menu, "Manager", {"showInMenu": True}, 403)
    request("PUT", menu, body={"showInMenu": True}, expected=204)
    model_flags = {model["key"]: model["showInMenu"] for model in request("GET", models)}
    assert model_flags[key] and not model_flags[other]
    request("PUT", menu, body={"showInMenu": False}, expected=204)
    for role, denied in ((None, 401), ("Manager", 403), ("Cashier", 403)):
        request("GET", records, role, expected=denied)
        request("POST", records, role, {"name": "Denied"}, denied)
    brand = request("POST", records, body={"name": "Ապրանքանիշ Ա"}, expected=201)
    foreign = request("POST", f"{models}/{other}/records", body={"name": "Supplier A"}, expected=201)
    assert brand in request("GET", records)
    product = request("POST", "/api/products", body={
        "requestId": str(uuid.uuid4()), "sku": "REL-" + suffix,
        "name": "QA product", "unitPriceAmd": 500,
    }, expected=201)
    values = f"/api/products/{product['id']}/custom-fields"
    write_value = values + "/" + field_key
    type_path = "/api/model-editor/field-types"
    type_key = f"weight_{suffix}"
    type_input = {"key": type_key, "label": "Weight", "baseType": "decimal"}
    request("POST", type_path, "Manager", type_input, 403)
    assert request("POST", type_path, body=type_input, expected=201) == type_input
    assert type_input in request("GET", type_path, "Manager")
    custom_field_key = f"field_{suffix}"
    custom_field = request("POST", fields, body={
        "key": custom_field_key, "label": "Weight", "type": type_key,
    }, expected=201)
    assert custom_field["type"] == "decimal" and custom_field["fieldTypeKey"] == type_key
    request("PUT", f"{fields}/{custom_field_key}/placement", body={"position": 18}, expected=204)
    request("PUT", f"{values}/{custom_field_key}", body={"value": "invalid"}, expected=400)
    request("PUT", f"{values}/{custom_field_key}", body={"value": 2.5}, expected=204)
    assert request("GET", values)[custom_field_key] == 2.5
    request("PUT", f"{values}/{custom_field_key}", body={"value": None}, expected=204)
    request("PUT", f"{fields}/{custom_field_key}/placement", body={"position": None}, expected=204)

    reference = {
        "key": field_key, "label": "Brand", "type": "reference", "targetModelKey": key,
    }
    manager_grant = f"{editor}/permissions/manager"
    prior_grant = request("GET", editor, "Manager")["canEdit"]
    try:
        request("PUT", manager_grant, body={"canEdit": True}, expected=204)
        assert request("GET", editor, "Manager")["canEdit"]
        request("POST", fields, "Manager", reference, 403)
    finally:
        request("PUT", manager_grant, body={"canEdit": prior_grant}, expected=204)

    discount_model = f"discount_{suffix}"
    request("POST", models, body={"key": discount_model, "label": "Discount"}, expected=201)
    discount_fields = f"{models}/{discount_model}/fields"
    discount_records = f"{models}/{discount_model}/records"
    field_input = {"key": "percent", "label": "Percentage", "typeKey": "decimal", "position": 10}
    request("POST", discount_fields, "Manager", field_input, 403)
    list_views = "/api/list-views"
    discount_view = f"custom-{discount_model}"
    before = request("GET", f"{list_views}/{discount_view}")
    assert [field["key"] for field in before] == ["Name"]
    request("POST", discount_fields, body=field_input, expected=201)
    refreshed = request("GET", f"{list_views}/models")
    definition = next(model for model in refreshed if model["key"] == discount_view)
    assert definition["fields"] == [{"key": "Name", "label": "Անվանում"},
                                    {"key": "Values.percent", "label": "Percentage"}]
    rules = request("GET", f"{list_views}/{discount_view}")
    rules[1]["canSort"] = True
    rules[1]["canGroup"] = True
    request("PUT", f"{list_views}/{discount_view}", body=rules, expected=204)
    assert request("GET", f"{list_views}/{discount_view}") == rules
    request("GET", f"{list_views}/models", "Manager", expected=403)
    request("POST", f"{models}/{other}/fields", body=field_input, expected=201)
    assert request("GET", f"{models}/{key}/fields") == []
    request("POST", discount_records, body={"name": "Wrong value", "values": {"percent": "wrong"}}, expected=400)
    assert request("GET", discount_records) == []
    discount = request("POST", discount_records, body={"name": "Seasonal", "values": {"percent": 12.5}}, expected=201)
    entries = f"{models}/{discount_model}/entries"
    assert request("GET", entries)[0]["values"] == {"percent": 12.5}
    update = f"{discount_records}/{discount['id']}"
    request("PUT", update, body={"name": "Seasonal", "values": {"percent": 15}})
    request("PUT", discount_fields + "/percent/placement", body={"position": None}, expected=204)
    assert request("GET", f"{list_views}/{discount_view}") == before
    request("PUT", update, body={"name": "Seasonal", "values": {"percent": 20}}, expected=400)
    request("PUT", update, body={"name": "Seasonal sale"})
    assert request("GET", entries)[0]["values"] == {"percent": 15}
    assert request("GET", f"{models}/{other}/entries")[0]["values"] == {}

    brand_path = f"{records}/{brand['id']}"
    request("DELETE", brand_path, "Manager", expected=403)
    request("DELETE", f"{models}/{other}/records/{brand['id']}", expected=404)
    request("POST", discount_fields, body={
        "key": "supplier", "label": "Supplier", "typeKey": "reference", "targetModelKey": other, "position": 20,
    }, expected=201)
    supplier_path = f"{models}/{other}/records/{foreign['id']}"
    request("PUT", update, body={"name": "Seasonal sale", "values": {"supplier": foreign["id"]}})
    request("DELETE", supplier_path, expected=409)
    request("PUT", update, body={"name": "Seasonal sale", "values": {"supplier": None}})
    request("DELETE", supplier_path, expected=204)
    request("DELETE", supplier_path, expected=404)
    foreign = request("POST", f"{models}/{other}/records", body={"name": "Supplier B"}, expected=201)

    field = request("POST", fields, body=reference, expected=201)
    try:
        assert field["targetModelKey"] == key
        request("PUT", placement, body={"position": 17}, expected=204)
        assert [r["id"] for r in request("GET", options)] == [brand["id"]]
        for role, denied in ((None, 401), ("Manager", 403), ("Cashier", 403)):
            request("GET", options, role, expected=denied)
            request("PUT", write_value, role, {"value": brand["id"]}, denied)
        request("PUT", grant, body={"canUse": True}, expected=204)
        view = next(f for f in request("GET", form, "Manager") if f["key"] == field_key)
        assert view["type"] == "reference" and view["targetModelKey"] == key
        assert request("GET", options, "Manager") == [brand]
        request("GET", records, "Manager", expected=403)
        request("PUT", write_value, "Manager", {"value": brand["id"]}, 204)
        assert request("GET", values, "Admin")[field_key] == brand["id"]
        request("DELETE", brand_path, expected=409)
        for invalid in (foreign["id"], str(uuid.uuid4()), "wrong type"):
            request("PUT", write_value, "Manager", {"value": invalid}, 400)
            assert request("GET", values, "Manager")[field_key] == brand["id"]
        request("PUT", write_value, "Manager", {"value": None}, 204)
        assert field_key not in request("GET", values, "Admin")
        request("PUT", write_value, "Manager", {"value": brand["id"]}, 204)
        request("PUT", grant, body={"canUse": False}, expected=204)
        request("GET", options, "Manager", expected=403)
        assert field_key not in request("GET", values, "Manager")
        request("PUT", write_value, "Manager", {"value": None}, 403)
        assert request("GET", values)[field_key] == brand["id"]
        request("PUT", grant, body={"canUse": True}, expected=204)
        request("PUT", placement, body={"position": None}, expected=204)
        request("GET", options, "Manager", expected=403)
        assert field_key not in request("GET", values, "Manager")
        print("PASS: catalog and records, reference target, persistence, clear, cross-model rejection, grant and revocation.")
    finally:
        request("PUT", grant, body={"canUse": False}, expected=204)
        request("PUT", placement, body={"position": None}, expected=204)


if __name__ == "__main__":
    main()
