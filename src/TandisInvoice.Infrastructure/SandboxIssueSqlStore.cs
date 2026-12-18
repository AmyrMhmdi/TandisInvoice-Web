using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

public sealed record IssueNumberRow(long Id, string Number);
public sealed record HistoricalNumberRow(long Number);
public sealed record IssueBank(long Id, string BankName, string IBAN, string CardNumber, string Information);
public sealed record SandboxIssueContext(long? Next, bool CustomerExists, string CompanyJson,
    IssueBank? Bank, IssueNumberRow[] Numbered, HistoricalNumberRow[] Historical);

public interface ISandboxIssueSession
{
    InvoiceDocument? Replay(Guid key, string actor, string request);
    InvoiceDocument? Read(long id);
    SandboxIssueContext Context(long customerId, long? bankId);
    void Commit(Guid key, string actor, string request, InvoiceDocument before,
        InvoiceDocument issued, long? oldNext, long? next, DateTimeOffset at);
}
public interface ISandboxIssueStorage
{
    T Atomic<T>(Func<ISandboxIssueSession, T> action);
}

// Same fixed local Windows-authenticated target and shared gate as draft saves.
// The application validates/calculates in Core; SQL owns atomic persistence.
public sealed class SandboxIssueSqlStore(Func<DbConnection> connectionFactory, bool enabled = false,Excel.IExcelIssueGuard? excelGuard=null) : ISandboxIssueStorage
{
    public static SandboxIssueContext DecodeContext(string json)
    {
        var context=JsonSerializer.Deserialize<SandboxIssueContext>(json,DraftStorageJson.Options)
            ?? throw new InvalidOperationException("Missing issue context.");
        return context with {Numbered=context.Numbered ?? [],Historical=context.Historical ?? []};
    }
    public T Atomic<T>(Func<ISandboxIssueSession, T> action)
    {
        if (!enabled) throw new InvalidOperationException("Sandbox issuance is disabled.");
        using var connection = connectionFactory();
        connection.ConnectionString = SandboxDraftSqlStore.ConnectionString;
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        using var session = new Session(connection, transaction,excelGuard);
        using (var gate = session.Procedure("dbo.OpenSandboxDraftTransaction"))
        {
            session.Add(gate, "@Allocate", DbType.Boolean, false);
            session.Add(gate, "@Id", DbType.Int64, DBNull.Value).Direction = ParameterDirection.Output;
            gate.ExecuteNonQuery(); // Existing module checks exact local target; no allocation.
        }
        var result = action(session);
        transaction.Commit(); // No retry; disposal rolls back every uncommitted change.
        return result;
    }

    internal sealed class Session(DbConnection connection, DbTransaction transaction,Excel.IExcelIssueGuard? guard=null) : ISandboxIssueSession,IDisposable
    {
        private Excel.IExcelIssueLease? workbook;
        private void VerifyWorkbook(){if(guard?.Enabled==true&&workbook is null)workbook=guard.Acquire(connection,transaction);}
        public void Dispose()=>workbook?.Dispose();
        public DbCommand Procedure(string name)
        {
            var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandType = CommandType.StoredProcedure; command.CommandText = name; command.CommandTimeout = 30;
            return command;
        }
        public DbParameter Add(DbCommand command, string name, DbType type, object? value)
        {
            var p = command.CreateParameter(); p.ParameterName = name; p.DbType = type; p.Value = value ?? DBNull.Value;
            if (type == DbType.String) p.Size = -1;
            command.Parameters.Add(p); return p;
        }
        public InvoiceDocument? Replay(Guid key, string actor, string request)
        {
            using var q = Procedure("dbo.ReadSandboxDraftRequest");
            Add(q, "@RequestId", DbType.Guid, key); Add(q, "@Actor", DbType.String, actor); Add(q, "@RequestJson", DbType.String, request);
            try
            {
                using var r = q.ExecuteReader();
                return r.Read() ? JsonSerializer.Deserialize<InvoiceDocument>(r.GetString(0), DraftStorageJson.Options)! : null;
            }
            catch (DbException e) when (Number(e) == 51312) { throw new DraftRequestConflictException(); }
        }
        public InvoiceDocument? Read(long id)
        {
            using var q = Procedure("dbo.ReadSandboxInvoice"); Add(q, "@Id", DbType.Int64, id);
            using var r = q.ExecuteReader(); return r.Read() ? DraftStorageJson.Decode(r.GetString(0)).Document : null;
        }
        public SandboxIssueContext Context(long customerId, long? bankId)
        {
            VerifyWorkbook();
            using var q = Procedure("dbo.ReadSandboxIssueContext");
            Add(q, "@CustomerId", DbType.Int64, customerId); Add(q, "@BankId", DbType.Int64, bankId);
            return DecodeContext((string)q.ExecuteScalar()!);
        }
        public void Commit(Guid key, string actor, string request, InvoiceDocument before,
            InvoiceDocument issued, long? oldNext, long? next, DateTimeOffset at)
        {
            VerifyWorkbook();var excel=guard?.Enabled==true;
            using var q = IssueCommand(key,actor,request,before,issued,oldNext,next,at,excel?"dbo.CommitSandboxIssueWithExcel":"dbo.CommitSandboxIssue");
            try { q.ExecuteNonQuery(); }
            catch (DbException e) when (Number(e) == 51411)
            { throw new TandisInvoice.Core.DataValidationException("فاکتور یا شمارهٔ بعدی تغییر کرده است؛ دوباره باز کنید و تأیید کنید."); }
        }
        internal DbCommand IssueCommand(Guid key,string actor,string request,InvoiceDocument before,InvoiceDocument issued,long? oldNext,long? next,DateTimeOffset at,string procedure)
        {
            var excel=procedure=="dbo.CommitSandboxIssueWithExcel";
            var q=Procedure(procedure);
            if(excel)Add(q,"@WorkbookHash",DbType.String,workbook?.WorkbookHash);
            Add(q, "@RequestId", DbType.Guid, key); Add(q, "@Actor", DbType.String, actor); Add(q, "@RequestJson", DbType.String, request);
            Add(q, "@Id", DbType.Int64, before.Id); Add(q, "@Revision", DbType.Int64, before.Revision);
            Add(q, "@OldNext", DbType.Int64, oldNext); Add(q, "@Next", DbType.Int64, next);
            Add(q, "@Number", DbType.Int64, long.Parse(TandisInvoice.Core.PersianInput.NormalizeDigits(issued.InvoiceNumber), System.Globalization.CultureInfo.InvariantCulture));
            Add(q, "@NumberText", DbType.String, issued.InvoiceNumber);
            Add(q, "@ResponseJson", DbType.String, DraftStorageJson.Encode(issued));
            Add(q, "@Snapshot", DbType.String, issued.CompanySnapshotJson); Add(q, "@BankId", DbType.Int64, issued.BankAccountId);
            Add(q, "@Totals", DbType.String, DraftStorageJson.Encode(issued.Totals));
            Add(q, "@At", DbType.String, at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
            return q;
        }
        private static int Number(DbException e) => e.GetType().GetProperty("Number")?.GetValue(e) is int n ? n : 0;
    }
}
