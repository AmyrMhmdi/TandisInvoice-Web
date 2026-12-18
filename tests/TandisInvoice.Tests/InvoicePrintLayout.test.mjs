// Node 24 native type stripping; no browser, packages, SQL or application writes.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
import {fitColumnWidths,numericSamples,pageBodyHeight,paginateInvoice,lifecycleNotice,printFontRuns} from '../../src/TandisInvoice.Frontend/src/invoicePrintLayout.ts';
import {tenItemPrintFixture,tenItemFixturePath} from '../../src/TandisInvoice.Frontend/src/invoicePrintFixture.ts';
const fixture=(count,extra={})=>({bodyHeight:360,items:Array(count).fill(24),totals:36,notes:36,signatures:126,bank:18,...extra});
function valid(pages,count){
  assert.ok(pages.length);
  for(const p of pages){assert.ok(p.usedHeight<=360);assert.equal(p.usedHeight,p.pieces.reduce((s,piece)=>s+piece.height,0));}
  const pieces=pages.flatMap(p=>p.pieces);
  for(let i=0;i<count;i++){
    const parts=pieces.filter(p=>p.kind==='item'&&p.index===i);assert.ok(parts.length);let offset=0;
    for(const p of parts){assert.equal(p.offset,offset);offset+=p.height;}assert.equal(offset,parts[0].fullHeight);
  }
  for(const kind of ['totals','signatures']){assert.equal(pieces.filter(p=>p.kind===kind).length,1);assert.ok(pages.at(-1).pieces.some(p=>p.kind===kind));}
}
for(const count of [1,6,7,8,9,10,13,30,37])test(count+' items preserve WPF targets, coverage and final footer',()=>{
  const input=fixture(count),before=structuredClone(input),pages=paginateInvoice(input);valid(pages,count);assert.deepEqual(input,before);
  const target=({6:4,7:4,8:5,9:5,10:7})[count];if(target)assert.equal(pages[0].pieces.filter(p=>p.kind==='item').length,target);
  if(count===13)assert.deepEqual(pages.map(p=>p.pieces.filter(x=>x.kind==='item').length),[6,6,1]);
  assert.ok(pages.at(-1).pieces.some(p=>p.kind==='bank'));
});
test('multiline row removes spare padding from neighbours, not content',()=>{
  const pages=paginateInvoice(fixture(7,{items:[24,24,24,24,96,24,24]}));valid(pages,7);assert.equal(pages.length,2);
  assert.equal(pages.at(-1).pieces.find(p=>p.kind==='item'&&p.index===4).fullHeight,96);
});
test('measured overflow overrides first-page item target safely',()=>{
  const pages=paginateInvoice(fixture(10,{items:[240,...Array(9).fill(24)]}));valid(pages,10);
  assert.ok(pages[0].pieces.filter(p=>p.kind==='item').length<7);
});
test('oversized description has contiguous, line-aligned continuation slices',()=>{
  const pages=paginateInvoice(fixture(1,{items:[1100]}));valid(pages,1);
  const parts=pages.flatMap(p=>p.pieces).filter(p=>p.kind==='item');assert.ok(parts.length>1);
  for(const p of parts){assert.equal(p.height%18,0);assert.equal(p.offset%18,0);}
});
test('oversized notes and bank precede final totals/signatures without loss',()=>{
  const pages=paginateInvoice(fixture(1,{notes:1300,bank:740}));valid(pages,1);
  for(const [kind,height] of [['notes',1300],['bank',740]]){
    const parts=pages.flatMap(p=>p.pieces).filter(p=>p.kind===kind);let offset=0;
    for(const p of parts){assert.equal(p.offset,offset);offset+=p.height;}assert.equal(offset,Math.ceil(height/18)*18);
  }
  assert.ok(pages.at(-1).pieces.some(p=>p.kind==='notes-continuation'));
});
test('empty data and oversized repeating header/anchor fail safely',()=>{
  valid(paginateInvoice(fixture(0)),0);assert.equal(pageBodyHeight(738,360),342);
  assert.throws(()=>pageBodyHeight(738,600));assert.throws(()=>paginateInvoice(fixture(1,{signatures:360})));
});
test('numeric widths grow by borrowing only permitted donor space',()=>{
  const base=fitColumnWidths(1034,Array(11).fill(0)),need=Array(11).fill(0);need[3]=base[3]+30;need[10]=base[10]+24;
  const widths=fitColumnWidths(1034,need);assert.ok(widths[3]>=need[3]);assert.ok(widths[10]>=need[10]);
  assert.ok(Math.abs(widths.reduce((a,b)=>a+b,0)-1034)<.01);
  for(const [i,min] of [[2,110],[1,72],[4,56],[0,28]])assert.ok(widths[i]>=min);
  need[10]=2000;assert.throws(()=>fitColumnWidths(1034,need));
});
test('Int64 text, six decimal quantity, zero and snapshots remain verbatim',()=>{
  const row=Object.freeze(['1','کد ۰۰۱','شرح بلند\nبدون تغییر','1234567.000001','عدد','9,223,372,036,854,775,807','1,234,567','0','1,234,567','0','1,234,567']);
  const rows=Object.freeze([row]),totals=Object.freeze(['1,234,567','0','1,234,567','0','1,234,567']);
  const before=JSON.stringify({rows,totals}),samples=numericSamples(rows,totals);
  assert.ok(samples.some(s=>s.text===row[3]));assert.ok(samples.some(s=>s.text===row[5]));assert.ok(samples.some(s=>s.text==='0'));
  assert.equal(JSON.stringify({rows,totals}),before);
});
test('printed status excludes testing banners but retains lifecycle warnings',()=>{
  assert.equal(lifecycleNotice('Issued'),'');assert.match(lifecycleNotice('Draft'),/پیش‌نویس/);assert.match(lifecycleNotice('Cancelled'),/باطل/);
  for(const status of ['Issued','Draft','Cancelled'])assert.doesNotMatch(lifecycleNotice(status),/DEMO|SQL|آزمایش/);
});
test('browser fixture has fixed golden values, immutable data and a 7+3 plan',()=>{
  assert.equal(tenItemFixturePath,'/print-fixtures/ten-items');
  assert.equal(tenItemPrintFixture.rows.length,10);assert.ok(Object.isFrozen(tenItemPrintFixture));
  for(const row of tenItemPrintFixture.rows){assert.ok(Object.isFrozen(row));assert.deepEqual(row.slice(3),['1.234567','عدد','1,000,000','1,234,567','34,567','1,200,000','120,000','1,320,000']);}
  assert.deepEqual(tenItemPrintFixture.totals,['12,345,670','345,670','12,000,000','1,200,000','13,200,000']);
  const before=JSON.stringify(tenItemPrintFixture),pages=paginateInvoice(fixture(tenItemPrintFixture.rows.length));
  assert.deepEqual(pages.map(p=>p.pieces.filter(x=>x.kind==='item').length),[7,3]);
  assert.ok(pages.at(-1).pieces.some(p=>p.kind==='totals'));assert.ok(pages.at(-1).pieces.some(p=>p.kind==='signatures'));
  assert.equal(JSON.stringify(tenItemPrintFixture),before);
});
test('offline React rendering repeats headers and puts totals/signatures on page 2',async()=>{
  const path=new URL('../../src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',import.meta.url);
  const require=createRequire(path),React=require('react');
  const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
  const {renderToStaticMarkup}=require('react-dom/server');
  // Compile in memory using existing Vite; expose only the pure page
  // renderer to the test. No production exports/files, effects or fetch calls.
  const source=readFileSync(path,'utf8')+'\nexport { Page as TestPage, PrintText as TestPrintText, Band as TestBand };';
  const output=await transformWithOxc(source,'InvoicePrintPreview.tsx');
  const linked=output.code.replace(/from\s*(["'])([^"']+)\1/g,(_,quote,name)=>
    'from '+JSON.stringify(name.startsWith('.')?new URL(name+'.ts',path).href:pathToFileURL(require.resolve(name)).href));
  const module=await import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));
  const pages=paginateInvoice(fixture(10)),plan={pages,widths:fitColumnWidths(1034,Array(11).fill(0)),bodyHeight:360};
  const html=pages.map((page,index)=>renderToStaticMarkup(React.createElement(module.TestPage,{page,index,sheet:tenItemPrintFixture,plan,nazanin:false})));
  assert.equal(html.length,2);
  for(const page of html){assert.match(page,/صورتحساب فروش کالا و خدمات/);assert.match(page,/مشخصات فروشنده/);assert.match(page,/مشخصات خریدار/);assert.match(page,/A4|print-column-titles/);}
  for(let i=1;i<=10;i++){
    const code='F-'+String(i).padStart(3,'0');assert.ok(html[i<=7?0:1].includes(code));assert.ok(!html[i<=7?1:0].includes(code));
  }
  assert.ok(!html[0].includes('مهر و امضای فروشنده'));assert.ok(!html[0].includes('13,200,000'));
  assert.ok(html[1].includes('مهر و امضای فروشنده'));assert.ok(html[1].includes('13,200,000'));
  const text=html.map(h=>h.replace(/<!--.*?-->/g,'').replace(/<[^>]*>/g,''));assert.ok(text[0].includes('1/2'));assert.ok(text[1].includes('2/2'));
  assert.ok(!text[0].includes('سیزده میلیون و دویست هزار ریال'));
  assert.ok(text[1].includes('سیزده میلیون و دویست هزار ریال'));
  assert.ok(text.every(h=>h.includes(tenItemPrintFixture.taxCaption)));
  for(const [saleType,selectedIndex] of [['Cash',0],['Credit',1]]){
    const terms=renderToStaticMarkup(React.createElement(module.TestBand,{kind:'notes',sheet:{...tenItemPrintFixture,saleType},widths:null}));
    const marks=[...terms.matchAll(/class="print-sale-mark([^"]*)"/g)].map(x=>x[1].trim()==='selected');
    assert.deepEqual(marks,selectedIndex===0?[true,false]:[false,true]);
    assert.doesNotMatch(terms,/<input/);
  }
  const absent=renderToStaticMarkup(React.createElement(module.TestBand,{kind:'notes',sheet:{...tenItemPrintFixture,saleType:null},widths:null}));
  assert.doesNotMatch(absent,/print-sale-mark/);
  for(const page of html){assert.match(page,/lang="fa"/);assert.match(page,/print-items-table/);}
  const unicode='نمونه، خانهٔ، شرکت‌نامه، به، ه، ۀ، ہ';
  const shaped=renderToStaticMarkup(React.createElement(module.TestPrintText,{text:unicode}));
  assert.equal(shaped.replace(/<[^>]*>/g,''),unicode);
  assert.ok(shaped.includes('class="print-font-fallback" lang="fa">خانهٔ</span>'));
  assert.ok(!shaped.includes('class="print-font-fallback" lang="fa">نمونه</span>'));
});
test('heh and combining marks retain every codepoint and whole joining words',()=>{
  for(const original of ['ه','به','نمونه','خانهٔ','نامهٔ‌پیوسته','ۀ','ہ','نام\nخانهٔ 0 IR123']){
    const runs=printFontRuns(original);
    assert.equal(runs.map(r=>r.text).join(''),original);
    assert.deepEqual(Array.from(runs.map(r=>r.text).join(''),c=>c.codePointAt(0)),Array.from(original,c=>c.codePointAt(0)));
  }
  assert.deepEqual(printFontRuns('نمونه'),[{text:'نمونه',fallback:false}]);
  assert.deepEqual(printFontRuns('خانهٔ'),[{text:'خانهٔ',fallback:true}]);
});
test('physical print geometry uses one full A4 box with internal WPF margins',()=>{
  const css=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/styles.css',import.meta.url),'utf8');
  assert.equal((css.match(/@page\s*\{/g)||[]).length,1);
  assert.match(css,/@page\s*\{\s*size:\s*A4 landscape;\s*margin:\s*0;/);
  assert.match(css,/box-sizing:\s*border-box;\s*width:\s*297mm;\s*height:\s*210mm;/);
  assert.match(css,/padding:\s*8\.466667mm 6\.35mm 6\.35mm 16\.933333mm/);
  const print=css.slice(css.lastIndexOf('@media print'));
  assert.doesNotMatch(print,/height:\s*195\.|break-after:\s*page/);
  const sheetRule=print.match(/\.invoice-print-sheet\s*\{([^}]+)\}/)[1];
  assert.doesNotMatch(sheetRule,/(?:width|height|padding)\s*:/);
  assert.match(print,/invoice-print-sheet \+ \.invoice-print-sheet\s*\{\s*break-before:\s*page/);
  assert.match(css,/\.print-grid\.print-items-table td, \.print-grid\.print-items-table th\s*\{\s*text-align:\s*center;\s*vertical-align:\s*middle/);
  assert.doesNotMatch(css,/\.print-description\s*\{[^}]*text-align:\s*right/);
});
