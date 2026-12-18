import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
test('seller label changes alone and keeps buyer key/caption',()=>{
 const s=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',import.meta.url),'utf8');
 assert.ok(s.includes("label={buyer?'شناسه ملی / کد ملی':'شناسه ملی'}"));
 assert.ok(s.includes("value={v('NationalIdentifier','شناسه ملی / کد ملی')}"));
});
test('confirmation explains independent customer notes and internal history',()=>{
 const s=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/InvoiceLifecycleControls.tsx',import.meta.url),'utf8');
 assert.ok(s.includes('فقط در تاریخچه ثبت می‌شود'));
 assert.ok(s.includes('حذف خودکار انجام نمی‌شود'));
 assert.ok(!s.includes('علت به یادداشت فاکتور افزوده می‌شود.'));
 assert.ok(s.includes("onRetry={()=>void execute(pending??undefined)}"));
});
