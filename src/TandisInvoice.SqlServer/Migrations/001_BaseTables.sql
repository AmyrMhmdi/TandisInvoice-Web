-- V1.1.3 base-table migration. NOT EXECUTED OR VALIDATED AGAINST SQL SERVER.
-- Run once, in SQLCMD mode, on an explicitly selected isolated empty target database.
-- SQLCMD exits on the first failed batch; closing its connection rolls back the
-- open migration transaction. No USE, CREATE DATABASE, adoption or overwrite.
-- Sources: InitialSchema, UnitsMigration, InvoiceMigration.NextInvoiceNumber,
-- ProductCategoryMigration and ProductSstidMigration. No invoice tables/extensions.
-- Application callers must use unchanged Core normalization before these procedures.
-- Existing text must not be normalized during a future, separately reviewed import.
-- Logical unbounded-text uniqueness is enforced by the controlled write procedures,
-- not by a shortened key or a unique hash. Privileged administrators are trusted.
:ON ERROR EXIT
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
GO

-- SQLite length(trim(text)) > 0: trim only U+0020, and length stops at U+0000.
CREATE FUNCTION dbo.BaseTextNonBlank(@value nvarchar(max))
RETURNS bit WITH SCHEMABINDING
AS
BEGIN
    IF @value IS NULL RETURN NULL;
    DECLARE @bytes varbinary(max) = CONVERT(varbinary(max), @value), @position bigint = 1;
    WHILE @position <= DATALENGTH(@bytes)
    BEGIN
        IF SUBSTRING(@bytes, @position, 2) <> 0x2000
            RETURN CASE WHEN SUBSTRING(@bytes, @position, 2) = 0x0000 THEN 0 ELSE 1 END;
        SET @position += 2;
    END;
    RETURN 0;
END;
GO

-- SQLite Sstid='' OR (length(Sstid)=13 AND Sstid NOT GLOB '*[^0-9]*').
-- Like SQLite length/GLOB, examine the prefix before the first embedded NUL.
CREATE FUNCTION dbo.BaseSstidValid(@value nvarchar(max))
RETURNS bit WITH SCHEMABINDING
AS
BEGIN
    IF @value IS NULL RETURN NULL;
    IF DATALENGTH(@value) = 0 RETURN 1;
    DECLARE @bytes varbinary(max) = CONVERT(varbinary(max), @value),
            @position bigint = 1, @digits int = 0, @unit binary(2);
    WHILE @position <= DATALENGTH(@bytes)
    BEGIN
        SET @unit = SUBSTRING(@bytes, @position, 2);
        IF @unit = 0x0000 BREAK;
        IF SUBSTRING(@unit, 2, 1) <> 0x00
           OR SUBSTRING(@unit, 1, 1) < 0x30 OR SUBSTRING(@unit, 1, 1) > 0x39 RETURN 0;
        SET @digits += 1;
        IF @digits > 13 RETURN 0;
        SET @position += 2;
    END;
    RETURN CASE WHEN @digits = 13 THEN 1 ELSE 0 END;
END;
GO

CREATE FUNCTION dbo.BaseUtcText()
RETURNS nvarchar(24)
AS
BEGIN
    DECLARE @now datetime2(7) = SYSUTCDATETIME();
    RETURN CONVERT(nvarchar(19), @now, 126) + N'.'
         + RIGHT(N'00' + CONVERT(nvarchar(3), DATEPART(millisecond, @now)), 3) + N'Z';
END;
GO

CREATE TABLE dbo.CompanySettings (
    Id bigint NOT NULL CONSTRAINT PK_CompanySettings PRIMARY KEY CHECK (Id = 1),
    CompanyName nvarchar(max) NOT NULL DEFAULT N'',
    EconomicNumber nvarchar(max) NULL, NationalIdentifier nvarchar(max) NULL, PostalCode nvarchar(max) NULL,
    Province nvarchar(max) NULL, City nvarchar(max) NULL,
    Address nvarchar(max) NULL, Phone nvarchar(max) NULL,
    BankName nvarchar(max) NULL, BankAccountNumber nvarchar(max) NULL, BankInformation nvarchar(max) NULL,
    IBAN nvarchar(max) NULL, CardNumber nvarchar(max) NULL,
    CurrencyCode nvarchar(max) NOT NULL DEFAULT N'IRR',
    DefaultTaxBasisPoints bigint NOT NULL DEFAULT 0 CHECK (DefaultTaxBasisPoints BETWEEN 0 AND 10000),
    CreatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText(),
    UpdatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText(),
    NextInvoiceNumber bigint NULL CHECK (NextInvoiceNumber IS NULL OR NextInvoiceNumber > 0)
);

