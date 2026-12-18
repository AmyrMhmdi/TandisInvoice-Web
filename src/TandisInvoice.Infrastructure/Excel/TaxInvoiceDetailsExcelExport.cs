using System.IO.Compression;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed class TaxInvoiceDetailsExcelExport : ITaxInvoiceDetailsExport
{
    public static readonly string[] Headers=["کد پستی خریدار","مبلغ پرداختی نقدی","مبلغ نسیه","روش تسویه","مجموع صورتحساب","مجموع مالیات بر ارزش افزوده","مجموع مبلغ پس از کسر تخفیف","مجموع تخفیفات","مجموع مبلغ قبل از کسر تخفیف","نام خریدار","کد اقتصادی خریدار","شناسه ملی خریدار","شماره اقتصادی فروشنده","نوع خریدار","تاریخ صورتحساب","شماره صورتحساب"];
    public static readonly string[] Codes=["bpc","cap","insp","setm","tbill","tvam","tadis","tdis","tprdis","","tinb","bid","tins","tob","indatim","inno"];
    private static readonly string[] Requirements=["","اجباری","","اجباری","اجباری","اجباری","اجباری","اجباری","اجباری","اختیاری","اجباری","اختیاری","اجباری","اجباری","اجباری","اجباری"];
    // Literal operator-supplied template text; never evaluated as formulas or validation rules.
    private static readonly string[] Instructions=[
        "",
        "باید از جمع صورتحساب ارزش افزوده دربیاید.\nمبلغ پرداختی نقدی از فرمول زیر محاسبه می‌شود.\nجمع فاکتور - ارزش افزوده\nC - Xs - W - Cr\nCr: مبلغ نسیه\nW: مجموع مالیات بر ارزش افزوده\nXs: مجموع صورتحساب",
        "باید از جمع صورتحساب ارزش افزوده دربیاید.\nمبلغ نسیه از فرمول زیر محاسبه می‌شود.\nC - Xs - W - C\nCr: مبلغ نقدی\nW: مجموع مالیات بر ارزش افزوده\nXs: مجموع صورتحساب",
        "اگر صورتحساب مربوط به مصرف‌کننده نهایی باشد،\nروش تسویه فقط باید از نوع نقدی باشد.\nنقدی = 1\nنسیه = 2\nنقدی و نسیه = 3",
        "مجموع جمع ارزش کالا + ارزش افزوده در کل فاکتور",
        "در صورتی که خرید نقدی باشد برابر با ارزش خرید تمام کالاها × نرخ مالیات",
        "",
        "باید برابر جمع هر یک از تخفیفات هر سطر فاکتور باشد.",
        "مجموع مبلغ قبل از تخفیف صورتحساب.",
        "",
        "در صورتی که خریدار فعال اقتصادی باشد و صورتحساب\nاز نوع اول باشد، تطابق اطلاعات مربوط به خریدار الزامی است.",
        "در صورتی که خریدار فعال اقتصادی باشد و صورتحساب\nاز نوع اول باشد، تطابق اطلاعات مربوط به خریدار الزامی است.",
        "شماره اقتصادی فروشنده اجباری است.",
        "نوع شخص باید مطابق اطلاعات ثبت‌نام الکترونیک باشد:\n1 - حقیقی\n2 - حقوقی\n3 - مشارکت مدنی\n4 - اتباع غیر ایرانی\n5 - مصرف‌کننده نهایی\nمقدار هر نوع با شماره مربوط به آن مشخص می‌شود.",
        "تاریخ فاکتور","شماره فاکتور"];
    public byte[] CreateBytes(IReadOnlyList<InvoiceDocument> invoices,string sellerNationalIdentifier)
    {
        TaxSystemExport.Build(invoices);
        if(invoices.Count>1048572)throw new DataValidationException("تعداد فاکتورها بیش از ظرفیت Excel است.");
        return ExcelXml.MemoryWorkbook(zip=>Write(zip,invoices,sellerNationalIdentifier),"Invalid details workbook.");
    }
    public void Save(string path,IReadOnlyList<InvoiceDocument> invoices,string sellerNationalIdentifier)
    {
        TaxSystemExport.Build(invoices); // Reuse current-revision and persisted financial validation.
        if(invoices.Count>1048572)throw new DataValidationException("تعداد فاکتورها بیش از ظرفیت Excel است.");
        path=Path.GetFullPath(path);
        if(!path.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase) || path.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(p=>p.Equals("Reference",StringComparison.OrdinalIgnoreCase)))throw new DataValidationException("فایل xlsx را خارج از پوشهٔ Reference ذخیره کنید.");
        if(File.Exists(path))throw new DataValidationException("نام تازه‌ای انتخاب کنید؛ فایل موجود بازنویسی نمی‌شود.");
        var staged=Path.Combine(Path.GetDirectoryName(path)!,".TandisTaxDetails-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            ExcelExportDiagnostics.Operation("create/write-staged-workbook",staged);
            using(var file=new FileStream(staged,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                using(var zip=new ZipArchive(file,ZipArchiveMode.Create,true))Write(zip,invoices,sellerNationalIdentifier);
                file.Flush(true);
            }
            ExcelExportDiagnostics.Operation("verify-staged-workbook",staged);
            using(var zip=ZipFile.OpenRead(staged))
            {
                foreach(var entry in zip.Entries) {using var stream=entry.Open();using var reader=ExcelXml.Reader(stream);while(reader.Read()) {}}
                if(ExcelXml.Sheets(zip).Count!=1)throw new InvalidDataException("Invalid details workbook.");
            }
            ExcelExportDiagnostics.Operation("publish-workbook",path);File.Move(staged,path,false);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {ExcelExportDiagnostics.Failure(error);throw new DataValidationException("خروجی ذخیره نشد؛ نام تازه، مسیر و دسترسی فایل را بررسی کنید.");}
        finally {ExcelExportDiagnostics.DeleteStaged(staged);}
    }
    private static void Write(ZipArchive zip,IReadOnlyList<InvoiceDocument> invoices,string seller)
    {
        XNamespace s=ExcelXml.S,ct="http://schemas.openxmlformats.org/package/2006/content-types";
        ExcelXml.Write(zip,"[Content_Types].xml",new(new XElement(ct+"Types",
            new XElement(ct+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new[]{("/xl/workbook.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),("/xl/styles.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),("/xl/worksheets/sheet1.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")}.Select(p=>new XElement(ct+"Override",new XAttribute("PartName",p.Item1),new XAttribute("ContentType",p.Item2))))));
        ExcelXml.Write(zip,"_rels/.rels",TaxSystemExcelExport.Relations(("rId1","officeDocument","xl/workbook.xml")));
        ExcelXml.Write(zip,"xl/_rels/workbook.xml.rels",TaxSystemExcelExport.Relations(("rId1","worksheet","worksheets/sheet1.xml"),("rId2","styles","styles.xml")));
        ExcelXml.Write(zip,"xl/workbook.xml",new(new XElement(s+"workbook",new XAttribute(XNamespace.Xmlns+"r",ExcelXml.R),new XElement(s+"sheets",new XElement(s+"sheet",new XAttribute("name","جزئیات مودیان"),new XAttribute("sheetId",1),new XAttribute(ExcelXml.R+"id","rId1"))))));
        var styles=TaxSystemExcelExport.Styles();
        foreach(var font in styles.Descendants(s+"font"))
        {
            font.Element(s+"sz")!.SetAttributeValue("val",11);
            if(font.Element(s+"b") is null)font.Add(new XElement(s+"b"));
        }
        // Built-in format 1 is 0: whole numbers, no separators or scientific notation.
        foreach(var xf in styles.Root!.Element(s+"cellXfs")!.Elements())
            if((string?)xf.Attribute("numFmtId")=="3")xf.SetAttributeValue("numFmtId",1);
        ExcelXml.Write(zip,"xl/styles.xml",styles);
        // Map every header/data row to the destination order: inno at A through bpc at P.
        XElement Row(int n,object?[] values,bool header=false,int height=30)=>new(s+"row",new XAttribute("r",n),new XAttribute("ht",header?60:height),new XAttribute("customHeight",1),values.Reverse().Select((v,i)=>v is null || v is string text && string.IsNullOrEmpty(text) ? new XElement(s+"c",new XAttribute("r",$"{(char)('A'+i)}{n}"),new XAttribute("s",n<=2?1:n<=4?4:0)) : TaxSystemExcelExport.Cell($"{(char)('A'+i)}{n}",v,header?1:n==2?5:n<=4?4:v is long?2:0)));
        var data=new XElement(s+"sheetData",Row(1,Headers.Cast<object?>().ToArray(),true),Row(2,Codes.Cast<object?>().ToArray()),Row(3,Requirements.Cast<object?>().ToArray()),Row(4,Instructions.Cast<object?>().ToArray(),height:240));
        for(var i=0;i<invoices.Count;i++)
        {
            var d=invoices[i];var c=d.Customer;
            data.Add(Row(i+5,[c.PostalCode,null,null,null,null,null,null,d.Totals.Discount,d.Totals.Gross,c.Name,c.NationalIdentifier,c.NationalIdentifier,seller,c.PersonType switch {"Natural"=>1L,"Legal"=>2L,_=>null},InvoiceDates.ToPersian(d.Date),d.InvoiceNumber]));
        }
        ExcelXml.Write(zip,"xl/worksheets/sheet1.xml",new(new XElement(s+"worksheet",new XElement(s+"sheetViews",new XElement(s+"sheetView",new XAttribute("workbookViewId",0),new XAttribute("rightToLeft",0))),new XElement(s+"cols",Enumerable.Range(1,16).Select(i=>new XElement(s+"col",new XAttribute("min",i),new XAttribute("max",i),new XAttribute("width",i==7?36:25),new XAttribute("customWidth",1)))),data)));
    }
}
