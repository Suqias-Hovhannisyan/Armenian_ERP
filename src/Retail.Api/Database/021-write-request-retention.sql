SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.WriteRequests')
      AND name = N'IX_WriteRequests_CreatedAtUtc'
)
    CREATE INDEX IX_WriteRequests_CreatedAtUtc ON dbo.WriteRequests(CreatedAtUtc);
COMMIT;
