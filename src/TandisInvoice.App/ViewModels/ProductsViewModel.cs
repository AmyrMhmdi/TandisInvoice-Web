using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class ProductsViewModel : MasterListViewModel<Product>
{
    private readonly IMasterDataStore _store;
    private readonly Func<string, bool> _confirmDelete;
    private string _originalPrice = "0";
    private bool _isAddingUnit;
    public const string AllCategories = "همه";
    private string _categoryFilter = ProductCategories.Concrete;
    public IReadOnlyList<string> Categories => ProductCategories.All;
    public IReadOnlyList<string> CategoryFilters { get; } = new[] { AllCategories, ProductCategories.Concrete, ProductCategories.Temporary };
    public ICollectionView FilteredProducts { get; }
    public bool CategoryIsEmpty => FilteredProducts.IsEmpty;
    public string CategoryFilter
    {
        get => _categoryFilter;
        set
        {
            if (value != AllCategories && !ProductCategories.IsValid(value)) return;
            _categoryFilter = value; FilteredProducts.Refresh(); Changed(); Changed(nameof(CategoryIsEmpty));
            if (CanBrowse) Selected = FilteredProducts.Cast<Product>().FirstOrDefault();
        }
    }
    public string? EditorCategory
    {
        get => ProductCategories.IsValid(Editor.Category) ? Editor.Category : null;
        set
        {
            Editor.Category = value ?? "";
            Changed(); Changed(nameof(ProductDetailsEnabled));
        }
    }
    public bool ProductDetailsEnabled => EditorEnabled && ProductCategories.IsValid(Editor.Category);
    public ObservableCollection<string> Units { get; } = [];
    public string NewUnitName { get; set; } = "";
    public bool IsAddingUnit { get => _isAddingUnit; private set { _isAddingUnit = value; Changed(); } }
    public ICommand AddUnitCommand { get; }
    public ICommand SaveUnitCommand { get; }
    public ICommand CancelUnitCommand { get; }
    public ICommand DeleteUnitCommand { get; }
    public string PriceText { get; set; } = "0";
    protected override bool ExtraChanges => PriceText != _originalPrice || (IsAddingUnit && !string.IsNullOrWhiteSpace(NewUnitName));

    public ProductsViewModel(IMasterDataStore store, Func<string, bool>? confirmDelete = null, Func<string, bool>? confirmActive = null) : base(confirmActive)
    {
        _store = store;
        FilteredProducts = CollectionViewSource.GetDefaultView(Items);
        FilteredProducts.Filter = item => item is Product product && (CategoryFilter == AllCategories || product.Category == CategoryFilter);
        Items.CollectionChanged += (_, _) => Changed(nameof(CategoryIsEmpty));
        _confirmDelete = confirmDelete ?? ConfirmationDialogs.Confirm;
        AddUnitCommand = new RelayCommand(() => IsAddingUnit = true, () => EditorEnabled);
        SaveUnitCommand = new AsyncCommand(SaveUnitAsync, () => EditorEnabled && IsAddingUnit);
        CancelUnitCommand = new RelayCommand(CancelUnit, () => EditorEnabled);
        DeleteUnitCommand = new AsyncCommand(DeleteUnitAsync, () => EditorEnabled && !string.IsNullOrWhiteSpace(Editor.Unit));
    }

    public UnitManagementViewModel CreateUnitManager() => new(_store, _confirmDelete);
    public Task ReloadUnitsAsync() => RunAsync(async () =>
    {
        var selected = Editor.Unit;
        await BeforeRefreshAsync();
        Editor.Unit = Units.Contains(selected) ? selected : "";
        Changed(nameof(Editor));
    });

    protected override async Task BeforeRefreshAsync()
    {
        var values = await Task.Run(_store.GetUnits);
        Units.Clear();
        foreach (var value in values) Units.Add(value);
    }

    public Task SaveUnitAsync() => RunAsync(async () =>
    {
        var name = await Task.Run(() => _store.AddUnit(NewUnitName));
        Units.Add(name);
        Editor.Unit = name;
        Changed(nameof(Editor));
        CancelUnit();
    }, "واحد جدید ثبت و انتخاب شد. برای ثبت کالا، ذخیره را بزنید.");

    private void CancelUnit() { IsAddingUnit = false; NewUnitName = ""; Changed(nameof(NewUnitName)); }

    public Task DeleteUnitAsync() => RunAsync(async () =>
    {
        var name = Editor.Unit;
        if (!_confirmDelete($"واحد «{name}» حذف شود؟ این عملیات فقط برای واحد بدون استفاده انجام می‌شود.")) { Warn("حذف واحد انجام نشد."); return; }
        await Task.Run(() => _store.DeleteUnit(name));
        Units.Remove(name);
        Editor.Unit = "";
        Changed(nameof(Editor));
        Message = "واحد بدون استفاده حذف شد. اطلاعات کالاهای موجود و سوابق فاکتورها تغییر نکرد.";
    }, success: null);

    protected override void EditorChanged()
    {
        if (Editor.Id == 0) Editor.Category = "";
        Changed(nameof(EditorCategory)); Changed(nameof(ProductDetailsEnabled));
        if (!string.IsNullOrEmpty(Editor.Unit)) Editor.Unit = UnitNames.Normalize(Editor.Unit);
        else if (Editor.Id == 0) Editor.Unit = Units.Contains("عدد") ? "عدد" : Units.FirstOrDefault() ?? "";
        CancelUnit();
        PriceText = PersianInput.FormatRials(Editor.DefaultUnitPriceMinor);
        _originalPrice = PriceText;
        Changed(nameof(PriceText));
    }
    public void FormatPrice()
    {
        try { PriceText = PersianInput.FormatRials(PersianInput.ParseRials(PriceText)); Changed(nameof(PriceText)); }
        catch (DataValidationException) { /* Keep invalid input visible; Save displays the validation message. */ }
    }
    protected override Product PrepareSave()
    {
        if (!ProductCategories.IsValid(Editor.Category)) throw new DataValidationException("دستهٔ کالا را انتخاب کنید.");
        if (IsAddingUnit && !string.IsNullOrWhiteSpace(NewUnitName))
            throw new DataValidationException("ابتدا واحد جدید را ثبت کنید یا از افزودن واحد انصراف دهید.");
        if (CategoryFilter != AllCategories) CategoryFilter = Editor.Category;
        return Editor with { DefaultUnitPriceMinor = PersianInput.ParseRials(PriceText) };
    }
    protected override void StateChanged()
    {
        base.StateChanged(); Changed(nameof(ProductDetailsEnabled));
    }
    protected override Product Copy(Product value) => value with { };
    protected override bool IsVisible(Product value) => CategoryFilter == AllCategories || value.Category == CategoryFilter;
    protected override long Id(Product value) => value.Id;
    protected override bool IsActive(Product value) => value.IsActive;
    protected override IReadOnlyList<Product> Search(string search) => _store.SearchProducts(search);
    protected override Product Save(Product value) => _store.SaveProduct(value);
    protected override void SetActive(long id, bool active) => _store.SetProductActive(id, active);
}
