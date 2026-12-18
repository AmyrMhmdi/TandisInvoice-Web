// Pure offline proof of the normalization fast-path and unchanged SQL traversal.
// Does not execute SQL, deactivation, timing probes or the historical request.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync,readdirSync} from 'node:fs';
import {createHash} from 'node:crypto';
const root=new URL('../../',import.meta.url);
const read=p=>readFileSync(new URL(p,root),'utf8').replace(/\r/g,'');
const originalMigration=read('src/TandisInvoice.SqlServer/Migrations/018_UnitManagement.sql');
const draft=read('src/TandisInvoice.SqlServer/Migrations/022_UnitReferencePerformance.sql');
const body=(text,verb)=>text.match(new RegExp('^'+verb+' FUNCTION dbo\\.UnitTextReferences\\b[\\s\\S]*?(?=^GO\\s*$)','m'))[0].trim();
const old=body(originalMigration,'CREATE'),next=body(draft,'ALTER');
const codes=originalMigration.match(/@code IN\(([0-9,]+)\)/)[1].split(',').map(Number),spaces=new Set(codes.map(n=>String.fromCharCode(n)));
const mapping=originalMigration.match(/TRANSLATE\(@value,N'([^']+)',N'([^']+)'\)/),from=mapping[1],to=mapping[2];
function normalize(value){if(value===null)return null;const out=[];let gap=false;for(const raw of value){const i=from.indexOf(raw),ch=i<0?raw:to[i];if(spaces.has(ch)){if(out.length)gap=true;}else{if(gap)out.push(' ');out.push(ch);gap=false;}}return out.length?out.join(''):null;}
function decision(value,unit){if(value===null)return {key:null,prefix:undefined,normalizedChars:0};const plain=[...value].map(c=>spaces.has(c)?' ':c).join('');const possible=unit!==null&&plain.replaceAll(' ','').length<=unit.length;return {key:possible?normalize(value):null,prefix:plain.replace(/^ +/,'').codePointAt(0),normalizedChars:possible?value.length:0};}
function sameMatch(value,unit){const key=normalize(value),fast=decision(value,unit);assert.equal(key!==null&&unit!==null&&key===unit,fast.key!==null&&unit!==null&&fast.key===unit);const jsonPrefix=n=>[34,91,123].includes(n)?n:null;assert.equal(jsonPrefix(fast.prefix),jsonPrefix(key?.codePointAt(0)));if(key!==null)assert.ok(key.length>=[...value].filter(c=>!spaces.has(c)).join('').length);}

test('only the impossible whole-text normalization and equivalent JSON prefix calculation change',()=>{
 const start=next.indexOf('  -- Removing whitespace');const finish=next.indexOf('  SET @json=NULL;',start);assert.ok(start>=0&&finish>start);
 let restored=next.replace('ALTER FUNCTION dbo.UnitTextReferences','CREATE FUNCTION dbo.UnitTextReferences').replace(/^ DECLARE @spaces nvarchar\(32\)=.*;\n/m,'');
 restored=restored.replace(next.slice(start,finish),"  SET @key=dbo.UnitNameKey(@v);\n  IF DATALENGTH(@key)=DATALENGTH(@unit) AND CONVERT(varbinary(max),@key)=CONVERT(varbinary(max),@unit) RETURN 1;\n").replace('ELSE IF @prefix=34','ELSE IF UNICODE(LEFT(@key,1))=34').replace('ELSE IF @prefix IN(91,123)','ELSE IF UNICODE(LEFT(@key,1)) IN(91,123)');
 assert.equal(restored,old); // All queue/depth/node budgets, malformed JSON, UnitId and nested evidence checks are byte-identical.
 assert.ok(next.includes("DATALENGTH(REPLACE(@plain,N' ',N''))<=DATALENGTH(@unit)"));
 const declared=[...next.matchAll(/NCHAR\((\d+)\)/g)].map(m=>Number(m[1]));assert.deepEqual(declared,codes);
});
test('normalized equality and malformed/quoted JSON prefixes remain equivalent for difficult names and whitespace',()=>{
 const allSpaces=codes.map(n=>String.fromCharCode(n)).join('');
 const samples=[null,'',' ',allSpaces,'\0','😀',' يک\t١ ','متر\u00a0مربع','[bad',' {"unit":"عدد"}','"nested\\\"text"',allSpaces+'{bad','["عدد",{"UnitId":"7"}]','{"a":1}','  { "a" : 1 }  ','"[broken"','  "bad',allSpaces+'7'+allSpaces];
 for(const value of samples){const normalized=normalize(value);for(const unit of [null,'عدد','یک 1','متر مربع','7','😀','\0','{"a":1}',normalized])sameMatch(value,unit);}
 for(let n=0;n<65536;n++){const ch=String.fromCharCode(n);sameMatch(ch,normalize(ch));}
});
test('large synthetic JSON and long scalar text bypass the character loop without suppressing JSON traversal',()=>{
 const json=JSON.stringify({SnapshotJson:JSON.stringify({items:Array.from({length:450},(_,i)=>({Unit:'متر مربع',Quantity:String(i),Notes:'متن مصنوعی '.repeat(10)}))})});
 assert.ok(Buffer.byteLength(json,'utf16le')>109146);
 const fast=decision(json,'آزمون واحد 021');assert.equal(fast.normalizedChars,0);sameMatch(json,'آزمون واحد 021');
 assert.equal(decision('x'.repeat(55000),'عدد').normalizedChars,0);
 assert.ok(decision(' '.repeat(55000)+'عدد','عدد').normalizedChars>55000); // Whitespace cannot create a false negative.
 assert.equal(decision(' '.repeat(55000)+'عدد','عدد').key,'عدد');
 assert.ok(next.includes('IF ISJSON(@v)=1 SET @json=@v'));assert.ok(next.includes('INSERT @queue(Value,Depth) SELECT [value],@depth+1'));
});
test('022 is staged only, pins the original helper and leaves timeout, caller and applied migrations untouched',()=>{
 const hash=createHash('sha256').update(Buffer.from(old,'utf16le')).digest('hex').toUpperCase();assert.ok(draft.includes(hash));
 assert.ok(draft.includes('BEGIN TRANSACTION;\nEXEC dbo.AcquireBaseTextWriteLock;'));assert.ok(!draft.includes('ALTER PROCEDURE dbo.ManageSandboxUnit'));
 assert.ok(!/\b(?:UPDATE|DELETE|INSERT|GRANT|DROP)\s+(?:INTO\s+|FROM\s+)?dbo\./i.test(draft));
 assert.ok(read('src/TandisInvoice.Infrastructure/SandboxProductStore.cs').includes('q.CommandTimeout=20;'));
 const baseline=JSON.parse(read('tools/TandisInvoice.LocalHost/SqlSourceBaseline.json'));for(const e of baseline){const bytes=readFileSync(new URL('src/TandisInvoice.SqlServer/Migrations/'+e.Name,root));assert.equal(createHash('sha256').update(bytes).digest('hex').toUpperCase(),e.SHA256);}
 assert.equal(readdirSync(new URL('src/TandisInvoice.SqlServer/Migrations/',root)).filter(n=>n.endsWith('.sql')).length,baseline.length);
});
