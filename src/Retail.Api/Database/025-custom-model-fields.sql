CREATE TABLE dbo.CustomModelFields (
    ModelKey varchar(64) NOT NULL,
    FieldKey varchar(64) NOT NULL,
    Label nvarchar(200) NOT NULL,
    FieldType varchar(12) NOT NULL,
    TypeKey varchar(64) NOT NULL,
    FormPosition int NULL,
    TargetModelKey varchar(64) NULL,
    CONSTRAINT PK_CustomModelFields PRIMARY KEY (ModelKey, FieldKey),
    CONSTRAINT FK_CustomModelFields_Model FOREIGN KEY (ModelKey) REFERENCES dbo.CustomModels(ModelKey),
    CONSTRAINT FK_CustomModelFields_Target FOREIGN KEY (TargetModelKey) REFERENCES dbo.CustomModels(ModelKey),
    CONSTRAINT CK_CustomModelFields_Position CHECK (FormPosition BETWEEN 0 AND 10000),
    CONSTRAINT CK_CustomModelFields_Type CHECK (
        (FieldType IN ('text','multiline','integer','decimal','date','boolean') AND TargetModelKey IS NULL)
        OR (FieldType = 'reference' AND TargetModelKey IS NOT NULL)
    )
);

ALTER TABLE dbo.CustomModelRecords ADD FieldValues nvarchar(max) NOT NULL
    CONSTRAINT DF_CustomModelRecords_FieldValues DEFAULT (N'{}')
    CONSTRAINT CK_CustomModelRecords_FieldValues CHECK (ISJSON(FieldValues) = 1);
