// Offline UI rendering/transport contracts only; no browser, SQL or fetch execution.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/ProductManagement.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const source=readFileSync(path,'utf8');
const {frontendModule}=await import('./FrontendTestModule.mjs');
const ui=await import(await frontendModule('ProductManagement.tsx'));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const validatorSource=source.slice(source.indexOf('const isId='),source.indexOf('export function UnitChoices'));
assert.ok(validatorSource.includes('function isProduct('));
const validatorCode=await transformWithOxc(validatorSource+'\nexport {isProduct};','product-validator.ts');
const productContract=await import('data:text/javascript;base64,'+Buffer.from(validatorCode.code).toString('base64'));
assert.ok(source.includes('if(!isProduct(v.product))'));
test('unit deletion requires capability, selection and explicit confirmation without changing product fields',()=>{
 const unit={id:'9007199254740993',name:'عدد'},calls=[];
 const props={unit,enabled:true,blocked:false,newName:'نام تازه',deleteEnabled:true,onAction:op=>calls.push(op)};
 const buttons=node=>React.Children.toArray(node.props.children);
 const deletion=p=>buttons(ui.UnitActions(p)).find(b=>b.props.children==='حذف دائمی واحد');
 assert.equal(deletion({...props,deleteEnabled:false}),undefined);
 for(const p of [{...props,enabled:false},{...props,blocked:true},{...props,unit:undefined},{...props,unit:{...unit,id:'0'}}])assert.equal(deletion(p).props.disabled,true);
 assert.equal(deletion(props).props.disabled,false);
 const oldWindow=globalThis.window;
 try{globalThis.window={confirm:()=>false};deletion(props).props.onClick();assert.deepEqual(calls,[]);globalThis.window={confirm:()=>true};deletion(props).props.onClick();assert.deepEqual(calls,['DeleteUnit']);}finally{if(oldWindow===undefined)delete globalThis.window;else globalThis.window=oldWindow;}
 assert.ok(source.includes("operation==='DeleteUnit'&&data.unitDeleteEnabled!==true"));
 assert.ok(source.includes('operation.body'));assert.ok(source.includes('operation.key'));
 assert.ok(source.includes("v.unitId!==command.id"));assert.ok(source.includes("setSelectedUnitId('');setUnitText('')"));
 assert.ok(source.includes("v.code==='stale'"));assert.ok(!source.includes("v.code==='unit_stale')setStale"));
});
const categories=['قطعات بتنی','کالای موقت'];
test('unit manager selects exact Int64 unit ID without changing catalog names',()=>{
 const catalog=[{id:'9223372036854775807',name:'واحد مستقل'},{id:'9007199254740993',name:'واحد قدیمی'}],before=JSON.stringify(catalog);
 const html=renderToStaticMarkup(React.createElement(ui.UnitChoices,{units:catalog,selectedId:catalog[1].id,blocked:false,onSelect:()=>{}}));
 assert.match(html,/<option value="9007199254740993" selected="">واحد قدیمی/);
 assert.ok(html.includes('9223372036854775807'));assert.ok(html.includes('فهرست واحدها'));
 assert.equal(JSON.stringify(catalog),before);
});
test('unit manager empty and blocked lists cannot offer invented unit choices',()=>{
 const empty=renderToStaticMarkup(React.createElement(ui.UnitChoices,{units:[],selectedId:'',blocked:false,onSelect:()=>{}}));
 assert.match(empty,/disabled=""/);assert.match(empty,/واحدی ثبت نشده/);assert.ok(!empty.includes('<option'));
 const blocked=renderToStaticMarkup(React.createElement(ui.UnitChoices,{units:[{id:'1',name:'عدد'}],selectedId:'1',blocked:true,onSelect:()=>{}}));
 assert.match(blocked,/disabled=""/);assert.ok(blocked.includes('عدد'));
});
const units=[{id:'9007199254740993',name:'واحد بدون کالا'}];
const form={category:categories[0],name:'کالای نمونه',productCode:'AbC-کد',unit:'واحد تاریخی',priceText:'9,223,372,036,854,775,807',isActive:false};
const noop=()=>{throw Error('Rendering must never dispatch requests');};
const render=(value=form,blocked=false)=>renderToStaticMarkup(React.createElement(ui.ProductFields,{value,categories,units,blocked,onChange:noop,onManage:noop}));

