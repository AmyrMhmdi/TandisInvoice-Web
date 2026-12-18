using System.Globalization;
using System.IO.Compression;
using System.Xml;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public sealed record ExcelSelection(long Id,long Revision);
public sealed record ExcelIdentifier(long InvoiceId,int LineNumber,string Value);
public sealed record ExcelPreview(HistoricalSummaryPreview Summary,HistoricalDetailPreview Details);
public sealed record WorkbookPreviewQuery(ReportColumn[]? Filters=null,int? SortColumn=null,bool Descending=false);
public sealed record ExcelDownload(byte[] Bytes,string Name);
public sealed record ExcelSavedSnapshot(IReadOnlyList<InvoiceDocument> Documents,IReadOnlyDictionary<long,string> TaxStatuses);

// The caller holds output leases through projection AND workbook generation.
public interface IWebExcelSource
{
    T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action);
}
public sealed class SandboxWebExcelSource(IInvoiceLifecycleRepository repository,SandboxInvoiceOutputGate output):IWebExcelSource
{
    public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action)
    {
        WebExcelWorkflows.Selection(selected);
        using var lease=output.AcquireMany(selected.Select(x=>x.Id));
        var snapshot=repository.Atomic(tx=>
        {
            var documents=selected.Select(s=>
            {
                var d=tx.Read(s.Id)?.Document??throw new DataValidationException("فاکتور پیدا نشد؛ فهرست را تازه کنید.");
                if(d.Revision!=s.Revision)throw new InvoiceLifecycleConflictException();
                return d;
            }).ToArray();
            var statuses=tx.TaxStatuses(selected.Select(s=>s.Id).ToArray(),DateOnly.FromDateTime(DateTime.Today));
            return new ExcelSavedSnapshot(documents,statuses);
        });
        return action(snapshot);
    }
}

