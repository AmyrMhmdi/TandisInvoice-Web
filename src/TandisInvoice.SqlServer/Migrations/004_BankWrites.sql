-- Offline SQL candidate: NOT EXECUTED OR SQL-SERVER-VALIDATED.
-- Source: SqliteBusinessWorkflowStore.SaveBankAccount; run once after 001-003,
-- in SQLCMD mode, on an explicitly selected isolated test database.
-- No seeds, imports, deletes, invoice writes or changes to historical identities.
--
-- Call contract: the trusted C# adapter MUST first run the existing V1
-- MasterDataValidation.Normalize(CompanySettings with bank fields) AND the existing
-- required BankName check from SaveBankAccount. SQL neither normalizes nor replaces
-- that validation. Actor must come from trusted application identity, not HTTP input.
-- Runtime deployment authorization and a validated C# adapter remain pending.
-- Application EXECUTE is explicitly denied until that adapter and trusted actor
-- boundary are reviewed. A later approved permission change must enable writes;
-- accepting an Actor parameter alone does not authenticate or authorize a caller.
-- Id=0 is the V1 create sentinel; this is not an import/edit route for historical Id=0.
-- Ambiguous legacy zero-ID creation is blocked, not remapped or approximated.
-- Allocating zero for a new bank also fails atomically pending a legacy-ID policy.
-- All future bank/audit writers must use the SAME shared gate and SET options.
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

DECLARE @majorVersion int = TRY_CONVERT(int, SERVERPROPERTY(N'ProductMajorVersion'));
IF @majorVersion IS NULL OR @majorVersion < 16
    THROW 51200, N'SQL Server 2022 یا جدیدتر لازم است؛ هیچ DDL اجرا نشد.', 1;
IF OBJECT_ID(N'dbo.BankAccounts', N'U') IS NULL
    OR OBJECT_ID(N'dbo.AuditLogs', N'U') IS NULL
    OR OBJECT_ID(N'dbo.BaseUtcText', N'FN') IS NULL
    OR OBJECT_ID(N'dbo.AcquireBaseTextWriteLock', N'P') IS NULL
    THROW 51201, N'اشیای لازم از مهاجرت‌های 001 تا 003 موجود یا قابل مشاهده نیستند.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name=N'TandisBaseApplication' AND type='R')
    THROW 51202, N'نقش برنامه موجود یا قابل مشاهده نیست.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE object_id=OBJECT_ID(N'dbo.BankAccounts') AND name=N'OneDefaultBank'
      AND is_unique=1 AND has_filter=1 AND is_disabled=0)
    THROW 51203, N'ایندکس فعال پیش‌فرض بانک موجود یا قابل مشاهده نیست.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.triggers
    WHERE object_id=OBJECT_ID(N'dbo.AuditLogs_AppendOnly', N'TR') AND is_disabled=0)
    OR NOT EXISTS (SELECT 1 FROM sys.triggers
    WHERE object_id=OBJECT_ID(N'dbo.BankAccounts_NoDelete', N'TR') AND is_disabled=0)
    THROW 51204, N'حفاظت سوابق بانک و حسابرسی فعال نیست یا قابل مشاهده نیست.', 1;
BEGIN TRANSACTION;
GO

