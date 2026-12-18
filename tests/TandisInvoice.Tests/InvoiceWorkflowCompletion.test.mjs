// Offline transport/snapshot regression checks. No real browser, HTTP or SQL.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/invoiceEditorContext.ts',import.meta.url);
const require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const output=await transformWithOxc(readFileSync(path,'utf8'),'invoiceEditorContext.ts');
const api=await import('data:text/javascript;base64,'+Buffer.from(output.code).toString('base64'));
const original={scope:'local-sql-sandbox',dateText:'1405/08/25',taxBasisPoints:'925',
  companySnapshotJson:'{"CompanyName":"شرکت","NextInvoiceNumber":9223372036854775807}',defaultBankId:'9223372036854775807',nextInvoiceNumber:'9223372036854775807',
  banks:[{id:'9223372036854775807',revision:'9223372036854775807',bankName:'بانک',iban:'',cardNumber:'0000',information:'دو\nسطر',isDefault:true,label:'بانک — پیش‌فرض'}]};

test('real start preserves raw snapshot, date, fractional rate and Int64 identifiers',()=>{
 const raw=JSON.stringify(original),result=api.parseInvoiceStart(original);
 assert.equal(result.companySnapshotJson,original.companySnapshotJson);
 assert.equal(result.defaultBankId,'9223372036854775807');assert.equal(result.taxBasisPoints,'925');
 assert.equal(JSON.stringify(original),raw);
});
test('unsafe numeric identifiers and out-of-range values fail closed',()=>{
 for(const input of [
  {...original,nextInvoiceNumber:9007199254740992},
  {...original,banks:[{...original.banks[0],id:9007199254740992}]},
  {...original,taxBasisPoints:'10001'},
  {...original,defaultBankId:'9223372036854775808'},
  {...original,banks:[original.banks[0],original.banks[0]]},
 ])assert.throws(()=>api.parseInvoiceStart(input));
});
test('empty bank list and zero rate stay empty/zero rather than DEMO/default substitutions',()=>{
 const value=api.parseInvoiceStart({...original,taxBasisPoints:'0',defaultBankId:null,nextInvoiceNumber:null,banks:[]});
 assert.equal(value.taxBasisPoints,'0');assert.equal(value.defaultBankId,null);assert.deepEqual(value.banks,[]);
});
test('historical saved totals remain exact Int64 strings including zero',()=>{
 const saved={gross:'9223372036854775807',discount:'0',net:'9223372036854775807',tax:'0',final:'9223372036854775807'};
 assert.equal(api.storedAmounts(saved).finalRials,saved.final);
 assert.equal(api.storedAmounts(saved).taxRials,'0');
 assert.equal(api.storedAmounts({...saved,final:9007199254740992}),null);
 assert.equal(api.storedAmounts(null),null);
});
test('issued bank display reads its saved snapshot and never mutates or replaces it',()=>{
 const json='{"BankName":"بانک تاریخی","IBAN":"IR0001","CardNumber":"00001234","BankInformation":"قدیمی","NextInvoiceNumber":9223372036854775807}';
 const result=api.snapshotBank(json);
 assert.deepEqual(result,{bankName:'بانک تاریخی',iban:'IR0001',cardNumber:'00001234',information:'قدیمی'});
 assert.ok(json.includes('9223372036854775807'));
 assert.equal(api.snapshotBank('invalid'),null);
});
test('start GET uses authentication/no-store and never writes or fabricates fallback data',async()=>{
 const saved=globalThis.fetch;let calls=0;
 try{
  globalThis.fetch=async(url,options)=>{calls++;assert.equal(url,'/api/sandbox/invoice-editor/start');assert.equal(options.credentials,'same-origin');assert.equal(options.cache,'no-store');assert.equal(options.method,undefined);return{ok:true,json:async()=>original};};
  assert.equal((await api.readInvoiceStart()).defaultBankId,original.defaultBankId);assert.equal(calls,1);
  globalThis.fetch=async()=>({ok:false,json:async()=>({error:'unavailable'})});
  await assert.rejects(api.readInvoiceStart(),/unavailable/);
 }finally{globalThis.fetch=saved;}
});
test('manual/saved zero stays zero; null history alone selects the product default',()=>{
 assert.equal(api.selectPriceText(true,'0','4001','9000'),'0');
 assert.equal(api.selectPriceText(true,'1234',null,'9000'),'1234');
 assert.equal(api.selectPriceText(false,'','0','9000'),'0');
 assert.equal(api.selectPriceText(false,'',null,'9000'),'9000');
});
test('exact-customer history reads distinguish zero, no history, and service failure',async()=>{
 const saved=globalThis.fetch;
 try{
  globalThis.fetch=async(url)=>{assert.equal(url,'/api/sandbox/invoice-editor/last-sale-prices/9223372036854775807');return{ok:true,json:async()=>({customerId:'9223372036854775807',source:'issued-sql-history',prices:[{productId:'1',unitPriceRials:'0'}]})};};
  assert.deepEqual(await api.readLastSalePrices('9223372036854775807'),{'1':'0'});
  globalThis.fetch=async()=>({ok:true,json:async()=>({customerId:'1',source:'issued-sql-history',prices:[]})});
  assert.deepEqual(await api.readLastSalePrices('1'),{});
  globalThis.fetch=async()=>({ok:false,json:async()=>({error:'history unavailable'})});
  await assert.rejects(api.readLastSalePrices('1'),/history unavailable/);
 }finally{globalThis.fetch=saved;}
});
test('related invoice links retain Int64 identities and do not guess invalid references',()=>{
 assert.deepEqual(api.relatedInvoiceIds({replacesInvoiceId:'9223372036854775807',replacesInvoice:{id:'9223372036854775807'},replacements:[{id:'20'},{id:'0'},{id:21}]}),['9223372036854775807','20']);
});
test('cancelled reopen uses a fresh authenticated GET and rejects another invoice identity',async()=>{
 const draftOut=await transformWithOxc(readFileSync(new URL('draftPersistence.ts',path),'utf8'),'draftPersistence.ts');
 const draft=await import('data:text/javascript;base64,'+Buffer.from(draftOut.code).toString('base64'));
 const saved=globalThis.fetch;
 const record={document:{id:'19',revision:'7',status:'Cancelled',items:[],invoiceNumber:'0019',cancellationReason:'محفوظ'},input:{dateText:'1405/08/25',items:[]}};
 try{
  globalThis.fetch=async(url,options)=>{assert.equal(url,'/api/sandbox/drafts/19/editor');assert.equal(options.credentials,'same-origin');assert.equal(options.cache,'no-store');return{ok:true,json:async()=>record};};
  assert.equal((await draft.readDraft('19')).document.cancellationReason,'محفوظ');
  globalThis.fetch=async()=>({ok:true,json:async()=>({...record,document:{...record.document,id:'20'}})});
  await assert.rejects(draft.readDraft('19'),/پاسخ پیش‌نویس معتبر نیست/);
 }finally{globalThis.fetch=saved;}
});
