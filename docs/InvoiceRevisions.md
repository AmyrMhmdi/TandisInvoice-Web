# Stage 8.9 — اصلاح هم‌شماره، فقط TEST

این مرحله فقط در یک پایگاه آزمایشی تازه فعال می‌شود. پایگاه عادی، محیط‌های قبلی، فاکتورهای تاریخی و فایل‌های Excel قبلی تغییر نمی‌کنند. شمارهٔ فاکتور اصلاح‌شده ثابت می‌ماند؛ فقط نسخهٔ جاری در جمع فروش محاسبه می‌شود.

## اجرای سبک برای بررسی دستی

پس از ساخت Release، ابزار توسعه را یک بار اجرا کنید؛ هر اجرا یک محیط تازه می‌سازد و هیچ محیط قبلی را بازنویسی نمی‌کند:

```powershell
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --lightweight-demo --invoice-revisions-test --app-source D:\TandisInvoice\src\TandisInvoice.App\bin\Release\net10.0-windows
```

در پوشهٔ چاپ‌شدهٔ `TestOutput/Stage89-Revisions-TEST-…`، روی `Start-DEMO.cmd` دوبار کلیک کنید. این راه‌انداز به ساخت Release همین پروژه و .NET 10 Windows Desktop Runtime وابسته است؛ بستهٔ قابل‌حمل جدیدی ساخته نشده است.

- پایگاه: `Environment/Data/company.db` داخل پوشهٔ تازه.
- پشتیبان‌ها: `Backups` داخل همان پوشه؛ پیش از هر ثبت اصلاح، پشتیبان آنلاین و manifest بررسی می‌شوند.
- Excel: فایل هم‌نام پوشه با پسوند `.xlsx` در `TestOutput`؛ مسیر دقیق در `DEMO-PATHS.txt` نوشته می‌شود.
- نمونه‌های کاملاً ساختگی: ۲۱۲۹ مجاز به اصلاح، ۲۱۳۰ باطل‌شده، ۲۱۳۱ اعلام‌شده و مسدود، و یک پیش‌نویس برای آزمون صدور معمول. وضعیت مالیاتی فاکتور جدید تأیید نشده است و اصلاح آن مسدود می‌ماند.

## بررسی دستی

1. فاکتور ۲۱۲۹ را باز کنید؛ «اصلاح هم‌شماره» را بزنید. خریدار، مقدار/قیمت/تخفیف اقلام یا توضیحات دستی را تغییر دهید. شماره، فروشنده، تاریخ و نرخ مالیات قابل تغییر نیستند.
2. علت را وارد کنید و تأیید را بخوانید. با انصراف، هیچ اصلاحی ثبت نمی‌شود؛ کنارگذاشتن تغییرات نیز دادهٔ ذخیره‌شده را برمی‌گرداند.
3. اصلاح را تأیید کنید. همان شماره، جمع جدید، پیام نیاز به خروجی جدید و تاریخچهٔ قبل/بعد باید دیده شوند. برنامه را ببندید و دوباره باز کنید؛ نسخه‌ها و اطلاعات باید باقی بمانند.
4. در «فاکتور کل»، فاکتور فقط یک بار و با مبلغ جاری محاسبه شود. فیلترها، ابطال و آماده‌سازی پیش‌نویس جایگزین مستقل باقی می‌مانند.
5. فاکتورهای ۲۱۳۰ و ۲۱۳۱ نباید قابل اصلاح باشند. اطلاعات تاریخی صرفاً خواندنی می‌مانند. جزئیات تاریخچه نیز ویرایش‌پذیر نیستند.
6. Excel قبلی باید بدون تغییر باقی بماند. همگام‌سازی نسخهٔ اصلاحی عمداً مسدود است؛ پیام آن را بررسی کنید. پشتیبان جدید و علت/ثبت‌کننده/زمان در تاریخچه را نیز بررسی کنید.
7. جمع نهایی ریالی بدون قاب جداگانه و حروف فارسی مستقیم زیر آن نمایش داده شود.

## Safety and storage

- Extension version 1 (`InvoiceRevisionSchema`, `InvoiceCorrections`, `InvoiceTaxReview`) is created transactionally only in an empty, newly initialized local Pilot database under TestOutput. Existing databases are never opted in or migrated automatically; core user_version remains 7.
- A database-bound `InvoiceRevisions.TEST.json` marker and deployment checks are required on every correction. Restored databases remain restricted; restoring is not authorization to correct or issue.
- Default connections keep finalized-data triggers locked. The correction service enables its private connection gate only after backup verification and transactional eligibility/revision checks. The existing financial writer saves the current values, immutable before/after JSON and SHA-256 hashes, backup manifest identity and audit atomically. Invoice number and sequence never change.
- Actor is the current Windows user; time is UTC. This is not a new authentication/authorization system.
- Fictional tax-state assertions exist only in the fresh TEST seed. Unknown/unverified or reported states are blocked. The seed helper is not an operator workflow or a production tax assertion.
- Previous completed Excel job metadata is retained as evidence of the old export. A separate persisted revision flag makes its stale output explicit; synchronization cannot overwrite it, including after restart.
- Pending/failed Excel jobs and historical/application number conflicts must be reviewed before correction. No old record is deleted or silently reconciled.

## Company policy still required

Production corrections remain disabled. The company must define authoritative tax-reporting status and authorization, the handling of already reported invoices, and a separate revised-output/reconciliation procedure before corrected invoices can receive new Excel output. This stage neither changes submitted tax reports nor rewrites existing exports.
