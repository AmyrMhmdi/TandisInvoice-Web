using System;
using System.Data;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

// Acceptance-only mode. MUST receive separate write approval: it stages cancellation
// of one NEW marker-bound DEMO, then deliberately faults BEFORE transaction commit.
// No general SQL, endpoint, migration or privilege change; no automatic retry.
internal static class LifecycleRollback
{
    internal static int Run(string idText,string revisionText,string marker,string keyText)
    {
        if(!OperatingSystem.IsWindows()){Console.Error.WriteLine("FAIL: Windows-only sandbox runner.");return 2;}
        try
        {
            Require(long.TryParse(idText,out var id)&&id>0&&long.TryParse(revisionText,out _)&&long.Parse(revisionText)>=0,"Invalid identity/revision.");
            var revision=long.Parse(revisionText);
            Require(Guid.TryParseExact(keyText,"D",out var key)&&key!=Guid.Empty,"Invalid rollback key.");
            Require(marker.StartsWith("DEMO-LIFECYCLE-014-",StringComparison.Ordinal)&&Guid.TryParseExact(marker[19..],"D",out _),"Exact NEW DEMO marker required.");
            using var identity=WindowsIdentity.GetCurrent();
            var actor=identity.Name;
            Require(string.Equals(identity.Name,Environment.MachineName+@"\TandisSandboxRunner",StringComparison.OrdinalIgnoreCase)
                &&!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),"Dedicated standard runner required.");
            using(var connection=new SqlConnection(SandboxDraftSqlStore.ConnectionString))
            {
                connection.Open();using var q=connection.CreateCommand();q.CommandTimeout=10;
                q.CommandText="""
                    SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),
                    CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),
                    ORIGINAL_LOGIN(),IS_SRVROLEMEMBER('sysadmin'),IS_ROLEMEMBER('db_owner'),IS_ROLEMEMBER('TandisSandboxDraftApplication'),
                    HAS_PERMS_BY_NAME('dbo.CommitSandboxInvoiceLifecycle','OBJECT','EXECUTE'),
                    HAS_PERMS_BY_NAME('dbo.SandboxInvoiceLifecycleEvents','OBJECT','UPDATE'),
                    HAS_PERMS_BY_NAME('dbo.SandboxInvoiceLifecycleEvents','OBJECT','DELETE'),
                    HAS_PERMS_BY_NAME('dbo.SandboxLifecycleCheckpoints','OBJECT','INSERT'),
                    HAS_PERMS_BY_NAME('dbo.Invoices','OBJECT','UPDATE')
                    """;
                using var r=q.ExecuteReader();Require(r.Read(),"Security context missing.");
                Require(r.GetString(0)=="TandisWeb_Sandbox"&&r.GetString(1)=="TANDIS_TEST"&&r.GetString(2).Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase)
                    &&r.GetString(3)=="Shared memory"&&r.GetString(4).Equals(identity.Name,StringComparison.OrdinalIgnoreCase),"Wrong SQL target/identity.");
                foreach(var i in new[]{5,6,9,10,11,12})Require(!r.IsDBNull(i)&&Convert.ToInt32(r.GetValue(i))==0,"Unexpected effective write/elevated permission.");
                foreach(var i in new[]{7,8})Require(!r.IsDBNull(i)&&Convert.ToInt32(r.GetValue(i))==1,"Required narrow role/EXEC missing.");
            }
            var storage=new SandboxInvoiceLifecycleStore(()=>new SqlConnection(),true);
            var before=storage.Atomic(tx=>{
                Require(tx.Replay(key,actor,"rollback-probe") is null,"Rollback key already used.");
                var d=tx.Read(id)??throw new InvalidOperationException("DEMO invoice missing.");
                Require(d.Document.Status==InvoiceStatus.Issued&&d.Document.Revision==revision&&d.Document.Notes==marker,"Only this session's NEW issued DEMO may be touched.");
                tx.VerifyArchive(id);return(d,History:DraftStorageJson.Encode(tx.History(id)));
            });
            var repository=new RollbackRepository(storage);
            try
            {
                _=new InvoiceLifecycleApplication(repository,new UnavailableInvoiceLifecycleBackup()).Execute(key,actor,
                    new("Cancel",id,revision,"DEMO deliberate rollback before commit",true,null),DateTimeOffset.UtcNow);
                throw new InvalidOperationException("Expected deliberate rollback did not occur.");
            }
            catch(ExpectedRollback){Require(repository.Staged,"No SQL mutation was staged; rollback not proven.");}
            SqlConnection.ClearAllPools(); // This process only; fresh physical read connection.
            storage.Atomic(tx=>{
                var after=tx.Read(id)??throw new InvalidOperationException("DEMO invoice disappeared.");
                Require(InvoiceLifecycleRules.Encode(before.d)==InvoiceLifecycleRules.Encode(after),"Rollback changed the invoice.");
                Require(before.History==DraftStorageJson.Encode(tx.History(id)),"Rollback changed archive history.");
                Require(tx.Replay(key,actor,"rollback-probe") is null,"Rolled-back request survived.");return true;
            });
            Console.WriteLine(JsonSerializer.Serialize(new{Result="PASS",StagedThenRolledBack=true,FreshReopenUnchanged=true,
                ArchiveUnchanged=true,NoRequest=true,EffectivePermissions=true,Id=idText,Key=keyText}));return 0;
        }
        catch(Exception e){Console.Error.WriteLine("FAIL: "+e.GetType().Name+" — "+e.Message);return 1;}
    }
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private sealed class ExpectedRollback:Exception{}
    private sealed class RollbackRepository(IInvoiceLifecycleRepository inner):IInvoiceLifecycleRepository
    {
        public bool Staged;public bool Available=>true;public string Blocker=>"";
        public T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> action)=>inner.Atomic<T>(tx=>{
            _=action(new Witness(tx,this));throw new ExpectedRollback();});
        private sealed class Witness(IInvoiceLifecycleTransaction inner,RollbackRepository owner):IInvoiceLifecycleTransaction
        {
            public InvoicePersistenceDocument? Replay(Guid key,string actor,string payload)=>inner.Replay(key,actor,payload);
            public InvoicePersistenceDocument? Read(long id)=>inner.Read(id);
            public CorrectionEligibility Eligibility(long id,DateOnly today)=>inner.Eligibility(id,today);
            public void VerifyArchive(long id)=>inner.VerifyArchive(id);
            public System.Collections.Generic.IReadOnlyList<InvoiceLifecycleArchive> History(long id)=>inner.History(id);
            public long AllocateDocumentId()=>throw new InvalidOperationException("Rollback cancellation must not allocate invoice IDs.");
            public void Commit(Guid key,string actor,string payload,InvoiceLifecycleCommit commit){inner.Commit(key,actor,payload,commit);owner.Staged=true;}
        }
    }
}
