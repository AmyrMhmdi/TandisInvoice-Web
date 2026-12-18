using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

// Fixed sandbox only. Transaction disposal rolls back; uncertain commits are NEVER retried here.
public sealed class SandboxInvoiceLifecycleStore(Func<DbConnection> factory,bool enabled=false,SandboxInvoiceOutputGate? output=null,bool atomicCorrection=false,bool includeReporting=false):IInvoiceLifecycleRepository
{
    public bool Available=>enabled;
    public bool AtomicCorrectionAvailable=>enabled&&atomicCorrection&&output is {Enabled:true};
    public IDisposable AcquireCorrectionGate(long id)=>AtomicCorrectionAvailable?output!.Acquire(id,true):throw new InvalidOperationException("Atomic correction is unavailable.");
    public string Blocker=>enabled?"":"SQL lifecycle storage is disabled.";
    public T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> action)
    {
        if(!enabled)throw new InvalidOperationException(Blocker);
        var borrowed=output?.Current;
        using var owned=borrowed is null?factory():null;
        var connection=borrowed??owned!;
        if(borrowed is null)
        {
            if(connection.State!=ConnectionState.Closed)throw new InvalidOperationException("A fresh connection is required.");
            connection.ConnectionString=SandboxDraftSqlStore.ConnectionString;connection.Open();
        }
        using var transaction=connection.BeginTransaction(IsolationLevel.Serializable);
        var session=new Session(connection,transaction,AtomicCorrectionAvailable,includeReporting);session.Gate(false);
        var result=action(session);transaction.Commit();return result;
    }
    private sealed class Session(DbConnection connection,DbTransaction transaction,bool atomicCorrection,bool includeReporting):IInvoiceLifecycleTransaction
    {
        private DbCommand Procedure(string name)
        {var c=connection.CreateCommand();c.Transaction=transaction;c.CommandType=CommandType.StoredProcedure;c.CommandText=name;c.CommandTimeout=30;return c;}
        private static DbParameter Add(DbCommand c,string name,DbType type,object? value)
        {var p=c.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value??DBNull.Value;if(type==DbType.String)p.Size=-1;c.Parameters.Add(p);return p;}
        public long Gate(bool allocate)
        {
            using var c=Procedure("dbo.OpenSandboxDraftTransaction");Add(c,"@Allocate",DbType.Boolean,allocate);
            var id=Add(c,"@Id",DbType.Int64,null);id.Direction=ParameterDirection.Output;c.ExecuteNonQuery();
            return allocate?Convert.ToInt64(id.Value,System.Globalization.CultureInfo.InvariantCulture):0;
        }
        public long AllocateDocumentId()=>Gate(true);
        public InvoicePersistenceDocument? Read(long id)
        {using var c=Procedure("dbo.ReadSandboxInvoice");Add(c,"@Id",DbType.Int64,id);using var r=c.ExecuteReader();return r.Read()?DraftStorageJson.Decode(r.GetString(0)):null;}
        public InvoicePersistenceDocument? Replay(Guid key,string actor,string payload)
        {
            using var c=Procedure("dbo.ReadSandboxLifecycleRequest");Add(c,"@Key",DbType.Guid,key);Add(c,"@Actor",DbType.String,actor);Add(c,"@Payload",DbType.String,payload);
            try{using var r=c.ExecuteReader();return r.Read()?DraftStorageJson.Decode(r.GetString(0)):null;}
            catch(DbException e)when(Number(e)==52602){throw new InvoiceLifecycleRequestConflictException();}
        }
        public CorrectionEligibility Eligibility(long id,DateOnly today)
        {
            using var c=Procedure("dbo.ReadSandboxLifecycleEligibility");Add(c,"@Id",DbType.Int64,id);
            using var r=c.ExecuteReader();if(!r.Read())throw new InvoiceLifecycleConflictException();
            return new(Enum.Parse<InvoiceStatus>(r.GetString(0)),r.GetBoolean(1),false,r.GetBoolean(2),r.GetBoolean(3),
                DateOnly.FromDateTime(r.GetDateTime(4)),r.GetString(5),r.GetBoolean(6),today);
        }
        public IReadOnlyDictionary<long,string> TaxStatuses(IReadOnlyList<long> ids,DateOnly today)
        {
            if(!includeReporting)return ids.ToDictionary(id=>id,id=>Eligibility(id,today).TaxStatus);
            using var c=Procedure("dbo.ReadSandboxExcelContext");Add(c,"@Digest",DbType.Boolean,false);
            var state=JsonSerializer.Deserialize<Excel.ExcelPersistentState>((string)c.ExecuteScalar()!,DraftStorageJson.Options)??throw new InvalidOperationException("Reporting snapshot missing.");
            return InvoiceLocalTaxStatus.OriginalStatuses(ids,state.Reporting??[]);
        }
        public IReadOnlyList<InvoiceLifecycleArchive> History(long id)
        {
            using var c=Procedure("dbo.ReadSandboxLifecycleArchive");Add(c,"@Id",DbType.Int64,id);
            using var r=c.ExecuteReader();var result=new List<InvoiceLifecycleArchive>();
            while(r.Read())
            {
                var a=JsonSerializer.Deserialize<InvoiceLifecycleArchive>(r.GetString(0),DraftStorageJson.Options)??throw new InvalidOperationException("Missing archive.");
                if(InvoiceLifecycleRules.Hash(a.BeforeJson)!=a.BeforeHash||InvoiceLifecycleRules.Hash(a.AfterJson)!=a.AfterHash)
                    throw new TandisInvoice.Core.DataValidationException("Lifecycle archive hash mismatch.");
                _=DraftStorageJson.Decode(a.BeforeJson);_=DraftStorageJson.Decode(a.AfterJson);result.Add(a);
            }
            return result;
        }
        public void VerifyArchive(long id)=>_=History(id);
        public void Commit(Guid key,string actor,string payload,InvoiceLifecycleCommit commit)
        {
            using var c=Procedure(atomicCorrection&&commit.Archive.Action=="InvoiceCorrected"
                ?"dbo.CommitSandboxRoutineInvoiceCorrection":"dbo.CommitSandboxInvoiceLifecycle");
            Add(c,"@Key",DbType.Guid,key);Add(c,"@Actor",DbType.String,actor);Add(c,"@Payload",DbType.String,payload);
            Add(c,"@Before",DbType.String,InvoiceLifecycleRules.Encode(commit.Before));Add(c,"@After",DbType.String,InvoiceLifecycleRules.Encode(commit.After));
            Add(c,"@Archive",DbType.String,DraftStorageJson.Encode(commit.Archive));
            Add(c,"@ParentAfter",DbType.String,commit.ParentAfter is null?null:InvoiceLifecycleRules.Encode(commit.ParentAfter));
            try{c.ExecuteNonQuery();}
            catch(DbException e)when(Number(e)==52602){throw new InvoiceLifecycleRequestConflictException();}
            catch(DbException e)when(Number(e)==52603){throw new InvoiceLifecycleConflictException();}
        }
        private static int Number(DbException e)=>e.GetType().GetProperty("Number")?.GetValue(e) is int n?n:0;
    }
}
