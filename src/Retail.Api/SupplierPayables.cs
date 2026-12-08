using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapSupplierPayables(WebApplication app)
    {
        var group = app.MapGroup("/api/purchase/payables").WithMetadata(new InventoryManagement());
        group.MapGet("/", (RetailStore store, CancellationToken token) => store.ReadPayablesAsync(token));
        group.MapGet("/invoices/{invoiceId:guid}", (Guid invoiceId, RetailStore store, CancellationToken token) =>
            store.ReadSupplierInvoiceAsync(invoiceId, token));
        group.MapPost("/invoices/{invoiceId:guid}/receipts/{receiptId:guid}/returns", async (Guid invoiceId, Guid receiptId, SupplierReturnRequest request, RetailStore store, CancellationToken token) =>
            Results.Content(await store.ReturnSupplierLotAsync(invoiceId, receiptId, request, token), "application/json", statusCode: 201));
        group.MapPost("/invoices", async (SupplierInvoiceRequest request, RetailStore store, CancellationToken token) =>
            Results.Content(await store.CreateSupplierInvoiceAsync(request, token), "application/json", statusCode: 201));
        group.MapPost("/invoices/{invoiceId:guid}/payments", async (Guid invoiceId, SupplierPaymentRequest request, RetailStore store, CancellationToken token) =>
            Results.Content(await store.RegisterSupplierPaymentAsync(invoiceId, request, token), "application/json", statusCode: 201));
    }

    private async Task<SupplierPayablesView> ReadPayablesAsync(CancellationToken token)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT m.Id,s.Id,s.Name,p.Name,o.Number,m.QuantityDelta,lot.LotCode,lot.RemainingQuantity,
                m.QuantityDelta * CONVERT(decimal(16,6), l.UnitPriceAmd * (1 - l.DiscountPercent / 100.0))
            FROM dbo.PurchaseReceipts r
            JOIN dbo.StockMovements m ON m.Id=r.MovementId
            JOIN dbo.PurchaseLines l ON l.Id=r.LineId
            JOIN dbo.PurchaseOrders o ON o.Id=l.OrderId
            JOIN dbo.Products p ON p.Id=l.ProductId
            JOIN dbo.PurchaseSuppliers s ON s.Id=COALESCE(l.SupplierId,o.SupplierId)
            LEFT JOIN dbo.StockLots lot ON lot.ReceiptMovementId=r.MovementId
            WHERE NOT EXISTS (SELECT 1 FROM dbo.SupplierInvoiceReceipts ir WHERE ir.MovementId=r.MovementId)
            ORDER BY s.Name,o.Number,m.OccurredAtUtc,m.Id;

            SELECT i.Id,s.Id,s.Name,i.InvoiceNumber,i.InvoiceDate,i.TotalAmd,COALESCE(p.Paid,0),COALESCE((SELECT SUM(sr.CreditAmd) FROM dbo.SupplierReturns sr WHERE sr.InvoiceId=i.Id),0),
                COALESCE(matched.ReceivedValue,0)
            FROM dbo.SupplierInvoices i JOIN dbo.PurchaseSuppliers s ON s.Id=i.SupplierId
            OUTER APPLY (SELECT SUM(AmountAmd) Paid FROM dbo.SupplierInvoicePayments WHERE InvoiceId=i.Id) p
            OUTER APPLY (
                SELECT ROUND(SUM(m.QuantityDelta * CONVERT(decimal(16,6), l.UnitPriceAmd * (1 - l.DiscountPercent / 100.0))),0) AS ReceivedValue
                FROM dbo.SupplierInvoiceReceipts ir
                JOIN dbo.PurchaseReceipts r ON r.MovementId=ir.MovementId
                JOIN dbo.StockMovements m ON m.Id=r.MovementId
                JOIN dbo.PurchaseLines l ON l.Id=r.LineId
                WHERE ir.InvoiceId=i.Id
            ) matched
            ORDER BY i.InvoiceDate DESC,i.Id;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var receipts = new List<UnbilledReceipt>();
        while (await reader.ReadAsync(token))
            receipts.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3),
                reader.GetInt64(4),reader.GetDecimal(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetDecimal(7),reader.GetDecimal(8)));
        await reader.NextResultAsync(token);
        var invoices = new List<SupplierInvoiceRow>();
        while (await reader.ReadAsync(token))
            invoices.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3),
                DateOnly.FromDateTime(reader.GetDateTime(4)),reader.GetInt64(5),reader.GetInt64(6),reader.GetInt64(7),reader.GetDecimal(8)));
        return new(receipts.ToArray(),invoices.ToArray());
    }

    private async Task<SupplierInvoiceHistory> ReadSupplierInvoiceAsync(Guid id, CancellationToken token)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT i.Id,s.Id,s.Name,i.InvoiceNumber,i.InvoiceDate,i.TotalAmd,COALESCE((SELECT SUM(sr.CreditAmd) FROM dbo.SupplierReturns sr WHERE sr.InvoiceId=i.Id),0)
            FROM dbo.SupplierInvoices i JOIN dbo.PurchaseSuppliers s ON s.Id=i.SupplierId WHERE i.Id=@id;

            SELECT m.Id,o.Number,p.Name,m.QuantityDelta,lot.LotCode,lot.RemainingQuantity,
                m.QuantityDelta * CONVERT(decimal(16,6), l.UnitPriceAmd * (1 - l.DiscountPercent / 100.0))
            FROM dbo.SupplierInvoiceReceipts ir JOIN dbo.PurchaseReceipts r ON r.MovementId=ir.MovementId
            JOIN dbo.StockMovements m ON m.Id=r.MovementId JOIN dbo.Products p ON p.Id=m.ProductId
            JOIN dbo.PurchaseLines l ON l.Id=r.LineId JOIN dbo.PurchaseOrders o ON o.Id=l.OrderId
            LEFT JOIN dbo.StockLots lot ON lot.ReceiptMovementId=r.MovementId
            WHERE ir.InvoiceId=@id ORDER BY o.Number,m.OccurredAtUtc,m.Id;

            SELECT Id,PaymentDate,AmountAmd,Reference FROM dbo.SupplierInvoicePayments
            WHERE InvoiceId=@id ORDER BY PaymentDate,Id;
            """, connection);
        AddId(command,"@id",id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw RetailException.Missing("Supplier invoice not found.");
        var invoice = new SupplierInvoiceRow(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3),
            DateOnly.FromDateTime(reader.GetDateTime(4)),reader.GetInt64(5),0,reader.GetInt64(6));
        await reader.NextResultAsync(token);
        var receipts = new List<SupplierInvoiceReceipt>();
        while (await reader.ReadAsync(token))
            receipts.Add(new(reader.GetGuid(0),reader.GetInt64(1),reader.GetString(2),reader.GetDecimal(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5),reader.GetDecimal(6)));
        await reader.NextResultAsync(token);
        var payments = new List<SupplierPaymentRow>();
        while (await reader.ReadAsync(token))
            payments.Add(new(reader.GetGuid(0),DateOnly.FromDateTime(reader.GetDateTime(1)),reader.GetInt64(2),reader.GetString(3)));
        return new(invoice with { PaidAmd = payments.Sum(payment => payment.AmountAmd), ReceivedValueAmd = decimal.Round(receipts.Sum(row => row.ReceiptValueAmd), 0, MidpointRounding.AwayFromZero) },receipts.ToArray(),payments.ToArray());
    }

    private Task<string> CreateSupplierInvoiceAsync(SupplierInvoiceRequest request, CancellationToken token)
    {
        var number = request.InvoiceNumber?.Trim();
        if (request.SupplierId == Guid.Empty || number is not { Length: > 0 and <= 100 } ||
            request.InvoiceDate == default || request.TotalAmd is < 1 or > 1_000_000_000_000L ||
            request.ReceiptIds is not { Length: > 0 and <= 100 } receiptIds ||
            receiptIds.Distinct().Count() != receiptIds.Length)
            throw RetailException.Invalid("Enter a supplier invoice and select up to 100 distinct receipts.");

        var sorted = receiptIds.Order().ToArray();
        return ExecuteWriteAsync(request.RequestId, new { Operation = "supplier-invoice", request.SupplierId,
            Number = number, request.InvoiceDate, request.TotalAmd, Receipts = sorted }, async (connection, transaction) =>
        {
            var invoiceId = Guid.NewGuid();
            using var insert = new SqlCommand("""
                INSERT dbo.SupplierInvoices(Id,SupplierId,InvoiceNumber,InvoiceDate,TotalAmd)
                VALUES (@id,@supplier,@number,@date,@total);
                """, connection, transaction);
            AddId(insert,"@id",invoiceId);
            AddId(insert,"@supplier",request.SupplierId);
            insert.Parameters.Add("@number", SqlDbType.NVarChar, 100).Value = number;
            insert.Parameters.Add("@date", SqlDbType.Date).Value = request.InvoiceDate.ToDateTime(TimeOnly.MinValue);
            insert.Parameters.Add("@total", SqlDbType.BigInt).Value = request.TotalAmd;
            try
            {
                await insert.ExecuteNonQueryAsync(token);
                using var link = new SqlCommand("""
                    INSERT dbo.SupplierInvoiceReceipts(MovementId,InvoiceId)
                    SELECT r.MovementId,@invoice
                    FROM dbo.PurchaseReceipts r JOIN dbo.PurchaseLines l ON l.Id=r.LineId
                    JOIN dbo.PurchaseOrders o ON o.Id=l.OrderId
                    WHERE r.MovementId=@receipt AND COALESCE(l.SupplierId,o.SupplierId)=@supplier;
                    """, connection, transaction);
                AddId(link,"@invoice",invoiceId);
                AddId(link,"@supplier",request.SupplierId);
                var receipt = link.Parameters.Add("@receipt",SqlDbType.UniqueIdentifier);
                foreach (var item in sorted)
                {
                    receipt.Value = item;
                    if (await link.ExecuteNonQueryAsync(token) != 1)
                        throw RetailException.Conflict("The receipt does not belong to the selected supplier.");
                }
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                throw RetailException.Conflict("The invoice number or a linked receipt is already in use.");
            }
            catch (SqlException ex) when (ex.Number == 547)
            {
                throw RetailException.Conflict("The supplier or a linked receipt is no longer available.");
            }
            return new { Id = invoiceId, request.SupplierId, InvoiceNumber = number, request.InvoiceDate, request.TotalAmd, ReceiptIds = sorted };
        }, token);
    }

    private Task<string> RegisterSupplierPaymentAsync(Guid invoiceId, SupplierPaymentRequest request, CancellationToken token)
    {
        var reference = request.Reference?.Trim();
        if (request.PaymentDate == default || request.AmountAmd is < 1 or > 1_000_000_000_000L ||
            reference is not { Length: > 0 and <= 200 })
            throw RetailException.Invalid("Enter a payment date, positive amount and payment reference.");

        return ExecuteWriteAsync(request.RequestId, new { Operation = "supplier-payment", invoiceId,
            request.PaymentDate, request.AmountAmd, Reference = reference }, async (connection, transaction) =>
        {
            using var invoice = new SqlCommand("""
                SELECT i.TotalAmd-COALESCE((SELECT SUM(sr.CreditAmd) FROM dbo.SupplierReturns sr WHERE sr.InvoiceId=i.Id),0) FROM dbo.SupplierInvoices i WITH (UPDLOCK,HOLDLOCK) WHERE Id=@invoice;
                """, connection, transaction);
            AddId(invoice,"@invoice",invoiceId);
            if (await invoice.ExecuteScalarAsync(token) is not long total)
                throw RetailException.Missing("Supplier invoice not found.");
            using var paid = new SqlCommand("""
                SELECT COALESCE(SUM(AmountAmd),0) FROM dbo.SupplierInvoicePayments WHERE InvoiceId=@invoice;
                """, connection, transaction);
            AddId(paid,"@invoice",invoiceId);
            var alreadyPaid = (long)(await paid.ExecuteScalarAsync(token))!;
            if (request.AmountAmd > total - alreadyPaid)
                throw RetailException.Conflict("Payment exceeds the outstanding invoice balance.");

            var id = Guid.NewGuid();
            using var insert = new SqlCommand("""
                INSERT dbo.SupplierInvoicePayments(Id,InvoiceId,PaymentDate,AmountAmd,Reference)
                VALUES (@id,@invoice,@date,@amount,@reference);
                """, connection, transaction);
            AddId(insert,"@id",id);
            AddId(insert,"@invoice",invoiceId);
            insert.Parameters.Add("@date",SqlDbType.Date).Value = request.PaymentDate.ToDateTime(TimeOnly.MinValue);
            insert.Parameters.Add("@amount",SqlDbType.BigInt).Value = request.AmountAmd;
            insert.Parameters.Add("@reference",SqlDbType.NVarChar,200).Value = reference;
            await insert.ExecuteNonQueryAsync(token);
            return new { Id = id, InvoiceId = invoiceId, request.PaymentDate, request.AmountAmd, Reference = reference };
        }, token);
    }
}
