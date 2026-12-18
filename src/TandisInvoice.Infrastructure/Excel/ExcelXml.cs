using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure.Excel;

// Small parts use LINQ to XML. The million-row summary is always streamed.
internal static class ExcelXml
{
    internal static byte[] MemoryWorkbook(Action<ZipArchive> write,string invalidPackage)
    {
        using var bytes=new MemoryStream();
        using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))write(zip);
        bytes.Position=0;
        using(var zip=new ZipArchive(bytes,ZipArchiveMode.Read,true))
        {
            foreach(var entry in zip.Entries)
            {using var stream=entry.Open();using var reader=Reader(stream);while(reader.Read()){}}
            if(Sheets(zip).Count!=1)throw new InvalidDataException(invalidPackage);
        }
        return bytes.ToArray();
    }
    internal static readonly XNamespace S="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    internal static readonly XNamespace R="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal static readonly XNamespace P="http://schemas.openxmlformats.org/package/2006/relationships";
    internal static XmlReader Reader(Stream stream) => XmlReader.Create(stream,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=ExcelImportBudget.Current?.ExpandedBytes??512L*1024*1024, CloseInput=false });
    internal static XDocument Load(ZipArchive zip,string part)
    {
        var entry=zip.GetEntry(part) ?? throw new InvalidDataException($"Missing workbook part: {part}");
        if(ExcelImportBudget.Current is null&&entry.Length>8*1024*1024) throw new InvalidDataException("Unexpectedly large template part.");
        using var stream=Open(entry); using var reader=Reader(stream); return XDocument.Load(reader);
    }
    internal static Stream Open(ZipArchiveEntry entry)=>ExcelImportBudget.Current?.Open(entry)??entry.Open();
    internal static string Resolve(string owner,string target)
    {
        var uri=new Uri(new Uri("https://package/"+owner),target);
        if(uri.Host!="package" || uri.Scheme!="https" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) throw new InvalidDataException("Invalid internal relationship.");
        return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
    }
    internal static string Relationships(string part) => (Path.GetDirectoryName(part)?.Replace('\\','/') ?? "")+"/_rels/"+Path.GetFileName(part)+".rels";
    internal static Dictionary<string,string> Sheets(ZipArchive zip)
    {
        var rels=Load(zip,"xl/_rels/workbook.xml.rels").Root!.Elements(P+"Relationship").ToDictionary(x=>(string)x.Attribute("Id")!,x=>x);
        return Load(zip,"xl/workbook.xml").Descendants(S+"sheet").ToDictionary(x=>(string)x.Attribute("name")!,x=> {
            var rel=rels[(string)x.Attribute(R+"id")!];
            if((string?)rel.Attribute("TargetMode")=="External") throw new InvalidDataException("External worksheets are unsupported.");
            return Resolve("xl/workbook.xml",(string)rel.Attribute("Target")!);
        });
    }
    internal static string[] Strings(ZipArchive zip) => zip.GetEntry("xl/sharedStrings.xml") is null ? [] : Load(zip,"xl/sharedStrings.xml").Descendants(S+"si").Select(x=>string.Concat(x.Descendants(S+"t").Select(t=>t.Value))).ToArray();
    internal static string Text(XElement cell,string[] strings) => (string?)cell.Attribute("t") switch {
        "s"=>strings[int.Parse(cell.Element(S+"v")!.Value,CultureInfo.InvariantCulture)],
        "inlineStr"=>string.Concat(cell.Descendants(S+"t").Select(x=>x.Value)),
        _=>cell.Element(S+"v")?.Value ?? ""
    };
    internal static long? Number(string text) => long.TryParse(PersianInput.NormalizeDigits(text.Trim()),NumberStyles.None,CultureInfo.InvariantCulture,out var number) && number>0 ? number : null;
    internal static XElement Row(XDocument sheet,int number) => sheet.Root!.Element(S+"sheetData")!.Elements(S+"row").Single(x=>(int)x.Attribute("r")! == number);
    internal static XElement Cell(XDocument sheet,string address)
    {
        var number=int.Parse(new string(address.Where(char.IsDigit).ToArray()),CultureInfo.InvariantCulture);
        var row=Row(sheet,number); var cell=row.Elements(S+"c").SingleOrDefault(x=>(string?)x.Attribute("r")==address);
        if(cell is not null) return cell;
        cell=new XElement(S+"c",new XAttribute("r",address));
        var next=row.Elements(S+"c").FirstOrDefault(x=>Column((string)x.Attribute("r")!)>Column(address));
        if(next is null) row.Add(cell); else next.AddBeforeSelf(cell); return cell;
    }
    private static int Column(string address) { var value=0; foreach(var c in address.TakeWhile(char.IsLetter)) value=value*26+c-'A'+1; return value; }
    internal static void Value(XDocument sheet,string address,object? value,string? formula=null)
    {
        value ??= "";
        var cell=Cell(sheet,address); cell.RemoveNodes(); cell.Attribute("t")?.Remove();
        if(value is string text)
        {
            if(text.Length>32767 || text.Any(c=>!XmlConvert.IsXmlChar(c))) throw new DataValidationException("متن فاکتور برای Excel معتبر نیست یا بیش از حد طولانی است.");
            cell.SetAttributeValue("t","inlineStr"); cell.Add(new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),text)));
        }
        else { if(formula is not null) cell.Add(new XElement(S+"f",formula)); cell.Add(new XElement(S+"v",Convert.ToString(value,CultureInfo.InvariantCulture))); }
    }
    internal static void InvoiceNumberValue(XDocument sheet,string address,string number)
    {
        var numeric=Number(number)!.Value;
        Value(sheet,address,numeric<=999999999999999L ? (object)numeric : number);
    }
    internal static void Write(ZipArchive zip,string part,XDocument document)
    {
        using var stream=zip.CreateEntry(part,CompressionLevel.Optimal).Open();
        using var writer=XmlWriter.Create(stream,new XmlWriterSettings { Encoding=new UTF8Encoding(false),Indent=false }); document.Save(writer);
    }
    internal static string RelTarget(ZipArchive zip,string owner,string id)
    {
        var rel=Load(zip,Relationships(owner)).Root!.Elements(P+"Relationship").Single(x=>(string?)x.Attribute("Id")==id);
        if((string?)rel.Attribute("TargetMode")=="External") throw new InvalidDataException("External template objects are unsupported.");
        return Resolve(owner,(string)rel.Attribute("Target")!);
    }
}
