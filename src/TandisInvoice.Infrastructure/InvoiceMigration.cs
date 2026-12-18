using Microsoft.Data.Sqlite;

namespace TandisInvoice.Infrastructure;

internal static class InvoiceMigration
{
    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var triggers = new List<(string Name, string Sql)>();
        command.CommandText = "SELECT name,sql FROM sqlite_master WHERE type='trigger'";
        using (var reader = command.ExecuteReader())
            while (reader.Read()) triggers.Add((reader.GetString(0), reader.GetString(1)));
        var indexes = new List<string>();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type='index' AND tbl_name='Invoices' AND sql IS NOT NULL";
        using (var reader = command.ExecuteReader()) while (reader.Read()) indexes.Add(reader.GetString(0));
        // Drop triggers within the same transaction, so table replacement cannot invalidate their references.
        foreach (var trigger in triggers) { command.CommandText = "DROP TRIGGER \"" + trigger.Name.Replace("\"", "\"\"") + "\""; command.ExecuteNonQuery(); }
        command.CommandText = """
            ALTER TABLE CompanySettings ADD COLUMN NextInvoiceNumber INTEGER CHECK (NextInvoiceNumber IS NULL OR NextInvoiceNumber > 0);
            CREATE TABLE Invoices_New (
                Id INTEGER PRIMARY KEY,
                InvoiceNumber TEXT UNIQUE CHECK (InvoiceNumber IS NULL OR (length(trim(InvoiceNumber))>0 AND InvoiceNumber=trim(InvoiceNumber))),
                Status TEXT NOT NULL DEFAULT 'Draft' CHECK (Status IN ('Draft','Issued','Cancelled')),
                CustomerId INTEGER REFERENCES Customers(Id) ON DELETE RESTRICT,
                CustomerNameSnapshot TEXT NOT NULL,
                CustomerPersonTypeSnapshot TEXT, CustomerNationalIdentifierSnapshot TEXT, CustomerEconomicNumberSnapshot TEXT,
                CustomerPostalCodeSnapshot TEXT, CustomerProvinceSnapshot TEXT, CustomerCountySnapshot TEXT,
                CustomerCitySnapshot TEXT, CustomerAddressSnapshot TEXT, CustomerPhoneSnapshot TEXT,
                CompanySnapshotJson TEXT CHECK (CompanySnapshotJson IS NULL OR json_valid(CompanySnapshotJson)),
                CurrencyCode TEXT NOT NULL DEFAULT 'IRR', InvoiceDate TEXT NOT NULL, IssuedAt TEXT, IssuedBy TEXT,
                SubtotalMinor INTEGER NOT NULL DEFAULT 0 CHECK (SubtotalMinor>=0),
                DiscountMinor INTEGER NOT NULL DEFAULT 0 CHECK (DiscountMinor>=0 AND DiscountMinor<=SubtotalMinor),
                TaxMinor INTEGER NOT NULL DEFAULT 0 CHECK (TaxMinor>=0),
                TotalMinor INTEGER NOT NULL DEFAULT 0 CHECK (TotalMinor=SubtotalMinor-DiscountMinor+TaxMinor),
                CancelledAt TEXT, CancellationReason TEXT, CancelledBy TEXT,
                ReplacesInvoiceId INTEGER REFERENCES Invoices(Id) ON DELETE RESTRICT CHECK (ReplacesInvoiceId<>Id), Notes TEXT,
                CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                UpdatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                ContractNumber TEXT NOT NULL DEFAULT '', Description TEXT NOT NULL DEFAULT '',
                SaleType TEXT NOT NULL DEFAULT 'Cash' CHECK (SaleType IN ('Cash','Credit')),
                AppliedTaxBasisPoints INTEGER NOT NULL DEFAULT 0 CHECK (AppliedTaxBasisPoints BETWEEN 0 AND 10000),
                ReportingYear INTEGER, ReportingPeriod INTEGER CHECK (ReportingPeriod BETWEEN 1 AND 4),
                Revision INTEGER NOT NULL DEFAULT 0 CHECK (Revision>=0),
                CHECK (Status<>'Issued' OR (InvoiceNumber IS NOT NULL AND IssuedAt IS NOT NULL AND length(trim(CustomerNameSnapshot))>0)),
                CHECK ((Status='Cancelled' AND CancelledAt IS NOT NULL AND CancellationReason IS NOT NULL AND length(trim(CancellationReason))>0
                    AND CancelledBy IS NOT NULL AND length(trim(CancelledBy))>0)
                    OR (Status<>'Cancelled' AND CancelledAt IS NULL AND CancellationReason IS NULL AND CancelledBy IS NULL))
            ) STRICT;
            """;
        command.ExecuteNonQuery();
        var columns = new List<string>();
        command.CommandText = "PRAGMA table_info(Invoices)";
        using (var reader = command.ExecuteReader()) while (reader.Read()) columns.Add("\"" + reader.GetString(1).Replace("\"", "\"\"") + "\"");
        var names = string.Join(",", columns);
        command.CommandText = $"INSERT INTO Invoices_New ({names}) SELECT {names} FROM Invoices; DROP TABLE Invoices; ALTER TABLE Invoices_New RENAME TO Invoices;";
        command.ExecuteNonQuery();
        command.CommandText = """
            UPDATE Invoices SET AppliedTaxBasisPoints=COALESCE((SELECT MIN(TaxBasisPoints) FROM InvoiceItems
                WHERE InvoiceId=Invoices.Id HAVING count(DISTINCT TaxBasisPoints)=1),0);
            """;
        command.ExecuteNonQuery();
        foreach (var sql in indexes) { command.CommandText = sql; command.ExecuteNonQuery(); }
        foreach (var trigger in triggers.Where(t => t.Name is not ("Invoices_NumberImmutable" or "Invoices_SnapshotsImmutable" or "Invoices_HistoryUpdate")))
        { command.CommandText = trigger.Sql; command.ExecuteNonQuery(); }
        command.CommandText = """
            CREATE TRIGGER Invoices_NumberImmutable BEFORE UPDATE OF InvoiceNumber ON Invoices
            WHEN OLD.InvoiceNumber IS NOT NULL AND NEW.InvoiceNumber IS NOT OLD.InvoiceNumber
            BEGIN SELECT RAISE(ABORT,'Invoice numbers cannot be changed or reused.'); END;
            CREATE TRIGGER Invoices_SnapshotsImmutable BEFORE UPDATE OF
                CustomerId,CustomerNameSnapshot,CustomerPersonTypeSnapshot,CustomerNationalIdentifierSnapshot,
                CustomerEconomicNumberSnapshot,CustomerPostalCodeSnapshot,CustomerProvinceSnapshot,CustomerCountySnapshot,
                CustomerCitySnapshot,CustomerAddressSnapshot,CustomerPhoneSnapshot,CompanySnapshotJson,CurrencyCode,
                InvoiceDate,IssuedAt,SubtotalMinor,DiscountMinor,TaxMinor,TotalMinor,ReplacesInvoiceId,CreatedAt,
                ContractNumber,Description,SaleType,AppliedTaxBasisPoints,ReportingYear,ReportingPeriod,Notes,Revision,IssuedBy ON Invoices
            WHEN OLD.Status<>'Draft'
            BEGIN SELECT RAISE(ABORT,'Finalized invoice data is immutable.'); END;
            CREATE TRIGGER Invoices_HistoryUpdate AFTER UPDATE OF Status ON Invoices WHEN NEW.Status<>OLD.Status
            BEGIN
                INSERT INTO InvoiceStatusHistory (InvoiceId,PreviousStatus,NewStatus,ChangedBy,Reason)
                VALUES (NEW.Id,OLD.Status,NEW.Status,CASE WHEN NEW.Status='Issued' THEN NEW.IssuedBy ELSE NEW.CancelledBy END,NEW.CancellationReason);
            END;
            """;
        command.ExecuteNonQuery();
    }
}
