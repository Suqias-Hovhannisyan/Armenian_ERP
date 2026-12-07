using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record HistoryLine(Guid SaleId, string Sku, string Name, decimal Quantity,
    decimal ReturnedQuantity, long UnitPriceAmd, long TotalAmd);

internal sealed record HistoryOrder(Guid Id, DateTime CreatedAtUtc, string? CashierEmail, List<HistoryLine> Lines)
{
    public long TotalAmd => Lines.Sum(line => line.TotalAmd);
    public string Status => Lines.All(line => line.ReturnedQuantity == 0) ? "Completed"
        : Lines.All(line => line.ReturnedQuantity == line.Quantity) ? "Returned" : "PartiallyReturned";
}

internal static class SalesHistory
{
    public static void MapSalesHistory(this WebApplication app, string connectionString)
    {
        app.MapGet("/api/returns", async (int? page, Guid? returnId, CancellationToken token) =>
        {
            var number = page ?? 1;
            if (number < 1) throw RetailException.Invalid("Page must be positive.");
            using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                SELECT m.Id, COALESCE(l.ReceiptId,m.SaleId), m.SaleId, m.OccurredAtUtc, p.Sku, p.Name, m.QuantityDelta, m.TotalAmd, pl.Name,
                       fr.TestFiscalReference, original.TestFiscalReference, m.RefundPaymentMethod
                FROM dbo.StockMovements m
                JOIN dbo.Products p ON p.Id=m.ProductId
                LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=m.SaleId
                LEFT JOIN dbo.ProductUnits pl on p.unitId=pl.Id
                LEFT JOIN dbo.PosTestFiscalReturns fr ON fr.MovementId=m.Id
                LEFT JOIN dbo.PosReceipts original ON original.Id=fr.ReceiptId
                WHERE m.Kind='return' AND (@returnId IS NULL OR m.Id=@returnId)
                ORDER BY m.OccurredAtUtc DESC,m.Id DESC OFFSET @offset ROWS FETCH NEXT 26 ROWS ONLY
                """, connection);
            command.Parameters.Add("@returnId", SqlDbType.UniqueIdentifier).Value = (object?)returnId ?? DBNull.Value;
            command.Parameters.Add("@offset", SqlDbType.BigInt).Value = returnId.HasValue ? 0L : ((long)number - 1) * 25;
            using var reader = await command.ExecuteReaderAsync(token);
            var items = new List<object>();
            while (await reader.ReadAsync(token))
                items.Add(new { Id = reader.GetGuid(0), OrderId = reader.GetGuid(1), SaleId = reader.GetGuid(2),
                    CreatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc), Sku = reader.GetString(4),
                    Name = reader.GetString(5), Quantity = reader.GetDecimal(6), TotalAmd = reader.GetInt64(7) , Unit = reader.GetString(8),
                    TestFiscalReference = reader.IsDBNull(9) ? null : reader.GetString(9),
                    OriginalTestFiscalReference = reader.IsDBNull(10) ? null : reader.GetString(10),
                    RefundPaymentMethod = reader.IsDBNull(11) ? null : reader.GetString(11)
                });
            return Results.Ok(new { Items = items.Take(25), HasMore = items.Count > 25 });
        });
        app.MapGet("/api/sales", async (int? page, CancellationToken token) =>
        {
            const int pageSize = 25;
            var number = page ?? 1;
            if (number < 1) throw RetailException.Invalid("Page must be positive.");
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            await using var command = new SqlCommand("""
                WITH saleLines AS (
                    SELECT COALESCE(r.Id, s.Id) AS OrderId,
                           COALESCE(r.CreatedAtUtc, m.OccurredAtUtc) AS CreatedAtUtc,
                           l.LineNumber, s.Id AS SaleId, s.ProductId, s.Quantity,
                           s.ReturnedQuantity, s.UnitPriceAmd, m.TotalAmd, s.CashierEmail
                    FROM dbo.Sales s
                    JOIN dbo.StockMovements m ON m.SaleId = s.Id AND m.Kind = 'sale'
                    LEFT JOIN dbo.PosReceiptLines l ON l.SaleId = s.Id
                    LEFT JOIN dbo.PosReceipts r ON r.Id = l.ReceiptId
                ), orders AS (
                    SELECT OrderId, CreatedAtUtc, COUNT_BIG(*) OVER () AS TotalOrders
                    FROM saleLines
                    GROUP BY OrderId, CreatedAtUtc
                    ORDER BY CreatedAtUtc DESC, OrderId DESC
                    OFFSET @offset ROWS FETCH NEXT 25 ROWS ONLY
                )
                SELECT o.OrderId, o.CreatedAtUtc, o.TotalOrders, l.SaleId, p.Sku, p.Name,
                       l.Quantity, l.ReturnedQuantity, l.UnitPriceAmd, l.TotalAmd, l.CashierEmail
                FROM orders o
                JOIN saleLines l ON l.OrderId = o.OrderId
                JOIN dbo.Products p ON p.Id = l.ProductId
                ORDER BY o.CreatedAtUtc DESC, o.OrderId DESC, l.LineNumber;
                """, connection);
            long offset = ((long)number - 1) * pageSize;
            command.Parameters.Add("@offset", SqlDbType.BigInt).Value = offset;
            await using var rows = await command.ExecuteReaderAsync(token);
            var orders = new List<HistoryOrder>();
            long total = 0;
            while (await rows.ReadAsync(token))
            {
                var orderId = rows.GetGuid(0);
                if (orders.Count == 0 || orders[^1].Id != orderId)
                {
                    var utc = DateTime.SpecifyKind(rows.GetDateTime(1), DateTimeKind.Utc);
                    orders.Add(new HistoryOrder(orderId, utc, rows.IsDBNull(10) ? null : rows.GetString(10), []));
                }
                total = rows.GetInt64(2);
                orders[^1].Lines.Add(new HistoryLine(rows.GetGuid(3), rows.GetString(4), rows.GetString(5),
                    rows.GetDecimal(6), rows.GetDecimal(7), rows.GetInt64(8), rows.GetInt64(9)));
            }
            return Results.Ok(new { Orders = orders, HasMore = offset + pageSize < total });
        });
    }
}
