export function archiveActionLabel(action:string):string {
 return ({Cancel:'ابطال',InvoiceCancelled:'ابطال',Replace:'جایگزینی',InvoiceReplaced:'جایگزینی',Correct:'اصلاح',InvoiceCorrected:'اصلاح'} as Record<string,string>)[action]??'رویداد بایگانی‌شده';
}
export function archiveLocalDate(at:string):string {
 const date=new Date(at);
 if(!Number.isFinite(date.getTime()))return 'زمان نامعتبر — نیازمند بررسی';
 return new Intl.DateTimeFormat('fa-IR-u-ca-persian',{year:'numeric',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',second:'2-digit',hour12:false,timeZoneName:'short'}).format(date);
}
