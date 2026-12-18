-- Exact protected digest from installed 016; read only.
DECLARE @stateHash varchar(64),@hashes nvarchar(max)=N'';
  IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>CASE WHEN OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 30 ELSE 31 END THROW 52801,N'Backup digest schema changed; version the protected-table contract first.',1;
  SET @hashes=CONCAT(@hashes,N'AuditLogs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[AuditLogs] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'BankAccounts:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[BankAccounts] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'CompanySettings:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[CompanySettings] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Customers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Customers] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceItems:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceItems] ORDER BY [InvoiceId],[LineNumber] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReplacements:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReplacements] ORDER BY [InvoiceId],[Position] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceReportingStates:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceReportingStates] ORDER BY [Kind],[RecordId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Invoices:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Invoices] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'InvoiceStatusHistory:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[InvoiceStatusHistory] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Products:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Products] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxBankRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxBankRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCompanySettingsRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCompanySettingsRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxCustomerRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxCustomerRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxDraftRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxDraftRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceLifecycleEvents:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceLifecycleEvents] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxInvoiceNumbers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxInvoiceNumbers] ORDER BY [Number] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxLifecycleCheckpoints:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxLifecycleCheckpoints] ORDER BY [ReceiptId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxNumberingRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxNumberingRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxProductRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxProductRequests] ORDER BY [RequestKey] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'Units:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[Units] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelState:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelState] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelRequests:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelRequests] ORDER BY [RequestId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalImportBatches:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalImportBatches] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceSummaries:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceSummaries] ORDER BY [Id] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'HistoricalInvoiceDetails:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[HistoricalInvoiceDetails] ORDER BY [SummaryId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  SET @hashes=CONCAT(@hashes,N'SandboxExcelSyncJobs:',CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT * FROM dbo.[SandboxExcelSyncJobs] ORDER BY [InvoiceId] FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2));
  -- Bind restore receipts to schema/security as well as all protected data.
  SET @hashes=CONCAT(@hashes,N'Objects:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT o.object_id,o.name,o.type,o.parent_object_id,CONVERT(varchar(33),o.modify_date,126) Modified,CONVERT(varchar(64),HASHBYTES('SHA2_256',m.definition),2) ModuleHash,m.execute_as_principal_id,m.uses_ansi_nulls,m.uses_quoted_identifier FROM sys.objects o LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id WHERE o.is_ms_shipped=0 ORDER BY o.object_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Columns:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT c.object_id,c.column_id,c.name,c.user_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.collation_name,c.default_object_id FROM sys.columns c JOIN sys.objects o ON o.object_id=c.object_id WHERE o.is_ms_shipped=0 ORDER BY c.object_id,c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Indexes:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT i.object_id,i.index_id,i.name,i.is_unique,i.is_disabled,i.filter_definition,c.column_id,c.key_ordinal,c.is_included_column FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id LEFT JOIN sys.index_columns c ON c.object_id=i.object_id AND c.index_id=i.index_id WHERE o.is_ms_shipped=0 ORDER BY i.object_id,i.index_id,c.index_column_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Permissions:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions ORDER BY class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FOR JSON PATH,INCLUDE_NULL_VALUES)),2));
  SET @hashes=CONCAT(@hashes,N'Memberships:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT role_principal_id,member_principal_id FROM sys.database_role_members ORDER BY role_principal_id,member_principal_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Triggers:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_id,is_disabled,is_instead_of_trigger FROM sys.triggers WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'ForeignKeys:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,referenced_object_id,is_disabled,is_not_trusted,delete_referential_action,update_referential_action FROM sys.foreign_keys WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  SET @hashes=CONCAT(@hashes,N'Checks:',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT object_id,parent_object_id,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH)),2));
  -- 021 is optional: unchanged 27-table databases retain their exact prior digest.
  -- Dynamic reference avoids binding an uninstalled table; values remain protected.
  IF OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NOT NULL
  BEGIN
   DECLARE @unitHash varchar(64);
   EXEC sys.sp_executesql N'SELECT @h=CONVERT(varchar(64),HASHBYTES(''SHA2_256'',COALESCE((SELECT * FROM dbo.UnitIdentities ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES),N''[]'')),2);',N'@h varchar(64) OUTPUT',@h=@unitHash OUTPUT;
   SET @hashes=CONCAT(@hashes,N'UnitIdentities:',@unitHash);
  END;
  SET @hashes=CONCAT(@hashes,N'RecoveryV1:',(SELECT * FROM dbo.RecoveryState ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES),(SELECT * FROM dbo.RecoveryReservations ORDER BY Number FOR JSON PATH,INCLUDE_NULL_VALUES),(SELECT * FROM dbo.RecoveryClaims ORDER BY Number FOR JSON PATH,INCLUDE_NULL_VALUES));
  SET @stateHash=CONVERT(varchar(64),HASHBYTES('SHA2_256',@hashes),2);
SELECT @stateHash;
