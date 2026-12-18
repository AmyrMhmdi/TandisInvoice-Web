using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure.Excel;

public sealed record ExcelPreference(long Revision,string? TaxIdentifier,string? WorkbookPath,string? WorkbookHash);
public sealed record ExcelProductIdentifier(long Id,string? Sstid);
public sealed record ExcelReportingState(string Kind,long RecordId,string Status,long EverReported,long Revision);
public sealed record ExcelHistoricalRow(long Id,long BatchId,int SourceRow,string NumberKey,string Fingerprint,int Year,int Period,string InvoiceNumberOriginal,string Customer,string Status,string Contract,string Description,string DateText,long Net,long Tax,long Total,string Rate,string RawCellsJson);
public sealed record ExcelHistoricalDetail(long SummaryId,string SourceSha256,string SheetName,int ParserVersion,string SnapshotJson,string PayloadSha256,string ImportedAt,string ImportedBy,string Host,string BackupPath,string BackupManifestSha256);
public sealed record ExcelSyncRecord(long InvoiceId,long Revision,string SnapshotHash,string SnapshotJson,string WorkbookPath,string Status,string Error,string UpdatedAt,string? BaseHash,string? OutputHash,string? TemporaryPath,string? BackupPath,string? RetiredPath)
{public string? CurrentStatus {get;init;}}
public sealed record ExcelBackupReceipt(Guid ReceiptId,string Purpose,string StateHash,string ManifestName,string ManifestHash,string BackupHash,string VerifiedAt,string VerifiedBy);
public sealed record ExcelPersistentState(ExcelPreference Settings,ExcelProductIdentifier[] Products,ExcelHistoricalRow[] History,ExcelHistoricalDetail[] Details,ExcelSyncRecord[] Jobs,ExcelBackupReceipt[] Receipts,string? StateHash)
{public IssueNumberRow[] Numbered {get;init;}=[];public HistoricalNumberRow[] Reserved {get;init;}=[];public HistoricalNumberRow[] FinalizedReserved {get;init;}=[];public string[] VerifiedConnectionSources {get;init;}=[];public ExcelReportingState[] Reporting {get;init;}=[];}
public sealed record ExcelOutcome(long Revision,int Imported,int Skipped,int DetailCount,string Message);
public sealed class ExcelStaleException:Exception{}
public sealed class ExcelKeyConflictException:Exception{}
public sealed record ExcelMutation(string Kind,long OriginalRevision,JsonElement Data,Guid? BackupReceipt=null);
public interface IExcelTransaction
{
    ExcelPersistentState Read(bool digest=false);
    InvoicePersistenceDocument? ReadInvoice(long id)=>throw new InvalidOperationException("Invoice status reader unavailable.");
    ExcelOutcome? Replay(Guid key,string actor,string payload);
    ExcelOutcome Commit(Guid key,string actor,string payload,ExcelMutation mutation,DateTimeOffset at);
}
public interface IExcelPersistence { T Atomic<T>(Func<IExcelTransaction,T> action); }

