using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public interface IIdempotentSandboxBankStore
{
    Task<CompanyBankAccount> SaveOnceAsync(Guid key, BankSaveRequest normalized, string actor, CancellationToken cancellationToken = default);
}
public sealed class BankRequestConflictException : Exception { }

// Unexecuted migration 012 contract. Never calls deferred 004 or falls back to direct DML.
public sealed class IdempotentSandboxBankStore(Func<DbConnection> factory, bool enabled = false) : IIdempotentSandboxBankStore
{
    public async Task<CompanyBankAccount> SaveOnceAsync(Guid key, BankSaveRequest normalized, string actor, CancellationToken cancellationToken = default)
    {
        if (!enabled) throw new InvalidOperationException("Bank writes disabled.");
        if (key == Guid.Empty || string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Trusted actor/key required.");
        await using var c = factory(); c.ConnectionString = SandboxDraftSqlStore.ConnectionString;
        await c.OpenAsync(cancellationToken);
        await using var q = c.CreateCommand(); q.CommandType = CommandType.StoredProcedure; q.CommandTimeout = 20;
        q.CommandText = "dbo.SaveSandboxBankAccount";
        void Add(string name, DbType type, object value)
        { var p = q.CreateParameter(); p.ParameterName = name; p.DbType = type; p.Value = value; if (type == DbType.String) p.Size = -1; q.Parameters.Add(p); }
        Add("@RequestKey", DbType.Guid, key); Add("@Actor", DbType.String, actor);
        Add("@Payload", DbType.String, DraftStorageJson.Encode(normalized));
        try
        {
            var json = (string?)await q.ExecuteScalarAsync(cancellationToken) ?? throw new DataException("Missing bank result.");
            return JsonSerializer.Deserialize<CompanyBankAccount>(json, DraftStorageJson.Options) ?? throw new DataException("Missing bank result.");
        }
        catch (DbException e) when (e.GetType().GetProperty("Number")?.GetValue(e) is 52203) { throw new BankRevisionConflictException(); }
        catch (DbException e) when (e.GetType().GetProperty("Number")?.GetValue(e) is 52204) { throw new BankRequestConflictException(); }
        catch (DbException e) when (e.GetType().GetProperty("Number")?.GetValue(e) is 52201)
        { throw new DataValidationException("شناسهٔ تاریخی یا ساختار درخواست حساب نیاز به بررسی دارد؛ چیزی ذخیره نشد."); }
    }
}
