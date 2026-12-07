ALTER TABLE dbo.StockMovements ADD RefundPaymentMethod varchar(8) NULL
    CONSTRAINT CK_StockMovements_RefundPaymentMethod CHECK (
        RefundPaymentMethod IS NULL OR (Kind='return' AND RefundPaymentMethod IN ('cash','card'))
    );
ALTER TABLE dbo.CashDayClosures ADD CashReturnsAmd decimal(28,0) NOT NULL
    CONSTRAINT DF_CashDayClosures_CashReturnsAmd DEFAULT (0);