-- Internal allocator: ordinary SQLite INTEGER PRIMARY KEY semantics, no sequence.
-- The caller must insert before the next allocation and roll back on any failure.
CREATE PROCEDURE dbo.AllocateBankWriteId @Entity sysname, @Id bigint OUTPUT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET @Id = NULL;
    IF XACT_STATE() <> 1
        THROW 51205, N'تراکنش قابل ثبت برای تخصیص شناسه لازم است.', 1;
    IF ISNULL(APPLOCK_MODE(N'public', N'Tandis.BaseTextUniqueness.v1', N'Transaction'), N'NoLock') <> N'Exclusive'
        THROW 51206, N'قفل مشترک نوشتن پیش از تخصیص شناسه لازم است.', 1;
    DECLARE @highest bigint, @attempt int=0, @used bit;
    IF @Entity=N'BankAccounts'
        SELECT @highest=MAX(Id) FROM dbo.BankAccounts WITH (READCOMMITTEDLOCK);
    ELSE IF @Entity=N'AuditLogs'
        SELECT @highest=MAX(Id) FROM dbo.AuditLogs WITH (READCOMMITTEDLOCK);
    ELSE THROW 51207, N'نوع تخصیص شناسه پشتیبانی نمی‌شود.', 1;
    IF @highest IS NULL BEGIN SET @Id=1; RETURN; END;
    IF @highest < 9223372036854775807
    BEGIN SET @Id=@highest+1; RETURN; END;
    -- Same bounded positive-unused-ID fallback as AllocateBaseId in 001.
    WHILE @attempt < 100
    BEGIN
        SET @attempt+=1;
        SET @Id=CONVERT(bigint, CRYPT_GEN_RANDOM(8)) & CONVERT(bigint, 9223372036854775807);
        IF @Id=0 CONTINUE;
        IF @Entity=N'BankAccounts'
            SET @used=CASE WHEN EXISTS (SELECT 1 FROM dbo.BankAccounts WITH (READCOMMITTEDLOCK) WHERE Id=@Id) THEN 1 ELSE 0 END;
        ELSE
            SET @used=CASE WHEN EXISTS (SELECT 1 FROM dbo.AuditLogs WITH (READCOMMITTEDLOCK) WHERE Id=@Id) THEN 1 ELSE 0 END;
        IF @used=0 RETURN;
    END;
    SET @Id=NULL;
    THROW 51208, N'شناسهٔ آزاد قابل تخصیص نیست.', 1;
END;
GO

