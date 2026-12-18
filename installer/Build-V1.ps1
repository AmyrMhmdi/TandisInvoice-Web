[CmdletBinding()]
param([string]$Iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe', [switch]$PackageExistingPayload)
$ErrorActionPreference = 'Stop'
$installerVersion = '1.1.3'
$outputName = 'TandisInvoice-V1.1.3-Setup'
$project = Split-Path $PSScriptRoot -Parent
$app = Join-Path $project 'src\TandisInvoice.App\TandisInvoice.App.csproj'
$work = Join-Path $project ".local\installer\$installerVersion"
$build = Join-Path $work 'build'
$payload = Join-Path $work 'payload'
$output = Join-Path $work 'output'
$reference = Join-Path $project 'Reference\فاکتور ها.xlsx'
$referenceHash = 'EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E'
if (!(Test-Path -LiteralPath $Iscc)) { throw 'Inno Setup compiler is required.' }
if (!$PackageExistingPayload -and (Test-Path -LiteralPath $payload)) { throw 'Payload already exists; use explicit -PackageExistingPayload only after review. Nothing was removed.' }
if ($PackageExistingPayload -and !(Test-Path -LiteralPath $payload -PathType Container)) { throw 'No existing payload to validate/package.' }
if (Test-Path -LiteralPath (Join-Path $output ($outputName + '.exe'))) { throw 'Installer already exists; nothing will be overwritten.' }
$buildCommit = (& git -C $project rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the source commit.' }
$sourceCommit = 'dd9a308675fee72719f6831bab27afae52b1cdec'
$sourceBranch = (& git -C $project branch --show-current).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceBranch -ne 'codex/v1-release') { throw 'V1.1.3 requires codex/v1-release. V2 is forbidden.' }
& git -C $project merge-base --is-ancestor $sourceCommit $buildCommit
if ($LASTEXITCODE -ne 0) { throw 'The approved V1 source is not an ancestor of this packaging checkout.' }
& git -C $project diff --quiet $sourceCommit -- src
if ($LASTEXITCODE -ne 0 -or (& git -C $project ls-files --others --exclude-standard -- src)) { throw 'Application sources differ from the approved V1 baseline.' }
if ((Get-FileHash -LiteralPath $reference -Algorithm SHA256).Hash -ne $referenceHash) { throw 'Reference hash mismatch.' }

if (!$PackageExistingPayload) {
# Restore is isolated from normal build assets and tracked dependency lockfiles.
& dotnet restore $app -r win-x64 --artifacts-path $build -p:SelfContained=true "-p:Version=$installerVersion" -p:RuntimeFrameworkVersion=10.0.13 -p:NuGetLockFilePath=obj/installer.packages.lock.json --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Runtime/dependency restore failed; no packaging build was attempted.' }
# This is the ONE Release packaging build. Never retry automatically.
& dotnet publish $app -c Release -r win-x64 --self-contained true --no-restore --artifacts-path $build -o $payload --disable-build-servers -m:1 "-p:Version=$installerVersion" "-p:SourceRevisionId=$sourceCommit" -p:RuntimeFrameworkVersion=10.0.13 -p:NuGetLockFilePath=obj/installer.packages.lock.json -p:DebugSymbols=false -p:DebugType=None -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:PublishSingleFile=false --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'The single Release packaging build failed. Stop and review; do not automatically rebuild.' }
}

