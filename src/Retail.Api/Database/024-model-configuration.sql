ALTER TABLE dbo.CustomModels ADD ShowInMenu bit NOT NULL
    CONSTRAINT DF_CustomModels_ShowInMenu DEFAULT (0);

CREATE TABLE dbo.ModelFieldTypes (
    TypeKey varchar(64) NOT NULL CONSTRAINT PK_ModelFieldTypes PRIMARY KEY,
    Label nvarchar(200) NOT NULL,
    BaseType varchar(12) NOT NULL,
    CONSTRAINT CK_ModelFieldTypes_Base CHECK (BaseType IN ('text','multiline','integer','decimal','date','boolean','reference'))
);

ALTER TABLE dbo.ProductCustomFields ADD FieldTypeKey varchar(64) NULL
    CONSTRAINT FK_ProductCustomFields_FieldType REFERENCES dbo.ModelFieldTypes(TypeKey);

ALTER TABLE dbo.ProductCustomFields DROP CONSTRAINT CK_ProductCustomFields_Type;
ALTER TABLE dbo.ProductCustomFields ADD CONSTRAINT CK_ProductCustomFields_Type CHECK (
    (FieldType IN ('text','multiline','integer','decimal','date','boolean') AND TargetModelKey IS NULL)
    OR (FieldType = 'reference' AND TargetModelKey IS NOT NULL)
);
