IF COL_LENGTH(N'dbo.Products', N'CostPriceAmd') IS NULL
    ALTER TABLE dbo.Products ADD CostPriceAmd bigint NULL
        CONSTRAINT CK_Products_CostPrice CHECK (CostPriceAmd BETWEEN 0 AND 1000000000);
