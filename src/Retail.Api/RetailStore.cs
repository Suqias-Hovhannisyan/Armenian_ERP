using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Http;

namespace Retail.Api;

internal sealed partial class RetailStore(string connectionString, IHttpContextAccessor httpContextAccessor)
{
    private const decimal MaximumQuantity = 1_000_000m;
    private const decimal MaximumStock = 1_000_000_000_000m;
    private const long MaximumPrice = 1_000_000_000;
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    internal const string ProductProjection = """
        SELECT p.Id, p.Sku, p.Name, p.UnitPriceAmd, p.Stock,
               p.CategoryId, c.Name, p.UnitId, u.Name, u.Code, p.Barcode, p.CatalogDataMatrix, p.AtgCode, p.Gtin, p.RequiresMarking, p.CostPriceAmd, d.Id, d.Name, d.PercentOff
        FROM dbo.Products p
        JOIN dbo.ProductUnits u ON u.Id = p.UnitId
        LEFT JOIN dbo.SalesDiscounts d ON d.Id = p.DiscountId
        LEFT JOIN dbo.ProductCategories c ON c.Id = p.CategoryId
        """;

    private string ConnectionString => connectionString;

    private async Task<string> ExecuteWriteAsync<T>(Guid requestId, object input,
        Func<SqlConnection, SqlTransaction, Task<T>> apply, CancellationToken token,
        Func<SqlConnection, SqlTransaction, Task<object?>>? readOldValue = null)
    {
        if (requestId == Guid.Empty)
        {
            throw RetailException.Invalid("A non-empty requestId is required.");
        }

        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);

        var existing = await GetWriteRequestAsync(connection, transaction, requestId, token);
        if (existing is { } previous)
        {
            if (!CryptographicOperations.FixedTimeEquals(previous.Fingerprint, fingerprint))
            {
                throw RetailException.Conflict("This requestId was already used with different data.");
            }

            await transaction.CommitAsync(token);
            return previous.ResponseJson;
        }

        var oldValue = readOldValue is null ? null : await readOldValue(connection, transaction);
        var response = await apply(connection, transaction);
        var json = JsonSerializer.Serialize(response, ResponseJson);
        var oldJson = oldValue is null ? null : JsonSerializer.Serialize(oldValue, ResponseJson);

