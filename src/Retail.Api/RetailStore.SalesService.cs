using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal sealed class SalesService(RetailStore store)
    {
        public Task<string> SellAsync(StockRequest request, AccountInfo cashier, CancellationToken token)
        {
            ValidateQuantity(request.Quantity);
            var codes = MarkingLedger.Parse(request.MarkingCodes);
            return store.ExecuteWriteAsync(request.RequestId,
                MarkingLedger.Fingerprint(new { Operation = "sale", request.ProductId, Quantity = FormatQuantity(request.Quantity) }, codes),
                (connection, transaction) => SellLineAsync(connection, transaction, request.ProductId, request.Quantity, codes, cashier, token),
                token);
        }

        public Task<string> CheckoutAsync(CartRequest request, AccountInfo cashier, CancellationToken token, Action? onNewSale = null, bool simulateFiscal = false)
        {
            if (request.Lines is not { Length: > 0 and <= 500 })
                throw RetailException.Invalid("Provide between 1 and 500 cart lines.");

            var manualDiscountReason = request.ManualDiscountReason?.Trim();
            if (manualDiscountReason is { Length: > 500 })
                throw RetailException.Invalid("Discount reason must be 500 characters or fewer.");

            var products = new HashSet<Guid>();
            var units = new HashSet<(string Gtin, string Serial)>();
            var lines = new List<(Guid ProductId, decimal Quantity, ScannedUnit[] Codes, decimal DiscountPercent)>();
            foreach (var line in request.Lines)
            {
                if (line is null || line.ProductId == Guid.Empty || !products.Add(line.ProductId))
                    throw RetailException.Invalid("Each line must specify a distinct product.");
                ValidateQuantity(line.Quantity);
                ValidateDiscount(line.DiscountPercent);
                var codes = MarkingLedger.Parse(line.MarkingCodes);
                if (codes.Any(code => !units.Add((code.Gtin, code.Serial))))
                    throw RetailException.Invalid("A unit was scanned more than once in this cart.");
                lines.Add((line.ProductId, line.Quantity, codes, line.DiscountPercent));
            }

            if (request.PaymentMethod is not (null or "cash" or "card") ||
                (request.TestCardOutcome is not null && request.PaymentMethod is not null))
                throw RetailException.Invalid("Invalid payment method.");
            var register = RegisterCode.Normalize(request.RegisterCode);
            var paymentMethod = request.TestCardOutcome is null ? request.PaymentMethod : "test_card";

            var fingerprint = new
            {
                Operation = "cart",
                Lines = lines.Select(line => new
                {
                    line.ProductId,
                    Quantity = FormatQuantity(line.Quantity),
                    Codes = line.Codes.Select(code => code.Payload)
                })
            };
            object cartInput = lines.Any(l => l.DiscountPercent != 0) || manualDiscountReason is not null
                ? new
                {
                    Cart = fingerprint,
                    Discounts = lines.Select(l => l.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)),
                    ManualDiscountReason = manualDiscountReason
                }
                : fingerprint;
            if (request.TestCardOutcome is not null) cartInput = new { Cart = cartInput, request.TestCardOutcome };
            if (request.PaymentMethod is not null) cartInput = new { Cart = cartInput, request.PaymentMethod };
            if (register is not null) cartInput = new { Cart = cartInput, RegisterCode = register };
            if (request.RegisterSessionId.HasValue) cartInput = new { Cart = cartInput, request.RegisterSessionId };
            return store.ExecuteWriteAsync(request.RequestId, cartInput, async (connection, transaction) =>
            {
                if (request.RegisterSessionId is Guid sessionId)
                {
                    using var session = new SqlCommand("""
                        SELECT 1 FROM dbo.PosRegisterSessions WITH (UPDLOCK,HOLDLOCK)
                        WHERE Id=@session AND UserId=@user AND RegisterCode=@register AND ClosedAtUtc IS NULL;
                        """, connection, transaction);
                    AddId(session, "@session", sessionId);
                    session.Parameters.Add("@user", SqlDbType.NVarChar, 450).Value = (object?)cashier.UserId ?? DBNull.Value;
                    session.Parameters.Add("@register", SqlDbType.VarChar, 32).Value = (object?)register ?? DBNull.Value;
                    if (!Equals(await session.ExecuteScalarAsync(token), 1))
                        throw RetailException.Conflict("The register session is not open for this employee.");
                }

                foreach (var productId in lines.Select(line => line.ProductId).OrderBy(id => id))
                    await GetProductAsync(connection, transaction, productId, token, forUpdate: true);

                var receiptId = Guid.NewGuid();
                var testFiscalReference = simulateFiscal ? $"TEST-{receiptId:N}" : null;
                await using var header = new SqlCommand(
                    "INSERT INTO dbo.PosReceipts(Id, PaymentMethod, RegisterCode, TestFiscalReference, RegisterSessionId) VALUES (@receiptId, @paymentMethod, @register, @testFiscal, @session);", connection, transaction);
                AddId(header, "@receiptId", receiptId);
                header.Parameters.Add("@paymentMethod", SqlDbType.VarChar, 12).Value = (object?)paymentMethod ?? DBNull.Value;
                header.Parameters.Add("@register", SqlDbType.VarChar, 32).Value = (object?)register ?? DBNull.Value;
                header.Parameters.Add("@testFiscal", SqlDbType.VarChar, 40).Value = (object?)testFiscalReference ?? DBNull.Value;
                header.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = (object?)request.RegisterSessionId ?? DBNull.Value;
                await header.ExecuteNonQueryAsync(token);

                var movements = new List<SaleMovement>(lines.Count);
                await using var link = new SqlCommand("""
                    INSERT INTO dbo.PosReceiptLines(ReceiptId, LineNumber, SaleId)
                    VALUES (@receiptId, @number, @saleId);
                    """, connection, transaction);
                AddId(link, "@receiptId", receiptId);
                var number = link.Parameters.Add("@number", SqlDbType.Int);
                var saleId = link.Parameters.Add("@saleId", SqlDbType.UniqueIdentifier);
                foreach (var line in lines)
                {
                    var movement = await SellLineAsync(connection, transaction, line.ProductId, line.Quantity, line.Codes, cashier, token, line.DiscountPercent, manualDiscountReason);
                    number.Value = movements.Count + 1;
                    saleId.Value = movement.Id;
                    await link.ExecuteNonQueryAsync(token);
                    movements.Add(movement);
                }
                onNewSale?.Invoke();
                return new CartReceipt(receiptId, movements.Sum(line => line.TotalAmd), movements,
                    paymentMethod, testFiscalReference);
            }, token);
        }

        private static async Task<SaleMovement> SellLineAsync(SqlConnection connection, SqlTransaction transaction,
            Guid productId, decimal quantity, ScannedUnit[] codes, AccountInfo cashier, CancellationToken token, decimal discountPercent = 0, string? manualDiscountReason = null)
        {
            var product = await GetProductAsync(connection, transaction, productId, token, forUpdate: true);
            if (product.Stock < quantity)
            {
                throw RetailException.Conflict("Insufficient stock for this sale.");
            }

            var effectiveDiscount = product.DiscountPercent;
            if (discountPercent > product.DiscountPercent)
            {
                if (cashier.Role is not ("Manager" or "Admin"))
                    throw new RetailException(403, "A Manager or Admin must approve discounts above the configured product discount.");
                if (string.IsNullOrWhiteSpace(manualDiscountReason))
                    throw RetailException.Invalid("Enter a reason for the manual discount.");
                effectiveDiscount = discountPercent;
            }

            var id = Guid.NewGuid();
            var gross = CalculateTotal(quantity, product.UnitPriceAmd);
            var net = CalculateTotal(quantity, product.UnitPriceAmd, effectiveDiscount);
            var movement = new SaleMovement(id, product.Id, quantity, product.Stock - quantity,
                product.UnitPriceAmd, net, new SaleLinePricing(product.UnitCode, product.UnitName, gross, effectiveDiscount, gross - net));
            await using var command = new SqlCommand("""
                INSERT INTO dbo.Sales(Id, ProductId, Quantity, ReturnedQuantity, UnitPriceAmd, CashierUserId, CashierEmail, DiscountPercent, DiscountReason, UnitCostAtSaleAmd)
                VALUES (@id, @productId, @quantity, 0, @price, @cashierId, @cashierEmail, @discount, @discountReason, @unitCost);
                """, connection, transaction);
            AddId(command, "@id", id);
            AddId(command, "@productId", product.Id);
            AddQuantity(command, "@quantity", quantity);
            command.Parameters.Add("@price", SqlDbType.BigInt).Value = product.UnitPriceAmd;
            AddQuantity(command, "@discount", effectiveDiscount);
            var unitCost = command.Parameters.Add("@unitCost", SqlDbType.Decimal);
            unitCost.Precision = 19;
            unitCost.Scale = 6;
            unitCost.Value = (object?)product.CostPriceAmd ?? DBNull.Value;
            command.Parameters.Add("@discountReason", SqlDbType.NVarChar, 500).Value =
                effectiveDiscount > product.DiscountPercent ? manualDiscountReason! : DBNull.Value;
            command.Parameters.Add("@cashierId", SqlDbType.NVarChar, 450).Value = (object?)cashier.UserId ?? DBNull.Value;
            command.Parameters.Add("@cashierEmail", SqlDbType.NVarChar, 256).Value = (object?)cashier.Email ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(token);

            await AllocateStockLotsAsync(connection, transaction, product.Id, id, quantity, token);
            await SetStockAsync(connection, transaction, product.Id, movement.Stock, token);
            await AddMovementAsync(connection, transaction, movement.Id, product.Id, id, "sale",
                -quantity, movement.UnitPriceAmd, movement.TotalAmd, token);
            await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, id, "sale", quantity, codes, token);
            return movement;
        }

        public Task<string> ReturnAsync(Guid saleId, ReturnRequest request, CancellationToken token, Guid? orderId = null, AccountInfo? actor = null)
        {
            ValidateQuantity(request.Quantity);
            var reason = request.Reason?.Trim();
            if (reason is { Length: > 500 }) throw RetailException.Invalid("Return reason must be 500 characters or fewer.");
            if (actor?.Role is not ("Manager" or "Admin") && string.IsNullOrWhiteSpace(reason))
                throw new RetailException(403, "A manager approval or return reason is required.");
            var codes = MarkingLedger.Parse(request.MarkingCodes);
            object input = MarkingLedger.Fingerprint(new { Operation = "return", SaleId = saleId, Quantity = FormatQuantity(request.Quantity), Reason = reason }, codes);
            if (request.RefundPaymentMethod is not (null or "cash" or "card"))
                throw RetailException.Invalid("Select a valid refund payment method.");
            if (request.RefundPaymentMethod is not null) input = new { Return = input, request.RefundPaymentMethod };
            if (orderId.HasValue) input = new { OrderId = orderId.Value, Return = input };
            return store.ExecuteWriteAsync(request.RequestId, input,
                async (connection, transaction) =>
                {
                    if (orderId is Guid expected)
                    {
                        using var check = new SqlCommand("SELECT COALESCE((SELECT ReceiptId FROM dbo.PosReceiptLines WHERE SaleId=@line), @line)", connection, transaction);
                        AddId(check, "@line", saleId);
                        if (!Equals(await check.ExecuteScalarAsync(token), expected)) throw RetailException.Missing("Order line not found.");
                    }
                    var sale = await GetSaleAsync(connection, transaction, saleId, token);
                    var returnedQuantity = sale.ReturnedQuantity + request.Quantity;
                    if (returnedQuantity > sale.Quantity)
                    {
                        throw RetailException.Conflict("The requested quantity exceeds the remaining returnable quantity.");
                    }

                    var product = await GetProductAsync(connection, transaction, sale.ProductId, token, forUpdate: true);
                    var totalAmd = CalculateTotal(returnedQuantity, sale.UnitPriceAmd, sale.DiscountPercent)
                        - CalculateTotal(sale.ReturnedQuantity, sale.UnitPriceAmd, sale.DiscountPercent);
                    var movement = new SaleMovement(Guid.NewGuid(), product.Id, request.Quantity,
                        product.Stock + request.Quantity, sale.UnitPriceAmd, totalAmd);
                    await using var command = new SqlCommand(
                        "UPDATE dbo.Sales SET ReturnedQuantity = @quantity WHERE Id = @id;", connection, transaction);
                    AddQuantity(command, "@quantity", returnedQuantity);
                    AddId(command, "@id", saleId);
                    await command.ExecuteNonQueryAsync(token);

                    await RestoreStockLotsAsync(connection, transaction, product.Id, saleId, request.Quantity, token);
                    await SetStockAsync(connection, transaction, product.Id, movement.Stock, token);
                    await AddMovementAsync(connection, transaction, movement.Id, product.Id, saleId, "return",
                        request.Quantity, movement.UnitPriceAmd, movement.TotalAmd, token, request.Reason);
                    if (request.RefundPaymentMethod is { } method)
                    {
                        using var refund = new SqlCommand("""
                            UPDATE dbo.StockMovements SET RefundPaymentMethod=@method WHERE Id=@movement;
                            """, connection, transaction);
                        AddId(refund, "@movement", movement.Id);
                        refund.Parameters.Add("@method", SqlDbType.VarChar, 8).Value = method;
                        await refund.ExecuteNonQueryAsync(token);
                    }
                    await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, saleId, "return", request.Quantity, codes, token);
                    using var fiscal = new SqlCommand("""
                        INSERT dbo.PosTestFiscalReturns(MovementId, ReceiptId, TestFiscalReference)
                        OUTPUT INSERTED.ReceiptId
                        SELECT @movement,r.Id,@reference
                        FROM dbo.PosReceiptLines l JOIN dbo.PosReceipts r ON r.Id=l.ReceiptId
                        WHERE l.SaleId=@sale AND r.TestFiscalReference IS NOT NULL;
                        """, connection, transaction);
                    var returnReference = $"TEST-R-{movement.Id:N}";
                    AddId(fiscal, "@movement", movement.Id);
                    AddId(fiscal, "@sale", saleId);
                    fiscal.Parameters.Add("@reference", SqlDbType.VarChar, 40).Value = returnReference;
                    if (await fiscal.ExecuteScalarAsync(token) is Guid originalReceipt)
                        movement = movement with
                        {
                            TestFiscalReference = returnReference,
                            OriginalTestFiscalReference = $"TEST-{originalReceipt:N}"
                        };
                    return movement;
                }, token);
        }
    }
}
