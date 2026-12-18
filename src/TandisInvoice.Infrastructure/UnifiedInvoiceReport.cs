using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed record ReportColumn(int Column,string Text="",string? Exact=null,string From="",string To="",string[]? Values=null);
public sealed record ReportQuery(string Search="",string Year="",string Period="",string TaxStatus="",string Source="",
    bool OnlyProblems=false,ReportColumn[]? Filters=null,int SortColumn=2,bool Descending=false,int Page=0,int PageSize=50,string Lifecycle="");
public sealed record ReportEntry(string Key,long? Revision,HistoricalSummaryRow Row);
public sealed record UnifiedReportSnapshot(IReadOnlyList<ReportEntry> Entries,string Token);
public interface IUnifiedInvoiceReportSource { T Read<T>(Func<UnifiedReportSnapshot,T> action); }

// Final WPF SummaryColumnFilter semantics, independent of WPF assembly/UI dependencies.
public sealed class ReportColumnPredicate
{
    private readonly ReportColumn filter;
    private readonly decimal? minimum,maximum;
    private readonly HashSet<string>? selected;
    private readonly DateOnly? start,end;
    public static string Kind(int column)=>column switch{0 or 1 or 4=>"exact",3 or 5 or 6=>"text",7=>"date",_=>"number"};
    public ReportColumnPredicate(ReportColumn value)
    {
        if(value.Column is <0 or >11||value.Text is null||value.From is null||value.To is null)throw new DataValidationException("فیلتر ستون معتبر نیست.");
        if(value.Values is { } values&&(values.Length>1024||values.Any(v=>v is null||v.Length>16384)))throw new DataValidationException("انتخاب‌های فیلتر معتبر نیست.");
        selected=value.Values?.Select(PersianInput.SearchKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        filter=value with{Text=value.Text.Trim(),From=value.From.Trim(),To=value.To.Trim()};
        if(Kind(filter.Column)=="number")
        {
            minimum=Number(filter.From);maximum=Number(filter.To);
            if(minimum>maximum)throw new DataValidationException("حد پایین نباید از حد بالا بیشتر باشد.");
        }
        if(Kind(filter.Column)=="date")
        {
            if(filter.From.Length>0)start=InvoiceDates.ParsePersian(filter.From);
            if(filter.To.Length>0)end=InvoiceDates.ParsePersian(filter.To);
            if(start>end)throw new DataValidationException("تاریخ شروع نباید پس از تاریخ پایان باشد.");
        }
    }
    private decimal? Number(string text)
    {
        if(text.Length==0)return null;
        var v=PersianInput.NormalizeDigits(text).Replace('٬',',').Replace('٫','.');
        if(!Regex.IsMatch(v,@"^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]+)?$")||
            !decimal.TryParse(v,NumberStyles.AllowThousands|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)||
            (filter.Column!=11&&decimal.Truncate(n)!=n))throw new DataValidationException("حد فیلتر نامعتبر است؛ درصد بدون علامت % وارد شود.");
        return filter.Column==11?n/100m:n;
    }
    public static string ExactValue(HistoricalSummaryRow r,int column)=>column switch
    {0=>r.Year?.ToString(CultureInfo.InvariantCulture)??r.Cells[0],1=>r.Period is >=1 and <=4?new[]{"اول","دوم","سوم","چهارم"}[r.Period.Value-1]:r.Cells[1],4=>r.TaxStatusDisplay,_=>r.Cells[column]};
    public bool Matches(HistoricalSummaryRow r)
    {
        if(selected is not null&&!selected.Contains(PersianInput.SearchKey(ExactValue(r,filter.Column))))return false;
        switch(Kind(filter.Column))
        {
            case "text":return PersianInput.SearchKey(r.Cells[filter.Column]).Contains(PersianInput.SearchKey(filter.Text),StringComparison.OrdinalIgnoreCase);
            case "exact":return filter.Exact is null||PersianInput.SearchKey(ExactValue(r,filter.Column)).Equals(PersianInput.SearchKey(filter.Exact),StringComparison.OrdinalIgnoreCase);
            case "date":
                if(start is null&&end is null)return true;
                try{var date=InvoiceDates.ParsePersian(r.Cells[7]);return (!start.HasValue||date>=start)&&(!end.HasValue||date<=end);}
                catch(DataValidationException){return false;}
            default:
                if(minimum is null&&maximum is null)return true;
                var n=Value(r,filter.Column);return n.HasValue&&(!minimum.HasValue||n>=minimum)&&(!maximum.HasValue||n<=maximum);
        }
    }
    internal static decimal? Value(HistoricalSummaryRow r,int column)=>column switch{0=>r.Year,1=>r.Period,2=>r.Number,8=>r.Net,9=>r.Tax,10=>r.Total,11=>r.Rate,_=>null};
}

public static class UnifiedInvoiceReport
{
    public static HistoricalSummaryRow Application(InvoiceDocument d,string status)
    {
        var (year,period)=InvoiceDates.ReportingPeriod(d.Date);string N(long n)=>n.ToString(CultureInfo.InvariantCulture);
        var r=new HistoricalSummaryRow{ExcelRow=0,Cells=[N(year),new[]{"اول","دوم","سوم","چهارم"}[period-1],d.InvoiceNumber??"",d.Customer.Name,"",d.ContractNumber,d.Description,InvoiceDates.ToPersian(d.Date),N(d.Totals.Net),N(d.Totals.Tax),N(d.Totals.Final),(d.TaxBasisPoints/10000m).ToString(CultureInfo.InvariantCulture)],
            Year=year,Period=period,Number=ExcelXml.Number(d.InvoiceNumber??""),Net=d.Totals.Net,Tax=d.Totals.Tax,Total=d.Totals.Final,Rate=d.TaxBasisPoints/10000m,
            Status=status,Source=SummaryRecordSource.Application,ApplicationInvoiceId=d.Id,LifecycleStatus=d.Status};
        try{WebExcelWorkflows.Financial([d]);}catch(DataValidationException){r.Issues.Add(new(0,"","مبالغ یا شمارهٔ ذخیره‌شده نیاز به بررسی دارد."));}
        return r;
    }
    public static UnifiedReportSnapshot Create(IReadOnlyList<InvoiceDocument> documents,ExcelPersistentState state)
    {
        var entries=ExcelImportPlanning.Stored(state).Rows.Select(r=>new ReportEntry("Historical:"+(r.HistoricalSummaryId??throw new DataException("Historical identity missing.")).ToString(CultureInfo.InvariantCulture),null,r)).ToList();
        var statuses=state.Reporting.Where(r=>r.Kind=="Application").ToDictionary(r=>r.RecordId,r=>r.Status);
        foreach(var d in documents.Where(d=>d.Status is InvoiceStatus.Issued or InvoiceStatus.Cancelled))
        {
            entries.Add(new("Application:"+d.Id.ToString(CultureInfo.InvariantCulture),d.Revision,Application(d,statuses.GetValueOrDefault(d.Id)??"")));
        }
        if(entries.Select(e=>e.Key).Distinct().Count()!=entries.Count)throw new DataException("Duplicate report identity.");
        foreach(var e in entries)
        {
            var r=e.Row;if(r.Cells.Length!=12)throw new DataException("Historical report requires twelve original columns.");
            if(r.Number is not >0)r.Issues.Add(new(0,"","شمارهٔ نامعتبر؛ از جمع معتبر حذف شد."));
            if(r.Net is null or <0||r.Tax is null or <0||r.Total is null or <0||(decimal?)r.Net+r.Tax!=r.Total)
                r.Issues.Add(new(0,"","جمع مبالغ ذخیره‌شده معتبر نیست."));
        }
        // Quarantine across ALL sources before filtering: a hidden duplicate must never re-enter sales.
        foreach(var g in entries.Where(e=>e.Row.Number.HasValue).GroupBy(e=>e.Row.Number!.Value).Where(g=>g.Count()>1))
            foreach(var e in g){e.Row.IsDuplicate=true;e.Row.Issues.Add(new(0,"","شمارهٔ مشترک با سابقهٔ دیگر؛ همهٔ نسخه‌ها از جمع معتبر حذف شدند."));}
        var token=InvoiceLifecycleRules.Hash(DraftStorageJson.Encode(entries.OrderBy(e=>e.Key,StringComparer.Ordinal).Select(e=>new{e.Key,e.Revision,e.Row.Cells,e.Row.Values,e.Row.Cancelled,e.Row.Accepted,e.Row.IsDuplicate,e.Row.HasStoredDetails})));
        return new(entries,token);
    }
    public static IReadOnlyList<ReportEntry> Filter(UnifiedReportSnapshot snapshot,ReportQuery q)
    {
        if(q.Search is null||q.Year is null||q.Period is null||q.TaxStatus is null||q.Source is null||q.Search.Length>128||q.Year.Length>20||q.Period.Length>20||q.TaxStatus.Length>128||q.SortColumn is <0 or >11||q.Page<0||q.PageSize is <1 or >100||q.Source is not ("" or "Application" or "Historical")||q.Filters?.Length>12||q.Lifecycle is not ("" or "Issued" or "Cancelled"))
            throw new DataValidationException("فیلتر یا اندازهٔ صفحه معتبر نیست.");
        var specs=q.Filters??[];
        if(specs.Any(f=>f is null)||specs.GroupBy(f=>f.Column).Any(g=>g.Count()>1)||specs.Any(f=>(f.Text?.Length??0)>128||(f.From?.Length??0)>128||(f.To?.Length??0)>128||(f.Exact?.Length??0)>128))throw new DataValidationException("فیلتر ستون تکراری یا بیش از حد طولانی است.");
        var predicates=specs.Select(f=>new ReportColumnPredicate(f)).ToArray();
        var search=PersianInput.SearchKey(q.Search);var searchDigits=PersianInput.NormalizeDigits(q.Search);
        var year=PersianInput.NormalizeDigits(q.Year);var period=PersianInput.NormalizeDigits(q.Period);
        var rows=snapshot.Entries.Where(e=>
        {
            var r=e.Row;
            return (q.Lifecycle.Length==0||(q.Lifecycle=="Cancelled"?r.Cancelled:r.LifecycleStatus==InvoiceStatus.Issued&&!r.Cancelled))&&
                (q.Source.Length==0||r.Source.ToString()==q.Source)&&(q.Year.Length==0||r.Year?.ToString(CultureInfo.InvariantCulture)==year)&&
                (q.Period.Length==0||r.Period?.ToString(CultureInfo.InvariantCulture)==period)&&(q.TaxStatus.Length==0||r.TaxStatusDisplay==q.TaxStatus)&&(!q.OnlyProblems||!r.Accepted)&&predicates.All(p=>p.Matches(r))&&
                (q.Search.Length==0||r.Cells.Where((_,i)=>i!=4).Append(r.TaxStatusDisplay).Any(v=>PersianInput.SearchKey(v).Contains(search,StringComparison.OrdinalIgnoreCase))||r.ExcelRow.ToString(CultureInfo.InvariantCulture)==searchDigits);
        }).ToList();
        rows.Sort((a,b)=>{var cmp=Compare(a.Row,b.Row,q.SortColumn);if(cmp!=0)return q.Descending?-cmp:cmp;return StringComparer.Ordinal.Compare(a.Key,b.Key);});
        return rows;
    }
    private static int Compare(HistoricalSummaryRow a,HistoricalSummaryRow b,int column)
    {
        if(column is 0 or 1 or 2 or >=8)return Nullable.Compare(ReportColumnPredicate.Value(a,column),ReportColumnPredicate.Value(b,column));
        return StringComparer.CurrentCulture.Compare(ReportColumnPredicate.ExactValue(a,column),ReportColumnPredicate.ExactValue(b,column));
    }
    public static decimal ValidTotal(IEnumerable<ReportEntry> rows)=>rows.Where(e=>e.Row.Accepted&&!e.Row.Cancelled).Sum(e=>(decimal)e.Row.Total!.Value);
    public static SummaryExportSnapshot Export(UnifiedReportSnapshot snapshot,ReportQuery query,string token,string[]? keys)
    {
        if(snapshot.Token!=token)throw new InvoiceLifecycleConflictException();
        var rows=Filter(snapshot,query);
        if(keys is not null)
        {
            var selected=keys.ToHashSet(StringComparer.Ordinal);
            if(selected.Count!=keys.Length||selected.Count==0||rows.Count(e=>selected.Contains(e.Key))!=selected.Count)throw new DataValidationException("انتخاب گزارش تغییر کرده است؛ دوباره بخوانید.");
            rows=rows.Where(e=>selected.Contains(e.Key)).ToArray();
        }
        return SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,rows.Select(e=>e.Row));
    }
}

