using System.Globalization;
using System.Windows.Data;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Controls;

// Screen-only text projection. Shared snapshots and print/PDF presentation values remain untouched.
public sealed class InvoiceScreenTextConverter : IValueConverter
{
    private const string Missing="در سابقهٔ موجود ثبت نشده است.";
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
    {
        var text=value as string ?? "";
        return (parameter as string) switch
        {
            "Field" when value is DetailField field=>OptionalField(field),
            "Optional"=>text==Missing ? "" : text,
            "Amount"=>text.EndsWith(" ریال",StringComparison.Ordinal) ? text[..^5] : text,
            "Availability"=>text is "اطلاعات از اسنپ‌شات زمان ثبت فاکتور؛ فیلدهای خالی مشخص شده‌اند." or "اطلاعات اصلی برگه؛ فیلدهای ناموجود مشخص شده‌اند." ? "" : text,
            "Status" when value is InvoiceDetailPresentation detail=>Status(detail),
            "State"=>text switch
            {
                "فاکتور صادرشده — فقط مشاهده"=>"صادرشده", "فاکتور باطل‌شده — فقط مشاهده"=>"باطل‌شده",
                "پیش‌نویس — قابل ویرایش"=>"پیش‌نویس", "فاکتور صادرشده — اصلاح با حفظ شماره"=>"اصلاح با حفظ شماره",_=>text
            },
            _=>text
        };
    }
    private static string OptionalField(DetailField field)
    {
        var optional=field.Label is "قرارداد" or "شرح" or "قرارداد (خلاصه)" or "شرح (خلاصه)" or "استان" or "شهرستان" or "شهر" or "کد پستی" or "نشانی" or "تلفن" or "شناسهٔ ملی" or "کد ملی" or "شمارهٔ اقتصادی" or "شمارهٔ اقتصادی / شناسه (متن اصلی)" or "شناسه / کد ملی";
        return optional && (field.Value==Missing || field.Value=="شناسهٔ تفکیک‌شده در سابقه موجود نیست؛ متن اصلی بدون تغییر در دادهٔ تاریخی محفوظ است.") ? "" : field.Value;
    }
    private static string Status(InvoiceDetailPresentation detail)
    {
        if(detail.PrintWarning.StartsWith("نسخهٔ بایگانی‌شده",StringComparison.Ordinal) || detail.PrintWarning.StartsWith("اصلاح‌شده",StringComparison.Ordinal))return detail.PrintWarning;
        return detail.StatusLabel switch
        {"برنامه — صادرشده؛ فقط خواندنی"=>"صادرشده","برنامه — باطل‌شده؛ فقط خواندنی"=>"باطل‌شده","برنامه — پیش‌نویس"=>"پیش‌نویس",_=>detail.StatusLabel};
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
