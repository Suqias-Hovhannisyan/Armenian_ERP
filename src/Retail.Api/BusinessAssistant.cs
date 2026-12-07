using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class BusinessAssistant
{
    internal sealed record ExpiryCheck(DateOnly? ExpiryDate);

    internal static void MapBusinessAssistant(this WebApplication app, string connectionString)
    {
        var group = app.MapGroup("/api/reports/business-assistant").WithMetadata(new InventoryManagement());
        group.MapGet("/", async (int coverageDays, CancellationToken token) =>
        {
            if (coverageDays is < 1 or > 90) throw RetailException.Invalid("Choose 1–90 coverage days.");
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                WITH demand AS (
                    SELECT m.ProductId, SUM(-m.QuantityDelta) / 30.0 AS DailySales
                    FROM dbo.StockMovements m
                    LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=m.SaleId
                    LEFT JOIN dbo.PosReceipts r ON r.Id=l.ReceiptId
                    WHERE m.Kind='sale' AND m.OccurredAtUtc>=DATEADD(day,-30,SYSUTCDATETIME())
                      AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                    GROUP BY m.ProductId
                ),
                ordered AS (
                    SELECT ProductId, SUM(Quantity-Received) AS Quantity
                    FROM dbo.PurchaseLines WHERE Quantity>Received GROUP BY ProductId
                )
                SELECT p.Id,p.Name,p.Sku,p.Stock,d.DailySales,COALESCE(o.Quantity,0),q.Quantity,s.Name
                FROM dbo.Products p JOIN demand d ON d.ProductId=p.Id
                LEFT JOIN ordered o ON o.ProductId=p.Id
                OUTER APPLY (
                    SELECT TOP (1) supplier.Name
                    FROM dbo.ProductSuppliers ps JOIN dbo.PurchaseSuppliers supplier ON supplier.Id=ps.SupplierId
                    WHERE ps.ProductId=p.Id ORDER BY supplier.Name,supplier.Id
                ) s
                CROSS APPLY (VALUES(CASE WHEN p.RequiresMarking=1 THEN CEILING(@days*d.DailySales-p.Stock-COALESCE(o.Quantity,0))
                    ELSE CEILING((@days*d.DailySales-p.Stock-COALESCE(o.Quantity,0))*1000)/1000 END)) q(Quantity)
                WHERE q.Quantity>0 ORDER BY p.Stock/NULLIF(d.DailySales,0),p.Name,p.Id;

                SELECT p.Id,p.Name,p.Stock,expiry.Date,flags.Slow
                FROM dbo.Products p LEFT JOIN dbo.StockExpiryChecks e ON e.ProductId=p.Id
                OUTER APPLY (SELECT MIN(CASE WHEN RemainingQuantity>0 THEN ExpiryDate END) AS Date, COUNT_BIG(*) AS LotCount
                    FROM dbo.StockLots WHERE ProductId=p.Id) lot
                CROSS APPLY (VALUES (CASE WHEN lot.LotCount>0 THEN lot.Date ELSE e.ExpiryDate END)) expiry(Date)
                CROSS APPLY (SELECT CAST(CASE WHEN NOT EXISTS (
                    SELECT 1 FROM dbo.StockMovements m
                    LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=m.SaleId
                    LEFT JOIN dbo.PosReceipts r ON r.Id=l.ReceiptId
                    WHERE m.ProductId=p.Id AND m.Kind='sale'
                      AND m.OccurredAtUtc>=DATEADD(day,-30,SYSUTCDATETIME())
                      AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                ) THEN 1 ELSE 0 END AS bit)) flags(Slow)
                WHERE p.Stock>0 AND (flags.Slow=1 OR expiry.Date<=DATEADD(day,7,CONVERT(date,DATEADD(hour,4,SYSUTCDATETIME()))))
                ORDER BY CASE WHEN expiry.Date IS NULL THEN 1 ELSE 0 END,expiry.Date,p.Name,p.Id;

                SELECT p.Name,
                    SUM(CAST(CASE WHEN m.Kind='return' THEN -m.TotalAmd ELSE m.TotalAmd END AS decimal(28,0))),
                    CASE WHEN COUNT_BIG(*)=COUNT_BIG(s.UnitCostAtSaleAmd) THEN
                        SUM(CAST(CASE WHEN m.Kind='return' THEN -m.TotalAmd ELSE m.TotalAmd END AS decimal(28,0))
                            + m.QuantityDelta*s.UnitCostAtSaleAmd) END,
                    COUNT_BIG(*)-COUNT_BIG(s.UnitCostAtSaleAmd)
                FROM dbo.StockMovements m JOIN dbo.Sales s ON s.Id=m.SaleId
                JOIN dbo.Products p ON p.Id=m.ProductId
                LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=s.Id
                LEFT JOIN dbo.PosReceipts r ON r.Id=l.ReceiptId
                WHERE m.Kind IN ('sale','return') AND m.OccurredAtUtc>=DATEADD(day,-30,SYSUTCDATETIME())
                  AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                GROUP BY p.Id,p.Name ORDER BY 2 DESC,p.Name,p.Id;
                """, connection);
            command.Parameters.Add("@days", SqlDbType.Int).Value = coverageDays;
            await using var reader = await command.ExecuteReaderAsync(token);
            var suggestions = new List<StockSuggestion>();
            while (await reader.ReadAsync(token))
                suggestions.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3),
                    reader.GetDecimal(4), reader.GetDecimal(5), reader.GetDecimal(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            await reader.NextResultAsync(token);
            var alerts = new List<StockAlert>();
            while (await reader.ReadAsync(token))
                alerts.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetDecimal(2),
                    reader.IsDBNull(3) ? null : DateOnly.FromDateTime(reader.GetDateTime(3)), reader.GetBoolean(4)));
            await reader.NextResultAsync(token);
            var profit = new List<ProductProfit>();
            while (await reader.ReadAsync(token))
                profit.Add(new(reader.GetString(0), reader.GetDecimal(1),
                    reader.IsDBNull(2) ? null : reader.GetDecimal(2), reader.GetInt64(3)));
            return new BusinessAssistantReport(suggestions.ToArray(), alerts.ToArray(), profit.ToArray());
        });

        group.MapPut("/expiry/{productId:guid}", async (Guid productId, ExpiryCheck check, CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                IF NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Id=@id) SELECT 0;
                ELSE
                BEGIN
                    IF @expiry IS NULL DELETE dbo.StockExpiryChecks WHERE ProductId=@id;
                    ELSE
                        MERGE dbo.StockExpiryChecks WITH (HOLDLOCK) AS target
                        USING (SELECT @id AS ProductId) AS source ON target.ProductId=source.ProductId
                        WHEN MATCHED THEN UPDATE SET ExpiryDate=@expiry
                        WHEN NOT MATCHED THEN INSERT (ProductId,ExpiryDate) VALUES (@id,@expiry);
                    SELECT 1;
                END;
                """, connection);
            command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = productId;
            command.Parameters.Add("@expiry", SqlDbType.Date).Value = check.ExpiryDate is DateOnly day
                ? day.ToDateTime(TimeOnly.MinValue) : DBNull.Value;
            if (!Equals(await command.ExecuteScalarAsync(token), 1)) throw RetailException.Missing("Product not found.");
            return Results.NoContent();
        });

        group.MapGet("/registers", async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                SELECT Code FROM dbo.PosRegisters
                UNION
                SELECT RegisterCode FROM dbo.PosReceipts WHERE RegisterCode IS NOT NULL
                ORDER BY Code;
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(token);
            var registers = new List<string>();
            while (await reader.ReadAsync(token)) registers.Add(reader.GetString(0));
            return registers;
        });

        group.MapGet("/cash/{date}", async (DateOnly date, int? startHour, int? endHour, int? startMinute, int? endMinute, string? registerCode, CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var (from, to) = ResolveShiftMinutes(startMinute, endMinute, startHour, endHour);
            return await ReadCashAsync(connection, date, from, to, RegisterCode.Normalize(registerCode), token);
        });

        group.MapPost("/cash/{date}", async (DateOnly date, int? startHour, int? endHour, int? startMinute, int? endMinute, string? registerCode, CashDayClose close, HttpContext context, CancellationToken token) =>
        {
            if (date > DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4)) ||
                close.OpeningAmd < 0 || close.CountedCashAmd < 0 ||
                new[] { close.OpeningAmd, close.CountedCashAmd, close.CashAdjustmentAmd }
                    .Any(value => value is < -1000000000000m or > 1000000000000m || value != decimal.Truncate(value)))
                throw RetailException.Invalid("Enter valid AMD amounts and a business date.");

            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            var (from, to) = ResolveShiftMinutes(startMinute, endMinute, startHour, endHour);
            var day = await ReadCashAsync(connection, date, from, to, RegisterCode.Normalize(registerCode), token);
            if (day.Closure is not null) throw RetailException.Conflict("This shift is already closed.");
            using var command = new SqlCommand("""
                INSERT dbo.CashDayClosures
                    (BusinessDate,StartMinute,EndMinute,RegisterCode,ClosedBy,OpeningAmd,CashAdjustmentAmd,CountedCashAmd,
                     CashSalesAmd,CardSalesAmd,UnknownSalesAmd,TestSalesAmd,ReturnsAmd,CashReturnsAmd)
                SELECT @date,@startMinute,@endMinute,@register,@actor,@opening,@adjustment,@counted,@cash,@card,@unknown,@test,@returns,@cashReturns
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.CashDayClosures WITH (UPDLOCK,HOLDLOCK)
                    WHERE BusinessDate=@date AND StartMinute<@endMinute AND EndMinute>@startMinute
                      AND (RegisterCode=@register OR RegisterCode='' OR @register='')
                );
                """, connection);
            command.Parameters.Add("@date", SqlDbType.Date).Value = date.ToDateTime(TimeOnly.MinValue);
            command.Parameters.Add("@startMinute", SqlDbType.Int).Value = from;
            command.Parameters.Add("@endMinute", SqlDbType.Int).Value = to;
            command.Parameters.Add("@register", SqlDbType.VarChar, 32).Value = RegisterCode.Normalize(registerCode) ?? "";
            command.Parameters.Add("@actor", SqlDbType.NVarChar, 256).Value = (object?)AccountInfo.Current(context).Email ?? DBNull.Value;
            foreach (var (name, value) in new (string, decimal)[]
            {
                ("@opening", close.OpeningAmd), ("@adjustment", close.CashAdjustmentAmd), ("@counted", close.CountedCashAmd),
                ("@cash",day.CashSalesAmd), ("@card",day.CardSalesAmd), ("@unknown",day.UnknownSalesAmd),
                ("@test",day.TestSalesAmd), ("@returns",day.ReturnsAmd), ("@cashReturns",day.CashReturnsAmd)
            })
            {
                var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
                parameter.Precision = 28;
                parameter.Value = value;
            }
            try
            {
                if (await command.ExecuteNonQueryAsync(token) == 0)
                    throw RetailException.Conflict("A shift has already been closed for part of this interval.");
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                throw RetailException.Conflict("This shift is already closed.");
            }
            return day with { Closure = close };
        });
    }

    private static (int Start, int End) ResolveShiftMinutes(int? startMinute, int? endMinute, int? startHour, int? endHour)
    {
        if (startMinute is int start && endMinute is int end && startHour is null && endHour is null)
            return (start, end);
        if (startMinute is null && endMinute is null && startHour is >= 0 and <= 23 && endHour is >= 1 and <= 24)
            return (startHour.Value * 60, endHour.Value * 60);
        throw RetailException.Invalid("Select a valid time window.");
    }

    private static async Task<CashDay> ReadCashAsync(SqlConnection connection, DateOnly date, int startMinute, int endMinute, string? registerCode, CancellationToken token)
    {
        if (date == DateOnly.MinValue || date == DateOnly.MaxValue || startMinute < 0 || endMinute > 1440 || startMinute >= endMinute)
            throw RetailException.Invalid("Select a valid date.");
        var start = date.ToDateTime(TimeOnly.MinValue).AddHours(-4);
        using var command = new SqlCommand("""
            SELECT CashSalesAmd,CardSalesAmd,UnknownSalesAmd,TestSalesAmd,ReturnsAmd,
                   OpeningAmd,CashAdjustmentAmd,CountedCashAmd,CashReturnsAmd
            FROM dbo.CashDayClosures WHERE BusinessDate=@date AND StartMinute=@startMinute AND EndMinute=@endMinute AND RegisterCode=@register;
            SELECT
                COALESCE(SUM(CASE WHEN m.Kind='sale' AND r.PaymentMethod='cash' THEN CAST(m.TotalAmd AS decimal(28,0)) END),0),
                COALESCE(SUM(CASE WHEN m.Kind='sale' AND r.PaymentMethod='card' THEN CAST(m.TotalAmd AS decimal(28,0)) END),0),
                COALESCE(SUM(CASE WHEN m.Kind='sale' AND r.PaymentMethod IS NULL THEN CAST(m.TotalAmd AS decimal(28,0)) END),0),
                COALESCE(SUM(CASE WHEN m.Kind='sale' AND r.PaymentMethod='test_card' THEN CAST(m.TotalAmd AS decimal(28,0)) END),0),
                COALESCE(SUM(CASE WHEN m.Kind='return' AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                    THEN CAST(m.TotalAmd AS decimal(28,0)) END),0),
                COALESCE(SUM(CASE WHEN m.Kind='return' AND m.RefundPaymentMethod='cash'
                    AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                    THEN CAST(m.TotalAmd AS decimal(28,0)) END),0)
            FROM dbo.StockMovements m
            LEFT JOIN dbo.PosReceiptLines l ON l.SaleId=m.SaleId
            LEFT JOIN dbo.PosReceipts r ON r.Id=l.ReceiptId
            WHERE m.Kind IN ('sale','return') AND m.OccurredAtUtc>=@start AND m.OccurredAtUtc<@end
              AND (@register='' OR r.RegisterCode=@register);
            """, connection);
        command.Parameters.Add("@date", SqlDbType.Date).Value = date.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@startMinute", SqlDbType.Int).Value = startMinute;
        command.Parameters.Add("@endMinute", SqlDbType.Int).Value = endMinute;
        command.Parameters.Add("@register", SqlDbType.VarChar, 32).Value = registerCode ?? "";
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = start.AddMinutes(startMinute);
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = start.AddMinutes(endMinute);
        await using var reader = await command.ExecuteReaderAsync(token);
        CashDay? snapshot = null;
        if (await reader.ReadAsync(token))
            snapshot = new(reader.GetDecimal(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3), reader.GetDecimal(4),
                new(reader.GetDecimal(5), reader.GetDecimal(6), reader.GetDecimal(7)), reader.GetDecimal(8));

        await reader.NextResultAsync(token);
        await reader.ReadAsync(token);
        var current = new CashDay(reader.GetDecimal(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3),
            reader.GetDecimal(4), CashReturnsAmd: reader.GetDecimal(5));
        if (snapshot is null) return current;
        var changes = new CashDayChanges(current.CashSalesAmd - snapshot.CashSalesAmd,
            current.CardSalesAmd - snapshot.CardSalesAmd, current.UnknownSalesAmd - snapshot.UnknownSalesAmd,
            current.TestSalesAmd - snapshot.TestSalesAmd, current.ReturnsAmd - snapshot.ReturnsAmd,
            current.CashReturnsAmd - snapshot.CashReturnsAmd);
        return changes == new CashDayChanges(0, 0, 0, 0, 0, 0) ? snapshot : snapshot with { ChangesSinceClosure = changes };
    }
}
