import {frontendModule} from './FrontendTestModule.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const file=new URL('../../src/TandisInvoice.Frontend/src/BackupRestore.tsx',import.meta.url),require=createRequire(file);
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const ui=await import(await frontendModule('BackupRestore.tsx'));

test('backup page starts unverified and provides Persian operator controls without execution or fictional results',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.default,{onReconstruct:()=>{throw Error('SSR must not navigate');}}));
 for(const text of ['dir="rtl"','پشتیبان دیتابیس','دریافت فایل پشتیبان','بررسی شواهد بازیابی','فقط داده‌های دیتابیس'])assert.ok(html.includes(text),text);
 assert.ok(!html.includes('شواهد فعلی تأیید شد'));assert.ok(!html.includes('type="password"'));assert.match(html,/<button[^>]*disabled=""[^>]*>دریافت فایل پشتیبان<\/button>/);assert.match(html,/در حال بررسی دسترسی/);assert.doesNotMatch(html,/--execute-approved|تأیید و اجرای بازیابی/);
});
