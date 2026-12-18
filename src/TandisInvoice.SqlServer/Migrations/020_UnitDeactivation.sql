-- UNEXECUTED. Keep outside active migrations until separately installed/reconciled.
-- 018/019 source and procedures remain unchanged. No historical row/request deletion.
:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 THROW 52920,N'Exact local sandbox required.',1;
IF COL_LENGTH(N'dbo.Units',N'IsActive') IS NOT NULL
 OR OBJECT_ID(N'dbo.DF_Units_IsActive') IS NOT NULL
 OR OBJECT_ID(N'dbo.DeactivateSandboxUnit') IS NOT NULL
 OR OBJECT_ID(N'dbo.Products_InactiveUnitGuard') IS NOT NULL
 OR OBJECT_ID(N'dbo.InvoiceItems_InactiveUnitGuard') IS NOT NULL
 THROW 52920,N'020 already installed or conflicting schema; never rerun.',1;
IF OBJECT_ID(N'dbo.SaveSandboxUnit',N'P') IS NULL OR OBJECT_ID(N'dbo.UnitNameKey',N'FN') IS NULL
 OR OBJECT_ID(N'dbo.UnitTextReferences',N'FN') IS NULL OR OBJECT_ID(N'dbo.ListBaseUnits',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 OR (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27
 THROW 52920,N'Installed 018 and reviewed 27-table contract required.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
ALTER TABLE dbo.Units ADD IsActive bit NOT NULL CONSTRAINT DF_Units_IsActive DEFAULT(1) WITH VALUES;
GO
ALTER PROCEDURE dbo.ListBaseUnits WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SELECT Id,Name FROM dbo.Units WHERE IsActive=1 ORDER BY Id;
END;
GO
CREATE PROCEDURE dbo.DeactivateSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 51901,N'No ambient transaction allowed.',1;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
  THROW 52920,N'Exact local sandbox required.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000'
  OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR ISNULL(ISJSON(@Payload),0)<>1
  OR UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@Payload,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))<>123
  THROW 51901,N'Canonical server request required.',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  EXEC dbo.AcquireBaseTextWriteLock;
  DECLARE @oldActor nvarchar(max),@oldPayload nvarchar(max),@response nvarchar(max);
  SELECT @oldActor=Actor,@oldPayload=Payload,@response=Response FROM dbo.SandboxProductRequests WHERE RequestKey=@RequestKey;
  IF @response IS NOT NULL
  BEGIN
   IF DATALENGTH(@Actor)<>DATALENGTH(@oldActor) OR CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@oldActor)
    OR DATALENGTH(@Payload)<>DATALENGTH(@oldPayload) OR CONVERT(varbinary(max),@Payload)<>CONVERT(varbinary(max),@oldPayload)
    THROW 51904,N'Actor/payload request conflict.',1;
   COMMIT TRANSACTION;SELECT @response;RETURN;
  END;
  DECLARE @op nvarchar(max),@id bigint,@provided nvarchar(max),@unit nvarchar(max);
  SELECT @op=Operation,@id=Id,@provided=Unit FROM OPENJSON(@Payload) WITH(Operation nvarchar(max),Id bigint,Unit nvarchar(max));
  SET @unit=dbo.UnitNameKey(@provided);
  IF @op IS NULL OR DATALENGTH(@op)<>28 OR CONVERT(varbinary(max),@op)<>CONVERT(varbinary(max),N'DeactivateUnit')
   OR @id IS NULL OR @id<=0 OR @unit IS NULL
   OR DATALENGTH(@provided)<>DATALENGTH(@unit) OR CONVERT(varbinary(max),@provided)<>CONVERT(varbinary(max),@unit)
   THROW 51901,N'Explicit normalized unit deactivation required.',1;
  IF NOT EXISTS(SELECT 1 FROM dbo.Units WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id AND IsActive=1
   AND DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit) AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit))
   THROW 52904,N'Unit changed, inactive or missing.',1;
  IF EXISTS(SELECT 1 FROM dbo.Units WHERE Id<>@id AND DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit)
   AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit))
   THROW 52902,N'Ambiguous normalized unit identity.',1;
  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27 THROW 52903,N'Unit reference schema requires review.',1;

  -- The ONLY exception: exact canonical standalone AddUnit request/response for
  -- this ID, with no product/snapshot/extra fields. Rows and their FK stay intact.
  CREATE TABLE #technicalUnitRequests(RequestKey uniqueidentifier NOT NULL PRIMARY KEY);
  INSERT #technicalUnitRequests(RequestKey)
  SELECT q.RequestKey FROM dbo.SandboxProductRequests q
  CROSS APPLY(SELECT CASE WHEN ISJSON(q.Payload)=1 THEN q.Payload ELSE N'{}' END AS P,
                     CASE WHEN ISJSON(q.Response)=1 THEN q.Response ELSE N'{}' END AS R) j
  WHERE q.UnitId=@id AND q.ProductId IS NULL
   AND UNICODE(LEFT(LTRIM(j.P),1))=123 AND UNICODE(LEFT(LTRIM(j.R),1))=123
   AND (SELECT COUNT(*) FROM OPENJSON(j.P))=9
   AND (SELECT COUNT(DISTINCT [key] COLLATE Latin1_General_100_BIN2) FROM OPENJSON(j.P))=9
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.P) WHERE [key] COLLATE Latin1_General_100_BIN2 NOT IN(N'Operation',N'Id',N'Expected',N'Name',N'ProductCode',N'Category',N'Unit',N'PriceRials',N'IsActive'))
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.P) WHERE [key] COLLATE Latin1_General_100_BIN2 IN(N'Id',N'Expected',N'PriceRials',N'IsActive') AND [type]<>0)
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.P) WHERE [key] COLLATE Latin1_General_100_BIN2 IN(N'Operation',N'Name',N'ProductCode',N'Category',N'Unit') AND [type]<>1)
   AND CONVERT(varbinary(max),JSON_VALUE(j.P,'$.Operation'))=CONVERT(varbinary(max),N'AddUnit')
   AND DATALENGTH(JSON_VALUE(j.P,'$.Name'))=0 AND DATALENGTH(JSON_VALUE(j.P,'$.ProductCode'))=0 AND DATALENGTH(JSON_VALUE(j.P,'$.Category'))=0
   AND DATALENGTH(JSON_VALUE(j.P,'$.Unit'))=DATALENGTH(@unit) AND CONVERT(varbinary(max),JSON_VALUE(j.P,'$.Unit'))=CONVERT(varbinary(max),@unit)
   AND (SELECT COUNT(*) FROM OPENJSON(j.R))=3
   AND (SELECT COUNT(DISTINCT [key] COLLATE Latin1_General_100_BIN2) FROM OPENJSON(j.R))=3
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.R) WHERE [key] COLLATE Latin1_General_100_BIN2 NOT IN(N'Product',N'Unit',N'UnitId'))
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(j.R) WHERE ([key] COLLATE Latin1_General_100_BIN2=N'Product' AND [type]<>0)
    OR ([key] COLLATE Latin1_General_100_BIN2 IN(N'Unit',N'UnitId') AND [type]<>1))
   AND DATALENGTH(JSON_VALUE(j.R,'$.Unit'))=DATALENGTH(@unit) AND CONVERT(varbinary(max),JSON_VALUE(j.R,'$.Unit'))=CONVERT(varbinary(max),@unit)
   AND CONVERT(varbinary(max),JSON_VALUE(j.R,'$.UnitId'))=CONVERT(varbinary(max),CONVERT(nvarchar(30),@id));

  -- Reuse 018's fail-closed all-table evidence scan, including inactive products,
  -- every invoice status, archives, requests, replay, audit and declared FKs.
  DECLARE @schema sysname,@table sysname,@column sysname,@predicate nvarchar(max),@sql nvarchar(max),@found bit;
  DECLARE refs CURSOR LOCAL FAST_FORWARD FOR
   SELECT SCHEMA_NAME(t.schema_id),t.name,c.name,
    CASE WHEN c.system_type_id IN(35,99,167,175,231,239)
     THEN N'dbo.UnitTextReferences(CONVERT(nvarchar(max),e.'+QUOTENAME(c.name)+N'),@name,@id)=1'
     ELSE N'e.'+QUOTENAME(c.name)+N'=@id' END
   FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
   WHERE t.is_ms_shipped=0 AND t.object_id<>OBJECT_ID(N'dbo.Units')
    AND (c.system_type_id IN(35,99,167,175,231,239)
     OR (c.system_type_id IN(48,52,56,127) AND c.name COLLATE Latin1_General_100_CI_AS IN(N'UnitId',N'unit_id'))
     OR EXISTS(SELECT 1 FROM sys.foreign_key_columns f WHERE f.parent_object_id=c.object_id AND f.parent_column_id=c.column_id AND f.referenced_object_id=OBJECT_ID(N'dbo.Units')))
   ORDER BY t.object_id,c.column_id;
  OPEN refs;FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
  WHILE @@FETCH_STATUS=0
  BEGIN
   SET @found=0;
   SET @sql=N'SELECT @hit=CASE WHEN EXISTS(SELECT 1 FROM '+QUOTENAME(@schema)+N'.'+QUOTENAME(@table)
    +N' AS e WITH(UPDLOCK,HOLDLOCK) WHERE '+@predicate
    +CASE WHEN @schema=N'dbo' AND @table=N'SandboxProductRequests'
     THEN N' AND NOT EXISTS(SELECT 1 FROM #technicalUnitRequests x WHERE x.RequestKey=e.RequestKey)' ELSE N'' END
    +N') THEN 1 ELSE 0 END;';
   EXEC sys.sp_executesql @sql,N'@name nvarchar(max),@id bigint,@hit bit OUTPUT',@name=@unit,@id=@id,@hit=@found OUTPUT;
   IF @found=1 THROW 52902,N'Unit has business/history references or ambiguous evidence.',1;
   FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
  END;
  CLOSE refs;DEALLOCATE refs;
  UPDATE dbo.Units SET IsActive=0 WHERE Id=@id AND IsActive=1;
  IF @@ROWCOUNT<>1 THROW 52904,N'Unit changed.',1;
  SET @response=(SELECT NULL Product,@unit Unit,CONVERT(nvarchar(30),@id) UnitId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxProductRequests(RequestKey,Actor,Payload,Response,ProductId,UnitId) VALUES(@RequestKey,@Actor,@Payload,@response,NULL,@id);
  DECLARE @audit bigint;EXEC dbo.AllocateSandboxPersistenceId N'AuditLogs',@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N'Unit',CONVERT(nvarchar(36),@RequestKey),N'UnitDeactivated',@Actor,@Payload,dbo.BaseUtcText());
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
CREATE TRIGGER dbo.Products_InactiveUnitGuard ON dbo.Products AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.Units u ON u.IsActive=0
  AND DATALENGTH(dbo.UnitNameKey(i.Unit))=DATALENGTH(dbo.UnitNameKey(u.Name))
  AND CONVERT(varbinary(max),dbo.UnitNameKey(i.Unit))=CONVERT(varbinary(max),dbo.UnitNameKey(u.Name))
  WHERE NOT EXISTS(SELECT 1 FROM deleted d WHERE d.Id=i.Id AND DATALENGTH(d.Unit)=DATALENGTH(i.Unit) AND CONVERT(varbinary(max),d.Unit)=CONVERT(varbinary(max),i.Unit)))
  THROW 52905,N'Inactive unit cannot be newly assigned to a product.',1;
END;
GO
CREATE TRIGGER dbo.InvoiceItems_InactiveUnitGuard ON dbo.InvoiceItems AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.Units u ON u.IsActive=0
  AND DATALENGTH(dbo.UnitNameKey(i.Unit))=DATALENGTH(dbo.UnitNameKey(u.Name))
  AND CONVERT(varbinary(max),dbo.UnitNameKey(i.Unit))=CONVERT(varbinary(max),dbo.UnitNameKey(u.Name))
  WHERE NOT EXISTS(SELECT 1 FROM deleted d WHERE d.InvoiceId=i.InvoiceId AND d.LineNumber=i.LineNumber AND DATALENGTH(d.Unit)=DATALENGTH(i.Unit) AND CONVERT(varbinary(max),d.Unit)=CONVERT(varbinary(max),i.Unit)))
  THROW 52905,N'Inactive unit cannot be newly assigned to an invoice item.',1;
END;
GO
GRANT EXECUTE ON OBJECT::dbo.DeactivateSandboxUnit TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
