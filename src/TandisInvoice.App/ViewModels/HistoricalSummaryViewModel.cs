using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class HistoricalSummaryViewModel : EditorViewModel
{
    private readonly IBusinessWorkflowStore? _workflow;
    private readonly Func<string,bool> _confirmTax;
    public bool HasTaxWorkflow {get;}
    public Task ChangeTaxStatusAsync(HistoricalSummaryRow row,string status)=>RunAsync(async()=>
    {
        if(_workflow is null || !HasTaxWorkflow || SourcePath.Length>0 || row.Cancelled || row.IsDuplicate)throw new DataValidationException("وضعیت این ردیف قابل تغییر نیست؛ فقط سوابق ذخیره‌شدهٔ غیر باطل مجازند.");
        var before=row.Status;
        if(!_confirmTax($"وضعیت اعلام فاکتور {row.Number} از «{(before.Length==0 ? "ثبت نشده" : before)}» به «{status}» تغییر کند؟\nاین فقط ثبت دستی وضعیت است و چیزی به سامانهٔ مودیان یا Excel ارسال نمی‌شود. سابقهٔ اعلام‌شده برای ایمنی اصلاحات محفوظ می‌ماند.")) {Warn("وضعیت اعلام تغییر نکرد.");return;}
        await Task.Run(()=>_workflow.SetTaxStatus(row,status,before,true));await StoredAsync(false);Message="وضعیت اعلام با حفظ سابقه ذخیره شد.";
    },success:null);
    private readonly IHistoricalSummaryReader _reader;
    private readonly IHistoricalSummaryImportStore? _imports;
    private readonly ILegacyHistoryImportStore? _legacyImports;
    private readonly Func<string,bool> _confirmLegacy;
    public bool LegacyImportAvailable {get;}
    public bool CanImportLegacy=>!IsBusy && LegacyImportAvailable;
    private readonly IInvoiceSummaryReader? _summaries;
    private readonly IHistoricalInvoiceDetailReader? _details;
    private readonly IMasterDataStore? _masterData;
    public IReadOnlyList<HistoricalReadinessIssue> ReadinessIssues {get;private set;}=[];
    public string ReadinessReport=>Preview is null || SourcePath.Length==0 ? "" : $"ارزیابی فقط‌خواندنی: {ReadinessIssues.Count(i=>i.Severity==HistoricalReadinessSeverity.Blocking)} مانع؛ {ReadinessIssues.Count(i=>i.Severity==HistoricalReadinessSeverity.Warning)} هشدار. هیچ فاکتوری وارد پایگاه داده نمی‌شود.";
    private readonly IHistoricalDetailImportStore? _detailImports;
    public bool DetailImportAvailable {get;}
    public bool CanImportDetails=>!IsBusy && DetailImportAvailable && DetailPreview is {FromStorage:false,Sheets.Count:>0};
    public ICommand ImportDetailsCommand {get;}
    public string DetailImportReport {get;private set;}="";
    public string DetailImportMessages {get;private set;}="";
    public string DetailBackupPath {get;private set;}="";
    public HistoricalDetailPreview? DetailPreview {get;private set;}
    public string ExtractionReport=>DetailPreview?.Report ?? "جزئیات اقلام با انتخاب Excel یا بازکردن سابقه از فایل منبع تأییدشده، به صورت موقت خوانده می‌شود.";
    public HistoricalInvoiceDetail? DetailFor(HistoricalSummaryRow row)=>Preview?.Rows.Contains(row)==true && DetailPreview is not null &&
        ((row.Source==SummaryRecordSource.WorkbookPreview && SourcePath.Length>0) || (row.Source==SummaryRecordSource.Historical && row.SourceWorkbookSha256==DetailPreview.SourceSha256))
        ? DetailPreview.Sheets.SingleOrDefault(d=>d.Number==row.Number && d.SummaryRow==row.ExcelRow && DetailPreview.Sheets.Count(s=>s.Number==d.Number)==1) : null;
    public Task LoadStoredDetailAsync(HistoricalSummaryRow row)=>RunAsync(async()=>
    {
        if(row.Source!=SummaryRecordSource.Historical || Preview?.Rows.Contains(row)!=true)return;
        DetailPreview=null;Changed(nameof(DetailPreview));Changed(nameof(ExtractionReport));
        if(_detailImports is not null)
        {
            var stored=await Task.Run(()=>_detailImports.Get(row));
            if(stored is not null) {DetailPreview=stored.AsPreview();Changed(nameof(DetailPreview));Changed(nameof(ExtractionReport));return;}
        }
        if(_details is null || DetailFor(row) is not null)return;
        DetailPreview=null;Changed(nameof(DetailPreview));Changed(nameof(ExtractionReport));
        BusyMessage="در حال بررسی فایل منبع و خواندن موقت جزئیات تاریخی…";
        DetailPreview=await Task.Run(()=>
        {
            try
            {
                using var lease=new System.IO.FileStream(row.SourceWorkbookPath,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read);
                if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(lease))!=row.SourceWorkbookSha256)
                    throw new DataValidationException("فایل منبع تاریخی تغییر کرده است؛ جزئیات به سابقهٔ ذخیره‌شده متصل نشد. فایل را جداگانه پیش‌نمایش کنید.");
                return _details.Read(row.SourceWorkbookPath,_reader.Read(row.SourceWorkbookPath));
            }
            catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {throw new DataValidationException("فایل منبع تاریخی در دسترس نیست؛ فقط خلاصه نمایش داده می‌شود. برای خواندن اقلام، فایل اصلی را در فاکتور کل انتخاب کنید.");}
        });
        Changed(nameof(DetailPreview));Changed(nameof(ExtractionReport));
    });
    private readonly Func<string,bool> _confirm;
    private HistoricalImportPlan? _plan;
    private string _search="",_year="همه",_period="همه",_status="همه";
    private bool _problems;
    public string SourcePath {get;private set;}="";
    public string DataMode {get;private set;}="پیش‌نمایش فقط خواندنی؛ فایل Excel و پایگاه داده تغییر نمی‌کنند.";
    public string ImportReport {get;private set;}="";
    public string ImportDetails {get;private set;}="";
    public string ImportBackupPath {get;private set;}="";
    public string NumberingNotice {get;private set;}="";
    public bool HasStoredSummaries=>_imports is not null || _summaries is not null;
    public bool ImportAvailable=>_imports?.CanImport==true;
    public bool CanImport=>!IsBusy && _plan is not null && Preview is {Rows.Count:>0} preview && preview.Rejected==0 && !preview.Issues.Any(i=>i.IsError) && ImportAvailable;
    public ICommand ImportCommand {get;}
    public ICommand StoredCommand {get;}
    public ICommand OpenRecordCommand {get;}
    public event Action<HistoricalSummaryRow>? RecordOpenRequested;
    public HistoricalSummaryPreview? Preview {get;private set;}
    public IReadOnlyList<string> Years {get;private set;}=["همه"];
    public IReadOnlyList<string> Periods {get;}=["همه","اول","دوم","سوم","چهارم"];
    public IReadOnlyList<string> Statuses {get;}=["همه","اعلام شده","اعلام نشده","باطل شده"];
    public ICollectionView Rows {get;private set;}=CollectionViewSource.GetDefaultView(Array.Empty<HistoricalSummaryRow>());
    public SummaryExportSnapshot CaptureCustomExport()
    {
        if(IsBusy || Preview is null)throw new DataValidationException("ابتدا فهرست فاکتورها را بارگذاری کنید.");
        return SummaryExportSnapshot.Capture(Preview.Headers,Rows.Cast<HistoricalSummaryRow>());
    }
    public string Report=>Preview?.Report ?? "فایل Excel را برای پیش‌نمایش انتخاب کنید؛ هیچ داده‌ای در پایگاه داده ثبت نمی‌شود.";
    public string ValidationHeading=>Preview is null ? "" : Preview.Issues.Any(i=>i.IsError) ? $"نیاز به بررسی — {Preview.Issues.Count(i=>i.IsError)} خطا؛ جزئیات و ردیف‌های قرمز را بررسی کنید." : "ساختار و جمع‌های خلاصه بدون خطای مسدودکننده‌اند؛ ارزیابی نگاشت و تعارض‌ها را نیز بررسی کنید.";
    public string FilteredTotals {get;private set;}="";
    public string ConflictNotice=>ReadinessIssues.Any(i=>i.Severity==HistoricalReadinessSeverity.Blocking && i.Message.Contains("تعارض دارد",StringComparison.Ordinal)) ? "تعارض شماره با سوابق موجود پیدا شد؛ ادغام، حذف یا تغییر شماره انجام نمی‌شود." : Preview?.Duplicates>0 ? $"تعارض شماره: {Preview.Duplicates} رکورد؛ همهٔ رکوردهای شماره‌های متعارض از جمع فروش حذف شده‌اند. جزئیات گزارش را بررسی کنید." : "";
    public IReadOnlyList<SummaryColumnFilter> ColumnFilters {get;}=Enumerable.Range(0,12).Select(i=>new SummaryColumnFilter(i)).ToArray();
    public string FilterSummary=>$"فیلتر ستون‌ها: {ColumnFilters.Count(f=>f.IsActive)}";
    public IReadOnlyList<SummaryFilterChoice> Choices(int column)=>new[]{new SummaryFilterChoice("همهٔ مقادیر",null)}.Concat(
        (Preview?.Rows ?? []).Select(ColumnFilters[column].ExactValue).Distinct().Order(StringComparer.CurrentCulture)
        .Select(v=>new SummaryFilterChoice(v.Length==0 ? "(خالی)" : v,v))).ToArray();
    public void ApplyColumnFilter(int column,string text="",string? exact=null,string from="",string to="")
    {
        ColumnFilters[column].Apply(text,exact,from,to);Changed(nameof(FilterSummary));Refresh();
    }
    public void ClearColumnFilter(int column)=>ApplyColumnFilter(column);
    public void ResetFilters()
    {
        foreach(var filter in ColumnFilters)filter.Clear();
        _year=_period=_status="همه";_search="";_problems=false;
        foreach(var name in new[]{nameof(Year),nameof(Period),nameof(Status),nameof(Search),nameof(OnlyProblems),nameof(FilterSummary)})Changed(name);
        Refresh();
    }
    public string Search {get=>_search;set {_search=value ?? "";Changed();Refresh();}}
    public string Year {get=>_year;set {_year=value ?? "همه";Changed();Refresh();}}
    public string Period {get=>_period;set {_period=value ?? "همه";Changed();Refresh();}}
    public string Status {get=>_status;set {_status=value ?? "همه";Changed();Refresh();}}
    public bool OnlyProblems {get=>_problems;set {_problems=value;Changed();Refresh();}}
    public override bool HasUnsavedChanges=>false;
    public HistoricalSummaryViewModel(IHistoricalSummaryReader reader,IHistoricalSummaryImportStore? imports=null,Func<string,bool>? confirm=null,IInvoiceSummaryReader? summaries=null,IHistoricalInvoiceDetailReader? details=null,IHistoricalDetailImportStore? detailImports=null,IBusinessWorkflowStore? workflow=null,Func<string,bool>? confirmTax=null,IMasterDataStore? masterData=null,ILegacyHistoryImportStore? legacyImports=null,Func<string,bool>? confirmLegacy=null)
    {
        _legacyImports=legacyImports;LegacyImportAvailable=legacyImports?.CanImport==true;
        _confirmLegacy=confirmLegacy ?? (text=>ConfirmationDialogs.Ask(text,"افزودن سوابق از Excel"));
        _confirmTax=confirmTax ?? (text=>ConfirmationDialogs.Ask(text,"تأیید وضعیت اعلام"));
        _workflow=workflow;HasTaxWorkflow=workflow?.Available==true;
        _reader=reader;_imports=imports;_summaries=summaries;_details=details;_detailImports=detailImports;_masterData=masterData;DetailImportAvailable=detailImports?.CanImport==true;_confirm=confirm ?? (text=>ConfirmationDialogs.Ask(text,"تأیید واردکردن در DEMO"));
        ImportDetailsCommand=new AsyncCommand(ImportDetailsAsync,()=>CanImportDetails);
        ImportCommand=new AsyncCommand(ImportAsync,()=>CanImport);
        StoredCommand=new AsyncCommand(LoadStoredAsync,()=>!IsBusy && HasStoredSummaries);
        OpenRecordCommand=new ParameterCommand(value=> {if(value is HistoricalSummaryRow row && Rows.Contains(row))RecordOpenRequested?.Invoke(row);},()=>!IsBusy);
    }
    public override Task InitializeAsync()=>HasStoredSummaries ? LoadStoredAsync() : Task.CompletedTask;
    public Task ImportLegacyAsync(string path)=>RunAsync(async()=>
    {
        if(_legacyImports is null || !LegacyImportAvailable)throw new DataValidationException("افزودن سوابق در این محیط مجاز نیست.");
        ImportReport=ImportDetails=ImportBackupPath="";
        foreach(var name in new[]{nameof(ImportReport),nameof(ImportDetails),nameof(ImportBackupPath)})Changed(name);
        BusyMessage="در حال بررسی فایل قدیمی فاکتور کل؛ هنوز چیزی ثبت نشده است…";
        LegacyHistoryImportPlan plan;
        try {plan=await Task.Run(()=>_legacyImports.Prepare(path));}
        catch(DataValidationException error){ImportReport=new HistoricalImportResult(0,0,0,1,[]).Report;Changed(nameof(ImportReport));throw new DataValidationException(ImportReport+"؛ "+error.Message);}
        if(!_confirmLegacy($"{plan.Summary.Preview.Rows.Count} سابقه از «{System.IO.Path.GetFileName(plan.Summary.Path)}» افزوده شود؟\nجزئیات قابل خواندن: {plan.Details.Sheets.Count}؛ خلاصهٔ بدون برگه: {plan.Summary.Preview.Rows.Count-plan.Details.Sheets.Count}.\nسوابق موجود حفظ می‌شوند؛ تکرار یکسان رد و هر تعارض مانع ثبت کل فایل می‌شود. فیلد غایب ساخته نمی‌شود. ثبت خلاصه و جزئیات پس از پشتیبان معتبر یکپارچه است.")) {Warn("افزودن سوابق انجام نشد.");return;}
        BusyMessage="در حال تهیهٔ پشتیبان معتبر و ثبت یکپارچهٔ سوابق…";
        var result=await Task.Run(()=>_legacyImports.Import(plan));
        ImportReport=result.Report;ImportDetails=string.Join("\n",result.Details);ImportBackupPath=result.BackupPath;
        foreach(var name in new[]{nameof(ImportReport),nameof(ImportDetails),nameof(ImportBackupPath)})Changed(name);
        if(result.Errors>0)throw new DataValidationException(result.Report+"؛ هیچ سابقه‌ای افزوده نشد. "+result.Details.FirstOrDefault());
        if(result.Conflicts>0){Warn(result.Report+"؛ هیچ سابقه‌ای افزوده نشد. گزارش را بررسی کنید.");return;}
        ReadinessIssues=[];Changed(nameof(ReadinessIssues));
        await StoredAsync();Message=result.Report;
    },success:null);
    public Task OpenAsync(string path)=>RunAsync(async()=>
    {
        ImportReport=ImportDetails=ImportBackupPath=NumberingNotice="";ReadinessIssues=[];
        DetailImportReport=DetailImportMessages=DetailBackupPath="";
        foreach(var name in new[]{nameof(DetailImportReport),nameof(DetailImportMessages),nameof(DetailBackupPath)})Changed(name);
        foreach(var name in new[]{nameof(ImportReport),nameof(ImportDetails),nameof(ImportBackupPath),nameof(NumberingNotice)})Changed(name);
        SourcePath=path; Preview=null;DetailPreview=null;_plan=null;DataMode="پیش‌نمایش فایل انتخابی — هنوز وارد پایگاه داده نشده است."; Years=["همه"]; Rows=CollectionViewSource.GetDefaultView(Array.Empty<HistoricalSummaryRow>()); NotifyPreview();
        BusyMessage="در حال خواندن و اعتبارسنجی برگهٔ فاکتور کل…";
        var expected=string.Equals(System.IO.Path.GetFileName(path),"Tandis_100_Invoices_Clean.xlsx",StringComparison.OrdinalIgnoreCase) ? SummaryExpectation.CleanSample : null;
        if(_imports is not null) {_plan=await Task.Run(()=>_imports.Prepare(path));Preview=_plan.Preview;}
        else Preview=await Task.Run(()=>_reader.Read(path,expected));
        SetRows();
        if(_details is not null)
        {
            BusyMessage="در حال استخراج و تطبیق جزئیات برگه‌های شماره‌دار؛ فقط خواندنی…";
            DetailPreview=await Task.Run(()=>_details.Read(path,Preview));Changed(nameof(DetailPreview));Changed(nameof(ExtractionReport));
        }
        await AssessReadinessAsync();
    });
    private async Task AssessReadinessAsync()
    {
        if(Preview is null)return;
        if(_summaries is null || _masterData is null)
        {
            ReadinessIssues=[new(null,"بررسی تعارض با سوابق و نگاشت مشتری/کالا کامل نیست؛ اتصال فقط‌خواندنی به اطلاعات موجود در دسترس نیست.",HistoricalReadinessSeverity.Blocking)];
        }
        else
        {
            BusyMessage="در حال مقایسهٔ فقط‌خواندنی با سوابق و فهرست‌های فعلی…";
            try
            {
                var current=await Task.Run(()=>new {Records=_summaries.List().Rows,Customers=_masterData.SearchCustomers(""),Products=_masterData.SearchProducts("")});
                ReadinessIssues=HistoricalWorkbookReadiness.Assess(Preview,DetailPreview ?? new HistoricalDetailPreview(SourcePath,"",[],[]),current.Records,current.Customers,current.Products);
            }
            catch(Exception error) when(error is DataValidationException or System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                ReadinessIssues=[new(null,"خواندن فقط‌خواندنی سوابق/فهرست‌ها شکست خورد؛ تعارض شماره و نگاشت‌ها تأیید نشده‌اند. "+error.Message,HistoricalReadinessSeverity.Blocking)];
            }
        }
        Changed(nameof(ReadinessIssues));Changed(nameof(ReadinessReport));Changed(nameof(ConflictNotice));Changed(nameof(ValidationHeading));
    }
    private void SetRows(bool resetFilters=true)
    {
        if(Preview is null)return;
        var sorting=Rows.SortDescriptions.ToArray();
        if(resetFilters)
        {
        _year=_period=_status="همه"; _search=""; _problems=false;
        foreach(var filter in ColumnFilters)filter.Clear();
        }
        Changed(nameof(FilterSummary));
        Years=new[]{"همه"}.Concat(Preview.Rows.Where(r=>r.Year.HasValue).Select(r=>r.Year!.Value.ToString(CultureInfo.InvariantCulture)).Distinct().Order()).ToArray();
        Rows=new ListCollectionView(Preview.Rows.ToList()) {Filter=Filter};
        NotifyPreview();
        // DataGrid resets collection sorting when ItemsSource changes. Restore only
        // after binding notifications have installed the new collection and columns.
        if(!resetFilters)foreach(var sort in sorting)Rows.SortDescriptions.Add(sort);
        Refresh();
    }
    public Task LoadStoredAsync()=>RunAsync(async()=> {await StoredAsync();});
    public Task ImportDetailsAsync()=>RunAsync(async()=>
    {
        if(_detailImports is null || !DetailImportAvailable || DetailPreview is null || DetailPreview.FromStorage)throw new DataValidationException("ابتدا جزئیات فایل منبع را در DEMO تازه پیش‌نمایش کنید.");
        var approved=_detailImports.Prepare(DetailPreview);
        if(!_confirm(DetailPreview.Report+"\n\nجزئیات تاریخی این فایل در DEMO ذخیره شود؟\nفیلدهای غایب همچنان غایب می‌مانند. هر مغایرت، ابهام یا تعارض مانع ذخیرهٔ کل مجموعه می‌شود. پیش از تراکنش پشتیبان معتبر تهیه می‌شود؛ شماره‌ها و فاکتورهای برنامه تغییر نمی‌کنند.")) {Warn("ذخیرهٔ جزئیات انجام نشد.");return;}
        BusyMessage="در حال بررسی مجدد منبع، تهیهٔ پشتیبان معتبر و ذخیرهٔ یکپارچهٔ جزئیات…";
        var result=await Task.Run(()=>_detailImports.Import(approved,confirmed:true));
        DetailImportReport=result.Report;DetailImportMessages=string.Join("\n",result.Details);DetailBackupPath=result.BackupPath;
        foreach(var name in new[]{nameof(DetailImportReport),nameof(DetailImportMessages),nameof(DetailBackupPath)})Changed(name);
        if(result.Errors>0)throw new DataValidationException(result.Report+"؛ هیچ جزئیات جدیدی ذخیره نشد. "+result.Details.FirstOrDefault());
        if(result.Conflicts>0 || result.Rejected>0) {Warn(result.Report+"؛ هیچ جزئیات جدیدی ذخیره نشد. گزارش را بررسی کنید.");return;}
        await StoredAsync(false);Message=result.Report;
    },success:null);
    public Task ReloadStoredKeepingFiltersAsync()=>RunAsync(async()=>await StoredAsync(false));
    private async Task StoredAsync(bool resetFilters=true)
    {
        if(!HasStoredSummaries)return;
        Preview=await Task.Run(()=>_summaries is not null ? _summaries.List() : _imports!.List());_plan=null;SourcePath="";DetailPreview=null;
        DataMode=_summaries is null ? "سوابق تاریخی ذخیره‌شده؛ جزئیات و اقلام در صورت واردکردن، مستقل از Excel خوانده می‌شوند." : "نمای یکپارچهٔ فقط خواندنی — تاریخی: خلاصه و جزئیات در صورت ذخیره؛ برنامه: فاکتور کامل. پیش‌نویس‌ها نمایش داده نمی‌شوند. وضعیت اعلام دستی از ابطال داخلی جداست؛ ویرایش از دکمه‌های وضعیت اعلام انجام می‌شود.";
        NumberingNotice=_imports is null ? "" : await Task.Run(_imports.NumberingWarning);Changed(nameof(NumberingNotice));SetRows(resetFilters);
    }
    public Task ImportAsync()=>RunAsync(async()=>
    {
        if(_imports is null || _plan is null || Preview is null || Preview.Rejected>0 || Preview.Issues.Any(i=>i.IsError))throw new DataValidationException("ابتدا فایل بدون خطا را در DEMO اختصاصی پیش‌نمایش کنید.");
        if(!_confirm($"{Preview.Rows.Count} خلاصهٔ تاریخی با {Preview.Cancelled} ابطال و جمع معتبر {Preview.ValidTotal:N0} ریال در DEMO وارد شود؟\n\nپشتیبان معتبر پیش از ثبت ساخته می‌شود. اقلام ساخته نمی‌شوند و شمارندهٔ صدور تغییر نمی‌کند. هر تعارض، ثبت کل این فایل را متوقف می‌کند.")) {Warn("واردکردن انجام نشد.");return;}
        BusyMessage="در حال تهیه و اعتبارسنجی پشتیبان؛ سپس ثبت یکپارچهٔ خلاصه‌ها…";
        var result=await Task.Run(()=>_imports.Import(_plan));
        ImportReport=result.Report;ImportDetails=string.Join("\n",result.Details);ImportBackupPath=result.BackupPath;NumberingNotice=result.NumberingWarning;
        foreach(var name in new[]{nameof(ImportReport),nameof(ImportDetails),nameof(ImportBackupPath),nameof(NumberingNotice)})Changed(name);
        if(result.Errors>0)throw new DataValidationException(result.Report+"؛ هیچ ثبت ناقصی انجام نشد. "+result.Details.FirstOrDefault());
        if(result.Conflicts>0) {Warn(result.Report+"؛ هیچ ثبت ناقصی انجام نشد. جزئیات را بررسی کنید.");return;}
        await StoredAsync();Message=result.Report;
    },success:null);
    private bool Filter(object value)
    {
        var row=(HistoricalSummaryRow)value;
        return ColumnFilters.All(f=>f.Matches(row)) && (Year=="همه" || row.Year?.ToString(CultureInfo.InvariantCulture)==Year) &&
            (Period=="همه" || row.Period==Array.IndexOf(Periods.ToArray(),Period)) &&
            (Status=="همه" || row.TaxStatusDisplay==Status) && (!OnlyProblems || !row.Accepted) &&
            (Search.Length==0 || row.Cells.Where((_,index)=>index!=4).Append(row.TaxStatusDisplay).Any(c=>PersianInput.SearchKey(c).Contains(PersianInput.SearchKey(Search),StringComparison.OrdinalIgnoreCase)) || row.ExcelRow.ToString(CultureInfo.InvariantCulture)==PersianInput.NormalizeDigits(Search));
    }
    private void NotifyPreview()
    {
        foreach(var name in new[]{nameof(SourcePath),nameof(Preview),nameof(DetailPreview),nameof(ExtractionReport),nameof(ReadinessIssues),nameof(ReadinessReport),nameof(Years),nameof(Rows),nameof(Report),nameof(ValidationHeading),nameof(Search),nameof(Year),nameof(Period),nameof(Status),nameof(OnlyProblems),nameof(DataMode),nameof(CanImport),nameof(ConflictNotice)}) Changed(name);
        Refresh();
    }
    private void Refresh()
    {
        Rows.Refresh(); var visible=Rows.Cast<HistoricalSummaryRow>().ToArray();
        var valid=visible.Where(r=>r.Accepted && !r.Cancelled).ToArray();
        FilteredTotals=$"نمایش: {visible.Length} ردیف؛ فروش معتبر: {valid.Length}؛ مبلغ بدون ابطال و ردیف ردشده: {valid.Sum(r=>(decimal)r.Total!.Value).ToString("N0",CultureInfo.InvariantCulture)} ریال";
        Changed(nameof(FilteredTotals));
    }
    protected override void StateChanged() {base.StateChanged();Changed(nameof(CanImport));Changed(nameof(CanImportDetails));Changed(nameof(CanImportLegacy));}
}
