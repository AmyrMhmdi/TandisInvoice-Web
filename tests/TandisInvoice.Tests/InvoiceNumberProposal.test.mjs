import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';

const path=new URL('../../src/TandisInvoice.Frontend/src/InvoiceNumbering.tsx',import.meta.url),require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const compiled=await transformWithOxc(readFileSync(path,'utf8'),'InvoiceNumbering.tsx',{jsx:{runtime:'automatic'}});
const code=compiled.code.replace(/from\s*(['"])(react(?:\/jsx-runtime)?)\1/g,(_,q,name)=>`from ${q}${pathToFileURL(require.resolve(name)).href}${q}`);
const {readAutomaticInvoiceNumber}=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
const actor='HOST\\staff';
const state={next:'2131',revision:'4',maximumUsed:'2130',automaticNumber:'2131',notice:''};
function reply(value,ok=true){return {ok,json:async()=>value};}

test('sidebar invoice selection retains navigation origin and the open-request key',()=>{
 const app=readFileSync(new URL('App.tsx',path),'utf8');
 const expression=app.match(/aria-current=\{([^}]+)\}/)[1];
 const originExpression=app.match(/const invoiceOrigin=([^;]+);/)[1];
 const active=new Function('item','page','invoiceOpen',`const invoiceOrigin=${originExpression};return ${expression};`);
 for(const id of ['2131','cancelled-id','historical-id']){
  assert.equal(active({page:'invoices'},'invoice',{id}),'page');
  assert.equal(active({page:'invoice'},'invoice',{id}),undefined);
 }
 assert.equal(active({page:'invoice'},'invoice',{id:null}),'page');
 assert.equal(active({page:'invoice'},'invoice',null),'page');
 assert.equal(active({page:'reports'},'reports',{id:'2131'}),'page');
 const back=new Function('invoiceOpen',`return ${originExpression};`);
 assert.ok(app.includes('onClick={()=>setPage(invoiceOrigin)}'));
 for(const origin of ['excel-summary','invoices','reports','dashboard']){
  const opened={id:'2131',origin};
  assert.equal(active({page:origin},'invoice',opened),'page');
  assert.equal(active({page:'invoice'},'invoice',opened),undefined);
  assert.equal(back(opened),origin);
  assert.equal(active({page:'invoice'},'invoice',{id:null,origin}),'page');
  assert.ok(app.includes(`origin:'${origin}'`));
 }
 assert.equal(back({id:'2131'}),'invoices');
 const callback=app.match(/onIdentityChange=\{(.*?)\} openRequest=/)[1];
 let request={id:'2131',key:'keep-existing-key',origin:'excel-summary'};
 const changed=new Function('setInvoiceOpen',`return (${callback});`)(update=>{request=update(request);});
 changed(null);assert.deepEqual(request,{id:null,key:'keep-existing-key',origin:'excel-summary'});
 assert.equal(active({page:'invoice'},'invoice',request),'page');
 changed('2131');assert.deepEqual(request,{id:'2131',key:'keep-existing-key',origin:'excel-summary'});
 assert.equal(active({page:'excel-summary'},'invoice',request),'page');
});

test('saved invoice number visibility preserves official identity and new invoice entry',async()=>{
 const source=readFileSync(new URL('InvoiceDemo.tsx',path),'utf8').split(/\r?\n/);
 const official=source.find(line=>line.includes('شمارهٔ رسمی: <bdi>'));
 const manual=source.find(line=>line.includes('<label htmlFor="invoice-number">'));
 assert.ok(official&&manual);
 const jsx=`export function NumberView({status=null,correcting=false,proposal='',numberEdited=false}){const loaded=status?{document:{status,invoiceNumber:'2131'}}:null;const readOnly=!!loaded&&loaded.document.status!=='Draft'&&!correcting;const automaticNumber='2132',numberLoading=false;const setProposal=()=>{},setNumberEdited=()=>{};return <>${official}${manual}</>;}`;
 const compiled=await transformWithOxc(jsx,'NumberView.tsx',{jsx:{runtime:'automatic'}});
 const code=compiled.code.replace(/from\s*(['"])(react(?:\/jsx-runtime)?)\1/g,(_,q,name)=>`from ${q}${pathToFileURL(require.resolve(name)).href}${q}`);
 const {NumberView}=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
 const {createElement}=require('react'),{renderToStaticMarkup}=require('react-dom/server');
 for(const props of [{status:'Issued'},{status:'Issued',correcting:true},{status:'Cancelled'},{status:'Historical'}]){
  const html=renderToStaticMarkup(createElement(NumberView,props));
  assert.match(html,/2131/);assert.doesNotMatch(html,/2132|id="invoice-number"|شمارهٔ رسمی دستی/);
 }
 for(const status of [null,'Draft']){
  const html=renderToStaticMarkup(createElement(NumberView,{status}));
  assert.match(html,/id="invoice-number"/);assert.match(html,/value="2132"/);assert.match(html,/شماره فاکتور/);
  assert.match(renderToStaticMarkup(createElement(NumberView,{status,proposal:'2140'})),/value="2140"/);
  assert.match(renderToStaticMarkup(createElement(NumberView,{status,numberEdited:true})),/value=""/);
 }
 const fullSource=source.join('\n');
 assert.match(fullSource,/proposedInvoiceNumber: proposal \|\| null/);
 const handler=manual.match(/onChange=\{(event => \{setNumberEdited\(true\);setProposal\(event.target.value\);\})\}/)?.[1];
 assert.ok(handler);
 let proposal='',numberEdited=false;
 const onChange=new Function('setNumberEdited','setProposal',`return (${handler});`)(v=>{numberEdited=v;},v=>{proposal=v;});
 assert.equal(proposal||null,null); // Merely displaying the automatic suggestion never changes the request.
 onChange({target:{value:'2140'}});assert.equal(proposal,'2140');assert.equal(numberEdited,true);
 onChange({target:{value:''}});assert.equal(proposal||null,null); // Clearing returns to automatic allocation.
});

test('proposal uses authenticated GET only and preserves the server-selected Int64 string',async()=>{
 const original=globalThis.fetch,controller=new AbortController();let calls=0;
 globalThis.fetch=async(url,options)=>{
  calls++;assert.equal(url,'/api/sandbox/invoice-numbering');assert.equal(options.credentials,'same-origin');
  assert.equal(options.cache,'no-store');assert.equal(options.signal,controller.signal);assert.equal(options.method,undefined);assert.equal(options.body,undefined);
  return reply({scope:'local-sql-sandbox',actor,state:{...state,automaticNumber:'9223372036854775807'}});
 };
 try{assert.equal(await readAutomaticInvoiceNumber(actor,controller.signal),'9223372036854775807');assert.equal(calls,1);}finally{globalThis.fetch=original;}
});
test('unset server counter stays null without inventing or reserving a number',async()=>{
 const original=globalThis.fetch;globalThis.fetch=async()=>reply({scope:'local-sql-sandbox',actor,state:{...state,next:null,automaticNumber:null}});
 try{assert.equal(await readAutomaticInvoiceNumber(actor),null);}finally{globalThis.fetch=original;}
});
test('wrong actor, wrong scope, numeric IDs and HTTP errors fail visibly without fallback',async()=>{
 const original=globalThis.fetch;
 try{
  for(const response of [reply({scope:'local-sql-sandbox',actor:'other',state}),reply({scope:'other',actor,state}),reply({scope:'local-sql-sandbox',actor,state:{...state,automaticNumber:2131}}),reply({error:'Unavailable'},false)]){
   globalThis.fetch=async()=>response;await assert.rejects(readAutomaticInvoiceNumber(actor));
  }
 }finally{globalThis.fetch=original;}
});
test('aborted reads propagate cancellation rather than returning an old proposal',async()=>{
 const original=globalThis.fetch,controller=new AbortController();controller.abort();
 globalThis.fetch=async(_url,{signal})=>{signal.throwIfAborted();};
 try{await assert.rejects(readAutomaticInvoiceNumber(actor,controller.signal),{name:'AbortError'});}finally{globalThis.fetch=original;}
});
