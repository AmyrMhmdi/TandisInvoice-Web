namespace TandisInvoice.Core;

public sealed record BackupOptions(string Destination, int KeepLast = 14, bool Automatic = false, int IntervalHours = 24);
public sealed record BackupResult(string Directory, string CreatedAt, int FileCount, string DatabaseId);
public sealed record RestoreResult(string RootDirectory, string Report);
public interface IBackupRecovery
{
    BackupOptions Options();
    void SaveOptions(BackupOptions options);
    BackupResult Create();
    BackupResult Verify(string backupDirectory);
    RestoreResult RestoreIsolated(string backupDirectory);
    BackupResult? CreateIfDue();
}
