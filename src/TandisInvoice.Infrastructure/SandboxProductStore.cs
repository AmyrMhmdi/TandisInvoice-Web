using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed record ProductUnit(long Id,string Name,bool IsActive=true,long Revision=0);
public sealed record ProductCatalog(Product[] Products,ProductUnit[] Units,ProductUnit[]? ManagementUnits=null);
public sealed record ProductWriteResult(Product? Product,string? Unit,long? UnitId);
public sealed record ProductWriteCommand(string Operation,long? Id,Product? Expected,string Name,string ProductCode,
    string Category,string Unit,long? PriceRials,bool? IsActive,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? UnitRevision=null);
public sealed record ProductWriteRequest(string Operation,long? Id=null,Product? Expected=null,string? Name=null,
    string? ProductCode=null,string? Category=null,string? Unit=null,string? PriceText=null,bool? IsActive=null,long? UnitRevision=null)
{
    public ProductWriteCommand Prepare()
    {
        if(UnitRevision is not null||Operation is "RenameUnit" or "ReactivateUnit")
        {
            if(Operation is not ("AddUnit" or "RenameUnit" or "ReactivateUnit" or "DeleteUnit" or "DeactivateUnit")||UnitRevision is null or <0||Expected is not null||IsActive is null||
               (Operation=="AddUnit"?Id is not null:Id is null or <=0))throw new DataValidationException("اطلاعات اصلی واحد معتبر نیست؛ فهرست را دوباره بارگذاری کنید.");
            return new(Operation,Id,null,Operation=="RenameUnit"?UnitNames.Normalize(Name):"","","",UnitNames.Normalize(Unit),null,IsActive,UnitRevision);
        }
        if(Operation is "DeleteUnit" or "DeactivateUnit")
        {
            if(Id is null or <=0||Expected is not null)throw new DataValidationException("یک واحد معتبر را انتخاب کنید.");
            return new(Operation,Id,null,"","","",UnitNames.Normalize(Unit),null,null);
        }
        if(Operation=="AddUnit")
        {
            if(Id is not null||Expected is not null)throw new DataValidationException("شناسهٔ کالا در افزودن واحد مجاز نیست.");
            return new(Operation,null,null,"","","",UnitNames.Normalize(Unit),null,null);
        }
        if(Operation is not ("Save" or "SetActive")||Id is <=0||(Id is null&&Expected is not null)||(Id is not null&&Expected?.Id!=Id)||IsActive is null)
            throw new DataValidationException("عملیات، شناسه یا نسخهٔ اصلی کالا معتبر نیست.");
        if(Operation=="SetActive")
        {
            if(Id is null)throw new DataValidationException("ابتدا کالا را انتخاب کنید.");
            return new(Operation,Id,Expected,"","","","",null,IsActive);
        }
        var p=MasterDataValidation.Normalize(new Product {Id=Id??0,Name=Name??"",ProductCode=ProductCode??"",Category=Category??"",
            Unit=Unit??"",DefaultUnitPriceMinor=PersianInput.ParseRials(PriceText??""),IsActive=IsActive.Value});
        // Sstid has no field in the final WPF editor: keep it in Expected only; SQL never updates it.
        return new(Operation,Id,Expected,p.Name,p.ProductCode,p.Category,p.Unit,p.DefaultUnitPriceMinor,p.IsActive);
    }
}
public sealed class ProductWriteConflictException:Exception { }
public sealed class ProductRequestConflictException:Exception { }
public sealed class DuplicateProductCodeException:Exception { }
public sealed class ProductUnitConflictException:Exception { }
public interface ISandboxProductStore
{
    bool UnitManagementEnabled=>false;
    bool UnitDeactivationEnabled=>false;
    bool UnitLifecycleEnabled=>false;
    ProductCatalog Read();
    ProductWriteResult Write(Guid key,string actor,ProductWriteCommand command);
}
public sealed class SandboxProductStore(Func<DbConnection> factory,bool writesEnabled=false,bool unitManagementEnabled=false,bool unitDeactivationEnabled=false,bool unitLifecycleEnabled=false):ISandboxProductStore
{
    public bool UnitManagementEnabled=>unitManagementEnabled;
    public bool UnitDeactivationEnabled=>unitManagementEnabled&&unitDeactivationEnabled;
    public bool UnitLifecycleEnabled=>unitManagementEnabled&&unitLifecycleEnabled;
    public ProductCatalog Read()
    {
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=15;
        q.CommandText="dbo.OpenSandboxDraftTransaction";Add(q,"@Allocate",DbType.Boolean,false);var id=q.CreateParameter();id.ParameterName="@Id";id.DbType=DbType.Int64;id.Direction=ParameterDirection.Output;q.Parameters.Add(id);
        q.ExecuteNonQuery();q.Parameters.Clear();q.CommandText="dbo.ListSandboxIssueCatalog";
        SandboxCatalogRows catalog;
        using(var reader=q.ExecuteReader())catalog=SandboxInvoiceCatalog.Decode(reader);
        q.CommandText="dbo.ListBaseUnits";var units=new List<ProductUnit>();
        using(var r=q.ExecuteReader()){while(r.Read())units.Add(new(r.GetInt64(0),r.GetString(1)));}
        ProductUnit[]? management=null;
        if(UnitLifecycleEnabled){q.CommandText="dbo.ListSandboxManagedUnits";var all=new List<ProductUnit>();using(var r=q.ExecuteReader()){while(r.Read())all.Add(new(r.GetInt64(0),r.GetString(1),r.GetBoolean(2),r.GetInt64(3)));}management=all.OrderBy(u=>u.Name,ProductSearch.UnitOrder).ThenBy(u=>u.Id).ToArray();}
        tx.Commit();return new(catalog.Products,units.OrderBy(u=>u.Name,ProductSearch.UnitOrder).ThenBy(u=>u.Id).ToArray(),management);
    }
    public ProductWriteResult Write(Guid key,string actor,ProductWriteCommand command)
    {
        if(!writesEnabled)throw new InvalidOperationException("Product writes disabled.");
        if((command.UnitRevision is not null||command.Operation is "RenameUnit" or "ReactivateUnit")&&!UnitLifecycleEnabled)throw new InvalidOperationException("Unit lifecycle requires separately installed and enabled 021.");
        if(command.Operation=="DeleteUnit"&&!unitManagementEnabled)throw new InvalidOperationException("Unit management requires separately installed and enabled 018.");
        if(command.Operation=="DeactivateUnit"&&!UnitDeactivationEnabled&&!UnitLifecycleEnabled)throw new InvalidOperationException("Unit deactivation requires separately installed and enabled 020.");
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new DataValidationException("هویت و کلید درخواست لازم است.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var q=c.CreateCommand();q.CommandType=CommandType.StoredProcedure;q.CommandTimeout=20;
        q.CommandText=UnitLifecycleEnabled&&(command.Operation is "AddUnit" or "DeleteUnit" or "DeactivateUnit" or "ReactivateUnit" or "RenameUnit")?"dbo.ManageSandboxUnit":command.Operation=="DeactivateUnit"?"dbo.DeactivateSandboxUnit":unitManagementEnabled&&(command.Operation is "AddUnit" or "DeleteUnit")?"dbo.SaveSandboxUnit":"dbo.SaveSandboxProduct";
        Add(q,"@RequestKey",DbType.Guid,key);Add(q,"@Actor",DbType.String,actor);Add(q,"@Payload",DbType.String,DraftStorageJson.Encode(command));
        try{return JsonSerializer.Deserialize<ProductWriteResult>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new DataException("Missing product result.");}
        catch(DbException e)when(Number(e)==51903){throw new ProductWriteConflictException();}
        catch(DbException e)when(Number(e)==51904){throw new ProductRequestConflictException();}
        catch(DbException e)when(Number(e)==51905){throw new DuplicateProductCodeException();}
        catch(DbException e)when(Number(e)==52901){throw new DataValidationException("این واحد قبلاً ثبت شده است؛ آن را از فهرست انتخاب کنید.");}
        catch(DbException e)when(Number(e)==52902){throw new DataValidationException("این واحد در کالا، فاکتور یا سوابق ذخیره‌شده مرجع دارد و قابل حذف یا کنارگذاشتن نیست.");}
        catch(DbException e)when(Number(e)==52903){throw new DataValidationException("بررسی کامل وابستگی‌های واحد ممکن نیست؛ عملیات انجام نشد.");}
        catch(DbException e)when(Number(e)==52904){throw new ProductUnitConflictException();}
        catch(DbException e)when(Number(e)==52905){throw new DataValidationException("واحد کنارگذاشته‌شده برای کالا یا قلم جدید قابل انتخاب نیست؛ فهرست واحدها را دوباره بخوانید.");}
        catch(DbException e)when(Number(e)==52906){throw new DataValidationException("این نام به واحد فعلی یا سابق تعلق دارد؛ نام دیگری انتخاب کنید.");}
    }
    private static int Number(DbException e)=>e.GetType().GetProperty("Number")?.GetValue(e) is int n?n:0;
    private static void Add(DbCommand q,string name,DbType type,object value)
    {var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value;if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);}
}
