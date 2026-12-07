namespace Retail.Contracts;

public sealed record StockLotRow(Guid Id, string Product, string Sku, string LotCode,
    DateOnly ExpiryDate, decimal ReceivedQuantity, decimal RemainingQuantity);
