using Microsoft.Data.Sqlite;
namespace TandisInvoice.Infrastructure;

internal static class CancellationMigration
{
    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            CREATE TRIGGER Invoices_CancelIssuedOnly BEFORE UPDATE OF Status ON Invoices
            WHEN NEW.Status='Cancelled' AND OLD.Status NOT IN ('Issued','Cancelled')
            BEGIN SELECT RAISE(ABORT,'Only issued invoices may be cancelled.'); END;
            CREATE TRIGGER Invoices_CancellationImmutable BEFORE UPDATE OF CancelledAt,CancellationReason,CancelledBy ON Invoices
            WHEN OLD.Status='Cancelled'
            BEGIN SELECT RAISE(ABORT,'Cancellation metadata is immutable.'); END;
            CREATE TRIGGER Invoices_ReplacementLinkImmutable BEFORE UPDATE OF ReplacesInvoiceId ON Invoices
            WHEN NEW.ReplacesInvoiceId IS NOT OLD.ReplacesInvoiceId
            BEGIN SELECT RAISE(ABORT,'Replacement relationships are immutable.'); END;
            """;
        command.ExecuteNonQuery();
    }
}
