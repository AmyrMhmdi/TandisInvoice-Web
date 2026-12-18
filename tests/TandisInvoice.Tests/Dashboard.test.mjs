import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/Dashboard.tsx',import.meta.url),require=createRequire(path);
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const {code}=await transformWithOxc(readFileSync(path,'utf8'),'Dashboard.tsx');
const ui=await import('data:text/javascript;base64,'+Buffer.from(code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href))).toString('base64'));
const actions={onOpen:()=>{},onNew:()=>{},onReload:()=>{}};
const data={scope:'local-sql-sandbox',readOnly:true,currency:'IRR',canCreateDraft:false,recordedCount:'2',validSalesRials:'18446744073709551614',validSalesText:'18,446,744,073,709,551,614',draftCount:'0',issuedCount:'1',cancelledCount:'1',conflictingNumbers:'0',invalidRecords:'0',recent:[{id:'9223372036854775807',revision:'9223372036854775807',numberLabel:'1010',status:'Cancelled',statusLabel:'باطل‌شده',date:'2026-11-18',persianDate:'1405/08/27',customerName:'خریدار ذخیره‌شده',finalRials:'1320000',finalRialsText:'1,320,000',canReopen:true}]};
test('dashboard preserves large decimal and Int64 strings and rejects unsafe partial contracts',()=>{
 assert.equal(ui.isDashboard(data),true);assert.equal(ui.isDashboard({...data,recordedCount:2}),false);
 assert.equal(ui.isDashboard({...data,recent:[{...data.recent[0],id:9007199254740992}]}),false);
 assert.equal(ui.isDashboard({...data,validSalesRials:'1e20'}),false);assert.equal(ui.isDashboard({...data,recent:Array(6).fill(data.recent[0])}),false);
 assert.equal(ui.dashboardDigits(data.validSalesRials),'۱۸۴۴۶۷۴۴۰۷۳۷۰۹۵۵۱۶۱۴');
});
test('WPF cards and recent reopen preserve snapshots and readonly new action',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.DashboardView,{...actions,state:{status:'ready',data}}));
 for(const label of ['کل فاکتورهای ثبت‌شده','فروش معتبر کل (ریال)','پیش‌نویس','صادرشده در برنامه','باطل‌شده در برنامه','آخرین فاکتورهای برنامه','خریدار ذخیره‌شده','بازکردن'])assert.ok(html.includes(label));
 assert.match(html,/data-invoice-id="9223372036854775807"/);assert.match(html,/disabled="">فاکتور جدید/);
 assert.ok(html.includes('۱۸,۴۴۶,۷۴۴,۰۷۳,۷۰۹,۵۵۱,۶۱۴'));assert.doesNotMatch(html,/DEMO/);
});
test('loading/error show unknown values rather than fabricated zero; real empty is explicit',()=>{
 for(const state of [{status:'loading'},{status:'error',message:'خطای SQL'}]){const html=renderToStaticMarkup(React.createElement(ui.DashboardView,{...actions,state}));assert.match(html,/—/);assert.doesNotMatch(html,/هنوز فاکتوری در برنامه ثبت نشده/);}
 const html=renderToStaticMarkup(React.createElement(ui.DashboardView,{...actions,state:{status:'ready',data:{...data,recent:[],recordedCount:'0',validSalesRials:'0',validSalesText:'0'}}}));assert.match(html,/هنوز فاکتوری در برنامه ثبت نشده/);
});
