using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed record DemoBinding(int Format,string DatabaseRoot,string WorkbookPath,string DatabaseId)
{
    [JsonIgnore] public string? PortableRoot {get;init;}
    [JsonIgnore] public ApplicationPaths Paths=>new(DatabaseRoot,PortableRoot,PortableRoot is null ? null : DatabaseId);
}

// A packaged demo is pinned to an existing Pilot database. It never creates a DB
// or falls back to the ordinary LocalAppData installation when binding is broken.
public static class DemoEnvironment
{
    public const string BindingFileName="TandisInvoice.demo.json";
    public static DemoBinding Open(string configurationPath,ExcelPilotFiles files)
    {
        try
        {
            ExcelPilotFiles.CheckPath(configurationPath);
            if(new FileInfo(configurationPath).Length>16384) throw new InvalidDataException();
            var binding=JsonSerializer.Deserialize<DemoBinding>(File.ReadAllText(configurationPath)) ?? throw new InvalidDataException();
            if(binding.Format is not (1 or 2) || !Guid.TryParseExact(binding.DatabaseId,"N",out _)) throw new InvalidDataException();
            if(binding.Format==2)
            {
                var packageRoot=Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(configurationPath)))!;
                PortablePaths.ValidateMarker(packageRoot,binding.DatabaseId);
                if(!string.Equals(Path.Combine(packageRoot,"TestOutput"),files.OutputDirectory,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                binding=binding with {DatabaseRoot=PortablePaths.Resolve(packageRoot,binding.DatabaseRoot),WorkbookPath=PortablePaths.Resolve(packageRoot,binding.WorkbookPath),PortableRoot=packageRoot};
            }
            var paths=binding.Paths; files.ValidatePilotDatabaseRoot(paths.RootDirectory);
            var workbook=files.WorkingPath(binding.WorkbookPath);
            using var connection=new SqliteConnectionFactory(paths).OpenConnection();
            using var query=connection.CreateCommand(); query.CommandText="SELECT DatabaseId,Mode FROM DeploymentState WHERE Id=1";
            using(var reader=query.ExecuteReader())
                if(!reader.Read() || reader.GetString(0)!=binding.DatabaseId || reader.GetString(1)!="Pilot" || DeploymentPolicy.IsRestricted(connection,paths)) throw new InvalidDataException();
            var configured=ExcelSyncRepository.Connection(connection);
            if(configured is null || !string.Equals(configured.Path,workbook,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            return binding;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {throw new DataValidationException("محیط DEMO معتبر نیست؛ پایگاه داده یا اتصال Excel نمایشی جابه‌جا، حذف یا تغییر کرده است. برنامه برای حفاظت از داده‌ها بسته می‌شود و به پایگاه دادهٔ عادی متصل نخواهد شد.");}
    }
    public static void Write(string configurationPath,SqliteConnectionFactory factory,ExcelPilotFiles files)
    {
        var root=files.ValidatePilotDatabaseRoot(factory.Paths.RootDirectory);
        using var connection=factory.OpenConnection(); using var query=connection.CreateCommand(); query.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1 AND Mode='Pilot'";
        var id=(string?)query.ExecuteScalar() ?? throw new DataValidationException("تنها پایگاه دادهٔ Pilot برای DEMO مجاز است.");
        var workbook=ExcelSyncRepository.Connection(connection)?.Path ?? throw new DataValidationException("اتصال Excel نمایشی لازم است.");
        ExcelPilotFiles.CheckPath(configurationPath);
        using(var stream=new FileStream(configurationPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            var binding=factory.Paths.PortableRoot is { } package ? new DemoBinding(2,PortablePaths.Relative(package,root),PortablePaths.Relative(package,files.WorkingPath(workbook)),id) : new DemoBinding(1,root,files.WorkingPath(workbook),id);
            JsonSerializer.Serialize(stream,binding,new JsonSerializerOptions {WriteIndented=true}); stream.Flush(true);
        }
        _=Open(configurationPath,files);
    }
}
