-- UNEXECUTED. Sandbox-only, independent of deferred 004. No existing schema/data changes.
-- Core validates editable fields. Names/identifiers are NOT unique in V1.
-- Compare original read fields under the common gate; preserve hidden EconomicNumber/IsActive.
-- Durable actor + exact payload request evidence prevents duplicate creates/retries.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 51800,N'Only local SQL Server 2022 sandbox is supported.',1;
IF OBJECT_ID(N'dbo.Customers',N'U') IS NULL OR OBJECT_ID(N'dbo.AllocateBaseId',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ListSandboxIssueCatalog',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 51800,N'Installed 001 and 006 sandbox dependencies required; 004 not required.',1;
IF OBJECT_ID(N'dbo.SandboxCustomerRequests') IS NOT NULL OR OBJECT_ID(N'dbo.SaveSandboxCustomer') IS NOT NULL
 THROW 51800,N'008 objects already exist; do not rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxCustomerRequests (
 RequestKey uniqueidentifier NOT NULL CONSTRAINT PK_SandboxCustomerRequests PRIMARY KEY,
 Actor nvarchar(max) NOT NULL, Payload nvarchar(max) NOT NULL, Response nvarchar(max) NOT NULL,
 CustomerId bigint NOT NULL CONSTRAINT FK_SandboxCustomerRequests_Customer REFERENCES dbo.Customers(Id) ON DELETE NO ACTION
);
GO
CREATE PROCEDURE dbo.SaveSandboxCustomer @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 51800,N'No ambient transaction allowed.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000'
  OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR ISJSON(@Payload)<>1 OR @Payload IS NULL
  THROW 51801,N'Invalid request.',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  EXEC dbo.AcquireBaseTextWriteLock;
  DECLARE @oldActor nvarchar(max),@oldPayload nvarchar(max),@response nvarchar(max);
  SELECT @oldActor=Actor,@oldPayload=Payload,@response=Response FROM dbo.SandboxCustomerRequests WHERE RequestKey=@RequestKey;
  IF @response IS NOT NULL
  BEGIN
   IF DATALENGTH(@Actor)<>DATALENGTH(@oldActor) OR CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@oldActor)
    OR DATALENGTH(@Payload)<>DATALENGTH(@oldPayload) OR CONVERT(varbinary(max),@Payload)<>CONVERT(varbinary(max),@oldPayload)
    THROW 51804,N'Request key belongs to another actor/payload.',1;
   COMMIT TRANSACTION; SELECT @response; RETURN;
  END;
  DECLARE @id bigint=TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.Id')),
   @expected nvarchar(max)=JSON_QUERY(@Payload,'$.Expected');
  IF (JSON_VALUE(@Payload,'$.Id') IS NOT NULL AND (@id IS NULL OR @id<=0))
   OR (@id IS NULL AND @expected IS NOT NULL) OR (@id IS NOT NULL AND @expected IS NULL)
   THROW 51801,N'Invalid create/edit identity.',1;
  IF @id IS NOT NULL
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.Customers c WHERE c.Id=@id
    AND TRY_CONVERT(bigint,JSON_VALUE(@expected,'$.Id'))=c.Id
    AND CASE JSON_VALUE(@expected,'$.IsActive') WHEN 'true' THEN 1 WHEN 'false' THEN 0 END=c.IsActive
    AND NOT EXISTS (
     SELECT 1 FROM OPENJSON(@expected) WITH (
      Name nvarchar(max),PersonType nvarchar(max),NationalIdentifier nvarchar(max),EconomicNumber nvarchar(max),
      PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max),Notes nvarchar(max)) e
     CROSS APPLY(VALUES(c.Name,e.Name),(COALESCE(c.PersonType,N''),e.PersonType),
      (c.NationalIdentifier,e.NationalIdentifier),(c.EconomicNumber,e.EconomicNumber),(c.PostalCode,e.PostalCode),
      (c.Province,e.Province),(c.City,e.City),(c.Address,e.Address),(c.Phone,e.Phone),(c.Notes,e.Notes)) v(actual,original)
     WHERE v.original IS NULL OR DATALENGTH(COALESCE(v.actual,N''))<>DATALENGTH(v.original)
      OR CONVERT(varbinary(max),COALESCE(v.actual,N''))<>CONVERT(varbinary(max),v.original)))
    THROW 51803,N'Customer changed or missing; reopen before saving.',1;
  END;
  DECLARE @name nvarchar(max),@person nvarchar(max),@national nvarchar(max),@postal nvarchar(max),
   @province nvarchar(max),@city nvarchar(max),@address nvarchar(max),@phone nvarchar(max),@notes nvarchar(max);
  SELECT @name=Name,@person=PersonType,@national=NationalIdentifier,@postal=PostalCode,
   @province=Province,@city=City,@address=Address,@phone=Phone,@notes=Notes
  FROM OPENJSON(@Payload) WITH(Name nvarchar(max),PersonType nvarchar(max),NationalIdentifier nvarchar(max),
   PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max),Notes nvarchar(max));
  IF @id IS NULL
  BEGIN
   EXEC dbo.AllocateBaseId @Entity=N'Customers',@Id=@id OUTPUT;
   IF @id<=0 THROW 51801,N'Historical IDs need review before creating a customer.',1;
   INSERT dbo.Customers(Id,Name,PersonType,NationalIdentifier,EconomicNumber,PostalCode,Province,City,Address,Phone,Notes,IsActive)
    VALUES(@id,@name,CASE WHEN DATALENGTH(@person)=0 THEN NULL ELSE @person END,@national,N'',@postal,@province,@city,@address,@phone,@notes,1);
  END
  ELSE
  BEGIN
   UPDATE dbo.Customers SET Name=@name,PersonType=CASE WHEN DATALENGTH(@person)=0 THEN NULL ELSE @person END,NationalIdentifier=@national,
    PostalCode=@postal,Province=@province,City=@city,Address=@address,Phone=@phone,Notes=@notes WHERE Id=@id;
   IF @@ROWCOUNT<>1 THROW 51803,N'Customer missing.',1;
  END;
  SET @response=(SELECT CONVERT(nvarchar(30),Id) Id,Name,COALESCE(PersonType,N'') PersonType,
   COALESCE(NationalIdentifier,N'') NationalIdentifier,COALESCE(EconomicNumber,N'') EconomicNumber,
   COALESCE(PostalCode,N'') PostalCode,COALESCE(Province,N'') Province,N'' County,
   COALESCE(City,N'') City,COALESCE(Address,N'') Address,COALESCE(Phone,N'') Phone,COALESCE(Notes,N'') Notes,CONVERT(bit,IsActive) IsActive
   FROM dbo.Customers WHERE Id=@id FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxCustomerRequests(RequestKey,Actor,Payload,Response,CustomerId) VALUES(@RequestKey,@Actor,@Payload,@response,@id);
  COMMIT TRANSACTION;
  SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxCustomerRequests TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxCustomer TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
