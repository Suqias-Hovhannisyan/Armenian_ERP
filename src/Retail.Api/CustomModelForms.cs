using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record NewCustomField(string? Key, string? Label, string? TypeKey, int? Position, string? TargetModelKey);
internal sealed record CustomFieldPlacement([property: JsonRequired] int? Position);
internal sealed record SaveCustomRecord(string? Name, Dictionary<string, JsonElement>? Values);

internal sealed class CustomModelForms(string connectionString, bool builtIn = false)
{
    public void MapEndpoints(RouteGroupBuilder models)
    {
        MapFieldEndpoints(models);
        models.MapGet("/{key}/entries", ListEntriesAsync);
        models.MapPost("/{key}/records", async (string key, SaveCustomRecord request, CancellationToken token) =>
        {
            var saved = await SaveAsync(key, null, request, token);
            return Results.Json(new ModelRecord(saved.Id, saved.Name), statusCode: 201);
        });
        models.MapDelete("/{key}/records/{id:guid}", async (string key, Guid id, CancellationToken token) =>
        {
            await DeleteAsync(key, id, token);
            return Results.NoContent();
        });
        models.MapPut("/{key}/records/{id:guid}", (string key, Guid id, SaveCustomRecord request, CancellationToken token) =>
            SaveAsync(key, id, request, token));
    }

    private string FieldsTable => builtIn ? "dbo.BuiltInModelFields" : "dbo.CustomModelFields";

    internal void MapFieldEndpoints(RouteGroupBuilder models)
    {
        models.MapGet("/{key}/fields", ListFieldsAsync);
        models.MapPost("/{key}/fields", async (string key, NewCustomField request, CancellationToken token) =>
            Results.Json(await CreateFieldAsync(key, request, token), statusCode: 201));
        models.MapPut("/{key}/fields/{fieldKey}/placement", async (
            string key, string fieldKey, CustomFieldPlacement request, CancellationToken token) =>
        {
            await SetPlacementAsync(key, fieldKey, request.Position, token);
            return Results.NoContent();
        });

    }

    private async Task<CustomModelField[]> ListFieldsAsync(string key, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await RequireFieldOwnerAsync(connection, key, token);
        return await ReadFieldsAsync(connection, null, key, token);
    }

