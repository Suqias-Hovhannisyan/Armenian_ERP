SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.PurchaseLines','OrderUnitId') IS NULL
BEGIN
    ALTER TABLE dbo.PurchaseLines ADD OrderUnitId uniqueidentifier NULL;
    EXEC(N'UPDATE l SET OrderUnitId=p.UnitId FROM dbo.PurchaseLines l JOIN dbo.Products p ON p.Id=l.ProductId');
    EXEC(N'ALTER TABLE dbo.PurchaseLines ALTER COLUMN OrderUnitId uniqueidentifier NOT NULL');
    EXEC(N'ALTER TABLE dbo.PurchaseLines ADD CONSTRAINT FK_PurchaseLines_OrderUnit FOREIGN KEY(OrderUnitId) REFERENCES dbo.ProductUnits(Id)');
END;
COMMIT;
