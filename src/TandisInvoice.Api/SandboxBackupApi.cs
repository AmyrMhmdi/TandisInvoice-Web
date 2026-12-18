using System.Data.Common;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Api;

public static class SandboxBackupApi
{
    public static void MapSandboxBackup(this WebApplication app)
    {app.MapGet("/api/sandbox/backup/status",Read);app.MapManualBackup();app.MapRestoreFileValidation();}
    public static async Task<IResult> Read(HttpContext c,IAuthorizationService auth,IConfiguration config,IExcelPersistence store)
    {
        if(c.User.Identity?.IsAuthenticated!=true||!(await auth.AuthorizeAsync(c.User,null,SandboxDraftApi.Policy)).Succeeded)return Results.StatusCode(403);
        c.Response.Headers.CacheControl="no-store";
        var root=config["SandboxExcel:ProofRoot"]??"";
        if(root.Length==0)return Results.Ok(new{configured=false,operatorRequired=true,verified=false,message="مسیر رسید محافظت‌شده هنوز تنظیم نشده است؛ backup/restore باید با اپراتور مجاز و تأیید جداگانه انجام شود."});
        try
        {
            var checks=store.Atomic(t=>
            {
                var state=t.Read(true);
                return new[]{"Import","Sync"}.Select(purpose=>
                {
                    try{var receipt=new ProtectedExcelBackup(root,true).Verify(state,purpose);return new{purpose,verified=true,message="رسید واقعی با وضعیت فعلی و هش فایل‌ها تطابق دارد.",receiptId=receipt.ReceiptId.ToString()};}
                    catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException){return new{purpose,verified=false,message="رسید محافظت‌شدهٔ همین وضعیت تأیید نشد؛ عملیات حساس غیرفعال بماند.",receiptId=""};}
                }).ToArray();
            });
            return Results.Ok(new{configured=true,operatorRequired=true,checks,message="این بررسی هیچ قابلیت حساسی را فعال نمی‌کند؛ اصلاح هم‌شماره رسید تازهٔ همان فاکتور و قفل خروجی مستقل لازم دارد."});
        }
        catch(Exception e)when(e is InvalidOperationException or DbException or IOException or UnauthorizedAccessException or JsonException)
        {return Results.Json(new{verified=false,error="وضعیت یا رسید SQL قابل تأیید نیست؛ مجوز، مسیر و شواهد اپراتور بررسی شوند."},statusCode:503);}
    }
}
