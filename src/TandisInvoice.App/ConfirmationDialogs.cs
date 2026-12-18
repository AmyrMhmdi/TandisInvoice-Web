using TandisInvoice.App.Dialogs;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App;

internal static class ConfirmationDialogs
{
    internal static bool Confirm(string message) => Ask(message, "حذف واحد");
    internal static bool Ask(string message, string affirmative, string cancel = "انصراف") =>
        new ConfirmationDialog(message, affirmative, cancel).Open(DialogWindow.ActiveOwner) == true;
    internal static bool Issue(IssuePreview value) => Ask($"فاکتور برای {value.CustomerName} صادر شود؟\n\nشماره: {value.InvoiceNumber}\nمبلغ نهایی: {PersianInput.FormatRials(value.TotalRials)} ریال", "صدور فاکتور");
    internal static string? CancelInvoice(InvoiceDocument invoice)
    {
        var dialog = new ConfirmationDialog($"فاکتور شمارهٔ {invoice.InvoiceNumber} برای {invoice.Customer.Name} باطل شود؟\nفاکتور حذف نمی‌شود و شمارهٔ آن برای همیشه مصرف‌شده باقی می‌ماند.\nاین ابطال داخلی است؛ اعلام در سامانه مودیان انجام نمی‌شود و Excel صادرشده بازنویسی نمی‌شود.", "تأیید ابطال", requireReason: true);
        return dialog.Open(DialogWindow.ActiveOwner) == true ? dialog.Reason : null;
    }
}
