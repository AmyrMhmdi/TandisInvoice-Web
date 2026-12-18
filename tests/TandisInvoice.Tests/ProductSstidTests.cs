using System.Text.Json;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class ProductSstidTests
{
    private sealed class Defaults : ITaxExportDefaults
    {public string Read()=>TaxSystemExport.ProvisionalDefaultIdentifier;public void Save(string identifier)=>throw new InvalidOperationException();}
    private sealed class Export : ITaxExcelExport
    {public IReadOnlyList<TaxExportRow> Rows=[];public void Save(string path,IReadOnlyList<TaxExportRow> rows)=>Rows=rows;}

    [Fact]
    public void BatchOverridesPersistDefaultsWithoutChangingSnapshotsOrProductCode()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var factory=new SqliteConnectionFactory(db.Paths);var invoices=new SqliteInvoiceStore(factory);
        db.Store.SaveCompanySettings(new() {CompanyName="فروشنده",NextInvoiceNumber=100});
        var buyer=db.Store.SaveCustomer(new() {Name="خریدار"});
        var product=db.Store.SaveProduct(new() {Name="همنام",ProductCode="INTERNAL-A",Unit="عدد",DefaultUnitPriceMinor=101,Sstid="2720000057757"});
        var other=db.Store.SaveProduct(new() {Name="همنام",ProductCode="INTERNAL-B",Unit="عدد",DefaultUnitPriceMinor=101,Sstid="1111111111111"});
        InvoiceLine Line(Product p)=>new InvoiceLineViewModel(new(),()=>1000) {SelectedProduct=p}.ToLine();
        InvoiceDocument Issue(string number,params InvoiceLine[] lines)=>invoices.Get(invoices.Issue(new() {Customer=CustomerSnapshot.From(buyer),TaxBasisPoints=1000,Items=lines},number).Id);
        var first=Issue("100",Line(product),Line(other));var second=Issue("101",Line(product) with {Sstid="2222222222222"});var legacy=Issue("102",Line(product) with {Sstid=""});
        var before=JsonSerializer.Serialize(new[]{first,second,legacy});var masterBefore=JsonSerializer.Serialize(other);
        var exporter=new Export();var model=new TaxSystemViewModel(new SqliteTaxExportSource(factory),exporter,new Defaults(),productSstids:new SqliteProductSstidStore(factory));
        await model.InitializeAsync();foreach(var row in model.Invoices.Cast<TaxInvoiceChoice>().Where(i=>i.Document.Id!=legacy.Id))row.Selected=true;
        var edited=model.Items.First(i=>i.ProductId==product.Id);edited.Identifier=edited.Identifier;
        Assert.All(model.Items.Where(i=>i.ProductId==product.Id),i=>Assert.Equal(edited.Identifier,i.Identifier));
        edited.Identifier="۰۰۰۰۰۰۰۰۰۰۱۲۳";
        Assert.All(model.Items.Where(i=>i.ProductId==product.Id),i=>Assert.Equal(edited.Identifier,i.Identifier));
        Assert.Equal(other.Sstid,model.Items.Single(i=>i.ProductId==other.Id).Identifier);
        Assert.Equal(product.Sstid,db.Store.SearchProducts().Single(p=>p.Id==product.Id).Sstid); // No implicit writes on typing.
        await model.SaveProductIdentifiersAsync();Assert.False(model.IsError,model.Message);
        var saved=db.Store.SearchProducts().Single(p=>p.Id==product.Id);Assert.Equal("0000000000123",saved.Sstid);Assert.Equal(product with {Sstid=saved.Sstid},saved);
        Assert.Equal(masterBefore,JsonSerializer.Serialize(db.Store.SearchProducts().Single(p=>p.Id==other.Id)));
        var unchangedCode=JsonSerializer.Serialize(saved);
        await model.ExportAsync("not-written.xlsx");Assert.False(model.IsError,model.Message);
        Assert.Equal("0000000000123",exporter.Rows.Single(r=>r.InvoiceId==first.Id && r.LineNumber==1).ItemIdentifier);
        Assert.Equal("0000000000123",exporter.Rows.Single(r=>r.InvoiceId==second.Id).ItemIdentifier);
        Assert.Equal(other.Sstid,exporter.Rows.Single(r=>r.InvoiceId==first.Id && r.LineNumber==2).ItemIdentifier);Assert.Equal(3,exporter.Rows.Count);
        Assert.Equal(unchangedCode,JsonSerializer.Serialize(db.Store.SearchProducts().Single(p=>p.Id==product.Id)));
        Assert.Equal(before,JsonSerializer.Serialize(new[]{invoices.Get(first.Id),invoices.Get(second.Id),invoices.Get(legacy.Id)}));
        foreach(var row in model.Invoices.Cast<TaxInvoiceChoice>())row.Selected=false;
        model.Invoices.Cast<TaxInvoiceChoice>().Single(i=>i.Document.Id==first.Id).Selected=true;
        await model.ExportAsync("not-written.xlsx");Assert.False(model.IsError,model.Message);
        Assert.Equal(product.Sstid,exporter.Rows.Single(r=>r.LineNumber==1).ItemIdentifier);
        var future=Issue("103",Line(saved));Assert.Equal(saved.Sstid,Assert.Single(future.Items).Sstid);Assert.Equal(product.ProductCode,future.Items[0].ProductCode);
        var later=new TaxSystemViewModel(new SqliteTaxExportSource(factory),exporter,new Defaults());await later.InitializeAsync();
        later.Invoices.Cast<TaxInvoiceChoice>().Single(i=>i.Document.Id==first.Id).Selected=true;await later.ExportAsync("not-written.xlsx");Assert.False(later.IsError,later.Message);
        Assert.Equal(product.Sstid,exporter.Rows.Single(r=>r.LineNumber==1).ItemIdentifier);
        await later.InitializeAsync();later.Invoices.Cast<TaxInvoiceChoice>().Single(i=>i.Document.Id==legacy.Id).Selected=true;await later.ExportAsync("not-written.xlsx");
        Assert.False(later.IsError,later.Message);Assert.Equal(TaxSystemExport.ProvisionalDefaultIdentifier,Assert.Single(exporter.Rows).ItemIdentifier);
    });

    [Fact]
    public void AdditiveMigrationPreservesLegacyDataAndFailedDefaultSaveRollsBack()
    {
        using var db=new TestDatabase();var p=db.Store.SaveProduct(new() {Name="کالا",ProductCode="KEEP",Unit="عدد",DefaultUnitPriceMinor=77});
        db.Store.SaveCompanySettings(new() {CompanyName="فروشنده",NextInvoiceNumber=100});var buyer=db.Store.SaveCustomer(new() {Name="خریدار"});var invoices=new SqliteInvoiceStore(new(db.Paths));
        var issued=invoices.Get(invoices.Issue(new() {Customer=CustomerSnapshot.From(buyer),Items=[new() {ProductId=p.Id,ProductName=p.Name,ProductCode=p.ProductCode,Unit=p.Unit,UnitPriceRials=77} ]},"100").Id);
        var snapshot=JsonSerializer.Serialize(issued);
        db.Scalar("ALTER TABLE Products DROP COLUMN Sstid; ALTER TABLE InvoiceItems DROP COLUMN SstidSnapshot; DROP TABLE ProductSstidSchema;");
        new DatabaseInitializer(db.Paths).Initialize();new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(p,Assert.Single(db.Store.SearchProducts()));Assert.Equal("ok",db.Scalar("PRAGMA integrity_check"));Assert.Equal(1L,db.Scalar("SELECT count(*) FROM InvoiceItems"));
        Assert.Equal(snapshot,JsonSerializer.Serialize(invoices.Get(issued.Id)));Assert.Equal("",Assert.Single(invoices.Get(issued.Id).Items).Sstid);
        var store=new SqliteProductSstidStore(new(db.Paths));
        Assert.Throws<DataValidationException>(()=>store.Save(new Dictionary<long,string>{{p.Id,"0000000000123"},{999999,"1111111111111"}}));
        Assert.Equal("",Assert.Single(db.Store.SearchProducts()).Sstid);
        Assert.Throws<DataValidationException>(()=>store.Save(new Dictionary<long,string>{{p.Id,"123"}}));
        var other=db.Store.SaveProduct(new() {Name="دیگر",Unit="عدد"});store.Save(new Dictionary<long,string>{{p.Id,"0000000000123"},{other.Id,"0000000000123"}});
        Assert.All(db.Store.SearchProducts(),item=>Assert.Equal("0000000000123",item.Sstid)); // No uniqueness constraint.
    }
}
