using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.App;

// This path never initializes or opens the live database, which may be damaged.
public static class RecoveryStartup
{
    public static ApplicationPaths? ActivateBackup(RecoveryActivation service,string backup,string destination,Func<string,bool> confirm)
    {
        var plan=service.Prepare(backup,destination);
        if(!confirm("آیا رایانهٔ قبلی صدور را متوقف کرده و متوقف نگه می‌دارد؟\nتأیید شما قابل راستی‌آزمایی خودکار نیست؛ دو نصب نباید هم‌زمان شماره صادر کنند."))return null;
        if(!confirm($"آیا همهٔ فاکتورهای پس از تاریخ {plan.BackupDate} را تطبیق داده‌اید؟\nممکن است این فاکتورها در پشتیبان نباشند. این تأیید مدرک کامل‌بودن داده‌ها نیست و برنامه شماره‌های خارج از پشتیبان را نمی‌شناسد. اگر تردید دارید انصراف دهید."))return null;
        if(!confirm($"فعال‌سازی کپی در مقصد تازه:\n{plan.DestinationRoot}\nفاکتورهای برنامه: {plan.InvoiceCount}؛ تاریخی: {plan.HistoricalCount}؛ شمارهٔ بعدی: {plan.NextNumber}\nحالت: {(plan.Mode=="Pilot"?"TEST؛ غیرتولیدی":"تولیدی")}\nمقصد عملیاتی پشتیبان به Backups همین نصب منتقل و مقدار قدیمی در ممیزی حفظ می‌شود. Excelها آرشیو می‌مانند. نصب موجود جایگزین نمی‌شود. ادامه می‌دهید؟"))return null;
        return service.Activate(plan,new(true,true,true));
    }
    public static ApplicationPaths? RestoreBackup(IBackupRecovery service,string backupDirectory,Func<string,bool> confirm)
    {
        var verified=service.Verify(backupDirectory);
        if(!confirm($"پشتیبان تاریخ {verified.CreatedAt} در محیط جداگانه بازیابی شود؟\nپایگاه دادهٔ زنده باز یا بازنویسی نمی‌شود؛ صدور و نوشتن Excel در محیط بررسی غیرفعال است.")) return null;
        var result=service.RestoreIsolated(backupDirectory);
        return RestoreReview.OpenPaths(result.RootDirectory);
    }
}
