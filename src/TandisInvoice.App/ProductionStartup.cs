using TandisInvoice.Infrastructure;

namespace TandisInvoice.App;

public static class ProductionStartup
{
    public static ApplicationPaths? OpenNormal(ApplicationPaths paths,Func<string,bool> confirm)
    {
        return new ProductionSetup().Inspect(paths) switch
        {
            ProductionStartupState.Fresh=>Initialize(paths,confirm),
            ProductionStartupState.WorkflowDisabled=>EnableWorkflow(paths,text=>confirm(text+"\nبا انتخاب «انصراف»، برنامه بدون فعال‌سازی این امکانات باز می‌شود. در اجرای بعدی می‌توانید دوباره فعال کنید.")) ?? paths,
            _=>paths
        };
    }
    public static ApplicationPaths? EnableWorkflow(ApplicationPaths paths,Func<string,bool> confirm)
    {
        if(!confirm($"حساب‌های متعدد و تغییر دستی وضعیت مؤدیان در این پایگاه تولیدی فعال شود؟\n{paths.RootDirectory}\nابتدا پشتیبان کامل ساخته و اعتبارسنجی می‌شود. شماره‌ها و اسنپ‌شات‌های صادرشده تغییر نمی‌کنند؛ حساب فعلی شرکت حفظ می‌شود.\nاین فقط ثبت دستی وضعیت است و اطلاعاتی به سامانهٔ مؤدیان یا Excel ارسال نمی‌شود. برنامه در سایر پنجره‌ها بسته باشد؛ در صورت خطا داده‌ها را حذف نکنید و با پشتیبانی هماهنگ کنید."))return null;
        new ProductionWorkflowUpgrade(new(paths)).Enable(true);return paths;
    }
    public static ApplicationPaths? Initialize(ApplicationPaths paths,Func<string,bool> confirm)
    {
        if(!confirm($"راه‌اندازی تولیدی فقط روی رایانه و حساب Windows تعیین‌شدهٔ شرکت انجام شود.\n{paths.RootDirectory}\nآیا این رایانه و حساب، تنها مرجع صدور شرکت هستند؟ نصب دیگری نباید هم‌زمان برای همان شرکت شماره صادر کند."))return null;
        if(!confirm("آیا این نصب واقعاً تازه است و هیچ پایگاه داده، نسخهٔ قدیمی، TEST یا سوابق صادرشدهٔ قبلی شرکت برای انتقال یا بازیابی ندارید؟\nدر صورت وجود دادهٔ قبلی یا تردید، انصراف دهید و با پشتیبانی هماهنگ کنید.\nپایگاه خالی تولیدی ساخته می‌شود؛ شمارهٔ آغاز و مشخصات شرکت باید طبق روال موجود تنظیم شوند. تأیید شما قابل راستی‌آزمایی خودکار نیست."))return null;
        return new ProductionSetup().Initialize(paths,new(true,true));
    }
}
