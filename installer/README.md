# TandisInvoice V1.1.3 installer (1.1.3)

Production identity: `TandisInvoice.93CB6C0E-6877-4686-A438-434B7B5F112B`.
Keep this AppId, the x64/admin scope and `Program Files\TandisInvoice` for V2.
The production installer cannot accept an alternate `/DIR`; linked paths,
unregistered existing executables, running app processes and binary downgrades
are blocked. Neither setup nor uninstall closes the app automatically.

`Build-V1.ps1` restores official nuget.org dependencies into separate build assets,
leaves tracked package lockfiles unchanged, and invokes **one** Release publish for
Windows x64 with private .NET Desktop 10.0.13. It then validates runtime mode,
native architecture, required dependencies and the approved read-only Excel template
hash before compiling Inno Setup. No databases, demo/pilot binding, source, debug
symbols, portable launcher or B Nazanin font may be in the payload. The required
Excel template is installed unchanged; `.NET`/Vazirmatn notices remain included.
No trimming, ReadyToRun or single-file transformations alter the application.

```powershell
pwsh -NoProfile -File .\installer\Build-V1.ps1
```

Use PowerShell 7 (`pwsh`) for the build script (`GetRelativePath` requires modern
.NET). Inno Setup 6.7.4 and the .NET 10 SDK are required. The installer itself does
not need PowerShell or a preinstalled .NET runtime. Output is ignored by Git:
`.local\installer\1.1.3\output\TandisInvoice-V1.1.3-Setup.exe` plus its SHA-256 file.
The version-specific workspace preserves the old V1 output and never reuses its
payload. Application DLL versions/source commit must match 1.1.3 and approved V1
source `dd9a308675fee72719f6831bab27afae52b1cdec` (including the seller-address alignment
PDF fix, prior pagination correction and Persian first-run GUI). Only `codex/v1-release`
and packaging-only descendants with identical tracked/untracked application sources
are accepted. V2/proforma payload code is rejected. `build-provenance.json` records
the application source, packaging base, branch, schema 7 and Inno script hash;
the payload manifest seals every packaged file.
An existing payload/output blocks an automatic rebuild; review failures rather
than deleting user files or silently repeating a Release build.
After reviewing a packaging-only failure, `-PackageExistingPayload` validates and
packages the existing payload without restore, compilation or a second Release build.
Official runtime package license text and the Apache 2.0 license for SQLitePCLRaw
are included explicitly; see `Notices` inside the installed application.

The sole Start Menu shortcut launches the app as the ordinary user. There is no
desktop shortcut, postinstall launch, database action, font installation or AppData
entry. Uninstall removes only installed files/shortcuts/registration and leaves
unknown files alone. All app data/settings/backups remain owned by the existing
AppData/recovery infrastructure. Fresh setup remains explicit through two Persian
GUI confirmations on ordinary Start Menu launch, by the designated office account,
never a different elevated installer user. No CMD/PowerShell is needed by users.
See `Prerequisites.txt` for the legal B Nazanin installation requirement and first run.

## Isolated focused check

```powershell
$env:TANDIS_INSTALLER_AUDIT='1'
dotnet test tests/TandisInvoice.Tests/TandisInvoice.Tests.csproj --filter FullyQualifiedName~InstallerSafetyTests -m:1
```

This opt-in check compiles **synthetic fixtures**, not a second Release application:
same Inno script, separate fixed audit AppId/HKCU, temporary simulated Program Files
and a temporary shortcut inside that tree. It checks install, same-version reinstall,
1.1.2-to-1.1.3 fixture upgrade, downgrade/path/unregistered-file rejection and uninstall.
The test creates a genuine pre-workflow synthetic schema-7 production root with an issued invoice
and an online backup, plus a configured synthetic root with issued bank snapshots,
bank accounts and manual taxpayer status. It compares every data/settings/backup SHA-256 across the lifecycle,
and confirms unknown files survive uninstall. It never runs the real app or production
installer and never touches existing AppData, Reference or TestOutput. Only the owned
fixture registration/tree is cleaned up; unknown audit registrations block the test.

## Manual V1/V1.1 to V1.1.3 VMware QA update

Use synthetic company data only in VMware QA. Save/close all app instances and keep
a verified full backup. Run V1.1.3 Setup over V1/V1.1;
do not uninstall first or remove any data folders. The same AppId/path/scope is retained.
Setup changes no database. Launch as the designated ordinary office account, then
use the ordinary Start Menu shortcut. If the existing Active production database
needs workflow activation, normal launch offers an optional Persian GUI confirmation
and creates/verifies its own full backup before that transaction. Declining opens
the existing app unchanged; activation is offered again next launch. Base schema
stays 7; repeat is idempotent. Fresh installs offer two explicit Persian setup
confirmations before creating the unpublished empty production attempt. Existing
Unconfigured/ambiguous databases stop safely; no automatic adoption is permitted.
See [production workflow safety](../docs/ProductionBusinessWorkflow.md). Do not use
fresh setup to adopt existing/legacy/TEST data or bypass recovery safeguards.

## Release gates still requiring Windows VM/operator verification

- Clean supported Windows x64 machine without system .NET: install, Start Menu/icon,
  ordinary-user first-run cancel/confirmed GUI setup (no CMD), issue/reopen and SQLite load.
- Standard user plus a **different** UAC administrator: correct ordinary-user AppData,
  font visibility, PDF driver, no elevated postinstall app launch.
- Legally installed B Nazanin: approved PDF/Excel appearance, 5.5-DIP corners,
  12.5-DIP decimal dot and seven-item 4+3 pagination. No font is redistributed.
- Real Program Files/Start Menu/HKLM permissions, locked files, interrupted installer,
  disk-full, reinstall/update/uninstall and retention of synthetic data/backups.
- WMI process inspection must be available; failures block setup/uninstall safely.
- Setup is unsigned until an authorized signing certificate is provided; validate
  SmartScreen/antivirus and sign before broad rollout. Retest runtime security updates.
- Stable installer identity is **not** a database upgrade implementation. V1 stays at
  schema 7; future V2 starts at 7, needs verified schema-7 backup support and an approved
  migration design. No automatic database downgrade, proforma or V2 migration is added.

Implementation references: [Inno AppId](https://jrsoftware.org/ishelp/topic_setup_appid.htm),
[uninstall safety](https://jrsoftware.org/ishelp/topic_uninstalldeletesection.htm),
[admin/per-user separation](https://jrsoftware.org/ishelp/topic_admininstallmode.htm),
[.NET self-contained deployment](https://learn.microsoft.com/en-us/dotnet/core/deploying/).
