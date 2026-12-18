using System.Globalization;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Api;

var builder = WebApplication.CreateBuilder(args);
var windowsSandbox = SandboxWindowsHost.Configure(builder);
builder.Services.AddProblemDetails();
builder.Services.AddRestoreMaintenance(builder.Configuration);
builder.Services.AddSandboxBanks(builder.Configuration, builder.Environment);
builder.Services.AddSandboxDrafts(builder.Configuration, builder.Environment);
builder.Services.AddSandboxIssuing(builder.Configuration, builder.Environment);
builder.Services.AddInvoiceSubmission(builder.Configuration);
builder.Services.AddSandboxInvoiceList(builder.Configuration);
builder.Services.AddSandboxDashboard(builder.Configuration);
builder.Services.AddSandboxCustomers(builder.Configuration,builder.Environment);
builder.Services.AddSandboxProducts(builder.Configuration,builder.Environment);
builder.Services.AddSandboxCompanySettings(builder.Configuration,builder.Environment);
builder.Services.AddSandboxBankReads(builder.Configuration);
builder.Services.AddSandboxBankWrites(builder.Configuration,builder.Environment);
builder.Services.AddSandboxInvoiceLifecycle(builder.Configuration,builder.Environment);
builder.Services.AddSandboxNumbering(builder.Configuration,builder.Environment);
builder.Services.AddSandboxExcel();
builder.Services.AddUnifiedReports(builder.Configuration);
builder.Services.AddExcelPersistence(builder.Configuration,builder.Environment);

var app = builder.Build();
app.UseExceptionHandler();
app.UseRestoreMaintenance();
if (!app.Environment.IsDevelopment())
    app.UseHsts();
if (!windowsSandbox) app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapSandboxDrafts();
app.MapSandboxNumbering();
app.MapSandboxExcel();
app.MapSandboxBackup();
app.MapReconstruction();
app.MapRecovery();
app.MapUnifiedReports();
app.MapSandboxIssuing();
app.MapInvoiceSubmission();
app.MapSandboxInvoiceList();
app.MapSandboxDashboard();
app.MapSandboxCustomers();
app.MapSandboxProducts();
app.MapSandboxCompanySettings();
app.MapSandboxBankReads();
app.MapSandboxBankWrites();
app.MapSandboxInvoiceEditor();
app.MapSandboxInvoiceLifecycle();
if (windowsSandbox) SandboxWindowsHost.ServeFrontend(app);

app.MapGet("/api/demo/calculation", () =>
{
    const string quantity = "1.234567";
    var invoice = new InvoiceDocument
    {
        Date = new DateOnly(2026, 10, 16),
        Customer = new CustomerSnapshot { Name = "خریدار نمونه" },
        SaleType = SaleType.Cash,
        TaxBasisPoints = 1000,
        Items = [new InvoiceLine
        {
            ProductName = "کالای نمونه", Unit = "عدد",
            QuantityMicros = InvoiceCalculator.ParseQuantity(quantity),
            UnitPriceRials = 1_000_000, DiscountRials = 34_567
        }]
    };
    var totals = InvoiceCalculator.Calculate(invoice);
    if (totals.Final != 1_320_000)
        throw new InvalidOperationException("مبلغ نمونه با نتیجهٔ مرجع سازگار نیست.");

    var line = invoice.Items[0];
    var amounts = InvoiceCalculator.Calculate(line, invoice.TaxBasisPoints);
    return Results.Ok(new
    {
        synthetic = true,
        currency = "IRR",
        date = invoice.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        customerName = invoice.Customer.Name,
        saleType = invoice.SaleType.ToString(),
        taxBasisPoints = invoice.TaxBasisPoints,
        items = new[] { new
        {
            productName = line.ProductName,
            unit = line.Unit,
            quantity,
            unitPriceRials = line.UnitPriceRials.ToString(CultureInfo.InvariantCulture),
            amounts = MonetaryStrings(amounts.Gross, amounts.Discount, amounts.Net, amounts.Tax, amounts.Final)
        } },
        totals = MonetaryStrings(totals.Gross, totals.Discount, totals.Net, totals.Tax, totals.Final)
    });
});

app.MapGet("/api/demo/customers", (string? search) =>
{
    Customer[] customers =
    [
        new()
        {
            Id = 1, Name = "DEMO - علي كريمي", PersonType = "Natural",
            NationalIdentifier = "0012345678", Province = "تهران", City = "تهران", IsActive = true
        },
        new()
        {
            Id = 2, Name = "DEMO - مشتری غیرفعال", EconomicNumber = "987654321",
            Province = "فارس", City = "شیراز", IsActive = false
        },
        new()
        {
            Id = 3, Name = "DEMO - شرکت نمونه", PersonType = "Legal",
            NationalIdentifier = "12345678901", EconomicNumber = "123450000",
            Province = "اصفهان", City = "اصفهان", IsActive = true
        }
    ];

    return Results.Ok(new
    {
        demo = true,
        synthetic = true,
        description = "DEMO - اطلاعات ساختگی برای نمایش؛ فاقد دادهٔ واقعی شرکت",
        customers = CustomerSearch.Search(customers, search).Select(customer => new
        {
            customer.Id, customer.Name, customer.PersonType,
            customer.NationalIdentifier, customer.EconomicNumber,
            customer.Province, customer.City, customer.IsActive, customer.StatusLabel
        })
    });
});

app.MapPost("/api/demo/invoice-calculation", (Func<HttpContext, Task<IResult>>)DemoInvoiceCalculation.HandleAsync);
app.MapGet("/api/demo/invoice-date", (string? dateText) => DemoInvoiceDate.Validate(dateText));
app.MapPost("/api/demo/draft-validation", (Func<HttpContext, Task<IResult>>)DemoDraftValidation.HandleAsync);

app.Run();

// Transport formatting only: all calculations remain in the original Core calculator.
static object MonetaryStrings(long gross, long discount, long net, long tax, long final) => new
{
    grossRials = gross.ToString(CultureInfo.InvariantCulture),
    discountRials = discount.ToString(CultureInfo.InvariantCulture),
    netRials = net.ToString(CultureInfo.InvariantCulture),
    taxRials = tax.ToString(CultureInfo.InvariantCulture),
    finalRials = final.ToString(CultureInfo.InvariantCulture)
};
