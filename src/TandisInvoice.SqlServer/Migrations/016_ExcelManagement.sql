-- UNEXECUTED. Local sandbox only. 004 remains deferred. No seed/import/file/backup execution.
:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME()<>N'TandisWeb_Sandbox' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)<16
 THROW 52800,N'Exact local SQL Server 2022 sandbox required.',1;
IF OBJECT_ID(N'dbo.ReadSandboxInvoiceNumbering',N'P') IS NULL OR OBJECT_ID(N'dbo.CommitSandboxIssue',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AssertSandboxLifecycle',N'P') IS NULL OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
 OR OBJECT_ID(N'dbo.AuditLogs_AppendOnly',N'TR') IS NULL OR DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NULL
 OR OBJECT_ID(N'dbo.SaveBankAccount') IS NOT NULL OR OBJECT_ID(N'dbo.AllocateBankWriteId') IS NOT NULL
 THROW 52800,N'Installed dependencies required; 004 stays deferred.',1;
IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>20 THROW 52800,N'Expected unchanged 20-table pre-016 schema; no automatic repair.',1;
IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN
 (N'SandboxExcelState',N'SandboxExcelRequests',N'SandboxExcelCheckpoints',N'HistoricalImportBatches',N'HistoricalInvoiceSummaries',N'HistoricalInvoiceDetails',N'SandboxExcelSyncJobs',
 N'AllocateSandboxExcelId',N'ReadSandboxExcelContext',N'ReadSandboxExcelRequest',N'CommitSandboxExcel',N'CommitSandboxIssueWithExcel'))
 THROW 52800,N'Excel objects already exist; NEVER rerun.',1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE TABLE dbo.SandboxExcelState(
 Id bigint NOT NULL CONSTRAINT PK_SandboxExcelState PRIMARY KEY CONSTRAINT CK_SandboxExcelState_Id CHECK(Id=1),
 Revision bigint NOT NULL CONSTRAINT CK_SandboxExcelState_Revision CHECK(Revision>=0),
 TaxIdentifier nvarchar(max) NULL, WorkbookPath nvarchar(max) NULL, WorkbookHash varchar(64) NULL,
 CONSTRAINT CK_SandboxExcelState_Pair CHECK((WorkbookPath IS NULL AND WorkbookHash IS NULL) OR (WorkbookPath IS NOT NULL AND WorkbookHash IS NOT NULL AND DATALENGTH(WorkbookHash)=64))
);
CREATE TABLE dbo.SandboxExcelCheckpoints(
 ReceiptId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxExcelCheckpoints PRIMARY KEY,
 Purpose varchar(16) NOT NULL CONSTRAINT CK_SandboxExcelCheckpoints_Purpose CHECK(Purpose COLLATE Latin1_General_100_BIN2 IN('Import','Sync')),
 StateHash varchar(64) NOT NULL,ManifestName nvarchar(max) NOT NULL,ManifestHash varchar(64) NOT NULL,BackupHash varchar(64) NOT NULL,
 VerifiedAt nvarchar(max) NOT NULL,VerifiedBy nvarchar(max) NOT NULL,
 CONSTRAINT CK_SandboxExcelCheckpoints_Hashes CHECK(DATALENGTH(StateHash)=64 AND DATALENGTH(ManifestHash)=64 AND DATALENGTH(BackupHash)=64)
);
CREATE TABLE dbo.HistoricalImportBatches(
 Id bigint NOT NULL CONSTRAINT PK_HistoricalImportBatches PRIMARY KEY,SourceSha256 varchar(64) NOT NULL CONSTRAINT UQ_HistoricalImportBatches_Source UNIQUE,
 SourceName nvarchar(max) NOT NULL,OriginalPath nvarchar(max) NOT NULL,SourceLength bigint NOT NULL,SourceSheet nvarchar(max) NOT NULL,
 SummarySha256 varchar(64) NOT NULL,ImportedAt nvarchar(max) NOT NULL,ImportedBy nvarchar(max) NOT NULL,Host nvarchar(max) NOT NULL,
 HeadersJson nvarchar(max) NOT NULL,ValidationJson nvarchar(max) NOT NULL,BackupPath nvarchar(max) NOT NULL,BackupManifestSha256 varchar(64) NOT NULL,
 [RowCount] bigint NOT NULL,ImportedCount bigint NOT NULL,SkippedCount bigint NOT NULL,
 CONSTRAINT CK_HistoricalImportBatches_JSON CHECK(ISJSON(HeadersJson,ARRAY)=1 AND ISJSON(ValidationJson,ARRAY)=1),
 CONSTRAINT CK_HistoricalImportBatches_Hash CHECK(DATALENGTH(SourceSha256)=64 AND DATALENGTH(SummarySha256)=64 AND DATALENGTH(BackupManifestSha256)=64)
);
CREATE TABLE dbo.HistoricalInvoiceSummaries(
 Id bigint NOT NULL CONSTRAINT PK_HistoricalInvoiceSummaries PRIMARY KEY,BatchId bigint NOT NULL,SourceRow bigint NOT NULL,
 NumberKey nvarchar(max) NOT NULL,Number bigint NOT NULL CONSTRAINT UQ_HistoricalInvoiceSummaries_Number UNIQUE,
 Fingerprint varchar(64) NOT NULL,Year bigint NOT NULL,Period bigint NOT NULL CONSTRAINT CK_HistoricalInvoiceSummaries_Period CHECK(Period BETWEEN 1 AND 4),
 InvoiceNumberOriginal nvarchar(max) NOT NULL,Customer nvarchar(max) NOT NULL,Status nvarchar(max) NOT NULL,Contract nvarchar(max) NOT NULL,Description nvarchar(max) NOT NULL,DateText nvarchar(max) NOT NULL,
 Net bigint NOT NULL,Tax bigint NOT NULL,Total bigint NOT NULL,Rate nvarchar(max) NOT NULL,RawCellsJson nvarchar(max) NOT NULL,
 CONSTRAINT FK_HistoricalInvoiceSummaries_Batch FOREIGN KEY(BatchId) REFERENCES dbo.HistoricalImportBatches(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_HistoricalInvoiceSummaries_Key CHECK(Number>0 AND DATALENGTH(NumberKey)=DATALENGTH(CONVERT(nvarchar(30),Number)) AND CONVERT(varbinary(max),NumberKey)=CONVERT(varbinary(max),CONVERT(nvarchar(30),Number))),
 CONSTRAINT CK_HistoricalInvoiceSummaries_Status CHECK((DATALENGTH(Status)=DATALENGTH(N'اعلام شده') AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'اعلام شده')) OR (DATALENGTH(Status)=DATALENGTH(N'اعلام نشده') AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'اعلام نشده')) OR (DATALENGTH(Status)=DATALENGTH(N'باطل شده') AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'باطل شده'))),
 CONSTRAINT CK_HistoricalInvoiceSummaries_Amounts CHECK(Net>=0 AND Tax>=0 AND Total>=0 AND CONVERT(decimal(38,0),Net)+Tax=Total),
 CONSTRAINT CK_HistoricalInvoiceSummaries_JSON CHECK(ISJSON(RawCellsJson,ARRAY)=1)
);
CREATE TABLE dbo.HistoricalInvoiceDetails(
 SummaryId bigint NOT NULL CONSTRAINT PK_HistoricalInvoiceDetails PRIMARY KEY,SourceSha256 varchar(64) NOT NULL,SheetName nvarchar(max) NOT NULL,
 ParserVersion bigint NOT NULL CONSTRAINT CK_HistoricalInvoiceDetails_Version CHECK(ParserVersion=1),SnapshotJson nvarchar(max) NOT NULL,PayloadSha256 varchar(64) NOT NULL,ComparableSha256 varchar(64) NOT NULL,
 ImportedAt nvarchar(max) NOT NULL,ImportedBy nvarchar(max) NOT NULL,Host nvarchar(max) NOT NULL,BackupPath nvarchar(max) NOT NULL,BackupManifestSha256 varchar(64) NOT NULL,
 CONSTRAINT FK_HistoricalInvoiceDetails_Summary FOREIGN KEY(SummaryId) REFERENCES dbo.HistoricalInvoiceSummaries(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_HistoricalInvoiceDetails_JSON CHECK(ISJSON(SnapshotJson,OBJECT)=1),
 CONSTRAINT CK_HistoricalInvoiceDetails_Hashes CHECK(DATALENGTH(SourceSha256)=64 AND DATALENGTH(PayloadSha256)=64 AND DATALENGTH(ComparableSha256)=64 AND DATALENGTH(BackupManifestSha256)=64)
);
CREATE TABLE dbo.SandboxExcelSyncJobs(
 InvoiceId bigint NOT NULL CONSTRAINT PK_SandboxExcelSyncJobs PRIMARY KEY,Revision bigint NOT NULL,SnapshotHash varchar(64) NOT NULL,SnapshotJson nvarchar(max) NOT NULL,
 WorkbookPath nvarchar(max) NOT NULL,Status varchar(16) NOT NULL,Error nvarchar(max) NOT NULL,UpdatedAt nvarchar(max) NOT NULL,
 BaseHash varchar(64) NULL,OutputHash varchar(64) NULL,TemporaryPath nvarchar(max) NULL,BackupPath nvarchar(max) NULL,RetiredPath nvarchar(max) NULL,
 CONSTRAINT FK_SandboxExcelSyncJobs_Invoice FOREIGN KEY(InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_SandboxExcelSyncJobs_Snapshot CHECK(ISJSON(SnapshotJson,OBJECT)=1 AND DATALENGTH(SnapshotHash)=64),
 CONSTRAINT CK_SandboxExcelSyncJobs_Status CHECK(Status COLLATE Latin1_General_100_BIN2 IN('Pending','Completed','Failed')),
 CONSTRAINT CK_SandboxExcelSyncJobs_Prepared CHECK((OutputHash IS NULL AND BaseHash IS NULL AND TemporaryPath IS NULL AND BackupPath IS NULL AND RetiredPath IS NULL AND Status<>'Completed') OR (OutputHash IS NOT NULL AND BaseHash IS NOT NULL AND DATALENGTH(OutputHash)=64 AND DATALENGTH(BaseHash)=64 AND TemporaryPath IS NOT NULL AND BackupPath IS NOT NULL AND RetiredPath IS NOT NULL))
);
CREATE TABLE dbo.SandboxExcelRequests(
 RequestId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxExcelRequests PRIMARY KEY,Revision bigint NOT NULL CONSTRAINT UQ_SandboxExcelRequests_Revision UNIQUE CONSTRAINT CK_SandboxExcelRequests_Revision CHECK(Revision>0),
 Kind varchar(24) NOT NULL,Actor nvarchar(max) NOT NULL,Payload nvarchar(max) NOT NULL,ResponseJson nvarchar(max) NOT NULL,BeforeJson nvarchar(max) NOT NULL,AuditId bigint NOT NULL,CreatedAt nvarchar(max) NOT NULL,
 CONSTRAINT FK_SandboxExcelRequests_Audit FOREIGN KEY(AuditId) REFERENCES dbo.AuditLogs(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_SandboxExcelRequests_JSON CHECK(ISJSON(Payload,OBJECT)=1 AND ISJSON(ResponseJson,OBJECT)=1 AND ISJSON(BeforeJson,OBJECT)=1)
);
GO
CREATE TRIGGER dbo.HistoricalImportBatches_Immutable ON dbo.HistoricalImportBatches INSTEAD OF UPDATE,DELETE AS BEGIN THROW 52801,N'Import batches are immutable.',1;END;
GO
CREATE TRIGGER dbo.HistoricalInvoiceSummaries_Immutable ON dbo.HistoricalInvoiceSummaries INSTEAD OF UPDATE,DELETE AS BEGIN THROW 52801,N'Historical summaries and cancelled numbers are permanent.',1;END;
GO
CREATE TRIGGER dbo.HistoricalInvoiceDetails_Immutable ON dbo.HistoricalInvoiceDetails INSTEAD OF UPDATE,DELETE AS BEGIN THROW 52801,N'Historical details are immutable.',1;END;
GO
CREATE TRIGGER dbo.SandboxExcelRequests_Immutable ON dbo.SandboxExcelRequests INSTEAD OF UPDATE,DELETE AS BEGIN THROW 52801,N'Excel request/audit evidence is immutable.',1;END;
GO
CREATE TRIGGER dbo.SandboxExcelCheckpoints_Immutable ON dbo.SandboxExcelCheckpoints INSTEAD OF UPDATE,DELETE AS BEGIN THROW 52801,N'Backup receipts are immutable.',1;END;
GO
CREATE TRIGGER dbo.SandboxExcelSyncJobs_Retain ON dbo.SandboxExcelSyncJobs AFTER UPDATE,DELETE AS
BEGIN
 IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.InvoiceId=d.InvoiceId WHERE i.InvoiceId IS NULL OR DATALENGTH(i.WorkbookPath)<>DATALENGTH(d.WorkbookPath) OR CONVERT(varbinary(max),i.WorkbookPath)<>CONVERT(varbinary(max),d.WorkbookPath))
  THROW 52801,N'Excel synchronization target/history cannot be removed or retargeted.',1;
END;
GO
CREATE TRIGGER dbo.Invoices_ExcelRecoveryGuard ON dbo.Invoices AFTER UPDATE AS
BEGIN
 IF EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE WorkbookPath IS NOT NULL) AND EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id WHERE d.Status='Draft' AND i.Status='Issued')
  AND (ISNULL(APPLOCK_MODE(N'public',N'Tandis.ExcelIssueVerified.v1',N'Transaction'),N'NoLock')<>N'Exclusive' OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE Status<>'Completed' AND OutputHash IS NOT NULL)) THROW 52801,N'Connected TEST workbook cannot be bypassed by disabling application Excel configuration; issue rolled back.',1;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.SandboxExcelSyncJobs j ON j.InvoiceId=i.Id WHERE i.RequiresRevisedOutput=1 AND j.OutputHash IS NOT NULL AND j.Status<>'Completed') THROW 52801,N'Recover pending TEST output before same-number correction.',1;
 UPDATE j SET Status='Failed',Error=N'فاکتور باطل شده و به Excel ارسال نمی‌شود؛ شمارهٔ آن محفوظ است.',UpdatedAt=COALESCE(i.CancelledAt,j.UpdatedAt)
 FROM dbo.SandboxExcelSyncJobs j JOIN inserted i ON i.Id=j.InvoiceId JOIN deleted d ON d.Id=i.Id
 WHERE i.Status='Cancelled' AND d.Status<>'Cancelled' AND j.Status<>'Completed' AND j.OutputHash IS NULL;
