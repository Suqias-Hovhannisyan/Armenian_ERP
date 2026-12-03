using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class ListViewSettings
{
    internal static void MapListViews(this WebApplication app, string connectionString)
    {
        var group = app.MapGroup("/api/list-views");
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
        if (!model.StartsWith(ListViews.CustomPrefix, StringComparison.Ordinal) || model.Length > 71)
            throw RetailException.Missing("List view not found.");
        if (context.Items[typeof(RetailRole)] is not RetailRole.Admin)
            throw new RetailException(403, "An administrator is required to access custom models.");

        var key = model[ListViews.CustomPrefix.Length..];
        using var command = new SqlCommand("SELECT ModelKey, Label FROM dbo.CustomModels WHERE ModelKey=@key;", connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw RetailException.Missing("List view not found.");
        return ListViews.Custom(reader.GetString(0), reader.GetString(1));
    }
}
