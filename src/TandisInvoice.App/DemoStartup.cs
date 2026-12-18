using System.IO;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.App;

public static class DemoStartup
{
    public static DemoBinding? Open(string executablePath,string applicationDirectory,string[] arguments,ExcelPilotFiles files)
    {
        var configuration=Path.Combine(applicationDirectory,DemoEnvironment.BindingFileName);
        var namedDemo=string.Equals(Path.GetFileNameWithoutExtension(executablePath),"TandisInvoice-DEMO",StringComparison.OrdinalIgnoreCase);
        if(!namedDemo && !File.Exists(configuration)) return null;
        // Review/recovery are allowed, but another writable root cannot be supplied.
        if(arguments.Length!=0 && !(arguments.Length==1 && arguments[0]=="--verify-demo") && !(arguments.Length==2 && arguments[0] is "--restore-review-root" or "--restore-backup-root"))
            throw new DataValidationException("نسخهٔ DEMO فقط محیط نمایشی متصل به خود را باز می‌کند.");
        return DemoEnvironment.Open(configuration,files);
    }
}
