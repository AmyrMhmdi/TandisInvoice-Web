using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed record DashboardSnapshot(long RecordedCount,decimal ValidSalesRials,long DraftCount,long IssuedCount,
    long CancelledCount,IReadOnlyList<InvoiceSummaryRow> RecentInvoices,long ConflictingNumbers,long InvalidRecords);
public interface ISandboxDashboardReader { DashboardSnapshot Read(); }

// Final WPF DashboardViewModel identity/quarantine rules; no invoice recalculation or mutation.
public static class DashboardProjection
{
    public static DashboardSnapshot Create(IReadOnlyList<InvoiceSummaryRow> invoices,IReadOnlyList<HistoricalSummaryRow> history)
    {
        if(invoices.Select(r=>r.Id).Distinct().Count()!=invoices.Count||invoices.Any(r=>!Enum.IsDefined(r.Status)))
            throw new DataException("Ambiguous invoice snapshot.");
        var application=invoices.Where(r=>r.Status is InvoiceStatus.Issued or InvoiceStatus.Cancelled).Select(r=>
        {
            var row=new HistoricalSummaryRow{ExcelRow=0,Cells=[],Number=ExcelXml.Number(r.Number??""),
                Net=r.Totals.Net,Tax=r.Totals.Tax,Total=r.Totals.Final,Source=SummaryRecordSource.Application,
                ApplicationInvoiceId=r.Id,LifecycleStatus=r.Status};
            // SQL has an additional stored Net column. Never trust an inconsistent header or silently repair it.
            if((decimal)r.Totals.Gross-r.Totals.Discount!=r.Totals.Net)
                row.Issues.Add(new(0,"Net","Stored net disagrees with gross/discount; excluded without rewriting."));
            return row;
        }).ToArray();
        var records=history.Concat(application).ToArray();
        var identities=records.Where(r=>r.Number is >0&&(r.Source==SummaryRecordSource.Historical||
            r.Source==SummaryRecordSource.Application&&r.LifecycleStatus is InvoiceStatus.Issued or InvoiceStatus.Cancelled))
            .GroupBy(r=>r.Number!.Value).ToArray();
        static bool Valid(HistoricalSummaryRow r)=>r.Accepted&&!r.IsDuplicate&&!r.Cancelled&&
            (r.Source==SummaryRecordSource.Application||r.Status is "" or "اعلام شده" or "اعلام نشده")&&
            r.Net is >=0&&r.Tax is >=0&&r.Total is >=0&&(decimal)r.Net.Value+r.Tax.Value==r.Total.Value;
        var valid=identities.Where(g=>g.Count()==1).Select(g=>g.Single()).Where(Valid);
        return new(identities.LongLength,valid.Sum(r=>(decimal)r.Total!.Value),
            invoices.LongCount(r=>r.Status==InvoiceStatus.Draft),invoices.LongCount(r=>r.Status==InvoiceStatus.Issued),
            invoices.LongCount(r=>r.Status==InvoiceStatus.Cancelled),invoices.OrderByDescending(r=>r.Id).Take(5).ToArray(),
            identities.LongCount(g=>g.Count()>1),records.LongCount(r=>r.Number is not >0||(!r.Cancelled&&!Valid(r))));
    }
}

public sealed class SandboxDashboardStore(Func<DbConnection> factory,bool enabled=false):ISandboxDashboardReader
{
    // No arbitrary first-page total. Reuse the bounded, validated keyset reader until exhausted.
    public static IReadOnlyList<InvoiceSummaryRow> ReadAll(Func<InvoiceSummaryQuery,IReadOnlyList<InvoiceSummaryRow>> pageReader)
    {
        var all=new List<InvoiceSummaryRow>();long? cursor=null;
        while(true)
        {
            var query=new InvoiceSummaryQuery(BeforeId:cursor,PageSize:100);
            var page=InvoiceSummaryPage.Create(query,pageReader(query));all.AddRange(page.Items);
            if(!page.HasMore)return all;
            cursor=page.NextCursor??throw new DataException("Dashboard cursor missing.");
        }
    }
    public DashboardSnapshot Read()
    {
        if(!enabled)throw new InvalidOperationException("Authenticated SQL sandbox dashboard is disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=30;
        q.CommandText="dbo.OpenSandboxDraftTransaction";
        var allocate=q.CreateParameter();allocate.ParameterName="@Allocate";allocate.DbType=DbType.Boolean;allocate.Value=false;q.Parameters.Add(allocate);
        var id=q.CreateParameter();id.ParameterName="@Id";id.DbType=DbType.Int64;id.Direction=ParameterDirection.Output;q.Parameters.Add(id);
        q.ExecuteNonQuery();q.Parameters.Clear();
        var invoices=ReadAll(query=>SandboxInvoiceSummaryStore.ReadPage(c,tx,query));
        q.CommandText="dbo.ReadSandboxExcelContext";
        var digest=q.CreateParameter();digest.ParameterName="@Digest";digest.DbType=DbType.Boolean;digest.Value=false;q.Parameters.Add(digest);
        var state=JsonSerializer.Deserialize<ExcelPersistentState>((string)q.ExecuteScalar()!,DraftStorageJson.Options)
            ??throw new DataException("Historical dashboard snapshot missing.");
        var history=ExcelImportPlanning.Stored(state with{History=state.History??[],Details=state.Details??[],Reporting=state.Reporting??[]});
        var result=DashboardProjection.Create(invoices,history.Rows);
        tx.Commit();return result;
    }
}
