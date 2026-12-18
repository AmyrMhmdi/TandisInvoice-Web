-- DB-independent InvoiceRowMapper storage shape. NOT EXECUTED OR SQL-SERVER-VALIDATED.
-- Run once after 001, in SQLCMD mode, on an explicitly selected isolated test DB.
-- This adds tables only: no import, issuing, numbering allocation, or application grants.
-- No IDENTITY/SEQUENCE/default values: mapped values and historical metadata must be supplied explicitly.
-- Historical metadata: InvoiceMigration (Invoices) and InitialSchema (InvoiceItems).
-- SQLite TEXT maps to nvarchar(max), preserving exact strings and nullability, not datetime conversions.
-- V1 defaults ('IRR' / strftime UTC now) are not used to fabricate missing imported values.
-- These extra source columns are outside InvoiceRowMapper; a future adapter must carry them explicitly.
-- InvoiceReplacementRow requires its own child table to preserve the full document.
--
-- BLOCKERS before any real storage/issuance:
-- * Legacy number spellings/collisions across application and historical sources need
--   a separate, non-destructive inventory and reservation design. InvoiceNumber is
--   raw Unicode text, NOT UNIQUE, normalized, truncated, or converted to a numeric key.
-- * CompanyBankAccounts does not exist in 001. BankAccountId is retained without a
--   fabricated target/FK; add the reviewed bank schema/FK before enabling writes.
-- * Audit, status/reporting history, revisions archive, transactional ID allocation,
--   numbering locks, idempotency, permissions and controlled writes are still pending.
-- * ItemCount/ReplacementCount and contiguous child positions require atomic write/
--   read procedures; CHECK cannot enforce these cross-table invariants by itself.
-- * Mapper parity fixtures may intentionally contain financially inconsistent values;
--   they are not valid-business-document SQL insertion fixtures.
--
-- String values retain full nvarchar(max) content, including historical County.
-- Parent/reference display snapshots are independent of the authoritative
-- ReplacesInvoiceId: do not manufacture relationships from snapshot fields.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
GO

