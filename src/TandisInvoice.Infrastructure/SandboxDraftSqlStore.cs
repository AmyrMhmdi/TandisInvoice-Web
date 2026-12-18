using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

public interface ISandboxDraftStorage
{
    T Atomic<T>(Func<ISandboxDraftTransaction, T> operation);
}

public interface IIdempotentSandboxDraftStorage : ISandboxDraftStorage
{
    InvoiceDocument SaveOnce(Guid requestId, string actor, string requestJson,
        Func<ISandboxDraftTransaction, InvoiceDocument> operation);
}

public sealed class DraftRequestConflictException() : Exception("Idempotency key was already used for a different actor or draft.");

public interface ISandboxDraftTransaction
{
    InvoicePersistenceDocument? Read(long id);
    long AllocateId();
    void Write(InvoiceDocument document);
    void Audit(string actor, DateTimeOffset at, InvoiceDocument document);
}

public static class DraftStorageJson
{
    // JSON is transport only. No floating-point numbers, financial formulas or
    // loss of Int64 precision in a browser; raw snapshot JSON stays opaque text.
    public static JsonSerializerOptions Options { get; } = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static InvoicePersistenceDocument Decode(string json)
    {
        var rows = JsonSerializer.Deserialize<InvoicePersistenceRows>(json, Options)
            ?? throw new InvalidOperationException("Missing invoice rows.");
        // SQL FOR JSON can return NULL for empty child subqueries. The existing
        // mapper still rejects missing children when the declared count is nonzero.
        return InvoicePersistenceMapper.FromRows(rows with
        {
            Items = rows.Items ?? [], Replacements = rows.Replacements ?? []
        });
    }
}

