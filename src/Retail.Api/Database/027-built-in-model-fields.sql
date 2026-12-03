CREATE TABLE dbo.BuiltInModelFields (
    ModelKey varchar(64) NOT NULL,
    FieldKey varchar(64) NOT NULL,
    Label nvarchar(200) NOT NULL,
    FieldType varchar(12) NOT NULL,
    TypeKey varchar(64) NOT NULL,
    FormPosition int NULL,
    TargetModelKey varchar(64) NULL,
    CONSTRAINT PK_BuiltInModelFields PRIMARY KEY (ModelKey, FieldKey),
    CONSTRAINT FK_BuiltInModelFields_Target FOREIGN KEY (TargetModelKey) REFERENCES dbo.CustomModels(ModelKey),
    CONSTRAINT CK_BuiltInModelFields_Position CHECK (FormPosition BETWEEN 0 AND 10000)
);
CREATE TABLE dbo.BuiltInModelValues (
    ModelKey varchar(64) NOT NULL,
    RowKey char(64) NOT NULL,
    FieldKey varchar(64) NOT NULL,
    ValueJson nvarchar(max) NOT NULL,
    TargetModelKey varchar(64) NULL,
    TargetRecordId uniqueidentifier NULL,
    CONSTRAINT PK_BuiltInModelValues PRIMARY KEY (ModelKey, RowKey, FieldKey),
    CONSTRAINT FK_BuiltInModelValues_Field FOREIGN KEY (ModelKey, FieldKey) REFERENCES dbo.BuiltInModelFields(ModelKey, FieldKey),
    CONSTRAINT FK_BuiltInModelValues_Target FOREIGN KEY (TargetModelKey, TargetRecordId)
        REFERENCES dbo.CustomModelRecords(ModelKey, Id)
);
