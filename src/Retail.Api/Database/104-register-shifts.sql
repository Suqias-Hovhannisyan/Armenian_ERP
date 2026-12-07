ALTER TABLE dbo.PosReceipts ADD RegisterCode varchar(32) NULL;
GO

CREATE INDEX IX_PosReceipts_RegisterCode ON dbo.PosReceipts(RegisterCode) WHERE RegisterCode IS NOT NULL;
ALTER TABLE dbo.CashDayClosures ADD RegisterCode varchar(32) NOT NULL
    CONSTRAINT DF_CashDayClosures_RegisterCode DEFAULT ('');
GO

ALTER TABLE dbo.CashDayClosures DROP CONSTRAINT PK_CashDayClosures;
ALTER TABLE dbo.CashDayClosures ADD CONSTRAINT PK_CashDayClosures PRIMARY KEY (BusinessDate,RegisterCode,StartHour,EndHour);
