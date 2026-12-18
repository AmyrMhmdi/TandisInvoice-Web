using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
namespace TandisInvoice.Infrastructure;

public sealed record ReconstructionRequest(long Id,long Revision,string Number,string TaxStatus,string Evidence);
// Read/calculate with the existing gate, then invoke ONE self-transactional SQL procedure.
// Revision/counter/ownership are checked again after SQL acquires its own gate.
public sealed class SandboxReconstructionStore(Func<DbConnection> factory,Guid key,ReconstructionRequest input,string actor,DateTimeOffset at):ISandboxIssueStorage
{
    public T Atomic<T>(Func<ISandboxIssueSession,T> action)
    {
        if(string.IsNullOrWhiteSpace(actor)||at==default||key==Guid.Empty||input.Id<=0||input.Revision<0||!long.TryParse(PersianInput.NormalizeDigits(input.Number),out var number)||number<=0
          ||input.TaxStatus is not ("اعلام شده" or "اعلام نشده")||string.IsNullOrWhiteSpace(input.Evidence)||input.Evidence.Length>1000)
            throw new DataValidationException("شماره، مدرک و وضعیت صریح مالیاتی برای بازسازی لازم است.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        DbCommand? pending=null;T result;
        try
        {
            using(var tx=c.BeginTransaction(IsolationLevel.Serializable))
            {
                var drafts=new SandboxDraftSqlStore.Session(c,tx);drafts.Gate(false);
                using var normal=new SandboxIssueSqlStore.Session(c,tx);
                var session=new ReconstructionSession(normal,number,input,q=>pending=q);
                result=action(session);tx.Commit();
            }
            if(pending is null)return result; // Exact replay; never recreate a claim.
            pending.Transaction=null;
            var response=(string?)pending.ExecuteScalar()??throw new InvalidOperationException("Missing reconstruction response.");
            return (T)(object)(JsonSerializer.Deserialize<InvoiceDocument>(response,DraftStorageJson.Options)??throw new InvalidOperationException("Invalid reconstruction response."));
        }
        finally{pending?.Dispose();}
    }
    private sealed class ReconstructionSession(SandboxIssueSqlStore.Session normal,long number,ReconstructionRequest input,Action<DbCommand> defer):ISandboxIssueSession
    {
        private InvoiceDocument? saved;
        public InvoiceDocument? Replay(Guid requestId,string who,string request)
        {
            using var q=normal.Procedure("dbo.ReadSandboxReconstructionRequest");normal.Add(q,"@RequestId",DbType.Guid,requestId);normal.Add(q,"@Actor",DbType.String,who);normal.Add(q,"@RequestJson",DbType.String,request);
            var response=q.ExecuteScalar() as string;return response is null?null:JsonSerializer.Deserialize<InvoiceDocument>(response,DraftStorageJson.Options);
        }
        public InvoiceDocument? Read(long id)
        {
            saved=normal.Read(id);
            if(saved is not null&&(saved.Status!=InvoiceStatus.Draft||saved.InvoiceNumber is not null))throw new DataValidationException("برای بازسازی یک پیش‌نویس جدید و بدون شماره ذخیره کنید.");
            return saved is null?null:saved with{InvoiceNumber=number.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        }
        public SandboxIssueContext Context(long customer,long? bank)
        {
            var value=normal.Context(customer,bank);
            return value with{CompanyJson=saved!.CompanySnapshotJson,Historical=value.Historical.Where(r=>r.Number!=number).ToArray(),Numbered=value.Numbered.Append(new(saved.Id,number.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray()};
        }
        public void Commit(Guid requestId,string who,string request,InvoiceDocument before,InvoiceDocument issued,long? oldNext,long? next,DateTimeOffset when)
        {
            var q=normal.IssueCommand(requestId,who,request,before,issued,oldNext,next,when,"dbo.CommitSandboxReconstruction");
            normal.Add(q,"@Evidence",DbType.String,input.Evidence);normal.Add(q,"@TaxStatus",DbType.String,input.TaxStatus);defer(q);
        }
    }
}

public sealed record ReconstructionCatalogSnapshot(JsonElement State,JsonElement Missing);
public static class ReconstructionCatalog
{
    public static ReconstructionCatalogSnapshot Read(Func<DbConnection> factory)
    {
        using var connection=factory();connection.ConnectionString=SandboxDraftSqlStore.ConnectionString;connection.Open();
        using var command=connection.CreateCommand();command.CommandType=CommandType.StoredProcedure;command.CommandText="dbo.ListRecoveryReservations";command.CommandTimeout=30;
        return Parse((string?)command.ExecuteScalar()??throw new InvalidOperationException("Recovery catalog unavailable."));
    }
    internal static ReconstructionCatalogSnapshot Parse(string text)
    {
        using var json=JsonDocument.Parse(text);var root=json.RootElement;
        if(!root.TryGetProperty("State",out var state)||state.ValueKind!=JsonValueKind.Object
            ||!state.TryGetProperty("Epoch",out var epoch)||!epoch.TryGetGuid(out var id)||id==Guid.Empty
            ||!state.TryGetProperty("Reconciled",out var reconciled)||reconciled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException("Recovery state is not verified.");
        // SQL FOR JSON omits an empty JSON_QUERY value. An empty reservation list is valid, not an error.
        var missing=root.TryGetProperty("Missing",out var rows)&&rows.ValueKind!=JsonValueKind.Null?rows.Clone():JsonSerializer.SerializeToElement(Array.Empty<object>());
        if(missing.ValueKind!=JsonValueKind.Array)throw new InvalidOperationException("Invalid recovery reservations.");
        return new(state.Clone(),missing);
    }
}
