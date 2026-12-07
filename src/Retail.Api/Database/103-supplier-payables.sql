CREATE TABLE dbo.SupplierInvoices (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    SupplierId uniqueidentifier NOT NULL REFERENCES dbo.PurchaseSuppliers(Id),
    InvoiceNumber nvarchar(100) NOT NULL,
    InvoiceDate date NOT NULL,
    TotalAmd bigint NOT NULL CHECK (TotalAmd > 0),
    UNIQUE (SupplierId, InvoiceNumber)
);
CREATE TABLE dbo.SupplierInvoiceReceipts (
    MovementId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.PurchaseReceipts(MovementId),
    InvoiceId uniqueidentifier NOT NULL REFERENCES dbo.SupplierInvoices(Id)
);
CREATE TABLE dbo.SupplierInvoicePayments (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    InvoiceId uniqueidentifier NOT NULL REFERENCES dbo.SupplierInvoices(Id),
    PaymentDate date NOT NULL,
    AmountAmd bigint NOT NULL CHECK (AmountAmd > 0),
    Reference nvarchar(200) NOT NULL
);
CREATE INDEX IX_SupplierInvoicePayments_InvoiceId ON dbo.SupplierInvoicePayments(InvoiceId);
