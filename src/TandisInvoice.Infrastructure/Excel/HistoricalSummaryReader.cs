using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

// Deliberately independent of the export engine, Table1, and every SQLite service.
// Formula caches are read as evidence; Excel formulas are never executed or repaired.
public sealed class HistoricalSummaryReader : IHistoricalSummaryReader
{
    public static IReadOnlyList<string> ExpectedHeaders {get;}=Array.AsReadOnly(new[]{"سال","دوره","شماره صورتحساب","نام خریدار / پروژه","وضعیت در سامانه مودیان","شماره قرارداد","شرح صورتحساب","تاریخ صورتحساب","مبلغ  صورتحساب قبل از ارزش افزوده","مبلغ ارزش افزوده","مبلغ کل صورتحساب ","درصد ارزش افزوده"});
    public HistoricalSummaryPreview Read(string path,SummaryExpectation? expectation=null)
        =>ReadCore(()=>new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read),expectation);
    public HistoricalSummaryPreview Read(byte[] bytes,SummaryExpectation? expectation=null)
        =>ReadCore(()=>new MemoryStream(bytes,false),expectation);
    private static HistoricalSummaryPreview ReadCore(Func<Stream> open,SummaryExpectation? expectation)
    {
        try
        {
            using var stream=open();
            using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            if(zip.Entries.Count>20000 || zip.Entries.Select(e=>e.FullName).Distinct(StringComparer.Ordinal).Count()!=zip.Entries.Count) throw new InvalidDataException();
            var sheets=Sheets(zip);
            var strings=Strings(zip);
            var sheetName="فاکتور کل";
            if(!sheets.TryGetValue(sheetName,out var part))
            {
                var matching=sheets.Where(s=>MatchesHeaders(zip,s.Value,strings)).ToArray();
                if(matching.Length!=1)throw new DataValidationException("برای انتخاب خودکار، دقیقاً یک برگه با هر ۱۲ سرستون «فاکتور کل» لازم است؛ برگهٔ منطبق وجود ندارد یا انتخاب مبهم است.");
                sheetName=matching[0].Key;part=matching[0].Value;
            }
            var entry=zip.GetEntry(part) ?? throw new InvalidDataException();
            var rows=new List<HistoricalSummaryRow>(); var issues=new List<SummaryIssue>();
            string[]? headers=null; var totals=new List<(int Row,string Label,string[] Values,bool Excludes)>(); var formulas=0; var previous=0;
            using var input=Open(entry); using var reader=Reader(input);
            while(!reader.EOF)
            {
                ExcelImportBudget.Current?.Check();
                if(reader.NodeType!=XmlNodeType.Element || reader.LocalName!="row" || reader.NamespaceURI!=S) {reader.Read();continue;}
                var element=(XElement)XNode.ReadFrom(reader);
                if(!int.TryParse((string?)element.Attribute("r"),out var rowNumber) || rowNumber<=previous || rowNumber>1048576) throw new DataValidationException("ترتیب یا شمارهٔ ردیف‌های برگه معتبر نیست.");
                previous=rowNumber; var cells=new string[12]; Array.Fill(cells,""); var rowIssues=new List<SummaryIssue>(); var addresses=new HashSet<int>(); var excludes=false; var hasContent=false;
                foreach(var cell in element.Elements(S+"c"))
                {
                    var address=(string?)cell.Attribute("r") ?? ""; var letters=new string(address.TakeWhile(char.IsAsciiLetterUpper).ToArray());
                    if(!int.TryParse(address[letters.Length..],out var addressRow) || addressRow!=rowNumber || letters.Length==0) throw new InvalidDataException();
                    var column=0; foreach(var c in letters) column=checked(column*26+c-'A'+1);
                    var type=(string?)cell.Attribute("t");
                    if(type=="s" && cell.Element(S+"v") is null) throw new InvalidDataException();
                    var formula=cell.Element(S+"f"); var value=Text(cell,strings); var isError=type=="e";
                    if(column<=12 && !addresses.Add(column)) throw new InvalidDataException();
                    if(value.Length==0 && formula is null && !isError) continue;
                    hasContent=true;
                    if(column>12) throw new DataValidationException($"دادهٔ خارج از ۱۲ ستون در سلول {address} وجود دارد؛ ساختار بررسی شود.");
                    if(value.Length>32767) throw new InvalidDataException();
                    cells[column-1]=value;
                    if(formula is not null)
                    {
                        formulas++; excludes|=formula.Value.Contains("SUMIFS",StringComparison.OrdinalIgnoreCase) && formula.Value.Contains("باطل");
                        if(cell.Element(S+"v") is null || value.Length==0) rowIssues.Add(new(rowNumber,letters,"نتیجهٔ ذخیره‌شدهٔ فرمول موجود نیست؛ فایل در Excel محاسبه و دوباره انتخاب شود."));
                    }
                    if(isError) rowIssues.Add(new(rowNumber,letters,"خطای Excel: "+(value.Length>0 ? value : "مقدار خطا موجود نیست")));
                    if(type is not (null or "n" or "s" or "inlineStr" or "str" or "e")) rowIssues.Add(new(rowNumber,letters,"نوع دادهٔ سلول پشتیبانی نمی‌شود؛ مقدار اصلی بررسی شود."));
                }
                if(!hasContent) continue;
                if(headers is null)
                {
                    if(rowNumber!=1 || !cells.SequenceEqual(ExpectedHeaders)) throw new DataValidationException("سرستون‌های A1:L1 با ترتیب و متن ۱۲ ستون «فاکتور کل» مطابقت ندارند؛ ساختار فایل را بررسی کنید.");
                    if(rowIssues.Count>0) throw new DataValidationException("سرستون‌ها دارای خطای Excel هستند.");
                    headers=cells;continue;
                }
                var label=cells[0].Trim();
                if(cells[2].Length==0 && cells[3].Length==0 && label is "Total" or "جمع" or "جمع کل" or "جمع معتبر")
                {
                    if(new[]{1,4,5,6,7,11}.Any(i=>!string.IsNullOrWhiteSpace(cells[i]))) issues.Add(new(rowNumber,"","ردیف جمع دارای دادهٔ غیرمنتظره در ستون‌های دیگر است؛ ساختار بررسی شود."));
                    totals.Add((rowNumber,label,cells,excludes || label=="جمع معتبر")); issues.AddRange(rowIssues);continue;
                }
                if(ExcelImportBudget.Current is null&&rows.Count>=100000) throw new DataValidationException("پیش‌نمایش بیش از ۱۰۰٬۰۰۰ ردیف داده پشتیبانی نمی‌شود؛ فایل کوچک‌تری انتخاب کنید.");
                var row=new HistoricalSummaryRow {ExcelRow=rowNumber,Cells=cells}; row.Issues.AddRange(rowIssues); Validate(row); rows.Add(row);
            }
            if(headers is null) throw new DataValidationException("برگهٔ «فاکتور کل» خالی است.");
            foreach(var group in rows.Where(r=>r.Number.HasValue).GroupBy(r=>r.Number).Where(g=>g.Count()>1))
            {
                var locations=string.Join("، ",group.Take(20).Select(r=>r.ExcelRow))+(group.Count()>20 ? " و ردیف‌های دیگر" : "");
                foreach(var row in group) {row.IsDuplicate=true; row.Issues.Add(new(row.ExcelRow,"C","شمارهٔ صورتحساب تکراری است (ردیف‌ها: "+locations+")."));}
            }
            if(rows.Count==0) issues.Add(new(0,"","هیچ ردیف فاکتوری یافت نشد."));
            if(totals.Count==0) issues.Add(new(0,"","ردیف جمع وجود ندارد؛ تطبیق جمع برگه ممکن نیست.",false));
            if(totals.Count>1) issues.Add(new(0,"","بیش از یک ردیف جمع وجود دارد؛ هر جمع جداگانه بررسی شد."));
            foreach(var total in totals)
            {
                for(var col=8;col<=10;col++)
                {
                    if(!Amount(total.Values[col],out var actual)) {issues.Add(new(total.Row,((char)('A'+col)).ToString(),"مبلغ ردیف جمع معتبر نیست."));continue;}
                    if(rows.Any(r=>!r.Accepted)) {issues.Add(new(total.Row,"","وجود ردیف ردشده مانع تأیید جمع کامل برگه است."));break;}
                    var selected=rows.Where(r=>!total.Excludes || !r.Cancelled);
                    var computed=selected.Sum(r=>(decimal)(col==8 ? r.Net!.Value : col==9 ? r.Tax!.Value : r.Total!.Value));
                    if(actual!=computed) issues.Add(new(total.Row,((char)('A'+col)).ToString(),$"جمع برگه {actual:N0} با جمع ردیف‌ها {computed:N0} برابر نیست."));
                }
            }
            issues.AddRange(rows.SelectMany(r=>r.Issues));
            if(formulas>0) issues.Add(new(0,"","مقادیر ذخیره‌شدهٔ فرمول‌ها خوانده شد؛ این پیش‌نمایش فرمول Excel را محاسبه نمی‌کند.",false));
            var result=new HistoricalSummaryPreview(headers,rows,issues,totals.Count,formulas){SourceSheet=sheetName};
            if(expectation is { } expected)
            {
                var expectedNumbers=Enumerable.Range(0,checked((int)(expected.LastNumber-expected.FirstNumber+1))).Select(i=>expected.FirstNumber+i).ToHashSet();
                var found=rows.Where(r=>r.Number.HasValue).Select(r=>r.Number!.Value).ToHashSet();
                if(rows.Count!=expected.Count || result.Cancelled!=expected.Cancelled || !found.SetEquals(expectedNumbers) || result.ValidTotal!=expected.ValidTotal)
                    issues.Add(new(0,"",$"نمونه با انتظار تطبیق ندارد: انتظار {expected.Count} فاکتور، شماره‌های {expected.FirstNumber} تا {expected.LastNumber}، {expected.Cancelled} ابطال و {expected.ValidTotal:N0} ریال؛ مشاهده: {rows.Count} فاکتور، {result.Cancelled} ابطال، {result.ValidTotal:N0} ریال. شماره‌های مفقود: {string.Join("، ",expectedNumbers.Except(found))}؛ خارج از بازه: {string.Join("، ",found.Except(expectedNumbers))}."));
                else issues.Add(new(0,"","نمونه با تعداد، بازهٔ شماره‌ها، ابطال و جمع مورد انتظار مطابقت دارد.",false));
            }
            return result;
        }
        catch(DataValidationException) {throw;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or InvalidOperationException or ArgumentException or FormatException or OverflowException or IndexOutOfRangeException or KeyNotFoundException)
        {throw new DataValidationException("خواندن فایل Excel انجام نشد؛ فایل بسته، سالم و دارای برگه و ساختار معتبر «فاکتور کل» باشد. هیچ فایلی تغییر نکرد.");}
    }
    private static bool MatchesHeaders(ZipArchive zip,string part,string[] strings)
    {
        using var input=Open(zip.GetEntry(part)??throw new InvalidDataException());using var reader=Reader(input);
        while(reader.Read())
        {
            ExcelImportBudget.Current?.Check();
            if(reader.NodeType!=XmlNodeType.Element||reader.LocalName!="row"||reader.NamespaceURI!=S)continue;
            var row=(XElement)XNode.ReadFrom(reader);if((string?)row.Attribute("r")!="1")return false;
            var cells=row.Elements(S+"c").Where(c=>Text(c,strings).Length>0||c.Element(S+"f") is not null).ToArray();
            return cells.Length==12&&Enumerable.Range(0,12).All(i=>cells.Count(c=>(string?)c.Attribute("r")==((char)('A'+i))+"1"&&Text(c,strings)==ExpectedHeaders[i]&&(string?)c.Attribute("t")!="e")==1);
        }
        return false;
    }
    private static bool Amount(string text,out long value)
    {
        var normalized=PersianInput.NormalizeDigits(text).Replace('٬',',');
        // Excel numeric caches can use exponent notation. Text grouping is validated separately.
        if(normalized.Contains(',')) {try {value=PersianInput.ParseRials(normalized);return true;} catch(DataValidationException) {value=0;return false;}}
        if(decimal.TryParse(normalized,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) && number>=0 && number<=long.MaxValue && decimal.Truncate(number)==number) {value=(long)number;return true;}
        value=0;return false;
    }
    private static void Validate(HistoricalSummaryRow row)
    {
        var c=row.Cells;
        void Error(int col,string text)=>row.Issues.Add(new(row.ExcelRow,((char)('A'+col)).ToString(),text));
        if(int.TryParse(PersianInput.NormalizeDigits(c[0]),out var year) && year is >=1 and <=9377) row.Year=year; else Error(0,"سال شمسی معتبر لازم است.");
        row.Period=PersianInput.SearchKey(c[1]).Trim() switch {"اول" or "1"=>1,"دوم" or "2"=>2,"سوم" or "3"=>3,"چهارم" or "4"=>4,_=>null};
        if(row.Period is null) Error(1,"دوره باید اول، دوم، سوم یا چهارم باشد.");
        row.Number=Number(c[2]) ?? (Amount(c[2],out var number) && number>0 ? number : null); if(row.Number is null) Error(2,"شمارهٔ صورتحساب باید عدد صحیح مثبت باشد.");
        if(string.IsNullOrWhiteSpace(c[3])) Error(3,"نام خریدار / پروژه لازم است.");
        row.Status=PersianInput.SearchKey(c[4]).Trim();
        if(row.Status.Length==0)row.Issues.Add(new(row.ExcelRow,"E","وضعیت مالیاتی در منبع خالی است؛ نامشخص باقی می‌ماند و ارسال‌نشده فرض نمی‌شود.",false));
        else if(row.Status is not ("اعلام شده" or "اعلام نشده" or "باطل شده")) Error(4,"وضعیت غیرخالی پشتیبانی نمی‌شود؛ مقدار منبع بدون تغییر بررسی شود.");
        if(string.IsNullOrWhiteSpace(c[6])) Error(6,"شرح صورتحساب لازم است.");
        try
        {
            var date=InvoiceDates.ParsePersian(c[7]); var calendar=new PersianCalendar(); var value=date.ToDateTime(TimeOnly.MinValue);
            if(row.Year!=calendar.GetYear(value)) Error(7,"سال تاریخ با ستون سال یکسان نیست.");
            if(row.Period!=(calendar.GetMonth(value)-1)/3+1) Error(7,"دوره با تاریخ صورتحساب یکسان نیست.");
        }
        catch(Exception e) when(e is DataValidationException or ArgumentException or FormatException or OverflowException) {Error(7,"تاریخ شمسی معتبر لازم است (سال/ماه/روز).");}
        if(Amount(c[8],out var net)) row.Net=net; else Error(8,"مبلغ صحیح نامنفی به ریال لازم است.");
        if(Amount(c[9],out var tax)) row.Tax=tax; else Error(9,"مبلغ صحیح نامنفی به ریال لازم است.");
        if(Amount(c[10],out var total)) row.Total=total; else Error(10,"مبلغ صحیح نامنفی به ریال لازم است.");
        if(row.Net is { } n && row.Tax is { } t && row.Total is { } f && (decimal)n+t!=f) Error(10,"مبلغ قبل از ارزش افزوده به‌علاوهٔ مالیات با مبلغ کل برابر نیست.");
        if(decimal.TryParse(PersianInput.NormalizeDigits(c[11]),NumberStyles.Float,CultureInfo.InvariantCulture,out var rate) && rate is >=0 and <=1) row.Rate=rate; else Error(11,"درصد ارزش افزوده باید مقدار عددی Excel بین صفر و یک باشد (۰٫۱ یعنی ۱۰٪).");
    }
}
