-- V1 bank/audit/status-history structure. NOT EXECUTED OR SQL-SERVER-VALIDATED.
-- Sources: BusinessWorkflowMigration.CompanyBankAccounts; InitialSchema.AuditLogs
-- and InvoiceStatusHistory. InvoiceMigration supplies the current history workflow.
-- Approved target name BankAccounts corresponds to V1 CompanyBankAccounts.
-- Run once AFTER 001 and 002, in SQLCMD mode, on an explicitly selected isolated DB.
-- SQL Server 2022 is required for ISJSON(..., VALUE), including scalar JSON values.
-- No seeds, imports, IDENTITY/SEQUENCE, runtime grants or write procedures.
-- Defaults below are existing V1 defaults, not fabricated historical metadata:
-- imports must supply original IDs, revisions, timestamps, NULLs and JSON verbatim.
--
-- Pending before write enablement:
-- * Historical Invoices.BankAccountId values must have their ORIGINAL bank rows.
--   This empty-table migration fails atomically on unresolved references. It never
--   synthesizes bank IDs, clears references or silently uses WITH NOCHECK.
-- * Future history imports need their original invoice parents; audit EntityId stays
--   unrestricted TEXT (not bigint/FK), since AuditLogs covers different entity kinds.
-- * V1 IX_AuditLogs_Entity(EntityType, EntityId) cannot directly index nvarchar(max).
--   It is deferred; no arbitrary length cap, truncated key or hash-only uniqueness.
-- * The filtered bank index enforces AT MOST one default, not existence of a default.
--   Core normalization, bank revision checks, single-default switching, immutable
--   finalized bank snapshots and transactional BankAccountSaved audit remain pending.
-- * No invoice INSERT/UPDATE history producer is installed here. A future reviewed
--   transactional path must create the initial/status-change history EXACTLY ONCE,
--   with V1 PreviousStatus NULL on insertion and IssuedBy/CancelledBy actor mapping.
--   Do not regenerate old history from current invoices or combine two producers.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
-- Required for the filtered index and every future bank-write connection.
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
-- Fail before starting the migration transaction or compiling later DDL batches.
-- NULL version/hidden metadata also fails closed; this does not validate the full
-- definitions of earlier migrations or prove that this script executes successfully.
DECLARE @majorVersion int = TRY_CONVERT(int, SERVERPROPERTY(N'ProductMajorVersion'));
IF @majorVersion IS NULL OR @majorVersion < 16
    THROW 51110, N'این مهاجرت به SQL Server 2022 یا جدیدتر نیاز دارد؛ هیچ DDL اجرا نشد.', 1;

IF OBJECT_ID(N'dbo.CompanySettings', N'U') IS NULL
    OR OBJECT_ID(N'dbo.Customers', N'U') IS NULL
    OR OBJECT_ID(N'dbo.Products', N'U') IS NULL
    OR OBJECT_ID(N'dbo.Units', N'U') IS NULL
    OR OBJECT_ID(N'dbo.Invoices', N'U') IS NULL
    OR OBJECT_ID(N'dbo.InvoiceItems', N'U') IS NULL
    OR OBJECT_ID(N'dbo.InvoiceReplacements', N'U') IS NULL
    THROW 51111, N'جدول‌های لازم از مهاجرت‌های 001 و 002 وجود ندارند یا قابل مشاهده نیستند؛ هیچ DDL اجرا نشد.', 1;

IF OBJECT_ID(N'dbo.BaseUtcText', N'FN') IS NULL
    THROW 51112, N'تابع dbo.BaseUtcText از مهاجرت 001 وجود ندارد یا قابل مشاهده نیست؛ هیچ DDL اجرا نشد.', 1;

IF COL_LENGTH(N'dbo.Invoices', N'Id') IS NULL
    OR COL_LENGTH(N'dbo.Invoices', N'BankAccountId') IS NULL
    THROW 51113, N'ستون‌های لازم فاکتور از مهاجرت 002 وجود ندارند یا قابل مشاهده نیستند؛ هیچ DDL اجرا نشد.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.database_principals
    WHERE name = N'TandisBaseApplication' AND type = 'R')
    THROW 51114, N'نقش پایگاه داده TandisBaseApplication از مهاجرت 001 وجود ندارد یا قابل مشاهده نیست؛ هیچ DDL اجرا نشد.', 1;

BEGIN TRANSACTION;
GO

CREATE TABLE dbo.BankAccounts (
    Id bigint NOT NULL CONSTRAINT PK_BankAccounts PRIMARY KEY,
    BankName nvarchar(max) NOT NULL,
    IBAN nvarchar(max) NOT NULL,
    CardNumber nvarchar(max) NOT NULL,
    Information nvarchar(max) NOT NULL CONSTRAINT DF_BankAccounts_Information DEFAULT N'',
    IsDefault bigint NOT NULL CONSTRAINT CK_BankAccounts_Default CHECK (IsDefault IN (0,1)),
    Revision bigint NOT NULL CONSTRAINT DF_BankAccounts_Revision DEFAULT 0
);
CREATE UNIQUE INDEX OneDefaultBank ON dbo.BankAccounts(IsDefault) WHERE IsDefault = 1;
GO

