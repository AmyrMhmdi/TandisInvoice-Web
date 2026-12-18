import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/ProductManagement.tsx',import.meta.url),require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const source=readFileSync(path,'utf8');
const {frontendModule}=await import('./FrontendTestModule.mjs');
const ui=await import(await frontendModule('ProductManagement.tsx'));
const active={id:'9007199254740993',name:'متر',isActive:true,revision:'7'},inactive={id:'5',name:'عدد تست',isActive:false,revision:'4'};
test('unit management shows inactive records but provides independent rename/state/delete actions',()=>{
 const choices=renderToStaticMarkup(React.createElement(ui.UnitChoices,{units:[active,inactive],selectedId:'5',blocked:false,onSelect:()=>{}}));
 assert.match(choices,/عدد تست — غیرفعال/);assert.match(choices,/value="5" selected/);
 const html=renderToStaticMarkup(React.createElement(ui.UnitActions,{deleteEnabled:true,unit:inactive,enabled:true,blocked:false,newName:'نام جدید',onAction:()=>{}}));
 for(const label of ['ذخیره نام واحد','فعال‌سازی مجدد','حذف دائمی واحد'])assert.ok(html.includes(label));assert.equal((html.match(/<button/g)||[]).length,3);
 const disabled=renderToStaticMarkup(React.createElement(ui.UnitActions,{deleteEnabled:true,unit:active,enabled:true,blocked:true,newName:'نام جدید',onAction:()=>{}}));assert.equal((disabled.match(/disabled=""/g)||[]).length,3);
});
test('each destructive or state action requires explicit Persian confirmation and exact operation',()=>{
 const old=globalThis.window,calls=[],prompts=[];
 try{
  globalThis.window={confirm:text=>{prompts.push(text);return false;}};
  let node=ui.UnitActions({deleteEnabled:true,unit:active,enabled:true,blocked:false,newName:'جدید',onAction:op=>calls.push(op)});
  for(const button of React.Children.toArray(node.props.children))button.props.onClick();assert.deepEqual(calls,[]);
  globalThis.window={confirm:text=>{prompts.push(text);return true;}};
  for(const button of React.Children.toArray(node.props.children))button.props.onClick();assert.deepEqual(calls,['RenameUnit','DeactivateUnit','DeleteUnit']);
  node=ui.UnitActions({deleteEnabled:true,unit:inactive,enabled:true,blocked:false,newName:'جدید',onAction:op=>calls.push(op)});React.Children.toArray(node.props.children)[1].props.onClick();assert.equal(calls.at(-1),'ReactivateUnit');
  assert.ok(prompts.every(p=>/[\u0600-\u06ff]/.test(p)));
 }finally{globalThis.window=old;}
});
test('ordinary product fields preserve recorded unit and use the active assignment catalogue',()=>{
 const form={category:'قطعات بتنی',name:'کالا',productCode:'',unit:'واحد تاریخی',priceText:'100',isActive:true};const before=JSON.stringify(form);
 const html=renderToStaticMarkup(React.createElement(ui.ProductFields,{value:form,categories:['قطعات بتنی'],units:[active],blocked:false,onChange:()=>{},onManage:()=>{}}));
 assert.ok(html.includes('واحد تاریخی — مقدار ثبت‌شده'));assert.ok(!html.includes(inactive.name));assert.equal(JSON.stringify(form),before);
 assert.ok(source.includes('selectedUnit.isActive===false'));assert.ok(source.includes('unitRevision:selectedUnit.revision'));assert.ok(source.includes('data?.unitLifecycleEnabled'));
});

test('current release hides deletion and blocks dispatch without touching pending storage',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.UnitActions,{unit:active,enabled:true,blocked:false,newName:'جدید',onAction:()=>{}}));
 assert.equal((html.match(/<button/g)||[]).length,2);assert.ok(!html.includes('حذف دائمی واحد'));
 assert.ok(html.includes('ذخیره نام واحد'));assert.ok(html.includes('غیرفعال کردن'));
 const api=readFileSync(new URL('../../src/TandisInvoice.Api/SandboxProductApi.cs',import.meta.url),'utf8');
 assert.ok(api.includes('unitDeleteEnabled=false'));
 const gate=api.indexOf('if(deleting)return Results.BadRequest(new{code="unit_delete_deferred"');
 assert.ok(gate>api.indexOf('auth.AuthorizeAsync'));assert.ok(gate<api.indexOf('stage="prepare"'));
 const guard=source.indexOf("if((JSON.parse(retry?.body??JSON.stringify(body))");
 assert.ok(guard>0&&guard<source.indexOf('let operation:Pending'));
 assert.ok(source.includes('deleteEnabled={data?.unitDeleteEnabled===true}'));
});