# Publish does not automatically carry NuGet/runtime license text into the output.
# Copy official cached package notices, never fonts or source/user data.
$assets = Get-Content -LiteralPath (Join-Path $build 'obj\TandisInvoice.App\project.assets.json') -Raw | ConvertFrom-Json
$cache = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$corePack = Join-Path $cache 'microsoft.netcore.app.runtime.win-x64\10.0.13'
$desktopPack = Join-Path $cache 'microsoft.windowsdesktop.app.runtime.win-x64\10.0.13'
$notices = Join-Path $payload 'Notices'
[IO.Directory]::CreateDirectory($notices) | Out-Null
Copy-Item -LiteralPath (Join-Path $corePack 'LICENSE.TXT') -Destination (Join-Path $payload 'LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $corePack 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $payload 'THIRD-PARTY-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $desktopPack 'LICENSE') -Destination (Join-Path $notices 'WindowsDesktop-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'third-party\Apache-2.0.txt') -Destination (Join-Path $notices 'Apache-2.0.txt')
$dependencyNotices = @('Official .NET runtime MIT license and third-party notices accompany this application.', 'SQLitePCLRaw Apache 2.0 text: https://www.apache.org/licenses/LICENSE-2.0.txt', 'Vazirmatn UI font: see Assets/Fonts/Vazirmatn/OFL.txt and AUTHORS.txt.', '')
foreach ($packageName in @('microsoft.data.sqlite.core','sqlitepclraw.core','sqlitepclraw.bundle_e_sqlite3','sqlitepclraw.provider.e_sqlite3','sqlitepclraw.lib.e_sqlite3')) {
    $version = if ($packageName -like 'sqlitepclraw*') { '2.1.13' } else { '10.0.13' }
    [xml]$spec = Get-Content -LiteralPath (Join-Path $cache "$packageName\$version\$packageName.nuspec") -Raw
    $dependencyNotices += ('{0} {1}: {2}; {3}; {4}' -f $spec.package.metadata.id,$spec.package.metadata.version,$spec.package.metadata.license.InnerText,$spec.package.metadata.copyright,$spec.package.metadata.licenseUrl)
}
$dependencyNotices | Set-Content -LiteralPath (Join-Path $notices 'Dependency-licenses.txt') -Encoding utf8

$required = @('TandisInvoice.App.exe','TandisInvoice.App.dll','TandisInvoice.Core.dll','TandisInvoice.Infrastructure.dll','Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','e_sqlite3.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll','PresentationFramework.dll','WindowsBase.dll','TandisInvoice.App.runtimeconfig.json','TandisInvoice.App.deps.json','LICENSE.txt','THIRD-PARTY-NOTICES.txt','Notices\Apache-2.0.txt','Notices\WindowsDesktop-LICENSE.txt','Assets\Fonts\Vazirmatn\OFL.txt','Assets\Fonts\Vazirmatn\AUTHORS.txt','Reference\فاکتور ها.xlsx')
foreach ($name in $required) { if (!(Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)) { throw "Missing required payload: $name" } }
foreach ($name in @('TandisInvoice.App.dll','TandisInvoice.Core.dll','TandisInvoice.Infrastructure.dll')) {
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload $name)).ProductVersion -ne "$installerVersion+$sourceCommit") { throw "Stale/mismatched app payload: $name" }
    if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes((Join-Path $payload $name))).Contains('Proforma',[StringComparison]::OrdinalIgnoreCase)) { throw "V2/proforma code is forbidden: $name" }
}
$config = Get-Content -LiteralPath (Join-Path $payload 'TandisInvoice.App.runtimeconfig.json') -Raw | ConvertFrom-Json
if ($config.runtimeOptions.framework -or $config.runtimeOptions.frameworks -or !($config.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' -and $_.version -eq '10.0.13' })) { throw 'Payload is not the expected self-contained Desktop runtime.' }
foreach ($name in @('TandisInvoice.App.exe','e_sqlite3.dll','coreclr.dll')) {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $payload $name))
    $pe = [BitConverter]::ToInt32($bytes,60)
    if ([BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x8664) { throw "Unexpected native architecture: $name" }
}
$entries = [Collections.Generic.List[string]]::new()
$manifest = @()
foreach ($file in (Get-ChildItem -LiteralPath $payload -File -Recurse | Sort-Object FullName)) {
    $relative = [IO.Path]::GetRelativePath($payload,$file.FullName)
    if ($relative -match '(?i)(^|\\)(TestOutput|Backups|RestoreTests|Tests)(\\|$)|\.db($|[-.])|\.sqlite[0-9]*$|\.(pdb|cs|csproj|ttf|otf|log)$|TandisInvoice\.demo\.json|PortableDemo\.json|DEMO|ExcelPrototype') { throw "Forbidden payload: $relative" }
    if ($file.Extension -notin @('.exe','.dll','.json','.txt','.xlsx','.config','.dat')) { throw "Unreviewed payload type: $relative" }
    $directory = [IO.Path]::GetDirectoryName($relative)
    $destination = if ($directory) { '{app}\' + $directory } else { '{app}' }
    $entries.Add(('Source: "{0}"; DestDir: "{1}"; Flags: ignoreversion' -f $file.FullName,$destination))
    $manifest += [pscustomobject]@{Path=$relative;Length=$file.Length;SHA256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash}
}
if ((Get-FileHash -LiteralPath (Join-Path $payload 'Reference\فاکتور ها.xlsx') -Algorithm SHA256).Hash -ne $referenceHash -or (Get-FileHash -LiteralPath $reference -Algorithm SHA256).Hash -ne $referenceHash) { throw 'Reference/published template hash mismatch.' }
[IO.Directory]::CreateDirectory($output) | Out-Null
$include = Join-Path $work 'PayloadFiles.iss'
[IO.File]::WriteAllLines($include,$entries,[Text.UTF8Encoding]::new($true))
$manifest | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $work 'payload-manifest.json') -Encoding utf8
[pscustomobject]@{InstallerVersion=$installerVersion;SourceCommit=$sourceCommit;PackagingBaseCommit=$buildCommit;SourceBranch=$sourceBranch;Schema=7;RuntimeVersion='10.0.13';RuntimeIdentifier='win-x64';InstallerScriptSHA256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'TandisInvoice.iss') -Algorithm SHA256).Hash} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work 'build-provenance.json') -Encoding utf8
& $Iscc /Qp "/DAppVersion=$installerVersion" "/DOutputName=$outputName" "/DPayloadFiles=$include" "/DOutputRoot=$output" (Join-Path $PSScriptRoot 'TandisInvoice.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno compilation failed. The application must not be rebuilt automatically.' }
$setup = Join-Path $output ($outputName + '.exe')
(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash | Set-Content -LiteralPath ($setup + '.sha256') -Encoding ascii
Write-Output $setup
