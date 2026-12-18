-- UNEXECUTED sandbox draft. Requires installed 001-003 and 005, NEVER 004.
-- No seeds, counter initialization, data imports or updates to existing drafts.
-- Existing historical/numbered imports require a separately reviewed canonical
-- reservation import BEFORE enabling issuing; never discard colliding numbers.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 51400,N'Only local SQL Server 2022 sandbox is supported.',1;
IF OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxInvoice',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxDraftRequest',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId',N'P') IS NULL
 OR OBJECT_ID(N'dbo.SandboxDraftRequests',N'U') IS NULL
 OR OBJECT_ID(N'dbo.BankAccounts',N'U') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 51401,N'Installed 001-003 and 005 required; 004 is not required.',1;
IF OBJECT_ID(N'dbo.SandboxInvoiceNumbers') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxIssueContext') IS NOT NULL
 OR OBJECT_ID(N'dbo.CommitSandboxIssue') IS NOT NULL
 OR OBJECT_ID(N'dbo.ListSandboxIssueCatalog') IS NOT NULL
 OR OBJECT_ID(N'dbo.InvoiceReportingStates') IS NOT NULL
 THROW 51402,N'Issuing objects already exist; never rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
IF EXISTS(SELECT 1 FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL OR Status<>N'Draft')
 OR OBJECT_ID(N'dbo.HistoricalInvoiceSummaries') IS NOT NULL
 THROW 51403,N'Historical number reconciliation/reservation import required; no schema or data changes committed.',1;
CREATE TABLE dbo.SandboxInvoiceNumbers (
 Number bigint NOT NULL CONSTRAINT PK_SandboxInvoiceNumbers PRIMARY KEY CHECK(Number>0),
 InvoiceId bigint NULL,
 CONSTRAINT FK_SandboxInvoiceNumbers_Invoice FOREIGN KEY(InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION
);
-- Multiple NULL owners represent distinct permanently reserved historical numbers.
CREATE UNIQUE INDEX UX_SandboxInvoiceNumbers_Invoice ON dbo.SandboxInvoiceNumbers(InvoiceId) WHERE InvoiceId IS NOT NULL;
-- V1 issuance also creates the initial tax-reporting state. Kind has a finite
-- two-literal domain; one extra character prevents truncation of trailing
-- spaces from turning an invalid value into an allowed 11-character literal.
CREATE TABLE dbo.InvoiceReportingStates (
 Kind nvarchar(12) NOT NULL,
 RecordId bigint NOT NULL,
 Status nvarchar(max) NOT NULL,
 EverReported bigint NOT NULL CHECK(EverReported IN(0,1)),
 Revision bigint NOT NULL DEFAULT 0,
 CONSTRAINT PK_InvoiceReportingStates PRIMARY KEY(Kind,RecordId),
 CONSTRAINT CK_InvoiceReportingStates_Kind CHECK (
  (DATALENGTH(Kind)=DATALENGTH(N'Application') AND CONVERT(varbinary(max),Kind)=CONVERT(varbinary(max),N'Application')) OR
  (DATALENGTH(Kind)=DATALENGTH(N'Historical') AND CONVERT(varbinary(max),Kind)=CONVERT(varbinary(max),N'Historical'))),
 CONSTRAINT CK_InvoiceReportingStates_Status CHECK (
  (DATALENGTH(Status)=DATALENGTH(N'اعلام شده') AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'اعلام شده') AND EverReported=1) OR
  (DATALENGTH(Status)=DATALENGTH(N'اعلام نشده') AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'اعلام نشده')))
);
-- Polymorphic V1 RecordId has no FK: historical records have another source.
-- No reporting update procedure is exposed in this slice.
GO
CREATE TRIGGER dbo.InvoiceReportingStates_NoDelete ON dbo.InvoiceReportingStates
INSTEAD OF DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted) THROW 51408,N'Tax history cannot be deleted.',1;
END;
GO
CREATE TRIGGER dbo.InvoiceReportingStates_Protect ON dbo.InvoiceReportingStates
AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 -- No application path updates identity columns, even as no-op assignments.
 IF UPDATE(Kind) OR UPDATE(RecordId)
  OR EXISTS(SELECT 1 FROM deleted d JOIN inserted i ON i.Kind=d.Kind AND i.RecordId=d.RecordId WHERE d.EverReported=1 AND i.EverReported=0)
  THROW 51409,N'Tax identity and reported history are permanent.',1;
END;
GO
CREATE TRIGGER dbo.SandboxInvoiceNumbers_AppendOnly ON dbo.SandboxInvoiceNumbers
INSTEAD OF UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted) OR EXISTS(SELECT 1 FROM inserted)
  THROW 51404,N'Invoice numbers are permanently reserved.',1;
END;
GO
CREATE PROCEDURE dbo.ListSandboxIssueCatalog
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 51405,N'Shared exclusive transaction gate required.',1;
 SELECT JSON_QUERY((SELECT Id,Name,COALESCE(PersonType,N'') AS PersonType,NationalIdentifier,EconomicNumber,
  PostalCode,Province,City,Address,Phone,Notes,CONVERT(bit,IsActive) AS IsActive FROM dbo.Customers ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) AS Customers,
  JSON_QUERY((SELECT Id,Name,COALESCE(ProductCode,N'') AS ProductCode,Category,Unit,DefaultUnitPriceMinor,
   CONVERT(bit,IsActive) AS IsActive,Sstid FROM dbo.Products ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) AS Products
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxIssueContext @CustomerId bigint, @BankId bigint=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 51405,N'Shared exclusive transaction gate required.',1;
 DECLARE @company nvarchar(max)=(SELECT * FROM dbo.CompanySettings WHERE Id=1 FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
 SELECT (SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1) AS [Next],
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Customers WHERE Id=@CustomerId) THEN 1 ELSE 0 END) AS CustomerExists,
  @company AS CompanyJson,
  JSON_QUERY((SELECT Id,BankName,IBAN,CardNumber,Information FROM dbo.BankAccounts
    WHERE (@BankId IS NOT NULL AND Id=@BankId) OR (@BankId IS NULL AND IsDefault=1)
    FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)) AS Bank,
  JSON_QUERY((SELECT Id,InvoiceNumber AS Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH)) AS Numbered,
  JSON_QUERY((SELECT Number FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NULL ORDER BY Number FOR JSON PATH)) AS Historical
 FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER;
END;
GO
CREATE PROCEDURE dbo.CommitSandboxIssue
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
    OR NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number AND InvoiceId=@Id)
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
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxInvoiceNumbers TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.InvoiceReportingStates TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxIssueContext TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.CommitSandboxIssue TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ListSandboxIssueCatalog TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
