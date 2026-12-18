using System.Data;
using System.Data.Common;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// Provider is supplied by trusted server composition (Microsoft.Data.SqlClient),
// never by HTTP input. No provider package or runtime registration is added here.
// No configurable production connection string; Windows auth, local sandbox only.
public sealed class SandboxSqlBankStore(Func<DbConnection> createConnection,
    bool sandboxWritesEnabled = false) : ISandboxBankStore
{
    public const string ConnectionString = @"Data Source=lpc:.\TANDIS_TEST;Initial Catalog=TandisWeb_Sandbox;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;Application Name=TandisSandboxBankStore";

    public async Task<CompanyBankAccount> SaveAsync(BankSaveRequest normalized, string actor,
        CancellationToken cancellationToken = default)
    {
        if (!sandboxWritesEnabled)
            throw new InvalidOperationException("Sandbox bank writes are disabled.");
        ArgumentNullException.ThrowIfNull(normalized);
        if (normalized.Id == 0 || string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("An unambiguous identity and server actor are required.");
        await using var connection = createConnection();
        if (connection.State != ConnectionState.Closed)
            throw new InvalidOperationException("A new, closed SQL Server connection is required.");
        connection.ConnectionString = ConnectionString;
        await connection.OpenAsync(cancellationToken);
        await using (var target = connection.CreateCommand())
        {
            target.CommandTimeout = 10;
            target.CommandText = "SELECT DB_NAME(), CONVERT(nvarchar(128), SERVERPROPERTY('InstanceName')), CONVERT(int, SERVERPROPERTY('ProductMajorVersion')), CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Status'))";
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)
                || reader.GetString(0) != "TandisWeb_Sandbox"
                || reader.GetString(1) != "TANDIS_TEST" || reader.GetInt32(2) < 16
                || reader.GetString(3) != "ONLINE")
                throw new InvalidOperationException("SQL sandbox target verification failed.");
        }

        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "dbo.SaveBankAccount";
        command.CommandTimeout = 30;
        Add(command, "@Id", DbType.Int64, normalized.Id ?? 0);
        Add(command, "@Revision", DbType.Int64, normalized.Revision);
        Add(command, "@BankName", DbType.String, normalized.BankName);
        Add(command, "@IBAN", DbType.String, normalized.IBAN);
        Add(command, "@CardNumber", DbType.String, normalized.CardNumber);
        Add(command, "@Information", DbType.String, normalized.Information);
        Add(command, "@IsDefault", DbType.Int64, normalized.IsDefault ? 1L : 0L);
        Add(command, "@Actor", DbType.String, actor);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Bank save returned no committed snapshot.");
            var saved = new CompanyBankAccount
            {
                Id = reader.GetInt64(reader.GetOrdinal("Id")),
                Revision = reader.GetInt64(reader.GetOrdinal("Revision")),
                BankName = reader.GetString(reader.GetOrdinal("BankName")),
                IBAN = reader.GetString(reader.GetOrdinal("IBAN")),
                CardNumber = reader.GetString(reader.GetOrdinal("CardNumber")),
                Information = reader.GetString(reader.GetOrdinal("Information")),
                IsDefault = reader.GetBoolean(reader.GetOrdinal("IsDefault"))
            };
            if (await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Bank save returned multiple snapshots.");
            return saved;
        }
        // SqlException.Number is provider-specific; DbException.ErrorCode is an
        // HRESULT, not SQL's THROW number. Keep the driver dependency at composition.
        catch (DbException error) when (error.GetType().GetProperty("Number")?.GetValue(error) is int number && number == 51211)
        {
            throw new BankRevisionConflictException();
        }
        // No retries: transport failures can occur after commit. Caller must reload;
        // create retries need a future durable idempotency contract.
    }

    private static void Add(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        if (type == DbType.String) parameter.Size = -1; // nvarchar(max), no truncation.
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