CREATE TABLE dbo.Customers (
    Id bigint NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
    Name nvarchar(max) NOT NULL CHECK (dbo.BaseTextNonBlank(Name) = 1),
    PersonType nvarchar(max) NULL CHECK (PersonType IS NULL
        OR (DATALENGTH(PersonType) = DATALENGTH(N'Natural')
            AND CONVERT(varbinary(max), PersonType) = CONVERT(varbinary(max), N'Natural'))
        OR (DATALENGTH(PersonType) = DATALENGTH(N'Legal')
            AND CONVERT(varbinary(max), PersonType) = CONVERT(varbinary(max), N'Legal'))),
    NationalIdentifier nvarchar(max) NULL, EconomicNumber nvarchar(max) NULL, PostalCode nvarchar(max) NULL,
    Province nvarchar(max) NULL, City nvarchar(max) NULL,
    Address nvarchar(max) NULL, Phone nvarchar(max) NULL, Notes nvarchar(max) NULL,
    IsActive bigint NOT NULL DEFAULT 1 CHECK (IsActive IN (0,1)),
    CreatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText(),
    UpdatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText()
);

CREATE TABLE dbo.Products (
    Id bigint NOT NULL CONSTRAINT PK_Products PRIMARY KEY,
    Name nvarchar(max) NOT NULL CHECK (dbo.BaseTextNonBlank(Name) = 1),
    ProductCode nvarchar(max) NULL CHECK (ProductCode IS NULL OR dbo.BaseTextNonBlank(ProductCode) = 1),
    Unit nvarchar(max) NOT NULL CHECK (dbo.BaseTextNonBlank(Unit) = 1),
    DefaultUnitPriceMinor bigint NOT NULL DEFAULT 0 CHECK (DefaultUnitPriceMinor >= 0),
    IsActive bigint NOT NULL DEFAULT 1 CHECK (IsActive IN (0,1)),
    CreatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText(),
    UpdatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText(),
    Category nvarchar(max) NOT NULL DEFAULT N'قطعات بتنی' CHECK (
        (DATALENGTH(Category) = DATALENGTH(N'قطعات بتنی')
            AND CONVERT(varbinary(max), Category) = CONVERT(varbinary(max), N'قطعات بتنی'))
        OR (DATALENGTH(Category) = DATALENGTH(N'کالای موقت')
            AND CONVERT(varbinary(max), Category) = CONVERT(varbinary(max), N'کالای موقت'))),
    Sstid nvarchar(max) NOT NULL DEFAULT N'' CHECK (dbo.BaseSstidValid(Sstid) = 1)
);

CREATE TABLE dbo.Units (
    Id bigint NOT NULL CONSTRAINT PK_Units PRIMARY KEY,
    Name nvarchar(max) NOT NULL CHECK (
        dbo.BaseTextNonBlank(Name) = 1
        AND SUBSTRING(CONVERT(varbinary(max), Name), 1, 2) <> 0x2000
        AND SUBSTRING(CONVERT(varbinary(max), Name), DATALENGTH(Name) - 1, 2) <> 0x2000),
    CreatedAt nvarchar(max) NOT NULL DEFAULT dbo.BaseUtcText()
);

-- No extra FK: Products.Unit remains historical free text, not Units.Id.
-- No native UNIQUE text indexes: nvarchar(max) is not an index key type.
-- Multiple NULL ProductCodes are permitted; non-NULL values use full binary equality.
INSERT dbo.CompanySettings (Id) VALUES (1);
INSERT dbo.Units (Id, Name) VALUES (1, N'عدد'), (2, N'متر مربع');
GO

CREATE TRIGGER dbo.CompanySettings_Touch ON dbo.CompanySettings AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.CompanySettings_Touch')) > 1 RETURN;
    UPDATE target SET UpdatedAt = dbo.BaseUtcText()
    FROM dbo.CompanySettings AS target JOIN inserted AS i ON i.Id = target.Id
    JOIN deleted AS d ON d.Id = i.Id
    WHERE DATALENGTH(i.UpdatedAt) = DATALENGTH(d.UpdatedAt)
      AND CONVERT(varbinary(max), i.UpdatedAt) = CONVERT(varbinary(max), d.UpdatedAt);