END;
GO
CREATE PROCEDURE dbo.AllocateSandboxExcelId @Entity varchar(16),@Id bigint OUTPUT WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 DECLARE @max bigint,@attempt int=0;
 IF @Entity='Batch' SELECT @max=MAX(Id) FROM dbo.HistoricalImportBatches;
 ELSE IF @Entity='Summary' SELECT @max=MAX(Id) FROM dbo.HistoricalInvoiceSummaries;
 ELSE THROW 52801,N'Unsupported Excel ID entity.',1;
 IF @max IS NULL BEGIN SET @Id=1;RETURN;END;
 IF @max<9223372036854775807 BEGIN SET @Id=@max+1;RETURN;END;
 WHILE @attempt<100
 BEGIN
  SET @attempt+=1;SET @Id=CONVERT(bigint,CRYPT_GEN_RANDOM(8)) & CONVERT(bigint,9223372036854775807);
  IF @Id>0 AND (@Entity='Batch' AND NOT EXISTS(SELECT 1 FROM dbo.HistoricalImportBatches WHERE Id=@Id) OR @Entity='Summary' AND NOT EXISTS(SELECT 1 FROM dbo.HistoricalInvoiceSummaries WHERE Id=@Id)) RETURN;
 END;
 THROW 52801,N'No unused Excel ID.',1;
