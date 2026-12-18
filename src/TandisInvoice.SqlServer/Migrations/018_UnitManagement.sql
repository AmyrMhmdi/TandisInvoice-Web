-- UNEXECUTED. Adds two private helpers and one EXECUTE-only unit procedure.
-- 009/product Save/SetActive and installed baselines are NEVER changed.
-- SQL 2019+ syntax; existing dependencies have their own version requirements.
:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<15
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<130
 THROW 52900,N'Exact local sandbox and SQL Server 2019+ required.',1;
IF OBJECT_ID(N'dbo.UnitNameKey') IS NOT NULL OR OBJECT_ID(N'dbo.UnitTextReferences') IS NOT NULL
 OR OBJECT_ID(N'dbo.SaveSandboxUnit') IS NOT NULL
 THROW 52900,N'Unit management already exists; never rerun.',1;
IF OBJECT_ID(N'dbo.Units',N'U') IS NULL OR OBJECT_ID(N'dbo.SandboxProductRequests',N'U') IS NULL
 OR OBJECT_ID(N'dbo.SaveSandboxProduct',N'P') IS NULL OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AllocateBaseId',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 52900,N'Installed base/product dependencies required.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
GO
CREATE FUNCTION dbo.UnitNameKey(@value nvarchar(max)) RETURNS nvarchar(max) AS
BEGIN
 -- Exact UnitNames.Normalize/SearchKey: digits, Arabic yeh/kaf, .NET \s+ and trim.
 -- No collation-based case/accent folding or global changes to stored names.
 IF @value IS NULL RETURN NULL;
 SET @value=TRANSLATE(@value,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩يك',N'01234567890123456789یک');
 DECLARE @result nvarchar(max)=N'',@i bigint=1,@code int,@gap bit=0,@c nchar(1);
 WHILE @i<=DATALENGTH(@value)/2
 BEGIN
  SET @c=SUBSTRING(@value COLLATE Latin1_General_100_BIN2,@i,1);
  SET @code=UNICODE(@c);
  IF @code IN(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288)
  BEGIN IF DATALENGTH(@result)>0 SET @gap=1; END
  ELSE
  BEGIN
   IF @gap=1 SET @result+=N' ';
   SET @result+=@c; SET @gap=0;
  END;
  SET @i+=1;
 END;
 IF DATALENGTH(@result)=0 RETURN NULL;
 RETURN @result;
END;
GO
CREATE FUNCTION dbo.UnitTextReferences(@text nvarchar(max),@unit nvarchar(max),@id bigint) RETURNS bit AS
BEGIN
 -- Conservative: any matching scalar is evidence. Nested JSON stored AS TEXT
 -- (requests/replays/full before-after archives/raw historical cells) is decoded.
 -- Invalid/oversized/deep evidence fails closed; never substring-strip evidence.
 DECLARE @queue TABLE(Id int IDENTITY(1,1),Value nvarchar(max),Depth int);
 INSERT @queue(Value,Depth) VALUES(@text,0);
 DECLARE @i int=1,@v nvarchar(max),@key nvarchar(max),@depth int,@json nvarchar(max);
 WHILE @i<=(SELECT COUNT(*) FROM @queue)
 BEGIN
  IF @i>50000 RETURN 1;
  SELECT @v=Value,@depth=Depth FROM @queue WHERE Id=@i;
  SET @i+=1;
  IF @v IS NULL CONTINUE;
  SET @key=dbo.UnitNameKey(@v);
  IF DATALENGTH(@key)=DATALENGTH(@unit) AND CONVERT(varbinary(max),@key)=CONVERT(varbinary(max),@unit) RETURN 1;
  SET @json=NULL;
  IF ISJSON(@v)=1 SET @json=@v;
  ELSE IF UNICODE(LEFT(@key,1))=34
  BEGIN
   IF DATALENGTH(@v)>2147483642 RETURN 1;
   IF ISJSON(N'['+@v+N']')<>1 RETURN 1;
   IF (SELECT COUNT(*) FROM OPENJSON(N'['+@v+N']'))<>1 RETURN 1;
   SET @json=N'['+@v+N']';
  END
  ELSE IF UNICODE(LEFT(@key,1)) IN(91,123) RETURN 1;
  IF @json IS NOT NULL
  BEGIN
   IF @depth>=64 RETURN 1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@json) WHERE [key] COLLATE Latin1_General_100_CI_AS IN(N'UnitId',N'unit_id')
    AND [type]<>0 AND (TRY_CONVERT(bigint,dbo.UnitNameKey([value]))=@id
     OR TRY_CONVERT(bigint,dbo.UnitNameKey([value])) IS NULL)) RETURN 1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@json) WHERE [type] IN(2,3)
    AND DATALENGTH(dbo.UnitNameKey([value]))=DATALENGTH(@unit)
    AND CONVERT(varbinary(max),dbo.UnitNameKey([value]))=CONVERT(varbinary(max),@unit)) RETURN 1;
   INSERT @queue(Value,Depth) SELECT [value],@depth+1 FROM OPENJSON(@json) WHERE [type] IN(1,4,5);
  END;
 END;
 RETURN 0;
