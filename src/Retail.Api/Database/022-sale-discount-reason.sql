SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Sales', N'DiscountReason') IS NULL
    ALTER TABLE dbo.Sales ADD DiscountReason nvarchar(500) NULL;
COMMIT;
