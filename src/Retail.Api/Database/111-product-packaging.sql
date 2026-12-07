CREATE TABLE dbo.ProductPackages (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    ProductId uniqueidentifier NOT NULL REFERENCES dbo.Products(Id),
    Name nvarchar(100) NOT NULL,
    Barcode varchar(64) NOT NULL,
    BarcodeLookup varchar(64) NOT NULL UNIQUE,
    UnitsPerPackage decimal(19,3) NOT NULL CHECK (UnitsPerPackage > 1 AND UnitsPerPackage <= 1000000)
);
CREATE INDEX IX_ProductPackages_Product ON dbo.ProductPackages(ProductId);
