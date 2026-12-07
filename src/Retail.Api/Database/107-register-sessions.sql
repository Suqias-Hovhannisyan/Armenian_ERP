ALTER TABLE dbo.PosRegisters ADD AccessPasswordHash nvarchar(500) NULL;
CREATE TABLE dbo.PosRegisterSessions (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    RegisterCode varchar(32) NOT NULL REFERENCES dbo.PosRegisters(Code),
    UserId nvarchar(450) NOT NULL,
    OpenedAtUtc datetimeoffset NOT NULL DEFAULT SYSUTCDATETIME(),
    ClosedAtUtc datetimeoffset NULL,
    NetCashAmd decimal(28,0) NULL
);
CREATE UNIQUE INDEX UX_PosRegisterSessions_Active ON dbo.PosRegisterSessions(RegisterCode) WHERE ClosedAtUtc IS NULL;
ALTER TABLE dbo.PosReceipts ADD RegisterSessionId uniqueidentifier NULL REFERENCES dbo.PosRegisterSessions(Id);
