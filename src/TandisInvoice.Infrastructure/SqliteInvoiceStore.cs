using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteInvoiceStore : IInvoiceStore, ICustomerSalePriceReader
{
    private readonly SqliteConnectionFactory connections;
    // Keep the legacy constructor argument compatible; issuance no longer depends on a workbook.
    public SqliteInvoiceStore(SqliteConnectionFactory connections,ExcelPilotFiles? excelFiles=null) {this.connections=connections;}
    public IReadOnlyDictionary<long, LastSalePrice> LastSalePrices(long customerId)
    {
        if (customerId <= 0) return new Dictionary<long, LastSalePrice>();
        using var connection = connections.OpenConnection();
        // Current rows contain the latest issued revision; archived correction JSON is never a sale source.
        // Issuance evidence excludes legacy/imported rows without a reliable application identity trail.
        using var command = Command(connection, null, """
            SELECT ProductId,UnitPriceMinor,InvoiceId,InvoiceNumber,InvoiceDate FROM (
                SELECT item.ProductId,item.UnitPriceMinor,i.Id AS InvoiceId,i.InvoiceNumber,i.InvoiceDate,
                    row_number() OVER(PARTITION BY item.ProductId ORDER BY i.InvoiceDate DESC,i.Id DESC,item.LineNumber DESC,item.Id DESC) AS Position
                FROM InvoiceItems item JOIN Invoices i ON i.Id=item.InvoiceId
                WHERE i.CustomerId=$customer AND item.ProductId>0 AND i.Status='Issued' AND i.CurrencyCode='IRR'
                    AND EXISTS(SELECT 1 FROM AuditLogs a WHERE a.EntityType='Invoice' AND a.EntityId=CAST(i.Id AS TEXT) AND a.Action='InvoiceIssued')
                    AND NOT EXISTS(SELECT 1 FROM Invoices successor WHERE successor.ReplacesInvoiceId=i.Id AND successor.Status='Issued')
            ) WHERE Position=1
            """, ("customer", customerId));
        using var reader = command.ExecuteReader(); var result = new Dictionary<long, LastSalePrice>();
        while (reader.Read()) result.Add(reader.GetInt64(0), new(reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3),
            DateOnly.ParseExact(reader.GetString(4), "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return result;
    }
    public IReadOnlyList<InvoiceListEntry> List()
    {
        using var connection = connections.OpenConnection();
        using var command = Command(connection, null, "SELECT i.Id,i.Status,i.InvoiceNumber,i.InvoiceDate,i.CustomerNameSnapshot,i.TotalMinor,x.Status,x.Error,x.WorkbookPath,x.UpdatedAt,x.OutputHash FROM Invoices i LEFT JOIN ExcelSyncJobs x ON x.InvoiceId=i.Id ORDER BY i.Id DESC");
        using var reader = command.ExecuteReader();
        var result = new List<InvoiceListEntry>();
        while (reader.Read()) result.Add(new(reader.GetInt64(0), Enum.Parse<InvoiceStatus>(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.GetString(2),
            DateOnly.ParseExact(reader.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture), reader.GetString(4), reader.GetInt64(5)) { ExcelSync = reader.IsDBNull(6) ? null : new(Enum.Parse<ExcelSyncState>(reader.GetString(6)),reader.GetString(7),PortablePaths.Load(connection,reader.GetString(8)),reader.GetString(9)) { NeedsRecovery = !reader.IsDBNull(10) && reader.GetString(6)!="Completed" } });
        if(InvoiceRevisionEnvironment.HasSchema(connection))
            for(var i=0;i<result.Count;i++)result[i]=result[i] with {RequiresRevisedOutput=InvoiceRevisionEnvironment.HasRevisions(connection,result[i].Id)};
        return result;
    }

    public InvoiceDocument Get(long id)
    {
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        var result = Read(connection, transaction, id);
        transaction.Commit();
        return result;
    }

    internal static InvoiceDocument Read(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        using var command = Command(connection, transaction, "SELECT * FROM Invoices WHERE Id=$id", ("id", id));
        InvoiceDocument result;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new DataValidationException("فاکتور یافت نشد.");
            result = new InvoiceDocument
            {
                Id = id, Revision = Number(reader, "Revision"), Status = Enum.Parse<InvoiceStatus>(Text(reader, "Status")),
                InvoiceNumber = reader.IsDBNull(reader.GetOrdinal("InvoiceNumber")) ? null : Text(reader, "InvoiceNumber"),
                ProposedInvoiceNumber = NullableNumber(reader, "ProposedInvoiceNumber"),
                CancelledAt = reader.IsDBNull(reader.GetOrdinal("CancelledAt")) ? null : Text(reader, "CancelledAt"),
                CancellationReason = Text(reader, "CancellationReason"), CancelledBy = Text(reader, "CancelledBy"),
                ReplacesInvoiceId = NullableNumber(reader, "ReplacesInvoiceId"),
                Date = DateOnly.ParseExact(Text(reader, "InvoiceDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                ContractNumber = Text(reader, "ContractNumber"), Description = Text(reader, "Description"), Notes = Text(reader, "Notes"),
                SaleType = Enum.Parse<SaleType>(Text(reader, "SaleType")), TaxBasisPoints = (int)Number(reader, "AppliedTaxBasisPoints"),
                CompanySnapshotJson = Text(reader, "CompanySnapshotJson"),
                Customer = new CustomerSnapshot
                {
                    CustomerId = NullableNumber(reader, "CustomerId"), Name = Text(reader, "CustomerNameSnapshot"), PersonType = Text(reader, "CustomerPersonTypeSnapshot"),
                    NationalIdentifier = Text(reader, "CustomerNationalIdentifierSnapshot"), EconomicNumber = Text(reader, "CustomerEconomicNumberSnapshot"),
                    PostalCode = Text(reader, "CustomerPostalCodeSnapshot"), Province = Text(reader, "CustomerProvinceSnapshot"), County = Text(reader, "CustomerCountySnapshot"),
                    City = Text(reader, "CustomerCitySnapshot"), Address = Text(reader, "CustomerAddressSnapshot"), Phone = Text(reader, "CustomerPhoneSnapshot")
                },
                Totals = new(Number(reader, "SubtotalMinor"), Number(reader, "DiscountMinor"), Number(reader, "SubtotalMinor")-Number(reader, "DiscountMinor"), Number(reader, "TaxMinor"), Number(reader, "TotalMinor"))
            };
        }
        var hasSstid=ProductSstidMigration.HasSchema(connection,transaction);
        command.CommandText = "SELECT * FROM InvoiceItems WHERE InvoiceId=$id ORDER BY LineNumber";
        var lines = new List<InvoiceLine>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) lines.Add(new InvoiceLine
            {
                ProductId = NullableNumber(reader, "ProductId"), ProductName = Text(reader, "ProductNameSnapshot"), ProductCode = Text(reader, "ProductCodeSnapshot"),
                Sstid = hasSstid ? Text(reader,"SstidSnapshot") : "",
                Unit = Text(reader, "UnitSnapshot"), QuantityMicros = Number(reader, "QuantityMicros"), UnitPriceRials = Number(reader, "UnitPriceMinor"),
                DiscountRials = Number(reader, "DiscountMinor"), StoredAmounts = new(Number(reader, "SubtotalMinor"), Number(reader, "DiscountMinor"),
                    Number(reader, "SubtotalMinor")-Number(reader, "DiscountMinor"), Number(reader, "TaxMinor"), Number(reader, "TotalMinor"))
            });
        result.Items = lines;
        command.CommandText = "SELECT Id,InvoiceNumber,Status FROM Invoices WHERE Id=(SELECT ReplacesInvoiceId FROM Invoices WHERE Id=$id)";
        using (var reader = command.ExecuteReader()) if (reader.Read()) result.ReplacesInvoice = Reference(reader);
        command.CommandText = "SELECT Id,InvoiceNumber,Status FROM Invoices WHERE ReplacesInvoiceId=$id ORDER BY Id";
        var replacements = new List<InvoiceReference>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) replacements.Add(Reference(reader));
        result.Replacements = replacements;
        result.ExcelSync = ExcelSyncRepository.Job(connection,id,transaction)?.Info;
        if(BusinessWorkflowMigration.HasSchema(connection,transaction))
        {
            using var bank=Command(connection,transaction,"SELECT BankAccountId FROM Invoices WHERE Id=$id",("id",id));result.BankAccountId=bank.ExecuteScalar() as long?;
        }
        result.RequiresRevisedOutput=InvoiceRevisionEnvironment.HasRevisions(connection,id,transaction);
        return result;
    }
    private static InvoiceReference Reference(SqliteDataReader reader) => new(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), Enum.Parse<InvoiceStatus>(reader.GetString(2)));

    public InvoiceDocument Cancel(long id, long revision, string reason)
    {
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) throw new DataValidationException("علت ابطال فاکتور را وارد کنید.");
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var original = Read(connection, transaction, id);
        if (original.Status != InvoiceStatus.Issued || original.Revision != revision)
            throw new DataValidationException("فقط فاکتور صادرشده و بدون تغییر قابل ابطال است؛ فاکتور را دوباره باز کنید.");
        var time = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        // Issued snapshot/revision fields stay immutable. Status plus revision guards concurrent requests.
        using var cancel = Command(connection, transaction, """
            UPDATE Invoices SET Status='Cancelled',CancelledAt=$time,CancellationReason=$reason,CancelledBy=$actor
            WHERE Id=$id AND Status='Issued' AND Revision=$revision
            """, ("time", time), ("reason", reason), ("actor", Environment.UserName), ("id", id), ("revision", revision));
        if (cancel.ExecuteNonQuery() != 1) throw Stale();
        var result = original with { Status = InvoiceStatus.Cancelled, CancelledAt = time, CancellationReason = reason, CancelledBy = Environment.UserName };
        Audit(connection, transaction, result, "InvoiceCancelled");
        using (var sync = Command(connection,transaction,"UPDATE ExcelSyncJobs SET Status='Failed',Error=$reason,UpdatedAt=$time WHERE InvoiceId=$id AND Status<>'Completed' AND OutputHash IS NULL",
            ("reason","فاکتور باطل شده و به Excel ارسال نمی‌شود؛ شمارهٔ آن محفوظ است."),("time",time),("id",id))) sync.ExecuteNonQuery();
        result.ExcelSync = ExcelSyncRepository.Job(connection,id,transaction)?.Info;
        transaction.Commit();
        return result;
    }

    public InvoiceDocument CreateReplacement(long cancelledInvoiceId)
    {
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var original = Read(connection, transaction, cancelledInvoiceId);
        if (original.Status != InvoiceStatus.Cancelled) throw new DataValidationException("فقط برای فاکتور باطل‌شده می‌توان پیش‌نویس جایگزین ساخت.");
        var draft = original with
        {
            Id = 0, Revision = 0, Status = InvoiceStatus.Draft, InvoiceNumber = null, ProposedInvoiceNumber = null,
            CancelledAt = null, CancellationReason = "", CancelledBy = "", Date = DateOnly.FromDateTime(DateTime.Today),
            ExcelSync = null, RequiresRevisedOutput=false, ReplacesInvoiceId = original.Id, ReplacesInvoice = new(original.Id, original.InvoiceNumber, original.Status), Replacements = [],
            Customer = original.Customer with { }, Items = original.Items.Select(line => line with { StoredAmounts = null }).ToList()
        };
        var result = PersistDraft(connection, transaction, draft, Validate(draft, issuing: false));
        Audit(connection, transaction, result, "ReplacementDraftCreated");
        transaction.Commit();
        return result;
    }

    public InvoiceDocument SaveDraft(InvoiceDocument document)
    {
        var totals = Validate(document, issuing: false);
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = PersistDraft(connection, transaction, document, totals);
        Audit(connection, transaction, result, "DraftSaved");
        transaction.Commit();
        return result;
    }

    public IssuePreview PreviewIssue(InvoiceDocument document)
    {
        using var timing=PerformanceTrace.Measure("Issue.PreviewTotal");
        DeploymentPolicy.EnsureIssuingAuthorized(connections);
        var totals = Validate(document, issuing: true);
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        var number = ResolveNumber(connection, transaction, document).Number;
        transaction.Commit();
        return new(number, document.Customer.Name, totals.Final);
    }
    // Field validation is independent of customer/items/date and never touches Excel.
    public string CheckNumber(InvoiceDocument document)
    {
        if(document.ProposedInvoiceNumber is <=0)throw new DataValidationException("شمارهٔ فاکتور باید یک عدد صحیح مثبت باشد.");
        using var db=connections.OpenConnection();using var transaction=db.BeginTransaction(deferred:true);
        var number=ResolveNumber(db,transaction,document).Number;transaction.Commit();return number;
    }

    public InvoiceDocument Issue(InvoiceDocument document, string confirmedNumber)
    {
        using var timing=PerformanceTrace.Measure("Issue.TransactionTotal");
        DeploymentPolicy.EnsureIssuingAuthorized(connections);
        var totals = Validate(document, issuing: true);
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        var allocation = ResolveNumber(connection, transaction, document);
        if (allocation.Number != confirmedNumber) throw new DataValidationException("شمارهٔ بعدی تغییر کرده است. مبلغ و شماره را دوباره بررسی و صدور را تأیید کنید.");
        if (allocation.AdvanceTo is null && !allocation.Legacy) throw new DataValidationException("محدودهٔ شماره‌گذاری به پایان رسیده است.");
        using (var customer = Command(connection, transaction, "SELECT count(*) FROM Customers WHERE Id=$id", ("id", document.Customer.CustomerId)))
            if (Convert.ToInt64(customer.ExecuteScalar()) != 1) throw new DataValidationException("خریدار انتخاب‌شده یافت نشد.");
        var bankId=SqliteBusinessWorkflowStore.ResolveBankId(connection,transaction,document.BankAccountId);
        var result = PersistDraft(connection, transaction, document with { BankAccountId=bankId,CompanySnapshotJson = SqliteBusinessWorkflowStore.CaptureBank(connection,transaction,CaptureCompany(connection, transaction),bankId) }, totals);
        using var issue = Command(connection, transaction, """
            UPDATE Invoices SET InvoiceNumber=$number,Status='Issued',IssuedAt=$now,IssuedBy=$actor,Revision=Revision+1
            WHERE Id=$id AND Status='Draft' AND Revision=$revision
            """, ("number", allocation.Number), ("now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)), ("actor", Environment.UserName), ("id", result.Id), ("revision", result.Revision));
        if (issue.ExecuteNonQuery() != 1) throw Stale();
        result = result with { Status = InvoiceStatus.Issued, InvoiceNumber = allocation.Number, Revision = result.Revision + 1 };
        Audit(connection, transaction, result, "InvoiceIssued");
        if(BusinessWorkflowMigration.HasSchema(connection,transaction))
        {
            using var reporting=Command(connection,transaction,"INSERT INTO InvoiceReportingStates(Kind,RecordId,Status,EverReported) VALUES('Application',$id,'اعلام نشده',0)",("id",result.Id));reporting.ExecuteNonQuery();
        }
        // Numbered legacy drafts retain their already-reserved number; a new allocation alone advances the sequence.
        if (!allocation.Legacy && allocation.AdvanceTo != allocation.Next)
        {
            using var advance = Command(connection, transaction, "UPDATE CompanySettings SET NextInvoiceNumber=$next WHERE Id=1 AND NextInvoiceNumber=$old",
                ("next", allocation.AdvanceTo), ("old", allocation.Next));
            if (advance.ExecuteNonQuery() != 1) throw Stale();
        }
        transaction.Commit();
        return result;
    }

    internal static InvoiceTotals Validate(InvoiceDocument document, bool issuing)
    {
        _=MasterDataValidation.BuyerIdentifier(document.Customer.NationalIdentifier,document.Customer.PersonType);
        if (document.Id < 0 || document.Revision < 0 || document.Status != InvoiceStatus.Draft) throw Stale();
        if (document.ProposedInvoiceNumber is <= 0) throw new DataValidationException("شمارهٔ پیشنهادی فاکتور باید یک عدد صحیح مثبت باشد.");
        if (issuing && (document.Customer.CustomerId is null or <= 0 || string.IsNullOrWhiteSpace(document.Customer.Name)))
            throw new DataValidationException("پیش از صدور فاکتور، خریدار را انتخاب و نام او را وارد کنید.");
        if (issuing && document.Items.Count == 0) throw new DataValidationException("حداقل یک ردیف کالا برای صدور لازم است.");
        if (issuing && document.Items.Any(item => item.ProductId is null or <= 0)) throw new DataValidationException("کالای هر ردیف را انتخاب کنید.");
        if (document.CompanySnapshotJson.Length > 0)
        {
            try { using var json = JsonDocument.Parse(document.CompanySnapshotJson); }
            catch (JsonException) { throw new DataValidationException("اطلاعات شرکت در فاکتور معتبر نیست."); }
        }
        return InvoiceCalculator.Calculate(document);
    }

    private static (string Number, long Next, bool Legacy, long? AdvanceTo) ResolveNumber(SqliteConnection connection, SqliteTransaction transaction, InvoiceDocument document)
    {
        string? legacy = null;
        if (document.Id > 0)
        {
            using var existing = Command(connection, transaction, "SELECT Status,Revision,InvoiceNumber FROM Invoices WHERE Id=$id", ("id", document.Id));
            using var reader = existing.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != "Draft" || reader.GetInt64(1) != document.Revision) throw Stale();
            legacy = reader.IsDBNull(2) ? null : reader.GetString(2);
        }
        using var settings = Command(connection, transaction, "SELECT NextInvoiceNumber FROM CompanySettings WHERE Id=1");
        var value = settings.ExecuteScalar();
        long? next = value is null or DBNull ? null : Convert.ToInt64(value);
        InvoiceNumbers.ValidateAvailable(connection, transaction, next);
        if (legacy is not null)
        {
            if(!long.TryParse(PersianInput.NormalizeDigits(legacy),NumberStyles.None,CultureInfo.InvariantCulture,out var reserved) || reserved<=0)throw new DataValidationException("شمارهٔ قدیمی پیش‌نویس معتبر نیست؛ بررسی سوابق لازم است.");
            InvoiceNumbers.EnsureUnused(connection,transaction,reserved,document.Id);
            return (legacy, next!.Value, true, next.Value);
        }
        var chosen = document.ProposedInvoiceNumber ?? InvoiceNumbers.FirstAvailable(connection,transaction,next!.Value);
        InvoiceNumbers.EnsureUnused(connection, transaction, chosen);
        long? advanceTo = chosen < next ? next : chosen == long.MaxValue ? null : chosen + 1;
        if (advanceTo is null) throw new DataValidationException("محدودهٔ شماره‌گذاری به پایان رسیده است.");
        return (chosen.ToString(CultureInfo.InvariantCulture), next!.Value, false, advanceTo);
    }

    internal static InvoiceDocument PersistDraft(SqliteConnection connection, SqliteTransaction transaction, InvoiceDocument document, InvoiceTotals totals,bool correcting=false)
    {
        string? number = null;
        if (document.Id > 0)
        {
            using var state = Command(connection, transaction, "SELECT Status,Revision,InvoiceNumber,ReplacesInvoiceId FROM Invoices WHERE Id=$id", ("id", document.Id));
            using var reader = state.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != (correcting ? "Issued" : "Draft") || reader.GetInt64(1) != document.Revision) throw Stale();
            number = reader.IsDBNull(2) ? null : reader.GetString(2);
            var parentId = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3);
            if (document.ReplacesInvoiceId != parentId) throw new DataValidationException("رابطهٔ فاکتور جایگزین قابل تغییر نیست.");
        }
        else if (document.ReplacesInvoiceId is { } parentId)
        {
            using var parent = Command(connection, transaction, "SELECT Status FROM Invoices WHERE Id=$id", ("id", parentId));
            if (parent.ExecuteScalar() as string != "Cancelled") throw new DataValidationException("فاکتور اصلی باید باطل‌شده باشد.");
        }
        var c = document.Customer;
        var period = InvoiceDates.ReportingPeriod(document.Date);
        (string, object?)[] fields =
        [
            ("CustomerId",c.CustomerId),("CustomerNameSnapshot",c.Name),("CustomerPersonTypeSnapshot",c.PersonType),
            ("CustomerNationalIdentifierSnapshot",c.NationalIdentifier),("CustomerEconomicNumberSnapshot",c.EconomicNumber),
            ("CustomerPostalCodeSnapshot",c.PostalCode),("CustomerProvinceSnapshot",c.Province),("CustomerCountySnapshot",c.County),
            ("CustomerCitySnapshot",c.City),("CustomerAddressSnapshot",c.Address),("CustomerPhoneSnapshot",c.Phone),
            ("CompanySnapshotJson",string.IsNullOrEmpty(document.CompanySnapshotJson)?"{}":document.CompanySnapshotJson),
            ("InvoiceDate",document.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),("ContractNumber",document.ContractNumber),
            ("Description",document.Description),("SaleType",document.SaleType.ToString()),("Notes",document.Notes),
            ("ProposedInvoiceNumber",document.ProposedInvoiceNumber),
            ("ReplacesInvoiceId",document.ReplacesInvoiceId),
            ("AppliedTaxBasisPoints",document.TaxBasisPoints),("ReportingYear",period.Year),("ReportingPeriod",period.Period),
            ("SubtotalMinor",totals.Gross),("DiscountMinor",totals.Discount),("TaxMinor",totals.Tax),("TotalMinor",totals.Final)
        ];
        if(correcting)fields=fields.Where(f=>f.Item1!="ProposedInvoiceNumber").ToArray();
        if(!correcting && BusinessWorkflowMigration.HasSchema(connection,transaction))fields=[..fields,("BankAccountId",document.BankAccountId)];
        else if(!correcting && document.BankAccountId is not null)throw new DataValidationException("انتخاب حساب در این پایگاه فعال نیست.");
        var sql = document.Id == 0 ? $"INSERT INTO Invoices ({string.Join(',', fields.Select(f => f.Item1))}) VALUES ({string.Join(',', fields.Select(f => '$'+f.Item1))}) RETURNING Id" :
            $"UPDATE Invoices SET {string.Join(',', fields.Select(f => f.Item1+"=$"+f.Item1))},Revision=Revision+1 WHERE Id=$id AND Status='{(correcting ? "Issued" : "Draft")}' AND Revision=$revision RETURNING Id";
        using var save = Command(connection, transaction, sql, fields);
        save.Parameters.AddWithValue("$id", document.Id); save.Parameters.AddWithValue("$revision", document.Revision);
        var id = save.ExecuteScalar();
        if (id is null) throw Stale();
        var result = document with { Id = Convert.ToInt64(id), Revision = document.Id == 0 ? 0 : document.Revision+1, InvoiceNumber = number, Totals = totals };
        using (var clear = Command(connection, transaction, "DELETE FROM InvoiceItems WHERE InvoiceId=$id", ("id", result.Id))) clear.ExecuteNonQuery();
        var index = 0;
        foreach (var line in document.Items)
        {
            var amounts = InvoiceCalculator.Calculate(line, document.TaxBasisPoints);
            using var insert = Command(connection, transaction, """
                INSERT INTO InvoiceItems (InvoiceId,LineNumber,ProductId,ProductNameSnapshot,ProductCodeSnapshot,SstidSnapshot,UnitSnapshot,QuantityMicros,
                    UnitPriceMinor,SubtotalMinor,DiscountMinor,TaxBasisPoints,TaxMinor,TotalMinor)
                VALUES ($invoice,$line,$product,$name,$code,$sstid,$unit,$quantity,$price,$gross,$discount,$rate,$tax,$total)
                """, ("invoice", result.Id), ("line", ++index), ("product", line.ProductId), ("name", line.ProductName), ("code", line.ProductCode), ("sstid",string.IsNullOrWhiteSpace(line.Sstid) ? "" : TaxSystemExport.Identifier(line.Sstid)),
                ("unit", line.Unit), ("quantity", line.QuantityMicros), ("price", line.UnitPriceRials), ("gross", amounts.Gross),
                ("discount", amounts.Discount), ("rate", document.TaxBasisPoints), ("tax", amounts.Tax), ("total", amounts.Final));
            insert.ExecuteNonQuery();
        }
        return result;
    }

    private static string CaptureCompany(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction, "SELECT * FROM CompanySettings WHERE Id=1");
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new DataValidationException("تنظیمات شرکت یافت نشد.");
        var values = new Dictionary<string, object?>();
        for (var index=0; index<reader.FieldCount; index++) values[reader.GetName(index)] = reader.IsDBNull(index) ? null : reader.GetValue(index);
        return JsonSerializer.Serialize(values);
    }
    private static void Audit(SqliteConnection connection, SqliteTransaction transaction, InvoiceDocument document, string action)
    {
        using var command = Command(connection, transaction, "INSERT INTO AuditLogs (EntityType,EntityId,Action,Actor,DetailsJson) VALUES ('Invoice',$id,$action,$actor,$details)",
            ("id", document.Id.ToString(CultureInfo.InvariantCulture)), ("action", action), ("actor", Environment.UserName),
            ("details", JsonSerializer.Serialize(new { document.InvoiceNumber, document.Revision, TotalRials = document.Totals.Final,
                document.ReplacesInvoiceId, document.CancelledAt, document.CancelledBy, document.CancellationReason })));
        command.ExecuteNonQuery();
    }
    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        foreach (var (name,value) in parameters) command.Parameters.AddWithValue('$'+name,value??DBNull.Value);
        return command;
    }
    private static DataValidationException Stale() => new("فاکتور تغییر کرده یا دیگر پیش‌نویس نیست. آن را از فهرست دوباره باز کنید.");
    private static string Text(SqliteDataReader reader, string name) => reader.IsDBNull(reader.GetOrdinal(name)) ? "" : reader.GetString(reader.GetOrdinal(name));
    private static long Number(SqliteDataReader reader, string name) => reader.GetInt64(reader.GetOrdinal(name));
    private static long? NullableNumber(SqliteDataReader reader, string name) => reader.IsDBNull(reader.GetOrdinal(name)) ? null : Number(reader,name);
}
