using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class UnitManagementContractTests
{
    private static string Sql()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"src","TandisInvoice.SqlServer")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","TandisInvoice.SqlServer","Migrations","018_UnitManagement.sql"));
    }
    [Fact] public void UnitSqlNormalizationConstantsMatchEveryDotNetWhitespaceAndCoreMapping()
    {
        var sql=Sql();var match=Regex.Match(sql,@"@code IN\(([0-9,]+)\)");Assert.True(match.Success);
        var spaces=match.Groups[1].Value.Split(',').Select(int.Parse).ToHashSet();
        Assert.True(spaces.SetEquals(Enumerable.Range(0,65536).Where(n=>Regex.IsMatch(((char)n).ToString(),@"\s"))));
        var mapping=Regex.Match(sql,@"TRANSLATE\(@value,N'([^']+)',N'([^']+)'\)");Assert.True(mapping.Success);
        var from=mapping.Groups[1].Value;var to=mapping.Groups[2].Value;Assert.Equal(from.Length,to.Length);
        foreach(var c in from)Assert.Equal(PersianInput.SearchKey(c.ToString()),to[from.IndexOf(c)].ToString());
        foreach(var input in new[]{"  يک  ١  "," A a ","متر\u00a0\u2003مربع","\0","\u200c","😀\tواحد","\u0085كي۱۲٣\r\nمربع\u3000"})
        {
            var result=new StringBuilder();var gap=false;
            foreach(var raw in input)
            {
                var i=from.IndexOf(raw);var c=i>=0?to[i]:raw;
                if(spaces.Contains(c)){if(result.Length>0)gap=true;}
                else{if(gap)result.Append(' ');result.Append(c);gap=false;}
            }
            Assert.Equal(UnitNames.Normalize(input),result.ToString());
        }
        Assert.Contains("IF DATALENGTH(@result)=0 RETURN NULL",sql);
        Assert.DoesNotContain("NULLIF(@result",sql);Assert.Contains("COLLATE Latin1_General_100_BIN2,@i,1",sql);
    }
    [Theory] [InlineData(1L)] [InlineData(long.MaxValue)]
    public void UnitDeleteCommandUsesCoreNormalizationAndExactUnitId(long id)
    {
        var command=new ProductWriteRequest("DeleteUnit",Id:id,Unit:"  يک  ١  ").Prepare();
        Assert.Equal("DeleteUnit",command.Operation);Assert.Equal(id,command.Id);Assert.Equal("یک 1",command.Unit);
        Assert.Null(command.Expected);Assert.Null(command.PriceRials);Assert.Null(command.IsActive);
        Assert.Equal("Save",new ProductWriteRequest("Save",Name:"کالا",Category:ProductCategories.Concrete,Unit:"عدد",PriceText:"0",IsActive:true).Prepare().Operation);
    }
    [Theory] [InlineData(null)] [InlineData(0L)] [InlineData(-1L)]
    public void UnitDeleteRejectsUnsafeIds(long? id)=>Assert.Throws<DataValidationException>(()=>new ProductWriteRequest("DeleteUnit",Id:id,Unit:"عدد").Prepare());
    [Fact] public void UnitSqlKeepsReplayBeforeDuplicateCheckAndAtomicUnfilteredDependencyGuards()
    {
        var sql=Sql();Assert.True(sql.IndexOf("IF @response IS NOT NULL",StringComparison.Ordinal)<sql.IndexOf("Duplicate normalized unit",StringComparison.Ordinal));
        Assert.Contains("EXEC dbo.AcquireBaseTextWriteLock",sql);Assert.Contains("WITH(UPDLOCK,HOLDLOCK)",sql);
        Assert.Contains("XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        Assert.Contains("sys.foreign_key_columns",sql);Assert.Contains("sys.tables t JOIN sys.columns",sql);
        Assert.Contains("c.system_type_id IN(35,99,167,175,231,239)",sql);
        Assert.Contains("WHERE [type] IN(1,4,5)",sql);Assert.Contains("IF @depth>=64 RETURN 1",sql);
        Assert.Contains("IF @i>50000 RETURN 1",sql);Assert.Contains("UnitId',N'unit_id'",sql);
        Assert.Contains("DELETE FROM dbo.Units WHERE Id=@id",sql);
        Assert.Contains("CASE WHEN @op=N'AddUnit' THEN @id ELSE NULL END",sql);
        Assert.Contains("GRANT EXECUTE ON OBJECT::dbo.SaveSandboxUnit TO TandisSandboxDraftApplication",sql);
        Assert.DoesNotContain("UPDATE dbo.Products",sql);Assert.DoesNotContain("DELETE FROM dbo.Products",sql);
        Assert.DoesNotContain("IsActive",sql);Assert.DoesNotContain("Status=",sql);
        Assert.DoesNotContain("ALTER PROCEDURE",sql);Assert.DoesNotContain("GRANT DELETE",sql);
        Assert.DoesNotContain("ISJSON(@Payload,",sql);
    }
}
