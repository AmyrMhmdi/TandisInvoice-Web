using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TandisInvoice.Infrastructure.Backup;

public sealed record RecoveryCandidateEvidence(string Database,string BackupSha256,string StateSha256,string SchemaSha256,bool CheckDbPassed,bool ReadOnly);
public sealed partial class SqlSandboxBackup
{
    // No endpoint or managed-worker activation. An explicit operator approval is mandatory.
    // Restores only a fresh generated database; never replaces or modifies Source.
    public RecoveryCandidateEvidence PrepareRecoveryCandidate(Stream upload,long length,string sha256,string root,string service,
        bool separatelyApproved,Action<string> progress)
    {
        Require(separatelyApproved,"Separate isolated restore approval required.");
        RecoveryCandidateEvidence? result=null;
        ValidateUploadedBackup(upload,length,sha256,root,service,progress,(source,folder,backup,target,family)=>
        {
            var schema=RecoverySchema(source);
            using var plan=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"IsolatedRestorePlan.json")));
            Require(plan.RootElement.GetProperty("target").GetString()==target&&Regex.IsMatch(target,"^TandisWeb_RestoreCheck_[0-9a-f]{32}$"),"Generated isolated target required.");
            var allocations=new List<(string Path,long Bytes)>();
            var moves=new List<string>();var args=new List<(string,object)>{("@file",backup)};
            foreach(var file in plan.RootElement.GetProperty("files").EnumerateArray())
            {
                var path=file.GetProperty("path").GetString()!;var logical=file.GetProperty("logical").GetString()!;
                Require(Path.GetDirectoryName(Path.GetFullPath(path))==Path.GetFullPath(folder)&&!File.Exists(path)&&!Directory.Exists(path),"Isolated file destination is not free.");
                Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM sys.master_files WHERE physical_name=@path;",null,("@path",path)))==0,"File destination registered.");
                var bytes=ReadRecoveryFileSize(file.GetProperty("size"));allocations.Add((path,bytes));
                var n=moves.Count;moves.Add("MOVE @logical"+n+" TO @target"+n);args.Add(("@logical"+n,logical));args.Add(("@target"+n,path));
            }
            Require(moves.Count>=2&&Hash(backup)==sha256,"Incomplete plan or changed backup.");
            Require(Convert.ToInt32(Scalar(source,"SELECT COUNT(*) FROM sys.databases WHERE name=@name;",null,("@name",target)))==0,"No overwrite permitted.");
            RequireRecoveryWorkspace(source,allocations,[(folder,length)]);
            WriteNew(Path.Combine(folder,"RecoveryCandidateStarted.json"),new{target,sha256,family,at=DateTimeOffset.UtcNow});
            progress("IsolatedRestore");
            Run(source,"RESTORE DATABASE ["+target+"] FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR,RECOVERY,RESTRICTED_USER,"+string.Join(',',moves)+";",null,args.ToArray());
            Run(source,"ALTER DATABASE ["+target+"] SET DISABLE_BROKER; ALTER DATABASE ["+target+"] SET READ_ONLY;");
            using var candidate=Open(target);
            Require((Guid)Scalar(candidate,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")==family,"Candidate family differs.");
            Require((string)Scalar(candidate,"SELECT CONCAT(state_desc,':',is_read_only,':',user_access_desc,':',is_broker_enabled,':',is_trustworthy_on,':',is_db_chaining_on) FROM sys.databases WHERE database_id=DB_ID();")=="ONLINE:1:RESTRICTED_USER:0:0:0","Candidate is not safely isolated.");
            EnsureCandidateRecoverySchema(source,candidate,target);
            progress("Schema");Require(RecoverySchema(candidate)==schema,"Candidate schema/security incompatible; no migration is applied.");
            RequireRecoveryWorkspace(candidate);
            progress("CheckDb");CheckRecoveryCandidate(candidate);
            // Existing strict protected-table digest rejects an unknown/incomplete table contract.
            progress("Completeness");var state=Digest(candidate);
            result=new(target,sha256,state,schema,true,true);
            WriteNew(Path.Combine(folder,"RecoveryCandidateVerified.json"),result);
        });
        return result??throw new InvalidOperationException("Candidate evidence missing.");
    }
    internal static long ReadRecoveryFileSize(JsonElement size)
    {
        long bytes=0;
        var valid=size.ValueKind switch
        {
            JsonValueKind.Number=>size.TryGetInt64(out bytes),
            JsonValueKind.String=>long.TryParse(size.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out bytes),
            _=>false
        };
        Require(valid&&bytes>0,"Invalid isolated allocation.");
        return bytes;
    }
    internal static void EnsureCandidateRecoverySchema(DbConnection source,DbConnection candidate,string target)
    {
        Require(IsIsolatedName(target)&&candidate.Database==target,"Generated non-issuing candidate required.");
        if(Convert.ToInt32(Scalar(source,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==0)return;
        var historicalPolicy=HasHistoricalRecoveryPolicy(source);
        var importNumberPolicy=ImportNumberPolicyHash(source)=="CF12495AEF3B97BAA1E1A0F85B5875DB2C71DF64F5E05FC861FEBA1A55CD03EE";
        var installed=Convert.ToInt32(Scalar(candidate,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==1;
        Run(candidate,"ALTER DATABASE ["+target+"] SET READ_WRITE WITH NO_WAIT;");
        try
        {
            if(installed){InstallRecoveryUnicodeRepair(candidate);if(historicalPolicy)InstallHistoricalRecoveryPolicy(candidate);}else InstallRecoverySchema(candidate,includeHistoricalPolicy:historicalPolicy);
            if(importNumberPolicy)InstallImportNumberPolicy(candidate);
        }
        finally{Run(candidate,"ALTER DATABASE ["+target+"] SET READ_ONLY WITH NO_WAIT;");}
    }
    internal static void InstallRecoverySchema(DbConnection connection,bool rehearseRollback=false,bool includeHistoricalPolicy=false)
    {
        using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery025.sql")??throw new InvalidOperationException("Recovery migration missing.");
        using var reader=new StreamReader(input);var script=reader.ReadToEnd();
        script=string.Join("\n",script.Split('\n').Where(line=>!line.TrimStart().StartsWith(":",StringComparison.Ordinal)));
        if(rehearseRollback)Require(IsIsolatedName((string)Scalar(connection,"SELECT DB_NAME();")),"Rollback rehearsal requires an isolated database.");
        var batches=Regex.Split(script,@"(?im)^GO\s*$").Where(v=>!string.IsNullOrWhiteSpace(v)).ToArray();
        Run(connection,"BEGIN TRANSACTION;");
        try
        {
            for(var i=0;i<batches.Length;i++)
                Run(connection,rehearseRollback&&i==batches.Length-1?batches[i].Replace("COMMIT;","THROW 52999,N'Isolated migration rollback rehearsal.',1;",StringComparison.Ordinal):batches[i]);
            // 025's inner COMMIT leaves this outer transaction open.
            InstallRecoveryUnicodeRepair(connection);
            if(includeHistoricalPolicy)InstallHistoricalRecoveryPolicy(connection);
            Run(connection,"COMMIT TRANSACTION;");
        }
        catch{try{Run(connection,"IF XACT_STATE()<>0 ROLLBACK;");}catch{}throw;}
    }
    internal static void InstallRecoveryUnicodeRepair(DbConnection connection)
    {
        Require(IsIsolatedName(connection.Database),"Unicode migration runner requires an isolated recovery candidate.");
        using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery026.sql")??throw new InvalidOperationException("Unicode recovery migration missing.");
        using var reader=new StreamReader(input,new UTF8Encoding(false,true));
        Run(connection,reader.ReadToEnd());
    }
    private static bool HasHistoricalRecoveryPolicy(DbConnection connection)
        =>Convert.ToInt32(Scalar(connection,"SELECT CASE WHEN OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxExcel')) LIKE N'%RecoveryFinalizedImportGuard027%' AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxExcelContext')) LIKE N'%FinalizedReserved%' THEN 1 ELSE 0 END;"))==1;
    internal static void InstallHistoricalRecoveryPolicy(DbConnection connection)
    {
        Require(IsIsolatedName(connection.Database),"Recovery policy migration runner requires an isolated candidate.");
        using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery027.sql")??throw new InvalidOperationException("Historical recovery policy migration missing.");
        using var reader=new StreamReader(input,new UTF8Encoding(false,true));Run(connection,reader.ReadToEnd());
    }
    private static string ImportNumberPolicyHash(DbConnection connection)
        =>(string)Scalar(connection,"SELECT COALESCE(CONVERT(varchar(64),HASHBYTES('SHA2_256',REPLACE(TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxExcel'))),NCHAR(13),N'')),2),'');");
    private static void InstallImportNumberPolicy(DbConnection connection)
    {
        Require(IsIsolatedName(connection.Database),"Import number policy requires an isolated candidate.");
        var hash=ImportNumberPolicyHash(connection);
        if(hash=="CF12495AEF3B97BAA1E1A0F85B5875DB2C71DF64F5E05FC861FEBA1A55CD03EE")return;
        Require(hash=="72D8054591D6AAE82191DBC7C85ECE5C57D113C4B83790513D0C5881979B7EF0","Unexpected Import procedure; no policy adoption.");
        using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery028.sql")??throw new InvalidOperationException("Import number policy missing.");
        using var reader=new StreamReader(input,new UTF8Encoding(false,true));Run(connection,reader.ReadToEnd());
    }
    internal static void CheckRecoveryCandidate(DbConnection candidate)
    {
        using var q=Command(candidate,"DBCC CHECKDB WITH NO_INFOMSGS,ALL_ERRORMSGS,TABLERESULTS;");
        using var reader=q.ExecuteReader();
        do{Require(!reader.Read(),"CHECKDB reported errors; repair is prohibited.");}while(reader.NextResult());
    }
    internal static string RecoverySchemaHash(string schemaJson)
    {
        var bytes=Encoding.UTF8.GetBytes(schemaJson);
        var reader=new Utf8JsonReader(bytes);var objects=false;var copied=0;
        using var normalized=new MemoryStream();
        while(reader.Read())
        {
            if(reader.TokenType==JsonTokenType.PropertyName&&reader.CurrentDepth==1&&reader.ValueTextEquals("Objects"))
            {
                if(!reader.Read()||reader.TokenType!=JsonTokenType.StartArray)throw new InvalidDataException("Schema Objects array required.");
                objects=true;continue;
            }
            if(objects&&reader.TokenType==JsonTokenType.EndArray&&reader.CurrentDepth==1){objects=false;continue;}
            if(!objects||reader.TokenType!=JsonTokenType.PropertyName||reader.CurrentDepth!=3||!reader.ValueTextEquals("definition"))continue;
            if(!reader.Read())throw new InvalidDataException("Module definition missing.");
            if(reader.TokenType==JsonTokenType.Null)continue;
            if(reader.TokenType!=JsonTokenType.String)throw new InvalidDataException("Module definition must be text or null.");
            // Copy every other schema/security byte verbatim. Canonicalize only this string token.
            var start=checked((int)reader.TokenStartIndex);
            normalized.Write(bytes,copied,start-copied);
            using(var writer=new Utf8JsonWriter(normalized))
            {writer.WriteStringValue(reader.GetString()!.Trim());writer.Flush();}
            copied=checked((int)reader.BytesConsumed);
        }
        normalized.Write(bytes,copied,bytes.Length-copied);
        return Convert.ToHexString(SHA256.HashData(normalized.ToArray()));
    }
    private static string RecoverySchema(DbConnection connection)
    {
        // Canonical names avoid allocation-order differences after an isolated version upgrade.
        const string sql="SELECT (SELECT SCHEMA_NAME(o.schema_id) [Schema],o.name,o.type,OBJECT_NAME(o.parent_object_id) Parent,m.definition,USER_NAME(m.execute_as_principal_id) ExecuteAs FROM sys.objects o LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id WHERE o.is_ms_shipped=0 ORDER BY SCHEMA_NAME(o.schema_id),o.name,o.type FOR JSON PATH,INCLUDE_NULL_VALUES) Objects,(SELECT OBJECT_SCHEMA_NAME(c.object_id) [Schema],OBJECT_NAME(c.object_id) [Object],c.column_id,c.name,TYPE_NAME(c.user_type_id) [Type],c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.collation_name,OBJECT_DEFINITION(c.default_object_id) [Default],cc.definition Computed FROM sys.columns c JOIN sys.objects o ON o.object_id=c.object_id LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id WHERE o.is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(c.object_id),OBJECT_NAME(c.object_id),c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES) Columns,(SELECT OBJECT_SCHEMA_NAME(i.object_id) [Schema],OBJECT_NAME(i.object_id) [Object],i.name,i.type,i.is_unique,i.is_primary_key,i.is_disabled,i.filter_definition FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id WHERE o.is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(i.object_id),OBJECT_NAME(i.object_id),i.name FOR JSON PATH,INCLUDE_NULL_VALUES) Indexes,(SELECT OBJECT_SCHEMA_NAME(ic.object_id) [Schema],OBJECT_NAME(ic.object_id) [Object],i.name,ic.index_column_id,ic.key_ordinal,COL_NAME(ic.object_id,ic.column_id) [Column],ic.is_descending_key,ic.is_included_column FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id JOIN sys.objects o ON o.object_id=ic.object_id WHERE o.is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(ic.object_id),OBJECT_NAME(ic.object_id),i.name,ic.index_column_id FOR JSON PATH,INCLUDE_NULL_VALUES) IndexColumns,(SELECT p.class,OBJECT_SCHEMA_NAME(p.major_id) [Schema],OBJECT_NAME(p.major_id) [Object],p.minor_id,USER_NAME(p.grantee_principal_id) Grantee,USER_NAME(p.grantor_principal_id) Grantor,p.type,p.state FROM sys.database_permissions p ORDER BY p.class,OBJECT_SCHEMA_NAME(p.major_id),OBJECT_NAME(p.major_id),p.minor_id,USER_NAME(p.grantee_principal_id),USER_NAME(p.grantor_principal_id),p.type FOR JSON PATH,INCLUDE_NULL_VALUES) Permissions,(SELECT name,type,sid,authentication_type FROM sys.database_principals WHERE principal_id>0 ORDER BY name FOR JSON PATH,INCLUDE_NULL_VALUES) Principals,(SELECT USER_NAME(role_principal_id) [Role],USER_NAME(member_principal_id) Member FROM sys.database_role_members ORDER BY USER_NAME(role_principal_id),USER_NAME(member_principal_id) FOR JSON PATH) Memberships,(SELECT OBJECT_SCHEMA_NAME(f.parent_object_id) [Schema],OBJECT_NAME(f.parent_object_id) Parent,f.name,OBJECT_NAME(f.referenced_object_id) Referenced,f.is_disabled,f.is_not_trusted,f.delete_referential_action,f.update_referential_action FROM sys.foreign_keys f WHERE f.is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(f.parent_object_id),OBJECT_NAME(f.parent_object_id),f.name FOR JSON PATH,INCLUDE_NULL_VALUES) ForeignKeys,(SELECT OBJECT_NAME(constraint_object_id) [Constraint],constraint_column_id,COL_NAME(parent_object_id,parent_column_id) Parent,COL_NAME(referenced_object_id,referenced_column_id) Referenced FROM sys.foreign_key_columns ORDER BY OBJECT_NAME(constraint_object_id),constraint_column_id FOR JSON PATH) ForeignKeyColumns,(SELECT OBJECT_SCHEMA_NAME(parent_object_id) [Schema],OBJECT_NAME(parent_object_id) Parent,name,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(parent_object_id),OBJECT_NAME(parent_object_id),name FOR JSON PATH,INCLUDE_NULL_VALUES) Checks,(SELECT OBJECT_SCHEMA_NAME(parent_id) [Schema],OBJECT_NAME(parent_id) Parent,name,is_disabled,is_instead_of_trigger FROM sys.triggers WHERE is_ms_shipped=0 ORDER BY OBJECT_SCHEMA_NAME(parent_id),OBJECT_NAME(parent_id),name FOR JSON PATH) Triggers FOR JSON PATH,WITHOUT_ARRAY_WRAPPER;";
        return RecoverySchemaHash((string)Scalar(connection,"SELECT ("+sql.TrimEnd(';')+");"));
    }
}
