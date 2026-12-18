# Stage 9.1 — چاپ مستقل فاکتور

> For the current Excel-matched layout, separate PDF action, binder margin and validation, see [ExcelMatchedNativePrinting.md](ExcelMatchedNativePrinting.md). The fresh-fixture instructions below describe the original Stage 9.1 work; Stage 9.3 reuses the existing TEST environment without adding records.

از صفحهٔ جزئیات فاکتور یا پیش‌نویس، «پیش‌نمایش چاپ» را انتخاب کنید. پیش‌نمایش هیچ فایلی را صادر، فاکتوری را ذخیره یا دستوری به چاپگر ارسال نمی‌کند. برای چاپ، دکمهٔ «چاپ / Microsoft Print to PDF» را بزنید و در پنجرهٔ Windows چاپگر را انتخاب و تأیید کنید. Print to PDF فقط در صورت نصب بودن در فهرست Windows دیده می‌شود؛ محل ذخیره را خودتان انتخاب کنید و فایل‌های قبلی را بازنویسی نکنید.

## بررسی دستی در محیط تازه

پس از ساخت Release، ابزار زیر فقط یک محیط TEST تازه ایجاد می‌کند و مسیر آن را نمایش می‌دهد:

```powershell
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --lightweight-demo --native-print-test --app-source D:\TandisInvoice\src\TandisInvoice.App\bin\Release\net10.0-windows
```

در پوشهٔ تازهٔ `TestOutput/Stage91-Print-TEST-…` روی `Start-DEMO.cmd` دوبار کلیک کنید. برنامه به ساخت Release همین پروژه و .NET 10 Windows Desktop Runtime وابسته است. فایل برنامه منتشر یا بسته‌بندی نشده است. مسیرهای دقیق پایگاه، Excel و پشتیبان‌ها در `DEMO-PATHS.txt` قرار دارند.

- ۲۱۲۹: دو قلم، نسخهٔ اصلاح‌شده؛ یادداشت جدید باید چاپ شود، با برچسب اصلاح‌شده.
- ۲۱۳۰: باطل‌شده؛ عبارت «فاقد اعتبار فروش» در همهٔ صفحات الزامی است.
- ۲۱۳۱: نمونهٔ صادرشدهٔ معمول برای مقایسه.
- ۲۱۳۲، ۲۱۳۳، ۲۱۳۴ و ۲۱۳۵: به‌ترتیب ۶، ۷، ۱۰ و ۱۳ قلم. تعداد صفحات به ارتفاع واقعی متن و حاشیهٔ چاپگر بستگی دارد؛ حداکثر شش قلم در هر صفحه قرار می‌گیرد.
- پیش‌نویس آماده با شمارهٔ پیشنهادی ۲۱۳۶: چاپ باید صریحاً پیش‌نویس و فاقد اعتبار صدور باشد. پیش‌نمایش آن چیزی ذخیره یا صادر نمی‌کند.

نمونه‌های پرتعداد عمداً در انتظار Excel می‌مانند؛ قالب یک‌صفحه‌ای Excel ممکن است برای آن‌ها مناسب نباشد. چاپ مستقل نیازی به تکمیل Excel ندارد و همگام‌سازی خودکار جدیدی انجام نمی‌دهد. فایل Excel نمونهٔ ۲۱۲۹ شامل نسخهٔ قبلی است و اصلاح آن را بازنویسی نمی‌کند.

## چک‌لیست چاپ

1. پیش‌نمایش موارد بالا را با مرجع Excel مقایسه کنید: ۱۱ ستون، جهت RTL، شرح/کد کامل، اعداد ریالی، فروشنده/خریدار و شماره/تاریخ در همهٔ صفحات.
2. پایین چپ باید `1/2` و `2/2` و مانند آن باشد. جمع نهایی و حروف، یادداشت، شرایط پرداخت، اطلاعات بانکی موجود و محل امضا در انتهای فاکتور بررسی شوند؛ هیچ امضایی ساخته نشده است.
3. یک شرح و یادداشت طولانی را در پیش‌نویس امتحان کنید. سطرهای بسیار بلند ادامه می‌یابند؛ یادداشت/اطلاعات بانکی بسیار بلند در صفحات ادامه می‌آیند و جمع نهایی و محل امضا در آخرین صفحه می‌مانند. اگر خود مشخصات تکرارشونده بیش از صفحه باشد، برنامه با خطای روشن چاپ ناقص را متوقف می‌کند.
4. در Windows، Microsoft Print to PDF را انتخاب کنید؛ A4 افقی، تمام صفحات، خوانایی متن و عدم بریدگی حاشیه/امضا را بررسی کنید. در صورت داشتن چاپگر فیزیکی، یک نمونهٔ دوصفحه‌ای نیز چاپ کنید. انصراف از پنجرهٔ چاپ نباید خروجی بسازد.
5. پیش‌نمایش یک فاکتور را باز نگه دارید و در پنجرهٔ دیگری آن را اصلاح یا باطل کنید. هنگام درخواست چاپ، نسخهٔ تازه باید نمایش داده شود و برای چاپ نیاز به کلیک دوباره باشد.
6. سوابق تاریخی ذخیره‌شده از فاکتور کل قابل پیش‌نمایش‌اند؛ خانه‌های مفقود و مغایرت‌ها باید مشخص بمانند. تاریخچهٔ اصلاح قدیمی با برچسب نسخهٔ بایگانی‌شده چاپ می‌شود و نسخهٔ جاری معرفی نمی‌شود.

## Implementation and boundaries

- `InvoicePrintDocument` builds a measured WPF FixedDocument in 96-DPI device-independent units, 297 × 210 mm. It uses the existing InvoiceDetailPresentation, with no financial arithmetic, master-data lookup or writes. Stored historical values remain literal; unsupported/missing payment or signature information is explicit.
- RTL columns follow the Reference workbook's A:N layout (merged description and quantity become their existing logical columns). Tahoma text, wrapped values, blue headings and cell borders remain vector text/geometry through the Windows XPS print pipeline. No Excel or Office installation is required by the native renderer.
- Individual oversized item/text bands continue across measured page slices on an 18-unit line grid. Normal footers remain together; oversized notes/banking continue before final totals/signatures. Content is never scaled down to force one page. An impossible repeated-header or fixed-footer size fails clearly instead of clipping.
- Printer selection merges the user's ticket with required ISO A4/landscape/100% scaling and validates it. Measured printer imageable margins are respected. If those margins change the layout, preview refreshes first and requires another deliberate print request. The native dialog/spooler remains responsible for printer availability, PDF destination and completion; the application only reports submission.
- Current application invoices reload snapshots on opening preview and before/after the Windows dialog. Version or lifecycle changes refresh preview and require another print request. Printed archived revision snapshots are explicitly non-current. A change after the last check can only be observed on a later request; printing does not lock or mutate an invoice.
- No production data, reference workbook, previous DEMO, Excel export/synchronization, database schema, invoice calculation, cancellation, numbering, import or backup code is changed.
