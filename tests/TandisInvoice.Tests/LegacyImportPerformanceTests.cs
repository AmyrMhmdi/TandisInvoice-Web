using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using Xunit.Abstractions;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

public sealed class LegacyImportPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void SyntheticImportPreservesEveryRowAndReimportSkipsWithoutChangingSnapshots()
    {
        using var source=new SummaryFixture();
        const int count=5000;
        source.Edit(doc=>doc.Root!.Element(S+"sheetData")!.ReplaceNodes(
            new[]{SummaryFixture.RowData(1,HistoricalSummaryReader.ExpectedHeaders.ToArray())}.Concat(
                Enumerable.Range(0,count).Select(i=>SummaryFixture.RowData(i+2,
                    ["1403","اول",(10001+i).ToString(System.Globalization.CultureInfo.InvariantCulture),"خریدار خیالی","اعلام شده","","جدول","1403/01/01","1000","100","1100","0.1"])))));
        var sourceHash=ExcelPilotFixture.Hash(source.PathName);
        var expected=JsonSerializer.Serialize(source.Read());
        // Warm JIT and serializer caches outside the measured runs.
        using(var warm=new TestDatabase())using(var small=new SummaryFixture())
        {var store=new SqliteLegacyHistoryImportStore(new(warm.Paths));Assert.Equal(2,store.Import(store.Prepare(small.PathName)).Imported);}
        for(var run=0;run<3;run++)
        {
            using var db=new TestDatabase();
            var times=new Dictionary<string,double>();
            var store=new SqliteLegacyHistoryImportStore(new(db.Paths)) {Timing=(phase,time)=>times[phase]=time.TotalMilliseconds};
            var clock=Stopwatch.StartNew();var plan=store.Prepare(source.PathName);
            var prepare=clock.Elapsed.TotalMilliseconds;times.Clear();
            var result=store.Import(plan);clock.Stop();
            Assert.Equal(count,result.Imported);Assert.Equal(0,result.Errors);Assert.Equal(0,result.Conflicts);
            output.WriteLine($"Run {run+1}: prepare={prepare:F1}ms total={clock.Elapsed.TotalMilliseconds:F1}ms; "+string.Join("; ",times.Select(p=>$"{p.Key}={p.Value:F1}ms")));
            var rows=new SqliteHistoricalSummaryStore(new(db.Paths)).List().Rows;
            Assert.Equal(count,rows.Count);
            for(var i=0;i<count;i++)
            {
                Assert.Equal(plan.Summary.Preview.Rows[i].Cells,rows[i].Cells);
                Assert.Equal(SqliteHistoricalSummaryStore.Fingerprint(plan.Summary.Preview.Rows[i]),SqliteHistoricalSummaryStore.Fingerprint(rows[i]));
            }
            var snapshots=JsonSerializer.Serialize(rows);
            Assert.Equal(count,store.Import(plan).Skipped);
            Assert.Equal(snapshots,JsonSerializer.Serialize(new SqliteHistoricalSummaryStore(new(db.Paths)).List().Rows));
            Assert.Equal(0L,db.Scalar("SELECT count(*) FROM Invoices"));
            Assert.Equal(expected,JsonSerializer.Serialize(source.Read()));
            Assert.Equal(sourceHash,ExcelPilotFixture.Hash(source.PathName));
        }
    }
}
