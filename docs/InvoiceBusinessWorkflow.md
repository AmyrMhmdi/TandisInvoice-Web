# Stage 9.2 — اطلاعات خریدار، حساب بانکی و وضعیت اعلام

> Production support is now explicit and backup-gated; see [ProductionBusinessWorkflow.md](ProductionBusinessWorkflow.md). The original TEST-only instructions below remain historical/Pilot instructions, not a production migration command.

> Stage 9.2.1 updates the visible controls described below: buyer activity controls and legacy account-information inputs are hidden, and manual tax actions are now in application invoice details. See [FocusedUiCleanup.md](FocusedUiCleanup.md) for the current workflow and validation; this document records the original Stage 9.2 implementation.

این مرحله دادهٔ نمایشی تازه، خریدار، کالا یا فاکتور اضافه نمی‌کند. محیط TEST موجود حفظ می‌شود و فقط ساختار افزایشی گردش کار، پس از پشتیبان آنلاین و تأیید تمامیت آن، در همان پایگاه فعال می‌شود. تولید و محیط‌های قبلی دیگر خودکار ارتقا نمی‌یابند.

## اجرای TEST موجود

روی راه‌انداز موجود زیر دوبار کلیک کنید؛ از ساخت Release همین پروژه و .NET 10 Windows Desktop Runtime استفاده می‌کند:

`D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Start-DEMO.cmd`

پایگاه: `Environment/Data/company.db` و پشتیبان‌ها: `Backups` در همان پوشه. فایل Excel هم‌نام پوشه در `TestOutput` باقی می‌ماند و این مرحله آن را تغییر نمی‌دهد. مسیرهای راه‌انداز عوض نشده‌اند و پایگاه عادی شرکت هیچ جایگزین یا مسیر پیش‌فرض این راه‌انداز نیست.

دستور پشتیبانی برای فعال‌کردن ساختار در **همین TEST موجود**، بدون ایجاد پایگاه یا دادهٔ نمونه:

```powershell
dotnet tools/TandisInvoice.ExcelPrototype/bin/Release/net10.0/TandisInvoice.ExcelPrototype.dll --project-root D:\TandisInvoice --enable-business-workflow-test D:\TandisInvoice\TestOutput\Stage91-Print-TEST-cd9e83f478\Environment --confirm-existing-test-migration
```

تکرار دستور ساختار یا حساب را تکثیر نمی‌کند. مسیر غیر TEST، پایگاه ناموجود، مسیر شبکه‌ای، محیط بازیابی و پایگاه تولیدی رد می‌شوند. قبل از ارتقا برنامه را ببندید؛ فایل اصلی Reference و فایل کاری Excel نیز نباید تغییر کنند.

## بررسی دستی

