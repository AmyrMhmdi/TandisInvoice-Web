-- SANDBOX ONLY; UNEXECUTED / NOT SQL-SERVER-VALIDATED.
-- After installed 001-003; independent of UNEXECUTED 004. No seeds or imports.
-- Existing Core DraftSaveApplication must validate before invoking these modules.
-- All readers/writers in this slice share the existing transaction-owned gate.
-- One client transaction owns lock, allocation, save, audit and initial history.
-- No invoice number allocation, issue, correction or cancellation is implemented.
-- New draft item rows are replaced as in V1; original invoice metadata is immutable.
-- Durable UUID request keys bind full actor/request text to the ORIGINAL response.
-- Request evidence commits with draft/audit/history; do not expire or rewrite it.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME() <> N'TandisWeb_Sandbox'
    OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY(N'net_transport')),N'') <> N'Shared memory'
    OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY(N'InstanceName')),N'') <> N'TANDIS_TEST'
    OR ISNULL(TRY_CONVERT(int,SERVERPROPERTY(N'ProductMajorVersion')),0)<16
    THROW 51300, N'Only the local SQL Server 2022 sandbox is supported.', 1;
IF OBJECT_ID(N'dbo.Invoices',N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceItems',N'U') IS NULL
    OR OBJECT_ID(N'dbo.InvoiceReplacements',N'U') IS NULL
    OR OBJECT_ID(N'dbo.AuditLogs',N'U') IS NULL OR OBJECT_ID(N'dbo.InvoiceStatusHistory',N'U') IS NULL
    OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock',N'P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.database_principals WHERE name=N'TandisBaseApplication' AND type='R')
    OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<130
    THROW 51301, N'Installed migrations 001-003 are required.', 1;
IF NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.AuditLogs_AppendOnly',N'TR') AND is_disabled=0 AND is_instead_of_trigger=1)
    OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID(N'dbo.InvoiceStatusHistory_AppendOnly',N'TR') AND is_disabled=0 AND is_instead_of_trigger=1)
    OR NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_Invoices_BankAccount' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.Invoices') AND is_disabled=0)
    THROW 51313, N'Installed history protection/FK required; unexpected invoice history producer is not supported.', 1;
IF DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NOT NULL
    OR OBJECT_ID(N'dbo.SaveSandboxDraft') IS NOT NULL
    OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId') IS NOT NULL
    OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction') IS NOT NULL
    OR OBJECT_ID(N'dbo.ReadSandboxInvoice') IS NOT NULL
    OR OBJECT_ID(N'dbo.ReadSandboxDraftRequest') IS NOT NULL
    OR OBJECT_ID(N'dbo.SandboxDraftRequests') IS NOT NULL
    THROW 51302, N'Draft role or module already exists; do not rerun.', 1;
BEGIN TRANSACTION;
EXEC dbo.AcquireBaseTextWriteLock;
CREATE ROLE TandisSandboxDraftApplication AUTHORIZATION dbo;
GO

CREATE TABLE dbo.SandboxDraftRequests (
    RequestId uniqueidentifier NOT NULL CONSTRAINT PK_SandboxDraftRequests PRIMARY KEY,
    Actor nvarchar(max) NOT NULL,
    RequestJson nvarchar(max) NOT NULL CONSTRAINT CK_SandboxDraftRequests_Request CHECK(ISJSON(RequestJson,OBJECT)=1),
    InvoiceId bigint NOT NULL,
    ResponseJson nvarchar(max) NOT NULL CONSTRAINT CK_SandboxDraftRequests_Response CHECK(ISJSON(ResponseJson,OBJECT)=1),
    CreatedAt nvarchar(max) NOT NULL,
    CONSTRAINT FK_SandboxDraftRequests_Invoice FOREIGN KEY(InvoiceId) REFERENCES dbo.Invoices(Id) ON DELETE NO ACTION
);
GO
CREATE TRIGGER dbo.SandboxDraftRequests_AppendOnly ON dbo.SandboxDraftRequests
INSTEAD OF UPDATE,DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS(SELECT 1 FROM deleted) OR EXISTS(SELECT 1 FROM inserted)
        THROW 51314, N'Draft request evidence is append-only.', 1;
END;
GO

