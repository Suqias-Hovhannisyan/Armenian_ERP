using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record SetBuiltInValue([property: JsonRequired] JsonElement Value);

internal sealed class BuiltInRecordValues(string connectionString)
{
    internal void MapEndpoint(RouteGroupBuilder group) =>
        group.MapPut("/{key}/records/{rowKey}/fields/{fieldKey}", async (
            string key, string rowKey, string fieldKey, SetBuiltInValue input, CancellationToken token) =>
        {
            await SaveAsync(key, rowKey, fieldKey, input.Value, token);
            return Results.NoContent();
        });

    private async Task SaveAsync(string model, string rowKey, string fieldKey, JsonElement value, CancellationToken token)
    {
        BuiltInModels.RequireExtensionModel(model);
        if (rowKey.Length != 64 || !rowKey.All(char.IsAsciiHexDigit) || !ModelFieldTypes.ValidKey(fieldKey))
            throw RetailException.Invalid("Invalid record or field key.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(token);
        using var row = BuiltInModels.FindRow(connection, tx, model, rowKey);
        if (await row.ExecuteScalarAsync(token) is null) throw RetailException.Missing("Record was not found.");

        var fields = await new CustomModelForms(connectionString, builtIn: true).ReadFieldsAsync(connection, tx, model, token);
        var field = fields.FirstOrDefault(item => item.Key == fieldKey && item.Position.HasValue)
            ?? throw RetailException.Invalid("The field is not placed on this model's form.");

        var clear = value.ValueKind == JsonValueKind.Null;
        Guid? targetId = null;
        if (!clear && field.Type == "reference")
        {
            if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var id))
                throw RetailException.Invalid("Select a valid related record.");
            using var check = new SqlCommand("""
                SELECT 1 FROM dbo.CustomModelRecords WITH (HOLDLOCK) WHERE ModelKey=@model AND Id=@id;
                """, connection, tx);
            check.Parameters.Add("@model", SqlDbType.VarChar, 64).Value = field.TargetModelKey!;
            check.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
            if (await check.ExecuteScalarAsync(token) is null) throw RetailException.Invalid("The related record was not found.");
            targetId = id;
        }
        else if (!clear)
            ProductModelEditor.ValidateValue(field.Type, value);

        using var command = new SqlCommand(clear
            ? "DELETE FROM dbo.BuiltInModelValues WHERE ModelKey=@model AND RowKey=@row AND FieldKey=@field;"
            : """
                MERGE dbo.BuiltInModelValues WITH (HOLDLOCK) AS target
                USING (SELECT @model AS ModelKey, @row AS RowKey, @field AS FieldKey) AS source
                ON target.ModelKey=source.ModelKey AND target.RowKey=source.RowKey AND target.FieldKey=source.FieldKey
                WHEN MATCHED THEN UPDATE SET ValueJson=@value, TargetModelKey=@target, TargetRecordId=@targetId
                WHEN NOT MATCHED THEN INSERT (ModelKey,RowKey,FieldKey,ValueJson,TargetModelKey,TargetRecordId)
                    VALUES (@model,@row,@field,@value,@target,@targetId);
                """, connection, tx);
        command.Parameters.Add("@model", SqlDbType.VarChar, 64).Value = model;
        command.Parameters.Add("@row", SqlDbType.Char, 64).Value = rowKey;
        command.Parameters.Add("@field", SqlDbType.VarChar, 64).Value = fieldKey;
        if (!clear)
        {
            command.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = value.GetRawText();
            command.Parameters.Add("@target", SqlDbType.VarChar, 64).Value = (object?)field.TargetModelKey ?? DBNull.Value;
            command.Parameters.Add("@targetId", SqlDbType.UniqueIdentifier).Value = (object?)targetId ?? DBNull.Value;
        }
        await command.ExecuteNonQueryAsync(token);
        await tx.CommitAsync(token);
    }

    internal static async Task AppendAsync(SqlConnection connection, string model, List<BuiltInField> fields,
        List<string> keys, List<Dictionary<string, JsonElement>> rows, CancellationToken token)
    {
        var product = model == "products";
        using (var definitions = new SqlCommand(product
            ? "SELECT FieldKey, Label, FieldType, FormPosition, TargetModelKey FROM dbo.ProductCustomFields ORDER BY FormPosition, FieldKey;"
            : "SELECT FieldKey, Label, FieldType, FormPosition, TargetModelKey FROM dbo.BuiltInModelFields WHERE ModelKey=@model ORDER BY FormPosition, FieldKey;",
            connection))
        {
            definitions.Parameters.Add("@model", SqlDbType.VarChar, 64).Value = model;
            using var reader = await definitions.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                fields.Add(new(BuiltInViewKeys.ExtensionPrefix + reader.GetString(0), reader.GetString(2), true,
                    reader.GetString(1), !product && !reader.IsDBNull(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
        if (rows.Count == 0 || !fields.Any(field => field.Label is not null)) return;

        var identifiers = product ? rows.Select(row => row["Id"].GetGuid().ToString("D")).ToArray() : keys.ToArray();
        var records = identifiers.Select((id, index) => (id, index))
            .ToDictionary(item => item.id, item => rows[item.index], StringComparer.OrdinalIgnoreCase);
        using var values = new SqlCommand(product
            ? """
              SELECT CONVERT(varchar(36), v.ProductId), v.FieldKey, v.ValueJson
              FROM dbo.ProductCustomValues v JOIN OPENJSON(@keys) k ON v.ProductId=TRY_CONVERT(uniqueidentifier, k.[value])
              UNION ALL
              SELECT CONVERT(varchar(36), v.ProductId), v.FieldKey, CONCAT('"', STRING_ESCAPE(ref.Name, 'json'), '"')
              FROM dbo.ProductReferenceValues v JOIN OPENJSON(@keys) k ON v.ProductId=TRY_CONVERT(uniqueidentifier, k.[value])
              JOIN dbo.CustomModelRecords ref ON ref.ModelKey=v.ModelKey AND ref.Id=v.RecordId;
              """
            : """
              SELECT v.RowKey, v.FieldKey, v.ValueJson
              FROM dbo.BuiltInModelValues v JOIN OPENJSON(@keys) k ON v.RowKey=k.[value] COLLATE DATABASE_DEFAULT
              WHERE v.ModelKey=@model;
              """, connection);
        values.Parameters.Add("@keys", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(identifiers);
        values.Parameters.Add("@model", SqlDbType.VarChar, 64).Value = model;
        using var results = await values.ExecuteReaderAsync(token);
        while (await results.ReadAsync(token))
            records[results.GetString(0)][BuiltInViewKeys.ExtensionPrefix + results.GetString(1)] =
                JsonSerializer.Deserialize<JsonElement>(results.GetString(2));
    }
}
