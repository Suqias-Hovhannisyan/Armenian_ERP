ALTER TABLE dbo.PurchaseSuppliers ADD Phone nvarchar(40) NULL, Email nvarchar(254) NULL, Address nvarchar(500) NULL;
DECLARE @supplierFk sysname = (
    SELECT name FROM sys.foreign_keys
    WHERE parent_object_id=OBJECT_ID('dbo.PurchaseOrders') AND referenced_object_id=OBJECT_ID('dbo.PurchaseSuppliers')
);
IF @supplierFk IS NOT NULL
BEGIN
    DECLARE @dropSupplierFk nvarchar(512) = N'ALTER TABLE dbo.PurchaseOrders DROP CONSTRAINT ' + QUOTENAME(@supplierFk);
    EXEC sys.sp_executesql @dropSupplierFk;
END;
ALTER TABLE dbo.PurchaseOrders ALTER COLUMN SupplierId uniqueidentifier NULL;
ALTER TABLE dbo.PurchaseOrders ADD CONSTRAINT FK_PurchaseOrders_Supplier
    FOREIGN KEY (SupplierId) REFERENCES dbo.PurchaseSuppliers(Id);

CREATE TABLE dbo.ProductSuppliers (
    ProductId uniqueidentifier NOT NULL REFERENCES dbo.Products(Id) ON DELETE CASCADE,
    SupplierId uniqueidentifier NOT NULL REFERENCES dbo.PurchaseSuppliers(Id) ON DELETE CASCADE,
    CONSTRAINT PK_ProductSuppliers PRIMARY KEY (ProductId, SupplierId)
);
