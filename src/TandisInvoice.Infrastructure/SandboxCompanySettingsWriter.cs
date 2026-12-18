using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed record CompanyEditable(
    [property: JsonRequired] string CompanyName, [property: JsonRequired] string EconomicNumber,
    [property: JsonRequired] string NationalIdentifier, [property: JsonRequired] string PostalCode,
    [property: JsonRequired] string Province, [property: JsonRequired] string City,
    [property: JsonRequired] string Address, [property: JsonRequired] string Phone,
    [property: JsonRequired] int DefaultTaxBasisPoints)
{
    public void CheckShape()
    {
        if (new[] { CompanyName, EconomicNumber, NationalIdentifier, PostalCode, Province, City, Address, Phone }.Any(v => v is null))
            throw new DataValidationException("تمام فیلدهای متنی شرکت باید صریح باشند.");
    }
}
public sealed record CompanyEditInput(
    [property: JsonRequired] string CompanyName, [property: JsonRequired] string EconomicNumber,
    [property: JsonRequired] string NationalIdentifier, [property: JsonRequired] string PostalCode,
    [property: JsonRequired] string Province, [property: JsonRequired] string City,
    [property: JsonRequired] string Address, [property: JsonRequired] string Phone,
    [property: JsonRequired] string TaxPercentage)
{
    // Field feedback uses the same Core entry point as Save, with other fields valid.
    // The placeholder is validation-only; it is never sent to storage.
    public IReadOnlyDictionary<string, string> ValidateFields()
    {
        var errors = new Dictionary<string, string>();
        var valid = new CompanyEditInput("Validation", "", "", "", "", "", "", "", "0");
        void Check(string field, CompanyEditInput candidate)
        {
            try { candidate.Normalize(); }
            catch (DataValidationException e) { errors[field] = e.Message; }
        }
        Check("companyName", valid with { CompanyName = CompanyName });
        Check("economicNumber", valid with { EconomicNumber = EconomicNumber });
        Check("nationalIdentifier", valid with { NationalIdentifier = NationalIdentifier });
        Check("postalCode", valid with { PostalCode = PostalCode });
        Check("province", valid with { Province = Province });
        Check("city", valid with { City = City });
        Check("address", valid with { Address = Address });
        Check("phone", valid with { Phone = Phone });
        Check("taxPercentage", valid with { TaxPercentage = TaxPercentage });
        return errors;
    }

    public CompanyEditable Normalize()
    {
        if (new[] { CompanyName, EconomicNumber, NationalIdentifier, PostalCode, Province, City, Address, Phone, TaxPercentage }.Any(v => v is null))
            throw new DataValidationException("تمام فیلدهای شرکت باید صریح باشند.");
        // Only editable fields enter Core validation. Hidden banks/counter never enter a write DTO.
        var value = MasterDataValidation.Normalize(new CompanySettings
        {
            CompanyName = CompanyName, EconomicNumber = EconomicNumber, NationalIdentifier = NationalIdentifier,
            PostalCode = PostalCode, Province = Province, City = City, Address = Address, Phone = Phone,
            DefaultTaxBasisPoints = PersianInput.ParseTaxBasisPoints(TaxPercentage)
        });
        return new(value.CompanyName, value.EconomicNumber, value.NationalIdentifier, value.PostalCode,
            value.Province, value.City, value.Address, value.Phone, value.DefaultTaxBasisPoints);
    }
}
public sealed record CompanySaveRequest([property: JsonRequired] CompanyEditable Original,
    [property: JsonRequired] CompanyEditInput Input)
{
    public CompanySaveCommand Prepare()
    {
        if (Original is null || Input is null) throw new DataValidationException("نسخهٔ اصلی و اطلاعات ویرایش لازم است.");
        Original.CheckShape();
        return new(Original, Input.Normalize());
    }
}
public sealed record CompanySaveCommand(CompanyEditable Original, CompanyEditable Value);
public sealed class CompanySettingsStaleException : Exception { }
public sealed class CompanySettingsRequestConflictException : Exception { }
public interface ISandboxCompanySettingsWriter
{ CompanyEditable Save(Guid key, string actor, CompanySaveCommand command); }

public sealed class SandboxCompanySettingsWriter(Func<DbConnection> factory, bool enabled = false) : ISandboxCompanySettingsWriter
{
    public CompanyEditable Save(Guid key, string actor, CompanySaveCommand command)
    {
        if (!enabled) throw new InvalidOperationException("Company writes disabled.");
        if (key == Guid.Empty || string.IsNullOrWhiteSpace(actor)) throw new DataValidationException("کلید و هویت معتبر لازم است.");
        using var c = factory(); c.ConnectionString = SandboxDraftSqlStore.ConnectionString; c.Open();
        using var q = c.CreateCommand(); q.CommandType = CommandType.StoredProcedure;
        q.CommandText = "dbo.SaveSandboxCompanySettings"; q.CommandTimeout = 20;
        void Add(string name, DbType type, object value)
        { var p = q.CreateParameter(); p.ParameterName = name; p.DbType = type; p.Value = value; if (type == DbType.String) p.Size = -1; q.Parameters.Add(p); }
        Add("@RequestKey", DbType.Guid, key); Add("@Actor", DbType.String, actor);
        Add("@Payload", DbType.String, DraftStorageJson.Encode(command));
        try { return JsonSerializer.Deserialize<CompanyEditable>((string)q.ExecuteScalar()!, DraftStorageJson.Options) ?? throw new DataException("Missing company save result."); }
        catch (DbException e) when (e.GetType().GetProperty("Number")?.GetValue(e) is 52003) { throw new CompanySettingsStaleException(); }
        catch (DbException e) when (e.GetType().GetProperty("Number")?.GetValue(e) is 52004) { throw new CompanySettingsRequestConflictException(); }
    }
}
