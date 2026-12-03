using Retail.Contracts;

namespace Retail.Pos.Windows;

internal sealed record Product(Guid Id, string Sku, string Name, long UnitPriceAmd, decimal DiscountPercent = 0)
{
    public string Label => $"{Name} · {Sku}";

    public static Product From(CashierProduct product) =>
        new(product.Id, product.Sku, product.Name, product.UnitPriceAmd, product.DiscountPercent);
}
internal sealed record Identifiers(string? Gtin, bool RequiresMarking);
internal sealed record CartItem(Product Product, decimal Quantity, string[] Codes, decimal DiscountPercent = 0)
{
    public decimal Total => decimal.Round(Product.UnitPriceAmd * Quantity * (1 - DiscountPercent / 100m), 0, MidpointRounding.AwayFromZero);
}
internal sealed record Checkout(Guid RequestId, CartItem[] Items, string ManualDiscountReason = "");
internal sealed record SaleReceipt(Guid Id, long TotalAmd, ReceiptLine[] Lines);
internal sealed record ReceiptLine(Guid Id, Guid ProductId, decimal Quantity, long TotalAmd);
internal sealed record UserAccount(string Email, string? Role);
internal sealed record IdentityTokens(string AccessToken, string RefreshToken);
