using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TandisInvoice.Infrastructure.Excel;

// Failure-only, once per known web-export kind/process. No payloads or raw messages.
internal static class ExcelExportDiagnostics
{
    private sealed class Context(string kind,string? trace){public string Kind=kind,Operation="",Resource="";public string? Trace=trace,LocalData,TempRoot;}
    private sealed class Scope(Context? previous):IDisposable{public void Dispose()=>Current.Value=previous;}
    private static readonly AsyncLocal<Context?> Current=new();
    private static readonly ConcurrentDictionary<string,byte> Reported=new(StringComparer.Ordinal);
    public static IDisposable Begin(string? kind,string? trace=null)
    {
        var old=Current.Value;
        Current.Value=kind is "summary" or "tax" or "tax-details" or "unified-summary"?(old?.Kind==kind?old:new(kind,trace)):null;
        return new Scope(old);
    }
    public static void Operation(string operation,string resource){if(Current.Value is {} c){c.Operation=operation;c.Resource=resource;}}
    public static void Paths(string? localData,string? tempRoot){if(Current.Value is {} c){c.LocalData=localData;c.TempRoot=tempRoot;}}
    private static string LocalPath(string? path)
    {
        try{return path==""?"<empty>":path is not null&&path.Length<=1024&&Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\",StringComparison.Ordinal)&&!path.Any(char.IsControl)?Path.GetFullPath(path):"<not-local-or-unavailable>";}
        catch{return "<unavailable>";}
    }
    private static string Temp(){try{return LocalPath(Path.GetTempPath());}catch{return "<unavailable>";}}
    private static string ExceptionPath(Exception error)
    {
        // Extract only a quoted absolute local path, never the full/localized message.
        if(error is not (IOException or UnauthorizedAccessException))return "<not-filesystem-exception>";
        var match=Regex.Match(error.Message,@"'(?<path>[A-Za-z]:\\[^'\r\n]+)'");
        return match.Success?LocalPath(match.Groups["path"].Value):"<not-reported-by-exception>";
    }
    private static string Reason(Exception error)=>error.Message switch{
        "پوشهٔ موقت خصوصی حساب برنامه در دسترس نیست؛ هیچ مجوزی تغییر نکرد."=>"account-localdata-empty-or-nonlocal",
        "پوشهٔ موقت حساب برنامه موجود نیست؛ مسیر دیگری جایگزین نشد."=>"account-temp-not-visible-or-missing",
        "مسیر موقت تغییرمسیر داده‌شده پذیرفته نیست."=>"reparse-ancestor-rejected",
        "Temporary export path already exists."=>"temporary-name-collision",
        _=>"<message-omitted>"};
    private static object ExceptionInfo(Exception error,int depth=0)
    {
        var frames=(new StackTrace(error,true).GetFrames()??[]).Take(12).Select(frame=>new{
            method=frame.GetMethod()?.DeclaringType?.FullName+"."+frame.GetMethod()?.Name,
            file=Path.GetFileName(frame.GetFileName()),line=frame.GetFileLineNumber(),ilOffset=frame.GetILOffset()}).ToArray();
        var inner=error is AggregateException aggregate?aggregate.InnerExceptions.Take(2):error.InnerException is {} child?new[]{child}:Array.Empty<Exception>();
        return new{type=error.GetType().FullName,hresult=$"0x{error.HResult:X8}",reason=Reason(error),exceptionLocalPath=ExceptionPath(error),stack=frames,
            inner=depth<5?inner.Select(e=>ExceptionInfo(e,depth+1)).ToArray():Array.Empty<object>(),innerTruncated=depth>=5&&inner.Any()};
    }
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool OpenProcessToken(IntPtr process,uint access,out SafeAccessTokenHandle token);
    public static void Denied(UnauthorizedAccessException error)=>Failure(error,"workbook_creation");
    public static void Failure(Exception error,string apiStage="workbook_creation")
    {
        if(error is TandisInvoice.Core.DataValidationException)return; // expected input validation must not consume the one diagnostic
        var c=Current.Value;if(c is null||!Reported.TryAdd(c.Kind,0))return;
        try
        {
            var effective="<unavailable>";var sid="<unavailable>";var processAccount="<unavailable>";var level="<unavailable>";
            if(OperatingSystem.IsWindows())
            {
                try{using var identity=WindowsIdentity.GetCurrent();effective=identity.Name;sid=identity.User?.Value??"";level=identity.ImpersonationLevel.ToString();}catch{/* Record unavailable identity without hiding the filesystem evidence. */}
                try{using var process=Process.GetCurrentProcess();
                    if(OpenProcessToken(process.Handle,8,out var token))using(token)using(var owner=new WindowsIdentity(token.DangerousGetHandle()))processAccount=owner.Name;}catch{/* Do not infer process identity from the effective token. */}
            }
            Console.Error.WriteLine("TANDIS_EXCEL_IO_ONCE "+JsonSerializer.Serialize(new{
                at=DateTimeOffset.UtcNow,kind=c.Kind,apiStage,traceId=c.Trace,operation=c.Operation.Length==0?apiStage:c.Operation,
                operationTarget=LocalPath(c.Resource),resolvedLocalApplicationData=LocalPath(c.LocalData),resolvedExportTemp=LocalPath(c.TempRoot),exceptionLocalPath=ExceptionPath(error),
                pid=Environment.ProcessId,processImage=LocalPath(Environment.ProcessPath),processAccount,effectiveAccount=effective,effectiveSid=sid,impersonationLevel=level,
                dotnetTemp=Temp(),envTemp=LocalPath(Environment.GetEnvironmentVariable("TEMP")),envTmp=LocalPath(Environment.GetEnvironmentVariable("TMP")),
                activity=Activity.Current?.TraceId.ToString(),exception=error.GetType().Name,hresult=$"0x{error.HResult:X8}",exceptionChain=ExceptionInfo(error)}));
        }
        catch{/* Diagnostics must never replace the original failure. */}
    }
    public static void DeleteStaged(string path)
    {
        if(!File.Exists(path))return;Operation("delete-staged-workbook",path);
        try{File.Delete(path);}catch(Exception e){Failure(e);throw;}
    }
}
