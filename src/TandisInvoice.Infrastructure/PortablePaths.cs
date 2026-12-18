using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed record PortableMarker(int Format,string DatabaseId);

// Only newly provisioned, explicitly marked Pilot packages use this scope.
// Legacy/production databases keep their original absolute paths and host binding.
public static class PortablePaths
{
    public const string MarkerFile="PortableDemo.json";
    private const string Prefix="portable:";
    private static readonly ConditionalWeakTable<SqliteConnection,ApplicationPaths> Contexts=new();
    internal static void Register(SqliteConnection connection,ApplicationPaths paths)
    {if(paths.PortableRoot is not null) Contexts.AddOrUpdate(connection,paths);}
    public static void ValidateMarker(string root,string id)
    {
        DeploymentPolicy.RequireLocal(root); var markerPath=Path.Combine(root,MarkerFile);
        if(!Guid.TryParseExact(id,"N",out _) || new FileInfo(markerPath).Length>4096) throw new DataValidationException("شناسهٔ DEMO قابل حمل معتبر نیست.");
        var marker=JsonSerializer.Deserialize<PortableMarker>(File.ReadAllText(markerPath));
        if(marker is not {Format:1} || marker.DatabaseId!=id) throw new DataValidationException("بستهٔ DEMO قابل حمل با پایگاه داده مطابقت ندارد.");
    }
    public static string Relative(string root,string path)
    {
        var full=Path.GetFullPath(path); var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) throw new DataValidationException("مسیر DEMO باید داخل همین بسته بماند.");
        ExcelPilotFiles.CheckPath(full); return Path.GetRelativePath(root,full).Replace('\\','/');
    }
    public static string Resolve(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\\') || relative.Split('/').Any(s=>s is "" or "." or "..")) throw new DataValidationException("مسیر نسبی DEMO معتبر نیست.");
        var path=Path.GetFullPath(Path.Combine(root,relative)); _=Relative(root,path); return path;
    }
    internal static string Store(ApplicationPaths paths,string path)=>paths.PortableRoot is { } root ? Prefix+Relative(root,path) : path;
    internal static string Store(SqliteConnection connection,string path)=>Contexts.TryGetValue(connection,out var paths) ? Store(paths,path) : path;
    internal static string Load(SqliteConnection connection,string path)
    {
        if(!path.StartsWith(Prefix,StringComparison.Ordinal)) return path;
        // Read-only restore reviews deliberately retain the original journal unchanged.
        return Contexts.TryGetValue(connection,out var paths) ? Resolve(paths.PortableRoot!,path[Prefix.Length..]) : path;
    }
}
