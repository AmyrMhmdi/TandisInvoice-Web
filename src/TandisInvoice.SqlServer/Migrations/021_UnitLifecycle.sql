-- DRAFT / NOT INSTALLED. Keep outside active Migrations and protected baseline.
-- Includes the reviewed optional-registry StateHash extension; installation still requires separate approval.
-- Local sandbox only. SQL 2019+ syntax; installed dependencies retain their requirements.
:ON ERROR EXIT
SET NOCOUNT ON;SET XACT_ABORT ON;SET ANSI_NULLS ON;SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 THROW 52921,N'Exact local sandbox required.',1;
IF OBJECT_ID(N'dbo.UnitIdentities') IS NOT NULL OR OBJECT_ID(N'dbo.ManageSandboxUnit') IS NOT NULL
 OR COL_LENGTH(N'dbo.Units',N'ManagementRevision') IS NOT NULL THROW 52921,N'021 already exists; never rerun.',1;
IF COL_LENGTH(N'dbo.Units',N'IsActive') IS NULL OR OBJECT_ID(N'dbo.UnitTextReferences',N'FN') IS NULL
 OR OBJECT_ID(N'dbo.DeactivateSandboxUnit',N'P') IS NULL OR OBJECT_ID(N'dbo.SaveSandboxUnit',N'P') IS NULL
 OR OBJECT_ID(N'dbo.FK_SandboxProductRequests_Unit',N'F') IS NULL
 OR (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27
 OR OBJECT_ID(N'dbo.HistoricalInvoiceSummaries',N'U') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 52921,N'Installed 018/019/020 and reviewed 27-table schema required.',1;
-- Pin latest effective 016 definition; 017-020 do not redefine this procedure.
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxExcelContext')),N''),NCHAR(13),N''))),2)<>'DD4F0FDEE74CAD155936DD6F688709AD2096BBCCCA3C7AE18ED6C57010B3B3C0'
 THROW 52921,N'Current context definition differs from reviewed effective source; stop without replacement.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
-- Retained identity and aliases keep immutable requests/FKs valid after physical
-- removal of an UNUSED Units row. This is not a second selectable unit catalogue.
CREATE TABLE dbo.UnitIdentities(
 Id bigint NOT NULL CONSTRAINT PK_UnitIdentities PRIMARY KEY,
 NamesJson nvarchar(max) NOT NULL CONSTRAINT CK_UnitIdentities_JSON CHECK(ISJSON(NamesJson)=1 AND LEFT(NamesJson,1)=N'['),
 IsDeleted bit NOT NULL CONSTRAINT DF_UnitIdentities_IsDeleted DEFAULT(0)
);
INSERT dbo.UnitIdentities(Id,NamesJson)
 SELECT u.Id,(SELECT dbo.UnitNameKey(u.Name) AS Name FOR JSON PATH) FROM dbo.Units u;
ALTER TABLE dbo.Units ADD ManagementRevision bigint NOT NULL CONSTRAINT DF_Units_ManagementRevision DEFAULT(0)
 CONSTRAINT CK_Units_ManagementRevision CHECK(ManagementRevision>=0);
-- Only this FK is retargeted. Actor, keys, payload, response and UnitId are NEVER rewritten.
ALTER TABLE dbo.SandboxProductRequests DROP CONSTRAINT FK_SandboxProductRequests_Unit;
ALTER TABLE dbo.SandboxProductRequests WITH CHECK ADD CONSTRAINT FK_SandboxProductRequests_Unit
 FOREIGN KEY(UnitId) REFERENCES dbo.UnitIdentities(Id) ON DELETE NO ACTION;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.UnitIdentities TO TandisSandboxDraftApplication;
GO
CREATE TRIGGER dbo.Units_IdentityGuard ON dbo.Units AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
  THROW 52921,N'Shared unit write gate required.',1;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.UnitIdentities h ON h.Id=i.Id)
  OR EXISTS(SELECT 1 FROM inserted i CROSS JOIN dbo.UnitIdentities h CROSS APPLY OPENJSON(h.NamesJson) WITH(Name nvarchar(max)) n
   WHERE DATALENGTH(n.Name)=DATALENGTH(dbo.UnitNameKey(i.Name)) AND CONVERT(varbinary(max),n.Name)=CONVERT(varbinary(max),dbo.UnitNameKey(i.Name)))
  THROW 52906,N'Retained unit identity/name cannot be silently reused.',1;
 INSERT dbo.UnitIdentities(Id,NamesJson) SELECT i.Id,(SELECT dbo.UnitNameKey(i.Name) AS Name FOR JSON PATH) FROM inserted i;