// No direct table SQL; exactly the existing sandbox connection and transaction-owned write gate.
public sealed class SandboxExcelPersistence(Func<DbConnection> factory,bool enabled=false):IExcelPersistence
{
    public T Atomic<T>(Func<IExcelTransaction,T> action)
    {
        if(!enabled)throw new InvalidOperationException("Excel SQL storage is disabled; migration 016 is not assumed installed.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using(var q=c.CreateCommand())
        {
            q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandText="dbo.OpenSandboxDraftTransaction";q.CommandTimeout=30;
            Add(q,"@Allocate",DbType.Boolean,false);Add(q,"@Id",DbType.Int64,null).Direction=ParameterDirection.Output;q.ExecuteNonQuery();
        }
        var result=action(new Session(c,tx));tx.Commit();return result;
    }
    private sealed class Session(DbConnection c,DbTransaction tx):IExcelTransaction
    {
        private DbCommand Procedure(string name){var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandText=name;q.CommandTimeout=60;return q;}
        public ExcelPersistentState Read(bool digest=false)
        {
            using var q=Procedure("dbo.ReadSandboxExcelContext");Add(q,"@Digest",DbType.Boolean,digest);
            var s=JsonSerializer.Deserialize<ExcelPersistentState>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new InvalidOperationException("Excel context missing.");
            return s with{Products=s.Products??[],History=s.History??[],Details=s.Details??[],Jobs=s.Jobs??[],Receipts=s.Receipts??[],Numbered=s.Numbered??[],Reserved=s.Reserved??[],FinalizedReserved=s.FinalizedReserved??[],VerifiedConnectionSources=s.VerifiedConnectionSources??[],Reporting=s.Reporting??[]};
        }
        public InvoicePersistenceDocument? ReadInvoice(long id)
        {
            using var q=Procedure("dbo.ReadSandboxInvoice");Add(q,"@Id",DbType.Int64,id);
            var json=q.ExecuteScalar();return json is string text?DraftStorageJson.Decode(text):null;
        }
        public ExcelOutcome? Replay(Guid key,string actor,string payload)
        {
            using var q=Procedure("dbo.ReadSandboxExcelRequest");Add(q,"@Key",DbType.Guid,key);Add(q,"@Actor",DbType.String,actor);Add(q,"@Payload",DbType.String,payload);
            try{var result=q.ExecuteScalar();return result is string json?JsonSerializer.Deserialize<ExcelOutcome>(json,DraftStorageJson.Options):null;}
            catch(DbException e)when(Number(e)==52802){throw new ExcelKeyConflictException();}
        }
        public ExcelOutcome Commit(Guid key,string actor,string payload,ExcelMutation m,DateTimeOffset at)
        {
            using var q=Procedure("dbo.CommitSandboxExcel");Add(q,"@Key",DbType.Guid,key);Add(q,"@Actor",DbType.String,actor);Add(q,"@Payload",DbType.String,payload);
            Add(q,"@Kind",DbType.String,m.Kind);Add(q,"@OriginalRevision",DbType.Int64,m.OriginalRevision);Add(q,"@Data",DbType.String,m.Data.GetRawText());
            Add(q,"@Receipt",DbType.Guid,m.BackupReceipt);Add(q,"@At",DbType.String,InvoiceLifecycleRules.Utc(at));
            if(m.Kind=="Import"&&m.Data.TryGetProperty("SourceSheet",out var sheet)&&sheet.ValueKind==JsonValueKind.String)
                Add(q,"@ImportSourceSheet",DbType.String,sheet.GetString());
            try{return JsonSerializer.Deserialize<ExcelOutcome>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new InvalidOperationException("Excel result missing.");}
            catch(DbException e)when(Number(e)==52802){throw new ExcelKeyConflictException();}
            catch(DbException e)when(Number(e)==52803){throw new ExcelStaleException();}
            catch(DbException e)when(Number(e)==52801){throw new DataValidationException("تعارض داده، شماره یا پیش‌نیاز Excel؛ هیچ داده‌ای بازنویسی نشد.");}
        }
    }
    private static int Number(DbException e)=>e.GetType().GetProperty("Number")?.GetValue(e) is int n?n:0;
    private static DbParameter Add(DbCommand q,string name,DbType type,object? value){var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value??DBNull.Value;if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);return p;}
}

