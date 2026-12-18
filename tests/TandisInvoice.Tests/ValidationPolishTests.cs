using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class ValidationPolishTests
{
    [Fact]
    public void Iban_ValidPrefixAndPersianDigitsNormalizeWithoutDuplicatingPrefix()
    {
        var digits = "۰۰۱۲۳۴۵۶۷۸۹۰۱۲۳۴۵۶۷۸۹۰۱۲";
        var full = PersianInput.IbanFromDigits(digits);
        Assert.Equal("IR001234567890123456789012", full);
        Assert.Equal(full, PersianInput.IbanFromDigits(PersianInput.IbanDigitsForEditing(full)));
        Assert.Equal(full, MasterDataValidation.Normalize(new CompanySettings { CompanyName = "نام", IBAN = full }).IBAN);
        Assert.Throws<DataValidationException>(() => PersianInput.IbanFromDigits(full));
        Assert.Throws<DataValidationException>(() => MasterDataValidation.Normalize(new CompanySettings { CompanyName = "نام", IBAN = "IR" + full }));
    }

    [Theory]
    [InlineData("1234567890123456789012345")]
    [InlineData("12345678901234567890123X")]
    [InlineData("12345678901234567890123")]
    public void InvalidIbanDigits_AreRejectedWithoutTruncation(string digits) => Assert.Throws<DataValidationException>(() => PersianInput.IbanFromDigits(digits));

    [Fact]
    public void OptionalContactFields_AcceptExactLimitsAndNormalizeDigits()
    {
        var settings = MasterDataValidation.Normalize(new CompanySettings
        {
            CompanyName = "نام", CardNumber = "۱۲۳۴۵۶۷۸۹۰۱۲۳۴۵۶", PostalCode = "۰۰۱۲۳۴۵۶۷۸", Phone = "٠٩١٢٣٤٥٦٧٨٩"
        });
        Assert.Equal("1234567890123456", settings.CardNumber);
        Assert.Equal("0012345678", settings.PostalCode);
        Assert.Equal("09123456789", settings.Phone);
        var customer = MasterDataValidation.Normalize(new Customer { Name = "نام", PostalCode = settings.PostalCode, Phone = settings.Phone });
        Assert.Equal(settings.Phone, customer.Phone);
        Assert.Equal("", MasterDataValidation.Normalize(new Customer { Name = "نام" }).Phone);
        Assert.Equal("", MasterDataValidation.Normalize(new CompanySettings { CompanyName = "نام" }).IBAN);
    }

    [Theory]
    [InlineData("12345678901", "09123456789")]
    [InlineData("0012345678", "091234567890")]
    [InlineData("001234567X", "09123456789")]
    [InlineData("0012345678", "0912-345678")]
    public void CustomerAndCompany_RejectOverLimitOrNondigitContactValues(string postal, string phone)
    {
        Assert.Throws<DataValidationException>(() => MasterDataValidation.Normalize(new Customer { Name = "نام", PostalCode = postal, Phone = phone }));
        Assert.Throws<DataValidationException>(() => MasterDataValidation.Normalize(new CompanySettings { CompanyName = "نام", PostalCode = postal, Phone = phone }));
    }

    [Theory]
    [InlineData("12345678901234567")]
    [InlineData("1234-567890123456")]
    [InlineData("123456789012345X")]
    public void Card_RejectsOverLimitAndNondigitValues(string card) => Assert.Throws<DataValidationException>(() =>
        MasterDataValidation.Normalize(new CompanySettings { CompanyName = "نام", CardNumber = card }));

    [Theory]
    [InlineData("6400000", 6400000L)]
    [InlineData("6,400,000", 6400000L)]
    [InlineData("۶٬۴۰۰٬۰۰۰", 6400000L)]
    [InlineData("٦,٤٠٠,٠٠٠", 6400000L)]
    [InlineData("4,000,000,000", 4000000000L)]
    [InlineData("9,223,372,036,854,775,807", long.MaxValue)]
    public void Rials_PlainGroupedAndLargeValuesParseExactly(string text, long expected) => Assert.Equal(expected, PersianInput.ParseRials(text));

    [Fact]
    public void InvalidLegacyValues_RemainStoredWhenSaveIsRejected()
    {
        using var database = new TestDatabase();
        database.Scalar("UPDATE CompanySettings SET CompanyName='Legacy', Phone='091234567890', CardNumber='12345678901234567', IBAN='IRIR123'");
        var original = database.Store.GetCompanySettings();
        Assert.Throws<DataValidationException>(() => database.Store.SaveCompanySettings(original));
        Assert.Equal(original, database.Store.GetCompanySettings());
        database.Scalar("INSERT INTO Customers (Name,Phone,PostalCode) VALUES ('Legacy','+98 21','12345678901')");
        var customer = Assert.Single(database.Store.SearchCustomers());
        Assert.Throws<DataValidationException>(() => database.Store.SaveCustomer(customer));
        Assert.Equal(customer, Assert.Single(database.Store.SearchCustomers()));
    }
}
