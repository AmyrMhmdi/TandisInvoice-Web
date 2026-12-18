using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class SqlBackupOnlyTests
{
    private const string Backup=@"C:\offline-only\database.bak";
    private static readonly Guid Family=Guid.Parse("321079e5-b5cd-4897-b306-b275116bc414");

    [Fact] public void BackupOnlyRequiresApprovalAndStageCallbackBeforeAnyAccess()
    {
        var accessed=false;
        var service=new SqlSandboxBackup(()=>{accessed=true;throw new Exception("Provider must not be called");});
        Assert.Throws<InvalidOperationException>(()=>service.ExecuteBackupOnly("not-accessed","not-accessed",false,(_,_)=>{}));
        Assert.Throws<InvalidOperationException>(()=>service.ExecuteBackupOnly("not-accessed","not-accessed",true,null));
        Assert.False(accessed);
    }

    [Fact] public void OperatorSelectsOnlyExplicitBackupOnlyModeAndKeepsLegacyModes()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var source=File.ReadAllText(Path.Combine(root,"tools/TandisInvoice.SandboxDraftCheck/BackupRestoreOperator.cs"));
        const string selection="if(args is [\"--backup-restore-operator\",\"--backup-only-session\",var root,var service])";
        Assert.Contains(selection,source);
        var branch=source[source.IndexOf(selection,StringComparison.Ordinal)..source.IndexOf("if(args.Length==10",StringComparison.Ordinal)];
        Assert.Contains("ExecuteBackupOnly(root,service,true,AwaitApproval)",branch);
        Assert.DoesNotContain(".Execute(",branch);Assert.DoesNotContain("ExecuteReceiptOnly",branch);
        Assert.DoesNotContain("e.Message",branch);Assert.DoesNotContain("e.ToString()",branch);
        foreach(var mode in new[]{"--receipt-only-session","--restore-only-session","--execute-approved","--approval-session"})Assert.Contains(mode,source);
    }

    [Fact] public void BackupOnlySqlVerifiesChecksummedCopyWithoutRestoreOrReceipt()
    {
        using var c=new Connection("");var stages=new List<string>();
        Assert.Equal(Family,SqlSandboxBackup.CreateAndVerifyBackupOnly(c,Backup,Family,stages.Add));
        Assert.Equal(new[]{"Backup","Header","VerifyOnly"},stages);
        Assert.Equal(4,c.Sql.Count);
        Assert.Equal("BACKUP DATABASE [TandisWeb_Sandbox] TO DISK=@file WITH COPY_ONLY,CHECKSUM,STOP_ON_ERROR,NOINIT;",c.Sql[0]);
        Assert.Equal("RESTORE HEADERONLY FROM DISK=@file;",c.Sql[2]);
        Assert.Equal("RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR;",c.Sql[3]);
        AssertNoRestoreSideEffects(c);
    }

    [Theory]
    [InlineData("backup",1)]
    [InlineData("family",2)]
    [InlineData("database",3)]
    [InlineData("checksum",3)]
    [InlineData("damaged",3)]
    [InlineData("multiple",3)]
    [InlineData("verify",4)]
    public void FailureStopsImmediatelyWithoutRetryOrRestore(string failure,int commands)
    {
        using var c=new Connection(failure);
        Assert.ThrowsAny<Exception>(()=>SqlSandboxBackup.CreateAndVerifyBackupOnly(c,Backup,Family));
        Assert.Equal(commands,c.Sql.Count);Assert.Single(c.Sql,s=>s.StartsWith("BACKUP DATABASE",StringComparison.Ordinal));
        AssertNoRestoreSideEffects(c);
    }

    [Fact] public void DatabaseOnlyResultCannotClaimRecoveryOrIncludeExternalFiles()
    {
        var result=new SqlDatabaseBackupResult(Guid.NewGuid(),Backup,new string('A',64),DateTimeOffset.UnixEpoch);
        Assert.Equal("DATABASE-ONLY",result.Coverage);
        Assert.False(result.RestoreVerified);Assert.False(result.CheckDbPassed);Assert.False(result.ReceiptCreated);
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.False(json.RootElement.GetProperty("RestoreVerified").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("ReceiptId",out _));
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var source=File.ReadAllText(Path.Combine(root,"src/TandisInvoice.Infrastructure/Backup/SqlDatabaseBackup.cs"));
        foreach(var forbidden in new[]{"RESTORE DATABASE","DBCC CHECKDB","INSERT dbo.","CREATE DATABASE","GRANT ","ExecuteReceiptOnly","Open(restore)"})Assert.DoesNotContain(forbidden,source);
        Assert.Contains("CheckPaths();CheckProtectedAcl(folder",source);
        Assert.Contains("Immediate source database family guard failed.",source);
    }

    private static void AssertNoRestoreSideEffects(Connection c)
    {
        foreach(var sql in c.Sql)
            foreach(var forbidden in new[]{"RESTORE DATABASE","CREATE DATABASE","ALTER DATABASE","DBCC","INSERT ","UPDATE ","DELETE ","GRANT ","REPLACE"})Assert.DoesNotContain(forbidden,sql);
    }

    // In-memory ADO.NET doubles only; no connection, filesystem backup or SQL execution.
    private sealed class Connection(string failure):DbConnection
    {
        public string Failure=>failure;
        public List<string> Sql {get;}=[];
        [AllowNull] public override string ConnectionString {get;set;}="";
        public override string Database=>"TandisWeb_Sandbox";
        public override string DataSource=>"offline";
        public override string ServerVersion=>"16";
        public override ConnectionState State=>ConnectionState.Open;
        public override void Open()=>throw new NotSupportedException();
        public override void Close(){}
        public override void ChangeDatabase(string name)=>throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>throw new NotSupportedException();
        protected override DbCommand CreateDbCommand()=>new Command(this);
    }
    private sealed class Command(Connection owner):DbCommand
    {
        private readonly Parameters parameters=new();
        [AllowNull] public override string CommandText {get;set;}="";
        public override int CommandTimeout {get;set;}
        public override CommandType CommandType {get;set;}
        public override bool DesignTimeVisible {get;set;}
        public override UpdateRowSource UpdatedRowSource {get;set;}
        protected override DbConnection? DbConnection {get;set;}=owner;
        protected override DbTransaction? DbTransaction {get;set;}
        protected override DbParameterCollection DbParameterCollection=>parameters;
        public override void Cancel(){}
        public override void Prepare()=>throw new NotSupportedException();
        protected override DbParameter CreateDbParameter()=>new Parameter();
        private void Record()
        {
            owner.Sql.Add(CommandText);Assert.Equal(600,CommandTimeout);
            if(CommandText.Contains("@file",StringComparison.Ordinal))Assert.Equal(Backup,parameters["@file"].Value);
        }
        public override int ExecuteNonQuery()
        {
            Record();
            if(owner.Failure=="backup"&&CommandText.StartsWith("BACKUP",StringComparison.Ordinal)||owner.Failure=="verify"&&CommandText.StartsWith("RESTORE VERIFYONLY",StringComparison.Ordinal))throw new InvalidOperationException("offline injected failure");
            return 0;
        }
        public override object ExecuteScalar(){Record();return owner.Failure=="family"?Guid.Empty:Family;}
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            Record();var table=new DataTable();
            foreach(var name in new[]{"DatabaseName","MachineName","ServerName"})table.Columns.Add(name,typeof(string));
            table.Columns.Add("BackupType",typeof(int));table.Columns.Add("Position",typeof(int));
            foreach(var name in new[]{"IsCopyOnly","HasBackupChecksums","IsDamaged"})table.Columns.Add(name,typeof(bool));
            table.Columns.Add("FamilyGUID",typeof(Guid));
            var row=new object[]{owner.Failure=="database"?"OtherDatabase":"TandisWeb_Sandbox",Environment.MachineName,Environment.MachineName+@"\TANDIS_TEST",1,1,true,owner.Failure!="checksum",owner.Failure=="damaged",Family};
            table.Rows.Add(row);if(owner.Failure=="multiple")table.Rows.Add(row);
            return table.CreateDataReader();
        }
    }
    private sealed class Parameter:DbParameter
    {
        public override DbType DbType {get;set;}
        public override ParameterDirection Direction {get;set;}=ParameterDirection.Input;
        public override bool IsNullable {get;set;}
        [AllowNull] public override string ParameterName {get;set;}="";
        [AllowNull] public override string SourceColumn {get;set;}="";
        public override object? Value {get;set;}
        public override bool SourceColumnNullMapping {get;set;}
        public override int Size {get;set;}
        public override void ResetDbType(){}
    }
    private sealed class Parameters:DbParameterCollection
    {
        private readonly List<DbParameter> items=[];
        public override int Count=>items.Count;public override object SyncRoot=>this;
        public override int Add(object value){items.Add((DbParameter)value);return items.Count-1;}
        public override void AddRange(Array values){foreach(var value in values)Add(value!);}
        public override void Clear()=>items.Clear();
        public override bool Contains(object value)=>items.Contains((DbParameter)value);
        public override bool Contains(string name)=>IndexOf(name)>=0;
        public override void CopyTo(Array array,int index)=>((ICollection)items).CopyTo(array,index);
        public override IEnumerator GetEnumerator()=>items.GetEnumerator();
        public override int IndexOf(object value)=>items.IndexOf((DbParameter)value);
        public override int IndexOf(string name)=>items.FindIndex(p=>p.ParameterName==name);
        public override void Insert(int index,object value)=>items.Insert(index,(DbParameter)value);
        public override void Remove(object value)=>items.Remove((DbParameter)value);
        public override void RemoveAt(int index)=>items.RemoveAt(index);
        public override void RemoveAt(string name)=>RemoveAt(IndexOf(name));
        protected override DbParameter GetParameter(int index)=>items[index];
        protected override DbParameter GetParameter(string name)=>items[IndexOf(name)];
        protected override void SetParameter(int index,DbParameter value)=>items[index]=value;
        protected override void SetParameter(string name,DbParameter value)=>SetParameter(IndexOf(name),value);
    }
}