CREATE PROCEDURE dbo.ReadSandboxDraftRequest
    @RequestId uniqueidentifier, @Actor nvarchar(max), @RequestJson nvarchar(max)
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
        THROW 51303, N'The shared exclusive transaction gate is required.', 1;
    IF @RequestId IS NULL OR @RequestId=CONVERT(uniqueidentifier,'00000000-0000-0000-0000-000000000000')
        OR @Actor IS NULL OR @RequestJson IS NULL
        THROW 51308, N'Request key, actor and request are required.', 1;
    IF EXISTS(SELECT 1 FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId)
    BEGIN
        IF NOT EXISTS(SELECT 1 FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId
            AND DATALENGTH(Actor)=DATALENGTH(@Actor) AND CONVERT(varbinary(max),Actor)=CONVERT(varbinary(max),@Actor)
            AND DATALENGTH(RequestJson)=DATALENGTH(@RequestJson) AND CONVERT(varbinary(max),RequestJson)=CONVERT(varbinary(max),@RequestJson))
            THROW 51312, N'Request key is bound to a different actor or payload.', 1;
        SELECT ResponseJson FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId;
    END;
END;
GO

CREATE PROCEDURE dbo.AllocateSandboxPersistenceId @Entity sysname, @Id bigint OUTPUT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
        THROW 51303, N'The shared exclusive transaction gate is required.', 1;
    DECLARE @highest bigint, @attempt int=0, @used bit;
    IF @Entity=N'Invoices' SELECT @highest=MAX(Id) FROM dbo.Invoices;
    ELSE IF @Entity=N'AuditLogs' SELECT @highest=MAX(Id) FROM dbo.AuditLogs;
    ELSE IF @Entity=N'InvoiceStatusHistory' SELECT @highest=MAX(Id) FROM dbo.InvoiceStatusHistory;
    ELSE THROW 51304, N'Unsupported ID entity.', 1;
    IF @highest IS NULL BEGIN SET @Id=1; RETURN; END;
    IF @highest<9223372036854775807 BEGIN SET @Id=@highest+1; RETURN; END;
    WHILE @attempt<100
    BEGIN
        SET @attempt+=1;
        SET @Id=CONVERT(bigint,CRYPT_GEN_RANDOM(8)) & CONVERT(bigint,9223372036854775807);
        IF @Id=0 CONTINUE;
        IF @Entity=N'Invoices' SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id) THEN 1 ELSE 0 END;
        ELSE IF @Entity=N'AuditLogs' SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.AuditLogs WHERE Id=@Id) THEN 1 ELSE 0 END;
        ELSE SET @used=CASE WHEN EXISTS(SELECT 1 FROM dbo.InvoiceStatusHistory WHERE Id=@Id) THEN 1 ELSE 0 END;
        IF @used=0 RETURN;
    END;
    THROW 51305, N'No unused ID found.', 1;
END;
GO

CREATE PROCEDURE dbo.OpenSandboxDraftTransaction @Allocate bit=0, @Id bigint OUTPUT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF XACT_STATE()<>1 THROW 51306, N'An ambient writable transaction is required.', 1;
    EXEC dbo.AcquireBaseTextWriteLock;
    SET @Id=NULL;
    IF @Allocate=1
    BEGIN
        EXEC dbo.AllocateSandboxPersistenceId @Entity=N'Invoices', @Id=@Id OUTPUT;
        IF @Id<=0 THROW 51307, N'Historical ID range cannot produce a valid Core draft ID; review required.', 1;
    END;
END;
GO