test('WPF product fields preserve raw rial/code/unit values and real product activity control',()=>{
  const html=render();
  assert.match(html,/قیمت پیش‌فرض \(ریال\)/);assert.match(html,/value="9,223,372,036,854,775,807"/);
  assert.match(html,/value="AbC-کد"/);assert.match(html,/واحد تاریخی — مقدار ثبت‌شده/);assert.match(html,/واحد بدون کالا/);
  assert.equal((html.match(/type="checkbox"/g)||[]).length,1);assert.doesNotMatch(html,/type="radio"|sstid/);
  assert.ok(html.indexOf('sql-product-category')<html.indexOf('sql-product-name'));assert.match(html,/مدیریت واحدها/);
});
test('empty category gates product details; busy gates all fields',()=>{
  assert.match(render({...form,category:''}),/<fieldset[^>]*disabled=""/);
  assert.match(render(form,true),/^<fieldset[^>]*disabled=""/);
  assert.doesNotMatch(render(),/<fieldset[^>]*disabled=""/);
});
test('transport validation requires Int64 strings and never converts amounts to JS numbers',()=>{
  const p={id:'9223372036854775807',name:'نمونه',productCode:'',category:categories[0],unit:'عدد',defaultUnitPriceMinor:'9223372036854775807',isActive:false,sstid:'legacy',priceDisplay:'9,223,372,036,854,775,807'};
  assert.equal(productContract.isProduct(p),true);assert.equal(productContract.isProduct({...p,id:9007199254740992}),false);
  assert.equal(productContract.isProduct({...p,defaultUnitPriceMinor:1320000}),false);
  assert.doesNotMatch(source,/\b(?:Number|parseInt|parseFloat)\s*\(/);
});
test('product selection has no selection inputs and actual toggle requires confirmation',()=>{
  assert.match(source,/aria-multiselectable="false"/);assert.match(source,/window\.confirm/);
  assert.doesNotMatch(source,/selected-product|type="radio"/);
  assert.match(source,/operation:'SetActive'/);
});
test('unit deletion is unavailable before capability/data load; rendering never executes fetch',()=>{
  const html=renderToStaticMarkup(React.createElement(ui.default,{active:false}));
  assert.match(html,/در حال دریافت کالا و واحدها/);assert.doesNotMatch(html,/<button[^>]*>حذف (?:دائمی )?واحد/);assert.match(html,/<button[^>]*disabled=""[^>]*>افزودن واحد<\/button>/);
  assert.match(source,/حذف واحد تا اثبات کامل/);assert.match(source,/state==='error'/);
});
test('durable recovery binds actor/key/body before POST and no write auto-retry loop exists',()=>{
  assert.ok(source.indexOf('localStorage.setItem(pendingKey(data.actor)')<source.indexOf("fetch('/api/sandbox/products',{method:'POST'"));
  assert.match(source,/v\.code!=='request_conflict'/);assert.match(source,/signal:abort\.signal/);
  assert.match(source,/\.catch\(e=>\{if\(!abort.signal.aborted\)\{setState\('error'\)/);
});
test('returning to invoice refreshes master choices without changing saved rows/prices',()=>{
  const invoice=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/InvoiceDemo.tsx',import.meta.url),'utf8');
  const fetchStart=invoice.indexOf('fetch(`/api/sandbox/invoice-catalog?search='),start=invoice.lastIndexOf('useEffect(()=>{',fetchStart),end=invoice.indexOf('},[actor,buyerQuery,active]);',fetchStart);
  assert.ok(start>0&&end>start);const refresh=invoice.slice(start,end);
  assert.match(refresh,/setSqlProducts\(v.products\)/);assert.doesNotMatch(refresh,/setItems|setBuyerSnapshot|price:/);
});
test('unit manager registration preserves the current product unit and unsaved form',()=>{
  const start=source.indexOf("if(command.operation==='AddUnit')"),end=source.indexOf("}else if(['DeleteUnit','DeactivateUnit','RenameUnit','ReactivateUnit'].includes(command.operation))",start);
  assert.ok(start>0&&end>start);const registered=source.slice(start,end);
  assert.doesNotMatch(registered,/setEditor|setOriginal/);assert.match(registered,/اطلاعات کالا هنوز ذخیره نشده/);
});
