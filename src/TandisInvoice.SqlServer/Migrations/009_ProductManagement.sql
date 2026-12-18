-- UNEXECUTED. Sandbox product Save/SetActive/AddUnit; no product/unit deletion, no 004 dependency.
-- Core owns normalization. Do not approximate UnitNames normalization in SQL.
-- Full UTF-16 + byte-length comparisons; optional code NULLs remain unlimited/nonunique.
-- Before installation retain per-object metadata: new FKs can touch Products/Units.modify_date.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 51900,N'Only local SQL Server 2022 sandbox is supported.',1;
IF OBJECT_ID(N'dbo.Products',N'U') IS NULL OR OBJECT_ID(N'dbo.Units',N'U') IS NULL
 OR OBJECT_ID(N'dbo.ListBaseUnits',N'P') IS NULL OR OBJECT_ID(N'dbo.ListSandboxIssueCatalog',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL OR OBJECT_ID(N'dbo.AllocateBaseId',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 51900,N'Installed base/catalogue schema and sandbox role required.',1;
IF OBJECT_ID(N'dbo.SandboxProductRequests') IS NOT NULL OR OBJECT_ID(N'dbo.SaveSandboxProduct') IS NOT NULL
 OR OBJECT_ID(N'dbo.PK_SandboxProductRequests') IS NOT NULL OR OBJECT_ID(N'dbo.FK_SandboxProductRequests_Product') IS NOT NULL
 OR OBJECT_ID(N'dbo.FK_SandboxProductRequests_Unit') IS NOT NULL
 THROW 51900,N'009 already present; never rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxProductRequests (
 RequestKey uniqueidentifier NOT NULL CONSTRAINT PK_SandboxProductRequests PRIMARY KEY,
 Actor nvarchar(max) NOT NULL,Payload nvarchar(max) NOT NULL,Response nvarchar(max) NOT NULL,
 ProductId bigint NULL CONSTRAINT FK_SandboxProductRequests_Product REFERENCES dbo.Products(Id) ON DELETE NO ACTION,
 UnitId bigint NULL CONSTRAINT FK_SandboxProductRequests_Unit REFERENCES dbo.Units(Id) ON DELETE NO ACTION
);
GO
CREATE PROCEDURE dbo.SaveSandboxProduct @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 51901,N'No ambient transaction allowed.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL
  OR DATALENGTH(@Actor)=0 OR @Payload IS NULL OR ISJSON(@Payload)<>1 THROW 51901,N'Invalid request.',1;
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
  DECLARE @op nvarchar(max)=JSON_VALUE(@Payload,'$.Operation'),@id bigint=TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Id')),
   @expected nvarchar(max)=JSON_QUERY(@Payload,'$.Expected'),@unitId bigint=NULL;
  IF NOT((DATALENGTH(@op)=8 AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),N'Save'))
   OR(DATALENGTH(@op)=18 AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),N'SetActive'))
   OR(DATALENGTH(@op)=14 AND CONVERT(varbinary(max),@op)=CONVERT(varbinary(max),N'AddUnit'))) OR @op IS NULL
   THROW 51901,N'Invalid operation.',1;
  IF (JSON_VALUE(@Payload,'$.Id') IS NOT NULL AND (@id IS NULL OR @id<=0))
   OR (@id IS NULL AND @expected IS NOT NULL) OR (@id IS NOT NULL AND @expected IS NULL)
   OR (@op=N'SetActive' AND @id IS NULL) OR (@op=N'AddUnit' AND @id IS NOT NULL)
   THROW 51901,N'Invalid product identity.',1;
  IF @id IS NOT NULL
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.Products p WHERE p.Id=@id
    AND TRY_CONVERT(bigint,JSON_VALUE(@expected,'$.Id'))=p.Id
    AND TRY_CONVERT(bigint,JSON_VALUE(@expected,'$.DefaultUnitPriceMinor'))=p.DefaultUnitPriceMinor
    AND CASE JSON_VALUE(@expected,'$.IsActive') WHEN 'true' THEN 1 WHEN 'false' THEN 0 END=p.IsActive
    AND NOT EXISTS(SELECT 1 FROM OPENJSON(@expected) WITH(Name nvarchar(max),ProductCode nvarchar(max),Category nvarchar(max),Unit nvarchar(max),Sstid nvarchar(max)) e
     CROSS APPLY(VALUES(p.Name,e.Name),(p.ProductCode,e.ProductCode),(p.Category,e.Category),(p.Unit,e.Unit),(p.Sstid,e.Sstid)) v(actual,original)
     WHERE v.original IS NULL OR DATALENGTH(COALESCE(v.actual,N''))<>DATALENGTH(v.original)
      OR CONVERT(varbinary(max),COALESCE(v.actual,N''))<>CONVERT(varbinary(max),v.original)))
    THROW 51903,N'Product missing/changed; reopen.',1;
  END;
  DECLARE @name nvarchar(max),@code nvarchar(max),@unit nvarchar(max),@category nvarchar(max),@price bigint,
   @active bigint=CASE JSON_VALUE(@Payload,'$.IsActive') WHEN 'true' THEN 1 WHEN 'false' THEN 0 END;
  SELECT @name=Name,@code=ProductCode,@unit=Unit,@category=Category,@price=PriceRials FROM OPENJSON(@Payload)
   WITH(Name nvarchar(max),ProductCode nvarchar(max),Unit nvarchar(max),Category nvarchar(max),PriceRials bigint);
  IF @op IN(N'Save',N'AddUnit')
  BEGIN
   SELECT @unitId=Id FROM dbo.Units WHERE DATALENGTH(Name)=DATALENGTH(@unit) AND CONVERT(varbinary(max),Name)=CONVERT(varbinary(max),@unit);
   IF @unitId IS NULL
   BEGIN
    EXEC dbo.AllocateBaseId @Entity=N'Units',@Id=@unitId OUTPUT;
    IF @unitId<=0 THROW 51901,N'Historical unit ID range needs review.',1;
    INSERT dbo.Units(Id,Name) VALUES(@unitId,@unit);
   END;
  END;
  IF @op=N'Save'
  BEGIN
   IF DATALENGTH(@code)=0 SET @code=NULL;
   IF @code IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.Products WHERE (@id IS NULL OR Id<>@id) AND ProductCode IS NOT NULL
    AND DATALENGTH(ProductCode)=DATALENGTH(@code) AND CONVERT(varbinary(max),ProductCode)=CONVERT(varbinary(max),@code))
    THROW 51905,N'Duplicate product code.',1;
   IF @id IS NULL
   BEGIN
    EXEC dbo.AllocateBaseId @Entity=N'Products',@Id=@id OUTPUT;
    IF @id<=0 THROW 51901,N'Historical product ID range needs review.',1;
    INSERT dbo.Products(Id,Name,ProductCode,Category,Unit,DefaultUnitPriceMinor,IsActive,Sstid)
     VALUES(@id,@name,@code,@category,@unit,@price,@active,N'');
   END
   ELSE
   BEGIN
    UPDATE dbo.Products SET Name=@name,ProductCode=@code,Category=@category,Unit=@unit,DefaultUnitPriceMinor=@price,IsActive=@active WHERE Id=@id;
    IF @@ROWCOUNT<>1 THROW 51903,N'Product missing.',1;
   END;
  END;
  IF @op=N'SetActive'
  BEGIN
   IF @active IS NULL THROW 51901,N'Invalid activity value.',1;
   UPDATE dbo.Products SET IsActive=@active WHERE Id=@id;
   IF @@ROWCOUNT<>1 THROW 51903,N'Product missing.',1;
  END;
  SET @response=(SELECT JSON_QUERY((SELECT CONVERT(nvarchar(30),Id) Id,Name,COALESCE(ProductCode,N'') ProductCode,Category,Unit,
    CONVERT(nvarchar(30),DefaultUnitPriceMinor) DefaultUnitPriceMinor,CONVERT(bit,IsActive) IsActive,Sstid
    FROM dbo.Products WHERE Id=@id FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)) Product,
    CASE WHEN @op=N'AddUnit' THEN @unit END Unit,CONVERT(nvarchar(30),@unitId) UnitId FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxProductRequests(RequestKey,Actor,Payload,Response,ProductId,UnitId) VALUES(@RequestKey,@Actor,@Payload,@response,@id,@unitId);
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxProductRequests TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ListBaseUnits TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxProduct TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
