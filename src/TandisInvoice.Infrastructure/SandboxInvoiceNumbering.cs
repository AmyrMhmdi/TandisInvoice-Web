using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed record NumberingReservation(long Id,string Number);
public sealed record NumberingContext(long? Next,long Revision,NumberingReservation[] Numbered,HistoricalNumberRow[] Historical);
public sealed record NumberingView(long? Next,long Revision,long? MaximumUsed,long? AutomaticNumber,string Notice);
public sealed record NumberingEdit([property:JsonRequired] long? OriginalNext,[property:JsonRequired] long OriginalRevision,[property:JsonRequired] string NextText);
public sealed class NumberingConflictException:Exception{}
public sealed class NumberingRequestConflictException:Exception{}

public static class InvoiceNumberingRules
{
    // Exact final SettingsViewModel.SaveAsync parser; blank deliberately means NULL.
    public static long? Parse(string text)
    {
        if(text is null)throw new DataValidationException("شماره باید صریح باشد؛ خالی یعنی توقف صدور.");
        if(string.IsNullOrWhiteSpace(text))return null;
        if(!long.TryParse(PersianInput.NormalizeDigits(text),NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n<=0)
            throw new DataValidationException("شمارهٔ فاکتور بعدی باید یک عدد صحیح مثبت و در محدودهٔ مجاز باشد.");
        return n;
    }
    public static long? Maximum(NumberingContext state)
    {
        long? maximum=null;
        foreach(var row in state.Numbered)
            if(long.TryParse(PersianInput.NormalizeDigits(row.Number),NumberStyles.None,CultureInfo.InvariantCulture,out var n)
                &&n>0&&(!maximum.HasValue||n>maximum))maximum=n;
        return maximum;
    }
    public static long? Validate(NumberingContext state,NumberingEdit edit)
    {
        if(edit.OriginalRevision<0||state.Revision!=edit.OriginalRevision||state.Next!=edit.OriginalNext)throw new NumberingConflictException();
        var next=Parse(edit.NextText);
        if(next is not null&&Maximum(state) is {} used&&next<=used)
            throw new DataValidationException("شمارهٔ فاکتور بعدی باید از تمام شماره‌های ثبت‌شده بیشتر باشد. تنظیمات شماره‌گذاری را اصلاح کنید.");
        return next;
    }
    public static NumberingView View(NumberingContext state)
    {
        var max=Maximum(state);long? candidate=state.Next;
        var notice="شمارهٔ دستی آزاد پایین‌تر از شمارنده، شمارنده را کم نمی‌کند؛ شمارهٔ باطل‌شده نیز محفوظ است.";
        if(candidate is null or <=0){candidate=null;notice="شمارهٔ بعدی تعیین نشده است؛ صدور خودکار و دستی متوقف است.";}
        else if(max is {} used&&candidate<=used){candidate=null;notice="شمارنده از شماره‌های ثبت‌شده بیشتر نیست؛ تنظیمات را اصلاح کنید.";}
        else
        {
            var reserved=state.Historical.Select(r=>r.Number).ToHashSet();
            while(candidate is {} n&&reserved.Contains(n)){if(n==long.MaxValue){candidate=null;break;}candidate=n+1;}
            if(candidate==long.MaxValue)candidate=null;
            if(candidate is null)notice="محدودهٔ شماره‌گذاری به پایان رسیده است؛ شماره‌ای تغییر نکرده است.";
        }
        return new(state.Next,state.Revision,max,candidate,notice);
    }
}
public interface ISandboxNumberingStore
{
    NumberingView Read();
    NumberingView Validate(NumberingEdit edit);
    NumberingView Save(Guid key,string actor,NumberingEdit edit,DateTimeOffset at);
}

public sealed class SandboxInvoiceNumberingStore(Func<DbConnection> factory,bool enabled=false):ISandboxNumberingStore
{
    private T Atomic<T>(Func<DbConnection,DbTransaction,T> action)
    {
        if(!enabled)throw new InvalidOperationException("Numbering sandbox storage disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using(var gate=Procedure(c,tx,"dbo.OpenSandboxDraftTransaction"))
        {Add(gate,"@Allocate",DbType.Boolean,false);Add(gate,"@Id",DbType.Int64,null).Direction=ParameterDirection.Output;gate.ExecuteNonQuery();}
        var result=action(c,tx);tx.Commit();return result;
    }
    private static NumberingContext Context(DbConnection c,DbTransaction tx)
    {
        using var q=Procedure(c,tx,"dbo.ReadSandboxInvoiceNumbering");
        var raw=JsonSerializer.Deserialize<NumberingContext>((string)q.ExecuteScalar()!,DraftStorageJson.Options)??throw new InvalidOperationException("Missing numbering context.");
        return raw with{Numbered=raw.Numbered??[],Historical=raw.Historical??[]};
    }
    public NumberingView Read()=>Atomic((c,tx)=>InvoiceNumberingRules.View(Context(c,tx)));
    public NumberingView Validate(NumberingEdit edit)=>Atomic((c,tx)=>{
        var state=Context(c,tx);var n=InvoiceNumberingRules.Validate(state,edit);return InvoiceNumberingRules.View(state with{Next=n});});
    public NumberingView Save(Guid key,string actor,NumberingEdit edit,DateTimeOffset at)=>Atomic((c,tx)=>{
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new UnauthorizedAccessException();
        var payload=DraftStorageJson.Encode(edit);
        using(var replay=Procedure(c,tx,"dbo.ReadSandboxNumberingRequest"))
        {
            Add(replay,"@Key",DbType.Guid,key);Add(replay,"@Actor",DbType.String,actor);Add(replay,"@Payload",DbType.String,payload);
            try{using var r=replay.ExecuteReader();if(r.Read())return JsonSerializer.Deserialize<NumberingView>(r.GetString(0),DraftStorageJson.Options)??throw new InvalidOperationException("Missing replay.");}
            catch(DbException e)when(Number(e)==52702){throw new NumberingRequestConflictException();}
        }
        var state=Context(c,tx);var next=InvoiceNumberingRules.Validate(state,edit);
        if(state.Revision==long.MaxValue)throw new NumberingConflictException();
        var response=InvoiceNumberingRules.View(state with{Next=next,Revision=state.Revision+1});
        using var q=Procedure(c,tx,"dbo.SaveSandboxInvoiceNumbering");
        Add(q,"@Key",DbType.Guid,key);Add(q,"@Actor",DbType.String,actor);Add(q,"@Payload",DbType.String,payload);
        Add(q,"@OriginalNext",DbType.Int64,edit.OriginalNext);Add(q,"@OriginalRevision",DbType.Int64,edit.OriginalRevision);
        Add(q,"@Next",DbType.Int64,next);Add(q,"@Response",DbType.String,DraftStorageJson.Encode(response));
        Add(q,"@At",DbType.String,InvoiceLifecycleRules.Utc(at));
        try{q.ExecuteNonQuery();}catch(DbException e)when(Number(e)==52703){throw new NumberingConflictException();}
        catch(DbException e)when(Number(e)==52702){throw new NumberingRequestConflictException();}
        return response;
    });
    private static int Number(DbException e)=>e.GetType().GetProperty("Number")?.GetValue(e) is int n?n:0;
    private static DbCommand Procedure(DbConnection c,DbTransaction tx,string name)
    {var q=c.CreateCommand();q.Transaction=tx;q.CommandType=CommandType.StoredProcedure;q.CommandText=name;q.CommandTimeout=30;return q;}
    private static DbParameter Add(DbCommand q,string name,DbType type,object? value)
    {var p=q.CreateParameter();p.ParameterName=name;p.DbType=type;p.Value=value??DBNull.Value;if(type==DbType.String)p.Size=-1;q.Parameters.Add(p);return p;}
}