// Read-only installed procedures, one serializable shared gate through projection/file generation.
public sealed class SandboxUnifiedInvoiceReport(Func<DbConnection> factory,bool enabled=false):IUnifiedInvoiceReportSource
{
    public T Read<T>(Func<UnifiedReportSnapshot,T> action)
    {
        if(!enabled)throw new InvalidOperationException("Authenticated report storage is disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        var session=new SandboxDraftSqlStore.Session(c,tx);session.Gate(false);
        var headers=SandboxDashboardStore.ReadAll(q=>SandboxInvoiceSummaryStore.ReadPage(c,tx,q));
        var finalized=headers.Where(r=>r.Status is InvoiceStatus.Issued or InvoiceStatus.Cancelled).ToArray();
        var stored=session.ReadBatch(finalized.Select(r=>r.Id).ToArray());
        var documents=stored.Select((saved,index)=>
        {
            var r=finalized[index];var d=saved.Document;
            if(d.Revision!=r.Revision||d.Status!=r.Status)throw new InvoiceLifecycleConflictException();return d;
        }).ToArray();
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandText="dbo.ReadSandboxExcelContext";q.CommandTimeout=60;
        var p=q.CreateParameter();p.ParameterName="@Digest";p.DbType=DbType.Boolean;p.Value=false;q.Parameters.Add(p);
        var s=JsonSerializer.Deserialize<ExcelPersistentState>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new DataException("Report history missing.");
        var result=action(UnifiedInvoiceReport.Create(documents,s with{History=s.History??[],Details=s.Details??[],Reporting=s.Reporting??[]}));
        tx.Commit();return result;
    }
}
