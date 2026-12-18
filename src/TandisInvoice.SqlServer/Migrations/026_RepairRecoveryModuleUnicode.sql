-- 026: repair only four confirmed UTF-8/Windows-1252 damaged025 modules.
-- Plain T-SQL; runner handles target identity and error exit. No baseline changes.
SET NOCOUNT ON; SET XACT_ABORT ON; SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;
BEGIN TRY
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state INTO #Permissions026 FROM sys.database_permissions WHERE class=1 AND major_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard'));
SELECT object_id,uses_ansi_nulls,uses_quoted_identifier,is_schema_bound,execute_as_principal_id INTO #Settings026 FROM sys.sql_modules WHERE object_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard'));
IF (SELECT COUNT(*) FROM #Settings026)<>4 THROW 52926,N'Four existing025 modules required.',1;
-- CommitSandboxIssue; hashes computed independently from original UTF-8 source as UTF-16LE.
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxIssue')))),2)='6B99AD95809797D164423C1DC420D3F6C1D33164CD6E5DFDE669AB8DBB5413D1'
 PRINT 'Unchanged: CommitSandboxIssue';
ELSE IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxIssue')))),2)='42AFCD945E10160019E1B1B86C42E2D4C58EF6813182B336921D847C1FA06F25'
BEGIN
 IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxIssue')) THROW 52926,N'Signed damaged module requires separate review: CommitSandboxIssue',1;
 EXEC(N'ALTER PROCEDURE dbo.CommitSandboxIssue
 @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max),
 @Id bigint,@Revision bigint,@OldNext bigint,@Next bigint,@Number bigint,@NumberText nvarchar(max),
 @ResponseJson nvarchar(max),@Snapshot nvarchar(max),@BankId bigint=NULL,@Totals nvarchar(max),@At nvarchar(max)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;
 SET XACT_ABORT ON;
 SET ANSI_NULLS ON;
 SET ANSI_PADDING ON;
 SET ANSI_WARNINGS ON;
 SET ARITHABORT ON;
 SET CONCAT_NULL_YIELDS_NULL ON;
 SET QUOTED_IDENTIFIER ON;
 SET NUMERIC_ROUNDABORT OFF;
 BEGIN TRY
  IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N''public'',N''Tandis.BaseTextUniqueness.v1'',N''Transaction''),N'''')<>N''Exclusive''
   THROW 51405,N''Shared exclusive transaction gate required.'',1;
  IF @Id<=0 OR @Revision<0 OR @Revision>9223372036854775805 OR @Actor IS NULL OR DATALENGTH(@Actor)=0
   OR @RequestId IS NULL OR @RequestId=''00000000-0000-0000-0000-000000000000''
   OR ISNULL(ISJSON(@RequestJson,OBJECT),0)<>1 OR ISNULL(ISJSON(@ResponseJson,OBJECT),0)<>1
   OR ISNULL(ISJSON(@Snapshot,OBJECT),0)<>1 OR ISNULL(ISJSON(@Totals,OBJECT),0)<>1 OR @At IS NULL
   THROW 51406,N''Invalid issue envelope.'',1;
  IF EXISTS(SELECT 1 FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId)
   THROW 51407,N''Request already recorded; replay must happen before issuing.'',1;
  DECLARE @legacy nvarchar(max),@manual bigint,@current bigint,@customer bigint;
  IF NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Status=N''Draft'' AND Revision=@Revision)
   THROW 51411,N''Stale draft.'',1;
  SELECT @legacy=InvoiceNumber,@manual=ProposedInvoiceNumber,@customer=CustomerId FROM dbo.Invoices WHERE Id=@Id;
  SELECT @current=NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;
  IF @current IS NULL OR @current<=0 OR @OldNext IS NULL OR @current<>@OldNext
   OR EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NOT NULL AND Number>=@current)
   THROW 51411,N''Invalid or changed numbering counter.'',1;
  IF @customer IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.Customers WHERE Id=@customer)
   OR NOT EXISTS(SELECT 1 FROM dbo.InvoiceItems WHERE InvoiceId=@Id)
   OR EXISTS(SELECT 1 FROM dbo.InvoiceItems WHERE InvoiceId=@Id AND (ProductId IS NULL OR ProductId<=0))
   THROW 51406,N''Valid saved buyer and product identities required.'',1;
  DECLARE @expected bigint=COALESCE(@manual,@current),@advance bigint=@current;
  IF @legacy IS NOT NULL
  BEGIN
   IF DATALENGTH(@legacy)<>DATALENGTH(@NumberText) OR CONVERT(varbinary(max),@legacy)<>CONVERT(varbinary(max),@NumberText)
    OR NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers WHERE Number=@Number AND InvoiceId=@Id)
    THROW 51411,N''Legacy reservation reconciliation required.'',1;
  END
  ELSE
  BEGIN
   IF @manual IS NULL
    WHILE EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@expected AND InvoiceId IS NULL)
    BEGIN
     IF @expected=9223372036854775807 THROW 51411,N''Number sequence exhausted.'',1;
     SET @expected+=1;
    END;
   IF @expected<=0 OR @expected=9223372036854775807 OR @Number IS NULL OR @Number<>@expected
    OR EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number)
    OR @NumberText IS NULL OR DATALENGTH(@NumberText)<>DATALENGTH(CONVERT(nvarchar(30),@Number))
    OR CONVERT(varbinary(max),@NumberText)<>CONVERT(varbinary(max),CONVERT(nvarchar(30),@Number))
    THROW 51411,N''Number unavailable or confirmation changed.'',1;
   IF @Number>=@current SET @advance=@Number+1;
   INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@Number,@Id);
  END;
  IF @Next IS NULL OR @Next<>@advance THROW 51411,N''Counter mismatch.'',1;
  IF TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,''$.Id''))<>@Id
   OR TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,''$.Revision''))<>@Revision+2
   OR ISNULL(TRY_CONVERT(int,JSON_VALUE(@ResponseJson,''$.Status'')),-1)<>1
   OR ISNULL(JSON_VALUE(@ResponseJson,''$.InvoiceNumber''),N'''')<>@NumberText
   THROW 51406,N''Core response mismatch.'',1;
  IF ISNULL(ISJSON(JSON_QUERY(@ResponseJson,''$.Items''),ARRAY),0)<>1
   OR (SELECT COUNT(*) FROM OPENJSON(@ResponseJson,''$.Items''))<>(SELECT ItemCount FROM dbo.Invoices WHERE Id=@Id)
   THROW 51406,N''Core item amount count mismatch.'',1;
  UPDATE dbo.Invoices SET Status=N''Issued'',InvoiceNumber=@NumberText,Revision=Revision+2,
   BankAccountId=@BankId,CompanySnapshotJson=@Snapshot,IssuedAt=@At,IssuedBy=@Actor,UpdatedAt=@At,
   Gross=CONVERT(bigint,JSON_VALUE(@Totals,''$.Gross'')),Discount=CONVERT(bigint,JSON_VALUE(@Totals,''$.Discount'')),
   Net=CONVERT(bigint,JSON_VALUE(@Totals,''$.Net'')),Tax=CONVERT(bigint,JSON_VALUE(@Totals,''$.Tax'')),Final=CONVERT(bigint,JSON_VALUE(@Totals,''$.Final''))
   WHERE Id=@Id AND Status=N''Draft'' AND Revision=@Revision;
  IF @@ROWCOUNT<>1 THROW 51411,N''Stale draft.'',1;
  -- V1 PersistDraft replaces item rows during issuance. Same ownership/order,
  -- refreshed timestamps and Core amounts; never financial arithmetic in SQL.
  UPDATE i SET CreatedAt=@At,UpdatedAt=@At,
   Sstid=JSON_VALUE(j.value,''$.Sstid''),
   StoredGross=CONVERT(bigint,JSON_VALUE(j.value,''$.StoredAmounts.Gross'')),
   StoredDiscount=CONVERT(bigint,JSON_VALUE(j.value,''$.StoredAmounts.Discount'')),
   StoredNet=CONVERT(bigint,JSON_VALUE(j.value,''$.StoredAmounts.Net'')),
   StoredTax=CONVERT(bigint,JSON_VALUE(j.value,''$.StoredAmounts.Tax'')),
   StoredFinal=CONVERT(bigint,JSON_VALUE(j.value,''$.StoredAmounts.Final''))
   FROM dbo.InvoiceItems i JOIN OPENJSON(@ResponseJson,''$.Items'') j ON i.LineNumber=CONVERT(int,j.[key])+1
   WHERE i.InvoiceId=@Id;
  IF @@ROWCOUNT<>(SELECT ItemCount FROM dbo.Invoices WHERE Id=@Id)
   THROW 51406,N''Core item amount write mismatch.'',1;
  IF @advance<>@current
  BEGIN
   UPDATE dbo.CompanySettings SET NextInvoiceNumber=@advance WHERE Id=1 AND NextInvoiceNumber=@current;
   IF @@ROWCOUNT<>1 THROW 51411,N''Counter changed.'',1;
  END;
  DECLARE @audit bigint,@history bigint;
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N''AuditLogs'',@Id=@audit OUTPUT;
  EXEC dbo.AllocateSandboxPersistenceId @Entity=N''InvoiceStatusHistory'',@Id=@history OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   VALUES(@audit,N''Invoice'',CONVERT(nvarchar(30),@Id),N''InvoiceIssued'',@Actor,@ResponseJson,@At);
  INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason)
   VALUES(@history,@Id,N''Draft'',N''Issued'',@At,@Actor,NULL);
  INSERT dbo.InvoiceReportingStates(Kind,RecordId,Status,EverReported)
   VALUES(N''Application'',@Id,N''اعلام نشده'',0);
  INSERT dbo.SandboxDraftRequests(RequestId,Actor,RequestJson,InvoiceId,ResponseJson,CreatedAt)
   VALUES(@RequestId,@Actor,@RequestJson,@Id,@ResponseJson,@At);
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
  THROW;
 END CATCH;
