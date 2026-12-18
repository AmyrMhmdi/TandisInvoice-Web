using System.Data.Common;
using System.Text.Json;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public interface ISandboxCompanySettingsReader { CompanySettings Read(); }

// Reuses installed 006's read context and shared transaction gate. No write method.
public sealed class SandboxCompanySettingsReader(Func<DbConnection> factory, bool enabled = false) : ISandboxCompanySettingsReader
{
    public CompanySettings Read() => new SandboxIssueSqlStore(factory, enabled)
        .Atomic(session => Decode(session.Context(0, null).CompanyJson));

    public static CompanySettings Decode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
            throw new InvalidOperationException("رکورد تنظیمات شرکت یافت نشد؛ برنامه را دوباره راه‌اندازی کنید.");
        using var document = JsonDocument.Parse(json);
        var row = document.RootElement;
        if (row.GetProperty("Id").GetInt64() != 1) throw new JsonException("Invalid company singleton.");
        // Same NULL-to-empty mapping as SqliteMasterDataStore.GetCompanySettings.
        // Missing columns are errors, not silently invented values.
        string Text(string name) => row.GetProperty(name).GetString() ?? "";
        var next = row.GetProperty("NextInvoiceNumber");
        return new()
        {
            CompanyName = Text("CompanyName"), EconomicNumber = Text("EconomicNumber"),
            NationalIdentifier = Text("NationalIdentifier"), PostalCode = Text("PostalCode"),
            Province = Text("Province"), City = Text("City"), Address = Text("Address"), Phone = Text("Phone"),
            BankName = Text("BankName"), BankInformation = Text("BankInformation"),
            IBAN = Text("IBAN"), CardNumber = Text("CardNumber"),
            DefaultTaxBasisPoints = row.GetProperty("DefaultTaxBasisPoints").GetInt32(),
            NextInvoiceNumber = next.ValueKind == JsonValueKind.Null ? null : next.GetInt64()
        };
    }
}
