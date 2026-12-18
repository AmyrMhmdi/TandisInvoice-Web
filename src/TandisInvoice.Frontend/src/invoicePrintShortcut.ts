// The browser's ordinary page print must not bypass invoice preview/verification.
export function bindInvoicePrintShortcut(target:Pick<Window,'addEventListener'|'removeEventListener'>,open:()=>void,enabled:()=>boolean=()=>true){
 const handler=(event:Event)=>{
  const key=event as KeyboardEvent;
  if(!enabled()||key.defaultPrevented||key.altKey||!(key.ctrlKey||key.metaKey)||(key.code!=='KeyP'&&key.key.toLowerCase()!=='p'))return;
  key.preventDefault();open();
 };
 target.addEventListener('keydown',handler);
 return()=>target.removeEventListener('keydown',handler);
}
