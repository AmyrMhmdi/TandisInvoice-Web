using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public sealed class InvoiceEditorViewModel : EditorViewModel
{
    private readonly IMasterDataStore _masters;
    private readonly IInvoiceStore _invoices;
    private readonly IBusinessWorkflowStore? _workflow;
    private readonly IInvoiceSummaryReader? _summaries;
    private readonly Func<string,bool> _confirmTax;
    private HistoricalSummaryRow? _taxRow;
    public string TaxStatusLabel=>_document.Status==InvoiceStatus.Cancelled ? "باطل شده" : string.IsNullOrEmpty(_taxRow?.Status) ? "ثبت نشده" : _taxRow.Status;
    public bool CanChangeTaxStatus=>_loaded && !IsBusy && !IsCorrecting && !_readOnlyEnvironment && IsIssued && _workflow?.Available==true && _taxRow is {IsDuplicate:false,Cancelled:false};
    public ICommand ReportTaxCommand {get;}
    public ICommand UnreportTaxCommand {get;}
    private async Task RefreshTaxAsync()
    {
        _taxRow=_summaries is null || _document.Id<=0 ? null : await Task.Run(()=>_summaries.List().Rows.SingleOrDefault(r=>r.Source==SummaryRecordSource.Application && r.ApplicationInvoiceId==_document.Id));
        Changed(nameof(TaxStatusLabel));Changed(nameof(CanChangeTaxStatus));
    }
    public Task ChangeTaxStatusAsync(string status)=>RunAsync(async()=>
    {
        if(!IsIssued || IsCorrecting || _readOnlyEnvironment || _workflow?.Available!=true || _taxRow is null || _taxRow.IsDuplicate || _taxRow.Cancelled)
            throw new DataValidationException("وضعیت مؤدیان این فاکتور قابل تغییر نیست.");
        var row=_taxRow;
        if(status is not ("اعلام شده" or "اعلام نشده"))throw new DataValidationException("وضعیت مؤدیان معتبر نیست.");
        if(!_confirmTax($"وضعیت مؤدیان فاکتور {_document.InvoiceNumber} از «{TaxStatusLabel}» به «{status}» تغییر کند؟\nاین فقط ثبت دستی است و چیزی به سامانهٔ مؤدیان یا Excel ارسال نمی‌شود. سابقهٔ اعلام‌شده و محدودیت اصلاح محفوظ می‌ماند."))return;
        await Task.Run(()=>_workflow.SetTaxStatus(row,status,row.Status,true));
        _document=await Task.Run(()=>_invoices.Get(_document.Id));
        await RefreshTaxAsync();await RefreshCorrectionsAsync();
        Message="وضعیت مؤدیان با حفظ سابقه ذخیره شد.";
    });
    public IReadOnlyList<CompanyBankAccount> BankAccounts {get;private set;}=[];
    public bool HasBankAccounts=>BankAccounts.Count>0;
    public long? SelectedBankAccountId {get;set;}
    private readonly IInvoiceCorrectionStore? _corrections;
    private readonly Func<string,bool> _confirmCorrection;
    public bool IsCorrecting {get;private set;}
    public string CorrectionReason {get;set;}="";
    public string CorrectionMessage {get;private set;}="";
    private bool _correctionAllowed;
    public bool CanBeginCorrection=>_loaded && !IsBusy && !IsCorrecting && !_readOnlyEnvironment && _correctionAllowed && IsIssued;
    public bool CanCommitCorrection=>IsCorrecting && !IsBusy;
    public bool CanEditMetadata=>CanEdit;
    public bool CanSaveDraft=>CanEdit && !IsCorrecting;
    public bool HasCorrectionHistory=>CorrectionHistory.Count>0;
    public IReadOnlyList<InvoiceCorrectionRecord> CorrectionHistory {get;private set;}=[];
    public InvoiceDetailPresentation? HistoryPresentation {get;private set;}
    public ICommand BeginCorrectionCommand {get;}
    public ICommand CommitCorrectionCommand {get;}
    public ICommand DiscardCorrectionCommand {get;}
    public ICommand ViewRevisionCommand {get;}
    private readonly string _summaryContext;
    public InvoiceDetailPresentation DetailPresentation=>InvoiceDetailPresentation.FromDocument(_document,_summaryContext,_document.Id>0 ? ()=>_invoices.Get(_document.Id) : null);
    public InvoiceDetailPresentation DraftPrintPresentation()
    {
        if(IsCorrecting || IsReadOnly)throw new DataValidationException("برای چاپ اصلاح، ابتدا نسخهٔ اصلاحی را ثبت یا کنار بگذارید.");
        var draft=BuildDocument();
        draft.Totals=InvoiceCalculator.Calculate(draft);
        draft.Items=draft.Items.Select(i=>i with {StoredAmounts=InvoiceCalculator.Calculate(i,draft.TaxBasisPoints)}).ToArray();
        if(BankAccounts.FirstOrDefault(a=>a.Id==SelectedBankAccountId) is { } account)
        {
            var company=JsonSerializer.Deserialize<CompanySettings>(draft.CompanySnapshotJson) ?? new();
            draft.CompanySnapshotJson=JsonSerializer.Serialize(company with {BankName=account.BankName,IBAN=account.IBAN,CardNumber=account.CardNumber,BankInformation=account.Information});
        }
        return InvoiceDetailPresentation.FromDocument(draft);
    }
    private readonly bool _readOnlyEnvironment;
    private readonly IExcelSynchronization? _excel;
    public bool HasExcelService => _document.RequiresRevisedOutput || _excel is not null || _document.ExcelSync is not null;
    public bool HasExcelAttention => _document.RequiresRevisedOutput || _document.ExcelSync is {State: ExcelSyncState.Pending or ExcelSyncState.Failed} || _document.ExcelSync?.NeedsRecovery == true || !string.IsNullOrWhiteSpace(ExcelSyncError);
    public string ExcelAttention => !string.IsNullOrWhiteSpace(ExcelSyncError) ? ExcelSyncError : _document.ExcelSync?.NeedsRecovery == true ? "ثبت Excel ناتمام است؛ جزئیات و تلاش مجدد را بررسی کنید." : ExcelStatusLabel;
    public string ExcelStatusLabel => _document.RequiresRevisedOutput ? "اصلاح‌شده؛ خروجی جدید از نسخهٔ جاری بگیرید — ثبت در Excel قدیمی مجاز نیست" : _document.ExcelSync?.Label ?? "ثبت‌شده در برنامه؛ خروجی Excel اختیاری است";
    public string ExcelSyncError => _document.ExcelSync?.Error ?? "";
    public string ExcelWorkbookPath => _document.ExcelSync?.WorkbookPath ?? "";
    public bool CanSyncExcel => !_document.RequiresRevisedOutput && !_readOnlyEnvironment && _loaded && !IsBusy && _excel is not null && IsReadOnly && (IsIssued || _document.ExcelSync?.NeedsRecovery == true) && _document.ExcelSync?.State != ExcelSyncState.Completed;
    public ICommand SyncExcelCommand { get; }

    private readonly long? _openId;
    private readonly Func<IssuePreview, bool> _confirmIssue;
    private readonly Func<InvoiceDocument, string?> _requestCancellation;
    private readonly Action<long>? _openInvoice;
    private string _baseline = "", _dateText = "", _contract = "", _description = "", _notes = "";
    private Customer? _selectedCustomer;
    private bool _loaded;
    private InvoiceDocument _document = new();
    private string _proposedNumber = "";
    private int _numberCheckVersion;
    public string NumberValidationError {get;private set;}="";
    public bool IsNumberChecking {get;private set;}
    public Task NumberValidationTask {get;private set;}=Task.CompletedTask;
    public string ProposedNumberText { get => _proposedNumber; set { _proposedNumber = value; Changed(); if(_loaded)NumberValidationTask=ValidateNumberAsync(); } }
    public bool CanIssue=>CanEdit && !IsCorrecting && !IsNumberChecking && NumberValidationError.Length==0;
    public async Task ValidateNumberAsync()
    {
        var version=++_numberCheckVersion;
        if(IsReadOnly) {NumberValidationError="";IsNumberChecking=false;NumberValidationChanged();return;}
        IsNumberChecking=true;NumberValidationChanged();string error="";
        try {var value=_document with {ProposedInvoiceNumber=ParseProposedNumber()};await Task.Run(()=>_invoices.CheckNumber(value));}
        catch(DataValidationException e) {error=e.Message;}
        catch(Exception) {error="بررسی شماره انجام نشد؛ دسترسی به پایگاه داده را بررسی کنید. صدور دوباره شماره را کنترل می‌کند.";}
        if(version!=_numberCheckVersion)return;
        NumberValidationError=error;IsNumberChecking=false;NumberValidationChanged();
    }
    private void NumberValidationChanged() {Changed(nameof(NumberValidationError));Changed(nameof(IsNumberChecking));Changed(nameof(CanIssue));StateChanged();}
    public bool CanEditNumber => CanEdit && _document.InvoiceNumber is null;
    public string NumberInputCaption => _document.InvoiceNumber is null ? "شمارهٔ فاکتور پیشنهادی" : "شمارهٔ نهایی فاکتور";
    public string NumberHelp => _document.InvoiceNumber is null ? "تا پیش از صدور می‌توانید شماره را تغییر دهید؛ ذخیرهٔ پیش‌نویس شماره را مصرف نمی‌کند." : "شمارهٔ نهایی ثبت شده و قابل تغییر نیست.";
    public ObservableCollection<Customer> Customers { get; } = [];
    public ObservableCollection<Product> Products { get; } = [];
    public ObservableCollection<InvoiceLineViewModel> Items { get; } = [];
    public CustomerSnapshot Customer { get; private set; } = new();
    public Customer? SelectedCustomer
    {
        get => _selectedCustomer;
        set { _selectedCustomer = value; Changed(); if (value is not null && !IsReadOnly) { Customer = CustomerSnapshot.From(value); CustomerChanged(); } }
    }
    public string DateText { get => _dateText; set { _dateText = value; Changed(); Changed(nameof(PeriodLabel)); } }
    public string ContractNumber { get => _contract; set { _contract = value; Changed(); } }
    public string Description { get => _description; set { _description = value; Changed(); } }
    public string Notes { get => _notes; set { _notes = value; Changed(); } }
    public SaleType SaleType { get; set; }
    public IReadOnlyList<KeyValuePair<SaleType, string>> SaleTypes { get; } = [new(SaleType.Cash, "نقدی"), new(SaleType.Credit, "غیر نقدی")];
    public int TaxBasisPoints => _document.TaxBasisPoints;
    public string TaxRateLabel => (_document.TaxBasisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "٪";
    public string NumberLabel => _document.InvoiceNumber is { } number ? "شماره فاکتور: " + number : "شماره پس از صدور تعیین می‌شود";
    public string StateLabel => _readOnlyEnvironment ? "محیط بازیابی — فقط مشاهده / صدور غیرفعال" : _document.Status == InvoiceStatus.Cancelled ? "فاکتور باطل‌شده — فقط مشاهده" : IsCorrecting ? "فاکتور صادرشده — اصلاح با حفظ شماره" : IsReadOnly ? "فاکتور صادرشده — فقط مشاهده" : "پیش‌نویس — قابل ویرایش";
    public bool IsIssued => _document.Status == InvoiceStatus.Issued;
    public bool IsCancelled => _document.Status == InvoiceStatus.Cancelled;
    public bool CanCancel => !IsCorrecting && !_readOnlyEnvironment && _loaded && IsIssued && !IsBusy;
    public bool CanCreateReplacement => !IsCorrecting && !_readOnlyEnvironment && _loaded && IsCancelled && !IsBusy;
    public bool HasParent => _document.ReplacesInvoice is not null;
    public InvoiceReference? ReplacesInvoice => _document.ReplacesInvoice;
    public IReadOnlyList<InvoiceReference> Replacements => _document.Replacements;
    public bool HasReplacements => Replacements.Count > 0;
    public string CancellationSummary
    {
        get
        {
            if (!IsCancelled) return "";
            var when = _document.CancelledAt ?? "";
            if (DateTimeOffset.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            { var local = time.ToLocalTime(); when = InvoiceDates.ToPersian(DateOnly.FromDateTime(local.DateTime)) + " " + local.ToString("HH:mm", CultureInfo.InvariantCulture); }
            return $"علت ابطال: {_document.CancellationReason}\nزمان ابطال: {when}\nثبت‌کننده: {_document.CancelledBy}";
        }
    }
    public bool IsReadOnly => _readOnlyEnvironment || (_document.Status != InvoiceStatus.Draft && !IsCorrecting);
    public bool IsDraftEditorVisible => !IsReadOnly;
    public bool CanEdit => _loaded && !IsReadOnly && !IsBusy;
    public long InvoiceId => _document.Id;
    public InvoiceTotals? Totals { get; private set; } = InvoiceTotals.Zero;
    public string GrossLabel => Format(Totals?.Gross);
    public string DiscountLabel => Format(Totals?.Discount);
    public string NetLabel => Format(Totals?.Net);
    public string TaxLabel => Format(Totals?.Tax);
    public string FinalLabel => Format(Totals?.Final);
    public string AmountInWords => Totals is null ? "مقادیر ردیف‌ها را اصلاح کنید." : PersianNumberWords.ToRials(Totals.Final);
    // Hide only the redundant initial empty-invoice zero, never a legitimate zero-priced invoice.
    public bool ShowAmountWords => Items.Count > 0 || Totals is not {Final: 0};
    public string TotalsError { get; private set; } = "";
    public string CustomerSummary => Customer.CustomerId is null ? "خریدار را از فهرست انتخاب کنید." : string.Join("\n", new[]
    {
        Customer.Name, string.Join("  |  ", new[] { Customer.City, Customer.Phone }.Where(s => !string.IsNullOrWhiteSpace(s))),
        Customer.Address, string.IsNullOrWhiteSpace(Customer.NationalIdentifier) ? "" : (Customer.PersonType=="Natural" ? "کد ملی: " : "شناسهٔ ملی: ") + Customer.NationalIdentifier,
        string.IsNullOrWhiteSpace(Customer.PostalCode) ? "" : "کد پستی: " + Customer.PostalCode
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public event Action<InvoiceItemEditorViewModel>? ItemEditRequested;
    public event Action<CustomerSnapshotEditorViewModel>? SnapshotEditRequested;
    public string PeriodLabel
    {
        get
        {
            try { var value = InvoiceDates.ReportingPeriod(InvoiceDates.ParsePersian(DateText)); return $"سال {value.Year} — دورهٔ {new[] { "اول", "دوم", "سوم", "چهارم" }[value.Period-1]}"; }
            catch (DataValidationException) { return "تاریخ معتبر وارد کنید."; }
        }
    }
    public override bool HasUnsavedChanges => _loaded && !IsReadOnly && Signature() != _baseline;
    public ICommand AddItemCommand { get; }
    public ICommand EditItemCommand { get; }
    public ICommand EditSnapshotCommand { get; }
    public ICommand RemoveItemCommand { get; }
    public ICommand SaveDraftCommand { get; }
    public ICommand IssueCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand CancelInvoiceCommand { get; }
    public ICommand CreateReplacementCommand { get; }
    public ICommand OpenRelatedCommand { get; }

    public InvoiceEditorViewModel(IMasterDataStore masters, IInvoiceStore invoices, long? openId = null,
        Func<IssuePreview, bool>? confirmIssue = null, Action? back = null, Action<long>? openInvoice = null,
        Func<InvoiceDocument, string?>? requestCancellation = null, IExcelSynchronization? excel = null, bool readOnlyEnvironment = false,string summaryContext="",IInvoiceCorrectionStore? corrections=null,Func<string,bool>? confirmCorrection=null,IBusinessWorkflowStore? workflow=null,IInvoiceSummaryReader? summaries=null,Func<string,bool>? confirmTax=null)
    {
        _workflow=workflow;
        _summaries=summaries;_confirmTax=confirmTax ?? (text=>ConfirmationDialogs.Ask(text,"تغییر وضعیت مؤدیان"));
        ReportTaxCommand=new AsyncCommand(()=>ChangeTaxStatusAsync("اعلام شده"),()=>CanChangeTaxStatus);
        UnreportTaxCommand=new AsyncCommand(()=>ChangeTaxStatusAsync("اعلام نشده"),()=>CanChangeTaxStatus);
        _summaryContext=summaryContext;
        _corrections=corrections;_confirmCorrection=confirmCorrection ?? (text=>ConfirmationDialogs.Ask(text,"تأیید اصلاح هم‌شماره"));
        BeginCorrectionCommand=new RelayCommand(BeginCorrection,()=>CanBeginCorrection);
        CommitCorrectionCommand=new AsyncCommand(CommitCorrectionAsync,()=>CanCommitCorrection);
        DiscardCorrectionCommand=new AsyncCommand(DiscardCorrectionAsync,()=>IsCorrecting && !IsBusy);
        ViewRevisionCommand=new ParameterCommand(value=> {if(value is InvoiceDocument document) {HistoryPresentation=InvoiceDetailPresentation.FromDocument(document,"نسخهٔ تاریخی اصلاح — فقط خواندنی");Changed(nameof(HistoryPresentation));}},()=>!IsBusy && !IsCorrecting);
        _readOnlyEnvironment = readOnlyEnvironment; _excel = excel; SyncExcelCommand = new AsyncCommand(SyncExcelAsync, () => CanSyncExcel);
        _masters = masters; _invoices = invoices; _openId = openId; _confirmIssue = confirmIssue ?? ConfirmationDialogs.Issue;
        _openInvoice = openInvoice; _requestCancellation = requestCancellation ?? ConfirmationDialogs.CancelInvoice;
        AddItemCommand = new RelayCommand(() => ItemEditRequested?.Invoke(CreateItemEditor()), () => CanEdit);
        EditItemCommand = new ParameterCommand(value => { if (value is InvoiceLineViewModel row && Items.Contains(row)) ItemEditRequested?.Invoke(CreateItemEditor(row)); }, () => CanEdit);
        EditSnapshotCommand = new RelayCommand(() => SnapshotEditRequested?.Invoke(CreateSnapshotEditor()), () => CanEdit && Customer.CustomerId is not null);
        RemoveItemCommand = new ParameterCommand(value => { if (value is InvoiceLineViewModel row) { row.CalculationChanged -= RowChanged; Items.Remove(row); Recalculate(); } }, () => CanEdit);
        SaveDraftCommand = new AsyncCommand(SaveDraftAsync, () => CanSaveDraft);
        IssueCommand = new AsyncCommand(IssueAsync, () => CanIssue);
        BackCommand = new RelayCommand(() => back?.Invoke(), () => !IsBusy);
        CancelInvoiceCommand = new AsyncCommand(CancelInvoiceAsync, () => CanCancel);
        CreateReplacementCommand = new AsyncCommand(CreateReplacementAsync, () => CanCreateReplacement);
        OpenRelatedCommand = new ParameterCommand(value => { if (value is long id) _openInvoice?.Invoke(id); }, () => !IsBusy && _openInvoice is not null);
    }

    public override Task InitializeAsync() => RunAsync(async () =>
    {
        var settings = await Task.Run(_masters.GetCompanySettings);
        _document = _openId is { } id ? await Task.Run(() => _invoices.Get(id)) : new InvoiceDocument
        { TaxBasisPoints = settings.DefaultTaxBasisPoints, CompanySnapshotJson = JsonSerializer.Serialize(settings) };
        Customer = _document.Customer with { }; DateText = InvoiceDates.ToPersian(_document.Date);
        if(_workflow?.Available==true)
        {
            BankAccounts=await Task.Run(_workflow.BankAccounts);SelectedBankAccountId=_document.BankAccountId ?? (_document.Status==InvoiceStatus.Draft ? BankAccounts.FirstOrDefault(a=>a.IsDefault)?.Id : null);
            Changed(nameof(BankAccounts));Changed(nameof(SelectedBankAccountId));Changed(nameof(HasBankAccounts));
        }
        ProposedNumberText = _document.InvoiceNumber ?? (_document.ProposedInvoiceNumber ?? settings.NextInvoiceNumber)?.ToString(CultureInfo.InvariantCulture) ?? "";
        ContractNumber = _document.ContractNumber; Description = _document.Description; Notes = _document.Notes; SaleType = _document.SaleType;
        await LoadCustomersAsync(); await LoadProductsAsync();
        foreach (var old in Items) old.CalculationChanged -= RowChanged;
        Items.Clear();
        foreach (var line in _document.Items) AddRow(line);
        _loaded = true;
        if(!IsReadOnly && _document.ProposedInvoiceNumber is null && _document.InvoiceNumber is null)
        {
            try {ProposedNumberText=await Task.Run(()=>_invoices.CheckNumber(_document));}
            catch(DataValidationException) { /* The field below explains invalid/missing configuration. */ }
        }
        NumberValidationTask=ValidateNumberAsync();await NumberValidationTask;
        CustomerChanged(); Changed(nameof(SaleType)); Changed(nameof(TaxRateLabel)); Changed(nameof(NumberLabel)); Changed(nameof(StateLabel)); Changed(nameof(IsReadOnly)); Changed(nameof(NumberInputCaption)); Changed(nameof(NumberHelp));
        Recalculate(); _baseline = Signature();
        LifecycleChanged();
        await RefreshCorrectionsAsync();
        await RefreshTaxAsync();
    });

    private async Task RefreshCorrectionsAsync()
    {
        if(_corrections is null || _document.Id<=0)return;
        var state=await Task.Run(()=>_corrections.Access(_document.Id));
        _correctionAllowed=state.Allowed;CorrectionMessage=_document.Status==InvoiceStatus.Draft ? "" : state.Message;
        CorrectionHistory=await Task.Run(()=>_corrections.History(_document.Id));
        Changed(nameof(CorrectionMessage));Changed(nameof(CorrectionHistory));Changed(nameof(HasCorrectionHistory));StateChanged();
    }
    private void BeginCorrection()
    {
        if(!CanBeginCorrection)return;
        IsCorrecting=true;CorrectionReason="";HistoryPresentation=null;Changed(nameof(HistoryPresentation));
        foreach(var row in Items)row.CalculationChanged-=RowChanged;
        Items.Clear();foreach(var line in _document.Items)AddRow(line with {StoredAmounts=null});
        Recalculate();CorrectionStateChanged();
    }
    private void CorrectionStateChanged()
    {
        foreach(var name in new[]{nameof(IsCorrecting),nameof(CorrectionReason),nameof(IsReadOnly),nameof(IsDraftEditorVisible),nameof(StateLabel),nameof(CanEditMetadata),nameof(CanSaveDraft)})Changed(name);
        StateChanged();
    }
    public Task CommitCorrectionAsync()=>RunAsync(async()=>
    {
        if(!IsCorrecting || _corrections is null)throw new DataValidationException("حالت اصلاح فعال نیست.");
        if(string.IsNullOrWhiteSpace(CorrectionReason))throw new DataValidationException("علت اصلاح را وارد کنید.");
        var reason=CorrectionReason.Trim();
        var value=BuildDocument();var total=InvoiceCalculator.Calculate(value);
        if(!_confirmCorrection($"فاکتور شمارهٔ {_document.InvoiceNumber} با همان شماره اصلاح شود؟\nمبلغ قبلی: {PersianInput.FormatRials(_document.Totals.Final)} ریال\nمبلغ جدید: {PersianInput.FormatRials(total.Final)} ریال\nعلت: {reason}\nنسخهٔ قبلی و حساب بانکی محفوظ می‌مانند و پشتیبان تأییدشده ساخته می‌شود. خروجی چاپ/PDF جدید را از نسخهٔ جاری بگیرید.")) {Warn("اصلاح ثبت نشد؛ تغییرات برای بررسی باقی مانده‌اند.");return;}
        BusyMessage="در حال بررسی پشتیبان و ذخیرهٔ اصلاح…";
        var saveTiming=Stopwatch.StartNew();
        _document=await Task.Run(()=>_corrections.Correct(value,reason,true));
        Trace.WriteLine($"InvoiceCorrection.UI.SaveAwait: {saveTiming.Elapsed.TotalMilliseconds:F1} ms");saveTiming.Restart();
        BusyMessage="در حال به‌روزرسانی نسخه و تاریخچه…";
        IsCorrecting=false;CorrectionStateChanged();
        foreach(var row in Items)row.CalculationChanged-=RowChanged;Items.Clear();foreach(var line in _document.Items)AddRow(line);
        Recalculate();_baseline=Signature();LifecycleChanged();await RefreshCorrectionsAsync();Message="اصلاح ثبت شد؛ خروجی جدید را از نسخهٔ جاری بگیرید.";
        Trace.WriteLine($"InvoiceCorrection.UI.Refresh: {saveTiming.Elapsed.TotalMilliseconds:F1} ms");
    },success:null);
    public async Task DiscardCorrectionAsync()
    {
        if(!IsCorrecting)return;IsCorrecting=false;CorrectionStateChanged();await InitializeAsync();
    }

    private async Task LoadCustomersAsync()
    {
        var values = await Task.Run(() => _masters.SearchCustomers());
        Customers.Clear(); foreach (var value in values.Where(v => v.IsActive)) Customers.Add(value);
    }
    private async Task LoadProductsAsync()
    {
        var values = await Task.Run(() => _masters.SearchProducts());
        Products.Clear(); foreach (var value in values.Where(v => v.IsActive)) Products.Add(value);
    }
    private void AddRow(InvoiceLine line)
    {
        var row = new InvoiceLineViewModel(line, () => TaxBasisPoints, IsReadOnly);
        row.CalculationChanged += RowChanged; Items.Add(row); Recalculate();
    }
    public InvoiceItemEditorViewModel CreateItemEditor(InvoiceLineViewModel? original = null)
    {
        if (!CanEdit) throw new DataValidationException("این فاکتور قابل ویرایش نیست.");
        var line = original?.ToLine() ?? new InvoiceLine();
        return new(_masters, line, TaxBasisPoints, original is null, edited =>
        {
            if (!CanEdit) throw new DataValidationException("این فاکتور قابل ویرایش نیست.");
            if (original is null) AddRow(edited);
            else
            {
                var index = Items.IndexOf(original);
                if (index < 0) throw new DataValidationException("ردیف فاکتور یافت نشد.");
                original.CalculationChanged -= RowChanged;
                var replacement = new InvoiceLineViewModel(edited, () => TaxBasisPoints);
                replacement.CalculationChanged += RowChanged; Items[index] = replacement; Recalculate();
            }
        }, customerId: Customer.CustomerId, prices: _document.Status == InvoiceStatus.Draft && original is null ? _invoices as ICustomerSalePriceReader : null);
    }
    public CustomerSnapshotEditorViewModel CreateSnapshotEditor()
    {
        if (!CanEdit || Customer.CustomerId is null) throw new DataValidationException("ابتدا خریدار را انتخاب کنید.");
        return new(Customer, edited => { if (CanEdit) { Customer = edited with { }; CustomerChanged(); } });
    }
    private void CustomerChanged() { Changed(nameof(Customer)); Changed(nameof(CustomerSummary)); StateChanged(); }
    private void RowChanged(object? sender, EventArgs e) => Recalculate();
    private void Recalculate()
    {
        TotalsError = "";
        try
        {
            if (IsReadOnly) Totals = _document.Totals;
            else if (Items.Any(row => row.Amounts is null)) { Totals = null; TotalsError = "مقادیر نامعتبر در ردیف‌های کالا را اصلاح کنید."; }
            else Totals = InvoiceCalculator.Sum(Items.Select(row => row.Amounts!));
        }
        catch (DataValidationException exception) { Totals = null; TotalsError = exception.Message; }
        Changed(nameof(Totals)); Changed(nameof(TotalsError)); Changed(nameof(GrossLabel)); Changed(nameof(DiscountLabel)); Changed(nameof(NetLabel));
        Changed(nameof(TaxLabel)); Changed(nameof(FinalLabel)); Changed(nameof(AmountInWords));
        Changed(nameof(ShowAmountWords));
    }
    private InvoiceDocument BuildDocument() => _document with
    {
        Date = InvoiceDates.ParsePersian(DateText), Customer = Customer with { }, ContractNumber = ContractNumber, Description = Description,
        BankAccountId=IsCorrecting ? _document.BankAccountId : SelectedBankAccountId ?? _document.BankAccountId,
        Notes = Notes, SaleType = SaleType, Items = Items.Select(row => row.ToLine()).ToList(),
        ProposedInvoiceNumber = _document.InvoiceNumber is not null ? _document.ProposedInvoiceNumber : ParseProposedNumber()
    };
    private long? ParseProposedNumber()
    {
        if (string.IsNullOrWhiteSpace(ProposedNumberText)) return null;
        if (!long.TryParse(PersianInput.NormalizeDigits(ProposedNumberText), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
            throw new DataValidationException("شمارهٔ فاکتور باید یک عدد صحیح مثبت و در محدودهٔ مجاز باشد.");
        return number;
    }
    public Task SaveDraftAsync() => RunAsync(async () =>
    {
        BusyMessage="در حال ذخیرهٔ پیش‌نویس فاکتور…";
        var value = BuildDocument();
        _document = await Task.Run(() => _invoices.SaveDraft(value));
        // A check captured before saving refers to the old draft revision. Start a
        // new version so its late result cannot replace validation of this save.
        NumberValidationTask=ValidateNumberAsync();await NumberValidationTask;
        _baseline = Signature(); Changed(nameof(InvoiceId)); Changed(nameof(NumberLabel));
    }, "پیش‌نویس با موفقیت ذخیره شد؛ شمارهٔ نهایی تخصیص نیافته است.");

    public Task IssueAsync() => RunAsync(async () =>
    {
        BusyMessage="در حال بررسی شماره و اطلاعات فاکتور…";
        var value = BuildDocument();
        var preview = await Task.Run(() => _invoices.PreviewIssue(value));
        if (!_confirmIssue(preview)) { Warn("صدور فاکتور انجام نشد."); return; }
        BusyMessage="در حال ثبت امن فاکتور… لطفاً صبر کنید.";
        _document = await Task.Run(() => _invoices.Issue(value, preview.InvoiceNumber));
        ProposedNumberText = _document.InvoiceNumber ?? ProposedNumberText;
        foreach (var old in Items) old.CalculationChanged -= RowChanged;
        Items.Clear();
        foreach (var line in _document.Items) AddRow(line);
        Changed(nameof(IsReadOnly)); Changed(nameof(NumberLabel)); Changed(nameof(StateLabel)); Changed(nameof(InvoiceId));
        Changed(nameof(NumberInputCaption)); Changed(nameof(NumberHelp));
        Recalculate(); _baseline = Signature();
        Message = $"فاکتور شماره {_document.InvoiceNumber} با موفقیت صادر شد.";
        LifecycleChanged();
        await RefreshTaxAsync();
    }, success: null);

    public Task SyncExcelAsync() => RunAsync(async () =>
    {
        BusyMessage="در حال پشتیبان‌گیری و اعتبارسنجی ثبت در Excel…";
        if (_excel is null || !IsReadOnly) throw new DataValidationException("ابتدا فاکتور را صادر و فایل Excel آزمایشی را متصل کنید.");
        _document.ExcelSync = await Task.Run(() => _excel.Synchronize(_document.Id)); ExcelChanged();
        if (_document.ExcelSync.State != ExcelSyncState.Completed) throw new DataValidationException(_document.ExcelSync.Error);
    }, "همگام‌سازی Excel آزمایشی اعتبارسنجی و کامل شد.");
    private void ExcelChanged()
    {
        Changed(nameof(HasExcelService));
        Changed(nameof(HasExcelAttention)); Changed(nameof(ExcelAttention));
        Changed(nameof(ExcelStatusLabel)); Changed(nameof(ExcelSyncError)); Changed(nameof(ExcelWorkbookPath)); Changed(nameof(CanSyncExcel));
    }

    public Task CancelInvoiceAsync() => RunAsync(async () =>
    {
        if(IsCorrecting)throw new DataValidationException("ابتدا اصلاح باز را ثبت یا کنار بگذارید.");
        if (!IsIssued) throw new DataValidationException("فقط فاکتور صادرشده قابل ابطال است.");
        var reason = _requestCancellation(_document);
        if (reason is null) { Warn("ابطال فاکتور انجام نشد."); return; }
        _document = await Task.Run(() => _invoices.Cancel(_document.Id, _document.Revision, reason));
        LifecycleChanged();
        await RefreshTaxAsync();
        Message = $"فاکتور شماره {_document.InvoiceNumber} با موفقیت باطل شد؛ شماره و سوابق آن حفظ شدند.";
    }, success: null);

    public async Task CreateReplacementAsync()
    {
        InvoiceDocument? replacement = null;
        await RunAsync(async () =>
        {
            if (!IsCancelled) throw new DataValidationException("ابتدا فاکتور صادرشده را باطل کنید.");
            replacement = await Task.Run(() => _invoices.CreateReplacement(_document.Id));
            _document.Replacements = [.._document.Replacements, new(replacement.Id, null, InvoiceStatus.Draft)];
            LifecycleChanged(); Message = "پیش‌نویس جایگزین ایجاد شد؛ شمارهٔ نهایی هنگام صدور تعیین می‌شود.";
        }, success: null);
        if (replacement is not null) _openInvoice?.Invoke(replacement.Id);
    }
    private void LifecycleChanged()
    {
        Changed(nameof(TaxStatusLabel));Changed(nameof(CanChangeTaxStatus));
        Changed(nameof(IsDraftEditorVisible));
        ExcelChanged();
        Changed(nameof(IsIssued)); Changed(nameof(IsCancelled)); Changed(nameof(StateLabel)); Changed(nameof(CancellationSummary));
        Changed(nameof(HasParent)); Changed(nameof(ReplacesInvoice)); Changed(nameof(Replacements)); Changed(nameof(HasReplacements));
        StateChanged();
    }

    private string Signature() => JsonSerializer.Serialize(new { ProposedNumberText, DateText, ContractNumber, Description, Notes, SaleType, Customer,SelectedBankAccountId,
        Items = Items.Select(row => new { row.ProductId, row.ProductName, row.ProductCode, row.Sstid, row.Unit, row.QuantityText, row.PriceText, row.DiscountText }) });
    protected override void StateChanged() { base.StateChanged(); Changed(nameof(CanChangeTaxStatus)); Changed(nameof(CanEdit)); Changed(nameof(CanEditNumber)); Changed(nameof(CanCancel)); Changed(nameof(CanCreateReplacement)); Changed(nameof(CanSyncExcel));Changed(nameof(CanIssue));Changed(nameof(DetailPresentation));Changed(nameof(CanBeginCorrection));Changed(nameof(CanCommitCorrection));Changed(nameof(CanEditMetadata));Changed(nameof(CanSaveDraft)); }
    private static string Format(long? value) => value is null ? "—" : PersianInput.FormatRials(value.Value);
}

public sealed class ParameterCommand(Action<object?> execute, Func<bool> canExecute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => canExecute();
    public void Execute(object? parameter) { if (CanExecute(parameter)) execute(parameter); }
}
