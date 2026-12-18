using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

// Read-only, bounded OpenXML inspection. Does not evaluate formulas, repair caches,
// infer missing amounts, access SQLite, or depend on table/print metadata.
public sealed class HistoricalInvoiceDetailReader : IHistoricalInvoiceDetailReader
{
    private static readonly string[] ItemColumns=["A","B","C","F","H","I","J","K","L","M","N"];
    public HistoricalDetailPreview Read(string path,HistoricalSummaryPreview summary)
        =>ReadCore(()=>new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read),()=>new HistoricalSummaryReader().Read(path),path,summary);
    public HistoricalDetailPreview Read(byte[] bytes,HistoricalSummaryPreview summary)
        =>ReadCore(()=>new MemoryStream(bytes,false),()=>new HistoricalSummaryReader().Read(bytes),"",summary);
    private static HistoricalDetailPreview ReadCore(Func<Stream> open,Func<HistoricalSummaryPreview> readSummary,string path,HistoricalSummaryPreview summary)
    {
        try
        {
            using var stream=open();
            var hash=ExcelImportBudget.Hash(stream);stream.Position=0;
            var actualSummary=readSummary();
            if(actualSummary.Rows.Count!=summary.Rows.Count || actualSummary.Rows.Zip(summary.Rows).Any(pair=>pair.First.ExcelRow!=pair.Second.ExcelRow || !pair.First.Cells.SequenceEqual(pair.Second.Cells)))
                throw new DataValidationException("فایل با پیش‌نمایش خلاصه یکسان نیست؛ دوباره فایل منبع را انتخاب کنید. جزئیات متصل نشد.");
            using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            if(zip.Entries.Count>20000 || zip.Entries.Select(e=>e.FullName).Distinct(StringComparer.Ordinal).Count()!=zip.Entries.Count)throw new InvalidDataException();
            var sheets=Sheets(zip);var strings=Strings(zip);var result=new List<HistoricalInvoiceDetail>();
            foreach(var (name,part) in sheets.Where(s=>Number(s.Key).HasValue))
            {
                ExcelImportBudget.Current?.Check();
                var detail=new HistoricalInvoiceDetail {SheetName=name,Number=Number(name)!.Value};result.Add(detail);
                var matches=summary.Rows.Where(r=>r.Number==detail.Number).ToArray();
                if(matches.Length==1)detail.SummaryRow=matches[0].ExcelRow;
                else Add(detail,"",matches.Length==0 ? "خلاصهٔ متناظر وجود ندارد." : "شماره در خلاصه تکراری است؛ تطبیق مبهم است.",DetailIssueKind.Mismatch);
                try {Parse(zip,part,strings,detail,matches.Length==1 ? matches[0] : null);}
                catch(Exception e) when(e is InvalidDataException or XmlException or FormatException or OverflowException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
                {Add(detail,"","ساختار یا دادهٔ برگه قابل خواندن نیست؛ جزئیات تأیید نشده است.",DetailIssueKind.Incomplete);}
            }
            foreach(var group in result.GroupBy(s=>s.Number).Where(g=>g.Count()>1))
                foreach(var detail in group)Add(detail,"","چند نام برگه به یک شماره اشاره می‌کنند؛ انتخاب خودکار انجام نمی‌شود.",DetailIssueKind.Mismatch);
            var missing=summary.Rows.Where(r=>r.Number.HasValue && !result.Any(d=>d.Number==r.Number)).Select(r=>new HistoricalDetailIssue("فاکتور کل","C"+r.ExcelRow,$"برگهٔ شمارهٔ {r.Number} موجود نیست؛ اقلام در دسترس نیست.",DetailIssueKind.Incomplete));
            return new(path.Length==0?"":Path.GetFullPath(path),hash,result,result.SelectMany(d=>d.Issues).Concat(missing).ToArray());
        }
        catch(DataValidationException) {throw;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or FormatException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException)
        {throw new DataValidationException("خواندن جزئیات Excel ممکن نشد؛ فایل بسته، سالم و دارای قالب فاکتور شرکت باشد. هیچ داده‌ای تغییر نکرد.");}
    }
    private static void Add(HistoricalInvoiceDetail d,string cell,string message,DetailIssueKind kind,bool blocksPersistence=true)=>d.Issues.Add(new(d.SheetName,cell,message,kind,blocksPersistence));
    private static void Parse(ZipArchive zip,string part,string[] strings,HistoricalInvoiceDetail d,HistoricalSummaryRow? summary)
    {
        var doc=Load(zip,part);var cells=doc.Descendants(S+"c").ToDictionary(c=>(string?)c.Attribute("r") ?? throw new InvalidDataException(),StringComparer.Ordinal);
        foreach(var (address,cell) in cells)
        {
            ExcelImportBudget.Current?.Check();
            var text=Text(cell,strings);d.Cells.Add(address,text);
            if((string?)cell.Attribute("t")=="e")Add(d,address,"خطای ذخیره‌شدهٔ Excel: "+text,DetailIssueKind.Incomplete);
            if(cell.Element(S+"f") is not null && text.Length==0)Add(d,address,"فرمول فاقد نتیجهٔ ذخیره‌شده است؛ محاسبه یا جایگزین نشده است.",DetailIssueKind.Incomplete);
        }
        // Read merged cells through their actual top-left source, never manufacture values.
        foreach(var merge in doc.Descendants(S+"mergeCell"))
        {
            var range=((string?)merge.Attribute("ref") ?? "").Split(':');
            if(range.Length!=2 || range[0].Length==0)throw new InvalidDataException();
            if(cells.Where(c=>c.Key!=range[0] && InRange(c.Key,range)).Any(c=>Text(c.Value,strings).Length>0))
                Add(d,range[0],"چند مقدار در محدودهٔ ادغام‌شده وجود دارد؛ داده مبهم است.",DetailIssueKind.Incomplete);
        }
        var headers=new[]{("B","کد"),("C","شرح کالا"),("F","تعداد"),("H","واحد"),("I","مبلغ واحد"),("J","مبلغ کل"),("K","تخفیف"),("L","تخفیف"),("M","مالیات"),("N","مالیات")};
        if(headers.Any(h=>!Key(d.Text(h.Item1+14)).Contains(h.Item2,StringComparison.Ordinal)))
        {Add(d,"C14","قالب ستون‌های اقلام شناخته‌شده نیست؛ نگاشت حدس زده نشد.",DetailIssueKind.Incomplete);return;}
        var totals=d.Cells.Where(c=>c.Key.StartsWith('A') && Key(c.Value).Replace(" ","",StringComparison.Ordinal).TrimEnd(':','：')=="جمعکل").Select(c=>InvoiceSheetBuilder.RowNumber(c.Key)).Where(r=>r>=16).ToArray();
        if(totals.Length!=1) {Add(d,"A16","محل جمع کل غایب یا مبهم است؛ محدودهٔ اقلام حدس زده نشد.",DetailIssueKind.Incomplete);return;}
        d.TotalRow=totals[0];if(d.TotalRow>1048576||ExcelImportBudget.Current is null&&d.TotalRow>2016)throw new InvalidDataException();
        if(Number(d.Text("N2"))!=d.Number)Add(d,"N2","شمارهٔ داخل فاکتور با نام برگه برابر نیست.",DetailIssueKind.Mismatch);
        foreach(var address in new[]{"N2","N3","C5","C7","C9","C11"})Require(d,address);
        try {InvoiceDates.ParsePersian(d.Text("N3"));}catch(DataValidationException) {Add(d,"N3","تاریخ شمسی معتبر نیست یا موجود نیست.",DetailIssueKind.Incomplete);}
        var rate=Numeric(d.Text("P16"));
        if(rate is null)Add(d,"P16","نرخ مالیات در برگه خالی یا نامعتبر است؛ فقط برای مقایسه از نرخ خلاصه استفاده می‌شود.",DetailIssueKind.Incomplete,blocksPersistence:!string.IsNullOrWhiteSpace(d.Text("P16")));
        else if(rate<0 || rate>1)Add(d,"P16","نرخ مالیات خارج از محدودهٔ معتبر است.",DetailIssueKind.Incomplete);
        if(rate.HasValue && summary?.Rate is {} sr && rate!=sr)Add(d,"P16","نرخ مالیات با خلاصه برابر نیست.",DetailIssueKind.Mismatch);
        for(var row=16;row<d.TotalRow;row++)
        {
            ExcelImportBudget.Current?.Check();
            // Empty template slots often contain row labels and zero-valued formulas.
            var content=new[]{"B","C"}.Any(c=>!string.IsNullOrWhiteSpace(d.Text(c+row))) || new[]{"F","I","J","K","L","M","N"}.Any(c=>d.Text(c+row).Length>0 && (Numeric(d.Text(c+row)) is not {} n || n!=0));
            if(!content)continue;
            var raw=ItemColumns.ToDictionary(c=>c,c=>d.Text(c+row));d.Items.Add(new(row,raw));
            foreach(var col in new[]{"B","C","H"})Require(d,col+row);
            var qty=ReadNumber(d,"F"+row,true);var price=ReadNumber(d,"I"+row);var gross=ReadNumber(d,"J"+row);var discount=ReadNumber(d,"K"+row);var net=ReadNumber(d,"L"+row);var tax=ReadNumber(d,"M"+row);var final=ReadNumber(d,"N"+row);
            if(discount>gross)Add(d,"K"+row,"تخفیف بیشتر از مبلغ کالا است.",DetailIssueKind.Mismatch);
            Compare(d,"J"+row,gross,Multiply(qty,price,d,"J"+row),"تعداد × قیمت واحد",allowRounding:true);
            Compare(d,"L"+row,net,gross-discount,"مبلغ کالا منهای تخفیف");
            Compare(d,"N"+row,final,net+tax,"مبلغ خالص به علاوهٔ مالیات");
            Compare(d,"M"+row,tax,Multiply(net,rate ?? summary?.Rate,d,"M"+row),"مبلغ خالص × نرخ مالیات (برگه/خلاصه)",allowRounding:true);
        }
        if(d.Items.Count==0)Add(d,"C16","هیچ قلم کالای قابل تشخیص وجود ندارد.",DetailIssueKind.Incomplete);
        foreach(var col in new[]{"J","K","L","M","N"})
        {
            var total=ReadNumber(d,col+d.TotalRow);var amounts=d.Items.Select(i=>Numeric(i.Cells[col])).ToArray();
            if(amounts.Length>0 && amounts.All(v=>v.HasValue))
                Compare(d,col+d.TotalRow,total,amounts.Sum(v=>v!.Value),"جمع ستون اقلام");
        }
        Compare(d,"L"+d.TotalRow,Numeric(d.Text("L"+d.TotalRow)),Numeric(d.Text("J"+d.TotalRow))-Numeric(d.Text("K"+d.TotalRow)),"جمع کالا منهای تخفیف");
        Compare(d,"N"+d.TotalRow,Numeric(d.Text("N"+d.TotalRow)),Numeric(d.Text("L"+d.TotalRow))+Numeric(d.Text("M"+d.TotalRow)),"جمع خالص و مالیات");
        if(summary is not null)
        {
            foreach(var (col,value) in new[]{("L",summary.Net),("M",summary.Tax),("N",summary.Total)})Compare(d,col+d.TotalRow,Numeric(d.Text(col+d.TotalRow)),value,"مبلغ فاکتور کل");
            if(Key(d.Text("N3"))!=Key(summary.Cells[7]))Add(d,"N3","تاریخ با فاکتور کل برابر نیست.",DetailIssueKind.Mismatch);
            if(Key(d.Text("C9"))!=Key(summary.Cells[3]))Add(d,"C9","نام خریدار/پروژه با خلاصه متفاوت است؛ تطبیق انسانی لازم است.",DetailIssueKind.Mismatch);
            if(!summary.Accepted)Add(d,"","خلاصهٔ متناظر دارای خطا است؛ جزئیات به معنی تأیید آن نیست.",DetailIssueKind.Incomplete);
        }
        Add(d,"","فرمول‌ها اجرا نشده‌اند؛ فقط نتایج ذخیره‌شده با محاسبات مستقل مقایسه شدند. تصویر امضا و انتخاب نوع فروش از اشکال استخراج نمی‌شود.",DetailIssueKind.Information);
        d.Parsed=true;
    }
    private static decimal? Multiply(decimal? a,decimal? b,HistoricalInvoiceDetail d,string cell)
    {
        try {return a*b;}catch(OverflowException) {Add(d,cell,"مقدار محاسبات خارج از محدوده است.",DetailIssueKind.Incomplete);return null;}
    }
    private static void Require(HistoricalInvoiceDetail d,string cell)
    {if(string.IsNullOrWhiteSpace(d.Text(cell)))Add(d,cell,"مقدار ثبت نشده است؛ جایگزین نشده است.",DetailIssueKind.Incomplete,blocksPersistence:false);}
    private static decimal? ReadNumber(HistoricalInvoiceDetail d,string cell,bool positive=false)
    {
        var value=Numeric(d.Text(cell));if(value is null || value<0 || (positive && value==0))Add(d,cell,"مقدار عددی لازم، نامعتبر یا منفی است؛ خالی به صفر تبدیل نشده است.",DetailIssueKind.Incomplete,blocksPersistence:!(cell.StartsWith('K') && string.IsNullOrWhiteSpace(d.Text(cell))));return value;
    }
    private static void Compare(HistoricalInvoiceDetail d,string cell,decimal? actual,decimal? expected,string label,bool allowRounding=false)
    {
        if(actual is null || expected is null || actual==expected)return;
        if(allowRounding && (actual==decimal.Round(expected.Value,0,MidpointRounding.AwayFromZero) || actual==decimal.Round(expected.Value,0,MidpointRounding.ToEven)))
            Add(d,cell,"مقدار ذخیره‌شده با حاصل دقیق متفاوت و با گردکردن ریالی سازگار است؛ مقدار اصلی حفظ شد.",DetailIssueKind.Information);
        else Add(d,cell,$"مغایرت با {label}: مقدار ذخیره‌شده {actual}؛ حاصل مقایسه {expected}. اصلاح نشد.",DetailIssueKind.Mismatch);
    }
    private static string Key(string text)=>PersianInput.NormalizeDigits(text).Replace('ي','ی').Replace('ك','ک').Trim();
    private static decimal? Numeric(string text)=>decimal.TryParse(Key(text),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint|NumberStyles.AllowExponent,CultureInfo.InvariantCulture,out var value) ? value : null;
    private static bool InRange(string address,string[] range)
    {
        static (int Col,int Row) Position(string a) {var col=0;foreach(var c in a.TakeWhile(char.IsAsciiLetterUpper))col=checked(col*26+c-'A'+1);return (col,InvoiceSheetBuilder.RowNumber(a));}
        var p=Position(address);var a=Position(range[0]);var b=Position(range[1]);return p.Col>=a.Col && p.Col<=b.Col && p.Row>=a.Row && p.Row<=b.Row;
    }
}
