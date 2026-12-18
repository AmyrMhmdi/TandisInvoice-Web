using System.Globalization;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class SettingsViewModel : EditorViewModel
{
    private readonly IBusinessWorkflowStore? _workflow;
    public bool HasBankAccountsFeature {get;}
    public bool ShowLegacyBankFields=>!HasBankAccountsFeature;
    public IReadOnlyList<CompanyBankAccount> BankAccounts {get;private set;}=[];
    private CompanyBankAccount? _selectedBank;
    private CompanyBankAccount _originalBank=new();
    public CompanyBankAccount BankEditor {get;private set;}=new();
    public string BankIbanDigits
    {
        get=>PersianInput.IbanDigitsForEditing(BankEditor.IBAN);
        set {BankEditor.IBAN=string.IsNullOrEmpty(value) ? "" : "IR"+value;Changed();}
    }
    public CompanyBankAccount? SelectedBank {get=>_selectedBank;set
    {
        if(BankEditor!=_originalBank && !ConfirmationDialogs.Ask("تغییرات ذخیره‌نشدهٔ حساب کنار گذاشته شود؟","تغییر حساب")) {Changed();return;}
        _selectedBank=value;BankEditor=value is null ? new() : value with {};_originalBank=BankEditor with {};Changed();Changed(nameof(BankEditor));Changed(nameof(BankIbanDigits));
    }}
    public ICommand NewBankCommand {get;}
    public ICommand EditBankCommand {get;}
    public event EventHandler? BankEditRequested;
    private CompanyBankAccount? _bankBeforeEdit;
    public void BeginBankEdit(bool create)
    {
        if(!CanEdit || !HasBankAccountsFeature || (!create && SelectedBank is null))return;
        _bankBeforeEdit=SelectedBank;
        Message="";
        if(create)SelectedBank=null;
        BankEditRequested?.Invoke(this,EventArgs.Empty);
    }
    public void CancelBankEdit()
    {
        _selectedBank=_bankBeforeEdit;BankEditor=_selectedBank is null ? new() : _selectedBank with {};_originalBank=BankEditor with {};
        Message="";
        Changed(nameof(SelectedBank));Changed(nameof(BankEditor));Changed(nameof(BankIbanDigits));
    }
    public ICommand SaveBankCommand {get;}
    public Task SaveBankAsync()=>RunAsync(async()=>
    {
        if(_workflow is null || !HasBankAccountsFeature)throw new DataValidationException("حساب‌های متعدد در این پایگاه فعال نیست.");
        var value=BankEditor with {};var saved=await Task.Run(()=>_workflow.SaveBankAccount(value));BankEditor=saved with {};_originalBank=saved with {};BankAccounts=await Task.Run(_workflow.BankAccounts);Changed(nameof(BankAccounts));SelectedBank=BankAccounts.Single(a=>a.Id==saved.Id);
    },"حساب ذخیره شد.");
    private readonly IMasterDataStore _store;
    private readonly IExcelSynchronization? _excel;
    public bool HasExcelService => _excel is not null;
    public string TestOutputDirectory { get; }
    public string ExcelWorkbookPath { get; private set; } = "";
    public string ExcelConnectionStatus { get; private set; } = "حالت TEST — اتصال بررسی نشده است.";
    public ICommand CheckExcelCommand { get; }

    private CompanySettings _original = new();
    private string _originalTax = "0";
    private string _originalIbanDigits = "";
    private string _originalNextNumber = "";
    public CompanySettings Editor { get; private set; } = new();
    public string TaxPercentage { get; set; } = "0";
    public string IbanDigits { get; set; } = "";
    public string NextInvoiceNumberText { get; set; } = "";
    public bool IsLoaded { get; private set; }
    public bool CanEdit => IsLoaded && !IsBusy;
    public override bool HasUnsavedChanges => IsLoaded && (BankEditor!=_originalBank || Editor != _original || TaxPercentage != _originalTax || IbanDigits != _originalIbanDigits || NextInvoiceNumberText != _originalNextNumber);
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ReloadCommand { get; }

    public SettingsViewModel(IMasterDataStore store, IExcelSynchronization? excel = null, string testOutputDirectory = "",IBusinessWorkflowStore? workflow=null)
    {
        _workflow=workflow;HasBankAccountsFeature=workflow?.Available==true;
        NewBankCommand=new RelayCommand(()=>BeginBankEdit(true),()=>CanEdit && HasBankAccountsFeature);
        EditBankCommand=new RelayCommand(()=>BeginBankEdit(false),()=>CanEdit && HasBankAccountsFeature && SelectedBank is not null);
        SaveBankCommand=new AsyncCommand(SaveBankAsync,()=>CanEdit && HasBankAccountsFeature);
        _store = store; _excel = excel; TestOutputDirectory = testOutputDirectory;
        CheckExcelCommand = new AsyncCommand(() => RunAsync(RefreshExcelAsync), () => !IsBusy && HasExcelService);
        SaveCommand = new AsyncCommand(SaveAsync, () => CanEdit);
        CancelCommand = new RelayCommand(Reset, () => CanEdit);
        ReloadCommand = new AsyncCommand(InitializeAsync, () => !IsBusy && !HasUnsavedChanges);
    }

    public override Task InitializeAsync() => RunAsync(async () =>
    {
        _original = await Task.Run(_store.GetCompanySettings);
        IsLoaded = true;
        Changed(nameof(IsLoaded));
        Reset();
        if(HasBankAccountsFeature) {BankAccounts=await Task.Run(_workflow!.BankAccounts);Changed(nameof(BankAccounts));SelectedBank=BankAccounts.FirstOrDefault();}
        await RefreshExcelAsync();
    });

    public Task SaveAsync() => RunAsync(async () =>
    {
        if(BankEditor!=_originalBank)throw new DataValidationException("ابتدا تغییرات حساب را با «ذخیرهٔ حساب» ثبت یا با انصراف کنار بگذارید؛ تنظیمات شرکت هنوز ذخیره نشده‌اند.");
        long? next = null;
        if (!string.IsNullOrWhiteSpace(NextInvoiceNumberText))
        {
            if (!long.TryParse(PersianInput.NormalizeDigits(NextInvoiceNumberText), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed<=0)
                throw new DataValidationException("شمارهٔ فاکتور بعدی باید یک عدد صحیح مثبت و در محدودهٔ مجاز باشد.");
            next = parsed;
        }
        var value = Editor with { DefaultTaxBasisPoints = PersianInput.ParseTaxBasisPoints(TaxPercentage), IBAN = PersianInput.IbanFromDigits(IbanDigits), NextInvoiceNumber = next };
        value = MasterDataValidation.Normalize(value);
        await Task.Run(() => _store.SaveCompanySettings(value));
        _original = value;
        Reset();
    }, "تنظیمات ذخیره شد.");

    public Task ConnectExcelAsync(string path) => RunAsync(async () =>
    {
        if (_excel is null) throw new DataValidationException("اتصال آزمایشی Excel در دسترس نیست.");
        await Task.Run(() => _excel.Connect(path)); await RefreshExcelAsync();
    }, "فایل Excel آزمایشی متصل شد.");
    private async Task RefreshExcelAsync()
    {
        if (_excel is null) return;
        var info = await Task.Run(_excel.Connection);
        ExcelWorkbookPath = info.WorkbookPath; ExcelConnectionStatus = info.Status;
        Changed(nameof(ExcelWorkbookPath)); Changed(nameof(ExcelConnectionStatus));
    }

    private void Reset()
    {
        BankEditor=_originalBank with {};Changed(nameof(BankEditor));Changed(nameof(BankIbanDigits));
        Editor = _original with { };
        _originalTax = (_original.DefaultTaxBasisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        TaxPercentage = _originalTax;
        _originalIbanDigits = PersianInput.IbanDigitsForEditing(_original.IBAN);
        IbanDigits = _originalIbanDigits;
        _originalNextNumber = _original.NextInvoiceNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
        NextInvoiceNumberText = _originalNextNumber;
        Changed(nameof(Editor)); Changed(nameof(TaxPercentage)); Changed(nameof(IbanDigits)); Changed(nameof(NextInvoiceNumberText));
        Message = "";
    }

    protected override void StateChanged() { base.StateChanged(); Changed(nameof(CanEdit)); }
}
