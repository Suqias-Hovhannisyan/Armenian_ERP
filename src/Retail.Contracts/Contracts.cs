using System.Text.Json.Serialization;

namespace Retail.Contracts;

public sealed record CreateProductRequest(Guid RequestId, string? Sku, string? Name, long UnitPriceAmd,
    Guid? CategoryId = null, Guid? UnitId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CostPriceAmd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductCodes? Identifiers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DiscountAssignment? Discount = null);
public sealed record DiscountAssignment([property: JsonRequired] Guid? Id);
public sealed record ScannedProductRequest(Guid RequestId, string? Barcode, string? Sku, string? Name, long UnitPriceAmd, decimal? CostPriceAmd);
public sealed record ProductCodes(string? Barcode, string? Gtin, string? AtgCode, string? DataMatrix, bool RequiresMarking);
public sealed record StockRequest(Guid RequestId, Guid ProductId, decimal Quantity, string[]? MarkingCodes = null,
    string? LotCode = null, DateOnly? ExpiryDate = null);
public sealed record CartRequest(Guid RequestId, CartLineRequest?[]? Lines, string? ManualDiscountReason = null, string? TestCardOutcome = null, string? PaymentMethod = null, string? RegisterCode = null, Guid? RegisterSessionId = null);
public sealed record CartLineRequest(Guid ProductId, decimal Quantity, string[]? MarkingCodes = null, decimal DiscountPercent = 0);
public sealed record CartReceipt(Guid Id, long TotalAmd, IReadOnlyList<SaleMovement> Lines, string? PaymentMethod = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TestFiscalReference = null);
public sealed record ReturnRequest(Guid RequestId, decimal Quantity, string[]? MarkingCodes = null, string? Reason = null,
    string? RefundPaymentMethod = null);
public sealed record Product(Guid Id, string Sku, string Name, long UnitPriceAmd, decimal Stock,
    Guid? CategoryId, string? CategoryName, Guid UnitId, string UnitName, string UnitCode,
    string? Barcode = null, string? DataMatrix = null, string? AtgCode = null, string? Gtin = null, bool RequiresMarking = false, decimal? CostPriceAmd = null,
    Guid? DiscountId = null, string? DiscountName = null, decimal DiscountPercent = 0);
public sealed record CashierProduct(Guid Id, string Sku, string Name, long UnitPriceAmd, decimal Stock,
    Guid? CategoryId, string? CategoryName, Guid UnitId, string UnitName, string UnitCode,
    string? Barcode, string? DataMatrix, string? AtgCode, string? Gtin, bool RequiresMarking,
    Guid? DiscountId, string? DiscountName, decimal DiscountPercent)
{
    public static CashierProduct From(Product product) => new(
        product.Id, product.Sku, product.Name, product.UnitPriceAmd, product.Stock,
        product.CategoryId, product.CategoryName, product.UnitId, product.UnitName, product.UnitCode,
        product.Barcode, product.DataMatrix, product.AtgCode, product.Gtin, product.RequiresMarking,
        product.DiscountId, product.DiscountName, product.DiscountPercent);
}
public sealed record ProductStock(Guid ProductId, decimal Quantity);
public sealed record StockMovement(Guid Id, Guid ProductId, decimal Quantity, decimal Stock);
public sealed record SaleMovement(Guid Id, Guid ProductId, decimal Quantity, decimal Stock, long UnitPriceAmd, long TotalAmd, SaleLinePricing? Pricing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TestFiscalReference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OriginalTestFiscalReference = null);

public sealed record SaleLinePricing(string UnitCode, string UnitName, long GrossAmd, decimal DiscountPercent, long DiscountAmd);
