using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public sealed class InvoiceLineViewModel : INotifyPropertyChanged
{
    private Product? _selectedProduct;
    private string _quantity = "1", _price = "0", _discount = "0";
    private readonly Func<int> _tax;
    private readonly LineAmounts? _storedAmounts;
    private readonly Func<Product, LastSalePrice?>? _lastSalePrice;
    private bool _preservePrice;
    public string PriceSourceLabel { get; private set; } = "";
    public long? ProductId { get; private set; }
    public string ProductName { get; private set; } = "";
    public string ProductCode { get; private set; } = "";
    public string Sstid { get; private set; } = "";
    public string Unit { get; private set; } = "";
    public bool IsReadOnly { get; }
    public Product? SelectedProduct
    {
        get => _selectedProduct;
        set
        {
            _selectedProduct = value;
            if (value is not null && !IsReadOnly)
            {
                ProductId = value.Id; ProductName = value.Name; ProductCode = value.ProductCode; Sstid = value.Sstid; Unit = value.Unit;
                if (!_preservePrice)
                {
                    var sale = _lastSalePrice?.Invoke(value);
                    _price = PersianInput.FormatRials(sale?.UnitPriceRials ?? value.DefaultUnitPriceMinor);
                    PriceSourceLabel = sale is null ? "قیمت پیش‌فرض کالا" : "آخرین فروش به این خریدار";
                }
                _discount = "0";
                Notify(nameof(PriceSourceLabel));
                Notify(nameof(ProductName)); Notify(nameof(ProductCode)); Notify(nameof(Unit)); Notify(nameof(PriceText)); Notify(nameof(DiscountText));
            }
            Notify(); Recalculate();
        }
    }
    public string QuantityText { get => _quantity; set { _quantity = value; Notify(); Recalculate(); } }
    public void ClearProduct()
    {
        _selectedProduct = null; ProductId = null; ProductName = ""; ProductCode = ""; Sstid = ""; Unit = "";
        if (!_preservePrice) { _price = "0"; PriceSourceLabel = ""; Notify(nameof(PriceSourceLabel)); }
        _discount = "0";
        foreach (var property in new[] { nameof(SelectedProduct), nameof(ProductName), nameof(ProductCode), nameof(Unit), nameof(PriceText), nameof(DiscountText) }) Notify(property);
        Recalculate();
    }
    public string PriceText
    {
        get => _price;
        set
        {
            if (_price != value) { _preservePrice = true; PriceSourceLabel = "قیمت دستی"; Notify(nameof(PriceSourceLabel)); }
            _price = value; Notify(); Recalculate();
        }
    }
    public string DiscountText { get => _discount; set { _discount = value; Notify(); Recalculate(); } }
    public LineAmounts? Amounts { get; private set; }
    public string ValidationMessage { get; private set; } = "";
    public string GrossLabel => Format(Amounts?.Gross);
    public string NetLabel => Format(Amounts?.Net);
    public string TaxLabel => Format(Amounts?.Tax);
    public string FinalLabel => Format(Amounts?.Final);
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? CalculationChanged;

    public InvoiceLineViewModel(InvoiceLine line, Func<int> tax, bool readOnly = false, Func<Product, LastSalePrice?>? lastSalePrice = null)
    {
        _tax = tax; IsReadOnly = readOnly; _storedAmounts = line.StoredAmounts;
        _lastSalePrice = lastSalePrice; _preservePrice = line.ProductId is > 0;
        if (_preservePrice) PriceSourceLabel = "قیمت ثبت‌شده";
        ProductId = line.ProductId; ProductName = line.ProductName; ProductCode = line.ProductCode; Sstid = line.Sstid; Unit = line.Unit;
        _quantity = (line.QuantityMicros / (decimal)InvoiceCalculator.QuantityScale).ToString("0.######", CultureInfo.InvariantCulture);
        _price = PersianInput.FormatRials(line.UnitPriceRials); _discount = PersianInput.FormatRials(line.DiscountRials);
        Recalculate();
    }

    public InvoiceLine ToLine() => new()
    {
        ProductId = ProductId, ProductName = ProductName, ProductCode = ProductCode, Sstid = Sstid, Unit = Unit,
        QuantityMicros = InvoiceCalculator.ParseQuantity(QuantityText), UnitPriceRials = PersianInput.ParseRials(PriceText),
        DiscountRials = string.IsNullOrWhiteSpace(DiscountText) ? 0 : PersianInput.ParseRials(DiscountText)
    };

    public void Recalculate()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ProductName)) throw new DataValidationException("کالای این ردیف را انتخاب کنید.");
            Amounts = IsReadOnly && _storedAmounts is not null ? _storedAmounts : InvoiceCalculator.Calculate(ToLine(), _tax());
            ValidationMessage = "";
        }
        catch (DataValidationException exception) { Amounts = null; ValidationMessage = exception.Message; }
        Notify(nameof(Amounts)); Notify(nameof(ValidationMessage)); Notify(nameof(GrossLabel)); Notify(nameof(NetLabel)); Notify(nameof(TaxLabel)); Notify(nameof(FinalLabel));
        CalculationChanged?.Invoke(this, EventArgs.Empty);
    }
    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    private static string Format(long? value) => value is null ? "—" : PersianInput.FormatRials(value.Value);
}
