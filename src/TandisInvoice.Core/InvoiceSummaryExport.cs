namespace TandisInvoice.Core;

// A detached snapshot of the existing filtered/sorted summary, not a new query pipeline.
public sealed record SummaryExportRow(object?[] Values,bool Cancelled,bool IncludedInSales);
public sealed record SummaryExportSnapshot(IReadOnlyList<string> Headers,IReadOnlyList<SummaryExportRow> Rows)
{
    public static SummaryExportSnapshot Capture(IReadOnlyList<string> headers,IEnumerable<HistoricalSummaryRow> rows)
        =>new(headers.ToArray(),rows.Select(row=>new SummaryExportRow(row.Values,row.Cancelled,row.Accepted && !row.Cancelled)).ToArray());
}
public interface IInvoiceSummaryExport
{
    void Save(string path,SummaryExportSnapshot snapshot,IReadOnlyList<int> columns);
}
