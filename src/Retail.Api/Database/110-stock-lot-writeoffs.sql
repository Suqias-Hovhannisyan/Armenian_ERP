CREATE TABLE dbo.StockLotWriteOffs (
    MovementId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.StockMovements(Id),
    LotId uniqueidentifier NOT NULL REFERENCES dbo.StockLots(Id)
);
CREATE INDEX IX_StockLotWriteOffs_LotId ON dbo.StockLotWriteOffs(LotId);
