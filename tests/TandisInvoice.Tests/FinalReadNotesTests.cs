using System.Data;
using System.IO;
using System.Globalization;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.Tests;
public sealed class FinalReadNotesTests
{
    [Fact] public void ReportingSnapshotKeepsOriginalStatusDefaultAndDuplicateGuard()
    {
        ExcelReportingState[] rows=[new("Application",10,"اعلام شده",1,4),new("Historical",10,"اعلام نشده",0,2)];
        var status=InvoiceLocalTaxStatus.OriginalStatuses([10,11],rows);
        Assert.Equal("اعلام شده",status[10]);Assert.Equal("اعلام نشده",status[11]);
        Assert.Throws<ArgumentException>(()=>InvoiceLocalTaxStatus.OriginalStatuses([10],[rows[0],rows[0]]));
    }
    private static InvoicePersistenceDocument Document(long id)
    {
        var d=new InvoiceDocument{Id=id,Revision=2,Status=InvoiceStatus.Issued,InvoiceNumber=id.ToString(CultureInfo.InvariantCulture),Date=new(2026,11,15),TaxBasisPoints=1000,CompanySnapshotJson="{}",Customer=new(){CustomerId=1,Name="Synthetic"},Items=[new(){ProductId=2,ProductName="Synthetic",Unit="unit",QuantityMicros=1000000,UnitPriceRials=4000,StoredAmounts=new(4000,0,4000,400,4400)}],Totals=new(4000,0,4000,400,4400)};
        return new(d,new(id,null,"","created","updated","IRR"),[new(id,1,"","item")]);
    }
    [Fact] public void BoundedMultiResultsPreserveEverySnapshotAndFinancialValue()
    {
        var originals=Enumerable.Range(1000,1007).Select(n=>Document(n)).ToArray();var decoded=new List<InvoicePersistenceDocument>();var commands=0;
        foreach(var batch in originals.Chunk(64))
        {
            var tables=batch.Select(d=>{var t=new DataTable();t.Columns.Add("Json",typeof(string));t.Rows.Add(DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(d)));return t;}).ToArray();
            using var reader=new DataTableReader(tables);commands++;
            decoded.AddRange(SandboxDraftSqlStore.Session.ReadBatchResults(reader,batch.Select(d=>d.Document.Id).ToArray()));
        }
        Assert.Equal(16,commands);Assert.Equal(originals.Select(InvoiceLifecycleRules.Encode),decoded.Select(InvoiceLifecycleRules.Encode));
        Assert.Equal(originals.Sum(d=>(decimal)d.Document.Totals.Final),decoded.Sum(d=>(decimal)d.Document.Totals.Final));
    }
    [Theory][InlineData("wrong-id")][InlineData("extra-row")][InlineData("missing-row")][InlineData("extra-result")]
    public void BatchResultShapeAndIdentityFailClosed(string failure)
    {
        var t=new DataTable();t.Columns.Add("Json",typeof(string));if(failure!="missing-row")t.Rows.Add(DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(Document(failure=="wrong-id"?11:10))));if(failure=="extra-row")t.Rows.Add(t.Rows[0][0]);
        using var reader=new DataTableReader(failure=="extra-result"?[t,t.Copy()]:[t]);
        Assert.Throws<InvalidOperationException>(()=>SandboxDraftSqlStore.Session.ReadBatchResults(reader,[10]));
    }
    [Fact] public void IndexedHistoryMatchesPreviousProjectionFor2200RowsAndKeepsDuplicateGuard()
    {
        var history=Enumerable.Range(3000,2200).Select(n=>new ExcelHistoricalRow(n,1,n-2998,n.ToString(CultureInfo.InvariantCulture),new string('A',64),1405,1,n.ToString(CultureInfo.InvariantCulture),"Synthetic",n%7==0?"":"اعلام نشده","","","1405/01/01",1000,100,1100,"0.1","[\"1405\",\"اول\",\"1\",\"Synthetic\",\"\",\"\",\"\",\"1405/01/01\",\"1000\",\"100\",\"1100\",\"0.1\"]")).ToArray();
        var reporting=history.Where((_,i)=>i%3==0).Select(h=>new ExcelReportingState("Historical",h.Id,"اعلام شده",0,0)).ToArray();
        var state=new ExcelPersistentState(new(0,null,null,null),[],history,[],[],[],null){Reporting=reporting};
        var before=DraftStorageJson.Encode(state);var rows=ExcelImportPlanning.Stored(state).Rows;
        Assert.Equal(2200,rows.Count);Assert.Equal(2420000m,rows.Sum(r=>(decimal)r.Total!.Value));
        foreach(var row in rows){var h=history.Single(h=>h.Id==row.HistoricalSummaryId);Assert.Equal(reporting.SingleOrDefault(r=>r.RecordId==h.Id)?.Status??h.Status,row.Status);Assert.False(row.HasStoredDetails);Assert.True(row.Accepted);}
        Assert.Equal(before,DraftStorageJson.Encode(state));
        Assert.Throws<InvalidOperationException>(()=>ExcelImportPlanning.Stored(state with{Reporting=[reporting[0],reporting[0]]}));
    }
}
