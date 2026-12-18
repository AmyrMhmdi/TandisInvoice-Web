-- UNEXECUTED 012. Source: SqliteBusinessWorkflowStore.SaveBankAccount.
-- Core owns normalization; actor comes from the authenticated server, never HTTP input.
-- No dependency on deferred 004, no seeds/imports/deletes or invoice/company writes.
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
 OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>HOST_NAME()
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<130
 THROW 52200,N'Local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.BankAccounts',N'U') IS NULL OR OBJECT_ID(N'dbo.AuditLogs',N'U') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL OR OBJECT_ID(N'dbo.BaseUtcText',N'FN') IS NULL
 OR OBJECT_ID(N'dbo.ListSandboxBankAccounts',N'P') IS NULL
 OR NOT EXISTS(SELECT 1 FROM sys.database_principals WHERE name=N'TandisSandboxDraftApplication' AND type='R')
 THROW 52200,N'Installed 001/003/005/011 dependencies required; 004 is not required.',1;
IF OBJECT_ID(N'dbo.SaveBankAccount') IS NOT NULL OR OBJECT_ID(N'dbo.AllocateBankWriteId') IS NOT NULL
 THROW 52200,N'004 must remain deferred; stop for review.',1;
IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN
 (N'SandboxBankRequests',N'PK_SandboxBankRequests',N'FK_SandboxBankRequests_Bank',N'FK_SandboxBankRequests_Audit',
 N'AllocateSandboxBankWriteId',N'SaveSandboxBankAccount'))
 THROW 52200,N'012 object already exists; never rerun/replace.',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.BankAccounts')
 AND name=N'OneDefaultBank' AND is_unique=1 AND has_filter=1 AND is_disabled=0)
 OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.BankAccounts_NoDelete',N'TR') AND is_disabled=0)
 OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.AuditLogs_AppendOnly',N'TR') AND is_disabled=0)
 THROW 52200,N'Default-index and historical protections required.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxBankRequests (
 RequestKey uniqueidentifier NOT NULL CONSTRAINT PK_SandboxBankRequests PRIMARY KEY,
 Actor nvarchar(max) NOT NULL,Payload nvarchar(max) NOT NULL,Response nvarchar(max) NOT NULL,
 BankId bigint NOT NULL CONSTRAINT FK_SandboxBankRequests_Bank REFERENCES dbo.BankAccounts(Id) ON DELETE NO ACTION ON UPDATE NO ACTION,
 AuditId bigint NOT NULL CONSTRAINT FK_SandboxBankRequests_Audit REFERENCES dbo.AuditLogs(Id) ON DELETE NO ACTION ON UPDATE NO ACTION
);
GO
-- Internal, ordinary SQLite INTEGER PRIMARY KEY allocation; caller inserts before next allocation.
CREATE PROCEDURE dbo.AllocateSandboxBankWriteId @Entity sysname,@Id bigint OUTPUT
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SET @Id=NULL;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 52200,N'Shared transaction gate required before allocation.',1;
 DECLARE @highest bigint,@attempt int=0,@used bit;
 IF @Entity=N'BankAccounts' SELECT @highest=MAX(Id) FROM dbo.BankAccounts WITH(READCOMMITTEDLOCK);
 ELSE IF @Entity=N'AuditLogs' SELECT @highest=MAX(Id) FROM dbo.AuditLogs WITH(READCOMMITTEDLOCK);
 ELSE THROW 52201,N'Unsupported allocation entity.',1;
 IF @highest IS NULL BEGIN SET @Id=1;RETURN;END;
 IF @highest<9223372036854775807 BEGIN SET @Id=@highest+1;RETURN;END;
 WHILE @attempt<100
 BEGIN
  SET @attempt+=1;
  SET @Id=CONVERT(bigint,CRYPT_GEN_RANDOM(8)) & CONVERT(bigint,9223372036854775807);
  IF @Id=0 CONTINUE;
  IF @Entity=N'BankAccounts' SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.BankAccounts WHERE Id=@Id) THEN 1 ELSE 0 END;
  ELSE SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.AuditLogs WHERE Id=@Id) THEN 1 ELSE 0 END;
  IF @used=0 RETURN;
 END;
 SET @Id=NULL;
 THROW 52201,N'Unused ID allocation failed.',1;
