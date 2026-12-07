using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class ListViewSettings
{
    internal static void MapListViews(this WebApplication app, string connectionString)
    {
        var group = app.MapGroup("/api/list-views");
        group.MapGet("/models", async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var custom = await ReadCustomModelsAsync(connection, null, token);
            var builtIn = await DescribeBuiltInAsync(connection, token);
            return custom.Concat(builtIn).ToArray();
        }).WithMetadata(new AdminOnly());
        group.MapGet("/{model}/definition", async (string model, HttpContext context, CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            return await FindAsync(connection, model, context, token);
        });
        group.MapGet("/{model}", async (string model, HttpContext context, CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var definition = await FindAsync(connection, model, context, token);

            using var command = new SqlCommand("SELECT Rules FROM dbo.ListViewSettings WHERE ModelKey=@model;", connection);
            command.Parameters.Add("@model", SqlDbType.VarChar, 72).Value = definition.Key;
            var saved = await command.ExecuteScalarAsync(token) is string json
                ? JsonSerializer.Deserialize<ListViewRule[]>(json) ?? []
                : [];
            var savedByKey = saved.ToDictionary(rule => rule.Key, StringComparer.Ordinal);
            return definition.Fields.Select(field => savedByKey.GetValueOrDefault(field.Key)
                ?? new ListViewRule(field.Key, false, false)).ToArray();
        });
        group.MapPut("/{model}", async (string model, ListViewRule?[] rules, HttpContext context, CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var definition = await FindAsync(connection, model, context, token);
            var keys = definition.Fields.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
            if (rules.Length != keys.Count || rules.Any(rule => rule is null || !keys.Remove(rule.Key)))
                throw RetailException.Invalid("Invalid list view fields.");

            using var command = new SqlCommand("""
                MERGE dbo.ListViewSettings WITH (HOLDLOCK) AS target
                USING (SELECT @model AS ModelKey, @rules AS Rules) AS source
                ON target.ModelKey=source.ModelKey
                WHEN MATCHED THEN UPDATE SET Rules=source.Rules
                WHEN NOT MATCHED THEN INSERT (ModelKey, Rules) VALUES (source.ModelKey, source.Rules);
                """, connection);
            command.Parameters.Add("@model", SqlDbType.VarChar, 72).Value = definition.Key;
            command.Parameters.Add("@rules", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(rules);
            await command.ExecuteNonQueryAsync(token);
            return Results.NoContent();
        }).WithMetadata(new AdminOnly());
    }

    private static async Task<ListViewDefinition> FindAsync(SqlConnection connection, string model,
        HttpContext context, CancellationToken token)
    {
        var definition = ListViews.BuiltIn.FirstOrDefault(view => view.Key == model);
        if (definition is not null) return definition;
        if (model.StartsWith(BuiltInViewKeys.Prefix, StringComparison.Ordinal))
        {
            if (context.Items[typeof(RetailRole)] is not RetailRole.Admin)
                throw new RetailException(403, "An administrator is required to configure built-in model records.");
            return (await DescribeBuiltInAsync(connection, token)).FirstOrDefault(item => item.Key == model)
                ?? throw RetailException.Missing("List view not found.");
        }
        if (!model.StartsWith(ListViews.CustomPrefix, StringComparison.Ordinal) || model.Length > 71)
            throw RetailException.Missing("List view not found.");
        if (context.Items[typeof(RetailRole)] is not RetailRole.Admin)
            throw new RetailException(403, "An administrator is required to access custom models.");

        var key = model[ListViews.CustomPrefix.Length..];
        return (await ReadCustomModelsAsync(connection, key, token)).SingleOrDefault()
            ?? throw RetailException.Missing("List view not found.");
    }

    private static async Task<ListViewDefinition[]> DescribeBuiltInAsync(SqlConnection connection, CancellationToken token) =>
        (await BuiltInModels.DescribePrintModelsAsync(connection, token)).Select(model =>
            new ListViewDefinition(BuiltInViewKeys.Prefix + model.Key, model.Label,
                model.Fields.Select(field => new ListViewField(field.Key, field.Label)).ToArray())).ToArray();

    private static async Task<ListViewDefinition[]> ReadCustomModelsAsync(SqlConnection connection, string? key, CancellationToken token)
    {
        using var command = new SqlCommand("""
            SELECT m.ModelKey, m.Label, f.FieldKey, f.Label, m.LabelEn, m.LabelRu
            FROM dbo.CustomModels m
            LEFT JOIN dbo.CustomModelFields f ON f.ModelKey=m.ModelKey AND f.FormPosition IS NOT NULL
            WHERE @key IS NULL OR m.ModelKey=@key
            ORDER BY m.Label, m.ModelKey, f.FormPosition, f.FieldKey;
            """, connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = (object?)key ?? DBNull.Value;
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<(string Key, string Label, ListViewField? Field, string? LabelEn, string? LabelRu)>();
        while (await reader.ReadAsync(token))
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null :
                new ListViewField(ListViews.CustomValuePrefix + reader.GetString(2), reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        return rows.GroupBy(row => row.Key, StringComparer.Ordinal)
            .Select(group => ListViews.Custom(group.Key, group.First().Label, group.Select(row => row.Field).OfType<ListViewField>()) with
            {
                LabelEn = group.First().LabelEn,
                LabelRu = group.First().LabelRu
            })
            .ToArray();
    }
}
