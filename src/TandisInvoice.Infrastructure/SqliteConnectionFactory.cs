using Microsoft.Data.Sqlite;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteConnectionFactory(ApplicationPaths paths)
{
    public ApplicationPaths Paths => paths;
    public SqliteConnection OpenConnection()=>OpenConnection(createIfMissing:true);
    public SqliteConnection OpenConnection(bool createIfMissing)
    {
        DeploymentPolicy.RequireLocal(paths.RootDirectory);
        var review = File.Exists(Path.Combine(paths.RootDirectory,"RecoveryReview.json"));
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Mode = review ? SqliteOpenMode.ReadOnly : createIfMissing ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            DefaultTimeout = 15,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            connection.CreateFunction("tandis_revision_gate",()=>0);
            PortablePaths.Register(connection,paths);
            if (review || DeploymentPolicy.IsRestricted(connection,paths))
            {
                using var restrict=connection.CreateCommand(); restrict.CommandText="PRAGMA query_only=ON"; restrict.ExecuteNonQuery();
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