END;
GO
CREATE TRIGGER dbo.Customers_Touch ON dbo.Customers AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.Customers_Touch')) > 1 RETURN;
    UPDATE target SET UpdatedAt = dbo.BaseUtcText()
    FROM dbo.Customers AS target JOIN inserted AS i ON i.Id = target.Id
    JOIN deleted AS d ON d.Id = i.Id
    WHERE DATALENGTH(i.UpdatedAt) = DATALENGTH(d.UpdatedAt)
      AND CONVERT(varbinary(max), i.UpdatedAt) = CONVERT(varbinary(max), d.UpdatedAt);
END;
GO
CREATE TRIGGER dbo.Products_Touch ON dbo.Products AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.Products_Touch')) > 1 RETURN;
    UPDATE target SET UpdatedAt = dbo.BaseUtcText()
    FROM dbo.Products AS target JOIN inserted AS i ON i.Id = target.Id
    JOIN deleted AS d ON d.Id = i.Id
    WHERE DATALENGTH(i.UpdatedAt) = DATALENGTH(d.UpdatedAt)
      AND CONVERT(varbinary(max), i.UpdatedAt) = CONVERT(varbinary(max), d.UpdatedAt);
END;
GO

-- Internal gate: callers must already own a transaction. No runtime EXECUTE grant.
CREATE PROCEDURE dbo.AcquireBaseTextWriteLock
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 THROW 51000, N'تراکنش نوشتن آغاز نشده است.', 1;
    DECLARE @result int;
    EXEC @result = sys.sp_getapplock
        @Resource = N'Tandis.BaseTextUniqueness.v1', @LockMode = N'Exclusive',
        @LockOwner = N'Transaction', @LockTimeout = 15000, @DbPrincipal = N'public';
    IF @result < 0 THROW 51001, N'قفل نوشتن دریافت نشد؛ عملیات انجام نشد.', 1;
END;
GO

-- Internal INTEGER PRIMARY KEY allocator for Customers, Products and Units only.
-- No AUTOINCREMENT/high-water state: a rolled-back insert consumes no ID.
-- Caller must hold the shared gate and insert this ID before allocating another.
CREATE PROCEDURE dbo.AllocateBaseId @Entity sysname, @Id bigint OUTPUT
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SET @Id = NULL;
    IF XACT_STATE() <> 1
        THROW 51006, N'تراکنش قابل ثبت برای تخصیص شناسه لازم است.', 1;
    IF ISNULL(APPLOCK_MODE(N'public', N'Tandis.BaseTextUniqueness.v1', N'Transaction'), N'NoLock') <> N'Exclusive'
        THROW 51007, N'قفل مشترک نوشتن برای تخصیص شناسه لازم است.', 1;

    DECLARE @highest bigint, @attempt int = 0, @used bit;
    IF @Entity = N'Products'
        SELECT @highest = MAX(Id) FROM dbo.Products WITH (READCOMMITTEDLOCK);
    ELSE IF @Entity = N'Units'
        SELECT @highest = MAX(Id) FROM dbo.Units WITH (READCOMMITTEDLOCK);
    ELSE IF @Entity = N'Customers'
        SELECT @highest = MAX(Id) FROM dbo.Customers WITH (READCOMMITTEDLOCK);
    ELSE
        THROW 51008, N'نوع جدول تخصیص شناسه پشتیبانی نمی‌شود.', 1;

    IF @highest IS NULL BEGIN SET @Id = 1; RETURN; END;
    IF @highest < 9223372036854775807
    BEGIN
        SET @Id = @highest + 1;
        RETURN;
    END;

    -- SQLite's max-rowid fallback: bounded search for an unused positive ID.
    WHILE @attempt < 100
    BEGIN
        SET @attempt += 1;
        SET @Id = CONVERT(bigint, CRYPT_GEN_RANDOM(8)) & CONVERT(bigint, 9223372036854775807);
        IF @Id = 0 CONTINUE;
        IF @Entity = N'Products'
            SET @used = CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Products WITH (READCOMMITTEDLOCK) WHERE Id = @Id) THEN 1 ELSE 0 END;
        ELSE IF @Entity = N'Units'
            SET @used = CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Units WITH (READCOMMITTEDLOCK) WHERE Id = @Id) THEN 1 ELSE 0 END;
        ELSE
            SET @used = CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Customers WITH (READCOMMITTEDLOCK) WHERE Id = @Id) THEN 1 ELSE 0 END;
        IF @used = 0 RETURN;
    END;
    SET @Id = NULL;
    THROW 51009, N'شناسهٔ آزاد قابل تخصیص نیست.', 1;
