using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

internal static class InvoiceSheetBuilder
{
    internal static (XDocument Sheet,XDocument Drawing,int TotalRow) Build(ZipArchive source,InvoiceDocument invoice,XDocument styles,string drawingRelId,bool matchPrint=false)
    {
        var sheets=Sheets(source); var sheet=Load(source,sheets["2128"]); var strings=Strings(source);
        if(Text(Cell(sheet,"N2"),strings)!="2128" || Text(Cell(sheet,"A21"),strings).Trim()!="جمع کل :" || Text(Cell(sheet,"C14"),strings)!="شرح کالا و خدمات")
            throw new InvalidDataException("The 2128 template layout has changed.");
        if(sheet.Descendants(S+"f").Any(f=>f.Value.Contains('!')))
            throw new InvalidDataException("Unsupported template external formulas; review mapping first.");
        var drawingId=(string)sheet.Root!.Element(S+"drawing")!.Attribute(R+"id")!;
        var drawingPart=RelTarget(source,sheets["2128"],drawingId);
        var drawing=Load(source,drawingPart);
        if(source.GetEntry(Relationships(drawingPart)) is not null) throw new InvalidDataException("Related drawing objects require a reviewed template mapping.");
        sheet.Root.Element(S+"drawing")!.SetAttributeValue(R+"id",drawingRelId);
        var delta=invoice.Items.Count-5; var total=16+invoice.Items.Count;
        var data=sheet.Root.Element(S+"sheetData")!;
        var itemStyle=new XElement(Row(sheet,16));
        var merges=sheet.Root.Element(S+"mergeCells")!;
        foreach(var merge in merges.Elements().ToList())
        {
            var address=(string)merge.Attribute("ref")!; var row=RowNumber(address.Split(':')[0]);
            if(row>=16 && row<=20) merge.Remove();
            else if(row>=21) merge.SetAttributeValue("ref",ShiftRange(address,delta));
        }
        foreach(var row in data.Elements().ToList())
        {
            var index=(int)row.Attribute("r")!;
            if(index>=16 && index<=20) row.Remove();
            else if(index>=21) ShiftRow(row,delta);
        }
        var footer=data.Elements().First(row=>(int)row.Attribute("r")!>=total);
        for(var i=0;i<invoice.Items.Count;i++)
        {
            var row=new XElement(itemStyle); ShiftRow(row,i);
            foreach(var cell in row.Elements(S+"c")) {cell.RemoveNodes(); cell.Attribute("t")?.Remove();}
            footer.AddBeforeSelf(row);
            merges.Add(new XElement(S+"mergeCell",new XAttribute("ref",$"C{16+i}:E{16+i}")),new XElement(S+"mergeCell",new XAttribute("ref",$"F{16+i}:G{16+i}")));
        }
        merges.SetAttributeValue("count",merges.Elements().Count());
        sheet.Root.Element(S+"dimension")!.SetAttributeValue("ref",$"A1:Q{48+delta}");
        foreach(var view in sheet.Descendants(S+"sheetView")) view.Attribute("tabSelected")?.Remove();
        // Replace template data using historical snapshots only, never current master records.
        var seller=JsonSerializer.Deserialize<CompanySettings>(invoice.CompanySnapshotJson) ?? throw new InvalidDataException("Seller snapshot missing.");
        if(string.IsNullOrWhiteSpace(seller.CompanyName)) throw new DataValidationException("نام فروشنده در تصویر تاریخی فاکتور ثبت نشده است.");
        InvoiceNumberValue(sheet,"N2",invoice.InvoiceNumber!); Value(sheet,"N3",InvoiceDates.ToPersian(invoice.Date));
        Value(sheet,"C5",seller.CompanyName); Value(sheet,"J5",Identifiers(seller.EconomicNumber,seller.NationalIdentifier));
        Value(sheet,"C6",seller.Province); Value(sheet,"G6",seller.City); Value(sheet,"J6",seller.PostalCode); Value(sheet,"N6",seller.City);
        Value(sheet,"C7",seller.Address); Value(sheet,"L7",seller.Phone);
        var buyer=invoice.Customer;
        Value(sheet,"A9",buyer.PersonType=="Natural" ? "نام شخص حقیقی :" : "نام خریدار :");
        Value(sheet,"C9",buyer.Name); Value(sheet,"J9",Identifiers(buyer.EconomicNumber,buyer.NationalIdentifier));
        Value(sheet,"C10",buyer.Province); Value(sheet,"G10",buyer.County); Value(sheet,"J10",buyer.PostalCode); Value(sheet,"N10",buyer.City);
        Value(sheet,"C11",buyer.Address); Value(sheet,"L11",buyer.Phone);
        Value(sheet,"H5","شماره اقتصادی / شناسه ملی:"); Value(sheet,"H9","شماره اقتصادی / شناسه ملی:");
        Value(sheet,"P16",invoice.TaxBasisPoints/10000m);
        for(var i=0;i<invoice.Items.Count;i++)
        {
            var row=16+i; var item=invoice.Items[i]; var amount=item.StoredAmounts!;
            if(matchPrint)
            {
                if(InvoiceCalculator.Calculate(item,invoice.TaxBasisPoints)!=amount)
                    throw new DataValidationException("مبالغ ذخیره‌شده با قواعد فرمول Excel سازگار نیستند؛ خروجی ساخته نشد.");
                // Excel keeps 15 significant decimal digits. Reject unsafe initial intermediates
                // rather than publish cached values that would change on recalculation.
                foreach(var value in new[]{item.QuantityMicros/1000000m*item.UnitPriceRials,amount.Net*(decimal)invoice.TaxBasisPoints/10000m})
                    if(value.ToString("0.############################",CultureInfo.InvariantCulture).Replace(".","",StringComparison.Ordinal).TrimStart('0').Length>15)
                        throw new DataValidationException("دقت مبلغ برای محاسبهٔ مطمئن در Excel کافی نیست؛ خروجی ساخته نشد.");
            }
            Value(sheet,$"A{row}",i+1); Value(sheet,$"B{row}",item.ProductCode); Value(sheet,$"C{row}",item.ProductName);
            Value(sheet,$"F{row}",item.QuantityMicros/1000000m); Value(sheet,$"H{row}",item.Unit); Value(sheet,$"I{row}",item.UnitPriceRials);
            // Issued rounded gross/tax are authoritative. Excel's binary multiplication and
            // invoice-level VAT must never replace the application's historical per-line rounding.
            // Normalize binary arithmetic at the supported six quantity/four tax decimal
            // places before whole-rial ROUND (Excel's midpoint rule is AwayFromZero).
            Value(sheet,$"J{row}",amount.Gross,matchPrint?$"ROUND(ROUND(F{row}*I{row},6),0)":null); Value(sheet,$"K{row}",item.DiscountRials);
            Value(sheet,$"L{row}",amount.Net,$"J{row}-K{row}"); Value(sheet,$"M{row}",amount.Tax,matchPrint?$"ROUND(ROUND(L{row}*$P$16,4),0)":null);
            Value(sheet,$"N{row}",amount.Final,$"L{row}+M{row}");
            Wrap(sheet,styles,$"C{row}",Math.Max(24,TextLines(item.ProductName,20)*18));
            Wrap(sheet,styles,$"B{row}",Math.Max(24,TextLines(item.ProductCode,7)*18));
            if(item.QuantityMicros%1000000!=0) QuantityFormat(sheet,styles,$"F{row}");
        }
        var totals=invoice.Totals;
        Value(sheet,$"C{total}",PersianNumberWords.ToRials(totals.Final));
        foreach(var (col,value) in new (string,long)[] {("J",totals.Gross),("K",totals.Discount),("L",totals.Net),("M",totals.Tax),("N",totals.Final)})
            Value(sheet,$"{col}{total}",value,$"SUM({col}16:{col}{total-1})");
        var notes=string.Join("\n",new[]{invoice.Description,invoice.ContractNumber.Length==0 ? "" : "قرارداد: "+invoice.ContractNumber,invoice.Notes}.Where(x=>x.Length>0));
        Value(sheet,$"J{total+1}","توضیحات: "+notes);
        using var sellerJson=JsonDocument.Parse(invoice.CompanySnapshotJson);
        var legacyAccount=sellerJson.RootElement.TryGetProperty("BankAccountNumber",out var account) && account.ValueKind==JsonValueKind.String ? account.GetString() : "";
        var bank=string.Join("  ",new[]{seller.BankName,seller.BankInformation,legacyAccount,seller.IBAN,seller.CardNumber}.Where(x=>!string.IsNullOrEmpty(x)).Distinct());
        var bankText=bank.Length>0 ? $"اطلاعات پرداخت {seller.CompanyName}: {bank}" : "";
        Value(sheet,$"A{total+3}",bankText);
        Wrap(sheet,styles,$"J{total+1}",Math.Max(26.25m,TextLines("توضیحات: "+notes,35)*18));
        Wrap(sheet,styles,$"A{total+3}",Math.Max(24,TextLines(bankText,100)*18));
        Wrap(sheet,styles,$"C{total}",Math.Max(24.75m,TextLines(PersianNumberWords.ToRials(totals.Final),50)*18));
        foreach(var (address,width,minimum) in new[]{("C5",30m,40m),("J5",35m,40m),("C7",70m,36m),("C9",30m,40m),("J9",35m,40m),("C11",70m,36m),("H5",20m,40m),("H9",20m,40m)})
            Wrap(sheet,styles,address,Math.Max(minimum,TextLines(Text(Cell(sheet,address),strings),width)*18));
        UpdateSaleShapes(drawing,delta,invoice.SaleType);
        // Keep the original calculation legend truthful for issued snapshot amounts.
        Value(sheet,"J15","مبلغ ثبت‌شده"); Value(sheet,"M15","مالیات ثبت‌شده هر ردیف");
        if(matchPrint)InvoiceExcelAppearance.Apply(sheet,styles,drawing,invoice,seller,total);
        InvoicePrintLayout.Configure(sheet,styles,total,matchPrint);
        return (sheet,drawing,total);
    }
    internal static decimal TextLines(string text,decimal width) => text.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n').Split('\n').Sum(line=>Math.Max(1,Math.Ceiling(line.Length/width)));
    private static void QuantityFormat(XDocument sheet,XDocument styles,string address)
    {
        var formats=styles.Root!.Element(S+"numFmts");
        if(formats is null) {formats=new XElement(S+"numFmts",new XAttribute("count",0)); styles.Root.AddFirst(formats);}
        var numberFormat=formats.Elements().FirstOrDefault(x=>(string?)x.Attribute("formatCode")=="#,##0.######");
        if(numberFormat is null)
        {
            var id=Math.Max(164,formats.Elements().Select(x=>(int)x.Attribute("numFmtId")!).DefaultIfEmpty(163).Max()+1);
            numberFormat=new XElement(S+"numFmt",new XAttribute("numFmtId",id),new XAttribute("formatCode","#,##0.######"));
            formats.Add(numberFormat); formats.SetAttributeValue("count",formats.Elements().Count());
        }
        var cell=Cell(sheet,address); var xfs=styles.Root.Element(S+"cellXfs")!;
        var xf=new XElement(xfs.Elements().ElementAt((int?)cell.Attribute("s") ?? 0)); xf.SetAttributeValue("numFmtId",numberFormat.Attribute("numFmtId")!.Value); xf.SetAttributeValue("applyNumberFormat",1);
        var index=xfs.Elements().Count(); xfs.Add(xf); xfs.SetAttributeValue("count",index+1); cell.SetAttributeValue("s",index);
    }
    private static string Identifiers(string? economic,string? national) => string.Join(" / ",new[]{!string.IsNullOrEmpty(economic)?"اقتصادی: "+economic:"",!string.IsNullOrEmpty(national)?"ملی: "+national:""}.Where(x=>x.Length>0));
    internal static int RowNumber(string address) => int.Parse(new string(address.Where(char.IsDigit).ToArray()),CultureInfo.InvariantCulture);
    internal static void ShiftRow(XElement row,int delta)
    {
        row.SetAttributeValue("r",(int)row.Attribute("r")!+delta);
        foreach(var cell in row.Elements(S+"c"))
        {
            var address=(string)cell.Attribute("r")!; cell.SetAttributeValue("r",new string(address.TakeWhile(char.IsLetter).ToArray())+(RowNumber(address)+delta));
        }
    }
    private static string ShiftRange(string range,int delta) => string.Join(":",range.Split(':').Select(address=>new string(address.TakeWhile(char.IsLetter).ToArray())+(RowNumber(address)+delta)));
    internal static void Wrap(XDocument sheet,XDocument styles,string address,decimal height)
    {
        if(height>409) throw new DataValidationException("متن فاکتور برای چیدمان فعلی Excel بیش از حد طولانی است؛ خروجی ساخته نشد.");
        var cell=Cell(sheet,address); var formats=styles.Root!.Element(S+"cellXfs")!;
        var format=new XElement(formats.Elements().ElementAt((int?)cell.Attribute("s") ?? 0));
        var align=format.Element(S+"alignment"); if(align is null) {align=new XElement(S+"alignment"); format.Add(align);}
        align.SetAttributeValue("wrapText",1); format.SetAttributeValue("applyAlignment",1);
        var index=formats.Elements().Count(); formats.Add(format); formats.SetAttributeValue("count",index+1); cell.SetAttributeValue("s",index);
        var row=Row(sheet,RowNumber(address));
        row.SetAttributeValue("ht",Math.Max((decimal?)row.Attribute("ht") ?? 18,height).ToString(CultureInfo.InvariantCulture)); row.SetAttributeValue("customHeight",1);
    }
    private static void UpdateSaleShapes(XDocument drawing,int delta,SaleType saleType)
    {
        XNamespace x="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        XNamespace a="http://schemas.openxmlformats.org/drawingml/2006/main";
        var anchors=drawing.Root!.Elements(x+"twoCellAnchor").ToArray();
        if(anchors.Length!=2) throw new InvalidDataException("Expected two sale-type rectangles.");
        for(var i=0;i<anchors.Length;i++)
        {
            var anchor=anchors[i];
            foreach(var row in anchor.Descendants(x+"row")) row.Value=((int)row+delta).ToString(CultureInfo.InvariantCulture);
            var properties=anchor.Element(x+"sp")!.Element(x+"spPr")!;
            properties.Elements().Where(e=>e.Name==a+"solidFill" || e.Name==a+"noFill").Remove();
            var fill=i==(saleType==SaleType.Cash?0:1) ? new XElement(a+"solidFill",new XElement(a+"schemeClr",new XAttribute("val","tx1"))) : new XElement(a+"noFill");
            var line=properties.Element(a+"ln"); if(line is null) properties.Add(fill); else line.AddBeforeSelf(fill);
            foreach(var creation in anchor.Descendants().Where(e=>e.Name.LocalName=="creationId")) creation.SetAttributeValue("id","{"+Guid.NewGuid().ToString().ToUpperInvariant()+"}");
        }
    }
}
