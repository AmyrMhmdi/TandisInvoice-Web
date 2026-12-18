// Offline bank editing: rendering and request/recovery boundaries, no HTTP/SQL.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/BankAccounts.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const source=readFileSync(path,'utf8'),out=await transformWithOxc(source,'BankAccounts.tsx');
const linked=out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));
const value={id:'9223372036854775807',revision:'9007199254740993',bankName:'بانک قدیمی',ibanDigits:'000000000000000000000001',cardNumber:'0000123456789012',information:'سطر اول\nدوم',isDefault:true};

test('bank input rejects oversize/invalid typing and paste without truncation; normalizes digits spaces and IR',()=>{
 assert.equal(ui.bankDigits('۰۰۰۰ ۱۲۳۴ ۵۶۷۸ ۹۰۱۲',16),'0000123456789012');
 assert.equal(ui.bankDigits('ir ۰۰۰۰ ۰۰۰۰ ۰۰۰۰ ۰۰۰۰ ۰۰۰۰ ۰۰۰۱',24),'000000000000000000000001');
 assert.equal(ui.bankDigits('12345678901234567',16),null);assert.equal(ui.bankDigits('IR'+'1'.repeat(25),24),null);
 for(const text of ['12a3','1.23','1-23','IR123'])assert.equal(ui.bankDigits(text,16),null);
 assert.equal(ui.bankDigits('IR12a3',24),null);assert.equal(ui.bankDigits('١٢٣',16),'123');assert.equal(ui.bankDigits('',24),'');
 const html=renderToStaticMarkup(React.createElement(ui.BankDigitInput,{id:'card',limit:16,value:'0000123456789012',onChange:()=>{}}));
 assert.match(html,/inputmode="numeric"/i);assert.doesNotMatch(html,/maxlength/i);assert.match(html,/0000123456789012/);
});
test('bank form preserves raw digits and detached values with WPF fields',()=>{
  const before=JSON.stringify(value),html=renderToStaticMarkup(React.createElement(ui.BankEditor,{value,blocked:false,defaultLocked:true,onChange:()=>{throw Error('render must not edit');}}));
  for(const text of ['نام بانک','شمارهٔ شبا','شمارهٔ کارت','اطلاعات حساب','حساب پیش‌فرض صدور','000000000000000000000001','0000123456789012'])assert.ok(html.includes(text),text);
  assert.match(html,/type="checkbox"[^>]*disabled=""[^>]*checked=""/);assert.match(html,/<textarea/);assert.match(html,/dir="ltr"/);
  assert.equal(JSON.stringify(value),before);assert.doesNotMatch(html,/CompanyName|nextInvoiceNumber/);
});
test('busy form gates fields; empty new account has no implicit master ID',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.BankEditor,{value:{...value,id:null,revision:'0'},blocked:true,defaultLocked:false,onChange:()=>{}}));
  assert.match(html,/<fieldset[^>]*disabled=""/);assert.match(html,/افزودن حساب/);
});
test('read-only bank catalog remains backward compatible; write capability is explicitly typed',()=>{
  const bank={id:'1',revision:'0',bankName:'bank',iban:'',cardNumber:'',information:'',isDefault:true,label:'bank'};
  const base={scope:'local-sql-sandbox',readOnly:true,banks:[bank]};assert.equal(ui.isBankCatalog(base),true);
  assert.equal(ui.isBankCatalog({...base,writesEnabled:'true'}),false);
  assert.equal(ui.isBankCatalog({...base,writesEnabled:false,actor:'SERVER\\staff'}),true);
});
test('HTTP save is explicit, key/body durable before POST, default change confirmed and Cancel local',()=>{
  assert.ok(source.indexOf('localStorage.setItem(pendingKey(operation.actor)')<source.indexOf("fetch('/api/sandbox/bank-accounts',{method:'POST'"));
  assert.match(source,/body:operation\.body/);assert.match(source,/operation\.key/);assert.match(source,/window\.confirm/);
  assert.match(source,/defaultLocked=\{original\?\.isDefault===true\}/);assert.match(source,/bank\.id==='0'/);
  assert.match(source,/setEditor\(null\);setOriginal\(null\);setFeedback\(''\)/);assert.doesNotMatch(source,/setInterval|parseInt|parseFloat/);
});
