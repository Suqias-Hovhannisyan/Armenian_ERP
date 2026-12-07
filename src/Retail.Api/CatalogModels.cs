using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record ModelMenuSettings([property: System.Text.Json.Serialization.JsonRequired] bool ShowInMenu);
internal sealed record NewCatalogModel(string? Key, string? Label, string? LabelEn, string? LabelRu);
internal sealed record ModelLabelSettings(string? LabelEn, string? LabelRu);


internal sealed class CatalogModels(string connectionString)
{
    public static void MapEndpoints(WebApplication app, string connectionString)
    {
        var catalog = new CatalogModels(connectionString);
        var models = app.MapGroup("/api/model-editor/models");
        models.AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.Items[typeof(RetailRole)] is not RetailRole.Admin)
                throw new RetailException(403, "An administrator is required to manage models and records.");

            return await next(context);
        });

        models.MapGet("/", (CancellationToken token) => catalog.ListModelsAsync(token));
        models.MapPut("/{key}/menu", async (string key, ModelMenuSettings input, CancellationToken token) =>
        {
            await catalog.SetMenuAsync(key, input.ShowInMenu, token);
            return Results.NoContent();
        });
        models.MapPut("/{key}/translations", async (string key, ModelLabelSettings input, CancellationToken token) =>
        {
            await catalog.SetTranslationsAsync(key, input, token);
            return Results.NoContent();
        });
        models.MapPost("/", async (NewCatalogModel request, CancellationToken token) =>
            Results.Json(await catalog.CreateModelAsync(request, token), statusCode: 201));
        models.MapGet("/{key}/records", (string key, CancellationToken token) => catalog.ListRecordsAsync(key, token));
        new CustomModelForms(connectionString).MapEndpoints(models);
    }

    private async Task<List<ConfigurableModel>> ListModelsAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("SELECT ModelKey, Label, ShowInMenu, LabelEn, LabelRu FROM dbo.CustomModels ORDER BY Label, ModelKey;", connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var models = new List<ConfigurableModel>();
        while (await reader.ReadAsync(token))
            models.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        return models;
    }

    private async Task SetMenuAsync(string key, bool show, CancellationToken token)
    {
        key = ValidateKey(key);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("UPDATE dbo.CustomModels SET ShowInMenu=@show WHERE ModelKey=@key;", connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        command.Parameters.Add("@show", SqlDbType.Bit).Value = show;
        if (await command.ExecuteNonQueryAsync(token) == 0)
            throw RetailException.Missing("Model was not found.");
    }

    private static string? OptionalLabel(string? label) =>
        string.IsNullOrWhiteSpace(label) ? null : ValidateName(label);

    private async Task SetTranslationsAsync(string key, ModelLabelSettings input, CancellationToken token)
    {
        key = ValidateKey(key);
        var labelEn = OptionalLabel(input.LabelEn);
        var labelRu = OptionalLabel(input.LabelRu);
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand(
            "UPDATE dbo.CustomModels SET LabelEn=@en, LabelRu=@ru WHERE ModelKey=@key;", connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        command.Parameters.Add("@en", SqlDbType.NVarChar, 200).Value = (object?)labelEn ?? DBNull.Value;
        command.Parameters.Add("@ru", SqlDbType.NVarChar, 200).Value = (object?)labelRu ?? DBNull.Value;
        if (await command.ExecuteNonQueryAsync(token) == 0)
            throw RetailException.Missing("Model was not found.");
    }

    private async Task<ConfigurableModel> CreateModelAsync(NewCatalogModel request, CancellationToken token)
    {
        var model = new ConfigurableModel(ValidateKey(request.Key), ValidateName(request.Label),
            LabelEn: OptionalLabel(request.LabelEn), LabelRu: OptionalLabel(request.LabelRu));
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("INSERT INTO dbo.CustomModels(ModelKey, Label, LabelEn, LabelRu) VALUES (@key, @label, @en, @ru);", connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = model.Key;
        command.Parameters.Add("@label", SqlDbType.NVarChar, 200).Value = model.Label;
        command.Parameters.Add("@en", SqlDbType.NVarChar, 200).Value = (object?)model.LabelEn ?? DBNull.Value;
        command.Parameters.Add("@ru", SqlDbType.NVarChar, 200).Value = (object?)model.LabelRu ?? DBNull.Value;
        await InsertAsync(command, "This model key is already in use.", token);
        return model;
    }

    private async Task<List<ModelRecord>> ListRecordsAsync(string key, CancellationToken token)
    {
        key = ValidateKey(key);
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT ModelKey FROM dbo.CustomModels WHERE ModelKey = @key;
            SELECT Id, Name FROM dbo.CustomModelRecords WHERE ModelKey = @key ORDER BY Name, Id;
            """, connection);
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw RetailException.Missing("Model was not found.");

        await reader.NextResultAsync(token);
        var records = new List<ModelRecord>();
        while (await reader.ReadAsync(token))
            records.Add(new(reader.GetGuid(0), reader.GetString(1)));
        return records;
    }

    private static async Task<int> InsertAsync(SqlCommand command, string duplicateMessage, CancellationToken token)
    {
        try
        {
            return await command.ExecuteNonQueryAsync(token);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw RetailException.Conflict(duplicateMessage);
        }
    }

    internal static string ValidateKey(string? key)
    {
        if (key is null || key == "products" || !Regex.IsMatch(key, @"\A[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant))
            throw RetailException.Invalid("Use a new model key starting with a lowercase letter, followed by up to 63 lowercase letters, digits or underscores.");
        return key;
    }

    internal static string ValidateName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200)
            throw RetailException.Invalid("Provide a name of 1–200 characters.");
        return name;
    }
}