CREATE TABLE dbo.AuditLogs (
    Id bigint NOT NULL CONSTRAINT PK_AuditLogs PRIMARY KEY,
    EntityType nvarchar(max) NOT NULL,
    EntityId nvarchar(max) NOT NULL,
    Action nvarchar(max) NOT NULL,
    Actor nvarchar(max) NULL,
    DetailsJson nvarchar(max) NULL CONSTRAINT CK_AuditLogs_Json CHECK (
        DetailsJson IS NULL OR ISJSON(DetailsJson, VALUE) = 1),
    CreatedAt nvarchar(max) NOT NULL CONSTRAINT DF_AuditLogs_CreatedAt DEFAULT dbo.BaseUtcText()
);
GO

CREATE TABLE dbo.InvoiceStatusHistory (
    Id bigint NOT NULL CONSTRAINT PK_InvoiceStatusHistory PRIMARY KEY,
    InvoiceId bigint NOT NULL,
    PreviousStatus nvarchar(max) NULL CONSTRAINT CK_InvoiceStatusHistory_Previous CHECK (
        PreviousStatus IS NULL
        OR (DATALENGTH(PreviousStatus) = DATALENGTH(N'Draft') AND CONVERT(varbinary(max), PreviousStatus) = CONVERT(varbinary(max), N'Draft'))
        OR (DATALENGTH(PreviousStatus) = DATALENGTH(N'Issued') AND CONVERT(varbinary(max), PreviousStatus) = CONVERT(varbinary(max), N'Issued'))
        OR (DATALENGTH(PreviousStatus) = DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max), PreviousStatus) = CONVERT(varbinary(max), N'Cancelled'))),
    NewStatus nvarchar(max) NOT NULL CONSTRAINT CK_InvoiceStatusHistory_New CHECK (
        (DATALENGTH(NewStatus) = DATALENGTH(N'Draft') AND CONVERT(varbinary(max), NewStatus) = CONVERT(varbinary(max), N'Draft'))
        OR (DATALENGTH(NewStatus) = DATALENGTH(N'Issued') AND CONVERT(varbinary(max), NewStatus) = CONVERT(varbinary(max), N'Issued'))
        OR (DATALENGTH(NewStatus) = DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max), NewStatus) = CONVERT(varbinary(max), N'Cancelled'))),
    ChangedAt nvarchar(max) NOT NULL CONSTRAINT DF_InvoiceStatusHistory_ChangedAt DEFAULT dbo.BaseUtcText(),
    ChangedBy nvarchar(max) NULL,
    Reason nvarchar(max) NULL,
    CONSTRAINT FK_InvoiceStatusHistory_Invoice FOREIGN KEY (InvoiceId)
        REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION ON UPDATE NO ACTION
);
CREATE INDEX IX_InvoiceStatusHistory_InvoiceId ON dbo.InvoiceStatusHistory(InvoiceId);
GO

-- Explicit preflight, followed by a validated/trusted FK. On an isolated empty
-- migration chain it succeeds. Existing orphaned historical references block it.
IF EXISTS (
    SELECT 1 FROM dbo.Invoices AS i
    LEFT JOIN dbo.BankAccounts AS b ON b.Id = i.BankAccountId
    WHERE i.BankAccountId IS NOT NULL AND b.Id IS NULL)
    THROW 51100, N'ارجاع تاریخی حساب بانکی حل نشده است؛ هیچ شناسه یا فاکتوری تغییر نکرد.', 1;
ALTER TABLE dbo.Invoices WITH CHECK ADD CONSTRAINT FK_Invoices_BankAccount
    FOREIGN KEY (BankAccountId) REFERENCES dbo.BankAccounts(Id)
    ON DELETE NO ACTION ON UPDATE NO ACTION;
ALTER TABLE dbo.Invoices CHECK CONSTRAINT FK_Invoices_BankAccount;
GO

-- Statement-level guards handle every affected row; empty updates/deletes remain
-- no-ops, matching V1 row triggers. Privileged administrators remain trusted.
CREATE TRIGGER dbo.BankAccounts_NoDelete ON dbo.BankAccounts
INSTEAD OF DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51101, N'حساب‌های بانکی باید نگهداری شوند؛ حذف مجاز نیست.', 1;
END;
GO

CREATE TRIGGER dbo.AuditLogs_AppendOnly ON dbo.AuditLogs
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) OR EXISTS (SELECT 1 FROM inserted)
        THROW 51102, N'سوابق حسابرسی فقط افزودنی‌اند؛ تغییر یا حذف مجاز نیست.', 1;
END;
GO

CREATE TRIGGER dbo.InvoiceStatusHistory_AppendOnly ON dbo.InvoiceStatusHistory
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) OR EXISTS (SELECT 1 FROM inserted)
        THROW 51103, N'تاریخچهٔ وضعیت فقط افزودنی است؛ تغییر یا حذف مجاز نیست.', 1;
END;
GO

-- No runtime enrollment or direct access. Future controlled modules/allocators
-- require a separate review; defaults never authorize generating import evidence.
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.BankAccounts TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.AuditLogs TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.InvoiceStatusHistory TO TandisBaseApplication;

COMMIT TRANSACTION;
GO
