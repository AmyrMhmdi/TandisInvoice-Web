// Offline source-contract checks only. No provider, SQL connection, build or live state.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync,readdirSync} from 'node:fs';
import {createHash} from 'node:crypto';
const root=new URL('../../',import.meta.url);
const read=path=>readFileSync(new URL(path,root),'utf8').replace(/\r/g,'');
const migrations='src/TandisInvoice.SqlServer/Migrations/';
const procedure=/^((?:CREATE(?:\s+OR\s+ALTER)?|ALTER)\s+PROCEDURE\s+dbo\.ReadSandboxExcelContext\b[\s\S]*?)^GO\s*$/gmi;
const definitions=readdirSync(new URL(migrations,root)).filter(n=>n.endsWith('.sql')).sort().flatMap(name=>[...read(migrations+name).matchAll(procedure)].map(m=>({name,body:m[1].trim()})));
const original=definitions.at(-1)?.body;
const draft=read('src/TandisInvoice.SqlServer/Migrations/021_UnitLifecycle.sql');
const contexts=[...draft.matchAll(procedure)];
const context=contexts[0]?.[1].trim();
const standalone=read('src/TandisInvoice.Infrastructure/Backup/SqlSandboxDigest.sql');
const final="  SET @stateHash=CONVERT(varchar(64),HASHBYTES('SHA2_256',@hashes),2);";
const oldGuard="  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>27 THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;";
const newGuard="  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>CASE WHEN OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 27 ELSE 28 END THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;";
function extension(text){const start=text.indexOf('  -- 021 is optional:');assert.ok(start>=0);const end=text.indexOf(final,start);assert.ok(end>start);return text.slice(start,end);}
function core(text){const start=text.indexOf('  IF (SELECT COUNT(*) FROM sys.tables');assert.ok(start>=0);return text.slice(start,text.indexOf(final,start)+final.length);}
function labels(text){return [...text.matchAll(/SET @hashes=CONCAT\(@hashes,N'([^']+):'/g)].map(m=>m[1]);}
const hash=text=>createHash('sha256').update(Buffer.from(text,'utf16le')).digest('hex').toUpperCase();

test('effective procedure remains 016 and pending 021 preserves its entire body except the authorized digest extension',()=>{
 assert.equal(definitions.length,1);assert.equal(definitions[0].name,'016_ExcelManagement.sql');assert.equal(contexts.length,1);
 const restored=context.replace('ALTER PROCEDURE dbo.ReadSandboxExcelContext','CREATE PROCEDURE dbo.ReadSandboxExcelContext').replace(newGuard,oldGuard).replace(extension(context),'');
 assert.equal(restored,original); // Includes authorization, all projections, metadata/audit/request hash order and @Digest=0 behavior.
 assert.ok(read(migrations+'019_HistoricalSummaryImport.sql').includes('INSERT @context EXEC dbo.ReadSandboxExcelContext @Digest=1'));
 assert.ok(context.startsWith('ALTER PROCEDURE dbo.ReadSandboxExcelContext @Digest bit=0 WITH EXECUTE AS OWNER AS'));
 assert.ok(!draft.includes('Approved UnitIdentities-aware context digest prerequisite missing'));
});
test('context and operator use exactly the same ordered data/security/identity digest SQL',()=>{
 assert.equal(core(context),core(standalone));assert.equal(extension(context),extension(standalone));
 assert.equal(core(original),core(context).replace(newGuard,oldGuard).replace(extension(context),''));
 const expected=labels(original);assert.equal(expected.length,34);assert.deepEqual(labels(context),[...expected,'UnitIdentities']);
 for(const name of ['Invoices','InvoiceItems','HistoricalInvoiceSummaries','SandboxProductRequests','SandboxInvoiceLifecycleEvents','AuditLogs','Objects','Permissions','ForeignKeys'])assert.ok(expected.includes(name));
 assert.ok(extension(context).includes("IF OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NOT NULL"));
 assert.ok(extension(context).includes('SELECT * FROM dbo.UnitIdentities ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES'));
 const seed=expected.map((name,i)=>name+':'+createHash('sha256').update('synthetic-'+i).digest('hex').toUpperCase()).join('');
 assert.equal(hash(seed),hash(labels(context).filter(name=>name!=='UnitIdentities').map((name,i)=>name+':'+createHash('sha256').update('synthetic-'+i).digest('hex').toUpperCase()).join('')));
 assert.notEqual(hash(seed),hash(seed+'UnitIdentities:'+hash('synthetic-registry')));
});
test('installation pins the effective original definition and retains transactional and permission boundaries',()=>{
 const expected=hash(original);assert.ok(draft.includes("))),2)<>'"+expected+"'"));
 assert.ok(draft.indexOf('Current context definition differs from reviewed effective source')<draft.indexOf('BEGIN TRANSACTION;'));
 assert.ok(draft.indexOf('ALTER PROCEDURE dbo.ReadSandboxExcelContext')>draft.indexOf('BEGIN TRANSACTION;'));
 assert.ok(draft.indexOf('ALTER PROCEDURE dbo.ReadSandboxExcelContext')<draft.lastIndexOf('COMMIT TRANSACTION;'));
 assert.ok(!draft.includes('DROP PROCEDURE dbo.ReadSandboxExcelContext'));
 assert.ok(!/GRANT[^\r\n]*ReadSandboxExcelContext/.test(draft));
 const baseline=JSON.parse(read('tools/TandisInvoice.LocalHost/SqlSourceBaseline.json'));
 for(const entry of baseline){const bytes=readFileSync(new URL(migrations+entry.Name,root));assert.equal(createHash('sha256').update(bytes).digest('hex').toUpperCase(),entry.SHA256);}
 assert.equal(readdirSync(new URL(migrations,root)).filter(n=>n.endsWith('.sql')).length,baseline.length);
 assert.ok(!readdirSync(new URL(migrations,root)).includes('021_UnitLifecycle.sql'));
});
