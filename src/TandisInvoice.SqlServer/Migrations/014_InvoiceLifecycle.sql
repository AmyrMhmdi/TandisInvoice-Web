-- UNEXECUTED. Sandbox only; requires 001-003,005,006; independent of 004/013.
-- Core remains the financial authority. Existing financial versions are archived
-- before changing current rows, in the SAME caller-owned transaction.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 52600,N'Only the local SQL Server 2022 sandbox is supported.',1;
IF OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxInvoice',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId',N'P') IS NULL
 OR OBJECT_ID(N'dbo.SandboxInvoiceNumbers',N'U') IS NULL
 OR OBJECT_ID(N'dbo.InvoiceReportingStates',N'U') IS NULL
 OR OBJECT_ID(N'dbo.InvoiceReplacements',N'U') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.AuditLogs_AppendOnly') AND is_disabled=0)
 OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.InvoiceStatusHistory_AppendOnly') AND is_disabled=0)
 OR EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.Invoices') AND is_disabled=0)
 THROW 52600,N'Reviewed installed dependencies and append-only history protection required.',1;
IF OBJECT_ID(N'dbo.SandboxInvoiceLifecycleEvents') IS NOT NULL OR OBJECT_ID(N'dbo.SandboxLifecycleCheckpoints') IS NOT NULL
 OR OBJECT_ID(N'dbo.AssertSandboxLifecycle') IS NOT NULL OR OBJECT_ID(N'dbo.CommitSandboxInvoiceLifecycle') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxLifecycleRequest') IS NOT NULL OR OBJECT_ID(N'dbo.ReadSandboxLifecycleArchive') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility') IS NOT NULL OR OBJECT_ID(N'dbo.OpenSandboxInvoiceOutput') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxLifecycleCheckpoint') IS NOT NULL
 OR OBJECT_ID(N'dbo.SandboxLifecycleCheckpoints_AppendOnly') IS NOT NULL OR OBJECT_ID(N'dbo.SandboxInvoiceLifecycleEvents_AppendOnly') IS NOT NULL
 THROW 52600,N'Lifecycle object already exists; never rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxLifecycleCheckpoints(
 ReceiptId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxLifecycleCheckpoints PRIMARY KEY,
 InvoiceId bigint NOT NULL, Revision bigint NOT NULL CHECK(Revision>=0),
 BeforeHash varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CHECK(DATALENGTH(BeforeHash)=64 AND BeforeHash NOT LIKE '%[^0-9A-F]%'),
 Reference nvarchar(max) NOT NULL CHECK(DATALENGTH(Reference)>0),
 ManifestSha256 varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CHECK(DATALENGTH(ManifestSha256)=64 AND ManifestSha256 NOT LIKE '%[^0-9A-F]%'),
 BackupSha256 varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CHECK(DATALENGTH(BackupSha256)=64 AND BackupSha256 NOT LIKE '%[^0-9A-F]%'),
 VerifiedAt datetimeoffset(7) NOT NULL, RestoredAt datetimeoffset(7) NOT NULL,
 VerifiedBy nvarchar(max) NOT NULL CHECK(DATALENGTH(VerifiedBy)>0),
 RestoreDatabase nvarchar(max) NOT NULL CHECK(DATALENGTH(RestoreDatabase)>0),
 CheckDbPassed bit NOT NULL CHECK(CheckDbPassed=1),
 CONSTRAINT CK_SandboxLifecycleCheckpoints_Isolated CHECK(RestoreDatabase LIKE N'TandisWeb[_]RestoreVerify[_]%'),
 CONSTRAINT CK_SandboxLifecycleCheckpoints_Restore CHECK(RestoredAt<=VerifiedAt),
 CONSTRAINT FK_SandboxLifecycleCheckpoints_Invoice FOREIGN KEY(InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION
);
-- No seed, app INSERT or attestation endpoint. Only a trusted separately approved
-- backup/restore operator may attest a completed isolated restore + DBCC check.
CREATE TABLE dbo.SandboxInvoiceLifecycleEvents(
 RequestId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxInvoiceLifecycleEvents PRIMARY KEY,
 SourceId bigint NOT NULL, TargetId bigint NOT NULL, Sequence bigint NOT NULL CHECK(Sequence>0),
 Actor nvarchar(max) NOT NULL, Payload nvarchar(max) NOT NULL CHECK(ISJSON(Payload,OBJECT)=1),
 ResponseJson nvarchar(max) NOT NULL CHECK(ISJSON(ResponseJson,OBJECT)=1),
 ArchiveJson nvarchar(max) NOT NULL CHECK(ISJSON(ArchiveJson,OBJECT)=1),
 ArchiveHash binary(32) NOT NULL, PreviousHash binary(32) NULL,
 CONSTRAINT UQ_SandboxInvoiceLifecycleEvents_Sequence UNIQUE(SourceId,Sequence),
 CONSTRAINT FK_SandboxInvoiceLifecycleEvents_Source FOREIGN KEY(SourceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION,
 CONSTRAINT FK_SandboxInvoiceLifecycleEvents_Target FOREIGN KEY(TargetId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION
);
GO
CREATE TRIGGER dbo.SandboxLifecycleCheckpoints_AppendOnly ON dbo.SandboxLifecycleCheckpoints INSTEAD OF UPDATE,DELETE AS
BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted) OR EXISTS(SELECT 1 FROM deleted) THROW 52601,N'Checkpoint evidence is immutable.',1; END;
GO
CREATE TRIGGER dbo.SandboxInvoiceLifecycleEvents_AppendOnly ON dbo.SandboxInvoiceLifecycleEvents INSTEAD OF UPDATE,DELETE AS
BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted) OR EXISTS(SELECT 1 FROM deleted) THROW 52601,N'Financial lifecycle evidence is immutable.',1; END;
GO
CREATE PROCEDURE dbo.AssertSandboxLifecycle WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
  OR XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
  THROW 52600,N'Exact sandbox and shared exclusive transaction lock required.',1;
END;
GO
CREATE PROCEDURE dbo.OpenSandboxInvoiceOutput @Id bigint,@Exclusive bit=0 WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF @Id<=0 OR @Id IS NULL OR @Exclusive IS NULL OR DB_NAME()<>N'TandisWeb_Sandbox'
  OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
  THROW 52600,N'Local sandbox output lock required.',1;
 DECLARE @result int,@resource nvarchar(255)=N'Tandis.InvoiceOutput.'+CONVERT(nvarchar(30),@Id),@mode varchar(32)=CASE WHEN @Exclusive=1 THEN 'Exclusive' ELSE 'Shared' END;
 EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode=@mode,@LockOwner='Session',@DbPrincipal='public',@LockTimeout=5000;
 IF @result<0 THROW 52604,N'Output lock unavailable; nothing was written.',1;
 -- Caller must retain this NON-POOLED connection until output/commit completes.
