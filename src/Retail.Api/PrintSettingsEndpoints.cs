using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class PrintSettingsEndpoints
{
    internal static void MapPrintSettings(this WebApplication app, string connectionString)
    {
        var settings = app.MapGroup("/api/print-settings");
        settings.MapGet("/models", async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            return await DescribeAsync(connection, token);
        }).WithMetadata(new AdminOnly());

        settings.MapGet("/{key}/hidden", async (string key, CancellationToken token) =>
        {
            if (!ValidKey(key)) throw RetailException.Invalid("Invalid print model key.");
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("SELECT HiddenFields FROM dbo.ModelPrintSettings WHERE ModelKey=@key;", connection);
            command.Parameters.Add("@key", SqlDbType.VarChar, 72).Value = key;
            return await command.ExecuteScalarAsync(token) is string json
                ? JsonSerializer.Deserialize<string[]>(json) ?? []
                : [];
        });

        settings.MapPut("/{key}/hidden", async (string key, string[] hidden, CancellationToken token) =>
        {
            if (!ValidKey(key)) throw RetailException.Invalid("Invalid print model key.");
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var model = (await DescribeAsync(connection, token)).FirstOrDefault(item => item.Key == key)
                ?? throw RetailException.Missing("Print model was not found.");
            var fields = model.Fields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
            if (hidden.Length >= fields.Count || hidden.Any(field => field is null || !fields.Remove(field)))
                throw RetailException.Invalid("Select valid print fields and leave at least one field visible.");

            using var command = new SqlCommand("""
                MERGE dbo.ModelPrintSettings WITH (HOLDLOCK) AS target
                USING (SELECT @key AS ModelKey, @hidden AS HiddenFields) AS source
                ON target.ModelKey=source.ModelKey
                WHEN MATCHED THEN UPDATE SET HiddenFields=source.HiddenFields
                WHEN NOT MATCHED THEN INSERT (ModelKey, HiddenFields) VALUES (source.ModelKey, source.HiddenFields);
                """, connection);
            command.Parameters.Add("@key", SqlDbType.VarChar, 72).Value = key;
            command.Parameters.Add("@hidden", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(hidden);
            await command.ExecuteNonQueryAsync(token);
            return Results.NoContent();
        }).WithMetadata(new AdminOnly());
    }

    private static bool ValidKey(string key) => key.Length is > 0 and <= 72 &&
        key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static async Task<PrintModel[]> DescribeAsync(SqlConnection connection, CancellationToken token)
    {
        var builtIn = await BuiltInModels.DescribePrintModelsAsync(connection, token);
        var models = PrintModels.Views.Concat(builtIn)
            .GroupBy(model => model.Key, StringComparer.Ordinal)
            .Select(group => new PrintModel(group.Key, group.First().Label,
                group.SelectMany(model => model.Fields).DistinctBy(field => field.Key, StringComparer.Ordinal).ToArray()))
            .ToList();
        using var command = new SqlCommand("""
            SELECT m.ModelKey, m.Label, f.FieldKey, f.Label, m.LabelEn, m.LabelRu
            FROM dbo.CustomModels m
            LEFT JOIN dbo.CustomModelFields f ON f.ModelKey=m.ModelKey AND f.FormPosition IS NOT NULL
            ORDER BY m.ModelKey, f.FormPosition, f.FieldKey;
            """, connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<(string Key, string Label, PrintField? Field, string? LabelEn, string? LabelRu)>();
        while (await reader.ReadAsync(token))
            rows.Add((reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : new PrintField(reader.GetString(2), reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        foreach (var group in rows.GroupBy(row => row.Key, StringComparer.Ordinal))
            models.Add(new PrintModel(ListViews.CustomPrefix + group.Key, group.First().Label,
                [new("name", "Անվանում"), .. group.Select(row => row.Field).OfType<PrintField>()],
                group.First().LabelEn, group.First().LabelRu));
        return models.OrderBy(model => model.Label).ToArray();
    }
}