CREATE TABLE dbo.Invoices (
    Id bigint NOT NULL CONSTRAINT PK_Invoices PRIMARY KEY,
    Revision bigint NOT NULL CONSTRAINT CK_Invoices_Revision CHECK (Revision >= 0),
    ItemCount int NOT NULL CONSTRAINT CK_Invoices_ItemCount CHECK (ItemCount >= 0),
    ReplacementCount int NOT NULL CONSTRAINT CK_Invoices_ReplacementCount CHECK (ReplacementCount >= 0),
    Status nvarchar(max) NOT NULL CONSTRAINT CK_Invoices_Status CHECK (
        (DATALENGTH(Status) = DATALENGTH(N'Draft') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Draft'))
        OR (DATALENGTH(Status) = DATALENGTH(N'Issued') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Issued'))
        OR (DATALENGTH(Status) = DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Cancelled'))),
    InvoiceNumber nvarchar(max) NULL,
    ProposedInvoiceNumber bigint NULL CONSTRAINT CK_Invoices_Proposal CHECK (
        ProposedInvoiceNumber IS NULL OR ProposedInvoiceNumber > 0),
    BankAccountId bigint NULL,
    RequiresRevisedOutput bit NOT NULL,
    ExcelState nvarchar(max) NULL,
    ExcelError nvarchar(max) NULL,
    ExcelWorkbookPath nvarchar(max) NULL,
    ExcelUpdatedAt nvarchar(max) NULL,
    ExcelNeedsRecovery bit NULL,
    CancelledAt nvarchar(max) NULL,
    CancellationReason nvarchar(max) NOT NULL,
    CancelledBy nvarchar(max) NOT NULL,
    ReplacesInvoiceId bigint NULL,
    ParentReferenceId bigint NULL,
    ParentReferenceNumber nvarchar(max) NULL,
    ParentReferenceStatus nvarchar(max) NULL,
    [Date] date NOT NULL,
    IssuedAt nvarchar(max) NULL,
    IssuedBy nvarchar(max) NULL,
    CreatedAt nvarchar(max) NOT NULL,
    UpdatedAt nvarchar(max) NOT NULL,
    CurrencyCode nvarchar(max) NOT NULL,
    CustomerId bigint NULL,
    CustomerName nvarchar(max) NOT NULL,
    CustomerPersonType nvarchar(max) NOT NULL,
    CustomerNationalIdentifier nvarchar(max) NOT NULL,
    CustomerEconomicNumber nvarchar(max) NOT NULL,
    CustomerPostalCode nvarchar(max) NOT NULL,
    CustomerProvince nvarchar(max) NOT NULL,
    CustomerCounty nvarchar(max) NOT NULL,
    CustomerCity nvarchar(max) NOT NULL,
    CustomerAddress nvarchar(max) NOT NULL,
    CustomerPhone nvarchar(max) NOT NULL,
    -- Opaque text: preserve raw JSON/whitespace, including the empty draft value.
    -- Core validation belongs to future controlled write paths, not JSON reserialization.
    CompanySnapshotJson nvarchar(max) NOT NULL,
    TaxBasisPoints int NOT NULL CONSTRAINT CK_Invoices_TaxRate CHECK (TaxBasisPoints BETWEEN 0 AND 10000),
    ContractNumber nvarchar(max) NOT NULL,
    Description nvarchar(max) NOT NULL,
    SaleType nvarchar(max) NOT NULL CONSTRAINT CK_Invoices_SaleType CHECK (
        (DATALENGTH(SaleType) = DATALENGTH(N'Cash') AND CONVERT(varbinary(max), SaleType) = CONVERT(varbinary(max), N'Cash'))
        OR (DATALENGTH(SaleType) = DATALENGTH(N'Credit') AND CONVERT(varbinary(max), SaleType) = CONVERT(varbinary(max), N'Credit'))),
    Notes nvarchar(max) NOT NULL,
    Gross bigint NOT NULL,
    Discount bigint NOT NULL,
    Net bigint NOT NULL,
    Tax bigint NOT NULL,
    Final bigint NOT NULL,
    CONSTRAINT FK_Invoices_Customer FOREIGN KEY (CustomerId) REFERENCES dbo.Customers(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_Invoices_Replaces FOREIGN KEY (ReplacesInvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION,
    CONSTRAINT CK_Invoices_NotSelfReplacement CHECK (ReplacesInvoiceId IS NULL OR ReplacesInvoiceId <> Id),
    CONSTRAINT CK_Invoices_Amounts CHECK (
        Gross >= 0 AND Discount >= 0 AND Discount <= Gross AND Tax >= 0
        AND CONVERT(decimal(38,0), Net) = CONVERT(decimal(38,0), Gross) - CONVERT(decimal(38,0), Discount)
        AND CONVERT(decimal(38,0), Final) = CONVERT(decimal(38,0), Net) + CONVERT(decimal(38,0), Tax)),
    CONSTRAINT CK_Invoices_ExcelShape CHECK (
        (ExcelState IS NULL AND ExcelError IS NULL AND ExcelWorkbookPath IS NULL
            AND ExcelUpdatedAt IS NULL AND ExcelNeedsRecovery IS NULL)
        OR (ExcelState IS NOT NULL AND ExcelError IS NOT NULL AND ExcelWorkbookPath IS NOT NULL
            AND ExcelUpdatedAt IS NOT NULL AND ExcelNeedsRecovery IS NOT NULL)),
    CONSTRAINT CK_Invoices_ExcelState CHECK (ExcelState IS NULL
        OR (DATALENGTH(ExcelState) = DATALENGTH(N'Pending') AND CONVERT(varbinary(max), ExcelState) = CONVERT(varbinary(max), N'Pending'))
        OR (DATALENGTH(ExcelState) = DATALENGTH(N'Completed') AND CONVERT(varbinary(max), ExcelState) = CONVERT(varbinary(max), N'Completed'))
        OR (DATALENGTH(ExcelState) = DATALENGTH(N'Failed') AND CONVERT(varbinary(max), ExcelState) = CONVERT(varbinary(max), N'Failed'))),
    CONSTRAINT CK_Invoices_ParentShape CHECK (
        (ParentReferenceId IS NULL AND ParentReferenceNumber IS NULL AND ParentReferenceStatus IS NULL)
        OR (ParentReferenceId IS NOT NULL AND ParentReferenceStatus IS NOT NULL)),
    CONSTRAINT CK_Invoices_ParentStatus CHECK (ParentReferenceStatus IS NULL
        OR (DATALENGTH(ParentReferenceStatus) = DATALENGTH(N'Draft') AND CONVERT(varbinary(max), ParentReferenceStatus) = CONVERT(varbinary(max), N'Draft'))
        OR (DATALENGTH(ParentReferenceStatus) = DATALENGTH(N'Issued') AND CONVERT(varbinary(max), ParentReferenceStatus) = CONVERT(varbinary(max), N'Issued'))
        OR (DATALENGTH(ParentReferenceStatus) = DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max), ParentReferenceStatus) = CONVERT(varbinary(max), N'Cancelled')))
);
GO

CREATE TABLE dbo.InvoiceItems (
    InvoiceId bigint NOT NULL,
    LineNumber int NOT NULL CONSTRAINT CK_InvoiceItems_Position CHECK (LineNumber > 0),
    ProductId bigint NULL,
    ProductName nvarchar(max) NOT NULL,
    ProductCode nvarchar(max) NOT NULL,
    Sstid nvarchar(max) NOT NULL,
    Unit nvarchar(max) NOT NULL,
    QuantityMicros bigint NOT NULL CONSTRAINT CK_InvoiceItems_Quantity CHECK (QuantityMicros > 0),
    UnitPriceRials bigint NOT NULL CONSTRAINT CK_InvoiceItems_Price CHECK (UnitPriceRials >= 0),
    DiscountRials bigint NOT NULL CONSTRAINT CK_InvoiceItems_Discount CHECK (DiscountRials >= 0),
    StoredGross bigint NULL,
    StoredDiscount bigint NULL,
    StoredNet bigint NULL,
    StoredTax bigint NULL,
    StoredFinal bigint NULL,
    CreatedAt nvarchar(max) NOT NULL,
    UpdatedAt nvarchar(max) NOT NULL,
    CONSTRAINT PK_InvoiceItems PRIMARY KEY (InvoiceId, LineNumber),
    CONSTRAINT FK_InvoiceItems_Invoice FOREIGN KEY (InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_InvoiceItems_Product FOREIGN KEY (ProductId) REFERENCES dbo.Products(Id) ON DELETE NO ACTION,
    CONSTRAINT CK_InvoiceItems_StoredShape CHECK (
        (StoredGross IS NULL AND StoredDiscount IS NULL AND StoredNet IS NULL AND StoredTax IS NULL AND StoredFinal IS NULL)
        OR (StoredGross IS NOT NULL AND StoredDiscount IS NOT NULL AND StoredNet IS NOT NULL AND StoredTax IS NOT NULL AND StoredFinal IS NOT NULL)),
    CONSTRAINT CK_InvoiceItems_StoredAmounts CHECK (
        StoredGross IS NULL OR (StoredGross >= 0 AND StoredDiscount >= 0 AND StoredDiscount <= StoredGross AND StoredTax >= 0
        AND CONVERT(decimal(38,0), StoredNet) = CONVERT(decimal(38,0), StoredGross) - CONVERT(decimal(38,0), StoredDiscount)
        AND CONVERT(decimal(38,0), StoredFinal) = CONVERT(decimal(38,0), StoredNet) + CONVERT(decimal(38,0), StoredTax)))
);
GO

-- This third table is required by the mapped Replacements collection, not a new
-- business entity. Preserve its explicit order, raw number and reference status.
CREATE TABLE dbo.InvoiceReplacements (
    InvoiceId bigint NOT NULL,
    Position int NOT NULL CONSTRAINT CK_InvoiceReplacements_Position CHECK (Position > 0),
    RelatedInvoiceId bigint NOT NULL,
    InvoiceNumber nvarchar(max) NULL,
    Status nvarchar(max) NOT NULL CONSTRAINT CK_InvoiceReplacements_Status CHECK (
        (DATALENGTH(Status) = DATALENGTH(N'Draft') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Draft'))
        OR (DATALENGTH(Status) = DATALENGTH(N'Issued') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Issued'))
        OR (DATALENGTH(Status) = DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max), Status) = CONVERT(varbinary(max), N'Cancelled'))),
    CONSTRAINT PK_InvoiceReplacements PRIMARY KEY (InvoiceId, Position),
    CONSTRAINT FK_InvoiceReplacements_Invoice FOREIGN KEY (InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION
);
GO

CREATE INDEX IX_Invoices_CustomerId ON dbo.Invoices(CustomerId);
CREATE INDEX IX_Invoices_ReplacesInvoiceId ON dbo.Invoices(ReplacesInvoiceId);
CREATE INDEX IX_InvoiceItems_ProductId ON dbo.InvoiceItems(ProductId);

-- No read/write grant, no invoice number UNIQUE index and no numbering procedures.
-- The existing application role cannot use these tables directly.
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.Invoices TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.InvoiceItems TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.InvoiceReplacements TO TandisBaseApplication;

COMMIT TRANSACTION;
GO