END;
GO
CREATE PROCEDURE dbo.SaveSandboxBankAccount @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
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
 IF @@TRANCOUNT<>0 THROW 52200,N'No ambient transaction allowed.',1;
 SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
 IF DB_NAME()<>N'TandisWeb_Sandbox'
  OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
  THROW 52200,N'Local sandbox only.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000'
  OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR @Payload IS NULL OR ISJSON(@Payload)<>1
  THROW 52201,N'Valid key, trusted actor and normalized request required.',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  EXEC dbo.AcquireBaseTextWriteLock;
  DECLARE @oldActor nvarchar(max),@oldPayload nvarchar(max),@response nvarchar(max);
  SELECT @oldActor=Actor,@oldPayload=Payload,@response=Response FROM dbo.SandboxBankRequests WHERE RequestKey=@RequestKey;
  IF @oldActor IS NOT NULL
  BEGIN
   IF DATALENGTH(@oldActor)<>DATALENGTH(@Actor) OR CONVERT(varbinary(max),@oldActor)<>CONVERT(varbinary(max),@Actor)
    OR DATALENGTH(@oldPayload)<>DATALENGTH(@Payload) OR CONVERT(varbinary(max),@oldPayload)<>CONVERT(varbinary(max),@Payload)
    THROW 52204,N'Request key belongs to another actor/payload.',1;
   COMMIT TRANSACTION;SELECT @response;RETURN;
  END;
  DECLARE @idText nvarchar(max),@revisionText nvarchar(max),@bankName nvarchar(max),@iban nvarchar(max),
   @card nvarchar(max),@information nvarchar(max),@defaultText nvarchar(max);
  SELECT @idText=Id,@revisionText=Revision,@bankName=BankName,@iban=IBAN,@card=CardNumber,
   @information=Information,@defaultText=IsDefault
  FROM OPENJSON(@Payload) WITH(Id nvarchar(max),Revision nvarchar(max),BankName nvarchar(max),IBAN nvarchar(max),
   CardNumber nvarchar(max),Information nvarchar(max),IsDefault nvarchar(max));
  DECLARE @id bigint=TRY_CONVERT(bigint,@idText),@revision bigint=TRY_CONVERT(bigint,@revisionText),
   @requestedDefault bigint=CASE @defaultText WHEN N'true' THEN 1 WHEN N'false' THEN 0 END;
  -- Null ID is create; zero must never be silently interpreted as create.
  IF LEFT(LTRIM(@Payload),1)<>N'{' OR (SELECT COUNT(*) FROM OPENJSON(@Payload))<>7
   OR NOT EXISTS(SELECT 1 FROM OPENJSON(@Payload) WHERE DATALENGTH([key])=DATALENGTH(N'Id')
    AND CONVERT(varbinary(max),[key])=CONVERT(varbinary(max),N'Id') AND type IN(0,1,2))
   OR NOT EXISTS(SELECT 1 FROM OPENJSON(@Payload) WHERE DATALENGTH([key])=DATALENGTH(N'IsDefault')
    AND CONVERT(varbinary(max),[key])=CONVERT(varbinary(max),N'IsDefault') AND type=3)
   OR (@idText IS NOT NULL AND @id IS NULL) OR @id=0 OR @revision IS NULL OR @requestedDefault IS NULL
   OR @bankName IS NULL OR @iban IS NULL OR @card IS NULL OR @information IS NULL
   THROW 52201,N'Invalid bank request shape.',1;
  IF (@id IS NULL AND @revision<>0) OR @revision=9223372036854775807
   THROW 52203,N'Invalid or exhausted revision; reopen.',1;
  IF @id IS NULL AND EXISTS(SELECT 1 FROM dbo.BankAccounts WHERE Id=0)
   THROW 52201,N'Historical zero bank identity requires review before creating accounts.',1;
  DECLARE @found bit=0,@wasDefault bigint,@storedRevision bigint,@makeDefault bigint,
   @savedId bigint,@auditId bigint,@beforeJson nvarchar(max)=NULL,@afterJson nvarchar(max),@details nvarchar(max);
  SELECT @found=1,@wasDefault=IsDefault,@storedRevision=Revision FROM dbo.BankAccounts WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id;
  IF @id IS NOT NULL AND (@found=0 OR @storedRevision<>@revision)
   THROW 52203,N'Bank missing or revision changed; reopen.',1;
  SET @makeDefault=CASE WHEN @requestedDefault=1 OR @wasDefault=1
   OR NOT EXISTS(SELECT 1 FROM dbo.BankAccounts WHERE IsDefault=1) THEN 1 ELSE 0 END;
  IF @requestedDefault=1 AND EXISTS(SELECT 1 FROM dbo.BankAccounts
   WHERE IsDefault=1 AND (@id IS NULL OR Id<>@id) AND Revision=9223372036854775807)
   THROW 52203,N'Another default bank revision is exhausted.',1;
  IF @id IS NOT NULL
   SELECT @beforeJson=(SELECT Id,Revision,BankName,IBAN,CardNumber,Information,CONVERT(bit,IsDefault) IsDefault,
    BankName+CASE WHEN IsDefault=1 THEN N' — پیش‌فرض' ELSE N'' END+N' — '+IBAN
     +CASE WHEN DATALENGTH(CardNumber)>0 THEN N' / کارت '+CardNumber ELSE N'' END Label
    FROM dbo.BankAccounts WHERE Id=@id FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  IF @id IS NULL
  BEGIN
   EXEC dbo.AllocateSandboxBankWriteId @Entity=N'BankAccounts',@Id=@savedId OUTPUT;
   IF @savedId<=0 THROW 52201,N'Non-positive new bank ID requires a legacy policy; no IDs remapped.',1;
  END
  ELSE SET @savedId=@id;
  -- Exactly V1: demote other defaults only on an explicitly requested switch.
  IF @requestedDefault=1
   UPDATE dbo.BankAccounts SET IsDefault=0,Revision=Revision+1 WHERE IsDefault=1 AND Id<>@savedId;
  IF @id IS NULL
   INSERT dbo.BankAccounts(Id,BankName,IBAN,CardNumber,Information,IsDefault,Revision)
    VALUES(@savedId,@bankName,@iban,@card,@information,@makeDefault,0);
  ELSE
  BEGIN
   UPDATE dbo.BankAccounts SET BankName=@bankName,IBAN=@iban,CardNumber=@card,Information=@information,
    IsDefault=@makeDefault,Revision=Revision+1 WHERE Id=@id AND Revision=@revision;
   IF @@ROWCOUNT<>1 THROW 52203,N'Bank revision changed.',1;
  END;
  -- V1 audit snapshots keep complete Before/After fields, including derived Label.
  SELECT @afterJson=(SELECT Id,Revision,BankName,IBAN,CardNumber,Information,CONVERT(bit,IsDefault) IsDefault,
   BankName+CASE WHEN IsDefault=1 THEN N' — پیش‌فرض' ELSE N'' END+N' — '+IBAN
    +CASE WHEN DATALENGTH(CardNumber)>0 THEN N' / کارت '+CardNumber ELSE N'' END Label
   FROM dbo.BankAccounts WHERE Id=@savedId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  SET @details=(SELECT JSON_QUERY(@beforeJson) AS [Before],JSON_QUERY(@afterJson) AS [After] FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  EXEC dbo.AllocateSandboxBankWriteId @Entity=N'AuditLogs',@Id=@auditId OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson)
   VALUES(@auditId,N'BankAccount',CONVERT(nvarchar(30),@savedId),N'BankAccountSaved',@Actor,@details);
  -- Browser-facing IDs/revisions are strings; internal audit JSON retains the V1 shape.
  SET @response=(SELECT CONVERT(nvarchar(30),Id) Id,CONVERT(nvarchar(30),Revision) Revision,
   BankName,IBAN,CardNumber,Information,CONVERT(bit,IsDefault) IsDefault
   FROM dbo.BankAccounts WHERE Id=@savedId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxBankRequests(RequestKey,Actor,Payload,Response,BankId,AuditId)
   VALUES(@RequestKey,@Actor,@Payload,@response,@savedId,@auditId);
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxBankRequests TO TandisSandboxDraftApplication;
DENY EXECUTE ON OBJECT::dbo.AllocateSandboxBankWriteId TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxBankAccount TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
