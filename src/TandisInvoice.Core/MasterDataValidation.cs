namespace TandisInvoice.Core;

public static class MasterDataValidation
{
    public static CompanySettings Normalize(CompanySettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.NextInvoiceNumber is <= 0) throw new DataValidationException("شمارهٔ فاکتور بعدی باید یک عدد صحیح مثبت باشد.");
        if (value.DefaultTaxBasisPoints is < 0 or > 10000)
            throw new DataValidationException("درصد مالیات باید بین صفر و صد باشد.");
        var iban = PersianInput.NormalizeDigits(value.IBAN).ToUpperInvariant();
        if (iban.Length > 0 && !iban.StartsWith("IR", StringComparison.Ordinal))
            throw new DataValidationException("شمارهٔ شبا باید شامل IR و ۲۴ رقم باشد.");
        if (iban.Length == 2) throw new DataValidationException("شمارهٔ شبا باید شامل IR و ۲۴ رقم باشد.");
        iban = PersianInput.IbanFromDigits(iban.Length == 0 ? "" : iban[2..]);
        var card = LimitedDigits(value.CardNumber, 16, "شمارهٔ کارت");
        if (card.Length > 0 && (card.Length != 16 || !card.All(char.IsAsciiDigit)))
            throw new DataValidationException("شمارهٔ کارت باید ۱۶ رقم باشد.");
        return value with
        {
            CompanyName = Required(value.CompanyName, "نام شرکت"),
            EconomicNumber = LimitedDigits(value.EconomicNumber, 11, "شمارهٔ اقتصادی"),
            NationalIdentifier = Identifier(value.NationalIdentifier, "شناسهٔ ملی"),
            PostalCode = Postal(value.PostalCode), Province = Clean(value.Province), City = Clean(value.City),
            Address = Clean(value.Address), Phone = Phone(value.Phone), BankName = Clean(value.BankName),
            BankInformation = Clean(value.BankInformation), IBAN = iban, CardNumber = card
        };
    }

    public static Customer Normalize(Customer value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.PersonType is not ("" or "Natural" or "Legal"))
            throw new DataValidationException("نوع شخص معتبر نیست.");
        if (value.Id < 0) throw new DataValidationException("شناسهٔ خریدار معتبر نیست.");
        return value with
        {
            Name = Required(value.Name, "نام خریدار"),
            NationalIdentifier = BuyerIdentifier(value.NationalIdentifier,value.PersonType),
            EconomicNumber = Identifier(value.EconomicNumber,"شمارهٔ اقتصادی"), PostalCode = Postal(value.PostalCode),
            Province = Clean(value.Province), County = Clean(value.County), City = Clean(value.City),
            Address = Clean(value.Address), Phone = Phone(value.Phone), Notes = Clean(value.Notes)
        };
    }

    public static Product Normalize(Product value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!ProductCategories.IsValid(value.Category)) throw new DataValidationException("دستهٔ کالا را انتخاب کنید.");
        if (value.Id < 0) throw new DataValidationException("شناسهٔ کالا معتبر نیست.");
        if (value.DefaultUnitPriceMinor < 0) throw new DataValidationException("قیمت کالا نمی‌تواند منفی باشد.");
        return value with { Name = Required(value.Name, "نام کالا"), Unit = UnitNames.Normalize(value.Unit), ProductCode = Clean(value.ProductCode), Sstid = string.IsNullOrWhiteSpace(value.Sstid) ? "" : TaxSystemExport.Identifier(value.Sstid) };
    }

    public static string BuyerIdentifier(string value,string personType)
    {
        var label=personType=="Natural" ? "کد ملی شخص حقیقی (۱۰ رقم)" : personType=="Legal" ? "شناسهٔ ملی شخص حقوقی (۱۱ رقم)" : "شناسه / کد ملی";
        var text=Identifier(value,label);var length=personType=="Natural" ? 10 : personType=="Legal" ? 11 : 0;
        if(text.Length>0 && length>0 && text.Length!=length)throw new DataValidationException(label+" باید دقیقاً با طول مشخص‌شده وارد شود.");return text;
    }

    private static string Clean(string? value) => (value ?? "").Trim();
    private static string Required(string? value, string label) => Clean(value) is { Length: > 0 } text
        ? text : throw new DataValidationException($"وارد کردن {label} الزامی است.");
    private static string Identifier(string value, string label)
    {
        var normalized = PersianInput.NormalizeDigits(value);
        if (normalized.Length > 20 || !normalized.All(char.IsAsciiDigit))
            throw new DataValidationException($"{label} باید فقط شامل رقم و حداکثر ۲۰ رقم باشد.");
        return normalized;
    }
    private static string Postal(string value)
    {
        var normalized = LimitedDigits(value, 10, "کد پستی");
        if (normalized.Length > 0 && (normalized.Length != 10 || !normalized.All(char.IsAsciiDigit)))
            throw new DataValidationException("کد پستی باید ۱۰ رقم باشد.");
        return normalized;
    }
    private static string Phone(string value) => LimitedDigits(value, 11, "شمارهٔ تلفن");

    private static string LimitedDigits(string value, int limit, string label)
    {
        var normalized = PersianInput.NormalizeDigits(value);
        var persianLimit = limit switch { 10 => "۱۰", 11 => "۱۱", 16 => "۱۶", _ => limit.ToString() };
        if (normalized.Length > limit) throw new DataValidationException($"{label} باید حداکثر {persianLimit} رقم باشد.");
        if (!normalized.All(char.IsAsciiDigit)) throw new DataValidationException($"{label} باید فقط شامل رقم باشد.");
        return normalized;
    }
}
