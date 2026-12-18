import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
const root=new URL('../../',import.meta.url),read=p=>readFileSync(new URL(p,root),'utf8').replace(/\r/g,'');
const original=read('src/TandisInvoice.SqlServer/Migrations/022_UnitReferencePerformance.sql');
const draft=read('src/TandisInvoice.SqlServer/Migrations/024_UnitDeletionQueue.sql');
const body=s=>s.match(/^ALTER FUNCTION dbo\.UnitTextReferences\b[\s\S]*?(?=^GO\s*$)/m)[0].trim();
test('024 changes only queue access cost, preserving all commercial/history/reference and fail-closed checks',()=>{
 const old=body(original),next=body(draft);
 const expected=old.replace('Id int IDENTITY(1,1),Value','Id int IDENTITY(1,1) PRIMARY KEY,Value').replace('DECLARE @i int=1,@v','DECLARE @i int=1,@last int=1,@v').replace('WHILE @i<=(SELECT COUNT(*) FROM @queue)','WHILE @i<=@last').replace('   INSERT @queue(Value,Depth) SELECT [value],@depth+1 FROM OPENJSON(@json) WHERE [type] IN(1,4,5);','   INSERT @queue(Value,Depth) SELECT [value],@depth+1 FROM OPENJSON(@json) WHERE [type] IN(1,4,5);\n   SELECT @last=MAX(Id) FROM @queue;');
 assert.equal(next,expected);
 assert.ok(!next.includes('COUNT(*) FROM @queue'));
 const installed=old.replace('ALTER FUNCTION','CREATE FUNCTION');
 assert.ok(draft.includes(createHash('sha256').update(installed,'utf16le').digest('hex').toUpperCase()));
 assert.doesNotMatch(draft,/ALTER PROCEDURE|ALTER TABLE|GRANT |UPDATE dbo\.|DELETE FROM dbo\./);
 assert.ok(read('src/TandisInvoice.Infrastructure/SandboxProductStore.cs').includes('q.CommandTimeout=20;'));
 const baseline=JSON.parse(read('tools/TandisInvoice.LocalHost/SqlSourceBaseline.json'));
 for(const e of baseline){assert.equal(createHash('sha256').update(readFileSync(new URL('src/TandisInvoice.SqlServer/Migrations/'+e.Name,root))).digest('hex').toUpperCase(),e.SHA256);}
});
test('indexed head/tail traversal visits exactly the old queue order, including nulls, depth and node budgets',()=>{
 function walk(root,fast){const queue=[root],seen=[];let i=0,last=1;while(i<(fast?last:queue.length)){if(i+1>50000)return {seen,blocked:true};const v=queue[i++];seen.push(v?.id??null);if(v===null)continue;if(v.depth>=64&&v.children)return {seen,blocked:true};if(v.children){queue.push(...v.children);last=queue.length;}}return {seen,blocked:false};}
 const samples=[null,{id:1,children:[null,{id:2,children:[{id:3}]}]},{id:0,children:Array.from({length:12000},(_,id)=>({id:id+1}))},{id:0,children:Array.from({length:50001},()=>null)},{id:0,depth:64,children:[null]}];
 for(const input of samples)assert.deepEqual(walk(input,true),walk(input,false));
});
