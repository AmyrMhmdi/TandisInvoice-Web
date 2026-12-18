import {readFileSync,existsSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('MultiValueFilter.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const cache=new Map();
export async function frontendModule(name){
 if(cache.has(name))return cache.get(name);
 const path=new URL(name,base),out=await transformWithOxc(readFileSync(path,'utf8'),name),links=new Map();
 for(const match of out.code.matchAll(/from\s*(['"])([^'"]+)\1/g)){
  const dep=match[2];if(links.has(dep))continue;
  if(dep.startsWith('.')){const found=['.tsx','.ts','.mjs','.js'].map(ext=>new URL(dep+ext,path)).find(p=>existsSync(p));if(!found)throw Error('Missing test dependency '+dep);links.set(dep,await frontendModule(found.href.slice(base.href.length)));}
  else links.set(dep,pathToFileURL(require.resolve(dep)).href);
 }
 const url='data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(links.get(d)))).toString('base64');cache.set(name,url);return url;
}
