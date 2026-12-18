using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteBusinessWorkflowStore(SqliteConnectionFactory factory,ExcelPilotFiles? files=null) : IBusinessWorkflowStore
{
    private SqliteConnection OpenWritable()
    {
        var db=factory.OpenConnection(createIfMissing:false);try {BusinessWorkflowMigration.RequireAccess(db,factory,files);return db;}catch {db.Dispose();throw;}
    }
    public bool Available {get {if(!File.Exists(factory.Paths.DatabasePath))return false;using var db=factory.OpenConnection(createIfMissing:false);if(!BusinessWorkflowMigration.HasSchema(db))return false;try {BusinessWorkflowMigration.RequireAccess(db,factory,files);return true;}catch(DataValidationException) {return false;}}}
    public IReadOnlyList<CompanyBankAccount> BankAccounts()
    {
        if(!File.Exists(factory.Paths.DatabasePath))return [];using var db=factory.OpenConnection();if(!BusinessWorkflowMigration.HasSchema(db))return [];
        using var q=db.CreateCommand();q.CommandText="SELECT Id,BankName,IBAN,CardNumber,IsDefault,Revision,Information FROM CompanyBankAccounts ORDER BY IsDefault DESC,Id";using var r=q.ExecuteReader();List<CompanyBankAccount> result=[];
        while(r.Read())result.Add(new() {Id=r.GetInt64(0),BankName=r.GetString(1),IBAN=r.GetString(2),CardNumber=r.GetString(3),IsDefault=r.GetBoolean(4),Revision=r.GetInt64(5),Information=r.GetString(6)});return result;
    }
    public CompanyBankAccount SaveBankAccount(CompanyBankAccount value)
    {
        var normalized=MasterDataValidation.Normalize(new CompanySettings {CompanyName="Bank validation",BankName=value.BankName,IBAN=value.IBAN,CardNumber=value.CardNumber,BankInformation=value.Information});
        if(string.IsNullOrWhiteSpace(normalized.BankName))throw new DataValidationException("نام بانک الزامی است.");
        using var db=OpenWritable();using var tx=db.BeginTransaction(deferred:false);if(!BusinessWorkflowMigration.HasSchema(db,tx))throw new DataValidationException("ساختار حساب‌ها فعال نیست.");
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM CompanyBankAccounts WHERE IsDefault=1";
        var makeDefault=value.IsDefault || Convert.ToInt64(q.ExecuteScalar())==0;
        q.CommandText="SELECT BankName,IBAN,CardNumber,Information,IsDefault,Revision FROM CompanyBankAccounts WHERE Id=$id";q.Parameters.AddWithValue("$id",value.Id);
        CompanyBankAccount? before=null;
        using(var r=q.ExecuteReader())if(r.Read())before=new() {Id=value.Id,BankName=r.GetString(0),IBAN=r.GetString(1),CardNumber=r.GetString(2),Information=r.GetString(3),IsDefault=r.GetBoolean(4),Revision=r.GetInt64(5)};
        if(value.Id!=0 && (before is null || before.Revision!=value.Revision))throw new DataValidationException("حساب تغییر کرده است؛ دوباره بارگذاری کنید.");
        if(before?.IsDefault==true)makeDefault=true;
        if(value.IsDefault) {q.CommandText="UPDATE CompanyBankAccounts SET IsDefault=0,Revision=Revision+1 WHERE IsDefault=1 AND Id<>$id";q.ExecuteNonQuery();}
        q.CommandText=value.Id==0 ? "INSERT INTO CompanyBankAccounts(BankName,IBAN,CardNumber,Information,IsDefault) VALUES($name,$iban,$card,$info,$default) RETURNING Id" : "UPDATE CompanyBankAccounts SET BankName=$name,IBAN=$iban,CardNumber=$card,Information=$info,IsDefault=$default,Revision=Revision+1 WHERE Id=$id AND Revision=$revision RETURNING Id";
        q.Parameters.AddWithValue("$info",normalized.BankInformation);
        q.Parameters.AddWithValue("$name",normalized.BankName);q.Parameters.AddWithValue("$iban",normalized.IBAN);q.Parameters.AddWithValue("$card",normalized.CardNumber);q.Parameters.AddWithValue("$default",makeDefault);q.Parameters.AddWithValue("$revision",value.Revision);
        var id=q.ExecuteScalar() as long? ?? throw new DataValidationException("حساب تغییر کرده است؛ دوباره بارگذاری کنید.");
        var after=value with {Id=id,BankName=normalized.BankName,IBAN=normalized.IBAN,CardNumber=normalized.CardNumber,Information=normalized.BankInformation,IsDefault=makeDefault,Revision=before is null ? 0 : before.Revision+1};
        Audit(db,tx,"BankAccount",id,"BankAccountSaved",new {Before=before,After=after});tx.Commit();return BankAccounts().Single(a=>a.Id==id);
    }
    internal static string TaxStatus(SqliteConnection db,SqliteTransaction tx,string kind,long id,string fallback,out bool everReported)
    {
        everReported=fallback=="اعلام شده";if(!BusinessWorkflowMigration.HasSchema(db,tx))return fallback;
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT Status,EverReported FROM InvoiceReportingStates WHERE Kind=$kind AND RecordId=$id";q.Parameters.AddWithValue("$kind",kind);q.Parameters.AddWithValue("$id",id);using var r=q.ExecuteReader();if(!r.Read())return fallback;everReported|=r.GetBoolean(1);return r.GetString(0);
    }
    internal static string ApplicationFallback(SqliteConnection db,SqliteTransaction tx,long id)
    {
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT count(*) FROM sqlite_master WHERE name='InvoiceTaxReview'";if(Convert.ToInt64(q.ExecuteScalar())==0)return "";
        q.CommandText="SELECT State FROM InvoiceTaxReview WHERE InvoiceId=$id";q.Parameters.AddWithValue("$id",id);return (string?)q.ExecuteScalar() switch {"Reported"=>"اعلام شده","NotReported"=>"اعلام نشده",_=>""};
    }
    public void SetTaxStatus(HistoricalSummaryRow row,string status,string expectedStatus,bool confirmed)
    {
        if(!confirmed || status is not ("اعلام شده" or "اعلام نشده"))throw new DataValidationException("تأیید صریح و وضعیت اعلام معتبر لازم است؛ ابطال از گردش کار فاکتور انجام می‌شود.");
        var kind=row.Source.ToString();var id=row.Source==SummaryRecordSource.Application ? row.ApplicationInvoiceId : row.Source==SummaryRecordSource.Historical ? row.HistoricalSummaryId : null;
        if(id is null || row.IsDuplicate)throw new DataValidationException("پیش‌نمایش فایل یا شمارهٔ دارای تعارض قابل تغییر نیست.");
        using var db=OpenWritable();using var tx=db.BeginTransaction(deferred:false);if(!BusinessWorkflowMigration.HasSchema(db,tx))throw new DataValidationException("گردش کار وضعیت اعلام فعال نیست.");
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText=kind=="Application" ? "SELECT Status FROM Invoices WHERE Id=$id" : "SELECT Status FROM HistoricalInvoiceSummaries WHERE Id=$id";q.Parameters.AddWithValue("$id",id.Value);var original=q.ExecuteScalar() as string;
        if(original is null || original is "Cancelled" or "Draft" or "باطل شده")throw new DataValidationException("فاکتور باطل‌شده یا پیش‌نویس قابل تغییر وضعیت اعلام نیست.");
        // Recheck duplicate identity from the current database, not just a stale grid row.
        var unified=new SqliteInvoiceSummaryReader(factory).List().Rows.Where(r=>r.Source==row.Source && (kind=="Application" ? r.ApplicationInvoiceId : r.HistoricalSummaryId)==id).SingleOrDefault();
        if(unified is null || unified.IsDuplicate || unified.Number!=row.Number)throw new DataValidationException("هویت یا شمارهٔ فاکتور دارای تعارض است.");
        var fallback=kind=="Application" ? ApplicationFallback(db,tx,id.Value) : original;
        var before=TaxStatus(db,tx,kind,id.Value,fallback,out var ever);
        if(before!=expectedStatus)throw new DataValidationException("وضعیت تغییر کرده است؛ فهرست را دوباره بارگذاری کنید.");
        if(before==status)
        {
            using var exists=db.CreateCommand();exists.Transaction=tx;exists.CommandText="SELECT count(*) FROM InvoiceReportingStates WHERE Kind=$kind AND RecordId=$id";exists.Parameters.AddWithValue("$kind",kind);exists.Parameters.AddWithValue("$id",id.Value);
            if(Convert.ToInt64(exists.ExecuteScalar())>0) {tx.Commit();return;}
        }
        q.CommandText="INSERT INTO InvoiceReportingStates(Kind,RecordId,Status,EverReported) VALUES($kind,$id,$status,$ever) ON CONFLICT(Kind,RecordId) DO UPDATE SET Status=excluded.Status,EverReported=excluded.EverReported,Revision=Revision+1";
        q.Parameters.AddWithValue("$kind",kind);q.Parameters.AddWithValue("$status",status);q.Parameters.AddWithValue("$ever",ever || status=="اعلام شده");q.ExecuteNonQuery();
        Audit(db,tx,kind,id.Value,"TaxReportingStatusChanged",new {Before=before,After=status,EverReported=ever || status=="اعلام شده"});tx.Commit();
    }
    internal static void Audit(SqliteConnection db,SqliteTransaction tx,string entity,long id,string action,object details)
    {
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES($entity,$id,$action,$actor,$details)";q.Parameters.AddWithValue("$entity",entity);q.Parameters.AddWithValue("$id",id.ToString(System.Globalization.CultureInfo.InvariantCulture));q.Parameters.AddWithValue("$action",action);q.Parameters.AddWithValue("$actor",Environment.UserName);q.Parameters.AddWithValue("$details",JsonSerializer.Serialize(details));q.ExecuteNonQuery();
    }
    internal static string CaptureBank(SqliteConnection db,SqliteTransaction tx,string companyJson,long? selected)
    {
        if(!BusinessWorkflowMigration.HasSchema(db,tx)) {if(selected is not null)throw new DataValidationException("انتخاب حساب در این پایگاه فعال نیست.");return companyJson;}
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText=selected is null ? "SELECT BankName,IBAN,CardNumber,Information FROM CompanyBankAccounts WHERE IsDefault=1" : "SELECT BankName,IBAN,CardNumber,Information FROM CompanyBankAccounts WHERE Id=$id";if(selected is not null)q.Parameters.AddWithValue("$id",selected.Value);
        using var r=q.ExecuteReader();if(!r.Read()) {if(selected is not null)throw new DataValidationException("حساب انتخاب‌شده موجود نیست؛ صدور انجام نشد.");return companyJson;}
        var company=JsonSerializer.Deserialize<CompanySettings>(companyJson)!;
        return JsonSerializer.Serialize(company with {BankName=r.GetString(0),IBAN=r.GetString(1),CardNumber=r.GetString(2),BankInformation=r.GetString(3)});
    }
    internal static long? ResolveBankId(SqliteConnection db,SqliteTransaction tx,long? selected)
    {
        if(selected is not null)return selected;
        if(!BusinessWorkflowMigration.HasSchema(db,tx))return null;
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT Id FROM CompanyBankAccounts WHERE IsDefault=1";return q.ExecuteScalar() as long?;
    }
}
