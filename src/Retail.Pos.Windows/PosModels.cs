using Retail.Contracts;

namespace Retail.Pos.Windows;

internal sealed record Product(Guid Id, string Sku, string Name, long UnitPriceAmd, decimal DiscountPercent = 0,
    string? Barcode = null, string? Gtin = null, bool RequiresMarking = false)
{
    public string Label => $"{Name} · {Sku}";

    public static Product From(CashierProduct product) =>
        new(product.Id, product.Sku, product.Name, product.UnitPriceAmd, product.DiscountPercent, product.Barcode, product.Gtin, product.RequiresMarking);
}
internal sealed record CartItem(Product Product, decimal Quantity, string[] Codes, decimal DiscountPercent = 0)
{
    public decimal Total => decimal.Round(Product.UnitPriceAmd * Quantity * (1 - DiscountPercent / 100m), 0, MidpointRounding.AwayFromZero);
}
internal sealed record Checkout(Guid RequestId, CartItem[] Items, string ManualDiscountReason = "", bool UseServerDiscount = false, string? TestCardOutcome = null, string? PaymentMethod = null, string? RegisterCode = null, Guid? RegisterSessionId = null);
internal sealed record SaleReceipt(Guid Id, long TotalAmd, Retail.Contracts.SaleMovement[] Lines, string? TestFiscalReference = null);
internal sealed record UserAccount(string Email, string? Role);
internal sealed record IdentityTokens(string AccessToken, string RefreshToken);

internal sealed record SavedRegisterSession(string Employee, Retail.Contracts.RegisterSession Session);
