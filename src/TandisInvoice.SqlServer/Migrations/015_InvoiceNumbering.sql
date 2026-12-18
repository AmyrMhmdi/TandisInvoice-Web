-- UNEXECUTED. Local sandbox only. Does not renumber invoices or initialize counters.
-- Final WPF: blank counter=NULL; positive counter must exceed every parsed
-- application invoice number, including cancelled invoices and legacy drafts.
-- Historical unowned reservations are skipped by existing automatic issuance.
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
 THROW 52700,N'Exact local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.AssertSandboxLifecycle',N'P') IS NULL OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId',N'P') IS NULL OR OBJECT_ID(N'dbo.SandboxInvoiceNumbers',N'U') IS NULL
 OR OBJECT_ID(N'dbo.CompanySettings',N'U') IS NULL OR OBJECT_ID(N'dbo.AuditLogs_AppendOnly',N'TR') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 OR OBJECT_ID(N'dbo.SaveBankAccount') IS NOT NULL OR OBJECT_ID(N'dbo.AllocateBankWriteId') IS NOT NULL
 THROW 52700,N'Installed dependencies required; 004 stays deferred.',1;
IF OBJECT_ID(N'dbo.SandboxNumberingRequests') IS NOT NULL OR OBJECT_ID(N'dbo.SandboxNumberingRequests_AppendOnly') IS NOT NULL
 OR OBJECT_ID(N'dbo.ParseSandboxInvoiceNumber') IS NOT NULL OR OBJECT_ID(N'dbo.ReadSandboxInvoiceNumbering') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxNumberingRequest') IS NOT NULL OR OBJECT_ID(N'dbo.SaveSandboxInvoiceNumbering') IS NOT NULL
 THROW 52700,N'Numbering objects exist; never rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxNumberingRequests(
 RequestId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxNumberingRequests PRIMARY KEY,
 Revision bigint NOT NULL CONSTRAINT UQ_SandboxNumberingRequests_Revision UNIQUE CONSTRAINT CK_SandboxNumberingRequests_Revision CHECK(Revision>0),
 Actor nvarchar(max) NOT NULL,
 Payload nvarchar(max) NOT NULL CONSTRAINT CK_SandboxNumberingRequests_Payload CHECK(ISJSON(Payload,OBJECT)=1),
 OriginalNext bigint NULL CONSTRAINT CK_SandboxNumberingRequests_Original CHECK(OriginalNext IS NULL OR OriginalNext>0),
 NextNumber bigint NULL CONSTRAINT CK_SandboxNumberingRequests_Next CHECK(NextNumber IS NULL OR NextNumber>0),
 ResponseJson nvarchar(max) NOT NULL CONSTRAINT CK_SandboxNumberingRequests_Response CHECK(ISJSON(ResponseJson,OBJECT)=1),
 AuditId bigint NOT NULL, CreatedAt nvarchar(max) NOT NULL,
 CONSTRAINT FK_SandboxNumberingRequests_Audit FOREIGN KEY(AuditId) REFERENCES dbo.AuditLogs(Id) ON DELETE NO ACTION
);
GO
CREATE TRIGGER dbo.SandboxNumberingRequests_AppendOnly ON dbo.SandboxNumberingRequests INSTEAD OF UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM inserted) OR EXISTS(SELECT 1 FROM deleted) THROW 52701,N'Numbering request evidence is immutable.',1;END;
GO
CREATE FUNCTION dbo.ParseSandboxInvoiceNumber(@text nvarchar(max)) RETURNS bigint AS
BEGIN
 -- Exact UTF-16 whitespace/digit semantics of .NET Trim + NormalizeDigits +
 -- Int64.TryParse(NumberStyles.None). Never SQL text equality/LIKE/length caps.
 IF @text IS NULL RETURN NULL;
 DECLARE @first bigint=1,@last bigint=DATALENGTH(@text)/2,@code int,@digit int,@number bigint=0;
 WHILE @first<=@last
 BEGIN
  SET @code=UNICODE(SUBSTRING(@text COLLATE Latin1_General_100_BIN2,@first,1));
  IF @code NOT IN(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288) BREAK;
  SET @first+=1;
 END;
 WHILE @last>=@first
 BEGIN
  SET @code=UNICODE(SUBSTRING(@text COLLATE Latin1_General_100_BIN2,@last,1));
  IF @code NOT IN(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288) BREAK;
  SET @last-=1;
 END;
 IF @first>@last RETURN NULL;
 -- Int64.TryParse permits trailing NUL terminators after digits, but not an
 -- embedded NUL or whitespace before a terminator. Preserve that final-V1 quirk.
 WHILE @last>=@first AND UNICODE(SUBSTRING(@text COLLATE Latin1_General_100_BIN2,@last,1))=0 SET @last-=1;
 IF @first>@last RETURN NULL;
 WHILE @first<=@last
 BEGIN
  SET @code=UNICODE(SUBSTRING(@text COLLATE Latin1_General_100_BIN2,@first,1));
  SET @digit=CASE WHEN @code BETWEEN 48 AND 57 THEN @code-48 WHEN @code BETWEEN 1776 AND 1785 THEN @code-1776 WHEN @code BETWEEN 1632 AND 1641 THEN @code-1632 ELSE -1 END;
  IF @digit<0 OR @number>922337203685477580 OR (@number=922337203685477580 AND @digit>7) RETURN NULL;
  SET @number=@number*10+@digit;SET @first+=1;
 END;
 RETURN @number;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxInvoiceNumbering WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 IF NOT EXISTS(SELECT 1 FROM dbo.CompanySettings WHERE Id=1) THROW 52701,N'Company singleton missing; never recreate it.',1;
 DECLARE @json nvarchar(max)=(SELECT
  CONVERT(nvarchar(30),(SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1)) AS [Next],
  CONVERT(nvarchar(30),COALESCE((SELECT MAX(Revision) FROM dbo.SandboxNumberingRequests),0)) AS Revision,
  JSON_QUERY((SELECT CONVERT(nvarchar(30),Id) Id,InvoiceNumber Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) AS Numbered,
  JSON_QUERY((SELECT CONVERT(nvarchar(30),Number) Number FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NULL ORDER BY Number FOR JSON PATH)) AS Historical
  FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
 SELECT @json;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxNumberingRequest @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 IF EXISTS(SELECT 1 FROM dbo.SandboxNumberingRequests WHERE RequestId=@Key)
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM dbo.SandboxNumberingRequests WHERE RequestId=@Key
   AND DATALENGTH(Actor)=DATALENGTH(@Actor) AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor)
   AND DATALENGTH(Payload)=DATALENGTH(@Payload) AND CONVERT(varbinary(max),Payload)=CONVERT(varbinary(max),@Payload))
   THROW 52702,N'Key bound to another actor/payload.',1;
  SELECT ResponseJson FROM dbo.SandboxNumberingRequests WHERE RequestId=@Key;
 END;
