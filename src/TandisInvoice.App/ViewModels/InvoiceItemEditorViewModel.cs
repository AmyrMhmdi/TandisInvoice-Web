using System.Collections.ObjectModel;
using System.Windows.Input;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
namespace TandisInvoice.App.ViewModels;

public sealed class InvoiceItemEditorViewModel : EditorViewModel
{
    private readonly IMasterDataStore _masters;
    private readonly Action<InvoiceLine> _apply;
    private readonly int _tax;
    private readonly long? _customerId;
    private readonly ICustomerSalePriceReader? _prices;
    private IReadOnlyDictionary<long, LastSalePrice> _lastPrices = new Dictionary<long, LastSalePrice>();
    private IReadOnlyList<Product> _allProducts = [];
    private string? _selectedCategory;
    public IReadOnlyList<string> Categories => ProductCategories.All;
    public string? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (value == _selectedCategory) return;
            _selectedCategory = ProductCategories.IsValid(value) ? value : null;
            Row.ClearProduct(); RefreshProducts(); Changed(); Changed(nameof(CanSelectProduct));
        }
    }
    public bool CanSelectProduct => IsAvailable && ProductCategories.IsValid(SelectedCategory);
    public InvoiceLineViewModel Row { get; }
    public ObservableCollection<Product> Products { get; private set; } = [];
    public bool IsNew { get; }
    public string Title => IsNew ? "افزودن کالا به فاکتور" : "ویرایش کالای فاکتور";
    public string SubmitLabel => IsNew ? "افزودن" : "ذخیره تغییرات";
    public bool Accepted { get; private set; }
    public event EventHandler? CloseRequested;
    public override bool HasUnsavedChanges => false;
    public ICommand SubmitCommand { get; }
    public ICommand CancelCommand { get; }
    public InvoiceItemEditorViewModel(IMasterDataStore masters, InvoiceLine line, int tax, bool isNew, Action<InvoiceLine> apply,
        long? customerId = null, ICustomerSalePriceReader? prices = null)
    {
        _masters = masters; _tax = tax; _apply = apply; IsNew = isNew;
        _customerId = customerId; _prices = prices;
        Row = new InvoiceLineViewModel(line with { }, () => tax, lastSalePrice: product => _lastPrices.GetValueOrDefault(product.Id));
        SubmitCommand = new AsyncCommand(SubmitAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty), () => !IsBusy);
    }
    public override Task InitializeAsync() => RunAsync(async () =>
    {
        _allProducts = await Task.Run(() => _masters.SearchProducts());
        if (IsNew && _customerId is > 0 && _prices is not null)
            _lastPrices = await Task.Run(() => _prices.LastSalePrices(_customerId.Value));
        // Infer the current catalogue category without reapplying today's price or unit.
        if (!IsNew && SelectedCategory is null) _selectedCategory = _allProducts.FirstOrDefault(p => p.Id == Row.ProductId)?.Category ?? ProductCategories.Concrete;
        RefreshProducts(); Changed(nameof(SelectedCategory)); Changed(nameof(CanSelectProduct));
    });
    private void RefreshProducts()
    {
        // A fresh collection also clears the suggestion control's previous search filter.
        Products = new(_allProducts.Where(p => p.IsActive && p.Category == SelectedCategory)); Changed(nameof(Products));
    }
    protected override void StateChanged() { base.StateChanged(); Changed(nameof(CanSelectProduct)); }
    public async Task SubmitAsync()
    {
        await RunAsync(() =>
        {
            var line = Row.ToLine();
            if (IsNew && !ProductCategories.IsValid(SelectedCategory)) throw new DataValidationException("دستهٔ کالا را انتخاب کنید.");
            if (Row.SelectedProduct is { } product && product.Category != SelectedCategory) throw new DataValidationException("کالا را از دستهٔ انتخاب‌شده انتخاب کنید.");
            if (line.ProductId is null or <= 0 || string.IsNullOrWhiteSpace(line.ProductName) || string.IsNullOrWhiteSpace(line.Unit))
                throw new DataValidationException("کالای ردیف را انتخاب کنید.");
            InvoiceCalculator.Calculate(line, _tax);
            _apply(line); Accepted = true;
            return Task.CompletedTask;
        });
        if (Accepted) CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
