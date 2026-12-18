using Microsoft.Data.Sqlite;

namespace TandisInvoice.Infrastructure;

internal static class ProductSstidMigration
{
    internal static bool HasSchema(SqliteConnection connection,SqliteTransaction? transaction=null)
    {
        using var command=connection.CreateCommand();command.Transaction=transaction;
        command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='ProductSstidSchema'";
        return Convert.ToInt64(command.ExecuteScalar())==1;
    }
    internal static void Apply(SqliteConnection connection,SqliteTransaction transaction)
    {
        if(HasSchema(connection,transaction))return;
        using var command=connection.CreateCommand();command.Transaction=transaction;
        command.CommandText="""
            ALTER TABLE Products ADD COLUMN Sstid TEXT NOT NULL DEFAULT '' CHECK(Sstid='' OR (length(Sstid)=13 AND Sstid NOT GLOB '*[^0-9]*'));
            ALTER TABLE InvoiceItems ADD COLUMN SstidSnapshot TEXT NOT NULL DEFAULT '' CHECK(SstidSnapshot='' OR (length(SstidSnapshot)=13 AND SstidSnapshot NOT GLOB '*[^0-9]*'));
            CREATE TABLE ProductSstidSchema(Id INTEGER PRIMARY KEY CHECK(Id=1),Version INTEGER NOT NULL CHECK(Version=1)) STRICT;
            INSERT INTO ProductSstidSchema VALUES(1,1);
            """;
        command.ExecuteNonQuery();
    }
}
