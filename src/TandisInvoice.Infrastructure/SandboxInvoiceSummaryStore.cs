using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed record InvoiceSummaryQuery(string Search="",InvoiceStatus? Status=null,DateOnly? From=null,
    DateOnly? To=null,long? BeforeId=null,int PageSize=25)
{
    public InvoiceSummaryQuery Normalize()
    {
        if(PageSize is <1 or >100)throw new DataValidationException("اندازهٔ صفحه باید بین ۱ و ۱۰۰ باشد.");
        if(Status is {} status && !Enum.IsDefined(status))throw new DataValidationException("وضعیت فاکتور معتبر نیست.");
        if(From is {} from && To is {} to && from>to)throw new DataValidationException("بازهٔ تاریخ معتبر نیست.");
        var text=Search??"";
        if(text.Length>128||text.Contains('\0'))throw new DataValidationException("جستجو باید حداکثر ۱۲۸ نویسه و بدون نویسهٔ NUL باشد.");
        return this with {Search=PersianInput.SearchKey(text)};
    }
}
public sealed record InvoiceSummaryRow(long Id,string? Number,InvoiceStatus Status,long Revision,DateOnly Date,
    CustomerSnapshot Buyer,InvoiceTotals Totals)
{public bool TaxStatusAvailable {get;init;} public string? TaxStatusOriginal {get;init;} public string? LocalTaxStatus {get;init;}}
public interface ISandboxInvoiceSummaryReader
{
    IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery query);
    IReadOnlyList<InvoiceSummaryRow> ReadHeaders(InvoiceSummaryQuery query)=>Read(query);
    IReadOnlyList<InvoiceSummaryRow> ReadAll(InvoiceSummaryQuery query)=>SandboxDashboardStore.ReadAll(page=>Read(page with{Search=query.Search,Status=query.Status,From=query.From,To=query.To}));
}
public sealed record InvoiceSummaryPage(IReadOnlyList<InvoiceSummaryRow> Items,long? NextCursor,bool HasMore)
{
    public static InvoiceSummaryPage Create(InvoiceSummaryQuery query,IReadOnlyList<InvoiceSummaryRow> rows)
    {
        query=query.Normalize();
        if(rows.Count>query.PageSize+1)throw new InvalidOperationException("Unbounded list response.");
        long? previous=query.BeforeId;
        foreach(var row in rows)
        {
            if(previous is {} before&&row.Id>=before)throw new InvalidOperationException("List order/cursor mismatch.");
            previous=row.Id;
        }
        var items=rows.Take(query.PageSize).ToArray();var more=rows.Count>query.PageSize;
        return new(items,more?items[^1].Id:null,more);
    }
}
public sealed class SandboxInvoiceSummaryStore(Func<DbConnection> factory,bool enabled=false,bool includeTaxStatus=false):ISandboxInvoiceSummaryReader
{
    public IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery query)=>ReadRows(query,false);
    public IReadOnlyList<InvoiceSummaryRow> ReadHeaders(InvoiceSummaryQuery query)=>ReadRows(query,false,false);
    public IReadOnlyList<InvoiceSummaryRow> ReadAll(InvoiceSummaryQuery query)=>ReadRows(query,true);
    private IReadOnlyList<InvoiceSummaryRow> ReadRows(InvoiceSummaryQuery query,bool all,bool attachReporting=true)
    {
        query=query.Normalize();
        if(!enabled)throw new InvalidOperationException("Sandbox list is disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=15;
        q.CommandText="dbo.OpenSandboxDraftTransaction";
        Add(q,"@Allocate",DbType.Boolean,false);Add(q,"@Id",DbType.Int64,null).Direction=ParameterDirection.Output;
        q.ExecuteNonQuery();
        var rows=all?SandboxDashboardStore.ReadAll(page=>ReadPage(c,tx,page with{Search=query.Search,Status=query.Status,From=query.From,To=query.To})):ReadPage(c,tx,query);
        if(attachReporting&&includeTaxStatus&&rows.Any(r=>r.Status==InvoiceStatus.Issued))
        {
            using var status=c.CreateCommand();status.Transaction=tx;status.CommandType=CommandType.StoredProcedure;status.CommandTimeout=15;
            status.CommandText="dbo.ReadSandboxExcelContext";Add(status,"@Digest",DbType.Boolean,false);
            var state=JsonSerializer.Deserialize<ExcelPersistentState>((string)status.ExecuteScalar()!,DraftStorageJson.Options)
                ??throw new DataException("Reporting context missing.");
            rows=InvoiceLocalTaxStatus.Attach(rows,state.Reporting??[]);
        }
        tx.Commit();return rows;
    }
    internal static IReadOnlyList<InvoiceSummaryRow> ReadPage(DbConnection c,DbTransaction tx,InvoiceSummaryQuery query)
    {
        query=query.Normalize();
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=15;
        q.CommandText="dbo.ListSandboxInvoices";
        Add(q,"@PageSize",DbType.Int32,query.PageSize);Add(q,"@BeforeId",DbType.Int64,query.BeforeId);
        Add(q,"@Search",DbType.String,query.Search);Add(q,"@Status",DbType.String,query.Status?.ToString());
        Add(q,"@FromDate",DbType.Date,query.From?.ToDateTime(TimeOnly.MinValue));Add(q,"@ToDate",DbType.Date,query.To?.ToDateTime(TimeOnly.MinValue));
        var rows=new List<InvoiceSummaryRow>();
        using(var r=q.ExecuteReader())
        {
            while(r.Read())
            {
                if(rows.Count>=query.PageSize+1)throw new InvalidOperationException("Unbounded list response.");
                var buyer=JsonSerializer.Deserialize<CustomerSnapshot>(r.GetString(5),DraftStorageJson.Options)
                    ?? throw new DataException("Missing buyer snapshot.");
                rows.Add(new(r.GetInt64(0),r.IsDBNull(1)?null:r.GetString(1),Enum.Parse<InvoiceStatus>(r.GetString(2)),r.GetInt64(3),
                    DateOnly.FromDateTime(r.GetDateTime(4)),buyer,new(r.GetInt64(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9),r.GetInt64(10))));
            }
        }
        return rows;
    }
    private static DbParameter Add(DbCommand q,string name,DbType type,object? value)
    {
        var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value??DBNull.Value;
        if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);return p;
    }
}
