CREATE TABLE dbo.PosRegisters (
    Code varchar(32) NOT NULL PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    DeviceModel nvarchar(100) NULL
);
ALTER TABLE dbo.PosReceipts ADD TestFiscalReference varchar(40) NULL;
CREATE TABLE dbo.PosTestFiscalReturns (
    MovementId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.StockMovements(Id),
    ReceiptId uniqueidentifier NOT NULL REFERENCES dbo.PosReceipts(Id),
    TestFiscalReference varchar(40) NOT NULL UNIQUE
);
