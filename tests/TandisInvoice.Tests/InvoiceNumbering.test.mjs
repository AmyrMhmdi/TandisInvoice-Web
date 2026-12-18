import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/InvoiceNumbering.tsx',import.meta.url),require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const result=await transformWithOxc(readFileSync(path,'utf8'),'InvoiceNumbering.tsx',{jsx:{runtime:'automatic'}});
const code=result.code.replace(/from\s*(['"])(react(?:\/jsx-runtime)?)\1/g,(_,q,name)=>`from ${q}${pathToFileURL(require.resolve(name)).href}${q}`);
const api=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));

test('functional batch exposes persistent official numbering settings without grouping identifiers',()=>{
 const {renderToStaticMarkup}=require('react-dom/server'),{createElement}=require('react');
 const html=renderToStaticMarkup(createElement(api.default,{actor:'SERVER\\staff',fallbackNext:'2131',onBlocked:()=>{},onSaved:()=>{}}));
 assert.match(html,/<details[^>]*open=""/);assert.match(html,/شمارهٔ رسمی بعدی/);assert.match(html,/2131/);assert.doesNotMatch(html,/2٬131|2,131/);assert.match(html,/شمارهٔ باطل|باطل‌شده/);
});
test('counter transport preserves null, raw Persian text and full Int64 without client parsing',()=>{
 const state={next:'9007199254740993',revision:'9223372036854775807',maximumUsed:'2130',automaticNumber:'9007199254740993',notice:''};
 const copy=JSON.stringify(state);assert.deepEqual(api.numberingBody(state,' ۲۱۳۱ '),{originalNext:state.next,originalRevision:state.revision,nextText:' ۲۱۳۱ '});
 assert.equal(JSON.stringify(state),copy);assert.equal(api.numberingBody({...state,next:null},'').originalNext,null);
});
test('numbering JSON rejects numeric counters and missing nullable fields',()=>{
 const value={next:null,revision:'0',maximumUsed:'2130',automaticNumber:null,notice:'توقف'};
 assert.equal(api.isNumberingState(value),true);assert.equal(api.isNumberingState({...value,next:2131}),false);
 assert.equal(api.isNumberingState({...value,revision:0}),false);assert.equal(api.isNumberingState({...value,automaticNumber:undefined}),false);
});
test('missing SQL support leaves real readonly counter and save disabled without a network call',async()=>{
 const {renderToStaticMarkup}=require('react-dom/server');const {createElement}=require('react');
 const html=renderToStaticMarkup(createElement(api.default,{actor:'HOST\\staff',fallbackNext:'2131',onBlocked:()=>{},onSaved:()=>{}}));
 assert.match(html,/2131/);assert.match(html,/ثبت شماره‌گذاری غیرفعال/);assert.match(html,/ذخیره شماره‌گذاری/);assert.match(html,/<input/);assert.match(html,/disabled/);
 assert.doesNotMatch(html,/DEMO/);
});
