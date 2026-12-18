using System.IO;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class IndependentInvoiceCorrectionTests
{
    private static CorrectionEligibility Eligible => new(InvoiceStatus.Issued,true,false,true,false,
        new(2026,1,1),"اعلام شده",true,new(2026,10,25));

    [Theory]
    [InlineData("اعلام شده",true)][InlineData("اعلام نشده",true)][InlineData("",false)]
    public void DefaultPolicyIsIndependentOfTaxHistory(string status,bool everReported)
        => Assert.True(InvoiceCorrectionPolicy.Default.Access(Eligible with {TaxStatus=status,EverReported=everReported}).Allowed);

    [Theory]
    [InlineData("cancelled")][InlineData("draft")][InlineData("incomplete")][InlineData("conflict")][InlineData("imported")]
    public void DefaultPolicyProtectsUnsafeSources(string kind)
    {
        var source=kind switch
        {
            "cancelled"=>Eligible with {Status=InvoiceStatus.Cancelled},"draft"=>Eligible with {Status=InvoiceStatus.Draft},
            "incomplete"=>Eligible with {Complete=false},"conflict"=>Eligible with {NumberConflict=true},
            _=>Eligible with {ApplicationIssued=false,VerifiedImported=true}
        };
        Assert.False(InvoiceCorrectionPolicy.Default.Access(source).Allowed);
    }

    [Fact]
    public void IncompleteApplicationInvoiceRemainsReadOnlyWithoutDatabaseChanges()
    {
        using var f=new RevisionFixture();
        var id=(long)f.Sql("INSERT INTO Invoices(InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES('101','Incomplete','2026-10-25'); SELECT last_insert_rowid()")!;
        f.Sql($"UPDATE Invoices SET Status='Issued',IssuedAt='2026-10-25T12:00:00Z' WHERE Id={id}; INSERT INTO AuditLogs(EntityType,EntityId,Action) VALUES('Invoice','{id}','InvoiceIssued')");
        var hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        Assert.False(f.Corrections.Access(id).Allowed);
        Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Invoices.Get(id),"Incomplete source",true));
        Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Empty(f.Corrections.History(id));
    }

    [Fact]
    public void FutureTaxAgeAndVerifiedImportRulesAreSmallPolicyChanges()
    {
        Assert.False(new InvoiceCorrectionPolicy(RequireUnreported:true).Access(Eligible).Allowed);
        Assert.False(new InvoiceCorrectionPolicy(RequireUnreported:true).Access(Eligible with {TaxStatus="اعلام نشده"}).Allowed);
        Assert.True(new InvoiceCorrectionPolicy(RequireUnreported:true).Access(Eligible with {TaxStatus="اعلام نشده",EverReported=false}).Allowed);
        Assert.False(new InvoiceCorrectionPolicy(MaximumAgeDays:30).Access(Eligible).Allowed);
        Assert.True(new InvoiceCorrectionPolicy(MaximumAgeDays:30).Access(Eligible with {InvoiceDate=Eligible.Today.AddDays(-30)}).Allowed);
        var imported=Eligible with {ApplicationIssued=false,VerifiedImported=true};
        Assert.True(new InvoiceCorrectionPolicy(AllowVerifiedImports:true).Access(imported).Allowed);
        Assert.False(new InvoiceCorrectionPolicy(AllowVerifiedImports:true).Access(imported with {VerifiedImported=false}).Allowed);
    }

    [Fact]
    public void EditableFieldsCanBeRestrictedWithoutChangingPersistence()
    {
        using var f=new RevisionFixture();
        var service=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,policy:new(EditableFields:InvoiceCorrectionFields.Notes));
        Assert.Throws<DataValidationException>(()=>service.Correct(f.Change(),"Disallowed item change",true));
        Assert.Empty(service.History(f.Original.Id));
        var corrected=service.Correct(f.Original with {Notes="Only notes"},"Allowed note",true);
        Assert.Equal(f.Original.Totals,corrected.Totals);Assert.Equal("Only notes",corrected.Notes);
        Assert.Single(service.History(corrected.Id));
        Assert.Throws<DataValidationException>(()=>InvoiceCorrectionPolicy.Default.Prepare(corrected,corrected with {TaxBasisPoints=0}));
        Assert.Equal(0,new InvoiceCorrectionPolicy(EditableFields:InvoiceCorrectionFields.TaxRate).Prepare(corrected,corrected with {TaxBasisPoints=0}).TaxBasisPoints);
    }

    [Theory]
    [InlineData("Reported")][InlineData("Unknown")][InlineData("NotReported")]
    public void PreviouslySyncedCorrectionPreservesEveryTaxAndSyncRecord(string state)
    {
        using var f=new RevisionFixture(state);using var template=new ExcelPilotFixture(false);
        var workbook=Path.Combine(f.Files.OutputDirectory,"independent.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);sync.Synchronize(f.Original.Id);
        BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);
        if(state=="Reported")
        {
            var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);
            var row=new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single();
            workflow.SetTaxStatus(row,"اعلام شده",row.Status,true);
        }
        var sql="SELECT json_group_array(json_object('kind',Kind,'id',RecordId,'status',Status,'ever',EverReported)) FROM InvoiceReportingStates";
        var tax=f.Sql(sql);var audit=f.Sql("SELECT group_concat(DetailsJson) FROM AuditLogs WHERE Action LIKE '%Tax%'");
        var oldReview=f.Sql("SELECT group_concat(State||Evidence) FROM InvoiceTaxReview");
        var oldSync=JsonSerializer.Serialize(sync.Get(f.Original.Id));var oldConnection=JsonSerializer.Serialize(sync.Connection());
        var hash=ExcelPilotFixture.Hash(workbook);
        var result=f.Corrections.Correct(f.Change(),"Independent of reporting",true);
        Assert.Equal(tax,f.Sql(sql));Assert.Equal(audit,f.Sql("SELECT group_concat(DetailsJson) FROM AuditLogs WHERE Action LIKE '%Tax%'"));
        Assert.Equal(oldReview,f.Sql("SELECT group_concat(State||Evidence) FROM InvoiceTaxReview"));
        Assert.Equal(oldSync,JsonSerializer.Serialize(sync.Get(result.Id)));Assert.Equal(oldConnection,JsonSerializer.Serialize(sync.Connection()));
        Assert.Equal(hash,ExcelPilotFixture.Hash(workbook));Assert.Single(f.Corrections.History(result.Id));
        var manifest=BackupPackage.ReadVerified(f.Corrections.History(result.Id)[0].BackupPath);
        Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);Assert.Empty(manifest.UnavailableArtifacts!);
        Assert.Equal("Database",Assert.Single(manifest.Files).Kind);
        var summary=new SqliteInvoiceSummaryReader(f.Factory).List();Assert.Single(summary.Rows);Assert.Equal(result.Totals.Final,summary.ValidTotal);
        Assert.Equal(result.Items[0].UnitPriceRials,f.Invoices.LastSalePrices(result.Customer.CustomerId!.Value)[result.Items[0].ProductId!.Value].UnitPriceRials);
    }

    [Theory]
    [InlineData("missing")][InlineData("locked")][InlineData("changed")]
    public void UnavailableLegacyWorkbookDoesNotBlockVerifiedSqliteCheckpoint(string kind)
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);
        var workbook=Path.Combine(f.Files.OutputDirectory,"legacy.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);sync.Synchronize(f.Original.Id);
        var job=JsonSerializer.Serialize(sync.Get(f.Original.Id));
        if(kind=="missing")File.Move(workbook,Path.Combine(f.Files.OutputDirectory,"untouched-original.xlsx"));
        if(kind=="changed")File.WriteAllText(workbook,"Externally changed fixture, never overwritten");
        using var held=kind=="locked" ? new FileStream(workbook,FileMode.Open,FileAccess.ReadWrite,FileShare.None) : null;
        Assert.Throws<DataValidationException>(()=>f.Backups.Create()); // Full backup stays strict.
        var result=f.Corrections.Correct(f.Change(),"SQLite authority",true);
        var history=Assert.Single(f.Corrections.History(result.Id));var manifest=BackupPackage.ReadVerified(history.BackupPath);
        Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);Assert.Empty(manifest.UnavailableArtifacts!);
        Assert.Equal("Database",Assert.Single(manifest.Files).Kind);Assert.Equal(job,JsonSerializer.Serialize(sync.Get(result.Id)));
        var restore=f.Backups.RestoreIsolated(history.BackupPath);var paths=RestoreReview.OpenPaths(restore.RootDirectory);
        var factory=new SqliteConnectionFactory(paths);var restored=new SqliteInvoiceStore(factory).Get(result.Id);
        Assert.Equal(JsonSerializer.Serialize(history.Before),JsonSerializer.Serialize(restored));
        Assert.False(new SqliteInvoiceCorrectionStore(factory).Access(restored.Id).Allowed);
        Assert.Throws<DataValidationException>(()=>new SqliteInvoiceStore(factory).Issue(restored with {Id=0,Status=InvoiceStatus.Draft},"101"));
        Assert.Contains("SQLite",restore.Report);
    }

    [Fact]
    public void CheckpointDoesNotReplaceFullBackupOrGetPrunedByFullRetention()
    {
        using var f=new RevisionFixture();f.Corrections.Correct(f.Change(),"Checkpoint",true);
        var path=f.Corrections.History(f.Original.Id)[0].BackupPath;
        f.Backups.SaveOptions(new(Path.Combine(f.Root,"Backups"),KeepLast:2,Automatic:true));
        Assert.NotNull(f.Backups.CreateIfDue());Assert.Null(f.Backups.CreateIfDue());
        f.Backups.Create();f.Backups.Create();Assert.True(Directory.Exists(path));
        Assert.Equal(2,Directory.GetDirectories(Path.Combine(f.Root,"Backups"),"TandisBackup-*")
            .Count(p=>BackupPackage.ReadVerified(p).Purpose=="Full"));
    }

    [Fact]
    public void UnsafeLegacyPathsDoNotEnterTheSqliteCorrectionCheckpoint()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);
        var workbook=Path.Combine(f.Files.OutputDirectory,"safe.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);sync.Synchronize(f.Original.Id);
        var second=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null},"101");
        f.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt) VALUES({second.Id},'Failed','outside.xlsx','','Legacy')");
        f.Corrections.Correct(f.Change(),"Preserve available artifacts",true);
        var manifest=BackupPackage.ReadVerified(f.Corrections.History(f.Original.Id)[0].BackupPath);
        Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);Assert.Equal("Database",Assert.Single(manifest.Files).Kind);
        Assert.Empty(manifest.UnavailableArtifacts!);
    }

    [Fact]
    public void ExistingManifestWithoutScopeFieldsStillVerifiesAsAFullBackup()
    {
        using var f=new RevisionFixture();var backup=f.Backups.Create();var path=Path.Combine(backup.Directory,"manifest.json");
        var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("Purpose");json.Remove("UnavailableArtifacts");File.WriteAllText(path,json.ToJsonString());
        File.WriteAllText(Path.Combine(backup.Directory,"manifest.sha256"),BackupPackage.Hash(path));
        Assert.Equal("Full",BackupPackage.ReadVerified(backup.Directory).Purpose);
    }

    [Fact]
    public void DeliberateLegacyExportAndCorrectionCannotPublishDifferentVersionsConcurrently()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);
        var workbook=Path.Combine(f.Files.OutputDirectory,"concurrent.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);var blocked=false;
        sync.Checkpoint=phase=>
        {
            if(phase!="Prepared")return;
            Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Change(),"Concurrent",true));blocked=true;
        };
        Assert.Equal(ExcelSyncState.Completed,sync.Synchronize(f.Original.Id).State);Assert.True(blocked);
        var hash=ExcelPilotFixture.Hash(workbook);f.Corrections.Correct(f.Change(),"After export",true);
        Assert.Equal(hash,ExcelPilotFixture.Hash(workbook));Assert.Throws<DataValidationException>(()=>sync.Synchronize(f.Original.Id));
    }
}