END;
GO
CREATE PROCEDURE dbo.ReadSandboxExcelContext @Digest bit=0 WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 DECLARE @stateHash varchar(64)=NULL,@hashes nvarchar(max)=N'';
 IF @Digest=1
 BEGIN
  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27 THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;
  SET @hashes=CONCAT(@hashes,N'AuditLogs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[AuditLogs] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'BankAccounts:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[BankAccounts] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'CompanySettings:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[CompanySettings] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Customers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Customers] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceItems:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceItems] ORDER BY [InvoiceId],[LineNumber] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReplacements:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReplacements] ORDER BY [InvoiceId],[Position] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReportingStates:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReportingStates] ORDER BY [Kind],[RecordId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Invoices:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Invoices] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceStatusHistory:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceStatusHistory] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Products:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Products] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxBankRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxBankRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCompanySettingsRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCompanySettingsRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCustomerRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCustomerRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxDraftRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxDraftRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceLifecycleEvents:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceLifecycleEvents] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceNumbers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceNumbers] ORDER BY [Number] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxLifecycleCheckpoints:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxLifecycleCheckpoints] ORDER BY [ReceiptId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxNumberingRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxNumberingRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxProductRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxProductRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Units:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Units] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelState:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelState] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalImportBatches:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalImportBatches] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceSummaries:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceSummaries] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceDetails:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceDetails] ORDER BY [SummaryId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelSyncJobs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelSyncJobs] ORDER BY [InvoiceId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  -- Bind restore receipts to schema/security as well as all protected data.
  SET @hashes=CONCAT(@hashes,N'Objects:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT o.object_id,o.name,o.type,o.parent_object_id,CONVERT(varchar(33),o.modify_date,126) Modified,CONVERT(varchar(64),HASHBYTES('SHA2_256',m.definition),2) ModuleHash,m.execute_as_principal_id,m.uses_ansi_nulls,m.uses_quoted_identifier FROM sys.objects o LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id WHERE o.is_ms_shipped=0 ORDER BY o.object_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Columns:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT c.object_id,c.column_id,c.name,c.user_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.collation_name,c.default_object_id FROM sys.columns c JOIN sys.objects o ON o.object_id=c.object_id WHERE o.is_ms_shipped=0 ORDER BY c.object_id,c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Indexes:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT i.object_id,i.index_id,i.name,i.is_unique,i.is_disabled,i.filter_definition,c.column_id,c.key_ordinal,c.is_included_column FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id LEFT JOIN sys.index_columns c ON c.object_id=i.object_id AND c.index_id=i.index_id WHERE o.is_ms_shipped=0 ORDER BY i.object_id,i.index_id,c.index_column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Permissions:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions ORDER BY class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Memberships:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT role_principal_id,member_principal_id FROM sys.database_role_members ORDER BY role_principal_id,member_principal_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Triggers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_id,is_disabled,is_instead_of_trigger FROM sys.triggers WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'ForeignKeys:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,referenced_object_id,is_disabled,is_not_trusted,delete_referential_action,update_referential_action FROM sys.foreign_keys WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Checks:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @stateHash=CONVERT(varchar(64),HASHBYTES('SHA2_256',@hashes),2);
 END;
 SELECT (SELECT
  JSON_QUERY((SELECT COALESCE((SELECT Revision FROM dbo.SandboxExcelState WHERE Id=1),0) Revision,(SELECT TaxIdentifier FROM dbo.SandboxExcelState WHERE Id=1) TaxIdentifier,(SELECT WorkbookPath FROM dbo.SandboxExcelState WHERE Id=1) WorkbookPath,(SELECT WorkbookHash FROM dbo.SandboxExcelState WHERE Id=1) WorkbookHash FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)) Settings,
  JSON_QUERY((SELECT Id,Sstid FROM dbo.Products ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) Products,
  JSON_QUERY((SELECT Id,BatchId,SourceRow,NumberKey,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson FROM dbo.HistoricalInvoiceSummaries ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) History,
  JSON_QUERY((SELECT SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256 FROM dbo.HistoricalInvoiceDetails ORDER BY SummaryId FOR JSON PATH,INCLUDE_NULL_VALUES)) Details,
  JSON_QUERY((SELECT j.*,i.Status CurrentStatus FROM dbo.SandboxExcelSyncJobs j JOIN dbo.Invoices i ON i.Id=j.InvoiceId ORDER BY j.InvoiceId FOR JSON PATH,INCLUDE_NULL_VALUES)) Jobs,
  JSON_QUERY((SELECT * FROM dbo.SandboxExcelCheckpoints ORDER BY ReceiptId FOR JSON PATH,INCLUDE_NULL_VALUES)) Receipts,
  JSON_QUERY((SELECT Id,InvoiceNumber Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH)) Numbered,
  JSON_QUERY((SELECT Number FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NULL ORDER BY Number FOR JSON PATH)) Reserved,
  JSON_QUERY((SELECT * FROM dbo.InvoiceReportingStates ORDER BY Kind,RecordId FOR JSON PATH,INCLUDE_NULL_VALUES)) Reporting,
  JSON_QUERY(COALESCE((SELECT N'['+STRING_AGG(CONVERT(nvarchar(max),N'"'+SourceHash+N'"'),N',')+N']' FROM(SELECT DISTINCT JSON_VALUE(Payload,'$.Data.Sha256') SourceHash FROM dbo.SandboxExcelRequests WHERE Kind='Connect') sources),N'[]')) VerifiedConnectionSources,@stateHash StateHash
  FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER);
END;
GO
CREATE PROCEDURE dbo.ReadSandboxExcelRequest @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;EXEC dbo.AssertSandboxLifecycle;
 IF EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests WHERE RequestId=@Key)
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests WHERE RequestId=@Key AND DATALENGTH(Actor)=DATALENGTH(@Actor) AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor) AND DATALENGTH(Payload)=DATALENGTH(@Payload) AND CONVERT(varbinary(max),Payload)=CONVERT(varbinary(max),@Payload)) THROW 52802,N'Excel key belongs to another actor/payload.',1;
  SELECT ResponseJson FROM dbo.SandboxExcelRequests WHERE RequestId=@Key;
 END;
END;
GO
CREATE PROCEDURE dbo.CommitSandboxExcel @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max),@Kind varchar(24),@OriginalRevision bigint,@Data nvarchar(max),@Receipt uniqueidentifier=NULL,@At nvarchar(max) WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  IF @Key IS NULL OR @Key='00000000-0000-0000-0000-000000000000' OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR ISNULL(ISJSON(@Payload,OBJECT),0)<>1 OR ISNULL(ISJSON(@Data,OBJECT),0)<>1 OR TRY_CONVERT(datetimeoffset,@At) IS NULL THROW 52801,N'Complete canonical server request required.',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests WHERE RequestId=@Key) THROW 52802,N'Replay before commit.',1;
  DECLARE @revision bigint=COALESCE((SELECT Revision FROM dbo.SandboxExcelState WHERE Id=1),0),@imported int=0,@skipped int=0,@detailCount int=0,@before nvarchar(max),@backup nvarchar(max),@manifest varchar(64);
  IF @OriginalRevision IS NULL OR @revision<>@OriginalRevision OR @OriginalRevision<0 OR @revision=9223372036854775807 THROW 52803,N'Stale Excel revision.',1;
  DECLARE @requestKind varchar(24)=JSON_VALUE(@Payload,'$.Kind');
  IF @requestKind IS NULL OR (@Kind NOT IN('SyncPrepare','SyncComplete','SyncFail') AND @requestKind COLLATE Latin1_General_100_BIN2<>@Kind) OR (@Kind IN('SyncPrepare','SyncComplete','SyncFail') AND @requestKind NOT IN('Synchronize','Recover')) OR (@Kind<>'SyncComplete' AND (TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.OriginalRevision')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(@Payload,'$.OriginalRevision'))<>@OriginalRevision)) THROW 52801,N'Canonical operation mismatch.',1;
  IF @Kind IN('TaxDefault','ProductIdentifiers','Import','Details','TaxStatus') AND (JSON_QUERY(@Payload,'$.Data') IS NULL OR DATALENGTH(JSON_QUERY(@Payload,'$.Data'))<>DATALENGTH(@Data) OR CONVERT(varbinary(max),JSON_QUERY(@Payload,'$.Data'))<>CONVERT(varbinary(max),@Data)) THROW 52801,N'Canonical payload/data mismatch.',1;
  SET @before=(SELECT JSON_QUERY((SELECT * FROM dbo.SandboxExcelState FOR JSON PATH,INCLUDE_NULL_VALUES)) Settings,JSON_QUERY((SELECT * FROM dbo.SandboxExcelSyncJobs FOR JSON PATH,INCLUDE_NULL_VALUES)) Jobs,JSON_QUERY((SELECT p.Id,p.Sstid FROM dbo.Products p WHERE @Kind='ProductIdentifiers' AND p.Id IN(SELECT Id FROM OPENJSON(@Data,'$.Items') WITH(Id bigint)) ORDER BY p.Id FOR JSON PATH,INCLUDE_NULL_VALUES)) ProductIdentifiers FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
  IF @Kind IN('Import','Details')
  BEGIN
   DECLARE @context TABLE(Json nvarchar(max));INSERT @context EXEC dbo.ReadSandboxExcelContext @Digest=1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelCheckpoints WHERE ReceiptId=@Receipt AND Purpose='Import' AND StateHash=JSON_VALUE((SELECT Json FROM @context),'$.StateHash')) THROW 52801,N'Real matching-state restore-verified backup receipt required.',1;
   SELECT @backup=ManifestName,@manifest=ManifestHash FROM dbo.SandboxExcelCheckpoints WHERE ReceiptId=@Receipt;
  END;
  IF @Kind='TaxDefault'
  BEGIN
   DECLARE @identifier nvarchar(max)=JSON_VALUE(@Data,'$.Value');
   IF @identifier IS NULL OR DATALENGTH(@identifier)<>26 OR TRY_CONVERT(bigint,@identifier) IS NULL OR CONVERT(varbinary(max),@identifier)<>CONVERT(varbinary(max),RIGHT(REPLICATE(N'0',13)+CONVERT(nvarchar(30),TRY_CONVERT(bigint,@identifier)),13)) THROW 52801,N'Core-normalized 13 digit identifier required.',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
   UPDATE dbo.SandboxExcelState SET TaxIdentifier=@identifier WHERE Id=1;
  END
  ELSE IF @Kind='ProductIdentifiers'
  BEGIN
   SELECT Id,Original,Value INTO #ids FROM OPENJSON(@Data,'$.Items') WITH(Id bigint,Original nvarchar(max),Value nvarchar(max));
   IF NOT EXISTS(SELECT 1 FROM #ids) OR EXISTS(SELECT Id FROM #ids GROUP BY Id HAVING COUNT(*)>1) OR EXISTS(SELECT 1 FROM #ids i LEFT JOIN dbo.Products p ON p.Id=i.Id WHERE i.Id<=0 OR p.Id IS NULL OR i.Value IS NULL OR DATALENGTH(i.Value)<>26 OR TRY_CONVERT(bigint,i.Value) IS NULL OR CONVERT(varbinary(max),i.Value)<>CONVERT(varbinary(max),RIGHT(REPLICATE(N'0',13)+CONVERT(nvarchar(30),TRY_CONVERT(bigint,i.Value)),13))) THROW 52801,N'Valid distinct existing product identifiers required.',1;
   IF EXISTS(SELECT 1 FROM #ids i JOIN dbo.Products p ON p.Id=i.Id WHERE DATALENGTH(COALESCE(p.Sstid,N''))<>DATALENGTH(COALESCE(i.Original,N'')) OR CONVERT(varbinary(max),COALESCE(p.Sstid,N''))<>CONVERT(varbinary(max),COALESCE(i.Original,N''))) THROW 52803,N'Stale product identifier.',1;
   UPDATE p SET Sstid=i.Value FROM dbo.Products p JOIN #ids i ON i.Id=p.Id WHERE p.Sstid IS NULL OR DATALENGTH(p.Sstid)<>DATALENGTH(i.Value) OR CONVERT(varbinary(max),p.Sstid)<>CONVERT(varbinary(max),i.Value);
  END
  ELSE IF @Kind IN('Import','Details')
  BEGIN
   DECLARE @source varchar(64)=JSON_VALUE(@Data,'$.SourceSha256'),@name nvarchar(max)=JSON_VALUE(@Data,'$.SourceName'),@digest varchar(64)=JSON_VALUE(@Data,'$.Digest'),@batch bigint;
   IF @source IS NULL OR DATALENGTH(@source)<>64 OR @digest IS NULL OR DATALENGTH(@digest)<>64 OR @name IS NULL THROW 52801,N'Validated source digest required.',1;
   SELECT SourceRow,NumberKey,TRY_CONVERT(bigint,NumberKey) Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson,Detail,DetailComparable INTO #rows
   FROM OPENJSON(@Data,'$.Rows') WITH(SourceRow bigint,NumberKey nvarchar(max),Fingerprint varchar(64),Year bigint,Period bigint,InvoiceNumberOriginal nvarchar(max),Customer nvarchar(max),Status nvarchar(max),Contract nvarchar(max),Description nvarchar(max),DateText nvarchar(max),Net bigint,Tax bigint,Total bigint,Rate nvarchar(max),RawCellsJson nvarchar(max),Detail nvarchar(max) AS JSON,DetailComparable varchar(64));
   IF NOT EXISTS(SELECT 1 FROM #rows) OR EXISTS(SELECT Number FROM #rows GROUP BY Number HAVING COUNT(*)>1) OR EXISTS(SELECT SourceRow FROM #rows GROUP BY SourceRow HAVING COUNT(*)>1) OR EXISTS(SELECT 1 FROM #rows WHERE Number IS NULL OR Number<=0 OR SourceRow<=1 OR Fingerprint IS NULL OR DATALENGTH(Fingerprint)<>64 OR ISNULL(ISJSON(RawCellsJson,ARRAY),0)<>1) THROW 52801,N'Canonical unique validated rows required.',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.Invoices i ON dbo.ParseSandboxInvoiceNumber(i.InvoiceNumber)=r.Number) THROW 52801,N'Application number remains reserved even when cancelled.',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Fingerprint<>r.Fingerprint) THROW 52801,N'Historical conflict; never overwrite.',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.SandboxInvoiceNumbers n ON n.Number=r.Number LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests q WHERE q.Kind='Connect' AND JSON_VALUE(q.Payload,'$.Data.Sha256')=@source)) THROW 52801,N'Number already permanently reserved by an unverified other source.',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.ComparableSha256<>r.DetailComparable) THROW 52801,N'Existing detail differs; never overwrite.',1;
   IF @Kind='Details' AND EXISTS(SELECT 1 FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE r.Detail IS NOT NULL AND h.Id IS NULL) THROW 52801,N'Detail requires an existing identical summary.',1;
   IF @Kind='Import'
   BEGIN
    SELECT @batch=Id FROM dbo.HistoricalImportBatches WHERE SourceSha256=@source;
    IF @batch IS NULL
    BEGIN
     EXEC dbo.AllocateSandboxExcelId 'Batch',@batch OUTPUT;
     DECLARE @headers nvarchar(max),@validation nvarchar(max),@length bigint;
     SELECT @headers=HeadersJson,@validation=ValidationJson,@length=SourceLength FROM OPENJSON(@Data) WITH(HeadersJson nvarchar(max),ValidationJson nvarchar(max),SourceLength bigint);
     INSERT dbo.HistoricalImportBatches(Id,SourceSha256,SourceName,OriginalPath,SourceLength,SourceSheet,SummarySha256,ImportedAt,ImportedBy,Host,HeadersJson,ValidationJson,BackupPath,BackupManifestSha256,[RowCount],ImportedCount,SkippedCount)
     SELECT @batch,@source,@name,@name,@length,N'فاکتور کل',@digest,@At,@Actor,CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),@headers,@validation,@backup,@manifest,COUNT(*),SUM(CASE WHEN h.Id IS NULL THEN 1 ELSE 0 END),SUM(CASE WHEN h.Id IS NULL THEN 0 ELSE 1 END) FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number;
    END;
    DECLARE @number bigint,@summary bigint;
    DECLARE additions CURSOR LOCAL FAST_FORWARD FOR SELECT r.Number FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Id IS NULL ORDER BY r.SourceRow;
    OPEN additions;FETCH NEXT FROM additions INTO @number;
    WHILE @@FETCH_STATUS=0
    BEGIN
     EXEC dbo.AllocateSandboxExcelId 'Summary',@summary OUTPUT;
     INSERT dbo.HistoricalInvoiceSummaries(Id,BatchId,SourceRow,NumberKey,Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson)
      SELECT @summary,@batch,SourceRow,NumberKey,Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson FROM #rows WHERE Number=@number;
     IF NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@number) INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@number,NULL);SET @imported+=1;
     FETCH NEXT FROM additions INTO @number;
    END;
    CLOSE additions;DEALLOCATE additions;
   END;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalImportBatches b ON b.Id=h.BatchId LEFT JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.SummaryId IS NULL AND (b.SourceSha256<>@source OR TRY_CONVERT(bigint,JSON_VALUE(r.Detail,'$.SummaryRow')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(r.Detail,'$.Number')) IS NULL OR JSON_VALUE(r.Detail,'$.SheetName') IS NULL OR h.SourceRow<>TRY_CONVERT(bigint,JSON_VALUE(r.Detail,'$.SummaryRow')) OR r.Number<>TRY_CONVERT(bigint,JSON_VALUE(r.Detail,'$.Number')))) THROW 52801,N'Exact original source/row detail identity required.',1;
   IF EXISTS(SELECT 1 FROM #rows a JOIN #rows b ON a.SourceRow<b.SourceRow WHERE a.Detail IS NOT NULL AND b.Detail IS NOT NULL AND DATALENGTH(JSON_VALUE(a.Detail,'$.SheetName'))=DATALENGTH(JSON_VALUE(b.Detail,'$.SheetName')) AND CONVERT(varbinary(max),JSON_VALUE(a.Detail,'$.SheetName'))=CONVERT(varbinary(max),JSON_VALUE(b.Detail,'$.SheetName'))) THROW 52801,N'Duplicate full-value source sheet name.',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalInvoiceDetails d ON d.SourceSha256=@source AND d.SummaryId<>h.Id WHERE r.Detail IS NOT NULL AND DATALENGTH(d.SheetName)=DATALENGTH(JSON_VALUE(r.Detail,'$.SheetName')) AND CONVERT(varbinary(max),d.SheetName)=CONVERT(varbinary(max),JSON_VALUE(r.Detail,'$.SheetName'))) THROW 52801,N'Source sheet already belongs to another historical record.',1;
   INSERT dbo.HistoricalInvoiceDetails(SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ComparableSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256)
    SELECT h.Id,@source,JSON_VALUE(r.Detail,'$.SheetName'),1,r.Detail,CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varchar(max),r.Detail COLLATE Latin1_General_100_BIN2_UTF8)),2),r.DetailComparable,@At,@Actor,CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),@backup,@manifest FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number LEFT JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.SummaryId IS NULL;
   SET @detailCount=@@ROWCOUNT;SET @skipped=(SELECT COUNT(*) FROM #rows)-@imported;
  END
  ELSE IF @Kind='TaxStatus'
  BEGIN
   DECLARE @recordKind nvarchar(12)=JSON_VALUE(@Data,'$.Kind'),@record bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,'$.Id')),@originalStatus nvarchar(max),@newStatus nvarchar(max),@actualStatus nvarchar(max),@ever bigint=0,@reserved bigint;
   SELECT @originalStatus=Original,@newStatus=Status FROM OPENJSON(@Data) WITH(Original nvarchar(max),Status nvarchar(max));
   IF ISNULL(JSON_VALUE(@Data,'$.Confirmed'),'false')<>'true' OR @record IS NULL OR @record<=0 OR @recordKind IS NULL OR NOT((DATALENGTH(@recordKind)=DATALENGTH(N'Application') AND CONVERT(varbinary(max),@recordKind)=CONVERT(varbinary(max),N'Application')) OR (DATALENGTH(@recordKind)=DATALENGTH(N'Historical') AND CONVERT(varbinary(max),@recordKind)=CONVERT(varbinary(max),N'Historical'))) OR @newStatus IS NULL OR NOT((DATALENGTH(@newStatus)=DATALENGTH(N'اعلام شده') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N'اعلام شده')) OR (DATALENGTH(@newStatus)=DATALENGTH(N'اعلام نشده') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N'اعلام نشده'))) THROW 52801,N'Explicit valid manual reporting status required.',1;
   IF @recordKind=N'Historical'
   BEGIN
    SELECT @actualStatus=Status,@reserved=Number FROM dbo.HistoricalInvoiceSummaries WHERE Id=@record;
    IF @actualStatus IS NULL OR (DATALENGTH(@actualStatus)=DATALENGTH(N'باطل شده') AND CONVERT(varbinary(max),@actualStatus)=CONVERT(varbinary(max),N'باطل شده')) OR EXISTS(SELECT 1 FROM dbo.Invoices WHERE dbo.ParseSandboxInvoiceNumber(InvoiceNumber)=@reserved) THROW 52801,N'Cancelled/duplicate historical record cannot change.',1;
   END
   ELSE
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@record AND Status='Issued') THROW 52801,N'Only valid issued application invoices may change reporting status.',1;
    SELECT @reserved=dbo.ParseSandboxInvoiceNumber(InvoiceNumber) FROM dbo.Invoices WHERE Id=@record;
    IF EXISTS(SELECT 1 FROM dbo.HistoricalInvoiceSummaries WHERE Number=@reserved) OR (SELECT COUNT(*) FROM dbo.Invoices WHERE dbo.ParseSandboxInvoiceNumber(InvoiceNumber)=@reserved)>1 THROW 52801,N'Duplicate number; reporting blocked.',1;
    SET @actualStatus=N'';
   END;
   SET @ever=CASE WHEN DATALENGTH(@actualStatus)=DATALENGTH(N'اعلام شده') AND CONVERT(varbinary(max),@actualStatus)=CONVERT(varbinary(max),N'اعلام شده') THEN 1 ELSE 0 END;
   SELECT @actualStatus=Status,@ever=CASE WHEN EverReported=1 THEN 1 ELSE @ever END FROM dbo.InvoiceReportingStates WHERE Kind=@recordKind AND RecordId=@record;
   IF @originalStatus IS NULL OR DATALENGTH(@actualStatus)<>DATALENGTH(@originalStatus) OR CONVERT(varbinary(max),@actualStatus)<>CONVERT(varbinary(max),@originalStatus) THROW 52803,N'Stale reporting status.',1;
   IF DATALENGTH(@newStatus)=DATALENGTH(N'اعلام شده') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N'اعلام شده') SET @ever=1;
   IF EXISTS(SELECT 1 FROM dbo.InvoiceReportingStates WHERE Kind=@recordKind AND RecordId=@record) UPDATE dbo.InvoiceReportingStates SET Status=@newStatus,EverReported=@ever,Revision=Revision+1 WHERE Kind=@recordKind AND RecordId=@record;
   ELSE INSERT dbo.InvoiceReportingStates(Kind,RecordId,Status,EverReported,Revision) VALUES(@recordKind,@record,@newStatus,@ever,0);
  END
  ELSE IF @Kind='Connect'
  BEGIN
   DECLARE @path nvarchar(max)=JSON_VALUE(@Data,'$.WorkbookPath'),@hash varchar(64)=JSON_VALUE(@Data,'$.WorkbookHash');
   IF @path IS NULL OR DATALENGTH(@path)=0 OR @hash IS NULL OR DATALENGTH(@hash)<>64 OR JSON_VALUE(@Payload,'$.Data.Sha256') IS NULL OR @hash<>JSON_VALUE(@Payload,'$.Data.Sha256') OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs j JOIN dbo.Invoices i ON i.Id=j.InvoiceId WHERE j.Status<>'Completed' AND(i.Status='Issued' OR j.OutputHash IS NOT NULL)) THROW 52801,N'Validated TEST workbook and completed pending jobs required.',1;
   IF EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE DATALENGTH(WorkbookPath)=DATALENGTH(@path) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@path) AND WorkbookHash<>@hash) THROW 52801,N'Existing workbook changed externally.',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
   UPDATE dbo.SandboxExcelState SET WorkbookPath=@path,WorkbookHash=@hash WHERE Id=1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@Data,'$.Numbers') WITH(Number bigint '$') WHERE Number IS NULL OR Number<=0) THROW 52801,N'Workbook reservations invalid.',1;
   INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) SELECT DISTINCT j.Number,NULL FROM OPENJSON(@Data,'$.Numbers') WITH(Number bigint '$') j WHERE NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.Number=j.Number);
  END
  ELSE IF @Kind IN('SyncPrepare','SyncComplete','SyncFail')
  BEGIN
   DECLARE @id bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,'$.InvoiceId')),@version bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,'$.Revision')),@target nvarchar(max)=JSON_VALUE(@Data,'$.WorkbookPath'),@base varchar(64)=JSON_VALUE(@Data,'$.BaseHash'),@output varchar(64)=JSON_VALUE(@Data,'$.OutputHash');
   IF @Kind='SyncPrepare' AND NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@id AND Revision=@version AND Status='Issued' AND RequiresRevisedOutput=0) THROW 52803,N'Only current issued unrevised snapshot may synchronize.',1;
   IF @Kind<>'SyncPrepare' AND NOT EXISTS(SELECT 1 FROM dbo.Invoices i JOIN dbo.SandboxExcelSyncJobs j ON j.InvoiceId=i.Id WHERE i.Id=@id AND i.Status IN('Issued','Cancelled') AND i.RequiresRevisedOutput=0 AND DATALENGTH(i.InvoiceNumber)=DATALENGTH(JSON_VALUE(j.SnapshotJson,'$.InvoiceNumber')) AND CONVERT(varbinary(max),i.InvoiceNumber)=CONVERT(varbinary(max),JSON_VALUE(j.SnapshotJson,'$.InvoiceNumber'))) THROW 52803,N'Prepared immutable source no longer matches; nothing overwritten.',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1 AND DATALENGTH(WorkbookPath)=DATALENGTH(@target) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@target)) THROW 52803,N'Connection changed.',1;
   IF @Kind='SyncPrepare'
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE WorkbookHash=@base) OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId<>@id AND Status<>'Completed' AND OutputHash IS NOT NULL) OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id AND (Status='Completed' OR OutputHash IS NOT NULL)) THROW 52803,N'Recover existing prepared job first.',1;
    DECLARE @snapshot nvarchar(max)=(SELECT SnapshotJson FROM OPENJSON(@Data) WITH(SnapshotJson nvarchar(max)));
    IF @snapshot IS NULL OR ISJSON(@snapshot,OBJECT)<>1 OR TRY_CONVERT(bigint,JSON_VALUE(@snapshot,'$.Id'))<>@id OR TRY_CONVERT(bigint,JSON_VALUE(@snapshot,'$.Revision'))<>@version THROW 52801,N'Exact prepared snapshot required.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id) INSERT dbo.SandboxExcelSyncJobs(InvoiceId,Revision,SnapshotHash,SnapshotJson,WorkbookPath,Status,Error,UpdatedAt) VALUES(@id,@version,JSON_VALUE(@Data,'$.SnapshotHash'),@snapshot,@target,'Pending',N'',@At);
    UPDATE dbo.SandboxExcelSyncJobs SET Revision=@version,SnapshotHash=JSON_VALUE(@Data,'$.SnapshotHash'),SnapshotJson=@snapshot,Status='Pending',Error=N'',UpdatedAt=@At,BaseHash=@base,OutputHash=@output,TemporaryPath=JSON_VALUE(@Data,'$.TemporaryPath'),BackupPath=JSON_VALUE(@Data,'$.BackupPath'),RetiredPath=JSON_VALUE(@Data,'$.RetiredPath') WHERE InvoiceId=@id;
   END
   ELSE
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id AND Revision=@version AND BaseHash=@base AND OutputHash=@output AND DATALENGTH(WorkbookPath)=DATALENGTH(@target) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@target)) THROW 52803,N'Prepared evidence mismatch.',1;
    UPDATE dbo.SandboxExcelSyncJobs SET Status=CASE WHEN @Kind='SyncComplete' THEN 'Completed' ELSE 'Failed' END,Error=CASE WHEN @Kind='SyncComplete' THEN N'' ELSE COALESCE(JSON_VALUE(@Data,'$.Error'),N'') END,UpdatedAt=@At WHERE InvoiceId=@id;
    IF @Kind='SyncComplete' UPDATE dbo.SandboxExcelState SET WorkbookHash=@output WHERE Id=1;
   END;
  END
  ELSE THROW 52801,N'Unknown Excel operation.',1;
  IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
  UPDATE dbo.SandboxExcelState SET Revision=@revision+1 WHERE Id=1;
  DECLARE @audit bigint,@response nvarchar(max)=(SELECT CONVERT(nvarchar(30),@revision+1) Revision,@imported Imported,@skipped Skipped,@detailCount DetailCount,N'عملیات Excel ثبت شد؛ سوابق و شماره‌های گذشته حفظ شدند و شمارندهٔ صدور تغییر نکرد.' Message FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
  EXEC dbo.AllocateSandboxPersistenceId N'AuditLogs',@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt) VALUES(@audit,N'Excel',CONVERT(nvarchar(36),@Key),CONCAT(N'Excel',@Kind),@Actor,@Payload,@At);
  INSERT dbo.SandboxExcelRequests(RequestId,Revision,Kind,Actor,Payload,ResponseJson,BeforeJson,AuditId,CreatedAt) VALUES(@Key,@revision+1,@Kind,@Actor,@Payload,@response,@before,@audit,@At);
  SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