END;
GO

-- One row per call, matching the existing AddUnit API. No bulk/rename/delete bypass.
CREATE PROCEDURE dbo.AddBaseUnit @Name nvarchar(max)
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        IF EXISTS (SELECT 1 FROM dbo.Units WITH (READCOMMITTEDLOCK)
            WHERE DATALENGTH(Name) = DATALENGTH(@Name)
              AND CONVERT(varbinary(max), Name) = CONVERT(varbinary(max), @Name))
            THROW 51003, N'این واحد قبلاً ثبت شده است؛ آن را از فهرست انتخاب کنید.', 1;
        DECLARE @unitId bigint;
        EXEC dbo.AllocateBaseId @Entity = N'Units', @Id = @unitId OUTPUT;
        INSERT dbo.Units (Id, Name) VALUES (@unitId, @Name);
        COMMIT TRANSACTION;
        SELECT @Name AS Name;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Core-normalized input, including empty ProductCode mapped to SQL NULL by adapter.
-- Unit registration and product insert/update are one atomic operation.
CREATE PROCEDURE dbo.SaveBaseProduct
    @Name nvarchar(max), @Unit nvarchar(max), @ProductCode nvarchar(max) = NULL,
    @DefaultUnitPriceMinor bigint = 0, @IsActive bigint = 1,
    @Category nvarchar(max) = N'قطعات بتنی', @Sstid nvarchar(max) = N'', @Id bigint = 0
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        IF NOT EXISTS (SELECT 1 FROM dbo.Units WITH (READCOMMITTEDLOCK)
            WHERE DATALENGTH(Name) = DATALENGTH(@Unit)
              AND CONVERT(varbinary(max), Name) = CONVERT(varbinary(max), @Unit))
        BEGIN
            DECLARE @unitId bigint;
            EXEC dbo.AllocateBaseId @Entity = N'Units', @Id = @unitId OUTPUT;
            INSERT dbo.Units (Id, Name) VALUES (@unitId, @Unit);
        END;
        IF @ProductCode IS NOT NULL AND EXISTS (
            SELECT 1 FROM dbo.Products WITH (READCOMMITTEDLOCK)
            WHERE (@Id = 0 OR Id <> @Id) AND ProductCode IS NOT NULL
              AND DATALENGTH(ProductCode) = DATALENGTH(@ProductCode)
              AND CONVERT(varbinary(max), ProductCode) = CONVERT(varbinary(max), @ProductCode))
            THROW 51004, N'کد کالا تکراری است؛ کد دیگری وارد کنید یا آن را خالی بگذارید.', 1;
        IF @Id = 0
        BEGIN
            EXEC dbo.AllocateBaseId @Entity = N'Products', @Id = @Id OUTPUT;
            INSERT dbo.Products (Id, Name, Unit, ProductCode, DefaultUnitPriceMinor, IsActive, Category, Sstid)
            VALUES (@Id, @Name, @Unit, @ProductCode, @DefaultUnitPriceMinor, @IsActive, @Category, @Sstid);
        END
        ELSE
        BEGIN
            UPDATE dbo.Products SET Name = @Name, Unit = @Unit, ProductCode = @ProductCode,
                DefaultUnitPriceMinor = @DefaultUnitPriceMinor, IsActive = @IsActive,
                Category = @Category, Sstid = @Sstid WHERE Id = @Id;
            IF @@ROWCOUNT <> 1 THROW 51005, N'رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.', 1;
        END;
        COMMIT TRANSACTION;
        SELECT @Id AS Id;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Inputs must already pass unchanged Core/application validation and normalization.
