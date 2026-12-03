using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record NewFieldType(string? Key, string? Label, string? BaseType);

internal static class ModelFieldTypeEndpoints
{
    public static void MapFieldTypes(this WebApplication app, string connectionString)
    {
        const string path = "/api/model-editor/field-types";
        app.MapGet(path, async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("SELECT TypeKey, Label, BaseType FROM dbo.ModelFieldTypes ORDER BY Label, TypeKey;", connection);
            using var reader = await command.ExecuteReaderAsync(token);
            var types = new List<FieldTypeDefinition>(ModelFieldTypes.BuiltIn);
            while (await reader.ReadAsync(token))
                types.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            return types;
        }).WithMetadata(new InventoryManagement());

        app.MapPost(path, async (NewFieldType input, CancellationToken token) =>
        {
            var key = input.Key;
            var label = input.Label?.Trim();
            var baseType = ModelFieldTypes.BuiltIn.FirstOrDefault(type => type.Key == input.BaseType);
            if (!ModelFieldTypes.ValidKey(key) || label is not { Length: > 0 and <= 200 } || baseType is null ||
                ModelFieldTypes.BuiltIn.Any(type => type.Key == key))
                throw RetailException.Invalid("Provide a unique field type key, label, and supported base type.");

            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("INSERT INTO dbo.ModelFieldTypes(TypeKey, Label, BaseType) VALUES (@key, @label, @base);", connection);
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key!;
            command.Parameters.Add("@label", SqlDbType.NVarChar, 200).Value = label;
            command.Parameters.Add("@base", SqlDbType.VarChar, 12).Value = baseType.Key;
            try { await command.ExecuteNonQueryAsync(token); }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                throw RetailException.Conflict("This field type key is already in use.");
            }
            return Results.Json(new FieldTypeDefinition(key!, label, baseType.Key), statusCode: 201);
        }).WithMetadata(new AdminOnly());
    }
}
