using System.IO;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class HistoricalReadinessTests
{
    [Fact]
    public void PreviewFindsExistingNumberAndMissingProductMappingWithoutWritingDatabaseOrWorkbook()=>WpfTest.Run(async()=>
    {
        using var database=new TestDatabase();using var source=new DetailFixture();
        database.Store.SaveCompanySettings(new CompanySettings {CompanyName="Fixture",NextInvoiceNumber=3001});
        var existingCustomer=database.Store.SaveCustomer(new Customer {Name="مشتری دیگر"});
        var existingProduct=database.Store.SaveProduct(new Product {Name="محصول دیگر",ProductCode="OTHER",Unit="عدد",DefaultUnitPriceMinor=1000});
        var invoices=new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths));
        invoices.Issue(new InvoiceDocument
        {
            ProposedInvoiceNumber=3001,
            Customer=CustomerSnapshot.From(existingCustomer),
            Items=[new InvoiceLine {ProductId=existingProduct.Id,ProductName=existingProduct.Name,ProductCode=existingProduct.ProductCode,Unit=existingProduct.Unit,QuantityMicros=1_000_000,UnitPriceRials=1000}]
        },"3001");
        database.Store.SaveCustomer(new Customer {Name="خریدار خیالی",EconomicNumber="0000012345"});
        var databaseHash=ExcelPilotFixture.Hash(database.Paths.DatabasePath);var workbookHash=ExcelPilotFixture.Hash(source.PathName);
        var factory=new SqliteConnectionFactory(database.Paths);
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(factory),details:new HistoricalInvoiceDetailReader(),masterData:database.Store);

        await model.OpenAsync(source.PathName);

        Assert.False(model.IsError,model.Message);
        Assert.Contains(model.ReadinessIssues,i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("شمارهٔ 3001") && i.Message.Contains("تعارض دارد"));
        Assert.Contains(model.ReadinessIssues,i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("کد «TB-01»") && i.Message.Contains("پیدا نشد"));
        Assert.Contains(model.ReadinessIssues,i=>i.Severity==HistoricalReadinessSeverity.Warning && i.Message.Contains("شمارهٔ اقتصادی خریدار") && i.Message.Contains("تأیید انسانی"));
        Assert.False(model.ImportAvailable);Assert.False(model.DetailImportAvailable);
        Assert.Contains("هیچ فاکتوری وارد پایگاه داده نمی‌شود",model.ReadinessReport);
        Assert.Equal(databaseHash,ExcelPilotFixture.Hash(database.Paths.DatabasePath));
        Assert.Equal(workbookHash,ExcelPilotFixture.Hash(source.PathName));
    });

    [Fact]
    public void ReadinessReportsAmbiguousSourceDuplicatesAsBlocking()
    {
        var row=new HistoricalSummaryRow {ExcelRow=2,Cells=["1403","اول","3001","خریدار","اعلام شده","","جدول","1403/01/01","1000","100","1100","0.1"],Year=1403,Period=1,Number=3001,Net=1000,Tax=100,Total=1100,Rate=.1m,Status="اعلام شده",Source=SummaryRecordSource.WorkbookPreview};
        row.Issues.Add(new SummaryIssue(2,"C","شمارهٔ تکراری است."));row.IsDuplicate=true;
        var summary=new HistoricalSummaryPreview(HistoricalSummaryReader.ExpectedHeaders,[row],[new SummaryIssue(2,"C","شمارهٔ تکراری است.")],1,0);
        var details=new HistoricalDetailPreview("fixture.xlsx",new string('A',64),[],[]);
        var issues=HistoricalWorkbookReadiness.Assess(summary,details,[],[],[]);
        Assert.Contains(issues,i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("شمارهٔ تکراری"));
    }

    [Fact]
    public void ReadinessNeverChoosesAmongDuplicateCustomerOrProductCandidates()
    {
        var row=new HistoricalSummaryRow {ExcelRow=2,Cells=["1403","اول","3001","خریدار","اعلام شده","","جدول","1403/01/01","1000","100","1100","0.1"],Year=1403,Period=1,Number=3001,Net=1000,Tax=100,Total=1100,Rate=.1m,Status="اعلام شده",Source=SummaryRecordSource.WorkbookPreview};
        var summary=new HistoricalSummaryPreview(HistoricalSummaryReader.ExpectedHeaders,[row],[],1,0);
        var detail=new HistoricalInvoiceDetail {SheetName="3001",Number=3001,SummaryRow=2};detail.Cells["C9"]="خریدار";
        detail.Items.Add(new HistoricalDetailItem(16,new Dictionary<string,string> { ["B"]="P1",["C"]="محصول",["H"]="عدد" }));
        var details=new HistoricalDetailPreview("fixture.xlsx",new string('B',64),[detail],[]);
        var customers=new[]{new Customer {Id=1,Name="خریدار"},new Customer {Id=2,Name="خریدار"}};
        var products=new[]{new Product {Id=1,ProductCode="P1",Name="محصول",Unit="عدد"},new Product {Id=2,ProductCode="P1",Name="محصول دیگر",Unit="عدد"}};

        var issues=HistoricalWorkbookReadiness.Assess(summary,details,[],customers,products);

        Assert.Contains(issues,i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("به 2 مشتری می‌خورد"));
        Assert.Contains(issues,i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("به 2 محصول می‌خورد"));
    }
}