CREATE PROCEDURE dbo.ReadSandboxInvoice @Id bigint
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
        THROW 51303, N'The shared exclusive transaction gate is required.', 1;
    IF NOT EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@Id) RETURN;
    DECLARE @payload nvarchar(max);
    SET @payload=(SELECT
        JSON_QUERY((SELECT
            CONVERT(nvarchar(30),i.[Id]) AS [Invoice.Id],
            CONVERT(nvarchar(30),i.[Revision]) AS [Invoice.Revision],
            CONVERT(nvarchar(30),i.[ItemCount]) AS [Invoice.ItemCount],
            CONVERT(nvarchar(30),i.[ReplacementCount]) AS [Invoice.ReplacementCount],
            i.[Status] AS [Invoice.Status],
            i.[InvoiceNumber] AS [Invoice.InvoiceNumber],
            CONVERT(nvarchar(30),i.[ProposedInvoiceNumber]) AS [Invoice.ProposedInvoiceNumber],
            CONVERT(nvarchar(30),i.[BankAccountId]) AS [Invoice.BankAccountId],
            i.[RequiresRevisedOutput] AS [Invoice.RequiresRevisedOutput],
            i.[ExcelState] AS [Invoice.ExcelState],
            i.[ExcelError] AS [Invoice.ExcelError],
            i.[ExcelWorkbookPath] AS [Invoice.ExcelWorkbookPath],
            i.[ExcelUpdatedAt] AS [Invoice.ExcelUpdatedAt],
            i.[ExcelNeedsRecovery] AS [Invoice.ExcelNeedsRecovery],
            i.[CancelledAt] AS [Invoice.CancelledAt],
            i.[CancellationReason] AS [Invoice.CancellationReason],
            i.[CancelledBy] AS [Invoice.CancelledBy],
            CONVERT(nvarchar(30),i.[ReplacesInvoiceId]) AS [Invoice.ReplacesInvoiceId],
            CONVERT(nvarchar(30),i.[ParentReferenceId]) AS [Invoice.ParentReferenceId],
            i.[ParentReferenceNumber] AS [Invoice.ParentReferenceNumber],
            i.[ParentReferenceStatus] AS [Invoice.ParentReferenceStatus],
            CONVERT(nvarchar(10),i.[Date],23) AS [Invoice.Date],
            CONVERT(nvarchar(30),i.[CustomerId]) AS [Invoice.CustomerId],
            i.[CustomerName] AS [Invoice.CustomerName],
            i.[CustomerPersonType] AS [Invoice.CustomerPersonType],
            i.[CustomerNationalIdentifier] AS [Invoice.CustomerNationalIdentifier],
            i.[CustomerEconomicNumber] AS [Invoice.CustomerEconomicNumber],
            i.[CustomerPostalCode] AS [Invoice.CustomerPostalCode],
            i.[CustomerProvince] AS [Invoice.CustomerProvince],
            i.[CustomerCounty] AS [Invoice.CustomerCounty],
            i.[CustomerCity] AS [Invoice.CustomerCity],
            i.[CustomerAddress] AS [Invoice.CustomerAddress],
            i.[CustomerPhone] AS [Invoice.CustomerPhone],
            i.[CompanySnapshotJson] AS [Invoice.CompanySnapshotJson],
            CONVERT(nvarchar(30),i.[TaxBasisPoints]) AS [Invoice.TaxBasisPoints],
            i.[ContractNumber] AS [Invoice.ContractNumber],
            i.[Description] AS [Invoice.Description],
            i.[SaleType] AS [Invoice.SaleType],
            i.[Notes] AS [Invoice.Notes],
            CONVERT(nvarchar(30),i.[Gross]) AS [Invoice.Gross],
            CONVERT(nvarchar(30),i.[Discount]) AS [Invoice.Discount],
            CONVERT(nvarchar(30),i.[Net]) AS [Invoice.Net],
            CONVERT(nvarchar(30),i.[Tax]) AS [Invoice.Tax],
            CONVERT(nvarchar(30),i.[Final]) AS [Invoice.Final],
            i.[IssuedAt] AS [IssuedAt],
            i.[IssuedBy] AS [IssuedBy],
            i.[CreatedAt] AS [CreatedAt],
            i.[UpdatedAt] AS [UpdatedAt],
            i.[CurrencyCode] AS [CurrencyCode]
            FROM dbo.Invoices i WHERE Id=@Id FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER)) AS Invoice,
        JSON_QUERY((SELECT
            CONVERT(nvarchar(30),p.[InvoiceId]) AS [Item.InvoiceId],
            CONVERT(nvarchar(30),p.[LineNumber]) AS [Item.LineNumber],
            CONVERT(nvarchar(30),p.[ProductId]) AS [Item.ProductId],
            p.[ProductName] AS [Item.ProductName],
            p.[ProductCode] AS [Item.ProductCode],
            p.[Sstid] AS [Item.Sstid],
            p.[Unit] AS [Item.Unit],
            CONVERT(nvarchar(30),p.[QuantityMicros]) AS [Item.QuantityMicros],
            CONVERT(nvarchar(30),p.[UnitPriceRials]) AS [Item.UnitPriceRials],
            CONVERT(nvarchar(30),p.[DiscountRials]) AS [Item.DiscountRials],
            CONVERT(nvarchar(30),p.[StoredGross]) AS [Item.StoredGross],
            CONVERT(nvarchar(30),p.[StoredDiscount]) AS [Item.StoredDiscount],
            CONVERT(nvarchar(30),p.[StoredNet]) AS [Item.StoredNet],
            CONVERT(nvarchar(30),p.[StoredTax]) AS [Item.StoredTax],
            CONVERT(nvarchar(30),p.[StoredFinal]) AS [Item.StoredFinal],
            p.[CreatedAt] AS [CreatedAt],
            p.[UpdatedAt] AS [UpdatedAt]
            FROM dbo.InvoiceItems p WHERE InvoiceId=@Id ORDER BY LineNumber FOR JSON PATH, INCLUDE_NULL_VALUES)) AS Items,
        JSON_QUERY((SELECT
            CONVERT(nvarchar(30),r.[InvoiceId]) AS [InvoiceId],
            CONVERT(nvarchar(30),r.[Position]) AS [Position],
            CONVERT(nvarchar(30),r.[RelatedInvoiceId]) AS [RelatedInvoiceId],
            r.[InvoiceNumber] AS [InvoiceNumber],
            r.[Status] AS [Status]
            FROM dbo.InvoiceReplacements r WHERE InvoiceId=@Id ORDER BY Position FOR JSON PATH, INCLUDE_NULL_VALUES)) AS Replacements
        FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER);
    -- Assign before SELECT: one nvarchar(max) cell, not FOR JSON transport chunks.
    SELECT @payload AS RowsJson;