END;
GO
CREATE PROCEDURE dbo.SaveSandboxInvoiceNumbering
 @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max),@OriginalNext bigint=NULL,@OriginalRevision bigint,
 @Next bigint=NULL,@Response nvarchar(max),@At nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  IF @Key IS NULL OR @Key='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0
   OR ISNULL(ISJSON(@Payload,OBJECT),0)<>1 OR ISNULL(ISJSON(@Response,OBJECT),0)<>1 OR @At IS NULL OR TRY_CONVERT(datetimeoffset,@At) IS NULL
   THROW 52701,N'Complete trusted application request required.',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxNumberingRequests WHERE RequestId=@Key) THROW 52702,N'Replay before commit.',1;
  DECLARE @rawText nvarchar(max),@payloadOriginal bigint,@payloadRevision bigint;
  SELECT @rawText=NextText,@payloadOriginal=OriginalNext,@payloadRevision=OriginalRevision FROM OPENJSON(@Payload)
   WITH(NextText nvarchar(max),OriginalNext bigint,OriginalRevision bigint);
  IF @rawText IS NULL OR @payloadRevision IS NULL OR @payloadRevision<>@OriginalRevision
   OR (@payloadOriginal IS NULL AND @OriginalNext IS NOT NULL) OR (@payloadOriginal IS NOT NULL AND @OriginalNext IS NULL)
   OR @payloadOriginal<>@OriginalNext THROW 52701,N'Canonical request context mismatch.',1;
  DECLARE @blank bit=1,@position bigint=1,@rawCode int,@parsed bigint;
  WHILE @position<=DATALENGTH(@rawText)/2
  BEGIN
   SET @rawCode=UNICODE(SUBSTRING(@rawText COLLATE Latin1_General_100_BIN2,@position,1));
   IF @rawCode NOT IN(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288) BEGIN SET @blank=0;BREAK;END;
   SET @position+=1;
  END;
  SET @parsed=dbo.ParseSandboxInvoiceNumber(@rawText);
  IF (@blank=1 AND @Next IS NOT NULL) OR (@blank=0 AND (@parsed IS NULL OR @parsed<=0 OR @Next IS NULL OR @Next<>@parsed))
   THROW 52701,N'Counter does not match the original WPF-normalized input.',1;
  DECLARE @revision bigint=COALESCE((SELECT MAX(Revision) FROM dbo.SandboxNumberingRequests),0),@current bigint,@highest bigint;
  IF NOT EXISTS(SELECT 1 FROM dbo.CompanySettings WHERE Id=1) THROW 52701,N'Missing singleton; no replacement row allowed.',1;
  SELECT @current=NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;
  IF @OriginalRevision IS NULL OR @OriginalRevision<0 OR @revision<>@OriginalRevision OR @revision=9223372036854775807
   OR (@current IS NULL AND @OriginalNext IS NOT NULL) OR (@current IS NOT NULL AND @OriginalNext IS NULL) OR @current<>@OriginalNext
   THROW 52703,N'Stale numbering state.',1;
  SELECT @highest=MAX(dbo.ParseSandboxInvoiceNumber(InvoiceNumber)) FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL;
  IF @Next IS NOT NULL AND (@Next<=0 OR @Next<=@highest) THROW 52701,N'Counter must exceed every numbered application invoice, including cancelled records.',1;
  DECLARE @responseNext bigint,@responseRevision bigint;
  SELECT @responseNext=[Next],@responseRevision=Revision FROM OPENJSON(@Response) WITH([Next] bigint,Revision bigint);
  IF @responseRevision IS NULL OR @responseRevision<>@revision+1 OR (@responseNext IS NULL AND @Next IS NOT NULL)
   OR (@responseNext IS NOT NULL AND @Next IS NULL) OR @responseNext<>@Next THROW 52701,N'Replay response mismatch.',1;
  -- Only the counter is written. Existing touch trigger owns UpdatedAt; all
  -- company/bank/tax/NULL fields and every invoice/number claim remain untouched.
  IF (@current IS NULL AND @Next IS NOT NULL) OR (@current IS NOT NULL AND @Next IS NULL) OR @current<>@Next
   UPDATE dbo.CompanySettings SET NextInvoiceNumber=@Next WHERE Id=1;
  DECLARE @audit bigint,@details nvarchar(max)=(SELECT CONVERT(nvarchar(30),@current) OriginalNext,CONVERT(nvarchar(30),@Next) NextNumber,CONVERT(nvarchar(30),@revision+1) Revision,CONVERT(varchar(36),@Key) RequestId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N'AuditLogs',@Id=@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N'CompanySettings',N'1',N'InvoiceNumberingSettingsSaved',@Actor,@details,@At);
  INSERT dbo.SandboxNumberingRequests(RequestId,Revision,Actor,Payload,OriginalNext,NextNumber,ResponseJson,AuditId,CreatedAt)
   VALUES(@Key,@revision+1,@Actor,@Payload,@current,@Next,@Response,@audit,@At);
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxNumberingRequests TO TandisSandboxDraftApplication;
DENY EXECUTE ON OBJECT::dbo.ParseSandboxInvoiceNumber TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxInvoiceNumbering TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxNumberingRequest TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxInvoiceNumbering TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
