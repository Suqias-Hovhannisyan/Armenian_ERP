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
        new(new("suppliers", "Մատակարարներ", "/purchase/suppliers"), "PurchaseSuppliers", "Name, Id"),
        new(new("purchase_orders", "Գնման պատվերներ", "/purchase/orders"), "PurchaseOrders", "Number DESC, Id"),
        new(new("purchase_lines", "Գնման պատվերի տողեր", "/purchase/orders"), "PurchaseLines", "OrderId, Id"),
        new(new("purchase_receipts", "Գնման մուտքեր", "/purchase/orders"), "PurchaseReceipts", "MovementId"),
        new(new("purchase_settings", "Գնումների կարգավորումներ", "/settings/purchase"), "PurchaseSettings", "Id"),
        new(new("accounts", "Օգտատերեր", "/accounts"), "AspNetUsers", "Email, Id",
            ["Id", "UserName", "Email", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "Role", "LockoutEnd", "LockoutEnabled"])
    ];

    internal static void RequireExtensionModel(string key)
    {
        if (key == "products" || !Definitions.Any(item => item.Model.Key == key))
            throw RetailException.Missing("Model does not support these field definitions.");
    }

    private static string RowHash(Definition definition)
    {
        var components = definition.Table switch
        {
            "MarkedUnits" => "Gtin, Serial",
            "MarkedUnitMovements" => "MovementId, Gtin, Serial",
            "PosReceiptLines" => "ReceiptId, LineNumber",
            "PurchaseReceipts" => "MovementId",
            _ => "Id"
        };
        return $"CONVERT(char(64), HASHBYTES('SHA2_256', CONCAT_WS(N'|', N'v1', {components})), 2)";
    }

    internal static SqlCommand FindRow(SqlConnection connection, SqlTransaction tx, string key, string rowKey)
    {
        var definition = Definitions.Single(item => item.Model.Key == key);
        var predicate = key == "returns" ? "Kind='return' AND " : "";
        var command = new SqlCommand(
            $"SELECT 1 FROM dbo.[{definition.Table}] WITH (HOLDLOCK) WHERE {predicate}{RowHash(definition)}=@row;",
            connection, tx);
        command.Parameters.Add("@row", SqlDbType.Char, 64).Value = rowKey;
        return command;
    }

    internal static async Task<Dictionary<string, PrintField[]>> ReadExtensionFieldsAsync(SqlConnection connection, CancellationToken token)
    {
        using var command = new SqlCommand("""
            SELECT ModelKey, FieldKey, Label FROM dbo.BuiltInModelFields
            UNION ALL
            SELECT 'products', FieldKey, Label FROM dbo.ProductCustomFields
            ORDER BY ModelKey, FieldKey;
            """, connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var fields = new List<(string Model, PrintField Field)>();
        while (await reader.ReadAsync(token))
            fields.Add((reader.GetString(0), new(BuiltInViewKeys.ExtensionPrefix + reader.GetString(1), reader.GetString(2))));
        return fields.GroupBy(row => row.Model, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(row => row.Field).ToArray(), StringComparer.Ordinal);
    }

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
        await reader.DisposeAsync();
        var extensions = await ReadExtensionFieldsAsync(connection, token);
        return Definitions.Where(definition => columns.ContainsKey(definition.Table)).Select(definition =>
            new PrintModel(definition.Model.Key, definition.Model.Label,
                [.. columns[definition.Table].Where(field => definition.VisibleFields is null ||
                    definition.VisibleFields.Contains(field, StringComparer.Ordinal))
                    .Select(field => new PrintField(field, field)), .. (extensions.GetValueOrDefault(definition.Model.Key) ?? [])])).ToArray();
    }

    internal static void MapBuiltInModels(this WebApplication app, string connectionString)
    {
        var group = app.MapGroup("/api/model-editor/built-in-models").WithMetadata(new AdminOnly());
        new CustomModelForms(connectionString, builtIn: true).MapFieldEndpoints(group);
        new BuiltInRecordValues(connectionString).MapEndpoint(group);
        group.MapGet("", () => Definitions.Select(item => item.Model.Page is null
            ? item.Model with { Page = $"/system-models/{item.Model.Key}" }
            : item.Model));
        group.MapGet("/placed", async (string path, CancellationToken token) =>
        {
            var models = Definitions.Where(item => item.Model.Page == path && item.Model.Key != "products").ToArray();
            if (models.Length == 0) return Array.Empty<BuiltInModel>();

            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("SELECT DISTINCT ModelKey FROM dbo.BuiltInModelFields WHERE FormPosition IS NOT NULL;", connection);
            using var reader = await command.ExecuteReaderAsync(token);
            var placed = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync(token)) placed.Add(reader.GetString(0));
            return models.Where(item => placed.Contains(item.Model.Key)).Select(item => item.Model).ToArray();
        });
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
                $"SELECT {columns}, {RowHash(definition)} AS ExtensionRowKey FROM dbo.[{definition.Table}] {predicate} ORDER BY {definition.Order} OFFSET @offset ROWS FETCH NEXT {pageSize + 1} ROWS ONLY;",
                connection);
            command.Parameters.Add("@offset", SqlDbType.BigInt).Value = ((long)pageNumber - 1) * pageSize;
            var records = new List<Dictionary<string, JsonElement>>();
            var keys = new List<string>();
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                var record = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                for (var i = 0; i < fields.Count; i++)
                    record[fields[i].Key] = JsonSerializer.SerializeToElement(rows.IsDBNull(i) ? null : rows.GetValue(i));
                records.Add(record);
                keys.Add(rows.GetString(fields.Count));
            }
            await rows.DisposeAsync();
            var hasMore = records.Count > pageSize;
            if (hasMore)
            {
                records.RemoveAt(pageSize);
                keys.RemoveAt(pageSize);
            }
            await BuiltInRecordValues.AppendAsync(connection, key, fields, keys, records, token);
            return new BuiltInModelPage([.. fields], [.. records], hasMore, [.. keys]);
        });
    }
}
