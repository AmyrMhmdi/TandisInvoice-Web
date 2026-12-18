using System.Globalization;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

internal static class InvoiceNumbers
{
    internal static (long Next,int Invoices,int History) RecoverySequence(SqliteConnection db,SqliteTransaction? tx=null)
    {
        var used=new HashSet<long>();var invoices=0;var history=0;long maximum=0;
        void Add(string? raw)
        {
            if(raw is null || !long.TryParse(PersianInput.NormalizeDigits(raw),NumberStyles.None,CultureInfo.InvariantCulture,out var number) || number<=0)
                throw new DataValidationException("شمارهٔ مفقود یا نامعتبر در سوابق وجود دارد؛ پیش از فعال‌سازی تطبیق دهید.");
            if(!used.Add(number))throw new DataValidationException($"شمارهٔ {number} در سوابق متعارض است؛ فعال‌سازی انجام نشد.");
            maximum=Math.Max(maximum,number);
        }
        using(var q=db.CreateCommand())
        {q.Transaction=tx;q.CommandText="SELECT InvoiceNumber,Status FROM Invoices";using var r=q.ExecuteReader();while(r.Read()){invoices++;if(!r.IsDBNull(0))Add(r.GetString(0));else if(r.GetString(1)!="Draft")Add(null);}}
        if(HistoricalImportDemo.HasSchema(db,tx))using(var q=db.CreateCommand())
        {q.Transaction=tx;q.CommandText="SELECT NumberKey FROM HistoricalInvoiceSummaries";using var r=q.ExecuteReader();while(r.Read())
        {history++;var key=r.GetString(0);if(!long.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out var id) || key!=id.ToString(CultureInfo.InvariantCulture))throw new DataValidationException("کلید شمارهٔ تاریخی متعارف نیست؛ بدون تغییر سوابق، تطبیق لازم است.");Add(key);}}
        using var settings=db.CreateCommand();settings.Transaction=tx;settings.CommandText="SELECT NextInvoiceNumber FROM CompanySettings WHERE Id=1";
        using var saved=settings.ExecuteReader();if(!saved.Read())throw new DataValidationException("تنظیمات شرکت در پشتیبان موجود نیست.");
        if(saved.IsDBNull(0) && maximum==0)throw new DataValidationException("هیچ مبنای ذخیره‌شده‌ای برای شمارهٔ بعدی وجود ندارد.");
        var counter=saved.IsDBNull(0)?1:saved.GetInt64(0);
        if(counter<=0 || maximum==long.MaxValue)throw new DataValidationException("شمارهٔ بعدی قابل تعیین نیست.");
        var next=Math.Max(counter,maximum+1);if(next==long.MaxValue)throw new DataValidationException("محدودهٔ شماره‌گذاری به پایان رسیده است.");
        return(next,invoices,history);
    }
    internal static void EnsureUnused(SqliteConnection connection, SqliteTransaction transaction, long number,long? ownLegacyDraft=null)
    {
        EnsureNotHistorical(connection,transaction,number);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL AND ($own IS NULL OR Id<>$own)";
        command.Parameters.AddWithValue("$own",(object?)ownLegacyDraft ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (long.TryParse(PersianInput.NormalizeDigits(reader.GetString(0)), NumberStyles.None, CultureInfo.InvariantCulture, out var used) && used == number)
                throw new DataValidationException("این شمارهٔ فاکتور قبلاً ثبت شده است؛ شمارهٔ دیگری انتخاب کنید.");
    }
    private static void EnsureNotHistorical(SqliteConnection connection,SqliteTransaction transaction,long number)
    {
        if(!HistoricalImportDemo.HasSchema(connection,transaction))return;
        using var q=connection.CreateCommand();q.Transaction=transaction;
        q.CommandText="SELECT count(*) FROM HistoricalInvoiceSummaries WHERE NumberKey=$number";
        q.Parameters.AddWithValue("$number",number.ToString(CultureInfo.InvariantCulture));
        if(Convert.ToInt64(q.ExecuteScalar())>0)throw new DataValidationException("این شمارهٔ فاکتور در سوابق تاریخی ثبت شده است، حتی اگر باطل باشد؛ شمارهٔ دیگری انتخاب کنید. صدور انجام نشد و شماره مصرف نشد.");
    }
    internal static long FirstAvailable(SqliteConnection connection,SqliteTransaction transaction,long next)
    {
        if(!HistoricalImportDemo.HasSchema(connection,transaction))return next;
        using var q=connection.CreateCommand();q.Transaction=transaction;q.CommandText="SELECT NumberKey FROM HistoricalInvoiceSummaries";
        var used=new HashSet<long>();using(var r=q.ExecuteReader())while(r.Read())used.Add(long.Parse(r.GetString(0),CultureInfo.InvariantCulture));
        while(used.Contains(next))
        {
            if(next==long.MaxValue)throw new DataValidationException("محدودهٔ شماره‌گذاری به پایان رسیده است.");
            next++;
        }
        return next;
    }
    internal static void ValidateAvailable(SqliteConnection connection, SqliteTransaction transaction, long? next)
    {
        if (next is null or <= 0) throw new DataValidationException("شمارهٔ فاکتور بعدی را در تنظیمات شرکت تعیین کنید.");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT InvoiceNumber FROM Invoices WHERE InvoiceNumber IS NOT NULL";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (long.TryParse(PersianInput.NormalizeDigits(reader.GetString(0)), NumberStyles.None, CultureInfo.InvariantCulture, out var used) && used >= next)
                throw new DataValidationException("شمارهٔ فاکتور بعدی باید از تمام شماره‌های ثبت‌شده بیشتر باشد. تنظیمات شماره‌گذاری را اصلاح کنید.");
    }
}
