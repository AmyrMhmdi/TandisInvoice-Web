-- UNEXECUTED. Read-only final-V1 last-sale lookup; never run without approval.
-- Source: SqliteInvoiceStore.LastSalePrices. No dependency on deferred 004.
:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>HOST_NAME()
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 52300,N'Local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.Invoices',N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceItems',N'U') IS NULL
 OR OBJECT_ID(N'dbo.AuditLogs',N'U') IS NULL OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 THROW 52300,N'Installed invoice/read-gate dependencies required.',1;
IF OBJECT_ID(N'dbo.SaveBankAccount') IS NOT NULL OR OBJECT_ID(N'dbo.AllocateBankWriteId') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxCustomerSalePrices') IS NOT NULL
 THROW 52300,N'004 must stay deferred; 013 must be absent.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
GO
CREATE PROCEDURE dbo.ReadSandboxCustomerSalePrices @CustomerId bigint
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 52300,N'Existing read transaction gate required.',1;
 -- Current issued rows only; archived correction JSON is never a price source.
 -- SQL PK(InvoiceId,LineNumber) makes V1's final item.Id tie-breaker redundant.
 WITH candidates AS (
  SELECT item.ProductId,item.UnitPriceRials,i.Id InvoiceId,i.InvoiceNumber,i.[Date] InvoiceDate,
   ROW_NUMBER() OVER(PARTITION BY item.ProductId ORDER BY i.[Date] DESC,i.Id DESC,item.LineNumber DESC) Position
  FROM dbo.InvoiceItems item JOIN dbo.Invoices i ON i.Id=item.InvoiceId
  WHERE @CustomerId>0 AND i.CustomerId=@CustomerId AND item.ProductId>0
   AND DATALENGTH(i.Status)=DATALENGTH(N'Issued') AND CONVERT(varbinary(max),i.Status)=CONVERT(varbinary(max),N'Issued')
   AND DATALENGTH(i.CurrencyCode)=DATALENGTH(N'IRR') AND CONVERT(varbinary(max),i.CurrencyCode)=CONVERT(varbinary(max),N'IRR')
   AND EXISTS(SELECT 1 FROM dbo.AuditLogs a
    WHERE DATALENGTH(a.EntityType)=DATALENGTH(N'Invoice') AND CONVERT(varbinary(max),a.EntityType)=CONVERT(varbinary(max),N'Invoice')
     AND DATALENGTH(a.EntityId)=DATALENGTH(CONVERT(nvarchar(30),i.Id)) AND CONVERT(varbinary(max),a.EntityId)=CONVERT(varbinary(max),CONVERT(nvarchar(30),i.Id))
     AND DATALENGTH(a.Action)=DATALENGTH(N'InvoiceIssued') AND CONVERT(varbinary(max),a.Action)=CONVERT(varbinary(max),N'InvoiceIssued'))
   AND NOT EXISTS(SELECT 1 FROM dbo.Invoices successor WHERE successor.ReplacesInvoiceId=i.Id
    AND DATALENGTH(successor.Status)=DATALENGTH(N'Issued') AND CONVERT(varbinary(max),successor.Status)=CONVERT(varbinary(max),N'Issued'))
 )
 SELECT ProductId,UnitPriceRials,InvoiceId,InvoiceNumber,CONVERT(char(10),InvoiceDate,23) InvoiceDate
 FROM candidates WHERE Position=1 ORDER BY ProductId;
END;
GO
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxCustomerSalePrices TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