        var http = httpContextAccessor.HttpContext;
        var account = http?.Items[typeof(AccountInfo)] as AccountInfo;
        var entityId = response is not null && response.GetType().GetProperty("Id")?.GetValue(response) is Guid id
            ? id
            : requestId;
        var action = $"{http?.Request.Method} {http?.Request.Path.Value}";
        if (action.Length > 200) action = action[..200];
        await using (var audit = new SqlCommand("""
            INSERT INTO dbo.AuditEvents(Id, ActorUserId, ActorEmail, Action, EntityId, OldValue, NewValue)
            VALUES (@id, @actorUserId, @actorEmail, @action, @entityId, @oldValue, @newValue);
            """, connection, transaction))
        {
            AddId(audit, "@id", Guid.NewGuid());
            audit.Parameters.Add("@actorUserId", SqlDbType.NVarChar, 450).Value = (object?)account?.UserId ?? DBNull.Value;
            audit.Parameters.Add("@actorEmail", SqlDbType.NVarChar, 256).Value = (object?)account?.Email ?? DBNull.Value;
            audit.Parameters.Add("@action", SqlDbType.NVarChar, 200).Value = action;
            AddId(audit, "@entityId", entityId);
            audit.Parameters.Add("@oldValue", SqlDbType.NVarChar, -1).Value = (object?)oldJson ?? DBNull.Value;
            audit.Parameters.Add("@newValue", SqlDbType.NVarChar, -1).Value = json;
            await audit.ExecuteNonQueryAsync(token);
        }
        await using var command = new SqlCommand("""
            INSERT INTO dbo.WriteRequests(RequestId, Fingerprint, ResponseJson)
            VALUES (@requestId, @fingerprint, @json);
            """, connection, transaction);
        AddId(command, "@requestId", requestId);
        command.Parameters.Add("@fingerprint", SqlDbType.Binary, 32).Value = fingerprint;
        command.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return json;
    }

    private static async Task<(byte[] Fingerprint, string ResponseJson)?> GetWriteRequestAsync(
        SqlConnection connection, SqlTransaction transaction, Guid requestId, CancellationToken token)
    {
        await using var command = new SqlCommand(
            "SELECT Fingerprint, ResponseJson FROM dbo.WriteRequests WITH (UPDLOCK, HOLDLOCK) WHERE RequestId = @requestId;",
            connection, transaction);
        AddId(command, "@requestId", requestId);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return (reader.GetFieldValue<byte[]>(0), reader.GetString(1));
        }

        return null;
    }

    private static async Task<Product> GetProductAsync(SqlConnection connection, SqlTransaction? transaction,
        Guid id, CancellationToken token, bool forUpdate = false)
    {
        var projection = forUpdate
            ? ProductProjection.Replace("FROM dbo.Products p", "FROM dbo.Products p WITH (UPDLOCK, ROWLOCK)")
            : ProductProjection;
        await using var command = new SqlCommand(
            projection + " WHERE p.Id = @id;", connection, transaction);
        AddId(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return ReadProduct(reader);
        }

        throw RetailException.Missing("Product was not found.");
    }

    internal static Product ReadProduct(SqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetDecimal(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetGuid(7), reader.GetString(8), reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetString(13), reader.GetBoolean(14), reader.IsDBNull(15) ? null : reader.GetDecimal(15),
            reader.IsDBNull(16) ? null : reader.GetGuid(16), reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? 0 : reader.GetDecimal(18));

    private static async Task<(Guid ProductId, decimal Quantity, decimal ReturnedQuantity, long UnitPriceAmd, decimal DiscountPercent)> GetSaleAsync(
        SqlConnection connection, SqlTransaction transaction, Guid id, CancellationToken token)
    {
        await using var command = new SqlCommand("""
            SELECT ProductId, Quantity, ReturnedQuantity, UnitPriceAmd, DiscountPercent FROM dbo.Sales WITH (UPDLOCK, ROWLOCK) WHERE Id = @id;
            """, connection, transaction);
        AddId(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return (reader.GetGuid(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetInt64(3), reader.GetDecimal(4));
        }

        throw RetailException.Missing("Sale was not found.");
    }

    private static async Task SetStockAsync(SqlConnection connection, SqlTransaction transaction,
        Guid productId, decimal stock, CancellationToken token)
    {
        if (stock > MaximumStock)
        {
            throw RetailException.Conflict("This change would exceed the maximum supported stock.");
        }

        await using var command = new SqlCommand(
            "UPDATE dbo.Products SET Stock = @stock WHERE Id = @id;", connection, transaction);
        AddId(command, "@id", productId);
        AddQuantity(command, "@stock", stock);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task AddMovementAsync(SqlConnection connection, SqlTransaction transaction,
        Guid id, Guid productId, Guid? saleId, string kind, decimal delta, long? price, long? total,
        CancellationToken token, string? reason = null)
    {
        await using var command = new SqlCommand("""
            INSERT INTO dbo.StockMovements(Id, ProductId, SaleId, Kind, QuantityDelta, UnitPriceAmd, TotalAmd, Reason)
            VALUES (@id, @productId, @saleId, @kind, @delta, @price, @total, @reason);
            """, connection, transaction);
        AddId(command, "@id", id);
        AddId(command, "@productId", productId);
        AddId(command, "@saleId", saleId);
        command.Parameters.Add("@kind", SqlDbType.VarChar, 8).Value = kind;
        AddQuantity(command, "@delta", delta);
        command.Parameters.Add("@price", SqlDbType.BigInt).Value = (object?)price ?? DBNull.Value;
        command.Parameters.Add("@total", SqlDbType.BigInt).Value = (object?)total ?? DBNull.Value;
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 500).Value = (object?)reason ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(token);
    }

    private static void ValidateQuantity(decimal quantity)
    {
        if (quantity <= 0 || quantity > MaximumQuantity || decimal.Round(quantity, 3) != quantity)
        {
            throw RetailException.Invalid("Quantity must be positive, at most 1,000,000, with up to three decimal places.");
        }
    }

    private static string FormatQuantity(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    private static void ValidateDiscount(decimal percent)
    {
        if (percent is < 0 or > 100 || decimal.Round(percent, 2) != percent)
            throw RetailException.Invalid("Discount must be 0–100 percent with at most two decimal places.");
    }

    private static long CalculateTotal(decimal quantity, long unitPriceAmd, decimal discountPercent = 0) =>
        (long)decimal.Round(quantity * unitPriceAmd * (1 - discountPercent / 100m), 0, MidpointRounding.AwayFromZero);

    private static void BindCost(SqlCommand command, decimal? cost)
    {
        var parameter = command.Parameters.Add("@cost", SqlDbType.Decimal);
        parameter.Precision = 19;
        parameter.Scale = 6;
        parameter.Value = (object?)cost ?? DBNull.Value;
    }

    private static void AddId(SqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(name, SqlDbType.UniqueIdentifier).Value = (object?)value ?? DBNull.Value;

    private static void AddQuantity(SqlCommand command, string name, decimal value)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 19;
        parameter.Scale = 3;
        parameter.Value = value;
    }
}
