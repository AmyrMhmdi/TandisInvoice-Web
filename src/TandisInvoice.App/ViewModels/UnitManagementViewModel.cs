using System.Collections.ObjectModel;
using System.Windows.Input;
using TandisInvoice.Core;
namespace TandisInvoice.App.ViewModels;

public sealed class UnitManagementViewModel : EditorViewModel
{
    private readonly IMasterDataStore _store;
    private readonly Func<string, bool> _confirmDelete;
    private string? _selected;
    public ObservableCollection<string> Units { get; } = [];
    public string? Selected { get => _selected; set { _selected = value; Changed(); StateChanged(); } }
    public string NewUnitName { get; set; } = "";
    public override bool HasUnsavedChanges => false;
    public ICommand AddCommand { get; }
    public ICommand DeleteCommand { get; }
    public UnitManagementViewModel(IMasterDataStore store, Func<string, bool>? confirmDelete = null)
    {
        _store = store; _confirmDelete = confirmDelete ?? ConfirmationDialogs.Confirm;
        AddCommand = new AsyncCommand(AddAsync, () => !IsBusy);
        DeleteCommand = new AsyncCommand(DeleteAsync, () => !IsBusy && Selected is not null);
    }
    public override Task InitializeAsync() => RunAsync(RefreshAsync);
    private async Task RefreshAsync()
    {
        var selected = Selected;
        var values = await Task.Run(_store.GetUnits);
        Units.Clear(); foreach (var value in values) Units.Add(value);
        Selected = values.Contains(selected) ? selected : values.FirstOrDefault();
    }
    public Task AddAsync() => RunAsync(async () =>
    {
        var added = await Task.Run(() => _store.AddUnit(NewUnitName));
        await RefreshAsync(); Selected = added; NewUnitName = ""; Changed(nameof(NewUnitName));
    }, "واحد ثبت شد و در فهرست انتخاب واحد در دسترس است.");
    public Task DeleteAsync() => RunAsync(async () =>
    {
        var selected = Selected ?? throw new DataValidationException("یک واحد را انتخاب کنید.");
        if (!_confirmDelete($"واحد «{selected}» حذف شود؟ فقط واحد بدون استفاده قابل حذف است."))
        { Warn("حذف واحد انجام نشد."); return; }
        await Task.Run(() => _store.DeleteUnit(selected));
        await RefreshAsync(); Message = "واحد بدون استفاده حذف شد؛ سوابق فاکتورها محفوظ است.";
    }, success: null);
}