END;
GO
CREATE PROCEDURE dbo.ReadSandboxLifecycleRequest @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; EXEC dbo.AssertSandboxLifecycle;
 IF EXISTS(SELECT 1 FROM dbo.SandboxInvoiceLifecycleEvents WHERE RequestId=@Key)
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceLifecycleEvents WHERE RequestId=@Key
   AND DATALENGTH(Actor)=DATALENGTH(@Actor) AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor)
   AND DATALENGTH(Payload)=DATALENGTH(@Payload) AND CONVERT(varbinary(max),Payload)=CONVERT(varbinary(max),@Payload))
   THROW 52602,N'Key belongs to another actor or payload.',1;
  SELECT ResponseJson FROM dbo.SandboxInvoiceLifecycleEvents WHERE RequestId=@Key;
 END;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxLifecycleArchive @Id bigint WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; EXEC dbo.AssertSandboxLifecycle;
 IF EXISTS(SELECT 1 FROM (
  SELECT Sequence,ArchiveHash,PreviousHash,ArchiveJson,LAG(ArchiveHash) OVER(PARTITION BY SourceId ORDER BY Sequence) AS ExpectedPrevious,
   ROW_NUMBER() OVER(PARTITION BY SourceId ORDER BY Sequence) AS ExpectedSequence
  FROM dbo.SandboxInvoiceLifecycleEvents WHERE SourceId IN(SELECT SourceId FROM dbo.SandboxInvoiceLifecycleEvents WHERE SourceId=@Id OR TargetId=@Id)) s
  WHERE Sequence<>ExpectedSequence OR ArchiveHash<>HASHBYTES('SHA2_256',CONVERT(varchar(max),ArchiveJson COLLATE Latin1_General_100_BIN2_UTF8))
   OR (ExpectedPrevious IS NULL AND PreviousHash IS NOT NULL) OR (ExpectedPrevious IS NOT NULL AND (PreviousHash IS NULL OR PreviousHash<>ExpectedPrevious)))
  THROW 52601,N'Archive chain is damaged.',1;
 SELECT ArchiveJson FROM dbo.SandboxInvoiceLifecycleEvents WHERE SourceId=@Id OR TargetId=@Id ORDER BY SourceId,Sequence;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxLifecycleEligibility @Id bigint WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; EXEC dbo.AssertSandboxLifecycle;
 SELECT i.Status,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.AuditLogs a WHERE a.EntityType=N'Invoice' AND a.Action=N'InvoiceIssued' AND TRY_CONVERT(bigint,a.EntityId)=i.Id) THEN 1 ELSE 0 END) AS ApplicationIssued,
  CONVERT(bit,CASE WHEN i.CustomerId IS NOT NULL AND i.ItemCount>0 AND i.ItemCount=(SELECT COUNT(*) FROM dbo.InvoiceItems p WHERE p.InvoiceId=i.Id) THEN 1 ELSE 0 END) AS Complete,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId=i.Id
   AND n.Number=TRY_CONVERT(bigint,TRANSLATE(i.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))
   AND NOT EXISTS(SELECT 1 FROM dbo.Invoices other WHERE other.Id<>i.Id AND TRY_CONVERT(bigint,TRANSLATE(other.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))=n.Number)) THEN 0 ELSE 1 END) AS NumberConflict,
  i.Date,COALESCE(r.Status,N'اعلام نشده') AS TaxStatus,CONVERT(bit,COALESCE(r.EverReported,0)) AS EverReported
 FROM dbo.Invoices i LEFT JOIN dbo.InvoiceReportingStates r ON r.Kind=N'Application' AND r.RecordId=i.Id WHERE i.Id=@Id;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxLifecycleCheckpoint @Id bigint,@Revision bigint,@BeforeHash varchar(64) WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52600,N'Exact local sandbox required.',1;
 SELECT TOP(1) Reference,ManifestSha256,BackupSha256,VerifiedAt FROM dbo.SandboxLifecycleCheckpoints
 WHERE InvoiceId=@Id AND Revision=@Revision AND BeforeHash=@BeforeHash
  AND VerifiedAt<=SYSDATETIMEOFFSET() AND VerifiedAt>=DATEADD(minute,-15,SYSDATETIMEOFFSET())
 ORDER BY VerifiedAt DESC,ReceiptId;
END;
GO
CREATE PROCEDURE dbo.CommitSandboxInvoiceLifecycle
 @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max),@Before nvarchar(max),@After nvarchar(max),@Archive nvarchar(max),@ParentAfter nvarchar(max)=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  IF @Key IS NULL OR @Key='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0
   OR ISNULL(ISJSON(@Payload,OBJECT),0)<>1 OR ISNULL(ISJSON(@Before,OBJECT),0)<>1
   OR ISNULL(ISJSON(@After,OBJECT),0)<>1 OR ISNULL(ISJSON(@Archive,OBJECT),0)<>1
   THROW 52601,N'Complete trusted application evidence required.',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxInvoiceLifecycleEvents WHERE RequestId=@Key) THROW 52602,N'Replay before committing.',1;
  DECLARE @op nvarchar(max),@at nvarchar(max),@reason nvarchar(max),@archiveActor nvarchar(max);
  SELECT @op=Action,@at=At,@reason=Reason,@archiveActor=Actor FROM OPENJSON(@Archive) WITH(Action nvarchar(max),At nvarchar(max),Reason nvarchar(max),Actor nvarchar(max));
  IF NOT EXISTS(SELECT 1 FROM(VALUES(N'InvoiceCancelled'),(N'ReplacementDraftCreated'),(N'InvoiceCorrected')) allowed(v)
    WHERE DATALENGTH(@op)=DATALENGTH(v) AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),v))
   OR @at IS NULL OR TRY_CONVERT(datetimeoffset,@at) IS NULL OR @reason IS NULL
   OR (@op<>N'ReplacementDraftCreated' AND DATALENGTH(TRIM(@reason))=0)
   OR DATALENGTH(@Actor)<>DATALENGTH(@archiveActor)
   OR CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@archiveActor)
   OR @archiveActor IS NULL
   THROW 52601,N'Invalid operation/server audit.',1;
  -- Full JSON values use OPENJSON: JSON_VALUE truncates >4000 characters.
  DECLARE @ab nvarchar(max),@aa nvarchar(max),@ap nvarchar(max),@bh nvarchar(max),@ah nvarchar(max);
  SELECT @ab=BeforeJson,@aa=AfterJson,@ap=ParentAfterJson,@bh=BeforeHash,@ah=AfterHash FROM OPENJSON(@Archive) WITH(
   BeforeJson nvarchar(max),AfterJson nvarchar(max),ParentAfterJson nvarchar(max),BeforeHash nvarchar(max),AfterHash nvarchar(max));
  IF @ab IS NULL OR @aa IS NULL OR DATALENGTH(@ab)<>DATALENGTH(@Before) OR CONVERT(varbinary(max),@ab)<>CONVERT(varbinary(max),@Before)
   OR DATALENGTH(@aa)<>DATALENGTH(@After) OR CONVERT(varbinary(max),@aa)<>CONVERT(varbinary(max),@After)
   OR @bh IS NULL OR @ah IS NULL
   OR DATALENGTH(@bh)<>128 OR DATALENGTH(@ah)<>128
   OR @bh<>CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varchar(max),@Before COLLATE Latin1_General_100_BIN2_UTF8)),2)
   OR @ah<>CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varchar(max),@After COLLATE Latin1_General_100_BIN2_UTF8)),2)
   OR (@ap IS NULL AND @ParentAfter IS NOT NULL) OR (@ap IS NOT NULL AND @ParentAfter IS NULL)
   OR DATALENGTH(@ap)<>DATALENGTH(@ParentAfter) OR CONVERT(varbinary(max),@ap)<>CONVERT(varbinary(max),@ParentAfter)
   THROW 52601,N'Archive body/hash mismatch.',1;
  SELECT * INTO #beforeInvoice FROM OPENJSON(@Before) WITH (
        [Id] bigint '$.Invoice.Invoice.Id',
        [Revision] bigint '$.Invoice.Invoice.Revision',
        [ItemCount] int '$.Invoice.Invoice.ItemCount',
        [ReplacementCount] int '$.Invoice.Invoice.ReplacementCount',
        [Status] nvarchar(max) '$.Invoice.Invoice.Status',
        [InvoiceNumber] nvarchar(max) '$.Invoice.Invoice.InvoiceNumber',
        [ProposedInvoiceNumber] bigint '$.Invoice.Invoice.ProposedInvoiceNumber',
        [BankAccountId] bigint '$.Invoice.Invoice.BankAccountId',
        [RequiresRevisedOutput] bit '$.Invoice.Invoice.RequiresRevisedOutput',
        [ExcelState] nvarchar(max) '$.Invoice.Invoice.ExcelState',
        [ExcelError] nvarchar(max) '$.Invoice.Invoice.ExcelError',
        [ExcelWorkbookPath] nvarchar(max) '$.Invoice.Invoice.ExcelWorkbookPath',
        [ExcelUpdatedAt] nvarchar(max) '$.Invoice.Invoice.ExcelUpdatedAt',
        [ExcelNeedsRecovery] bit '$.Invoice.Invoice.ExcelNeedsRecovery',
        [CancelledAt] nvarchar(max) '$.Invoice.Invoice.CancelledAt',
        [CancellationReason] nvarchar(max) '$.Invoice.Invoice.CancellationReason',
        [CancelledBy] nvarchar(max) '$.Invoice.Invoice.CancelledBy',
        [ReplacesInvoiceId] bigint '$.Invoice.Invoice.ReplacesInvoiceId',
        [ParentReferenceId] bigint '$.Invoice.Invoice.ParentReferenceId',
        [ParentReferenceNumber] nvarchar(max) '$.Invoice.Invoice.ParentReferenceNumber',
        [ParentReferenceStatus] nvarchar(max) '$.Invoice.Invoice.ParentReferenceStatus',
        [Date] date '$.Invoice.Invoice.Date',
        [IssuedAt] nvarchar(max) '$.Invoice.IssuedAt',
        [IssuedBy] nvarchar(max) '$.Invoice.IssuedBy',
        [CreatedAt] nvarchar(max) '$.Invoice.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.Invoice.UpdatedAt',
        [CurrencyCode] nvarchar(max) '$.Invoice.CurrencyCode',
        [CustomerId] bigint '$.Invoice.Invoice.CustomerId',
        [CustomerName] nvarchar(max) '$.Invoice.Invoice.CustomerName',
        [CustomerPersonType] nvarchar(max) '$.Invoice.Invoice.CustomerPersonType',
        [CustomerNationalIdentifier] nvarchar(max) '$.Invoice.Invoice.CustomerNationalIdentifier',
        [CustomerEconomicNumber] nvarchar(max) '$.Invoice.Invoice.CustomerEconomicNumber',
        [CustomerPostalCode] nvarchar(max) '$.Invoice.Invoice.CustomerPostalCode',
        [CustomerProvince] nvarchar(max) '$.Invoice.Invoice.CustomerProvince',
        [CustomerCounty] nvarchar(max) '$.Invoice.Invoice.CustomerCounty',
        [CustomerCity] nvarchar(max) '$.Invoice.Invoice.CustomerCity',
        [CustomerAddress] nvarchar(max) '$.Invoice.Invoice.CustomerAddress',
        [CustomerPhone] nvarchar(max) '$.Invoice.Invoice.CustomerPhone',
        [CompanySnapshotJson] nvarchar(max) '$.Invoice.Invoice.CompanySnapshotJson',
        [TaxBasisPoints] int '$.Invoice.Invoice.TaxBasisPoints',
        [ContractNumber] nvarchar(max) '$.Invoice.Invoice.ContractNumber',
        [Description] nvarchar(max) '$.Invoice.Invoice.Description',
        [SaleType] nvarchar(max) '$.Invoice.Invoice.SaleType',
        [Notes] nvarchar(max) '$.Invoice.Invoice.Notes',
        [Gross] bigint '$.Invoice.Invoice.Gross',
        [Discount] bigint '$.Invoice.Invoice.Discount',
        [Net] bigint '$.Invoice.Invoice.Net',
        [Tax] bigint '$.Invoice.Invoice.Tax',
        [Final] bigint '$.Invoice.Invoice.Final');
