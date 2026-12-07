namespace Retail.Contracts;

public sealed record StockSuggestion(Guid ProductId, string Name, string Sku, decimal Stock,
    decimal DailySales, decimal Ordered, decimal SuggestedQuantity, string? Supplier);
public sealed record StockAlert(Guid ProductId, string Name, decimal Stock, DateOnly? ExpiryDate, bool SlowMoving);
public sealed record ProductProfit(string Name, decimal NetSalesAmd, decimal? GrossProfitAmd, long UncostedEvents);
public sealed record CashDay(decimal CashSalesAmd, decimal CardSalesAmd, decimal UnknownSalesAmd,
    decimal TestSalesAmd, decimal ReturnsAmd, CashDayClose? Closure = null, decimal CashReturnsAmd = 0);
public sealed record CashDayClose(decimal OpeningAmd, decimal CashAdjustmentAmd, decimal CountedCashAmd);
public sealed record BusinessAssistantReport(StockSuggestion[] Suggestions, StockAlert[] Alerts, ProductProfit[] Profit);
