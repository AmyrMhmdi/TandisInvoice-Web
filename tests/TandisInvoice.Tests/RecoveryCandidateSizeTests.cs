using System.Text.Json;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class RecoveryCandidateSizeTests
{
    [Theory]
    [InlineData("1",1L)]
    [InlineData("\"1\"",1L)]
    [InlineData("75497472",75497472L)]
    [InlineData("\"75497472\"",75497472L)]
    [InlineData("9223372036854775807",long.MaxValue)]
    [InlineData("\"9223372036854775807\"",long.MaxValue)]
    public void AcceptsPositiveInt64NumberAndString(string json,long expected)
    {
        using var document=JsonDocument.Parse(json);
        Assert.Equal(expected,SqlSandboxBackup.ReadRecoveryFileSize(document.RootElement));
    }

    [Theory]
    [InlineData("0")][InlineData("\"0\"")]
    [InlineData("-1")][InlineData("\"-1\"")]
    [InlineData("9223372036854775808")][InlineData("\"9223372036854775808\"")]
    [InlineData("1.5")][InlineData("\"1.5\"")]
    [InlineData("1e2")][InlineData("\"1e2\"")]
    [InlineData("\"+1\"")][InlineData("\" 1\"")][InlineData("\"1 \"")]
    [InlineData("\"1,000\"")][InlineData("\"۷۵۴۹۷۴۷۲\"")]
    [InlineData("\"\"")][InlineData("null")][InlineData("true")]
    [InlineData("[]")][InlineData("{}")]
    public void RejectsNonPositiveMalformedOverflowOrNonScalarSizes(string json)
    {
        using var document=JsonDocument.Parse(json);
        Assert.Throws<InvalidOperationException>(()=>SqlSandboxBackup.ReadRecoveryFileSize(document.RootElement));
    }

    [Fact]
    public void ReadsBothRealPlanSizeTokensWithoutChangingSerializationOrEvidence()
    {
        var json=JsonSerializer.Serialize(new{files=new[]{new{size=75497472L},new{size=75497472L}}},DraftStorageJson.Options);
        using var document=JsonDocument.Parse(json);
        foreach(var file in document.RootElement.GetProperty("files").EnumerateArray())
        {
            var size=file.GetProperty("size");
            Assert.Equal(JsonValueKind.String,size.ValueKind);
            Assert.Equal(75497472L,SqlSandboxBackup.ReadRecoveryFileSize(size));
        }
        Assert.Equal(json,document.RootElement.GetRawText());
    }
}