- در خریداران، نوع حقیقی و حقوقی را انتخاب کنید. شناسهٔ غیرخالی باید به‌ترتیب ۱۰ یا ۱۱ رقم باشد. ارقام فارسی پذیرفته می‌شوند و صفر ابتدای شناسه حفظ می‌شود. خالی‌ماندن اطلاعات اختیاری قبلی همچنان مجاز است؛ برای نوع تعیین‌نشده، برنامه نوع شخص یا شناسه را حدس نمی‌زند. مقدار قدیمی با طول نامعتبر خودکار اصلاح یا حذف نمی‌شود؛ ثبت مجدد نیاز به اصلاح صریح دارد.
- شمارهٔ اقتصادی خریدار و گزینهٔ فعال در فرم ایجاد دیده نشوند. وضعیت قدیمی و شمارهٔ اقتصادی در ذخیره‌سازی/اسنپ‌شات‌ها نگه داشته می‌شوند. تغییر فعال/غیرفعال از فهرست موجود همچنان ممکن است. اطلاعات اقتصادی فروشنده تغییر نکرده است.
- در پیش‌نویس موجود، تاریخ را به ابتدای فصل دیگر تغییر دهید. سال/دوره فوراً عوض شوند و پس از ذخیره و بازکردن همان مقادیر بمانند. یادداشت دستی باید جدا از شرح و اطلاعات حساب ذخیره شود.
- در تنظیمات، حساب‌های بانکی، نام بانک، شبا، کارت و اطلاعات تکمیلی همان حساب را بررسی کنید. حساب قبلی شرکت عیناً به ساختار حساب‌ها منتقل شده و حذف نشده است؛ حساب ساختگی جدیدی به‌عنوان نمونه اضافه نشده است. حساب جدید فقط با اقدام خود کاربر ثبت می‌شود. همیشه یک حساب پیش‌فرض بین حساب‌های موجود نگهداری می‌شود؛ برای عوض کردن پیش‌فرض، حساب دیگری را انتخاب کنید. حساب‌ها حذف فیزیکی ندارند.
- انتخاب حساب در پیش‌نویس پس از بازکردن بماند. اطلاعات حساب در زمان صدور از حساب انتخاب‌شده اسنپ‌شات می‌شود؛ تغییر بعدی حساب نباید فاکتور صادرشده را تغییر دهد. فاکتورهای قبلی حسابی از دادهٔ جاری به خود نمی‌گیرند. اصلاح هم‌شماره نیز مجوز تغییر حساب نهایی نیست.
- در «فاکتور کل»، ردیف ذخیره‌شدهٔ صادرشده را انتخاب و اعلام شده/اعلام نشده را با تأیید تغییر دهید. فیلترها، مرتب‌سازی و جمع‌ها حفظ شوند. این کار صرفاً ثبت دستی است و چیزی به سامانهٔ مودیان یا Excel ارسال نمی‌کند.
- **علامت اعلام‌شده سابقهٔ دائمی ایمنی دارد.** حتی برگرداندن نمایش به اعلام‌نشده، مجوز اصلاح فاکتوری را که قبلاً اعلام‌شده بوده نمی‌دهد. سیاست شرکت برای رفع این محدودیت هنوز تعریف نشده است. برای بررسی دستی، این نکته را قبل از اعلام‌شده کردن فاکتور قابل اصلاح در نظر بگیرید.
- فاکتور جدید واقعاً هنگام صدور «اعلام نشده» می‌گیرد. برای فاکتور قدیمی نامشخص، وضعیت حدس زده نمی‌شود؛ تأیید دستی اول ثبت می‌شود. فاکتور باطل‌شده همیشه از چرخهٔ عمر باطل نمایش داده می‌شود؛ وضعیت مالیاتی ذخیره‌شده مستقل باقی می‌ماند و از این دکمه‌ها نمی‌توان آن را ابطال یا احیا کرد.
- ردیف تاریخی فقط وضعیت دستی مستقل می‌گیرد؛ سلول‌های اصلی، منبع و اثر انگشت واردکردن تغییر نمی‌کنند. واردکردن تکراری همان منبع نباید رکورد را تکثیر یا وضعیت دستی را حذف کند. نمایش خریدار تاریخی، شناسهٔ ترکیبی اقتصادی/ملی را تفسیر نمی‌کند؛ متن ترکیبی اصلی بدون نمایش در اطلاعات ذخیره‌شده و فایل اصلی محفوظ است.

## Storage and safety

- BusinessWorkflowSchema extension v1 adds CompanyBankAccounts, a nullable Invoices.BankAccountId and InvoiceReportingStates. The migration is one immediate transaction with foreign-key validation and a verified pre-migration online backup; this one-off backup deliberately skips retention pruning so no old backup is deleted. Ordinary configured backup behavior stays unchanged. Existing core user_version remains 7. A migration audit is appended; original customer/product/invoice/financial/history rows are retained.
- Legacy company bank name/IBAN/card/information are copied as existing account data, never fabricated. All finalized invoices retain their original CompanySnapshotJson. Issuance resolves the default or selected account in its existing transaction and captures its banking fields in that JSON. Normal backup/restore already includes the extension and synchronization metadata through SQLite online backup; restores remain non-issuing/read-only.
- Manual reporting metadata uses source kind plus database record ID. It does not replace lifecycle status or historical raw cells. Updates recheck existence, cancellation, number conflicts and the expected status in a serialized transaction and append a Windows-actor audit. EverReported cannot be cleared or deleted; reporting metadata cannot be moved to another identity. Correction checks consult this state inside the existing correction transaction.
- Controls are enabled only for the explicitly migrated local Pilot under TestOutput. Existing normal databases are not migrated or selected by these commands. No demo seeding, financial arithmetic change, Excel write, printing redesign or production activation is included.

## Stage validation

One Release solution/application build completed with no warnings/errors. The single full regression run passed 572 of 573 tests; the remaining old UI assertion expected the now-hidden combined buyer identifier. Its replacement verifies that the original value remains in SQLite and the economic display is absent. All 48 affected workflow/persistence tests then passed in a targeted Release rerun, compiling only the tests. The application and full suite were not rebuilt/rerun. The existing TEST migration preserved all original rows in 15 tables, including 11 invoices, 4 buyers and 6 products; the protected-file comparison found only the intended TEST database changed.
