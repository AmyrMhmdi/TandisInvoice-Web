using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Globalization;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;

namespace TandisInvoice.App.Printing;

public sealed record PrintPiece(string Kind,int ItemIndex,double Offset,double Height,double FullHeight);
public sealed record InvoicePrintPage(IReadOnlyList<PrintPiece> Pieces,double UsedHeight);

// WPF device-independent units (96/in). No financial calculations or database access.
public sealed class InvoicePrintDocument
{
    public const double PaperWidth=297d/25.4*96,PaperHeight=210d/25.4*96;
    public const double LineHeight=18;
    private static Brush Frozen(byte r,byte g,byte b) {var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;}
    // 2128: theme accent 1 (#4472C4), 60% tint; A:N merges become 11 logical columns.
    private static readonly Brush Blue=Frozen(180,198,231);
    private static readonly Brush Ink=Brushes.Black;
    public static readonly Thickness DefaultMargins=new(64,32,24,24); // Binder space plus a little more physical-top clearance.
    public static readonly string[] ColumnTitles=["ردیف","کد کالا","شرح کالا و خدمات","تعداد / مقدار","واحد اندازه‌گیری","مبلغ واحد","مبلغ کل","مبلغ تخفیف","مبلغ کل پس از تخفیف","جمع مالیات و عوارض","جمع مبلغ کل بعلاوه مالیات و عوارض (ریال)"];
    // Keep the reference proportions, widening code, discount and tax to avoid ####/clipping.
    private static readonly double[] Weights=[40,82,176,54,78,92,110,74,110,114,128];
    private readonly Dictionary<(string,int),Func<FrameworkElement>> _bands=[];
    private readonly InvoiceDetailPresentation _model;
    private readonly Thickness _margin;
    private readonly double _width;
    private readonly double[] _columnWidths;
    private readonly double _bodyHeaderOffset;
    public double HeaderHeight {get;}
    public double BodyHeight {get;}
    public IReadOnlyList<InvoicePrintPage> Pages {get;}
    public FixedDocument Document {get;}
    public Thickness Margins=>_margin;
    public IReadOnlyList<string> EffectiveColumnTitles {get;}
    public static Thickness SafeMargins(Thickness requested)
    {
        if(new[]{requested.Left,requested.Top,requested.Right,requested.Bottom}.Any(v=>!double.IsFinite(v) || v<0))throw new DataValidationException("حاشیهٔ چاپ معتبر نیست.");
        return new(Math.Max(DefaultMargins.Left,requested.Left),Math.Max(DefaultMargins.Top,requested.Top),Math.Max(DefaultMargins.Right,requested.Right),Math.Max(DefaultMargins.Bottom,requested.Bottom));
    }