END;
GO
CREATE PROCEDURE dbo.SaveSandboxUnit @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 51901,N'No ambient transaction allowed.',1;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
  OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
  THROW 52900,N'Exact local sandbox required.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000'
  OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR @Payload IS NULL OR ISJSON(@Payload)<>1
  OR UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE(@Payload,NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))<>123
  THROW 51901,N'Invalid request.',1;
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
  IF @op IS NULL OR NOT((DATALENGTH(@op)=14 AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),N'AddUnit'))
   OR(DATALENGTH(@op)=20 AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),N'DeleteUnit'))) OR @unit IS NULL
   OR (@op=N'AddUnit' AND @id IS NOT NULL) OR (@op=N'DeleteUnit' AND (@id IS NULL OR @id<=0))
   OR DATALENGTH(@provided)<>DATALENGTH(@unit) OR CONVERT(varbinary(max),@provided)<>CONVERT(varbinary(max),@unit)
   THROW 51901,N'Explicit Core-normalized unit operation required.',1;
  IF @op=N'AddUnit'
  BEGIN
   IF EXISTS(SELECT 1 FROM dbo.Units WITH(UPDLOCK,HOLDLOCK) WHERE DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit)
    AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit))
    THROW 52901,N'Duplicate normalized unit.',1;
   EXEC dbo.AllocateBaseId @Entity=N'Units',@Id=@id OUTPUT;
   IF @id<=0 THROW 51901,N'Historical unit ID range needs review.',1;
   INSERT dbo.Units(Id,Name) VALUES(@id,@unit);
  END
  ELSE
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.Units WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id
    AND DATALENGTH(dbo.UnitNameKey(Name))=DATALENGTH(@unit)
    AND CONVERT(varbinary(max),dbo.UnitNameKey(Name))=CONVERT(varbinary(max),@unit))
    THROW 52904,N'Unit changed or missing.',1;
   -- Fixed reviewed schema; unknown future schemas require a reviewed extension.
   IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27
    THROW 52903,N'Unit reference schema requires review.',1;
   DECLARE @schema sysname,@table sysname,@column sysname,@predicate nvarchar(max),@sql nvarchar(max),@found bit;
   -- All text/JSON columns cover active/inactive products, every invoice status,
   -- immutable archives, historical details, requests, replay and audit evidence.
   -- Declared FKs and conventional numeric UnitId columns are also checked.
   DECLARE refs CURSOR LOCAL FAST_FORWARD FOR
    SELECT SCHEMA_NAME(t.schema_id),t.name,c.name,
     CASE WHEN c.system_type_id IN(35,99,167,175,231,239)
      THEN N'dbo.UnitTextReferences(CONVERT(nvarchar(max),'+QUOTENAME(c.name)+N'),@name,@id)=1'
      ELSE QUOTENAME(c.name)+N'=@id' END
    FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
    WHERE t.is_ms_shipped=0 AND t.object_id<>OBJECT_ID(N'dbo.Units')
     AND (c.system_type_id IN(35,99,167,175,231,239)
      OR (c.system_type_id IN(48,52,56,127) AND c.name COLLATE Latin1_General_100_CI_AS IN(N'UnitId',N'unit_id'))
      OR EXISTS(SELECT 1 FROM sys.foreign_key_columns f WHERE f.parent_object_id=c.object_id AND f.parent_column_id=c.column_id AND f.referenced_object_id=OBJECT_ID(N'dbo.Units')))
    ORDER BY t.object_id,c.column_id;
   OPEN refs;
   FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
   WHILE @@FETCH_STATUS=0
   BEGIN
    SET @found=0;
    SET @sql=N'SELECT @hit=CASE WHEN EXISTS(SELECT 1 FROM '+QUOTENAME(@schema)+N'.'+QUOTENAME(@table)
     +N' WITH(UPDLOCK,HOLDLOCK) WHERE '+@predicate+N') THEN 1 ELSE 0 END;';
    EXEC sys.sp_executesql @sql,N'@name nvarchar(max),@id bigint,@hit bit OUTPUT',@name=@unit,@id=@id,@hit=@found OUTPUT;
    IF @found=1 THROW 52902,N'Unit is referenced or evidence is ambiguous.',1;
    FETCH NEXT FROM refs INTO @schema,@table,@column,@predicate;
   END;
   CLOSE refs;DEALLOCATE refs;
   DELETE FROM dbo.Units WHERE Id=@id;
   IF @@ROWCOUNT<>1 THROW 52904,N'Unit changed or missing.',1;
  END;
  SET @response=(SELECT NULL Product,@unit Unit,CONVERT(nvarchar(30),@id) UnitId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  -- Deletion records retain the removed ID/name in immutable request content,
  -- without creating a dangling FK. Existing FK/request references always block.
  INSERT dbo.SandboxProductRequests(RequestKey,Actor,Payload,Response,ProductId,UnitId)
   VALUES(@RequestKey,@Actor,@Payload,@response,NULL,CASE WHEN @op=N'AddUnit' THEN @id ELSE NULL END);
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxUnit TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