END;');
END
ELSE THROW 52926,N'Unexpected installed definition: CommitSandboxIssue',1;
-- CommitSandboxReconstruction; hashes computed independently from original UTF-8 source as UTF-16LE.
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxReconstruction')))),2)='704C22AFA259197CE95ECCD1543F0E3D2C04D9C21714E82345749216D2322D7F'
 PRINT 'Unchanged: CommitSandboxReconstruction';
ELSE IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxReconstruction')))),2)='6A8C5588E01EB48E9D1270B4267C17DD9C1E3470E31F8A06245CFDB1184C272A'
BEGIN
 IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id=OBJECT_ID(N'dbo.CommitSandboxReconstruction')) THROW 52926,N'Signed damaged module requires separate review: CommitSandboxReconstruction',1;
 EXEC(N'ALTER PROCEDURE dbo.CommitSandboxReconstruction
 @RequestId uniqueidentifier,@Actor nvarchar(max),@RequestJson nvarchar(max),
 @Id bigint,@Revision bigint,@OldNext bigint,@Next bigint,@Number bigint,@NumberText nvarchar(max),
 @ResponseJson nvarchar(max),@Snapshot nvarchar(max),@BankId bigint=NULL,@Totals nvarchar(max),@At nvarchar(max),
 @Evidence nvarchar(1000),@TaxStatus nvarchar(32)
WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 -- Own the entire transaction. A direct caller cannot commit a provisional reservation.
 IF @@TRANCOUNT<>0 THROW 52906,N''Reconstruction requires its own transaction; no partial helper exists.'',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @unused bigint;EXEC dbo.OpenSandboxDraftTransaction @Allocate=0,@Id=@unused OUTPUT;
  IF @RequestId IS NULL OR @RequestId=''00000000-0000-0000-0000-000000000000'' OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR DATALENGTH(@Actor)>512
   OR @RequestJson IS NULL OR ISJSON(@RequestJson,OBJECT)<>1 OR @Number IS NULL OR @Number<=0 OR @NumberText<>CONVERT(nvarchar(30),@Number)
   OR @Evidence IS NULL OR LEN(LTRIM(RTRIM(@Evidence)))=0 OR @TaxStatus IS NULL OR @TaxStatus NOT IN(N''اعلام شده'',N''اعلام نشده'')
   THROW 52907,N''Explicit reconstruction evidence and local tax status required.'',1;
  IF EXISTS(SELECT 1 FROM dbo.RecoveryClaims WHERE RequestId=@RequestId)
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryClaims WHERE RequestId=@RequestId AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor) AND CONVERT(varbinary(max),RequestJson)=CONVERT(varbinary(max),@RequestJson))
    THROW 52905,N''Reconstruction key conflict.'',1;
   DECLARE @replay nvarchar(max)=(SELECT ResponseJson FROM dbo.RecoveryClaims WHERE RequestId=@RequestId);
   COMMIT;SELECT @replay;RETURN;
  END;
  DECLARE @epoch uniqueidentifier,@originalStatus nvarchar(12),@originalDate date,@parentNumber bigint,@cancelAt nvarchar(max),@cancelReason nvarchar(max),@cancelBy nvarchar(max);
  SELECT @epoch=Epoch FROM dbo.RecoveryState WITH(UPDLOCK,HOLDLOCK) WHERE Id=1 AND Reconciled=1;
  IF @epoch IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.RecoveryReservations WITH(UPDLOCK,HOLDLOCK) WHERE Number=@Number AND Kind=''Missing'' AND Epoch=@epoch)
   OR EXISTS(SELECT 1 FROM dbo.RecoveryClaims WITH(UPDLOCK,HOLDLOCK) WHERE Number=@Number)
   OR NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number AND InvoiceId IS NULL)
   OR EXISTS(SELECT 1 FROM dbo.Invoices WHERE TRY_CONVERT(bigint,TRANSLATE(InvoiceNumber,N''۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩'',N''01234567890123456789''))=@Number)
   OR NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Revision=@Revision AND Status=N''Draft'' AND InvoiceNumber IS NULL)
   OR NOT EXISTS(SELECT 1 FROM dbo.CompanySettings WHERE Id=1 AND NextInvoiceNumber=@OldNext AND NextInvoiceNumber>@Number)
   THROW 52908,N''Reservation unavailable, duplicate reconstruction or stale saved draft.'',1;
  SELECT @originalStatus=OriginalStatus,@originalDate=OriginalDate,@parentNumber=OriginalParentNumber,@cancelAt=CancelledAt,@cancelReason=CancellationReason,@cancelBy=CancelledBy FROM dbo.RecoveryReservations WHERE Number=@Number;
  IF (@parentNumber IS NULL AND EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND ReplacesInvoiceId IS NOT NULL)) OR (@parentNumber IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.Invoices i JOIN dbo.Invoices p ON p.Id=i.ReplacesInvoiceId JOIN dbo.InvoiceReplacements r ON r.InvoiceId=p.Id AND r.RelatedInvoiceId=i.Id WHERE i.Id=@Id AND p.Status=N''Cancelled'' AND TRY_CONVERT(bigint,TRANSLATE(p.InvoiceNumber,N''۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩'',N''01234567890123456789''))=@parentNumber)) THROW 52909,N''Use the original cancelled parent and the existing replacement-draft workflow.'',1;
  IF @originalStatus IS NOT NULL AND @originalStatus NOT IN(N''Issued'',N''Cancelled'') THROW 52909,N''Original lifecycle metadata not reconciled.'',1;
  IF @originalDate IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id AND Date=@originalDate) THROW 52909,N''Original invoice date required.'',1;
  IF @originalStatus=N''Cancelled'' AND (@cancelAt IS NULL OR @cancelReason IS NULL OR @cancelBy IS NULL) THROW 52909,N''Original cancellation evidence incomplete.'',1;
  -- Temporary ownership is visible only within this owned transaction; the original number table stays append-only.
  INSERT dbo.RecoveryClaims(Number,InvoiceId,Epoch,RequestId,Actor,Evidence,TaxStatus,RequestJson,ResponseJson,At)
   VALUES(@Number,@Id,@epoch,@RequestId,@Actor,@Evidence,@TaxStatus,@RequestJson,@ResponseJson,@At);
  UPDATE dbo.Invoices SET InvoiceNumber=@NumberText WHERE Id=@Id AND Status=N''Draft'' AND Revision=@Revision;
  IF @@ROWCOUNT<>1 THROW 52908,N''Stale saved draft.'',1;
  EXEC dbo.CommitSandboxIssue @RequestId=@RequestId,@Actor=@Actor,@RequestJson=@RequestJson,@Id=@Id,@Revision=@Revision,@OldNext=@OldNext,@Next=@Next,@Number=@Number,@NumberText=@NumberText,@ResponseJson=@ResponseJson,@Snapshot=@Snapshot,@BankId=@BankId,@Totals=@Totals,@At=@At;
  UPDATE dbo.InvoiceReportingStates SET Status=@TaxStatus,EverReported=CASE WHEN @TaxStatus=N''اعلام شده'' THEN 1 ELSE 0 END WHERE Kind=N''Application'' AND RecordId=@Id;
  IF @@ROWCOUNT<>1 THROW 52910,N''Reporting state missing.'',1;
  IF @originalStatus=N''Cancelled''
  BEGIN
   UPDATE dbo.Invoices SET Status=N''Cancelled'',CancelledAt=@cancelAt,CancellationReason=@cancelReason,CancelledBy=@cancelBy WHERE Id=@Id;
   SET @ResponseJson=JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(@ResponseJson,''$.Status'',2),''$.CancelledAt'',@cancelAt),''$.CancellationReason'',@cancelReason),''$.CancelledBy'',@cancelBy);
   DECLARE @history bigint;EXEC dbo.AllocateSandboxPersistenceId @Entity=N''InvoiceStatusHistory'',@Id=@history OUTPUT;
   INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason) VALUES(@history,@Id,N''Issued'',N''Cancelled'',@cancelAt,@cancelBy,@cancelReason);
  END;
  UPDATE dbo.RecoveryClaims SET ResponseJson=@ResponseJson WHERE Number=@Number;
  DECLARE @audit bigint;EXEC dbo.AllocateSandboxPersistenceId @Entity=N''AuditLogs'',@Id=@audit OUTPUT;
  INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
   SELECT @audit,N''Invoice'',CONVERT(nvarchar(30),@Id),N''InvoiceReconstructed'',@Actor,(SELECT Number,Epoch,RequestId,Evidence,TaxStatus FROM dbo.RecoveryClaims WHERE Number=@Number FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),@At;
  COMMIT;
  SELECT @ResponseJson;
 END TRY
 BEGIN CATCH
  IF XACT_STATE()<>0 ROLLBACK;
  THROW;
 END CATCH;
