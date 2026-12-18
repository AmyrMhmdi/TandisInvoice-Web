import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/EditorInputs.tsx',import.meta.url),require=createRequire(path);
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const {code}=await transformWithOxc(readFileSync(path,'utf8'),'EditorInputs.tsx');
const ui=await import('data:text/javascript;base64,'+Buffer.from(code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href))).toString('base64'));
test('money alone is grouped; quantities preserve six decimals without separators or rounding',()=>{
 assert.equal(ui.formatEntry('12345678901234567890.123400',true),'12345678901234567890.123400');
 assert.equal(ui.ungroupEntry('12٬345.123400'),'12345.123400');
 assert.equal(ui.formatEntry('۱۲۳۴۵/۱۲۳۴۰۰',true),'۱۲۳۴۵/۱۲۳۴۰۰');
 assert.equal(ui.formatEntry('12٬345.123400',true),'12345.123400');
 assert.equal(ui.formatEntry('-12345678901234567890.123400'),'-12٬345٬678٬901٬234٬567٬890.123400');
 assert.equal(ui.formatEntry('۱۲۳'),'۱۲۳');assert.equal(ui.formatEntry('۱۲۳۴۵۶'),'۱۲۳٬۴۵۶');assert.equal(ui.formatEntry('١٢٣'),'١٢٣');
 assert.equal(ui.ungroupEntry('1,2'),'1,2');assert.equal(ui.formatEntry('1e10'),'1e10');assert.equal(ui.formatEntry('123.45'),'123.45');
 assert.equal(ui.ungroupEntry('0000'),'0000');assert.equal(ui.formatEntry('0'),'0');
});
test('autocomplete is one combobox and preserves selected snapshot text without a second select',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.SearchChoice,{id:'buyer',label:'خریدار',query:'',selectedLabel:'خریدار ذخیره‌شده',options:[],onQuery:()=>{},onPick:()=>{}}));
 assert.equal((html.match(/<input/g)??[]).length,1);assert.match(html,/role="combobox"/);assert.match(html,/value="خریدار ذخیره‌شده"/);assert.doesNotMatch(html,/<select/);
});

test('invoice quantity alone normalizes slash decimals without rounding or changing money inputs',async()=>{
 const source=readFileSync(new URL('InvoiceDemo.tsx',path),'utf8');
 const start=source.indexOf('  function changeItemText('),end=source.indexOf('  function closeDialog()',start);
 assert.ok(start>=0&&end>start);
 const script=`export function change(key,text,initial){let draft=initial;const setDraft=value=>{draft=value;};${source.slice(start,end)};changeItemText(key,text);return draft;}`;
 const compiled=await transformWithOxc(script,'QuantityRegression.ts');
 const {change}=await import('data:text/javascript;base64,'+Buffer.from(compiled.code).toString('base64'));
 const initial={quantity:'1',price:'12345',discount:'0',preservePrice:false,priceSource:'قیمت پیش‌فرض کالا'};
 for(const [raw,expected] of [['110/5','110.5'],['110.5','110.5'],['۱۱۰/۵','۱۱۰.۵'],['110/123400','110.123400'],['1/1234567','1.1234567'],['1//2','1..2']]){
  assert.deepEqual(change('quantity',raw,initial),{...initial,quantity:expected});
 }
 assert.deepEqual(change('price','110/5',initial),{...initial,price:'110/5',preservePrice:true,priceSource:'قیمت دستی'});
 assert.deepEqual(change('discount','110/5',initial),{...initial,discount:'110/5'});
 assert.equal(change('quantity','0/000001',null),null);
});
