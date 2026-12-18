using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace TandisInvoice.Infrastructure.Backup;

// Read-only operator evidence for initial activation, never an issuance permission.
// A fresh proof is required under drain at activation; a prior proof is only historical evidence.
public static class PreActivationLedger
{
    private static readonly string[] ZeroChecks=["InvalidNumberedInvoices","DuplicateInvoiceNumbers","InvoicesWithoutLedger","AuditWithoutLedger","LedgerWithoutIssueAudit","LedgerWithoutInvoice","InvoicesWithoutIssueHistory","HistoryWithoutLedger","HistoricalReservationsWithoutSummary","HistoricalWithoutReservation","HistoricalWithoutSourceProof"];
    private static readonly string[] Triggers=["AuditLogs_AppendOnly","HistoricalImportBatches_Immutable","HistoricalInvoiceSummaries_Immutable","InvoiceStatusHistory_AppendOnly","SandboxInvoiceNumbers_AppendOnly"];
    public static JsonElement Capture(DbConnection connection)
    {
        if(connection.Database!="TandisWeb_Sandbox"&&!Regex.IsMatch(connection.Database,"^TandisWeb_RestoreCheck_[0-9a-f]{32}$"))throw new InvalidOperationException("Unexpected ledger evidence target.");
        using var tx=connection.BeginTransaction(IsolationLevel.Serializable);using var command=connection.CreateCommand();command.Transaction=tx;command.CommandTimeout=15;command.CommandText=Sql;
        var json=command.ExecuteScalar() as string??throw new InvalidOperationException("Ledger evidence missing.");tx.Rollback();return Validate(json);
    }
    public static JsonElement Validate(string json)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        foreach(var name in ZeroChecks)if(!root.TryGetProperty(name,out var value)||!value.TryGetInt64(out var count)||count!=0)throw new InvalidOperationException("Numbering evidence incomplete: "+name);
        if(root.GetProperty("CounterValid").GetInt32()!=1||!Regex.IsMatch(root.GetProperty("EvidenceSha256").GetString()??"","^[A-F0-9]{64}$"))throw new InvalidOperationException("Counter or evidence hash invalid.");
        var protection=root.GetProperty("ProtectionTriggers").EnumerateArray().ToArray();
        if(protection.Length!=Triggers.Length||Triggers.Any(name=>!protection.Any(t=>t.GetProperty("name").GetString()==name&&!t.GetProperty("is_disabled").GetBoolean())))throw new InvalidOperationException("Append-only evidence protections incomplete.");
        return root.Clone();
    }
    private const string Sql="""
SET NOCOUNT ON; SET LOCK_TIMEOUT 2000; SET XACT_ABORT ON;
DECLARE @evidence nvarchar(max),@report nvarchar(max);
SELECT @evidence=(SELECT
 (SELECT Number,InvoiceId FROM dbo.SandboxInvoiceNumbers ORDER BY Number FOR JSON PATH,INCLUDE_NULL_VALUES) Ledger,
 (SELECT Id,Status,InvoiceNumber FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Invoices,
 (SELECT Id,EntityId,DetailsJson FROM dbo.AuditLogs WHERE EntityType=N'Invoice' AND Action=N'InvoiceIssued' ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) IssueAudit,
 (SELECT Id,InvoiceId,NewStatus FROM dbo.InvoiceStatusHistory WHERE NewStatus=N'Issued' ORDER BY Id FOR JSON PATH) IssueHistory,
 (SELECT Id,BatchId,Number,Fingerprint FROM dbo.HistoricalInvoiceSummaries ORDER BY Id FOR JSON PATH) Historical,
 (SELECT Id,SourceSha256,SummarySha256,BackupManifestSha256 FROM dbo.HistoricalImportBatches ORDER BY Id FOR JSON PATH) Sources,
 (SELECT ReceiptId,ManifestHash,StateHash,BackupHash FROM dbo.SandboxExcelCheckpoints WHERE Purpose='Import' ORDER BY ReceiptId FOR JSON PATH) Receipts,
 (SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1 FOR JSON PATH,INCLUDE_NULL_VALUES) Counter
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
;WITH Issued AS (SELECT Id,Status,TRY_CONVERT(bigint,TRANSLATE(InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789')) Number FROM dbo.Invoices WHERE InvoiceNumber IS NOT NULL),
AuditIssue AS (SELECT TRY_CONVERT(bigint,EntityId) InvoiceId,TRY_CONVERT(bigint,TRANSLATE(JSON_VALUE(CASE WHEN ISJSON(DetailsJson)=1 THEN DetailsJson ELSE N'{}' END,'$.InvoiceNumber'),N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789')) Number FROM dbo.AuditLogs WHERE EntityType=N'Invoice' AND Action=N'InvoiceIssued')
SELECT @report=(SELECT DB_NAME() DatabaseName,CONVERT(varchar(36),(SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())) Family,
 CONVERT(varchar(40),SYSUTCDATETIME(),127) ObservedUtc,N'RecordedApplicationAndImportedHistory' Scope,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',@evidence),2) EvidenceSha256,
 (SELECT COUNT(*) FROM Issued) NumberedInvoices,(SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NOT NULL) OwnedLedgerRows,
 (SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId IS NULL) HistoricalLedgerRows,(SELECT COUNT(*) FROM AuditIssue) IssueAuditRows,
 (SELECT COUNT(*) FROM dbo.HistoricalInvoiceSummaries) HistoricalRows,
 (SELECT COUNT(*) FROM Issued i WHERE i.Number IS NULL OR i.Number<=0 OR i.Status NOT IN(N'Issued',N'Cancelled')) InvalidNumberedInvoices,
 (SELECT COUNT(*) FROM (SELECT Number FROM Issued GROUP BY Number HAVING COUNT(*)<>1) d) DuplicateInvoiceNumbers,
 (SELECT COUNT(*) FROM Issued i WHERE NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.Number=i.Number AND n.InvoiceId=i.Id)) InvoicesWithoutLedger,
 (SELECT COUNT(*) FROM AuditIssue a WHERE a.Number IS NULL OR a.InvoiceId IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.Number=a.Number AND n.InvoiceId=a.InvoiceId)) AuditWithoutLedger,
 (SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM AuditIssue a WHERE a.Number=n.Number AND a.InvoiceId=n.InvoiceId)) LedgerWithoutIssueAudit,
 (SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Issued i WHERE i.Id=n.InvoiceId AND i.Number=n.Number)) LedgerWithoutInvoice,
 (SELECT COUNT(*) FROM Issued i WHERE NOT EXISTS(SELECT 1 FROM dbo.InvoiceStatusHistory h WHERE h.InvoiceId=i.Id AND h.NewStatus=N'Issued')) InvoicesWithoutIssueHistory,
 (SELECT COUNT(*) FROM dbo.InvoiceStatusHistory h WHERE h.NewStatus=N'Issued' AND NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId=h.InvoiceId)) HistoryWithoutLedger,
 (SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.HistoricalInvoiceSummaries h WHERE h.Number=n.Number)) HistoricalReservationsWithoutSummary,
 (SELECT COUNT(*) FROM dbo.HistoricalInvoiceSummaries h WHERE NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.Number=h.Number AND n.InvoiceId IS NULL)) HistoricalWithoutReservation,
 (SELECT COUNT(*) FROM dbo.HistoricalInvoiceSummaries h LEFT JOIN dbo.HistoricalImportBatches b ON b.Id=h.BatchId WHERE b.Id IS NULL OR LEN(b.SourceSha256)<>64 OR LEN(b.BackupManifestSha256)<>64 OR NOT EXISTS(SELECT 1 FROM dbo.SandboxExcelCheckpoints p WHERE p.Purpose='Import' AND p.ManifestHash=b.BackupManifestSha256)) HistoricalWithoutSourceProof,
 (SELECT COUNT(*) FROM dbo.CompanySettings WHERE Id=1 AND NextInvoiceNumber>0 AND NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId IS NOT NULL AND n.Number>=NextInvoiceNumber)) CounterValid,
 (SELECT name,is_disabled FROM sys.triggers WHERE parent_id IN(OBJECT_ID(N'dbo.SandboxInvoiceNumbers'),OBJECT_ID(N'dbo.AuditLogs'),OBJECT_ID(N'dbo.InvoiceStatusHistory'),OBJECT_ID(N'dbo.HistoricalInvoiceSummaries'),OBJECT_ID(N'dbo.HistoricalImportBatches')) ORDER BY name FOR JSON PATH) ProtectionTriggers
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
SELECT @report;
""";
}
