SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Sales', 'CashierUserId') IS NULL
    ALTER TABLE dbo.Sales ADD CashierUserId nvarchar(450) NULL;

IF COL_LENGTH('dbo.Sales', 'CashierEmail') IS NULL
    ALTER TABLE dbo.Sales ADD CashierEmail nvarchar(256) NULL;

COMMIT TRANSACTION;
