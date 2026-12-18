import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {frontendModule} from './FrontendTestModule.mjs';
const ui=await import(await frontendModule('ExcelManagement.tsx'));
const fallback='2720000057757',saved='1111111111111',explicit='2222222222222',manual='3333333333333';
const doc=(sstid=null,productId='7',id='1')=>[{id,number:'2139',items:[{lineNumber:1,productId,productName:'synthetic',sstid}]}];
const products=[{id:'7',sstid:saved}];
test('new sessions reuse saved product identifiers without mutating invoice snapshots',()=>{
 const documents=doc(),before=JSON.stringify(documents),pBefore=JSON.stringify(products);
 const result=ui.initializeTaxItems(documents,[],products,fallback);
 assert.equal(result[0].value,saved);assert.equal(result[0].source,'شناسهٔ ذخیره‌شدهٔ کالا');
 assert.equal(JSON.stringify(documents),before);assert.equal(JSON.stringify(products),pBefore);
 assert.equal(ui.initializeTaxItems(documents,[],products,fallback)[0].value,saved);
});
test('valid explicit invoice identifiers precede saved product values',()=>{
 assert.equal(ui.initializeTaxItems(doc(explicit),[],products,fallback)[0].value,explicit);
 assert.equal(ui.initializeTaxItems(doc('۲۲۲۲۲۲۲۲۲۲۲۲۲'),[],products,fallback)[0].value,'۲۲۲۲۲۲۲۲۲۲۲۲۲');
 assert.equal(ui.initializeTaxItems(doc('bad'),[],products,fallback)[0].value,saved);
});
test('manual overrides survive refresh, product reuse and validation errors',()=>{
 const original=ui.initializeTaxItems(doc(explicit),[],products,fallback);
 const edited=ui.identifierChange(original,0,manual);
 assert.equal(ui.initializeTaxItems(doc(explicit),edited,products,fallback)[0].value,manual);
 assert.equal(ui.initializeTaxItems(doc(explicit,'7','2'),edited,products,fallback)[0].value,manual);
 const invalid=ui.identifierChange(original,0,'invalid');
 assert.equal(ui.initializeTaxItems(doc(explicit),invalid,products,fallback)[0].value,'invalid');
 assert.equal(original[0].value,explicit);
});
test('missing invalid and unlinked product identifiers retain default fallback',()=>{
 for(const productId of [null,'0','-7','8'])assert.equal(ui.initializeTaxItems(doc(null,productId),[],products,fallback)[0].value,fallback);
 assert.equal(ui.initializeTaxItems(doc(),[],[{id:'7',sstid:'bad'}],fallback)[0].value,fallback);
});
test('stale nonmanual defaults refresh without overwriting explicit invoice values',()=>{
 const old=ui.initializeTaxItems(doc(),[],[],fallback);
 assert.equal(ui.initializeTaxItems(doc(),old,products,fallback)[0].value,saved);
 assert.equal(ui.initializeTaxItems(doc(explicit),old,products,fallback)[0].value,explicit);
});
test('retry is visible only after failure with idle eligible selections',()=>{
 assert.equal(ui.showSnapshotRetry(true,false,false,1,true),true);
 for(const args of [[false,false,false,1,true],[true,true,false,1,true],[true,false,true,1,true],[true,false,false,0,true],[true,false,false,1,false]])assert.equal(ui.showSnapshotRetry(...args),false);
});
test('automatic and final validation and existing SQL save contracts remain wired',()=>{
 const root=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url);
 const source=readFileSync(new URL('ExcelManagement.tsx',root),'utf8'),panel=readFileSync(new URL('ExcelPersistencePanel.tsx',root),'utf8');
 assert.ok(source.includes("void operate('selection');},[active,mode,selected,defaultReady,savedProducts]"));
 assert.ok(source.includes("setReady(false);setSelectionFailed(false)"));
 assert.ok(source.includes('setSelectionFailed(true)'));assert.ok(source.includes('setReady(true)'));
 assert.ok(source.includes('بررسی مجدد'));assert.ok(!source.includes('بررسی اسنپ‌شات انتخاب‌ها'));
 assert.ok(source.includes("kind==='selection'?'selection':'export'"));
 assert.ok(source.includes('selection:excelSelection(selected)'));assert.ok(source.includes('identifiers:items.map'));
 for(const path of ['/api/sandbox/excel/default','/api/sandbox/excel/product-identifiers'])assert.ok(panel.includes(path));
 assert.ok(panel.includes('p.onProducts?.(s.products)'));
});
