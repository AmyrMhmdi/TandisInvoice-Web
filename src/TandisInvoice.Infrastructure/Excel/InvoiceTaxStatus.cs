using System.Globalization;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed record InvoiceTaxStatusView(long Id,long InvoiceRevision,string InvoiceStatus,long Revision,string Status,string Original,bool EverReported,bool CanChange,string Reason)
{public string? LocalStatus {get;init;}}

public sealed partial class ExcelPersistenceApplication
{
    public ExcelOutcome ExecuteApplicationTaxStatus(Guid key,string actor,long revision,ExcelTaxStatusChange change,DateTimeOffset at)
    {
        if(change.Kind!="Application")throw new DataValidationException("این مجوز فقط برای فاکتورهای برنامه است.");
        return ExecuteCore(key,actor,"TaxStatus",revision,change,at,true);
    }
    private static string ApplicationTaxStatusBlocker(InvoiceDocument invoice,ExcelPersistentState state)
    {
        var number=ExcelXml.Number(invoice.InvoiceNumber??"");
        var duplicate=number.HasValue&&(state.Numbered.Any(r=>r.Id!=invoice.Id&&ExcelXml.Number(r.Number)==number)||state.History.Any(r=>r.NumberKey==number.Value.ToString(CultureInfo.InvariantCulture)));
        return invoice.Status!=InvoiceStatus.Issued?"فقط فاکتور صادرشده و باطل‌نشده تغییر وضعیت می‌دهد.":number is not >0?"شمارهٔ فاکتور معتبر نیست.":duplicate?"شمارهٔ فاکتور با سابقهٔ دیگری تعارض دارد.":"";
    }
    // Reads existing invoice + reporting context under ONE existing transaction gate.
    public InvoiceTaxStatusView ReadInvoiceTaxStatus(long id,long revision)
    {
        if(id<=0||revision<0)throw new DataValidationException("شناسه یا نسخهٔ فاکتور معتبر نیست.");
        return store.Atomic(tx=>
        {
            var invoice=tx.ReadInvoice(id)?.Document??throw new DataValidationException("فاکتور پیدا نشد.");
            if(invoice.Revision!=revision)throw new ExcelStaleException();
            var state=tx.Read();var reporting=state.Reporting.SingleOrDefault(r=>r.Kind=="Application"&&r.RecordId==id);
            var original=reporting?.Status??"";
            var reason=ApplicationTaxStatusBlocker(invoice,state);
            return new InvoiceTaxStatusView(id,invoice.Revision,invoice.Status.ToString(),state.Settings.Revision,
                invoice.Status==InvoiceStatus.Cancelled?"باطل شده":original.Length==0?"ثبت نشده":original,
                original,reporting?.EverReported==1||original=="اعلام شده",reason.Length==0,reason)
                {LocalStatus=invoice.Status==InvoiceStatus.Issued?InvoiceLocalTaxStatus.Label(original,true):null};
        });
    }
}
