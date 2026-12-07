ALTER TABLE dbo.PurchaseLines ADD SupplierId uniqueidentifier NULL
    CONSTRAINT FK_PurchaseLines_Supplier REFERENCES dbo.PurchaseSuppliers(Id);
