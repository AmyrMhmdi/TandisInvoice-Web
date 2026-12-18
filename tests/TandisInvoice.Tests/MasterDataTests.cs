using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class MasterDataTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private SqliteMasterDataStore Store => _database.Store;

    [Fact]
    public void Settings_SaveAndUpdateAllFieldsWithoutDuplicatesOrLosingUnexposedFields()
    {
        _database.Scalar("UPDATE CompanySettings SET County='Preserved county', BankAccountNumber='00120', CurrencyCode='IRR'");
        var value = new CompanySettings
        {
            CompanyName = "شرکت نمونه", EconomicNumber = "00123456", NationalIdentifier = "00123456789",
            PostalCode = "0012345678", Province = "استان نمونه", City = "شهر نمونه", Address = "نشانی نمونه", Phone = "02112345678",
            BankName = "بانک نمونه", BankInformation = "حساب نمونه", IBAN = "IR000000000000000000000000", CardNumber = "0000000000000000", DefaultTaxBasisPoints = 925
        };
        Store.SaveCompanySettings(value);
        Assert.Equal(value, Store.GetCompanySettings());
        value.CompanyName = "نام تازه";
        value.DefaultTaxBasisPoints = 1000;
        Store.SaveCompanySettings(value);
        Store.SaveCompanySettings(value);
        Assert.Equal(value, Store.GetCompanySettings());
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM CompanySettings"));
        Assert.Equal("Preserved county", _database.Scalar("SELECT County FROM CompanySettings"));
        Assert.Equal("00120", _database.Scalar("SELECT BankAccountNumber FROM CompanySettings"));
    }

    [Fact]
    public void Customer_CreateUpdateAndDeactivateRetainsAllFieldsAndIdentity()
    {
        var value = new Customer
        {
            Name = "خریدار نمونه", PersonType = "Legal", NationalIdentifier = "00123456789", EconomicNumber = "001234",
            PostalCode = "0012345678", Province = "استان", County = "شهرستان", City = "شهر", Address = "نشانی", Phone = "02112345678", Notes = "یادداشت"
        };
        var saved = Store.SaveCustomer(value);
        Assert.True(saved.Id > 0);
        Assert.Equal(value with { Id = saved.Id }, Assert.Single(Store.SearchCustomers()));
        var updated = saved with { Name = "نام جدید", Notes = "یادداشت جدید" };
        Store.SaveCustomer(updated);
        Assert.Equal(updated, Assert.Single(Store.SearchCustomers()));
        Store.SetCustomerActive(saved.Id, false);
        Assert.Equal(updated with { IsActive = false }, Assert.Single(Store.SearchCustomers()));
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM Customers"));
        Store.SetCustomerActive(saved.Id, true);
        Assert.True(Assert.Single(Store.SearchCustomers()).IsActive);
    }

    [Fact]
    public void Customer_RequiresOnlyNameAndCanClearOptionalFields()
    {
        var saved = Store.SaveCustomer(new Customer { Name = "فقط نام" });
        Assert.Equal(saved, Assert.Single(Store.SearchCustomers()));
        saved = Store.SaveCustomer(saved with { PersonType = "Natural", Phone = "0211234", Notes = "متن" });
        Store.SaveCustomer(saved with { PersonType = "", Phone = "", Notes = "" });
        Assert.Equal("", Assert.Single(Store.SearchCustomers()).PersonType);
        Assert.Throws<DataValidationException>(() => Store.SaveCustomer(new Customer { Name = "   " }));
    }

    [Fact]
    public void Product_CreateUpdatePriceAndDeactivateWithoutDeletion()
    {
        var saved = Store.SaveProduct(new Product { Name = "جدول بتنی", ProductCode = "P-001", Unit = "عدد", DefaultUnitPriceMinor = 12345678900 });
        Assert.True(saved.Id > 0);
        Assert.Equal(saved, Assert.Single(Store.SearchProducts()));
        var updated = Store.SaveProduct(saved with { DefaultUnitPriceMinor = long.MaxValue, Unit = "مترمربع" });
        Assert.Equal(long.MaxValue, Assert.Single(Store.SearchProducts()).DefaultUnitPriceMinor);
        Assert.Equal("9,223,372,036,854,775,807", updated.PriceDisplay);
        Store.SetProductActive(saved.Id, false);
        Assert.Equal(updated with { IsActive = false }, Assert.Single(Store.SearchProducts()));
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM Products"));
        Store.SetProductActive(saved.Id, true);
        Assert.True(Assert.Single(Store.SearchProducts()).IsActive);
    }

    [Fact]
    public void Product_NegativePriceIsRejectedForInsertAndUpdate()
    {
        Assert.Throws<DataValidationException>(() => Store.SaveProduct(new Product { Name = "کالا", Unit = "عدد", DefaultUnitPriceMinor = -1 }));
        Assert.Empty(Store.SearchProducts());
        var saved = Store.SaveProduct(new Product { Name = "کالا", Unit = "عدد", DefaultUnitPriceMinor = 100 });
        Assert.Throws<DataValidationException>(() => Store.SaveProduct(saved with { DefaultUnitPriceMinor = -10 }));
        Assert.Equal(100L, Assert.Single(Store.SearchProducts()).DefaultUnitPriceMinor);
    }

    [Theory]
    [InlineData("", "عدد")]
    [InlineData("   ", "عدد")]
    [InlineData("نام", "")]
    public void Product_RequiresNameAndUnit(string name, string unit) =>
        Assert.Throws<DataValidationException>(() => Store.SaveProduct(new Product { Name = name, Unit = unit }));

    [Fact]
    public void OptionalProductCode_IsNullableAndDuplicateCodeHasPersianError()
    {
        Store.SaveProduct(new Product { Name = "الف", Unit = "کیلوگرم" });
        Store.SaveProduct(new Product { Name = "ب", Unit = "واحد دلخواه", ProductCode = " " });
        var coded = Store.SaveProduct(new Product { Name = "ج", Unit = "عدد", ProductCode = "X" });
        var error = Assert.Throws<DataValidationException>(() => Store.SaveProduct(new Product { Name = "د", Unit = "عدد", ProductCode = "X" }));
        Assert.Contains("تکراری", error.Message);
        Assert.Equal(3, Store.SearchProducts().Count);
        Store.SaveProduct(coded with { ProductCode = "" });
        Assert.Equal(3L, _database.Scalar("SELECT count(*) FROM Products WHERE ProductCode IS NULL"));
    }

    [Fact]
    public void Search_NormalizesPersianLettersAndDigitsAndTreatsSqlInputLiterally()
    {
        Store.SaveCustomer(new Customer { Name = "علي كريمي", NationalIdentifier = "0012345678" });
        Store.SaveCustomer(new Customer { Name = "دیگر", EconomicNumber = "987654321" });
        Assert.Single(Store.SearchCustomers("علی کریمی"));
        Assert.Single(Store.SearchCustomers("۰۰۱۲۳"));
        Assert.Single(Store.SearchCustomers("٩٨٧٦"));
        Assert.Empty(Store.SearchCustomers("%' OR 1=1 --"));
        Store.SaveProduct(new Product { Name = "كفپوش", ProductCode = "ABC-12", Unit = "مترمربع" });
        Assert.Single(Store.SearchProducts("کفپوش"));
        Assert.Single(Store.SearchProducts("abc-۱۲"));
        Assert.Empty(Store.SearchProducts("%"));
    }

    [Fact]
    public void MasterDataEdits_DoNotAlterIssuedInvoiceSnapshots()
    {
        var customer = Store.SaveCustomer(new Customer { Name = "Original buyer" });
        var product = Store.SaveProduct(new Product { Name = "Original product", Unit = "عدد", DefaultUnitPriceMinor = 1200 });
        _database.Scalar("""
            INSERT INTO Invoices (InvoiceNumber,CustomerId,CustomerNameSnapshot,InvoiceDate,CompanySnapshotJson)
                SELECT 'INV-001',Id,Name,'2026-10-16','{"CompanyName":"Original seller"}' FROM Customers;
            INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductId,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                SELECT 1,1,Id,Name,Unit,1000000,DefaultUnitPriceMinor,1200,1200 FROM Products;
            UPDATE Invoices SET Status='Issued',IssuedAt='2026-10-16T12:00:00Z',SubtotalMinor=1200,TotalMinor=1200;
            """);
        Store.SaveCustomer(customer with { Name = "Changed buyer" });
        Store.SaveProduct(product with { Name = "Changed product", DefaultUnitPriceMinor = 9000 });
        Store.SaveCompanySettings(new CompanySettings { CompanyName = "Changed seller" });
        Store.SetCustomerActive(customer.Id, false);
        Store.SetProductActive(product.Id, false);
        Assert.Equal("Original buyer", _database.Scalar("SELECT CustomerNameSnapshot FROM Invoices"));
        Assert.Equal("Original product", _database.Scalar("SELECT ProductNameSnapshot FROM InvoiceItems"));
        Assert.Equal(1200L, _database.Scalar("SELECT UnitPriceMinor FROM InvoiceItems"));
        Assert.Equal("Original seller", _database.Scalar("SELECT json_extract(CompanySnapshotJson,'$.CompanyName') FROM Invoices"));
        new DatabaseInitializer(_database.Paths).Initialize();
        Assert.Equal(7L, _database.Scalar("PRAGMA user_version"));
        Assert.Equal(1L, _database.Scalar("SELECT count(*) FROM Customers"));
    }

    [Fact]
    public void MissingRecordUpdates_AreNotSilentlyInserted()
    {
        Assert.Throws<DataValidationException>(() => Store.SaveCustomer(new Customer { Id = 999, Name = "نام" }));
        Assert.Throws<DataValidationException>(() => Store.SaveProduct(new Product { Id = 999, Name = "نام", Unit = "عدد" }));
        Assert.Throws<DataValidationException>(() => Store.SetCustomerActive(999, false));
        Assert.Throws<DataValidationException>(() => Store.SetProductActive(999, false));
    }

    [Fact]
    public void InvalidSettings_AreRejectedWithoutChangingSavedValues()
    {
        var valid = new CompanySettings { CompanyName = "نام" };
        Store.SaveCompanySettings(valid);
        foreach (var invalid in new[] { valid with { DefaultTaxBasisPoints = 10001 }, valid with { DefaultTaxBasisPoints = -1 },
            valid with { PostalCode = "12" }, valid with { IBAN = "IR123" }, valid with { CardNumber = "123" }, valid with { EconomicNumber = "abc" } })
            Assert.Throws<DataValidationException>(() => Store.SaveCompanySettings(invalid));
        Assert.Equal(valid, Store.GetCompanySettings());
    }

    public void Dispose() => _database.Dispose();
}
