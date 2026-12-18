using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

// Offline source-contract checks and Core/JSON fixtures, NOT SQL-engine execution.
// These reject the original broken 008 text; actual transactions/replay still need sandbox acceptance.
public sealed class CustomerNullRegressionTests
{
    private static readonly string[] NullableText=["PersonType","NationalIdentifier","EconomicNumber",
        "PostalCode","Province","City","Address","Phone","Notes"];

    [Theory]
    [InlineData(null,"",true)]
    [InlineData("", "",true)]
    [InlineData(null,"previous",false)]
    [InlineData("previous","",false)]
    [InlineData("","previous",false)]
    [InlineData("previous","previous",true)]
    [InlineData("Previous","previous",false)]
    [InlineData("previous ","previous",false)]
    [InlineData("previous\0","previous",false)]
    [InlineData("ی","ي",false)]
    [InlineData(null,null,false)]
    public void OriginalComparisonUsesCoreReadValuesWithoutChangingStoredNulls(string? actual,string? original,bool equal)
    {
        foreach(var name in NullableText)
        {
            var property=typeof(Customer).GetProperty(name)!;
            var stored=new Customer {Id=1,Name="نمونه",IsActive=false};
            property.SetValue(stored,actual);
            var read=Assert.Single(CustomerSearch.Search([stored]));
            var mapped=(string)property.GetValue(read)!;
            Assert.NotNull(mapped);
            Assert.Equal(equal,original is not null&&string.Equals(mapped,original,StringComparison.Ordinal));
            Assert.Equal(actual,property.GetValue(stored));
            Assert.False(read.IsActive);
        }
    }

    [Fact]
    public void SqlComparisonNormalizesActualBeforeBothLengthAndBinaryChecks()
    {
        var sql=Sql();
        Assert.Contains("WHERE v.original IS NULL OR DATALENGTH(COALESCE(v.actual,N''))<>DATALENGTH(v.original)",sql);
        Assert.Contains("CONVERT(varbinary(max),COALESCE(v.actual,N''))<>CONVERT(varbinary(max),v.original)",sql);
        Assert.DoesNotContain("DATALENGTH(v.actual)",sql);
        Assert.DoesNotContain("CONVERT(varbinary(max),v.actual)",sql);
    }

    [Fact]
    public void EveryNullableResponseFieldIsNormalizedWithoutWritingHiddenFields()
    {
        var sql=Sql();
        var projection=sql[sql.IndexOf("SET @response=(SELECT",StringComparison.Ordinal)..];
        projection=projection[..projection.IndexOf("FROM dbo.Customers",StringComparison.Ordinal)];
        foreach(var field in NullableText)Assert.Contains($"COALESCE({field},N'') {field}",projection);
        var update=sql[sql.IndexOf("UPDATE dbo.Customers SET",StringComparison.Ordinal)..];
        update=update[..update.IndexOf("WHERE Id=@id",StringComparison.Ordinal)];
        Assert.DoesNotContain("EconomicNumber",update);
        Assert.DoesNotContain("IsActive",update);
        Assert.DoesNotContain("County",update);
        Assert.DoesNotContain("UPDATE dbo.Invoices",sql);
        Assert.DoesNotContain("UPDATE dbo.InvoiceItems",sql);
    }

    [Fact]
    public void ExactKeyReplayReturnsCapturedNormalizedResponseBeforeAnyMutation()
    {
        var sql=Sql();
        var start=sql.IndexOf("IF @response IS NOT NULL",StringComparison.Ordinal);
        var replay=sql[start..sql.IndexOf("DECLARE @id bigint",start,StringComparison.Ordinal)];
        Assert.Contains("DATALENGTH(@Actor)<>DATALENGTH(@oldActor)",replay);
        Assert.Contains("CONVERT(varbinary(max),@Actor)<>CONVERT(varbinary(max),@oldActor)",replay);
        Assert.Contains("DATALENGTH(@Payload)<>DATALENGTH(@oldPayload)",replay);
        Assert.Contains("CONVERT(varbinary(max),@Payload)<>CONVERT(varbinary(max),@oldPayload)",replay);
        Assert.Contains("THROW 51804",replay);
        Assert.Contains("COMMIT TRANSACTION; SELECT @response; RETURN;",replay);
        Assert.DoesNotContain("INSERT",replay);Assert.DoesNotContain("UPDATE",replay);
        Assert.Contains("VALUES(@RequestKey,@Actor,@Payload,@response,@id); COMMIT TRANSACTION; SELECT @response;",sql);

        // Captured SQL response fixture: absent optional text is "", including hidden economic number.
        const string captured="{\"Id\":\"9007199254740993\",\"Name\":\"نمونه\",\"PersonType\":\"\",\"NationalIdentifier\":\"\",\"EconomicNumber\":\"\",\"PostalCode\":\"\",\"Province\":\"\",\"County\":\"\",\"City\":\"\",\"Address\":\"\",\"Phone\":\"\",\"Notes\":\"\",\"IsActive\":false}";
        var first=JsonSerializer.Deserialize<Customer>(captured,DraftStorageJson.Options)!;
        var retry=JsonSerializer.Deserialize<Customer>(captured,DraftStorageJson.Options)!;
        Assert.Equal(first,retry);
        Assert.Equal(9007199254740993L,retry.Id);
        Assert.False(retry.IsActive);
        foreach(var field in NullableText)Assert.Equal("",typeof(Customer).GetProperty(field)!.GetValue(retry));
    }

    private static string Sql()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null)
        {
            var path=Path.Combine(directory.FullName,"src","TandisInvoice.SqlServer","Migrations","008_CustomerWrites.sql");
            if(File.Exists(path))return Regex.Replace(File.ReadAllText(path),@"\s+"," ");
            directory=directory.Parent;
        }
        throw new FileNotFoundException("008 source contract must be tested from the Web worktree.");
    }
}