    private async Task<CustomModelField> CreateFieldAsync(string key, NewCustomField request, CancellationToken token)
    {
        if (!ModelFieldTypes.ValidKey(request.Key) || request.Key is "id" or "name" ||
            !ModelFieldTypes.ValidKey(request.TypeKey))
            throw RetailException.Invalid("Provide a valid new field key and field type.");
        var label = CatalogModels.ValidateName(request.Label);
        ValidatePosition(request.Position);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await RequireFieldOwnerAsync(connection, key, token);
        var type = ModelFieldTypes.BuiltIn.FirstOrDefault(item => item.Key == request.TypeKey)?.BaseType;
        if (type is null)
        {
            using var lookup = new SqlCommand("SELECT BaseType FROM dbo.ModelFieldTypes WHERE TypeKey=@type;", connection);
            lookup.Parameters.Add("@type", SqlDbType.VarChar, 64).Value = request.TypeKey!;
            type = await lookup.ExecuteScalarAsync(token) as string ?? throw RetailException.Invalid("Field type not found.");
        }

        if (type == "reference")
        {
            if (request.TargetModelKey is null) throw RetailException.Invalid("Select a target model.");
            await RequireModelAsync(connection, null, request.TargetModelKey, token);
        }
        else if (request.TargetModelKey is not null)
            throw RetailException.Invalid("Only a reference can specify a target model.");

        using var command = new SqlCommand($"""
            INSERT {FieldsTable}(ModelKey, FieldKey, Label, FieldType, TypeKey, FormPosition, TargetModelKey)
            VALUES (@model, @field, @label, @type, @typeKey, @position, @target);
            """, connection);
        BindModel(command, key);
        command.Parameters.Add("@field", SqlDbType.VarChar, 64).Value = request.Key!;
        command.Parameters.Add("@label", SqlDbType.NVarChar, 200).Value = label;
        command.Parameters.Add("@type", SqlDbType.VarChar, 12).Value = type;
        command.Parameters.Add("@typeKey", SqlDbType.VarChar, 64).Value = request.TypeKey!;
        command.Parameters.Add("@position", SqlDbType.Int).Value = (object?)request.Position ?? DBNull.Value;
        command.Parameters.Add("@target", SqlDbType.VarChar, 64).Value = (object?)request.TargetModelKey ?? DBNull.Value;
        try { await command.ExecuteNonQueryAsync(token); }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw RetailException.Conflict("This field key is already used in this model.");
        }
        return new CustomModelField(request.Key!, label, type, request.TypeKey!, request.Position, request.TargetModelKey);
    }

    private async Task SetPlacementAsync(string key, string fieldKey, int? position, CancellationToken token)
    {
        CatalogModels.ValidateKey(key);
        if (!ModelFieldTypes.ValidKey(fieldKey)) throw RetailException.Invalid("Invalid field key.");
        ValidatePosition(position);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand($"""
            UPDATE {FieldsTable} SET FormPosition=@position WHERE ModelKey=@model AND FieldKey=@field;
            """, connection);
        BindModel(command, key);
        command.Parameters.Add("@field", SqlDbType.VarChar, 64).Value = fieldKey;
        command.Parameters.Add("@position", SqlDbType.Int).Value = (object?)position ?? DBNull.Value;
        if (await command.ExecuteNonQueryAsync(token) != 1) throw RetailException.Missing("Field was not found.");
    }

    private async Task<CustomModelEntry[]> ListEntriesAsync(string key, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await RequireFieldOwnerAsync(connection, key, token);
        using var command = new SqlCommand("""
            SELECT Id, Name, FieldValues FROM dbo.CustomModelRecords WHERE ModelKey=@model ORDER BY Name, Id;
            """, connection);
        BindModel(command, key);
        using var reader = await command.ExecuteReaderAsync(token);
        var entries = new List<CustomModelEntry>();
        while (await reader.ReadAsync(token))
            entries.Add(new(reader.GetGuid(0), reader.GetString(1), ParseValues(reader.GetString(2))));
        return [.. entries];
    }

    private async Task<CustomModelEntry> SaveAsync(string key, Guid? id, SaveCustomRecord request, CancellationToken token)
    {
        var name = CatalogModels.ValidateName(request.Name);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(token);
        await RequireModelAsync(connection, tx, key, token);
        var recordId = id ?? Guid.NewGuid();
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (id.HasValue)
        {
            using var read = new SqlCommand("""
                SELECT FieldValues FROM dbo.CustomModelRecords WITH (UPDLOCK)
                WHERE ModelKey=@model AND Id=@id;
                """, connection, tx);
            BindModel(read, key);
            read.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = recordId;
            if (await read.ExecuteScalarAsync(token) is not string existing) throw RetailException.Missing("Record was not found.");
            values = ParseValues(existing);
        }

        if (request.Values is { Count: > 0 } input)
        {
            var fields = (await ReadFieldsAsync(connection, tx, key, token))
                .Where(field => field.Position.HasValue).ToDictionary(field => field.Key, StringComparer.Ordinal);
            foreach (var (fieldKey, value) in input)
            {
                if (!fields.TryGetValue(fieldKey, out var field))
                    throw RetailException.Invalid("The field is not placed on this model's form.");

                if (value.ValueKind == JsonValueKind.Null)
                {
                    values.Remove(fieldKey);
                    continue;
                }
                if (field.Type == "reference")
                {
                    if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var targetId))
                        throw RetailException.Invalid("Select a valid related record.");
                    using var check = new SqlCommand("SELECT 1 FROM dbo.CustomModelRecords WITH (HOLDLOCK) WHERE ModelKey=@model AND Id=@id;", connection, tx);
                    BindModel(check, field.TargetModelKey!);
                    check.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = targetId;
                    if (await check.ExecuteScalarAsync(token) is null)
                        throw RetailException.Invalid("The related record does not belong to the selected model.");
                }
                else
                    ProductModelEditor.ValidateValue(field.Type, value);

                values[fieldKey] = value;
            }
        }

        using var command = new SqlCommand(id.HasValue
            ? "UPDATE dbo.CustomModelRecords SET Name=@name, FieldValues=@values WHERE ModelKey=@model AND Id=@id;"
            : "INSERT dbo.CustomModelRecords(ModelKey,Id,Name,FieldValues) VALUES (@model,@id,@name,@values);", connection, tx);
        BindModel(command, key);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = recordId;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = name;
        command.Parameters.Add("@values", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(values);
        try { await command.ExecuteNonQueryAsync(token); }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw RetailException.Conflict("This record name is already in use in this model.");
        }
        await tx.CommitAsync(token);
        return new CustomModelEntry(recordId, name, values);
    }

    private async Task DeleteAsync(string key, Guid id, CancellationToken token)
    {
        CatalogModels.ValidateKey(key);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(token);

        // Hold the target lock until deletion commits; reference saves hold a shared lock on the target.
        using var command = new SqlCommand("""
            SELECT 1 FROM dbo.CustomModelRecords WITH (XLOCK, HOLDLOCK) WHERE ModelKey=@model AND Id=@id;
            """, connection, tx);
        BindModel(command, key);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        if (await command.ExecuteScalarAsync(token) is null)
            throw RetailException.Missing("Record was not found.");

        command.CommandText = """
            SELECT TOP (1) 1
            FROM dbo.CustomModelRecords AS source
            JOIN dbo.CustomModelFields AS field ON field.ModelKey=source.ModelKey AND field.TargetModelKey=@model
            CROSS APPLY OPENJSON(source.FieldValues) AS value
            WHERE (source.ModelKey<>@model OR source.Id<>@id)
                AND value.[key] COLLATE DATABASE_DEFAULT=field.FieldKey
                AND TRY_CONVERT(uniqueidentifier, value.[value])=@id;
            """;
        if (await command.ExecuteScalarAsync(token) is not null)
            throw RetailException.Conflict("This record is used by another record.");

        command.CommandText = "DELETE FROM dbo.CustomModelRecords WHERE ModelKey=@model AND Id=@id;";
        try { await command.ExecuteNonQueryAsync(token); }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw RetailException.Conflict("This record is used by a product.");
        }
        await tx.CommitAsync(token);
    }

    private static Dictionary<string, JsonElement> ParseValues(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? [];

    internal async Task<CustomModelField[]> ReadFieldsAsync(SqlConnection connection, SqlTransaction? tx, string key, CancellationToken token)
    {
        using var command = new SqlCommand($"""
            SELECT FieldKey, Label, FieldType, TypeKey, FormPosition, TargetModelKey
            FROM {FieldsTable} WHERE ModelKey=@model
            ORDER BY CASE WHEN FormPosition IS NULL THEN 1 ELSE 0 END, FormPosition, FieldKey;
            """, connection, tx);
        BindModel(command, key);
        using var reader = await command.ExecuteReaderAsync(token);
        var fields = new List<CustomModelField>();
        while (await reader.ReadAsync(token))
            fields.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        return [.. fields];
    }

    private async Task RequireFieldOwnerAsync(SqlConnection connection, string key, CancellationToken token)
    {
        if (builtIn) BuiltInModels.RequireExtensionModel(key);
        else await RequireModelAsync(connection, null, key, token);
    }

    private static async Task RequireModelAsync(SqlConnection connection, SqlTransaction? tx, string key, CancellationToken token)
    {
        CatalogModels.ValidateKey(key);
        using var command = new SqlCommand("SELECT 1 FROM dbo.CustomModels WHERE ModelKey=@model;", connection, tx);
        BindModel(command, key);
        if (await command.ExecuteScalarAsync(token) is null) throw RetailException.Missing("Model was not found.");
    }

    private static void ValidatePosition(int? position)
    {
        if (position is < 0 or > 10000) throw RetailException.Invalid("Form position must be between 0 and 10000.");
    }

    private static void BindModel(SqlCommand command, string key) =>
        command.Parameters.Add("@model", SqlDbType.VarChar, 64).Value = key;
}
