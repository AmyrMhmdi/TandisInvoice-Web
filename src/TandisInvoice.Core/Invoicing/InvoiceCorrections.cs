namespace TandisInvoice.Core.Invoicing;

public sealed record CorrectionAccess(bool Allowed,string Message);
public sealed record InvoiceCorrectionRecord(long Number,string At,string Actor,string Reason,string BackupPath,InvoiceDocument Before,InvoiceDocument After)
{
    public string Label=>$"اصلاح {Number} — {At} — {Actor} — {Reason}";
}
public interface IInvoiceCorrectionStore
{
    CorrectionAccess Access(long id);
    IReadOnlyList<InvoiceCorrectionRecord> History(long id);
    InvoiceDocument Correct(InvoiceDocument proposal,string reason,bool confirmed);
}