END;
GO

CREATE PROCEDURE dbo.SaveSandboxDraft
    @Rows nvarchar(max), @ExpectedRevision bigint, @Actor nvarchar(max),
    @At nvarchar(max), @Audit nvarchar(max), @RequestId uniqueidentifier,
    @RequestJson nvarchar(max), @ResponseJson nvarchar(max)
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    BEGIN TRY
        IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive'
            THROW 51303, N'The shared exclusive transaction gate is required.', 1;
        IF ISNULL(ISJSON(@Rows,OBJECT),0)<>1 OR ISNULL(ISJSON(@Audit,OBJECT),0)<>1 OR @Actor IS NULL OR DATALENGTH(@Actor)=0 OR @At IS NULL OR DATALENGTH(@At)=0
            THROW 51308, N'Complete rows and server audit context are required.', 1;
        IF @RequestId IS NULL OR @RequestId=CONVERT(uniqueidentifier,'00000000-0000-0000-0000-000000000000')
            OR ISNULL(ISJSON(@RequestJson,OBJECT),0)<>1 OR ISNULL(ISJSON(@ResponseJson,OBJECT),0)<>1
            THROW 51308, N'A complete durable request record is required.', 1;
        -- Replay must occur before Core save/allocation. A bypass cannot duplicate a write.
        IF EXISTS(SELECT 1 FROM dbo.SandboxDraftRequests WHERE RequestId=@RequestId)
            THROW 51312, N'Request already committed; replay before attempting a save.', 1;
        SELECT * INTO #invoice FROM OPENJSON(@Rows) WITH (
        [Id] bigint '$.Invoice.Invoice.Id',
        [Revision] bigint '$.Invoice.Invoice.Revision',
        [ItemCount] int '$.Invoice.Invoice.ItemCount',
        [ReplacementCount] int '$.Invoice.Invoice.ReplacementCount',
        [Status] nvarchar(max) '$.Invoice.Invoice.Status',
        [InvoiceNumber] nvarchar(max) '$.Invoice.Invoice.InvoiceNumber',
        [ProposedInvoiceNumber] bigint '$.Invoice.Invoice.ProposedInvoiceNumber',
        [BankAccountId] bigint '$.Invoice.Invoice.BankAccountId',
        [RequiresRevisedOutput] bit '$.Invoice.Invoice.RequiresRevisedOutput',
        [ExcelState] nvarchar(max) '$.Invoice.Invoice.ExcelState',
        [ExcelError] nvarchar(max) '$.Invoice.Invoice.ExcelError',
        [ExcelWorkbookPath] nvarchar(max) '$.Invoice.Invoice.ExcelWorkbookPath',
        [ExcelUpdatedAt] nvarchar(max) '$.Invoice.Invoice.ExcelUpdatedAt',
        [ExcelNeedsRecovery] bit '$.Invoice.Invoice.ExcelNeedsRecovery',
        [CancelledAt] nvarchar(max) '$.Invoice.Invoice.CancelledAt',
        [CancellationReason] nvarchar(max) '$.Invoice.Invoice.CancellationReason',
        [CancelledBy] nvarchar(max) '$.Invoice.Invoice.CancelledBy',
        [ReplacesInvoiceId] bigint '$.Invoice.Invoice.ReplacesInvoiceId',
        [ParentReferenceId] bigint '$.Invoice.Invoice.ParentReferenceId',
        [ParentReferenceNumber] nvarchar(max) '$.Invoice.Invoice.ParentReferenceNumber',
        [ParentReferenceStatus] nvarchar(max) '$.Invoice.Invoice.ParentReferenceStatus',
        [Date] date '$.Invoice.Invoice.Date',
        [IssuedAt] nvarchar(max) '$.Invoice.IssuedAt',
        [IssuedBy] nvarchar(max) '$.Invoice.IssuedBy',
        [CreatedAt] nvarchar(max) '$.Invoice.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.Invoice.UpdatedAt',
        [CurrencyCode] nvarchar(max) '$.Invoice.CurrencyCode',
        [CustomerId] bigint '$.Invoice.Invoice.CustomerId',
        [CustomerName] nvarchar(max) '$.Invoice.Invoice.CustomerName',
        [CustomerPersonType] nvarchar(max) '$.Invoice.Invoice.CustomerPersonType',
        [CustomerNationalIdentifier] nvarchar(max) '$.Invoice.Invoice.CustomerNationalIdentifier',
        [CustomerEconomicNumber] nvarchar(max) '$.Invoice.Invoice.CustomerEconomicNumber',
        [CustomerPostalCode] nvarchar(max) '$.Invoice.Invoice.CustomerPostalCode',
        [CustomerProvince] nvarchar(max) '$.Invoice.Invoice.CustomerProvince',
        [CustomerCounty] nvarchar(max) '$.Invoice.Invoice.CustomerCounty',
        [CustomerCity] nvarchar(max) '$.Invoice.Invoice.CustomerCity',
        [CustomerAddress] nvarchar(max) '$.Invoice.Invoice.CustomerAddress',
        [CustomerPhone] nvarchar(max) '$.Invoice.Invoice.CustomerPhone',
        [CompanySnapshotJson] nvarchar(max) '$.Invoice.Invoice.CompanySnapshotJson',
        [TaxBasisPoints] int '$.Invoice.Invoice.TaxBasisPoints',
        [ContractNumber] nvarchar(max) '$.Invoice.Invoice.ContractNumber',
        [Description] nvarchar(max) '$.Invoice.Invoice.Description',
        [SaleType] nvarchar(max) '$.Invoice.Invoice.SaleType',
        [Notes] nvarchar(max) '$.Invoice.Invoice.Notes',
        [Gross] bigint '$.Invoice.Invoice.Gross',
        [Discount] bigint '$.Invoice.Invoice.Discount',
        [Net] bigint '$.Invoice.Invoice.Net',
        [Tax] bigint '$.Invoice.Invoice.Tax',
        [Final] bigint '$.Invoice.Invoice.Final');
        SELECT * INTO #items FROM OPENJSON(@Rows,'$.Items') WITH (
        [InvoiceId] bigint '$.Item.InvoiceId',
        [LineNumber] int '$.Item.LineNumber',
        [ProductId] bigint '$.Item.ProductId',
        [ProductName] nvarchar(max) '$.Item.ProductName',
        [ProductCode] nvarchar(max) '$.Item.ProductCode',
        [Sstid] nvarchar(max) '$.Item.Sstid',
        [Unit] nvarchar(max) '$.Item.Unit',
        [QuantityMicros] bigint '$.Item.QuantityMicros',
        [UnitPriceRials] bigint '$.Item.UnitPriceRials',
        [DiscountRials] bigint '$.Item.DiscountRials',
        [StoredGross] bigint '$.Item.StoredGross',
        [StoredDiscount] bigint '$.Item.StoredDiscount',
        [StoredNet] bigint '$.Item.StoredNet',
        [StoredTax] bigint '$.Item.StoredTax',
        [StoredFinal] bigint '$.Item.StoredFinal',
        [CreatedAt] nvarchar(max) '$.CreatedAt',
        [UpdatedAt] nvarchar(max) '$.UpdatedAt');
        SELECT * INTO #refs FROM OPENJSON(@Rows,'$.Replacements') WITH (
        [InvoiceId] bigint '$.InvoiceId',
        [Position] int '$.Position',
        [RelatedInvoiceId] bigint '$.RelatedInvoiceId',
        [InvoiceNumber] nvarchar(max) '$.InvoiceNumber',
        [Status] nvarchar(max) '$.Status');
        DECLARE @id bigint, @revision bigint, @new bit=0, @auditId bigint, @historyId bigint;
        SELECT @id=Id,@revision=Revision FROM #invoice;
        IF (SELECT COUNT(*) FROM #invoice)<>1 OR @id IS NULL OR @id<=0 OR @revision IS NULL
            THROW 51309, N'Invalid mapped draft identity.', 1;
        IF TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Id')) IS NULL
            OR TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Id'))<>@id
            OR TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Revision')) IS NULL
            OR TRY_CONVERT(bigint,JSON_VALUE(@ResponseJson,'$.Revision'))<>@revision
            THROW 51308, N'Replay response identity/revision mismatch.', 1;
        IF NOT EXISTS(SELECT 1 FROM #invoice WHERE DATALENGTH(Status)=DATALENGTH(N'Draft')
            AND CONVERT(varbinary(max),Status)=CONVERT(varbinary(max),N'Draft'))
            THROW 51311, N'Invoice must remain Draft.', 1;
        IF @ExpectedRevision IS NULL
        BEGIN
            IF EXISTS(SELECT 1 FROM dbo.Invoices WHERE Id=@id) OR @revision<>0
                THROW 51311, N'Draft identity/revision conflict.', 1;
            IF EXISTS(SELECT 1 FROM #invoice WHERE InvoiceNumber IS NOT NULL OR IssuedAt IS NOT NULL OR IssuedBy IS NOT NULL)
                THROW 51311, N'A new draft cannot already be issued or numbered.', 1;
            IF EXISTS(SELECT 1 FROM #invoice s WHERE s.ReplacesInvoiceId IS NOT NULL AND NOT EXISTS(
                SELECT 1 FROM dbo.Invoices p WHERE p.Id=s.ReplacesInvoiceId
                    AND DATALENGTH(p.Status)=DATALENGTH(N'Cancelled') AND CONVERT(varbinary(max),p.Status)=CONVERT(varbinary(max),N'Cancelled')))
                THROW 51311, N'Replacement parent must be cancelled.', 1;
            SET @new=1;
        END
        ELSE
        BEGIN
            IF @ExpectedRevision=9223372036854775807 OR NOT EXISTS(
                SELECT 1 FROM dbo.Invoices d JOIN #invoice s ON s.Id=d.Id
                WHERE d.Revision=@ExpectedRevision AND s.Revision=@ExpectedRevision+1
                AND DATALENGTH(d.Status)=DATALENGTH(N'Draft') AND CONVERT(varbinary(max),d.Status)=CONVERT(varbinary(max),N'Draft')
                AND (d.ReplacesInvoiceId=s.ReplacesInvoiceId OR (d.ReplacesInvoiceId IS NULL AND s.ReplacesInvoiceId IS NULL))
                AND ((d.InvoiceNumber IS NULL AND s.InvoiceNumber IS NULL)
                    OR (DATALENGTH(d.InvoiceNumber)=DATALENGTH(s.InvoiceNumber)
                        AND CONVERT(varbinary(max),d.InvoiceNumber)=CONVERT(varbinary(max),s.InvoiceNumber))))
                THROW 51311, N'Draft revision, status, number or parent conflict.', 1;
        END;
        IF EXISTS(SELECT 1 FROM #items WHERE InvoiceId IS NULL OR InvoiceId<>@id)
            OR EXISTS(SELECT 1 FROM #refs WHERE InvoiceId IS NULL OR InvoiceId<>@id)
            OR (SELECT COUNT(*) FROM #items)<>(SELECT ItemCount FROM #invoice)
            OR (SELECT COUNT(*) FROM #refs)<>(SELECT ReplacementCount FROM #invoice)
            OR EXISTS(SELECT LineNumber FROM #items GROUP BY LineNumber HAVING COUNT(*)<>1)
            OR EXISTS(SELECT Position FROM #refs GROUP BY Position HAVING COUNT(*)<>1)
            OR EXISTS(SELECT 1 FROM #items WHERE LineNumber IS NULL OR LineNumber<1 OR LineNumber>(SELECT ItemCount FROM #invoice))
            OR EXISTS(SELECT 1 FROM #refs WHERE Position IS NULL OR Position<1 OR Position>(SELECT ReplacementCount FROM #invoice))
            THROW 51310, N'Child ownership/count/order mismatch.', 1;
        IF @new=1
            INSERT dbo.Invoices ([Id], [Revision], [ItemCount], [ReplacementCount], [Status], [InvoiceNumber], [ProposedInvoiceNumber], [BankAccountId], [RequiresRevisedOutput], [ExcelState], [ExcelError], [ExcelWorkbookPath], [ExcelUpdatedAt], [ExcelNeedsRecovery], [CancelledAt], [CancellationReason], [CancelledBy], [ReplacesInvoiceId], [ParentReferenceId], [ParentReferenceNumber], [ParentReferenceStatus], [Date], [IssuedAt], [IssuedBy], [CreatedAt], [UpdatedAt], [CurrencyCode], [CustomerId], [CustomerName], [CustomerPersonType], [CustomerNationalIdentifier], [CustomerEconomicNumber], [CustomerPostalCode], [CustomerProvince], [CustomerCounty], [CustomerCity], [CustomerAddress], [CustomerPhone], [CompanySnapshotJson], [TaxBasisPoints], [ContractNumber], [Description], [SaleType], [Notes], [Gross], [Discount], [Net], [Tax], [Final]) SELECT [Id], [Revision], [ItemCount], [ReplacementCount], [Status], [InvoiceNumber], [ProposedInvoiceNumber], [BankAccountId], [RequiresRevisedOutput], [ExcelState], [ExcelError], [ExcelWorkbookPath], [ExcelUpdatedAt], [ExcelNeedsRecovery], [CancelledAt], [CancellationReason], [CancelledBy], [ReplacesInvoiceId], [ParentReferenceId], [ParentReferenceNumber], [ParentReferenceStatus], [Date], [IssuedAt], [IssuedBy], [CreatedAt], [UpdatedAt], [CurrencyCode], [CustomerId], [CustomerName], [CustomerPersonType], [CustomerNationalIdentifier], [CustomerEconomicNumber], [CustomerPostalCode], [CustomerProvince], [CustomerCounty], [CustomerCity], [CustomerAddress], [CustomerPhone], [CompanySnapshotJson], [TaxBasisPoints], [ContractNumber], [Description], [SaleType], [Notes], [Gross], [Discount], [Net], [Tax], [Final] FROM #invoice;
        ELSE
            UPDATE d SET
                [Revision]=s.[Revision],
                [ItemCount]=s.[ItemCount],
                [ReplacementCount]=s.[ReplacementCount],
                [Status]=s.[Status],
                [InvoiceNumber]=s.[InvoiceNumber],
                [ProposedInvoiceNumber]=s.[ProposedInvoiceNumber],
                [BankAccountId]=s.[BankAccountId],
                [RequiresRevisedOutput]=s.[RequiresRevisedOutput],
                [ExcelState]=s.[ExcelState],
                [ExcelError]=s.[ExcelError],
                [ExcelWorkbookPath]=s.[ExcelWorkbookPath],
                [ExcelUpdatedAt]=s.[ExcelUpdatedAt],
                [ExcelNeedsRecovery]=s.[ExcelNeedsRecovery],
                [CancelledAt]=s.[CancelledAt],
                [CancellationReason]=s.[CancellationReason],
                [CancelledBy]=s.[CancelledBy],
                [ReplacesInvoiceId]=s.[ReplacesInvoiceId],
                [ParentReferenceId]=s.[ParentReferenceId],
                [ParentReferenceNumber]=s.[ParentReferenceNumber],
                [ParentReferenceStatus]=s.[ParentReferenceStatus],
                [Date]=s.[Date],
                [UpdatedAt]=s.[UpdatedAt],
                [CustomerId]=s.[CustomerId],
                [CustomerName]=s.[CustomerName],
                [CustomerPersonType]=s.[CustomerPersonType],
                [CustomerNationalIdentifier]=s.[CustomerNationalIdentifier],
                [CustomerEconomicNumber]=s.[CustomerEconomicNumber],
                [CustomerPostalCode]=s.[CustomerPostalCode],
                [CustomerProvince]=s.[CustomerProvince],
                [CustomerCounty]=s.[CustomerCounty],
                [CustomerCity]=s.[CustomerCity],
                [CustomerAddress]=s.[CustomerAddress],
                [CustomerPhone]=s.[CustomerPhone],
                [CompanySnapshotJson]=s.[CompanySnapshotJson],
                [TaxBasisPoints]=s.[TaxBasisPoints],
                [ContractNumber]=s.[ContractNumber],
                [Description]=s.[Description],
                [SaleType]=s.[SaleType],
                [Notes]=s.[Notes],
                [Gross]=s.[Gross],
                [Discount]=s.[Discount],
                [Net]=s.[Net],
                [Tax]=s.[Tax],
                [Final]=s.[Final]
            FROM dbo.Invoices d JOIN #invoice s ON d.Id=s.Id;
        DELETE dbo.InvoiceItems WHERE InvoiceId=@id;
        INSERT dbo.InvoiceItems ([InvoiceId], [LineNumber], [ProductId], [ProductName], [ProductCode], [Sstid], [Unit], [QuantityMicros], [UnitPriceRials], [DiscountRials], [StoredGross], [StoredDiscount], [StoredNet], [StoredTax], [StoredFinal], [CreatedAt], [UpdatedAt]) SELECT [InvoiceId], [LineNumber], [ProductId], [ProductName], [ProductCode], [Sstid], [Unit], [QuantityMicros], [UnitPriceRials], [DiscountRials], [StoredGross], [StoredDiscount], [StoredNet], [StoredTax], [StoredFinal], [CreatedAt], [UpdatedAt] FROM #items;
        DELETE dbo.InvoiceReplacements WHERE InvoiceId=@id;
        INSERT dbo.InvoiceReplacements ([InvoiceId], [Position], [RelatedInvoiceId], [InvoiceNumber], [Status]) SELECT [InvoiceId], [Position], [RelatedInvoiceId], [InvoiceNumber], [Status] FROM #refs;
        EXEC dbo.AllocateSandboxPersistenceId @Entity=N'AuditLogs', @Id=@auditId OUTPUT;
        INSERT dbo.AuditLogs(Id,EntityType,EntityId,Action,Actor,DetailsJson,CreatedAt)
            VALUES(@auditId,N'Invoice',CONVERT(nvarchar(30),@id),N'DraftSaved',@Actor,@Audit,@At);
        IF @new=1
        BEGIN
            EXEC dbo.AllocateSandboxPersistenceId @Entity=N'InvoiceStatusHistory', @Id=@historyId OUTPUT;
            INSERT dbo.InvoiceStatusHistory(Id,InvoiceId,PreviousStatus,NewStatus,ChangedAt,ChangedBy,Reason)
                VALUES(@historyId,@id,NULL,N'Draft',@At,@Actor,NULL);
        END;
        INSERT dbo.SandboxDraftRequests(RequestId,Actor,RequestJson,InvoiceId,ResponseJson,CreatedAt)
            VALUES(@RequestId,@Actor,@RequestJson,@id,@ResponseJson,@At);
        -- Caller commits the SAME transaction; no independently committed audit/request.
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

DENY EXECUTE ON OBJECT::dbo.AllocateSandboxPersistenceId TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.OpenSandboxDraftTransaction TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxInvoice TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveSandboxDraft TO TandisSandboxDraftApplication;
GRANT EXECUTE ON OBJECT::dbo.ReadSandboxDraftRequest TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxDraftRequests TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.Invoices TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.InvoiceItems TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.InvoiceReplacements TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.AuditLogs TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.InvoiceStatusHistory TO TandisSandboxDraftApplication;
DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.CompanySettings TO TandisSandboxDraftApplication;
-- No role members, no direct table access and no numbering permission.
COMMIT TRANSACTION;
GO

