namespace TandisInvoice.Core;

public sealed record RecoveryActivationPlan(string BackupDirectory,string DestinationRoot,string ManifestSha256,string DatabaseId,string BackupDate,string Mode,long NextNumber,int InvoiceCount,int HistoricalCount);
public sealed record RecoveryAcknowledgements(bool Activate,bool OldMachineStopped,bool PostBackupInvoicesReconciled);
