using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

// Pure bridge to the exact final-V1 validator. This class NEVER opens SQLite/SQL.
public static class InvoiceLifecycleRules
{
    public static InvoiceDocument Calculate(InvoiceDocument value,bool issuing)
    {
        RequireShape(value);
        var totals=SqliteInvoiceStore.Validate(value with{Status=InvoiceStatus.Draft},issuing);
        return value with{Customer=value.Customer with{},Totals=totals,Items=value.Items.Select(i=>i with{
            Sstid=string.IsNullOrWhiteSpace(i.Sstid)?"":TaxSystemExport.Identifier(i.Sstid),
            StoredAmounts=InvoiceCalculator.Calculate(i,value.TaxBasisPoints)}).ToArray(),Replacements=value.Replacements.ToArray()};
    }
    public static void RequireShape(InvoiceDocument value)
    {
        if(value.Customer is null||value.Items is null||value.Replacements is null||value.Items.Any(i=>i is null)
            ||value.CompanySnapshotJson is null)throw new DataValidationException("ساختار فاکتور کامل نیست.");
        var c=value.Customer;
        if(new[]{c.Name,c.PersonType,c.NationalIdentifier,c.EconomicNumber,c.PostalCode,c.Province,c.County,c.City,c.Address,c.Phone,
            value.ContractNumber,value.Description,value.Notes,value.CancellationReason,value.CancelledBy}.Any(s=>s is null)
            ||value.Items.Any(i=>i.ProductName is null||i.ProductCode is null||i.Sstid is null||i.Unit is null)
            ||value.Replacements.Any(r=>r is null))throw new DataValidationException("متن یا رابطهٔ اجباری نمی‌تواند null باشد.");
    }
    public static InvoicePersistenceDocument Detach(InvoicePersistenceDocument value)=>InvoicePersistenceMapper.FromRows(InvoicePersistenceMapper.ToRows(value));
    public static string Encode(InvoicePersistenceDocument value)=>DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(value));
    public static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Utc(DateTimeOffset at)=>at.UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
}

public sealed record LifecycleBackupProof(string Scope,long InvoiceId,long Revision,string BeforeHash,
    string Reference,string ManifestSha256,DateTimeOffset VerifiedAt);
public interface IVerifiedInvoiceLifecycleBackup
{
    bool Available{get;}
    string Blocker{get;}
    string? BlockerFor(InvoicePersistenceDocument source,DateTimeOffset at)=>Available?null:Blocker;
    IDisposable AcquireOutputGate(long invoiceId);
    LifecycleBackupProof CreateAndVerify(InvoicePersistenceDocument source,string beforeHash,DateTimeOffset at);
}
public sealed class UnavailableInvoiceLifecycleBackup:IVerifiedInvoiceLifecycleBackup
{
    public bool Available=>false;
    public string Blocker=>"سرویس پشتیبان SQL با verify/restore و manifest معتبر پیاده‌سازی و تأیید نشده است.";
    public IDisposable AcquireOutputGate(long invoiceId)=>throw new InvalidOperationException(Blocker);
    public LifecycleBackupProof CreateAndVerify(InvoicePersistenceDocument source,string beforeHash,DateTimeOffset at)=>throw new InvalidOperationException(Blocker);
}
