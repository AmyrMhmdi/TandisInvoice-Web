using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

// Presentation mapping only. Persisted legacy values and replay payloads remain unchanged.
public static class InvoiceLocalTaxStatus
{
    internal static IReadOnlyDictionary<long,string> OriginalStatuses(IReadOnlyList<long> ids,IReadOnlyList<ExcelReportingState> reporting)
    {
        var statuses=reporting.Where(r=>r.Kind=="Application").ToDictionary(r=>r.RecordId,r=>r.Status);
        return ids.ToDictionary(id=>id,id=>statuses.GetValueOrDefault(id)??"اعلام نشده");
    }
    public static string? Label(string original,bool defaultUnsent=false)=>original switch
    {
        "اعلام شده"=>"ارسال شده",
        "اعلام نشده"=>"ارسال نشده",
        "" when defaultUnsent=>"ارسال نشده",
        _=>null
    };
    public static IReadOnlyList<InvoiceSummaryRow> Attach(IReadOnlyList<InvoiceSummaryRow> rows,IReadOnlyList<ExcelReportingState> reporting)
    {
        var statuses=reporting.Where(r=>r.Kind=="Application").ToDictionary(r=>r.RecordId,r=>r.Status);
        return rows.Select(r=>
        {
            if(r.Status!=InvoiceStatus.Issued||r.Id<=0)return r with{TaxStatusAvailable=false,TaxStatusOriginal=null,LocalTaxStatus=null};
            var original=statuses.GetValueOrDefault(r.Id)??"";
            return r with{TaxStatusAvailable=true,TaxStatusOriginal=original,LocalTaxStatus=Label(original,true)};
        }).ToArray();
    }
}
