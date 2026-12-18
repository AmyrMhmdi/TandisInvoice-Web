-- UNEXECUTED: bank listing/selection only. 004 is deferred and NOT required.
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
 THROW 52100,N'Local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.BankAccounts',N'U') IS NULL
 OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR NOT EXISTS(SELECT 1 FROM sys.database_principals WHERE name=N'TandisSandboxDraftApplication' AND type='R')
 THROW 52100,N'Installed 001/003/005 dependencies required; 004 not required.',1;
IF OBJECT_ID(N'dbo.ListSandboxBankAccounts') IS NOT NULL THROW 52100,N'011 already exists; do not rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
GO
CREATE PROCEDURE dbo.ListSandboxBankAccounts
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'')<>N'Exclusive'
  THROW 52100,N'Shared transaction gate required.',1;
 SELECT Id,BankName,IBAN,CardNumber,CONVERT(bit,IsDefault) IsDefault,Revision,Information
 FROM dbo.BankAccounts ORDER BY IsDefault DESC,Id;
END;
GO
GRANT EXECUTE ON OBJECT::dbo.ListSandboxBankAccounts TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
GO
