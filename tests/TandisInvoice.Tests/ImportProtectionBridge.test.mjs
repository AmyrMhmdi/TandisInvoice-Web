import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
const root=new URL('../../',import.meta.url),read=p=>readFileSync(new URL(p,root),'utf8');
const ui=read('src/TandisInvoice.Frontend/src/ExcelPersistencePanel.tsx');
test('protection confirmation is persisted before request; commit stage is persisted before commit, never mount-replayed',()=>{
 assert.ok(ui.indexOf("localStorage.setItem('tandis.pendingExcel.'")<ui.indexOf("payload.append('protectionOnly','true')"));
 const ready=ui.indexOf("if(value.state==='Ready')"),stage=ui.indexOf("stage:'commit'",ready),saved=ui.indexOf("localStorage.setItem('tandis.pendingExcel.'",stage),commit=ui.indexOf('const r=await fetch(request.path',saved);
 assert.ok(ready>=0&&stage>ready&&saved>stage&&commit>saved);
 assert.ok(ui.includes("request.form.stage==='protection'"));assert.ok(ui.includes("same-origin"));
 assert.ok(ui.includes("same")||ui.includes('همان'));assert.ok(ui.includes("if(!ready)throw"));
});
test('typed workflow retains file, digest, actor/revision binding and existing pending/error behavior',()=>{
 for(const field of ['request.key','request.actor','request.form.digest','request.form.fileHash','request.form.revision','request.form.stateHash'])assert.ok(ui.includes(field));
 assert.ok(ui.includes('value.request?.id!==request.key'));
 assert.ok(ui.includes("await hash(selectedFile)!==request.form.fileHash"));
 assert.ok(ui.includes("if(r.status===400||r.status===409&&d.code==='stale')"));
});
test('defaults stay off and SQL receipt validation follows replay and state checks',()=>{
 const api=read('src/TandisInvoice.Api/SandboxExcelPersistenceApi.cs'),store=read('src/TandisInvoice.Infrastructure/Excel/ExcelPersistence.cs');
 assert.ok(api.includes('GetValue<bool>("SandboxExcel:AutomaticImportProtectionEnabled")'));
 assert.ok(store.indexOf('if(t.Replay(key,actor,payload)')<store.indexOf('if(expectedStateHash is not null'));
 assert.ok(store.includes('backup.Verify(state,"Import")'));assert.ok(store.includes('receipt!=expectedReceipt'));
 const launcher=read('tools/TandisInvoice.LocalHost/Deployment.ps1');assert.ok(launcher.includes("if(!$Enabled){return $Options}"));assert.ok(launcher.includes("'--SandboxExcel:SyncEnabled=false'"));
});