-- The empty PersonType-to-NULL conversion is storage mapping, matching Optional.
-- The approved web customer shape contains Province and City only.
CREATE PROCEDURE dbo.SaveBaseCustomer
    @Name nvarchar(max), @PersonType nvarchar(max) = NULL,
    @NationalIdentifier nvarchar(max) = N'', @EconomicNumber nvarchar(max) = N'',
    @PostalCode nvarchar(max) = N'', @Province nvarchar(max) = N'', @City nvarchar(max) = N'',
    @Address nvarchar(max) = N'', @Phone nvarchar(max) = N'', @Notes nvarchar(max) = N'',
    @IsActive bigint = 1, @Id bigint = 0
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    IF DATALENGTH(@PersonType) = 0 SET @PersonType = NULL;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        IF @Id = 0
        BEGIN
            EXEC dbo.AllocateBaseId @Entity = N'Customers', @Id = @Id OUTPUT;
            INSERT dbo.Customers (Id, Name, PersonType, NationalIdentifier, EconomicNumber,
                PostalCode, Province, City, Address, Phone, Notes, IsActive)
            VALUES (@Id, @Name, @PersonType, @NationalIdentifier, @EconomicNumber,
                @PostalCode, @Province, @City, @Address, @Phone, @Notes, @IsActive);
        END
        ELSE
        BEGIN
            UPDATE dbo.Customers SET Name = @Name, PersonType = @PersonType,
                NationalIdentifier = @NationalIdentifier, EconomicNumber = @EconomicNumber,
                PostalCode = @PostalCode, Province = @Province, City = @City,
                Address = @Address, Phone = @Phone, Notes = @Notes, IsActive = @IsActive
            WHERE Id = @Id;
            IF @@ROWCOUNT <> 1 THROW 51005, N'رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.', 1;
        END;
        COMMIT TRANSACTION;
        SELECT @Id AS Id;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Matches SetCustomerActive: change activity only, retaining all other fields.
CREATE PROCEDURE dbo.SetBaseCustomerActive @Id bigint, @IsActive bigint
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        UPDATE dbo.Customers SET IsActive = @IsActive WHERE Id = @Id;
        IF @@ROWCOUNT <> 1 THROW 51005, N'رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.', 1;
        COMMIT TRANSACTION;
        SELECT @Id AS Id;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Matches SetProductActive: update activity only; retain the existing touch trigger.
CREATE PROCEDURE dbo.SetBaseProductActive @Id bigint, @IsActive bigint
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        UPDATE dbo.Products SET IsActive = @IsActive WHERE Id = @Id;
        IF @@ROWCOUNT <> 1 THROW 51005, N'رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.', 1;
        COMMIT TRANSACTION;
        SELECT @Id AS Id;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Inputs must pass unchanged Core MasterDataValidation.Normalize before this call.
-- Optional text NULLs map to empty strings, matching normalized V1.1.3 storage.
-- Update only approved editable fields; preserve the counter, bank account and currency.
-- This path never inserts a singleton or changes invoice numbering.
CREATE PROCEDURE dbo.SaveBaseCompanySettings
    @CompanyName nvarchar(max), @EconomicNumber nvarchar(max),
    @NationalIdentifier nvarchar(max), @PostalCode nvarchar(max),
    @Province nvarchar(max), @City nvarchar(max), @Address nvarchar(max), @Phone nvarchar(max),
    @BankName nvarchar(max), @BankInformation nvarchar(max),
    @IBAN nvarchar(max), @CardNumber nvarchar(max), @DefaultTaxBasisPoints bigint
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0 THROW 51002, N'تراکنش بیرونی در این مسیر مجاز نیست.', 1;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.AcquireBaseTextWriteLock;
        UPDATE dbo.CompanySettings SET CompanyName = @CompanyName,
            EconomicNumber = ISNULL(@EconomicNumber, N''),
            NationalIdentifier = ISNULL(@NationalIdentifier, N''),
            PostalCode = ISNULL(@PostalCode, N''),
            Province = ISNULL(@Province, N''), City = ISNULL(@City, N''),
            Address = ISNULL(@Address, N''), Phone = ISNULL(@Phone, N''),
            BankName = ISNULL(@BankName, N''), BankInformation = ISNULL(@BankInformation, N''),
            IBAN = ISNULL(@IBAN, N''), CardNumber = ISNULL(@CardNumber, N''),
            DefaultTaxBasisPoints = @DefaultTaxBasisPoints
        WHERE Id = 1;
        IF @@ROWCOUNT <> 1 THROW 51005, N'رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.', 1;
        COMMIT TRANSACTION;
        SELECT CONVERT(bigint, 1) AS Id;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

