using System.Text.Json;
using System.Text.Json.Nodes;
namespace TandisInvoice.Core.Invoicing;
// Immutable presentation metadata in the existing issued seller snapshot, not invoice date/number.
public static class InvoicePrintFormat
{
    public const string VersionKey="TandisPrintFormatVersion";
    public static string StampNewIssue(string snapshot)
    {
        var value=JsonNode.Parse(snapshot) as JsonObject??throw new DataValidationException("snapshot فروشنده معتبر نیست.");
        value[VersionKey]=2;return value.ToJsonString();
    }
    public static bool HideSupplementaryFields(string snapshot)
    {
        try{
            using var json=JsonDocument.Parse(snapshot);
            if(json.RootElement.ValueKind!=JsonValueKind.Object||!json.RootElement.TryGetProperty(VersionKey,out var marker))return false;
            if(marker.ValueKind!=JsonValueKind.Number||!marker.TryGetInt32(out var version)||version is not (1 or 2))throw new DataValidationException("نسخهٔ قالب چاپ پشتیبانی نمی‌شود.");
            return version==2;
        }catch(JsonException){return false;} // Existing malformed legacy snapshots retain the existing projection warning.
    }
}
