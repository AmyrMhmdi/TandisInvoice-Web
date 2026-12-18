// Offline UI/transport only. No HTTP or SQL execution.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/BankAccounts.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const source=readFileSync(path,'utf8'),out=await transformWithOxc(source,'BankAccounts.tsx');
const code=out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
const bank={id:'9223372036854775807',revision:'9007199254740993',bankName:'بانک نمونه',iban:'IR0000123',cardNumber:'00001234',information:'اطلاعات قدیمی',isDefault:true,label:'بانک نمونه — پیش‌فرض'};
const catalog=banks=>({scope:'local-sql-sandbox',readOnly:true,banks});
test('Int64 strings including historical zero/negative IDs remain readable without Number coercion',()=>{
  assert.equal(ui.isBankCatalog(catalog([bank,{...bank,id:'0'},{...bank,id:'-9223372036854775808'}])),true);
  assert.equal(ui.isBankCatalog(catalog([{...bank,id:9007199254740992}])),false);
  assert.equal(ui.isBankCatalog(catalog([{...bank,id:'9223372036854775808'}])),false);
  assert.equal(ui.isBankCatalog(catalog([bank,bank])),false);
});
test('empty list has explicit no-account state, disabled selector and no fallback details',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.BankAccountSelection,{banks:[],selectedId:'',onSelect:()=>{throw Error('no actions');}}));
  assert.match(html,/حسابی ثبت نشده است/);assert.match(html,/<select[^>]*disabled=""/);assert.doesNotMatch(html,/<dl>/);
  assert.match(html,/اطلاعات DEMO یا بانک قدیمی شرکت جایگزین نشد/);
});
test('local selection displays exact bank/revision and read-only default without changing source',()=>{
  const rows=[bank,{...bank,id:'0',bankName:'بانک تاریخی',isDefault:false,label:'بانک تاریخی'}],before=JSON.stringify(rows);
  const render=id=>renderToStaticMarkup(React.createElement(ui.BankAccountSelection,{banks:rows,selectedId:id,onSelect:()=>{throw Error('SSR must not select');}}));
  const html=render(bank.id);for(const text of ['9223372036854775807','9007199254740993','IR0000123','00001234','اطلاعات قدیمی','بله'])assert.ok(html.includes(text),text);
  assert.match(render('0'),/<option value="0" selected="">/);assert.equal(JSON.stringify(rows),before);
  assert.doesNotMatch(html,/<form|type="submit"/);assert.match(html,/انتخاب فقط برای مشاهده است/);
  assert.equal((html.match(/<button[^>]*disabled=""/g)||[]).length,2);
});
test('bank reads are independent and GET-only with loading/error and stale-response protection',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.default,{active:false}));assert.match(html,/در حال دریافت حساب‌های بانکی/);
  const start=source.indexOf("if(!active)return;const abort="),end=source.indexOf('},[active,reload]);',start);
  assert.ok(start>0&&end>start);const read=source.slice(start,end);
  assert.match(read,/signal:abort\.signal/);assert.match(read,/abort\.abort/);assert.doesNotMatch(read,/POST|demoBanks|parseInt|parseFloat/);
});
