namespace TandisInvoice.Infrastructure;

public sealed class ApplicationPaths
{
    internal bool IsProduction { get; private init; }
    public string RootDirectory { get; }
    public string? PortableRoot {get;}
    public string? PortableDatabaseId {get;}
    public string DataDirectory => Path.Combine(RootDirectory, "Data");
    public string BackupDirectory => Path.Combine(RootDirectory, "Backups");
    public string RestoreDirectory => Path.Combine(RootDirectory, "RestoreTests");
    public string DatabasePath => Path.Combine(DataDirectory, "company.db");

    // An explicit root lets tests use isolated temporary directories.
    public ApplicationPaths(string? rootDirectory = null,string? portableRoot=null,string? portableDatabaseId=null)
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (rootDirectory is null && string.IsNullOrWhiteSpace(localData))
            throw new InvalidOperationException("The per-user application data directory is unavailable.");
        IsProduction = rootDirectory is null;
        RootDirectory = rootDirectory is null
            ? ProductionStorage.ResolveRoot(localData, AppContext.BaseDirectory)
            : Path.GetFullPath(rootDirectory);
        if(portableRoot is not null)
        {
            PortableRoot=Path.GetFullPath(portableRoot); PortableDatabaseId=portableDatabaseId;
            PortablePaths.ValidateMarker(PortableRoot,portableDatabaseId ?? "");
            var relative=PortablePaths.Relative(PortableRoot,RootDirectory);
            if(!relative.StartsWith("TestOutput/",StringComparison.Ordinal)) throw new InvalidOperationException("Portable Pilot data must remain in package TestOutput.");
        }
    }

    // Same production policy with synthetic OS/install locations for isolated tests.
    public static ApplicationPaths ForProduction(string localData, string applicationDirectory) =>
        new(ProductionStorage.ResolveRoot(localData, applicationDirectory)) { IsProduction = true };

    public void EnsureDirectories()
    {
        DeploymentPolicy.RequireLocal(RootDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(BackupDirectory);
    }
}