END;');
END
ELSE THROW 52926,N'Unexpected installed definition: CommitSandboxReconstruction',1;
-- ReadSandboxLifecycleEligibility; hashes computed independently from original UTF-8 source as UTF-16LE.
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility')))),2)='2DEE300280DC7B0FC2DA1437E0F87E8F2E2E6ECC66FC017133BD6DB2A55A58DD'
 PRINT 'Unchanged: ReadSandboxLifecycleEligibility';
ELSE IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility')))),2)='609803FD89FB3474153EB761893516BC1267A2306DCD7568D686A7D45ABF3A0F'
BEGIN
 IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id=OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility')) THROW 52926,N'Signed damaged module requires separate review: ReadSandboxLifecycleEligibility',1;
 EXEC(N'ALTER PROCEDURE dbo.ReadSandboxLifecycleEligibility @Id bigint WITH EXECUTE AS OWNER AS
BEGIN
 SET NOCOUNT ON; EXEC dbo.AssertSandboxLifecycle;
 SELECT i.Status,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.AuditLogs a WHERE a.EntityType=N''Invoice'' AND a.Action=N''InvoiceIssued'' AND TRY_CONVERT(bigint,a.EntityId)=i.Id) THEN 1 ELSE 0 END) AS ApplicationIssued,
  CONVERT(bit,CASE WHEN i.CustomerId IS NOT NULL AND i.ItemCount>0 AND i.ItemCount=(SELECT COUNT(*) FROM dbo.InvoiceItems p WHERE p.InvoiceId=i.Id) THEN 1 ELSE 0 END) AS Complete,
  CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=i.Id
   AND n.Number=TRY_CONVERT(bigint,TRANSLATE(i.InvoiceNumber,N''۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩'',N''01234567890123456789''))
   AND NOT EXISTS(SELECT 1 FROM dbo.Invoices other WHERE other.Id<>i.Id AND TRY_CONVERT(bigint,TRANSLATE(other.InvoiceNumber,N''۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩'',N''01234567890123456789''))=n.Number)) THEN 0 ELSE 1 END) AS NumberConflict,
  i.Date,COALESCE(r.Status,N''اعلام نشده'') AS TaxStatus,CONVERT(bit,COALESCE(r.EverReported,0)) AS EverReported
 FROM dbo.Invoices i LEFT JOIN dbo.InvoiceReportingStates r ON r.Kind=N''Application'' AND r.RecordId=i.Id WHERE i.Id=@Id;
