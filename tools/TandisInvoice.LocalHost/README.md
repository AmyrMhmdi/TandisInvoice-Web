# Development start/update and stop

Double-click root Run-TandisWeb.bat to synchronize source, build only when needed, start/restart, check authenticated HTTP, then open the browser app window. Stop-TandisWeb.bat gracefully stops the registered project host. Closing the browser does NOT stop it. There is no watchdog or eight-hour timer. Finish saves before Run/Stop. A shared named mutex serializes these commands; concurrent operations fail clearly.

## Source and deployment tracking

SHA-256 covers API/Core/Infrastructure/frontend source, assets, dependency manifests, root build configuration and launcher scripts, including uncommitted source. Do not Run during unfinished edits. Changes during build are rejected. Existing dependency assets/node_modules are required: dotnet build -c Debug --no-restore and npm run build with a separate outDir, no installs/restore/tests. A failed build leaves the old host untouched and displays an error; it never calls that host "latest".

Immutable releases live in ignored .local/TandisWebLauncher/releases/<id>: api/ and sibling TandisInvoice.Frontend/dist/. The existing frontend-path convention is preserved without API changes. A manifest records source/artifact SHA-256; the deployment pointer is written only after HTTP readiness. Matching source and verified artifacts skip builds; matching active process/release skips restart. Original bin/dist and staged FunctionalBatch4 are not overwritten. First Run builds current source including the newest functional batches. Logs and previous releases are retained, not automatically pruned.

SqlSourceBaseline.json pins the source inventory at the accepted installed 001-003/005-016 checkpoint; 004 stays deferred. New/changed SQL files block activation pending separately reviewed database compatibility. This is not a fresh SQL catalog audit and cannot infer undocumented dependencies from arbitrary future C# code. Readiness failures remain visible; migrations/grants are never run. Never regenerate the baseline automatically to bypass a blocker.

## Security, ownership, and shutdown

Reuse the existing Credential Manager helper, standard MACHINE\TandisSandboxRunner account, Windows NTLM/loopback and fixed SQL sandbox. No passwords are written to scripts, arguments or state. Normal safe CRUD/issuance/lifecycle remain available; correction checkpoints, tax-status writes, imports/sync and backup-dependent features stay disabled. Startup uses GET only and verifies anonymous denial. No URL ACL/firewall/SQL permissions or execution-policy changes.

Sessions record PID, canonical image, creation FILETIME and release. The old eight-hour host ownership record was imported once to permanent LegacyHost.json; temporary scripts are not dependencies. A live legacy host is replaced after successful staging; its watchdog then observes its original process exit and cannot affect the new PID/creation time. Stale PID records never authorize stopping another process. Unknown project processes or occupied ports fail closed.

Stop verifies session identity, actual owner and image. A separate unprivileged PowerShell helper attaches only to the host console, verifies it contains the host and helper ONLY, and sends Ctrl+C. ASP.NET has 40 seconds to drain/exit. No kill by name/port and no force termination on failure. If attachment/access is unavailable or the console is shared, Stop reports logs and refuses an unsafe signal. Only Active.json is cleared after verified exit; evidence/deployments/browser profile remain. The browser may stay open after Stop.

Requires PowerShell 7.5+, existing dotnet/npm/dependencies, Chrome or Edge, and established account/permissions. Respects execution policy. Run-TandisWeb.ps1 -CheckOnly checks source/SQL files without building, starting or accessing SQL/credentials. -NoBrowser supports controlled start/stop verification without opening a browser. Failed startup is cleaned up only by verified graceful shutdown; if cleanup fails, the session is retained and the error is explicit. No automatic retry/rollback restart.

## Verification checkpoint — 2026-11-19

Real no-browser cycle PASS: staged latest API/frontend, gracefully replaced legacy PID 2288, authenticated HTTP readiness and anonymous denial, second Run reused the same PID without build/restart, then Stop gracefully exited and cleared Active.json. Port 5190 free afterward. Release 27a70190a083497fb169ae629c0d5789; source DC6FA52887EF (full hashes retained in the deployment manifest). No SQL writes, migrations, functional test suites or browser navigation were performed. Browser app-window launch was not visually retested.
# Company SQL service identity delivery contract

Standalone installer source: `Install-VM.ps1` in this directory; package it at the clean-install root with its existing contracts. Run only the complete verified package, never this source file by itself. `InstallationProfile.template.json` supplies the default virtual SQL account and an initially empty `SqlServiceSid`.

The optional `-SqlServiceIdentity 'NETBIOSDOMAIN\dedicated_sql_account'` supports a pre-provisioned domain account for the existing local SQL2022 named instance `TANDIS_TEST`. On a Domain Controller both this option and a separate `-DomainRunnerIdentity` are required. The virtual default remains supported on non-DC systems; older virtual profiles without a SQL SID pin remain readable. No passwords for the SQL service are collected/stored by Tandis; SQL Setup/Configuration Manager and AD administration remain IT responsibilities.

Before provisioning, the installer validates the named Windows service and its actual running-process owner SID, captures SQL metadata's exact account spelling and checks its SID, then pins it in the installed profile. Profile loads validate the pin and service SID, rejecting unresolved/built-in/local accounts and Operator/Runner collisions. Existing compiled name/ACL guards remain unchanged; they are not newly claimed to read `SqlServiceSid` per operation. IT must verify effective nested privileged-group membership is absent, account use is dedicated, service-logon rights and SQL data/log/proof access are appropriate. The unrelated accounting default instance/NETWORKSERVICE account is never reconfigured.