SELECT * INTO #beforeItems FROM OPENJSON(@Before,'$.Items') WITH (
        [InvoiceId] bigint '$.Item.InvoiceId',
        [LineNumber] int '$.Item.LineNumber',
        [ProductId] bigint '$.Item.ProductId',
        [ProductName] nvarchar(max) '$.Item.ProductName',
        [ProductCode] nvarchar(max) '$.Item.ProductCode',
        [Sstid] nvarchar(max) '$.Item.Sstid',
        [Unit] nvarchar(max) '$.Item.Unit',
        [QuantityMicros] bigint '$.Item.QuantityMicros',
        [UnitPriceRials] bigint '$.Item.UnitPriceRials',
        [DiscountRials] bigint '$.Item.DiscountRials',
        [StoredGross] bigint '$.Item.StoredGross',
        [StoredDiscount] bigint '$.Item.StoredDiscount',
        [StoredNet] bigint '$.Item.StoredNet',
        [StoredTax] bigint '$.Item.StoredTax',
        [StoredFinal] bigint '$.Item.StoredFinal',
        [CreatedAt] nvarchar(max) '$.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.UpdatedAt');
SELECT * INTO #beforeRefs FROM OPENJSON(@Before,'$.Replacements') WITH (
        [InvoiceId] bigint '$.InvoiceId',
        [Position] int '$.Position',
        [RelatedInvoiceId] bigint '$.RelatedInvoiceId',
        [InvoiceNumber] nvarchar(max) '$.InvoiceNumber',
        [Status] nvarchar(max) '$.Status');
SELECT * INTO #afterInvoice FROM OPENJSON(@After) WITH (
        [Id] bigint '$.Invoice.Invoice.Id',
        [Revision] bigint '$.Invoice.Invoice.Revision',
        [ItemCount] int '$.Invoice.Invoice.ItemCount',
        [ReplacementCount] int '$.Invoice.Invoice.ReplacementCount',
        [Status] nvarchar(max) '$.Invoice.Invoice.Status',
        [InvoiceNumber] nvarchar(max) '$.Invoice.Invoice.InvoiceNumber',
        [ProposedInvoiceNumber] bigint '$.Invoice.Invoice.ProposedInvoiceNumber',
        [BankAccountId] bigint '$.Invoice.Invoice.BankAccountId',
        [RequiresRevisedOutput] bit '$.Invoice.Invoice.RequiresRevisedOutput',
        [ExcelState] nvarchar(max) '$.Invoice.Invoice.ExcelState',
        [ExcelError] nvarchar(max) '$.Invoice.Invoice.ExcelError',
        [ExcelWorkbookPath] nvarchar(max) '$.Invoice.Invoice.ExcelWorkbookPath',
        [ExcelUpdatedAt] nvarchar(max) '$.Invoice.Invoice.ExcelUpdatedAt',
        [ExcelNeedsRecovery] bit '$.Invoice.Invoice.ExcelNeedsRecovery',
        [CancelledAt] nvarchar(max) '$.Invoice.Invoice.CancelledAt',
        [CancellationReason] nvarchar(max) '$.Invoice.Invoice.CancellationReason',
        [CancelledBy] nvarchar(max) '$.Invoice.Invoice.CancelledBy',
        [ReplacesInvoiceId] bigint '$.Invoice.Invoice.ReplacesInvoiceId',
        [ParentReferenceId] bigint '$.Invoice.Invoice.ParentReferenceId',
        [ParentReferenceNumber] nvarchar(max) '$.Invoice.Invoice.ParentReferenceNumber',
        [ParentReferenceStatus] nvarchar(max) '$.Invoice.Invoice.ParentReferenceStatus',
        [Date] date '$.Invoice.Invoice.Date',
        [IssuedAt] nvarchar(max) '$.Invoice.IssuedAt',
        [IssuedBy] nvarchar(max) '$.Invoice.IssuedBy',
        [CreatedAt] nvarchar(max) '$.Invoice.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.Invoice.UpdatedAt',
        [CurrencyCode] nvarchar(max) '$.Invoice.CurrencyCode',
        [CustomerId] bigint '$.Invoice.Invoice.CustomerId',
        [CustomerName] nvarchar(max) '$.Invoice.Invoice.CustomerName',
        [CustomerPersonType] nvarchar(max) '$.Invoice.Invoice.CustomerPersonType',
        [CustomerNationalIdentifier] nvarchar(max) '$.Invoice.Invoice.CustomerNationalIdentifier',
        [CustomerEconomicNumber] nvarchar(max) '$.Invoice.Invoice.CustomerEconomicNumber',
        [CustomerPostalCode] nvarchar(max) '$.Invoice.Invoice.CustomerPostalCode',
        [CustomerProvince] nvarchar(max) '$.Invoice.Invoice.CustomerProvince',
        [CustomerCounty] nvarchar(max) '$.Invoice.Invoice.CustomerCounty',
        [CustomerCity] nvarchar(max) '$.Invoice.Invoice.CustomerCity',
        [CustomerAddress] nvarchar(max) '$.Invoice.Invoice.CustomerAddress',
        [CustomerPhone] nvarchar(max) '$.Invoice.Invoice.CustomerPhone',
        [CompanySnapshotJson] nvarchar(max) '$.Invoice.Invoice.CompanySnapshotJson',
        [TaxBasisPoints] int '$.Invoice.Invoice.TaxBasisPoints',
        [ContractNumber] nvarchar(max) '$.Invoice.Invoice.ContractNumber',
        [Description] nvarchar(max) '$.Invoice.Invoice.Description',
        [SaleType] nvarchar(max) '$.Invoice.Invoice.SaleType',
        [Notes] nvarchar(max) '$.Invoice.Invoice.Notes',
        [Gross] bigint '$.Invoice.Invoice.Gross',
        [Discount] bigint '$.Invoice.Invoice.Discount',
        [Net] bigint '$.Invoice.Invoice.Net',
        [Tax] bigint '$.Invoice.Invoice.Tax',
        [Final] bigint '$.Invoice.Invoice.Final');
