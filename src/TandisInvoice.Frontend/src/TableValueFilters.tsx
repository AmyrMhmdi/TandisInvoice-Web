import {useState} from 'react';
import MultiValueFilter from './MultiValueFilter';
export type ValueSelections=Record<string,string[]|null>;
export type ValueField={key:string;label:string;choices:string[];caption?:(value:string)=>string};
export function matchesValueSelections(row:Record<string,string>,filters:ValueSelections){return Object.entries(filters).every(([key,values])=>values===null||values.includes(row[key]??''));}
export default function TableValueFilters({fields,value,onApply,disabled=false}:{fields:ValueField[];value:ValueSelections;onApply:(value:ValueSelections)=>void;disabled?:boolean}){
 const [draft,setDraft]=useState(value);
 return <details className="table-value-filters" onToggle={e=>{if(e.newState==='open')setDraft(value);}}><summary>فیلتر ستون‌ها{Object.values(value).some(v=>v!==null)?' — فعال':''}</summary>
  <fieldset disabled={disabled}><div className="report-export-columns">{fields.map(field=><MultiValueFilter key={field.key} label={field.label} choices={field.choices} caption={field.caption} selected={draft[field.key]??null} showActions={false} onChange={values=>setDraft({...draft,[field.key]:values})}/>)}</div>
  <div className="customer-toolbar"><button type="button" onClick={e=>{onApply(draft);e.currentTarget.closest('details')?.removeAttribute('open');}}>اعمال</button><button type="button" onClick={e=>{setDraft({});onApply({});e.currentTarget.closest('details')?.removeAttribute('open');}}>پاک کردن فیلتر</button></div></fieldset>
 </details>;
}
