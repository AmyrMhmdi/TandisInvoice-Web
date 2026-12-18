using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;
public sealed class HistoricalDashboardParityTests
{
    private static HistoricalSummaryRow Row(long number,string status,long amount)=>new(){ExcelRow=2,Cells=Enumerable.Repeat("",12).ToArray(),Number=number,Status=status,Net=amount,Tax=0,Total=amount,Source=SummaryRecordSource.Historical};
    [Fact] public void VerifiedFortySevenBlankStatusesAddExactGapWithoutChangingTaxStatuses()
    {
        // Representative aggregate fixture; not a new read of the accepted VM.
        var invoices=Enumerable.Range(1,1005).Select(id=>new InvoiceSummaryRow(id,id.ToString(),InvoiceStatus.Issued,0,new(2026,12,7),new CustomerSnapshot{Name="Synthetic"},new(1,0,1,0,1))).ToArray();
        var history=Enumerable.Range(0,2200).Select(i=>Row(3000+i,i<47?"":"اعلام نشده",i==0?135408372000L:i==47?8298305966595L:0)).ToArray();
        var original=history.Select(r=>r.Status).ToArray();var result=DashboardProjection.Create(invoices,history);
        Assert.Equal(3205,result.RecordedCount);Assert.Equal(8433714339600m,result.ValidSalesRials);Assert.Equal(0,result.InvalidRecords);Assert.Equal(0,result.ConflictingNumbers);
        Assert.Equal(original,history.Select(r=>r.Status));
        Assert.Equal(47,history.Count(r=>r.Status.Length==0));Assert.Equal(135408372000m,history.Where(r=>r.Status.Length==0).Sum(r=>(decimal)r.Total!.Value));
    }
    [Fact] public void UnknownStatusBadAmountsAndDuplicateQuarantineRemainProtected()
    {
        var bad=Row(10,"",100);bad.Total=101;
        var unknown=Row(11,"unknown",100);var duplicate=Row(12,"",100);var other=Row(12,"اعلام نشده",100);
        var cancelled=Row(13,"باطل شده",100);
        var result=DashboardProjection.Create([], [bad,unknown,duplicate,other,cancelled]);
        Assert.Equal(0m,result.ValidSalesRials);Assert.Equal(2,result.InvalidRecords);Assert.Equal(1,result.ConflictingNumbers);
    }
}
