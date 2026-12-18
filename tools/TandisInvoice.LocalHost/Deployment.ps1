# Dot-sourced by the two commands and the nonprivileged console-signal helper.
$script:Releases=Join-Path $script:RuntimeRoot 'releases'
function Enter-LauncherLock {
    $m=[Threading.Mutex]::new($false,'Local\TandisInvoice-Web-Launcher')
    try{try{$ok=$m.WaitOne(0)}catch [Threading.AbandonedMutexException]{$ok=$true};Assert-Launcher $ok 'Run یا Stop دیگری در حال اجراست؛ پس از پایان دوباره تلاش کنید.';return $m}catch{$m.Dispose();throw}
}
function Assert-ManagedIdentity($Identity){
    Assert-Launcher ($null -ne $Identity) 'هویت میزبان ثبت نشده است.'
    $image=[IO.Path]::GetFullPath($Identity.ImagePath);Assert-LocalPath $image
    $canonical=Join-Path $script:ProjectRoot 'src\TandisInvoice.Api\bin\Debug\net10.0\TandisInvoice.Api.exe'
    $releasePattern='^'+[regex]::Escape($script:Releases)+'\\[a-f0-9]{32}\\api\\TandisInvoice\.Api\.exe$'
    Assert-Launcher ($image -ieq $canonical -or $image -match $releasePattern) 'مسیر میزبان پروژه قابل اعتماد نیست؛ فرایندی متوقف نشد.'
}
function Assert-RunnerOwner($Identity){
    Assert-ManagedIdentity $Identity
    Assert-Launcher (Test-LauncherProcess $Identity) 'هویت فرایند تغییر کرده است.'
    $p=Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$Identity.ProcessId)
    Assert-Launcher ($null -ne $p -and $p.ExecutablePath -ieq $Identity.ImagePath) 'مسیر واقعی فرایند تأیید نشد.'
    $owner=Invoke-CimMethod -InputObject $p -MethodName GetOwner
    Assert-Launcher ($owner.ReturnValue -eq 0 -and ([Security.Principal.NTAccount]::new($owner.Domain,$owner.User)).Translate([Security.Principal.SecurityIdentifier]).Value -ceq ([Security.Principal.NTAccount]::new((Get-InstallationRunnerIdentity))).Translate([Security.Principal.SecurityIdentifier]).Value) 'میزبان متعلق به حساب استاندارد مورد انتظار نیست.'
}
function Find-ManagedHost {
    $session=Read-LauncherSession
    $found=@()
    if($session -and $session.State.OwnsHost -and $session.State.Host -and (Test-LauncherProcess $session.State.Host)){$found+= $session}
    # Imported ownership evidence only; no temporary script is called or required.
    $legacy=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LegacyHost.json') -Raw|ConvertFrom-Json -DateKind String
    if((Test-LauncherProcess $legacy.Host) -and @($found|Where-Object {$_.State.Host.ProcessId -eq $legacy.Host.ProcessId}).Count -eq 0){$found+=[pscustomobject]@{State=$legacy;Folder=$null}}
    $processes=@(Get-CimInstance Win32_Process -Filter "Name='TandisInvoice.Api.exe'"|Where-Object {$_.ExecutablePath -and $_.ExecutablePath.StartsWith($script:ProjectRoot+'\',[StringComparison]::OrdinalIgnoreCase)})
    foreach($process in $processes){Assert-Launcher (@($found|Where-Object {$_.State.Host.ProcessId -eq $process.ProcessId}).Count -eq 1) 'یک میزبان پروژه بدون شواهد مالکیت نشست پیدا شد؛ توقف خودکار مجاز نیست.'}
    Assert-Launcher ($found.Count -le 1) 'چند میزبان ثبت‌شده فعال‌اند؛ هیچ فرایندی متوقف نشد.'
    if($found.Count){Assert-RunnerOwner $found[0].State.Host;return $found[0]}
    return $null
}
function Complete-HostStop($Session){
    $message=Stop-LauncherHost $Session.State
    if($Session.Folder){
        $Session.State.Status='Stopped';$Session.State.EndedUtc=[DateTime]::UtcNow.ToString('o');$Session.State.StopNote=$message
        Write-LauncherJson (Join-Path $Session.Folder 'Session.json') $Session.State
        $active=Join-Path $script:RuntimeRoot 'Active.json'
        if(Test-Path -LiteralPath $active){
            $p=Get-Content -LiteralPath $active -Raw|ConvertFrom-Json -DateKind String
            if($p.SessionId -ceq $Session.State.SessionId){Assert-LocalPath $active;[IO.File]::Delete($active)}
        }
    }
    Write-Host $message
}
function Get-TreeFiles([string]$Root,[switch]$IncludeOutputs){
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($Root)
    while($pending.Count){
        foreach($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force){
            if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){throw ('مسیر تغییرمسیر داده‌شده در ورودی build: '+$entry.FullName)}
            if($entry.PSIsContainer){if($IncludeOutputs -or $entry.Name -notin @('bin','obj','node_modules','dist','.git','.local','TestOutput')){$pending.Push($entry.FullName)}}else{$entry}
        }
    }
}
function Get-EntriesDigest($Entries){
    $lines=@($Entries|Sort-Object -Property Name -CaseSensitive|ForEach-Object {$_.Name+':'+$_.SHA256}) -join "`n"
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lines)))
}
function Assert-SqlSourceContract {
    # Installed 001-003/005-016 checkpoint; 004 is deliberately NOT enabled.
    # Any new/changed SQL draft requires separate reviewed installation, never auto-apply.
    $expected=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SqlSourceBaseline.json') -Raw|ConvertFrom-Json -DateKind String)
    $actual=@(Get-ChildItem -LiteralPath (Join-Path $script:ProjectRoot 'src\TandisInvoice.SqlServer\Migrations') -Filter *.sql|ForEach-Object {[pscustomobject]@{Name=$_.Name;SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}})
    Assert-Launcher ((Get-EntriesDigest $expected) -ceq (Get-EntriesDigest $actual)) 'فایل مهاجرت SQL جدید یا تغییرکرده است؛ بررسی و تأیید جداگانهٔ سازگاری دیتابیس لازم است. هیچ مهاجرتی اجرا نشد.'
    $source=Get-Content -LiteralPath (Join-Path $script:ProjectRoot 'src\TandisInvoice.Infrastructure\SandboxDraftSqlStore.cs') -Raw
    Assert-Launcher ($source.Contains('Data Source=lpc:.\TANDIS_TEST;Initial Catalog=TandisWeb_Sandbox;Integrated Security=True')) 'هدف ثابت SQL sandbox تغییر کرده است؛ اجرا متوقف شد.'
}
function Get-SourceVersion {
    $files=@(foreach($name in @('TandisInvoice.Core','TandisInvoice.Infrastructure','TandisInvoice.Api','TandisInvoice.Frontend')){
        Get-TreeFiles (Join-Path $script:ProjectRoot ('src\'+$name))|Where-Object {$_.Extension -in @('.cs','.csproj','.props','.targets','.json','.config','.ts','.tsx','.js','.mjs','.css','.html','.svg','.png','.jpg','.ico','.woff','.woff2','.ttf') -or $_.Name -like '.env*'}
    })
    $files+=@(Get-TreeFiles (Join-Path $script:ProjectRoot 'tools\TandisInvoice.SandboxDraftCheck')|Where-Object {$_.Extension -in @('.cs','.csproj')})
    $files+=@(Get-ChildItem -LiteralPath $script:ProjectRoot -File -Force|Where-Object {$_.Name -match '^(Directory\..*\.(props|targets|json)|global\.json|NuGet\.config)$'})
    $files+=@(Get-ChildItem -LiteralPath $PSScriptRoot -File|Where-Object {$_.Extension -in @('.ps1','.json')})
    $entries=@($files|ForEach-Object {[pscustomobject]@{Name=[IO.Path]::GetRelativePath($script:ProjectRoot,$_.FullName);SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}})
    return Get-EntriesDigest $entries
}
function Get-ArtifactVersion([string]$Release){
    $files=@(Get-TreeFiles (Join-Path $Release 'api') -IncludeOutputs)+@(Get-TreeFiles (Join-Path $Release 'TandisInvoice.Frontend') -IncludeOutputs)
    if(Test-Path -LiteralPath (Join-Path $Release 'operator')){$files+=@(Get-TreeFiles (Join-Path $Release 'operator') -IncludeOutputs)}
    return Get-EntriesDigest @($files|ForEach-Object {[pscustomobject]@{Name=[IO.Path]::GetRelativePath($Release,$_.FullName);SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}})
}
function Select-Release([string]$Source){
    $pointer=Join-Path $script:RuntimeRoot 'Deployment.json'
    if(!(Test-Path -LiteralPath $pointer)){return $null}
    $p=Get-Content -LiteralPath $pointer -Raw|ConvertFrom-Json -Depth 8 -DateKind String
    Assert-Launcher ($p.ReleaseId -cmatch '^[a-f0-9]{32}$') 'شناسهٔ استقرار نامعتبر است.'
    $release=Join-Path $script:Releases $p.ReleaseId;Assert-LocalPath $release
    $manifest=Get-Content -LiteralPath (Join-Path $release 'Manifest.json') -Raw|ConvertFrom-Json -Depth 8 -DateKind String
    if($manifest.Source -cne $Source){return $null}
    Assert-Launcher ($manifest.ReleaseId -ceq $p.ReleaseId -and $manifest.Artifacts -ceq (Get-ArtifactVersion $release)) 'فایل‌های استقرار تغییر کرده‌اند؛ نسخهٔ نامطمئن اجرا نمی‌شود.'
    return [pscustomobject]@{Folder=$release;Manifest=$manifest}
}
function Build-Release([string]$Source){
    Assert-Launcher ($null -ne (Get-Command dotnet.exe -ErrorAction SilentlyContinue) -and $null -ne (Get-Command npm.cmd -ErrorAction SilentlyContinue)) 'dotnet و npm نصب‌شده لازم‌اند؛ نصب یا دانلود خودکار انجام نمی‌شود.'
    Assert-Launcher (Test-Path -LiteralPath (Join-Path $script:ProjectRoot 'src\TandisInvoice.Frontend\node_modules\.bin\vite.cmd')) 'بسته‌های موجود frontend در دسترس نیستند؛ npm install خودکار انجام نمی‌شود.'
    $id=[guid]::NewGuid().ToString('N');$release=Join-Path $script:Releases $id;Assert-LocalPath $release
    [void][IO.Directory]::CreateDirectory($release)
    $api=Join-Path $release 'api';$front=Join-Path $release 'TandisInvoice.Frontend\dist'
    $apiLog=Join-Path $release 'BuildApi.log';$frontLog=Join-Path $release 'BuildFrontend.log'
    Write-Host 'تغییر منبع شناسایی شد؛ build آفلاین API و رابط کاربری در پوشهٔ جدا ...'
    & dotnet.exe build (Join-Path $script:ProjectRoot 'src\TandisInvoice.Api\TandisInvoice.Api.csproj') -c Debug --no-restore -o $api --verbosity minimal *> $apiLog
    Assert-Launcher ($LASTEXITCODE -eq 0) ('build API ناموفق؛ میزبان قبلی تغییر نکرد. گزارش: '+$apiLog)
    & dotnet.exe build (Join-Path $script:ProjectRoot 'tools\TandisInvoice.SandboxDraftCheck\TandisInvoice.SandboxDraftCheck.csproj') -c Debug --no-restore -o (Join-Path $release 'operator') --verbosity minimal *> (Join-Path $release 'BuildOperator.log')
    Assert-Launcher ($LASTEXITCODE -eq 0) 'build اپراتور ناموفق بود؛ میزبان قبلی حفظ شد.'
    Push-Location (Join-Path $script:ProjectRoot 'src\TandisInvoice.Frontend')
    try{& npm.cmd run build -- --outDir $front *> $frontLog;$code=$LASTEXITCODE}finally{Pop-Location}
    Assert-Launcher ($code -eq 0) ('build رابط کاربری ناموفق؛ میزبان قبلی تغییر نکرد. گزارش: '+$frontLog)
    Assert-Launcher ((Get-SourceVersion) -ceq $Source) 'منبع حین build تغییر کرد؛ نسخه فعال نشد. پس از پایان ویرایش دوباره Run کنید.'
    Assert-Launcher ((Test-Path -LiteralPath (Join-Path $api 'TandisInvoice.Api.exe')) -and (Test-Path -LiteralPath (Join-Path $front 'index.html'))) 'خروجی build ناقص است.'
    $manifest=[pscustomobject]@{ReleaseId=$id;Source=$Source;Artifacts=(Get-ArtifactVersion $release);BuiltUtc=[DateTime]::UtcNow.ToString('o')}
    Write-LauncherJson (Join-Path $release 'Manifest.json') $manifest
    return [pscustomobject]@{Folder=$release;Manifest=$manifest}
}
function Set-ReleasePaths($Release){
    $script:ApiPath=Join-Path $Release.Folder 'api\TandisInvoice.Api.exe'
    $script:IndexPath=Join-Path $Release.Folder 'TandisInvoice.Frontend\dist\index.html'
}
function Get-CorrectionLaunchOptions([string[]]$Arguments,[bool]$EnableCorrection,[bool]$EnableAtomicCorrection=$false){
    Assert-Launcher (!($EnableCorrection -and $EnableAtomicCorrection)) 'حالت اصلاح عادی و اصلاح با رسید را هم‌زمان انتخاب نکنید.'
    if($EnableAtomicCorrection){
        foreach($required in @('--environment=Development','--SandboxDraft:Enabled=true','--SandboxDraft:WindowsHttp=true','--SandboxInvoiceLifecycle:StorageEnabled=true','--SandboxInvoiceLifecycle:WritesEnabled=true')){
            Assert-Launcher (@($Arguments | Where-Object {$_ -ceq $required}).Count -eq 1) 'اصلاح عادی فقط در sandbox محلی با احراز هویت Windows مجاز است.'
        }
        return [pscustomobject]@{Arguments=$Arguments;Environment=@{SandboxInvoiceLifecycle__AtomicCorrectionEnabled='true'}}
    }
    if(!$EnableCorrection){return [pscustomobject]@{Arguments=$Arguments;Environment=@{}}}
    Assert-Launcher (@($Arguments | Where-Object {$_ -ceq '--SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled=false'}).Count -eq 1 -and @($Arguments | Where-Object {$_ -ceq '--SandboxInvoiceLifecycle:CheckpointDirectory='}).Count -eq 1) 'تنظیم پایهٔ اصلاح تغییر کرده است؛ فعال‌سازی متوقف شد.'
    $configured=@(foreach($argument in $Arguments){
        if($argument -ceq '--SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled=false'){'--SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled=true'}
        elseif($argument -cne '--SandboxInvoiceLifecycle:CheckpointDirectory='){$argument}
    })
    # Explicit opt-in only. A child-only environment value avoids the native
    # credential command-length limit; no machine/user environment is modified.
    return [pscustomobject]@{Arguments=$configured;Environment=@{SandboxInvoiceLifecycle__CheckpointDirectory=(Get-InstallationProfile).ProofRoot}}
}
function Get-HistoricalSummaryImportLaunchOptions($Options,[bool]$Enabled){
    if(!$Enabled){return $Options}
    foreach($required in @('--environment=Development','--SandboxDraft:Enabled=true','--SandboxDraft:WindowsHttp=true','--SandboxExcel:StorageEnabled=true','--SandboxExcel:WritesEnabled=true','--SandboxExcel:SyncEnabled=false','--SandboxExcel:ImportsEnabled=false','--SandboxExcel:VerifiedBackupsEnabled=false','--SandboxExcel:ProofRoot=')){
        Assert-Launcher (@($Options.Arguments | Where-Object {$_ -ceq $required}).Count -eq 1) 'تنظیم پایهٔ ورود سوابق sandbox معتبر نیست؛ فعال‌سازی متوقف شد.'
    }
    $configured=@(foreach($argument in $Options.Arguments){
        if($argument -ceq '--SandboxExcel:ImportsEnabled=false'){'--SandboxExcel:ImportsEnabled=true'}
        elseif($argument -ceq '--SandboxExcel:VerifiedBackupsEnabled=false'){'--SandboxExcel:VerifiedBackupsEnabled=true'}
        elseif($argument -cne '--SandboxExcel:ProofRoot='){$argument}
    })
    # Child-only values preserve credential-launch command length and correction settings.
    $environment=@{};foreach($key in $Options.Environment.Keys){$environment[$key]=$Options.Environment[$key]}
    $environment.SandboxExcel__ProofRoot=(Get-InstallationProfile).ProofRoot
    $environment.SandboxExcel__HistoricalSummaryCompatibilityEnabled='true'
    $environment.SandboxExcel__AutomaticImportProtectionEnabled='true'
    return [pscustomobject]@{Arguments=$configured;Environment=$environment}
}
function Test-CorrectionProfileMatch($State,[bool]$EnableCorrection,[bool]$EnableAtomicCorrection=$false,[bool]$EnableHistoricalSummaryImport=$false,[bool]$EnableHistoricalTaxStatus=$false,[bool]$EnableUnitDeactivation=$false){
    $active=$State -and $State.PSObject.Properties['CorrectionEnabled'] -and [bool]$State.CorrectionEnabled
    $atomic=$State -and $State.PSObject.Properties['AtomicCorrectionEnabled'] -and [bool]$State.AtomicCorrectionEnabled
    $historical=$State -and $State.PSObject.Properties['HistoricalSummaryImportEnabled'] -and [bool]$State.HistoricalSummaryImportEnabled
    $tax=$State -and $State.PSObject.Properties['HistoricalTaxStatusEnabled'] -and [bool]$State.HistoricalTaxStatusEnabled
    $deactivate=$State -and $State.PSObject.Properties['UnitDeactivationEnabled'] -and [bool]$State.UnitDeactivationEnabled
    return (!($EnableCorrection -and $EnableAtomicCorrection) -and [bool]$active -eq $EnableCorrection -and [bool]$atomic -eq $EnableAtomicCorrection -and [bool]$historical -eq $EnableHistoricalSummaryImport -and [bool]$tax -eq $EnableHistoricalTaxStatus -and [bool]$deactivate -eq $EnableUnitDeactivation)
}
function Assert-RunnerTempAcl($Acl,[string]$RunnerSid,[string[]]$RunnerGroups,[bool]$RequireRunnerOwner,[bool]$RequireModify){
    $trusted=@($RunnerSid,'S-1-5-18','S-1-5-32-544')
    $owner=$Acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    if($owner -notin $trusted -or ($RequireRunnerOwner -and $owner -ne $RunnerSid)){throw 'Untrusted runner profile/Temp ownership.'}
    # Modify includes read/execute; use only explicit mutation rights for safety classification.
    $mutation=[Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
    $granted=[Security.AccessControl.FileSystemRights]0
    foreach($rule in $Acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
        $sid=$rule.IdentityReference.Value
        $inheritOnly=($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -ne 0
        $mutates=($rule.FileSystemRights -band $mutation) -ne 0
        if($rule.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow){
            if($mutates -and $sid -notin $trusted -and !($inheritOnly -and $sid -eq 'S-1-3-0')){throw 'Untrusted mutation grant on runner profile/Temp.'}
            if(!$inheritOnly -and $sid -eq $RunnerSid){$granted=$granted -bor $rule.FileSystemRights}
        }elseif(!$inheritOnly -and $sid -in $RunnerGroups -and $mutates){throw 'Runner mutation access explicitly denied.'}
    }
    $modify=[Security.AccessControl.FileSystemRights]::Modify
    if($RequireModify -and ($granted -band $modify) -ne $modify){throw 'Runner Temp modification rights missing.'}
}
function Get-RunnerPrivateTemp([Management.Automation.PSCredential]$Credential){
    $runnerSid=([Security.Principal.NTAccount]::new($Credential.UserName)).Translate([Security.Principal.SecurityIdentifier]).Value
    $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\'+$runnerSid)
    Assert-Launcher ($null -ne $key) 'پروفایل ثبت‌شدهٔ حساب اجرا موجود نیست.'
    try{$runnerProfile=[string]$key.GetValue('ProfileImagePath')}finally{$key.Dispose()}
    Assert-Launcher ([IO.Path]::IsPathFullyQualified($runnerProfile) -and $runnerProfile -match '^[A-Za-z]:\\') 'پروفایل محلی حساب اجرا معتبر نیست.'
    $runnerProfile=[IO.Path]::GetFullPath($runnerProfile).TrimEnd('\')
    $runnerTemp=Join-Path $runnerProfile 'AppData\Local\Temp'
    for($cursor=$runnerTemp;$cursor;$cursor=Split-Path -Parent $cursor){
        $item=Get-Item -LiteralPath $cursor -Force -ErrorAction Stop
        Assert-Launcher ($item.PSIsContainer -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'پوشهٔ موقت موجود نیست یا تغییرمسیر دارد.'
    }
    # Inspect existing ACLs only; this does not claim effective access under the runner token.
    foreach($path in @($runnerProfile,(Join-Path $runnerProfile 'AppData'),(Join-Path $runnerProfile 'AppData\Local'),$runnerTemp)){
        Assert-RunnerTempAcl (Get-Acl -LiteralPath $path -ErrorAction Stop) $runnerSid @($runnerSid,'S-1-1-0','S-1-5-11') ($path -ine $runnerProfile) ($path -ieq $runnerTemp)
    }
    return $runnerTemp
}
function Assert-PinnedRelease($Release,[string]$ReleaseId,[string]$Source,[string]$Artifacts){
    Assert-Launcher ($ReleaseId -cmatch '^[a-f0-9]{32}$' -and $Source -cmatch '^[A-F0-9]{64}$' -and $Artifacts -cmatch '^[A-F0-9]{64}$') 'مشخصات نسخهٔ ثابت معتبر نیست.'
    Assert-Launcher ($null -ne $Release -and $Release.Manifest.ReleaseId -ceq $ReleaseId -and $Release.Manifest.Source -ceq $Source -and $Release.Manifest.Artifacts -ceq $Artifacts) 'نسخهٔ ثابت با نسخه و هش تأییدشده برابر نیست.'
}
function Assert-InstallationStartupReady([string]$Root=$script:ProjectRoot){
    $pending=Join-Path $Root 'InstallationPending.json'
    $completed=Join-Path $Root 'InstallationCompleted.json'
    Assert-Launcher (!(Test-Path -LiteralPath $pending -ErrorAction Stop)) 'نصب کامل نشده است؛ شروع برنامه مجاز نیست. شواهد نصب را حفظ کنید.'
    $path=Join-Path $Root 'VMInstallation.json'
    if(!(Test-Path -LiteralPath $path -ErrorAction Stop)){
        Assert-Launcher (!(Test-Path -LiteralPath $completed -ErrorAction Stop)) 'شواهد تکمیل بدون pin معتبر نیست.'
        return # Existing source-tree workflow; standalone startup still requires its pins.
    }
    $pin=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json -AsHashtable
    if(!$pin.ContainsKey('InstallationComplete')){
        Assert-Launcher (!$pin.ContainsKey('CompletionProofSha256') -and !(Test-Path -LiteralPath $completed -ErrorAction Stop)) 'فرمت شواهد تکمیل معتبر نیست.'
        return # Previously completed installations retain their existing contract.
    }
    Assert-Launcher ($pin.InstallationComplete -is [bool] -and $pin.InstallationComplete) 'نصب ناقص است؛ شروع برنامه مجاز نیست.'
    Assert-Launcher ($pin.CompletionProofSha256 -cmatch '^[A-F0-9]{64}$' -and (Test-Path -LiteralPath $completed -PathType Leaf -ErrorAction Stop)) 'شاهد تکمیل نصب موجود نیست.'
    Assert-Launcher (((Get-Item -LiteralPath $completed -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and (Get-FileHash -LiteralPath $completed).Hash -ceq $pin.CompletionProofSha256) 'شاهد تکمیل تغییر کرده است.'
    $proof=Get-Content -LiteralPath $completed -Raw|ConvertFrom-Json
    Assert-Launcher ($proof.Version -eq 1 -and $proof.State -ceq 'Completed' -and $proof.ReleaseId -ceq $pin.ReleaseId -and $proof.PackageInventorySha256 -ceq $pin.Source -and $pin.Source -ceq $pin.PackageInventorySha256) 'شاهد تکمیل با نسخهٔ نصب مطابقت ندارد.'
}
function Start-ReleaseHost($Release,[switch]$EnableCorrection,[switch]$EnableAtomicCorrection,[switch]$EnableHistoricalSummaryImport,[switch]$EnableHistoricalTaxStatus,[switch]$EnableUnitDeactivation,[guid]$MaintenanceId=[guid]::Empty){
    Assert-InstallationStartupReady
    $maintenanceOwner=$null;$maintenanceAccess=$null
    try{
    if($MaintenanceId -ne [guid]::Empty){
        Add-Type -Path (Join-Path $Release.Folder 'operator\TandisInvoice.Core.dll')
        Add-Type -Path (Join-Path $Release.Folder 'operator\TandisInvoice.Infrastructure.dll')
        $maintenanceConfig=Get-Content -LiteralPath (Join-Path $Release.Folder 'api\appsettings.Development.json') -Raw|ConvertFrom-Json
        $maintenanceRoot=(Get-InstallationProfile).ChannelRoot
        $maintenanceChannel=[TandisInvoice.Infrastructure.Backup.ManualBackupChannel]::Open($maintenanceRoot,[Security.Principal.WindowsIdentity]::GetCurrent().Name,$true)
        $maintenanceOwner=$maintenanceChannel.AcquireOperatorLease()
        $pending=$maintenanceChannel.ReadMaintenance()
        Assert-Launcher ($pending.Id -eq $MaintenanceId -and $pending.State -in @('Requested','Ready')) 'شناسهٔ نگه‌داری جاری معتبر نیست.'
    }
    Assert-Launcher (!(Test-LauncherPort)) 'پورت ۵۱۹۰ اشغال است؛ هیچ فرایندی با تشخیص پورت متوقف نمی‌شود.'
    $id=[guid]::NewGuid().ToString('N');$folder=Join-Path $script:RuntimeRoot $id;Assert-LocalPath $folder;[void][IO.Directory]::CreateDirectory($folder)
    $state=[pscustomobject]@{SessionId=$id;Project=$script:ProjectRoot;Url=$script:AppUrl;OwnsHost=$true;Host=$null;Source=$Release.Manifest.Source;ReleaseId=$Release.Manifest.ReleaseId;StartedUtc=[DateTime]::UtcNow.ToString('o');Status='Starting';EndedUtc=$null;StopNote=$null;CorrectionEnabled=[bool]$EnableCorrection;AtomicCorrectionEnabled=[bool]$EnableAtomicCorrection;HistoricalSummaryImportEnabled=[bool]$EnableHistoricalSummaryImport;HistoricalTaxStatusEnabled=[bool]$EnableHistoricalTaxStatus;UnitManagementEnabled=$true;UnitDeactivationEnabled=[bool]$EnableUnitDeactivation}
    . (Join-Path $script:ProjectRoot 'tools\TandisInvoice.SandboxDraftCheck\SandboxRunnerCredential.ps1')
    $credential=Get-SandboxRunnerCredential
    try{
        Assert-Launcher (([Security.Principal.NTAccount]::new($credential.UserName)).Translate([Security.Principal.SecurityIdentifier]).Value -ceq ([Security.Principal.NTAccount]::new((Get-InstallationRunnerIdentity))).Translate([Security.Principal.SecurityIdentifier]).Value) 'حساب ذخیره‌شده معتبر نیست.'
        $arguments=@('--environment=Development','--SandboxDraft:Enabled=true','--SandboxDraft:WindowsHttp=true','--SandboxDraft:WritesEnabled=true','--SandboxIssue:Enabled=true','--SandboxCustomers:WritesEnabled=true','--SandboxProducts:WritesEnabled=true','--SandboxCompanySettings:WritesEnabled=true','--SandboxBank:WritesEnabled=true','--SandboxNumbering:WritesEnabled=true','--SandboxInvoiceLifecycle:StorageEnabled=true','--SandboxInvoiceLifecycle:WritesEnabled=true','--SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled=false','--SandboxInvoiceLifecycle:CheckpointDirectory=','--SandboxExcel:StorageEnabled=true','--SandboxExcel:WritesEnabled=true','--SandboxExcel:TaxStatusWritesEnabled=false','--SandboxExcel:ImportsEnabled=false','--SandboxExcel:SyncEnabled=false','--SandboxExcel:VerifiedBackupsEnabled=false','--SandboxExcel:TemplateExportsEnabled=false','--SandboxExcel:ProofRoot=','--SandboxExcel:TemplatePath=','--SandboxExcel:TestOutputRoot=')
        # Application invoices only; the legacy/historical tax-status gate stays OFF.
        $arguments+=@('--SandboxInvoiceTaxStatus:WritesEnabled=true')
        $launchOptions=Get-CorrectionLaunchOptions $arguments ([bool]$EnableCorrection) ([bool]$EnableAtomicCorrection)
        $launchOptions=Get-HistoricalSummaryImportLaunchOptions $launchOptions ([bool]$EnableHistoricalSummaryImport)
        # 018 is installed and reconciled; enable only this child process's unit workflow.
        $launchOptions.Environment.SandboxProducts__UnitManagementEnabled='true'
        $launchOptions.Environment.SandboxProducts__UnitDeactivationEnabled=([bool]$EnableUnitDeactivation).ToString().ToLowerInvariant()
        $arguments=$launchOptions.Arguments
        if($EnableHistoricalTaxStatus){
            Assert-Launcher (@($arguments|Where-Object {$_ -ceq '--SandboxExcel:TaxStatusWritesEnabled=false'}).Count -eq 1) 'تنظیم پایهٔ وضعیت تاریخی تغییر کرده است؛ فعال‌سازی متوقف شد.'
            $arguments=@($arguments|ForEach-Object {if($_ -ceq '--SandboxExcel:TaxStatusWritesEnabled=false'){'--SandboxExcel:TaxStatusWritesEnabled=true'}else{$_}})
        }
        $runnerTemp=Get-RunnerPrivateTemp $credential
        # Use the SID-registered, ACL-checked runner profile for known-folder
        # expansion and .NET's LocalApplicationData fallback in this child only.
        $runnerLocal=Split-Path -Parent $runnerTemp
        $runnerProfile=Split-Path -Parent (Split-Path -Parent $runnerLocal)
        $launchOptions.Environment.ASPNETCORE_TEMP=$runnerTemp
        $launchOptions.Environment.USERPROFILE=$runnerProfile
        $launchOptions.Environment.LOCALAPPDATA=$runnerLocal
        $installation=Get-InstallationProfile
        $launchOptions.Environment.Installation__ExpectedMachine=$installation.ExpectedMachine
        $launchOptions.Environment.ManualBackup__ChannelRoot=$installation.ChannelRoot
        $launchOptions.Environment.ManualBackup__OperatorIdentity=$installation.OperatorIdentity
        $launchOptions.Environment.Installation__DataProtectionKeyDirectory=$installation.DataProtectionKeyDirectory
        $startParameters=@{}
        if($launchOptions.Environment.Count -gt 0){$startParameters.Environment=$launchOptions.Environment}
        $launchArguments=$arguments
        # CreateProcessWithLogonW has a 1024-character limit; .NET also accepts Key=Value.
        if(('"'+$script:ApiPath+'" '+($arguments -join ' ')).Length -ge 1024){
            Assert-Launcher (@($arguments | Where-Object {!($_.StartsWith('--') -and $_.IndexOf('=') -gt 2)}).Count -eq 0) 'قالب فرمان بلند قابل فشرده‌سازی ایمن نیست؛ هیچ گزینه‌ای حذف نشد.'
            $launchArguments=@($arguments | ForEach-Object {$_.Substring(2)})
        }
        Assert-Launcher (('"'+$script:ApiPath+'" '+($launchArguments -join ' ')).Length -lt 1024) 'طول فرمان اجرای امن بیش از حد مجاز است؛ هیچ گزینه‌ای حذف نشد و میزبان جدید اجرا نشد.'
        $process=Start-Process @startParameters -FilePath $script:ApiPath -ArgumentList $launchArguments -WorkingDirectory (Join-Path $Release.Folder 'api') -Credential $credential -LoadUserProfile -WindowStyle Hidden -RedirectStandardOutput (Join-Path $folder 'Host.out.log') -RedirectStandardError (Join-Path $folder 'Host.err.log') -PassThru
        $state.Host=[TandisLocal.Native]::Read($process.Id)
        Assert-Launcher ($null -ne $state.Host) ('میزبان بلافاصله بسته شد. گزارش: '+$folder)
        Write-LauncherJson (Join-Path $folder 'Session.json') $state
        Write-LauncherJson (Join-Path $script:RuntimeRoot 'Active.json') @{SessionId=$id}
    }finally{$credential.Password.Dispose();$credential=$null}
    $session=[pscustomobject]@{State=$state;Folder=$folder}
    try{
        $until=[DateTime]::UtcNow.AddSeconds(30)
        while(!(Test-LauncherPort)){Assert-Launcher ((Test-LauncherProcess $state.Host) -and [DateTime]::UtcNow -lt $until) ('میزبان آماده نشد. گزارش: '+$folder);Start-Sleep -Milliseconds 300}
        Assert-RunnerOwner $state.Host
        if($MaintenanceId -ne [guid]::Empty){
            $readAck=[TandisInvoice.Infrastructure.Backup.ManualBackupChannel].GetMethod('ReadMaintenanceFile',[Reflection.BindingFlags]'Instance,NonPublic').MakeGenericMethod([TandisInvoice.Infrastructure.Backup.RestoreMaintenanceAck])
            $ackPath=Join-Path $maintenanceRoot 'Requests\maintenance.api.json'
            $deadline=[DateTime]::UtcNow.AddSeconds(30)
            while($null -eq $maintenanceAccess -and [DateTime]::UtcNow -lt $deadline){
                Assert-Launcher (Test-LauncherProcess $state.Host) 'میزبان پیش از تأیید تخلیه متوقف شد.'
                if(Test-Path -LiteralPath $ackPath){
                    $ackArguments=[object[]]::new(2);$ackArguments[0]=[string]$ackPath;$ackArguments[1]=[bool]$true;$ack=$readAck.Invoke($maintenanceChannel,$ackArguments)
                    if($ack.Version -eq 1 -and $ack.RequestId -eq $MaintenanceId -and $ack.ProcessId -eq $state.Host.ProcessId -and $ack.InstanceId -ne [guid]::Empty -and $ack.Active -eq 0 -and $ack.Drained){
                        $maintenanceAccess=$maintenanceChannel.TryAcquireMaintenanceReady($MaintenanceId)
                    }
                }
                if($null -eq $maintenanceAccess){Start-Sleep -Milliseconds 200}
            }
            Assert-Launcher ($null -ne $maintenanceAccess) 'ACK واقعیِ میزبان جدید و قفل انحصاری تخلیه در مهلت مقرر تأیید نشد.'
            Confirm-MaintenanceHttp $state.Host.ProcessId $MaintenanceId
            $state.Status='MaintenanceReady'
        }
        else{Confirm-LauncherHttp -EnableHistoricalSummaryImport:([bool]$EnableHistoricalSummaryImport) -EnableHistoricalTaxStatus:([bool]$EnableHistoricalTaxStatus) -EnableUnitDeactivation:([bool]$EnableUnitDeactivation);$state.Status='Ready'}
        Write-LauncherJson (Join-Path $folder 'Session.json') $state
        return $session
    }catch{
        $reason=$_.Exception.Message
        try{Complete-HostStop $session}catch{throw ($reason+'؛ توقف امن هم تأیید نشد: '+$_.Exception.Message)}
        throw $reason
    }
    }finally{if($maintenanceAccess){$maintenanceAccess.Dispose()};if($maintenanceOwner){$maintenanceOwner.Dispose()}}
}

function Confirm-MaintenanceHttp([int]$HostProcessId,[guid]$MaintenanceId){
    Assert-Launcher ($HostProcessId -gt 0 -and $MaintenanceId -ne [guid]::Empty) 'شناسهٔ دقیق میزبان و نگه‌داری لازم است.'
    $handler=[Net.Http.HttpClientHandler]::new();$handler.UseDefaultCredentials=$true;$handler.UseProxy=$false;$handler.AllowAutoRedirect=$false
    $client=[Net.Http.HttpClient]::new($handler);$client.Timeout=[TimeSpan]::FromSeconds(5)
    try{
        $response=$client.GetAsync($script:AppUrl.TrimEnd('/')+'/api/sandbox/backup/recovery/readiness').GetAwaiter().GetResult()
        try{
            $body=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            Assert-Launcher ([int]$response.StatusCode -eq 200) ('آمادگی نگه‌داری تأیید نشد؛ HTTP='+[int]$response.StatusCode+'; Body='+$body)
            try{$value=$body|ConvertFrom-Json}catch{throw ('پاسخ نگه‌داری معتبر نیست؛ Body='+$body)}
            Assert-Launcher ($value.id -eq $MaintenanceId.ToString('D') -and [int]$value.processId -eq $HostProcessId -and $value.state -ceq 'Ready' -and $value.drained -eq $true -and $value.maintenanceReady -eq $true -and $value.readyForBusiness -eq $false -and [int]$value.active -eq 0 -and [guid]$value.instanceId -ne [guid]::Empty) ('پاسخ نگه‌داری به این میزبان/درخواست مربوط نیست؛ Body='+$body)
        }finally{$response.Dispose()}
    }finally{$client.Dispose()}
}
