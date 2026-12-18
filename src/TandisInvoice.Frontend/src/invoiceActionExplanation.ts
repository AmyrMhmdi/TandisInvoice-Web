// Presentation only: never changes server capabilities, receipts or write gates.
export const correctionProofExplanation='اصلاح با حفظ شماره به پشتیبان و تأیید بازیابی معتبر برای همین نسخهٔ فاکتور نیاز دارد.';
export function invoiceActionExplanation(raw:string|undefined,fallback='این عملیات فعلاً در دسترس نیست؛ مجوز و پیش‌نیازهای آن باید بررسی شود.'){
 const value=(raw??'').trim();if(!value)return fallback;
 if(!/[\u0600-\u06ff]/.test(value))return /backup|restore|checkpoint|manifest|receipt|DBCC/i.test(value)?correctionProofExplanation:fallback;
 const text=value.replace(/\bSQL\b/g,'پایگاه داده').replace(/\blifecycle\b/gi,'عملیات فاکتور').replace(/\bsession\b/gi,'نشست').replace(/\bExcel\b/g,'فایل مرتبط').replace(/\bCore\b/g,'اطلاعات فاکتور').replace(/\bWPF\b/g,'نسخهٔ ویندوز');
 return /[a-z]/i.test(text)?fallback:text;
}
