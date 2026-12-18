import {frontendModule} from './FrontendTestModule.mjs';
// Offline render/transport checks only: no browser, HTTP or SQL.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/CompanySettings.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const source=readFileSync(path,'utf8');
const ui=await import(await frontendModule('CompanySettings.tsx'));
const settings={companyName:'DEMO شرکت',economicNumber:'',nationalIdentifier:'00123',postalCode:'0123456789',province:'استان',city:'شهر',address:'سطر اول\nدوم',phone:'02100000000',bankName:'بانک DEMO',bankInformation:'اطلاعات',iban:'IR000000000000000000000000',cardNumber:'0000000000000000',defaultTaxBasisPoints:'925',nextInvoiceNumber:'9223372036854775807'};
const value={scope:'local-sql-sandbox',readOnly:true,settings,taxPercentText:'9.25'};
test('settings strings, nullable counter and Int64 precision survive transport',()=>{
  assert.equal(ui.isCompanySettings(value),true);
  assert.equal(ui.isCompanySettings({...value,settings:{...settings,nextInvoiceNumber:null}}),true);
  assert.equal(ui.isCompanySettings({...value,settings:{...settings,nextInvoiceNumber:9007199254740992}}),false);
  assert.equal(ui.isCompanySettings({...value,settings:{...settings,phone:null}}),false);
  assert.equal(ui.isCompanySettings({...value,readOnly:false}),false);
});
test('read-only WPF fields render raw values without County or save controls',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.CompanySettingsView,{value}));
  for(const text of ['DEMO شرکت','00123','0123456789','9223372036854775807','9.25%','شمارهٔ شبا','شمارهٔ کارت','شماره فاکتور بعدی — فقط خواندنی'])assert.ok(html.includes(text),text);
  assert.doesNotMatch(html,/<input|<form|<button|شهرستان/);
  assert.match(html,/dir="ltr"/);
});
test('initial loading has explicit read-only scope, with no fetch during SSR',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.default,{active:false}));
  assert.match(html,/در حال خواندن تنظیمات/);assert.match(html,/ذخیرهٔ تنظیمات شرکت در این نشست غیرفعال است/);
  assert.doesNotMatch(html,/type="submit"|type="password"/);assert.match(html,/disabled=""/);
});
