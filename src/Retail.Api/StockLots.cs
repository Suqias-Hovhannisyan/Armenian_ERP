using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapStockLots(WebApplication app)
    {
        app.MapGet("/api/inventory/lots", (RetailStore store, CancellationToken token) => store.ReadStockLotsAsync(token))
            .WithMetadata(new InventoryManagement());
    }

    private async Task<StockLotRow[]> ReadStockLotsAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT lot.Id,p.Name,p.Sku,lot.LotCode,lot.ExpiryDate,lot.ReceivedQuantity,lot.RemainingQuantity
            FROM dbo.StockLots lot JOIN dbo.Products p ON p.Id=lot.ProductId
            ORDER BY lot.ExpiryDate,p.Name,lot.Id;
            """, connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<StockLotRow>();
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),
                DateOnly.FromDateTime(reader.GetDateTime(4)),reader.GetDecimal(5),reader.GetDecimal(6)));
        return rows.ToArray();
    }

    // All writes below run under the product update lock in the calling transaction.
    private static async Task<bool> HasStockLotsAsync(SqlConnection connection, SqlTransaction transaction, Guid productId, CancellationToken token)
    {
        using var command = new SqlCommand("""
            SELECT TOP (1) 1 FROM dbo.StockLots WHERE ProductId=@product;
            """, connection, transaction);
        AddId(command,"@product",productId);
        return await command.ExecuteScalarAsync(token) is not null;
    }

    private static async Task ReceiveLotAsync(SqlConnection connection, SqlTransaction transaction, Product product,
        StockMovement receipt, string? lotCode, DateOnly? expiry, CancellationToken token)
    {
        var tracked = await HasStockLotsAsync(connection, transaction, product.Id, token);
        if (lotCode is null && expiry is null)
        {
            if (tracked) throw RetailException.Invalid("Enter the lot code and expiry date for this product.");
            return;
        }

        if (lotCode is not { Length: > 0 and <= 64 } || expiry is null || expiry == DateOnly.MinValue || product.RequiresMarking)
            throw RetailException.Invalid("Enter a lot code and expiry date for an unmarked product.");

        if (!tracked)
        {
            using var prior = new SqlCommand("""
                SELECT TOP (1) 1 FROM dbo.Sales WHERE ProductId=@product AND ReturnedQuantity<Quantity;
                """, connection, transaction);
            AddId(prior,"@product",product.Id);
            if (product.Stock != 0 || await prior.ExecuteScalarAsync(token) is not null)
                throw RetailException.Conflict("Start lot tracking on a product with zero stock and no outstanding returns.");
        }
        using var command = new SqlCommand("""
            INSERT dbo.StockLots(Id,ProductId,ReceiptMovementId,LotCode,ExpiryDate,ReceivedQuantity,RemainingQuantity)
            VALUES (@id,@product,@receipt,@lot,@expiry,@quantity,@quantity);
            """, connection, transaction);
        AddId(command,"@id",Guid.NewGuid());
        AddId(command,"@product",product.Id);
        AddId(command,"@receipt",receipt.Id);
        command.Parameters.Add("@lot",SqlDbType.NVarChar,64).Value = lotCode;
        command.Parameters.Add("@expiry",SqlDbType.Date).Value = expiry.Value.ToDateTime(TimeOnly.MinValue);
        AddQuantity(command,"@quantity",receipt.Quantity);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task AllocateStockLotsAsync(SqlConnection connection, SqlTransaction transaction,
        Guid productId, Guid saleId, decimal quantity, CancellationToken token)
    {
        if (!await HasStockLotsAsync(connection, transaction, productId, token)) return;
        using var query = new SqlCommand("""
            SELECT Id,RemainingQuantity FROM dbo.StockLots
            WHERE ProductId=@product AND RemainingQuantity>0
              AND ExpiryDate>=CONVERT(date,DATEADD(hour,4,SYSUTCDATETIME()))
            ORDER BY ExpiryDate,Id;
            """, connection, transaction);
        AddId(query,"@product",productId);
        var lots = await ReadLotsAsync(query, token);
        if (lots.Sum(lot => lot.Quantity) < quantity)
            throw RetailException.Conflict("Not enough unexpired stock for this sale.");
        using var write = new SqlCommand("""
            UPDATE dbo.StockLots SET RemainingQuantity=RemainingQuantity-@quantity WHERE Id=@lot;
            INSERT dbo.StockLotSales(SaleId,LotId,AllocationNumber,Quantity) VALUES (@sale,@lot,@number,@quantity);
            """, connection, transaction);
        AddId(write,"@sale",saleId);
        var number = write.Parameters.Add("@number",SqlDbType.Int);
        var sequence = 0;
        await ApplyLotQuantitiesAsync(write,lots,quantity,token,() => number.Value = ++sequence);
    }

    private static async Task RestoreStockLotsAsync(SqlConnection connection, SqlTransaction transaction,
        Guid productId, Guid saleId, decimal quantity, CancellationToken token)
    {
        if (!await HasStockLotsAsync(connection, transaction, productId, token)) return;
        using var query = new SqlCommand("""
            SELECT LotId,Quantity-ReturnedQuantity FROM dbo.StockLotSales
            WHERE SaleId=@sale AND Quantity>ReturnedQuantity ORDER BY AllocationNumber;
            """, connection, transaction);
        AddId(query,"@sale",saleId);
        var lots = await ReadLotsAsync(query, token);
        if (lots.Sum(lot => lot.Quantity) < quantity)
            throw RetailException.Conflict("The return exceeds the original lot allocations.");
        using var write = new SqlCommand("""
            UPDATE dbo.StockLotSales SET ReturnedQuantity=ReturnedQuantity+@quantity WHERE SaleId=@sale AND LotId=@lot;
            UPDATE dbo.StockLots SET RemainingQuantity=RemainingQuantity+@quantity WHERE Id=@lot;
            """, connection, transaction);
        AddId(write,"@sale",saleId);
        await ApplyLotQuantitiesAsync(write,lots,quantity,token);
    }

    private static async Task<List<(Guid Id, decimal Quantity)>> ReadLotsAsync(SqlCommand command, CancellationToken token)
    {
        using var reader = await command.ExecuteReaderAsync(token);
        var lots = new List<(Guid,decimal)>();
        while (await reader.ReadAsync(token)) lots.Add((reader.GetGuid(0),reader.GetDecimal(1)));
        return lots;
    }

    private static async Task ApplyLotQuantitiesAsync(SqlCommand command, List<(Guid Id, decimal Quantity)> lots,
        decimal remaining, CancellationToken token, Action? beforeWrite = null)
    {
        var lotId = command.Parameters.Add("@lot",SqlDbType.UniqueIdentifier);
        AddQuantity(command,"@quantity",0);
        foreach (var lot in lots)
        {
            if (remaining == 0) break;
            var quantity = Math.Min(remaining,lot.Quantity);
            lotId.Value = lot.Id;
            command.Parameters["@quantity"].Value = quantity;
            beforeWrite?.Invoke();
            await command.ExecuteNonQueryAsync(token);
            remaining -= quantity;
        }
    }
}