    public InvoicePrintDocument(InvoiceDetailPresentation model,Thickness? margins=null)
    {
        _model=model;_margin=SafeMargins(margins ?? DefaultMargins);_width=PaperWidth-_margin.Left-_margin.Right;
        var titles=ColumnTitles.ToArray();
        if(model.PrintTaxRate is { } rate)
        {
            var percentage=(rate*100).ToString("0.############################",CultureInfo.InvariantCulture);
            titles[9]+=" "+string.Concat(percentage.Select(c=>char.IsAsciiDigit(c) ? (char)('۰'+c-'0') : c))+"٪";
        }
        EffectiveColumnTitles=titles;
        if(!double.IsFinite(_width) || !double.IsFinite(_margin.Top+_margin.Bottom) || _width<850 || _margin.Left<0 || _margin.Right<0 || _margin.Top<0 || _margin.Bottom<0)throw new DataValidationException("ناحیهٔ قابل چاپ برای فاکتور A4 افقی کافی نیست؛ تنظیمات چاپگر را بررسی کنید.");
        _columnWidths=MeasureColumns();
        var measuredHeader=Header();measuredHeader.Width=_width;measuredHeader.Measure(new(_width,double.PositiveInfinity));
        measuredHeader.Arrange(new Rect(0,0,_width,measuredHeader.DesiredSize.Height));
        _bodyHeaderOffset=((Panel)measuredHeader).Children.OfType<FrameworkElement>().Single(e=>Equals(e.Tag,"SellerSection")).TranslatePoint(new Point(),measuredHeader).Y;
        HeaderHeight=Math.Ceiling(measuredHeader.DesiredSize.Height);BodyHeight=Math.Floor((PaperHeight-_margin.Top-_margin.Bottom-24-HeaderHeight)/LineHeight)*LineHeight;
        if(BodyHeight<180)throw new DataValidationException("اطلاعات تکرارشوندهٔ فروشنده یا خریدار بیش از فضای صفحه است؛ هیچ بخشی بریده یا کوچک نشده است.");
        var plan=new List<InvoicePrintPage>();var pieces=new List<PrintPiece>();double used=0;int pageItems=0;
        void Next() {if(pieces.Count>0)plan.Add(new(pieces.ToArray(),used));pieces=[];used=0;pageItems=0;}
        void Put(string kind,int index,Func<FrameworkElement> factory,bool split=false)
        {
            // Whole item rows can use a 6-DIP grid (24-DIP dense rows still contain an
            // 18-DIP text line plus padding). Oversized continuations keep the existing line grid.
            _bands[(kind,index)]=factory;var height=Height(factory(),kind=="item" ? 6 : LineHeight);double offset=0;
            if(height>BodyHeight)height=Height(factory());
            if(!split && height>BodyHeight)throw new DataValidationException("بخش ثابت فاکتور در صفحه جا نمی‌شود؛ چاپ ناقص انجام نشد.");
            if(height<=BodyHeight && height>BodyHeight-used)Next();
            if(height<=BodyHeight) {pieces.Add(new(kind,index,0,height,height));used+=height;return;}
            while(offset<height-.01)
            {
                var take=Math.Min(height-offset,BodyHeight-used);
                if(take<LineHeight) {Next();continue;}
                take=Math.Floor(take/LineHeight)*LineHeight;
                pieces.Add(new(kind,index,offset,take,height));used+=take;offset+=take;
                if(offset<height-.01)Next();
            }
        }
        // Keep a normal footer together; oversized notes/banking continue without truncation.
        Func<FrameworkElement> totals=Totals,signatures=Signatures;
        Func<FrameworkElement> notes=TermsAndNotes,bank=Banking;
        var anchor=Height(totals())+Height(signatures());
        if(anchor>BodyHeight-LineHeight*2)throw new DataValidationException("جمع مبالغ در صفحه جا نمی‌شود؛ چاپ ناقص انجام نشد.");
        var notesHeight=Height(notes());var bankHeight=Height(bank());
        var footerHeight=anchor+notesHeight+bankHeight;
        // Application invoices use the requested first-page allocation. Historical and
        // oversized invoices retain measured overflow and the existing six-item grouping.
        var firstPageItems=model.ExcelExportDocument is not null ? model.Items.Count switch
        {6=>4,7=>4,8=>5,9=>5,10=>7,_=>0} : 0;
        var finalGroupMinimums=new Dictionary<(int Start,int Count),double>();
        for(var i=0;i<model.Items.Count;i++)
        {
            var limit=firstPageItems>0 && i<firstPageItems ? firstPageItems : 6;
            if(pageItems==limit || firstPageItems>0 && i==firstPageItems)Next();var index=i;
            // Reserve the complete measured footer for the intended final group. Actual
            // row measurement in Put() can still advance safely when text needs more room.
            var groupCount=firstPageItems>0 ? (i<firstPageItems ? firstPageItems : model.Items.Count-firstPageItems) : Math.Min(6,model.Items.Count-i+pageItems);
            var finalGroup=firstPageItems>0 ? i>=firstPageItems : i-pageItems+groupCount==model.Items.Count;
            var available=BodyHeight-(finalGroup && footerHeight<=BodyHeight ? footerHeight : 0);
            var minimum=Math.Clamp(Math.Floor(available/groupCount/6)*6,24,90);
            if(finalGroup && footerHeight<=BodyHeight)
            {
                var group=(Start:firstPageItems>0 ? firstPageItems : i-pageItems,Count:groupCount);
                if(!finalGroupMinimums.TryGetValue(group,out minimum))
                {
                    minimum=Math.Clamp(Math.Floor(available/groupCount/6)*6,24,90);
                    var heights=Enumerable.Range(group.Start,group.Count).Select(n=>Height(Item(model.Items[n],24),6)).ToArray();
                    // A multiline row may exceed its equal share. Remove only surplus
                    // spacer height from shorter rows, never their measured content.
                    if(heights.Sum()<=available)
                        while(minimum>24 && heights.Sum(h=>Math.Max(h,minimum))>available)minimum-=6;
                    finalGroupMinimums[group]=minimum;
                }
            }
            Put("item",i,()=>Item(model.Items[index],minimum),true);pageItems++;
        }
        if(model.Items.Count==0)Put("missing-items",0,()=>Text("اقلام در سابقهٔ موجود ثبت نشده‌اند؛ اطلاعاتی ساخته نشده است."));
        if(footerHeight<=BodyHeight)
        {
            // Put() has already measured and accumulated the actual final item-row heights in `used`.
            // Keep the complete measured footer together and move it only when the remaining page area is insufficient.
            if(footerHeight>BodyHeight-used)Next();
            Put("totals",0,totals);Put("notes",0,notes);Put("signatures",0,signatures);Put("bank",0,bank);
        }
        else
        {
            // Oversized notes continue without truncation, before the final totals.
            Next();Put("notes",0,notes,true);Put("bank",0,bank,true);
            if(anchor+LineHeight>BodyHeight-used)Next();
            Put("totals",0,totals);
            Put("notes-continuation",0,()=>Text("توضیحات و اطلاعات بانکی در بخش‌های پیشین این فاکتور ادامه یافته‌اند."));
            Put("signatures",0,signatures);
        }
        Next();Pages=plan;Document=new FixedDocument();Document.DocumentPaginator.PageSize=new(PaperWidth,PaperHeight);
        for(var n=0;n<Pages.Count;n++)
        {
            var page=new FixedPage {Width=PaperWidth,Height=PaperHeight,Background=Brushes.White,Language=XmlLanguage.GetLanguage("fa-IR")};
            var header=Header();header.Width=_width;header.Height=HeaderHeight;Place(page,header,_margin.Left,_margin.Top);
            var y=_margin.Top+HeaderHeight;
            var frames=new List<(double Top,double Bottom)>();var frameTop=_margin.Top+_bodyHeaderOffset;var frameBottom=y;
            foreach(var piece in Pages[n].Pieces)
            {
                if(piece.Kind=="bank") {if(frameBottom>frameTop)frames.Add((frameTop,frameBottom));frameTop=y+piece.Height;frameBottom=frameTop;}
                else frameBottom=y+piece.Height;
                var content=_bands[(piece.Kind,piece.ItemIndex)]();content.Width=_width;content.Height=piece.FullHeight;
                var slice=new Canvas {Width=_width,Height=piece.Height,ClipToBounds=true};
                slice.Children.Add(content);Canvas.SetTop(content,-piece.Offset);
                Place(page,slice,_margin.Left,y);y+=piece.Height;
            }
            // Frame the body, with continuous right edges; title and banking remain outside.
            if(frameBottom>frameTop)frames.Add((frameTop,frameBottom));
            for(var frameIndex=0;frameIndex<frames.Count;frameIndex++)
            {
                var frame=frames[frameIndex];var height=frame.Bottom-frame.Top;const double radius=5.5;
                var outer=new RectangleGeometry(new Rect(0,0,_width,height),radius,radius);
                // Local white cutouts hide square blue fills/edges underneath;
                // do not clip the page surface or change text rasterization.
                // Include the antialias fringe only at the four corners, never
                // along shared/straight edges. Frame dimensions remain unchanged.
                var corners=new GeometryGroup();foreach(var x in new[]{0d,_width-radius})foreach(var cy in new[]{0d,height-radius})corners.Children.Add(new RectangleGeometry(new Rect(x,cy,radius+2,radius+2)));
                var cutouts=new CombinedGeometry(GeometryCombineMode.Intersect,corners,new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new Rect(0,0,_width+2,height+2)),new RectangleGeometry(new Rect(1,1,_width,height),radius,radius)));
                Place(page,new System.Windows.Shapes.Path {Name="InvoiceCornerMask"+frameIndex,Width=_width+2,Height=height+2,Data=cutouts,Fill=Brushes.White,Stretch=Stretch.None,IsHitTestVisible=false},_margin.Left-1,frame.Top-1);
                // A filled one-DIP ring gives the clip and outline identical curves;
                // underlying square cell edges cannot create a second corner stroke.
                var outline=new CombinedGeometry(GeometryCombineMode.Exclude,outer,new RectangleGeometry(new Rect(1,1,_width-2,height-2),radius-1,radius-1));
                Place(page,new System.Windows.Shapes.Path {Name=frameIndex==0 ? "InvoiceFrame" : "InvoiceFrame"+frameIndex,Width=_width,Height=height,Data=outline,Fill=Ink,Stroke=null,Stretch=Stretch.None,SnapsToDevicePixels=true,IsHitTestVisible=false},_margin.Left,frame.Top);
            }
            var pageNumber=Text($"{n+1}/{Pages.Count}");pageNumber.Width=100;pageNumber.FontSize=16;pageNumber.LineHeight=19;pageNumber.FlowDirection=FlowDirection.LeftToRight;pageNumber.TextAlignment=TextAlignment.Left;
            Place(page,pageNumber,_margin.Left,PaperHeight-_margin.Bottom-22);
            page.Measure(new(PaperWidth,PaperHeight));page.Arrange(new(0,0,PaperWidth,PaperHeight));page.UpdateLayout();
            Document.Pages.Add(new PageContent {Child=page});
        }
    }
    private static void Place(FixedPage page,UIElement element,double x,double y) {page.Children.Add(element);FixedPage.SetLeft(element,x);FixedPage.SetTop(element,y);}
    private double Height(FrameworkElement value,double quantum=LineHeight) {value.Width=_width;value.Measure(new(_width,double.PositiveInfinity));return Math.Ceiling(value.DesiredSize.Height/quantum)*quantum;}
    private static TextBlock Text(string value,bool bold=false,bool ltr=false)=>new()
    {
        Text=value,TextWrapping=TextWrapping.Wrap,FontFamily=Controls.AppTypography.PrintFamily,FontSize=Controls.AppTypography.PrintSize,FontWeight=bold ? FontWeights.Bold : FontWeights.Normal,
        FlowDirection=ltr ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,TextAlignment=ltr ? TextAlignment.Right : TextAlignment.Left,LineHeight=LineHeight,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,
        Foreground=Brushes.Black,Language=XmlLanguage.GetLanguage(ltr ? "en-US" : "fa-IR")
    };
    private FrameworkElement Header()
    {
        var stack=new StackPanel {FlowDirection=FlowDirection.RightToLeft};
        Grid.SetIsSharedSizeScope(stack,true);
        var identity=new Grid {FlowDirection=FlowDirection.LeftToRight};identity.ColumnDefinitions.Add(new() {Width=new(1,GridUnitType.Star)});identity.ColumnDefinitions.Add(new() {Width=new(3,GridUnitType.Star)});
        var title=Text("صورتحساب فروش کالا و خدمات",true);title.FontSize=28;title.TextAlignment=TextAlignment.Left;title.VerticalAlignment=VerticalAlignment.Center;title.Margin=new(8,2,8,2);title.LineHeight=32;identity.Children.Add(title);Grid.SetColumn(title,1);
        var numberDate=new StackPanel {FlowDirection=FlowDirection.LeftToRight,HorizontalAlignment=HorizontalAlignment.Left};numberDate.Children.Add(Field(_model.HeaderFields,_model.HeaderFields.Any(f=>f.Label=="شمارهٔ داخل برگه") ? "شمارهٔ داخل برگه" : "شماره"));numberDate.Children.Add(Field(_model.HeaderFields,_model.HeaderFields.Any(f=>f.Label=="تاریخ داخل برگه") ? "تاریخ داخل برگه" : "تاریخ"));
        // Redistribute the existing 36-DIP identity block, keeping the body/pagination unchanged.
        foreach(var field in numberDate.Children.OfType<TextBlock>()) {field.LineHeight=16;field.Margin=new(6,0,6,0);}
        ((TextBlock)numberDate.Children[0]).Margin=new(6,0,6,4);
        identity.Children.Add(numberDate);stack.Children.Add(identity);
        var warning=_model.PrintWarning;
        if(IsRevisionNotice(warning))warning=warning.Contains("باطل",StringComparison.Ordinal) ? "باطل‌شده" : warning.Contains("پیش‌نویس",StringComparison.Ordinal) ? "پیش‌نویس" : "";
        if(warning.Length>0)stack.Children.Add(Text(warning,true));
        var seller=Section("مشخصات فروشنده",Party(_model.SellerFields,false));seller.Tag="SellerSection";stack.Children.Add(seller);
        stack.Children.Add(Section("مشخصات خریدار",Party(_model.BuyerFields,true)));
        // Missing/conflicting historical values remain visible on the paper, not just diagnostics.
        if(_model.PrintCaution.Length>0 && !IsRevisionNotice(_model.PrintCaution))stack.Children.Add(Text(_model.PrintCaution,true));
        stack.Children.Add(Section("مشخصات کالا یا خدمات مورد معامله",new StackPanel()));
        stack.Children.Add(Table(Enumerable.Range(1,11).Select(i=>i.ToString(CultureInfo.InvariantCulture)).ToArray(),true,18));
        stack.Children.Add(Table(EffectiveColumnTitles,true,54));
        // Reference row 15, with the persisted per-line amounts explicitly authoritative.
        stack.Children.Add(Legend());return stack;
    }
    private static string Value(IReadOnlyList<DetailField> fields,string label)=>fields.FirstOrDefault(f=>f.Label==label)?.Value.Replace("در سابقهٔ موجود ثبت نشده است.","ثبت نشده",StringComparison.Ordinal) ?? "ثبت نشده";
    private static bool IsRevisionNotice(string value)=>value.Contains("اصلاح",StringComparison.Ordinal) || value.Contains("نسخه",StringComparison.Ordinal) || value.Contains("ویرایش",StringComparison.Ordinal);
    // Generated captions only: installed B Nazanin lacks the optional combining hamza
    // U+0654. Preserve every Persian letter and never strip marks from snapshot values.
    private static string PrintCaption(string label)=>label.Replace("\u0654","",StringComparison.Ordinal);
    private static TextBlock Field(IReadOnlyList<DetailField> fields,string label,string? displayLabel=null,bool valueOnlyBold=false)
    {
        var value=Value(fields,label);var field=fields.FirstOrDefault(f=>f.Label==label);
        var caption=PrintCaption(displayLabel ?? label);
        var text=Text(caption+": "+value,!valueOnlyBold);text.Margin=new(6,1,6,1);text.VerticalAlignment=VerticalAlignment.Center;
        var ltr=field?.IsLtr==true && !value.Contains("ثبت نشده",StringComparison.Ordinal);
        if(valueOnlyBold || ltr)
        {
            var actualValue=!string.IsNullOrWhiteSpace(value) && value is not ("ثبت نشده" or "تفکیک نشده در سابقه");
            text.Text="";text.Inlines.Add(new Run(caption+(valueOnlyBold ? ":  " : ": ")) {FontWeight=valueOnlyBold ? FontWeights.Normal : FontWeights.Bold});
            text.Inlines.Add(new Run(value) {FontWeight=!valueOnlyBold || actualValue ? FontWeights.Bold : FontWeights.Normal,FlowDirection=ltr ? FlowDirection.LeftToRight : FlowDirection.RightToLeft});
        }
        return text;
    }
    private FrameworkElement Party(IReadOnlyList<DetailField> fields,bool buyer)
    {
        var stack=new StackPanel();
        Grid Row()
        {
            var row=new Grid {FlowDirection=FlowDirection.RightToLeft,MinHeight=22};
            foreach(var weight in new[]{4,2,4})row.ColumnDefinitions.Add(new() {Width=new(weight,GridUnitType.Star)});
            return row;
        }
        void AddRow(Grid row,int index)
        {
            // A modest 22-DIP row pitch retains the existing text size and 2-DIP inset.
            double[] columnFractions=[.4,.2,.4];
            foreach(var element in row.Children.OfType<FrameworkElement>())
            {
                if(element is Grid)element.VerticalAlignment=VerticalAlignment.Center;
                IEnumerable<TextBlock> cells=element is TextBlock text ? [text] : ((Grid)element).Children.OfType<TextBlock>();
                foreach(var cell in cells)
                {
                    cell.LineHeight=16;cell.Margin=new(cell.Margin.Left,2,cell.Margin.Right,2);
                    cell.VerticalAlignment=VerticalAlignment.Center;
                    var column=Grid.GetColumn(element);FitPartyText(cell,(_width-2)*columnFractions[column]-cell.Margin.Left-cell.Margin.Right-2);
                    if(!buyer && index==2 && column==0 && cell.TextWrapping==TextWrapping.Wrap &&
                        new TextRange(cell.ContentStart,cell.ContentEnd).Text.IndexOfAny(['\r','\n'])<0)
                    {
                        // Fit only this address inside its original column; never move postal/phone.
                        // The available width already excludes margins: measure the content alone.
                        var inset=cell.Margin;var available=cell.MaxWidth;
                        cell.Margin=new Thickness();cell.MaxWidth=double.PositiveInfinity;
                        FitPartyText(cell,available,11);cell.Margin=inset;
                    }
                    // WPF mirrors TextAlignment under RTL; Left pins the visual leading edge
                    // (the right edge of Persian text) for every center-column field.
                    if(Grid.GetColumn(element)==1)cell.TextAlignment=TextAlignment.Left;
                }
            }
            stack.Children.Add(row);
        }
        var first=Row();
        var nameCaption=buyer ? "نام شخص حقوقی / حقیقی" : "نام شخص حقوقی";
        var name=Field(fields,"نام",nameCaption,true);if(Value(fields,"نام")=="ثبت نشده" && fields.Count==1) {name=Field(fields,fields[0].Label,valueOnlyBold:true);name.Margin=new(6,1,6,1);}first.Children.Add(name);
        var identifiers=fields.Where(f=>f.Label is "شناسهٔ ملی" or "کد ملی" or "شناسه / کد ملی").ToArray();
        if(buyer)identifiers=identifiers.Select(f=>f.Value.StartsWith("شناسهٔ تفکیک‌شده",StringComparison.Ordinal) ? f with {Value="تفکیک نشده در سابقه"} : f).ToArray();
        var id=Fields(identifiers.Length==0 ? [new("شناسه ملی","ثبت نشده")] : identifiers.Select(f=>f with {Label="شناسه ملی"}).ToArray(),1,valueOnlyBold:true);first.Children.Add(id);Grid.SetColumn(id,1);AddRow(first,0);
        DetailField[] geography=[new("نشانی کامل استان",Value(fields,"استان")),new("شهر",Value(fields,"شهر"))];
        var middle=Row();
        for(var c=0;c<geography.Length;c++) {var cell=Field(geography,geography[c].Label,valueOnlyBold:true);middle.Children.Add(cell);Grid.SetColumn(cell,c);}
        AddRow(middle,1);
        var address=Row();
        var location=Field(fields,"نشانی",buyer ? "نشانی" : "نشانی دفتر مرکزی",true);address.Children.Add(location);
        var postal=Field(fields,"کد پستی",valueOnlyBold:true);address.Children.Add(postal);Grid.SetColumn(postal,1);
        var phoneFields=buyer && Value(fields,"تلفن") is "ثبت نشده" or "" ? new DetailField[]{new("تلفن","")} : fields;
        var phone=Field(phoneFields,"تلفن",valueOnlyBold:true);phone.TextAlignment=TextAlignment.Center;phone.Margin=new(16,1,16,1);address.Children.Add(phone);Grid.SetColumn(phone,2);AddRow(address,2);
        return stack;
    }
    private static void FitPartyText(TextBlock text,double availableWidth,double minimumSize=12)
    {
        text.TextWrapping=TextWrapping.NoWrap;
        var originalSize=text.FontSize;
        text.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var fits=text.DesiredSize.Width<=availableWidth;
        if(text.DesiredSize.Width>availableWidth)
        {
            for(var size=originalSize-.5;size>=minimumSize;size-=.5)
            {
                text.FontSize=size;text.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                if(text.DesiredSize.Width<=availableWidth) {fits=true;break;}
            }
        }
        text.TextWrapping=fits ? TextWrapping.NoWrap : TextWrapping.Wrap;
        text.MaxWidth=availableWidth;
    }
    private FrameworkElement Fields(IReadOnlyList<DetailField> fields,int columns,bool partyGeography=false,bool valueOnlyBold=false)
    {
        var grid=new Grid {FlowDirection=FlowDirection.RightToLeft};
        for(var c=0;c<columns;c++)grid.ColumnDefinitions.Add(new() {Width=new(partyGeography ? (c==2 ? 4 : 3) : 1,GridUnitType.Star)});
        for(var r=0;r<(fields.Count+columns-1)/columns;r++)grid.RowDefinitions.Add(new() {Height=GridLength.Auto});
        for(var i=0;i<fields.Count;i++)
        {
            var field=fields[i];var value=field.Value.Replace("در سابقهٔ موجود ثبت نشده است.","ثبت نشده",StringComparison.Ordinal);
            var caption=PrintCaption(field.Label);var cell=valueOnlyBold ? Field(fields,field.Label,valueOnlyBold:true) : Text(caption+": "+value,true);cell.Margin=new(6,1,6,1);cell.VerticalAlignment=VerticalAlignment.Center;
            if(field.Label=="مبلغ نهایی") {cell.FontWeight=FontWeights.Bold;cell.FontSize=15;}
            // Separate LTR value runs keep identifiers/dates intact in the surrounding RTL label.
            if(!valueOnlyBold && field.IsLtr && !field.Value.Contains("ثبت نشده",StringComparison.Ordinal))
            {cell.Text="";cell.Inlines.Add(new Run(caption+": "));cell.Inlines.Add(new Run(field.Value) {FlowDirection=FlowDirection.LeftToRight});}
            grid.Children.Add(cell);Grid.SetRow(cell,i/columns);Grid.SetColumn(cell,i%columns);
        }
        return grid;
    }
    private static FrameworkElement Section(string label,FrameworkElement content)
    {
        var stack=new StackPanel();var text=Text(label,true);text.FontSize=Controls.AppTypography.PrintSize+4;text.LineHeight=24;text.Margin=new(0,1,0,1);text.TextAlignment=TextAlignment.Center;text.Background=Blue;stack.Children.Add(text);stack.Children.Add(content);
        return new Border {Child=stack,BorderBrush=Ink,BorderThickness=new(1)};
    }
    private FrameworkElement Item(DetailItem i,double minimum)=>Table([i.RowNumber,i.Code,i.Product,i.Quantity,i.Unit,i.Price,i.Gross,i.Discount,i.Net,i.Tax,i.Final],false,minimum);
    private FrameworkElement Table(IReadOnlyList<string> values,bool header,double minimum)
    {
        var grid=Columns(minimum);
        for(var c=0;c<values.Count;c++)
        {
            var display=header ? values[c] : (c==1 && (string.IsNullOrWhiteSpace(values[c]) || values[c] is "در سابقهٔ موجود ثبت نشده است." or "ثبت نشده") ? "" : c==3 ? PrintQuantity(values[c]) : c>=5 ? PrintNumber(values[c]) : values[c]).Replace("در سابقهٔ موجود ثبت نشده است.","ثبت نشده",StringComparison.Ordinal);
            var text=Text(display,true,!header && c!=2 && c!=4);
            text.TextAlignment=TextAlignment.Center;text.VerticalAlignment=VerticalAlignment.Center;
            if(header) {text.FontSize=Controls.AppTypography.PrintHeaderSize;text.TextAlignment=TextAlignment.Center;}
            else if(c==1) {text.FontSize=Controls.AppTypography.PrintHeaderSize;text.TextAlignment=TextAlignment.Center;}
            else if(c==2)FitDescription(text,_columnWidths[c]-10);
            if(!header && c==3 && display.Length<=5 && display.Contains('.') && IsNumber(display))
            {
                // Keep the exact quantity and Nazanin digits; give only the dot a clearer glyph.
                var dot=display.IndexOf('.');text.Text="";text.Inlines.Add(new Run(display[..dot]));text.Inlines.Add(new Run(".") {FontFamily=new FontFamily("Tahoma"),FontSize=Controls.AppTypography.HasNazanin ? 12.5 : Controls.AppTypography.PrintSize});text.Inlines.Add(new Run(display[(dot+1)..]));
            }
            if(!header && (c==3 || c>=5) && IsNumber(display))text.TextWrapping=TextWrapping.NoWrap;
            var edges=c==1 ? new Thickness(.5,.5,0,.5) : c==2 ? new Thickness(0,.5,.5,.5) : new Thickness(.5);
            var border=new Border {Child=text,BorderBrush=Ink,BorderThickness=edges,Padding=new(4,header ? .5 : 2,4,header ? .5 : 2),Background=Brushes.White,SnapsToDevicePixels=true};grid.Children.Add(border);Grid.SetColumn(border,c);
        }
        var divider=new System.Windows.Shapes.Rectangle {Tag="CodeDescriptionDivider",Width=1,Fill=Ink,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Stretch,SnapsToDevicePixels=true,IsHitTestVisible=false};
        grid.Children.Add(divider);Grid.SetColumn(divider,1);
        return grid;
    }
    private FrameworkElement Totals()
    {
        var grid=Columns(36);
        Cell(grid,"جمع کل :",0,2,true);
        var words=Cell(grid,_model.AmountWords,2,4,true);
        if(_model.FitAmountWordsToLine)FitAmountWords(words);
        var labels=new[]{"جمع کالاها","تخفیف","پیش از مالیات","مالیات بر ارزش افزوده","مبلغ نهایی"};
        for(var i=0;i<labels.Length;i++)Cell(grid,PrintNumber(Value(_model.Totals,labels[i])),i+6,1,true,true);
        return grid;
    }
    private void FitAmountWords(Border cell)
    {
        if(cell.Child is not TextBlock text || text.Text.Length==0)return;
        var available=_columnWidths.Skip(2).Take(4).Sum()-cell.Padding.Left-cell.Padding.Right;
        var measured=new FormattedText(text.Text,CultureInfo.GetCultureInfo("fa-IR"),FlowDirection.RightToLeft,
            new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1);
        if(measured.WidthIncludingTrailingWhitespace<=available) {text.TextWrapping=TextWrapping.NoWrap;return;}
        var size=text.FontSize*available/measured.WidthIncludingTrailingWhitespace;
        if(size>=12) {text.FontSize=size;text.TextWrapping=TextWrapping.NoWrap;}
    }
    private Grid Columns(double minimum=0)
    {
        var grid=new Grid {FlowDirection=FlowDirection.RightToLeft,MinHeight=minimum};
        foreach(var w in _columnWidths)grid.ColumnDefinitions.Add(new() {Width=new(w,GridUnitType.Star)});return grid;
    }
    private static bool IsNumber(string text)=>text.Length>0 && PersianInput.NormalizeDigits(text).All(c=>char.IsAsciiDigit(c) || c is ',' or '.' or '٬' or '٫' or '-');
    private static string PrintQuantity(string value)
    {
        var text=PersianInput.NormalizeDigits(value).Replace('٬',',').Replace('٫','.');
        return decimal.TryParse(text,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var number)
            ? number.ToString("0.############################",CultureInfo.InvariantCulture) : value;
    }
    private static void FitDescription(TextBlock text,double available)
    {
        // Categories are not immutable invoice snapshots. Never query today's catalogue
        // or guess from names: modest fitting only, otherwise keep every word wrapped.
        var measured=new FormattedText(text.Text,CultureInfo.GetCultureInfo("fa-IR"),FlowDirection.RightToLeft,
            new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1);
        if(text.Text.IndexOfAny(['\r','\n'])>=0)return;
        var fitted=text.FontSize*Math.Min(1,available/Math.Max(1,measured.WidthIncludingTrailingWhitespace));
        if(fitted<Math.Max(12,Controls.AppTypography.PrintSize-2))return;
        text.FontSize=fitted;text.TextWrapping=TextWrapping.NoWrap;
    }
    private static string PrintNumber(string value,bool rials=false)
    {
        var text=PersianInput.NormalizeDigits(value.Replace(" ریال","",StringComparison.Ordinal)).Replace('٬',',').Replace('٫','.');
        // Formatting only: original historical values and stored aggregates are never recomputed.
        return decimal.TryParse(text,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var number)
            ? number.ToString("#,##0.############################",CultureInfo.InvariantCulture)+(rials ? " ریال" : "") : value;
    }
    private double[] MeasureColumns()
    {
        var widths=Weights.Select(w=>w/Weights.Sum()*_width).ToArray();
        var rows=_model.Items.Select(i=>new[]{i.RowNumber,i.Code,i.Product,i.Quantity,i.Unit,i.Price,i.Gross,i.Discount,i.Net,i.Tax,i.Final}).ToList();
        rows.Add(["","","","","","",Value(_model.Totals,"جمع کالاها"),Value(_model.Totals,"تخفیف"),Value(_model.Totals,"پیش از مالیات"),Value(_model.Totals,"مالیات بر ارزش افزوده"),_model.FinalAmount]);
        foreach(var c in new[]{3,5,6,7,8,9,10})
        {
            var required=rows.Select(row=>c==3 ? PrintQuantity(row[c]) : PrintNumber(row[c])).Where(IsNumber).Select(text=>new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(Controls.AppTypography.PrintFamily,FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),Controls.AppTypography.PrintSize,Brushes.Black,1).WidthIncludingTrailingWhitespace+10).DefaultIfEmpty(0).Max();
            var extra=Math.Max(0,required-widths[c]);widths[c]+=extra;
            foreach(var (donor,minimum) in new[]{(2,110d),(1,72d),(4,56d),(0,28d)})
            {var take=Math.Min(extra,Math.Max(0,widths[donor]-minimum));widths[donor]-=take;extra-=take;}
            if(extra>.01)throw new DataValidationException("مبالغ یا تعداد برای عرض خوانای A4 افقی بیش از حد بلند هستند؛ چاپ ناقص یا کوچک‌شده انجام نشد.");
        }
        return widths;
    }
    private static Border Cell(Grid grid,string value,int column,int span=1,bool blue=false,bool ltr=false,bool rightTop=false)
    {
        // Left is the leading edge in this mirrored RTL text layout (physical right).
        var text=Text(value,true,ltr);text.TextAlignment=rightTop ? TextAlignment.Left : TextAlignment.Center;text.VerticalAlignment=rightTop ? VerticalAlignment.Top : VerticalAlignment.Center;
        var border=new Border {Child=text,BorderBrush=Ink,BorderThickness=new(.5),Padding=new(4,2,4,2),Background=blue ? Blue : Brushes.White,SnapsToDevicePixels=true};
        grid.Children.Add(border);Grid.SetColumn(border,column);Grid.SetColumnSpan(border,span);
        return border;
    }
    private FrameworkElement Legend()
    {
        var grid=Columns(18);Cell(grid,"نحوه محاسبه بر اساس شماره ستون",0,6);
        Cell(grid,"(6×4)",6,ltr:true);Cell(grid,"",7);Cell(grid,"(7−8)",8,ltr:true);
        var rate=_model.PrintTaxRate is { } tax ? (tax*100).ToString("0.############################",CultureInfo.InvariantCulture)+"%" : null;
        Cell(grid,rate is null ? "" : "(9×"+rate+")",9,ltr:true);Cell(grid,"(9+10)",10,ltr:true);
        foreach(var cell in grid.Children.OfType<Border>())cell.Padding=new(4,.5,4,.5);
        return grid;
    }
    private FrameworkElement TermsAndNotes()
    {
        var grid=Columns(36);var terms=new Grid {FlowDirection=FlowDirection.LeftToRight};
        terms.ColumnDefinitions.Add(new() {Width=new(1,GridUnitType.Star)});terms.ColumnDefinitions.Add(new() {Width=new(1,GridUnitType.Star)});terms.ColumnDefinitions.Add(new() {Width=GridLength.Auto});
        var caption=Text("شرایط و نحوه فروش: ",true);caption.VerticalAlignment=VerticalAlignment.Center;terms.Children.Add(caption);Grid.SetColumn(caption,2);
        if(_model.PrintSaleType is { } sale)
        {
            foreach(var (label,selected,column) in new[]{("نقدی",sale==TandisInvoice.Core.Invoicing.SaleType.Cash,1),("غیر نقدی",sale==TandisInvoice.Core.Invoicing.SaleType.Credit,0)})
            {
                var choice=new StackPanel {Orientation=Orientation.Horizontal,FlowDirection=FlowDirection.LeftToRight,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(6,0,6,0)};
                choice.Children.Add(Text(label,true));choice.Children.Add(new Border {Tag=label,Width=12,Height=12,Margin=new(6,2,0,2),BorderBrush=Ink,BorderThickness=new(1),Background=selected ? Ink : Brushes.White});
                terms.Children.Add(choice);Grid.SetColumn(choice,column);
            }
        }
        else
        {
            var unknown=Text(_model.PaymentTerms=="شرایط پرداخت / انتخاب نوع فروش در سابقهٔ موجود تأیید نشده است." ? "تأیید نشده در سابقه" : _model.PaymentTerms);
            unknown.VerticalAlignment=VerticalAlignment.Center;terms.Children.Add(unknown);Grid.SetColumnSpan(unknown,2);
        }
        var border=new Border {Child=terms,BorderBrush=Ink,BorderThickness=new(.5),Padding=new(6,2,6,2)};grid.Children.Add(border);Grid.SetColumnSpan(border,6);
        var notes=System.Text.RegularExpressions.Regex.Replace(_model.Notes,@"^\s*توضیحات\s*[:：]\s*","").Replace("در سابقهٔ موجود ثبت نشده است.","ثبت نشده",StringComparison.Ordinal);
        var note=Cell(grid,"توضیحات: "+notes,6,5,rightTop:true);note.Padding=new(6,2,6,2);((TextBlock)note.Child).VerticalAlignment=VerticalAlignment.Center;return grid;
    }
    private FrameworkElement Signatures()
    {
        var grid=Columns(126);
        Cell(grid,"مهر و امضای فروشنده",0,6,rightTop:true).Padding=new(6,6,6,4);Cell(grid,"مهر و امضای خریدار",6,5,rightTop:true).Padding=new(6,6,6,4);
        return grid;
    }
    private FrameworkElement Banking()
    {
        var instruction=(_model.BankPaymentInstruction ?? _model.Banking).Replace("\n","  ",StringComparison.Ordinal);
        var text=Text(instruction,true);text.TextAlignment=TextAlignment.Center;
        // Fit the requested single sentence when possible, without clipping or tiny type.
        var measured=new FormattedText(instruction,CultureInfo.GetCultureInfo("fa-IR"),FlowDirection.RightToLeft,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1);
        if(measured.WidthIncludingTrailingWhitespace>_width-6)text.FontSize=Math.Max(12,text.FontSize*(_width-6)/measured.WidthIncludingTrailingWhitespace);
        // Keep IR/card tokens LTR within the RTL banking sentence.
        text.Inlines.Clear();
        foreach(var part in System.Text.RegularExpressions.Regex.Split(instruction,@"(IR[0-9]+|[0-9]{10,})"))
            text.Inlines.Add(new Run(part) {FlowDirection=part.StartsWith("IR",StringComparison.Ordinal) || part.All(char.IsAsciiDigit) ? FlowDirection.LeftToRight : FlowDirection.RightToLeft});
        return new Border {Child=text,Padding=new(3,8,3,0)};
    }
}
