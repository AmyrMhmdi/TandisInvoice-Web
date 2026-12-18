using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class PersianInputTests
{
    [Theory]
    [InlineData("۱٬۲۳۴٬۵۶۷", 1234567L)]
    [InlineData("١,٢٣٤", 1234L)]
    [InlineData("0", 0L)]
    [InlineData("9,223,372,036,854,775,807", long.MaxValue)]
    public void PriceInput_AcceptsPersianArabicAndLatinDigits(string input, long expected) => Assert.Equal(expected, PersianInput.ParseRials(input));

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1,23")]
    [InlineData("9223372036854775808")]
    [InlineData("")]
    public void PriceInput_RejectsNegativeFractionalMalformedAndOverflowValues(string input) => Assert.Throws<DataValidationException>(() => PersianInput.ParseRials(input));

    [Theory]
    [InlineData("۹٫۲۵", 925)]
    [InlineData("0", 0)]
    [InlineData("۱۰۰", 10000)]
    public void TaxInput_UsesExactBasisPoints(string input, int expected) => Assert.Equal(expected, PersianInput.ParseTaxBasisPoints(input));

    [Theory]
    [InlineData("100.01")]
    [InlineData("-1")]
    [InlineData("9.123")]
    [InlineData("not a number")]
    public void TaxInput_RejectsInvalidPercentages(string input) => Assert.Throws<DataValidationException>(() => PersianInput.ParseTaxBasisPoints(input));

    [Fact]
    public void Identifiers_NormalizeDigitsWithoutDroppingLeadingZeroes()
    {
        var result = MasterDataValidation.Normalize(new Customer { Name = " نام ", PostalCode = "۰۰۱۲۳۴۵۶۷۸", NationalIdentifier = "٠٠١٢٣٤" });
        Assert.Equal("نام", result.Name);
        Assert.Equal("0012345678", result.PostalCode);
        Assert.Equal("001234", result.NationalIdentifier);
    }
}
