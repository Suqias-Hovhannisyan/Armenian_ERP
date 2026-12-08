namespace Retail.Contracts;

public sealed record UnbilledReceipt(Guid Id, Guid SupplierId, string Supplier, string Product, long OrderNumber, decimal Quantity,
    string? LotCode = null, decimal? LotRemainingQuantity = null);
public sealed record SupplierInvoiceRow(Guid Id, Guid SupplierId, string Supplier, string InvoiceNumber,
    DateOnly InvoiceDate, long TotalAmd, long PaidAmd)
{
    public long BalanceAmd => TotalAmd - PaidAmd;
}
public sealed record SupplierPayablesView(UnbilledReceipt[] Receipts, SupplierInvoiceRow[] Invoices);
public sealed record SupplierInvoiceRequest(Guid RequestId, Guid SupplierId, string? InvoiceNumber,
    DateOnly InvoiceDate, long TotalAmd, Guid[]? ReceiptIds);
public sealed record SupplierPaymentRequest(Guid RequestId, DateOnly PaymentDate, long AmountAmd, string? Reference);

public sealed record SupplierInvoiceReceipt(Guid Id, long OrderNumber, string Product, decimal Quantity,
    string? LotCode = null, decimal? LotRemainingQuantity = null);
public sealed record SupplierPaymentRow(Guid Id, DateOnly PaymentDate, long AmountAmd, string Reference);
public sealed record SupplierInvoiceHistory(SupplierInvoiceRow Invoice, SupplierInvoiceReceipt[] Receipts,
    SupplierPaymentRow[] Payments);
