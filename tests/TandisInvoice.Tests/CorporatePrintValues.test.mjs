import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync,writeFileSync,mkdirSync,mkdtempSync,existsSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL,fileURLToPath} from 'node:url';
import {spawn,execFileSync} from 'node:child_process';
const path=new URL('../../src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',import.meta.url),require=createRequire(path);
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const source=readFileSync(path,'utf8')+'\nexport {Field as TestField,Band as TestBand,Identity as TestIdentity,FrameHeader as TestHeader};';
const compiled=await transformWithOxc(source,'InvoicePrintPreview.tsx');
const linked=compiled.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(name==='react-dom'?'data:text/javascript,export function createPortal(c){return c}':name.startsWith('.')?new URL(name+'.ts',path).href:pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));
const sheet={id:'3',revision:'2',status:'Issued',number:'0002131',date:'1405/09/02',seller:{CompanyName:'فروشنده',IBAN:'IR001234567890123456789012'},buyer:{},rows:[['1','001','شرح کالا','1.25','عدد','1,000','1,250','0','1,250','125','1,375']],totals:['1,250','0','1,250','125','1,375'],notes:'شرایط تحویل',contract:'001',description:'توضیح مشتری',amountWords:'مبلغ به حروف',bankText:'IR001234567890123456789012',saleType:'Cash'};
const render=(Component,props)=>renderToStaticMarkup(React.createElement(Component,props));
test('identity/party values are explicit bold while field labels remain separate and unchanged',()=>{
 const html=render(ui.TestField,{label:'کد',value:'001234',ltr:true});
 assert.match(html,/<span>کد: <\/span><strong class="print-value"><bdi dir="ltr">001234<\/bdi><\/strong>/);
 const identity=render(ui.TestIdentity,{sheet});assert.match(identity,/<strong class="print-value"><bdi dir="ltr">0002131/);assert.match(identity,/1405\/09\/02/);
});
test('all eleven item values, totals, notes and bank values are bold for current and historical documents',()=>{
 for(const status of ['Issued','Cancelled','Historical','Archived']){
  const before=JSON.stringify(sheet),value={...sheet,status};
  const band=kind=>render(ui.TestBand,{kind,index:0,sheet:value,widths:null});
  assert.equal((band('item').match(/class="print-value"/g)??[]).length,11);
  assert.equal((band('totals').match(/class="print-value"/g)??[]).length,6);
  assert.match(band('notes'),/<strong class="print-value">شرایط تحویل<\/strong>/);
  assert.match(band('bank'),/<strong class="print-value">IR001234567890123456789012<\/strong>/);
  assert.equal(JSON.stringify(sheet),before);
 }
 const css=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/styles.css',import.meta.url),'utf8');
 assert.match(css,/\.invoice-print-sheet \.print-value[^\n]*font-weight: 700/);assert.match(css,/\.print-party-field > span \{ font-weight: normal; \}/);
});
test('corporate guidance is literal and independent of the saved VAT caption',()=>{
 const html=render(ui.TestHeader,{sheet:{...sheet,taxFormula:'(10%×9)'},widths:null});
 for(const caption of ['(6×4)','(7-8)','(مجموع نرخ مالیات و عوارض ×9)','(9+10)'])assert.ok(html.includes(caption));
 assert.ok(!html.includes('(10%×9)'));
});
test('installed Chromium applies real value weights and weight synthesis in screen AND print media',{timeout:20000},async t=>{
 const chrome='C:/Program Files/Google/Chrome/Application/chrome.exe';
 if(!existsSync(chrome)){t.skip('Chromium unavailable: native print CSS verification NOT VERIFIED');return;}
 const dir=fileURLToPath(new URL('../../TestOutput/CorporateInvoiceFidelity/',import.meta.url));mkdirSync(dir,{recursive:true});
 const profile=mkdtempSync(dir+'/chrome-'),htmlPath=dir+'/print-values.html';
 const css=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/styles.css',import.meta.url),'utf8');
 const markup=render(ui.TestField,{label:'نام فروشنده',value:'تندیس راه گیتی'})+render(ui.TestField,{label:'نمونهٔ وزن معمولی',value:'شناسه 001234'})+render(ui.TestBand,{kind:'item',index:0,sheet,widths:null})+render(ui.TestBand,{kind:'notes',sheet,widths:null});
 writeFileSync(htmlPath,'<!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><style>'+css+'</style><body><div class="invoice-print-overlay"><div class="print-actual-pages" data-ready="true" data-authorized="true"><article class="invoice-print-sheet">'+markup+'</article></div></div></body></html>');
 const child=spawn(chrome,['--headless=new','--no-first-run','--no-default-browser-check','--disable-background-networking','--remote-debugging-pipe','--user-data-dir='+profile],{windowsHide:true,stdio:['ignore','ignore','ignore','pipe','pipe']});
 let serial=0,buffer='',exited=false;const pending=new Map();
 const exit=new Promise(resolve=>child.once('exit',()=>{exited=true;for(const p of pending.values())p.reject(Error('Owned browser exited'));pending.clear();resolve();}));
 function stopOwned(){if(child.pid&&!exited){try{execFileSync('C:/Windows/System32/taskkill.exe',['/PID',String(child.pid),'/T','/F'],{windowsHide:true,stdio:'ignore',timeout:3000});}catch{/* It may have just exited. */}}}
 const timer=setTimeout(()=>{for(const p of pending.values())p.reject(Error('Offline browser deadline exceeded'));pending.clear();stopOwned();},15000);
 child.once('error',e=>{for(const p of pending.values())p.reject(e);pending.clear();});
 child.stdio[4].on('data',chunk=>{
  buffer+=chunk.toString();let end;
  while((end=buffer.indexOf('\0'))>=0){const raw=buffer.slice(0,end);buffer=buffer.slice(end+1);if(!raw)continue;const message=JSON.parse(raw),p=pending.get(message.id);if(p){pending.delete(message.id);if(message.error)p.reject(Error(message.error.message));else p.resolve(message.result);}}
 });
 function call(method,params={},sessionId){return new Promise((resolve,reject)=>{const id=++serial;pending.set(id,{resolve,reject});child.stdio[3].write(JSON.stringify({id,method,params,...(sessionId?{sessionId}:{})})+'\0');});}
 try{
  const target=await call('Target.createTarget',{url:'about:blank'}),attached=await call('Target.attachToTarget',{targetId:target.targetId,flatten:true}),sid=attached.sessionId;
  await call('Page.enable',{},sid);await call('Emulation.setDeviceMetricsOverride',{width:1360,height:900,deviceScaleFactor:1,mobile:false},sid);
  await call('Page.navigate',{url:pathToFileURL(htmlPath).href},sid);
  const expression=`(async()=>{if(document.readyState!=='complete')await new Promise(r=>window.addEventListener('load',r,{once:true}));await document.fonts.ready;return {values:[...document.querySelectorAll('.print-value,.print-value span,.print-value bdi')].map(e=>{const s=getComputedStyle(e);return {weight:s.fontWeight,synthesis:s.fontSynthesis,font:s.fontFamily}}),labels:[...document.querySelectorAll('.print-party-field > span')].map(e=>getComputedStyle(e).fontWeight),visible:document.querySelector('.print-value').getBoundingClientRect().width>0,print:matchMedia('print').matches}})()`;
  const evidence={};
  for(const media of ['screen','print']){
   await call('Emulation.setEmulatedMedia',{media},sid);
   const response=await call('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true},sid);
   assert.equal(response.exceptionDetails,undefined);const value=response.result.value;evidence[media]=value;
   assert.equal(value.visible,true);assert.equal(value.print,media==='print');assert.ok(value.values.length>11);
   assert.ok(value.values.every(v=>v.weight==='700'&&v.synthesis.includes('weight')));
   assert.ok(value.values[0].font.includes('B Nazanin')); // Decimal/shaping spans intentionally use their existing fallback.
   assert.ok(value.labels.every(w=>w==='400'));
   const picture=await call('Page.captureScreenshot',{format:'png'},sid);writeFileSync(dir+'/values-'+media+'.png',Buffer.from(picture.data,'base64'));
  }
  writeFileSync(dir+'/browser-style-evidence.json',JSON.stringify(evidence,null,2));
 }finally{
  if(!exited)child.stdio[3].write(JSON.stringify({id:++serial,method:'Browser.close'})+'\0');
  await Promise.race([exit,new Promise(r=>setTimeout(r,1500))]);if(!exited)stopOwned();clearTimeout(timer);
 }
});
