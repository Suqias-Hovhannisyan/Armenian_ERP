SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('dbo.Products') AND name='CostPriceAmd' AND system_type_id=TYPE_ID('bigint'))
BEGIN
    ALTER TABLE dbo.Products DROP CONSTRAINT CK_Products_CostPrice;
    ALTER TABLE dbo.Products ALTER COLUMN CostPriceAmd decimal(19,6) NULL;
    ALTER TABLE dbo.Products ADD CONSTRAINT CK_Products_CostPrice CHECK (CostPriceAmd BETWEEN 0 AND 1000000000);
END;
COMMIT;
