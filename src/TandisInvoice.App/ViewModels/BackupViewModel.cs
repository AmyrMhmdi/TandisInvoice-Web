using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using TandisInvoice.Core;
namespace TandisInvoice.App.ViewModels;

public sealed class BackupViewModel : EditorViewModel
{
    private readonly IBackupRecovery _service;
    private readonly Func<string,bool> _confirm;
    private string _baseline="", _destination="", _keep="14", _hours="24", _selected="";
    private bool _automatic,_loaded;
    public string Destination {get=>_destination;set {_destination=value; Changed(); StateChanged();}}
    public string KeepLastText {get=>_keep;set {_keep=value; Changed(); StateChanged();}}
    public string IntervalHoursText {get=>_hours;set {_hours=value; Changed(); StateChanged();}}
    public bool Automatic {get=>_automatic;set {_automatic=value; Changed(); StateChanged();}}
    public string SelectedBackup {get=>_selected;set {_selected=value; Changed(); StateChanged();}}
    public string LastBackup {get;private set;}="هنوز پشتیبان جدیدی در این نشست ساخته نشده است.";
    public string RestoreReport {get;private set;}="بازیابی فقط در پوشهٔ جداگانه و بدون مجوز صدور انجام می‌شود.";
    public string RestoredRoot {get;private set;}="";
    public override bool HasUnsavedChanges=>_loaded && Signature()!=_baseline;
    public bool CanBackup=>_loaded && !IsBusy && !HasUnsavedChanges;
    public ICommand SaveCommand {get;}
    public ICommand BackupCommand {get;}
    public ICommand VerifyCommand {get;}
    public ICommand RestoreCommand {get;}
    public ICommand OpenReviewCommand {get;}
    public event Action<string>? OpenReviewRequested;
    public BackupViewModel(IBackupRecovery service,Func<string,bool>? confirm=null)
    {
        _service=service; _confirm=confirm ?? (text=>ConfirmationDialogs.Ask(text,"بازیابی در محیط جداگانه"));
        SaveCommand=new AsyncCommand(SaveAsync,()=>!IsBusy && _loaded);
        BackupCommand=new AsyncCommand(BackupAsync,()=>CanBackup);
        VerifyCommand=new AsyncCommand(VerifyAsync,()=>!IsBusy && SelectedBackup.Length>0);
        RestoreCommand=new AsyncCommand(RestoreAsync,()=>!IsBusy && SelectedBackup.Length>0);
        OpenReviewCommand=new RelayCommand(()=>OpenReviewRequested?.Invoke(RestoredRoot),()=>!IsBusy && RestoredRoot.Length>0);
    }
    public override Task InitializeAsync()=>RunAsync(async()=>
    {
        var options=await Task.Run(_service.Options); Destination=options.Destination; KeepLastText=options.KeepLast.ToString(CultureInfo.InvariantCulture);
        IntervalHoursText=options.IntervalHours.ToString(CultureInfo.InvariantCulture); Automatic=options.Automatic; _loaded=true; _baseline=Signature(); StateChanged();
    });
    public Task SaveAsync()=>RunAsync(async()=>
    {
        if(!int.TryParse(PersianInput.NormalizeDigits(KeepLastText),NumberStyles.None,CultureInfo.InvariantCulture,out var keep) || !int.TryParse(PersianInput.NormalizeDigits(IntervalHoursText),NumberStyles.None,CultureInfo.InvariantCulture,out var hours))
            throw new DataValidationException("تعداد نسخه‌ها و فاصلهٔ زمانی را با عدد صحیح وارد کنید.");
        await Task.Run(()=>_service.SaveOptions(new(Destination,keep,Automatic,hours))); _baseline=Signature(); StateChanged();
    },"تنظیمات پشتیبان ذخیره شد.");
    public Task BackupAsync()=>RunAsync(async()=>
    {
        BusyMessage="در حال تهیه و اعتبارسنجی نسخهٔ پشتیبان…";
        if(HasUnsavedChanges) throw new DataValidationException("ابتدا تنظیمات پشتیبان را ذخیره کنید.");
        var result=await Task.Run(_service.Create); SelectedBackup=result.Directory; LastBackup=$"آخرین پشتیبان معتبر: {result.CreatedAt}"; Changed(nameof(LastBackup));
    },"پشتیبان کامل ساخته و اعتبارسنجی شد.");
    public Task VerifyAsync()=>RunAsync(async()=> {var result=await Task.Run(()=>_service.Verify(SelectedBackup)); LastBackup=$"پشتیبان معتبر: {result.CreatedAt} — {result.FileCount} فایل"; Changed(nameof(LastBackup));},"هش فایل‌ها و یکپارچگی پشتیبان تأیید شد.");
    public Task RestoreAsync()=>RunAsync(async()=>
    {
        var result=await Task.Run(()=>_service.Verify(SelectedBackup));
        if(!_confirm($"پشتیبان تاریخ {result.CreatedAt} شامل {result.FileCount} فایل در محیط جداگانه بازیابی شود؟\n\nدادهٔ زنده بازنویسی نمی‌شود. محیط بازیابی فقط برای مشاهده است و اجازهٔ صدور یا نوشتن Excel ندارد.")) {Warn("بازیابی انجام نشد."); return;}
        var restored=await Task.Run(()=>_service.RestoreIsolated(SelectedBackup)); RestoredRoot=restored.RootDirectory; RestoreReport=restored.Report.Replace(restored.RootDirectory,"",StringComparison.Ordinal).TrimEnd(); Changed(nameof(RestoredRoot)); Changed(nameof(RestoreReport)); StateChanged();
        Message="بازیابی آزمایشی اعتبارسنجی شد؛ دادهٔ زنده تغییر نکرد.";
    },success:null);
    private string Signature()=>JsonSerializer.Serialize(new {Destination,KeepLastText,IntervalHoursText,Automatic});
    protected override void StateChanged() {base.StateChanged(); Changed(nameof(CanBackup));}
}
