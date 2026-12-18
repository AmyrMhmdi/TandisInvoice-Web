using System.Globalization;
using System.Windows.Input;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public sealed record DashboardInvoice(InvoiceListEntry Invoice,ICommand OpenCommand);

public sealed class DashboardViewModel(IInvoiceStore invoices,Action newInvoice,Action<long> openInvoice,bool readOnly,IInvoiceSummaryReader summaries) : EditorViewModel
{
    public int RecordedCount {get;private set;}
    public decimal ValidSalesRials {get;private set;}
    public string ValidSalesDisplay=>ValidSalesRials.ToString("N0",CultureInfo.InvariantCulture);
    public int DraftCount {get;private set;}
    public int IssuedCount {get;private set;}
    public int CancelledCount {get;private set;}
    public IReadOnlyList<DashboardInvoice> RecentInvoices {get;private set;}=[];
    public bool IsEmpty=>RecentInvoices.Count==0;
    public ICommand NewInvoiceCommand {get;}=new RelayCommand(newInvoice,()=>!readOnly);
    public override bool HasUnsavedChanges=>false;
    public override Task InitializeAsync()=>RunAsync(async()=>
    {
        var data=await Task.Run(()=>(Invoices:invoices.List(),Summary:summaries.List()));
        var rows=data.Invoices;
        // Only persisted final records have a global invoice identity. Conflicting
        // identities count once, but their amounts stay quarantined as in فاکتور کل.
        var identities=data.Summary.Rows.Where(r=>r.Number is >0 &&
            (r.Source==SummaryRecordSource.Historical || r.Source==SummaryRecordSource.Application && r.LifecycleStatus is InvoiceStatus.Issued or InvoiceStatus.Cancelled))
            .GroupBy(r=>r.Number!.Value).ToArray();
        RecordedCount=identities.Length;
        ValidSalesRials=identities.Where(g=>g.Count()==1).Select(g=>g.Single())
            .Where(r=>r.Accepted && !r.IsDuplicate && !r.Cancelled &&
                (r.Source==SummaryRecordSource.Application || r.Status is "اعلام شده" or "اعلام نشده") &&
                r.Net is >=0 && r.Tax is >=0 && r.Total is >=0 && (decimal)r.Net.Value+r.Tax.Value==r.Total.Value)
            .Sum(r=>(decimal)r.Total!.Value);
        DraftCount=rows.Count(i=>i.Status==InvoiceStatus.Draft);
        IssuedCount=rows.Count(i=>i.Status==InvoiceStatus.Issued);
        CancelledCount=rows.Count(i=>i.Status==InvoiceStatus.Cancelled);
        RecentInvoices=rows.OrderByDescending(i=>i.Id).Take(5).Select(i=>new DashboardInvoice(i,new RelayCommand(()=>openInvoice(i.Id)))).ToArray();
        Changed(nameof(DraftCount)); Changed(nameof(IssuedCount)); Changed(nameof(CancelledCount)); Changed(nameof(RecentInvoices)); Changed(nameof(IsEmpty));
        Changed(nameof(RecordedCount)); Changed(nameof(ValidSalesRials)); Changed(nameof(ValidSalesDisplay));
    });
}
