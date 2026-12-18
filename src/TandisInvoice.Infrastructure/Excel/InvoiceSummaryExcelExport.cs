using System.Globalization;
using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure.Excel;

// Creates a new workbook only. No connection to issuance, legacy synchronization or SQLite.
public sealed class InvoiceSummaryExcelExport : IInvoiceSummaryExport
{
    private static readonly XNamespace S=ExcelXml.S;
    private const double MinimumWidth=4,MaximumWidth=64,WidthPadding=1;
    private const decimal ExcelExactIntegerLimit=999999999999999m;
    public void Save(string path,SummaryExportSnapshot snapshot,IReadOnlyList<int> columns)
    {
        var selected=SelectedColumns(snapshot,columns);
        path=Path.GetFullPath(path);
        if(path.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries).Any(part=>part.Equals("Reference",StringComparison.OrdinalIgnoreCase)))
            throw new DataValidationException("گزارش را خارج از پوشهٔ Reference ذخیره کنید.");
        if(!path.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase))throw new DataValidationException("پسوند فایل باید xlsx باشد.");
        if(File.Exists(path))throw new DataValidationException("فایل موجود بازنویسی نمی‌شود؛ نام تازه‌ای برای گزارش انتخاب کنید.");
        var staged=Path.Combine(Path.GetDirectoryName(path)!,".TandisReport-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            ExcelExportDiagnostics.Operation("create/write-staged-workbook",staged);
            using(var file=new FileStream(staged,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))Write(zip,snapshot,selected);
                file.Flush(true);
            }
            // Read the staged package before publishing; a failure leaves the destination untouched.
            ExcelExportDiagnostics.Operation("verify-staged-workbook",staged);
            using(var zip=ZipFile.OpenRead(staged))
            {
                foreach(var entry in zip.Entries)
                {using var stream=entry.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()) { }}
                if(ExcelXml.Sheets(zip).Count!=1)throw new InvalidDataException("Invalid report workbook.");
            }
            ExcelExportDiagnostics.Operation("publish-workbook",path);File.Move(staged,path,false);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or XmlException)
        {ExcelExportDiagnostics.Failure(error);throw new DataValidationException("گزارش ذخیره نشد؛ نام تازه، مسیر و دسترسی فایل را بررسی کنید.");}
        finally {ExcelExportDiagnostics.DeleteStaged(staged);}
    }
    public byte[] CreateBytes(SummaryExportSnapshot snapshot,IReadOnlyList<int> columns)
    {
        var selected=SelectedColumns(snapshot,columns);
        using var file=new MemoryStream();
        using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))Write(zip,snapshot,selected);
        file.Position=0;
        using(var zip=new ZipArchive(file,ZipArchiveMode.Read,true))
        {
            foreach(var entry in zip.Entries)
            {using var stream=entry.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()){}}
            if(ExcelXml.Sheets(zip).Count!=1)throw new InvalidDataException("Invalid report workbook.");
        }
        return file.ToArray();
    }
    private static int[] SelectedColumns(SummaryExportSnapshot snapshot,IReadOnlyList<int> columns)
    {
        var selected=columns.Order().ToArray();
        if(selected.Length==0 || selected.Distinct().Count()!=selected.Length || selected.Any(c=>c is <0 or >11) || snapshot.Headers.Count!=12 || snapshot.Rows.Any(r=>r.Values.Length!=12))
            throw new DataValidationException("حداقل یک ستون معتبر را انتخاب کنید.");
        if(snapshot.Rows.Count>1048570)throw new DataValidationException("تعداد ردیف‌ها بیش از ظرفیت یک برگهٔ Excel است.");
        return selected;
    }
    private static void Write(ZipArchive zip,SummaryExportSnapshot snapshot,int[] columns)
    {
        XNamespace ct="http://schemas.openxmlformats.org/package/2006/content-types";
        ExcelXml.Write(zip,"[Content_Types].xml",new(new XElement(ct+"Types",
            new XElement(ct+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new[]{("/xl/workbook.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),("/xl/styles.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),("/xl/worksheets/sheet1.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")}
                .Select(p=>new XElement(ct+"Override",new XAttribute("PartName",p.Item1),new XAttribute("ContentType",p.Item2))))));
        ExcelXml.Write(zip,"_rels/.rels",Relationships(("rId1","officeDocument","xl/workbook.xml")));
        ExcelXml.Write(zip,"xl/_rels/workbook.xml.rels",Relationships(("rId1","worksheet","worksheets/sheet1.xml"),("rId2","styles","styles.xml")));
        ExcelXml.Write(zip,"xl/workbook.xml",new(new XElement(S+"workbook",new XAttribute(XNamespace.Xmlns+"r",ExcelXml.R),new XElement(S+"sheets",new XElement(S+"sheet",new XAttribute("name","فاکتور کل"),new XAttribute("sheetId",1),new XAttribute(ExcelXml.R+"id","rId1"))))));
        ExcelXml.Write(zip,"xl/styles.xml",Styles());
        WriteSheet(zip,snapshot,columns);
    }
    private static XDocument Relationships(params (string Id,string Kind,string Target)[] values)=>new(new XElement(ExcelXml.P+"Relationships",values.Select(v=>new XElement(ExcelXml.P+"Relationship",new XAttribute("Id",v.Id),new XAttribute("Type","http://schemas.openxmlformats.org/officeDocument/2006/relationships/"+v.Kind),new XAttribute("Target",v.Target)))));
    private static void WriteSheet(ZipArchive zip,SummaryExportSnapshot snapshot,int[] columns)
    {
        var lastData=snapshot.Rows.Count+4;var lastColumn=Column(columns.Length);
        using var metrics=new ColumnTextMetrics();
        var widths=columns.Select(c=>MeasureWidth(snapshot,c,metrics)).ToArray();
        var hasTotals=columns.Any(c=>c is >=8 and <=10);
        using var stream=zip.CreateEntry("xl/worksheets/sheet1.xml",CompressionLevel.Optimal).Open();
        using var writer=XmlWriter.Create(stream,new XmlWriterSettings {Encoding=new UTF8Encoding(false)});
        writer.WriteStartDocument();writer.WriteStartElement("worksheet",S.NamespaceName);
        new XElement(S+"sheetViews",new XElement(S+"sheetView",new XAttribute("workbookViewId",0),new XAttribute("rightToLeft",1),
            new XElement(S+"pane",new XAttribute("ySplit",4),new XAttribute("topLeftCell","A5"),new XAttribute("activePane","bottomLeft"),new XAttribute("state","frozen")))).WriteTo(writer);
        new XElement(S+"sheetFormatPr",new XAttribute("defaultRowHeight",24)).WriteTo(writer);
        new XElement(S+"cols",columns.Select((c,i)=>new XElement(S+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),new XAttribute("width",widths[i]),new XAttribute("customWidth",1)))).WriteTo(writer);
        writer.WriteStartElement("sheetData",S.NamespaceName);
        Row(writer,1,[Cell("A1","گزارش فاکتور کل",3)],30);
        Row(writer,2,[Cell("A2",$"فاکتورها: {snapshot.Rows.Count}؛ ستون‌ها: {columns.Length}")],28);
        Row(writer,3,[Cell("A3","قرمز و خط‌خورده: باطل‌شده؛ نارنجی: ردشده. جمع فروش معتبر بدون ابطال و ردیف ردشده است.")],42);
        Row(writer,4,columns.Select((c,i)=>Cell(Column(i+1)+"4",snapshot.Headers[c],3)),42);
        for(var r=0;r<snapshot.Rows.Count;r++)
        {
            var row=snapshot.Rows[r];
            Row(writer,r+5,columns.Select((c,i)=>Cell(Column(i+1)+(r+5),row.Values[c],Style(c,row))),28);
        }
        if(hasTotals)
        {
            const string totalLabel="جمع فروش معتبر (ریال)";
            var labelWidth=widths.Sum(w=>w*metrics.DigitWidth+5)-6;
            Row(writer,lastData+1,[Cell("A"+(lastData+1),totalLabel,3)],Math.Max(28,metrics.WrappedLines(totalLabel,labelWidth)*20+8));
            Row(writer,lastData+2,columns.Select((c,i)=>c is >=8 and <=10
                ? Cell(Column(i+1)+(lastData+2),snapshot.Rows.Where(r=>r.IncludedInSales).Sum(r=>r.Values[c] is long amount ? (decimal)amount : 0m),10)
                : Cell(Column(i+1)+(lastData+2),"",10)),28);
        }
        writer.WriteEndElement();
        new XElement(S+"autoFilter",new XAttribute("ref",$"A4:{lastColumn}{lastData}")).WriteTo(writer);
        // The caption row contains no monetary cells; the actual totals remain unmerged below it.
        if(columns.Length>1)new XElement(S+"mergeCells",new XAttribute("count",hasTotals?4:3),
            Enumerable.Range(1,3).Concat(hasTotals ? new[]{lastData+1} : []).Select(r=>new XElement(S+"mergeCell",new XAttribute("ref",$"A{r}:{lastColumn}{r}")))).WriteTo(writer);
        writer.WriteEndElement();writer.WriteEndDocument();
    }
    private static int Style(int column,SummaryExportRow row)
    {
        var kind=column is >=8 and <=10 ? 1 : column==11 ? 2 : 0;
        return (row.Cancelled ? 4 : !row.IncludedInSales ? 7 : 0)+kind;
    }
    private static double MeasureWidth(SummaryExportSnapshot snapshot,int column,ColumnTextMetrics metrics)
    {
        string Visible(object? value)=>value is long or int or decimal
            ? Convert.ToDecimal(value,CultureInfo.InvariantCulture).ToString(column is >=8 and <=10 ? "#,##0" : column==11 ? "0.##%" : "G",CultureInfo.InvariantCulture)
            : Convert.ToString(value,CultureInfo.InvariantCulture) ?? "";
        var pixels=metrics.Measure(snapshot.Headers[column],true);
        foreach(var row in snapshot.Rows)pixels=Math.Max(pixels,metrics.Measure(Visible(row.Values[column])));
        if(column is >=8 and <=10)
            pixels=Math.Max(pixels,metrics.Measure(Visible(snapshot.Rows.Where(r=>r.IncludedInSales).Sum(r=>r.Values[column] is long amount ? (decimal)amount : 0m)),true));
        return Math.Round(Math.Clamp(pixels/metrics.DigitWidth+WidthPadding,MinimumWidth,MaximumWidth),2);
    }
    // Measure the same 14pt normal/bold B Nazanin used by Styles(). Dividing by
    // the Normal font's maximum digit width gives Excel character units without
    // scaling the font size a second time. GDI also handles Persian shaping.
    private sealed class ColumnTextMetrics : IDisposable
    {
        private readonly IntPtr _dc,_normal,_bold,_previous;
        public double DigitWidth {get;}
        public ColumnTextMetrics()
        {
            if(OperatingSystem.IsWindows())
            {
                _dc=CreateCompatibleDC(IntPtr.Zero);
                if(_dc==IntPtr.Zero)throw new DataValidationException("اندازه‌گیری قلم گزارش Excel انجام نشد.");
                var height=-(int)Math.Round(14d*GetDeviceCaps(_dc,90)/72);
                _normal=CreateFontW(height,0,0,0,400,0,0,0,1,0,0,0,0,"B Nazanin");
                _bold=CreateFontW(height,0,0,0,700,0,0,0,1,0,0,0,0,"B Nazanin");
                if(_dc==IntPtr.Zero || _normal==IntPtr.Zero || _bold==IntPtr.Zero) {Dispose();throw new DataValidationException("اندازه‌گیری قلم گزارش Excel انجام نشد.");}
                _previous=SelectObject(_dc,_normal);
            }
            DigitWidth=Enumerable.Range(0,10).Max(n=>Measure(n.ToString(CultureInfo.InvariantCulture)));
        }
        public double Measure(string text,bool bold=false)
        {
            if(_dc!=IntPtr.Zero)SelectObject(_dc,bold?_bold:_normal);
            return text.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n').Split('\n').Max(line=>
            {
                if(line.Length==0)return 0d;
                if(_dc==IntPtr.Zero)return line.EnumerateRunes().Sum(r=>Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark ? 0d : Rune.IsWhiteSpace(r)?4:8)*(bold?1.05:1);
                var bounds=new TextRect();
                DrawTextW(_dc,line,line.Length,ref bounds,0x400|0x20|0x800|0x20000); // CALCRECT, SINGLELINE, NOPREFIX, RTLREADING
                return (double)Math.Max(0,bounds.Right-bounds.Left);
            });
        }
        public int WrappedLines(string text,double width)
        {
            var lines=1;double used=0;
            foreach(var word in text.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            {
                var next=Measure(word,true);var gap=used>0?Measure(" ",true):0;
                if(used>0 && used+gap+next>width) {lines++;used=0;gap=0;}
                if(next>width) {var extra=(int)Math.Ceiling(next/width)-1;lines+=extra;used=next-extra*width;}
                else used+=gap+next;
            }
            return lines;
        }
        public void Dispose()
        {
            if(_dc==IntPtr.Zero)return;
            if(_previous!=IntPtr.Zero)SelectObject(_dc,_previous);
            if(_normal!=IntPtr.Zero)DeleteObject(_normal);if(_bold!=IntPtr.Zero)DeleteObject(_bold);DeleteDC(_dc);
        }
        [StructLayout(LayoutKind.Sequential)]private struct TextRect {public int Left,Top,Right,Bottom;}
        [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr source);
        [DllImport("gdi32.dll")]private static extern int GetDeviceCaps(IntPtr dc,int index);
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern IntPtr CreateFontW(int height,int width,int escape,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint output,uint clip,uint quality,uint family,string name);
        [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int DrawTextW(IntPtr dc,string text,int count,ref TextRect rect,uint format);
    }
    private static XElement Cell(string address,object? value,int style=0)
    {
        var cell=new XElement(S+"c",new XAttribute("r",address),new XAttribute("s",style));
        if(value is long integer && Math.Abs((decimal)integer)>ExcelExactIntegerLimit)
        {
            // Preserve long invoice identifiers as text; monetary styles must remain exact numeric cells.
            if(style is 1 or 5 or 8 or 10)throw new DataValidationException("مبلغ بیش از دقت ۱۵ رقمی Excel است؛ گزارش برای جلوگیری از تغییر مبلغ ساخته نشد.");
            value=integer.ToString(CultureInfo.InvariantCulture);
        }
        if(value is decimal number && decimal.Abs(number)>ExcelExactIntegerLimit)
            throw new DataValidationException("جمع مبلغ بیش از دقت ۱۵ رقمی Excel است؛ گزارش ساخته نشد.");
        if(style is 2 or 6 or 9 && value is decimal rate)
        {
            // Excel's optional decimal format 0.##% leaves a dot for whole percentages.
            // Change display only, keeping the original fractional numeric value intact.
            var displayed=decimal.Round(rate*100m,2,MidpointRounding.AwayFromZero);
            if(displayed==decimal.Truncate(displayed))cell.SetAttributeValue("s",style==2?11:style==6?12:13);
        }
        if(value is long or int or decimal)
            cell.Add(new XElement(S+"v",Convert.ToString(value,CultureInfo.InvariantCulture)));
        else
        {
            var text=Convert.ToString(value,CultureInfo.InvariantCulture) ?? "";
            if(text.Length>32767)throw new DataValidationException("متن یک خانه بیش از ظرفیت Excel است؛ گزارش ساخته نشد.");
            try {XmlConvert.VerifyXmlChars(text);}
            catch(XmlException) {throw new DataValidationException("متن یک خانه دارای نویسهٔ نامعتبر برای Excel است؛ گزارش ساخته نشد.");}
            cell.SetAttributeValue("t","inlineStr");cell.Add(new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),text)));
        }
        return cell;
    }
    private static void Row(XmlWriter writer,int index,IEnumerable<XElement> cells,int height)=>new XElement(S+"row",new XAttribute("r",index),new XAttribute("ht",height),new XAttribute("customHeight",1),cells).WriteTo(writer);
    private static string Column(int index)=>((char)('A'+index-1)).ToString();
    private static XDocument Styles()
    {
        XElement Font(bool bold=false,bool strike=false)=>new(S+"font",new XElement(S+"sz",new XAttribute("val",14)),new XElement(S+"name",new XAttribute("val","B Nazanin")),bold ? new XElement(S+"b") : null,strike ? new XElement(S+"strike") : null);
        XElement Fill(string color)=>new(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","solid"),new XElement(S+"fgColor",new XAttribute("rgb",color)),new XElement(S+"bgColor",new XAttribute("indexed",64))));
        XElement Xf(int format,int fill=0,int font=0)=>new(S+"xf",new XAttribute("numFmtId",format),new XAttribute("fontId",font),new XAttribute("fillId",fill),new XAttribute("borderId",0),new XAttribute("xfId",0),new XAttribute("applyNumberFormat",1),new XAttribute("applyAlignment",1),new XAttribute("applyFill",1),new XAttribute("applyFont",1),new XElement(S+"alignment",new XAttribute("horizontal","center"),new XAttribute("vertical","center"),new XAttribute("wrapText",1),new XAttribute("readingOrder",format==0 ? 2 : 1)));
        // 0..2 text/money/rate; 3 header; 4..6 cancelled; 7..9 rejected; 10 totals.
        var styles=new[]{Xf(0),Xf(3),Xf(164),Xf(0,2,1),Xf(0,3,2),Xf(3,3,2),Xf(164,3,2),Xf(0,4),Xf(3,4),Xf(164,4),Xf(3,5,1),Xf(9),Xf(9,3,2),Xf(9,4)};
        return new(new XElement(S+"styleSheet",
            new XElement(S+"numFmts",new XAttribute("count",1),new XElement(S+"numFmt",new XAttribute("numFmtId",164),new XAttribute("formatCode","0.##%"))),
            new XElement(S+"fonts",new XAttribute("count",3),Font(),Font(true),Font(false,true)),
            new XElement(S+"fills",new XAttribute("count",6),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","none"))),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","gray125"))),Fill("FFD9E7F5"),Fill("FFFFE1E1"),Fill("FFFFE9CC"),Fill("FFE2EFDA")),
            new XElement(S+"borders",new XAttribute("count",1),new XElement(S+"border")),
            new XElement(S+"cellStyleXfs",new XAttribute("count",1),new XElement(S+"xf",new XAttribute("numFmtId",0),new XAttribute("fontId",0),new XAttribute("fillId",0),new XAttribute("borderId",0))),
            new XElement(S+"cellXfs",new XAttribute("count",styles.Length),styles),
            new XElement(S+"cellStyles",new XAttribute("count",1),new XElement(S+"cellStyle",new XAttribute("name","Normal"),new XAttribute("xfId",0),new XAttribute("builtinId",0)))));
    }
}
