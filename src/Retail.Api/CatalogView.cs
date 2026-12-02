using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record CatalogField(string Key, bool CanGroup, bool CanSort);

internal static class CatalogView
{
    internal static void MapCatalogView(this WebApplication app, string connectionString)
    {
        const string path = "/api/catalog/view-fields";
        app.MapGet(path, async (CancellationToken token) =>
        {
            using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var cmd = new SqlCommand("SELECT FieldKey, CanGroup, CanSort FROM dbo.CatalogViewFields ORDER BY FieldKey", connection);
            using var reader = await cmd.ExecuteReaderAsync(token);
            var fields = new List<CatalogField>();
            while (await reader.ReadAsync(token)) fields.Add(new(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2)));
            return fields;
        });
        app.MapPut(path, async (CatalogField[] fields, CancellationToken token) =>
        {
            if (fields.Length == 0 || fields.Any(f => f is null || string.IsNullOrWhiteSpace(f.Key) || f.Key.Length > 32)
                || fields.DistinctBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Count() != fields.Length)
                throw RetailException.Invalid("Invalid catalog fields.");
            using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var tx = connection.BeginTransaction();
            using var cmd = new SqlCommand("UPDATE dbo.CatalogViewFields SET CanGroup=@g, CanSort=@s WHERE FieldKey=@key", connection, tx);
            var key = cmd.Parameters.Add("@key", SqlDbType.VarChar, 32);
            var group = cmd.Parameters.Add("@g", SqlDbType.Bit);
            var sort = cmd.Parameters.Add("@s", SqlDbType.Bit);
            foreach (var field in fields.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                key.Value = field.Key;
                group.Value = field.CanGroup;
                sort.Value = field.CanSort;
                if (await cmd.ExecuteNonQueryAsync(token) != 1) throw RetailException.Invalid("Unknown catalog field.");
            }
            await tx.CommitAsync(token);
            return Results.NoContent();
        }).WithMetadata(new AdminOnly());
    }
}
