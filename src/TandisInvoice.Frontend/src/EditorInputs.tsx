import {useState} from 'react';
export function ungroupEntry(value:string){
 const normalized=value.replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)-(d>='۰'&&d<='۹'?0x06f0:0x0660)));
 return /^[0-9]{1,3}(?:[,٬][0-9]{3})+(?:[.٫/][0-9]*)?$/.test(normalized)?value.replace(/[,٬]/g,''):value;
}
export function formatEntry(value:string,quantity=false){
 const raw=ungroupEntry(value);
 if(quantity)return raw; // Quantities keep every decimal digit, without monetary grouping.
 const m=/^(-?)([0-9۰-۹٠-٩]+)([.٫/][0-9۰-۹٠-٩]*)?$/.exec(raw);
 if(!m)return value;
 return m[1]+m[2].replace(/([0-9۰-۹٠-٩])(?=(?:[0-9۰-۹٠-٩]{3})+$)/g,'$1٬')+(m[3]??'');
}
export function NumericEntry({value,onChange,quantity=false,...props}:{value:string;onChange:(value:string)=>void;quantity?:boolean;id:string;'aria-describedby'?:string}){
 const [focused,setFocused]=useState(false);
 return <input {...props} dir="ltr" inputMode={quantity?'decimal':'numeric'} value={focused?value:formatEntry(value,quantity)} onFocus={()=>setFocused(true)} onBlur={()=>setFocused(false)} onChange={e=>onChange(ungroupEntry(e.target.value))}/>;
}
export function SearchChoice({id,label,query,selectedLabel,options,disabled=false,onQuery,onPick}:{id:string;label:string;query:string;selectedLabel:string;options:{id:string;label:string}[];disabled?:boolean;onQuery:(q:string)=>void;onPick:(id:string)=>void}){
 const [open,setOpen]=useState(false),[index,setIndex]=useState(0);
 function pick(key:string){onPick(key);setOpen(false);setIndex(0);}
 return <div className="search-choice"><label htmlFor={id}>{label}</label>
  <input id={id} role="combobox" autoComplete="off" aria-expanded={open} aria-autocomplete="list" aria-controls={id+'-options'} aria-activedescendant={open&&options[index]?id+'-option-'+index:undefined} disabled={disabled}
   value={open?query:selectedLabel} onFocus={()=>{setOpen(true);setIndex(0);onQuery('');}} onBlur={()=>setOpen(false)}
   onChange={e=>{setOpen(true);setIndex(0);onQuery(e.target.value);}} onKeyDown={e=>{if(e.key==='Escape'){e.preventDefault();setOpen(false);}else if(e.key==='ArrowDown'){e.preventDefault();setOpen(true);setIndex(n=>Math.min(n+1,Math.max(0,options.length-1)));}else if(e.key==='ArrowUp'){e.preventDefault();setIndex(n=>Math.max(0,n-1));}else if(e.key==='Enter'){e.preventDefault();if(open&&options[index])pick(options[index].id);}}}/>
  {open&&<ul id={id+'-options'} role="listbox" aria-label={label}>{options.map((option,n)=><li id={id+'-option-'+n} role="option" aria-selected={n===index} key={option.id} onMouseDown={e=>e.preventDefault()}><button type="button" onClick={()=>pick(option.id)}>{option.label}</button></li>)}{options.length===0&&<li role="status">نتیجه‌ای پیدا نشد.</li>}</ul>}
 </div>;
}
