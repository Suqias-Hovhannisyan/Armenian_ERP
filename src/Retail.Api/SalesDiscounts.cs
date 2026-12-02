using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record BulkDiscountInput(Guid[]? ProductIds, Guid DiscountId);
internal sealed record DiscountInput(string? Name, decimal Percent);
internal sealed record SalesDiscount(Guid Id, string Name, decimal Percent);

internal sealed partial class RetailStore
{
    internal static void MapDiscounts(WebApplication app)
    {
        var catalog = app.MapGroup("/api/catalog/discounts").WithMetadata(new InventoryManagement());
        catalog.MapGet("", (RetailStore store, CancellationToken token) => store.ListDiscountsAsync(token));
        catalog.MapPost("", async (DiscountInput input, RetailStore store, CancellationToken token) =>
        {
            var discount = await store.SaveDiscountAsync(null, input, token);
            return Results.Created($"/api/catalog/discounts/{discount.Id}", discount);
        });
        catalog.MapPut("/{id:guid}", (Guid id, DiscountInput input, RetailStore store, CancellationToken token) =>
            store.SaveDiscountAsync(id, input, token));
        catalog.MapDelete("/{id:guid}", async (Guid id, RetailStore store, CancellationToken token) =>
        {
            await store.ChangeDiscountAsync("DELETE FROM dbo.SalesDiscounts WHERE Id=@id", id, null, token);
            return Results.NoContent();
        });
        app.MapPut("/api/products/discount", async (BulkDiscountInput input, RetailStore store, CancellationToken token) =>
        {
            await store.AssignDiscountsAsync(input, token);
            return Results.NoContent();
        }).WithMetadata(new InventoryManagement());
        app.MapPut("/api/products/{id:guid}/discount", async (Guid id, DiscountAssignment input, RetailStore store, CancellationToken token) =>
        {
            await store.ChangeDiscountAsync("UPDATE dbo.Products SET DiscountId=@discount WHERE Id=@id", id, input, token);
            return Results.NoContent();
        }).WithMetadata(new InventoryManagement());
    }

    private async Task AssignDiscountsAsync(BulkDiscountInput input, CancellationToken token)
    {
        if (input.ProductIds is not { Length: > 0 } ids || ids.Contains(Guid.Empty) || input.DiscountId == Guid.Empty)
            throw RetailException.Invalid("Select products and a discount.");
        var uniqueIds = ids.Distinct().ToArray();
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var transaction = connection.BeginTransaction();
        using var cmd = new SqlCommand("""
            UPDATE p SET DiscountId = @discount
            FROM dbo.Products p
            JOIN OPENJSON(@ids) WITH (Id uniqueidentifier '$') selected ON selected.Id = p.Id;
            """, connection, transaction);
        AddId(cmd, "@discount", input.DiscountId);
        cmd.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(uniqueIds);
        try
        {
            if (await cmd.ExecuteNonQueryAsync(token) != uniqueIds.Length)
                throw RetailException.Conflict("One or more selected products no longer exist.");
            await transaction.CommitAsync(token);
        }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw RetailException.Conflict("Discount no longer exists.");
        }
    }

    private async Task<List<SalesDiscount>> ListDiscountsAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var cmd = new SqlCommand("SELECT Id, Name, PercentOff FROM dbo.SalesDiscounts ORDER BY Name", connection);
        using var reader = await cmd.ExecuteReaderAsync(token);
        var items = new List<SalesDiscount>();
        while (await reader.ReadAsync(token))
            items.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetDecimal(2)));
        return items;
    }

    private async Task<SalesDiscount> SaveDiscountAsync(Guid? existing, DiscountInput input, CancellationToken token)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || input.Percent is <= 0 or > 100 || decimal.Round(input.Percent, 2) != input.Percent)
            throw RetailException.Invalid("Enter a name and a discount above zero and up to 100 percent, with at most two decimal places.");
        var id = existing ?? Guid.NewGuid();
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var cmd = new SqlCommand(existing.HasValue
            ? "UPDATE dbo.SalesDiscounts SET Name=@name, PercentOff=@percent WHERE Id=@id"
            : "INSERT INTO dbo.SalesDiscounts(Id, Name, PercentOff) VALUES (@id,@name,@percent)", connection);
        AddId(cmd, "@id", id);
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = name;
        cmd.Parameters.AddWithValue("@percent", input.Percent);
        try
        {
            if (await cmd.ExecuteNonQueryAsync(token) == 0) throw RetailException.Missing("Discount not found.");
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw RetailException.Conflict("A discount with this name already exists.");
        }
        return new(id, name, input.Percent);
    }

    private async Task ChangeDiscountAsync(string sql, Guid id, DiscountAssignment? assignment, CancellationToken token)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        using var cmd = new SqlCommand(sql, connection);
        AddId(cmd, "@id", id);
        if (assignment is not null)
            cmd.Parameters.Add("@discount", SqlDbType.UniqueIdentifier).Value = (object?)assignment.Id ?? DBNull.Value;
        try
        {
            if (await cmd.ExecuteNonQueryAsync(token) == 0) throw RetailException.Missing("Record not found.");
        }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw RetailException.Conflict(assignment is null ? "Discount is assigned to products." : "Discount no longer exists.");
        }
    }
}
