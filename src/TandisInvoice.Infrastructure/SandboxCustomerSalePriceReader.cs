using System.Data;
using System.Data.Common;
using System.Globalization;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

public sealed class SandboxCustomerSalePriceReader(Func<DbConnection> factory,bool enabled=false):ICustomerSalePriceReader
{
    public IReadOnlyDictionary<long,LastSalePrice> LastSalePrices(long customerId)
    {
        if(!enabled)throw new InvalidOperationException("Sandbox sale-price reads disabled.");
        if(customerId<=0)return new Dictionary<long,LastSalePrice>();
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=15;
        q.CommandText="dbo.OpenSandboxDraftTransaction";
        var allocate=q.CreateParameter();allocate.ParameterName="@Allocate";allocate.DbType=DbType.Boolean;allocate.Value=false;q.Parameters.Add(allocate);
        var id=q.CreateParameter();id.ParameterName="@Id";id.DbType=DbType.Int64;id.Direction=ParameterDirection.Output;q.Parameters.Add(id);
        q.ExecuteNonQuery();q.Parameters.Clear();q.CommandText="dbo.ReadSandboxCustomerSalePrices";
        var buyer=q.CreateParameter();buyer.ParameterName="@CustomerId";buyer.DbType=DbType.Int64;buyer.Value=customerId;q.Parameters.Add(buyer);
        var result=new Dictionary<long,LastSalePrice>();
        using(var rows=q.ExecuteReader())while(rows.Read())result.Add(rows.GetInt64(0),new(rows.GetInt64(1),rows.GetInt64(2),rows.GetString(3),DateOnly.ParseExact(rows.GetString(4),"yyyy-MM-dd",CultureInfo.InvariantCulture)));
        tx.Commit();return result;
    }
}
