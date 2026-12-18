namespace TandisInvoice.Infrastructure;

internal static class InitialSchema
{
    // Money: integer minor currency units; quantity: millionths; tax rate: basis points.
    // No REAL values are used for financial data. All timestamps are UTC ISO 8601 text.
    internal const string Sql = """
        CREATE TABLE CompanySettings (
            Id INTEGER PRIMARY KEY CHECK (Id = 1),
            CompanyName TEXT NOT NULL DEFAULT '',
            EconomicNumber TEXT, NationalIdentifier TEXT, PostalCode TEXT,
            Province TEXT, County TEXT, City TEXT, Address TEXT, Phone TEXT,
            BankName TEXT, BankAccountNumber TEXT, BankInformation TEXT, IBAN TEXT, CardNumber TEXT,
            CurrencyCode TEXT NOT NULL DEFAULT 'IRR',
            DefaultTaxBasisPoints INTEGER NOT NULL DEFAULT 0 CHECK (DefaultTaxBasisPoints BETWEEN 0 AND 10000),
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
        ) STRICT;
        INSERT INTO CompanySettings (Id) VALUES (1);

        CREATE TABLE Customers (
            Id INTEGER PRIMARY KEY,
            Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
            PersonType TEXT CHECK (PersonType IN ('Natural','Legal')),
            NationalIdentifier TEXT, EconomicNumber TEXT, PostalCode TEXT,
            Province TEXT, County TEXT, City TEXT, Address TEXT, Phone TEXT, Notes TEXT,
            IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0,1)),
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
        ) STRICT;

        CREATE TABLE Products (
            Id INTEGER PRIMARY KEY,
            Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
            ProductCode TEXT UNIQUE CHECK (ProductCode IS NULL OR length(trim(ProductCode)) > 0),
            Unit TEXT NOT NULL CHECK (length(trim(Unit)) > 0),
            DefaultUnitPriceMinor INTEGER NOT NULL DEFAULT 0 CHECK (DefaultUnitPriceMinor >= 0),
            IsActive INTEGER NOT NULL DEFAULT 1 CHECK (IsActive IN (0,1)),
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
        ) STRICT;

        CREATE TABLE Invoices (
            Id INTEGER PRIMARY KEY,
            InvoiceNumber TEXT NOT NULL UNIQUE CHECK (length(trim(InvoiceNumber)) > 0 AND InvoiceNumber = trim(InvoiceNumber)),
            Status TEXT NOT NULL DEFAULT 'Draft' CHECK (Status IN ('Draft','Issued','Cancelled')),
            CustomerId INTEGER REFERENCES Customers(Id) ON DELETE RESTRICT,
            CustomerNameSnapshot TEXT NOT NULL,
            CustomerPersonTypeSnapshot TEXT, CustomerNationalIdentifierSnapshot TEXT,
            CustomerEconomicNumberSnapshot TEXT, CustomerPostalCodeSnapshot TEXT,
            CustomerProvinceSnapshot TEXT, CustomerCountySnapshot TEXT, CustomerCitySnapshot TEXT,
            CustomerAddressSnapshot TEXT, CustomerPhoneSnapshot TEXT,
            CompanySnapshotJson TEXT CHECK (CompanySnapshotJson IS NULL OR json_valid(CompanySnapshotJson)),
            CurrencyCode TEXT NOT NULL DEFAULT 'IRR',
            InvoiceDate TEXT NOT NULL, IssuedAt TEXT,
            SubtotalMinor INTEGER NOT NULL DEFAULT 0 CHECK (SubtotalMinor >= 0),
            DiscountMinor INTEGER NOT NULL DEFAULT 0 CHECK (DiscountMinor >= 0 AND DiscountMinor <= SubtotalMinor),
            TaxMinor INTEGER NOT NULL DEFAULT 0 CHECK (TaxMinor >= 0),
            TotalMinor INTEGER NOT NULL DEFAULT 0 CHECK (TotalMinor = SubtotalMinor - DiscountMinor + TaxMinor),
            CancelledAt TEXT, CancellationReason TEXT, CancelledBy TEXT,
            ReplacesInvoiceId INTEGER REFERENCES Invoices(Id) ON DELETE RESTRICT CHECK (ReplacesInvoiceId <> Id),
            Notes TEXT,
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            CHECK (Status <> 'Issued' OR (IssuedAt IS NOT NULL AND length(trim(CustomerNameSnapshot)) > 0)),
            CHECK ((Status = 'Cancelled' AND CancelledAt IS NOT NULL AND length(trim(CancellationReason)) > 0 AND length(trim(CancelledBy)) > 0 AND CancellationReason IS NOT NULL AND CancelledBy IS NOT NULL)
                OR (Status <> 'Cancelled' AND CancelledAt IS NULL AND CancellationReason IS NULL AND CancelledBy IS NULL))
        ) STRICT;
        CREATE INDEX IX_Invoices_CustomerId ON Invoices(CustomerId);
        CREATE INDEX IX_Invoices_ReplacesInvoiceId ON Invoices(ReplacesInvoiceId);
        CREATE INDEX IX_Invoices_Status_Date ON Invoices(Status, InvoiceDate);

        CREATE TABLE InvoiceItems (
            Id INTEGER PRIMARY KEY,
            InvoiceId INTEGER NOT NULL REFERENCES Invoices(Id) ON DELETE RESTRICT,
            LineNumber INTEGER NOT NULL CHECK (LineNumber > 0),
            ProductId INTEGER REFERENCES Products(Id) ON DELETE RESTRICT,
            ProductNameSnapshot TEXT NOT NULL CHECK (length(trim(ProductNameSnapshot)) > 0),
            ProductCodeSnapshot TEXT,
            UnitSnapshot TEXT NOT NULL CHECK (length(trim(UnitSnapshot)) > 0),
            QuantityMicros INTEGER NOT NULL CHECK (QuantityMicros > 0),
            UnitPriceMinor INTEGER NOT NULL CHECK (UnitPriceMinor >= 0),
            SubtotalMinor INTEGER NOT NULL CHECK (SubtotalMinor >= 0),
            DiscountMinor INTEGER NOT NULL DEFAULT 0 CHECK (DiscountMinor >= 0 AND DiscountMinor <= SubtotalMinor),
            TaxBasisPoints INTEGER NOT NULL DEFAULT 0 CHECK (TaxBasisPoints BETWEEN 0 AND 10000),
            TaxMinor INTEGER NOT NULL DEFAULT 0 CHECK (TaxMinor >= 0),
            TotalMinor INTEGER NOT NULL CHECK (TotalMinor = SubtotalMinor - DiscountMinor + TaxMinor),
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            UNIQUE (InvoiceId, LineNumber)
        ) STRICT;
        CREATE INDEX IX_InvoiceItems_ProductId ON InvoiceItems(ProductId);

        CREATE TABLE InvoiceStatusHistory (
            Id INTEGER PRIMARY KEY,
            InvoiceId INTEGER NOT NULL REFERENCES Invoices(Id) ON DELETE RESTRICT,
            PreviousStatus TEXT CHECK (PreviousStatus IN ('Draft','Issued','Cancelled')),
            NewStatus TEXT NOT NULL CHECK (NewStatus IN ('Draft','Issued','Cancelled')),
            ChangedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
            ChangedBy TEXT, Reason TEXT
        ) STRICT;
        CREATE INDEX IX_InvoiceStatusHistory_InvoiceId ON InvoiceStatusHistory(InvoiceId);

        CREATE TABLE AuditLogs (
            Id INTEGER PRIMARY KEY,
            EntityType TEXT NOT NULL, EntityId TEXT NOT NULL, Action TEXT NOT NULL,
            Actor TEXT, DetailsJson TEXT CHECK (DetailsJson IS NULL OR json_valid(DetailsJson)),
            CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
        ) STRICT;
        CREATE INDEX IX_AuditLogs_Entity ON AuditLogs(EntityType, EntityId);

        CREATE TRIGGER Invoices_NoDelete BEFORE DELETE ON Invoices
        BEGIN SELECT RAISE(ABORT, 'Invoices must be retained.'); END;
        CREATE TRIGGER Invoices_NumberImmutable BEFORE UPDATE OF InvoiceNumber ON Invoices
        WHEN NEW.InvoiceNumber <> OLD.InvoiceNumber
        BEGIN SELECT RAISE(ABORT, 'Invoice numbers cannot be changed or reused.'); END;
        CREATE TRIGGER Invoices_StatusTransition BEFORE UPDATE OF Status ON Invoices
        WHEN NEW.Status <> OLD.Status AND NOT (
            (OLD.Status = 'Draft' AND NEW.Status IN ('Issued','Cancelled')) OR
            (OLD.Status = 'Issued' AND NEW.Status = 'Cancelled'))
        BEGIN SELECT RAISE(ABORT, 'Invalid invoice status transition.'); END;

        CREATE TRIGGER Invoices_SnapshotsImmutable BEFORE UPDATE OF
            CustomerId, CustomerNameSnapshot, CustomerPersonTypeSnapshot, CustomerNationalIdentifierSnapshot,
            CustomerEconomicNumberSnapshot, CustomerPostalCodeSnapshot, CustomerProvinceSnapshot,
            CustomerCountySnapshot, CustomerCitySnapshot, CustomerAddressSnapshot, CustomerPhoneSnapshot,
            CompanySnapshotJson, CurrencyCode, InvoiceDate, IssuedAt, SubtotalMinor, DiscountMinor,
            TaxMinor, TotalMinor, ReplacesInvoiceId, CreatedAt ON Invoices
        WHEN OLD.Status <> 'Draft'
        BEGIN SELECT RAISE(ABORT, 'Finalized invoice data is immutable.'); END;
        CREATE TRIGGER InvoiceItems_InsertDraft BEFORE INSERT ON InvoiceItems
        WHEN (SELECT Status FROM Invoices WHERE Id = NEW.InvoiceId) <> 'Draft'
        BEGIN SELECT RAISE(ABORT, 'Only draft invoice items may be added.'); END;
        CREATE TRIGGER InvoiceItems_UpdateDraft BEFORE UPDATE ON InvoiceItems
        WHEN (SELECT Status FROM Invoices WHERE Id = OLD.InvoiceId) <> 'Draft'
          OR (SELECT Status FROM Invoices WHERE Id = NEW.InvoiceId) <> 'Draft'
        BEGIN SELECT RAISE(ABORT, 'Only draft invoice items may be changed.'); END;
        CREATE TRIGGER InvoiceItems_DeleteDraft BEFORE DELETE ON InvoiceItems
        WHEN (SELECT Status FROM Invoices WHERE Id = OLD.InvoiceId) <> 'Draft'
        BEGIN SELECT RAISE(ABORT, 'Finalized invoice items must be retained.'); END;
        CREATE TRIGGER CompanySettings_Touch AFTER UPDATE ON CompanySettings
        WHEN NEW.UpdatedAt = OLD.UpdatedAt
        BEGIN UPDATE CompanySettings SET UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE Id = NEW.Id; END;
        CREATE TRIGGER Customers_Touch AFTER UPDATE ON Customers
        WHEN NEW.UpdatedAt = OLD.UpdatedAt
        BEGIN UPDATE Customers SET UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE Id = NEW.Id; END;
        CREATE TRIGGER Products_Touch AFTER UPDATE ON Products
        WHEN NEW.UpdatedAt = OLD.UpdatedAt
        BEGIN UPDATE Products SET UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE Id = NEW.Id; END;
        CREATE TRIGGER InvoiceItems_Touch AFTER UPDATE ON InvoiceItems
        WHEN NEW.UpdatedAt = OLD.UpdatedAt
        BEGIN UPDATE InvoiceItems SET UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE Id = NEW.Id; END;
        CREATE TRIGGER Invoices_Touch AFTER UPDATE ON Invoices
        WHEN NEW.UpdatedAt = OLD.UpdatedAt
        BEGIN UPDATE Invoices SET UpdatedAt = strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE Id = NEW.Id; END;

        CREATE TRIGGER Invoices_HistoryInsert AFTER INSERT ON Invoices
        BEGIN
            INSERT INTO InvoiceStatusHistory (InvoiceId, NewStatus, ChangedBy, Reason)
            VALUES (NEW.Id, NEW.Status, NEW.CancelledBy, NEW.CancellationReason);
        END;
        CREATE TRIGGER Invoices_HistoryUpdate AFTER UPDATE OF Status ON Invoices
        WHEN NEW.Status <> OLD.Status
        BEGIN
            INSERT INTO InvoiceStatusHistory (InvoiceId, PreviousStatus, NewStatus, ChangedBy, Reason)
            VALUES (NEW.Id, OLD.Status, NEW.Status, NEW.CancelledBy, NEW.CancellationReason);
        END;
        CREATE TRIGGER History_NoDelete BEFORE DELETE ON InvoiceStatusHistory
        BEGIN SELECT RAISE(ABORT, 'Status history is append-only.'); END;
        CREATE TRIGGER History_NoUpdate BEFORE UPDATE ON InvoiceStatusHistory
        BEGIN SELECT RAISE(ABORT, 'Status history is append-only.'); END;
        CREATE TRIGGER Audit_NoDelete BEFORE DELETE ON AuditLogs
        BEGIN SELECT RAISE(ABORT, 'Audit logs are append-only.'); END;
        CREATE TRIGGER Audit_NoUpdate BEFORE UPDATE ON AuditLogs
        BEGIN SELECT RAISE(ABORT, 'Audit logs are append-only.'); END;
        """;
}
