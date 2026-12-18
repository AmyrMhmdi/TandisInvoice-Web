using TandisInvoice.Core;

namespace TandisInvoice.Tests;

// Fixed V1.1.3 expectations using synthetic in-memory records only.
public sealed class CustomerSearchParityTests
{
    [Theory]
    [InlineData("  علی کریمی  ", 1L)]
    [InlineData("علي كريمي", 1L)]
    [InlineData("۰۰۱۲۳", 2L)]
    [InlineData("00123", 2L)]
    [InlineData("٩٨٧٦", 3L)]
    [InlineData("9876", 3L)]
    [InlineData("éCOLE", 4L)]
    [InlineData("%_", 5L)]
    public void SearchUsesOriginalKeysAcrossOnlyTheThreeFields(string search, long expectedId)
    {
        Customer[] customers =
        [
            new() { Id = 1, Name = "  علي كريمي  ", IsActive = false },
            new() { Id = 2, Name = "ب", NationalIdentifier = "۰۰۱۲۳۴۵۶۷۸" },
            new() { Id = 3, Name = "پ", EconomicNumber = "٩٨٧٦٥٤" },
            new() { Id = 4, Name = "École" },
            new() { Id = 5, Name = "%_ literal" },
            new() { Id = 6, Name = "دیگر", Notes = "علی کریمی 00123 9876 École %_" }
        ];
        var match = Assert.Single(CustomerSearch.Search(customers, search));
        Assert.Equal(expectedId, match.Id);
        if (expectedId == 1) Assert.False(match.IsActive);
        Assert.Empty(CustomerSearch.Search(customers, "%' OR 1=1 --"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\u00a0 ")]
    public void EmptySearchIncludesInactiveAndMapsNullTextWithoutMutatingInput(string? search)
    {
        var raw = new Customer
        {
            Id = 2, Name = "  علي  ", IsActive = false, PersonType = null!,
            NationalIdentifier = null!, EconomicNumber = null!, PostalCode = null!,
            Province = null!, County = null!, City = null!, Address = null!, Phone = null!, Notes = null!
        };
        Customer[] customers = [raw, new() { Id = 1, Name = "A" }];
        var result = CustomerSearch.Search(customers, search);
        Assert.Equal(new long[] { 2, 1 }, result.Select(customer => customer.Id));
        Assert.Equal(raw with
        {
            PersonType = "", NationalIdentifier = "", EconomicNumber = "", PostalCode = "",
            Province = "", County = "", City = "", Address = "", Phone = "", Notes = ""
        }, result[0]);
        Assert.NotSame(raw, result[0]);
        Assert.Null(raw.NationalIdentifier);
        Assert.Null(raw.PersonType);
        Assert.Null(raw.Notes);
        Assert.Equal("  علي  ", raw.Name);
        Assert.False(result[0].IsActive);
        Assert.Equal(2L, customers[0].Id);
        Assert.Empty(CustomerSearch.Search(customers, "missing"));
    }

    [Fact]
    public void NamesUseAsciiOnlyNoCaseUtf8OrderThenNumericId()
    {
        Customer[] customers =
        [
            new() { Id = 9, Name = "\U00010000" },
            new() { Id = 8, Name = "\uE000" },
            new() { Id = 7, Name = "ی" },
            new() { Id = 6, Name = "آ" },
            new() { Id = 5, Name = "ä" },
            new() { Id = 4, Name = "Ä" },
            new() { Id = 3, Name = "b" },
            new() { Id = 10, Name = "a" },
            new() { Id = 2, Name = "A" }
        ];
        Assert.Equal(new long[] { 2, 10, 3, 4, 5, 6, 7, 8, 9 },
            CustomerSearch.Search(customers).Select(customer => customer.Id));
        Assert.Equal(9L, customers[0].Id);
    }

    [Fact]
    public void EmbeddedNulStopsContentComparisonButFullUtf8LengthStillBreaksTies()
    {
        Customer[] customers =
        [
            new() { Id = 4, Name = "X\0a" },
            new() { Id = 3, Name = "x\0b" },
            new() { Id = 2, Name = "x\0" },
            new() { Id = 1, Name = "x" }
        ];
        Assert.Equal(new long[] { 1, 2, 3, 4 },
            CustomerSearch.Search(customers).Select(customer => customer.Id));
        Assert.Equal(4L, Assert.Single(CustomerSearch.Search(customers, "\0a")).Id);
    }
}
