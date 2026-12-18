using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.Infrastructure;

public static class DeploymentPolicy
{
    public static void RequireLocal(string root)
    {
        var full=Path.GetFullPath(root);
        if(full.StartsWith(@"\\",StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(full)!).DriveType==DriveType.Network)
            throw new DataValidationException("پایگاه دادهٔ زنده باید روی دیسک محلی رایانهٔ مرکزی باشد؛ مسیر اشتراکی شبکه مجاز نیست.");
        ExcelPilotFiles.CheckPath(full);
    }
    internal static bool IsRestricted(SqliteConnection connection,ApplicationPaths paths)
    {
        using var check=connection.CreateCommand(); check.CommandText="SELECT count(*) FROM sqlite_master WHERE name='DeploymentState'";
        if(Convert.ToInt64(check.ExecuteScalar())==0) return File.Exists(Path.Combine(paths.RootDirectory,"RecoveryReview.json"));
        check.CommandText="SELECT Mode,HostName,DataRoot,DatabaseId FROM DeploymentState WHERE Id=1";
        using var reader=check.ExecuteReader();
        if(!reader.Read()) return true;
        if(paths.PortableRoot is not null) return reader.GetString(0)!="Pilot" || reader.GetString(1)!="PORTABLE-PILOT" || reader.GetString(2)!=PortablePaths.Store(paths,paths.RootDirectory) || reader.GetString(3)!=paths.PortableDatabaseId;
        return reader.GetString(0)=="RestoreReview" || !string.Equals(reader.GetString(1),Environment.MachineName,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(reader.GetString(2),paths.RootDirectory,StringComparison.OrdinalIgnoreCase);
    }
    public static bool IsRestricted(SqliteConnectionFactory factory)
    {using var connection=factory.OpenConnection(); return IsRestricted(connection,factory.Paths);}
    public static bool IsUnconfigured(SqliteConnectionFactory factory)
    {
        using var connection=factory.OpenConnection(); using var command=connection.CreateCommand();
        command.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
        return (string?)command.ExecuteScalar()=="Unconfigured";
    }
    internal static void EnsureWritable(SqliteConnection connection,ApplicationPaths paths)
    {
        if(IsRestricted(connection,paths)) throw new DataValidationException("این محیط بازیابی یا کپی جابه‌جاشده فقط برای مشاهده است؛ صدور و تغییر اطلاعات مجاز نیست. از رایانه و پایگاه دادهٔ اصلی استفاده کنید.");
    }
    internal static void EnsureWritable(SqliteConnectionFactory factory)
    {using var connection=factory.OpenConnection(); EnsureWritable(connection,factory.Paths);}
    internal static void EnsureIssuingAuthorized(SqliteConnectionFactory factory)
    {
        using var connection=factory.OpenConnection(); EnsureWritable(connection,factory.Paths);
        using var command=connection.CreateCommand(); command.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
        if((string?)command.ExecuteScalar() is not ("Active" or "Pilot")) throw new DataValidationException("این نصب جدید مجوز صدور تولیدی ندارد. فقط پایگاه دادهٔ اصلی روی رایانهٔ مرکزی باید شماره صادر کند؛ برای استقرار با پشتیبانی هماهنگ کنید.");
    }
    internal static void Migrate(SqliteConnection connection,SqliteTransaction transaction,ApplicationPaths paths,string mode)
    {
        if(paths.PortableRoot is not null && mode!="Pilot") throw new DataValidationException("بستهٔ قابل حمل فقط برای DEMO آزمایشی مجاز است.");
        using var command=connection.CreateCommand(); command.Transaction=transaction;
        command.CommandText="""
            CREATE TABLE DeploymentState(Id INTEGER PRIMARY KEY CHECK(Id=1),DatabaseId TEXT NOT NULL,HostName TEXT NOT NULL,DataRoot TEXT NOT NULL,Mode TEXT NOT NULL CHECK(Mode IN ('Active','Pilot','Unconfigured','RestoreReview'))) STRICT;
            CREATE TABLE BackupPreferences(Id INTEGER PRIMARY KEY CHECK(Id=1),Destination TEXT NOT NULL,KeepLast INTEGER NOT NULL CHECK(KeepLast BETWEEN 2 AND 365),Automatic INTEGER NOT NULL CHECK(Automatic IN (0,1)),IntervalHours INTEGER NOT NULL CHECK(IntervalHours BETWEEN 1 AND 168)) STRICT;
            """;
        command.ExecuteNonQuery();
        command.CommandText="INSERT INTO DeploymentState VALUES(1,$id,$host,$root,$mode)";
        command.Parameters.AddWithValue("$mode",mode); command.Parameters.AddWithValue("$id",paths.PortableDatabaseId ?? Guid.NewGuid().ToString("N")); command.Parameters.AddWithValue("$host",paths.PortableRoot is null ? Environment.MachineName : "PORTABLE-PILOT"); command.Parameters.AddWithValue("$root",PortablePaths.Store(paths,paths.RootDirectory)); command.ExecuteNonQuery();
    }
}
