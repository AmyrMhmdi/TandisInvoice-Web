using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class SandboxIssueTests
{
    [Fact] public void CatalogReadsSingleAndMultipleSqlJsonChunksInOrder()
    {
        var buyer="خریدار "+new string('ب',2050);
        var json="{\"Customers\":[{\"Id\":\"9007199254740993\",\"Name\":\""+buyer+"\"}],\"Products\":[{\"Id\":\"7\",\"Name\":\"کالا\"}]}";
        foreach(var size in new[]{json.Length,2033})
        {
            using var table=new System.Data.DataTable();table.Columns.Add("Json",typeof(string));
            for(var offset=0;offset<json.Length;offset+=size)table.Rows.Add(json.Substring(offset,Math.Min(size,json.Length-offset)));
            using var reader=table.CreateDataReader();var catalog=SandboxInvoiceCatalog.Decode(reader);
            Assert.Equal(9007199254740993L,Assert.Single(catalog.Customers).Id);
            Assert.Equal(buyer,catalog.Customers[0].Name);
            Assert.Equal(7,Assert.Single(catalog.Products).Id);Assert.Equal("کالا",catalog.Products[0].Name);
        }
    }
    private const string Actor = "DEMO authenticated staff";
    [Fact] public void SqlEmptyCollectionsMapToEmptyArrays()
    {
        var catalog=SandboxInvoiceCatalog.Decode("{\"Customers\":null,\"Products\":null}");
        Assert.Empty(catalog.Customers);Assert.Empty(catalog.Products);
        var context=SandboxIssueSqlStore.DecodeContext("{\"Next\":\"2129\",\"CustomerExists\":true,\"CompanyJson\":\"{}\",\"Bank\":null,\"Numbered\":null,\"Historical\":null}");
        Assert.Empty(context.Numbered);Assert.Empty(context.Historical);Assert.Equal(2129,context.Next);
    }
    [Fact] public void SqlNonemptyCollectionsPreserveInt64AndUnicode()
    {
        var catalog=SandboxInvoiceCatalog.Decode("{\"Customers\":[{\"Id\":\"9007199254740993\",\"Name\":\"DEMO خریدار\"}],\"Products\":[]}");
        Assert.Equal(9007199254740993,Assert.Single(catalog.Customers).Id);
        Assert.Equal("DEMO خریدار",catalog.Customers[0].Name);
        var context=SandboxIssueSqlStore.DecodeContext("{\"Next\":\"2129\",\"CustomerExists\":true,\"CompanyJson\":\"{}\",\"Bank\":null,\"Numbered\":[{\"Id\":\"9\",\"Number\":\"۰۰۱\"}],\"Historical\":[{\"Number\":\"2128\"}]}");
        Assert.Equal("۰۰۱",Assert.Single(context.Numbered).Number);Assert.Equal(2128,Assert.Single(context.Historical).Number);
    }
    private static readonly DateTimeOffset At = new(2026,11,15,0,0,0,TimeSpan.Zero);
    private static InvoiceDocument Draft() => new()
    {
        Id=9, Revision=4, Date=new(2026,11,15), TaxBasisPoints=1000,
        Customer=new() { CustomerId=1,Name="DEMO خریدار",County="DEMO legacy" },
        CompanySnapshotJson="{\"CompanyName\":\"old DEMO\"}",
        Items=[new() { ProductId=7,ProductName="DEMO کالا",Unit="عدد",QuantityMicros=1234567,UnitPriceRials=1000000,DiscountRials=34567 }]
    };
    [Fact] public void PreviewUsesCoreAndDoesNotConsumeNumberOrWrite()
    {
        var store=new Memory(); var result=new SandboxIssueApplication(store).Preview(9,4,Actor);
        Assert.Equal("2129",result.InvoiceNumber); Assert.Equal(1320000,result.Totals.Final);
        Assert.Equal(4,store.Document.Revision); Assert.Equal(2129,store.Counter); Assert.Equal(0,store.Audits);
    }
    [Fact] public void IssueAndExactRetryReturnOriginalResponseWithSingleAtomicAudit()
    {
        var store=new Memory(); var app=new SandboxIssueApplication(store); var key=Guid.Parse("10000000-0000-0000-0000-000000000001");
        var request=new SavedIssueRequest(9,4,"2129");
        var saved=app.Issue(key,request,Actor,At);
        var retry=app.Issue(key,request,Actor,At.AddDays(1));
        Assert.Equal(DraftStorageJson.Encode(saved),DraftStorageJson.Encode(retry));
        Assert.Equal(InvoiceStatus.Issued,saved.Status); Assert.Equal(6,saved.Revision);
        Assert.True(InvoicePrintFormat.HideSupplementaryFields(saved.CompanySnapshotJson));
        Assert.Equal("DEMO legacy",saved.Customer.County); Assert.Equal(1320000,saved.Totals.Final);
        Assert.Equal(new LineAmounts(1234567,34567,1200000,120000,1320000),Assert.Single(saved.Items).StoredAmounts);
        Assert.Equal(2130,store.Counter); Assert.Equal(1,store.Audits); Assert.Equal(1,store.History); Assert.Equal(1,store.Requests);
    }
    [Fact] public void KeyCannotBeReusedWithDifferentActorOrPayload()
    {
        var store=new Memory();var app=new SandboxIssueApplication(store);var key=Guid.NewGuid();var request=new SavedIssueRequest(9,4,"2129");
        app.Issue(key,request,Actor,At);
        Assert.Throws<DraftRequestConflictException>(()=>app.Issue(key,request,"another DEMO actor",At));
        Assert.Throws<DraftRequestConflictException>(()=>app.Issue(key,request with {ConfirmedNumber="2130"},Actor,At));
        Assert.Equal(1,store.Audits);
    }
    [Fact] public async Task TwoAttemptsOnSameSavedDraftOnlyOneIssues()
    {
        var store=new Memory();var app=new SandboxIssueApplication(store);
        async Task<bool> Attempt() => await Task.Run(()=>
        { try {app.Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At);return true;} catch(DataValidationException){return false;} });
        var result=await Task.WhenAll(Attempt(),Attempt());
        Assert.Single(result,x=>x);Assert.Single(result,x=>!x);Assert.Equal(1,store.Audits);Assert.Equal(2130,store.Counter);
    }
    [Fact] public void FailureAfterTransitionRollsBackDocumentCounterAuditAndRequest()
    {
        var store=new Memory {FailCommit=true};var before=DraftStorageJson.Encode(store.Document);
        Assert.Throws<InvalidOperationException>(()=>new SandboxIssueApplication(store).Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At));
        Assert.Equal(before,DraftStorageJson.Encode(store.Document));Assert.Equal(2129,store.Counter);
        Assert.Equal(0,store.Audits);Assert.Equal(0,store.History);Assert.Equal(0,store.Requests);
    }
    [Theory] [InlineData(3)] [InlineData(5)]
    public void StaleRevisionCannotIssue(long revision)
    {
        var store=new Memory();Assert.Throws<DataValidationException>(()=>new SandboxIssueApplication(store).Issue(Guid.NewGuid(),new(9,revision,"2129"),Actor,At));
        Assert.Equal(0,store.Audits);Assert.Equal(2129,store.Counter);
    }
    [Fact] public void InvalidBuyerOrMissingCounterFailsClosed()
    {
        var store=new Memory {Counter=null};var app=new SandboxIssueApplication(store);
        Assert.Throws<DataValidationException>(()=>app.Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At));
        store.Counter=2129;store.Document=store.Document with {Customer=store.Document.Customer with {CustomerId=null}};
        Assert.Throws<DataValidationException>(()=>app.Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At));Assert.Equal(0,store.Audits);
    }
    [Fact] public void PrintProjectionPreservesSnapshotAndUsesExactCoreAmounts()
    {
        var d=Draft() with {Totals=new(1234567,34567,1200000,120000,1320000)};
        var before=DraftStorageJson.Encode(d);var p=InvoicePrintProjection.Create(d);
        Assert.Equal("1.234567",Assert.Single(p.Rows)[3]);Assert.Equal("1,320,000",p.Rows[0][10]);
        Assert.Equal("DEMO legacy",p.Buyer["شهرستان (تاریخی)"]);Assert.Equal("old DEMO",p.Seller["CompanyName"]);
        Assert.Equal("1405/08/24",p.Date);Assert.Equal(before,DraftStorageJson.Encode(d));
    }
    [Theory]
    [InlineData(1,0)][InlineData(2,0)][InlineData(1,1)][InlineData(2,1)][InlineData(1,2)][InlineData(2,2)]
    public void ReconstructionBankPreservesSelectedAccountSnapshotAndPrintFormat(long bankId,int format)
    {
        var store=ReconstructionMemory(bankId,format);var before=store.Document.CompanySnapshotJson;
        // Existing saved snapshots keep their historical rendering; only finalization stamps version 2.
        Assert.Equal(format==2,InvoicePrintProjection.Create(store.Document).HideSupplementaryFields);
        var result=new SandboxIssueApplication(store).Reconstruct(Guid.NewGuid(),new(9,4,"1002"),Actor,At,"reconstruct");
        var bank=store.Banks[bankId];using var snapshot=System.Text.Json.JsonDocument.Parse(result.CompanySnapshotJson);
        Assert.Equal(bankId,result.BankAccountId);Assert.Equal(bankId,store.LastSelectedBank);
        Assert.Equal(bank.BankName,snapshot.RootElement.GetProperty("BankName").GetString());
        Assert.Equal(bank.IBAN,snapshot.RootElement.GetProperty("IBAN").GetString());
        Assert.Equal(bank.CardNumber,snapshot.RootElement.GetProperty("CardNumber").GetString());
        Assert.Equal(bank.Information,snapshot.RootElement.GetProperty("BankInformation").GetString());
        using var original=System.Text.Json.JsonDocument.Parse(before);
        foreach(var property in original.RootElement.EnumerateObject().Where(p=>p.Name is not ("BankName" or "IBAN" or "CardNumber" or "BankInformation") && p.Name!=InvoicePrintFormat.VersionKey))
            Assert.Equal(property.Value.GetRawText(),snapshot.RootElement.GetProperty(property.Name).GetRawText());
        Assert.Equal(2,snapshot.RootElement.GetProperty(InvoicePrintFormat.VersionKey).GetInt32());
        Assert.Equal("1002",result.InvoiceNumber);Assert.Equal(1003,store.Counter);Assert.Equal(6,result.Items.Count);
        var print=InvoicePrintProjection.Create(result);Assert.True(print.HideSupplementaryFields);
        Assert.Contains(bank.IBAN,print.BankText);Assert.Contains(bank.CardNumber,print.BankText);
        Assert.Equal(6,print.Rows.Length);Assert.Equal(result.Totals.Final.ToString("N0",System.Globalization.CultureInfo.InvariantCulture),print.Totals[4]);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void ReconstructionBankNeverSubstitutesMissingOrMismatchedSelectedAccount(bool mismatched)
    {
        var store=ReconstructionMemory(1,2);var before=DraftStorageJson.Encode(store.Document);
        if(mismatched)store.Banks[1]=store.Banks[2];else store.Banks.Remove(1);
        Assert.Throws<DataValidationException>(()=>new SandboxIssueApplication(store).Reconstruct(Guid.NewGuid(),new(9,4,"1002"),Actor,At,"reconstruct"));
        Assert.Equal(before,DraftStorageJson.Encode(store.Document));Assert.Equal(0,store.Audits);Assert.Equal(1003,store.Counter);
    }
    [Fact] public void ReconstructionBankExactRetryIsStableAndDuplicateOrForeignActorIsRejected()
    {
        var store=ReconstructionMemory(1,2);var app=new SandboxIssueApplication(store);var key=Guid.NewGuid();var request=new SavedIssueRequest(9,4,"1002");
        var result=app.Reconstruct(key,request,Actor,At,"canonical");store.Banks[1]=store.Banks[1] with{IBAN="CHANGED-MASTER"};
        Assert.Equal(DraftStorageJson.Encode(result),DraftStorageJson.Encode(app.Reconstruct(key,request,Actor,At.AddDays(1),"canonical")));
        Assert.Throws<DataValidationException>(()=>app.Reconstruct(Guid.NewGuid(),request,Actor,At,"duplicate"));
        Assert.Throws<DraftRequestConflictException>(()=>app.Reconstruct(key,request,"other actor",At,"canonical"));
        Assert.Equal(1,store.Audits);Assert.Equal(1,store.Requests);Assert.Equal(1003,store.Counter);
    }
    [Fact] public void ReconstructionBankUsesTheNormalIssuanceBankCapture()
    {
        var reconstructed=ReconstructionMemory(2,2);var normal=ReconstructionMemory(2,2);normal.Reconstruction=false;normal.Counter=2129;
        var first=new SandboxIssueApplication(reconstructed).Reconstruct(Guid.NewGuid(),new(9,4,"1002"),Actor,At,"reconstruct");
        var second=new SandboxIssueApplication(normal).Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At);
        var a=InvoicePrintProjection.Create(first);var b=InvoicePrintProjection.Create(second);
        foreach(var field in new[]{"BankName","IBAN","CardNumber","BankInformation"})Assert.Equal(b.Seller[field],a.Seller[field]);
    }
    [Theory][InlineData(0)][InlineData(1)][InlineData(2)]
    public void ReconstructionPrintMatchesNormalIssueWithoutLosingStoredFields(int format)
    {
        var reconstructed=ReconstructionMemory(1,format);var normal=ReconstructionMemory(1,format);
        normal.Reconstruction=false;normal.Counter=2129;
        foreach(var store in new[]{reconstructed,normal})
            store.Document=store.Document with{ContractNumber="CONTRACT-123",Description="شرح محفوظ",Notes="یادداشت چاپی"};
        var first=new SandboxIssueApplication(reconstructed).Reconstruct(Guid.NewGuid(),new(9,4,"1002"),Actor,At,"reconstruct");
        var second=new SandboxIssueApplication(normal).Issue(Guid.NewGuid(),new(9,4,"2129"),Actor,At);
        var a=InvoicePrintProjection.Create(first);var b=InvoicePrintProjection.Create(second);
        foreach(var document in new[]{first,second})
        {
            Assert.Equal("CONTRACT-123",document.ContractNumber);Assert.Equal("شرح محفوظ",document.Description);
            Assert.Equal("یادداشت چاپی",document.Notes);Assert.Equal(1,document.BankAccountId);
        }
        Assert.Equal(first,reconstructed.Document);Assert.Equal(second,normal.Document);
        Assert.True(a.HideSupplementaryFields);Assert.Equal(b.HideSupplementaryFields,a.HideSupplementaryFields);
        Assert.Equal("CONTRACT-123",a.Contract);Assert.Equal(b.Contract,a.Contract);
        Assert.Equal("شرح محفوظ",a.Description);Assert.Equal(b.Description,a.Description);
        Assert.Contains("یادداشت چاپی",a.Notes);Assert.Equal(b.Notes,a.Notes);
        foreach(var field in new[]{"BankName","IBAN","CardNumber","BankInformation"})Assert.Equal(b.Seller[field],a.Seller[field]);
        Assert.Contains("بانک اول",a.BankText);Assert.Contains("IR-ONE",a.BankText);Assert.Contains("CARD-ONE",a.BankText);
        // Company names are intentionally historical on reconstruction, current on normal issuance.
        Assert.Equal("حساب اول",a.Seller["BankInformation"]);
    }
    private static Memory ReconstructionMemory(long bankId,int format)
    {
        var store=new Memory{Reconstruction=true,Counter=1003};
        var snapshot=new System.Text.Json.Nodes.JsonObject{["CompanyName"]="saved DEMO",["BankName"]="",["IBAN"]="",["CardNumber"]="",["BankInformation"]="",["NextInvoiceNumber"]=7,["EconomicNumber"]=null};
        if(format!=0)snapshot[InvoicePrintFormat.VersionKey]=format;
        store.Document=Draft() with{BankAccountId=bankId,CompanySnapshotJson=snapshot.ToJsonString(),Items=Enumerable.Range(0,6).Select(_=>Draft().Items[0]).ToArray()};
        store.Banks[1]=new(1,"بانک اول","IR-ONE","CARD-ONE","حساب اول");store.Banks[2]=new(2,"بانک دوم","IR-TWO","CARD-TWO","حساب دوم");store.DefaultBank=store.Banks[2];return store;
    }
    // Test-only copy-on-commit transaction; never registered with the host.
    private sealed class Memory : ISandboxIssueStorage
    {
        private readonly object gate=new();
        public InvoiceDocument Document=Draft();public long? Counter=2129;public int Audits,History;
        public bool FailCommit;
        public bool Reconstruction;public Dictionary<long,IssueBank> Banks=[];public IssueBank? DefaultBank;public long? LastSelectedBank;
        private Dictionary<Guid,(string Actor,string Request,InvoiceDocument Result)> keys=[];
        public int Requests=>keys.Count;
        public T Atomic<T>(Func<ISandboxIssueSession,T> action)
        {
            lock(gate)
            {
                var tx=new Session(this,Document,Counter,new(keys));var result=action(tx);
                Document=tx.Document;Counter=tx.Counter;Audits=tx.Audits;History=tx.History;keys=tx.Keys;return result;
            }
        }
        private sealed class Session(Memory owner,InvoiceDocument document,long? counter,
            Dictionary<Guid,(string Actor,string Request,InvoiceDocument Result)> keys) : ISandboxIssueSession
        {
            public InvoiceDocument Document=document;public long? Counter=counter;public int Audits=owner.Audits,History=owner.History;
            public Dictionary<Guid,(string Actor,string Request,InvoiceDocument Result)> Keys=keys;
            public InvoiceDocument? Replay(Guid key,string actor,string request)
            {
                if(!Keys.TryGetValue(key,out var previous))return null;
                if(previous.Actor!=actor||previous.Request!=request)throw new DraftRequestConflictException();return previous.Result;
            }
            public InvoiceDocument? Read(long id)=>id!=Document.Id?null:owner.Reconstruction&&Document.Status==InvoiceStatus.Draft?Document with{InvoiceNumber="1002"}:Document;
            public SandboxIssueContext Context(long customer,long? bank)
            {
                owner.LastSelectedBank=bank;
                return new(Counter,true,owner.Reconstruction?Document.CompanySnapshotJson:"{\"CompanyName\":\"current DEMO\"}",bank is {} selected?owner.Banks.GetValueOrDefault(selected):owner.DefaultBank,
                    Document.InvoiceNumber is {} number ? [new(Document.Id,number)] : owner.Reconstruction?[new(Document.Id,"1002")]:[],[]);
            }
            public void Commit(Guid key,string actor,string request,InvoiceDocument before,InvoiceDocument issued,long? oldNext,long? next,DateTimeOffset at)
            {
                Document=issued;Counter=next;Audits++;History++;
                if(owner.FailCommit)throw new InvalidOperationException("Synthetic atomic failure after transition.");
                Keys.Add(key,(actor,request,issued));
            }
        }
    }
}
