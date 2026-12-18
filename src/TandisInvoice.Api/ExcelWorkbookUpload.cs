using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.IO;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Api;

// Called only after the existing Windows authorization, origin and operation gates.
internal static class ExcelWorkbookUpload
{
    internal sealed record Upload(ExcelImportFile File,string Name,IFormCollection Form);
    internal static async Task<Upload> ReadAsync(HttpContext c,Func<CancellationToken,Task<ExcelImportFile>>? create=null)
    {
        if(!c.Request.HasFormContentType||!MediaTypeHeaderValue.TryParse(c.Request.ContentType,out var type)||!type.MediaType.Equals("multipart/form-data",StringComparison.OrdinalIgnoreCase))
            throw new DataValidationException("یک فایل xlsx انتخاب کنید.");
        var boundary=HeaderUtilities.RemoveQuotes(type.Boundary).Value;
        if(string.IsNullOrEmpty(boundary)||boundary.Length>128)throw new DataValidationException("ساختار بارگذاری Excel معتبر نیست.");
        ExcelImportFile? staged=null;var stage="admission";
        try
        {
            staged=await (create??ExcelImportFile.CreateAsync)(c.RequestAborted);stage="upload";
            const int fieldBudget=65536;
            var maximum=checked(staged.MaximumUploadBytes+fieldBudget);
            if(c.Request.ContentLength is {} length&&(length<1||length>maximum))throw new DataValidationException("فضای کافی برای این بارگذاری Excel موجود نیست.");
            var limit=c.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if(limit is null||limit.IsReadOnly)throw new InvalidOperationException("Authenticated Excel upload request limit unavailable.");
            limit.MaxRequestBodySize=c.Request.ContentLength??maximum;
            var reader=new MultipartReader(boundary,c.Request.Body){BodyLengthLimit=staged.MaximumUploadBytes};
            var fields=new Dictionary<string,StringValues>(StringComparer.OrdinalIgnoreCase);string? name=null;long fieldBytes=0;var parts=0;
            MultipartSection? section;
            while((section=await reader.ReadNextSectionAsync(c.RequestAborted)) is not null)
            {
                if(++parts>new FormOptions().ValueCountLimit||!ContentDispositionHeaderValue.TryParse(section.ContentDisposition,out var disposition)||!disposition.DispositionType.Equals("form-data",StringComparison.OrdinalIgnoreCase))throw new DataValidationException("ساختار بارگذاری Excel معتبر نیست.");
                var key=HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if(string.IsNullOrEmpty(key)||key.Length>new FormOptions().KeyLengthLimit)throw new DataValidationException("مشخصات بارگذاری Excel معتبر نیست.");
                if(disposition.FileName.HasValue||disposition.FileNameStar.HasValue)
                {
                    if(name is not null)throw new DataValidationException("دقیقاً یک فایل xlsx انتخاب کنید.");
                    name=Path.GetFileName(HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue?disposition.FileNameStar:disposition.FileName).Value??"");
                    if(name.Length==0||!name.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase))throw new DataValidationException("یک فایل xlsx انتخاب کنید.");
                    long? expected=null;
                    if(section.Headers?.TryGetValue(HeaderNames.ContentLength,out var declared)==true)
                    {
                        if(!long.TryParse(declared,NumberStyles.None,CultureInfo.InvariantCulture,out var size)||size<1)throw new DataValidationException("اندازهٔ فایل معتبر نیست.");
                        expected=size;
                    }
                    await staged.ReceiveAsync(section.Body,expected);
                }
                else
                {
                    using var value=new MemoryStream();var buffer=new byte[4096];int n;
                    while((n=await section.Body.ReadAsync(buffer,c.RequestAborted))>0)
                    {
                        fieldBytes=checked(fieldBytes+n);if(fieldBytes>fieldBudget)throw new DataValidationException("مشخصات بارگذاری Excel بیش از ظرفیت است.");
                        value.Write(buffer,0,n);
                    }
                    var text=System.Text.Encoding.UTF8.GetString(value.GetBuffer(),0,checked((int)value.Length));
                    fields[key]=StringValues.Concat(fields.GetValueOrDefault(key),text);
                }
            }
            if(name is null)throw new DataValidationException("یک فایل xlsx انتخاب کنید.");
            c.RequestAborted.ThrowIfCancellationRequested();
            // Retain admission and private input through response serialization as well as parsing/import.
            c.Response.RegisterForDispose(staged);
            return new(staged,name,new FormCollection(fields));
        }
        catch(Exception error)
        {
            Diagnose(c,stage,error);
            try{staged?.Dispose();}catch(Exception cleanup){Diagnose(c,"cleanup",cleanup);}
            throw;
        }
    }
    private static void Diagnose(HttpContext c,string stage,Exception error)
    {
        // Never log exception messages/objects, paths, filenames, hashes or workbook data.
        try{c.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger("TandisInvoice.ExcelUpload").LogWarning(
            "Excel upload failed: Stage={Stage} Type={Type} HResult={HResult} TraceId={TraceId}",stage,error.GetType().FullName,error.HResult,c.TraceIdentifier);}
        catch { /* Diagnostics cannot replace the original failure. */ }
    }
}
