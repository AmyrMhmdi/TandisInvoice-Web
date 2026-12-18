using System.Diagnostics;
using System.Windows;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var packagedDemo=string.Equals(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath),"TandisInvoice-DEMO",StringComparison.OrdinalIgnoreCase) ||
                System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory,DemoEnvironment.BindingFileName));
            if(packagedDemo && e.Args.FirstOrDefault() is "--activate-recovery-backup" or "--recovered-data-root" or "--setup-production" or "--enable-production-workflow")throw new DataValidationException("فعال‌سازی تولیدی یا بازیابی از بستهٔ DEMO مجاز نیست.");
            var demo=packagedDemo ? DemoStartup.Open(Environment.ProcessPath!,AppContext.BaseDirectory,e.Args,ExcelPilotFiles.ForApplication()) : null;
            if(e.Args.Length==1 && e.Args[0]=="--verify-demo")
            {
                if(demo is null) throw new DataValidationException("Portable demo binding required.");
                PortableVerification.Run(demo,AppContext.BaseDirectory); Shutdown(0);return;
            }
            var pilot = e.Args.Length == 2 && e.Args[0] == "--pilot-data-root";
            var review = e.Args.Length == 2 && e.Args[0] == "--restore-review-root";
            var restore = e.Args.Length == 2 && e.Args[0] == "--restore-backup-root";
            var activate=e.Args.Length==4 && e.Args[0]=="--activate-recovery-backup" && e.Args[2]=="--destination-root";
            var recovered=e.Args.Length==2 && e.Args[0]=="--recovered-data-root";
            var setup=e.Args.Length==1 && e.Args[0]=="--setup-production";
            var workflow=(e.Args.Length==1 || e.Args.Length==3 && e.Args[1]=="--recovered-data-root") && e.Args[0]=="--enable-production-workflow";
            if (e.Args.Length > 0 && !pilot && !review && !restore && !activate && !recovered && !setup && !workflow) throw new DataValidationException("گزینهٔ اجرای برنامه معتبر نیست.");
            ApplicationPaths? paths;
            if(workflow)
            {
                var previous=ShutdownMode;ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try {paths=ProductionStartup.EnableWorkflow(e.Args.Length==3?RecoveryActivation.OpenPaths(e.Args[2]):new ApplicationPaths(),text=>ConfirmationDialogs.Ask(text,"فعال‌سازی گردش کار تولیدی"));}
                finally {ShutdownMode=previous;}
                if(paths is null){Shutdown(0);return;}
            }
            else if(setup)
            {
                var previous=ShutdownMode;ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try {paths=ProductionStartup.Initialize(new ApplicationPaths(),text=>ConfirmationDialogs.Ask(text,"راه‌اندازی تولیدی تازه"));}
                finally {ShutdownMode=previous;}
                if(paths is null){Shutdown(0);return;}
            }
            else if(activate)
            {
                var previous=ShutdownMode;ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try {paths=RecoveryStartup.ActivateBackup(new RecoveryActivation(),e.Args[1],e.Args[3],text=>ConfirmationDialogs.Ask(text,"فعال‌سازی بازیابی"));}
                finally {ShutdownMode=previous;}
                if(paths is null){Shutdown(0);return;}
            }
            else if(restore)
            {
                // A startup dialog must not close the application before the review opens.
                var previous=ShutdownMode; ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try {paths=RecoveryStartup.RestoreBackup(new BackupRecoveryService(new SqliteConnectionFactory(demo?.Paths ?? new ApplicationPaths())),e.Args[1],text=>ConfirmationDialogs.Ask(text,"بازیابی در محیط جداگانه"));}
                finally {ShutdownMode=previous;}
                if(paths is null) {Shutdown(0);return;}
            }
            else if(e.Args.Length==0 && demo is null)
            {
                var previous=ShutdownMode;ShutdownMode=ShutdownMode.OnExplicitShutdown;
                try {paths=ProductionStartup.OpenNormal(new ApplicationPaths(),text=>ConfirmationDialogs.Ask(text,"تأیید و ادامه"));}
                finally {ShutdownMode=previous;}
                if(paths is null){Shutdown(0);return;}
            }
            else paths = recovered?RecoveryActivation.OpenPaths(e.Args[1]):review ? RestoreReview.OpenPaths(e.Args[1]) : demo is not null ? demo.Paths : pilot ? new ApplicationPaths(ExcelPilotFiles.ForApplication().ValidatePilotDatabaseRoot(e.Args[1])) : new ApplicationPaths();
            IDatabaseInitializer initializer = new DatabaseInitializer(paths,pilot:pilot);
            initializer.Initialize();
            MainWindow = new MainWindow(paths,demoWorkbook:demo?.WorkbookPath);
            if (pilot) MainWindow.Title += " — TEST / پایگاه دادهٔ آزمایشی";
            MainWindow.Show();
        }
        catch (Exception exception)
        {
            Trace.TraceError("Database startup failed: {0}", exception);
            if(e.Args.Contains("--verify-demo")) {Shutdown(1);return;}
            MessageBox.Show(
                "راه‌اندازی پایگاه داده انجام نشد. برنامه بسته می‌شود.\n" +
                "فضای خالی دیسک و دسترسی به پوشهٔ داده‌های کاربر را بررسی کنید. " +
                "اگر مشکل ادامه داشت، با پشتیبانی تماس بگیرید.\n\n" +
                "جزئیات خطا:\n" + exception.Message,
                "خطا در راه‌اندازی تندیس", MessageBoxButton.OK, MessageBoxImage.Error,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            Shutdown(1);
        }
    }
}
