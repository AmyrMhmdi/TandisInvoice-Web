using System.Globalization;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

// Opt-in appearance for standalone invoices only. Legacy/synchronized workbooks keep their template.
internal static class InvoiceExcelAppearance
{
    internal static void Apply(XDocument sheet,XDocument styles,XDocument drawing,InvoiceDocument invoice,CompanySettings seller,int total)
    {
        var xfs=styles.Root!.Element(S+"cellXfs")!;var fonts=styles.Root.Element(S+"fonts")!;
        var merges=sheet.Root!.Element(S+"mergeCells")!;var fontIds=new Dictionary<(decimal,bool),int>();
        var borders=styles.Root.Element(S+"borders")!;
        int Border(bool left=false,bool right=false,bool bottom=false,bool top=false)
        {
            var border=new XElement(S+"border");
            foreach(var (edge,on) in new[]{("left",left),("right",right),("top",top),("bottom",bottom)})border.Add(new XElement(S+edge,on?new XAttribute("style","thin"):null,on?new XElement(S+"color",new XAttribute("rgb","FF000000")):null));
            var id=borders.Elements().Count();borders.Add(border);borders.SetAttributeValue("count",id+1);return id;
        }
        var noBorder=Border();
        void SetBorder(string address,int id){var xf=xfs.Elements().ElementAt((int)Cell(sheet,address).Attribute("s")!);xf.SetAttributeValue("borderId",id);xf.SetAttributeValue("applyBorder",1);}
        var fills=styles.Root.Element(S+"fills")!;var blue=fills.Elements().Count();
        fills.Add(new XElement(S+"fill",new XElement(S+"patternFill",new XAttribute("patternType","solid"),new XElement(S+"fgColor",new XAttribute("rgb","FFB4C6E7")))));fills.SetAttributeValue("count",blue+1);
        int Font(decimal size,bool bold)
        {
            if(fontIds.TryGetValue((size,bold),out var id))return id;
            id=fonts.Elements().Count();fonts.Add(new XElement(S+"font",new XElement(S+"sz",new XAttribute("val",size)),new XElement(S+"name",new XAttribute("val","B Nazanin")),bold?new XElement(S+"b"):null));fonts.SetAttributeValue("count",id+1);return fontIds[(size,bold)]=id;
        }
        void Style(string address,bool bold=true,decimal size=12,bool colored=false,string align="center")
        {
            var cell=Cell(sheet,address);var xf=new XElement(xfs.Elements().ElementAt((int?)cell.Attribute("s")??0));
            xf.SetAttributeValue("fontId",Font(size,bold));xf.SetAttributeValue("fillId",colored?blue:0);xf.SetAttributeValue("applyFont",1);xf.SetAttributeValue("applyFill",1);
            var a=xf.Element(S+"alignment");if(a is null){a=new XElement(S+"alignment");xf.Add(a);}a.SetAttributeValue("horizontal",align);a.SetAttributeValue("vertical","center");a.SetAttributeValue("readingOrder",2);a.SetAttributeValue("wrapText",1);a.SetAttributeValue("shrinkToFit",0);xf.SetAttributeValue("applyAlignment",1);
            var id=xfs.Elements().Count();xfs.Add(xf);xfs.SetAttributeValue("count",id+1);cell.SetAttributeValue("s",id);
        }
        void Height(int row,decimal height)
        {
            if(height>409)throw new DataValidationException("متن مشخصات برای چیدمان تک‌برگی Excel بیش از حد طولانی است؛ خروجی ناقص ساخته نشد.");
            Row(sheet,row).SetAttributeValue("ht",height.ToString(CultureInfo.InvariantCulture));Row(sheet,row).SetAttributeValue("customHeight",1);
        }
        void Merge(string range)=>merges.Add(new XElement(S+"mergeCell",new XAttribute("ref",range)));
        void Clear(int from,int to)
        {
            foreach(var merge in merges.Elements().Where(m=>InvoiceSheetBuilder.RowNumber(((string)m.Attribute("ref")!).Split(':')[0])>=from && InvoiceSheetBuilder.RowNumber(((string)m.Attribute("ref")!).Split(':')[0])<=to).ToArray())merge.Remove();
            for(var r=from;r<=to;r++)for(var c='A';c<='N';c++)Value(sheet,$"{c}{r}","");
        }
        // The eleven logical item columns have the same proportions as the print document.
        decimal[] weights=[40,82,176m/3,176m/3,176m/3,27,27,78,92,110,74,110,114,128];
        for(var i=0;i<14;i++)sheet.Root.Element(S+"cols")!.Elements().Single(c=>(int)c.Attribute("min")! == i+1 && (int)c.Attribute("max")! == i+1).SetAttributeValue("width",(weights[i]*.13m).ToString(CultureInfo.InvariantCulture));
        foreach(var cell in sheet.Descendants(S+"c").Where(c=>InvoiceSheetBuilder.RowNumber((string)c.Attribute("r")!)<=total+3).ToArray())Style((string)cell.Attribute("r")!);
        foreach(var view in sheet.Descendants(S+"sheetView"))view.SetAttributeValue("rightToLeft",1);
        // Keep the printable title off the one-point spacer row; retain its right-side width.
        merges.Elements().Single(m=>(string?)m.Attribute("ref")=="A1:K3").SetAttributeValue("ref","A2:K3");
        Value(sheet,"A1","");Value(sheet,"A2","صورتحساب فروش کالا و خدمات");Style("A2",size:21,align:"right");Height(1,1);Height(2,16);Height(3,18);
        Value(sheet,"M2","شماره:");Value(sheet,"M3","تاریخ:");Style("M2",false);Style("M3",false);
        foreach(var (r,label) in new[]{(4,"مشخصات فروشنده"),(8,"مشخصات خریدار"),(12,"مشخصات کالا یا خدمات مورد معامله")}){Value(sheet,$"A{r}",label);Style($"A{r}",size:15,colored:true);Height(r,18);}
        void Field(int row,string start,string end,string label,string? value,bool emptyAllowed=false,bool fitAddress=false)
        {
            var actual=!string.IsNullOrWhiteSpace(value);var text=actual?value!:emptyAllowed?"":"ثبت نشده";var address=start+row;
            Merge($"{start}{row}:{end}{row}");Style(address,false,align:"right");var cell=Cell(sheet,address);cell.RemoveNodes();cell.SetAttributeValue("t","inlineStr");
            var from=start[0]-'A';var through=end[0]-'A';var width=weights.Skip(from).Take(through-from+1).Sum()*.13m;
            var capacity=Math.Max(8,width*11/12);var caption=label+":  ";var valueSize=fitAddress?10m:12m;
            // Keep the address value readable at 10pt; exceptionally long text still wraps.
            XElement Run(string t,bool bold,decimal size)=>new(S+"r",new XElement(S+"rPr",new XElement(S+"rFont",new XAttribute("val","B Nazanin")),new XElement(S+"sz",new XAttribute("val",size)),new XElement(S+"b",new XAttribute("val",bold?1:0))),new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),t));
            cell.Add(new XElement(S+"is",Run(caption,false,12),Run(text,actual,valueSize)));
            if(fitAddress)xfs.Elements().ElementAt((int)cell.Attribute("s")!).SetAttributeValue("fontId",Font(valueSize,false));
            var needed=fitAddress && !text.Contains('\n') && !text.Contains('\r') ? Math.Ceiling((caption.Length+text.Length*valueSize/12)/capacity)*15 : InvoiceSheetBuilder.TextLines(caption+text,capacity)*15;
            Height(row,Math.Max((decimal)Row(sheet,row).Attribute("ht")!,Math.Max(16.5m,needed)));
        }
        void Party(int row,bool buyer)
        {
            Clear(row,row+2);for(var r=row;r<=row+2;r++){Height(r,16.5m);for(var c='A';c<='N';c++)SetBorder($"{c}{r}",noBorder);}
            var b=invoice.Customer;
            Field(row,"A","H",buyer?"نام شخص حقوقی / حقیقی":"نام شخص حقوقی",buyer?b.Name:seller.CompanyName);
            Field(row,"I","J","شناسه ملی",buyer?b.NationalIdentifier:seller.NationalIdentifier);Merge($"K{row}:N{row}");
            Field(row+1,"A","H","نشانی کامل استان",buyer?b.Province:seller.Province);Field(row+1,"I","J","شهر",buyer?b.City:seller.City);Merge($"K{row+1}:N{row+1}");
            Field(row+2,"A","H",buyer?"نشانی":"نشانی دفتر مرکزی",buyer?b.Address:seller.Address,fitAddress:!buyer);Field(row+2,"I","J","کد پستی",buyer?b.PostalCode:seller.PostalCode);Field(row+2,"K","N","تلفن",buyer?b.Phone:seller.Phone,buyer);
            xfs.Elements().ElementAt((int)Cell(sheet,$"K{row+2}").Attribute("s")!).Element(S+"alignment")!.SetAttributeValue("horizontal","center");
            for(var r=row;r<=row+2;r++){SetBorder($"A{r}",Border(right:true,bottom:r==row+2));SetBorder($"I{r}",Border(bottom:r==row+2));SetBorder($"K{r}",Border(left:true,bottom:r==row+2));}
        }
        Party(5,false);Party(9,true);
        Value(sheet,"H14","واحد اندازه‌گیری");Value(sheet,"I14","مبلغ واحد");
        var rate=(invoice.TaxBasisPoints/100m).ToString("0.##",CultureInfo.InvariantCulture);var persianRate=string.Concat(rate.Select(c=>char.IsAsciiDigit(c)?(char)('۰'+c-'0'):c));
        Value(sheet,"M14","جمع مالیات و عوارض "+persianRate+"٪");Value(sheet,"N14","جمع مبلغ کل بعلاوه مالیات و عوارض (ریال)");Height(13,13.5m);Height(14,40.5m);Height(15,13.5m);
        for(var c='A';c<='N';c++){Style($"{c}13",size:10.5m);Style($"{c}14",size:10.5m);}
        for(var r=16;r<total;r++)Style($"B{r}",size:10.5m);
        // Excel numeric cells cannot style only the decimal glyph. Use the same-size
        // Tahoma font only on short fractional quantities that fit the existing
        // narrow F:G field; longer values keep their approved glyph widths.
        var quantityFont=fonts.Elements().Count();fonts.Add(new XElement(S+"font",new XElement(S+"sz",new XAttribute("val",12)),new XElement(S+"name",new XAttribute("val","Tahoma")),new XElement(S+"b")));fonts.SetAttributeValue("count",quantityFont+1);
        for(var r=16;r<total;r++)if(invoice.Items[r-16].QuantityMicros%1000000!=0 && (invoice.Items[r-16].QuantityMicros/1000000m).ToString("0.######",CultureInfo.InvariantCulture).Length<=5)xfs.Elements().ElementAt((int)Cell(sheet,$"F{r}").Attribute("s")!).SetAttributeValue("fontId",quantityFont);
        Value(sheet,"A15","نحوه محاسبه بر اساس شماره ستون");Value(sheet,"J15","(6×4)");Value(sheet,"L15","(7−8)");Value(sheet,"M15","(9×"+rate+"%)");Value(sheet,"N15","(9+10)");
        for(var c='A';c<='N';c++)Style($"{c}{total}",colored:true);Value(sheet,$"A{total}","جمع کل :");
        Height(total,Math.Max(27,(decimal)Row(sheet,total).Attribute("ht")!));
        Clear(total+1,total+2);
        Merge($"A{total+1}:C{total+1}");Merge($"D{total+1}:F{total+1}");Merge($"G{total+1}:I{total+1}");Merge($"J{total+1}:N{total+1}");
        // Cell-based sale markers cannot drift over labels when column widths change.
        drawing.Root!.RemoveNodes();
        Value(sheet,$"A{total+1}","شرایط و نحوه فروش:");Value(sheet,$"D{total+1}",(invoice.SaleType==SaleType.Cash?"■":"□")+" نقدی");Value(sheet,$"G{total+1}",(invoice.SaleType==SaleType.Credit?"■":"□")+" غیر نقدی");Value(sheet,$"J{total+1}","توضیحات: "+invoice.Notes);Height(total+1,27);
        Style($"A{total+1}",align:"right");Style($"D{total+1}");Style($"G{total+1}");Style($"J{total+1}",align:"right");
        InvoiceSheetBuilder.Wrap(sheet,styles,$"J{total+1}",Math.Max(27,InvoiceSheetBuilder.TextLines("توضیحات: "+invoice.Notes,50)*15));
        Merge($"A{total+2}:I{total+2}");Merge($"J{total+2}:N{total+2}");Value(sheet,$"A{total+2}","مهر و امضای فروشنده");Value(sheet,$"J{total+2}","مهر و امضای خریدار");Height(total+2,94.5m);
        foreach(var a in new[]{$"A{total+2}",$"J{total+2}"}){Style(a,align:"right");var xf=xfs.Elements().ElementAt((int)Cell(sheet,a).Attribute("s")!);xf.Element(S+"alignment")!.SetAttributeValue("vertical","top");}
        var destinations=new List<string>();var bank=seller.BankName?.Trim()??"";var bankLabel=bank.Length==0?"":" "+(bank.StartsWith("بانک",StringComparison.Ordinal)?bank:"بانک "+bank);
        if(!string.IsNullOrWhiteSpace(seller.IBAN))destinations.Add("شماره شبا"+bankLabel+" "+seller.IBAN);
        if(!string.IsNullOrWhiteSpace(seller.CardNumber))destinations.Add("شماره کارت"+(destinations.Count==0?bankLabel:"")+" "+seller.CardNumber);
        var banking=destinations.Count>0?"لطفآ مبلغ فوق را به "+string.Join(" و ",destinations)+(string.IsNullOrWhiteSpace(seller.CompanyName)?"":" به نام "+seller.CompanyName)+" واریز نمایید .":string.Join("\n",new[]{string.IsNullOrWhiteSpace(bank)?"":"بانک: "+bank,string.IsNullOrWhiteSpace(seller.BankInformation)?"":"اطلاعات حساب: "+seller.BankInformation}.Where(s=>s.Length>0));
        Value(sheet,$"A{total+3}",banking);Height(total+3,24);InvoiceSheetBuilder.Wrap(sheet,styles,$"A{total+3}",Math.Max(24,InvoiceSheetBuilder.TextLines(banking,130)*15+6));
        // Rebuilt merges need explicit borders on every perimeter cell, not only their anchor.
        // Column A is physically rightmost in this RTL worksheet.
        void Frame(char first,char last,int firstRow,int lastRow)
        {
            for(var r=firstRow;r<=lastRow;r++)for(var c=first;c<=last;c++)
                SetBorder($"{c}{r}",Border(left:c==last,right:c==first,bottom:r==lastRow,top:r==firstRow));
            // Excel print renderers also consume merged-cell edges from the anchor style.
            // Carry only this frame's outer edges, never introduce party/terms dividers.
            foreach(var merge in merges.Elements())
            {
                var parts=((string)merge.Attribute("ref")!).Split(':');var start=parts[0];var end=parts[1];
                var top=InvoiceSheetBuilder.RowNumber(start);var bottom=InvoiceSheetBuilder.RowNumber(end);
                if(start[0]>=first && end[0]<=last && top>=firstRow && bottom<=lastRow)
                    SetBorder(start,Border(left:end[0]==last,right:start[0]==first,bottom:bottom==lastRow,top:top==firstRow));
            }
        }
        for(var r=4;r<=total+2;r++)for(var c='A';c<='N';c++)SetBorder($"{c}{r}",noBorder);
        Frame('A','N',4,4);Frame('A','N',5,7);Frame('A','N',8,8);Frame('A','N',9,11);
        for(var r=12;r<=total;r++)for(var c='A';c<='N';)
        {
            var range=merges.Elements().Select(m=>(string)m.Attribute("ref")!).FirstOrDefault(m=>m.Split(':')[0]==$"{c}{r}");
            var end=range is null?c:range.Split(':')[1][0];Frame(c,end,r,r);c=(char)(end+1);
        }
        Frame('A','I',total+1,total+1);Frame('J','N',total+1,total+1);
        Frame('A','I',total+2,total+2);Frame('J','N',total+2,total+2);
        RepairPartyEdges(sheet,styles);
        merges.SetAttributeValue("count",merges.Elements().Count());
    }
    internal static void RepairPartyEdges(XDocument sheet,XDocument styles)
    {
        var xfs=styles.Root!.Element(S+"cellXfs")!;var borders=styles.Root.Element(S+"borders")!;
        // Excel normalizes merged RTL borders in logical column order: the first
        // cell's left edge is visually right, the last cell's right edge visually left.
        // K is the K:N merge anchor; its left edge creates the marked internal fragment.
        foreach(var row in new[]{5,6,7,9,10,11})for(var c='A';c<='N';c++)
        {
            var cell=Cell(sheet,$"{c}{row}");var xf=new XElement(xfs.Elements().ElementAt((int)cell.Attribute("s")!));
            var border=new XElement(borders.Elements().ElementAt((int)xf.Attribute("borderId")!));
            foreach(var (edge,on) in new[]{("left",c=='A'),("right",c is 'K' or 'N')})
                border.Element(S+edge)!.ReplaceWith(new XElement(S+edge,on?new XAttribute("style","thin"):null,on?new XElement(S+"color",new XAttribute("rgb","FF000000")):null));
            xf.SetAttributeValue("borderId",borders.Elements().Count());xf.SetAttributeValue("applyBorder",1);borders.Add(border);borders.SetAttributeValue("count",borders.Elements().Count());
            cell.SetAttributeValue("s",xfs.Elements().Count());xfs.Add(xf);xfs.SetAttributeValue("count",xfs.Elements().Count());
        }
    }
}