END;');
END
ELSE THROW 52926,N'Unexpected installed definition: ReadSandboxLifecycleEligibility',1;
-- RecoveryIssuanceGuard; hashes computed independently from original UTF-8 source as UTF-16LE.
IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.RecoveryIssuanceGuard')))),2)='F30057586B6CF8823B21A3D4C0F3113B3132D537F1E6C0BDA7E11CE4A80563DB'
 PRINT 'Unchanged: RecoveryIssuanceGuard';
ELSE IF CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.RecoveryIssuanceGuard')))),2)='4661E00B8730C7EA853AF61F72B94E47EB21B57BC03B7990F7ED369655743AA5'
BEGIN
 IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE major_id=OBJECT_ID(N'dbo.RecoveryIssuanceGuard')) THROW 52926,N'Signed damaged module requires separate review: RecoveryIssuanceGuard',1;
 EXEC(N'ALTER TRIGGER dbo.RecoveryIssuanceGuard ON dbo.Invoices AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id WHERE i.Status=N''Issued'' AND (d.Id IS NULL OR d.Status<>N''Issued''))
 AND (NOT EXISTS(SELECT 1 FROM dbo.RecoveryState WHERE Id=1 AND Reconciled=1) OR EXISTS(SELECT 1 FROM dbo.Invoices old WHERE old.InvoiceNumber IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=old.Id AND n.Number=TRY_CONVERT(bigint,TRANSLATE(old.InvoiceNumber,N''۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩'',N''01234567890123456789'')))))
 THROW 52904,N''Consumed-number reconciliation is incomplete; issuance blocked.'',1;
