import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {stripTypeScriptTypes} from 'node:module';
const source=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/historyPresentation.ts',import.meta.url),'utf8');
const js=stripTypeScriptTypes(source);
const {archiveActionLabel,archiveLocalDate}=await import('data:text/javascript;base64,'+Buffer.from(js).toString('base64'));
test('current and historical action names have Persian labels; unknown codes stay internal',()=>{
 for(const [a,b] of [['Correct','InvoiceCorrected'],['Cancel','InvoiceCancelled'],['Replace','InvoiceReplaced']]){
  assert.equal(archiveActionLabel(a),archiveActionLabel(b));assert.match(archiveActionLabel(a),/[\u0600-\u06ff]/);
 }
 assert.equal(archiveActionLabel('InternalUnknownCode'),'رویداد بایگانی‌شده');
});
test('Persian calendar and local time represent the same instant without altering evidence',()=>{
 process.env.TZ='Asia/Tehran';
 const at='2026-03-21T00:00:00Z';
 assert.equal(archiveLocalDate(at),archiveLocalDate('2026-03-21T03:30:00+03:30'));
 assert.match(archiveLocalDate(at),/۱۴۰۵/);assert.match(archiveLocalDate(at),/۰۳:۳۰/);
 assert.equal(at,'2026-03-21T00:00:00Z');
 assert.equal(archiveLocalDate('invalid'),'زمان نامعتبر — نیازمند بررسی');
});
test('history closes without replay; authenticated evidence and archived printing remain',()=>{
 const ui=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/InvoiceLifecycleControls.tsx',import.meta.url),'utf8');
 assert.ok(ui.includes('if(history!==null){setHistory(null);return;}'));
 assert.ok(ui.includes('aria-expanded={history!==null}'));
 assert.ok(ui.includes('onClick={()=>onPrintArchive(index)}'));
 assert.ok(ui.includes('href={`/api/sandbox/invoices/${encodeURIComponent(loaded.document.id)}/lifecycle-history`}'));
 assert.ok(!ui.includes('JSON.stringify(history'));
 assert.ok(ui.includes('archiveActionLabel(entry.action)'));
 assert.ok(ui.includes('archiveLocalDate(entry.at)'));
});
