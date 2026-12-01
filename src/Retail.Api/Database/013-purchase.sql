SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.PurchaseSuppliers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PurchaseSettings(Id tinyint PRIMARY KEY CHECK(Id=1), AllowPartialReceipts bit NOT NULL);
    INSERT dbo.PurchaseSettings(Id,AllowPartialReceipts) VALUES(1,1);
    CREATE TABLE dbo.PurchaseSuppliers(Id uniqueidentifier PRIMARY KEY, Name nvarchar(160) NOT NULL UNIQUE);
    CREATE TABLE dbo.PurchaseOrders(Id uniqueidentifier PRIMARY KEY, Number bigint IDENTITY UNIQUE,
        SupplierId uniqueidentifier NOT NULL REFERENCES dbo.PurchaseSuppliers(Id),
        CreatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
    CREATE TABLE dbo.PurchaseLines(Id uniqueidentifier PRIMARY KEY, OrderId uniqueidentifier NOT NULL REFERENCES dbo.PurchaseOrders(Id),
        ProductId uniqueidentifier NOT NULL REFERENCES dbo.Products(Id), Quantity decimal(18,3) NOT NULL CHECK(Quantity>0),
        UnitPriceAmd bigint NOT NULL CHECK(UnitPriceAmd>=0), Received decimal(18,3) NOT NULL DEFAULT 0,
        UNIQUE(OrderId,ProductId), CHECK(Received BETWEEN 0 AND Quantity));
    CREATE TABLE dbo.PurchaseReceipts(MovementId uniqueidentifier PRIMARY KEY REFERENCES dbo.StockMovements(Id),
        LineId uniqueidentifier NOT NULL REFERENCES dbo.PurchaseLines(Id));
END;
COMMIT;
