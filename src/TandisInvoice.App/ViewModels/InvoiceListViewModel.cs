using System.Collections.ObjectModel;
using System.Windows.Input;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class InvoiceListViewModel : EditorViewModel
{
    private readonly IInvoiceStore _store;
    private readonly IExcelSynchronization? _excel;
    public bool HasExcelService => _excel is not null;
    public string ExcelConnectionStatus { get; private set; } = "";
    public bool CanSyncExcel => !IsBusy && _excel is not null && Selected is {RequiresRevisedOutput:false} && (Selected.Status == InvoiceStatus.Issued || Selected.ExcelSync?.NeedsRecovery == true) && Selected.ExcelSync?.State != ExcelSyncState.Completed;
    public ICommand SyncExcelCommand { get; }

    private InvoiceListEntry? _selected;
    public ObservableCollection<InvoiceListEntry> Items { get; } = [];
    public InvoiceListEntry? Selected { get => _selected; set { _selected = value; Changed(); Changed(nameof(CanSyncExcel)); Changed(nameof(HasSelectedExcelAttention)); Changed(nameof(SelectedExcelAttention)); Changed(nameof(HasExcelAttention)); Changed(nameof(ExcelAttention)); CommandManager.InvalidateRequerySuggested(); } }
    public bool HasSelectedExcelAttention => Selected?.RequiresRevisedOutput == true || Selected?.ExcelSync is {State: ExcelSyncState.Pending or ExcelSyncState.Failed} || Selected?.ExcelSync?.NeedsRecovery == true || !string.IsNullOrWhiteSpace(Selected?.ExcelSync?.Error);
    public string SelectedExcelAttention => !string.IsNullOrWhiteSpace(Selected?.ExcelSync?.Error) ? Selected.ExcelSync.Error : Selected?.ExcelSync?.NeedsRecovery == true ? "ثبت Excel ناتمام است؛ جزئیات و تلاش مجدد را بررسی کنید." : Selected?.ExcelSyncLabel ?? "";
    private int ExcelAttentionCount => Items.Count(item => item.RequiresRevisedOutput || item.ExcelSync is {State: ExcelSyncState.Pending or ExcelSyncState.Failed} || item.ExcelSync?.NeedsRecovery == true || !string.IsNullOrWhiteSpace(item.ExcelSync?.Error));
    public bool HasExcelAttention => ExcelAttentionCount > 0;
    public string ExcelAttention => HasSelectedExcelAttention ? SelectedExcelAttention : HasExcelAttention ? $"{ExcelAttentionCount} فاکتور نیاز به بررسی Excel دارد؛ ردیف را انتخاب و جزئیات را باز کنید." : "";
    public bool IsEmpty => Items.Count == 0;
    public override bool HasUnsavedChanges => false;
    public ICommand ReloadCommand { get; }
    public ICommand OpenCommand { get; }
    public InvoiceListViewModel(IInvoiceStore store, Action<long> open, IExcelSynchronization? excel = null)
    {
        _store = store; _excel = excel; SyncExcelCommand = new AsyncCommand(SyncExcelAsync, () => CanSyncExcel);
        ReloadCommand = new AsyncCommand(InitializeAsync, () => !IsBusy);
        OpenCommand = new RelayCommand(() => open(Selected!.Id), () => !IsBusy && Selected is not null);
    }
    public override Task InitializeAsync() => RunAsync(LoadAsync);
    private async Task LoadAsync()
    {
        var selectedId = Selected?.Id;
        var values = await Task.Run(_store.List);
        Items.Clear(); foreach (var value in values) Items.Add(value);
        Selected = Items.FirstOrDefault(item => item.Id == selectedId) ?? Items.FirstOrDefault(); Changed(nameof(IsEmpty));
        if (_excel is not null) { ExcelConnectionStatus = (await Task.Run(_excel.Connection)).Status; Changed(nameof(ExcelConnectionStatus)); }
    }
    public Task SyncExcelAsync() => RunAsync(async () =>
    {
        BusyMessage="در حال پشتیبان‌گیری و اعتبارسنجی ثبت در Excel…";
        if (_excel is null || Selected is null) throw new DataValidationException("فاکتور را انتخاب و اتصال Excel آزمایشی را بررسی کنید.");
        var result = await Task.Run(() => _excel.Synchronize(Selected.Id)); await LoadAsync();
        if (result.State != ExcelSyncState.Completed) throw new DataValidationException(result.Error);
    }, "همگام‌سازی Excel آزمایشی اعتبارسنجی و کامل شد.");
    protected override void StateChanged() { base.StateChanged(); Changed(nameof(CanSyncExcel)); }
}