END;
GO
-- Same allocator behavior for products/customers. Unit IDs include tombstones so
-- a successful historical creation replay can NEVER refer to a new physical unit.
ALTER PROCEDURE dbo.AllocateBaseId @Entity sysname,@Id bigint OUTPUT WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET @Id=NULL;
 IF XACT_STATE()<>1 THROW 51006,N'Committable transaction required.',1;
 IF ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
  THROW 51007,N'Shared allocator write gate required.',1;
 DECLARE @highest bigint,@attempt int=0,@used bit;
 IF @Entity=N'Products' SELECT @highest=MAX(Id) FROM dbo.Products WITH(READCOMMITTEDLOCK);
 ELSE IF @Entity=N'Units' SELECT @highest=MAX(Id) FROM dbo.UnitIdentities WITH(READCOMMITTEDLOCK);
 ELSE IF @Entity=N'Customers' SELECT @highest=MAX(Id) FROM dbo.Customers WITH(READCOMMITTEDLOCK);
 ELSE THROW 51008,N'Unsupported allocation entity.',1;
 IF @highest IS NULL BEGIN SET @Id=1;RETURN;END;
 IF @highest<9223372036854775807 BEGIN SET @Id=@highest+1;RETURN;END;
 WHILE @attempt<100
 BEGIN
  SET @attempt+=1;SET @Id=CONVERT(bigint,CRYPT_GEN_RANDOM(8)) & CONVERT(bigint,9223372036854775807);
  IF @Id=0 CONTINUE;
  IF @Entity=N'Products' SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.Products WITH(READCOMMITTEDLOCK) WHERE Id=@Id) THEN 1 ELSE 0 END;
  ELSE IF @Entity=N'Units' SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.UnitIdentities WITH(READCOMMITTEDLOCK) WHERE Id=@Id) THEN 1 ELSE 0 END;
  ELSE SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.Customers WITH(READCOMMITTEDLOCK) WHERE Id=@Id) THEN 1 ELSE 0 END;
  IF @used=0 RETURN;
 END;
 SET @Id=NULL;THROW 51009,N'No free identity.',1;
