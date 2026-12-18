using System.Security.Principal;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

// This executable is not registered in the API. No SQL connection without an
// explicit operator flag AND the dedicated, non-admin Windows identity.
if(args.FirstOrDefault()=="--backup-restore-operator")return BackupRestoreOperator.Run(args);
if(args is ["--rollback-lifecycle",var lifecycleId,var lifecycleRevision,var lifecycleMarker,var lifecycleKey])
    return LifecycleRollback.Run(lifecycleId,lifecycleRevision,lifecycleMarker,lifecycleKey);
var verifyOnly = args is ["--verify-permissions"];
var reopenOnly = args is ["--reopen-existing"];
var retryOnly = args is ["--retry-existing"];
if (!verifyOnly && !reopenOnly && !retryOnly && args is not ["--execute-synthetic"])
{
    Console.WriteLine("NOT RUN: --verify-permissions or --reopen-existing are read-only; --execute-synthetic needs separate write approval.");
    return 2;
}

try
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    using var identity = WindowsIdentity.GetCurrent();
    var expected = Environment.MachineName + @"\TandisSandboxRunner";
    Require(identity.IsAuthenticated && string.Equals(identity.Name, expected, StringComparison.OrdinalIgnoreCase),
        "Run as the dedicated local TandisSandboxRunner Windows account; do not use /netonly.");
    Require(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), "Windows administrator token rejected.");

    using (var connection = new SqlConnection(SandboxDraftSqlStore.ConnectionString))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 10;
        command.CommandText = """
            IF DB_NAME()<>N'TandisWeb_Sandbox'
             OR CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))<>N'TANDIS_TEST'
             OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>HOST_NAME()
             OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport'))<>N'Shared memory'
             OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
             OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')) NOT IN (N'NTLM',N'KERBEROS')
             OR ORIGINAL_LOGIN()<>@identity OR SUSER_SNAME()<>@identity
             OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),1)<>0
             THROW 51500,N'Local Windows-authenticated sandbox identity required.',1;
            IF @verifyPermissions=1
            BEGIN
            IF ISNULL(IS_SRVROLEMEMBER('sysadmin'),1)<>0
             OR ISNULL(IS_SRVROLEMEMBER('securityadmin'),1)<>0
             OR ISNULL(HAS_PERMS_BY_NAME(NULL,NULL,'CONTROL SERVER'),1)<>0
             OR EXISTS(SELECT 1 FROM sys.fn_my_permissions(NULL,'SERVER') WHERE permission_name<>N'CONNECT SQL')
             OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'),1)<>0
             OR ISNULL(IS_ROLEMEMBER('db_owner'),1)<>0
             OR ISNULL(IS_ROLEMEMBER('db_securityadmin'),1)<>0
             OR ISNULL(IS_ROLEMEMBER('db_ddladmin'),1)<>0
             OR ISNULL(IS_ROLEMEMBER('TandisSandboxDraftApplication'),0)<>1
             OR EXISTS(SELECT 1 FROM sys.user_token WHERE type=N'DATABASE ROLE' AND name NOT IN (N'public',N'TandisSandboxDraftApplication'))
             THROW 51501,N'Least-privileged draft role required; elevated SQL context rejected.',1;
            IF ISNULL(HAS_PERMS_BY_NAME('dbo.OpenSandboxDraftTransaction','OBJECT','EXECUTE'),0)<>1
             OR ISNULL(HAS_PERMS_BY_NAME('dbo.ReadSandboxInvoice','OBJECT','EXECUTE'),0)<>1
             OR ISNULL(HAS_PERMS_BY_NAME('dbo.ReadSandboxDraftRequest','OBJECT','EXECUTE'),0)<>1
             OR ISNULL(HAS_PERMS_BY_NAME('dbo.SaveSandboxDraft','OBJECT','EXECUTE'),0)<>1
             OR ISNULL(HAS_PERMS_BY_NAME('dbo.AllocateSandboxPersistenceId','OBJECT','EXECUTE'),0)<>0
             OR (SELECT COUNT(*) FROM sys.procedures WHERE schema_id=SCHEMA_ID('dbo') AND HAS_PERMS_BY_NAME(N'dbo.'+name,'OBJECT','EXECUTE')=1)<>4
             THROW 51502,N'Controlled procedure permissions mismatch.',1;
            END;
            SELECT 1;
            """;
        command.Parameters.Add("@identity", System.Data.SqlDbType.NVarChar, -1).Value = identity.Name;
        command.Parameters.Add("@verifyPermissions", System.Data.SqlDbType.Bit).Value = verifyOnly;
        Require(Convert.ToInt32(command.ExecuteScalar()) == 1, "SQL identity guard failed.");
        // Metadata-only permission probes. No direct SELECT/DML is attempted.
        if (verifyOnly)
        {
        command.Parameters.Clear();
        command.CommandText = "SELECT ISNULL(HAS_PERMS_BY_NAME(@object,'OBJECT',@permission),0)";
        command.Parameters.Add("@object", System.Data.SqlDbType.NVarChar, 128);
        command.Parameters.Add("@permission", System.Data.SqlDbType.NVarChar, 32);
        foreach (var table in new[] { "Invoices", "InvoiceItems", "InvoiceReplacements", "AuditLogs", "InvoiceStatusHistory", "SandboxDraftRequests", "CompanySettings" })
        foreach (var permission in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "ALTER", "REFERENCES", "TAKE OWNERSHIP" })
        {
            command.Parameters["@object"].Value = "dbo." + table;
            command.Parameters["@permission"].Value = permission;
            Require(Convert.ToInt32(command.ExecuteScalar()) == 0, $"Unexpected {permission} permission on {table}.");
        }
        }
    }

    if (verifyOnly)
    {
        Console.WriteLine($"PASS: {identity.Name}; Windows authentication; local TANDIS_TEST/TandisWeb_Sandbox; draft role only; exactly 4 procedure EXEC permissions; 49 direct table permissions denied. No data writes.");
        return 0;
    }

    var store = new SandboxDraftSqlStore(() => new SqlConnection(), enabled: true);
    var application = new SandboxDraftSaveApplication(store);
    var request = new InvoiceDocument
    {
        Date = new(2026, 11, 15), TaxBasisPoints = 1000, SaleType = SaleType.Cash,
        Customer = new() { Name = "DEMO خریدار ساختگی", County = "DEMO شهرستان تاریخی" },
        CompanySnapshotJson = "{ \"CompanyName\": \"DEMO\", \"County\": \"DEMO legacy\", \"BankName\": \"DEMO bank\" }",
        Notes = "DEMO - FIRST SANDBOX DRAFT CHECK - synthetic only",
        Items = [new() { ProductName = "DEMO کالای ساختگی", Unit = "عدد", QuantityMicros = 1_234_567,
            UnitPriceRials = 1_000_000, DiscountRials = 34_567 }]
    };
    var key = Guid.Parse("3207183c-8ef4-4708-bcdd-1550a34c0051");
    if (retryOnly)
    {
        SqlConnection.ClearAllPools();
        var before = store.Atomic(transaction => transaction.Read(1))
            ?? throw new InvalidOperationException("Existing ID 1 missing; no retry attempted.");
        var response = application.SaveDraft(key, request, identity.Name, DateTimeOffset.UtcNow);
        Require(response.Id == 1 && DraftStorageJson.Encode(response) == DraftStorageJson.Encode(before.Document),
            "Same-key retry did not return the original ID 1 document.");
        SqlConnection.ClearAllPools();
        var after = store.Atomic(transaction => transaction.Read(1))
            ?? throw new InvalidOperationException("Existing ID 1 missing after retry.");
        Require(DraftStorageJson.Encode(before) == DraftStorageJson.Encode(after), "Retry changed document or metadata.");
        Console.WriteLine("PASS: same existing request key replayed ID 1, revision 0; complete document and metadata unchanged.");
        return 0;
    }
    if (reopenOnly)
    {
        SqlConnection.ClearAllPools();
        var existing = store.Atomic(transaction => transaction.Read(1))
            ?? throw new InvalidOperationException("Existing synthetic draft ID 1 is missing.");
        var expectedExisting = request with { Id = 1, Revision = 0, Totals = InvoiceCalculator.Calculate(request) };
        Require(DraftStorageJson.Encode(existing.Document) == DraftStorageJson.Encode(expectedExisting),
            "Reopened header/items/totals/snapshots differ from the original synthetic draft.");
        Require(existing.Document.Totals.Final == 1_320_000 && existing.Document.Replacements.Count == 0,
            "Unexpected totals/replacements.");
        Console.WriteLine("PASS: fresh read-only reopen of existing ID 1; exact header/items/snapshots/totals; revision 0; 1320000 IRR; empty replacements. No save or retry executed.");
        return 0;
    }
    var saved = application.SaveDraft(key, request, identity.Name, DateTimeOffset.UtcNow);
    var expectedDocument = request with { Id = saved.Id, Revision = 0, Totals = InvoiceCalculator.Calculate(request) };
    Require(saved.Id > 0 && saved.Status == InvoiceStatus.Draft && saved.InvoiceNumber is null
        && saved.Revision == 0 && saved.Totals.Final == 1_320_000, "Saved identity/revision/number/totals mismatch.");
    Require(DraftStorageJson.Encode(saved) == DraftStorageJson.Encode(expectedDocument), "Saved content differs from expected Core document.");
    SqlConnection.ClearAllPools(); // Test-process only: force a fresh physical reopen connection.
    var first = store.Atomic(transaction => transaction.Read(saved.Id)) ?? throw new InvalidOperationException("Saved draft could not reopen.");
    Require(DraftStorageJson.Encode(first.Document) == DraftStorageJson.Encode(saved), "Reopened content mismatch.");
    var replay = application.SaveDraft(key, request, identity.Name, DateTimeOffset.UtcNow);
    Require(DraftStorageJson.Encode(replay) == DraftStorageJson.Encode(saved), "Idempotent response mismatch.");
    SqlConnection.ClearAllPools();
    var reopened = store.Atomic(transaction => transaction.Read(saved.Id)) ?? throw new InvalidOperationException("Replay draft could not reopen.");
    Require(DraftStorageJson.Encode(reopened) == DraftStorageJson.Encode(first), "Replay changed document, metadata or item timestamps.");
    Console.WriteLine($"PASS: synthetic invoice Id={saved.Id}; revision=0; finalRials=1320000; exact save/reopen/retry preserved. Observer must verify counter and single audit/history/request.");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine("FAIL: " + error.Message + " STOP; no automatic rerun or cleanup.");
    return 1;
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