SELECT * INTO #afterItems FROM OPENJSON(@After,'$.Items') WITH (
        [InvoiceId] bigint '$.Item.InvoiceId',
        [LineNumber] int '$.Item.LineNumber',
        [ProductId] bigint '$.Item.ProductId',
        [ProductName] nvarchar(max) '$.Item.ProductName',
        [ProductCode] nvarchar(max) '$.Item.ProductCode',
        [Sstid] nvarchar(max) '$.Item.Sstid',
        [Unit] nvarchar(max) '$.Item.Unit',
        [QuantityMicros] bigint '$.Item.QuantityMicros',
        [UnitPriceRials] bigint '$.Item.UnitPriceRials',
        [DiscountRials] bigint '$.Item.DiscountRials',
        [StoredGross] bigint '$.Item.StoredGross',
        [StoredDiscount] bigint '$.Item.StoredDiscount',
        [StoredNet] bigint '$.Item.StoredNet',
        [StoredTax] bigint '$.Item.StoredTax',
        [StoredFinal] bigint '$.Item.StoredFinal',
        [CreatedAt] nvarchar(max) '$.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.UpdatedAt');
SELECT * INTO #afterRefs FROM OPENJSON(@After,'$.Replacements') WITH (
        [InvoiceId] bigint '$.InvoiceId',
        [Position] int '$.Position',
        [RelatedInvoiceId] bigint '$.RelatedInvoiceId',
        [InvoiceNumber] nvarchar(max) '$.InvoiceNumber',
        [Status] nvarchar(max) '$.Status');
SELECT * INTO #parentInvoice FROM OPENJSON(@ParentAfter) WITH (
        [Id] bigint '$.Invoice.Invoice.Id',
        [Revision] bigint '$.Invoice.Invoice.Revision',
        [ItemCount] int '$.Invoice.Invoice.ItemCount',
        [ReplacementCount] int '$.Invoice.Invoice.ReplacementCount',
        [Status] nvarchar(max) '$.Invoice.Invoice.Status',
        [InvoiceNumber] nvarchar(max) '$.Invoice.Invoice.InvoiceNumber',
        [ProposedInvoiceNumber] bigint '$.Invoice.Invoice.ProposedInvoiceNumber',
        [BankAccountId] bigint '$.Invoice.Invoice.BankAccountId',
        [RequiresRevisedOutput] bit '$.Invoice.Invoice.RequiresRevisedOutput',
        [ExcelState] nvarchar(max) '$.Invoice.Invoice.ExcelState',
        [ExcelError] nvarchar(max) '$.Invoice.Invoice.ExcelError',
        [ExcelWorkbookPath] nvarchar(max) '$.Invoice.Invoice.ExcelWorkbookPath',
        [ExcelUpdatedAt] nvarchar(max) '$.Invoice.Invoice.ExcelUpdatedAt',
        [ExcelNeedsRecovery] bit '$.Invoice.Invoice.ExcelNeedsRecovery',
        [CancelledAt] nvarchar(max) '$.Invoice.Invoice.CancelledAt',
        [CancellationReason] nvarchar(max) '$.Invoice.Invoice.CancellationReason',
        [CancelledBy] nvarchar(max) '$.Invoice.Invoice.CancelledBy',
        [ReplacesInvoiceId] bigint '$.Invoice.Invoice.ReplacesInvoiceId',
        [ParentReferenceId] bigint '$.Invoice.Invoice.ParentReferenceId',
        [ParentReferenceNumber] nvarchar(max) '$.Invoice.Invoice.ParentReferenceNumber',
        [ParentReferenceStatus] nvarchar(max) '$.Invoice.Invoice.ParentReferenceStatus',
        [Date] date '$.Invoice.Invoice.Date',
        [IssuedAt] nvarchar(max) '$.Invoice.IssuedAt',
        [IssuedBy] nvarchar(max) '$.Invoice.IssuedBy',
        [CreatedAt] nvarchar(max) '$.Invoice.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.Invoice.UpdatedAt',
        [CurrencyCode] nvarchar(max) '$.Invoice.CurrencyCode',
        [CustomerId] bigint '$.Invoice.Invoice.CustomerId',
        [CustomerName] nvarchar(max) '$.Invoice.Invoice.CustomerName',
        [CustomerPersonType] nvarchar(max) '$.Invoice.Invoice.CustomerPersonType',
        [CustomerNationalIdentifier] nvarchar(max) '$.Invoice.Invoice.CustomerNationalIdentifier',
        [CustomerEconomicNumber] nvarchar(max) '$.Invoice.Invoice.CustomerEconomicNumber',
        [CustomerPostalCode] nvarchar(max) '$.Invoice.Invoice.CustomerPostalCode',
        [CustomerProvince] nvarchar(max) '$.Invoice.Invoice.CustomerProvince',
        [CustomerCounty] nvarchar(max) '$.Invoice.Invoice.CustomerCounty',
        [CustomerCity] nvarchar(max) '$.Invoice.Invoice.CustomerCity',
        [CustomerAddress] nvarchar(max) '$.Invoice.Invoice.CustomerAddress',
        [CustomerPhone] nvarchar(max) '$.Invoice.Invoice.CustomerPhone',
        [CompanySnapshotJson] nvarchar(max) '$.Invoice.Invoice.CompanySnapshotJson',
        [TaxBasisPoints] int '$.Invoice.Invoice.TaxBasisPoints',
        [ContractNumber] nvarchar(max) '$.Invoice.Invoice.ContractNumber',
        [Description] nvarchar(max) '$.Invoice.Invoice.Description',
        [SaleType] nvarchar(max) '$.Invoice.Invoice.SaleType',
        [Notes] nvarchar(max) '$.Invoice.Invoice.Notes',
        [Gross] bigint '$.Invoice.Invoice.Gross',
        [Discount] bigint '$.Invoice.Invoice.Discount',
        [Net] bigint '$.Invoice.Invoice.Net',
        [Tax] bigint '$.Invoice.Invoice.Tax',
        [Final] bigint '$.Invoice.Invoice.Final');
SELECT * INTO #parentItems FROM OPENJSON(@ParentAfter,'$.Items') WITH (
        [InvoiceId] bigint '$.Item.InvoiceId',
        [LineNumber] int '$.Item.LineNumber',
        [ProductId] bigint '$.Item.ProductId',
        [ProductName] nvarchar(max) '$.Item.ProductName',
        [ProductCode] nvarchar(max) '$.Item.ProductCode',
        [Sstid] nvarchar(max) '$.Item.Sstid',
        [Unit] nvarchar(max) '$.Item.Unit',
        [QuantityMicros] bigint '$.Item.QuantityMicros',
        [UnitPriceRials] bigint '$.Item.UnitPriceRials',
        [DiscountRials] bigint '$.Item.DiscountRials',
        [StoredGross] bigint '$.Item.StoredGross',
        [StoredDiscount] bigint '$.Item.StoredDiscount',
        [StoredNet] bigint '$.Item.StoredNet',
        [StoredTax] bigint '$.Item.StoredTax',
        [StoredFinal] bigint '$.Item.StoredFinal',
        [CreatedAt] nvarchar(max) '$.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.UpdatedAt');
SELECT * INTO #parentRefs FROM OPENJSON(@ParentAfter,'$.Replacements') WITH (
        [InvoiceId] bigint '$.InvoiceId',
        [Position] int '$.Position',
        [RelatedInvoiceId] bigint '$.RelatedInvoiceId',
        [InvoiceNumber] nvarchar(max) '$.InvoiceNumber',
        [Status] nvarchar(max) '$.Status');
