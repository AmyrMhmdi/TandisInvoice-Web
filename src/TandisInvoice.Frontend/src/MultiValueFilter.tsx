import {useState} from 'react';
export function distinctFilterValues(values:readonly string[]){return [...new Set(values)];}
export function toggleFilterValue(values:readonly string[],selected:string[]|null,value:string,checked:boolean){
 const current=selected??distinctFilterValues(values);return checked?[...new Set([...current,value])]:current.filter(v=>v!==value);
}
export function selectAllFilterValues(values:readonly string[],checked:boolean){return checked?distinctFilterValues(values):[];}
export default function MultiValueFilter({label,choices,selected,onChange,caption=(v:string)=>v,showActions=true,onApply,onClear}:{label:string;choices:string[];selected:string[]|null;onChange:(values:string[]|null)=>void;caption?:(value:string)=>string;showActions?:boolean;onApply?:()=>void;onClear?:()=>void}){
 const [search,setSearch]=useState('');const values=distinctFilterValues(choices),visible=values.filter(v=>caption(v).toLocaleLowerCase('fa').includes(search.toLocaleLowerCase('fa')));
 const all=selected===null||values.length>0&&values.every(v=>selected.includes(v));
 return <fieldset className={'multi-value-filter'+(selected===null?'':' active')}><legend>{label}</legend>
  <input type="search" aria-label={'جستجو در '+label} value={search} onChange={e=>setSearch(e.target.value)}/>
  <label className="multi-select-all"><input type="checkbox" checked={all} ref={el=>{if(el)el.indeterminate=!all&&!!selected?.length;}} onChange={e=>onChange(selectAllFilterValues(values,e.target.checked))}/>انتخاب همه</label>
  <div className="multi-value-options">{visible.map(value=><label key={value}><input type="checkbox" checked={selected===null||selected.includes(value)} onChange={e=>onChange(toggleFilterValue(values,selected,value,e.target.checked))}/><span>{caption(value)||'(خالی)'}</span></label>)}{visible.length===0&&<small>مقداری یافت نشد.</small>}</div>
  {showActions&&<div className="customer-toolbar">{onApply&&<button type="button" onClick={onApply}>اعمال</button>}<button type="button" onClick={()=>{setSearch('');if(onClear)onClear();else onChange(null);}}>پاک کردن فیلتر</button></div>}
 </fieldset>;
}
