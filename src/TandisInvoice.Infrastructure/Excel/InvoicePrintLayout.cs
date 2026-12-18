using System.Globalization;
using System.Xml.Linq;
using TandisInvoice.Core;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

internal static class InvoicePrintLayout
{
    internal const decimal MinimumFitScale=2m/3m;
    internal static void Configure(XDocument sheet,XDocument styles,int totalRow,bool matchPrint=false)
    {
        var lastRow=totalRow+3;
        // Keep the template fonts, borders and merges; make only data columns wide enough.
        SetWidth(sheet,"B",Math.Max(Width(sheet,2),10m));
        for(var row=16;row<totalRow;row++)
        {
            var address=$"B{row}"; var cell=Cell(sheet,address);
            var code=Text(cell,[]);
            var font=FontSize(styles,cell);
            var characters=Math.Max(1,decimal.Floor((Width(sheet,2)-2)*11/font));
            InvoiceSheetBuilder.Wrap(sheet,styles,address,Math.Max(24,InvoiceSheetBuilder.TextLines(code,characters)*font*1.5m));
            ChangeAlignment(styles,cell,alignment=> {
                alignment.SetAttributeValue("shrinkToFit",0); alignment.SetAttributeValue("readingOrder",1);
                alignment.SetAttributeValue("horizontal","center"); alignment.SetAttributeValue("vertical","center");
            });
        }
        foreach(var column in new[]{"I","J","K","L","M","N"})
        {
            var required=column=="K" ? 12m : Width(sheet,column[0]-'A'+1);
            for(var row=16;row<=totalRow;row++)
            {
                var cell=Cell(sheet,$"{column}{row}"); var value=cell.Element(S+"v")?.Value;
                if(!decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out var amount)) continue;
                var length=amount.ToString("#,##0",CultureInfo.InvariantCulture).Length;
                required=Math.Max(required,decimal.Ceiling(length*FontSize(styles,cell)/11m+2));
                // Never hide a whole-rial amount with scientific notation, wrapping or shrink-to-fit.
                ChangeAlignment(styles,cell,alignment=> {alignment.SetAttributeValue("wrapText",0); alignment.SetAttributeValue("shrinkToFit",0);});
            }
            SetWidth(sheet,column,required);
        }
        var root=sheet.Root!;
        var properties=root.Element(S+"sheetPr");
        if(properties is null) {properties=new XElement(S+"sheetPr"); root.AddFirst(properties);}
        var setupProperties=properties.Element(S+"pageSetUpPr");
        if(setupProperties is null) {setupProperties=new XElement(S+"pageSetUpPr"); properties.Add(setupProperties);}
        setupProperties.SetAttributeValue("fitToPage",1); setupProperties.SetAttributeValue("autoPageBreaks",0);
        root.Elements().Where(e=>e.Name==S+"rowBreaks" || e.Name==S+"colBreaks" || e.Name==S+"pageSetup" || e.Name==S+"printOptions").Remove();
        var margins=root.Element(S+"pageMargins") ?? throw new InvalidDataException("Template margins missing.");
        foreach(var key in new[]{"left","right","top","bottom"}) margins.SetAttributeValue(key,"0.25");
        if(matchPrint)
        {
            margins.SetAttributeValue("left",(64m/96).ToString(CultureInfo.InvariantCulture));
            margins.SetAttributeValue("top",(32m/96).ToString(CultureInfo.InvariantCulture));
        }
        margins.SetAttributeValue("header","0.1"); margins.SetAttributeValue("footer","0.1");
        margins.AddBeforeSelf(new XElement(S+"printOptions",new XAttribute("horizontalCentered",1),new XAttribute("gridLines",0),new XAttribute("headings",0)));
        // fitToPage enables fit mode; omit percentage scale to avoid competing zoom settings.
        // There is no binary printerSettings part. Excel 2016 needs usePrinterDefaults=true
        // to initialize that device state while honoring the explicit paper/orientation values.
        margins.AddAfterSelf(new XElement(S+"pageSetup",new XAttribute("paperSize",9),new XAttribute("orientation","landscape"),new XAttribute("fitToWidth",1),new XAttribute("fitToHeight",1),new XAttribute("usePrinterDefaults",1),new XAttribute("horizontalDpi",600),new XAttribute("verticalDpi",600),new XAttribute("copies",1)));
        if(matchPrint)ConfigurePages(sheet,styles,totalRow);
        else EnsureReadable(sheet,lastRow);
    }
    internal static void ConfigurePages(XDocument sheet,XDocument styles,int total)
    {
        var root=sheet.Root!;var margins=root.Element(S+"pageMargins")!;
        root.Element(S+"rowBreaks")?.Remove();
        var availableWidth=297m/25.4m*72-((decimal)margins.Attribute("left")!+(decimal)margins.Attribute("right")!)*72;
        var availableHeight=210m/25.4m*72-((decimal)margins.Attribute("top")!+(decimal)margins.Attribute("bottom")!)*72-2;
        decimal Points(int column)=>decimal.Ceiling(Width(sheet,column)*7+5)*.75m;
        var original=Enumerable.Range(1,14).Select(c=>Width(sheet,c)).ToArray();
        var width=Enumerable.Range(1,14).Sum(Points);var factor=1m;
        if(width>availableWidth-1)
        {
            factor=(availableWidth-1-14*5*.75m)/(width-14*5*.75m);
            do
            {
                if(factor<.9m)throw new DataValidationException("عرض فاکتور با کاهش محدود ستون‌ها در A4 جا نمی‌شود؛ خروجی ناقص ساخته نشد.");
                for(var c=1;c<=14;c++)SetWidth(sheet,((char)('A'+c-1)).ToString(),original[c-1]*factor);
                if(Enumerable.Range(1,14).Sum(Points)<=availableWidth-1)break;
                factor-=.001m;
            }while(true);
        }
        // Keep the existing unwrapped monetary values readable after proportional fitting.
        for(var r=16;r<=total;r++)foreach(var c in new[]{'I','J','K','L','M','N'})
        {
            var cell=Cell(sheet,$"{c}{r}");
            if(!decimal.TryParse(cell.Element(S+"v")?.Value,NumberStyles.Number,CultureInfo.InvariantCulture,out var value))continue;
            var needed=value.ToString("#,##0",CultureInfo.InvariantCulture).Length*FontSize(styles,cell)/11m+1;
            if(Width(sheet,c-'A'+1)<needed)throw new DataValidationException("مبلغ در عرض خوانای A4 جا نمی‌شود؛ ستون یا قلم به اجبار کوچک نشد.");
        }
        var measuredRows=FitPartyRows(sheet,styles);
        // Retain conservative wrapping except where the installed font proves a single line fits.
        for(var r=1;r<=total+3;r++)foreach(var cell in Row(sheet,r).Elements(S+"c").ToArray())
        {
            if(measuredRows.Contains(r))continue;
            if((string?)cell.Attribute("t")!="inlineStr")continue;
            var text=Text(cell,[]);if(text.Length==0)continue;
            var address=(string)cell.Attribute("r")!;
            var merge=root.Element(S+"mergeCells")!.Elements().Select(m=>(string)m.Attribute("ref")!).FirstOrDefault(m=>m.Split(':')[0]==address);
            var end=merge?.Split(':')[1]??address;
            if(InvoiceSheetBuilder.RowNumber(end)!=r)continue; // The title spans its unchanged two-row header.
            var first=address[0]-'A'+1;var last=end[0]-'A'+1;
            var size=FontSize(styles,cell);var capacity=Math.Max(1,Enumerable.Range(first,last-first+1).Sum(c=>Width(sheet,c))*11/size-2);
            // Rich-text labels may be larger than their address value.
            size=Math.Max(size,cell.Descendants(S+"sz").Select(s=>(decimal)s.Attribute("val")!).DefaultIfEmpty(size).Max());
            var lines=InvoiceSheetBuilder.TextLines(text,capacity);
            // Existing single-line header/legend heights are approved. Only additional
            // wrapped lines require growth; nominal line metrics must not inflate them.
            if(lines>1)InvoiceSheetBuilder.Wrap(sheet,styles,address,lines*size*1.25m);
        }
        decimal Height(int first,int last)=>Enumerable.Range(first,last-first+1).Sum(r=>(decimal?)Row(sheet,r).Attribute("ht")??18m);
        var body=availableHeight-Height(1,15);var footer=Height(total,total+3);
        if(body<=0 || footer>body)throw new DataValidationException("سربرگ یا بخش پایانی فاکتور در یک صفحهٔ A4 خوانا جا نمی‌شود؛ خروجی ناقص ساخته نشد.");
        var count=total-16;var preferred=count switch {6=>4,7=>4,8=>5,9=>5,10=>7,_=>count>10?6:0};
        var finalGroup=count>10?(count-1)/6*6:preferred;
        var breaks=new SortedSet<int>();var used=0m;
        for(var i=0;i<count;i++)
        {
            var r=16+i;var height=Height(r,r);
            if(height>body)throw new DataValidationException("یک ردیف کالا با حفظ خوانایی در صفحهٔ A4 جا نمی‌شود؛ متن بریده نشد.");
            if(i>0 && (i==preferred || count>10 && i%6==0)){breaks.Add(r-1);used=0;}
            var limit=i>=finalGroup && height<=body-footer?body-footer:body;
            if(used>0 && used+height>limit){breaks.Add(r-1);used=0;}
            used+=height;
        }
        if(used+footer>body)breaks.Add(total-1);
        // Balance only after breaks are fixed. Leave six additional points for printer
        // rounding and cap ordinary row expansion at the PDF's 90-DIP/67.5pt maximum.
        var starts=new[]{16}.Concat(breaks.Select(b=>b+1)).ToArray();
        var ends=breaks.Concat([total+3]).ToArray();
        for(var p=0;p<starts.Length;p++)
        {
            var last=Math.Min(total-1,ends[p]);var countOnPage=last-starts[p]+1;if(countOnPage<=0)continue;
            var remaining=body-(ends[p]>=total?footer:0)-Height(starts[p],last)-6;
            var extra=Math.Max(0,decimal.Floor(remaining/countOnPage/1.5m)*1.5m);
            for(var r=starts[p];r<=last;r++)
            {
                var current=Height(r,r);Row(sheet,r).SetAttributeValue("ht",Math.Max(current,Math.Min(67.5m,current+extra)).ToString(CultureInfo.InvariantCulture));
            }
        }
        var setup=root.Element(S+"pageSetup")!;
        setup.Attribute("fitToWidth")?.Remove();setup.Attribute("fitToHeight")?.Remove();setup.SetAttributeValue("scale",100);
        root.Element(S+"sheetPr")!.Element(S+"pageSetUpPr")!.SetAttributeValue("fitToPage",0);
        if(breaks.Count>0)
        {
            var rows=new XElement(S+"rowBreaks",new XAttribute("count",breaks.Count),new XAttribute("manualBreakCount",breaks.Count),
                breaks.Select(id=>new XElement(S+"brk",new XAttribute("id",id),new XAttribute("min",0),new XAttribute("max",16383),new XAttribute("man",1))));
            var following=root.Elements().FirstOrDefault(e=>e.Name==S+"colBreaks" || e.Name==S+"drawing" || e.Name==S+"legacyDrawing" || e.Name==S+"extLst");
            if(following is null)root.Add(rows);else following.AddBeforeSelf(rows);
        }
    }
    internal static HashSet<int> FitPartyRows(XDocument sheet,XDocument styles)
    {
        using var metrics=new InvoicePartyTextMetrics();var fitted=new HashSet<int>();
        var xfs=styles.Root!.Element(S+"cellXfs")!;var fonts=styles.Root.Element(S+"fonts")!;
        foreach(var row in new[]{5,6,7,9,10,11})
        {
            var fits=true;var measuredHeight=0m;
            foreach(var cell in Row(sheet,row).Elements(S+"c").Where(c=>c.Element(S+"is") is not null && Text(c,[]).Length>0))
            {
                var address=(string)cell.Attribute("r")!;
                var merge=sheet.Root!.Element(S+"mergeCells")!.Elements().Select(m=>(string)m.Attribute("ref")!).Single(m=>m.Split(':')[0]==address);
                var first=address[0]-'A'+1;var last=merge.Split(':')[1][0]-'A'+1;
                // Round inward for text fitting (the page-width guard rounds outward).
                var available=Enumerable.Range(first,last-first+1).Sum(c=>decimal.Floor(Width(sheet,c)*7+5)*.75m)-(address=="A7"?24:12);
                var runs=cell.Descendants(S+"r").ToArray();
                (decimal Width,decimal Height)? Measure()
                {
                    var width=0m;var height=0m;
                    foreach(var run in runs)
                    {
                        var props=run.Element(S+"rPr")!;var bold=props.Element(S+"b") is { } b && (string?)b.Attribute("val")!="0";
                        var m=metrics.Measure(string.Concat(run.Descendants(S+"t").Select(t=>t.Value)),(decimal)props.Element(S+"sz")!.Attribute("val")!,bold);
                        if(m is null)return null;width+=m.Value.Width;height=Math.Max(height,m.Value.Height);
                    }
                    return (width,height);
                }
                var result=Measure();
                if(address=="A7" && runs.Length==2 && result is not null && result.Value.Width>available)
                {
                    var sz=runs[1].Element(S+"rPr")!.Element(S+"sz")!;var original=(decimal)sz.Attribute("val")!;
                    // Excel print preview still wrapped the normal address at 9pt.
                    // Change only its value run to 8pt; keep wrapping if even 8pt cannot fit.
                    for(var size=Math.Min(original-.5m,8m);size>=8;size-=.5m)
                    {
                        sz.SetAttributeValue("val",size);result=Measure();if(result is not null && result.Value.Width<=available)break;
                    }
                    if(result is null || result.Value.Width>available){sz.SetAttributeValue("val",original);result=Measure();}
                    else
                    {
                        var xf=xfs.Elements().ElementAt((int)cell.Attribute("s")!);var font=new XElement(fonts.Elements().ElementAt((int)xf.Attribute("fontId")!));font.Element(S+"sz")!.SetAttributeValue("val",sz.Attribute("val")!.Value);
                        xf.SetAttributeValue("fontId",fonts.Elements().Count());fonts.Add(font);fonts.SetAttributeValue("count",fonts.Elements().Count());
                    }
                }
                if(result is null || result.Value.Width>available){fits=false;break;}
                measuredHeight=Math.Max(measuredHeight,result.Value.Height);
            }
            if(fits)
            {
                var current=(decimal)Row(sheet,row).Attribute("ht")!;
                Row(sheet,row).SetAttributeValue("ht",Math.Min(current,Math.Max(16.5m,decimal.Ceiling(measuredHeight+2))).ToString(CultureInfo.InvariantCulture));fitted.Add(row);
            }
        }
        return fitted;
    }
    internal static void SetPrintArea(XDocument workbook,string invoiceNumber,int sheetIndex,int lastRow)
    {
        var root=workbook.Root!; var names=root.Element(S+"definedNames");
        if(names is null)
        {
            names=new XElement(S+"definedNames");
            var next=root.Elements().FirstOrDefault(e=>e.Name==S+"calcPr" || e.Name==S+"oleSize" || e.Name==S+"customWorkbookViews" || e.Name==S+"pivotCaches" || e.Name==S+"extLst");
            if(next is null) root.Add(names); else next.AddBeforeSelf(names);
        }
        names.Elements(S+"definedName").Where(e=>(string?)e.Attribute("name")=="_xlnm.Print_Area" && (int?)e.Attribute("localSheetId")==sheetIndex).Remove();
        names.Add(new XElement(S+"definedName",new XAttribute("name","_xlnm.Print_Area"),new XAttribute("localSheetId",sheetIndex),$"'{invoiceNumber.Replace("'","''",StringComparison.Ordinal)}'!$A$1:$N${lastRow}"));
    }
    private static void EnsureReadable(XDocument sheet,int lastRow)
    {
        // Conservative A4 landscape fit estimate in points. Never force hundreds of rows
        // onto one page at Excel's 10% minimum. Template body/code fonts are 14/12 pt.
        var width=Enumerable.Range(1,14).Sum(column=>decimal.Ceiling(Width(sheet,column)*7+5)*0.75m);
        var height=sheet.Root!.Element(S+"sheetData")!.Elements(S+"row").Where(row=>(int)row.Attribute("r")!<=lastRow)
            .Sum(row=>(decimal?)row.Attribute("ht") ?? 18m);
        var margins=sheet.Root!.Element(S+"pageMargins")!;
        var horizontal=((decimal)margins.Attribute("left")!+(decimal)margins.Attribute("right")!)*72;
        var vertical=((decimal)margins.Attribute("top")!+(decimal)margins.Attribute("bottom")!)*72;
        var fit=Math.Min(1,Math.Min((297m/25.4m*72-horizontal)/width,(210m/25.4m*72-vertical)/height));
        if(fit<MinimumFitScale)
            throw new DataValidationException("این فاکتور با حفظ خوانایی در یک برگ A4 افقی جا نمی‌شود. چاپ چندبرگی یا کاغذ بزرگ‌تر لازم است؛ خروجی تک‌برگی ساخته نشد.");
    }
    private static decimal FontSize(XDocument styles,XElement cell)
    {
        var format=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int?)cell.Attribute("s") ?? 0);
        var font=styles.Root.Element(S+"fonts")!.Elements().ElementAt((int?)format.Attribute("fontId") ?? 0);
        return (decimal?)font.Element(S+"sz")!.Attribute("val") ?? 11;
    }
    private static decimal Width(XDocument sheet,int column) => (decimal)sheet.Root!.Element(S+"cols")!.Elements(S+"col")
        .Single(c=>(int)c.Attribute("min")!<=column && (int)c.Attribute("max")!>=column).Attribute("width")!;
    private static void SetWidth(XDocument sheet,string column,decimal width)
    {
        var number=column[0]-'A'+1;
        var definition=sheet.Root!.Element(S+"cols")!.Elements(S+"col").Single(c=>(int)c.Attribute("min")! == number && (int)c.Attribute("max")! == number);
        definition.SetAttributeValue("width",decimal.Round(width,3,MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)); definition.SetAttributeValue("customWidth",1);
    }
    private static void ChangeAlignment(XDocument styles,XElement cell,Action<XElement> change)
    {
        var formats=styles.Root!.Element(S+"cellXfs")!; var format=new XElement(formats.Elements().ElementAt((int?)cell.Attribute("s") ?? 0));
        var alignment=format.Element(S+"alignment"); if(alignment is null) {alignment=new XElement(S+"alignment"); format.Add(alignment);}
        change(alignment); format.SetAttributeValue("applyAlignment",1);
        var index=formats.Elements().Count(); formats.Add(format); formats.SetAttributeValue("count",index+1); cell.SetAttributeValue("s",index);
    }
}
