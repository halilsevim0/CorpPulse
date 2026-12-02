/* =====================================================================
   CorpPulse - Sprint 1: Database & Tables
   Run order: 01_create_tables.sql -> 02_seed_data.sql -> 03_views.sql
   ===================================================================== */

IF DB_ID('CorpPulseDB') IS NULL
    CREATE DATABASE CorpPulseDB;
GO

USE CorpPulseDB;
GO

-- Drop in reverse FK order so the script can be re-run safely.
DROP TABLE IF EXISTS dbo.InvoiceDetails;
DROP TABLE IF EXISTS dbo.Invoices;
DROP TABLE IF EXISTS dbo.Products;
DROP TABLE IF EXISTS dbo.Customers;
GO

CREATE TABLE dbo.Customers (
    CustomerId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
    CompanyName  NVARCHAR(150)     NOT NULL,
    Segment      VARCHAR(20)       NOT NULL
        CONSTRAINT CK_Customers_Segment CHECK (Segment IN ('Enterprise', 'SME')),
    Industry     NVARCHAR(50)      NOT NULL,
    CreatedDate  DATE              NOT NULL,
    IsActive     BIT               NOT NULL CONSTRAINT DF_Customers_IsActive DEFAULT (1)
);

CREATE TABLE dbo.Products (
    ProductId    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Products PRIMARY KEY,
    ProductName  NVARCHAR(100)     NOT NULL,
    Category     NVARCHAR(50)      NOT NULL,
    UnitCost     DECIMAL(18,2)     NOT NULL CONSTRAINT CK_Products_UnitCost  CHECK (UnitCost  >= 0),
    ListPrice    DECIMAL(18,2)     NOT NULL CONSTRAINT CK_Products_ListPrice CHECK (ListPrice >= 0)
);

CREATE TABLE dbo.Invoices (
    InvoiceId    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Invoices PRIMARY KEY,
    CustomerId   INT               NOT NULL
        CONSTRAINT FK_Invoices_Customers REFERENCES dbo.Customers(CustomerId),
    InvoiceDate  DATE              NOT NULL,
    DueDate      DATE              NOT NULL,
    PaidDate     DATE              NULL,          -- NULL = not paid yet
    Status       VARCHAR(10)       NOT NULL
        CONSTRAINT CK_Invoices_Status CHECK (Status IN ('Paid', 'Pending', 'Overdue')),
    CONSTRAINT CK_Invoices_DueAfterInvoice CHECK (DueDate >= InvoiceDate),
    -- Business consistency: 'Paid' <=> PaidDate is filled.
    CONSTRAINT CK_Invoices_PaidConsistency CHECK (
        (Status = 'Paid' AND PaidDate IS NOT NULL) OR
        (Status <> 'Paid' AND PaidDate IS NULL)
    )
);

CREATE TABLE dbo.InvoiceDetails (
    DetailId        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InvoiceDetails PRIMARY KEY,
    InvoiceId       INT               NOT NULL
        CONSTRAINT FK_InvoiceDetails_Invoices REFERENCES dbo.Invoices(InvoiceId),
    ProductId       INT               NOT NULL
        CONSTRAINT FK_InvoiceDetails_Products REFERENCES dbo.Products(ProductId),
    Quantity        INT               NOT NULL CONSTRAINT CK_InvoiceDetails_Qty CHECK (Quantity > 0),
    UnitPrice       DECIMAL(18,2)     NOT NULL,   -- price actually charged (before discount)
    DiscountRate    DECIMAL(5,4)      NOT NULL    -- 0.1500 = 15%
        CONSTRAINT CK_InvoiceDetails_Discount CHECK (DiscountRate BETWEEN 0 AND 1),
    UnitCostAtSale  DECIMAL(18,2)     NOT NULL    -- cost snapshot: Products.UnitCost can change later
);
GO

-- Indexes on FK columns: every analysis joins through these.
CREATE INDEX IX_Invoices_CustomerId       ON dbo.Invoices(CustomerId) INCLUDE (InvoiceDate, Status);
CREATE INDEX IX_Invoices_Status           ON dbo.Invoices(Status)     INCLUDE (CustomerId, DueDate);
CREATE INDEX IX_InvoiceDetails_InvoiceId  ON dbo.InvoiceDetails(InvoiceId);
CREATE INDEX IX_InvoiceDetails_ProductId  ON dbo.InvoiceDetails(ProductId);
GO
