using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteProductSstidStore(SqliteConnectionFactory connections) : IProductSstidStore
{
    public void Save(IReadOnlyDictionary<long,string> identifiers)
    {
        var validated=identifiers.ToDictionary(p=>p.Key,p=>TaxSystemExport.Identifier(p.Value));
        using var connection=connections.OpenConnection();using var transaction=connection.BeginTransaction();
        foreach(var pair in validated)
        {
            using var command=connection.CreateCommand();command.Transaction=transaction;
            command.CommandText="UPDATE Products SET Sstid=$sstid WHERE Id=$id";
            command.Parameters.AddWithValue("$id",pair.Key);command.Parameters.AddWithValue("$sstid",pair.Value);
            if(pair.Key<=0 || command.ExecuteNonQuery()!=1)throw new DataValidationException("کالای شناسه انتخاب‌شده یافت نشد؛ شناسه‌ها ذخیره نشدند.");
        }
        transaction.Commit();
    }
}
