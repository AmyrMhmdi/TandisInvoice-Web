import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
const root=new URL('../../',import.meta.url),read=p=>readFileSync(new URL(p,root),'utf8').replace(/\r/g,'');
const original=read('src/TandisInvoice.SqlServer/Migrations/021_UnitLifecycle.sql');
const draft=read('src/TandisInvoice.SqlServer/Migrations/023_UnitAvailability.sql');
const proc=s=>s.match(/^(?:CREATE|ALTER) PROCEDURE dbo\.ManageSandboxUnit\b[\s\S]*?(?=^GO\s*$)/m)[0].trim();
test('availability-only deactivation preserves exact deletion protection, replay, concurrency, audit and historical snapshot contracts',()=>{
 const old=proc(original),next=proc(draft);
 const anchor="   ELSE\n   BEGIN\n    IF @op=N'DeactivateUnit' AND NOT EXISTS(SELECT 1 FROM dbo.Units WHERE Id=@id AND IsActive=1) THROW 52904,N'Unit already inactive.',1;";
 const branch="   ELSE IF @op=N'DeactivateUnit'\n   BEGIN\n    IF NOT EXISTS(SELECT 1 FROM dbo.Units WHERE Id=@id AND IsActive=1) THROW 52904,N'Unit already inactive.',1;\n    UPDATE dbo.Units SET IsActive=0,ManagementRevision=ManagementRevision+1 WHERE Id=@id;\n   END\n   ELSE\n   BEGIN";
 const tail="    ELSE UPDATE dbo.Units SET IsActive=0,ManagementRevision=ManagementRevision+1 WHERE Id=@id;\n";
 assert.equal(next,old.replace('CREATE PROCEDURE','ALTER PROCEDURE').replace(anchor,branch).replace(tail,''));
 const deactivate=next.slice(next.indexOf("   ELSE IF @op=N'DeactivateUnit'"),next.indexOf('    IF (SELECT COUNT(*) FROM sys.tables'));
 assert.ok(deactivate.includes('ManagementRevision=ManagementRevision+1'));
 assert.doesNotMatch(deactivate,/UnitTextReferences|#aliases|AuditLogs|InvoiceItems|EXEC /);
 const deletion=next.slice(next.indexOf('    IF (SELECT COUNT(*) FROM sys.tables'),next.indexOf('  SET @response='));
 for(const guard of ['dbo.UnitTextReferences','sys.foreign_key_columns','WITH(UPDLOCK,HOLDLOCK)','FROM #aliases','DELETE FROM dbo.Units','SET IsDeleted=1'])assert.ok(deletion.includes(guard));
 for(const guard of ['EXEC dbo.AcquireBaseTextWriteLock','ManagementRevision=@expectedRevision','IF @response IS NOT NULL','XACT_STATE()<>0 ROLLBACK TRANSACTION','INSERT dbo.SandboxProductRequests','INSERT dbo.AuditLogs'])assert.ok(next.includes(guard));
 assert.ok(draft.includes(createHash('sha256').update(old,'utf16le').digest('hex').toUpperCase()));
 assert.ok(draft.includes('1C72EEF039D656B23372BC7A7C9BA883ACFA3FCB6AE1375AF02B8DD4FFA92CF2'));
 assert.doesNotMatch(draft,/ALTER FUNCTION|GRANT |ALTER TABLE|UPDATE dbo\.(Invoices|InvoiceItems|HistoricalInvoice)/);
 const active=read('src/TandisInvoice.SqlServer/Migrations/020_UnitDeactivation.sql');
 assert.ok(active.includes('SELECT Id,Name FROM dbo.Units WHERE IsActive=1'));
 assert.ok(active.includes('CREATE TRIGGER dbo.InvoiceItems_InactiveUnitGuard'));
 assert.ok(next.includes('UPDATE dbo.Units SET IsActive=1,ManagementRevision=ManagementRevision+1'));
 const baseline=JSON.parse(read('tools/TandisInvoice.LocalHost/SqlSourceBaseline.json'));
 for(const entry of baseline){const bytes=readFileSync(new URL('src/TandisInvoice.SqlServer/Migrations/'+entry.Name,root));assert.equal(createHash('sha256').update(bytes).digest('hex').toUpperCase(),entry.SHA256);}
});

test('new invoice product selection requires an active unit while keeping recorded item values intact',()=>{
 const source=read('src/TandisInvoice.Frontend/src/InvoiceDemo.tsx');
 const condition='value.isActive && (!actor || sqlUnits.includes(value.unit)) && value.category ===';
 assert.equal(source.split(condition).length-1,2); // Search choices and actual selection both enforce it.
 const allowed=new Function('actor','sqlUnits','value','return value.isActive && (!actor || sqlUnits.includes(value.unit));');
 assert.equal(allowed('staff',['متر'],{isActive:true,unit:'متر'}),true);
 assert.equal(allowed('staff',['متر'],{isActive:true,unit:'عدد'}),false);
 assert.equal(allowed('staff',[],{isActive:true,unit:'عدد'}),false);
 assert.equal(allowed(null,[],{isActive:true,unit:'عدد'}),true); // Existing demo source unchanged.
 assert.ok(source.includes('unit: item.unit'));
 assert.ok(source.includes('مقدار ثبت‌شدهٔ قبلی'));
});
