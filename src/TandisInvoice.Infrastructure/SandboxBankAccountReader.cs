using System.Data;
using System.Data.Common;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public interface ISandboxBankAccountReader { IReadOnlyList<CompanyBankAccount> Read(); }

public sealed class SandboxBankAccountReader(Func<DbConnection> factory, bool enabled = false) : ISandboxBankAccountReader
{
    public IReadOnlyList<CompanyBankAccount> Read()
    {
        if (!enabled) throw new InvalidOperationException("Sandbox bank reads disabled.");
        using var c = factory(); c.ConnectionString = SandboxDraftSqlStore.ConnectionString; c.Open();
        using var tx = c.BeginTransaction(IsolationLevel.Serializable);
        using var q = c.CreateCommand(); q.Transaction = tx; q.CommandType = CommandType.StoredProcedure; q.CommandTimeout = 15;
        q.CommandText = "dbo.OpenSandboxDraftTransaction";
        var allocate = q.CreateParameter(); allocate.ParameterName = "@Allocate"; allocate.DbType = DbType.Boolean; allocate.Value = false; q.Parameters.Add(allocate);
        var id = q.CreateParameter(); id.ParameterName = "@Id"; id.DbType = DbType.Int64; id.Direction = ParameterDirection.Output; q.Parameters.Add(id);
        q.ExecuteNonQuery(); q.Parameters.Clear(); q.CommandText = "dbo.ListSandboxBankAccounts";
        var rows = new List<CompanyBankAccount>();
        using (var reader = q.ExecuteReader())
            while (reader.Read()) rows.Add(ReadRow(reader));
        tx.Commit(); return rows;
    }

    public static CompanyBankAccount ReadRow(DbDataReader row) => new()
    {
        Id = row.GetInt64(0), BankName = row.GetString(1), IBAN = row.GetString(2), CardNumber = row.GetString(3),
        IsDefault = row.GetBoolean(4), Revision = row.GetInt64(5), Information = row.GetString(6)
    };
}
