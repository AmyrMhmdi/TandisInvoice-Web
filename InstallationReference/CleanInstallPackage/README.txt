FRESH COMPANY INSTALLATION — preserve existing accounting SQL2019 and all databases/services.
Installer separately prepares SQL Server2022 named TANDIS_TEST (never default instance),
dedicated operator and pre-provisioned unprivileged domain runner, required logon rights,
PowerShell7.6, .NET/ASP.NET10 runtime, supported ODBC SQLCMD/driver, DNS and trusted certificate.
Run elevated as the authorized independent operator. Target D:\TandisInvoice-Web,
TandisWeb_Sandbox database, dedicated runner login/private stores must be unused.
No adoption, reset or overwrite. On Domain Controller supply -DomainRunnerIdentity.

pwsh -NoProfile -File .\Install-VM.ps1 -PackageInventorySha256 <externally supplied final inventory SHA256> -DomainRunnerIdentity 'DOMAIN\runner' -SqlServiceIdentity 'DOMAIN\sql_service' -EnableRecovery -EnableHistoricalImport

Omit capability switches if not authorized. Recovery capability never executes cutover.
Excel synchronization remains independently disabled. Manual startup is primary:
Start Tandis.lnk / Stop Tandis.lnk. Optional -EnableAutomaticStartup requires separate
actual unattended/reboot acceptance. No passwords in shortcuts or scripts.

Optional internal HTTPS: -EnableLanAccess -ConfirmInternalOnlyLan -LanHostname <DNS name>
-LanAddress <private IPv4> -LanCertificateThumbprint <trusted existing machine cert thumbprint>.
Default LAN port5191; localhost5190 retained, Windows authentication only. Installer
confirms internal-only reachability; no internet exposure or certificate bypass.
Windows Firewall is unchanged; while disabled it enforces NO firewall restrictions.

Fresh-install acceptance: confirm pinned identities/domain runner token/private profile,
DPAPI and ACLs; empty database; browser Windows authentication and trusted HTTPS; desktop
start/stop twice including issuance/print; fresh heartbeat and actionable stop logs;
historical preview/import safeguards, backup/isolated restore/CHECKDB and recovery consent.
Validate financial counts/totals and numbering; retain verified backups/rollback evidence.
No test/company data, credentials, certificates, backup files or browser profiles included.

Prior isolated VM LAN,2200-row import,issuance,print preview,heartbeat and final graceful
shutdown are user-confirmed. This consolidated fresh install and actual company Domain
acceptance are pending. Original heartbeat publication exception/helper-delay root cause
remain unconfirmed. Artifact rollback safeguards do not resolve migration-deployment
rollback limitations. Never reinstall over an accepted installation or manually alter pins.
DOMAIN SQL SERVICE COMPATIBILITY (PowerShell/configuration only)
On a Domain Controller (role4/5), pre-provision SQL2022 TANDIS_TEST with a dedicated,
non-admin domain SQL service account, separate from Operator and TandisRunner.
Add the supported installer option: -SqlServiceIdentity 'NETBIOSDOMAIN\sql_service'
and the separate -DomainRunnerIdentity 'NETBIOSDOMAIN\runner'. No SQL password is
collected or stored by Tandis; SQL Setup/Configuration Manager and AD remain IT tasks.
The virtual default NT Service\MSSQL$TANDIS_TEST remains supported on non-DC systems.
Never change accounting SQL2019/MSSQLSERVER or its NETWORKSERVICE account.

Installer verifies exact named Windows service/running-process owner SID and SQL
metadata identity before provisioning. SqlServiceSid is generated and pinned with
the installed profile. Actual SQL account spelling is retained for existing compiled
validators; profile loads validate the service/SID. Built-in/local/unresolved/SID
mismatch and Operator/Runner collisions fail closed. Existing virtual profiles with
no SQL SID pin remain readable off DC; no manual profile/pin override is authorized.

IT MUST separately verify effective nested privileged-group membership is absent,
dedicated use (including other hosts/services), Log on as a service and SQL data/log
directory permissions. SID validation is not proof of all Domain group memberships.
36 mocked contract checks and9 native disposable ACL checks passed, not real Domain
acceptance. This variant needs fresh install/domain/backup/restore/import acceptance.
Previously accepted runtime/frontend/SQL payloads are unchanged; no migration/build.
The separate recent VM startup HTTP503 issue is outside this change and unresolved.
2026-12-14 ordering correction: durable pending/completed installation proof protects supported launchers. Profile pins are published as incomplete before compiled channel initialization. Direct API execution outside supported launchers is outside this guard. Actual explicit-runner/Domain continuation acceptance remains pending. Never rerun clean installation against the known partial company state; use the separate guarded continuation preflight. No automatic continuation/replay.
