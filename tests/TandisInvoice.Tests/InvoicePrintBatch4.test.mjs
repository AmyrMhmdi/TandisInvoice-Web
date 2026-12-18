import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
import {paginateInvoice,fitColumnWidths,printSource,printFileName,samePrintSnapshot,printDisplayText,lifecycleNotice} from '../../src/TandisInvoice.Frontend/src/invoicePrintLayout.ts';
import {tenItemPrintFixture} from '../../src/TandisInvoice.Frontend/src/invoicePrintFixture.ts';
const path=new URL('../../src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',import.meta.url),require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const source=readFileSync(path,'utf8')+'\nexport {Page as TestPage,Band as TestBand,FrameHeader as TestHeader,fitPrintedText as TestFit};';
const compiled=await transformWithOxc(source,'InvoicePrintPreview.tsx');
const portal='data:text/javascript,export function createPortal(children){return children}';
const linked=compiled.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(name==='react-dom'?portal:name.startsWith('.')?new URL(name+'.ts',path).href:pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));
const measured=(count,extra={})=>({bodyHeight:360,items:Array(count).fill(24),totals:36,notes:36,signatures:126,bank:18,...extra});

test('historical pagination uses measured six-item grouping rather than application-only targets',()=>{
 for(const count of [1,6,7,8,9,10,13,31]){
  const m=measured(count,{firstPageTargets:false}),before=JSON.stringify(m),pages=paginateInvoice(m),all=pages.flatMap(p=>p.pieces);
  assert.ok(pages.every(p=>p.usedHeight<=360));assert.equal(all.filter(p=>p.kind==='item').length,count);
  assert.ok(pages.at(-1).pieces.some(p=>p.kind==='totals'));assert.ok(pages.at(-1).pieces.some(p=>p.kind==='signatures'));assert.equal(JSON.stringify(m),before);
  assert.ok(pages.every(p=>p.pieces.filter(x=>x.kind==='item').length<=6));
 }
 assert.deepEqual(paginateInvoice(measured(10,{firstPageTargets:false})).map(p=>p.pieces.filter(x=>x.kind==='item').length),[6,4]);
 assert.deepEqual(paginateInvoice(measured(10)).map(p=>p.pieces.filter(x=>x.kind==='item').length),[7,3]);
});
test('missing-item message is measured; long historical bands retain contiguous content and final anchors',()=>{
 const empty=paginateInvoice(measured(0,{missingItems:60,firstPageTargets:false}));assert.equal(empty[0].pieces.find(p=>p.kind==='missing-items').fullHeight,72);
 const pages=paginateInvoice(measured(1,{items:[1100],notes:1300,bank:740,firstPageTargets:false}));
 for(const kind of ['item','notes','bank']){const parts=pages.flatMap(p=>p.pieces).filter(p=>p.kind===kind);let covered=0;for(const p of parts){assert.equal(p.offset,covered);covered+=p.height;}assert.equal(covered,parts[0].fullHeight);}
 assert.ok(pages.every(p=>p.usedHeight<=360));assert.ok(pages.at(-1).pieces.some(p=>p.kind==='totals'));assert.throws(()=>paginateInvoice(measured(0,{missingItems:9999})));
});
test('print paths, exact snapshot checks and PDF filename preserve identity without unsafe path characters',()=>{
 assert.equal(printSource('9223372036854775807'),'/api/sandbox/invoices/9223372036854775807/print-preview');assert.equal(printSource('2','historical'),'/api/sandbox/excel/history/2/print-preview');
 assert.equal(printFileName('001010','Cancelled'),'Invoice-001010-Cancelled');assert.doesNotMatch(printFileName('../a:<b>','Historical'),/[<>:"/\\|?*]/);
 assert.equal(samePrintSnapshot({token:'A'.repeat(64)},{token:'A'.repeat(64)}),true);assert.equal(samePrintSnapshot({token:'A'.repeat(64)},{token:'B'.repeat(64)}),false);assert.equal(samePrintSnapshot({},{}),false);
});
test('print contract rejects malformed rows, numeric IDs, unknown lifecycle and missing real tokens',()=>{
 const good={...tenItemPrintFixture,token:'A'.repeat(64)};assert.equal(ui.isPrintSheet(good,good.id),true);
 for(const v of [{...good,id:3},{...good,rows:[[1,2]]},{...good,status:'unknown'},{...good,totals:[1,2,3,4,5]},{...good,token:undefined}])assert.equal(ui.isPrintSheet(v,good.id),false);
 assert.equal(ui.isPrintSheet(tenItemPrintFixture,tenItemPrintFixture.id,false),true);
 assert.equal(printDisplayText('ثبت نشده'),'');assert.equal(printDisplayText('در سابقهٔ موجود ثبت نشده است.'),'');assert.equal(printDisplayText('0'),'0');assert.equal(printDisplayText('متن اصلی ثبت نشده؟'),'متن اصلی ثبت نشده؟');
});
test('repeated print headers show stored tax caption and cancelled warning; final footer remains on last page',()=>{
 const sheet={...tenItemPrintFixture,status:'Cancelled',caution:'مغایرت در سابقه',bankText:'واریز به خانهٔ اصلی IR000000000000000000000001 و کارت 0000123456789012'};
 const pages=paginateInvoice(measured(10)),plan={pages,widths:fitColumnWidths(1034,Array(11).fill(0)),bodyHeight:360};
 const html=pages.map((page,index)=>renderToStaticMarkup(React.createElement(ui.TestPage,{page,index,sheet,plan,nazanin:false})));
 for(const text of html){assert.match(text,/باطل‌شده/);assert.match(text,/۱۰٪/);assert.match(text,/مغایرت در سابقه/);assert.doesNotMatch(text,/DEMO|SQL|ثبت نشده/);}
 assert.doesNotMatch(html[0],/مهر و امضای فروشنده|13,200,000|IR000000000000000000000001/);
 assert.match(html[1],/مهر و امضای فروشنده/);assert.match(html[1],/13,200,000/);assert.match(html[1],/IR000000000000000000000001/);assert.match(html[1],/0000123456789012/);
 assert.match(html[1],/print-font-fallback[^>]*>خانهٔ/);assert.match(html[1].replace(/<[^>]*>|<!--.*?-->/g,''),/2\/2/);
});
test('browser print/PDF controls are separate, concise and disabled until verified layout exists',()=>{
 const old=globalThis.document;globalThis.document={body:{}};
 try{const html=renderToStaticMarkup(React.createElement(ui.InvoicePrintPreview,{id:tenItemPrintFixture.id,fixture:tenItemPrintFixture,close:()=>{}}));
  assert.match(html,/چاپ و ذخیره/);assert.match(html,/data-authorized="false"/);assert.doesNotMatch(html,/DEMO|SQL|نسخه 0/);assert.match(html,/disabled=""/);
 }finally{if(old===undefined)delete globalThis.document;else globalThis.document=old;}
});
test('WPF white item headers, blue totals and one unscaled A4 page box stay distinct',()=>{
 const css=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/styles.css',import.meta.url),'utf8');
 assert.match(css,/\.print-column-numbers th\s*\{[^}]*background:\s*white/);assert.match(css,/\.print-column-titles th\s*\{[^}]*background:\s*white/);
 assert.match(css,/\.print-totals th, \.print-grid \.print-totals td\s*\{\s*background:\s*#B4C6E7/);
 assert.equal((css.match(/@page\s*\{/g)??[]).length,1);assert.match(css,/@page\s*\{\s*size:\s*A4 landscape;\s*margin:\s*0/);
 assert.match(css,/width:\s*297mm;\s*height:\s*210mm/);assert.match(css,/data-authorized="false"/);assert.match(css,/data-ready="true"\]\[data-authorized="true"/);
});
test('archive print uses a source-qualified readonly route and an unavoidable obsolete-version notice',()=>{
 assert.equal(printSource('4/0','archive'),'/api/sandbox/invoices/4/lifecycle-history/0/print-preview');assert.throws(()=>printSource('../4/0','archive'));
 assert.equal(printFileName('001010','Archived'),'Invoice-001010-Archive');assert.match(lifecycleNotice('Archived'),/نسخهٔ جاری نیست/);
 const sheet={...tenItemPrintFixture,id:'archive:4:0',status:'Archived',token:'B'.repeat(64)};assert.equal(ui.isPrintSheet(sheet,'archive:4:0'),true);
 const html=renderToStaticMarkup(React.createElement(ui.TestHeader,{sheet,widths:null}));assert.doesNotMatch(html,/پیش‌نویس/);
});
test('local fitting respects WPF minimum fonts and wraps full content instead of scaling or clipping',()=>{
 const element=(kind,text,width=300)=>({dataset:{fitPrint:kind,minFont:'12'},style:{},clientWidth:100,textContent:text,naturalWidth:width});
 const nodes=[element('party','نام طولانی'),element('description','شرح طولانی'),element('words','مبلغ به حروف'),element('bank','اطلاعات بانکی'),element('party','نام کوتاه',60),element('description','سطر اول\nسطر دوم')];
 const original=nodes.map(n=>n.textContent),doc=globalThis.document,computed=globalThis.getComputedStyle;
 globalThis.getComputedStyle=()=>({paddingLeft:'6',paddingRight:'6'});
 globalThis.document={createRange(){let node;return {selectNodeContents(n){node=n},getBoundingClientRect(){return {width:node.naturalWidth*parseFloat(node.style.fontSize)/16}},detach(){}}}};
 try{ui.TestFit({querySelectorAll:()=>nodes},true);
  assert.equal(nodes[0].style.fontSize,'12px');assert.equal(nodes[0].style.whiteSpace,'normal');
  for(const n of [nodes[1],nodes[2],nodes[5]]){assert.equal(n.style.fontSize,'16px');assert.equal(n.style.whiteSpace,'pre-wrap');}
  assert.equal(nodes[3].style.fontSize,'12px');assert.equal(nodes[3].style.whiteSpace,'pre-wrap');assert.equal(nodes[4].style.whiteSpace,'nowrap');assert.deepEqual(nodes.map(n=>n.textContent),original);
 }finally{if(doc===undefined)delete globalThis.document;else globalThis.document=doc;if(computed===undefined)delete globalThis.getComputedStyle;else globalThis.getComputedStyle=computed;}
});
