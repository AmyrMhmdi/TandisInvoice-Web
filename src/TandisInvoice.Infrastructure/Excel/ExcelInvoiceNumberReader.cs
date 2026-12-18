using System.IO.Compression;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Collections.Frozen;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed class ExcelInvoiceNumberReader
{
    private static readonly Dictionary<string,FrozenSet<long>> VerifiedNumbers=new(StringComparer.Ordinal);
    // Callers must hash the currently held exclusive workbook handle before using
    // this cache. It is keyed by content, never path/time, and cannot be mutated.
    internal static IReadOnlySet<long> ReadVerified(ZipArchive zip,string verifiedSha256)
    {
        lock(VerifiedNumbers) if(VerifiedNumbers.TryGetValue(verifiedSha256,out var existing)) return existing;
        var numbers=Read(zip).ToFrozenSet();
        lock(VerifiedNumbers) {if(VerifiedNumbers.Count>=8) VerifiedNumbers.Clear(); VerifiedNumbers[verifiedSha256]=numbers;}
        return numbers;
    }
    public IReadOnlySet<long> ReadUsedNumbers(string workbookPath)
    {
        try
        {
            using var stream=new FileStream(workbookPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            return Read(zip);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or XmlException or InvalidOperationException or KeyNotFoundException or FormatException or IndexOutOfRangeException)
        { throw new DataValidationException("خواندن شماره‌های فاکتور از فایل Excel انجام نشد. فایل و ساختار «فاکتور کل» را بررسی کنید."); }
    }
    internal static HashSet<long> Read(ZipArchive zip)
    {
        var sheets=ExcelXml.Sheets(zip); var used=sheets.Keys.Select(ExcelXml.Number).OfType<long>().ToHashSet();
        if(!sheets.TryGetValue("فاکتور کل",out var summary)) throw new InvalidDataException("Summary worksheet missing.");
        var strings=ExcelXml.Strings(zip);
        using var stream=zip.GetEntry(summary)!.Open(); using var reader=ExcelXml.Reader(stream);
        while(!reader.EOF)
        {
            if(reader.NodeType==XmlNodeType.Element && reader.LocalName=="c" && reader.NamespaceURI==ExcelXml.S && reader.GetAttribute("r") is { } address && address.StartsWith('C') && address.Length>1 && char.IsDigit(address[1]))
            {
                var cell=(XElement)XNode.ReadFrom(reader);
                if(cell.Element(ExcelXml.S+"f") is not null && cell.Element(ExcelXml.S+"v") is null) throw new InvalidDataException("Uncalculated invoice number.");
                var value=ExcelXml.Text(cell,strings);
                var number=ExcelXml.Number(value);
                if(number is null && ((string?)cell.Attribute("t") is null or "n") &&
                    decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var numeric) && numeric>0 && numeric<=long.MaxValue && numeric==decimal.Truncate(numeric))
                    number=(long)numeric;
                if(number is { } found) used.Add(found);
            }
            else reader.Read();
        }
        return used;
    }
    // Advisory compatibility check only: Stage 1–4 issuance is intentionally unchanged.
    public void EnsureAvailable(string number,string workbookPath,IEnumerable<InvoiceListEntry> databaseInvoices,long? exportedInvoiceId=null)
    {
        var chosen=ExcelXml.Number(number) ?? throw new DataValidationException("شمارهٔ فاکتور باید عدد صحیح مثبت باشد.");
        var used=ReadUsedNumbers(workbookPath).ToHashSet();
        used.UnionWith(databaseInvoices.Where(x=>x.Id!=exportedInvoiceId).Select(x=>ExcelXml.Number(x.InvoiceNumber ?? "")).OfType<long>());
        if(used.Contains(chosen)) throw new DataValidationException("شمارهٔ فاکتور قبلاً در Excel یا پایگاه داده استفاده شده است.");
    }
}
