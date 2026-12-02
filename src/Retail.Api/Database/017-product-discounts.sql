SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SalesDiscounts', 'U') IS NULL
    CREATE TABLE dbo.SalesDiscounts (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        Name nvarchar(100) NOT NULL UNIQUE,
        PercentOff decimal(5,2) NOT NULL CHECK (PercentOff > 0 AND PercentOff <= 100)
    );
IF COL_LENGTH('dbo.Products', 'DiscountId') IS NULL
    ALTER TABLE dbo.Products ADD DiscountId uniqueidentifier NULL REFERENCES dbo.SalesDiscounts(Id);
COMMIT;