-- Matches GetCompanySettings: optional text NULLs map to empty strings;
-- NextInvoiceNumber remains nullable. Missing singleton is an error, never a default row.
CREATE PROCEDURE dbo.GetBaseCompanySettings
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SELECT ISNULL(CompanyName, N'') AS CompanyName,
        ISNULL(EconomicNumber, N'') AS EconomicNumber,
        ISNULL(NationalIdentifier, N'') AS NationalIdentifier,
        ISNULL(PostalCode, N'') AS PostalCode,
        ISNULL(Province, N'') AS Province, ISNULL(City, N'') AS City,
        ISNULL(Address, N'') AS Address, ISNULL(Phone, N'') AS Phone,
        ISNULL(BankName, N'') AS BankName, ISNULL(BankInformation, N'') AS BankInformation,
        ISNULL(IBAN, N'') AS IBAN, ISNULL(CardNumber, N'') AS CardNumber,
        DefaultTaxBasisPoints, NextInvoiceNumber
    FROM dbo.CompanySettings WHERE Id = 1;
    IF @@ROWCOUNT = 0
        THROW 51010, N'رکورد تنظیمات شرکت یافت نشد؛ برنامه را دوباره راه‌اندازی کنید.', 1;
END;
GO

-- Raw transport only: include inactive customers and preserve stored NULLs/text.
-- Pending C# adapter: V1.1.3 PersianInput.SearchKey(...).ToUpperInvariant() search,
-- NULL-to-empty model mapping, and SQLite ASCII-only NOCASE ordering by Name, then Id.
-- ORDER BY Id below is stable transport order, not final UI ordering.
CREATE PROCEDURE dbo.ListBaseCustomers
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Id, Name, PersonType, NationalIdentifier, EconomicNumber, PostalCode,
        Province, City, Address, Phone, Notes, IsActive
    FROM dbo.Customers
    ORDER BY Id;
END;
GO

-- Raw transport only: include inactive products; preserve stored text, NULLs and IDs.
-- Pending C# adapter: V1.1.3 SearchKey(...).ToUpperInvariant() search on Name/ProductCode,
-- NULL-to-empty model mapping, and SQLite ASCII-only NOCASE ordering by Name, then Id.
-- ORDER BY Id below is stable transport order, not final UI ordering.
CREATE PROCEDURE dbo.ListBaseProducts
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Id, Name, ProductCode, Sstid, Category, Unit, DefaultUnitPriceMinor, IsActive
    FROM dbo.Products
    ORDER BY Id;
END;
GO

-- GetUnits uses stored Name values. Include Id to preserve transport identity.
-- Pending C# adapter: original SQLite BINARY ordering by Name; no normalization.
-- ORDER BY Id below is stable transport order, not final UI ordering.
CREATE PROCEDURE dbo.ListBaseUnits
WITH EXECUTE AS OWNER
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Id, Name
    FROM dbo.Units
    ORDER BY Id;
END;
GO

-- No runtime principal is created or enrolled here. Never use db_owner/db_datawriter.
-- Ownership chaining/EXECUTE AS permits only the vetted module bodies to write.
CREATE ROLE TandisBaseApplication AUTHORIZATION dbo;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.CompanySettings TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.Customers TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.Products TO TandisBaseApplication;
DENY SELECT, INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP
    ON OBJECT::dbo.Units TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.AddBaseUnit TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveBaseProduct TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveBaseCustomer TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.SetBaseCustomerActive TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.SetBaseProductActive TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.GetBaseCompanySettings TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.SaveBaseCompanySettings TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.ListBaseCustomers TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.ListBaseProducts TO TandisBaseApplication;
GRANT EXECUTE ON OBJECT::dbo.ListBaseUnits TO TandisBaseApplication;
-- No direct/multi-row DML grant, no unit rename, product delete, import, invoice or
-- numbering procedures. Future write modules must acquire the SAME gate first;
-- multi-row writes require a separately reviewed ordered, all-or-nothing contract.
COMMIT TRANSACTION;
GO
