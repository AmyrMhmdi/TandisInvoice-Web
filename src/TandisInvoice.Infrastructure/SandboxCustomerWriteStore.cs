using System.Data;
using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed record CustomerSaveRequest(long? Id, Customer? Expected, string Name, string PersonType,
    string NationalIdentifier, string PostalCode, string Province, string City, string Address, string Phone, string Notes)
{
    public CustomerSaveRequest Prepare()
    {
        if (Id is <= 0 || (Id is null && Expected is not null) || (Id is not null && Expected?.Id != Id))
            throw new DataValidationException("شناسه یا نسخهٔ اصلی خریدار معتبر نیست؛ رکورد را دوباره باز کنید.");
        // Only editable WPF fields are normalized. Hidden historical fields are never write inputs.
        var c=MasterDataValidation.Normalize(new Customer {Id=Id??0,Name=Name,PersonType=PersonType??"",
            NationalIdentifier=NationalIdentifier,PostalCode=PostalCode,Province=Province,City=City,
            Address=Address,Phone=Phone,Notes=Notes});
        return this with {Name=c.Name,PersonType=c.PersonType,NationalIdentifier=c.NationalIdentifier,
            PostalCode=c.PostalCode,Province=c.Province,City=c.City,Address=c.Address,Phone=c.Phone,Notes=c.Notes};
    }
}
public sealed class CustomerWriteConflictException : Exception { }
public interface ISandboxCustomerWriter { Customer Save(Guid key,string actor,CustomerSaveRequest request); }
public sealed class SandboxCustomerWriteStore(Func<DbConnection> factory,bool enabled=false):ISandboxCustomerWriter
{
    public Customer Save(Guid key,string actor,CustomerSaveRequest request)
    {
        if(!enabled)throw new InvalidOperationException("Customer writes disabled.");
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new DataValidationException("هویت و کلید درخواست لازم است.");
        request=request.Prepare();
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var q=c.CreateCommand();q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=20;
        q.CommandText="dbo.SaveSandboxCustomer";
        Add(q,"@RequestKey",DbType.Guid,key);Add(q,"@Actor",DbType.String,actor);
        Add(q,"@Payload",DbType.String,DraftStorageJson.Encode(request));
        try{return JsonSerializer.Deserialize<Customer>((string)q.ExecuteScalar()!,DraftStorageJson.Options)
            ?? throw new DataException("Missing customer save response.");}
        catch(DbException e)when(e.GetType().GetProperty("Number")?.GetValue(e) is int n && n is 51803 or 51804)
        {throw new CustomerWriteConflictException();}
    }
    private static void Add(DbCommand q,string name,DbType type,object value)
    {var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value;if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);}
}