public sealed record ExcelImportRow(int SourceRow,string NumberKey,string Fingerprint,int Year,int Period,string InvoiceNumberOriginal,string Customer,string Status,string Contract,string Description,string DateText,long Net,long Tax,long Total,string Rate,string RawCellsJson,HistoricalDetailSnapshot? Detail,string? DetailComparable);
public sealed record ExcelImportPlan(string SourceSha256,string SourceName,long SourceLength,string Digest,string HeadersJson,string ValidationJson,ExcelImportRow[] Rows)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? SourceSheet {get;init;}
    [JsonIgnore] public bool RequiresSummaryCompatibility=>SourceSheet is not null||Rows.Any(r=>r.Status.Length==0);
}
public sealed record ExcelIdentifierChange(long Id,string? Original,string Value);
public sealed record ExcelConnectionChange(string WorkbookPath,string WorkbookHash,long[] Numbers);
public sealed record ExcelTaxStatusChange(string Kind,long Id,string Original,string Status,bool Confirmed);
public static class ExcelImportPlanning
{
    public static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string PlanDigest(ExcelImportPlan p)=>p.SourceSheet is null
        ?Hash(DraftStorageJson.Encode(new{Source=p.SourceSha256,Headers=p.HeadersJson,Rows=p.Rows}))
        :Hash(DraftStorageJson.Encode(new{Source=p.SourceSha256,Headers=p.HeadersJson,Rows=p.Rows,p.SourceSheet}));
    public static ExcelImportPlan Prepare(byte[] bytes,string sourceName,bool includeDetails=true)
        =>Prepare(WebExcelWorkflows.Preview(bytes,includeDetails),sourceName,bytes.LongLength,Convert.ToHexString(SHA256.HashData(bytes)));
    public static ExcelImportPlan Prepare(ExcelImportFile file,string sourceName,bool includeDetails=true)
    {
        using var scope=file.Reading();
        return Prepare(WebExcelWorkflows.Preview(file,includeDetails),sourceName,file.Length,file.Sha256);
    }
    private static ExcelImportPlan Prepare(ExcelPreview p,string sourceName,long sourceLength,string source)
    {
        if(sourceName!=Path.GetFileName(sourceName)||sourceName.Length==0||!sourceName.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase))throw new DataValidationException("نام فایل xlsx معتبر نیست.");
        var summary=p.Summary;
        if(summary.Rows.Count==0||summary.Rejected>0||summary.Issues.Any(i=>i.IsError))throw new DataValidationException("خلاصهٔ نامعتبر یا شمارهٔ تکراری؛ کل فایل رد شد و هیچ شماره‌ای آزاد یا بازنویسی نشد. "+string.Join("؛ ",summary.Issues.Where(i=>i.IsError).Select(i=>i.Label).Take(5)));
        if(p.Details.Sheets.Any(d=>!d.Parsed||d.Mismatched||!d.SummaryRow.HasValue||d.Items.Count==0||d.Issues.Any(i=>i.Kind==DetailIssueKind.Incomplete&&i.BlocksPersistence)))
            throw new DataValidationException("جزئیات موجود نگاشت مطمئن ندارد؛ مانند V1 کل فایل رد شد.");
        if(p.Details.Sheets.Select(d=>d.Number).Distinct().Count()!=p.Details.Sheets.Count)throw new DataValidationException("شمارهٔ برگهٔ جزئیات تکراری است؛ کل فایل رد شد.");
        var details=p.Details.Sheets.ToDictionary(d=>d.Number,d=>HistoricalDetailSnapshot.From(d));
        var rows=summary.Rows.Select(r=>
        {
            ExcelImportBudget.Current?.Check();
            details.TryGetValue(r.Number!.Value,out var detail);
            // Use exact V1 fingerprint/serialization; do NOT invent missing detail cells or quantities.
            return new ExcelImportRow(r.ExcelRow,r.Number.Value.ToString(CultureInfo.InvariantCulture),SqliteHistoricalSummaryStore.Fingerprint(r),r.Year!.Value,r.Period!.Value,r.Cells[2],r.Cells[3],r.Status,r.Cells[5],r.Cells[6],r.Cells[7],r.Net!.Value,r.Tax!.Value,r.Total!.Value,r.Rate!.Value.ToString(CultureInfo.InvariantCulture),JsonSerializer.Serialize(r.Cells),detail,detail is null?null:Hash(JsonSerializer.Serialize(detail with{SummaryRow=0})));
        }).ToArray();
        ExcelImportBudget.Current?.Check();
        var headers=JsonSerializer.Serialize(summary.Headers);var validation=JsonSerializer.Serialize(summary.Issues);
        var plan=new ExcelImportPlan(source,sourceName,sourceLength,"",headers,validation,rows)
            {SourceSheet=summary.SourceSheet!="فاکتور کل"||rows.Any(r=>r.Status.Length==0)?summary.SourceSheet:null};
        var result=plan with{Digest=PlanDigest(plan)};ExcelImportBudget.Current?.Check();return result;
    }
    public static string[] ConflictingNumbers(ExcelImportPlan plan,ExcelPersistentState state)
    {
        var existing=state.History.ToDictionary(r=>r.NumberKey);
        var issued=state.Numbered.Select(r=>{try{return InvoiceNumberingRules.Parse(r.Number);}catch(DataValidationException){return null;}}).Where(n=>n.HasValue).ToHashSet();
        var reserved=state.Reserved.Select(r=>r.Number).ToHashSet();var finalized=state.FinalizedReserved.Select(r=>r.Number).ToHashSet();
        return plan.Rows.Where(r=>{
            var number=long.Parse(r.NumberKey,CultureInfo.InvariantCulture);
            return issued.Contains(number)||finalized.Contains(number)||existing.TryGetValue(r.NumberKey,out var h)&&h.Fingerprint!=r.Fingerprint
                ||!existing.ContainsKey(r.NumberKey)&&reserved.Contains(number)&&!state.VerifiedConnectionSources.Contains(plan.SourceSha256);
        }).Select(r=>r.NumberKey).ToArray();
    }
    public static HistoricalSummaryPreview Stored(ExcelPersistentState s)
    {
        var reporting=s.Reporting.Where(t=>t.Kind=="Historical").ToLookup(t=>t.RecordId);
        var detailIds=s.Details.Select(d=>d.SummaryId).ToHashSet();
        var rows=s.History.Select(r=>new HistoricalSummaryRow{ExcelRow=r.SourceRow,Cells=JsonSerializer.Deserialize<string[]>(r.RawCellsJson)??throw new InvalidDataException("Historical cells missing."),Year=r.Year,Period=r.Period,Number=long.Parse(r.NumberKey,CultureInfo.InvariantCulture),Net=r.Net,Tax=r.Tax,Total=r.Total,Rate=decimal.Parse(r.Rate,CultureInfo.InvariantCulture),Status=r.Status=="باطل شده"?r.Status:reporting[r.Id].SingleOrDefault()?.Status??r.Status,Source=SummaryRecordSource.Historical,HistoricalSummaryId=r.Id,HasStoredDetails=detailIds.Contains(r.Id),SourceInfo="SQL — سابقهٔ تغییرناپذیر؛ وضعیت اعلام دستی مستقل است و چیزی ارسال نشده"}).ToArray();
        return new(HistoricalSummaryReader.ExpectedHeaders,rows,[],0,0);
    }
}

