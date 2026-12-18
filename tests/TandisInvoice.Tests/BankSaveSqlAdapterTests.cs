using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BankSaveSqlAdapterTests
{
    [Fact]
    public async Task ParametersPreserveUnicodeLongIdsAndCommittedSnapshot()
    {
        var connection = new Connection();
        var store = new SandboxSqlBankStore(() => connection, true);
        var saved = await store.SaveAsync(new(9007199254740993, 7, "بانک ' DEMO", "", "", "", true), "trusted");
        Assert.Equal(SandboxSqlBankStore.ConnectionString, connection.ConnectionString);
        Assert.Equal(2, connection.Commands.Count);
        var command = connection.Commands[1];
        Assert.Equal(CommandType.StoredProcedure, command.CommandType);
        Assert.Equal("dbo.SaveBankAccount", command.CommandText);
        Assert.Equal(8, command.Parameters.Count);
        Assert.Equal(9007199254740993L, command.Parameters["@Id"].Value);
        Assert.Equal(7L, command.Parameters["@Revision"].Value);
        Assert.Equal("بانک ' DEMO", command.Parameters["@BankName"].Value);
        Assert.Equal(DbType.String, command.Parameters["@BankName"].DbType);
        Assert.Equal(-1, command.Parameters["@BankName"].Size);
        Assert.Equal("trusted", command.Parameters["@Actor"].Value);
        Assert.Equal(1L, command.Parameters["@IsDefault"].Value);
        Assert.Equal(9007199254740993L, saved.Id);
        Assert.Equal(8, saved.Revision);
        Assert.True(connection.WasDisposed);
    }

    [Fact]
    public async Task WrongDatabasePreventsProcedureCall()
    {
        var connection = new Connection { Target = "OtherDatabase" };
        var store = new SandboxSqlBankStore(() => connection, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(null, 0, "DEMO", "", "", "", false), "trusted"));
        Assert.Single(connection.Commands);
        Assert.True(connection.WasDisposed);
    }

    [Fact]
    public async Task SqlRevisionConflictIsTranslatedWithoutRetry()
    {
        var connection = new Connection { Conflict = true };
        var store = new SandboxSqlBankStore(() => connection, true);
        await Assert.ThrowsAsync<BankRevisionConflictException>(() => store.SaveAsync(new(1, 7, "DEMO", "", "", "", false), "trusted"));
        Assert.Equal(2, connection.Commands.Count);
        Assert.True(connection.WasDisposed);
    }

    // ADO.NET doubles only. No provider, socket, database or SQL execution.
    private sealed class Connection : DbConnection
    {
        public string Target { get; init; } = "TandisWeb_Sandbox";
        public bool Conflict { get; init; }
        public bool WasDisposed { get; private set; }
        public List<Command> Commands { get; } = [];
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => Target;
        public override string DataSource => @"lpc:.\TANDIS_TEST";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => ConnectionState.Closed;
        public override void Open() { }
        public override void Close() { }
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand()
        {
            var command = new Command(this);
            Commands.Add(command);
            return command;
        }
        protected override void Dispose(bool disposing) { WasDisposed = true; base.Dispose(disposing); }
    }

    private sealed class Command(Connection owner) : DbCommand
    {
        private readonly Parameters parameters = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = owner;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => parameters;
        public override void Cancel() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() => throw new NotSupportedException();
        protected override DbParameter CreateDbParameter() => new Parameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var table = new DataTable();
            if (CommandType != CommandType.StoredProcedure)
            {
                table.Columns.Add("Database", typeof(string)); table.Columns.Add("Instance", typeof(string));
                table.Columns.Add("MajorVersion", typeof(int)); table.Columns.Add("State", typeof(string));
                table.Rows.Add(owner.Target, "TANDIS_TEST", 16, "ONLINE");
            }
            else
            {
                if (owner.Conflict) throw new ConflictException();
                table.Columns.Add("Id", typeof(long)); table.Columns.Add("Revision", typeof(long));
                foreach (var name in new[] { "BankName", "IBAN", "CardNumber", "Information" }) table.Columns.Add(name, typeof(string));
                table.Columns.Add("IsDefault", typeof(bool));
                table.Rows.Add(9007199254740993L, 8L, "بانک ' DEMO", "", "", "", true);
            }
            return table.CreateDataReader();
        }
    }

    private sealed class ConflictException : DbException { public int Number => 51211; }

    private sealed class Parameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        [AllowNull] public override string ParameterName { get; set; } = "";
        [AllowNull] public override string SourceColumn { get; set; } = "";
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class Parameters : DbParameterCollection
    {
        private readonly List<DbParameter> values = [];
        public override int Count => values.Count;
        public override object SyncRoot => this;
        public override int Add(object value) { values.Add((DbParameter)value); return values.Count - 1; }
        public override void AddRange(Array array) { foreach (var value in array) Add(value!); }
        public override void Clear() => values.Clear();
        public override bool Contains(object value) => values.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)values).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => values.GetEnumerator();
        public override int IndexOf(object value) => values.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => values.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => values.Insert(index, (DbParameter)value);
        public override void Remove(object value) => values.Remove((DbParameter)value);
        public override void RemoveAt(int index) => values.RemoveAt(index);
        public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => values[index];
        protected override DbParameter GetParameter(string parameterName) => values[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => values[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => SetParameter(IndexOf(parameterName), value);
    }
}
