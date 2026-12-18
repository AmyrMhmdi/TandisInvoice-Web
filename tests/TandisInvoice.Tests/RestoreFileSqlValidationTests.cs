using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Collections;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class RestoreFileSqlValidationTests
{
    private static readonly Guid Family=Guid.Parse("321079e5-b5cd-4897-b306-b275116bc414");
    [Fact] public void FileListReaderIsDisposedBeforeDestinationQueries()
    {
        var folder=Path.Combine(Path.GetTempPath(),"TandisRestoreSqlTests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            using var sql=new Connection("");
            var summary=SqlSandboxBackup.InspectUploadedBackup(sql,Path.Combine(folder,"synthetic.bak"),1024,new string('A',64),Family,16,"TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N"),folder,_=>{});
            Assert.NotNull(sql.Reader);Assert.True(sql.Reader.IsClosed);
            Assert.Equal(2,sql.Sql.Count(text=>text.Contains("sys.master_files",StringComparison.Ordinal)));
            Assert.Single(sql.Sql,text=>text.Contains("sys.databases",StringComparison.Ordinal));
            Assert.True(summary.IsolatedPlanPrepared);Assert.False(summary.IsolatedRestoreVerified);Assert.False(summary.CheckDbPassed);
            Assert.True(File.Exists(Path.Combine(folder,"IsolatedRestorePlan.json")));
        }
        finally{if(Path.GetFullPath(folder).StartsWith(Path.Combine(Path.GetTempPath(),"TandisRestoreSqlTests-"),StringComparison.Ordinal))Directory.Delete(folder,true);}
    }
    [Theory][InlineData("")][InlineData("database")][InlineData("checksum")][InlineData("damaged")][InlineData("newer")][InlineData("multiple")][InlineData("verify")][InlineData("files")][InlineData("target")]
    public void OnlyValidBackupProducesAnIsolatedPlanAndNeverRestores(string failure)
    {
        var folder=Path.Combine(Path.GetTempPath(),"TandisRestoreSqlTests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            using var sql=new Connection(failure);RestoreFileSummary? summary=null;
            void Inspect()=>summary=SqlSandboxBackup.InspectUploadedBackup(sql,Path.Combine(folder,"synthetic.bak"),1024,new string('A',64),Family,16,"TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N"),folder,_=>{});
            if(failure.Length==0){Inspect();Assert.NotNull(summary);Assert.True(summary.ChecksumVerified);Assert.False(summary.IsolatedRestoreVerified);Assert.False(summary.CheckDbPassed);Assert.True(File.Exists(Path.Combine(folder,"IsolatedRestorePlan.json")));}
            else {Assert.ThrowsAny<Exception>(Inspect);Assert.False(File.Exists(Path.Combine(folder,"IsolatedRestorePlan.json")));}
            Assert.All(sql.Sql,text=>{foreach(var forbidden in new[]{"RESTORE DATABASE","BACKUP DATABASE","DBCC","WITH REPLACE","INSERT ","UPDATE ","DELETE ","GRANT ","ALTER DATABASE"})Assert.DoesNotContain(forbidden,text);});
            Assert.DoesNotContain(sql.Sql,text=>text.Contains("RESTORE VERIFYONLY",StringComparison.Ordinal)&&failure is "database" or "checksum" or "damaged" or "newer" or "multiple");
        }
        finally{if(Path.GetFullPath(folder).StartsWith(Path.Combine(Path.GetTempPath(),"TandisRestoreSqlTests-"),StringComparison.Ordinal))Directory.Delete(folder,true);}
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void CandidateCheckDbRejectsErrorsWithoutRepair(bool errors)
    {
        using var sql=new Connection(errors?"checkdb":"checkdb-clean");
        if(errors)Assert.Throws<InvalidOperationException>(()=>SqlSandboxBackup.CheckRecoveryCandidate(sql));
        else SqlSandboxBackup.CheckRecoveryCandidate(sql);
        Assert.Single(sql.Sql);Assert.Equal("DBCC CHECKDB WITH NO_INFOMSGS,ALL_ERRORMSGS,TABLERESULTS;",sql.Sql[0]);
        Assert.True(sql.Reader!.IsClosed);
    }
    [Fact] public void CandidateRestoreRequiresExplicitApprovalBeforeAnyConnection()
    {
        var backup=new SqlSandboxBackup(()=>throw new Exception("SQL must not be touched"));
        using var upload=new MemoryStream();
        Assert.Throws<InvalidOperationException>(()=>backup.PrepareRecoveryCandidate(upload,512,new string('A',64),"unused","unused",false,_=>{}));
    }
    private sealed class Connection(string failure):DbConnection
    {
        public string Failure=>failure;public List<string> Sql{get;}=[];public DataTableReader? Reader{get;set;}
        [AllowNull]public override string ConnectionString{get;set;}="";
        public override string Database=>"offline";public override string DataSource=>"offline";public override string ServerVersion=>"16";public override ConnectionState State=>ConnectionState.Open;
        public override void Open()=>throw new NotSupportedException();public override void Close(){}public override void ChangeDatabase(string name)=>throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>throw new NotSupportedException();protected override DbCommand CreateDbCommand()=>new Command(this);
    }
    private sealed class Command(Connection owner):DbCommand
    {
        private readonly Parameters parameters=new();
        [AllowNull]public override string CommandText{get;set;}="";public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}
        protected override DbConnection? DbConnection{get;set;}=owner;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>parameters;
        public override void Cancel(){}public override void Prepare()=>throw new NotSupportedException();protected override DbParameter CreateDbParameter()=>new Parameter();
        private void Record(){if(owner.Reader is {IsClosed:false})throw new InvalidOperationException("An open reader blocks this command when MARS is disabled.");owner.Sql.Add(CommandText);Assert.Equal(600,CommandTimeout);}
        public override object ExecuteScalar(){Record();return owner.Failure=="target"?1:0;}
        public override int ExecuteNonQuery(){Record();if(owner.Failure=="verify")throw new IOException("synthetic verification failure");return 0;}
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            Record();var t=new DataTable();
            if(CommandText.StartsWith("DBCC CHECKDB",StringComparison.Ordinal))
            {
                t.Columns.Add("Error",typeof(int));if(owner.Failure=="checkdb")t.Rows.Add(1);
                owner.Reader=t.CreateDataReader();return owner.Reader;
            }
            if(CommandText.Contains("HEADERONLY",StringComparison.Ordinal))
            {
                foreach(var pair in new Dictionary<string,Type>{{"DatabaseName",typeof(string)},{"FamilyGUID",typeof(Guid)},{"MachineName",typeof(string)},{"ServerName",typeof(string)},{"BackupType",typeof(int)},{"Position",typeof(int)},{"HasBackupChecksums",typeof(bool)},{"IsDamaged",typeof(bool)},{"SoftwareVersionMajor",typeof(int)},{"BackupFinishDate",typeof(DateTime)}})t.Columns.Add(pair.Key,pair.Value);
                object[] row=[owner.Failure=="database"?"Other":"TandisWeb_Sandbox",Family,Environment.MachineName,Environment.MachineName+@"\TANDIS_TEST",1,1,owner.Failure!="checksum",owner.Failure=="damaged",owner.Failure=="newer"?17:16,new DateTime(2026,11,25,10,0,0)];t.Rows.Add(row);if(owner.Failure=="multiple")t.Rows.Add(row);
            }
            else {t.Columns.Add("Type",typeof(string));t.Columns.Add("LogicalName",typeof(string));t.Columns.Add("Size",typeof(long));t.Rows.Add(owner.Failure=="files"?"S":"D","data",1024L);t.Rows.Add("L","log",1024L);}
            owner.Reader=t.CreateDataReader();return owner.Reader;
        }
    }
    private sealed class Parameter:DbParameter
    {
        public override DbType DbType{get;set;}public override ParameterDirection Direction{get;set;}=ParameterDirection.Input;public override bool IsNullable{get;set;}
        [AllowNull]public override string ParameterName{get;set;}="";[AllowNull]public override string SourceColumn{get;set;}="";public override object? Value{get;set;}public override bool SourceColumnNullMapping{get;set;}public override int Size{get;set;}public override void ResetDbType(){}
    }
    private sealed class Parameters:DbParameterCollection
    {
        private readonly List<DbParameter> items=[];
        public override int Count=>items.Count;public override object SyncRoot=>this;
        public override int Add(object value){items.Add((DbParameter)value);return items.Count-1;}
        public override void AddRange(Array values){foreach(var value in values)Add(value!);}public override void Clear()=>items.Clear();
        public override bool Contains(object value)=>items.Contains((DbParameter)value);public override bool Contains(string name)=>IndexOf(name)>=0;
        public override void CopyTo(Array array,int index)=>((ICollection)items).CopyTo(array,index);public override IEnumerator GetEnumerator()=>items.GetEnumerator();
        public override int IndexOf(object value)=>items.IndexOf((DbParameter)value);public override int IndexOf(string name)=>items.FindIndex(p=>p.ParameterName==name);
        public override void Insert(int index,object value)=>items.Insert(index,(DbParameter)value);public override void Remove(object value)=>items.Remove((DbParameter)value);public override void RemoveAt(int index)=>items.RemoveAt(index);public override void RemoveAt(string name)=>RemoveAt(IndexOf(name));
        protected override DbParameter GetParameter(int index)=>items[index];protected override DbParameter GetParameter(string name)=>items[IndexOf(name)];protected override void SetParameter(int index,DbParameter value)=>items[index]=value;protected override void SetParameter(string name,DbParameter value)=>SetParameter(IndexOf(name),value);
    }
}