END;');
END
ELSE THROW 52926,N'Unexpected installed definition: RecoveryIssuanceGuard',1;
IF ISNULL(CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxIssue')))),2),'')<>'6B99AD95809797D164423C1DC420D3F6C1D33164CD6E5DFDE669AB8DBB5413D1' THROW 52926,N'Unicode verification failed: CommitSandboxIssue',1;
IF ISNULL(CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxReconstruction')))),2),'')<>'704C22AFA259197CE95ECCD1543F0E3D2C04D9C21714E82345749216D2322D7F' THROW 52926,N'Unicode verification failed: CommitSandboxReconstruction',1;
IF ISNULL(CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility')))),2),'')<>'2DEE300280DC7B0FC2DA1437E0F87E8F2E2E6ECC66FC017133BD6DB2A55A58DD' THROW 52926,N'Unicode verification failed: ReadSandboxLifecycleEligibility',1;
IF ISNULL(CONVERT(varchar(64),HASHBYTES('SHA2_256',TRIM(NCHAR(13)+NCHAR(10)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.RecoveryIssuanceGuard')))),2),'')<>'F30057586B6CF8823B21A3D4C0F3113B3132D537F1E6C0BDA7E11CE4A80563DB' THROW 52926,N'Unicode verification failed: RecoveryIssuanceGuard',1;
IF EXISTS(SELECT * FROM #Permissions026 EXCEPT SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions WHERE class=1 AND major_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard'))) OR EXISTS(SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions WHERE class=1 AND major_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard')) EXCEPT SELECT * FROM #Permissions026) THROW 52926,N'Permissions changed; no commit.',1;
IF EXISTS(SELECT * FROM #Settings026 EXCEPT SELECT object_id,uses_ansi_nulls,uses_quoted_identifier,is_schema_bound,execute_as_principal_id FROM sys.sql_modules WHERE object_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard'))) OR EXISTS(SELECT object_id,uses_ansi_nulls,uses_quoted_identifier,is_schema_bound,execute_as_principal_id FROM sys.sql_modules WHERE object_id IN(OBJECT_ID(N'dbo.CommitSandboxIssue'),OBJECT_ID(N'dbo.CommitSandboxReconstruction'),OBJECT_ID(N'dbo.ReadSandboxLifecycleEligibility'),OBJECT_ID(N'dbo.RecoveryIssuanceGuard')) EXCEPT SELECT * FROM #Settings026) THROW 52926,N'Security settings changed; no commit.',1;
DROP TABLE #Permissions026; DROP TABLE #Settings026;
COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
