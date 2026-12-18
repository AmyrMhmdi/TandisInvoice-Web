using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

internal static class UnitsMigration
{
    internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE Units (
                Id INTEGER PRIMARY KEY,
                Name TEXT NOT NULL UNIQUE CHECK (length(trim(Name)) > 0 AND Name = trim(Name)),
                CreatedAt TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
            ) STRICT;
            """;
        command.ExecuteNonQuery();
        var names = new HashSet<string>(StringComparer.Ordinal) { "عدد", "متر مربع" };
        command.CommandText = "SELECT DISTINCT Unit FROM Products";
        using (var reader = command.ExecuteReader())
            while (reader.Read()) names.Add(UnitNames.Normalize(reader.GetString(0)));
        command.CommandText = "INSERT INTO Units (Name) VALUES ($name)";
        var name = command.Parameters.Add("$name", SqliteType.Text);
        foreach (var value in names) { name.Value = value; command.ExecuteNonQuery(); }
        // Products.Unit and all invoice snapshot strings are deliberately left untouched.
    }
}
