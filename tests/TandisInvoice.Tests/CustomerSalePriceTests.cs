using System.Text.Json;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class CustomerSalePriceTests
{
    private sealed class Fixture : IDisposable
    {
        internal TestDatabase Db { get; } = new();
        internal SqliteInvoiceStore Invoices => new(new(Db.Paths));
        internal Customer Buyer { get; }
        internal Product Concrete { get; }
        internal Product Temporary { get; }
        internal Fixture()
        {
            Db.Store.SaveCompanySettings(new() { CompanyName = "Company", NextInvoiceNumber = 2129, DefaultTaxBasisPoints = 1000 });
            Buyer = Db.Store.SaveCustomer(new() { Name = "Buyer" });
            Concrete = Db.Store.SaveProduct(new() { Name = "Concrete", Unit = "عدد", DefaultUnitPriceMinor = 1001 });
            Temporary = Db.Store.SaveProduct(new() { Name = "Temporary", Unit = "عدد", Category = ProductCategories.Temporary, DefaultUnitPriceMinor = 2001 });
        }
        internal InvoiceDocument Sale(Product product, long price, DateOnly date, Customer? buyer = null, bool issue = true, long? secondPrice = null)
        {
            var line = new InvoiceLine { ProductId = product.Id, ProductName = product.Name, ProductCode = product.ProductCode,
                Unit = product.Unit, UnitPriceRials = price, QuantityMicros = 1_000_000 };
            var document = new InvoiceDocument { Date = date, Customer = CustomerSnapshot.From(buyer ?? Buyer), TaxBasisPoints = 1000,
                Items = secondPrice is null ? [line] : [line, line with { UnitPriceRials = secondPrice.Value }] };
            return issue ? Invoices.Issue(document, Invoices.PreviewIssue(document).InvoiceNumber) : Invoices.SaveDraft(document);
        }
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public void LatestSaleUsesInvoiceDateThenInvoiceIdThenLastLineWithStableResults()
    {
        using var f = new Fixture(); var day = new DateOnly(2026, 10, 16);
        var first = f.Sale(f.Concrete, 111, day);
        f.Sale(f.Concrete, 999, day.AddDays(-1)); // Higher ID/issuance time must not defeat the sale date.
        Assert.Equal(first.Id, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].InvoiceId);
        var later = f.Sale(f.Concrete, 222, day);
        Assert.Equal(later.Id, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].InvoiceId);
        var duplicate = f.Sale(f.Concrete, 333, day, secondPrice: 444);
        var expected = new LastSalePrice(444, duplicate.Id, duplicate.InvoiceNumber!, day);
        for (var i = 0; i < 5; i++) Assert.Equal(expected, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id]);
        Assert.Empty(f.Invoices.LastSalePrices(0)); Assert.Empty(f.Invoices.LastSalePrices(-1));
    }

    [Fact]
    public void CancelledDraftAndUnverifiedLegacyRowsNeverOverrideAValidSale()
    {
        using var f = new Fixture(); var day = new DateOnly(2026, 10, 16);
        var valid = f.Sale(f.Concrete, 123, day);
        var cancelled = f.Sale(f.Concrete, 456, day.AddDays(1)); f.Invoices.Cancel(cancelled.Id, cancelled.Revision, "Test cancellation");
        f.Sale(f.Concrete, 789, day.AddDays(2), issue: false);
        // Legacy/import-like record has matching text/IDs but no application issuance evidence.
        f.Db.Scalar($"""
            INSERT INTO Invoices(InvoiceNumber,CustomerId,CustomerNameSnapshot,InvoiceDate) VALUES('2128',{f.Buyer.Id},'Buyer','2026-12-31');
            INSERT INTO InvoiceItems(InvoiceId,LineNumber,ProductId,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                VALUES(last_insert_rowid(),1,{f.Concrete.Id},'Concrete','عدد',1000000,999,999,999);
            UPDATE Invoices SET Status='Issued',IssuedAt='2026-12-31T12:00:00Z',SubtotalMinor=999,TotalMinor=999 WHERE InvoiceNumber='2128';
            """);
        Assert.Equal(valid.Id, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].InvoiceId);
        var replacement = f.Invoices.CreateReplacement(cancelled.Id);
        Assert.Equal(123, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].UnitPriceRials);
        var issuedReplacement = f.Invoices.Issue(replacement, f.Invoices.PreviewIssue(replacement).InvoiceNumber);
        Assert.Equal(issuedReplacement.Id, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].InvoiceId);
    }

    [Fact]
    public void StableBuyerAndProductIdsSurviveRenamesAndNeverMatchNamesOrCodes()
    {
        using var f = new Fixture(); var day = new DateOnly(2026, 10, 16);
        f.Sale(f.Concrete, 101, day); f.Sale(f.Temporary, 202, day);
        var sameBuyerName = f.Db.Store.SaveCustomer(new() { Name = f.Buyer.Name });
        var sameProductName = f.Db.Store.SaveProduct(new() { Name = f.Concrete.Name, Unit = "عدد" });
        f.Sale(f.Concrete, 303, day.AddDays(1), sameBuyerName);
        f.Sale(sameProductName, 404, day.AddDays(2));
        f.Db.Store.SaveCustomer(f.Buyer with { Name = "Renamed" });
        f.Db.Store.SaveProduct(f.Concrete with { Name = "Renamed", DefaultUnitPriceMinor = 9999, Category = ProductCategories.Temporary });
        var prices = f.Invoices.LastSalePrices(f.Buyer.Id);
        Assert.Equal(101, prices[f.Concrete.Id].UnitPriceRials); Assert.Equal(202, prices[f.Temporary.Id].UnitPriceRials);
        Assert.Equal(404, prices[sameProductName.Id].UnitPriceRials);
        Assert.Equal(303, f.Invoices.LastSalePrices(sameBuyerName.Id)[f.Concrete.Id].UnitPriceRials);
    }

    [Fact]
    public void SuggestionUsesStoredUnitPriceBeforeQuantityDiscountAndTax()
    {
        using var f = new Fixture(); var draft = f.Sale(f.Concrete, 1001, new(2026, 10, 16), issue: false);
        var issued = f.Invoices.Issue(draft with { Items = [draft.Items[0] with { QuantityMicros = 1_500_000, DiscountRials = 75 }] },
            f.Invoices.PreviewIssue(draft).InvoiceNumber);
        Assert.NotEqual(1001, issued.Totals.Final);
        Assert.Equal(1001, f.Invoices.LastSalePrices(f.Buyer.Id)[f.Concrete.Id].UnitPriceRials);
    }

    [Fact]
    public void CurrentIssuedRevisionAloneSuppliesBuyerProductAndPrice()
    {
        using var f = new RevisionFixture(); var productId = f.Original.Items[0].ProductId!.Value; var buyerId = f.Original.Customer.CustomerId!.Value;
        var first = f.Corrections.Correct(f.Change() with { Items = [f.Original.Items[0] with { UnitPriceRials = 222, StoredAmounts = null }] }, "Pricing fixture", true);
        Assert.Equal(222, f.Invoices.LastSalePrices(buyerId)[productId].UnitPriceRials);
        var masters = new SqliteMasterDataStore(f.Factory); var buyer = masters.SaveCustomer(new() { Name = "Other buyer" });
        var second = f.Corrections.Correct(first with { Customer = CustomerSnapshot.From(buyer) }, "Buyer fixture", true);
        Assert.Empty(f.Invoices.LastSalePrices(buyerId)); Assert.Equal(222, f.Invoices.LastSalePrices(buyer.Id)[productId].UnitPriceRials);
        var other = masters.SaveProduct(new() { Name = "Other product", Category = ProductCategories.Temporary, Unit = "عدد" });
        var current = f.Corrections.Correct(second with { Items = [new() { ProductId = other.Id, ProductName = other.Name, Unit = other.Unit, UnitPriceRials = 333 }] }, "Product fixture", true);
        Assert.False(f.Invoices.LastSalePrices(buyer.Id).ContainsKey(productId));
        Assert.Equal(333, f.Invoices.LastSalePrices(buyer.Id)[other.Id].UnitPriceRials);
        Assert.Equal(3, f.Corrections.History(current.Id).Count);
        f.Invoices.Cancel(current.Id, current.Revision, "Fixture cancellation"); Assert.Empty(f.Invoices.LastSalePrices(buyer.Id));
    }

    [Theory]
    [InlineData(ProductCategories.Concrete)]
    [InlineData(ProductCategories.Temporary)]
    public void NewItemSuggestsExactCustomerHistoryAndAllowsManualOverride(string category) => WpfTest.Run(async () =>
    {
        using var f = new Fixture(); var product = category == ProductCategories.Concrete ? f.Concrete : f.Temporary;
        f.Sale(product, 4001, new(2026, 10, 16));
        var invoice = new InvoiceEditorViewModel(f.Db.Store, f.Invoices); await invoice.InitializeAsync(); invoice.SelectedCustomer = invoice.Customers.Single();
        var item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = category; item.Row.SelectedProduct = item.Products.Single();
        Assert.Equal("4,001", item.Row.PriceText); Assert.Equal("آخرین فروش به این خریدار", item.Row.PriceSourceLabel);
        item.Row.PriceText = "5,001"; item.Row.QuantityText = "1.5"; item.Row.DiscountText = "2";
        Assert.Equal("قیمت دستی", item.Row.PriceSourceLabel); await item.SubmitAsync(); Assert.True(item.Accepted, item.Message);
        Assert.Equal(5001, invoice.Items.Single().ToLine().UnitPriceRials); Assert.Equal(8250, invoice.Totals!.Final);
        Assert.Equal(product.DefaultUnitPriceMinor, f.Db.Store.SearchProducts().Single(p => p.Id == product.Id).DefaultUnitPriceMinor);
        Assert.Equal(2130, f.Db.Store.GetCompanySettings().NextInvoiceNumber); // Suggestion/submit allocate nothing.
    });

    [Fact]
    public void MissingHistoryUsesDefaultAndZeroHistoryIsAValidPrice() => WpfTest.Run(async () =>
    {
        using var f = new Fixture();
        var invoice = new InvoiceEditorViewModel(f.Db.Store, f.Invoices); await invoice.InitializeAsync(); invoice.SelectedCustomer = invoice.Customers.Single();
        var item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single();
        Assert.Equal("1,001", item.Row.PriceText); Assert.Equal("قیمت پیش‌فرض کالا", item.Row.PriceSourceLabel);
        f.Sale(f.Concrete, 0, new(2026, 10, 16));
        item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single();
        Assert.Equal("0", item.Row.PriceText); Assert.Equal("آخرین فروش به این خریدار", item.Row.PriceSourceLabel);
        var noBuyer = new InvoiceItemEditorViewModel(f.Db.Store, new(), 1000, true, _ => { }, prices: new RejectReader());
        await noBuyer.InitializeAsync(); Assert.False(noBuyer.IsError, noBuyer.Message);
        noBuyer.SelectedCategory = ProductCategories.Concrete; noBuyer.Row.SelectedProduct = noBuyer.Products.Single();
        Assert.Equal("1,001", noBuyer.Row.PriceText);
    });

    [Fact]
    public void ManualAndSavedPricesSurviveReselectionCategorySwitchAndHistoryReload() => WpfTest.Run(async () =>
    {
        using var f = new Fixture(); f.Sale(f.Concrete, 100, new(2026, 10, 16)); f.Sale(f.Temporary, 200, new(2026, 10, 16));
        var item = new InvoiceItemEditorViewModel(f.Db.Store, new(), 1000, true, _ => { }, f.Buyer.Id, f.Invoices);
        await item.InitializeAsync(); item.Row.PriceText = "777";
        item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single(); Assert.Equal("777", item.Row.PriceText);
        item.Row.SelectedProduct = item.Products.Single(); Assert.Equal("777", item.Row.PriceText);
        item.SelectedCategory = ProductCategories.Temporary; item.Row.SelectedProduct = item.Products.Single();
        await item.InitializeAsync(); Assert.Equal("777", item.Row.PriceText); Assert.Equal("قیمت دستی", item.Row.PriceSourceLabel);
        item.Row.PriceText = "0"; item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single();
        Assert.Equal("0", item.Row.PriceText); Assert.Equal("قیمت دستی", item.Row.PriceSourceLabel);
        var existing = new InvoiceLine { ProductId = f.Concrete.Id, ProductName = "Stored", Unit = "تن", UnitPriceRials = 888, DiscountRials = 3 };
        var edit = new InvoiceItemEditorViewModel(f.Db.Store, existing, 1000, false, _ => { }, f.Buyer.Id, new RejectReader());
        await edit.InitializeAsync(); Assert.False(edit.IsError, edit.Message); Assert.Equal(existing, edit.Row.ToLine());
        Assert.Equal("قیمت ثبت‌شده", edit.Row.PriceSourceLabel);
        edit.Row.SelectedProduct = edit.Products.Single(); Assert.Equal("888", edit.Row.PriceText);
    });

    [Fact]
    public void ChangingBuyerOrReopeningDraftNeverRepricesExistingRowsAndNewItemsUseNewBuyer() => WpfTest.Run(async () =>
    {
        using var f = new Fixture(); var other = f.Db.Store.SaveCustomer(new() { Name = "Other" });
        f.Sale(f.Concrete, 111, new(2026, 10, 16)); f.Sale(f.Concrete, 222, new(2026, 10, 16), other);
        var invoice = new InvoiceEditorViewModel(f.Db.Store, f.Invoices); await invoice.InitializeAsync(); invoice.SelectedCustomer = invoice.Customers.Single(c => c.Id == f.Buyer.Id);
        var item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single();
        await item.SubmitAsync(); Assert.True(item.Accepted, item.Message); var original = invoice.Items.Single().ToLine();
        invoice.SelectedCustomer = invoice.Customers.Single(c => c.Id == other.Id); Assert.Equal(original, invoice.Items.Single().ToLine());
        item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = item.Products.Single();
        Assert.Equal("222", item.Row.PriceText); item.Row.PriceText = "333"; await item.SubmitAsync();
        await invoice.SaveDraftAsync(); Assert.False(invoice.IsError, invoice.Message);
        var reopened = new InvoiceEditorViewModel(f.Db.Store, f.Invoices, invoice.InvoiceId); await reopened.InitializeAsync();
        Assert.Equal(new long[] { 111, 333 }, reopened.Items.Select(row => row.ToLine().UnitPriceRials));
        item = reopened.CreateItemEditor(reopened.Items[1]); await item.InitializeAsync(); Assert.Equal("333", item.Row.PriceText);
        var saved = JsonSerializer.Serialize(f.Invoices.Get(invoice.InvoiceId)); item.Row.PriceText = "999"; item.CancelCommand.Execute(null);
        Assert.Equal(333, reopened.Items[1].ToLine().UnitPriceRials); Assert.Equal(saved, JsonSerializer.Serialize(f.Invoices.Get(invoice.InvoiceId)));
    });

    [Fact]
    public void ReadingHistoryChangesNoSchemaRecordsOrCorrectionPermissions()
    {
        using var f = new Fixture(); f.Sale(f.Concrete, 123, new(2026, 10, 16));
        var hash = ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath);
        Assert.Single(f.Invoices.LastSalePrices(f.Buyer.Id));
        Assert.Equal(hash, ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath));
        Assert.Equal(2L, f.Db.Scalar("SELECT Version FROM InvoiceRevisionSchema WHERE Id=1"));
        Assert.True(new SqliteInvoiceCorrectionStore(new(f.Db.Paths)).Access(1).Allowed);
        Assert.Equal(7L, f.Db.Scalar("PRAGMA user_version"));
    }

    private sealed class RejectReader : ICustomerSalePriceReader
    {
        public IReadOnlyDictionary<long, LastSalePrice> LastSalePrices(long customerId) => throw new InvalidOperationException("History must not be requested");
    }
}
