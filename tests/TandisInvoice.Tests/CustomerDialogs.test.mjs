// Focused offline UI rendering/keyboard checks; no browser, SQL or requests.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/CustomerDialogs.tsx',import.meta.url);
const require=createRequire(path),React=require('react');
const {renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const output=await transformWithOxc(readFileSync(path,'utf8'),'CustomerDialogs.tsx');
const linked=output.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,quote,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));
const noop=()=>{throw Error('Rendering must not dispatch actions');};
const value={name:'خریدار نمونه',personType:'Natural',nationalIdentifier:'0012345678',postalCode:'1234567890',province:'تهران',city:'تهران',address:'نشانی',phone:'09123456789',notes:'خط اول\nخط دوم'};
const form=extra=>renderToStaticMarkup(React.createElement(ui.CustomerEditorDialog,{value,editing:false,sql:true,canWrite:false,busy:false,pending:false,message:'',errors:{},onChange:noop,onSubmit:noop,onCancel:noop,onRetry:noop,...extra}));

test('details match WPF fields, retain legacy location read-only and never expose activation/economic inputs',()=>{
  const customer=Object.freeze({...value,county:'شهرستان تاریخی',economicNumber:'LEGACY-SECRET',isActive:false});
  const html=renderToStaticMarkup(React.createElement(ui.CustomerDetailsDialog,{customer,onDismiss:noop}));
  assert.match(html,/<dialog/);assert.match(html,/جزئیات خریدار/);assert.equal((html.match(/<dt>/g)||[]).length,8);
  assert.match(html,/تهران \/ شهرستان تاریخی \/ تهران/);assert.match(html,/خط اول\nخط دوم/);
  assert.doesNotMatch(html,/<input|LEGACY-SECRET|غیرفعال/);assert.match(html,/>بستن<\/button>/);
  assert.equal(customer.county,'شهرستان تاریخی');assert.equal(customer.isActive,false);
});
test('missing details use the final WPF display fallback',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.CustomerDetailsDialog,{customer:{name:'نمونه'},onDismiss:noop}));
  assert.match(html,/ثبت نشده/);assert.match(html,/شناسهٔ ملی/);
});
test('read-only SQL session can inspect forms but cannot save',()=>{
  const html=form();
  assert.match(html,/افزودن خریدار/);assert.match(html,/<button type="submit"[^>]*disabled=""[^>]*>ذخیره<\/button>/);
  assert.match(html,/<button type="button">انصراف<\/button>/);assert.doesNotMatch(html,/<fieldset[^>]*disabled/);
  assert.ok(html.indexOf('نام خریدار / شرکت')<html.indexOf('نوع شخص (اختیاری)'));
  assert.doesNotMatch(html,/type="checkbox"|type="radio"|customer-form-(?:economicNumber|county|isActive)/);
  assert.match(html,/id="customer-form-nationalIdentifier"[^>]*maxLength="10"/);
});
test('edit keeps raw legacy values and exposes server errors inside modal',()=>{
  const html=form({editing:true,canWrite:true,value:{...value,nationalIdentifier:'12345678901234567890'},message:'خطای Core'});
  assert.match(html,/ویرایش خریدار/);assert.match(html,/value="12345678901234567890"/);
  assert.match(html,/<p role="alert">خطای Core<\/p>/);assert.doesNotMatch(html,/<button type="submit"[^>]*disabled/);
});
test('ambiguous write blocks discard/new save but leaves exact-key retry accessible inside modal',()=>{
  const html=form({pending:true,canWrite:true});
  assert.match(html,/<fieldset[^>]*disabled=""/);
  assert.match(html,/<button type="button">تکرار همان درخواست<\/button>/);
  assert.match(html,/<button type="submit"[^>]*disabled/);assert.match(html,/<button type="button" disabled="">انصراف<\/button>/);
});
test('busy blocks retry too; DEMO stays visibly separate',()=>{
  assert.match(form({pending:true,busy:true,canWrite:true}),/<button type="button" disabled="">تکرار همان درخواست<\/button>/);
  assert.match(form({sql:false}),/پیش‌نمایش تغییرات \(DEMO\)/);
});
for(const [key,tag,blocked] of [['Enter','INPUT',true],['Enter','TEXTAREA',false],['Enter','BUTTON',false],[' ','INPUT',false]])
  test(`WPF keyboard ${key}/${tag}`,()=>{
    let prevented=false;ui.preventCustomerImplicitSubmit({key,target:{tagName:tag},preventDefault(){prevented=true;}});
    assert.equal(prevented,blocked);
  });
test('customer screen retains four-column row selection and double-click details',()=>{
  const app=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/App.tsx',import.meta.url),'utf8');
  const start=app.indexOf('<table className="customer-table" role="grid" aria-multiselectable="false" aria-label="فهرست خریداران">'),end=app.indexOf('</table>',start);
  assert.ok(start>=0&&end>start);const section=app.slice(start,end+8);
  assert.match(section,/aria-multiselectable="false"/);assert.match(section,/onDoubleClick/);assert.match(section,/aria-selected/);
  assert.doesNotMatch(section,/type="checkbox"|type="radio"|selected\.isActive/);
  assert.equal((section.match(/<th scope="col">/g)||[]).length,4);
});
