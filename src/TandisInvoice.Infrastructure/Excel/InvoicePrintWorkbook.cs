using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure.Excel;

// Receives only the customer-facing print projection, never raw invoice notes/audit.
public sealed record InvoicePrintWorkbookData(string? Number, string Date, string Status,
    IReadOnlyDictionary<string,string> Seller, IReadOnlyDictionary<string,string> Buyer,
    string[][] Rows, string[] Totals, string Notes, string Contract, string Description,
    string AmountWords, string TaxFormula, string TaxCaption, string? SaleType, string BankText, string Caution,bool HideSupplementaryFields=false);

public static class InvoicePrintWorkbook
{
    private static readonly XNamespace S=ExcelXml.S;
    // Geometry shared by the supplied corporate invoice sheets 2126/2127/2128.
    // Only dimensions/placement are reproduced; no source cells or sample data are loaded.
    private static readonly double[] Widths=[8.85546875,7.42578125,8.140625,8.42578125,11.42578125,4.7109375,5.7109375,11,14.140625,16.42578125,7.7109375,16.42578125,15.42578125,18.5703125];
    private static readonly int[] Starts=[0,1,2,5,7,8,9,10,11,12,13];
    private static readonly int[] Ends=[0,1,4,6,7,8,9,10,11,12,13];
    private static readonly string[] Headers=["ردیف","کد کالا","شرح کالا و خدمات","تعداد / مقدار","واحد اندازه‌گیری","مبلغ واحد","مبلغ کل","مبلغ تخفیف","مبلغ کل پس از تخفیف","جمع مالیات و عوارض","جمع مبلغ کل بعلاوه مالیات و عوارض (ریال)"];
    public static byte[] CreateBytes(InvoicePrintWorkbookData d)
    {
        if(d.Rows.Length>10000||d.Rows.Any(r=>r.Length!=11)||d.Totals.Length!=5)
            throw new DataValidationException("تعداد یا ساختار اقلام خروجی معتبر نیست.");
        return ExcelXml.MemoryWorkbook(zip=>Write(zip,d),"Invalid invoice workbook.");
    }
    private static void Write(ZipArchive zip,InvoicePrintWorkbookData d)
    {
        var widths=(double[])Widths.Clone();
        // Excel does not wrap numeric cells; fit the formatted values AND totals,
        // particularly corporate column K (discount), before calculating row heights.
        void FitMoney(int column,string text)
        {
            var canonical=text.Replace(",","",StringComparison.Ordinal);
            var display=decimal.TryParse(canonical,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value)
                ?value.ToString("#,##0.############################",CultureInfo.InvariantCulture):text;
            widths[column]=Math.Max(widths[column],Math.Min(255,Math.Ceiling(display.Length*1.3+2)));
        }
        foreach(var values in d.Rows)for(var c=5;c<11;c++)FitMoney(Starts[c],values[c]);
        for(var c=0;c<5;c++)FitMoney(c+9,d.Totals[c]);
        var rows=new XElement(S+"sheetData");var merges=new List<string>();var index=0;
        XElement Row(double height=22){var r=new XElement(S+"row",new XAttribute("r",++index),new XAttribute("ht",height),new XAttribute("customHeight",1));rows.Add(r);return r;}
        void Span(XElement row,int from,int to,string text,int style,bool numeric=false,string? label=null)
        {
            var number=(int)row.Attribute("r")!;
            var content=(label??"")+text;
            var capacity=Math.Max(1,(int)(widths.Skip(from).Take(to-from+1).Sum()*(style==8?1.5:1)));
            var lines=content.Split('\n').Sum(l=>Math.Max(1,(l.Length+capacity-1)/capacity));
            var height=Math.Max((double)row.Attribute("ht")!,lines*(style==8?11:16));
            if(height>409)throw new DataValidationException("متن این بخش بیش از ظرفیت یک ردیف Excel است؛ برای جلوگیری از بریدگی خروجی ساخته نشد.");
            row.SetAttributeValue("ht",height);
            var cell=Cell(Column(from)+number,content,style,numeric);
            if(label is not null)
                cell.Element(S+"is")!.ReplaceNodes(
                    new XElement(S+"r",new XElement(S+"rPr",new XElement(S+"b",new XAttribute("val",0))),new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),label)),
                    new XElement(S+"r",new XElement(S+"rPr",new XElement(S+"b")),new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),text)));
            row.Add(cell);
            if(to>from)
            {
                merges.Add($"{Column(from)}{number}:{Column(to)}{number}");
                // Explicit edge styles let Excel retain borders/fills around merged ranges.
                for(var c=from+1;c<=to;c++)row.Add(Cell(Column(c)+number,"",style));
            }
        }
        void Block(string text,int style=10,double minimum=18.75)=>Span(Row(minimum),0,13,text,style);
        void Party(IReadOnlyDictionary<string,string> p,bool buyer)
        {
            string V(string a,string b)=>p.GetValueOrDefault(buyer?b:a)??"";
            Block(buyer?"مشخصات خریدار":"مشخصات فروشنده",2);
            var name=Row(15.75);Span(name,0,1,buyer?"نام شخص حقوقی / حقیقی:":"نام شخص حقوقی:",0);Span(name,2,6,V("CompanyName","نام خریدار"),1);
            Span(name,7,8,"شناسه ملی / کد ملی:",0);Span(name,9,13,V("NationalIdentifier","شناسه ملی / کد ملی"),1);
            // Keep the approved omission of economic number/county; never rewrite snapshots.
            var place=Row(15.75);Span(place,0,1,"نشانی کامل استان:",0);Span(place,2,3,V("Province","استان"),1);
            Span(place,4,5,"شهر:",0);Span(place,6,7,V("City","شهر"),1);Span(place,8,8,"کد پستی:",0);Span(place,9,13,V("PostalCode","کد پستی"),1);
            var address=Row(16.5);Span(address,0,1,buyer?"نشانی:":"نشانی دفتر مرکزی:",0);Span(address,2,8,V("Address","نشانی"),1);
            Span(address,9,10,"شماره تلفن / نمابر:",0);Span(address,11,13,V("Phone","تلفن"),1);
        }
        var title=Row(15);title.Add(Cell("A1","صورتحساب فروش کالا و خدمات",5));merges.Add("A1:K3");
        var number=Row(15);Span(number,12,12,"شماره:",6);Span(number,13,13,d.Number??"",7);
        var date=Row(18.75);Span(date,12,12,"تاریخ:",6);Span(date,13,13,d.Date,7);
        var status=d.Status=="Cancelled"?"باطل‌شده":d.Status=="Draft"?"پیش‌نویس":d.Status=="Archived"?"نسخهٔ بایگانی":"";
        if(status.Length>0)Block(status);
        if(d.Caution.Length>0)Block(d.Caution);
        Party(d.Seller,false);Party(d.Buyer,true);
        Block("مشخصات کالا یا خدمات مورد معامله",2);
        var repeatStart=index+1;
        var numbers=Row(15.75);for(var i=0;i<11;i++)Span(numbers,Starts[i],Ends[i],(i+1).ToString(CultureInfo.InvariantCulture),8);
        var header=Row(25.5);for(var i=0;i<11;i++)Span(header,Starts[i],Ends[i],i==9?d.TaxCaption:Headers[i],8);
        var calculation=Row(15.75);Span(calculation,0,8,"نحوه محاسبه براساس شماره ستون ←",9);
        var formulas=new[]{"(6×4)","","(7-8)","(مجموع نرخ مالیات و عوارض ×9)","(9+10)"};
        for(var i=0;i<5;i++)Span(calculation,i+9,i+9,formulas[i],9);
        var repeatEnd=index;
        foreach(var values in d.Rows)
        {
            var row=Row(18.75);for(var c=0;c<11;c++)Span(row,Starts[c],Ends[c],values[c],c>=5?3:1,c==3||c>=5);
        }
        if(d.Rows.Length==0)Block("اقلام در نسخهٔ ذخیره‌شده موجود نیست.");
        var totals=Row(18.75);Span(totals,0,1,"جمع کل:",2);Span(totals,2,8,d.AmountWords,12);
        for(var c=0;c<5;c++)Span(totals,c+9,c+9,d.Totals[c],4,true);
        // Totals remain stored values, never editable formulas that recalculate history.
        var terms=Row(16.5);Span(terms,0,8,d.SaleType=="Cash"?"■ نقدی    □ غیر نقدی":d.SaleType=="Credit"?"□ نقدی    ■ غیر نقدی":"",10,label:"شرایط و نحوه فروش: ");
        Span(terms,9,13,d.Notes,10,label:"توضیحات: ");
        if(!d.HideSupplementaryFields&&d.Contract.Length>0){var contract=Row(16.5);Span(contract,0,1,"شماره قرارداد:",0);Span(contract,2,13,d.Contract,1);}
        if(!d.HideSupplementaryFields&&d.Description.Length>0)Block(d.Description);
        var signatures=Row(54);Span(signatures,0,8,"مهر و امضای فروشنده",11);Span(signatures,9,13,"مهر و امضای خریدار",11);
        var bank=d.BankText.Length>0?d.BankText:string.Join(" — ",new[]{("BankName","بانک"),("BankAccountNumber","شماره حساب"),("IBAN","شبا"),("CardNumber","شماره کارت"),("BankInformation","اطلاعات بانکی")}
            .Where(p=>!string.IsNullOrWhiteSpace(d.Seller.GetValueOrDefault(p.Item1))).Select(p=>p.Item2+": "+d.Seller[p.Item1]));
        if(bank.Length>0)Block(bank,1,18);
        var sheet=new XDocument(new XElement(S+"worksheet",
            new XElement(S+"sheetPr",new XElement(S+"pageSetUpPr",new XAttribute("fitToPage",1))),
            new XElement(S+"dimension",new XAttribute("ref",$"A1:N{index}")),
            new XElement(S+"sheetViews",new XElement(S+"sheetView",new XAttribute("workbookViewId",0),new XAttribute("rightToLeft",1))),
            new XElement(S+"sheetFormatPr",new XAttribute("defaultRowHeight",15.75)),
            new XElement(S+"cols",widths.Select((w,i)=>new XElement(S+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),new XAttribute("width",w),new XAttribute("customWidth",1)))),rows,
            new XElement(S+"mergeCells",new XAttribute("count",merges.Count),merges.Select(m=>new XElement(S+"mergeCell",new XAttribute("ref",m)))),
            new XElement(S+"printOptions",new XAttribute("horizontalCentered",1)),
            new XElement(S+"pageMargins",new XAttribute("left",.666667),new XAttribute("right",.25),new XAttribute("top",.333333),new XAttribute("bottom",.25),new XAttribute("header",.1),new XAttribute("footer",.15)),
            new XElement(S+"pageSetup",new XAttribute("paperSize",9),new XAttribute("orientation","landscape"),new XAttribute("fitToWidth",1),new XAttribute("fitToHeight",0)),
            new XElement(S+"headerFooter",new XElement(S+"oddFooter","&Cصفحه &P از &N"))));
        XNamespace ct="http://schemas.openxmlformats.org/package/2006/content-types";
        ExcelXml.Write(zip,"[Content_Types].xml",new(new XElement(ct+"Types",
            new XElement(ct+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new[]{("workbook","spreadsheetml.sheet.main"),("styles","spreadsheetml.styles"),("worksheets/sheet1","spreadsheetml.worksheet")}.Select(p=>new XElement(ct+"Override",new XAttribute("PartName","/xl/"+p.Item1+".xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument."+p.Item2+"+xml"))))));
        ExcelXml.Write(zip,"_rels/.rels",TaxSystemExcelExport.Relations(("rId1","officeDocument","xl/workbook.xml")));
        ExcelXml.Write(zip,"xl/_rels/workbook.xml.rels",TaxSystemExcelExport.Relations(("rId1","worksheet","worksheets/sheet1.xml"),("rId2","styles","styles.xml")));
        ExcelXml.Write(zip,"xl/workbook.xml",new(new XElement(S+"workbook",new XAttribute(XNamespace.Xmlns+"r",ExcelXml.R),
            new XElement(S+"sheets",new XElement(S+"sheet",new XAttribute("name","فاکتور"),new XAttribute("sheetId",1),new XAttribute(ExcelXml.R+"id","rId1"))),
            new XElement(S+"definedNames",new XElement(S+"definedName",new XAttribute("name","_xlnm.Print_Area"),new XAttribute("localSheetId",0),$"'فاکتور'!$A$1:$N${index}"),
                new XElement(S+"definedName",new XAttribute("name","_xlnm.Print_Titles"),new XAttribute("localSheetId",0),$"'فاکتور'!${repeatStart}:${repeatEnd}")))));
        ExcelXml.Write(zip,"xl/styles.xml",Styles());ExcelXml.Write(zip,"xl/worksheets/sheet1.xml",sheet);
    }
    private static string Column(int i)=>((char)('A'+i)).ToString();
    private static XElement Cell(string address,string value,int style,bool numeric=false)
    {
        if(value.Length>32767)throw new DataValidationException("متن یک خانه بیش از ظرفیت Excel است.");
        XmlConvert.VerifyXmlChars(value);
        var cell=new XElement(S+"c",new XAttribute("r",address),new XAttribute("s",style));
        var canonical=value.Replace(",","",StringComparison.Ordinal);
        // Exact decimal parsing only; over-precision values remain original editable TEXT.
        if(numeric&&System.Text.RegularExpressions.Regex.IsMatch(canonical,@"^-?[0-9]+(\.[0-9]+)?$")&&canonical.Count(char.IsAsciiDigit)<=15)
        {
            var number=decimal.Parse(canonical,CultureInfo.InvariantCulture);
            // Integral rials must have no decimal placeholder. Genuine fractions
            // keep the decimal format; quantity retains General, all numeric cells LTR.
            if(style is 3 or 4 && number!=decimal.Truncate(number))cell.SetAttributeValue("s",style==3?13:14);
            else if(style==1)cell.SetAttributeValue("s",15);
            cell.Add(new XElement(S+"v",canonical));
        }
        else{cell.SetAttributeValue("t","inlineStr");cell.Add(new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),value)));}
        return cell;
    }
    private static XDocument Styles()
    {
        XElement Font(bool bold,int size=12)=>new(S+"font",new XElement(S+"sz",new XAttribute("val",size)),new XElement(S+"name",new XAttribute("val","B Nazanin")),bold?new XElement(S+"b"):null);
        XElement Fill(string? color)=>new(S+"fill",color is null?new XElement(S+"patternFill",new XAttribute("patternType","none")):new XElement(S+"patternFill",new XAttribute("patternType","solid"),new XElement(S+"fgColor",new XAttribute("rgb",color)),new XElement(S+"bgColor",new XAttribute("indexed",64))));
        XElement Xf(int font,int fill,int format,int border=1,string align="center",string vertical="center",int reading=2)=>new(S+"xf",new XAttribute("numFmtId",format),new XAttribute("fontId",font),new XAttribute("fillId",fill),new XAttribute("borderId",border),new XAttribute("xfId",0),new XAttribute("applyNumberFormat",1),new XAttribute("applyFont",1),new XAttribute("applyFill",1),new XAttribute("applyBorder",1),new XAttribute("applyAlignment",1),new XElement(S+"alignment",new XAttribute("horizontal",align),new XAttribute("vertical",vertical),new XAttribute("wrapText",1),new XAttribute("readingOrder",reading)));
        XElement Border(string weight)=>new(S+"border",new[]{"left","right","top","bottom"}.Select(e=>new XElement(S+e,new XAttribute("style",weight),new XElement(S+"color",new XAttribute("rgb","FF000000")))));
        return new(new XElement(S+"styleSheet",new XElement(S+"numFmts",new XAttribute("count",1),new XElement(S+"numFmt",new XAttribute("numFmtId",164),new XAttribute("formatCode","#,##0.############################"))),
            new XElement(S+"fonts",new XAttribute("count",5),Font(false),Font(true,14),Font(true,18),Font(true),Font(true,10)),
            new XElement(S+"fills",new XAttribute("count",3),Fill(null),new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","gray125"))),Fill("FFB4C6E7")),
            new XElement(S+"borders",new XAttribute("count",3),new XElement(S+"border"),Border("thin"),Border("medium")),
            new XElement(S+"cellStyleXfs",new XAttribute("count",1),new XElement(S+"xf",new XAttribute("numFmtId",0),new XAttribute("fontId",0),new XAttribute("fillId",0),new XAttribute("borderId",0))),
            new XElement(S+"cellXfs",new XAttribute("count",16),Xf(0,0,0,align:"right"),Xf(1,0,0),Xf(1,2,0,2),Xf(1,0,3,reading:1),Xf(1,2,3,2,reading:1),
                Xf(2,0,0,0,"right"),Xf(0,0,0,0,"right"),Xf(3,0,0,0),Xf(4,0,0),Xf(0,0,0),Xf(1,0,0,align:"right"),Xf(0,0,0,align:"right",vertical:"top"),Xf(1,2,0,2,"right"),
                Xf(1,0,164,reading:1),Xf(1,2,164,2,reading:1),Xf(1,0,0,reading:1)),
            new XElement(S+"cellStyles",new XAttribute("count",1),new XElement(S+"cellStyle",new XAttribute("name","Normal"),new XAttribute("xfId",0),new XAttribute("builtinId",0)))));
    }
}