CREATE PROCEDURE dbo.SaveBankAccount
    @BankName nvarchar(max), @IBAN nvarchar(max), @CardNumber nvarchar(max),
    @Information nvarchar(max), @IsDefault bigint, @Actor nvarchar(max),
    @Id bigint=0, @Revision bigint=0
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51209, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET ANSI_NULLS ON;
    SET ANSI_PADDING ON;
    SET ANSI_WARNINGS ON;
    SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON;
    SET QUOTED_IDENTIFIER ON;
    SET NUMERIC_ROUNDABORT OFF;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    -- Structural parameter checks only; business normalization stays in Core.
    IF @Id IS NULL OR @Revision IS NULL OR @IsDefault IS NULL OR @IsDefault NOT IN (0,1)
        THROW 51210, N'پارامتر ساختاری حساب معتبر نیست.', 1;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        IF ISNULL(APPLOCK_MODE(N'public', N'Tandis.BaseTextUniqueness.v1', N'Transaction'), N'NoLock') <> N'Exclusive'
            THROW 51206, N'قفل مشترک نوشتن دریافت نشد.', 1;

        DECLARE @found bit=0, @wasDefault bigint, @storedRevision bigint,
            @makeDefault bigint, @savedId bigint, @savedRevision bigint,
            @auditId bigint, @beforeJson nvarchar(max)=NULL,
            @afterJson nvarchar(max), @details nvarchar(max);
        SELECT @found=1, @wasDefault=IsDefault, @storedRevision=Revision
        FROM dbo.BankAccounts WITH (UPDLOCK, HOLDLOCK) WHERE Id=@Id;
        IF @Id=0 AND @found=1
            THROW 51212, N'شناسهٔ تاریخی صفر با ایجاد حساب تداخل دارد؛ سیاست مهاجرت باید مشخص شود.', 1;
        IF @Id<>0 AND (@found=0 OR @storedRevision<>@Revision)
            THROW 51211, N'حساب تغییر کرده است؛ دوباره بارگذاری کنید.', 1;

        SET @makeDefault=CASE WHEN @IsDefault=1 OR @wasDefault=1
            OR NOT EXISTS (SELECT 1 FROM dbo.BankAccounts WITH (UPDLOCK, HOLDLOCK) WHERE IsDefault=1)
            THEN 1 ELSE 0 END;
        IF @found=1
            SELECT @beforeJson=(SELECT Id, Revision, BankName, IBAN, CardNumber, Information,
                CONVERT(bit, IsDefault) AS IsDefault,
                BankName + CASE WHEN IsDefault=1 THEN N' — پیش‌فرض' ELSE N'' END + N' — ' + IBAN
                    + CASE WHEN DATALENGTH(CardNumber)>0 THEN N' / کارت '+CardNumber ELSE N'' END AS Label
                FROM dbo.BankAccounts WHERE Id=@Id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);

        -- V1 only demotes other defaults on an explicitly requested default switch.
        -- A revision failure or audit failure rolls these changes back as well.
        IF @IsDefault=1
            UPDATE dbo.BankAccounts SET IsDefault=0, Revision=Revision+1 WHERE IsDefault=1 AND Id<>@Id;
        IF @Id=0
        BEGIN
            EXEC dbo.AllocateBankWriteId @Entity=N'BankAccounts', @Id=@savedId OUTPUT;
            IF @savedId=0
                THROW 51213, N'تخصیص شناسهٔ صفر با قرارداد ایجاد حساب تداخل دارد؛ هیچ تغییری ثبت نشد.', 1;
            SET @savedRevision=0;
            INSERT dbo.BankAccounts (Id, Revision, BankName, IBAN, CardNumber, Information, IsDefault)
                VALUES (@savedId, @savedRevision, @BankName, @IBAN, @CardNumber, @Information, @makeDefault);
        END
        ELSE
        BEGIN
            SET @savedId=@Id;
            SET @savedRevision=@storedRevision+1;
            UPDATE dbo.BankAccounts SET BankName=@BankName, IBAN=@IBAN, CardNumber=@CardNumber,
                Information=@Information, IsDefault=@makeDefault, Revision=@savedRevision
                WHERE Id=@Id AND Revision=@Revision;
            IF @@ROWCOUNT<>1 THROW 51211, N'حساب تغییر کرده است؛ دوباره بارگذاری کنید.', 1;
        END;

        -- Label is part of the V1 serialized CompanyBankAccount audit shape.
        -- Booleans must remain JSON booleans, not numeric 0/1.
        SELECT @afterJson=(SELECT Id, Revision, BankName, IBAN, CardNumber, Information,
            CONVERT(bit, IsDefault) AS IsDefault,
            BankName + CASE WHEN IsDefault=1 THEN N' — پیش‌فرض' ELSE N'' END + N' — ' + IBAN
                + CASE WHEN DATALENGTH(CardNumber)>0 THEN N' / کارت '+CardNumber ELSE N'' END AS Label
            FROM dbo.BankAccounts WHERE Id=@savedId FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
        SELECT @details=(SELECT JSON_QUERY(@beforeJson) AS [Before], JSON_QUERY(@afterJson) AS [After]
            FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER);
        EXEC dbo.AllocateBankWriteId @Entity=N'AuditLogs', @Id=@auditId OUTPUT;
        INSERT dbo.AuditLogs (Id, EntityType, EntityId, Action, Actor, DetailsJson)
            VALUES (@auditId, N'BankAccount', CONVERT(nvarchar(max), @savedId), N'BankAccountSaved', @Actor, @details);
        COMMIT TRANSACTION;
        -- Return this committed save snapshot without a post-commit reread race.
        SELECT @savedId AS Id, @savedRevision AS Revision, @BankName AS BankName,
            @IBAN AS IBAN, @CardNumber AS CardNumber, @Information AS Information,
            CONVERT(bit, @makeDefault) AS IsDefault;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Existing table DENYs from 003 remain intact. No direct table access is granted.
DENY EXECUTE ON OBJECT::dbo.AllocateBankWriteId TO TandisBaseApplication;
-- Fail closed until Core validation, deployment authorization and trusted Actor
-- handling exist in the application. Do not grant this to a browser/client login.
DENY EXECUTE ON OBJECT::dbo.SaveBankAccount TO TandisBaseApplication;
COMMIT TRANSACTION;
GO
