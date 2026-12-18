using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;
public sealed record SandboxCatalogRows(Customer[] Customers, Product[] Products);
public sealed class SandboxInvoiceCatalog(Func<DbConnection> factory, bool enabled)
{
    internal static SandboxCatalogRows Decode(DbDataReader reader)
    {
        // SQL Server can return FOR JSON output as multiple rows of chunks.
        var json=new System.Text.StringBuilder();
        while(reader.Read())json.Append(reader.GetString(0));
        return Decode(json.ToString());
    }
    public static SandboxCatalogRows Decode(string json)
    {
        var rows=JsonSerializer.Deserialize<SandboxCatalogRows>(json,DraftStorageJson.Options)
            ?? throw new InvalidOperationException("Missing SQL catalogue.");
        // Installed SQL FOR JSON returns NULL for an empty child subquery.
        return rows with {Customers=rows.Customers ?? [],Products=rows.Products ?? []};
    }
    public SandboxCatalogRows Read()
    {
        if (!enabled) throw new InvalidOperationException("Sandbox catalogue is disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=15;
        q.CommandText="dbo.OpenSandboxDraftTransaction";
        var allocate=q.CreateParameter();allocate.ParameterName="@Allocate";allocate.DbType=DbType.Boolean;allocate.Value=false;q.Parameters.Add(allocate);
        var id=q.CreateParameter();id.ParameterName="@Id";id.DbType=DbType.Int64;id.Direction=ParameterDirection.Output;q.Parameters.Add(id);
        q.ExecuteNonQuery();q.Parameters.Clear();q.CommandText="dbo.ListSandboxIssueCatalog";
        SandboxCatalogRows result;
        using(var reader=q.ExecuteReader())result=Decode(reader);
        tx.Commit();return result;
    }
}