public interface IExcelBackupPrerequisite { ExcelBackupReceipt Verify(ExcelPersistentState state,string purpose); }
public sealed class UnavailableExcelBackup:IExcelBackupPrerequisite
{public ExcelBackupReceipt Verify(ExcelPersistentState state,string purpose)=>throw new InvalidOperationException("A real SQL backup, isolated restore/DBCC proof and protected matching-state receipt are required; no simulated backup is accepted.");}
public sealed partial class ExcelPersistenceApplication(IExcelPersistence store,IExcelBackupPrerequisite backup,bool summaryCompatibilityEnabled=false)
{
    public ExcelPersistentState Read()=>store.Atomic(t=>t.Read());
    public ExcelPersistentState ReadImportState()=>store.Atomic(t=>t.Read(true));
    public ExcelOutcome ExecuteProtectedImport(Guid key,string actor,string kind,long revision,object data,DateTimeOffset at,string expectedStateHash,Guid expectedReceipt)
        =>ExecuteCore(key,actor,kind,revision,data,at,false,expectedStateHash,expectedReceipt);
    public ExcelOutcome Execute(Guid key,string actor,string kind,long revision,object data,DateTimeOffset at)
        =>ExecuteCore(key,actor,kind,revision,data,at,false);
    private ExcelOutcome ExecuteCore(Guid key,string actor,string kind,long revision,object data,DateTimeOffset at,bool applicationStatusOnly,string? expectedStateHash=null,Guid? expectedReceipt=null)
    {
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new UnauthorizedAccessException();
        if(kind is not ("TaxDefault" or "ProductIdentifiers" or "Import" or "Details" or "TaxStatus"))throw new DataValidationException("عملیات Excel معتبر نیست.");
        if(kind=="TaxStatus"&&(data is not ExcelTaxStatusChange t||!t.Confirmed||t.Id<=0||t.Kind is not ("Application" or "Historical")||t.Status is not ("اعلام شده" or "اعلام نشده")))throw new DataValidationException("تأیید صریح و وضعیت اعلام معتبر لازم است؛ ابطال از گردش کار فاکتور انجام می‌شود.");
        if(kind=="TaxDefault"){var raw=(string)data;data=new{Value=TaxSystemExport.Identifier(raw),Raw=raw};}
        if(kind=="ProductIdentifiers")
        {
            if(data is not IReadOnlyList<ExcelIdentifierChange> changes||changes.Count is <1 or >20000||changes.Any(c=>c.Id<=0)||changes.Select(c=>c.Id).Distinct().Count()!=changes.Count)throw new DataValidationException("شناسهٔ کالاهای موجود بدون تکرار انتخاب شود.");
            data=new{Items=changes.Select(c=>new{c.Id,c.Original,Value=TaxSystemExport.Identifier(c.Value),Raw=c.Value}).ToArray()};
        }
        if(kind is "Import" or "Details")
        {
            if(data is not ExcelImportPlan p||p.Rows.Length==0||p.Digest!=ExcelImportPlanning.PlanDigest(p))throw new DataValidationException("پیش‌نمایش تغییر کرده است؛ دوباره فایل را تأیید کنید.");
            if(p.RequiresSummaryCompatibility&&(!summaryCompatibilityEnabled||p.SourceSheet is null||p.SourceSheet.Length is <1 or >31||p.Rows.Any(r=>r.Detail is not null)))
                throw new InvalidOperationException("ثبت این قالب خلاصه پس از نصب و فعال‌سازی جداگانهٔ قرارداد سازگاری سوابق ممکن است.");
            if(kind=="Details"&&p.Rows.All(r=>r.Detail is null))throw new DataValidationException("برگهٔ جزئیات قابل ذخیره وجود ندارد.");
        }
        var payload=DraftStorageJson.Encode(new{Kind=kind,OriginalRevision=revision,Data=data});
        return store.Atomic(t=>
        {
            if(t.Replay(key,actor,payload) is {} replay)return replay;
            var state=t.Read(kind is "Import" or "Details");if(state.Settings.Revision!=revision||revision<0)throw new ExcelStaleException();
            if(expectedStateHash is not null&&state.StateHash!=expectedStateHash)throw new ExcelStaleException();
            if(kind=="TaxStatus"&&data is ExcelTaxStatusChange change)
            {
                if(applicationStatusOnly)
                {
                    var document=t.ReadInvoice(change.Id)?.Document??throw new DataValidationException("فاکتور پیدا نشد.");
                    var blocker=ApplicationTaxStatusBlocker(document,state);
                    if(blocker.Length>0)throw new DataValidationException(blocker);
                }
                string fallback="";
                if(change.Kind=="Historical")
                {
                    var historical=state.History.SingleOrDefault(r=>r.Id==change.Id)??throw new DataValidationException("سابقه پیدا نشد.");
                    if(historical.Status=="باطل شده")throw new DataValidationException("سابقهٔ باطل‌شده تغییر وضعیت نمی‌دهد و شماره‌اش محفوظ است.");fallback=historical.Status;
                }
                var actual=state.Reporting.SingleOrDefault(r=>r.Kind==change.Kind&&r.RecordId==change.Id)?.Status??fallback;
                if(actual!=change.Original)throw new ExcelStaleException();
            }
            Guid? receipt=null;
            if(kind is "Import" or "Details")receipt=backup.Verify(state,"Import").ReceiptId;
            if(expectedReceipt is not null&&receipt!=expectedReceipt)throw new InvalidOperationException("Import receipt identity differs.");
            return t.Commit(key,actor,payload,new(kind,revision,JsonSerializer.SerializeToElement(data,DraftStorageJson.Options),receipt),at);
        });
    }
}