CREATE PROCEDURE dbo.CommitSandboxIssueWithExcel
 @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max),@Id bigint,@Revision bigint,@OldNext bigint,@Next bigint,@Number bigint,@NumberText nvarchar(max),
 @ResponseJson nvarchar(max),@Snapshot nvarchar(max),@BankId bigint=NULL,@Totals nvarchar(max),@At nvarchar(max),@WorkbookHash varchar(64)=NULL
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  DECLARE @path nvarchar(max),@hash varchar(64);SELECT @path=WorkbookPath,@hash=WorkbookHash FROM dbo.SandboxExcelState WHERE Id=1;
  IF @path IS NOT NULL AND (@WorkbookHash IS NULL OR @WorkbookHash<>@hash OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE Status<>'Completed' AND OutputHash IS NOT NULL)) THROW 52801,N'TEST workbook proof/recovery required before consuming a number.',1;
  IF @path IS NOT NULL
  BEGIN
   DECLARE @verifiedLock int;EXEC @verifiedLock=sys.sp_getapplock @Resource=N'Tandis.ExcelIssueVerified.v1',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@DbPrincipal=N'public',@LockTimeout=5000;
   IF @verifiedLock<0 THROW 52801,N'Excel issue verification lock unavailable; no number consumed.',1;
  END;
  EXEC dbo.CommitSandboxIssue @RequestId=@RequestId,@Actor=@Actor,@RequestJson=@RequestJson,@Id=@Id,@Revision=@Revision,@OldNext=@OldNext,@Next=@Next,@Number=@Number,@NumberText=@NumberText,@ResponseJson=@ResponseJson,@Snapshot=@Snapshot,@BankId=@BankId,@Totals=@Totals,@At=@At;
  IF @path IS NOT NULL
  BEGIN
   IF EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@Id) THROW 52801,N'Duplicate Excel queue.',1;
   INSERT dbo.SandboxExcelSyncJobs(InvoiceId,Revision,SnapshotHash,SnapshotJson,WorkbookPath,Status,Error,UpdatedAt)
    SELECT @Id,Revision,CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varchar(max),@ResponseJson COLLATE Latin1_General_100_BIN2_UTF8)),2),@ResponseJson,@path,'Pending',N'',@At FROM dbo.Invoices WHERE Id=@Id;
  END;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;
GO
-- No writer/provisioner for backup receipts is granted. Trusted operator/service only.
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxExcelState TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxExcelCheckpoints TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxExcelRequests TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.HistoricalImportBatches TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.HistoricalInvoiceSummaries TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.HistoricalInvoiceDetails TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxExcelSyncJobs TO TandisSandboxDraftApplication;
DENY EXECUTE ON OBJECT::dbo.AllocateSandboxExcelId TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxExcelContext TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxExcelRequest TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.CommitSandboxExcel TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.CommitSandboxIssueWithExcel TO TandisSandboxDraftApplication;
COMMIT TRANSACTION;
