-- 025: explicit recovery ownership and an atomic reconstruction commit.
-- No edits to migrations 001-024, no physical deletion or append-only trigger changes.
-- Run as the independent operator. Source baseline registration/activation is separate.
:ON ERROR EXIT
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF DB_NAME()<>N'TandisWeb_Sandbox' AND NOT (DB_NAME() LIKE N'TandisWeb[_]RestoreCheck[_]%' AND LEN(DB_NAME())=55 AND DATABASEPROPERTYEX(DB_NAME(),'UserAccess')=N'RESTRICTED_USER')
 THROW 52900,N'Unsafe recovery schema target.',1;
IF OBJECT_ID(N'dbo.RecoveryState') IS NOT NULL THROW 52901,N'Recovery schema already installed; no overwrite.',1;
IF OBJECT_ID(N'dbo.UnitIdentities') IS NULL OR OBJECT_ID(N'dbo.CommitSandboxRoutineInvoiceCorrection') IS NULL THROW 52902,N'Current installed schema required.',1;
IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id IN(OBJECT_ID(N'dbo.ReadSandboxIssueContext'),OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.ReadSandboxInvoiceNumbering'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.CommitSandboxInvoiceLifecycle'),OBJECT_ID(N'dbo.ReadSandboxExcelContext'),OBJECT_ID(N'dbo.CommitSandboxRoutineInvoiceCorrection')))
 THROW 52903,N'Signed module activation requires separate review; nothing committed.',1;
CREATE TABLE dbo.RecoveryState(Id int NOT NULL CONSTRAINT PK_RecoveryState PRIMARY KEY CONSTRAINT CK_RecoveryState_Id CHECK(Id=1),Epoch uniqueidentifier NOT NULL,Reconciled bit NOT NULL,LedgerSha256 char(64) NULL);
CREATE TABLE dbo.RecoveryReservations(Number bigint NOT NULL CONSTRAINT PK_RecoveryReservations PRIMARY KEY CONSTRAINT CK_RecoveryReservations_Number CHECK(Number>0),Kind varchar(16) NOT NULL CONSTRAINT CK_RecoveryReservations_Kind CHECK(Kind IN('Missing','Historical','Present')),Epoch uniqueidentifier NOT NULL,
 OriginalStatus nvarchar(12) NULL,OriginalDate date NULL,OriginalParentNumber bigint NULL,CancelledAt nvarchar(max) NULL,CancellationReason nvarchar(max) NULL,CancelledBy nvarchar(max) NULL);
CREATE TABLE dbo.RecoveryClaims(Number bigint NOT NULL CONSTRAINT PK_RecoveryClaims PRIMARY KEY,InvoiceId bigint NOT NULL CONSTRAINT UX_RecoveryClaims_Invoice UNIQUE,Epoch uniqueidentifier NOT NULL,RequestId uniqueidentifier NOT NULL CONSTRAINT UX_RecoveryClaims_Request UNIQUE,
 Actor nvarchar(256) NOT NULL,Evidence nvarchar(1000) NOT NULL,TaxStatus nvarchar(32) NOT NULL,RequestJson nvarchar(max) NOT NULL,ResponseJson nvarchar(max) NOT NULL,At nvarchar(40) NOT NULL,
 CONSTRAINT FK_RecoveryClaims_Invoice FOREIGN KEY(InvoiceId) REFERENCES dbo.Invoices(Id),CONSTRAINT CK_RecoveryClaims_Request CHECK(ISJSON(RequestJson,OBJECT)=1),CONSTRAINT CK_RecoveryClaims_Response CHECK(ISJSON(ResponseJson,OBJECT)=1));
INSERT dbo.RecoveryState VALUES(1,NEWID(),1,NULL);
GO
CREATE VIEW dbo.RecoveryIssuedNumbers AS
 SELECT Number,InvoiceId FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NOT NULL
 UNION ALL SELECT Number,InvoiceId FROM dbo.RecoveryClaims;
