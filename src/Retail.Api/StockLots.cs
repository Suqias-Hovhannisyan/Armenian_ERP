using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapStockLots(WebApplication app)
    {
        var lots = app.MapGroup("/api/inventory/lots").WithMetadata(new InventoryManagement());
        lots.MapGet("/", (RetailStore store, CancellationToken token) => store.ReadStockLotsAsync(token));
        lots.MapGet("/{lotId:guid}/balance", (Guid lotId, RetailStore store, CancellationToken token) =>
            store.ReadStockLotBalanceAsync(lotId, token));
        lots.MapGet("/{lotId:guid}/sales", (Guid lotId, RetailStore store, CancellationToken token) =>
            store.ReadStockLotSalesAsync(lotId, token));
        lots.MapGet("/{lotId:guid}/write-offs", (Guid lotId, RetailStore store, CancellationToken token) =>
            store.ReadStockLotWriteOffsAsync(lotId, token));
        lots.MapPost("/{lotId:guid}/write-offs", async (Guid lotId, StockLotWriteOffRequest request, RetailStore store, CancellationToken token) =>
            Results.Content(await store.WriteOffStockLotAsync(lotId, request, token), "application/json", statusCode: 201));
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

    private async Task<StockLotBalance> ReadStockLotBalanceAsync(Guid lotId, CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT lot.ReceiptMovementId,m.OccurredAtUtc,o.Number,s.Name,lot.ReceivedQuantity,
                COALESCE(sales.Sold,0),COALESCE(sales.Returned,0),COALESCE(loss.Quantity,0),lot.RemainingQuantity,
                COALESCE((SELECT SUM(-rm.QuantityDelta) FROM dbo.SupplierReturns sr JOIN dbo.StockMovements rm ON rm.Id=sr.MovementId WHERE sr.ReceiptId=lot.ReceiptMovementId),0)
            FROM dbo.StockLots lot
            JOIN dbo.StockMovements m ON m.Id=lot.ReceiptMovementId
            LEFT JOIN dbo.PurchaseReceipts receipt ON receipt.MovementId=m.Id
            LEFT JOIN dbo.PurchaseLines line ON line.Id=receipt.LineId
            LEFT JOIN dbo.PurchaseOrders o ON o.Id=line.OrderId
            LEFT JOIN dbo.PurchaseSuppliers s ON s.Id=COALESCE(line.SupplierId,o.SupplierId)
            OUTER APPLY (
                SELECT SUM(Quantity) Sold,SUM(ReturnedQuantity) Returned
                FROM dbo.StockLotSales WHERE LotId=lot.Id
            ) sales
            OUTER APPLY (
                SELECT SUM(-movement.QuantityDelta) Quantity FROM dbo.StockLotWriteOffs w
                JOIN dbo.StockMovements movement ON movement.Id=w.MovementId WHERE w.LotId=lot.Id
            ) loss
            WHERE lot.Id=@lot;
            """, connection);
        AddId(command, "@lot", lotId);
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw RetailException.Missing("Stock lot not found.");
        return new(reader.GetGuid(0),new DateTimeOffset(reader.GetDateTime(1),TimeSpan.Zero),
            reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetDecimal(4), reader.GetDecimal(5), reader.GetDecimal(6), reader.GetDecimal(7), reader.GetDecimal(8), reader.GetDecimal(9));
    }

    private async Task<StockLotSaleRow[]> ReadStockLotSalesAsync(Guid lotId, CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT a.SaleId,COALESCE(l.ReceiptId,a.SaleId),m.OccurredAtUtc,a.Quantity,a.ReturnedQuantity
            FROM dbo.StockLotSales a
            JOIN dbo.StockMovements m ON m.Id=a.SaleId AND m.Kind='sale'
            LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=a.SaleId
            WHERE a.LotId=@lot ORDER BY m.OccurredAtUtc DESC,a.SaleId;
            """, connection);
        AddId(command, "@lot", lotId);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<StockLotSaleRow>();
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), new DateTimeOffset(reader.GetDateTime(2),TimeSpan.Zero),
                reader.GetDecimal(3),reader.GetDecimal(4)));
        return rows.ToArray();
    }

    private async Task<StockLotWriteOffEntry[]> ReadStockLotWriteOffsAsync(Guid lotId, CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT m.Id,m.OccurredAtUtc,-m.QuantityDelta,m.Reason
            FROM dbo.StockLotWriteOffs w JOIN dbo.StockMovements m ON m.Id=w.MovementId
            WHERE w.LotId=@lot ORDER BY m.OccurredAtUtc DESC,m.Id DESC;
            """, connection);
        AddId(command, "@lot", lotId);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<StockLotWriteOffEntry>();
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetGuid(0),new DateTimeOffset(reader.GetDateTime(1),TimeSpan.Zero),
                reader.GetDecimal(2),reader.GetString(3)));
        return rows.ToArray();
    }

    private Task<string> WriteOffStockLotAsync(Guid lotId, StockLotWriteOffRequest request, CancellationToken token)
    {
        ValidateQuantity(request.Quantity);
        var reason = request.Reason?.Trim();
        if (reason is not { Length: > 0 and <= 500 } || request.ExpectedRemaining is < 0 or > MaximumStock ||
            decimal.Round(request.ExpectedRemaining, 3) != request.ExpectedRemaining)
            throw RetailException.Invalid("Provide a reason and a valid expected lot balance.");

        return ExecuteWriteAsync(request.RequestId, new { Operation = "lot-write-off", lotId,
            Quantity = FormatQuantity(request.Quantity), Expected = FormatQuantity(request.ExpectedRemaining), Reason = reason },
            async (connection, transaction) =>
            {
                using var find = new SqlCommand("SELECT ProductId FROM dbo.StockLots WHERE Id=@lot;", connection, transaction);
                AddId(find, "@lot", lotId);
                if (await find.ExecuteScalarAsync(token) is not Guid productId)
                    throw RetailException.Missing("Stock lot not found.");

                var product = await GetProductAsync(connection, transaction, productId, token, forUpdate: true);
                if (product.RequiresMarking || product.Stock < request.Quantity)
                    throw RetailException.Conflict("The product cannot be written off in this quantity.");
                if (product.UnitCode == "UNIT" && request.Quantity != decimal.Truncate(request.Quantity))
                    throw RetailException.Invalid("Enter a whole number for this product.");

                using var update = new SqlCommand("""
                    UPDATE dbo.StockLots SET RemainingQuantity=RemainingQuantity-@quantity
                    OUTPUT INSERTED.RemainingQuantity
                    WHERE Id=@lot AND RemainingQuantity=@expected AND RemainingQuantity>=@quantity;
                    """, connection, transaction);
                AddId(update, "@lot", lotId);
                AddQuantity(update, "@quantity", request.Quantity);
                AddQuantity(update, "@expected", request.ExpectedRemaining);
                if (await update.ExecuteScalarAsync(token) is not decimal remaining)
                    throw RetailException.Conflict("The lot balance changed or is insufficient. Reload the list.");

                var movementId = Guid.NewGuid();
                var stock = product.Stock - request.Quantity;
                await SetStockAsync(connection, transaction, productId, stock, token);
                await AddMovementAsync(connection, transaction, movementId, productId, null, "writeoff",
                    -request.Quantity, null, null, token, reason);
                using var link = new SqlCommand("""
                    INSERT dbo.StockLotWriteOffs(MovementId,LotId) VALUES (@movement,@lot);
                    """, connection, transaction);
                AddId(link, "@movement", movementId);
                AddId(link, "@lot", lotId);
                await link.ExecuteNonQueryAsync(token);
                return new StockLotWriteOff(movementId, lotId, productId, request.Quantity,
                    request.ExpectedRemaining, remaining, stock, reason);
            }, token);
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
