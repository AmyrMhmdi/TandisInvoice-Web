import {frontendModule} from './FrontendTestModule.mjs';
// Offline shared-form/transport checks. No browser, HTTP or SQL.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/CompanySettings.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const source=readFileSync(path,'utf8');
const fields=await import(await frontendModule('CompanyFields.tsx'));
const ui=await import(await frontendModule('CompanySettings.tsx'));
const input={companyName:'شرکت DEMO',economicNumber:'',nationalIdentifier:'00123',postalCode:'',province:'استان',city:'شهر',phone:'',address:'دو سطر\nدوم',taxPercentage:'۹٫۲۵'};
const settings={...input,defaultTaxBasisPoints:'0',nextInvoiceNumber:'9223372036854775807',bankName:'untouched',bankInformation:'legacy',iban:'IR001',cardNumber:'000'};
test('shared WPF/DEMO company fields preserve raw values, RTL and editable/cancel-compatible copies',()=>{
  const before=JSON.stringify(input);
  const html=renderToStaticMarkup(React.createElement(fields.CompanyFields,{value:input,readOnly:false,onChange:()=>{throw Error('render must not edit');}}));
  for(const text of ['نام شرکت','شمارهٔ اقتصادی','شناسهٔ ملی','نشانی','مالیات پیش‌فرض','00123','۹٫۲۵'])assert.ok(html.includes(text),text);
  assert.match(html,/<textarea/);assert.match(html,/dir="ltr"/);assert.doesNotMatch(html,/شهرستان|nextInvoiceNumber|bankName/);
  assert.equal(JSON.stringify(input),before);
  const readonly=renderToStaticMarkup(React.createElement(fields.CompanyFields,{value:input,readOnly:true,onChange:()=>{}}));
  assert.match(readonly,/readOnly=""/i);
});
test('write contract selects only original editable fields; bank/counter never enter body',()=>{
  const body=ui.composeCompanySave(settings,input);
  assert.equal(body.original.defaultTaxBasisPoints,'0');assert.equal(body.input.taxPercentage,'۹٫۲۵');
  assert.deepEqual(Object.keys(body.original).sort(),['companyName','economicNumber','nationalIdentifier','postalCode','province','city','phone','address','defaultTaxBasisPoints'].sort());
  const json=JSON.stringify(body);assert.doesNotMatch(json,/nextInvoiceNumber|bankName|bankInformation|iban|cardNumber|actor|county/);
  assert.equal(settings.nextInvoiceNumber,'9223372036854775807');
});
test('old read response stays compatible; new write capabilities fail closed',()=>{
  const value={scope:'local-sql-sandbox',readOnly:true,settings:{...settings},taxPercentText:'0'};
  assert.equal(ui.isCompanySettings(value),true);
  assert.equal(ui.isCompanySettings({...value,writesEnabled:true,actor:'SERVER\\operator'}),true);
  assert.equal(ui.isCompanySettings({...value,writesEnabled:'true'}),false);
  assert.equal(ui.isCompanySettings({...value,settings:{...settings,nextInvoiceNumber:9007199254740992}}),false);
});
test('recovery is retained before POST; Core owns validation and no automatic write retry exists',()=>{
  assert.ok(source.indexOf('localStorage.setItem(recoveryKey(operation.actor)')<source.indexOf("fetch('/api/sandbox/company-settings',{method:'POST'"));
  assert.match(source,/operation\.body/);assert.match(source,/operation\.key/);
  assert.match(source,/company-settings\/validate/);assert.doesNotMatch(source,/\b(?:parseFloat|parseInt|Number)\s*\(/);
  assert.match(source,/key="company-edit" type="button"/);assert.match(source,/key="company-save" type="submit"/);
  assert.match(source,/v\.code==='stale'/);assert.doesNotMatch(source,/setInterval/);
});
test('DEMO still consumes the shared fields and SQL has no fabricated bank selector',()=>{
  const app=readFileSync(new URL('App.tsx',path),'utf8');
  assert.match(app,/CompanyFields value=\{companyValues\}/);assert.match(app,/DEMO — پیش‌نمایش ساختگی/);
  assert.match(app,/settingsBlocked/);assert.match(source,/جدا از فهرست حساب‌ها/);
});

test('legacy blank name remains blank in a detached form; only explicit input enters Save',()=>{
  const original={...settings,companyName:'',phone:'  ',defaultTaxBasisPoints:'0'};
  const raw=JSON.stringify(original);
  const form=ui.companyFormFrom({scope:'local-sql-sandbox',readOnly:true,settings:original,taxPercentText:'0'});
  assert.equal(form.companyName,'');assert.equal(form.taxPercentage,'0');
  assert.equal(ui.isLegacyBlankCompany(original),true);
  form.companyName='نام انتخابی';form.taxPercentage='۹٫۲۵';
  const body=ui.composeCompanySave(original,form);
  assert.equal(body.original.companyName,'');assert.equal(body.original.phone,'  ');
  assert.equal(body.original.defaultTaxBasisPoints,'0');assert.equal(body.input.companyName,'نام انتخابی');
  assert.equal(JSON.stringify(original),raw);
  assert.doesNotMatch(JSON.stringify(body),/bankName|nextInvoiceNumber|county/);
});

test('Core field feedback only binds known form fields without new JS validation rules',()=>{
  assert.deepEqual(ui.companyFieldErrors({companyName:'خطا',taxPercentage:'مالیات نامعتبر',phone:12,actor:'forbidden',nextInvoiceNumber:'bad'}),{companyName:'خطا',taxPercentage:'مالیات نامعتبر'});
  assert.deepEqual(ui.companyFieldErrors(null),{});
  const html=renderToStaticMarkup(React.createElement(fields.CompanyFields,{value:input,readOnly:false,errors:{postalCode:'خطای Core'},prefix:'sql-company',onChange:()=>{}}));
  assert.match(html,/aria-invalid="true"/);assert.match(html,/sql-company-postalCode-error/);assert.match(html,/خطای Core/);
});

test('same-tick submission lock, explicit legacy consent and pending-safe retry remain wired',()=>{
  assert.match(source,/mutation\.current=true/);
  assert.match(source,/isLegacyBlankCompany\(value\.settings\)&&!window\.confirm/);
  assert.match(source,/\(!retry&&stale\)/);
  assert.match(source,/beforeunload/);
  assert.match(source,/errors=\{fieldErrors\}/);
  assert.doesNotMatch(source,/مدیریت حساب‌های بانکی هنوز متصل نیست/);
});