GO
CREATE TRIGGER dbo.RecoveryIssuanceGuard ON dbo.Invoices AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id WHERE i.Status=N'Issued' AND (d.Id IS NULL OR d.Status<>N'Issued'))
 AND (NOT EXISTS(SELECT 1 FROM dbo.RecoveryState WHERE Id=1 AND Reconciled=1) OR EXISTS(SELECT 1 FROM dbo.Invoices old WHERE old.InvoiceNumber IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=old.Id AND n.Number=TRY_CONVERT(bigint,TRANSLATE(old.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789')))))
 THROW 52904,N'Consumed-number reconciliation is incomplete; issuance blocked.',1;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxReconstructionRequest @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM dbo.RecoveryClaims WHERE RequestId=@RequestId AND (CONVERT(varbinary(max),Actor)<>CONVERT(varbinary(max),@Actor) OR CONVERT(varbinary(max),RequestJson)<>CONVERT(varbinary(max),@RequestJson)))
 THROW 52905,N'Reconstruction key conflict.',1;
 SELECT ResponseJson FROM dbo.RecoveryClaims WHERE RequestId=@RequestId;
END;
GO
CREATE PROCEDURE dbo.ListRecoveryReservations WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @json nvarchar(max)=(SELECT JSON_QUERY((SELECT CONVERT(varchar(36),Epoch) Epoch,Reconciled FROM dbo.RecoveryState WHERE Id=1 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER)) State,
 JSON_QUERY((SELECT CONVERT(varchar(30),r.Number) Number,r.OriginalDate,r.OriginalStatus,CONVERT(varchar(30),r.OriginalParentNumber) ParentNumber FROM dbo.RecoveryReservations r WHERE r.Kind='Missing' AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.Number=r.Number) ORDER BY r.Number FOR JSON PATH,INCLUDE_NULL_VALUES)) Missing
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
 SELECT @json;
END;
GO
ALTER PROCEDURE dbo.ReadSandboxIssueContext @CustomerId bigint, @BankId bigint=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 51405,N'Shared exclusive transaction gate required.',1;
 DECLARE @company nvarchar(max)=(SELECT * FROM dbo.CompanySettings WHERE Id=1 FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
 DECLARE @json nvarchar(max)=(SELECT (SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1) AS [Next],
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Customers WHERE Id=@CustomerId) THEN 1 ELSE 0 END) AS CustomerExists,
  @company AS CompanyJson,
  JSON_QUERY((SELECT Id,BankName,IBAN,CardNumber,Information FROM dbo.BankAccounts
    WHERE (@BankId IS NOT NULL AND Id=@BankId) OR (@BankId IS NULL AND IsDefault=1)
    FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)) AS Bank,
  JSON_QUERY((SELECT Id,InvoiceNumber AS Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH)) AS Numbered,
  JSON_QUERY((SELECT Number FROM dbo.SandboxInvoiceNumbers n WHERE InvoiceId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryClaims c WHERE c.Number=n.Number) ORDER BY Number FOR JSON PATH)) AS Historical
 FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
 SELECT @json;
END;
GO
ALTER PROCEDURE dbo.CommitSandboxIssue
 @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max),
 @Id bigint,@Revision bigint,@OldNext bigint,@Next bigint,@Number bigint,@NumberText nvarchar(max),
 @ResponseJson nvarchar(max),@Snapshot nvarchar(max),@BankId bigint=NULL,@Totals nvarchar(max),@At nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SET XACT_ABORT ON;
 SET ANSI_NULLS ON;
 SET ANSI_PADDING ON;
 SET ANSI_WARNINGS ON;
 SET ARITHABORT ON;
 SET CONCAT_NULL_YIELDS_NULL ON;
 SET QUOTED_IDENTIFIER ON;
 SET NUMERIC_ROUNDABORT OFF;
 BEGIN TRY
  IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
   THROW 51405,N'Shared exclusive transaction gate required.',1;
  IF @Id<=0 OR @Revision<0 OR @Revision>9223372036854775805 OR @Actor IS NULL OR DATALENGTH(@Actor)=0
   OR @RequestId IS NULL OR @RequestId='00000000-0000-0000-0000-000000000000'
   OR ISNULL(ISJSON(@RequestJson,OBJECT),0)<>1 OR ISNULL(ISJSON(@ResponseJson,OBJECT),0)<>1
   OR ISNULL(ISJSON(@Snapshot,OBJECT),0)<>1 OR ISNULL(ISJSON(@Totals,OBJECT),0)<>1 OR @At IS NULL
   THROW 51406,N'Invalid issue envelope.',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId)
   THROW 51407,N'Request already recorded; replay must happen before issuing.',1;
  DECLARE @legacy nvarchar(max),@manual bigint,@current bigint,@customer bigint;
  IF NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Status=N'Draft' AND Revision=@Revision)
   THROW 51411,N'Stale draft.',1;
  SELECT @legacy=InvoiceNumber,@manual=ProposedInvoiceNumber,@customer=CustomerId FROM dbo.Invoices WHERE Id=@Id;
  SELECT @current=NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;
  IF @current IS NULL OR @current<=0 OR @OldNext IS NULL OR @current<>@OldNext
   OR EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NOT NULL AND Number>=@current)
   THROW 51411,N'Invalid or changed numbering counter.',1;
  IF @customer IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.Customers WHERE Id=@customer)
   OR NOT EXISTS(SELECT 1 FROM dbo.InvoiceItems WHERE InvoiceId=@Id)
   OR EXISTS(SELECT 1 FROM dbo.InvoiceItems WHERE InvoiceId=@Id AND (ProductId IS NULL OR ProductId<=0))
   THROW 51406,N'Valid saved buyer and product identities required.',1;
  DECLARE @expected bigint=COALESCE(@manual,@current),@advance bigint=@current;
  IF @legacy IS NOT NULL
  BEGIN
   IF DATALENGTH(@legacy)<>DATALENGTH(@NumberText) OR CONVERT(varbinary(max),@legacy)<>CONVERT(varbinary(max),@NumberText)
    OR NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers WHERE Number=@Number AND InvoiceId=@Id)
    THROW 51411,N'Legacy reservation reconciliation required.',1;
  END
  ELSE
  BEGIN
   IF @manual IS NULL
    WHILE EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@expected AND InvoiceId IS NULL)
    BEGIN
     IF @expected=9223372036854775807 THROW 51411,N'Number sequence exhausted.',1;
     SET @expected+=1;
    END;
   IF @expected<=0 OR @expected=9223372036854775807 OR @Number IS NULL OR @Number<>@expected
    OR EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number)
    OR @NumberText IS NULL OR DATALENGTH(@NumberText)<>DATALENGTH(CONVERT(nvarchar(30),@Number))
    OR CONVERT(varbinary(max),@NumberText)<>CONVERT(varbinary(max),CONVERT(nvarchar(30),@Number))
    THROW 51411,N'Number unavailable or confirmation changed.',1;
   IF @Number>=@current SET @advance=@Number+1;
   INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@Number,@Id);
  END;
  IF @Next IS NULL OR @Next<>@advance THROW 51411,N'Counter mismatch.',1;
  IF TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Id'))<>@Id
   OR TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Revision'))<>@Revision+2
   OR ISNULL(TRY_CONVERT(int,JSON_VALUE(@ResponseJson,'$.Status')),-1)<>1
   OR ISNULL(JSON_VALUE(@ResponseJson,'$.InvoiceNumber'),N'')<>@NumberText
   THROW 51406,N'Core response mismatch.',1;
  IF ISNULL(ISJSON(JSON_QUERY(@ResponseJson,'$.Items'),ARRAY),0)<>1
   OR (SELECT COUNT(*) FROM OPENJSON(@ResponseJson,'$.Items'))<>(SELECT ItemCount FROM dbo.Invoices WHERE Id=@Id)
   THROW 51406,N'Core item amount count mismatch.',1;
  UPDATE dbo.Invoices SET Status=N'Issued',InvoiceNumber=@NumberText,Revision=Revision+2,
   BankAccountId=@BankId,CompanySnapshotJson=@Snapshot,IssuedAt=@At,IssuedBy=@Actor,UpdatedAt=@At,
   Gross=CONVERT(bigint,JSON_VALUE(@Totals,'$.Gross')),Discount=CONVERT(bigint,JSON_VALUE(@Totals,'$.Discount')),
   Net=CONVERT(bigint,JSON_VALUE(@Totals,'$.Net')),Tax=CONVERT(bigint,JSON_VALUE(@Totals,'$.Tax')),Final=CONVERT(bigint,JSON_VALUE(@Totals,'$.Final'))
   WHERE Id=@Id AND Status=N'Draft' AND Revision=@Revision;
  IF @@ROWCOUNT<>1 THROW 51411,N'Stale draft.',1;
  -- V1 PersistDraft replaces item rows during issuance. Same ownership/order,
  -- refreshed timestamps and Core amounts; never financial arithmetic in SQL.
  UPDATE i SET CreatedAt=@At,UpdatedAt=@At,
   Sstid=JSON_VALUE(j.value,'$.Sstid'),
   StoredGross=CONVERT(bigint,JSON_VALUE(j.value,'$.StoredAmounts.Gross')),
   StoredDiscount=CONVERT(bigint,JSON_VALUE(j.value,'$.StoredAmounts.Discount')),
   StoredNet=CONVERT(bigint,JSON_VALUE(j.value,'$.StoredAmounts.Net')),
   StoredTax=CONVERT(bigint,JSON_VALUE(j.value,'$.StoredAmounts.Tax')),
   StoredFinal=CONVERT(bigint,JSON_VALUE(j.value,'$.StoredAmounts.Final'))
   FROM dbo.InvoiceItems i JOIN OPENJSON(@ResponseJson,'$.Items') j ON i.LineNumber=CONVERT(int,j.[key])+1
   WHERE i.InvoiceId=@Id;
  IF @@ROWCOUNT<>(SELECT ItemCount FROM dbo.Invoices WHERE Id=@Id)
   THROW 51406,N'Core item amount write mismatch.',1;
  IF @advance<>@current
  BEGIN
   UPDATE dbo.CompanySettings SET NextInvoiceNumber=@advance WHERE Id=1 AND NextInvoiceNumber=@current;
   IF @@ROWCOUNT<>1 THROW 51411,N'Counter changed.',1;
  END;
  DECLARE @audit bigint,@history bigint;
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N'AuditLogs',@Id=@audit OUTPUT;
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N'InvoiceStatusHistory',@Id=@history OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N'Invoice',CONVERT(nvarchar(30),@Id),N'InvoiceIssued',@Actor,@ResponseJson,@At);
  INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason)
   VALUES(@history,@Id,N'Draft',N'Issued',@At,@Actor,NULL);
  INSERT dbo.InvoiceReportingStates(Kind,RecordId,Status,EverReported)
   VALUES(N'Application',@Id,N'اعلام نشده',0);
  INSERT dbo.SandboxDraftRequests(RequestId,Actor,RequestJson,InvoiceId,ResponseJson,CreatedAt)
   VALUES(@RequestId,@Actor,@RequestJson,@Id,@ResponseJson,@At);
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
ALTER PROCEDURE dbo.ReadSandboxInvoiceNumbering WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 IF NOT EXISTS(SELECT 1 FROM dbo.CompanySettings WHERE Id=1) THROW 52701,N'Company singleton missing; never recreate it.',1;
 DECLARE @json nvarchar(max)=(SELECT
  CONVERT(nvarchar(30),(SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1)) AS [Next],
  CONVERT(nvarchar(30),COALESCE((SELECT MAX(Revision) FROM dbo.SandboxNumberingRequests),0)) AS Revision,
  JSON_QUERY((SELECT CONVERT(nvarchar(30),Id) Id,InvoiceNumber Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) AS Numbered,
  JSON_QUERY((SELECT CONVERT(nvarchar(30),Number) Number FROM dbo.SandboxInvoiceNumbers n WHERE InvoiceId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryClaims c WHERE c.Number=n.Number) ORDER BY Number FOR JSON PATH)) AS Historical
  FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
 SELECT @json;
END;
GO
ALTER PROCEDURE dbo.ReadSandboxLifecycleEligibility @Id bigint WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; EXEC dbo.AssertSandboxLifecycle;
 SELECT i.Status,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.AuditLogs a WHERE a.EntityType=N'Invoice' AND a.Action=N'InvoiceIssued' AND TRY_CONVERT(bigint,a.EntityId)=i.Id) THEN 1 ELSE 0 END) AS ApplicationIssued,
  CONVERT(bit,CASE WHEN i.CustomerId IS NOT NULL AND i.ItemCount>0 AND i.ItemCount=(SELECT COUNT(*) FROM dbo.InvoiceItems p WHERE p.InvoiceId=i.Id) THEN 1 ELSE 0 END) AS Complete,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=i.Id
   AND n.Number=TRY_CONVERT(bigint,TRANSLATE(i.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))
   AND NOT EXISTS(SELECT 1 FROM dbo.Invoices other WHERE other.Id<>i.Id AND TRY_CONVERT(bigint,TRANSLATE(other.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))=n.Number)) THEN 0 ELSE 1 END) AS NumberConflict,
  i.Date,COALESCE(r.Status,N'اعلام نشده') AS TaxStatus,CONVERT(bit,COALESCE(r.EverReported,0)) AS EverReported
 FROM dbo.Invoices i LEFT JOIN dbo.InvoiceReportingStates r ON r.Kind=N'Application' AND r.RecordId=i.Id WHERE i.Id=@Id;
