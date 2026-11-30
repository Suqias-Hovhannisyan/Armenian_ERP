using System.Data;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record CategoryInput(string? Name);
internal sealed record UnitInput(string? Name, string? Code);
internal sealed record ClassificationInput([property: JsonRequired] Guid? CategoryId, [property: JsonRequired] Guid? UnitId);
internal sealed record ProductCategory(Guid Id, string Name);
internal sealed record ProductUnit(Guid Id, string Name, string Code);

internal sealed class ProductClassifications(string connectionString)
{
    internal static readonly Guid DefaultUnit = new("00000000-0000-0000-0000-000000000001");

    public static void MapEndpoints(WebApplication app, string connectionString)
    {
        var service = new ProductClassifications(connectionString);
        app.MapGet("/api/catalog/classifications", service.ListAsync);
        app.MapPost("/api/catalog/categories", service.CreateCategoryAsync).WithMetadata(new InventoryManagement());
        app.MapPost("/api/catalog/units", service.CreateUnitAsync).WithMetadata(new InventoryManagement());
        app.MapPut("/api/products/{id:guid}/classification", service.UpdateProductAsync).WithMetadata(new InventoryManagement());
    }

    private async Task<IResult> ListAsync(CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("""
            SELECT Id, Name FROM dbo.ProductCategories ORDER BY Name;
            SELECT Id, Name, Code FROM dbo.ProductUnits ORDER BY Name;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var categories = new List<ProductCategory>();
        while (await reader.ReadAsync(token))
            categories.Add(new(reader.GetGuid(0), reader.GetString(1)));
        await reader.NextResultAsync(token);
        var units = new List<ProductUnit>();
        while (await reader.ReadAsync(token))
            units.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        return Results.Ok(new { categories, units });
    }

    private async Task<IResult> CreateCategoryAsync(CategoryInput input, CancellationToken token)
    {
        var category = new ProductCategory(Guid.NewGuid(), ValidateName(input.Name));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("INSERT INTO dbo.ProductCategories (Id, Name) VALUES (@id, @name);", connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = category.Id;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = category.Name;
        await InsertAsync(command, token);
        return Results.Json(category, statusCode: 201);
    }

    private async Task<IResult> CreateUnitAsync(UnitInput input, CancellationToken token)
    {
        var code = input.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code) || code.Length > 16 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw RetailException.Invalid("Use 1–16 letters, digits, hyphens or underscores for the unit code.");
        var unit = new ProductUnit(Guid.NewGuid(), ValidateName(input.Name), code);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("INSERT INTO dbo.ProductUnits (Id, Name, Code) VALUES (@id, @name, @code);", connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = unit.Id;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = unit.Name;
        command.Parameters.Add("@code", SqlDbType.VarChar, 16).Value = unit.Code;
        await InsertAsync(command, token);
        return Results.Json(unit, statusCode: 201);
    }

    private static string ValidateName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
            throw RetailException.Invalid("Provide a name of 1–100 characters.");
        return name;
    }

    private static async Task InsertAsync(SqlCommand command, CancellationToken token)
    {
        try { await command.ExecuteNonQueryAsync(token); }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw RetailException.Conflict("This name or code is already in use.");
        }
    }

    private async Task<IResult> UpdateProductAsync(Guid id, ClassificationInput input, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("""
            UPDATE dbo.Products SET CategoryId = @categoryId, UnitId = @unitId WHERE Id = @id;
            """, connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        Bind(command, input.CategoryId, input.UnitId);
        if (await ExecuteClassificationWriteAsync(command, token) == 0)
            throw RetailException.Missing("Product not found.");
        return Results.NoContent();
    }

    internal static void Bind(SqlCommand command, Guid? categoryId, Guid? unitId)
    {
        command.Parameters.Add("@categoryId", SqlDbType.UniqueIdentifier).Value = (object?)categoryId ?? DBNull.Value;
        command.Parameters.Add("@unitId", SqlDbType.UniqueIdentifier).Value = unitId ?? DefaultUnit;
    }

    internal static async Task<int> ExecuteClassificationWriteAsync(SqlCommand command, CancellationToken token)
    {
        try { return await command.ExecuteNonQueryAsync(token); }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw RetailException.Invalid("Unknown unit or category.");
        }
    }
}
