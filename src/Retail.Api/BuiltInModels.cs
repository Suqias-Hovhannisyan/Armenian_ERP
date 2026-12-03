using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class BuiltInModels
{
    private sealed record Definition(BuiltInModel Model, string Table, string Order, string[]? VisibleFields = null);

    private static readonly Definition[] Definitions =
    [
        new(new("products", "Ապրանքներ", "/products"), "Products", "Sku, Id"),
        new(new("categories", "Կատեգորիաներ", "/warehouse/categories"), "ProductCategories", "Id"),
        new(new("units", "Չափման միավորներ", "/warehouse/units"), "ProductUnits", "Id"),
        new(new("stock_movements", "Պահեստի շարժեր", "/warehouse"), "StockMovements", "OccurredAtUtc DESC, Id DESC"),
        new(new("marked_units", "Դրոշմավորված միավորներ", null), "MarkedUnits", "Gtin, Serial"),
        new(new("marked_unit_movements", "Դրոշմավորված միավորների շարժեր", null), "MarkedUnitMovements", "MovementId, Gtin, Serial"),
        new(new("discounts", "Զեղչեր", "/sales/discounts"), "SalesDiscounts", "Id"),
        new(new("sales", "Վաճառքի տողեր", "/sales"), "Sales", "Id"),
        new(new("sales_orders", "Վաճառքի կտրոններ", "/sales"), "PosReceipts", "CreatedAtUtc DESC, Id DESC"),
        new(new("sales_order_lines", "Կտրոնի տողեր", "/sales"), "PosReceiptLines", "ReceiptId, LineNumber"),
        new(new("returns", "Վերադարձներ", "/returns"), "StockMovements", "OccurredAtUtc DESC, Id DESC"),
        new(new("suppliers", "Մատակարարներ", "/purchase/suppliers"), "PurchaseSuppliers", "Id"),
        new(new("purchase_orders", "Գնման պատվերներ", "/purchase/orders"), "PurchaseOrders", "Number DESC, Id"),
        new(new("purchase_lines", "Գնման պատվերի տողեր", "/purchase/orders"), "PurchaseLines", "OrderId, Id"),
        new(new("purchase_receipts", "Գնման մուտքեր", "/purchase/orders"), "PurchaseReceipts", "MovementId"),
        new(new("purchase_settings", "Գնումների կարգավորումներ", "/settings/purchase"), "PurchaseSettings", "Id"),
        new(new("accounts", "Օգտատերեր", "/accounts"), "AspNetUsers", "Email, Id",
            ["Id", "UserName", "Email", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "Role", "LockoutEnd", "LockoutEnabled"])
    ];

    internal static async Task<PrintModel[]> DescribePrintModelsAsync(SqlConnection connection, CancellationToken token)
    {
        using var command = new SqlCommand("""
            SELECT t.name, c.name
            FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
            WHERE t.schema_id=SCHEMA_ID('dbo')
            ORDER BY t.name, c.column_id;
            """, connection);
        var columns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var table = reader.GetString(0);
            if (!columns.TryGetValue(table, out var fields)) columns[table] = fields = [];
            fields.Add(reader.GetString(1));
        }
        return Definitions.Where(definition => columns.ContainsKey(definition.Table)).Select(definition =>
            new PrintModel(definition.Model.Key, definition.Model.Label,
                columns[definition.Table].Where(field => definition.VisibleFields is null ||
                    definition.VisibleFields.Contains(field, StringComparer.Ordinal))
                    .Select(field => new PrintField(field, field)).ToArray())).ToArray();
    }

    internal static void MapBuiltInModels(this WebApplication app, string connectionString)
    {
        var group = app.MapGroup("/api/model-editor/built-in-models").WithMetadata(new AdminOnly());
        group.MapGet("", () => Definitions.Select(item => item.Model));
        group.MapGet("/{key}", async (string key, int? page, CancellationToken token) =>
        {
            var definition = Definitions.FirstOrDefault(item => item.Model.Key == key)
                ?? throw RetailException.Missing("Model was not found.");
            var pageNumber = page ?? 1;
            if (pageNumber < 1) throw RetailException.Invalid("Page must be positive.");
            const int pageSize = 25;
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var schema = new SqlCommand("""
                SELECT name, TYPE_NAME(user_type_id), is_nullable
                FROM sys.columns WHERE object_id=OBJECT_ID(@table) ORDER BY column_id;
                """, connection);
            schema.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = $"dbo.{definition.Table}";
            var fields = new List<BuiltInField>();
            await using (var reader = await schema.ExecuteReaderAsync(token))
            {
                while (await reader.ReadAsync(token))
                {
                    var name = reader.GetString(0);
                    if (definition.VisibleFields is null || definition.VisibleFields.Contains(name, StringComparer.Ordinal))
                        fields.Add(new(name, reader.GetString(1), reader.GetBoolean(2)));
                }
            }
            if (fields.Count == 0) throw RetailException.Missing("Model schema was not found.");

            // Table, order and predicates are fixed definitions; column identifiers come from SQL metadata.
            var columns = string.Join(", ", fields.Select(field => $"[{field.Key.Replace("]", "]]")}]"));
            var predicate = definition.Model.Key == "returns" ? "WHERE Kind='return'" : "";
            using var command = new SqlCommand(
                $"SELECT {columns} FROM dbo.[{definition.Table}] {predicate} ORDER BY {definition.Order} OFFSET @offset ROWS FETCH NEXT {pageSize + 1} ROWS ONLY;",
                connection);
            command.Parameters.Add("@offset", SqlDbType.BigInt).Value = ((long)pageNumber - 1) * pageSize;
            var records = new List<Dictionary<string, JsonElement>>();
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                var record = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                for (var i = 0; i < fields.Count; i++)
                    record[fields[i].Key] = JsonSerializer.SerializeToElement(rows.IsDBNull(i) ? null : rows.GetValue(i));
                records.Add(record);
            }
            return new BuiltInModelPage([.. fields], [.. records.Take(pageSize)], records.Count > pageSize);
        });
    }
}
