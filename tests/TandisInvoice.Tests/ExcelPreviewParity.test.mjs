import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url);
const require=createRequire(base),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
import {frontendModule} from './FrontendTestModule.mjs';
const panel=await import(await frontendModule('ExcelPersistencePanel.tsx'));
const ui=await import(await frontendModule('ExcelManagement.tsx'));

test('uploaded file tools expose all columns, exact choices, original order and safe busy controls',()=>{
 const book={headers:Array.from({length:12},(_,i)=>'ستون '+i),choices:[['1405'],[],[],[],['باطل شده']],rows:[]};
 const props={book,query:{filters:[],sortColumn:null,descending:false},blocked:true,onApply:()=>{}};
 const html=renderToStaticMarkup(React.createElement(ui.WorkbookPreviewTools,props));
 for(const text of ['ستون 11','1405','ترتیب اصلی فایل','اعمال روی پیش‌نمایش','پاک‌کردن فیلترها و ترتیب'])assert.ok(html.includes(text),text);
 assert.match(html,/<fieldset disabled=""/);assert.equal((html.match(/ستون 11/g)??[]).length,2);
});

test('uploaded preview uses server percent display, exact monetary strings and original identifiers without mutation',()=>{
 const values=['1405','سوم','1010','خریدار','باطل شده','000009','شرح','1405/08/28','9007199254740993','100000','1100000','0.1'];
 const row={excelRow:2,values,displayValues:[...values.slice(0,11),'10%'],cancelled:true,problem:'خطای اصلی'};
 const original=JSON.stringify(row);
 const html=renderToStaticMarkup(React.createElement('table',null,React.createElement('tbody',null,React.createElement(ui.WorkbookPreviewRow,{row}))));
 for(const value of ['10%','9٬007٬199٬254٬740٬993','000009','1010','باطل‌شده؛ شماره محفوظ.','خطای اصلی'])assert.ok(html.includes(value),value);
 assert.ok(!html.includes('>0.1<'));assert.equal(JSON.stringify(row),original);
});

test('preview remains compatible with an older server lacking displayValues',()=>{
 const row={excelRow:2,values:['1010','متن خام'],cancelled:false,problem:''};
 const html=renderToStaticMarkup(React.createElement('table',null,React.createElement('tbody',null,React.createElement(ui.WorkbookPreviewRow,{row}))));
 assert.ok(html.includes('1010'));assert.ok(html.includes('متن خام'));
});

test('new file operations ignore a previously selected replay file; exact replay still uses its designated file',()=>{
 const current=new File(['new'],'new.xlsx'),previousRetry=new File(['old'],'old.xlsx');
 assert.equal(panel.excelRequestFile(current,previousRetry,false),current);
 assert.equal(panel.excelRequestFile(null,previousRetry,false),null);
 assert.equal(panel.excelRequestFile(current,previousRetry,true),previousRetry);
 assert.equal(panel.excelRequestFile(current,null,true),current);
 assert.equal(panel.excelRequestFile(null,null,true),null);
});
