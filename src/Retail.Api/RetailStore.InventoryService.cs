using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal sealed class InventoryService(RetailStore store)
    {
        public async Task<ProductStock> GetStockAsync(Guid productId, CancellationToken token)
        {
            await using var connection = new SqlConnection(store.ConnectionString);
            await connection.OpenAsync(token);
            var product = await GetProductAsync(connection, null, productId, token);
            return new ProductStock(product.Id, product.Stock);
        }

        public Task<string> AdjustAsync(StockAdjustmentRequest request, CancellationToken token)
        {
            var reason = request.Reason?.Trim();
            if (request.Kind is not ("count" or "writeoff") || reason is not { Length: > 0 and <= 500 } ||
                request.ExpectedStock is < 0 or > MaximumStock || request.Quantity is < 0 or > MaximumStock ||
                decimal.Round(request.Quantity, 3) != request.Quantity ||
                decimal.Round(request.ExpectedStock, 3) != request.ExpectedStock ||
                (request.Kind == "writeoff" && request.Quantity == 0))
                throw RetailException.Invalid("Provide a valid stock adjustment and reason.");

            return store.ExecuteWriteAsync(request.RequestId, new { Operation = "adjust-stock", request.ProductId,
                request.Kind, ExpectedStock = FormatQuantity(request.ExpectedStock),
                Quantity = FormatQuantity(request.Quantity), Reason = reason }, async (connection, transaction) =>
            {
                var product = await GetProductAsync(connection, transaction, request.ProductId, token, forUpdate: true);
                if (await HasStockLotsAsync(connection, transaction, product.Id, token))
                    throw RetailException.Conflict("This product requires a lot-specific stock adjustment.");
                if (product.RequiresMarking)
                    throw RetailException.Conflict("Marked products require individual code reconciliation.");
                if (product.Stock != request.ExpectedStock)
                    throw RetailException.Conflict("Stock changed. Reload and verify the count.");
                var stock = request.Kind == "count" ? request.Quantity : product.Stock - request.Quantity;
                if (stock < 0) throw RetailException.Conflict("The write-off exceeds available stock.");
                if (product.UnitCode == "UNIT" && stock != decimal.Truncate(stock))
                    throw RetailException.Invalid("Enter a whole number for this product.");
                var delta = stock - product.Stock;
                var adjustment = new StockAdjustment(Guid.NewGuid(), product.Id, request.Kind, product.Stock, stock, delta, reason);
                if (delta != 0)
                {
                    await SetStockAsync(connection, transaction, product.Id, stock, token);
                    await AddMovementAsync(connection, transaction, adjustment.Id, product.Id, null,
                        request.Kind, delta, null, null, token, reason);
                }

                return adjustment;
            }, token);
        }

        public Task<string> ReceiveAsync(StockRequest request, CancellationToken token, Guid? purchaseLineId = null, decimal? openingUnitCost = null)
        {
            ValidateQuantity(request.Quantity);
            var codes = MarkingLedger.Parse(request.MarkingCodes);
            var lotCode = request.LotCode?.Trim();
            object receipt = new { Operation = "receipt", request.ProductId, Quantity = FormatQuantity(request.Quantity) };
            if (lotCode is not null || request.ExpiryDate.HasValue) receipt = new { Receipt = receipt, LotCode = lotCode, request.ExpiryDate };
            if (purchaseLineId.HasValue) receipt = new { Receipt = receipt, purchaseLineId };
            if (openingUnitCost is decimal cost)
            {
                if (cost is < 0 or > MaximumPrice || decimal.Round(cost, 6) != cost)
                    throw RetailException.Invalid("Enter a valid opening unit cost (up to six decimal places).");
                receipt = new { Receipt = receipt, OpeningUnitCost = cost.ToString("0.######", CultureInfo.InvariantCulture) };
            }
            return store.ExecuteWriteAsync(request.RequestId, MarkingLedger.Fingerprint(receipt, codes),
                async (connection, transaction) =>
                {
                    var product = await GetProductAsync(connection, transaction, request.ProductId, token, forUpdate: true);
                    var movement = new StockMovement(Guid.NewGuid(), product.Id, request.Quantity, product.Stock + request.Quantity);
                    await SetStockAsync(connection, transaction, movement.ProductId, movement.Stock, token);
                    await AddMovementAsync(connection, transaction, movement.Id, product.Id, null, "receipt",
                        request.Quantity, null, null, token);
                    await ReceiveLotAsync(connection, transaction, product, movement, lotCode, request.ExpiryDate, token);
                    await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, null, "receipt", request.Quantity, codes, token);
                    if (purchaseLineId is Guid lineId)
                        await PurchasingService.LinkReceiptAsync(connection, transaction, lineId, product, movement, openingUnitCost, token);
                    return movement;
                }, token);
        }
    }
}
