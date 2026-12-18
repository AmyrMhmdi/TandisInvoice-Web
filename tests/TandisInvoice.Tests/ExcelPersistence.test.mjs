import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/ExcelPersistencePanel.tsx',import.meta.url),require=createRequire(path);
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
import {frontendModule} from './FrontendTestModule.mjs';
const text=readFileSync(path,'utf8');
const ui=await import(await frontendModule('ExcelPersistencePanel.tsx'));

test('tax-status capability is independent and defaults closed for UI writes and pending replay',()=>{
 const tax='/api/sandbox/excel/tax-status',settings='/api/sandbox/excel/default';
 assert.equal(ui.excelWriteAllowed({writesEnabled:true},tax),false);
 assert.equal(ui.excelWriteAllowed({writesEnabled:true,taxStatusWritesEnabled:false},tax),false);
 assert.equal(ui.excelWriteAllowed({writesEnabled:true,taxStatusWritesEnabled:false},settings),true);
 assert.equal(ui.excelWriteAllowed({writesEnabled:false,taxStatusWritesEnabled:true},tax),true);
 assert.equal(ui.excelWriteAllowed({writesEnabled:false,taxStatusWritesEnabled:true},settings),false);
 assert.match(text,/گردش کار مستقل وضعیت مالیاتی/);assert.match(text,/excelWriteAllowed\(state,pending.path\)/);
});
test('identifier persistence keeps Int64, raw Unicode digits and original SQL NULL distinct',()=>{
 const id='9223372036854775807',items=[{productId:id,value:'۲۷۲۰۰۰۰۰۵۷۷۵۷',source:'انتخاب این نوبت'},{productId:id,value:'۲۷۲۰۰۰۰۰۵۷۷۵۷',source:'انتخاب این نوبت'},{productId:'8',value:'001',source:'اسنپ‌شات'}],products=[{id,sstid:null},{id:'8',sstid:'001'}],before=JSON.stringify({items,products});
 assert.deepEqual(ui.productIdentifierChanges(items,products),[{id,original:null,value:'۲۷۲۰۰۰۰۰۵۷۷۵۷'}]);assert.equal(JSON.stringify({items,products}),before);
});
test('conflicting batch identifiers reject before a persistence request can be constructed',()=>{
 assert.throws(()=>ui.productIdentifierChanges([{productId:'7',value:'a',source:'انتخاب'},{productId:'7',value:'b',source:'انتخاب'}],[{id:'7',sstid:''}]),/یکسان/);
});
test('unavailable prerequisites do not invent enabled controls, saved data or fake backup proof',()=>{
 const props={mode:'summary',file:null,selected:[],items:[],defaultValue:'2720000057757',onDefault:()=>{},onCancel:()=>{},onTemplate:()=>{},blocked:false,onBlocked:()=>{},columns:[]};
 const html=renderToStaticMarkup(React.createElement(ui.default,props));assert.match(html,/محافظت‌شده/);assert.match(html,/بازیابی جداگانه/);assert.doesNotMatch(html,/>ذخیره شناسه|>تأیید و افزودن|>ثبت در Excel TEST/);
 assert.match(text,/fileName/);assert.match(text,/fileHash/);assert.match(text,/setBroken\(true\)/);assert.match(text,/idempotency_conflict|code==='stale'/);
});
