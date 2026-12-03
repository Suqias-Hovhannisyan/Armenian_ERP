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

        public Task<string> ReceiveAsync(StockRequest request, CancellationToken token, Guid? purchaseLineId = null, decimal? openingUnitCost = null)
        {
            ValidateQuantity(request.Quantity);
            var codes = MarkingLedger.Parse(request.MarkingCodes);
            object receipt = new { Operation = "receipt", request.ProductId, Quantity = FormatQuantity(request.Quantity) };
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
                    await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, null, "receipt", request.Quantity, codes, token);
                    if (purchaseLineId is Guid lineId)
                        await PurchasingService.LinkReceiptAsync(connection, transaction, lineId, product, movement, openingUnitCost, token);
                    return movement;
                }, token);
        }
    }
}
