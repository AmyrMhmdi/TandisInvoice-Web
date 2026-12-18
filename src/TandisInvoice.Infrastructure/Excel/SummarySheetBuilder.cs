using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TandisInvoice.Core.Invoicing;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

internal static class SummarySheetBuilder
{
    internal static int TotalRow(XDocument table)
    {
        var range=(string?)table.Root!.Attribute("ref") ?? "";
        var match=Regex.Match(range,@"^A1:L([0-9]+)$",RegexOptions.CultureInvariant);
        if(!match.Success || !int.TryParse(match.Groups[1].Value,out var row) || row<5 || row>10000 ||
            (string?)table.Root.Attribute("displayName")!="Table1" || (string?)table.Root.Attribute("totalsRowCount")!="1" ||
            (string?)table.Root.Element(S+"autoFilter")?.Attribute("ref")!=$"A1:L{row-1}")
            throw new InvalidDataException("Summary table mapping changed; review before exporting.");
        return row;
    }
    internal static void ValidateInvoice(ZipArchive zip,InvoiceDocument invoice)
    {
        var sheets=Sheets(zip); var strings=Strings(zip); var matches=0;
        var lastRow=TotalRow(Load(zip,"xl/tables/table1.xml"));
        using var input=zip.GetEntry(sheets["فاکتور کل"])!.Open(); using var reader=Reader(input);
        while(!reader.EOF)
        {
            if(reader.NodeType==System.Xml.XmlNodeType.Element && reader.LocalName=="row" && reader.NamespaceURI==S)
            {
                if(int.Parse(reader.GetAttribute("r")!,CultureInfo.InvariantCulture)>lastRow) break;
                var row=(XElement)XNode.ReadFrom(reader);
                var cells=row.Elements(S+"c").ToDictionary(c=>new string(((string)c.Attribute("r")!).TakeWhile(char.IsLetter).ToArray()));
                if(cells.TryGetValue("C",out var number) && Number(Text(number,strings))==Number(invoice.InvoiceNumber!))
                {
                    matches++;
                    foreach(var (col,amount,invoiceCol) in new[]{("I",invoice.Totals.Net,"L"),("J",invoice.Totals.Tax,"M"),("K",invoice.Totals.Final,"N")})
                        if(!cells.TryGetValue(col,out var value) || value.Element(S+"v")?.Value!=amount.ToString(CultureInfo.InvariantCulture) ||
                            value.Element(S+"f")?.Value!=$"'{invoice.InvoiceNumber}'!{invoiceCol}{16+invoice.Items.Count}")
                            throw new InvalidDataException("Exported summary amount/formula mismatch.");
                }
            }
            else reader.Read();
        }
        if(matches!=1) throw new InvalidDataException("Exported summary number missing or duplicated.");
    }
    // Change just the bounded table prefix; copy the million formatted blank rows verbatim.
    internal static void Write(ZipArchiveEntry source,Stream destination,InvoiceDocument invoice,int invoiceTotalRow,XDocument styles,int totalRow=5)
    {
        using var input=new StreamReader(source.Open(),new UTF8Encoding(false,true));
        var buffer=new char[8192]; var text=new StringBuilder(); int boundary;
        while(true)
        {
            var count=input.Read(buffer,0,buffer.Length); text.Append(buffer,0,count); var prefix=text.ToString();
            var nextRow=Regex.Matches(prefix,"<row\\b[^>]*\\br=\"([0-9]+)\"[^>]*>",RegexOptions.CultureInvariant)
                .FirstOrDefault(match=>int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture)>totalRow);
            boundary=-1;
            if(nextRow is not null)
            {
                if(int.Parse(nextRow.Groups[1].Value,CultureInfo.InvariantCulture)>totalRow+1) boundary=nextRow.Index;
                else if(nextRow.Value.EndsWith("/>",StringComparison.Ordinal)) boundary=nextRow.Index+nextRow.Length;
                else {var rowEnd=prefix.IndexOf("</row>",nextRow.Index,StringComparison.Ordinal); if(rowEnd>=0) boundary=rowEnd+6;}
            }
            else boundary=prefix.IndexOf("</sheetData>",StringComparison.Ordinal);
            if(boundary>=0) break;
            if(count==0 || text.Length>2*1024*1024) throw new InvalidDataException("Summary prefix exceeds supported limit.");
        }
        var original=text.ToString();
        var document=XDocument.Parse(original[..boundary]+"</sheetData></worksheet>");
        var next=document.Root!.Element(S+"sheetData")!.Elements(S+"row").SingleOrDefault(row=>(int)row.Attribute("r")! == totalRow+1);
        if(next is null) {next=new XElement(S+"row",new XAttribute("r",totalRow+1)); document.Root.Element(S+"sheetData")!.Add(next);}
        if(next.Descendants().Any(x=>x.Name==S+"v" || x.Name==S+"f" || x.Name==S+"is")) throw new InvalidDataException("Summary next row is occupied; refusing to overwrite.");
        var total=Row(document,totalRow); var sums=new Dictionary<string,decimal>();
        foreach(var col in new[]{"I","J","K"}) sums[col]=decimal.Parse(Cell(document,col+totalRow).Element(S+"v")!.Value,CultureInfo.InvariantCulture);
        var newTotal=new XElement(total); InvoiceSheetBuilder.ShiftRow(newTotal,1); next.ReplaceWith(newTotal);
        var data=new XElement(Row(document,totalRow-1)); InvoiceSheetBuilder.ShiftRow(data,1); total.ReplaceWith(data);
        foreach(var cell in data.Elements(S+"c")) { cell.RemoveNodes(); cell.Attribute("t")?.Remove(); }
        var height=Math.Max(30.75m,Math.Max(Math.Ceiling(invoice.Description.Length/18m),Math.Ceiling(invoice.Customer.Name.Length/35m))*18);
        if(height>409) throw new InvalidDataException("Summary text exceeds supported row height.");
        data.SetAttributeValue("ht",height.ToString(CultureInfo.InvariantCulture)); data.SetAttributeValue("customHeight",1);
        var period=InvoiceDates.ReportingPeriod(invoice.Date);
        Value(document,$"A{totalRow}",period.Year); Value(document,$"B{totalRow}",new[]{"اول","دوم","سوم","چهارم"}[period.Period-1]);
        InvoiceNumberValue(document,$"C{totalRow}",invoice.InvoiceNumber!); Value(document,$"D{totalRow}",invoice.Customer.Name); Value(document,$"E{totalRow}","اعلام نشده");
        Value(document,$"F{totalRow}",invoice.ContractNumber); Value(document,$"G{totalRow}",invoice.Description); Value(document,$"H{totalRow}",InvoiceDates.ToPersian(invoice.Date));
        // Link actual rounded net/VAT/final totals rather than applying invoice-level VAT.
        Value(document,$"I{totalRow}",invoice.Totals.Net,$"'{invoice.InvoiceNumber}'!L{invoiceTotalRow}");
        Value(document,$"J{totalRow}",invoice.Totals.Tax,$"'{invoice.InvoiceNumber}'!M{invoiceTotalRow}");
        Value(document,$"K{totalRow}",invoice.Totals.Final,$"'{invoice.InvoiceNumber}'!N{invoiceTotalRow}");
        Value(document,$"L{totalRow}",invoice.TaxBasisPoints/10000m);
        foreach(var (address,textValue,width) in new[]{($"D{totalRow}",invoice.Customer.Name,35m),($"F{totalRow}",invoice.ContractNumber,14m),($"G{totalRow}",invoice.Description,16m)})
            InvoiceSheetBuilder.Wrap(document,styles,address,Math.Max(30.75m,InvoiceSheetBuilder.TextLines(textValue,width)*18));
        foreach(var (col,amount) in new[]{("I",invoice.Totals.Net),("J",invoice.Totals.Tax),("K",invoice.Totals.Final)})
        {
            var formula=Cell(document,col+(totalRow+1)).Element(S+"f")!.Value;
            if(sums[col]+amount>999999999999999m) throw new InvalidDataException("Summary total exceeds Excel precision.");
            Value(document,col+(totalRow+1),sums[col]+amount,formula);
        }
        foreach(var view in document.Descendants(S+"sheetView")) view.Attribute("tabSelected")?.Remove();
        var changed=document.Root!.ToString(SaveOptions.DisableFormatting);
        var end=changed.LastIndexOf("</sheetData>",StringComparison.Ordinal);
        using var output=new StreamWriter(destination,new UTF8Encoding(false),8192,leaveOpen:true);
        output.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        output.Write(changed.AsSpan(0,end)); output.Write(original.AsSpan(boundary));
        while(true) {var count=input.Read(buffer,0,buffer.Length); if(count==0) break; output.Write(buffer,0,count);}
    }
}
