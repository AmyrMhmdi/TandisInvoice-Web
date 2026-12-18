using System.IO;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.Tests;
public sealed class BackupAuthoritativeHistoricalRecoveryTests
{
    private static RecoveryReservation R(long n,RecoveryReservationKind kind=RecoveryReservationKind.Issued)=>new(n,kind);
    private static ExcelImportPlan Plan(int start,int count=2200,string name="same.xlsx")
    {using var bytes=new MemoryStream();ExcelImportCapacityTests.Workbook(bytes,count,firstNumber:start);return ExcelImportPlanning.Prepare(bytes.ToArray(),name,false);}
    private static ExcelPersistentState State(RecoveryNumberPlan plan,string? connection=null)=>new(new(0,null,null,null),[],[],[],[],[],null)
    {
        Reserved=plan.Reservations.Select(r=>new HistoricalNumberRow(r.Number)).ToArray(),
        FinalizedReserved=plan.Reservations.Where(r=>r.Kind!=RecoveryReservationKind.Historical).Select(r=>new HistoricalNumberRow(r.Number)).ToArray(),
        VerifiedConnectionSources=connection is null?[]:[connection]
    };
    [Fact] public void ImportIssueRestoreAndSameOrDifferentWorkbookReimportKeepsOnlyFinalizedReservations()
    {
        var imported=Plan(3000);var before=imported.Rows.Select(r=>R(long.Parse(r.NumberKey),RecoveryReservationKind.Historical)).Concat([R(2141),R(2142),R(2143),R(2144)]);
        var recovered=RecoveryNumberPolicy.Reconcile(before,[R(2141)],true,5200,2142);
        Assert.True(recovered.Reconciled);Assert.Equal(2145,recovered.NextNumber);Assert.Equal(4,recovered.Reservations.Count);
        Assert.All(recovered.Reservations.Where(r=>r.Number>2141),r=>Assert.Equal(RecoveryReservationKind.Missing,r.Kind));
        Assert.Empty(ExcelImportPlanning.ConflictingNumbers(imported,State(recovered)));
        Assert.Empty(ExcelImportPlanning.ConflictingNumbers(Plan(3000,name:"another.xlsx"),State(recovered)));
        Assert.Empty(ExcelImportPlanning.ConflictingNumbers(Plan(6000),State(recovered)));
        Assert.Equal(2200,imported.Rows.Length);Assert.Equal(ExcelImportPlanning.PlanDigest(imported),imported.Digest);
        var repeated=RecoveryNumberPolicy.Reconcile(recovered.Reservations,[R(2141)],true,recovered.NextNumber,2142);
        Assert.Equal(2145,repeated.NextNumber);Assert.Equal(4,repeated.Reservations.Count);
    }
    [Fact] public void FinalizedAndReconstructedNumbersCannotBeImportedEvenWithVerifiedConnectionHash()
    {
        var workbook=Plan(5200,5);var plan=RecoveryNumberPolicy.Reconcile([R(5199),R(5200),R(5201,RecoveryReservationKind.Reconstructed)],[R(5199)],true,5202,2142);
        Assert.Equal(5202,plan.NextNumber);
        Assert.Equal(new[]{"5200","5201"},ExcelImportPlanning.ConflictingNumbers(workbook,State(plan,workbook.SourceSha256)));
        RecoveryNumberPolicy.RequireReconstruction(plan,5200,false,"operator","paper");
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.RequireReconstruction(plan,5200,true,"operator","paper"));
    }
    [Fact] public void BackupHistoricalRowsRemainReservedWithoutRaisingCounterAndDifferentFinalOwnershipRejects()
    {
        var plan=RecoveryNumberPolicy.Reconcile([R(2141)],[R(2141),R(5199,RecoveryReservationKind.Historical)],true,9000,2142);
        Assert.True(plan.Reconciled);Assert.Equal(2142,plan.NextNumber);Assert.Contains(plan.Reservations,r=>r.Number==5199);
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.Reconcile([R(5199)],[R(5199,RecoveryReservationKind.Historical)],true,5200,2142));
        Assert.False(RecoveryNumberPolicy.Reconcile([R(2141)],[R(2141),R(2142)],true,9000,2142).Reconciled);
    }
    [Theory]
    [InlineData(true,"Issued",null,false,false,RecoveryReservationKind.Issued)]
    [InlineData(true,"Cancelled",null,false,false,RecoveryReservationKind.Issued)]
    [InlineData(true,"Issued","Present",true,false,RecoveryReservationKind.Reconstructed)]
    [InlineData(false,"Cancelled","Missing",false,false,RecoveryReservationKind.Missing)]
    [InlineData(false,null,null,false,true,RecoveryReservationKind.Historical)]
    public void OwnershipClassificationUsesPositiveEvidence(bool invoice,string? status,string? kind,bool claim,bool history,RecoveryReservationKind expected)
        =>Assert.Equal(expected,SqlSandboxBackup.ClassifyRecoveryNumber(invoice,status,kind,claim,history));
    [Theory]
    [InlineData(false,null,null,false,false)]
    [InlineData(false,null,"Historical",false,false)]
    [InlineData(false,null,"Missing",false,false)]
    [InlineData(true,"Draft",null,false,false)]
    [InlineData(true,"Issued",null,false,true)]
    [InlineData(false,null,null,true,false)]
    public void AmbiguousOwnershipNeverReleasesANumber(bool invoice,string? status,string? kind,bool claim,bool history)
        =>Assert.Throws<DataValidationException>(()=>SqlSandboxBackup.ClassifyRecoveryNumber(invoice,status,kind,claim,history));
    [Fact] public void IncompleteOrDisabledEvidenceCannotReenableIssuance()
    {
        Assert.False(RecoveryNumberPolicy.Reconcile([R(2141)],[R(2141)],false,9000,2142).OrdinaryIssuanceAllowed);
        Assert.False(RecoveryNumberPolicy.Reconcile([R(2141)],[R(2141)],true,null,2142).OrdinaryIssuanceAllowed);
        Assert.False(RecoveryNumberPolicy.Reconcile([R(2141)],[R(2141)],true,9000,null).OrdinaryIssuanceAllowed);
    }
    [Fact] public void OriginalFingerprintConflictAndIdenticalSkipEligibilityArePreserved()
    {
        var workbook=Plan(3000,1);var row=workbook.Rows.Single();var state=State(new(true,3001,[R(3000,RecoveryReservationKind.Historical)]));
        var stored=new ExcelHistoricalRow(1,1,row.SourceRow,row.NumberKey,row.Fingerprint,row.Year,row.Period,row.InvoiceNumberOriginal,row.Customer,row.Status,row.Contract,row.Description,row.DateText,row.Net,row.Tax,row.Total,row.Rate,row.RawCellsJson);
        Assert.Empty(ExcelImportPlanning.ConflictingNumbers(workbook,state with{History=[stored]}));
        Assert.Equal(new[]{"3000"},ExcelImportPlanning.ConflictingNumbers(workbook,state with{History=[stored with{Fingerprint=new string('0',64)}]}));
    }
    [Fact] public void MigrationChangesOnlyImportProtectionAndContextWithTransactionAndUnicodeGuards()
    {
        using var stream=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery027.sql");Assert.NotNull(stream);
        using var reader=new StreamReader(stream!);var sql=reader.ReadToEnd();
        Assert.Contains("BEGIN TRANSACTION",sql);Assert.Contains("ROLLBACK TRANSACTION",sql);Assert.Contains("SET QUOTED_IDENTIFIER ON",sql);
        Assert.Contains("RecoveryFinalizedImportGuard027",sql);Assert.Contains("FinalizedReserved",sql);Assert.Contains("sys.crypt_properties",sql);
        Assert.DoesNotContain("CREATE TABLE",sql);Assert.DoesNotContain("GRANT ",sql);Assert.DoesNotContain("ALTER PROCEDURE dbo.CommitSandboxReconstruction",sql);
        Assert.Contains("@ever=CASE WHEN EverReported=1 THEN 1 ELSE @ever END",sql);
    }
}
