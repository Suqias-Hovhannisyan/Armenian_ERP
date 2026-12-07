namespace Retail.Contracts;

public sealed record StockAdjustmentRequest(Guid RequestId, Guid ProductId, string Kind,
    decimal ExpectedStock, decimal Quantity, string? Reason);
public sealed record StockAdjustment(Guid Id, Guid ProductId, string Kind,
    decimal PreviousStock, decimal Stock, decimal QuantityDelta, string Reason);
