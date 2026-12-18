using System.ComponentModel;
using System.Data.Common;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
namespace TandisInvoice.Infrastructure.Backup;
internal static class RestoreCapacity
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern bool GetVolumePathNameW(string file,StringBuilder volume,uint length);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern bool GetDiskFreeSpaceExW(string directory,out ulong available,out ulong total,out ulong free);
    internal static string Volume(string path)
    {
        var existing=Path.GetFullPath(path);
        if(!OperatingSystem.IsWindows())return Path.GetPathRoot(existing)??throw new InvalidDataException("Local volume required.");
        if(existing.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidDataException("Local volume required.");
        while(true)
        {
            try{_ = File.GetAttributes(existing);break;}
            catch(FileNotFoundException){existing=Path.GetDirectoryName(existing)??throw new InvalidDataException("Volume path missing.");}
            catch(DirectoryNotFoundException){existing=Path.GetDirectoryName(existing)??throw new InvalidDataException("Volume path missing.");}
        }
        var buffer=new StringBuilder(32768);
        if(!GetVolumePathNameW(existing,buffer,(uint)buffer.Capacity))throw new Win32Exception(Marshal.GetLastWin32Error());
        return buffer.ToString();
    }
    internal static long Available(string path)
    {
        var volume=Volume(path);
        if(!OperatingSystem.IsWindows())return new DriveInfo(volume).AvailableFreeSpace;
        if(!GetDiskFreeSpaceExW(volume,out var available,out _,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
        return checked((long)available);
    }
    // Reserve additional space only: already retained backups/databases are reflected in free space.
    internal static void RequireSpace(IEnumerable<(string Path,long Bytes)> allocations)=>RequireSpace(allocations,Volume,Available);
    internal static void RequireSpace(IEnumerable<(string Path,long Bytes)> allocations,Func<string,string> volume,Func<string,long> available)
    {
        var budgets=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var (path,bytes) in allocations)
        {
            if(bytes<0)throw new InvalidDataException("Negative allocation.");
            var root=volume(path);budgets[root]=checked(budgets.GetValueOrDefault(root)+bytes);
        }
        foreach(var (root,bytes) in budgets)
        {
            // Fixed headroom is a reserve, never a maximum accepted upload size.
            var required=checked(bytes+Math.Max(64L*1024*1024,bytes/10));
            if(available(root)<required)throw new RestoreFileValidationException("Capacity");
        }
    }
}
public sealed partial class SqlSandboxBackup
{
    private sealed record RecoveryFile(string Path,long Bytes,bool Data);
    private static List<RecoveryFile> RecoveryFiles(DbConnection connection)
    {
        var files=new List<RecoveryFile>();
        using var q=Command(connection,"SELECT physical_name,CONVERT(bigint,size)*8192,type FROM sys.database_files;");
        using var r=q.ExecuteReader();
        while(r.Read())
        {
            var bytes=Convert.ToInt64(r.GetValue(1),CultureInfo.InvariantCulture);
            Require(bytes>0,"Invalid SQL allocation.");files.Add(new(r.GetString(0),bytes,Convert.ToInt32(r.GetValue(2),CultureInfo.InvariantCulture)==0));
        }
        Require(files.Count>0,"SQL allocation unavailable.");return files;
    }
    private static long RecoveryAllocation(IEnumerable<RecoveryFile> files)
    {long total=0;foreach(var file in files)total=checked(total+file.Bytes);return total;}
    private static List<(string Path,long Bytes)> RecoveryWorkspace(DbConnection connection,IReadOnlyList<RecoveryFile> files)
    {
        // Bound CHECKDB sparse-snapshot growth by allocated data files, and conservatively
        // reserve twice the entire allocated database for tempdb growth on each possible tempdb volume.
        var budget=files.Where(f=>f.Data).Select(f=>(f.Path,f.Bytes)).ToList();
        var temporary=checked(RecoveryAllocation(files)*2);var volumes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var q=Command(connection,"SELECT physical_name FROM sys.master_files WHERE database_id=2;");
        using var r=q.ExecuteReader();
        while(r.Read()){var path=r.GetString(0);if(volumes.Add(RestoreCapacity.Volume(path)))budget.Add((path,temporary));}
        Require(volumes.Count>0,"Tempdb allocation unavailable.");return budget;
    }
    private static void RequireRecoveryWorkspace(DbConnection connection)
    {RestoreCapacity.RequireSpace(RecoveryWorkspace(connection,RecoveryFiles(connection)));}
    private static void RequireRecoveryWorkspace(DbConnection connection,IReadOnlyList<(string Path,long Bytes)> restoreFiles,IReadOnlyList<(string Path,long Bytes)> extra)
    {
        var files=restoreFiles.Select(f=>new RecoveryFile(f.Path,f.Bytes,!f.Path.EndsWith(".ldf",StringComparison.OrdinalIgnoreCase))).ToArray();
        var budget=RecoveryWorkspace(connection,files);budget.AddRange(restoreFiles);budget.AddRange(extra);RestoreCapacity.RequireSpace(budget);
    }
}
