ALTER TABLE dbo.CashDayClosures DROP CONSTRAINT CK_CashDayClosures_Hours;
EXEC sys.sp_rename N'dbo.CashDayClosures.StartHour', N'StartMinute', N'COLUMN';
EXEC sys.sp_rename N'dbo.CashDayClosures.EndHour', N'EndMinute', N'COLUMN';
GO

UPDATE dbo.CashDayClosures SET StartMinute=StartMinute*60, EndMinute=EndMinute*60;
ALTER TABLE dbo.CashDayClosures WITH CHECK ADD CONSTRAINT CK_CashDayClosures_Minutes
    CHECK (StartMinute>=0 AND EndMinute<=1440 AND StartMinute<EndMinute);
