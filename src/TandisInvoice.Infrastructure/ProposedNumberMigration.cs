using Microsoft.Data.Sqlite;
namespace TandisInvoice.Infrastructure;

internal static class ProposedNumberMigration
{
    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE Invoices ADD COLUMN ProposedInvoiceNumber INTEGER
                CHECK (ProposedInvoiceNumber IS NULL OR ProposedInvoiceNumber > 0);
            CREATE TRIGGER Invoices_ProposedNumberImmutable BEFORE UPDATE OF ProposedInvoiceNumber ON Invoices
            WHEN OLD.Status <> 'Draft'
            BEGIN SELECT RAISE(ABORT,'Finalized invoice data is immutable.'); END;
            """;
        command.ExecuteNonQuery();
    }
}
