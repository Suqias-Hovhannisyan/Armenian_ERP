namespace Retail.Contracts;

public sealed record InventoryValuation(long StockedProducts, long ProductsWithoutCost,
    decimal KnownCostAmd, decimal SaleValueAmd, decimal KnownCostSaleValueAmd)
{
    public decimal EstimatedGrossProfitAmd => KnownCostSaleValueAmd - KnownCostAmd;
}

public sealed record EmployeeSalesTotal(string? Employee, long ReceiptCount, decimal SalesAmd, decimal ReturnsAmd)
{
    public decimal NetAmd => SalesAmd - ReturnsAmd;
}

public sealed record MonthlySalesTotal(DateOnly Month, decimal SalesAmd);
