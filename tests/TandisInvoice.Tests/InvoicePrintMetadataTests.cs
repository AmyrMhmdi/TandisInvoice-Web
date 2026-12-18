using System.Text.Json;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class InvoicePrintMetadataTests
{
    private static TandisInvoice.Infrastructure.InvoiceLifecycleArchive Correction(InvoiceDocument before,InvoiceDocument after,string reason)
    {
        string Encode(InvoiceDocument d)=>TandisInvoice.Infrastructure.InvoiceLifecycleRules.Encode(new(d,new(d.Id,null,null,"created","updated","IRR"),[]));
        var b=Encode(before);var a=Encode(after);
        return new("InvoiceCorrected","staff",reason,"2026-11-22T12:00:00Z",b,a,
            TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(b),TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(a),null,null,null,null);
    }
    [Theory] [InlineData("یادداشت مشتری")] [InlineData("")] [InlineData("یادداشت مشتری\n")]
    public void PrintCorrectionNotesHideOnlyRecordedSuffixAndLeaveSavedInvoiceUntouched(string notes)
    {
        var before=Saved() with{Notes=notes};var reason="افزودن کالای موقت";
        var after=before with{Revision=3,RequiresRevisedOutput=true,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(notes,reason)};
        var archive=Correction(before,after,reason);var raw=JsonSerializer.Serialize(after);
        var printed=InvoicePrintProjection.Create(after,[archive]);
        Assert.DoesNotContain("علت اصلاح:",printed.Notes);
        Assert.Equal(notes.Length>0&&!notes.EndsWith('\n')?notes+"\n":notes,printed.Notes);
        Assert.Equal(raw,JsonSerializer.Serialize(after));Assert.Contains(reason,archive.Reason);Assert.Contains("علت اصلاح:",after.Notes);
        var original=InvoicePrintProjection.Create(after with{Notes=printed.Notes});
        Assert.Equal(JsonSerializer.Serialize(original),JsonSerializer.Serialize(printed));
    }
    [Fact] public void PrintCorrectionNotesPreserveOrdinaryIdenticalTextAndMultilineReason()
    {
        const string reason="افزودن کالا\nبررسی سفارش";
        var notes="یادداشت مشتری\nعلت اصلاح: "+reason;
        var before=Saved() with{Notes=notes};
        var after=before with{Revision=3,RequiresRevisedOutput=true,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(notes,reason)};
        Assert.Equal(notes+"\n",InvoicePrintProjection.Create(after,[Correction(before,after,reason)]).Notes);
        Assert.Equal(notes,InvoicePrintProjection.Create(before,[]).Notes);
    }
    [Fact] public void PrintCorrectionNotesHideRetainedEarlierReasonsAndPrintArchivedVersionsSafely()
    {
        var original=Saved() with{Notes="شرایط تحویل"};
        var first=original with{Revision=3,RequiresRevisedOutput=true,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(original.Notes,"علت اول")};
        var nextNotes=first.Notes+"\nاطلاعات عادی جدید";
        var second=first with{Revision=4,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(nextNotes,"علت دوم")};
        var one=Correction(original,first,"علت اول");var two=Correction(first,second,"علت دوم");
        var history=new[]{one,two};var current=InvoicePrintProjection.Create(second,history);
        Assert.Equal("شرایط تحویل\n\nاطلاعات عادی جدید\n",current.Notes);
        var archived=InvoicePrintProjection.Archive(original.Id,1,two,history);
        Assert.Equal("شرایط تحویل\n",archived.Notes);Assert.Equal("Archived",archived.Status);
        Assert.Equal(original.InvoiceNumber,current.Number);Assert.Equal(original.InvoiceNumber,archived.Number);
    }
    [Theory] [InlineData("missing")] [InlineData("tampered")] [InlineData("ambiguous")]
    public void PrintCorrectionNotesFailClosedRatherThanGuessOrExposeInternalText(string failure)
    {
        var before=Saved() with{Notes="یادداشت مشتری"};
        var first=before with{Revision=3,RequiresRevisedOutput=true,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(before.Notes,"علت اول")};
        var one=Correction(before,first,"علت اول");
        if(failure=="missing")Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(first));
        else if(failure=="tampered")Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(first,[one with{BeforeHash=new string('0',64)}]));
        else
        {
            var second=first with{Revision=4,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append("یادداشت بازنویسی‌شده\nعلت اصلاح: علت اول","علت دوم")};
            Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(second,[one,Correction(first,second,"علت دوم")]));
        }
    }
    [Fact] public void PrintCorrectionNotesKeepLegacyOrdinaryNotesWithoutInventingInternalSuffix()
    {
        var before=Saved() with{Notes="یادداشت قبلی"};var after=before with{Revision=3,Notes="یادداشت عادی جدید"};
        Assert.Equal(after.Notes,InvoicePrintProjection.Create(after,[Correction(before,after,"علت آرشیوشده")]).Notes);
    }
    private static InvoiceDocument Saved(long total=1_320_000)=>new()
    {
        Id=3,Revision=2,Status=InvoiceStatus.Issued,InvoiceNumber="2129",Date=new(2026,11,15),
        CompanySnapshotJson="{\"CompanyName\":\"فروشنده تاریخی\"}",
        Customer=new(){Name="خریدار تاریخی",County="شهرستان قدیمی"},
        Totals=new(total,0,total,0,total),Items=[],TaxBasisPoints=1000,SaleType=SaleType.Cash
    };

    [Theory]
    [InlineData(0L,"صفر ریال")]
    [InlineData(1L,"یک ریال")]
    [InlineData(1_320_000L,"یک میلیون و سیصد و بیست هزار ریال")]
    [InlineData(13_200_000L,"سیزده میلیون و دویست هزار ریال")]
    [InlineData(long.MaxValue,"نه کوینتیلیون و دویست و بیست و سه کوادریلیون و سیصد و هفتاد و دو تریلیون و سی و شش میلیارد و هشتصد و پنجاه و چهار میلیون و هفتصد و هفتاد و پنج هزار و هشتصد و هفت ریال")]
    public void UsesSavedRialTotalAndOriginalCoreWords(long total,string expected)
    {
        var sheet=InvoicePrintProjection.Create(Saved(total));
        Assert.Equal(expected,sheet.AmountWords);
        Assert.Empty(sheet.Rows); // Do not derive a new invoice total from current items/catalogue.
    }

    [Theory]
    [InlineData(0,"(9×0%)")]
    [InlineData(1,"(9×0.01%)")]
    [InlineData(725,"(9×7.25%)")]
    [InlineData(1000,"(9×10%)")]
    [InlineData(10000,"(9×100%)")]
    public void FormatsWpfTaxLegendOnServerWithoutRounding(int basisPoints,string expected)
    {Assert.Equal(expected,InvoicePrintProjection.Create(Saved() with {TaxBasisPoints=basisPoints}).TaxFormula);}

    [Theory]
    [InlineData(SaleType.Cash,"Cash")]
    [InlineData(SaleType.Credit,"Credit")]
    public void UsesStoredPaymentType(SaleType type,string expected)
    {Assert.Equal(expected,InvoicePrintProjection.Create(Saved() with {SaleType=type}).SaleType);}

    [Fact]
    public void DoesNotRewriteSnapshotsOrTotalsAndKeepsInt64SafeOutput()
    {
        var document=Saved(long.MaxValue) with {Id=long.MaxValue,Revision=long.MaxValue};
        var before=JsonSerializer.Serialize(document);
        var sheet=InvoicePrintProjection.Create(document);
        Assert.Equal("9223372036854775807",sheet.Id);
        Assert.Equal("9223372036854775807",sheet.Revision);
        Assert.Equal("9,223,372,036,854,775,807",sheet.Totals[^1]);
        Assert.Equal("فروشنده تاریخی",sheet.Seller["CompanyName"]);
        Assert.Equal("شهرستان قدیمی",sheet.Buyer["شهرستان (تاریخی)"]);
        Assert.Equal(before,JsonSerializer.Serialize(document));
    }

    [Fact]
    public void UnsupportedMetadataStaysUnknownRatherThanInventingPaymentOrTax()
    {
        var sheet=InvoicePrintProjection.Create(Saved() with {SaleType=(SaleType)99,TaxBasisPoints=-1});
        Assert.Null(sheet.SaleType);Assert.Equal("",sheet.TaxFormula);
    }
}
