-- UNEXECUTED. Separate principal/permission approval required.
-- The standard local Windows account AMYR\TandisSandboxRunner must exist first.
-- No Windows account/password, database data, application setting or 004 changes.
:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>N'AMYR'
 OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport'))<>N'Shared memory'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 THROW 51510,N'Wrong local sandbox.',1;
IF SUSER_ID(N'AMYR\TandisSandboxRunner') IS NOT NULL OR DATABASE_PRINCIPAL_ID(N'AMYR\TandisSandboxRunner') IS NOT NULL
 THROW 51511,N'Runner SQL identity already exists; do not overwrite or rerun.',1;
IF NOT EXISTS(SELECT 1 FROM sys.database_principals WHERE name=N'TandisSandboxDraftApplication' AND type='R')
 OR OBJECT_ID(N'dbo.SaveSandboxDraft',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxInvoice',N'P') IS NULL
 OR OBJECT_ID(N'dbo.ReadSandboxDraftRequest',N'P') IS NULL
 OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction',N'P') IS NULL
 THROW 51512,N'Installed 005 required.',1;
BEGIN TRANSACTION;
CREATE LOGIN [AMYR\TandisSandboxRunner] FROM WINDOWS WITH DEFAULT_DATABASE=[TandisWeb_Sandbox];
-- Server-level denial must execute in master's system-catalog context.
EXEC master.sys.sp_executesql N'DENY VIEW ANY DATABASE TO [AMYR\TandisSandboxRunner];';
CREATE USER [AMYR\TandisSandboxRunner] FOR LOGIN [AMYR\TandisSandboxRunner];
GRANT CONNECT TO [AMYR\TandisSandboxRunner];
ALTER ROLE [TandisSandboxDraftApplication] ADD MEMBER [AMYR\TandisSandboxRunner];
-- The reviewed 005 role already has exactly four EXECUTE grants, an internal
-- allocator EXECUTE denial and 49 table denials. No new table/server grants.
COMMIT TRANSACTION;
GO
