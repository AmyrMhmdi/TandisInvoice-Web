using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public sealed class TaxInvoiceChoice(InvoiceDocument document) : INotifyPropertyChanged
{
    public InvoiceDocument Document {get;}=document;
    public string Number=>Document.InvoiceNumber ?? "";
    public string Buyer=>Document.Customer.Name;
    public string Date=>InvoiceDates.ToPersian(Document.Date);
    public int ItemCount=>Document.Items.Count;
    private bool _selected;
    public bool Selected {get=>_selected;set {if(_selected==value)return;_selected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));}}
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class TaxItemChoice(long invoiceId,int lineNumber,string number,string description,string identifier,long? productId=null,bool hasSnapshot=false) : INotifyPropertyChanged
{
    public long InvoiceId {get;}=invoiceId;
    public long? ProductId {get;}=productId;
    public bool HasSnapshot {get;}=hasSnapshot;
    public int LineNumber {get;}=lineNumber;
    public string Number {get;}=number;
    public string Description {get;}=description;
    public bool IsOverride {get;private set;}
    private string _identifier=identifier;
    public string Identifier {get=>_identifier;set {IsOverride=true;if(_identifier==value)PropertyChanged?.Invoke(this,new(nameof(Identifier)));else Set(value);}}
    public void SetDefault(string value) {if(!IsOverride && !HasSnapshot)Set(value);}
    private void Set(string value) {if(_identifier==value)return;_identifier=value;PropertyChanged?.Invoke(this,new(nameof(Identifier)));}
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class TaxSystemViewModel : EditorViewModel
{
    private readonly ITaxExportSource _source;
    private readonly ITaxExcelExport _export;
    private readonly ITaxExportDefaults _defaults;
    private readonly ITaxInvoiceDetailsExport? _detailsExport;
    private readonly Func<string>? _sellerIdentifier;
    private readonly IProductSstidStore? _productSstids;
    private bool _syncing;
    private readonly ObservableCollection<TaxInvoiceChoice> _invoices=[];
    private readonly Dictionary<(long,int),TaxItemChoice> _choices=[];
    public ICollectionView Invoices {get;}
    public ObservableCollection<TaxItemChoice> Items {get;}=[];
    private string _search="",_defaultIdentifier="";
    public string Search {get=>_search;set {_search=value;Changed();Invoices.Refresh();Changed(nameof(AllVisibleSelected));}}
    public string DefaultIdentifier {get=>_defaultIdentifier;set {_defaultIdentifier=value;Changed();foreach(var item in _choices.Values)item.SetDefault(value);}}
    public int SelectedCount=>_invoices.Count(i=>i.Selected);
    public string CountLabel=>$"{SelectedCount} فاکتور انتخاب‌شده؛ {Items.Count} ردیف کالا/خدمت";
    public bool CanExport=>IsAvailable && Items.Count>0;
    public bool AllVisibleSelected
    {
        get {var rows=Invoices.Cast<TaxInvoiceChoice>().ToArray();return rows.Length>0 && rows.All(r=>r.Selected);}
        set {foreach(var row in Invoices.Cast<TaxInvoiceChoice>().ToArray())row.Selected=value;Changed();}
    }
    public ICommand ReloadCommand {get;}
    public ICommand SaveDefaultCommand {get;}
    public ICommand SaveProductIdentifiersCommand {get;}
    public override bool HasUnsavedChanges=>false; // Export-only choices, never invoice edits.
    public TaxSystemViewModel(ITaxExportSource source,ITaxExcelExport export,ITaxExportDefaults defaults,ITaxInvoiceDetailsExport? detailsExport=null,Func<string>? sellerIdentifier=null,IProductSstidStore? productSstids=null)
    {
        _source=source;_export=export;_defaults=defaults;_detailsExport=detailsExport;_sellerIdentifier=sellerIdentifier;_productSstids=productSstids;
        Invoices=CollectionViewSource.GetDefaultView(_invoices);
        Invoices.Filter=value=>value is TaxInvoiceChoice i && PersianInput.NormalizeDigits(i.Number+" "+i.Buyer+" "+i.Date).Contains(PersianInput.NormalizeDigits(Search.Trim()),StringComparison.OrdinalIgnoreCase);
        SaveProductIdentifiersCommand=new AsyncCommand(SaveProductIdentifiersAsync,()=>CanExport);
        ReloadCommand=new AsyncCommand(InitializeAsync,()=>IsAvailable);
        SaveDefaultCommand=new AsyncCommand(()=>RunAsync(async()=>
        {
            var value=TaxSystemExport.Identifier(DefaultIdentifier);await Task.Run(()=>_defaults.Save(value));DefaultIdentifier=value;
        },"شناسه پیش‌فرض ذخیره شد."),()=>IsAvailable);
    }
    public override Task InitializeAsync()=>RunAsync(async()=>
    {
        BusyMessage="در حال خواندن فاکتورها…";
        var documents=await Task.Run(_source.ReadIssued);var identifier=await Task.Run(_defaults.Read);
        foreach(var row in _invoices)row.PropertyChanged-=SelectionChanged;
        _invoices.Clear();Items.Clear();_choices.Clear();DefaultIdentifier=identifier;
        foreach(var document in documents)
        {
            var row=new TaxInvoiceChoice(document);row.PropertyChanged+=SelectionChanged;_invoices.Add(row);
        }
        SelectionChanged(this,new(nameof(TaxInvoiceChoice.Selected)));
    });
    private void SelectionChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName!=nameof(TaxInvoiceChoice.Selected))return;
        // Clearing the selection ends this batch; a later separate export starts
        // from each invoice's own snapshot (or the existing legacy fallback).
        if(SelectedCount==0)_choices.Clear();
        Items.Clear();
        foreach(var invoice in _invoices.Where(i=>i.Selected))
            for(var n=0;n<invoice.Document.Items.Count;n++)
            {
                var key=(invoice.Document.Id,n+1);
                if(!_choices.TryGetValue(key,out var item))
                {
                    var line=invoice.Document.Items[n];
                    _choices[key]=item=new(key.Id,key.Item2,invoice.Number,line.ProductName,string.IsNullOrEmpty(line.Sstid) ? DefaultIdentifier : line.Sstid,line.ProductId,!string.IsNullOrEmpty(line.Sstid));
                    item.PropertyChanged+=IdentifierChanged;
                }
                var batchOverride=item.ProductId is >0 ? Items.FirstOrDefault(i=>i.ProductId==item.ProductId && i.IsOverride) : null;
                if(batchOverride is not null) { _syncing=true;try {item.Identifier=batchOverride.Identifier;}finally {_syncing=false;} }
                Items.Add(item);
            }
        Changed(nameof(SelectedCount));Changed(nameof(CountLabel));Changed(nameof(CanExport));Changed(nameof(AllVisibleSelected));
    }
    private void IdentifierChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(_syncing || e.PropertyName!=nameof(TaxItemChoice.Identifier) || sender is not TaxItemChoice {IsOverride:true,ProductId:>0} edited || !Items.Contains(edited))return;
        _syncing=true;
        try {foreach(var row in Items.Where(i=>i.ProductId==edited.ProductId && i!=edited))row.Identifier=edited.Identifier;}
        finally {_syncing=false;}
    }
    public Task SaveProductIdentifiersAsync()=>RunAsync(async()=>
    {
        if(_productSstids is null)throw new DataValidationException("ذخیره شناسه کالاها در دسترس نیست.");
        var edited=Items.Where(i=>i.IsOverride && i.ProductId is >0).GroupBy(i=>i.ProductId!.Value).ToDictionary(g=>g.Key,g=>TaxSystemExport.Identifier(g.First().Identifier));
        if(edited.Count==0)throw new DataValidationException("شناسه کالایی برای ذخیره تغییر نکرده است.");
        BusyMessage="در حال ذخیره شناسه کالاها…";
        await Task.Run(()=>_productSstids.Save(edited));
    },"شناسه کالاها ذخیره شد؛ فاکتورهای قبلی تغییر نکردند.");
    public Task ExportAsync(string path)=>RunAsync(async()=>
    {
        BusyMessage="در حال بررسی مبالغ و ساخت خروجی Excel…";
        var selected=_invoices.Where(i=>i.Selected).ToDictionary(i=>i.Document.Id,i=>i.Document.Revision);
        var identifiers=Items.ToDictionary(i=>(i.InvoiceId,i.LineNumber),i=>TaxSystemExport.Identifier(i.Identifier));
        if(selected.Count==0)throw new DataValidationException("حداقل یک فاکتور را انتخاب کنید.");
        await Task.Run(()=>
        {
            var rows=TaxSystemExport.Build(_source.ReadSelected(selected)).Select(row=>row with {ItemIdentifier=identifiers[(row.InvoiceId,row.LineNumber)]}).ToArray();
            _export.Save(path,rows);
        });
    },"فایل Excel ذخیره شد؛ این کار به معنی ارسال به سامانه نیست.");
    public Task ExportDetailsAsync(string path)=>RunAsync(async()=>
    {
        BusyMessage="در حال بررسی فاکتورها و ساخت جزئیات مودیان…";
        var selected=_invoices.Where(i=>i.Selected).ToDictionary(i=>i.Document.Id,i=>i.Document.Revision);
        if(selected.Count==0)throw new DataValidationException("حداقل یک فاکتور را انتخاب کنید.");
        if(_detailsExport is null || _sellerIdentifier is null)throw new DataValidationException("خروجی جزئیات در دسترس نیست.");
        await Task.Run(()=>_detailsExport.Save(path,_source.ReadSelected(selected),_sellerIdentifier()));
    },"فایل Excel ذخیره شد؛ این کار به معنی ارسال به سامانه نیست.");
    protected override void StateChanged() {base.StateChanged();Changed(nameof(CanExport));}
}
