-- Version028 module-only correction. No rows, permissions, parser or timeout changes.
SET NOCOUNT ON; SET XACT_ABORT ON; SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;
BEGIN TRY
 BEGIN TRANSACTION;
 IF DB_NAME()<>N'TandisWeb_Sandbox' OR SERVERPROPERTY('InstanceName')<>N'TANDIS_TEST'
  THROW 52928,N'Exact sandbox target required.',1;
 DECLARE @gate bigint;EXEC dbo.OpenSandboxDraftTransaction @Allocate=0,@Id=@gate OUTPUT;
 IF NOT EXISTS(SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID(N'dbo.CommitSandboxExcel') AND execute_as_principal_id=-2 AND uses_ansi_nulls=1 AND uses_quoted_identifier=1)
  OR EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxExcel'))
  THROW 52928,N'Unexpected procedure security.',1;
 DECLARE @definition nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxExcel'));
 IF @definition IS NULL OR HASHBYTES('SHA2_256',REPLACE(TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM @definition),NCHAR(13),N''))<>0x72D8054591D6AAE82191DBC7C85ECE5C57D113C4B83790513D0C5881979B7EF0
  THROW 52928,N'Exact predecessor required; no adoption or retry.',1;
 SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state INTO #Permissions028 FROM sys.database_permissions WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxExcel');
 EXEC sys.sp_executesql N'ALTER PROCEDURE dbo.CommitSandboxExcel @Key uniqueidentifier,@Actor nvarchar(max),@Payload nvarchar(max),@Kind varchar(24),@OriginalRevision bigint,@Data nvarchar(max),@Receipt uniqueidentifier=NULL,@At nvarchar(max),@ImportSourceSheet nvarchar(max)=NULL WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  EXEC dbo.AssertSandboxLifecycle;
  -- Optional v2 argument makes an old installed 016 reject a new-contract call before any write.
  IF @ImportSourceSheet IS NULL AND JSON_VALUE(@Data,''$.SourceSheet'') IS NOT NULL THROW 52801,N''Historical summary worksheet contract argument required.'',1;
  IF @ImportSourceSheet IS NOT NULL AND (
   @Kind<>''Import'' OR DATALENGTH(@ImportSourceSheet)=0 OR DATALENGTH(@ImportSourceSheet)>62
   OR JSON_VALUE(@Data,''$.SourceSheet'') IS NULL
   OR DATALENGTH(@ImportSourceSheet)<>DATALENGTH(JSON_VALUE(@Data,''$.SourceSheet''))
   OR CONVERT(varbinary(max),@ImportSourceSheet)<>CONVERT(varbinary(max),JSON_VALUE(@Data,''$.SourceSheet''))
   OR EXISTS(SELECT 1 FROM OPENJSON(@Data,''$.Rows'') WHERE JSON_QUERY(value,''$.Detail'') IS NOT NULL))
   THROW 52801,N''Validated summary-only actual worksheet evidence required.'',1;
  IF @Key IS NULL OR @Key=''00000000-0000-0000-0000-000000000000'' OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR ISNULL(ISJSON(@Payload,OBJECT),0)<>1 OR ISNULL(ISJSON(@Data,OBJECT),0)<>1 OR TRY_CONVERT(datetimeoffset,@At) IS NULL THROW 52801,N''Complete canonical server request required.'',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests WHERE RequestId=@Key) THROW 52802,N''Replay before commit.'',1;
  DECLARE @revision bigint=COALESCE((SELECT Revision FROM dbo.SandboxExcelState WHERE Id=1),0),@imported int=0,@skipped int=0,@detailCount int=0,@before nvarchar(max),@backup nvarchar(max),@manifest varchar(64);
  IF @OriginalRevision IS NULL OR @revision<>@OriginalRevision OR @OriginalRevision<0 OR @revision=9223372036854775807 THROW 52803,N''Stale Excel revision.'',1;
  DECLARE @requestKind varchar(24)=JSON_VALUE(@Payload,''$.Kind'');
  IF @requestKind IS NULL OR (@Kind NOT IN(''SyncPrepare'',''SyncComplete'',''SyncFail'') AND @requestKind COLLATE Latin1_General_100_BIN2<>@Kind) OR (@Kind IN(''SyncPrepare'',''SyncComplete'',''SyncFail'') AND @requestKind NOT IN(''Synchronize'',''Recover'')) OR (@Kind<>''SyncComplete'' AND (TRY_CONVERT(bigint,JSON_VALUE(@Payload,''$.OriginalRevision'')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(@Payload,''$.OriginalRevision''))<>@OriginalRevision)) THROW 52801,N''Canonical operation mismatch.'',1;
  IF @Kind IN(''TaxDefault'',''ProductIdentifiers'',''Import'',''Details'',''TaxStatus'') AND (JSON_QUERY(@Payload,''$.Data'') IS NULL OR DATALENGTH(JSON_QUERY(@Payload,''$.Data''))<>DATALENGTH(@Data) OR CONVERT(varbinary(max),JSON_QUERY(@Payload,''$.Data''))<>CONVERT(varbinary(max),@Data)) THROW 52801,N''Canonical payload/data mismatch.'',1;
  SET @before=(SELECT JSON_QUERY((SELECT * FROM dbo.SandboxExcelState FOR JSON PATH,INCLUDE_NULL_VALUES)) Settings,JSON_QUERY((SELECT * FROM dbo.SandboxExcelSyncJobs FOR JSON PATH,INCLUDE_NULL_VALUES)) Jobs,JSON_QUERY((SELECT p.Id,p.Sstid FROM dbo.Products p WHERE @Kind=''ProductIdentifiers'' AND p.Id IN(SELECT Id FROM OPENJSON(@Data,''$.Items'') WITH(Id bigint)) ORDER BY p.Id FOR JSON PATH,INCLUDE_NULL_VALUES)) ProductIdentifiers FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
  IF @Kind IN(''Import'',''Details'')
  BEGIN
   DECLARE @context TABLE(Json nvarchar(max));INSERT @context EXEC dbo.ReadSandboxExcelContext @Digest=1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelCheckpoints WHERE ReceiptId=@Receipt AND Purpose=''Import'' AND StateHash=JSON_VALUE((SELECT Json FROM @context),''$.StateHash'')) THROW 52801,N''Real matching-state restore-verified backup receipt required.'',1;
   SELECT @backup=ManifestName,@manifest=ManifestHash FROM dbo.SandboxExcelCheckpoints WHERE ReceiptId=@Receipt;
  END;
  IF @Kind=''TaxDefault''
  BEGIN
   DECLARE @identifier nvarchar(max)=JSON_VALUE(@Data,''$.Value'');
   IF @identifier IS NULL OR DATALENGTH(@identifier)<>26 OR TRY_CONVERT(bigint,@identifier) IS NULL OR CONVERT(varbinary(max),@identifier)<>CONVERT(varbinary(max),RIGHT(REPLICATE(N''0'',13)+CONVERT(nvarchar(30),TRY_CONVERT(bigint,@identifier)),13)) THROW 52801,N''Core-normalized 13 digit identifier required.'',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
   UPDATE dbo.SandboxExcelState SET TaxIdentifier=@identifier WHERE Id=1;
  END
  ELSE IF @Kind=''ProductIdentifiers''
  BEGIN
   SELECT Id,Original,Value INTO #ids FROM OPENJSON(@Data,''$.Items'') WITH(Id bigint,Original nvarchar(max),Value nvarchar(max));
   IF NOT EXISTS(SELECT 1 FROM #ids) OR EXISTS(SELECT Id FROM #ids GROUP BY Id HAVING COUNT(*)>1) OR EXISTS(SELECT 1 FROM #ids i LEFT JOIN dbo.Products p ON p.Id=i.Id WHERE i.Id<=0 OR p.Id IS NULL OR i.Value IS NULL OR DATALENGTH(i.Value)<>26 OR TRY_CONVERT(bigint,i.Value) IS NULL OR CONVERT(varbinary(max),i.Value)<>CONVERT(varbinary(max),RIGHT(REPLICATE(N''0'',13)+CONVERT(nvarchar(30),TRY_CONVERT(bigint,i.Value)),13))) THROW 52801,N''Valid distinct existing product identifiers required.'',1;
   IF EXISTS(SELECT 1 FROM #ids i JOIN dbo.Products p ON p.Id=i.Id WHERE DATALENGTH(COALESCE(p.Sstid,N''''))<>DATALENGTH(COALESCE(i.Original,N'''')) OR CONVERT(varbinary(max),COALESCE(p.Sstid,N''''))<>CONVERT(varbinary(max),COALESCE(i.Original,N''''))) THROW 52803,N''Stale product identifier.'',1;
   UPDATE p SET Sstid=i.Value FROM dbo.Products p JOIN #ids i ON i.Id=p.Id WHERE p.Sstid IS NULL OR DATALENGTH(p.Sstid)<>DATALENGTH(i.Value) OR CONVERT(varbinary(max),p.Sstid)<>CONVERT(varbinary(max),i.Value);
  END
  ELSE IF @Kind IN(''Import'',''Details'')
  BEGIN
   DECLARE @source varchar(64)=JSON_VALUE(@Data,''$.SourceSha256''),@name nvarchar(max)=JSON_VALUE(@Data,''$.SourceName''),@digest varchar(64)=JSON_VALUE(@Data,''$.Digest''),@batch bigint;
   IF @source IS NULL OR DATALENGTH(@source)<>64 OR @digest IS NULL OR DATALENGTH(@digest)<>64 OR @name IS NULL THROW 52801,N''Validated source digest required.'',1;
   SELECT SourceRow,NumberKey,TRY_CONVERT(bigint,NumberKey) Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson,Detail,DetailComparable INTO #rows
   FROM OPENJSON(@Data,''$.Rows'') WITH(SourceRow bigint,NumberKey nvarchar(max),Fingerprint varchar(64),Year bigint,Period bigint,InvoiceNumberOriginal nvarchar(max),Customer nvarchar(max),Status nvarchar(max),Contract nvarchar(max),Description nvarchar(max),DateText nvarchar(max),Net bigint,Tax bigint,Total bigint,Rate nvarchar(max),RawCellsJson nvarchar(max),Detail nvarchar(max) AS JSON,DetailComparable varchar(64));
   IF NOT EXISTS(SELECT 1 FROM #rows) OR EXISTS(SELECT Number FROM #rows GROUP BY Number HAVING COUNT(*)>1) OR EXISTS(SELECT SourceRow FROM #rows GROUP BY SourceRow HAVING COUNT(*)>1) OR EXISTS(SELECT 1 FROM #rows WHERE Number IS NULL OR Number<=0 OR SourceRow<=1 OR Fingerprint IS NULL OR DATALENGTH(Fingerprint)<>64 OR ISNULL(ISJSON(RawCellsJson,ARRAY),0)<>1) THROW 52801,N''Canonical unique validated rows required.'',1;
   -- RecoveryFinalizedImportGuard027: no connection-source exception may consume a finalized reservation.
   IF EXISTS(SELECT 1 FROM #rows r WHERE EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.Number=r.Number) OR EXISTS(SELECT 1 FROM dbo.RecoveryReservations n WHERE n.Number=r.Number AND n.Kind IN(''Missing'',''Present'')))
    THROW 52801,N''Finalized invoice number remains reserved; use the existing reconstruction workflow for missing invoices.'',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.RecoveryReservations n ON n.Number=r.Number LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE n.Kind=''Historical'' AND h.Id IS NULL)
    THROW 52801,N''Historical reservation ownership is ambiguous; no source exception is allowed.'',1;
   SELECT dbo.ParseSandboxInvoiceNumber(i.InvoiceNumber) AS Number INTO #importApplicationNumbers FROM dbo.Invoices i;
   IF EXISTS(SELECT 1 FROM #rows r JOIN #importApplicationNumbers i ON i.Number=r.Number) THROW 52801,N''Application number remains reserved even when cancelled.'',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Fingerprint<>r.Fingerprint) THROW 52801,N''Historical conflict; never overwrite.'',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.SandboxInvoiceNumbers n ON n.Number=r.Number LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelRequests q WHERE q.Kind=''Connect'' AND JSON_VALUE(q.Payload,''$.Data.Sha256'')=@source)) THROW 52801,N''Number already permanently reserved by an unverified other source.'',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.ComparableSha256<>r.DetailComparable) THROW 52801,N''Existing detail differs; never overwrite.'',1;
   IF @Kind=''Details'' AND EXISTS(SELECT 1 FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE r.Detail IS NOT NULL AND h.Id IS NULL) THROW 52801,N''Detail requires an existing identical summary.'',1;
   IF @Kind=''Import''
   BEGIN
    SELECT @batch=Id FROM dbo.HistoricalImportBatches WHERE SourceSha256=@source;
    IF @batch IS NULL
    BEGIN
     EXEC dbo.AllocateSandboxExcelId ''Batch'',@batch OUTPUT;
     DECLARE @headers nvarchar(max),@validation nvarchar(max),@length bigint;
     SELECT @headers=HeadersJson,@validation=ValidationJson,@length=SourceLength FROM OPENJSON(@Data) WITH(HeadersJson nvarchar(max),ValidationJson nvarchar(max),SourceLength bigint);
     INSERT dbo.HistoricalImportBatches(Id,SourceSha256,SourceName,OriginalPath,SourceLength,SourceSheet,SummarySha256,ImportedAt,ImportedBy,Host,HeadersJson,ValidationJson,BackupPath,BackupManifestSha256,[RowCount],ImportedCount,SkippedCount)
     SELECT @batch,@source,@name,@name,@length,COALESCE(@ImportSourceSheet,N''فاکتور کل''),@digest,@At,@Actor,CONVERT(nvarchar(128),SERVERPROPERTY(''MachineName'')),@headers,@validation,@backup,@manifest,COUNT(*),SUM(CASE WHEN h.Id IS NULL THEN 1 ELSE 0 END),SUM(CASE WHEN h.Id IS NULL THEN 0 ELSE 1 END) FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number;
    END;
    DECLARE @number bigint,@summary bigint;
    DECLARE additions CURSOR LOCAL FAST_FORWARD FOR SELECT r.Number FROM #rows r LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number WHERE h.Id IS NULL ORDER BY r.SourceRow;
    OPEN additions;FETCH NEXT FROM additions INTO @number;
    WHILE @@FETCH_STATUS=0
    BEGIN
     EXEC dbo.AllocateSandboxExcelId ''Summary'',@summary OUTPUT;
     INSERT dbo.HistoricalInvoiceSummaries(Id,BatchId,SourceRow,NumberKey,Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson)
      SELECT @summary,@batch,SourceRow,NumberKey,Number,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson FROM #rows WHERE Number=@number;
     IF NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@number) INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@number,NULL);SET @imported+=1;
     FETCH NEXT FROM additions INTO @number;
    END;
    CLOSE additions;DEALLOCATE additions;
   END;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalImportBatches b ON b.Id=h.BatchId LEFT JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.SummaryId IS NULL AND (b.SourceSha256<>@source OR TRY_CONVERT(bigint,JSON_VALUE(r.Detail,''$.SummaryRow'')) IS NULL OR TRY_CONVERT(bigint,JSON_VALUE(r.Detail,''$.Number'')) IS NULL OR JSON_VALUE(r.Detail,''$.SheetName'') IS NULL OR h.SourceRow<>TRY_CONVERT(bigint,JSON_VALUE(r.Detail,''$.SummaryRow'')) OR r.Number<>TRY_CONVERT(bigint,JSON_VALUE(r.Detail,''$.Number'')))) THROW 52801,N''Exact original source/row detail identity required.'',1;
   IF EXISTS(SELECT 1 FROM #rows a JOIN #rows b ON a.SourceRow<b.SourceRow WHERE a.Detail IS NOT NULL AND b.Detail IS NOT NULL AND DATALENGTH(JSON_VALUE(a.Detail,''$.SheetName''))=DATALENGTH(JSON_VALUE(b.Detail,''$.SheetName'')) AND CONVERT(varbinary(max),JSON_VALUE(a.Detail,''$.SheetName''))=CONVERT(varbinary(max),JSON_VALUE(b.Detail,''$.SheetName''))) THROW 52801,N''Duplicate full-value source sheet name.'',1;
   IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number JOIN dbo.HistoricalInvoiceDetails d ON d.SourceSha256=@source AND d.SummaryId<>h.Id WHERE r.Detail IS NOT NULL AND DATALENGTH(d.SheetName)=DATALENGTH(JSON_VALUE(r.Detail,''$.SheetName'')) AND CONVERT(varbinary(max),d.SheetName)=CONVERT(varbinary(max),JSON_VALUE(r.Detail,''$.SheetName''))) THROW 52801,N''Source sheet already belongs to another historical record.'',1;
   INSERT dbo.HistoricalInvoiceDetails(SummaryId,SourceSha256,SheetName,ParserVersion,SnapshotJson,PayloadSha256,ComparableSha256,ImportedAt,ImportedBy,Host,BackupPath,BackupManifestSha256)
    SELECT h.Id,@source,JSON_VALUE(r.Detail,''$.SheetName''),1,r.Detail,CONVERT(varchar(64),HASHBYTES(''SHA2_256'',CONVERT(varchar(max),r.Detail COLLATE Latin1_General_100_BIN2_UTF8)),2),r.DetailComparable,@At,@Actor,CONVERT(nvarchar(128),SERVERPROPERTY(''MachineName'')),@backup,@manifest FROM #rows r JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=r.Number LEFT JOIN dbo.HistoricalInvoiceDetails d ON d.SummaryId=h.Id WHERE r.Detail IS NOT NULL AND d.SummaryId IS NULL;
   SET @detailCount=@@ROWCOUNT;SET @skipped=(SELECT COUNT(*) FROM #rows)-@imported;
  END
  ELSE IF @Kind=''TaxStatus''
  BEGIN
   DECLARE @recordKind nvarchar(12)=JSON_VALUE(@Data,''$.Kind''),@record bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,''$.Id'')),@originalStatus nvarchar(max),@newStatus nvarchar(max),@actualStatus nvarchar(max),@ever bigint=0,@reserved bigint;
   SELECT @originalStatus=Original,@newStatus=Status FROM OPENJSON(@Data) WITH(Original nvarchar(max),Status nvarchar(max));
   IF ISNULL(JSON_VALUE(@Data,''$.Confirmed''),''false'')<>''true'' OR @record IS NULL OR @record<=0 OR @recordKind IS NULL OR NOT((DATALENGTH(@recordKind)=DATALENGTH(N''Application'') AND CONVERT(varbinary(max),@recordKind)=CONVERT(varbinary(max),N''Application'')) OR (DATALENGTH(@recordKind)=DATALENGTH(N''Historical'') AND CONVERT(varbinary(max),@recordKind)=CONVERT(varbinary(max),N''Historical''))) OR @newStatus IS NULL OR NOT((DATALENGTH(@newStatus)=DATALENGTH(N''اعلام شده'') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N''اعلام شده'')) OR (DATALENGTH(@newStatus)=DATALENGTH(N''اعلام نشده'') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N''اعلام نشده''))) THROW 52801,N''Explicit valid manual reporting status required.'',1;
   IF @recordKind=N''Historical''
   BEGIN
    SELECT @actualStatus=Status,@reserved=Number FROM dbo.HistoricalInvoiceSummaries WHERE Id=@record;
    IF @actualStatus IS NULL OR (DATALENGTH(@actualStatus)=DATALENGTH(N''باطل شده'') AND CONVERT(varbinary(max),@actualStatus)=CONVERT(varbinary(max),N''باطل شده'')) OR EXISTS(SELECT 1 FROM dbo.Invoices WHERE dbo.ParseSandboxInvoiceNumber(InvoiceNumber)=@reserved) THROW 52801,N''Cancelled/duplicate historical record cannot change.'',1;
   END
   ELSE
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@record AND Status=''Issued'') THROW 52801,N''Only valid issued application invoices may change reporting status.'',1;
    SELECT @reserved=dbo.ParseSandboxInvoiceNumber(InvoiceNumber) FROM dbo.Invoices WHERE Id=@record;
    IF EXISTS(SELECT 1 FROM dbo.HistoricalInvoiceSummaries WHERE Number=@reserved) OR (SELECT COUNT(*) FROM dbo.Invoices WHERE dbo.ParseSandboxInvoiceNumber(InvoiceNumber)=@reserved)>1 THROW 52801,N''Duplicate number; reporting blocked.'',1;
    SET @actualStatus=N'''';
   END;
   SET @ever=CASE WHEN DATALENGTH(@actualStatus)=DATALENGTH(N''اعلام شده'') AND CONVERT(varbinary(max),@actualStatus)=CONVERT(varbinary(max),N''اعلام شده'') THEN 1 ELSE 0 END;
   SELECT @actualStatus=Status,@ever=CASE WHEN EverReported=1 THEN 1 ELSE @ever END FROM dbo.InvoiceReportingStates WHERE Kind=@recordKind AND RecordId=@record;
   IF @originalStatus IS NULL OR DATALENGTH(@actualStatus)<>DATALENGTH(@originalStatus) OR CONVERT(varbinary(max),@actualStatus)<>CONVERT(varbinary(max),@originalStatus) THROW 52803,N''Stale reporting status.'',1;
   IF DATALENGTH(@newStatus)=DATALENGTH(N''اعلام شده'') AND CONVERT(varbinary(max),@newStatus)=CONVERT(varbinary(max),N''اعلام شده'') SET @ever=1;
   IF EXISTS(SELECT 1 FROM dbo.InvoiceReportingStates WHERE Kind=@recordKind AND RecordId=@record) UPDATE dbo.InvoiceReportingStates SET Status=@newStatus,EverReported=@ever,Revision=Revision+1 WHERE Kind=@recordKind AND RecordId=@record;
   ELSE INSERT dbo.InvoiceReportingStates(Kind,RecordId,Status,EverReported,Revision) VALUES(@recordKind,@record,@newStatus,@ever,0);
  END
  ELSE IF @Kind=''Connect''
  BEGIN
   DECLARE @path nvarchar(max)=JSON_VALUE(@Data,''$.WorkbookPath''),@hash varchar(64)=JSON_VALUE(@Data,''$.WorkbookHash'');
   IF @path IS NULL OR DATALENGTH(@path)=0 OR @hash IS NULL OR DATALENGTH(@hash)<>64 OR JSON_VALUE(@Payload,''$.Data.Sha256'') IS NULL OR @hash<>JSON_VALUE(@Payload,''$.Data.Sha256'') OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs j JOIN dbo.Invoices i ON i.Id=j.InvoiceId WHERE j.Status<>''Completed'' AND(i.Status=''Issued'' OR j.OutputHash IS NOT NULL)) THROW 52801,N''Validated TEST workbook and completed pending jobs required.'',1;
   IF EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE DATALENGTH(WorkbookPath)=DATALENGTH(@path) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@path) AND WorkbookHash<>@hash) THROW 52801,N''Existing workbook changed externally.'',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
   UPDATE dbo.SandboxExcelState SET WorkbookPath=@path,WorkbookHash=@hash WHERE Id=1;
   IF EXISTS(SELECT 1 FROM OPENJSON(@Data,''$.Numbers'') WITH(Number bigint ''$'') WHERE Number IS NULL OR Number<=0) THROW 52801,N''Workbook reservations invalid.'',1;
   INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) SELECT DISTINCT j.Number,NULL FROM OPENJSON(@Data,''$.Numbers'') WITH(Number bigint ''$'') j WHERE NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.Number=j.Number);
  END
  ELSE IF @Kind IN(''SyncPrepare'',''SyncComplete'',''SyncFail'')
  BEGIN
   DECLARE @id bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,''$.InvoiceId'')),@version bigint=TRY_CONVERT(bigint,JSON_VALUE(@Data,''$.Revision'')),@target nvarchar(max)=JSON_VALUE(@Data,''$.WorkbookPath''),@base varchar(64)=JSON_VALUE(@Data,''$.BaseHash''),@output varchar(64)=JSON_VALUE(@Data,''$.OutputHash'');
   IF @Kind=''SyncPrepare'' AND NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@id AND Revision=@version AND Status=''Issued'' AND RequiresRevisedOutput=0) THROW 52803,N''Only current issued unrevised snapshot may synchronize.'',1;
   IF @Kind<>''SyncPrepare'' AND NOT EXISTS(SELECT 1 FROM dbo.Invoices i JOIN dbo.SandboxExcelSyncJobs j ON j.InvoiceId=i.Id WHERE i.Id=@id AND i.Status IN(''Issued'',''Cancelled'') AND i.RequiresRevisedOutput=0 AND DATALENGTH(i.InvoiceNumber)=DATALENGTH(JSON_VALUE(j.SnapshotJson,''$.InvoiceNumber'')) AND CONVERT(varbinary(max),i.InvoiceNumber)=CONVERT(varbinary(max),JSON_VALUE(j.SnapshotJson,''$.InvoiceNumber''))) THROW 52803,N''Prepared immutable source no longer matches; nothing overwritten.'',1;
   IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1 AND DATALENGTH(WorkbookPath)=DATALENGTH(@target) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@target)) THROW 52803,N''Connection changed.'',1;
   IF @Kind=''SyncPrepare''
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE WorkbookHash=@base) OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId<>@id AND Status<>''Completed'' AND OutputHash IS NOT NULL) OR EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id AND (Status=''Completed'' OR OutputHash IS NOT NULL)) THROW 52803,N''Recover existing prepared job first.'',1;
    DECLARE @snapshot nvarchar(max)=(SELECT SnapshotJson FROM OPENJSON(@Data) WITH(SnapshotJson nvarchar(max)));
    IF @snapshot IS NULL OR ISJSON(@snapshot,OBJECT)<>1 OR TRY_CONVERT(bigint,JSON_VALUE(@snapshot,''$.Id''))<>@id OR TRY_CONVERT(bigint,JSON_VALUE(@snapshot,''$.Revision''))<>@version THROW 52801,N''Exact prepared snapshot required.'',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id) INSERT dbo.SandboxExcelSyncJobs(InvoiceId,Revision,SnapshotHash,SnapshotJson,WorkbookPath,Status,Error,UpdatedAt) VALUES(@id,@version,JSON_VALUE(@Data,''$.SnapshotHash''),@snapshot,@target,''Pending'',N'''',@At);
    UPDATE dbo.SandboxExcelSyncJobs SET Revision=@version,SnapshotHash=JSON_VALUE(@Data,''$.SnapshotHash''),SnapshotJson=@snapshot,Status=''Pending'',Error=N'''',UpdatedAt=@At,BaseHash=@base,OutputHash=@output,TemporaryPath=JSON_VALUE(@Data,''$.TemporaryPath''),BackupPath=JSON_VALUE(@Data,''$.BackupPath''),RetiredPath=JSON_VALUE(@Data,''$.RetiredPath'') WHERE InvoiceId=@id;
   END
   ELSE
   BEGIN
    IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelSyncJobs WHERE InvoiceId=@id AND Revision=@version AND BaseHash=@base AND OutputHash=@output AND DATALENGTH(WorkbookPath)=DATALENGTH(@target) AND CONVERT(varbinary(max),WorkbookPath)=CONVERT(varbinary(max),@target)) THROW 52803,N''Prepared evidence mismatch.'',1;
    UPDATE dbo.SandboxExcelSyncJobs SET Status=CASE WHEN @Kind=''SyncComplete'' THEN ''Completed'' ELSE ''Failed'' END,Error=CASE WHEN @Kind=''SyncComplete'' THEN N'''' ELSE COALESCE(JSON_VALUE(@Data,''$.Error''),N'''') END,UpdatedAt=@At WHERE InvoiceId=@id;
    IF @Kind=''SyncComplete'' UPDATE dbo.SandboxExcelState SET WorkbookHash=@output WHERE Id=1;
   END;
  END
  ELSE THROW 52801,N''Unknown Excel operation.'',1;
  IF NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelState WHERE Id=1) INSERT dbo.SandboxExcelState(Id,Revision) VALUES(1,0);
  UPDATE dbo.SandboxExcelState SET Revision=@revision+1 WHERE Id=1;
  DECLARE @audit bigint,@response nvarchar(max)=(SELECT CONVERT(nvarchar(30),@revision+1) Revision,@imported Imported,@skipped Skipped,@detailCount DetailCount,N''عملیات Excel ثبت شد؛ سوابق و شماره‌های گذشته حفظ شدند و شمارندهٔ صدور تغییر نکرد.'' Message FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
  EXEC dbo.AllocateSandboxPersistenceId N''AuditLogs'',@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt) VALUES(@audit,N''Excel'',CONVERT(nvarchar(36),@Key),CONCAT(N''Excel'',@Kind),@Actor,@Payload,@At);
  INSERT dbo.SandboxExcelRequests(RequestId,Revision,Kind,Actor,Payload,ResponseJson,BeforeJson,AuditId,CreatedAt) VALUES(@Key,@revision+1,@Kind,@Actor,@Payload,@response,@before,@audit,@At);
  SELECT @response;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;';
 IF HASHBYTES('SHA2_256',REPLACE(TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxExcel'))),NCHAR(13),N''))<>0xCF12495AEF3B97BAA1E1A0F85B5875DB2C71DF64F5E05FC861FEBA1A55CD03EE
  THROW 52928,N'Exact successor readback required.',1;
 IF EXISTS(SELECT * FROM #Permissions028 EXCEPT SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxExcel'))
  OR EXISTS(SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxExcel') EXCEPT SELECT * FROM #Permissions028)
  THROW 52928,N'Procedure permissions changed.',1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;