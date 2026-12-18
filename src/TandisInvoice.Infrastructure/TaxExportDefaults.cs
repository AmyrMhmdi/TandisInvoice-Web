using System.Text.Json;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// Non-financial, environment-local export preference; never writes company.db or invoice snapshots.
public sealed class TaxExportDefaults(ApplicationPaths paths) : ITaxExportDefaults
{
    private string FileName=>Path.Combine(paths.RootDirectory,"TaxExportDefaults.json");
    public string Read()
    {
        if(!File.Exists(FileName))return TaxSystemExport.ProvisionalDefaultIdentifier;
        try {return TaxSystemExport.Identifier(JsonSerializer.Deserialize<string>(File.ReadAllText(FileName)) ?? "");}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException)
        {throw new DataValidationException("تنظیم شناسه پیش‌فرض خوانده نشد؛ مسیر و دسترسی فایل تنظیمات را بررسی کنید.");}
    }
    public void Save(string identifier)
    {
        var value=TaxSystemExport.Identifier(identifier);
        var temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {Directory.CreateDirectory(paths.RootDirectory);File.WriteAllText(temp,JsonSerializer.Serialize(value));File.Move(temp,FileName,true);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {throw new DataValidationException("شناسه پیش‌فرض ذخیره نشد؛ مسیر و دسترسی تنظیمات را بررسی کنید.");}
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
