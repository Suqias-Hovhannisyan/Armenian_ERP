IF OBJECT_ID('dbo.ListViewSettings', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ListViewSettings (
        ModelKey varchar(72) NOT NULL CONSTRAINT PK_ListViewSettings PRIMARY KEY,
        Rules nvarchar(max) NOT NULL
    );
END;