IF (SELECT COUNT(*) FROM #beforeInvoice)<>1 OR (SELECT COUNT(*) FROM #afterInvoice)<>1 OR (SELECT COUNT(*) FROM #parentInvoice)>1 THROW 52603,N'Invalid row wrapper.',1;
IF EXISTS(SELECT 1 FROM #beforeInvoice i WHERE i.ItemCount<>(SELECT COUNT(*) FROM #beforeItems) OR i.ReplacementCount<>(SELECT COUNT(*) FROM #beforeRefs)) OR EXISTS(SELECT 1 FROM #beforeItems p WHERE p.InvoiceId<>(SELECT Id FROM #beforeInvoice) OR p.LineNumber<1 OR p.LineNumber>(SELECT ItemCount FROM #beforeInvoice)) OR EXISTS(SELECT LineNumber FROM #beforeItems GROUP BY LineNumber HAVING COUNT(*)<>1) THROW 52603,N'Child ownership/order/count mismatch.',1;
IF EXISTS(SELECT 1 FROM #afterInvoice i WHERE i.ItemCount<>(SELECT COUNT(*) FROM #afterItems) OR i.ReplacementCount<>(SELECT COUNT(*) FROM #afterRefs)) OR EXISTS(SELECT 1 FROM #afterItems p WHERE p.InvoiceId<>(SELECT Id FROM #afterInvoice) OR p.LineNumber<1 OR p.LineNumber>(SELECT ItemCount FROM #afterInvoice)) OR EXISTS(SELECT LineNumber FROM #afterItems GROUP BY LineNumber HAVING COUNT(*)<>1) THROW 52603,N'Child ownership/order/count mismatch.',1;
  IF EXISTS(SELECT l.[Id],l.[Revision],l.[ItemCount],l.[ReplacementCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l EXCEPT SELECT r.[Id],r.[Revision],r.[ItemCount],r.[ReplacementCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM (SELECT * FROM dbo.Invoices WHERE Id=(SELECT Id FROM #beforeInvoice)) r) OR EXISTS(SELECT r.[Id],r.[Revision],r.[ItemCount],r.[ReplacementCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM (SELECT * FROM dbo.Invoices WHERE Id=(SELECT Id FROM #beforeInvoice)) r EXCEPT SELECT l.[Id],l.[Revision],l.[ItemCount],l.[ReplacementCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l) THROW 52603,N'Source changed; fresh reopen required.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l EXCEPT SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM (SELECT * FROM dbo.InvoiceItems WHERE InvoiceId=(SELECT Id FROM #beforeInvoice)) r) OR EXISTS(SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM (SELECT * FROM dbo.InvoiceItems WHERE InvoiceId=(SELECT Id FROM #beforeInvoice)) r EXCEPT SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l) THROW 52603,N'Source changed; fresh reopen required.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l EXCEPT SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM (SELECT * FROM dbo.InvoiceReplacements WHERE InvoiceId=(SELECT Id FROM #beforeInvoice)) r) OR EXISTS(SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM (SELECT * FROM dbo.InvoiceReplacements WHERE InvoiceId=(SELECT Id FROM #beforeInvoice)) r EXCEPT SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l) THROW 52603,N'Source changed; fresh reopen required.',1;

  DECLARE @source bigint=(SELECT Id FROM #beforeInvoice),@target bigint=(SELECT Id FROM #afterInvoice),@revision bigint=(SELECT Revision FROM #beforeInvoice);
  IF @source IS NULL OR @target IS NULL OR @source<=0 OR @target<=0 THROW 52603,N'Invalid document identity.',1;
  IF TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Id')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Id'))<>@source
   OR TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Revision')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Revision'))<>@revision
   OR COALESCE(JSON_VALUE(@Payload,'$.Confirmed'),N'')<>N'true'
   OR COALESCE(JSON_VALUE(@Payload,'$.Operation'),N'')<>CASE @op WHEN N'InvoiceCancelled' THEN N'Cancel' WHEN N'InvoiceCorrected' THEN N'Correct' ELSE N'Replace' END
   THROW 52601,N'Request evidence must identify the actual operation and source revision.',1;
  DECLARE @previous binary(32),@sequence bigint;
  SELECT TOP(1) @previous=ArchiveHash,@sequence=Sequence FROM dbo.SandboxInvoiceLifecycleEvents WHERE SourceId=@source ORDER BY Sequence DESC;
  IF @sequence=9223372036854775807 THROW 52603,N'Archive sequence exhausted.',1;
  SET @sequence=COALESCE(@sequence,0)+1;
  -- Verify every earlier immutable body/hash chain before accepting another mutation.
  IF EXISTS(SELECT 1 FROM (
   SELECT Sequence,PreviousHash,ArchiveHash,ArchiveJson,LAG(ArchiveHash) OVER(ORDER BY Sequence) p,ROW_NUMBER() OVER(ORDER BY Sequence) n
   FROM dbo.SandboxInvoiceLifecycleEvents WHERE SourceId=@source) s
   WHERE Sequence<>n OR (p IS NULL AND PreviousHash IS NOT NULL) OR (p IS NOT NULL AND (PreviousHash IS NULL OR PreviousHash<>p))
    OR ArchiveHash<>HASHBYTES('SHA2_256',CONVERT(varchar(max),ArchiveJson COLLATE Latin1_General_100_BIN2_UTF8))) THROW 52601,N'Archive corruption.',1;
  IF @op=N'InvoiceCorrected'
  BEGIN
   IF @target<>@source OR @revision=9223372036854775807 OR NOT EXISTS(SELECT 1 FROM #beforeInvoice b JOIN #afterInvoice a ON a.Id=b.Id
    WHERE b.Status=N'Issued' AND a.Status=N'Issued' AND a.Revision=b.Revision+1 AND a.RequiresRevisedOutput=1)
    THROW 52603,N'Correction status/revision conflict.',1;
   IF EXISTS(SELECT l.[Id],l.[ReplacementCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints] FROM #beforeInvoice l EXCEPT SELECT r.[Id],r.[ReplacementCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints] FROM #afterInvoice r) OR EXISTS(SELECT r.[Id],r.[ReplacementCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints] FROM #afterInvoice r EXCEPT SELECT l.[Id],l.[ReplacementCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints] FROM #beforeInvoice l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l EXCEPT SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM #afterRefs r) OR EXISTS(SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM #afterRefs r EXCEPT SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l) THROW 52603,N'Protected values changed.',1;

   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId=@source)
    OR NOT EXISTS(SELECT 1 FROM dbo.AuditLogs WHERE EntityType=N'Invoice' AND TRY_CONVERT(bigint,EntityId)=@source AND Action=N'InvoiceIssued')
    THROW 52603,N'Application-issued identity and reserved number required.',1;
   DECLARE @resource nvarchar(255)=N'Tandis.InvoiceOutput.'+CONVERT(nvarchar(30),@source),@reference nvarchar(max),@manifest nvarchar(max),@verified datetimeoffset(7),
    @proofScope nvarchar(max),@proofId bigint,@proofRevision bigint,@proofHash nvarchar(max);
   SELECT @reference=Reference,@manifest=ManifestSha256,@verified=VerifiedAt,@proofScope=Scope,@proofId=InvoiceId,@proofRevision=Revision,@proofHash=BeforeHash
    FROM OPENJSON(@Archive,'$.Backup') WITH(Reference nvarchar(max),ManifestSha256 nvarchar(max),VerifiedAt datetimeoffset(7),Scope nvarchar(max),InvoiceId bigint,Revision bigint,BeforeHash nvarchar(max));
   IF @proofScope IS NULL OR DATALENGTH(@proofScope)<>DATALENGTH(N'local:TANDIS_TEST/TandisWeb_Sandbox')
    OR CONVERT(varbinary(max),@proofScope)<>CONVERT(varbinary(max),N'local:TANDIS_TEST/TandisWeb_Sandbox')
    OR @proofId IS NULL OR @proofId<>@source OR @proofRevision IS NULL OR @proofRevision<>@revision
    OR @proofHash IS NULL OR DATALENGTH(@proofHash)<>128 OR CONVERT(varbinary(max),@proofHash)<>CONVERT(varbinary(max),@bh)
    OR @manifest IS NULL OR DATALENGTH(@manifest)<>128 THROW 52604,N'Checkpoint proof does not bind this database and revision.',1;
   IF ISNULL(APPLOCK_MODE(N'public',@resource,N'Session'),N'NoLock')<>N'Exclusive'
    OR NOT EXISTS(SELECT 1 FROM dbo.SandboxLifecycleCheckpoints WHERE InvoiceId=@source AND Revision=@revision AND BeforeHash=@bh
     AND DATALENGTH(Reference)=DATALENGTH(@reference) AND CONVERT(varbinary(max),Reference)=CONVERT(varbinary(max),@reference)
     AND ManifestSha256=@manifest AND VerifiedAt=@verified AND VerifiedAt<=SYSDATETIMEOFFSET() AND VerifiedAt>=DATEADD(minute,-15,SYSDATETIMEOFFSET()))
    THROW 52604,N'Verified isolated-restore checkpoint and exclusive output lock required.',1;
  END
  ELSE IF @op=N'InvoiceCancelled'
  BEGIN
   IF @target<>@source OR NOT EXISTS(SELECT 1 FROM #beforeInvoice b JOIN #afterInvoice a ON a.Id=b.Id
    WHERE b.Status=N'Issued' AND a.Status=N'Cancelled' AND a.Revision=b.Revision)
    THROW 52603,N'Cancellation status/revision conflict.',1;
   IF EXISTS(SELECT l.[Id],l.[Revision],l.[ItemCount],l.[ReplacementCount],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l EXCEPT SELECT r.[Id],r.[Revision],r.[ItemCount],r.[ReplacementCount],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM #afterInvoice r) OR EXISTS(SELECT r.[Id],r.[Revision],r.[ItemCount],r.[ReplacementCount],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM #afterInvoice r EXCEPT SELECT l.[Id],l.[Revision],l.[ItemCount],l.[ReplacementCount],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l EXCEPT SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM #afterItems r) OR EXISTS(SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM #afterItems r EXCEPT SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l EXCEPT SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM #afterRefs r) OR EXISTS(SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM #afterRefs r EXCEPT SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #beforeRefs l) THROW 52603,N'Protected values changed.',1;
IF NOT EXISTS(SELECT 1 FROM #afterInvoice WHERE CONVERT(varbinary(max),CancelledAt)=CONVERT(varbinary(max),@at) AND DATALENGTH(CancelledAt)=DATALENGTH(@at) AND CONVERT(varbinary(max),CancelledBy)=CONVERT(varbinary(max),@Actor) AND DATALENGTH(CancelledBy)=DATALENGTH(@Actor) AND CONVERT(varbinary(max),CancellationReason)=CONVERT(varbinary(max),@reason) AND DATALENGTH(CancellationReason)=DATALENGTH(@reason)) THROW 52601,N'Cancellation audit fields mismatch.',1;
  END
  ELSE
  BEGIN
   IF @target=@source OR EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@target)
    OR NOT EXISTS(SELECT 1 FROM #beforeInvoice WHERE Status=N'Cancelled' AND CurrencyCode=N'IRR')
    OR NOT EXISTS(SELECT 1 FROM #afterInvoice WHERE Status=N'Draft' AND Revision=0 AND InvoiceNumber IS NULL AND ProposedInvoiceNumber IS NULL
     AND ReplacesInvoiceId=@source AND ParentReferenceId=@source AND ParentReferenceStatus=N'Cancelled'
     AND CancelledAt IS NULL AND CancellationReason=N'' AND CancelledBy=N'' AND ExcelState IS NULL
     AND RequiresRevisedOutput=0 AND IssuedAt IS NULL AND IssuedBy IS NULL AND ReplacementCount=0)
    THROW 52603,N'Replacement state conflict.',1;
   IF EXISTS(SELECT l.[ItemCount],l.[BankAccountId],DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]) FROM #beforeInvoice l EXCEPT SELECT r.[ItemCount],r.[BankAccountId],DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]) FROM #afterInvoice r) OR EXISTS(SELECT r.[ItemCount],r.[BankAccountId],DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]) FROM #afterInvoice r EXCEPT SELECT l.[ItemCount],l.[BankAccountId],DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]) FROM #beforeInvoice l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials] FROM #beforeItems l EXCEPT SELECT r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials] FROM #afterItems r) OR EXISTS(SELECT r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials] FROM #afterItems r EXCEPT SELECT l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials] FROM #beforeItems l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[Id],l.[Revision],l.[ItemCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l EXCEPT SELECT r.[Id],r.[Revision],r.[ItemCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM #parentInvoice r) OR EXISTS(SELECT r.[Id],r.[Revision],r.[ItemCount],DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]),DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),r.[ProposedInvoiceNumber],r.[BankAccountId],r.[RequiresRevisedOutput],DATALENGTH(r.[ExcelState]),CONVERT(varbinary(max),r.[ExcelState]),DATALENGTH(r.[ExcelError]),CONVERT(varbinary(max),r.[ExcelError]),DATALENGTH(r.[ExcelWorkbookPath]),CONVERT(varbinary(max),r.[ExcelWorkbookPath]),DATALENGTH(r.[ExcelUpdatedAt]),CONVERT(varbinary(max),r.[ExcelUpdatedAt]),r.[ExcelNeedsRecovery],DATALENGTH(r.[CancelledAt]),CONVERT(varbinary(max),r.[CancelledAt]),DATALENGTH(r.[CancellationReason]),CONVERT(varbinary(max),r.[CancellationReason]),DATALENGTH(r.[CancelledBy]),CONVERT(varbinary(max),r.[CancelledBy]),r.[ReplacesInvoiceId],r.[ParentReferenceId],DATALENGTH(r.[ParentReferenceNumber]),CONVERT(varbinary(max),r.[ParentReferenceNumber]),DATALENGTH(r.[ParentReferenceStatus]),CONVERT(varbinary(max),r.[ParentReferenceStatus]),r.[Date],DATALENGTH(r.[IssuedAt]),CONVERT(varbinary(max),r.[IssuedAt]),DATALENGTH(r.[IssuedBy]),CONVERT(varbinary(max),r.[IssuedBy]),DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]),DATALENGTH(r.[CurrencyCode]),CONVERT(varbinary(max),r.[CurrencyCode]),r.[CustomerId],DATALENGTH(r.[CustomerName]),CONVERT(varbinary(max),r.[CustomerName]),DATALENGTH(r.[CustomerPersonType]),CONVERT(varbinary(max),r.[CustomerPersonType]),DATALENGTH(r.[CustomerNationalIdentifier]),CONVERT(varbinary(max),r.[CustomerNationalIdentifier]),DATALENGTH(r.[CustomerEconomicNumber]),CONVERT(varbinary(max),r.[CustomerEconomicNumber]),DATALENGTH(r.[CustomerPostalCode]),CONVERT(varbinary(max),r.[CustomerPostalCode]),DATALENGTH(r.[CustomerProvince]),CONVERT(varbinary(max),r.[CustomerProvince]),DATALENGTH(r.[CustomerCounty]),CONVERT(varbinary(max),r.[CustomerCounty]),DATALENGTH(r.[CustomerCity]),CONVERT(varbinary(max),r.[CustomerCity]),DATALENGTH(r.[CustomerAddress]),CONVERT(varbinary(max),r.[CustomerAddress]),DATALENGTH(r.[CustomerPhone]),CONVERT(varbinary(max),r.[CustomerPhone]),DATALENGTH(r.[CompanySnapshotJson]),CONVERT(varbinary(max),r.[CompanySnapshotJson]),r.[TaxBasisPoints],DATALENGTH(r.[ContractNumber]),CONVERT(varbinary(max),r.[ContractNumber]),DATALENGTH(r.[Description]),CONVERT(varbinary(max),r.[Description]),DATALENGTH(r.[SaleType]),CONVERT(varbinary(max),r.[SaleType]),DATALENGTH(r.[Notes]),CONVERT(varbinary(max),r.[Notes]),r.[Gross],r.[Discount],r.[Net],r.[Tax],r.[Final] FROM #parentInvoice r EXCEPT SELECT l.[Id],l.[Revision],l.[ItemCount],DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]),DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),l.[ProposedInvoiceNumber],l.[BankAccountId],l.[RequiresRevisedOutput],DATALENGTH(l.[ExcelState]),CONVERT(varbinary(max),l.[ExcelState]),DATALENGTH(l.[ExcelError]),CONVERT(varbinary(max),l.[ExcelError]),DATALENGTH(l.[ExcelWorkbookPath]),CONVERT(varbinary(max),l.[ExcelWorkbookPath]),DATALENGTH(l.[ExcelUpdatedAt]),CONVERT(varbinary(max),l.[ExcelUpdatedAt]),l.[ExcelNeedsRecovery],DATALENGTH(l.[CancelledAt]),CONVERT(varbinary(max),l.[CancelledAt]),DATALENGTH(l.[CancellationReason]),CONVERT(varbinary(max),l.[CancellationReason]),DATALENGTH(l.[CancelledBy]),CONVERT(varbinary(max),l.[CancelledBy]),l.[ReplacesInvoiceId],l.[ParentReferenceId],DATALENGTH(l.[ParentReferenceNumber]),CONVERT(varbinary(max),l.[ParentReferenceNumber]),DATALENGTH(l.[ParentReferenceStatus]),CONVERT(varbinary(max),l.[ParentReferenceStatus]),l.[Date],DATALENGTH(l.[IssuedAt]),CONVERT(varbinary(max),l.[IssuedAt]),DATALENGTH(l.[IssuedBy]),CONVERT(varbinary(max),l.[IssuedBy]),DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]),DATALENGTH(l.[CurrencyCode]),CONVERT(varbinary(max),l.[CurrencyCode]),l.[CustomerId],DATALENGTH(l.[CustomerName]),CONVERT(varbinary(max),l.[CustomerName]),DATALENGTH(l.[CustomerPersonType]),CONVERT(varbinary(max),l.[CustomerPersonType]),DATALENGTH(l.[CustomerNationalIdentifier]),CONVERT(varbinary(max),l.[CustomerNationalIdentifier]),DATALENGTH(l.[CustomerEconomicNumber]),CONVERT(varbinary(max),l.[CustomerEconomicNumber]),DATALENGTH(l.[CustomerPostalCode]),CONVERT(varbinary(max),l.[CustomerPostalCode]),DATALENGTH(l.[CustomerProvince]),CONVERT(varbinary(max),l.[CustomerProvince]),DATALENGTH(l.[CustomerCounty]),CONVERT(varbinary(max),l.[CustomerCounty]),DATALENGTH(l.[CustomerCity]),CONVERT(varbinary(max),l.[CustomerCity]),DATALENGTH(l.[CustomerAddress]),CONVERT(varbinary(max),l.[CustomerAddress]),DATALENGTH(l.[CustomerPhone]),CONVERT(varbinary(max),l.[CustomerPhone]),DATALENGTH(l.[CompanySnapshotJson]),CONVERT(varbinary(max),l.[CompanySnapshotJson]),l.[TaxBasisPoints],DATALENGTH(l.[ContractNumber]),CONVERT(varbinary(max),l.[ContractNumber]),DATALENGTH(l.[Description]),CONVERT(varbinary(max),l.[Description]),DATALENGTH(l.[SaleType]),CONVERT(varbinary(max),l.[SaleType]),DATALENGTH(l.[Notes]),CONVERT(varbinary(max),l.[Notes]),l.[Gross],l.[Discount],l.[Net],l.[Tax],l.[Final] FROM #beforeInvoice l) THROW 52603,N'Protected values changed.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l EXCEPT SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM #parentItems r) OR EXISTS(SELECT r.[InvoiceId],r.[LineNumber],r.[ProductId],DATALENGTH(r.[ProductName]),CONVERT(varbinary(max),r.[ProductName]),DATALENGTH(r.[ProductCode]),CONVERT(varbinary(max),r.[ProductCode]),DATALENGTH(r.[Sstid]),CONVERT(varbinary(max),r.[Sstid]),DATALENGTH(r.[Unit]),CONVERT(varbinary(max),r.[Unit]),r.[QuantityMicros],r.[UnitPriceRials],r.[DiscountRials],r.[StoredGross],r.[StoredDiscount],r.[StoredNet],r.[StoredTax],r.[StoredFinal],DATALENGTH(r.[CreatedAt]),CONVERT(varbinary(max),r.[CreatedAt]),DATALENGTH(r.[UpdatedAt]),CONVERT(varbinary(max),r.[UpdatedAt]) FROM #parentItems r EXCEPT SELECT l.[InvoiceId],l.[LineNumber],l.[ProductId],DATALENGTH(l.[ProductName]),CONVERT(varbinary(max),l.[ProductName]),DATALENGTH(l.[ProductCode]),CONVERT(varbinary(max),l.[ProductCode]),DATALENGTH(l.[Sstid]),CONVERT(varbinary(max),l.[Sstid]),DATALENGTH(l.[Unit]),CONVERT(varbinary(max),l.[Unit]),l.[QuantityMicros],l.[UnitPriceRials],l.[DiscountRials],l.[StoredGross],l.[StoredDiscount],l.[StoredNet],l.[StoredTax],l.[StoredFinal],DATALENGTH(l.[CreatedAt]),CONVERT(varbinary(max),l.[CreatedAt]),DATALENGTH(l.[UpdatedAt]),CONVERT(varbinary(max),l.[UpdatedAt]) FROM #beforeItems l) THROW 52603,N'Protected values changed.',1;
IF NOT EXISTS(SELECT 1 FROM #parentInvoice p JOIN #beforeInvoice b ON b.Id=p.Id WHERE p.ReplacementCount=b.ReplacementCount+CONVERT(bigint,1)) THROW 52603,N'Parent reference count mismatch.',1;
IF EXISTS(SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #parentRefs l EXCEPT SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM (SELECT * FROM #beforeRefs UNION ALL SELECT @source,(SELECT ReplacementCount FROM #parentInvoice),@target,CONVERT(nvarchar(max),NULL),CONVERT(nvarchar(max),N'Draft')) r) OR EXISTS(SELECT r.[InvoiceId],r.[Position],r.[RelatedInvoiceId],DATALENGTH(r.[InvoiceNumber]),CONVERT(varbinary(max),r.[InvoiceNumber]),DATALENGTH(r.[Status]),CONVERT(varbinary(max),r.[Status]) FROM (SELECT * FROM #beforeRefs UNION ALL SELECT @source,(SELECT ReplacementCount FROM #parentInvoice),@target,CONVERT(nvarchar(max),NULL),CONVERT(nvarchar(max),N'Draft')) r EXCEPT SELECT l.[InvoiceId],l.[Position],l.[RelatedInvoiceId],DATALENGTH(l.[InvoiceNumber]),CONVERT(varbinary(max),l.[InvoiceNumber]),DATALENGTH(l.[Status]),CONVERT(varbinary(max),l.[Status]) FROM #parentRefs l) THROW 52603,N'Protected values changed.',1;

   IF @ParentAfter IS NULL THROW 52601,N'Parent relationship evidence required.',1;
  END;
  IF @op<>N'ReplacementDraftCreated' AND @ParentAfter IS NOT NULL THROW 52601,N'Unexpected parent mutation.',1;
  IF EXISTS(SELECT 1 FROM #beforeInvoice WHERE ExcelState IS NOT NULL AND ExcelState<>N'Completed')
   THROW 52604,N'Legacy output/job reconciliation required.',1;
  IF @op=N'ReplacementDraftCreated'
BEGIN
INSERT dbo.Invoices ([Id],[Revision],[ItemCount],[ReplacementCount],[Status],[InvoiceNumber],[ProposedInvoiceNumber],[BankAccountId],[RequiresRevisedOutput],[ExcelState],[ExcelError],[ExcelWorkbookPath],[ExcelUpdatedAt],[ExcelNeedsRecovery],[CancelledAt],[CancellationReason],[CancelledBy],[ReplacesInvoiceId],[ParentReferenceId],[ParentReferenceNumber],[ParentReferenceStatus],[Date],[IssuedAt],[IssuedBy],[CreatedAt],[UpdatedAt],[CurrencyCode],[CustomerId],[CustomerName],[CustomerPersonType],[CustomerNationalIdentifier],[CustomerEconomicNumber],[CustomerPostalCode],[CustomerProvince],[CustomerCounty],[CustomerCity],[CustomerAddress],[CustomerPhone],[CompanySnapshotJson],[TaxBasisPoints],[ContractNumber],[Description],[SaleType],[Notes],[Gross],[Discount],[Net],[Tax],[Final]) SELECT [Id],[Revision],[ItemCount],[ReplacementCount],[Status],[InvoiceNumber],[ProposedInvoiceNumber],[BankAccountId],[RequiresRevisedOutput],[ExcelState],[ExcelError],[ExcelWorkbookPath],[ExcelUpdatedAt],[ExcelNeedsRecovery],[CancelledAt],[CancellationReason],[CancelledBy],[ReplacesInvoiceId],[ParentReferenceId],[ParentReferenceNumber],[ParentReferenceStatus],[Date],[IssuedAt],[IssuedBy],[CreatedAt],[UpdatedAt],[CurrencyCode],[CustomerId],[CustomerName],[CustomerPersonType],[CustomerNationalIdentifier],[CustomerEconomicNumber],[CustomerPostalCode],[CustomerProvince],[CustomerCounty],[CustomerCity],[CustomerAddress],[CustomerPhone],[CompanySnapshotJson],[TaxBasisPoints],[ContractNumber],[Description],[SaleType],[Notes],[Gross],[Discount],[Net],[Tax],[Final] FROM #afterInvoice;
INSERT dbo.InvoiceItems ([InvoiceId],[LineNumber],[ProductId],[ProductName],[ProductCode],[Sstid],[Unit],[QuantityMicros],[UnitPriceRials],[DiscountRials],[StoredGross],[StoredDiscount],[StoredNet],[StoredTax],[StoredFinal],[CreatedAt],[UpdatedAt]) SELECT [InvoiceId],[LineNumber],[ProductId],[ProductName],[ProductCode],[Sstid],[Unit],[QuantityMicros],[UnitPriceRials],[DiscountRials],[StoredGross],[StoredDiscount],[StoredNet],[StoredTax],[StoredFinal],[CreatedAt],[UpdatedAt] FROM #afterItems;
UPDATE dbo.Invoices SET ReplacementCount=(SELECT ReplacementCount FROM #parentInvoice) WHERE Id=@source;
INSERT dbo.InvoiceReplacements(InvoiceId,Position,RelatedInvoiceId,InvoiceNumber,Status) SELECT InvoiceId,Position,RelatedInvoiceId,InvoiceNumber,Status FROM #parentRefs WHERE Position=(SELECT ReplacementCount FROM #parentInvoice);
END
ELSE IF @op=N'InvoiceCancelled'
BEGIN
UPDATE d SET Status=a.Status,CancelledAt=a.CancelledAt,CancellationReason=a.CancellationReason,CancelledBy=a.CancelledBy,UpdatedAt=a.UpdatedAt FROM dbo.Invoices d JOIN #afterInvoice a ON a.Id=d.Id;
END
ELSE
BEGIN
UPDATE d SET [Revision]=a.[Revision],[ItemCount]=a.[ItemCount],[RequiresRevisedOutput]=a.[RequiresRevisedOutput],[Date]=a.[Date],[UpdatedAt]=a.[UpdatedAt],[CustomerId]=a.[CustomerId],[CustomerName]=a.[CustomerName],[CustomerPersonType]=a.[CustomerPersonType],[CustomerNationalIdentifier]=a.[CustomerNationalIdentifier],[CustomerEconomicNumber]=a.[CustomerEconomicNumber],[CustomerPostalCode]=a.[CustomerPostalCode],[CustomerProvince]=a.[CustomerProvince],[CustomerCounty]=a.[CustomerCounty],[CustomerCity]=a.[CustomerCity],[CustomerAddress]=a.[CustomerAddress],[CustomerPhone]=a.[CustomerPhone],[ContractNumber]=a.[ContractNumber],[Description]=a.[Description],[SaleType]=a.[SaleType],[Notes]=a.[Notes],[Gross]=a.[Gross],[Discount]=a.[Discount],[Net]=a.[Net],[Tax]=a.[Tax],[Final]=a.[Final] FROM dbo.Invoices d JOIN #afterInvoice a ON a.Id=d.Id;
UPDATE d SET [ProductId]=a.[ProductId],[ProductName]=a.[ProductName],[ProductCode]=a.[ProductCode],[Sstid]=a.[Sstid],[Unit]=a.[Unit],[QuantityMicros]=a.[QuantityMicros],[UnitPriceRials]=a.[UnitPriceRials],[DiscountRials]=a.[DiscountRials],[StoredGross]=a.[StoredGross],[StoredDiscount]=a.[StoredDiscount],[StoredNet]=a.[StoredNet],[StoredTax]=a.[StoredTax],[StoredFinal]=a.[StoredFinal],[CreatedAt]=a.[CreatedAt],[UpdatedAt]=a.[UpdatedAt] FROM dbo.InvoiceItems d JOIN #afterItems a ON a.InvoiceId=d.InvoiceId AND a.LineNumber=d.LineNumber;
-- Only superseded CURRENT rows are removed; their full prior content is immutable in this transaction archive.
DELETE d FROM dbo.InvoiceItems d WHERE InvoiceId=@source AND NOT EXISTS(SELECT 1 FROM #afterItems a WHERE a.InvoiceId=d.InvoiceId AND a.LineNumber=d.LineNumber);
INSERT dbo.InvoiceItems ([InvoiceId],[LineNumber],[ProductId],[ProductName],[ProductCode],[Sstid],[Unit],[QuantityMicros],[UnitPriceRials],[DiscountRials],[StoredGross],[StoredDiscount],[StoredNet],[StoredTax],[StoredFinal],[CreatedAt],[UpdatedAt]) SELECT [InvoiceId],[LineNumber],[ProductId],[ProductName],[ProductCode],[Sstid],[Unit],[QuantityMicros],[UnitPriceRials],[DiscountRials],[StoredGross],[StoredDiscount],[StoredNet],[StoredTax],[StoredFinal],[CreatedAt],[UpdatedAt] FROM #afterItems a WHERE NOT EXISTS(SELECT 1 FROM dbo.InvoiceItems d WHERE d.InvoiceId=a.InvoiceId AND d.LineNumber=a.LineNumber);
END;
  DECLARE @audit bigint,@history bigint;
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N'AuditLogs',@Id=@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N'Invoice',CONVERT(nvarchar(30),@target),@op,@Actor,@Archive,@at);
  IF @op<>N'InvoiceCorrected'
  BEGIN
   EXEC dbo.AllocateSandboxPersistenceId @Entity=N'InvoiceStatusHistory',@Id=@history OUTPUT;
   INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason)
    VALUES(@history,@target,CASE WHEN @op=N'InvoiceCancelled' THEN N'Issued' ELSE NULL END,
     CASE WHEN @op=N'InvoiceCancelled' THEN N'Cancelled' ELSE N'Draft' END,@at,@Actor,@reason);
  END;
  INSERT dbo.SandboxInvoiceLifecycleEvents(RequestId,SourceId,TargetId,Sequence,Actor,Payload,ResponseJson,ArchiveJson,ArchiveHash,PreviousHash)
   VALUES(@Key,@source,@target,@sequence,@Actor,@Payload,@After,@Archive,
    HASHBYTES('SHA2_256',CONVERT(varchar(max),@Archive COLLATE Latin1_General_100_BIN2_UTF8)),@previous);
  -- Caller commits. No counter/number/reporting/master-data DML in this module.
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxInvoiceLifecycleEvents TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxLifecycleCheckpoints TO TandisSandboxDraftApplication;
DENY EXECUTE ON OBJECT::dbo.AssertSandboxLifecycle TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxLifecycleRequest TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxLifecycleArchive TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxLifecycleEligibility TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxLifecycleCheckpoint TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.OpenSandboxInvoiceOutput TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.CommitSandboxInvoiceLifecycle TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