END;
GO
ALTER PROCEDURE dbo.CommitSandboxInvoiceLifecycle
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

   IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers WHERE InvoiceId=@source)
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
ALTER PROCEDURE dbo.ReadSandboxExcelContext @Digest bit=0 WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 DECLARE @stateHash varchar(64)=NULL,@hashes nvarchar(max)=N'';
 IF @Digest=1
 BEGIN
  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>CASE WHEN OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 30 ELSE 31 END THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;
  SET @hashes=CONCAT(@hashes,N'AuditLogs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[AuditLogs] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'BankAccounts:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[BankAccounts] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'CompanySettings:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[CompanySettings] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Customers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Customers] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceItems:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceItems] ORDER BY [InvoiceId],[LineNumber] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReplacements:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReplacements] ORDER BY [InvoiceId],[Position] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReportingStates:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReportingStates] ORDER BY [Kind],[RecordId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Invoices:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Invoices] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceStatusHistory:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceStatusHistory] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Products:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Products] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxBankRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxBankRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCompanySettingsRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCompanySettingsRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCustomerRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCustomerRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxDraftRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxDraftRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceLifecycleEvents:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceLifecycleEvents] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceNumbers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceNumbers] ORDER BY [Number] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxLifecycleCheckpoints:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxLifecycleCheckpoints] ORDER BY [ReceiptId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxNumberingRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxNumberingRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxProductRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxProductRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Units:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Units] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelState:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelState] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalImportBatches:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalImportBatches] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceSummaries:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceSummaries] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceDetails:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceDetails] ORDER BY [SummaryId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelSyncJobs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelSyncJobs] ORDER BY [InvoiceId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  -- Bind restore receipts to schema/security as well as all protected data.
  SET @hashes=CONCAT(@hashes,N'Objects:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT o.object_id,o.name,o.type,o.parent_object_id,CONVERT(varchar(33),o.modify_date,126) Modified,CONVERT(varchar(64),HASHBYTES('SHA2_256',m.definition),2) ModuleHash,m.execute_as_principal_id,m.uses_ansi_nulls,m.uses_quoted_identifier FROM sys.objects o LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id WHERE o.is_ms_shipped=0 ORDER BY o.object_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Columns:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT c.object_id,c.column_id,c.name,c.user_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.collation_name,c.default_object_id FROM sys.columns c JOIN sys.objects o ON o.object_id=c.object_id WHERE o.is_ms_shipped=0 ORDER BY c.object_id,c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Indexes:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT i.object_id,i.index_id,i.name,i.is_unique,i.is_disabled,i.filter_definition,c.column_id,c.key_ordinal,c.is_included_column FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id LEFT JOIN sys.index_columns c ON c.object_id=i.object_id AND c.index_id=i.index_id WHERE o.is_ms_shipped=0 ORDER BY i.object_id,i.index_id,c.index_column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Permissions:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions ORDER BY class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Memberships:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT role_principal_id,member_principal_id FROM sys.database_role_members ORDER BY role_principal_id,member_principal_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Triggers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_id,is_disabled,is_instead_of_trigger FROM sys.triggers WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'ForeignKeys:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,referenced_object_id,is_disabled,is_not_trusted,delete_referential_action,update_referential_action FROM sys.foreign_keys WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Checks:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  -- 021 is optional: unchanged 27-table databases retain their exact prior digest.
  -- Dynamic reference avoids binding an uninstalled table; values remain protected.
  IF OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NOT NULL
  BEGIN
   DECLARE @unitHash varchar(64);
   EXEC sys.sp_executesql N'SELECT @h=CONVERT(varchar(64),HASHBYTES(''SHA2_256'',COALESCE((SELECT * FROM dbo.UnitIdentities ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES),N''[]'')),2);',N'@h varchar(64) OUTPUT',@h=@unitHash OUTPUT;
   SET @hashes=CONCAT(@hashes,N'UnitIdentities:',@unitHash);
  END;
  SET @hashes=CONCAT(@hashes,N'RecoveryV1:',(SELECT * FROM dbo.RecoveryState ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES),(SELECT * FROM dbo.RecoveryReservations ORDER BY Number FOR JSON PATH,INCLUDE_NULL_VALUES),(SELECT * FROM dbo.RecoveryClaims ORDER BY Number FOR JSON PATH,INCLUDE_NULL_VALUES));
  SET @stateHash=CONVERT(varchar(64),HASHBYTES('SHA2_256',@hashes),2);
 END;
 SELECT (SELECT
  JSON_QUERY((SELECT COALESCE((SELECT Revision FROM dbo.SandboxExcelState WHERE Id=1),0) Revision,(SELECT TaxIdentifier FROM dbo.SandboxExcelState WHERE Id=1) TaxIdentifier,(SELECT WorkbookPath FROM dbo.SandboxExcelState WHERE Id=1) WorkbookPath,(SELECT WorkbookHash FROM dbo.SandboxExcelState WHERE Id=1) WorkbookHash FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)) Settings,
  JSON_QUERY((SELECT Id,Sstid FROM dbo.Products ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) Products,
  JSON_QUERY((SELECT Id,BatchId,SourceRow,NumberKey,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson FROM dbo.HistoricalInvoiceSummaries ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) History,
  JSON_QUERY((SELECT SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256 FROM dbo.HistoricalInvoiceDetails ORDER BY SummaryId FOR JSON PATH,INCLUDE_NULL_VALUES)) Details,
  JSON_QUERY((SELECT j.*,i.Status CurrentStatus FROM dbo.SandboxExcelSyncJobs j JOIN dbo.Invoices i ON i.Id=j.InvoiceId ORDER BY j.InvoiceId FOR JSON PATH,INCLUDE_NULL_VALUES)) Jobs,
  JSON_QUERY((SELECT * FROM dbo.SandboxExcelCheckpoints ORDER BY ReceiptId FOR JSON PATH,INCLUDE_NULL_VALUES)) Receipts,
  JSON_QUERY((SELECT Id,InvoiceNumber Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH)) Numbered,
  JSON_QUERY((SELECT Number FROM dbo.SandboxInvoiceNumbers n WHERE InvoiceId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryClaims c WHERE c.Number=n.Number) ORDER BY Number FOR JSON PATH)) Reserved,
  JSON_QUERY((SELECT * FROM dbo.InvoiceReportingStates ORDER BY Kind,RecordId FOR JSON PATH,INCLUDE_NULL_VALUES)) Reporting,
  JSON_QUERY(COALESCE((SELECT N'['+STRING_AGG(CONVERT(nvarchar(max),N'"'+SourceHash+N'"'),N',')+N']' FROM(SELECT DISTINCT JSON_VALUE(Payload,'$.Data.Sha256') SourceHash FROM dbo.SandboxExcelRequests WHERE Kind='Connect') sources),N'[]')) VerifiedConnectionSources,@stateHash StateHash
  FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
END;
GO
ALTER PROCEDURE dbo.CommitSandboxRoutineInvoiceCorrection
 @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max),@Before nvarchar(max),@After nvarchar(max),@Archive nvarchar(max),@ParentAfter nvarchar(max)=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  IF ISNULL(JSON_VALUE(@Archive,'$.Action'),N'')<>N'InvoiceCorrected' OR @ParentAfter IS NOT NULL
   THROW 52601,N'Only same-ID routine correction is allowed.',1;
  IF @Key IS NULL OR @Key='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0
   OR ISNULL((CASE WHEN @Payload IS NULL THEN NULL WHEN ISJSON(@Payload)=1 AND UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@Payload,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))=123 THEN 1 ELSE 0 END),0)<>1 OR ISNULL((CASE WHEN @Before IS NULL THEN NULL WHEN ISJSON(@Before)=1 AND UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@Before,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))=123 THEN 1 ELSE 0 END),0)<>1
   OR ISNULL((CASE WHEN @After IS NULL THEN NULL WHEN ISJSON(@After)=1 AND UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@After,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))=123 THEN 1 ELSE 0 END),0)<>1 OR ISNULL((CASE WHEN @Archive IS NULL THEN NULL WHEN ISJSON(@Archive)=1 AND UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@Archive,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))=123 THEN 1 ELSE 0 END),0)<>1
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

   IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers WHERE InvoiceId=@source)
    OR NOT EXISTS(SELECT 1 FROM dbo.AuditLogs WHERE EntityType=N'Invoice' AND TRY_CONVERT(bigint,EntityId)=@source AND Action=N'InvoiceIssued')
    THROW 52603,N'Application-issued identity and reserved number required.',1;
   -- Routine recovery is the full immutable before/after event and audit, in this
   -- SAME transaction. This is NOT a backup/restore attestation.
   DECLARE @resource nvarchar(255)=N'Tandis.InvoiceOutput.'+CONVERT(nvarchar(30),@source);
   IF ISNULL(APPLOCK_MODE(N'public',@resource,N'Session'),N'NoLock')<>N'Exclusive'
    THROW 52604,N'Exclusive invoice output lock required.',1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@Archive) WHERE [key] COLLATE Latin1_General_100_BIN2=N'Backup' AND [type]<>0)
    THROW 52604,N'Routine correction must not claim a backup attestation.',1;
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
CREATE PROCEDURE dbo.CommitSandboxReconstruction
 @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max),
 @Id bigint,@Revision bigint,@OldNext bigint,@Next bigint,@Number bigint,@NumberText nvarchar(max),
 @ResponseJson nvarchar(max),@Snapshot nvarchar(max),@BankId bigint=NULL,@Totals nvarchar(max),@At nvarchar(max),
 @Evidence nvarchar(1000),@TaxStatus nvarchar(32)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 -- Own the entire transaction. A direct caller cannot commit a provisional reservation.
 IF @@TRANCOUNT<>0 THROW 52906,N'Reconstruction requires its own transaction; no partial helper exists.',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @unused bigint;EXEC dbo.OpenSandboxDraftTransaction @Allocate=0,@Id=@unused OUTPUT;
  IF @RequestId IS NULL OR @RequestId='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR DATALENGTH(@Actor)>512
   OR @RequestJson IS NULL OR ISJSON(@RequestJson,OBJECT)<>1 OR @Number IS NULL OR @Number<=0 OR @NumberText<>CONVERT(nvarchar(30),@Number)
   OR @Evidence IS NULL OR LEN(LTRIM(RTRIM(@Evidence)))=0 OR @TaxStatus IS NULL OR @TaxStatus NOT IN(N'اعلام شده',N'اعلام نشده')
   THROW 52907,N'Explicit reconstruction evidence and local tax status required.',1;
  IF EXISTS(SELECT 1 FROM dbo.RecoveryClaims WHERE RequestId=@RequestId)
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryClaims WHERE RequestId=@RequestId AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor) AND CONVERT(varbinary(max),RequestJson)=CONVERT(varbinary(max),@RequestJson))
    THROW 52905,N'Reconstruction key conflict.',1;
   DECLARE @replay nvarchar(max)=(SELECT ResponseJson FROM dbo.RecoveryClaims WHERE RequestId=@RequestId);
   COMMIT;SELECT @replay;RETURN;
  END;
  DECLARE @epoch uniqueidentifier,@originalStatus nvarchar(12),@originalDate date,@parentNumber bigint,@cancelAt nvarchar(max),@cancelReason nvarchar(max),@cancelBy nvarchar(max);
  SELECT @epoch=Epoch FROM dbo.RecoveryState WITH(UPDLOCK,HOLDLOCK) WHERE Id=1 AND Reconciled=1;
  IF @epoch IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.RecoveryReservations WITH(UPDLOCK,HOLDLOCK) WHERE Number=@Number AND Kind='Missing' AND Epoch=@epoch)
   OR EXISTS(SELECT 1 FROM dbo.RecoveryClaims WITH(UPDLOCK,HOLDLOCK) WHERE Number=@Number)
   OR NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number AND InvoiceId IS NULL)
   OR EXISTS(SELECT 1 FROM dbo.Invoices WHERE TRY_CONVERT(bigint,TRANSLATE(InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))=@Number)
   OR NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Revision=@Revision AND Status=N'Draft' AND InvoiceNumber IS NULL)
   OR NOT EXISTS(SELECT 1 FROM dbo.CompanySettings WHERE Id=1 AND NextInvoiceNumber=@OldNext AND NextInvoiceNumber>@Number)
   THROW 52908,N'Reservation unavailable, duplicate reconstruction or stale saved draft.',1;
  SELECT @originalStatus=OriginalStatus,@originalDate=OriginalDate,@parentNumber=OriginalParentNumber,@cancelAt=CancelledAt,@cancelReason=CancellationReason,@cancelBy=CancelledBy FROM dbo.RecoveryReservations WHERE Number=@Number;
  IF (@parentNumber IS NULL AND EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND ReplacesInvoiceId IS NOT NULL)) OR (@parentNumber IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.Invoices i JOIN dbo.Invoices p ON p.Id=i.ReplacesInvoiceId JOIN dbo.InvoiceReplacements r ON r.InvoiceId=p.Id AND r.RelatedInvoiceId=i.Id WHERE i.Id=@Id AND p.Status=N'Cancelled' AND TRY_CONVERT(bigint,TRANSLATE(p.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789'))=@parentNumber)) THROW 52909,N'Use the original cancelled parent and the existing replacement-draft workflow.',1;
  IF @originalStatus IS NOT NULL AND @originalStatus NOT IN(N'Issued',N'Cancelled') THROW 52909,N'Original lifecycle metadata not reconciled.',1;
  IF @originalDate IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Date=@originalDate) THROW 52909,N'Original invoice date required.',1;
  IF @originalStatus=N'Cancelled' AND (@cancelAt IS NULL OR @cancelReason IS NULL OR @cancelBy IS NULL) THROW 52909,N'Original cancellation evidence incomplete.',1;
  -- Temporary ownership is visible only within this owned transaction; the original number table stays append-only.
  INSERT dbo.RecoveryClaims(Number,InvoiceId,Epoch,RequestId,Actor,Evidence,TaxStatus,RequestJson,ResponseJson,At)
   VALUES(@Number,@Id,@epoch,@RequestId,@Actor,@Evidence,@TaxStatus,@RequestJson,@ResponseJson,@At);
  UPDATE dbo.Invoices SET InvoiceNumber=@NumberText WHERE Id=@Id AND Status=N'Draft' AND Revision=@Revision;
  IF @@ROWCOUNT<>1 THROW 52908,N'Stale saved draft.',1;
  EXEC dbo.CommitSandboxIssue @RequestId=@RequestId,@Actor=@Actor,@RequestJson=@RequestJson,@Id=@Id,@Revision=@Revision,@OldNext=@OldNext,@Next=@Next,@Number=@Number,@NumberText=@NumberText,@ResponseJson=@ResponseJson,@Snapshot=@Snapshot,@BankId=@BankId,@Totals=@Totals,@At=@At;
  UPDATE dbo.InvoiceReportingStates SET Status=@TaxStatus,EverReported=CASE WHEN @TaxStatus=N'اعلام شده' THEN 1 ELSE 0 END WHERE Kind=N'Application' AND RecordId=@Id;
  IF @@ROWCOUNT<>1 THROW 52910,N'Reporting state missing.',1;
  IF @originalStatus=N'Cancelled'
  BEGIN
   UPDATE dbo.Invoices SET Status=N'Cancelled',CancelledAt=@cancelAt,CancellationReason=@cancelReason,CancelledBy=@cancelBy WHERE Id=@Id;
   SET @ResponseJson=JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(@ResponseJson,'$.Status',2),'$.CancelledAt',@cancelAt),'$.CancellationReason',@cancelReason),'$.CancelledBy',@cancelBy);
   DECLARE @history bigint;EXEC dbo.AllocateSandboxPersistenceId @Entity=N'InvoiceStatusHistory',@Id=@history OUTPUT;
   INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason) VALUES(@history,@Id,N'Issued',N'Cancelled',@cancelAt,@cancelBy,@cancelReason);
  END;
  UPDATE dbo.RecoveryClaims SET ResponseJson=@ResponseJson WHERE Number=@Number;
  DECLARE @audit bigint;EXEC dbo.AllocateSandboxPersistenceId @Entity=N'AuditLogs',@Id=@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   SELECT @audit,N'Invoice',CONVERT(nvarchar(30),@Id),N'InvoiceReconstructed',@Actor,(SELECT Number,Epoch,RequestId,Evidence,TaxStatus FROM dbo.RecoveryClaims WHERE Number=@Number FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),@At;
  COMMIT;
  SELECT @ResponseJson;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON dbo.RecoveryState TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON dbo.RecoveryReservations TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON dbo.RecoveryClaims TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE ON dbo.RecoveryIssuedNumbers TO TandisSandboxDraftApplication;
GRANT EXECUTE ON dbo.ListRecoveryReservations TO TandisSandboxDraftApplication;
GRANT EXECUTE ON dbo.ReadSandboxReconstructionRequest TO TandisSandboxDraftApplication;
GRANT EXECUTE ON dbo.CommitSandboxReconstruction TO TandisSandboxDraftApplication;
COMMIT;
