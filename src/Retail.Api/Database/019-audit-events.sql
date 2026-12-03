SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.AuditEvents', 'U') IS NULL
    CREATE TABLE dbo.AuditEvents (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_AuditEvents PRIMARY KEY,
        ActorUserId nvarchar(450) NULL,
        ActorEmail nvarchar(256) NULL,
        Action nvarchar(200) NOT NULL,
        EntityId uniqueidentifier NOT NULL,
        OldValue nvarchar(max) NULL,
        NewValue nvarchar(max) NULL,
        OccurredAtUtc datetime2(3) NOT NULL CONSTRAINT DF_AuditEvents_OccurredAtUtc DEFAULT SYSUTCDATETIME()
    );
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.AuditEvents') AND name='IX_AuditEvents_OccurredAtUtc')
    CREATE INDEX IX_AuditEvents_OccurredAtUtc ON dbo.AuditEvents(OccurredAtUtc DESC);
COMMIT;