public sealed class SandboxDraftSqlStore(Func<DbConnection> createConnection, bool enabled = false)
    : IIdempotentSandboxDraftStorage
{
    public const string ConnectionString = @"Data Source=lpc:.\TANDIS_TEST;Initial Catalog=TandisWeb_Sandbox;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;ConnectRetryCount=0;Application Name=TandisSandboxDrafts";

    public InvoiceDocument SaveOnce(Guid requestId, string actor, string requestJson,
        Func<ISandboxDraftTransaction, InvoiceDocument> operation)
    {
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("A nonempty request key and authenticated actor are required.");
        return Atomic(transaction =>
        {
            var session = (Session)transaction;
            var replay = session.Replay(requestId, actor, requestJson);
            if (replay is not null) return replay;
            var saved = operation(transaction);
            session.RecordRequest(requestId, actor, requestJson, saved);
            return saved;
        });
    }

    public T Atomic<T>(Func<ISandboxDraftTransaction, T> operation)
    {
        if (!enabled) throw new InvalidOperationException("Sandbox invoice persistence is disabled.");
        using var connection = createConnection();
        if (connection.State != ConnectionState.Closed) throw new InvalidOperationException("A new closed connection is required.");
        connection.ConnectionString = ConnectionString;
        connection.Open();
        using (var guard = connection.CreateCommand())
        {
            guard.CommandTimeout = 10;
            guard.CommandText = "SELECT DB_NAME(), CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')), CONVERT(int,SERVERPROPERTY('ProductMajorVersion')), CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
            using var reader = guard.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != "TandisWeb_Sandbox"
                || reader.GetString(1) != "TANDIS_TEST" || reader.GetInt32(2) < 16 || reader.GetString(3) != "ONLINE")
                throw new InvalidOperationException("Invoice sandbox target mismatch.");
        }
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var session = new Session(connection, transaction);
        // Disposal rolls back any uncommitted transaction, including callback,
        // validation, audit, SQL or concurrency failures. Never retry a lost commit.
        session.Gate(false);
        var result = operation(session);
        session.Flush();
        transaction.Commit();
        return result;
    }

    internal sealed class Session(DbConnection connection, DbTransaction transaction) : ISandboxDraftTransaction
    {
        private readonly Dictionary<long, InvoicePersistenceDocument?> read = [];
        private InvoiceDocument? pending;
        private string? actor;
        private DateTimeOffset at;
        private Guid? requestId;
        private string? requestJson;
        private string? responseJson;

        public InvoiceDocument? Replay(Guid key, string user, string input)
        {
            using var command = Procedure("dbo.ReadSandboxDraftRequest");
            Add(command, "@RequestId", DbType.Guid, key);
            Add(command, "@Actor", DbType.String, user);
            Add(command, "@RequestJson", DbType.String, input);
            try
            {
                using var reader = command.ExecuteReader();
                return reader.Read() ? JsonSerializer.Deserialize<InvoiceDocument>(reader.GetString(0), DraftStorageJson.Options)
                    ?? throw new InvalidOperationException("Missing replay response.") : null;
            }
            catch (DbException error) when (error.GetType().GetProperty("Number")?.GetValue(error) is int number && number == 51312)
            {
                throw new DraftRequestConflictException();
            }
        }

        public void RecordRequest(Guid key, string user, string input, InvoiceDocument saved)
        {
            var response = DraftStorageJson.Encode(saved);
            if (pending is null || actor != user || response != DraftStorageJson.Encode(pending))
                throw new InvalidOperationException("Replay response must match the committed draft.");
            requestId = key;
            requestJson = input;
            responseJson = response;
        }

        private DbCommand Procedure(string name)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandType = CommandType.StoredProcedure;
            command.CommandText = name;
            command.CommandTimeout = 30;
            return command;
        }

        public long Gate(bool allocate)
        {
            using var command = Procedure("dbo.OpenSandboxDraftTransaction");
            Add(command, "@Allocate", DbType.Boolean, allocate);
            var output = Add(command, "@Id", DbType.Int64, DBNull.Value);
            output.Direction = ParameterDirection.Output;
            command.ExecuteNonQuery();
            return allocate ? Convert.ToInt64(output.Value, CultureInfo.InvariantCulture) : 0;
        }

        public long AllocateId() => Gate(true);

        public InvoicePersistenceDocument? Read(long id)
        {
            if (read.TryGetValue(id, out var cached)) return cached;
            using var command = Procedure("dbo.ReadSandboxInvoice");
            Add(command, "@Id", DbType.Int64, id);
            using var reader = command.ExecuteReader();
            var value = reader.Read() ? DraftStorageJson.Decode(reader.GetString(0)) : null;
            if (reader.Read()) throw new InvalidOperationException("Multiple invoice snapshots returned.");
            read.Add(id, value);
            return value;
        }

        // Same approved procedure and transaction/gate, bounded parameter batches.
        // No table SQL, cache across requests, changed isolation or skipped checks.
        internal IReadOnlyList<InvoicePersistenceDocument> ReadBatch(IReadOnlyList<long> ids)
        {
            if(ids.Distinct().Count()!=ids.Count||ids.Any(id=>id<=0))throw new InvalidOperationException("Invalid batch identities.");
            var result=new List<InvoicePersistenceDocument>(ids.Count);
            foreach(var batch in ids.Chunk(64))
            {
                using var command=connection.CreateCommand();command.Transaction=transaction;command.CommandType=CommandType.Text;command.CommandTimeout=30;
                command.CommandText=string.Join("\n",batch.Select((_,i)=>$"EXEC dbo.ReadSandboxInvoice @Id=@id{i};"));
                for(var i=0;i<batch.Length;i++)Add(command,"@id"+i,DbType.Int64,batch[i]);
                using var reader=command.ExecuteReader();
                result.AddRange(ReadBatchResults(reader,batch));
            }
            return result;
        }
        internal static IReadOnlyList<InvoicePersistenceDocument> ReadBatchResults(DbDataReader reader,IReadOnlyList<long> ids)
        {
            var result=new List<InvoicePersistenceDocument>(ids.Count);
            for(var i=0;i<ids.Count;i++)
            {
                if(!reader.Read())throw new InvalidOperationException("Missing batched invoice.");
                var value=DraftStorageJson.Decode(reader.GetString(0));
                if(value.Document.Id!=ids[i]||reader.Read())throw new InvalidOperationException("Batched invoice identity/cardinality mismatch.");
                result.Add(value);
                if(reader.NextResult()!=(i<ids.Count-1))throw new InvalidOperationException("Batched result count mismatch.");
            }
            return result;
        }

        public void Write(InvoiceDocument document)
        {
            if (pending is not null) throw new InvalidOperationException("Only one draft save is allowed per transaction.");
            // Detached through the lossless mapper before retaining mutable Core rows.
            pending = InvoiceRowMapper.FromRows(InvoiceRowMapper.ToRows(document));
        }

        public void Audit(string value, DateTimeOffset timestamp, InvoiceDocument document)
        {
            if (pending is null || actor is not null || string.IsNullOrWhiteSpace(value)
                || DraftStorageJson.Encode(InvoiceRowMapper.ToRows(document)) != DraftStorageJson.Encode(InvoiceRowMapper.ToRows(pending)))
                throw new InvalidOperationException("Exactly one matching DraftSaved audit is required.");
            actor = value;
            at = timestamp;
        }

        public void Flush()
        {
            if (pending is null) return; // Reopen only: no SQL writes.
            if (actor is null) throw new InvalidOperationException("Draft audit is missing.");
            if (requestId is null) throw new InvalidOperationException("Draft writes require a durable idempotency key.");
            read.TryGetValue(pending.Id, out var previous);
            var timestamp = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var metadata = previous is null
                ? new InvoiceHistoricalMetadata(pending.Id, null, null, timestamp, timestamp, "IRR")
                : previous.Metadata with { UpdatedAt = timestamp };
            // V1 draft save deletes/reinserts item rows: fresh item timestamps.
            var source = new InvoicePersistenceDocument(pending, metadata,
                pending.Items.Select((_, index) => new InvoiceItemHistoricalMetadata(pending.Id, index + 1, timestamp, timestamp)).ToArray());
            using var command = Procedure("dbo.SaveSandboxDraft");
            Add(command, "@Rows", DbType.String, DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(source)));
            Add(command, "@ExpectedRevision", DbType.Int64, (object?)previous?.Document.Revision ?? DBNull.Value);
            Add(command, "@Actor", DbType.String, actor);
            Add(command, "@At", DbType.String, timestamp);
            Add(command, "@Audit", DbType.String, DraftStorageJson.Encode(pending));
            Add(command, "@RequestId", DbType.Guid, requestId.Value);
            Add(command, "@RequestJson", DbType.String, requestJson!);
            Add(command, "@ResponseJson", DbType.String, responseJson!);
            try { command.ExecuteNonQuery(); }
            catch (DbException error) when (error.GetType().GetProperty("Number")?.GetValue(error) is int number && number == 51311)
            {
                throw new TandisInvoice.Core.DataValidationException("فاکتور تغییر کرده یا دیگر پیش‌نویس نیست. آن را از فهرست دوباره باز کنید.");
            }
        }

        private static DbParameter Add(DbCommand command, string name, DbType type, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value;
            if (type == DbType.String) parameter.Size = -1;
            command.Parameters.Add(parameter);
            return parameter;
        }
    }
}
