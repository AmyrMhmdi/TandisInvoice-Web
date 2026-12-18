-- Pending 023: deactivation controls future availability; deletion alone scans dependencies.
-- Source only. Separately approved installation and baseline reconciliation required.
:ON ERROR EXIT
SET NOCOUNT ON;SET XACT_ABORT ON;SET ANSI_NULLS ON;SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST' OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52923,N'Exact local sandbox required.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.ManageSandboxUnit')),N''),NCHAR(13),N''))),2)<>'F1666586DC869CEA92741380A372CEE0EDADB6520415AB5CA6519F1496BCC6AF' THROW 52923,N'Unit management definition differs; stop without replacement.',1;
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(N' '+NCHAR(9)+NCHAR(10) FROM REPLACE(ISNULL(OBJECT_DEFINITION(OBJECT_ID(N'dbo.UnitTextReferences')),N''),NCHAR(13),N''))),2)<>'1C72EEF039D656B23372BC7A7C9BA883ACFA3FCB6AE1375AF02B8DD4FFA92CF2' THROW 52923,N'Installed 022 reference helper required; do not replace it.',1;
GO
ALTER PROCEDURE dbo.ManageSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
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
   ELSE IF @op=N'DeactivateUnit'
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.Units WHERE Id=@id AND IsActive=1) THROW 52904,N'Unit already inactive.',1;
    UPDATE dbo.Units SET IsActive=0,ManagementRevision=ManagementRevision+1 WHERE Id=@id;
   END
   ELSE
   BEGIN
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
COMMIT TRANSACTION;
