SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ProductCategories', N'U') IS NULL
    CREATE TABLE dbo.ProductCategories (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        Name nvarchar(100) NOT NULL UNIQUE
    );

IF OBJECT_ID(N'dbo.ProductUnits', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductUnits (
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        Code varchar(16) NOT NULL UNIQUE,
        Name nvarchar(100) NOT NULL UNIQUE
    );
    INSERT INTO dbo.ProductUnits (Id, Code, Name) VALUES
        ('00000000-0000-0000-0000-000000000001', 'UNIT', N'Հատ'),
        ('00000000-0000-0000-0000-000000000002', 'KG', N'Կիլոգրամ'),
        ('00000000-0000-0000-0000-000000000003', 'L', N'Լիտր');
END;

IF COL_LENGTH('dbo.Products', 'CategoryId') IS NULL
    ALTER TABLE dbo.Products ADD CategoryId uniqueidentifier NULL
        CONSTRAINT FK_Products_Category REFERENCES dbo.ProductCategories(Id);

IF COL_LENGTH('dbo.Products', 'UnitId') IS NULL
    ALTER TABLE dbo.Products ADD UnitId uniqueidentifier NOT NULL
        CONSTRAINT DF_Products_UnitId DEFAULT ('00000000-0000-0000-0000-000000000001')
        CONSTRAINT FK_Products_Unit REFERENCES dbo.ProductUnits(Id);

COMMIT TRANSACTION;
