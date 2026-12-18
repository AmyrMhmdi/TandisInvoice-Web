-- UNEXECUTED. One read-only procedure and one EXEC grant; no table/data changes.
-- WPF SqliteInvoiceStore.List order: Id DESC. Web adds bounded keyset pages and
-- literal snapshot search (Persian/Arabic digit/letter folding, ASCII case only).
-- % and _ are literal characters. No claim of general Unicode NOCASE parity.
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
 THROW 51700,N'Only local SQL Server 2022 sandbox is supported.',1;
IF OBJECT_ID(N'dbo.Invoices',N'U') IS NULL
 OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxInvoice',N'P') IS NULL
 OR OBJECT_ID(N'dbo.CommitSandboxIssue',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 51701,N'Installed 001-003,005,006 are required; 004 is not required.',1;
IF OBJECT_ID(N'dbo.ListSandboxInvoices') IS NOT NULL
 THROW 51702,N'List module already exists; do not rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
GO
CREATE PROCEDURE dbo.ListSandboxInvoices
 @PageSize int=25,@BeforeId bigint=NULL,@Search nvarchar(max)=N'',
 @Status nvarchar(max)=NULL,@FromDate date=NULL,@ToDate date=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 51703,N'Shared exclusive read transaction gate required.',1;
 IF @PageSize IS NULL OR @PageSize<1 OR @PageSize>100 OR (@FromDate IS NOT NULL AND @ToDate IS NOT NULL AND @FromDate>@ToDate)
  THROW 51704,N'Invalid page size or date range.',1;
 IF @Status IS NOT NULL AND NOT (
  (DATALENGTH(@Status)=DATALENGTH(N'Draft') AND CONVERT(varbinary(max),@Status)=CONVERT(varbinary(max),N'Draft')) OR
  (DATALENGTH(@Status)=DATALENGTH(N'Issued') AND CONVERT(varbinary(max),@Status)=CONVERT(varbinary(max),N'Issued')) OR
  (DATALENGTH(@Status)=DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max),@Status)=CONVERT(varbinary(max),N'Cancelled')))
  THROW 51704,N'Invalid status filter.',1;
 SET @Search=COALESCE(@Search,N'');
 IF DATALENGTH(@Search)>256 THROW 51704,N'Search exceeds 128 UTF-16 units.',1;
 DECLARE @position int=1;
 WHILE @position<=DATALENGTH(@Search)/2
 BEGIN
  IF UNICODE(SUBSTRING(@Search COLLATE Latin1_General_100_BIN2,@position,1))=0
   THROW 51704,N'NUL search characters are unsupported.',1;
  SET @position+=1;
 END;
 DECLARE @source nvarchar(64)=N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩يكabcdefghijklmnopqrstuvwxyz',
  @target nvarchar(64)=N'01234567890123456789یکABCDEFGHIJKLMNOPQRSTUVWXYZ';
 DECLARE @needle nvarchar(128)=TRANSLATE(@Search,@source,@target);
 SELECT TOP (@PageSize+1)
  i.Id,i.InvoiceNumber,i.Status,i.Revision,i.[Date],
  (SELECT CONVERT(nvarchar(30),i.CustomerId) AS CustomerId,i.CustomerName AS Name,
   i.CustomerPersonType AS PersonType,i.CustomerNationalIdentifier AS NationalIdentifier,
   i.CustomerEconomicNumber AS EconomicNumber,i.CustomerPostalCode AS PostalCode,
   i.CustomerProvince AS Province,i.CustomerCounty AS County,i.CustomerCity AS City,
   i.CustomerAddress AS Address,i.CustomerPhone AS Phone
   FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER) AS Buyer,
  i.Gross,i.Discount,i.Net,i.Tax,i.Final
 FROM dbo.Invoices i
 WHERE (@BeforeId IS NULL OR i.Id<@BeforeId)
  AND (@Status IS NULL OR i.Status=@Status)
  AND (@FromDate IS NULL OR i.[Date]>=@FromDate) AND (@ToDate IS NULL OR i.[Date]<=@ToDate)
  AND (DATALENGTH(@needle)=0
   OR CHARINDEX(@needle COLLATE Latin1_General_100_BIN2,TRANSLATE(i.CustomerName,@source,@target) COLLATE Latin1_General_100_BIN2)>0
   OR CHARINDEX(@needle COLLATE Latin1_General_100_BIN2,TRANSLATE(COALESCE(i.InvoiceNumber,N''),@source,@target) COLLATE Latin1_General_100_BIN2)>0
   OR CHARINDEX(@needle COLLATE Latin1_General_100_BIN2,CONVERT(nvarchar(30),i.Id) COLLATE Latin1_General_100_BIN2)>0)
 ORDER BY i.Id DESC;
END;
GO
GRANT EXECUTE ON OBJECT::dbo.ListSandboxInvoices TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
