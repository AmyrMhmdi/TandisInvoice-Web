export type CompanyForm = {
  companyName: string; economicNumber: string; nationalIdentifier: string; postalCode: string;
  province: string; city: string; phone: string; address: string; taxPercentage: string;
};
export const companyFields: { key: keyof CompanyForm; label: string; digits?: boolean; multiline?: boolean }[] = [
  { key: 'companyName', label: 'نام شرکت *' },
  { key: 'economicNumber', label: 'شمارهٔ اقتصادی', digits: true },
  { key: 'nationalIdentifier', label: 'شناسهٔ ملی', digits: true },
  { key: 'postalCode', label: 'کد پستی', digits: true },
  { key: 'province', label: 'استان' }, { key: 'city', label: 'شهر' },
  { key: 'phone', label: 'تلفن', digits: true },
  { key: 'address', label: 'نشانی', multiline: true },
  { key: 'taxPercentage', label: 'مالیات پیش‌فرض (درصد، ۰ تا ۱۰۰)', digits: true },
];
export function CompanyFields({value,readOnly,disabled=false,errors={},prefix='company',onChange}:{
  value:CompanyForm;readOnly:boolean;disabled?:boolean;errors?:Partial<Record<keyof CompanyForm,string>>;
  prefix?:string;onChange:(value:CompanyForm)=>void;
}) {
  return <fieldset className="customer-form-grid settings-fields" disabled={disabled}>
    <legend className="sr-only">اطلاعات شرکت و مالیات</legend>
    {companyFields.map(field=>{
      const id=`${prefix}-${field.key}`,error=errors[field.key];
      return <div key={field.key} className={field.multiline?'wide-field':undefined}>
        <label htmlFor={id}>{field.label}</label>
        {field.multiline?<textarea id={id} rows={3} value={value[field.key]} readOnly={readOnly}
          aria-invalid={!!error} aria-describedby={error?`${id}-error`:undefined}
          onChange={e=>{if(!readOnly)onChange({...value,[field.key]:e.target.value});}}/>:
          <input id={id} value={value[field.key]} readOnly={readOnly} required={field.key==='companyName'||field.key==='taxPercentage'}
            dir={field.digits?'ltr':'rtl'} inputMode={field.key==='taxPercentage'?'decimal':field.digits?'numeric':'text'}
            aria-invalid={!!error} aria-describedby={error?`${id}-error`:undefined}
            onChange={e=>{if(!readOnly)onChange({...value,[field.key]:e.target.value});}}/>}
        {error&&<p id={`${id}-error`} className="field-error">{error}</p>}
      </div>;
    })}
  </fieldset>;
}
