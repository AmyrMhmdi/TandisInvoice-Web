namespace TandisInvoice.Core.Invoicing;

[Flags]
public enum InvoiceCorrectionFields
{
    None=0, Buyer=1, Items=2, Date=4, SaleType=8, Contract=16, Description=32, Notes=64, TaxRate=128,
    Ordinary=Buyer|Items|Date|SaleType|Contract|Description|Notes
}

public sealed record CorrectionEligibility(InvoiceStatus Status,bool ApplicationIssued,bool VerifiedImported,bool Complete,
    bool NumberConflict,DateOnly InvoiceDate,string TaxStatus,bool EverReported,DateOnly Today);

// Management policy only; database authorization, identity uniqueness and atomic persistence stay in Infrastructure.
public sealed record InvoiceCorrectionPolicy(InvoiceCorrectionFields EditableFields=InvoiceCorrectionFields.Ordinary,
    bool RequireUnreported=false,bool AllowVerifiedImports=false,int? MaximumAgeDays=null)
{
    public static InvoiceCorrectionPolicy Default {get;}=new();
    public CorrectionAccess Access(CorrectionEligibility invoice)
    {
        if(invoice.Status!=InvoiceStatus.Issued)return new(false,"فقط فاکتور صادرشده و باطل‌نشده قابل اصلاح است.");
        if(!invoice.ApplicationIssued && !(AllowVerifiedImports && invoice.VerifiedImported))return new(false,"سوابق واردشده از Excel فعلاً فقط خواندنی‌اند؛ هویت صادرشدهٔ برنامه لازم است.");
        if(!invoice.Complete)return new(false,"اطلاعات فاکتور ناقص یا نامعتبر است؛ اصلاح تا بررسی سابقه مسدود است.");
        if(invoice.NumberConflict)return new(false,"شمارهٔ فاکتور نامعتبر یا دارای تعارض است؛ اصلاح تا بررسی سابقه مسدود است.");
        if(RequireUnreported && (invoice.EverReported || invoice.TaxStatus!="اعلام نشده"))return new(false,"سیاست اصلاح به تأیید عدم اعلام مالیاتی نیاز دارد.");
        if(MaximumAgeDays is { } days && invoice.Today.DayNumber-invoice.InvoiceDate.DayNumber>days)return new(false,"مهلت مجاز اصلاح این فاکتور گذشته است.");
        return new(true,"اصلاح داخلی با حفظ شماره و نسخه‌های قبلی مجاز است؛ وضعیت مودیان تغییر نمی‌کند.");
    }
    public InvoiceDocument Prepare(InvoiceDocument before,InvoiceDocument proposal)
    {
        if(before.Id!=proposal.Id || before.Revision!=proposal.Revision || proposal.Status!=InvoiceStatus.Issued || before.InvoiceNumber!=proposal.InvoiceNumber)
            throw new DataValidationException("فاکتور تغییر کرده است؛ اصلاح را دوباره باز کنید.");
        if(before.BankAccountId!=proposal.BankAccountId || before.CompanySnapshotJson!=proposal.CompanySnapshotJson || before.ReplacesInvoiceId!=proposal.ReplacesInvoiceId)
            throw new DataValidationException("شماره، فروشنده، حساب بانکی و رابطهٔ جایگزینی در اصلاح ثابت‌اند.");
        void Check(InvoiceCorrectionFields field,bool changed)
        {if(changed && !EditableFields.HasFlag(field))throw new DataValidationException("تغییر این بخش طبق سیاست اصلاح مجاز نیست.");}
        Check(InvoiceCorrectionFields.Buyer,before.Customer!=proposal.Customer);
        Check(InvoiceCorrectionFields.Items,!before.Items.Select(i=>i with {StoredAmounts=null}).SequenceEqual(proposal.Items.Select(i=>i with {StoredAmounts=null})));
        Check(InvoiceCorrectionFields.Date,before.Date!=proposal.Date);Check(InvoiceCorrectionFields.SaleType,before.SaleType!=proposal.SaleType);
        Check(InvoiceCorrectionFields.Contract,before.ContractNumber!=proposal.ContractNumber);Check(InvoiceCorrectionFields.Description,before.Description!=proposal.Description);
        Check(InvoiceCorrectionFields.Notes,before.Notes!=proposal.Notes);Check(InvoiceCorrectionFields.TaxRate,before.TaxBasisPoints!=proposal.TaxBasisPoints);
        if(!Enum.IsDefined(proposal.SaleType))throw new DataValidationException("نوع فروش معتبر نیست.");
        return before with {Customer=proposal.Customer with {},Items=proposal.Items.Select(i=>i with {StoredAmounts=null}).ToArray(),
            Date=proposal.Date,SaleType=proposal.SaleType,ContractNumber=proposal.ContractNumber,Description=proposal.Description,Notes=proposal.Notes,TaxBasisPoints=proposal.TaxBasisPoints};
    }
}
