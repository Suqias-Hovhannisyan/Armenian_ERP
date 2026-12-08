ALTER TABLE dbo.StockMovements DROP CONSTRAINT CK_StockMovements_Details;
ALTER TABLE dbo.StockMovements WITH CHECK ADD CONSTRAINT CK_StockMovements_Details CHECK (
    (Kind = 'receipt' AND QuantityDelta > 0 AND SaleId IS NULL AND UnitPriceAmd IS NULL AND TotalAmd IS NULL)
    OR (Kind = 'sale' AND QuantityDelta < 0 AND SaleId IS NOT NULL AND UnitPriceAmd IS NOT NULL AND TotalAmd IS NOT NULL)
    OR (Kind = 'return' AND QuantityDelta > 0 AND SaleId IS NOT NULL AND UnitPriceAmd IS NOT NULL AND TotalAmd IS NOT NULL)
    OR (Kind IN ('count', 'writeoff', 'supret') AND QuantityDelta <> 0
        AND (Kind = 'count' OR QuantityDelta < 0)
        AND SaleId IS NULL AND UnitPriceAmd IS NULL AND TotalAmd IS NULL
        AND Reason IS NOT NULL AND LEN(Reason) > 0)
);

CREATE TABLE dbo.SupplierReturns (
    MovementId uniqueidentifier PRIMARY KEY REFERENCES dbo.StockMovements(Id),
    ReceiptId uniqueidentifier NOT NULL REFERENCES dbo.SupplierInvoiceReceipts(MovementId),
    InvoiceId uniqueidentifier NOT NULL REFERENCES dbo.SupplierInvoices(Id),
    CreditAmd bigint NOT NULL CHECK (CreditAmd >= 0)
);
CREATE INDEX IX_SupplierReturns_Invoice ON dbo.SupplierReturns(InvoiceId);
CREATE INDEX IX_SupplierReturns_Receipt ON dbo.SupplierReturns(ReceiptId);
