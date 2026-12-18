using System.ComponentModel;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class SummaryExportColumn(int index,string heading) : INotifyPropertyChanged
{
    private bool _selected=true;
    public int Index {get;}=index;
    public string Heading {get;}=heading;
    public bool Selected {get=>_selected;set {if(_selected==value)return;_selected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));}}
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class SummaryExcelExportViewModel : EditorViewModel
{
    private readonly SummaryExportSnapshot _snapshot;
    private readonly IInvoiceSummaryExport _exporter;
    public IReadOnlyList<SummaryExportColumn> Columns {get;}
    public int InvoiceCount=>_snapshot.Rows.Count;
    public int SelectedCount=>Columns.Count(c=>c.Selected);
    public string CountLabel=>$"{InvoiceCount} فاکتور؛ {SelectedCount} ستون انتخاب‌شده";
    public bool CanExport=>IsAvailable && SelectedCount>0;
    public override bool HasUnsavedChanges=>false;
    public SummaryExcelExportViewModel(SummaryExportSnapshot snapshot,IInvoiceSummaryExport exporter)
    {
        _snapshot=snapshot;_exporter=exporter;
        Columns=snapshot.Headers.Select((h,i)=>new SummaryExportColumn(i,h)).ToArray();
        foreach(var column in Columns)column.PropertyChanged+=(_,_)=> {Changed(nameof(SelectedCount));Changed(nameof(CountLabel));Changed(nameof(CanExport));};
    }
    public override Task InitializeAsync()=>Task.CompletedTask;
    public Task ExportAsync(string path)=>RunAsync(async()=>
    {
        var selected=Columns.Where(c=>c.Selected).Select(c=>c.Index).ToArray();
        if(selected.Length==0)throw new DataValidationException("حداقل یک ستون را انتخاب کنید.");
        BusyMessage="در حال ساخت گزارش Excel…";
        await Task.Run(()=>_exporter.Save(path,_snapshot,selected));
    },"گزارش Excel ذخیره شد.");
    protected override void StateChanged() {base.StateChanged();Changed(nameof(CanExport));}
}
