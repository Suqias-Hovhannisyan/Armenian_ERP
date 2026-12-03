CREATE TABLE dbo.ModelPrintSettings (
    ModelKey varchar(72) NOT NULL CONSTRAINT PK_ModelPrintSettings PRIMARY KEY,
    HiddenFields nvarchar(max) NOT NULL CONSTRAINT CK_ModelPrintSettings_Json CHECK (ISJSON(HiddenFields) = 1)
);
