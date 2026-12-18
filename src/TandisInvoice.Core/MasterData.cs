namespace TandisInvoice.Core;

// Editable copies are used by the UI; repositories return detached records, never live invoice data.
public sealed record CompanySettings
{
    public string CompanyName { get; set; } = "";
    public string EconomicNumber { get; set; } = "";
    public string NationalIdentifier { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string Province { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string BankName { get; set; } = "";
    public string BankInformation { get; set; } = "";
    public string IBAN { get; set; } = "";
    public string CardNumber { get; set; } = "";
    public int DefaultTaxBasisPoints { get; set; }
    public long? NextInvoiceNumber { get; set; }
}

public sealed record Customer
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string PersonType { get; set; } = "";
    public string NationalIdentifier { get; set; } = "";
    public string EconomicNumber { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string Province { get; set; } = "";
    public string County { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string StatusLabel => IsActive ? "فعال" : "غیرفعال";
    public string PersonTypeLabel => PersonType switch { "Natural" => "حقیقی", "Legal" => "حقوقی", _ => "تعیین نشده" };
}

public sealed record Product
{
    public long Id { get; set; }
    public string Category { get; set; } = ProductCategories.Concrete;
    public string Name { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string Sstid { get; set; } = "";
    public string Unit { get; set; } = "";
    public long DefaultUnitPriceMinor { get; set; }
    public bool IsActive { get; set; } = true;
    public string StatusLabel => IsActive ? "فعال" : "غیرفعال";
    public string PriceDisplay => PersianInput.FormatRials(DefaultUnitPriceMinor);
}

public interface IMasterDataStore
{
    CompanySettings GetCompanySettings();
    void SaveCompanySettings(CompanySettings settings);
    IReadOnlyList<Customer> SearchCustomers(string search = "");
    Customer SaveCustomer(Customer customer);
    void SetCustomerActive(long id, bool isActive);
    IReadOnlyList<Product> SearchProducts(string search = "");
    Product SaveProduct(Product product);
    void SetProductActive(long id, bool isActive);
    IReadOnlyList<string> GetUnits();
    string AddUnit(string name);
    void DeleteUnit(string name);
}

public sealed class DataValidationException(string message) : Exception(message);
