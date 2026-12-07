ALTER TABLE dbo.StockMovements DROP CONSTRAINT CK_StockMovements_Details;
ALTER TABLE dbo.StockMovements WITH CHECK ADD CONSTRAINT CK_StockMovements_Details CHECK (
    (Kind = 'receipt' AND QuantityDelta > 0 AND SaleId IS NULL AND UnitPriceAmd IS NULL AND TotalAmd IS NULL)
    OR (Kind = 'sale' AND QuantityDelta < 0 AND SaleId IS NOT NULL AND UnitPriceAmd IS NOT NULL AND TotalAmd IS NOT NULL)
    OR (Kind = 'return' AND QuantityDelta > 0 AND SaleId IS NOT NULL AND UnitPriceAmd IS NOT NULL AND TotalAmd IS NOT NULL)
    OR (Kind IN ('count', 'writeoff') AND QuantityDelta <> 0
        AND (Kind = 'count' OR QuantityDelta < 0)
        AND SaleId IS NULL AND UnitPriceAmd IS NULL AND TotalAmd IS NULL
        AND Reason IS NOT NULL AND LEN(Reason) > 0)
);
