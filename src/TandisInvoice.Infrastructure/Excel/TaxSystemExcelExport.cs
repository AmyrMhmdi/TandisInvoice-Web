using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed class TaxSystemExcelExport : ITaxExcelExport
{
    private static readonly XNamespace S=ExcelXml.S;
    public byte[] CreateBytes(IReadOnlyList<TaxExportRow> rows)
    {
        if(rows.Count==0 || rows.Count>1048572)throw new DataValidationException("تعداد ردیف‌های خروجی معتبر نیست.");
        return ExcelXml.MemoryWorkbook(zip=>Write(zip,rows),"Invalid tax export workbook.");
    }
    public void Save(string path,IReadOnlyList<TaxExportRow> rows)
    {
        if(rows.Count==0 || rows.Count>1048572)throw new DataValidationException("تعداد ردیف‌های خروجی معتبر نیست.");
        path=Path.GetFullPath(path);
        if(!path.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase) || path.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries).Any(p=>p.Equals("Reference",StringComparison.OrdinalIgnoreCase)))
            throw new DataValidationException("فایل xlsx را خارج از پوشهٔ Reference ذخیره کنید.");
        if(File.Exists(path))throw new DataValidationException("نام تازه‌ای انتخاب کنید؛ فایل موجود بازنویسی نمی‌شود.");
        var staged=Path.Combine(Path.GetDirectoryName(path)!,".TandisTax-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            ExcelExportDiagnostics.Operation("create/write-staged-workbook",staged);
            using(var file=new FileStream(staged,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))Write(zip,rows);
                file.Flush(true);
            }
            ExcelExportDiagnostics.Operation("verify-staged-workbook",staged);
            using(var zip=ZipFile.OpenRead(staged))
            {
                foreach(var entry in zip.Entries) {using var stream=entry.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()) { }}
                if(ExcelXml.Sheets(zip).Count!=1)throw new InvalidDataException("Invalid tax export workbook.");
            }
            ExcelExportDiagnostics.Operation("publish-workbook",path);File.Move(staged,path,false);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or XmlException)
        {ExcelExportDiagnostics.Failure(error);throw new DataValidationException("خروجی ذخیره نشد؛ نام تازه، مسیر و دسترسی فایل را بررسی کنید.");}
        finally {ExcelExportDiagnostics.DeleteStaged(staged);}
    }
    private static void Write(ZipArchive zip,IReadOnlyList<TaxExportRow> rows)
    {
        XNamespace ct="http://schemas.openxmlformats.org/package/2006/content-types";
        ExcelXml.Write(zip,"[Content_Types].xml",new(new XElement(ct+"Types",
            new XElement(ct+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new[]{("/xl/workbook.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),("/xl/styles.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),("/xl/worksheets/sheet1.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")}
                .Select(p=>new XElement(ct+"Override",new XAttribute("PartName",p.Item1),new XAttribute("ContentType",p.Item2))))));
        ExcelXml.Write(zip,"_rels/.rels",Relations(("rId1","officeDocument","xl/workbook.xml")));
        ExcelXml.Write(zip,"xl/_rels/workbook.xml.rels",Relations(("rId1","worksheet","worksheets/sheet1.xml"),("rId2","styles","styles.xml")));
        ExcelXml.Write(zip,"xl/workbook.xml",new(new XElement(S+"workbook",new XAttribute(XNamespace.Xmlns+"r",ExcelXml.R),new XElement(S+"sheets",new XElement(S+"sheet",new XAttribute("name","سامانه"),new XAttribute("sheetId",1),new XAttribute(ExcelXml.R+"id","rId1"))),
            new XElement(S+"calcPr",new XAttribute("calcId",0),new XAttribute("calcMode","auto"),new XAttribute("fullCalcOnLoad",1),new XAttribute("forceFullCalc",1),new XAttribute("calcOnSave",1),new XAttribute("fullPrecision",1)))));
        ExcelXml.Write(zip,"xl/styles.xml",Styles());
        using var stream=zip.CreateEntry("xl/worksheets/sheet1.xml",CompressionLevel.Optimal).Open();
        using var writer=XmlWriter.Create(stream,new XmlWriterSettings {Encoding=new UTF8Encoding(false)});
        writer.WriteStartDocument();writer.WriteStartElement("worksheet",S.NamespaceName);
        new XElement(S+"sheetViews",new XElement(S+"sheetView",new XAttribute("workbookViewId",0),new XAttribute("rightToLeft",0))).WriteTo(writer);
        new XElement(S+"sheetFormatPr",new XAttribute("defaultRowHeight",30)).WriteTo(writer);
        var widths=new[]{20,44,24,18,26,22,25,22,25,24,25,28};
        new XElement(S+"cols",widths.Select((w,i)=>new XElement(S+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),new XAttribute("width",w),new XAttribute("customWidth",1)))).WriteTo(writer);
        writer.WriteStartElement("sheetData",S.NamespaceName);
        WriteRow(writer,1,TaxSystemExport.Headers.Cast<object>().ToArray(),1,56);
        WriteRow(writer,2,TaxSystemExport.Codes.Cast<object>().ToArray(),5,30);
        WriteRow(writer,3,TaxSystemExport.Requirements.Cast<object>().ToArray(),4,30);
        WriteRow(writer,4,TaxSystemExport.Instructions.Cast<object>().ToArray(),4,120);
        for(var i=0;i<rows.Count;i++)
        {
            var r=rows[i];ValidateAmounts(r);
            WriteRow(writer,i+5,[r.InvoiceNumber,r.Description,IdentifierValue(TaxSystemExport.Identifier(r.ItemIdentifier)),r.Quantity,r.Unit,r.Fee,r.Amounts.Gross,r.Amounts.Discount,r.Amounts.Net,r.VatPercent,r.Amounts.Tax,r.Amounts.Final]);
        }
        writer.WriteEndElement();
        writer.WriteEndElement();writer.WriteEndDocument();
    }
    // Excel preserves at most 15 numeric digits; longer identifiers remain literal text.
    internal static object IdentifierValue(string identifier)=>identifier.Length<=15 && !identifier.StartsWith('0')
        ? long.Parse(identifier,CultureInfo.InvariantCulture) : identifier;
    private static void ValidateAmounts(TaxExportRow row)
    {
        var basisPoints=row.VatPercent*100m;
        if(basisPoints<0 || basisPoints>10000 || basisPoints!=decimal.Truncate(basisPoints))
            throw new DataValidationException("نرخ مالیات خروجی معتبر نیست.");
        var line=new InvoiceLine {QuantityMicros=InvoiceCalculator.ParseQuantity(row.Quantity.ToString(CultureInfo.InvariantCulture)),UnitPriceRials=row.Fee,DiscountRials=row.Amounts.Discount};
        if(InvoiceCalculator.Calculate(line,(int)basisPoints)!=row.Amounts)
            throw new DataValidationException($"مبالغ ردیف {row.LineNumber} فاکتور {row.InvoiceNumber} با فرمول خروجی تطابق ندارد؛ فایل ساخته نشد.");
    }
    private static void WriteRow(XmlWriter writer,int number,object[] values,int? style=null,int height=30)
    {
        var cells=values.Select((value,i)=>
        {
            var cell=Cell($"{(char)('A'+i)}{number}",value,style ?? (value is string ? 0 : i is 3 or 9 ? 3 : 2));
            // Only these four trusted formulas are authored; user-provided strings remain inline text.
            var formula=style is not null ? null : i switch {6=>$"ROUND(D{number}*F{number},0)",8=>$"G{number}-H{number}",10=>$"ROUND(I{number}*J{number}/100,0)",11=>$"I{number}+K{number}",_=>null};
            if(formula is not null)cell.AddFirst(new XElement(S+"f",formula)); // Keep the verified numeric v as the initial cache.
            return cell;
        });
        new XElement(S+"row",new XAttribute("r",number),new XAttribute("ht",height),new XAttribute("customHeight",1),cells).WriteTo(writer);
    }
    internal static XElement Cell(string address,object value,int style)
    {
        var cell=new XElement(S+"c",new XAttribute("r",address),new XAttribute("s",style));
        if(value is long or decimal)
        {
            var text=Convert.ToDecimal(value,CultureInfo.InvariantCulture).ToString("0.######",CultureInfo.InvariantCulture);
            var significant=text.Replace(".","",StringComparison.Ordinal).Replace("-","",StringComparison.Ordinal).TrimStart('0');
            if(significant.Length>15)throw new DataValidationException("عدد بیش از دقت ۱۵ رقمی Excel است؛ خروجی برای جلوگیری از تغییر مقدار ساخته نشد.");
            cell.Add(new XElement(S+"v",text));
        }
        else
        {
            var text=(string)value;if(text.Length>32767)throw new DataValidationException("متن یک خانه بیش از ظرفیت Excel است.");
            XmlConvert.VerifyXmlChars(text);
            cell.SetAttributeValue("t","inlineStr");cell.Add(new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),text)));
        }
        return cell;
    }
    internal static XDocument Relations(params (string Id,string Kind,string Target)[] values)=>new(new XElement(ExcelXml.P+"Relationships",values.Select(v=>new XElement(ExcelXml.P+"Relationship",new XAttribute("Id",v.Id),new XAttribute("Type","http://schemas.openxmlformats.org/officeDocument/2006/relationships/"+v.Kind),new XAttribute("Target",v.Target)))));
    internal static XDocument Styles()
    {
        XElement Font(bool bold=false)=>new(S+"font",new XElement(S+"sz",new XAttribute("val",11)),new XElement(S+"name",new XAttribute("val","B Nazanin")),new XElement(S+"b"));
        var headerBorder=new XElement(S+"border");
        foreach(var edge in new[]{"left","right","top","bottom"})headerBorder.Add(new XElement(S+edge,new XAttribute("style","thin"),new XElement(S+"color",new XAttribute("rgb","FF000000"))));
        XElement Xf(int number,int font=0,int fill=0,int border=0,bool code=false)=>new(S+"xf",new XAttribute("numFmtId",number),new XAttribute("fontId",font),new XAttribute("fillId",fill),new XAttribute("borderId",border),new XAttribute("xfId",0),new XAttribute("applyNumberFormat",1),new XAttribute("applyAlignment",1),new XElement(S+"alignment",new XAttribute("horizontal","center"),new XAttribute("vertical","center"),new XAttribute("wrapText",1),new XAttribute("readingOrder",code ? 1 : 2)));
        return new(new XElement(S+"styleSheet",
            // Native General omits the decimal separator for integers while retaining
            // editable fractions. Built-in Number keeps whole rials out of scientific notation.
            // Digit shapes/separators follow native Excel/Windows settings, never text substitution.
            new XElement(S+"fonts",new XAttribute("count",2),Font(),Font(true)),
            new XElement(S+"fills",new XAttribute("count",3),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","none"))),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","gray125"))),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","solid"),new XElement(S+"fgColor",new XAttribute("rgb","FFD9D9D9")),new XElement(S+"bgColor",new XAttribute("indexed",64))))),
            new XElement(S+"borders",new XAttribute("count",2),new XElement(S+"border"),headerBorder),
            new XElement(S+"cellStyleXfs",new XAttribute("count",1),Xf(0)),
            new XElement(S+"cellXfs",new XAttribute("count",6),Xf(0),Xf(0,1,2,1),Xf(1),Xf(0),Xf(0,1,0,1),Xf(0,1,2,1,true)),
            new XElement(S+"cellStyles",new XAttribute("count",1),new XElement(S+"cellStyle",new XAttribute("name","Normal"),new XAttribute("xfId",0),new XAttribute("builtinId",0)))));
    }
}
