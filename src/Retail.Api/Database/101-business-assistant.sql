ALTER TABLE dbo.Sales ADD UnitCostAtSaleAmd decimal(19,6) NULL;
ALTER TABLE dbo.PosReceipts ADD PaymentMethod varchar(12) NULL
    CONSTRAINT CK_PosReceipts_PaymentMethod CHECK (PaymentMethod IN ('cash','card','test_card'));
CREATE TABLE dbo.StockExpiryChecks (
    ProductId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.Products(Id) ON DELETE CASCADE,
    ExpiryDate date NOT NULL
);
CREATE TABLE dbo.CashDayClosures (
    BusinessDate date NOT NULL,
    StartHour int NOT NULL,
    EndHour int NOT NULL,
    ClosedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    ClosedBy nvarchar(256) NULL,
    OpeningAmd decimal(19,0) NOT NULL,
    CashAdjustmentAmd decimal(19,0) NOT NULL,
    CountedCashAmd decimal(19,0) NOT NULL,
    CashSalesAmd decimal(28,0) NOT NULL,
    CardSalesAmd decimal(28,0) NOT NULL,
    UnknownSalesAmd decimal(28,0) NOT NULL,
    TestSalesAmd decimal(28,0) NOT NULL,
    ReturnsAmd decimal(28,0) NOT NULL,
    CONSTRAINT PK_CashDayClosures PRIMARY KEY (BusinessDate,StartHour,EndHour),
    CONSTRAINT CK_CashDayClosures_Hours CHECK (StartHour>=0 AND EndHour<=24 AND StartHour<EndHour)
);
