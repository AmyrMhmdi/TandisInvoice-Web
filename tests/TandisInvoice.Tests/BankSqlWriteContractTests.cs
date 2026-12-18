using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BankSqlWriteContractTests
{
    private static BankSaveRequest Input()=>new(null,0,"بانک DEMO","","","اطلاعات\0",false);
    private const string Response="{\"Id\":\"9223372036854775807\",\"Revision\":\"0\",\"BankName\":\"bank\",\"IBAN\":\"\",\"CardNumber\":\"\",\"Information\":\"\",\"IsDefault\":true}";

    [Fact]
    public async Task AdapterBindsOnlyProcedureParametersAndAcceptsAuthoritativeDefaultResult()
    {
        var c=new Connection();var store=new IdempotentSandboxBankStore(()=>c,true);var key=Guid.NewGuid();
        var value=await store.SaveOnceAsync(key,Input(),"SERVER\\staff");
        Assert.Equal(SandboxDraftSqlStore.ConnectionString,c.ConnectionString);
        Assert.Equal(CommandType.StoredProcedure,c.Command.CommandType);Assert.Equal("dbo.SaveSandboxBankAccount",c.Command.CommandText);
        Assert.Equal(3,c.Command.Parameters.Count);Assert.Equal(key,c.Command.Parameters["@RequestKey"].Value);
        Assert.Equal(DbType.Guid,c.Command.Parameters["@RequestKey"].DbType);
        Assert.Equal("SERVER\\staff",c.Command.Parameters["@Actor"].Value);Assert.Equal(-1,c.Command.Parameters["@Actor"].Size);
        Assert.Equal(DraftStorageJson.Encode(Input()),c.Command.Parameters["@Payload"].Value);Assert.Equal(-1,c.Command.Parameters["@Payload"].Size);
        Assert.Equal(long.MaxValue,value.Id);Assert.True(value.IsDefault); // SQL first-account rule, not an echo of input false.
        Assert.Equal(1,c.Command.Executions);
    }

    [Theory]
    [InlineData(52201,typeof(DataValidationException))]
    [InlineData(52203,typeof(BankRevisionConflictException))]
    [InlineData(52204,typeof(BankRequestConflictException))]
    public async Task SqlContractErrorsMapToDefinitiveApplicationResults(int number,Type expected)
    {
        var c=new Connection();c.Command.Failure=new SqlFailure(number);
        var store=new IdempotentSandboxBankStore(()=>c,true);
        var error=await Record.ExceptionAsync(()=>store.SaveOnceAsync(Guid.NewGuid(),Input(),"server"));
        Assert.NotNull(error);Assert.Equal(expected,error.GetType());Assert.Equal(1,c.Command.Executions);
    }

    [Fact]
    public async Task UnknownOutcomeNeverRetriesOrCallsLegacyProcedure()
    {
        var calls=0;var c=new Connection();c.Command.Failure=new TimeoutException();
        var store=new IdempotentSandboxBankStore(()=>{calls++;return c;},true);
        await Assert.ThrowsAsync<TimeoutException>(()=>store.SaveOnceAsync(Guid.NewGuid(),Input(),"server"));
        Assert.Equal(1,calls);Assert.Equal(1,c.Command.Executions);Assert.Equal("dbo.SaveSandboxBankAccount",c.Command.CommandText);
    }

    [Fact]
    public async Task ExplicitRetryKeepsExactKeyActorAndNormalizedPayload()
    {
        var commands=new List<Command>();var store=new IdempotentSandboxBankStore(()=>{var c=new Connection();commands.Add(c.Command);return c;},true);
        var key=Guid.NewGuid();await store.SaveOnceAsync(key,Input(),"server");await store.SaveOnceAsync(key,Input(),"server");
        foreach(var name in new[]{"@RequestKey","@Actor","@Payload"})Assert.Equal(commands[0].Parameters[name].Value,commands[1].Parameters[name].Value);
        using var json=JsonDocument.Parse(Assert.IsType<string>(commands[0].Parameters["@Payload"].Value));
        Assert.Equal(JsonValueKind.Null,json.RootElement.GetProperty("Id").ValueKind);
        Assert.Equal("0",json.RootElement.GetProperty("Revision").GetString());
    }

    [Fact]
    public void MigrationKeepsReplayBeforeRevisionAndAtomicWritesWithinTheSharedGate()
    {
        var sql=Sql();var replay=sql.IndexOf("IF @oldActor IS NOT NULL",StringComparison.Ordinal);
        Assert.True(replay<sql.IndexOf("DECLARE @idText",StringComparison.Ordinal));
        Assert.Contains("DATALENGTH(@oldPayload)<>DATALENGTH(@Payload)",sql);
        Assert.Contains("CONVERT(varbinary(max),@oldPayload)<>CONVERT(varbinary(max),@Payload)",sql);
        Assert.Contains("COMMIT TRANSACTION;SELECT @response;RETURN",sql);
        Assert.Contains("IF XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        var targets=Regex.Matches(sql,@"(?m)^\s*(?:UPDATE|INSERT(?:\s+INTO)?)\s+dbo\.(\w+)")
            .Select(m=>m.Groups[1].Value).Distinct().Order().ToArray();
        Assert.Equal(new[]{"AuditLogs","BankAccounts","SandboxBankRequests"},targets);
        Assert.Single(Regex.Matches(sql,@"INSERT dbo\.AuditLogs\("));
        Assert.Single(Regex.Matches(sql,@"INSERT dbo\.SandboxBankRequests\("));
    }

    [Fact]
    public void FilteredIndexOptionsDefaultRulesAndNarrowPermissionsAreExplicit()
    {
        var sql=Sql();var body=sql[sql.IndexOf("CREATE PROCEDURE dbo.SaveSandboxBankAccount",StringComparison.Ordinal)..];
        foreach(var setting in new[]{"ANSI_NULLS","ANSI_PADDING","ANSI_WARNINGS","ARITHABORT","CONCAT_NULL_YIELDS_NULL","QUOTED_IDENTIFIER"})Assert.Contains("SET "+setting+" ON;",body);
        Assert.Contains("SET NUMERIC_ROUNDABORT OFF;",body);
        Assert.Contains("@requestedDefault=1 OR @wasDefault=1",body);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.BankAccounts WHERE IsDefault=1)",body);
        Assert.Contains("IF @requestedDefault=1\n   UPDATE dbo.BankAccounts SET IsDefault=0,Revision=Revision+1",body.Replace("\r",""));
        Assert.Contains("@storedRevision<>@revision",body);Assert.Contains("Another default bank revision is exhausted",body);
        Assert.Contains("DENY EXECUTE ON OBJECT::dbo.AllocateSandboxBankWriteId",sql);
        Assert.Single(Regex.Matches(sql,@"(?m)^GRANT "));
        Assert.DoesNotContain("EXEC dbo.SaveBankAccount",sql);Assert.DoesNotContain("EXEC dbo.AllocateBankWriteId",sql);
        Assert.DoesNotMatch(@"(?m)^\s*DELETE\s",sql);
    }

    private static string Sql()
    {
        var d=new DirectoryInfo(AppContext.BaseDirectory);
        while(d is not null){var p=Path.Combine(d.FullName,"src","TandisInvoice.SqlServer","Migrations","012_BankAccountWrites.sql");if(File.Exists(p))return File.ReadAllText(p);d=d.Parent;}
        throw new FileNotFoundException("012 migration missing");
    }
    private sealed class SqlFailure(int number):DbException {public int Number=>number;}
    private sealed class Connection:DbConnection
    {
        private ConnectionState state;
        [AllowNull] public override string ConnectionString{get;set;}="";
        public override string Database=>"TandisWeb_Sandbox";public override string DataSource=>"local";public override string ServerVersion=>"16";public override ConnectionState State=>state;
        public Command Command{get;}=new();
        public override void ChangeDatabase(string databaseName)=>throw new NotSupportedException();
        public override void Open()=>state=ConnectionState.Open;public override void Close()=>state=ConnectionState.Closed;
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)=>throw new NotSupportedException();
        protected override DbCommand CreateDbCommand(){Command.Connection=this;return Command;}
    }
    private sealed class Command:DbCommand
    {
        public Exception? Failure;public int Executions;
        [AllowNull] public override string CommandText{get;set;}="";
        public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}
        protected override DbConnection? DbConnection{get;set;}protected override DbTransaction? DbTransaction{get;set;}
        protected override DbParameterCollection DbParameterCollection{get;}=new ParameterBag();
        public override void Cancel(){}public override void Prepare(){}public override int ExecuteNonQuery()=>throw new NotSupportedException();
        public override object ExecuteScalar(){Executions++;if(Failure is {} e)throw e;return Response;}
        public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)=>Task.FromResult<object?>(ExecuteScalar());
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)=>throw new NotSupportedException();
        protected override DbParameter CreateDbParameter()=>new Parameter();
    }
    private sealed class Parameter:DbParameter
    {
        public override DbType DbType{get;set;}public override ParameterDirection Direction{get;set;}public override bool IsNullable{get;set;}
        [AllowNull] public override string ParameterName{get;set;}="";
        [AllowNull] public override string SourceColumn{get;set;}="";
        public override object? Value{get;set;}public override bool SourceColumnNullMapping{get;set;}public override int Size{get;set;}
        public override void ResetDbType(){}
    }
    private sealed class ParameterBag:DbParameterCollection
    {
        private readonly List<DbParameter> items=[];
        public override int Count=>items.Count;public override object SyncRoot=>((ICollection)items).SyncRoot;
        public override int Add(object value){items.Add((DbParameter)value);return items.Count-1;}public override void AddRange(Array values){foreach(var v in values)Add(v!);}
        public override void Clear()=>items.Clear();public override bool Contains(object value)=>items.Contains((DbParameter)value);public override bool Contains(string value)=>IndexOf(value)>=0;
        public override void CopyTo(Array array,int index)=>((ICollection)items).CopyTo(array,index);public override IEnumerator GetEnumerator()=>items.GetEnumerator();
        public override int IndexOf(object value)=>items.IndexOf((DbParameter)value);public override int IndexOf(string name)=>items.FindIndex(p=>p.ParameterName==name);
        public override void Insert(int index,object value)=>items.Insert(index,(DbParameter)value);public override void Remove(object value)=>items.Remove((DbParameter)value);
        public override void RemoveAt(int index)=>items.RemoveAt(index);public override void RemoveAt(string name)=>RemoveAt(IndexOf(name));
        protected override DbParameter GetParameter(int index)=>items[index];protected override DbParameter GetParameter(string name)=>items[IndexOf(name)];
        protected override void SetParameter(int index,DbParameter value)=>items[index]=value;protected override void SetParameter(string name,DbParameter value){var i=IndexOf(name);if(i<0)items.Add(value);else items[i]=value;}
    }
}
