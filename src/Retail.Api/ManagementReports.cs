using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class ManagementReports
{
    internal static void MapManagementReports(this WebApplication app, string connectionString)
    {
        var reports = app.MapGroup("/api/reports").WithMetadata(new InventoryManagement());
        reports.MapGet("/inventory-valuation", async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                SELECT COUNT_BIG(*),
                       COUNT_BIG(CASE WHEN CostPriceAmd IS NULL THEN 1 END),
                       COALESCE(SUM(CAST(Stock * CostPriceAmd AS decimal(28,6))), 0),
                       COALESCE(SUM(CAST(Stock * UnitPriceAmd AS decimal(28,6))), 0),
                       COALESCE(SUM(CASE WHEN CostPriceAmd IS NOT NULL THEN CAST(Stock * UnitPriceAmd AS decimal(28,6)) END), 0)
                FROM dbo.Products
                WHERE Stock > 0;
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            return new InventoryValuation(reader.GetInt64(0), reader.GetInt64(1),
                reader.GetDecimal(2), reader.GetDecimal(3), reader.GetDecimal(4));
        });

        reports.MapGet("/monthly-sales", async (DateOnly from, DateOnly to, CancellationToken token) =>
        {
            if (from > to || from == DateOnly.MinValue || to == DateOnly.MaxValue)
                throw RetailException.Invalid("Select a valid date range.");

            var armeniaOffset = TimeSpan.FromHours(4);
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), armeniaOffset).UtcDateTime;
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), armeniaOffset).UtcDateTime;
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                SELECT DATEFROMPARTS(YEAR(dates.EventTime), MONTH(dates.EventTime), 1), SUM(CAST(m.TotalAmd AS decimal(28,0)))
                FROM dbo.StockMovements m
                CROSS APPLY (VALUES (DATEADD(hour, 4, m.OccurredAtUtc))) dates(EventTime)
                WHERE m.Kind='sale' AND m.SaleId IS NOT NULL AND m.OccurredAtUtc>=@start AND m.OccurredAtUtc<@end
                GROUP BY YEAR(dates.EventTime), MONTH(dates.EventTime)
                ORDER BY YEAR(dates.EventTime), MONTH(dates.EventTime);
                """, connection);
            command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
            command.Parameters.Add("@end", SqlDbType.DateTime2).Value = end;
            await using var reader = await command.ExecuteReaderAsync(token);
            var rows = new List<MonthlySalesTotal>();
            while (await reader.ReadAsync(token))
                rows.Add(new(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetDecimal(1)));
            return rows;
        });

        reports.MapGet("/employee-sales", async (DateOnly from, DateOnly to, CancellationToken token) =>
        {
            if (from > to || from == DateOnly.MinValue || to == DateOnly.MaxValue)
                throw RetailException.Invalid("Select a valid date range.");

            var armeniaOffset = TimeSpan.FromHours(4);
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), armeniaOffset).UtcDateTime;
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), armeniaOffset).UtcDateTime;

            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                WITH events AS (
                    SELECT COALESCE(u.Email, s.CashierEmail) AS Employee,
                           COALESCE(pr.ReceiptId, s.Id) AS ReceiptId,
                           CAST(m.TotalAmd AS decimal(28,0)) AS SalesAmd,
                           CAST(0 AS decimal(28,0)) AS ReturnsAmd
                    FROM dbo.StockMovements m
                    JOIN dbo.Sales s ON s.Id=m.SaleId
                    LEFT JOIN dbo.PosReceiptLines pr ON pr.SaleId=s.Id
                    LEFT JOIN dbo.AspNetUsers u ON u.Id=s.CashierUserId
                    WHERE m.Kind='sale' AND m.OccurredAtUtc>=@start AND m.OccurredAtUtc<@end
                    UNION ALL
                    SELECT COALESCE(u.Email, a.ActorEmail), NULL, 0, CAST(m.TotalAmd AS decimal(28,0))
                    FROM dbo.StockMovements m
                    OUTER APPLY (
                        SELECT TOP (1) audit.ActorUserId, audit.ActorEmail
                        FROM dbo.AuditEvents audit
                        WHERE audit.EntityId=m.Id AND audit.Action LIKE 'POST /api/sales/%/returns'
                        ORDER BY audit.OccurredAtUtc DESC, audit.Id DESC
                    ) a
                    LEFT JOIN dbo.AspNetUsers u ON u.Id=a.ActorUserId
                    WHERE m.Kind='return' AND m.OccurredAtUtc>=@start AND m.OccurredAtUtc<@end
                )
                SELECT Employee, COUNT_BIG(DISTINCT ReceiptId), SUM(SalesAmd), SUM(ReturnsAmd)
                FROM events
                GROUP BY Employee
                ORDER BY Employee;
                """, connection);
            command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start;
            command.Parameters.Add("@end", SqlDbType.DateTime2).Value = end;
            await using var reader = await command.ExecuteReaderAsync(token);
            var rows = new List<EmployeeSalesTotal>();
            while (await reader.ReadAsync(token))
                rows.Add(new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt64(1),
                    reader.GetDecimal(2), reader.GetDecimal(3)));
            return rows;
        });
    }
}
