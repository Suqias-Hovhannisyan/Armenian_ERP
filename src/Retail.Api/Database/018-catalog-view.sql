SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.CatalogViewFields','U') IS NULL
BEGIN
    CREATE TABLE dbo.CatalogViewFields (
        FieldKey varchar(32) PRIMARY KEY, CanGroup bit NOT NULL, CanSort bit NOT NULL
    );
    INSERT dbo.CatalogViewFields VALUES
        ('category',1,1),('unit',1,0),('discount',1,0),('sku',0,1),('name',0,1),
        ('stock',0,1),('price',0,1),('cost',0,0),('atg',0,0),('barcode',0,0),
        ('gtin',0,0),('marked',0,0),('discountPercent',0,0),('dataMatrix',0,0);
END;
COMMIT;
