using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class ProductCategoryTests
{
    private static Product Add(TestDatabase db, string category, string name = "کالا", string code = "") =>
        db.Store.SaveProduct(new Product { Category = category, Name = name, ProductCode = code, Unit = "عدد", DefaultUnitPriceMinor = 1001 });

    [Fact]
    public void ExactlyTwoCategoriesPersistWithoutChangingIdentityOrCodeUniqueness()
    {
        using var db = new TestDatabase();
        Assert.Equal(new[] { "قطعات بتنی", "کالای موقت" }, ProductCategories.All);
        var concrete = Add(db, ProductCategories.Concrete, code: "P-001");
        var temporary = Add(db, ProductCategories.Temporary);
        var reopened = new SqliteMasterDataStore(new(db.Paths));
        Assert.Equal(ProductCategories.Temporary, reopened.SearchProducts().Single(p => p.Id == temporary.Id).Category);
        var changed = reopened.SaveProduct(concrete with { Category = ProductCategories.Temporary });
        Assert.Equal(concrete.Id, changed.Id); Assert.Equal(concrete.ProductCode, changed.ProductCode);
        Assert.Equal(concrete.Unit, changed.Unit); Assert.Equal(concrete.DefaultUnitPriceMinor, changed.DefaultUnitPriceMinor);
        Assert.Throws<DataValidationException>(() => Add(db, ProductCategories.Concrete, code: "P-001"));
        Assert.Throws<DataValidationException>(() => Add(db, ""));
        Assert.Throws<DataValidationException>(() => Add(db, "Other"));
        Assert.Throws<SqliteException>(() => db.Scalar("UPDATE Products SET Category='Other'"));
        db.Store.SetProductActive(temporary.Id, false);
        Assert.False(reopened.SearchProducts().Single(p => p.Id == temporary.Id).IsActive);
        Assert.Equal(2L, db.Scalar("SELECT count(*) FROM Products"));
    }

    [Fact]
    public void CatalogueFiltersSearchAndRequiredCategoryBindingsWorkOffscreen() => WpfTest.Run(async () =>
    {
        using var db = new TestDatabase();
        Add(db, ProductCategories.Temporary, "الف موقت", "TMP-12");
        var concrete = Add(db, ProductCategories.Concrete, "بتن", "CON-12");
        var model = new ProductsViewModel(db.Store); var list = new ProductsView(model); var form = new ProductsEditorView(model);
        await model.InitializeAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(ProductCategories.Concrete, model.CategoryFilter);
        Assert.Equal(concrete.Id, model.Selected!.Id);
        Assert.Single(model.FilteredProducts.Cast<Product>());
        Assert.Same(model.FilteredProducts, ((DataGrid)list.FindName("RecordsGrid")).ItemsSource);
        model.CategoryFilter = ProductCategories.Temporary;
        Assert.Equal("TMP-12", Assert.Single(model.FilteredProducts.Cast<Product>()).ProductCode);
        model.SearchText = "con-۱۲"; await model.InitializeAsync();
        Assert.True(model.CategoryIsEmpty); Assert.Null(model.Selected);
        model.CategoryFilter = ProductsViewModel.AllCategories;
        Assert.Equal(concrete.Id, Assert.Single(model.FilteredProducts.Cast<Product>()).Id);
        model.SearchText = ""; await model.InitializeAsync(); Assert.Equal(2, model.FilteredProducts.Cast<Product>().Count());
        model.AddCommand.Execute(null); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Null(model.EditorCategory); Assert.False(model.ProductDetailsEnabled);
        Assert.False(((WrapPanel)form.FindName("ProductDetails")).IsEnabled);
        await model.SaveAsync(); Assert.True(model.IsError); Assert.Equal("دستهٔ کالا را انتخاب کنید.", model.Message);
        var category = (ComboBox)form.FindName("CategoryInput"); category.SelectedItem = ProductCategories.Temporary;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(model.ProductDetailsEnabled); Assert.True(((WrapPanel)form.FindName("ProductDetails")).IsEnabled);
        model.Editor.Name = "جدید"; model.PriceText = "6,400,000";
        await model.SaveAsync(); Assert.False(model.IsError, model.Message);
        Assert.Equal(ProductCategories.Temporary, db.Store.SearchProducts("جدید").Single().Category);
        model.EditCommand.Execute(null); Assert.Equal(ProductCategories.Temporary, model.EditorCategory);
        model.EditorCategory = ProductCategories.Concrete; model.CancelCommand.Execute(null);
        Assert.Equal(ProductCategories.Temporary, db.Store.SearchProducts("جدید").Single().Category);
    });

    [Fact]
    public void InvoiceSelectionSwitchesCategoriesAndSearchWithoutApplyingOrLeakingChoices() => WpfTest.Run(async () =>
    {
        using var db = new TestDatabase();
        var concrete = Add(db, ProductCategories.Concrete, "بتن", "CON-12");
        Add(db, ProductCategories.Temporary, "موقت", "TMP-12");
        var inactive = Add(db, ProductCategories.Temporary, "غیرفعال"); db.Store.SetProductActive(inactive.Id, false);
        InvoiceLine? applied = null;
        var model = new InvoiceItemEditorViewModel(db.Store, new InvoiceLine(), 1000, true, line => applied = line);
        var dialog = new InvoiceItemDialog(model);
        await model.InitializeAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Null(model.SelectedCategory); Assert.Empty(model.Products); Assert.False(model.CanSelectProduct);
        var selector = (SuggestionComboBox)dialog.FindName("ProductSelector"); Assert.False(selector.IsEnabled);
        ((ComboBox)dialog.FindName("CategorySelector")).SelectedItem = ProductCategories.Concrete;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(selector.IsEnabled); Assert.Equal(concrete.Id, Assert.Single(model.Products).Id);
        selector.FilterSuggestions("con-۱۲"); Assert.Single(CollectionViewSource.GetDefaultView(model.Products).Cast<Product>());
        model.Row.SelectedProduct = concrete; model.Row.QuantityText = "1.5"; model.Row.DiscountText = "2";
        selector.SetCurrentValue(ComboBox.TextProperty, "CON-12");
        model.SelectedCategory = ProductCategories.Temporary;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("", selector.Text);
        Assert.Null(model.Row.ProductId); Assert.Null(model.Row.SelectedProduct); Assert.Equal("", model.Row.ProductName);
        Assert.Single(model.Products); Assert.Single(CollectionViewSource.GetDefaultView(model.Products).Cast<Product>());
        await model.SubmitAsync(); Assert.False(model.Accepted); Assert.Null(applied);
        model.Row.SelectedProduct = concrete; await model.SubmitAsync(); Assert.True(model.IsError); Assert.Null(applied);
        model.Row.SelectedProduct = model.Products.Single(); await model.SubmitAsync();
        Assert.True(model.Accepted); Assert.Equal("TMP-12", applied!.ProductCode); Assert.Equal(1001, applied.UnitPriceRials);
        dialog.Close();
    });

    [Fact]
    public void MixedInvoiceAndExistingItemEditsRetainSnapshotsTotalsAndNumbering() => WpfTest.Run(async () =>
    {
        using var db = new TestDatabase();
        db.Store.SaveCompanySettings(new CompanySettings { CompanyName = "Company", NextInvoiceNumber = 2129, DefaultTaxBasisPoints = 1000 });
        var buyer = db.Store.SaveCustomer(new Customer { Name = "Buyer" });
        var concrete = Add(db, ProductCategories.Concrete, "Concrete", "C");
        var temporary = Add(db, ProductCategories.Temporary, "Temporary", "T");
        var store = new SqliteInvoiceStore(new(db.Paths)); var invoice = new InvoiceEditorViewModel(db.Store, store);
        await invoice.InitializeAsync(); invoice.SelectedCustomer = invoice.Customers.Single();
        foreach (var category in ProductCategories.All)
        {
            var item = invoice.CreateItemEditor(); await item.InitializeAsync(); item.SelectedCategory = category;
            item.Row.SelectedProduct = item.Products.Single(); item.Row.QuantityText = "1.5"; item.Row.DiscountText = "2";
            await item.SubmitAsync(); Assert.True(item.Accepted, item.Message);
        }
        Assert.Equal(3300, invoice.Totals!.Final);
        var originalRow = invoice.Items[0]; var beforeCancel = originalRow.ToLine();
        var cancelledEdit = invoice.CreateItemEditor(originalRow); await cancelledEdit.InitializeAsync();
        cancelledEdit.SelectedCategory = ProductCategories.Temporary; cancelledEdit.CancelCommand.Execute(null);
        Assert.Same(originalRow, invoice.Items[0]); Assert.Equal(beforeCancel, originalRow.ToLine()); Assert.Equal(3300, invoice.Totals.Final);
        await invoice.SaveDraftAsync(); Assert.False(invoice.IsError, invoice.Message);
        var draft = store.Get(invoice.InvoiceId); Assert.Equal(2, draft.Items.Count);
        var issued = store.Issue(draft, "2129"); var original = JsonSerializer.Serialize(issued);
        db.Store.SaveProduct(concrete with { Category = ProductCategories.Temporary, Name = "Changed", Unit = "تن", DefaultUnitPriceMinor = 9999 });
        db.Store.SetProductActive(temporary.Id, false);
        Assert.Equal(original, JsonSerializer.Serialize(store.Get(issued.Id)));
        Assert.Equal(2130, db.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(3300, store.Get(issued.Id).Totals.Final);
        foreach (var oldLine in issued.Items)
        {
            InvoiceLine? edited = null;
            var editor = new InvoiceItemEditorViewModel(db.Store, oldLine, 1000, false, line => edited = line);
            await editor.InitializeAsync();
            Assert.Equal(ProductCategories.Temporary, editor.SelectedCategory);
            Assert.Equal(oldLine.UnitPriceRials, editor.Row.ToLine().UnitPriceRials);
            Assert.Equal(oldLine.Unit, editor.Row.Unit); Assert.Equal(oldLine.DiscountRials, editor.Row.ToLine().DiscountRials);
            await editor.SubmitAsync(); Assert.True(editor.Accepted, editor.Message);
            Assert.Equal(oldLine with { StoredAmounts = null }, edited);
        }
        Assert.Equal(buyer.Id, store.Get(issued.Id).Customer.CustomerId);
    });

    private static void LegacyCatalogue(TestDatabase db)
    {
        db.Scalar("DROP TABLE ProductCategorySchema; ALTER TABLE Products DROP COLUMN Category;");
        db.Scalar("""
            INSERT INTO Products(Name,ProductCode,Unit,DefaultUnitPriceMinor,IsActive) VALUES('Legacy','OLD','عدد',1200,0);
            INSERT INTO Invoices(InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES('2128','Legacy buyer','2026-10-16');
            INSERT INTO InvoiceItems(InvoiceId,LineNumber,ProductId,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor)
                SELECT 1,1,Id,Name,Unit,1000000,DefaultUnitPriceMinor,1200,1200 FROM Products;
            UPDATE Invoices SET Status='Issued',IssuedAt='2026-10-16T12:00:00Z',SubtotalMinor=1200,TotalMinor=1200;
            """);
    }
    private static string Rows(TestDatabase db, string table)
    {
        using var connection = new SqliteConnectionFactory(db.Paths).OpenConnection();
        using var command = connection.CreateCommand(); command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
        using var reader = command.ExecuteReader(); var rows = new List<object?[]>();
        while (reader.Read())
        {
            var values = new object[reader.FieldCount]; reader.GetValues(values); rows.Add(values);
        }
        return JsonSerializer.Serialize(rows);
    }

    [Fact]
    public void LegacyMigrationDefaultsConcreteAndPreservesAllExistingRowsAndSnapshots()
    {
        using var db = new TestDatabase(); LegacyCatalogue(db);
        var tables = new[] { "Invoices", "InvoiceItems", "InvoiceStatusHistory", "AuditLogs", "CompanySettings", "Units" };
        var before = tables.ToDictionary(t => t, t => Rows(db, t));
        var product = Assert.Single(db.Store.SearchProducts()); var stamp = db.Scalar("SELECT UpdatedAt FROM Products");
        new DatabaseInitializer(db.Paths).Initialize(); new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(1L, db.Scalar("SELECT Version FROM ProductCategorySchema")); Assert.Equal(7L, db.Scalar("PRAGMA user_version"));
        Assert.Equal(product, db.Store.SearchProducts().Single()); Assert.Equal(stamp, db.Scalar("SELECT UpdatedAt FROM Products"));
        foreach (var table in tables) Assert.Equal(before[table], Rows(db, table));
        Assert.Equal("ok", db.Scalar("PRAGMA integrity_check")); Assert.Null(db.Scalar("PRAGMA foreign_key_check"));
    }

    [Fact]
    public void LateMigrationFailureRollsBackCategoryAndVersionAndAllowsSafeRetry()
    {
        using var db = new TestDatabase(); LegacyCatalogue(db);
        // Ordinary connections remain FK-on; use an isolated connection for the corruption fixture.
        using (var connection = new SqliteConnectionFactory(db.Paths).OpenConnection())
        {
            using var command = connection.CreateCommand(); command.CommandText = "PRAGMA foreign_keys=OFF; INSERT INTO InvoiceItems(InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor) VALUES(999,1,'Broken','عدد',1000000,1,1,1)"; command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(db.Paths).Initialize());
        Assert.Equal(0L, db.Scalar("SELECT count(*) FROM sqlite_master WHERE name='ProductCategorySchema'"));
        Assert.Equal(0L, db.Scalar("SELECT count(*) FROM pragma_table_info('Products') WHERE name='Category'"));
        Assert.Equal("Legacy", db.Store.SearchProducts().Single().Name);
        db.Scalar("DELETE FROM InvoiceItems WHERE InvoiceId=999");
        new DatabaseInitializer(db.Paths).Initialize(); Assert.Equal(ProductCategories.Concrete, db.Store.SearchProducts().Single().Category);
    }

    [Fact]
    public void RestrictedLegacyReviewIsNotMigratedAndCurrentCategorySurvivesBackupRestore()
    {
        using var db = new TestDatabase(); LegacyCatalogue(db);
        db.Scalar("UPDATE DeploymentState SET Mode='RestoreReview'");
        new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(0L, db.Scalar("SELECT count(*) FROM sqlite_master WHERE name='ProductCategorySchema'"));
        Assert.Equal(ProductCategories.Concrete, db.Store.SearchProducts().Single().Category);
        using var current = new TestDatabase(); var temporary = Add(current, ProductCategories.Temporary);
        var backups = new BackupRecoveryService(new(current.Paths)); var backup = backups.Create(); backups.Verify(backup.Directory);
        var review = backups.RestoreIsolated(backup.Directory); var paths = RestoreReview.OpenPaths(review.RootDirectory);
        new DatabaseInitializer(paths).Initialize();
        Assert.Equal(temporary, new SqliteMasterDataStore(new(paths)).SearchProducts().Single());
        Assert.True(DeploymentPolicy.IsRestricted(new SqliteConnectionFactory(paths)));
    }
}
