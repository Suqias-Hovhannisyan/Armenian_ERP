using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    private Task<string> ReturnSupplierLotAsync(Guid invoiceId, Guid receiptId, SupplierReturnRequest request, CancellationToken token)
    {
        ValidateQuantity(request.Quantity);
        var reason = request.Reason?.Trim();
        if (reason is not { Length: > 0 and <= 500 })
            throw RetailException.Invalid("Enter a supplier return reason.");

        return ExecuteWriteAsync(request.RequestId, new { Operation = "supplier-return", invoiceId, receiptId, request.Quantity, reason },
            async (connection, transaction) =>
            {
                using var cmd = new SqlCommand("""
                    SELECT TotalAmd FROM dbo.SupplierInvoices WITH (UPDLOCK,HOLDLOCK) WHERE Id=@invoice;
                    """, connection, transaction);
                AddId(cmd,"@invoice",invoiceId);
                if (await cmd.ExecuteScalarAsync(token) is not long total)
                    throw RetailException.Missing("Supplier invoice not found.");
                AddId(cmd,"@receipt",receiptId);
                cmd.CommandText = """
                    SELECT lot.ProductId FROM dbo.StockLots lot JOIN dbo.SupplierInvoiceReceipts ir ON ir.MovementId=lot.ReceiptMovementId
                    WHERE ir.InvoiceId=@invoice AND ir.MovementId=@receipt;
                    """;
                if (await cmd.ExecuteScalarAsync(token) is not Guid productId)
                    throw RetailException.Conflict("Select a lot receipt linked to this invoice.");
                var product = await GetProductAsync(connection, transaction, productId, token, forUpdate: true);
                if (product.RequiresMarking || product.Stock < request.Quantity ||
                    (product.UnitCode == "UNIT" && decimal.Truncate(request.Quantity) != request.Quantity))
                    throw RetailException.Conflict("Invalid quantity for this product.");

                AddQuantity(cmd,"@qty",request.Quantity);
                cmd.CommandText = """
                    UPDATE dbo.StockLots SET RemainingQuantity=RemainingQuantity-@qty
                    WHERE ReceiptMovementId=@receipt AND RemainingQuantity>=@qty;
                    """;
                if (await cmd.ExecuteNonQueryAsync(token) != 1)
                    throw RetailException.Conflict("Insufficient remaining quantity in the receipt lot.");

                // Round the cumulative value so successive partial credits sum to the full return value.
                cmd.CommandText = """
                    SELECT CONVERT(bigint,ROUND((@qty+prior.Quantity)*price.Net,0))-prior.Credit
                    FROM dbo.PurchaseReceipts r JOIN dbo.PurchaseLines l ON l.Id=r.LineId
                    CROSS APPLY (SELECT CONVERT(decimal(19,6),l.UnitPriceAmd*(1-l.DiscountPercent/100.0)) AS Net) price
                    CROSS APPLY (SELECT COALESCE(SUM(-m.QuantityDelta),0) Quantity, COALESCE(SUM(sr.CreditAmd),0) Credit
                        FROM dbo.SupplierReturns sr JOIN dbo.StockMovements m ON m.Id=sr.MovementId WHERE sr.ReceiptId=@receipt) prior
                    WHERE r.MovementId=@receipt;
                    """;
                var credit = (long)(await cmd.ExecuteScalarAsync(token))!;
                cmd.CommandText = "SELECT COALESCE(SUM(CreditAmd),0) FROM dbo.SupplierReturns WHERE InvoiceId=@invoice;";
                var priorCredit = (long)(await cmd.ExecuteScalarAsync(token))!;
                if (credit > total-priorCredit)
                    throw RetailException.Conflict("Return credit exceeds the remaining invoice value.");

                var movement = Guid.NewGuid();
                await SetStockAsync(connection, transaction, productId, product.Stock-request.Quantity, token);
                await AddMovementAsync(connection, transaction, movement, productId, null, "supret", -request.Quantity, null, null, token, reason);
                cmd.CommandText = "INSERT dbo.SupplierReturns(MovementId,ReceiptId,InvoiceId,CreditAmd) VALUES(@movement,@receipt,@invoice,@credit);";
                AddId(cmd,"@movement",movement);
                cmd.Parameters.Add("@credit",System.Data.SqlDbType.BigInt).Value=credit;
                await cmd.ExecuteNonQueryAsync(token);
                return new { MovementId=movement, ReceiptId=receiptId, InvoiceId=invoiceId, request.Quantity, CreditAmd=credit };
            }, token);
    }
}
