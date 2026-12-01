IF COL_LENGTH(N'dbo.Products', N'CatalogDataMatrix') IS NULL
    ALTER TABLE dbo.Products ADD CatalogDataMatrix varchar(515) NULL;
