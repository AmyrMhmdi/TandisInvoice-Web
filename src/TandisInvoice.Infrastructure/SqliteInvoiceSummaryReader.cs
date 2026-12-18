using System.Globalization;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

// One SQLite read snapshot; no writes, reconciliation, Excel I/O, or recalculation.
public sealed class SqliteInvoiceSummaryReader(SqliteConnectionFactory factory) : IInvoiceSummaryReader
{
    public HistoricalSummaryPreview List()
    {
        using var db=factory.OpenConnection();
        using(var readOnly=db.CreateCommand()) {readOnly.CommandText="PRAGMA query_only=ON";readOnly.ExecuteNonQuery();}
        using var transaction=db.BeginTransaction(deferred:true);
        var history=SqliteHistoricalSummaryStore.List(db,transaction);
        var rows=history.Rows.ToList();var issues=new List<SummaryIssue>();
        using(var q=db.CreateCommand())
        {
            q.Transaction=transaction;
            q.CommandText="""
                SELECT Id,Status,InvoiceNumber,InvoiceDate,CustomerNameSnapshot,ContractNumber,Description,
                       SubtotalMinor,DiscountMinor,TaxMinor,TotalMinor,AppliedTaxBasisPoints
                FROM Invoices WHERE Status IN ('Issued','Cancelled') ORDER BY Id
                """;
            using var r=q.ExecuteReader();
            while(r.Read())
            {
                var id=r.GetInt64(0);var lifecycle=Enum.Parse<InvoiceStatus>(r.GetString(1));
                var number=r.IsDBNull(2) ? "" : r.GetString(2);
                var date=DateOnly.ParseExact(r.GetString(3),"yyyy-MM-dd",CultureInfo.InvariantCulture);
                var (year,period)=InvoiceDates.ReportingPeriod(date);
                var net=checked(r.GetInt64(7)-r.GetInt64(8));var tax=r.GetInt64(9);var total=r.GetInt64(10);var rate=r.GetInt32(11)/10000m;
                string[] cells=[
                    year.ToString(CultureInfo.InvariantCulture),new[]{"اول","دوم","سوم","چهارم"}[period-1],number,
                    r.GetString(4),"",r.GetString(5),r.GetString(6),InvoiceDates.ToPersian(date),
                    net.ToString(CultureInfo.InvariantCulture),tax.ToString(CultureInfo.InvariantCulture),
                    total.ToString(CultureInfo.InvariantCulture),rate.ToString(CultureInfo.InvariantCulture)];
                var row=new HistoricalSummaryRow
                {
                    ExcelRow=0,Cells=cells,Year=year,Period=period,Number=ExcelXml.Number(number),
                    Net=net,Tax=tax,Total=total,Rate=rate,Source=SummaryRecordSource.Application,
                    ApplicationInvoiceId=id,LifecycleStatus=lifecycle,
                    SourceInfo=$"فاکتور کامل برنامه #{id} — {lifecycle switch {InvoiceStatus.Cancelled=>"باطل‌شده",_=>"صادرشده"}}\nمبالغ و نام خریدار از اسنپ‌شات؛ "+(BusinessWorkflowMigration.HasSchema(db,transaction) ? "وضعیت اعلام دستی، مستقل از ابطال و بدون ارسال به سامانه است." : "وضعیت مودیان در برنامه ثبت نشده است.")};
                if(row.Number is null)row.Issues.Add(new(0,"C",$"شمارهٔ فاکتور برنامه #{id} نامعتبر است؛ از جمع معتبر حذف شد."));
                rows.Add(row);
            }
        }
        if(BusinessWorkflowMigration.HasSchema(db,transaction))
            foreach(var row in rows)
            {
                var kind=row.Source==SummaryRecordSource.Application ? "Application" : "Historical";
                var id=row.ApplicationInvoiceId ?? row.HistoricalSummaryId;
                if(id is not null)row.Status=SqliteBusinessWorkflowStore.TaxStatus(db,transaction,kind,id.Value,kind=="Application" ? SqliteBusinessWorkflowStore.ApplicationFallback(db,transaction,id.Value) : row.Status,out _);
            }
        foreach(var group in rows.Where(r=>r.Number.HasValue).GroupBy(r=>r.Number!.Value).Where(g=>g.Count()>1))
        {
            var sources=string.Join("؛ ",group.Select(r=>r.Source==SummaryRecordSource.Application ? $"برنامه #{r.ApplicationInvoiceId}" : $"تاریخی، ردیف Excel {r.ExcelRow}"));
            var message=$"تعارض شمارهٔ {group.Key}: {sources}. همهٔ رکوردهای این شماره تا تطبیق از جمع معتبر حذف شدند؛ هیچ داده‌ای بازنویسی نشد.";
            foreach(var row in group) {row.IsDuplicate=true;row.Issues.Add(new(row.ExcelRow,"C",message));}
            issues.Add(new(0,"C",message));
        }
        issues.AddRange(rows.Where(r=>!r.IsDuplicate).SelectMany(r=>r.Issues));
        transaction.Commit();
        return new(history.Headers,rows,issues,0,0);
    }
}