END;
GO
CREATE PROCEDURE dbo.ListSandboxManagedUnits WITH EXECUTE AS OWNER AS
BEGIN SET NOCOUNT ON;SELECT Id,Name,IsActive,ManagementRevision FROM dbo.Units ORDER BY Id;END;
GO
CREATE PROCEDURE dbo.ManageSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 51901,N'No ambient transaction.',1;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52921,N'Exact sandbox required.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0
  OR ISNULL(ISJSON(@Payload),0)<>1 OR UNICODE(LEFT(LTRIM(@Payload),1))<>123 THROW 51901,N'Canonical request required.',1;
 BEGIN TRY
  BEGIN TRANSACTION;EXEC dbo.AcquireBaseTextWriteLock;
  DECLARE @oldActor nvarchar(max),@oldPayload nvarchar(max),@response nvarchar(max);
  SELECT @oldActor=Actor,@oldPayload=Payload,@response=Response FROM dbo.SandboxProductRequests WHERE RequestKey=@RequestKey;
  IF @response IS NOT NULL
  BEGIN
   IF DATALENGTH(@Actor)<>DATALENGTH(@oldActor) OR CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@oldActor)
    OR DATALENGTH(@Payload)<>DATALENGTH(@oldPayload) OR CONVERT(varbinary(max),@Payload)<>CONVERT(varbinary(max),@oldPayload)
    THROW 51904,N'Actor/payload conflict.',1;
   COMMIT TRANSACTION;SELECT @response;RETURN;
  END;
  DECLARE @op nvarchar(max),@id bigint,@provided nvarchar(max),@unit nvarchar(max),@newName nvarchar(max),@expectedRevision bigint,@expectedActive bit;
  SELECT @op=Operation,@id=Id,@provided=Unit,@newName=Name,@expectedRevision=UnitRevision,@expectedActive=IsActive
   FROM OPENJSON(@Payload) WITH(Operation nvarchar(max),Id bigint,Unit nvarchar(max),Name nvarchar(max),UnitRevision bigint,IsActive bit);
  SET @unit=dbo.UnitNameKey(@provided);
  IF @op IS NULL OR @op COLLATE Latin1_General_100_BIN2 NOT IN(N'AddUnit',N'RenameUnit',N'DeactivateUnit',N'ReactivateUnit',N'DeleteUnit')
   OR @unit IS NULL OR DATALENGTH(@unit)<>DATALENGTH(@provided) OR CONVERT(varbinary(max),@unit)<>CONVERT(varbinary(max),@provided)
   OR (@op=N'AddUnit' AND @id IS NOT NULL) OR (@op<>N'AddUnit' AND (@id IS NULL OR @id<=0))
   OR (@op IN(N'RenameUnit',N'ReactivateUnit') AND (@expectedRevision IS NULL OR @expectedActive IS NULL))
   THROW 51901,N'Explicit normalized operation required.',1;
  IF @op=N'AddUnit'
  BEGIN
   IF EXISTS(SELECT 1 FROM dbo.Units WHERE DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit) AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit))
    THROW 52901,N'Duplicate normalized name.',1;
   EXEC dbo.AllocateBaseId N'Units',@id OUTPUT;
   IF @id<=0 THROW 51901,N'Historical unit identity range requires review.',1;
   INSERT dbo.Units(Id,Name) VALUES(@id,@unit);
  END
  ELSE
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.Units WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id AND DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit)
    AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit)
    AND (@expectedRevision IS NULL OR ManagementRevision=@expectedRevision) AND (@expectedActive IS NULL OR IsActive=@expectedActive))
    THROW 52904,N'Stale unit name/state/revision.',1;
   IF @op=N'RenameUnit'
   BEGIN
    IF @newName IS NULL OR dbo.UnitNameKey(@newName) IS NULL OR DATALENGTH(@newName)<>DATALENGTH(dbo.UnitNameKey(@newName))
     OR CONVERT(varbinary(max),@newName)<>CONVERT(varbinary(max),dbo.UnitNameKey(@newName)) THROW 51901,N'Normalized new name required.',1;
    IF EXISTS(SELECT 1 FROM dbo.UnitIdentities h CROSS APPLY OPENJSON(h.NamesJson) WITH(Name nvarchar(max)) n
     WHERE h.Id<>@id AND DATALENGTH(n.Name)=DATALENGTH(@newName) AND CONVERT(varbinary(max),n.Name)=CONVERT(varbinary(max),@newName))
     THROW 52906,N'Name belongs to another current/historical identity.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.UnitIdentities h CROSS APPLY OPENJSON(h.NamesJson) WITH(Name nvarchar(max)) n WHERE h.Id=@id
     AND DATALENGTH(n.Name)=DATALENGTH(@newName) AND CONVERT(varbinary(max),n.Name)=CONVERT(varbinary(max),@newName))
     UPDATE dbo.UnitIdentities SET NamesJson=JSON_MODIFY(NamesJson,'append $',JSON_QUERY((SELECT @newName AS Name FOR JSON PATH,WITHOUT_ARRAY_WRAPPER))) WHERE Id=@id;
    UPDATE dbo.Units SET Name=@newName,ManagementRevision=ManagementRevision+1 WHERE Id=@id;
    -- Current master data only: future product selections use the renamed unit.
    -- InvoiceItems, snapshots, requests, archives and historical rows are untouched.
    UPDATE dbo.Products SET Unit=@newName WHERE DATALENGTH(dbo.UnitNameKey(Unit))=DATALENGTH(@unit)
     AND CONVERT(varbinary(max),dbo.UnitNameKey(Unit))=CONVERT(varbinary(max),@unit);
    SET @unit=@newName;
   END
   ELSE IF @op=N'ReactivateUnit'
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.Units WHERE Id=@id AND IsActive=0) THROW 52904,N'Unit already active.',1;
    UPDATE dbo.Units SET IsActive=1,ManagementRevision=ManagementRevision+1 WHERE Id=@id;
   END
   ELSE
   BEGIN
    IF @op=N'DeactivateUnit' AND NOT EXISTS(SELECT 1 FROM dbo.Units WHERE Id=@id AND IsActive=1) THROW 52904,N'Unit already inactive.',1;
    IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>28 THROW 52903,N'Reference schema requires review.',1;
    CREATE TABLE #aliases(Name nvarchar(max) NOT NULL);
    INSERT #aliases SELECT n.Name FROM dbo.UnitIdentities h CROSS APPLY OPENJSON(h.NamesJson) WITH(Name nvarchar(max)) n WHERE h.Id=@id;
    -- Exempt ONLY verified standalone management metadata, never product save/replay.
    CREATE TABLE #technical(RequestKey uniqueidentifier NOT NULL PRIMARY KEY);
    INSERT #technical SELECT q.RequestKey FROM dbo.SandboxProductRequests q
     CROSS APPLY(SELECT CASE WHEN ISJSON(q.Payload)=1 THEN q.Payload ELSE N'{}' END P,CASE WHEN ISJSON(q.Response)=1 THEN q.Response ELSE N'{}' END R) j
     WHERE q.ProductId IS NULL AND q.UnitId=@id AND LEFT(LTRIM(j.P),1)=N'{' AND LEFT(LTRIM(j.R),1)=N'{'
     AND JSON_VALUE(j.P,'$.Operation') COLLATE Latin1_General_100_BIN2 IN(N'AddUnit',N'RenameUnit',N'DeactivateUnit',N'ReactivateUnit')
     AND (SELECT COUNT(*) FROM OPENJSON(j.P)) IN(9,10)
     AND (SELECT COUNT(DISTINCT [key] COLLATE Latin1_General_100_BIN2) FROM OPENJSON(j.P))=(SELECT COUNT(*) FROM OPENJSON(j.P))
     AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.P) WHERE [key] COLLATE Latin1_General_100_BIN2 NOT IN(N'Operation',N'Id',N'Expected',N'Name',N'ProductCode',N'Category',N'Unit',N'PriceRials',N'IsActive',N'UnitRevision'))
     AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.P) WHERE ([key] COLLATE Latin1_General_100_BIN2 IN(N'Expected',N'PriceRials') AND [type]<>0)
      OR ([key] COLLATE Latin1_General_100_BIN2 IN(N'Name',N'ProductCode',N'Category',N'Unit',N'Operation') AND [type]<>1))
     AND DATALENGTH(JSON_VALUE(j.P,'$.ProductCode'))=0 AND DATALENGTH(JSON_VALUE(j.P,'$.Category'))=0
     AND EXISTS(SELECT 1 FROM #aliases a WHERE DATALENGTH(a.Name)=DATALENGTH(JSON_VALUE(j.P,'$.Unit')) AND CONVERT(varbinary(max),a.Name)=CONVERT(varbinary(max),JSON_VALUE(j.P,'$.Unit')))
     AND (JSON_VALUE(j.P,'$.Operation')=N'AddUnit' AND JSON_VALUE(j.P,'$.Id') IS NULL AND DATALENGTH(JSON_VALUE(j.P,'$.Name'))=0
      OR TRY_CONVERT(bigint,JSON_VALUE(j.P,'$.Id'))=@id AND (DATALENGTH(JSON_VALUE(j.P,'$.Name'))=0 OR EXISTS(SELECT 1 FROM #aliases a WHERE DATALENGTH(a.Name)=DATALENGTH(JSON_VALUE(j.P,'$.Name')) AND CONVERT(varbinary(max),a.Name)=CONVERT(varbinary(max),JSON_VALUE(j.P,'$.Name')))))
     AND (SELECT COUNT(*) FROM OPENJSON(j.R))=3 AND (SELECT COUNT(DISTINCT [key] COLLATE Latin1_General_100_BIN2) FROM OPENJSON(j.R))=3
     AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.R) WHERE [key] COLLATE Latin1_General_100_BIN2 NOT IN(N'Product',N'Unit',N'UnitId') OR ([key]=N'Product' AND [type]<>0) OR ([key] IN(N'Unit',N'UnitId') AND [type]<>1))
     AND CONVERT(varbinary(max),JSON_VALUE(j.R,'$.UnitId'))=CONVERT(varbinary(max),CONVERT(nvarchar(30),@id))
     AND EXISTS(SELECT 1 FROM #aliases a WHERE DATALENGTH(a.Name)=DATALENGTH(JSON_VALUE(j.R,'$.Unit')) AND CONVERT(varbinary(max),a.Name)=CONVERT(varbinary(max),JSON_VALUE(j.R,'$.Unit')));
    DECLARE @schema sysname,@table sysname,@column sysname,@predicate nvarchar(max),@sql nvarchar(max),@found bit,@alias nvarchar(max);
    DECLARE refs CURSOR LOCAL FAST_FORWARD FOR
     SELECT SCHEMA_NAME(t.schema_id),t.name,c.name,CASE WHEN c.system_type_id IN(35,99,167,175,231,239)
      THEN N'dbo.UnitTextReferences(CONVERT(nvarchar(max),e.'+QUOTENAME(c.name)+N'),@name,@id)=1' ELSE N'e.'+QUOTENAME(c.name)+N'=@id' END
     FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id WHERE t.is_ms_shipped=0 AND t.object_id NOT IN(OBJECT_ID(N'dbo.Units'),OBJECT_ID(N'dbo.UnitIdentities'))
      AND (c.system_type_id IN(35,99,167,175,231,239) OR c.system_type_id IN(48,52,56,127) AND c.name COLLATE Latin1_General_100_CI_AS IN(N'UnitId',N'unit_id')
       OR EXISTS(SELECT 1 FROM sys.foreign_key_columns f WHERE f.parent_object_id=c.object_id AND f.parent_column_id=c.column_id AND f.referenced_object_id IN(OBJECT_ID(N'dbo.Units'),OBJECT_ID(N'dbo.UnitIdentities')))) ORDER BY t.object_id,c.column_id;
    OPEN refs;FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
    WHILE @@FETCH_STATUS=0
    BEGIN
     DECLARE names CURSOR LOCAL FAST_FORWARD FOR SELECT Name FROM #aliases;
     OPEN names;FETCH NEXT FROM names INTO @alias;
     WHILE @@FETCH_STATUS=0
     BEGIN
      SET @found=0;
      SET @sql=N'SELECT @hit=CASE WHEN EXISTS(SELECT 1 FROM '+QUOTENAME(@schema)+N'.'+QUOTENAME(@table)+N' e WITH(UPDLOCK,HOLDLOCK) WHERE '+@predicate
       +CASE WHEN @schema=N'dbo' AND @table=N'SandboxProductRequests' THEN N' AND NOT EXISTS(SELECT 1 FROM #technical x WHERE x.RequestKey=e.RequestKey)'
        WHEN @schema=N'dbo' AND @table=N'AuditLogs' THEN N' AND NOT(e.EntityType=N''Unit'' AND e.Action IN(N''UnitDeactivated'',N''UnitRenamed'',N''UnitReactivated'',N''UnitDeleted'',N''UnitCreated'') AND EXISTS(SELECT 1 FROM #technical x JOIN dbo.SandboxProductRequests q ON q.RequestKey=x.RequestKey WHERE CONVERT(nvarchar(36),x.RequestKey)=e.EntityId AND CONVERT(varbinary(max),q.Actor)=CONVERT(varbinary(max),e.Actor) AND DATALENGTH(q.Payload)=DATALENGTH(e.DetailsJson) AND CONVERT(varbinary(max),q.Payload)=CONVERT(varbinary(max),e.DetailsJson)))' ELSE N'' END
       +N') THEN 1 ELSE 0 END;';
      EXEC sys.sp_executesql @sql,N'@name nvarchar(max),@id bigint,@hit bit OUTPUT',@name=@alias,@id=@id,@hit=@found OUTPUT;
      IF @found=1 THROW 52902,N'Business/historical reference or ambiguous evidence.',1;
      FETCH NEXT FROM names INTO @alias;
     END;
     CLOSE names;DEALLOCATE names;
     FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
    END;
    CLOSE refs;DEALLOCATE refs;
    IF @op=N'DeleteUnit'
    BEGIN
     DELETE FROM dbo.Units WHERE Id=@id;
     IF @@ROWCOUNT<>1 THROW 52904,N'Unit disappeared.',1;
     UPDATE dbo.UnitIdentities SET IsDeleted=1 WHERE Id=@id;
    END
    ELSE UPDATE dbo.Units SET IsActive=0,ManagementRevision=ManagementRevision+1 WHERE Id=@id;
   END;
  END;
  SET @response=(SELECT NULL Product,@unit Unit,CONVERT(nvarchar(30),@id) UnitId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxProductRequests(RequestKey,Actor,Payload,Response,ProductId,UnitId) VALUES(@RequestKey,@Actor,@Payload,@response,NULL,@id);
  DECLARE @audit bigint;EXEC dbo.AllocateSandboxPersistenceId N'AuditLogs',@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N'Unit',CONVERT(nvarchar(36),@RequestKey),CASE @op WHEN N'AddUnit' THEN N'UnitCreated' WHEN N'RenameUnit' THEN N'UnitRenamed' WHEN N'ReactivateUnit' THEN N'UnitReactivated' WHEN N'DeactivateUnit' THEN N'UnitDeactivated' ELSE N'UnitDeleted' END,@Actor,@Payload,dbo.BaseUtcText());
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF CURSOR_STATUS('local','names')>=0 CLOSE names;
  IF CURSOR_STATUS('local','names')>=-1 DEALLOCATE names;
  IF CURSOR_STATUS('local','refs')>=0 CLOSE refs;
  IF CURSOR_STATUS('local','refs')>=-1 DEALLOCATE refs;
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;
 END CATCH;
END;
GO
-- Existing public procedure entry points keep payload/replay compatibility and
-- route to the same guards; old 27-table scans must not remain an alternate path.
ALTER PROCEDURE dbo.SaveSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN SET NOCOUNT ON;EXEC dbo.ManageSandboxUnit @RequestKey,@Actor,@Payload;END;
GO
ALTER PROCEDURE dbo.DeactivateSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN SET NOCOUNT ON;EXEC dbo.ManageSandboxUnit @RequestKey,@Actor,@Payload;END;
GO
ALTER PROCEDURE dbo.ReadSandboxExcelContext @Digest bit=0 WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 DECLARE @stateHash varchar(64)=NULL,@hashes nvarchar(max)=N'';
 IF @Digest=1
 BEGIN
  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>CASE WHEN OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 27 ELSE 28 END THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;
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
  JSON_QUERY((SELECT Number FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NULL ORDER BY Number FOR JSON PATH)) Reserved,
  JSON_QUERY((SELECT * FROM dbo.InvoiceReportingStates ORDER BY Kind,RecordId FOR JSON PATH,INCLUDE_NULL_VALUES)) Reporting,
  JSON_QUERY(COALESCE((SELECT N'['+STRING_AGG(CONVERT(nvarchar(max),N'"'+SourceHash+N'"'),N',')+N']' FROM(SELECT DISTINCT JSON_VALUE(Payload,'$.Data.Sha256') SourceHash FROM dbo.SandboxExcelRequests WHERE Kind='Connect') sources),N'[]')) VerifiedConnectionSources,@stateHash StateHash
  FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
END;
GO
GRANT EXECUTE ON OBJECT::dbo.ListSandboxManagedUnits TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ManageSandboxUnit TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
