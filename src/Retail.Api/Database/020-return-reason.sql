SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.StockMovements', 'Reason') IS NULL
    ALTER TABLE dbo.StockMovements ADD Reason nvarchar(500) NULL;
COMMIT;
