namespace Retail.Contracts;

public sealed record StockLotRow(Guid Id, string Product, string Sku, string LotCode,
    DateOnly ExpiryDate, decimal ReceivedQuantity, decimal RemainingQuantity);

public sealed record StockLotWriteOffRequest(Guid RequestId, decimal Quantity, decimal ExpectedRemaining, string? Reason);
public sealed record StockLotWriteOff(Guid Id, Guid LotId, Guid ProductId, decimal Quantity,
    decimal PreviousRemaining, decimal RemainingQuantity, decimal Stock, string Reason);

public sealed record StockLotWriteOffEntry(Guid Id, DateTimeOffset OccurredAtUtc, decimal Quantity, string Reason);

public sealed record StockLotSaleRow(Guid SaleId, Guid OrderId, DateTimeOffset OccurredAtUtc, decimal Quantity, decimal ReturnedQuantity)
{
    public decimal NetQuantity => Quantity - ReturnedQuantity;
}

public sealed record StockLotBalance(Guid ReceiptMovementId, DateTimeOffset ReceivedAtUtc, long? PurchaseOrderNumber,
    string? Supplier, decimal ReceivedQuantity, decimal SoldQuantity, decimal ReturnedQuantity, decimal WrittenOffQuantity,
    decimal RemainingQuantity, decimal SupplierReturnedQuantity = 0)
{
    public decimal BalanceDifference => RemainingQuantity - (ReceivedQuantity - SoldQuantity + ReturnedQuantity - WrittenOffQuantity - SupplierReturnedQuantity);
}
