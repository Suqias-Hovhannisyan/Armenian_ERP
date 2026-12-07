CREATE TABLE dbo.StockLots (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    ProductId uniqueidentifier NOT NULL REFERENCES dbo.Products(Id),
    ReceiptMovementId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.StockMovements(Id),
    LotCode nvarchar(64) NOT NULL,
    ExpiryDate date NOT NULL,
    ReceivedQuantity decimal(19,3) NOT NULL,
    RemainingQuantity decimal(19,3) NOT NULL,
    CONSTRAINT CK_StockLots_Quantities CHECK (ReceivedQuantity>0 AND RemainingQuantity BETWEEN 0 AND ReceivedQuantity)
);
CREATE INDEX IX_StockLots_ProductExpiry ON dbo.StockLots(ProductId,ExpiryDate,Id);
CREATE TABLE dbo.StockLotSales (
    SaleId uniqueidentifier NOT NULL REFERENCES dbo.Sales(Id),
    LotId uniqueidentifier NOT NULL REFERENCES dbo.StockLots(Id),
    AllocationNumber int NOT NULL,
    Quantity decimal(19,3) NOT NULL,
    ReturnedQuantity decimal(19,3) NOT NULL DEFAULT 0,
    CONSTRAINT PK_StockLotSales PRIMARY KEY (SaleId,LotId),
    CONSTRAINT CK_StockLotSales_Quantities CHECK (Quantity>0 AND ReturnedQuantity BETWEEN 0 AND Quantity)
);
