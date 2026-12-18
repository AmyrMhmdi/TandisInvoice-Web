using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteMasterDataStore(SqliteConnectionFactory connections) : IMasterDataStore
{
    public CompanySettings GetCompanySettings()
    {
        using var connection = connections.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM CompanySettings WHERE Id=1";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("رکورد تنظیمات شرکت یافت نشد؛ برنامه را دوباره راه‌اندازی کنید.");
        return new CompanySettings
        {
            CompanyName = Text(reader, "CompanyName"), EconomicNumber = Text(reader, "EconomicNumber"),
            NationalIdentifier = Text(reader, "NationalIdentifier"), PostalCode = Text(reader, "PostalCode"),
            Province = Text(reader, "Province"), City = Text(reader, "City"), Address = Text(reader, "Address"),
            Phone = Text(reader, "Phone"), BankName = Text(reader, "BankName"), BankInformation = Text(reader, "BankInformation"),
            IBAN = Text(reader, "IBAN"), CardNumber = Text(reader, "CardNumber"), DefaultTaxBasisPoints = reader.GetInt32(reader.GetOrdinal("DefaultTaxBasisPoints")),
            NextInvoiceNumber = reader.IsDBNull(reader.GetOrdinal("NextInvoiceNumber")) ? null : reader.GetInt64(reader.GetOrdinal("NextInvoiceNumber"))
        };
    }

    public void SaveCompanySettings(CompanySettings settings)
    {
        var value = MasterDataValidation.Normalize(settings);
        using var connection = connections.OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (value.NextInvoiceNumber is not null) InvoiceNumbers.ValidateAvailable(connection, transaction, value.NextInvoiceNumber);
        Write(connection, transaction, """
            UPDATE CompanySettings SET CompanyName=$CompanyName, EconomicNumber=$EconomicNumber,
                NationalIdentifier=$NationalIdentifier, PostalCode=$PostalCode, Province=$Province, City=$City,
                Address=$Address, Phone=$Phone, BankName=$BankName, BankInformation=$BankInformation,
                IBAN=$IBAN, CardNumber=$CardNumber, DefaultTaxBasisPoints=$DefaultTaxBasisPoints, NextInvoiceNumber=$NextInvoiceNumber
            WHERE Id=1 RETURNING Id
            """,
            ("CompanyName", value.CompanyName), ("EconomicNumber", value.EconomicNumber),
            ("NationalIdentifier", value.NationalIdentifier), ("PostalCode", value.PostalCode),
            ("Province", value.Province), ("City", value.City), ("Address", value.Address), ("Phone", value.Phone),
            ("BankName", value.BankName), ("BankInformation", value.BankInformation), ("IBAN", value.IBAN),
            ("CardNumber", value.CardNumber), ("DefaultTaxBasisPoints", value.DefaultTaxBasisPoints), ("NextInvoiceNumber", value.NextInvoiceNumber));
        transaction.Commit();
    }

    public IReadOnlyList<Customer> SearchCustomers(string search = "")
    {
        using var connection = OpenSearchConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM Customers WHERE $search='' OR instr(search_key(Name),$search)>0
                OR instr(search_key(NationalIdentifier),$search)>0 OR instr(search_key(EconomicNumber),$search)>0
            ORDER BY Name COLLATE NOCASE, Id
            """;
        command.Parameters.AddWithValue("$search", PersianInput.SearchKey(search).ToUpperInvariant());
        using var reader = command.ExecuteReader();
        var result = new List<Customer>();
        while (reader.Read()) result.Add(new Customer
        {
            Id = reader.GetInt64(reader.GetOrdinal("Id")), Name = Text(reader, "Name"), PersonType = Text(reader, "PersonType"),
            NationalIdentifier = Text(reader, "NationalIdentifier"), EconomicNumber = Text(reader, "EconomicNumber"),
            PostalCode = Text(reader, "PostalCode"), Province = Text(reader, "Province"), County = Text(reader, "County"),
            City = Text(reader, "City"), Address = Text(reader, "Address"), Phone = Text(reader, "Phone"),
            Notes = Text(reader, "Notes"), IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
        });
        return result;
    }

    public Customer SaveCustomer(Customer customer)
    {
        var value = MasterDataValidation.Normalize(customer);
        var sql = value.Id == 0 ? """
            INSERT INTO Customers (Name,PersonType,NationalIdentifier,EconomicNumber,PostalCode,Province,County,City,Address,Phone,Notes,IsActive)
            VALUES ($Name,$PersonType,$NationalIdentifier,$EconomicNumber,$PostalCode,$Province,$County,$City,$Address,$Phone,$Notes,$IsActive) RETURNING Id
            """ : """
            UPDATE Customers SET Name=$Name,PersonType=$PersonType,NationalIdentifier=$NationalIdentifier,EconomicNumber=$EconomicNumber,
                PostalCode=$PostalCode,Province=$Province,County=CASE WHEN COALESCE(County,'')=$OriginalCounty THEN County ELSE $County END,City=$City,Address=$Address,Phone=$Phone,Notes=$Notes,IsActive=$IsActive
            WHERE Id=$Id RETURNING Id
            """;
        var id = Write(sql, ("Id", value.Id), ("Name", value.Name), ("PersonType", Optional(value.PersonType)),
            ("NationalIdentifier", value.NationalIdentifier), ("EconomicNumber", value.EconomicNumber), ("PostalCode", value.PostalCode),
            ("Province", value.Province), ("County", value.County), ("OriginalCounty", customer.County), ("City", value.City), ("Address", value.Address),
            ("Phone", value.Phone), ("Notes", value.Notes), ("IsActive", value.IsActive));
        return value with { Id = id };
    }

    public void SetCustomerActive(long id, bool isActive) => Write(
        "UPDATE Customers SET IsActive=$active WHERE Id=$id RETURNING Id", ("id", id), ("active", isActive));

    public IReadOnlyList<Product> SearchProducts(string search = "")
    {
        using var connection = OpenSearchConnection();
        // Older isolated recovery databases are deliberately not migrated or made writable.
        var hasCategories = ProductCategoryMigration.HasSchema(connection);
        var hasSstid = ProductSstidMigration.HasSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM Products WHERE $search='' OR instr(search_key(Name),$search)>0
                OR instr(search_key(ProductCode),$search)>0 ORDER BY Name COLLATE NOCASE, Id
            """;
        command.Parameters.AddWithValue("$search", PersianInput.SearchKey(search).ToUpperInvariant());
        using var reader = command.ExecuteReader();
        var result = new List<Product>();
        while (reader.Read()) result.Add(new Product
        {
            Id = reader.GetInt64(reader.GetOrdinal("Id")), Name = Text(reader, "Name"), ProductCode = Text(reader, "ProductCode"),
            Sstid = hasSstid ? Text(reader,"Sstid") : "",
            Category = hasCategories ? Text(reader, "Category") : ProductCategories.Concrete,
            Unit = Text(reader, "Unit"), DefaultUnitPriceMinor = reader.GetInt64(reader.GetOrdinal("DefaultUnitPriceMinor")),
            IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
        });
        return result;
    }

    public Product SaveProduct(Product product)
    {
        var value = MasterDataValidation.Normalize(product);
        var sql = value.Id == 0 ? """
            INSERT INTO Products (Name,ProductCode,Unit,DefaultUnitPriceMinor,IsActive,Category,Sstid)
            VALUES ($Name,$ProductCode,$Unit,$Price,$IsActive,$Category,$Sstid) RETURNING Id
            """ : """
            UPDATE Products SET Name=$Name,ProductCode=$ProductCode,Unit=$Unit,DefaultUnitPriceMinor=$Price,IsActive=$IsActive,Category=$Category,Sstid=$Sstid
            WHERE Id=$Id RETURNING Id
            """;
        try
        {
            using var connection = connections.OpenConnection();
            using var transaction = connection.BeginTransaction();
            using (var unit = connection.CreateCommand())
            {
                unit.Transaction = transaction;
                unit.CommandText = "INSERT INTO Units (Name) VALUES ($name) ON CONFLICT(Name) DO NOTHING";
                unit.Parameters.AddWithValue("$name", value.Unit);
                unit.ExecuteNonQuery();
            }
            var id = Write(connection, transaction, sql, ("Id", value.Id), ("Name", value.Name), ("ProductCode", Optional(value.ProductCode)),
                ("Unit", value.Unit), ("Price", value.DefaultUnitPriceMinor), ("IsActive", value.IsActive), ("Category", value.Category), ("Sstid",value.Sstid));
            transaction.Commit();
            return value with { Id = id };
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        {
            throw new DataValidationException("کد کالا تکراری است؛ کد دیگری وارد کنید یا آن را خالی بگذارید.");
        }
    }

    public void SetProductActive(long id, bool isActive) => Write(
        "UPDATE Products SET IsActive=$active WHERE Id=$id RETURNING Id", ("id", id), ("active", isActive));

    public IReadOnlyList<string> GetUnits()
    {
        using var connection = connections.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Units ORDER BY Name";
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    public string AddUnit(string name)
    {
        var normalized = UnitNames.Normalize(name);
        using var connection = connections.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Units (Name) VALUES ($name)";
        command.Parameters.AddWithValue("$name", normalized);
        try { command.ExecuteNonQuery(); }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        {
            throw new DataValidationException("این واحد قبلاً ثبت شده است؛ آن را از فهرست انتخاب کنید.");
        }
        return normalized;
    }

    public void DeleteUnit(string name)
    {
        var normalized = UnitNames.Normalize(name);
        using var connection = connections.OpenConnection();
        connection.CreateFunction<string, string>("unit_key", UnitNames.Normalize, isDeterministic: true);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM Products WHERE unit_key(Unit)=$name)";
        command.Parameters.AddWithValue("$name", normalized);
        if (Convert.ToInt64(command.ExecuteScalar()) != 0)
            throw new DataValidationException("این واحد در کالاهای موجود استفاده شده و قابل حذف نیست.");
        command.CommandText = "DELETE FROM Units WHERE Name=$name";
        if (command.ExecuteNonQuery() != 1) throw new DataValidationException("واحد یافت نشد؛ فهرست را دوباره بارگذاری کنید.");
        transaction.Commit();
    }

    private SqliteConnection OpenSearchConnection()
    {
        var connection = connections.OpenConnection();
        connection.CreateFunction<string?, string>("search_key", value => PersianInput.SearchKey(value).ToUpperInvariant(), isDeterministic: true);
        return connection;
    }

    private long Write(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = connections.OpenConnection();
        return Write(connection, null, sql, parameters);
    }

    private static long Write(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
        var result = command.ExecuteScalar();
        if (result is null) throw new DataValidationException("رکورد یافت نشد؛ فهرست را دوباره بارگذاری کنید.");
        return Convert.ToInt64(result);
    }

    private static object Optional(string value) => value.Length == 0 ? DBNull.Value : value;
    private static string Text(SqliteDataReader reader, string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? "" : reader.GetString(reader.GetOrdinal(column));
}
