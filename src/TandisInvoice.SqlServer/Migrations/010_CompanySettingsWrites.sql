-- UNEXECUTED 010: company/contact/default-tax only. Independent of deferred 004.
-- Core owns normalization. Unchanged nullable editable text retains its stored NULL.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>HOST_NAME()
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<130
 THROW 52000,N'Local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.CompanySettings',N'U') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxIssueContext',N'P') IS NULL
 OR NOT EXISTS(SELECT 1 FROM sys.database_principals WHERE name=N'TandisSandboxDraftApplication' AND type='R')
 THROW 52000,N'Installed 001/005/006 dependencies required; 004 not required.',1;
IF OBJECT_ID(N'dbo.SandboxCompanySettingsRequests') IS NOT NULL OR OBJECT_ID(N'dbo.SaveSandboxCompanySettings') IS NOT NULL
 THROW 52000,N'010 objects already exist; do not rerun.',1;
-- Fail before DDL if any referenced column is missing or has an incompatible type.
IF EXISTS(SELECT 1 FROM (VALUES (N'CompanyName',N'nvarchar'),(N'EconomicNumber',N'nvarchar'),(N'NationalIdentifier',N'nvarchar'),(N'PostalCode',N'nvarchar'),(N'Province',N'nvarchar'),(N'City',N'nvarchar'),(N'Address',N'nvarchar'),(N'Phone',N'nvarchar'),(N'Id',N'bigint'),(N'DefaultTaxBasisPoints',N'bigint')) v(name,type)
 WHERE NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id=c.user_type_id
 WHERE c.object_id=OBJECT_ID(N'dbo.CompanySettings') AND c.name=v.name AND t.name=v.type))
 THROW 52000,N'Company column compatibility mismatch.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxCompanySettingsRequests (
 RequestKey uniqueidentifier NOT NULL CONSTRAINT PK_SandboxCompanySettingsRequests PRIMARY KEY,
 Actor nvarchar(max) NOT NULL,Payload nvarchar(max) NOT NULL,Response nvarchar(max) NOT NULL,
 CompanyId bigint NOT NULL CONSTRAINT FK_SandboxCompanySettingsRequests_Company REFERENCES dbo.CompanySettings(Id) ON DELETE NO ACTION ON UPDATE NO ACTION
);
GO
CREATE PROCEDURE dbo.SaveSandboxCompanySettings @RequestKey uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 THROW 52000,N'No ambient transaction allowed.',1;
 IF @RequestKey IS NULL OR @RequestKey='00000000-0000-0000-0000-000000000000'
  OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR @Payload IS NULL OR ISJSON(@Payload)<>1
  THROW 52001,N'Invalid request.',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  EXEC dbo.AcquireBaseTextWriteLock;
  DECLARE @oldActor nvarchar(max),@oldPayload nvarchar(max),@response nvarchar(max);
  SELECT @oldActor=Actor,@oldPayload=Payload,@response=Response FROM dbo.SandboxCompanySettingsRequests WHERE RequestKey=@RequestKey;
  IF @oldActor IS NOT NULL
  BEGIN
   IF DATALENGTH(@Actor)<>DATALENGTH(@oldActor) OR CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@oldActor)
    OR DATALENGTH(@Payload)<>DATALENGTH(@oldPayload) OR CONVERT(varbinary(max),@Payload)<>CONVERT(varbinary(max),@oldPayload)
    THROW 52004,N'Request key belongs to another actor/payload.',1;
   COMMIT TRANSACTION;SELECT @response;RETURN;
  END;
  DECLARE @original nvarchar(max)=JSON_QUERY(@Payload,'$.Original'),@value nvarchar(max)=JSON_QUERY(@Payload,'$.Value');
  IF @original IS NULL OR @value IS NULL THROW 52001,N'Original and value required.',1;
  -- Reject missing/NULL text rather than allowing SQL three-valued comparisons to bypass a conflict.
  IF EXISTS(SELECT 1 FROM OPENJSON(@original) WITH(CompanyName nvarchar(max),EconomicNumber nvarchar(max),NationalIdentifier nvarchar(max),PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max),DefaultTaxBasisPoints bigint) o
   WHERE o.CompanyName IS NULL OR o.EconomicNumber IS NULL OR o.NationalIdentifier IS NULL OR o.PostalCode IS NULL OR o.Province IS NULL OR o.City IS NULL OR o.Address IS NULL OR o.Phone IS NULL OR o.DefaultTaxBasisPoints IS NULL)
   OR EXISTS(SELECT 1 FROM OPENJSON(@value) WITH(CompanyName nvarchar(max),EconomicNumber nvarchar(max),NationalIdentifier nvarchar(max),PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max),DefaultTaxBasisPoints bigint) v
   WHERE v.CompanyName IS NULL OR v.EconomicNumber IS NULL OR v.NationalIdentifier IS NULL OR v.PostalCode IS NULL OR v.Province IS NULL OR v.City IS NULL OR v.Address IS NULL OR v.Phone IS NULL OR v.DefaultTaxBasisPoints IS NULL OR v.DefaultTaxBasisPoints NOT BETWEEN 0 AND 10000)
   OR LEFT(LTRIM(@original),1)<>N'{' OR LEFT(LTRIM(@value),1)<>N'{'
   THROW 52001,N'Complete Core-normalized company fields required.',1;
  IF NOT EXISTS(SELECT 1 FROM dbo.CompanySettings c WHERE c.Id=1
   AND c.DefaultTaxBasisPoints=TRY_CONVERT(bigint,JSON_VALUE(@original,'$.DefaultTaxBasisPoints'))
   AND NOT EXISTS(SELECT 1 FROM OPENJSON(@original) WITH(CompanyName nvarchar(max),EconomicNumber nvarchar(max),NationalIdentifier nvarchar(max),PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max)) o
    CROSS APPLY(VALUES (c.CompanyName,o.CompanyName),(c.EconomicNumber,o.EconomicNumber),(c.NationalIdentifier,o.NationalIdentifier),(c.PostalCode,o.PostalCode),(c.Province,o.Province),(c.City,o.City),(c.Address,o.Address),(c.Phone,o.Phone)) x(actual,original)
    WHERE DATALENGTH(COALESCE(x.actual,N''))<>DATALENGTH(x.original)
     OR CONVERT(varbinary(max),COALESCE(x.actual,N''))<>CONVERT(varbinary(max),x.original)))
   THROW 52003,N'Company changed or singleton missing; reopen.',1;
  UPDATE c SET
   CompanyName=CASE WHEN DATALENGTH(COALESCE(c.CompanyName,N''))=DATALENGTH(v.CompanyName) AND CONVERT(varbinary(max),COALESCE(c.CompanyName,N''))=CONVERT(varbinary(max),v.CompanyName) THEN c.CompanyName ELSE v.CompanyName END,
   EconomicNumber=CASE WHEN DATALENGTH(COALESCE(c.EconomicNumber,N''))=DATALENGTH(v.EconomicNumber) AND CONVERT(varbinary(max),COALESCE(c.EconomicNumber,N''))=CONVERT(varbinary(max),v.EconomicNumber) THEN c.EconomicNumber ELSE v.EconomicNumber END,
   NationalIdentifier=CASE WHEN DATALENGTH(COALESCE(c.NationalIdentifier,N''))=DATALENGTH(v.NationalIdentifier) AND CONVERT(varbinary(max),COALESCE(c.NationalIdentifier,N''))=CONVERT(varbinary(max),v.NationalIdentifier) THEN c.NationalIdentifier ELSE v.NationalIdentifier END,
   PostalCode=CASE WHEN DATALENGTH(COALESCE(c.PostalCode,N''))=DATALENGTH(v.PostalCode) AND CONVERT(varbinary(max),COALESCE(c.PostalCode,N''))=CONVERT(varbinary(max),v.PostalCode) THEN c.PostalCode ELSE v.PostalCode END,
   Province=CASE WHEN DATALENGTH(COALESCE(c.Province,N''))=DATALENGTH(v.Province) AND CONVERT(varbinary(max),COALESCE(c.Province,N''))=CONVERT(varbinary(max),v.Province) THEN c.Province ELSE v.Province END,
   City=CASE WHEN DATALENGTH(COALESCE(c.City,N''))=DATALENGTH(v.City) AND CONVERT(varbinary(max),COALESCE(c.City,N''))=CONVERT(varbinary(max),v.City) THEN c.City ELSE v.City END,
   Address=CASE WHEN DATALENGTH(COALESCE(c.Address,N''))=DATALENGTH(v.Address) AND CONVERT(varbinary(max),COALESCE(c.Address,N''))=CONVERT(varbinary(max),v.Address) THEN c.Address ELSE v.Address END,
   Phone=CASE WHEN DATALENGTH(COALESCE(c.Phone,N''))=DATALENGTH(v.Phone) AND CONVERT(varbinary(max),COALESCE(c.Phone,N''))=CONVERT(varbinary(max),v.Phone) THEN c.Phone ELSE v.Phone END,
   DefaultTaxBasisPoints=v.DefaultTaxBasisPoints
  FROM dbo.CompanySettings c CROSS APPLY OPENJSON(@value) WITH(CompanyName nvarchar(max),EconomicNumber nvarchar(max),NationalIdentifier nvarchar(max),PostalCode nvarchar(max),Province nvarchar(max),City nvarchar(max),Address nvarchar(max),Phone nvarchar(max),DefaultTaxBasisPoints bigint) v WHERE c.Id=1;
  IF @@ROWCOUNT<>1 THROW 52003,N'Company missing.',1;
  SET @response=(SELECT COALESCE(CompanyName,N'') CompanyName,COALESCE(EconomicNumber,N'') EconomicNumber,COALESCE(NationalIdentifier,N'') NationalIdentifier,COALESCE(PostalCode,N'') PostalCode,COALESCE(Province,N'') Province,COALESCE(City,N'') City,COALESCE(Address,N'') Address,COALESCE(Phone,N'') Phone,
   CONVERT(nvarchar(30),DefaultTaxBasisPoints) DefaultTaxBasisPoints FROM dbo.CompanySettings WHERE Id=1 FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
  INSERT dbo.SandboxCompanySettingsRequests(RequestKey,Actor,Payload,Response,CompanyId) VALUES(@RequestKey,@Actor,@Payload,@response,1);
  COMMIT TRANSACTION;SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxCompanySettingsRequests TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxCompanySettings TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
