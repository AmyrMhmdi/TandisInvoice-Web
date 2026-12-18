using System.Text.Json;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class RecoverySchemaHashTests
{
    private const string Definition="CREATE PROCEDURE dbo.p AS\nSELECT N'سلام';";
    private static string Schema(string? definition,string permission="GRANT",string check=" (x > 0) ",string name="p")
        =>JsonSerializer.Serialize(new{Objects=new[]{new{name,definition,ExecuteAs="dbo"}},Permissions=permission,Checks=new[]{new{definition=check}}});
    private static string Hash(string? definition)=>SqlSandboxBackup.RecoverySchemaHash(Schema(definition));
    [Theory][InlineData(" ")][InlineData("\r\n\t")][InlineData("\u00A0\u2003")]
    public void ModuleBoundaryWhitespaceIsEquivalent(string whitespace)
        =>Assert.Equal(Hash(Definition),Hash(whitespace+Definition+whitespace));
    [Theory]
    [InlineData("CREATE  PROCEDURE dbo.p AS\nSELECT N'سلام';")]
    [InlineData("CREATE PROCEDURE dbo.p AS\r\nSELECT N'سلام';")]
    [InlineData("create PROCEDURE dbo.p AS\nSELECT N'سلام';")]
    [InlineData("CREATE PROCEDURE dbo.p AS\nSELECT N'سلام!';")]
    public void GenuineDefinitionDifferencesRemainDistinct(string changed)
        =>Assert.NotEqual(Hash(Definition),Hash(changed));
    [Fact] public void NullRemainsDistinctFromEmptyDefinition()
    {
        Assert.NotEqual(Hash(null),Hash(""));
        Assert.Equal(Hash(""),Hash(" \r\n\t"));
    }
    [Fact] public void OtherSchemaAndSecurityValuesAreNotNormalized()
    {
        var original=SqlSandboxBackup.RecoverySchemaHash(Schema(Definition));
        Assert.NotEqual(original,SqlSandboxBackup.RecoverySchemaHash(Schema(Definition,permission:"DENY")));
        Assert.NotEqual(original,SqlSandboxBackup.RecoverySchemaHash(Schema(Definition,check:"(x > 0)")));
        Assert.NotEqual(original,SqlSandboxBackup.RecoverySchemaHash(Schema(Definition,name:"P")));
    }
}