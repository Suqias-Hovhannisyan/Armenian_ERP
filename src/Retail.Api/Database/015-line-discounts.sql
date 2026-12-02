SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Sales','DiscountPercent') IS NULL
    ALTER TABLE dbo.Sales ADD DiscountPercent decimal(5,2) NOT NULL DEFAULT 0 CHECK (DiscountPercent BETWEEN 0 AND 100);
IF COL_LENGTH('dbo.PurchaseLines','DiscountPercent') IS NULL
    ALTER TABLE dbo.PurchaseLines ADD DiscountPercent decimal(5,2) NOT NULL DEFAULT 0 CHECK (DiscountPercent BETWEEN 0 AND 100);
COMMIT;