// Reuse V1 writers/readers. No SQL writes, filesystem paths from clients, imports or synchronization.
public static class WebExcelWorkflows
{
    public const int MaximumSelection=2000;
    public static string[] DisplayValues(object?[] values)=>values.Select((value,column)=>column==11&&value is decimal rate
        ?rate.ToString("0.############################%",CultureInfo.InvariantCulture)
        :Convert.ToString(value,CultureInfo.InvariantCulture)??"").ToArray();
    public static void Selection(IReadOnlyList<ExcelSelection> selected)
    {
        if(selected.Count is <1 or >MaximumSelection||selected.Any(s=>s.Id<=0||s.Revision<0)||selected.Select(s=>s.Id).Distinct().Count()!=selected.Count)
            throw new DataValidationException("۱ تا ۲۰۰۰ فاکتور با شناسه و نسخهٔ معتبر و بدون تکرار انتخاب کنید.");
    }
    public static void Financial(IReadOnlyList<InvoiceDocument> docs)
    {
        // Preserve raw numbers. Normalize only the comparison key, as issuance does.
        var keys=new HashSet<long>();
        foreach(var d in docs)
        {
            if(!long.TryParse(PersianInput.NormalizeDigits(d.InvoiceNumber??""),NumberStyles.None,CultureInfo.InvariantCulture,out var number)||number<=0||!keys.Add(number))
                throw new DataValidationException("شمارهٔ نامعتبر یا تکراری (از جمله رقم فارسی/صفر ابتدایی)؛ خروجی ساخته نشد.");
            if(d.Status is not (InvoiceStatus.Issued or InvoiceStatus.Cancelled))throw new DataValidationException("پیش‌نویس در گزارش فاکتور کل یا خروجی سامانه نیست.");
            var amounts=d.Items.Select(i=>InvoiceCalculator.Calculate(i,d.TaxBasisPoints)).ToArray();
            if(InvoiceCalculator.Sum(amounts)!=d.Totals||d.Items.Where((i,n)=>i.StoredAmounts is null||i.StoredAmounts!=amounts[n]).Any())
                throw new DataValidationException("مبالغ ذخیره‌شده با محاسبات Core برابر نیست؛ هیچ خروجی تولید نشد.");
        }
    }
    public static SummaryExportSnapshot Summary(IReadOnlyList<InvoiceDocument> docs,IReadOnlyDictionary<long,string>? taxStatuses=null)
    {
        Financial(docs);
        return SummaryExportSnapshot.Capture(HistoricalSummaryReader.ExpectedHeaders,docs.Select(d=>
        {
            var (year,period)=InvoiceDates.ReportingPeriod(d.Date);
            string N(long n)=>n.ToString(CultureInfo.InvariantCulture);
            return new HistoricalSummaryRow
            {
                ExcelRow=0,Cells=[N(year),new[]{"اول","دوم","سوم","چهارم"}[period-1],d.InvoiceNumber!,d.Customer.Name,"",d.ContractNumber,d.Description,InvoiceDates.ToPersian(d.Date),N(d.Totals.Net),N(d.Totals.Tax),N(d.Totals.Final),(d.TaxBasisPoints/10000m).ToString(CultureInfo.InvariantCulture)],
                Year=year,Period=period,Number=long.Parse(PersianInput.NormalizeDigits(d.InvoiceNumber!),CultureInfo.InvariantCulture),
                Net=d.Totals.Net,Tax=d.Totals.Tax,Total=d.Totals.Final,Rate=d.TaxBasisPoints/10000m,
                Source=SummaryRecordSource.Application,ApplicationInvoiceId=d.Id,LifecycleStatus=d.Status,Status=taxStatuses?.GetValueOrDefault(d.Id)??""
            };
        }));
    }
    public static ExcelDownload Export(IReadOnlyList<InvoiceDocument> docs,string kind,int[] columns,IReadOnlyList<ExcelIdentifier> identifiers,string seller,IReadOnlyDictionary<long,string>? taxStatuses=null)
    {
        Financial(docs);
        if(kind is "tax" or "tax-details")
        {
            using var diagnostic=ExcelExportDiagnostics.Begin(kind);
            ExcelExportDiagnostics.Operation("generate-workbook-in-memory","");
            try
            {
                if(kind=="tax-details")return new ExcelDownload(new TaxInvoiceDetailsExcelExport().CreateBytes(docs,seller),kind+".xlsx");
                var rows=TaxSystemExport.Build(docs);
                if(identifiers.Select(x=>(x.InvoiceId,x.LineNumber)).Distinct().Count()!=identifiers.Count||identifiers.Count!=rows.Count)
                    throw new DataValidationException("شناسهٔ همهٔ اقلام را بدون تکرار تأیید کنید.");
                var map=identifiers.ToDictionary(x=>(x.InvoiceId,x.LineNumber),x=>TaxSystemExport.Identifier(x.Value));
                if(rows.Any(r=>!map.ContainsKey((r.InvoiceId,r.LineNumber))))throw new DataValidationException("اقلام خروجی با انتخاب فعلی متفاوت است.");
                // V1 applies an explicit product override consistently throughout a batch.
                foreach(var group in docs.SelectMany(d=>d.Items.Select((i,n)=>(d.Id,Line:n+1,Item:i))).Where(x=>x.Item.ProductId is >0).GroupBy(x=>x.Item.ProductId))
                    if(group.Select(x=>map[(x.Id,x.Line)]).Distinct().Count()>1)throw new DataValidationException("شناسهٔ یک کالا در اقلام انتخابی یکسان باشد.");
                return new ExcelDownload(new TaxSystemExcelExport().CreateBytes(rows.Select(r=>r with{ItemIdentifier=map[(r.InvoiceId,r.LineNumber)]}).ToArray()),kind+".xlsx");
            }
            catch(Exception error){ExcelExportDiagnostics.Failure(error);throw;}
        }
        return Temporary((directory)=>
        {
            var path=Path.Combine(directory,"report.xlsx");
            if(kind=="summary")new InvoiceSummaryExcelExport().Save(path,Summary(docs,taxStatuses),columns);
            else throw new DataValidationException("نوع خروجی معتبر نیست.");
            return new ExcelDownload(ReadGenerated(path),kind+".xlsx");
        },kind);
    }
    public static ExcelPreview Preview(byte[] bytes,bool readDetails=true)
    {
        using var scope=(ExcelImportBudget.Current??new ExcelImportBudget(ExcelImportBudget.AvailableMemory(),default)).Enter();
        Package(bytes);
        var summary=new HistoricalSummaryReader().Read(bytes);
        var details=readDetails?new HistoricalInvoiceDetailReader().Read(bytes,summary):new HistoricalDetailPreview("",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),[],[]);
        return new ExcelPreview(summary,details with{SourcePath=""});
    }
    public static ExcelPreview Preview(ExcelImportFile file,bool readDetails=true)
    {
        using var scope=file.Reading();
        using(var input=file.OpenRead())Package(input);
        var summary=new HistoricalSummaryReader().Read(file.FilePath);
        var details=readDetails?new HistoricalInvoiceDetailReader().Read(file.FilePath,summary):new HistoricalDetailPreview("",file.Sha256,[],[]);
        using var check=file.OpenRead();
        if(ExcelImportBudget.Hash(check)!=file.Sha256||check.Length!=file.Length)throw new DataValidationException("فایل Excel با بارگذاری تأییدشده یکسان نیست.");
        return new(summary,details with{SourcePath=""});
    }
    public static IReadOnlyList<HistoricalSummaryRow> PreviewRows(ExcelPreview preview,WorkbookPreviewQuery? query=null)
    {
        if(query is null)return preview.Summary.Rows;
        var snapshot=new UnifiedReportSnapshot(preview.Summary.Rows.Select(r=>new ReportEntry(r.ExcelRow.ToString("D10",CultureInfo.InvariantCulture),null,r)).ToArray(),"");
        var filtered=UnifiedInvoiceReport.Filter(snapshot,new(Filters:query.Filters,SortColumn:query.SortColumn??2,Descending:query.Descending));
        return (query.SortColumn is null?filtered.OrderBy(e=>e.Row.ExcelRow):filtered.AsEnumerable()).Select(e=>e.Row).ToArray();
    }
    public static ExcelDownload ExportPreview(ExcelPreview preview,int[] columns,WorkbookPreviewQuery? query=null)=>Temporary(directory=>
    {
        var path=Path.Combine(directory,"summary.xlsx");
        new InvoiceSummaryExcelExport().Save(path,SummaryExportSnapshot.Capture(preview.Summary.Headers,PreviewRows(preview,query)),columns);
        return new ExcelDownload(File.ReadAllBytes(path),"summary-preview.xlsx");
    });
    public static ExcelDownload ExportSnapshot(SummaryExportSnapshot snapshot,int[] columns)=>Temporary(directory=>
    {var path=Path.Combine(directory,"summary.xlsx");new InvoiceSummaryExcelExport().Save(path,snapshot,columns);return new ExcelDownload(ReadGenerated(path),"summary-history.xlsx");},"unified-summary");
    public static ExcelDownload ExportSnapshotInMemory(SummaryExportSnapshot snapshot,int[] columns)
    {
        using var diagnostic=ExcelExportDiagnostics.Begin("unified-summary");
        ExcelExportDiagnostics.Operation("generate-workbook-in-memory","");
        try{return new ExcelDownload(new InvoiceSummaryExcelExport().CreateBytes(snapshot,columns),"summary-history.xlsx");}
        catch(Exception error){ExcelExportDiagnostics.Failure(error);throw;}
    }
    public static void Package(byte[] bytes)
    {
        using var scope=(ExcelImportBudget.Current??new ExcelImportBudget(ExcelImportBudget.AvailableMemory(),default)).Enter();
        using var input=new MemoryStream(bytes,false);Package(input);
    }
    internal static void Package(Stream input)
    {
        if(input.Length<1)throw new DataValidationException("یک فایل xlsx انتخاب کنید.");
        var budget=ExcelImportBudget.Current??throw new InvalidOperationException("Excel import budget required.");
        // Bound central-directory names/metadata before ZipArchive materializes its entry collection.
        if(input.Length>budget.ExpandedBytes)throw new DataValidationException("ساختار فشردهٔ Excel از ظرفیت امن پردازش بیشتر است.");
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        if(zip.Entries.Count is <1 or >20000||zip.Entries.Select(e=>e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=zip.Entries.Count)
            throw new DataValidationException("ساختار بستهٔ Excel معتبر نیست.");
        budget.Declared(zip.Entries);
        var buffer=new byte[65536];long actualTotal=0;
        foreach(var entry in zip.Entries)
        {
            budget.Check();
            if(entry.FullName.Contains("..",StringComparison.Ordinal)||entry.FullName.StartsWith('/')||entry.FullName.Contains('\\')||entry.FullName.Contains("vbaProject",StringComparison.OrdinalIgnoreCase))
                throw new DataValidationException("بستهٔ Excel ناامن است؛ هیچ فرمولی اجرا نمی‌شود.");
            using var stream=budget.Open(entry);
            if(entry.FullName.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)||entry.FullName.EndsWith(".rels",StringComparison.OrdinalIgnoreCase))
            {
                using var reader=ExcelXml.Reader(stream);
                while(reader.Read())
                {
                    budget.Check();
                    if(entry.FullName.EndsWith(".rels",StringComparison.OrdinalIgnoreCase)&&reader.NodeType==XmlNodeType.Element&&reader.LocalName=="Relationship"&&reader.GetAttribute("TargetMode")=="External")
                        throw new DataValidationException("پیوند خارجی در فایل بارگذاری‌شده مجاز نیست.");
                }
            }
            // Also drain non-XML parts: declared ZIP sizes alone are not decompression evidence.
            while(stream.Read(buffer,0,buffer.Length)>0){}
            actualTotal=checked(actualTotal+stream.Position);
            if(actualTotal>budget.ExpandedBytes)throw new DataValidationException("حجم واقعی بستهٔ Excel از ظرفیت پردازش بیشتر است.");
        }
    }
    public static IDisposable BeginExportDiagnostics(string? kind,string traceId)=>ExcelExportDiagnostics.Begin(kind,traceId);
    public static void ReportExportFailure(string? kind,string stage,Exception error,string traceId)
    {using var scope=ExcelExportDiagnostics.Begin(kind,traceId);ExcelExportDiagnostics.Failure(error,stage);}
    private static byte[] ReadGenerated(string path){ExcelExportDiagnostics.Operation("read-generated-workbook",path);return File.ReadAllBytes(path);}
    public static string UserExportTempRoot(string localApplicationData)
    {
        if(string.IsNullOrWhiteSpace(localApplicationData)||!Path.IsPathFullyQualified(localApplicationData)||localApplicationData.StartsWith(@"\\",StringComparison.Ordinal))
            throw new InvalidOperationException("پوشهٔ موقت خصوصی حساب برنامه در دسترس نیست؛ هیچ مجوزی تغییر نکرد.");
        return Path.Combine(Path.GetFullPath(localApplicationData),"Temp");
    }
    private static T Temporary<T>(Func<string,T> action,string? diagnosticKind=null)
    {
        using var diagnostic=ExcelExportDiagnostics.Begin(diagnosticKind);string? directory=null;
        try{
            // Windows credential/profile startup can inherit another user's TEMP.
            // Resolve known-folder storage under the actual account, without changing
            // environment variables, ACLs, deployment settings or another user's profile.
            var privateExport=OperatingSystem.IsWindows()&&diagnosticKind is "summary" or "tax" or "tax-details" or "unified-summary";
            string temp;
            if(privateExport){
                ExcelExportDiagnostics.Operation("resolve-account-localdata","");
                var localData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);ExcelExportDiagnostics.Paths(localData,null);
                ExcelExportDiagnostics.Operation("validate-account-localdata",localData);temp=UserExportTempRoot(localData);ExcelExportDiagnostics.Paths(localData,temp);
            }else temp=Path.GetTempPath();
            ExcelExportDiagnostics.Operation("check-temp-directory",temp);
            if(privateExport){
                if(!Directory.Exists(temp))throw new InvalidOperationException("پوشهٔ موقت حساب برنامه موجود نیست؛ مسیر دیگری جایگزین نشد.");
                for(var d=new DirectoryInfo(temp);d is not null;d=d.Parent){
                    ExcelExportDiagnostics.Operation("check-temp-ancestor",d.FullName);
                    if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("مسیر موقت تغییرمسیر داده‌شده پذیرفته نیست.");}
                var candidate=Path.Combine(temp,"TandisWebExcel-"+Guid.NewGuid().ToString("N"));
                ExcelExportDiagnostics.Operation("create-temp-directory",candidate);
                if(Directory.Exists(candidate)||File.Exists(candidate))throw new IOException("Temporary export path already exists.");
                Directory.CreateDirectory(candidate);directory=candidate;
            }else directory=Directory.CreateTempSubdirectory("TandisWebExcel-").FullName;
            ExcelExportDiagnostics.Operation("generate-workbook",directory);return action(directory);
        }catch(Exception e){ExcelExportDiagnostics.Failure(e);throw;}
        finally{
            if(directory is not null){ExcelExportDiagnostics.Operation("delete-temp-directory",directory);
                try{Directory.Delete(directory,true);}catch(Exception e){ExcelExportDiagnostics.Failure(e);throw;}}
        }
    }
}
