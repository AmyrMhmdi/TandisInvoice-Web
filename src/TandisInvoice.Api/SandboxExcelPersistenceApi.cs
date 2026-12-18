using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Api;

public sealed record ExcelPersistenceOptions(bool Storage,bool Writes,bool Imports,bool Sync,bool Backup,string ProofRoot,bool Template,string TemplatePath,string TestRoot,bool TaxStatusWrites=false,bool ApplicationTaxStatusWrites=false)
{public bool SummaryImportCompatibility {get;init;}public bool AutomaticImportProtection {get;init;}}
public sealed record ExcelDefaultRequest([property:JsonRequired]long Revision,[property:JsonRequired]string Value);
public sealed record ExcelProductRequest([property:JsonRequired]long Revision,[property:JsonRequired]ExcelIdentifierChange[] Items);
public sealed record ExcelSyncRequest([property:JsonRequired]long Revision,[property:JsonRequired]ExcelSelection Invoice);
public sealed record ExcelTaxStatusRequest([property:JsonRequired]long Revision,[property:JsonRequired]ExcelTaxStatusChange Change);
public sealed record ExcelHistoryExport(long[] Ids,ExcelSelection[] Selection,int[] Columns);
public static class SandboxExcelPersistenceApi
{
    public static void AddExcelPersistence(this IServiceCollection services,IConfiguration config,IHostEnvironment env)
    {
        var options=new ExcelPersistenceOptions(config.GetValue<bool>("SandboxExcel:StorageEnabled"),config.GetValue<bool>("SandboxExcel:WritesEnabled"),config.GetValue<bool>("SandboxExcel:ImportsEnabled"),config.GetValue<bool>("SandboxExcel:SyncEnabled"),config.GetValue<bool>("SandboxExcel:VerifiedBackupsEnabled"),config["SandboxExcel:ProofRoot"]??"",config.GetValue<bool>("SandboxExcel:TemplateExportsEnabled"),config["SandboxExcel:TemplatePath"]??"",config["SandboxExcel:TestOutputRoot"]??"",config.GetValue<bool>("SandboxExcel:TaxStatusWritesEnabled"),config.GetValue<bool>("SandboxInvoiceTaxStatus:WritesEnabled"))
            with{SummaryImportCompatibility=config.GetValue<bool>("SandboxExcel:HistoricalSummaryCompatibilityEnabled"),AutomaticImportProtection=config.GetValue<bool>("SandboxExcel:AutomaticImportProtectionEnabled")};
        if(options.AutomaticImportProtection&&(!options.Storage||!options.Writes||!options.Imports||!options.Backup||string.IsNullOrWhiteSpace(options.ProofRoot)))throw new InvalidOperationException("Import protection requires explicit import activation and proof root.");
        if(options.SummaryImportCompatibility&&(!options.Storage||!options.Writes||!options.Imports||!options.Backup))throw new InvalidOperationException("Historical summary compatibility requires separately enabled sandbox imports and verified backups.");
        if(options.ApplicationTaxStatusWrites&&(!options.Storage||!env.IsDevelopment()||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))throw new InvalidOperationException("Local Windows-authenticated sandbox storage is required for invoice status writes.");
        if((options.Storage||options.Writes||options.Imports||options.Sync||options.Template||options.TaxStatusWrites)&&(!env.IsDevelopment()||!config.GetValue<bool>("SandboxDraft:Enabled")||!config.GetValue<bool>("SandboxDraft:WindowsHttp")))throw new InvalidOperationException("Authenticated local sandbox required for Excel.");
        if((options.Writes||options.Imports||options.Sync||options.TaxStatusWrites)&&!options.Storage)throw new InvalidOperationException("Excel writes require explicitly enabled installed SQL storage.");
        services.AddSingleton(options);
        services.AddScoped<IExcelPersistence>(_=>new SandboxExcelPersistence(()=>DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").CreateConnection()??throw new InvalidOperationException("SQL provider unavailable."),options.Storage));
        services.AddScoped<IExcelBackupPrerequisite>(_=>new ProtectedExcelBackup(options.ProofRoot,options.Backup));
        services.AddScoped<IExcelTestArtifacts>(_=>new ExcelTestArtifacts(options.TestRoot));
        services.AddScoped<IExcelIssueGuard>(s=>new SandboxExcelIssueGuard(s.GetRequiredService<IExcelTestArtifacts>(),options.Storage));
        services.AddScoped(s=>new ExcelPersistenceApplication(s.GetRequiredService<IExcelPersistence>(),s.GetRequiredService<IExcelBackupPrerequisite>(),options.SummaryImportCompatibility));services.AddScoped<ExcelSynchronizationApplication>();
        services.AddScoped(_=>new ApprovedInvoiceTemplate(options.TemplatePath,options.Template));
    }
    public static void MapExcelPersistence(this WebApplication app)
    {
        app.MapGet("/api/sandbox/excel/state",StateAsync);
        app.MapPost("/api/sandbox/excel/default",(HttpContext c,IAuthorizationService a,ExcelPersistenceApplication service,ExcelPersistenceOptions o)=>JsonWrite(c,a,service,o,"TaxDefault"));
        app.MapPost("/api/sandbox/excel/product-identifiers",(HttpContext c,IAuthorizationService a,ExcelPersistenceApplication service,ExcelPersistenceOptions o)=>JsonWrite(c,a,service,o,"ProductIdentifiers"));
        app.MapPost("/api/sandbox/excel/import/{mode}",ImportAsync);
        app.MapGet("/api/sandbox/excel/import/protection/{id:guid}",async(Guid id,HttpContext c,IAuthorizationService auth)=>
        {
            if(!await Allowed(c,auth))return Results.StatusCode(403);
            try{return Results.Json(ImportChannel(c).ReadImportProtection(id,c.User.Identity!.Name!),SandboxDraftApi.WireJson);}
            catch(Exception e)when(Expected(e)){return Failure(e);}
        });
        app.MapPost("/api/sandbox/excel/connect",ConnectAsync);
        app.MapPost("/api/sandbox/excel/sync/{mode}",SyncAsync);
        app.MapPost("/api/sandbox/excel/history/export",HistoryExportAsync);
        app.MapGet("/api/sandbox/excel/history/{id:long}",DetailsAsync);
        app.MapGet("/api/sandbox/excel/history/{id:long}/print-preview",HistoricalPrintAsync);
        app.MapPost("/api/sandbox/excel/connection/check",CheckConnectionAsync);
        app.MapPost("/api/sandbox/excel/tax-status",TaxStatusAsync);
        app.MapGet("/api/sandbox/invoices/{id:long}/tax-status",InvoiceTaxStatusAsync);
        app.MapPost("/api/sandbox/invoices/{id:long}/tax-status",InvoiceTaxStatusWriteAsync);
    }
    private static async Task<bool> Allowed(HttpContext c,IAuthorizationService a)=>!string.IsNullOrWhiteSpace(c.User.Identity?.Name)&&(await a.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded;
    private static bool Origin(HttpContext c){var v=c.Request.Headers.Origin.ToString();return v.Length==0||v.Equals($"{c.Request.Scheme}://{c.Request.Host}",StringComparison.OrdinalIgnoreCase);}
    private static Guid Key(HttpContext c)=>c.Request.Headers["Idempotency-Key"].Count==1&&Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var key)&&key!=Guid.Empty?key:throw new DataValidationException("کلید یکتای درخواست لازم است.");
    private static void Limit(HttpContext c,long size){if(c.Request.ContentLength>size)throw new DataValidationException("درخواست بیش از ظرفیت مجاز است.");var feature=c.Features.Get<IHttpMaxRequestBodySizeFeature>();if(feature is {IsReadOnly:false})feature.MaxRequestBodySize=size;c.Response.Headers.CacheControl="no-store";}
    private static IResult Failure(Exception e)=>e switch
    {
        ExcelStaleException=>Results.Conflict(new{code="stale",error="نسخه یا داده تغییر کرده است؛ دوباره بخوانید و تأیید کنید."}),
        ExcelKeyConflictException=>Results.Conflict(new{code="idempotency_conflict",error="کلید به محتوای یا هویت دیگری تعلق دارد؛ جایگزین نشود."}),
        DataValidationException=>Results.BadRequest(new{error=e.Message}),
        JsonException or FormatException or OverflowException=>Results.BadRequest(new{error="ساختار ورودی معتبر نیست."}),
        _=>Results.Json(new{error="عملیات Excel تأیید نشد؛ نتیجه ممکن است نامشخص باشد. همان کلید/فایل را حفظ کنید؛ تکرار خودکار، بازنویسی یا بازیابی ساختگی انجام نمی‌شود. پیش‌نیاز SQL، قالب، TestOutput و پشتیبان را بررسی کنید."},statusCode:503)
    };
    private static bool Expected(Exception e)=>e is DataValidationException or ExcelStaleException or ExcelKeyConflictException or JsonException or FormatException or OverflowException or InvalidOperationException or DbException or IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException or KeyNotFoundException or IndexOutOfRangeException;
    private static void LogSummaryImportFailure(HttpContext c,string stage,Exception error)
    {
        try
        {
            Guid? requestId=c.Request.Headers["Idempotency-Key"].Count==1&&Guid.TryParseExact(c.Request.Headers["Idempotency-Key"],"D",out var id)?id:null;
            var chain=new List<object>();
            for(Exception? e=error;e is not null&&chain.Count<4;e=e.InnerException)
            {
                // Only fixed internal proof errors are safe to record verbatim. Never log
                // arbitrary exception messages, paths, SQL text, payloads or evidence content.
                var reason=e.Message switch
                {
                    "Real SQL backup/isolated restore/DBCC and protected matching-state receipt are not available." or
                    "Windows ACL verification is required for SQL backup proof." or
                    "Exactly one protected matching-state backup receipt required." or
                    "Backup proof root must be local." or "Protected proof filename required." or
                    "Proof cannot traverse reparse points." or "Proof cannot be a reparse point." or
                    "Application cannot own backup proof." or "Application can modify backup proof; fail closed." or
                    "Backup manifest hash/size mismatch." or "Missing restore proof." or
                    "Real isolated restore attestation mismatch." or "Backup bytes no longer match proof." =>e.Message,
                    _=>"unclassified; see exception type and stack locations"
                };
                var locations=new StackTrace(e,false).GetFrames()?.Take(6).Select(f=>f.GetMethod()).Select(m=>m?.DeclaringType?.FullName+"."+m?.Name).ToArray()??[];
                var sqlNumber=e is DbException?e.GetType().GetProperty("Number")?.GetValue(e) as int?:null;
                chain.Add(new{type=e.GetType().FullName,hresult=$"0x{e.HResult:X8}",sqlNumber,reason,locations});
            }
            c.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("TandisInvoice.HistoricalImport").LogError(
                "TANDIS_HISTORICAL_IMPORT_FAILURE RequestId={RequestId} TraceId={TraceId} Operation=summary Stage={Stage} Exceptions={Exceptions}",
                requestId,c.TraceIdentifier,stage,JsonSerializer.Serialize(chain));
        }
        catch { /* Diagnostics must not replace the original public response. */ }
    }
    public static async Task<IResult> StateAsync(HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        if(!o.Storage)return Results.Json(new{error="ذخیره‌سازی Excel و مهاجرت 016 هنوز فعال نیست؛ خروجی و پیش‌نمایش مستقل قبلی محفوظ‌اند."},statusCode:503);
        try
        {
            var s=service.Read();var full=ExcelImportPlanning.Stored(s);var search=c.Request.Query["search"].ToString();var year=PersianInput.NormalizeDigits(c.Request.Query["year"].ToString());var period=PersianInput.NormalizeDigits(c.Request.Query["period"].ToString());var status=c.Request.Query["status"].ToString();var onlyProblems=c.Request.Query["problems"]=="true";
            var rows=full.Rows.Where(r=>(year.Length==0||r.Year?.ToString(CultureInfo.InvariantCulture)==year)&&(period.Length==0||r.Period?.ToString(CultureInfo.InvariantCulture)==period)&&(status.Length==0||r.TaxStatusDisplay==status)&&(!onlyProblems||!r.Accepted)&&(search.Length==0||r.Cells.Where((_,i)=>i!=4).Append(r.TaxStatusDisplay).Any(v=>PersianInput.SearchKey(v).Contains(PersianInput.SearchKey(search),StringComparison.OrdinalIgnoreCase))||r.ExcelRow.ToString(CultureInfo.InvariantCulture)==PersianInput.NormalizeDigits(search))).ToArray();
            var history=full with{Rows=rows};
            return Results.Json(new{scope="local-sql-sandbox",actor=c.User.Identity!.Name,writesEnabled=o.Writes,taxStatusWritesEnabled=o.TaxStatusWrites,importsEnabled=o.Writes&&o.Imports, syncEnabled=o.Writes&&o.Sync,
                backupConfigured=o.Backup&&o.ProofRoot.Length>0,automaticImportProtectionEnabled=o.AutomaticImportProtection,templateConfigured=o.Template&&o.TemplatePath.Length>0,testRootConfigured=o.TestRoot.Length>0,
                settings=new{s.Settings.Revision,taxIdentifier=s.Settings.TaxIdentifier??TaxSystemExport.ProvisionalDefaultIdentifier,defaultIsProvisional=s.Settings.TaxIdentifier is null,workbook=s.Settings.WorkbookPath},
                products=s.Products,reporting=s.Reporting,history=new{history.Headers,history.Report,rows=history.Rows.Select(r=>new{id=r.HistoricalSummaryId,values=r.Values.Select(v=>Convert.ToString(v,CultureInfo.InvariantCulture)??""),displayValues=WebExcelWorkflows.DisplayValues(r.Values),r.Cancelled,r.HasStoredDetails})},
                jobs=s.Jobs.Select(j=>new{j.InvoiceId,j.Revision,j.Status,j.Error,needsRecovery=j.OutputHash is not null&&j.Status!="Completed"}),
                safety="ورود به پشتیبان واقعی و restore/DBCC تأییدشدهٔ همین وضعیت نیاز دارد. قالب، TestOutput و همگام‌سازی TEST مستقل‌اند؛ مجوز تولیدی صادر نشده است."},SandboxDraftApi.WireJson);
        }catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    public static async Task<IResult> JsonWrite(HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o,string kind)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);if(!o.Writes)return Results.Json(new{error="نوشتن Excel در این نشست غیرفعال است."},statusCode:503);
        try
        {
            Limit(c,2*1024*1024);var key=Key(c);ExcelOutcome result;
            if(kind=="TaxDefault"){var r=await JsonSerializer.DeserializeAsync<ExcelDefaultRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(r?.Value is null)return Results.BadRequest();result=service.Execute(key,c.User.Identity!.Name!,kind,r.Revision,r.Value,DateTimeOffset.UtcNow);}
            else{var r=await JsonSerializer.DeserializeAsync<ExcelProductRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(r?.Items is null||r.Items.Any(i=>i is null||i.Value is null))return Results.BadRequest();result=service.Execute(key,c.User.Identity!.Name!,kind,r.Revision,r.Items,DateTimeOffset.UtcNow);}
            return Results.Json(result,SandboxDraftApi.WireJson);
        }catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    public static async Task<IResult> ImportAsync(string mode,HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);
        if(mode is not ("preview" or "summary" or "legacy" or "details"))return Results.BadRequest();
        if(mode!="preview"&&(!o.Writes||!o.Imports))return Results.Json(new{error="ورود SQL در این نشست غیرفعال است."},statusCode:503);
        var stage="upload";
        try
        {
            var u=await ExcelWorkbookUpload.ReadAsync(c);var summaryOnly=mode=="summary"||(mode=="preview"&&u.Form["summaryOnly"]=="true");stage="parse-workbook";var plan=ExcelImportPlanning.Prepare(u.File,u.Name,!summaryOnly);
            if(mode!="preview"&&plan.RequiresSummaryCompatibility&&!o.SummaryImportCompatibility)
                return Results.Json(new{error="این خلاصه قابل پیش‌نمایش است؛ ثبت آن به نصب و فعال‌سازی جداگانهٔ قرارداد سوابق تاریخی نیاز دارد."},statusCode:503);
            if(mode=="preview")
            {
                var s=o.AutomaticImportProtection?service.ReadImportState():service.Read();var conflicts=ExcelImportPlanning.ConflictingNumbers(plan,s);
                return Results.Json(new{plan.Digest,plan.SourceSha256,stateHash=s.StateHash,sourceSheet=plan.SourceSheet??"فاکتور کل",summaryImportReady=!plan.RequiresSummaryCompatibility||o.SummaryImportCompatibility,rowCount=plan.Rows.Length,detailCount=plan.Rows.Count(r=>r.Detail is not null),revision=s.Settings.Revision,conflicts,summaryOnly,requiresRealBackup=true},SandboxDraftApi.WireJson);
            }
            stage="validate-confirmation";
            if(u.Form["confirmed"]!="true"||u.Form["digest"]!=plan.Digest)throw new DataValidationException("پیش‌نمایش و تأیید صریحِ همین فایل لازم است.");
            var revision=long.Parse(u.Form["revision"].ToString(),NumberStyles.None,CultureInfo.InvariantCulture);
            if(o.AutomaticImportProtection)
            {
                var epoch=Guid.ParseExact(c.Request.Headers["X-Tandis-Database-Epoch"].ToString(),"D");
                var binding=new ImportProtectionRequest(Key(c),c.User.Identity!.Name!,epoch,revision,plan.Digest,plan.SourceSha256,u.Form["stateHash"].ToString(),mode=="details"?"Details":"Import",DateTimeOffset.UtcNow);
                var channel=ImportChannel(c);
                if(u.Form["protectionOnly"]=="true")
                {
                    var state=service.ReadImportState();if(state.Settings.Revision!=revision||state.StateHash!=binding.StateHash)throw new ExcelStaleException();
                    return Results.Json(channel.RequestImportProtection(binding),SandboxDraftApi.WireJson,statusCode:202);
                }
                var receipt=channel.RequireImportProtection(binding);
                return Results.Json(service.ExecuteProtectedImport(binding.Id,binding.Actor,binding.Kind,revision,plan,DateTimeOffset.UtcNow,binding.StateHash,receipt),SandboxDraftApi.WireJson);
            }
            stage="execute-import";c.RequestAborted.ThrowIfCancellationRequested();
            return Results.Json(service.Execute(Key(c),c.User.Identity!.Name!,mode=="details"?"Details":"Import",revision,plan,DateTimeOffset.UtcNow),SandboxDraftApi.WireJson);
        }catch(Exception e)when(Expected(e))
        {
            if(mode=="summary"&&e is not (DataValidationException or ExcelStaleException or ExcelKeyConflictException or JsonException or FormatException or OverflowException))LogSummaryImportFailure(c,stage,e);
            return Failure(e);
        }
    }
    private static ManualBackupChannel ImportChannel(HttpContext c)
    {
        var config=c.RequestServices.GetRequiredService<IConfiguration>();
        return ManualBackupChannel.Open(config["ManualBackup:ChannelRoot"]??"",config["ManualBackup:OperatorIdentity"]??"");
    }
    public static async Task<IResult> ConnectAsync(HttpContext c,IAuthorizationService auth,ExcelSynchronizationApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);if(!o.Writes||!o.Sync)return Results.Json(new{error="اتصال TEST غیرفعال است."},statusCode:503);
        try{var u=await ExcelWorkbookUpload.ReadAsync(c);if(u.Form["confirmed"]!="true")return Results.BadRequest();return Results.Json(service.Connect(Key(c),c.User.Identity!.Name!,long.Parse(u.Form["revision"].ToString(),NumberStyles.None,CultureInfo.InvariantCulture),u.File,DateTimeOffset.UtcNow),SandboxDraftApi.WireJson);}catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    public static async Task<IResult> SyncAsync(string mode,HttpContext c,IAuthorizationService auth,ExcelSynchronizationApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);if(!o.Writes||!o.Sync)return Results.Json(new{error="همگام‌سازی/بازیابی TEST غیرفعال است."},statusCode:503);if(mode is not ("save" or "recover"))return Results.BadRequest();
        try{Limit(c,65536);var r=await JsonSerializer.DeserializeAsync<ExcelSyncRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(r?.Invoice is null)return Results.BadRequest();return Results.Json(service.Synchronize(Key(c),c.User.Identity!.Name!,r.Revision,r.Invoice,mode=="recover",DateTimeOffset.UtcNow),SandboxDraftApi.WireJson);}catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    public static async Task<IResult> DetailsAsync(long id,HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        try{var detail=service.Read().Details.SingleOrDefault(d=>d.SummaryId==id);if(detail is null)return Results.NotFound();if(InvoiceLifecycleRules.Hash(detail.SnapshotJson)!=detail.PayloadSha256)throw new InvalidDataException("Stored historical detail hash mismatch.");var snapshot=JsonSerializer.Deserialize<HistoricalDetailSnapshot>(detail.SnapshotJson,DraftStorageJson.Options);return Results.Json(new{snapshot,detail.SourceSha256,detail.ImportedAt},SandboxDraftApi.WireJson);}catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    public static async Task<IResult> HistoricalPrintAsync(long id,HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        try
        {
            var state=service.Read();var row=ExcelImportPlanning.Stored(state).Rows.SingleOrDefault(r=>r.HistoricalSummaryId==id);
            if(row is null)return Results.NotFound();
            row.IsDuplicate=state.Numbered.Any(n=>long.TryParse(PersianInput.NormalizeDigits(n.Number),NumberStyles.None,CultureInfo.InvariantCulture,out var number)&&number==row.Number)||state.History.Count(h=>long.TryParse(h.NumberKey,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&n==row.Number)>1;
            var stored=state.Details.SingleOrDefault(d=>d.SummaryId==id);HistoricalDetailSnapshot? detail=null;
            if(stored is not null)
            {
                if(InvoiceLifecycleRules.Hash(stored.SnapshotJson)!=stored.PayloadSha256)throw new InvalidDataException("Historical snapshot hash mismatch.");
                detail=JsonSerializer.Deserialize<HistoricalDetailSnapshot>(stored.SnapshotJson,DraftStorageJson.Options)??throw new InvalidDataException("Historical snapshot missing.");
                if(detail.Cells is null||detail.Items is null||detail.Issues is null||detail.Items.Any(i=>i is null||i.Cells is null))throw new InvalidDataException("Historical cells missing.");
            }
            return Results.Json(InvoicePrintProjection.Historical(row,detail),SandboxDraftApi.WireJson);
        }catch(DataValidationException e){return Results.BadRequest(new{error=e.Message});}
        catch(Exception e)when(e is InvalidDataException||Expected(e)){return Results.Json(new{error="نسخهٔ تاریخی قابل تأیید یا دریافت نیست؛ چاپ متوقف شد و هیچ داده‌ای تغییر نکرد."},statusCode:503);}
    }
    public static async Task<IResult> CheckConnectionAsync(HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,IExcelTestArtifacts files)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);c.Response.Headers.CacheControl="no-store";
        try{using var gate=files.Lock();using var workbook=files.VerifyConnection(service.Read().Settings);return Results.Json(new{ready=true,message="فایل TEST و هش اتصال تأیید شد؛ نوشتنی انجام نشد."});}catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    private static IResult InvoiceStatusFailure(Exception e)=>e is DataValidationException or ExcelStaleException or ExcelKeyConflictException or JsonException or FormatException or OverflowException
        ?Failure(e):Results.Json(new{code="unavailable",error="ثبت یا دریافت وضعیت محلی تأیید نشد؛ درخواست قبلی را حفظ کنید و پس از بررسی اتصال، همان درخواست را بازیابی کنید."},statusCode:503);
    public static async Task<IResult> InvoiceTaxStatusAsync(long id,long revision,HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth))return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        if(!o.Storage)return Results.Json(new{error="خواندن وضعیت مؤدیان در این نشست در دسترس نیست."},statusCode:503);
        try{return Results.Json(new{scope="local-sql-sandbox",actor=c.User.Identity!.Name,writesEnabled=o.ApplicationTaxStatusWrites||o.TaxStatusWrites,state=service.ReadInvoiceTaxStatus(id,revision)},SandboxDraftApi.WireJson);}
        catch(Exception e)when(Expected(e)){return InvoiceStatusFailure(e);}
    }
    public static async Task<IResult> TaxStatusAsync(HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);if(!o.TaxStatusWrites)return Results.Json(new{error="ثبت دستی وضعیت مالیاتی مستقل از تنظیمات Excel و در این نشست غیرفعال است."},statusCode:503);
        try{Limit(c,65536);var r=await JsonSerializer.DeserializeAsync<ExcelTaxStatusRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(r?.Change is null)return Results.BadRequest();return Results.Json(service.Execute(Key(c),c.User.Identity!.Name!,"TaxStatus",r.Revision,r.Change,DateTimeOffset.UtcNow),SandboxDraftApi.WireJson);}catch(Exception e)when(Expected(e)){return Failure(e);}
    }
    // Narrow application permission: cannot authorize historical-status writes.
    // Existing Windows policy, trusted actor, same-origin and SQL permissions remain mandatory.
    public static async Task<IResult> InvoiceTaxStatusWriteAsync(long id,HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,ExcelPersistenceOptions o)
    {
        c.Response.Headers.CacheControl="no-store";
        if(!await Allowed(c,auth)||!Origin(c))return Results.Json(new{code="forbidden",error="مجوز تغییر وضعیت این فاکتور را ندارید؛ درخواست قبلی حفظ شود."},statusCode:403);
        if(!o.Storage||!(o.ApplicationTaxStatusWrites||o.TaxStatusWrites))return Results.Json(new{code="writes_disabled",error="مجوز ثبت وضعیت محلی در این اجرا فعال نیست؛ درخواست قبلی حفظ شود."},statusCode:503);
        try
        {
            Limit(c,65536);var r=await JsonSerializer.DeserializeAsync<ExcelTaxStatusRequest>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);
            if(r?.Change is null||id<=0||r.Change.Id!=id)return Results.BadRequest(new{error="شناسهٔ درخواست با فاکتور یکسان نیست."});
            if(r.Change.Kind!="Application")return Results.Json(new{code="historical_protected",error="تغییر وضعیت سوابق تاریخی در این مسیر مجاز نیست."},statusCode:403);
            return Results.Json(service.ExecuteApplicationTaxStatus(Key(c),c.User.Identity!.Name!,r.Revision,r.Change,DateTimeOffset.UtcNow),SandboxDraftApi.WireJson);
        }
        catch(Exception e)when(Expected(e)){return InvoiceStatusFailure(e);}
    }
    public static async Task<IResult> HistoryExportAsync(HttpContext c,IAuthorizationService auth,ExcelPersistenceApplication service,IWebExcelSource invoices)
    {
        if(!await Allowed(c,auth)||!Origin(c))return Results.StatusCode(403);
        try
        {
            Limit(c,262144);var r=await JsonSerializer.DeserializeAsync<ExcelHistoryExport>(c.Request.Body,SandboxDraftApi.WireJson,c.RequestAborted);if(r is null||r.Ids is null||r.Selection is null||r.Columns is null||r.Ids.Distinct().Count()!=r.Ids.Length)return Results.BadRequest();
            var stored=ExcelImportPlanning.Stored(service.Read());var rows=stored.Rows.Where(h=>r.Ids.Contains(h.HistoricalSummaryId!.Value)).ToArray();if(rows.Length!=r.Ids.Length)throw new DataValidationException("سابقه پیدا نشد.");
            IResult Build(SummaryExportSnapshot? application)
            {
                var entries=SummaryExportSnapshot.Capture(stored.Headers,rows).Rows.Concat(application?.Rows??[]).ToArray();
                var duplicate=entries.GroupBy(e=>Convert.ToString(e.Values[2],CultureInfo.InvariantCulture)).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
                var safe=entries.Select(e=>duplicate.Contains(Convert.ToString(e.Values[2],CultureInfo.InvariantCulture))?e with{IncludedInSales=false}:e).ToArray();
                var file=WebExcelWorkflows.ExportSnapshot(new(stored.Headers,safe),r.Columns);return Results.File(file.Bytes,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",file.Name);
            }
            return r.Selection.Length==0?Build(null):invoices.Read(r.Selection,s=>Build(WebExcelWorkflows.Summary(s.Documents,s.TaxStatuses)));
        }catch(Exception e)when(Expected(e)){return Failure(e);}
    }
}
