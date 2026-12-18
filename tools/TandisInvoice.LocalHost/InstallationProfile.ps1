function Test-NativeAtomicDescriptor($Left,$Right){
    $a=[Security.AccessControl.RawSecurityDescriptor]::new($Left.GetSecurityDescriptorBinaryForm(),0)
    $b=[Security.AccessControl.RawSecurityDescriptor]::new($Right.GetSecurityDescriptorBinaryForm(),0)
    $ai=[int][Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInherited
    if((([int]$a.ControlFlags -bxor [int]$b.ControlFlags) -band (-bnot $ai)) -ne 0){return $false}
    # Comparison copies only. Never rewrite a persisted descriptor/control flag.
    # Every remaining flag, SID, ACL revision, ACE byte/order/mask must match.
    $a.SetFlags([Security.AccessControl.ControlFlags]([int]$a.ControlFlags -band (-bnot $ai)))
    $b.SetFlags([Security.AccessControl.ControlFlags]([int]$b.ControlFlags -band (-bnot $ai)))
    $x=[byte[]]::new($a.BinaryLength);$y=[byte[]]::new($b.BinaryLength)
    $a.GetBinaryForm($x,0);$b.GetBinaryForm($y,0)
    return [Convert]::ToHexString($x) -ceq [Convert]::ToHexString($y)
}
function Set-ProofReaderDacl([string]$Path,$Descriptor){
    # Start with a descriptor read from disk; only Access is marked modified.
    $access=[Security.AccessControl.AccessControlSections]::Access
    $info=Get-Item -LiteralPath $Path -Force
    $current=[IO.FileSystemAclExtensions]::GetAccessControl($info,$access)
    $current.SetSecurityDescriptorSddlForm($Descriptor.GetSecurityDescriptorSddlForm($access),$access)
    [IO.FileSystemAclExtensions]::SetAccessControl($info,$current)
}
function Set-HistoricalImportConfiguration([System.Collections.IDictionary]$Config,[bool]$Enabled,[string]$ProofRoot){
    if(!$Config.Contains('SandboxExcel')){$Config['SandboxExcel']=@{}}
    $excel=$Config['SandboxExcel']
    if($excel -isnot [System.Collections.IDictionary]){throw 'Invalid Excel configuration.'}
    if($Enabled -and [string]::IsNullOrWhiteSpace($ProofRoot)){throw 'Import proof root required.'}
    $excel['StorageEnabled']=$true;$excel['WritesEnabled']=$true
    foreach($key in @('ImportsEnabled','VerifiedBackupsEnabled','HistoricalSummaryCompatibilityEnabled','AutomaticImportProtectionEnabled')){$excel[$key]=$Enabled}
    $excel['SyncEnabled']=$false;$excel['ProofRoot']=if($Enabled){$ProofRoot}else{''}
}
function Assert-HistoricalImportProfile($Profile,[System.Collections.IDictionary]$Api,[System.Collections.IDictionary]$Operator,[string]$ProofRoot){
    if($Profile -isnot [System.Collections.IDictionary] -or $Profile.Count -ne 2 -or $Profile.Version -ne 1 -or $Profile.Enabled -isnot [bool]){throw 'Invalid pinned historical-import profile.'}
    foreach($config in @($Api,$Operator)){
        if(!$config.Contains('SandboxExcel')){throw 'Missing pinned Excel configuration.'}
        $excel=$config['SandboxExcel']
        foreach($key in @('ImportsEnabled','VerifiedBackupsEnabled','HistoricalSummaryCompatibilityEnabled','AutomaticImportProtectionEnabled')){
            if($excel[$key] -isnot [bool] -or $excel[$key] -ne $Profile.Enabled){throw 'Historical-import configuration/pin mismatch.'}
        }
        if($excel['SyncEnabled'] -isnot [bool] -or $excel['SyncEnabled']){throw 'Excel synchronization must remain disabled.'}
        if($Profile.Enabled -and ($excel['StorageEnabled'] -ne $true -or $excel['WritesEnabled'] -ne $true -or $excel['ProofRoot'] -cne $ProofRoot)){throw 'Historical-import protection prerequisites differ.'}
    }
}
function Get-ProofReaderAcl($Acl,[string]$RunnerSid,[bool]$Directory){
    $sid=[Security.Principal.SecurityIdentifier]::new($RunnerSid)
    if($Acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -eq $RunnerSid){throw 'Runner cannot own proof.'}
    $unsafe=[Security.AccessControl.FileSystemRights]'WriteData,AppendData,WriteExtendedAttributes,WriteAttributes,Delete,DeleteSubdirectoriesAndFiles,ChangePermissions,TakeOwnership'
    foreach($rule in $Acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){if($rule.IdentityReference.Value -eq $RunnerSid -and ($rule.AccessControlType -ne 'Allow' -or ($rule.FileSystemRights -band $unsafe))){throw 'Conflicting runner rights; no automatic normalization.'}}
    $copy=if($Directory){[Security.AccessControl.DirectorySecurity]::new()}else{[Security.AccessControl.FileSecurity]::new()}
    $copy.SetSecurityDescriptorSddlForm($Acl.Sddl,[Security.AccessControl.AccessControlSections]::Access -bor [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Group)
    if($Directory){
        $copy.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::ReadAndExecute,[Security.AccessControl.InheritanceFlags]::None,[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
        # DIRECT files only; never propagate into operation directories / restored MDF,LDF.
        $copy.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::Read,[Security.AccessControl.InheritanceFlags]::ObjectInherit,([Security.AccessControl.PropagationFlags]::InheritOnly -bor [Security.AccessControl.PropagationFlags]::NoPropagateInherit),[Security.AccessControl.AccessControlType]::Allow))
    }else{$copy.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::Read,[Security.AccessControl.AccessControlType]::Allow))}
    return $copy
}
function Get-ProofNonReaderRules($Acl,[string]$RunnerSid){
    return (@($Acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])|Where-Object {$_.IdentityReference.Value -ne $RunnerSid}|ForEach-Object {"$($_.IdentityReference.Value)|$([long]$_.FileSystemRights)|$($_.AccessControlType)|$($_.InheritanceFlags)|$($_.PropagationFlags)|$($_.IsInherited)"}|Sort-Object) -join "`n")
}
function Invoke-ProofReaderProvision([string]$Root,[string]$RunnerSid,[string]$OperatorSid,[string]$ServiceSid,[string]$ReceiptPath,[switch]$Rollback){
    if([IO.Path]::GetFullPath($Root) -cne 'C:\ProgramData\TandisInvoice-SandboxProofs'){throw 'Only configured VM proof root supported.'}
    for($p=$Root;$p;$p=Split-Path -Parent $p){if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected proof path.'};[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($p,$OperatorSid,$ServiceSid,$true,($p -ine $Root))}
    $files=@(Get-ChildItem -LiteralPath $Root -File|Where-Object {$_.Name -match '^[a-f0-9]{32}\.(json|bak)$'})
    $paths=@($Root)+@($files|ForEach-Object {$_.FullName})
    foreach($path in $paths){if((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected proof file.'};[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($path,$OperatorSid,$ServiceSid,($path -ieq $Root))}
    if(!(Get-Acl -LiteralPath $Root).AreAccessRulesProtected){throw 'Proof root must retain protected DACL.'}
    if($Rollback){
        $r=Get-Content -LiteralPath $ReceiptPath -Raw|ConvertFrom-Json -AsHashtable
        if($r.Root -cne $Root -or $r.RunnerSid -cne $RunnerSid -or $r.Completed -ne $true -or $r.RolledBack){throw 'Exact completed ACL receipt required.'}
        if((@($paths|Sort-Object) -join "`n") -cne (@($r.Items.Path|Sort-Object) -join "`n")){throw 'Proof set changed; retain ACLs/evidence for inspection.'}
        foreach($item in $r.Items){if((Get-Acl -LiteralPath $item.Path).Sddl -cne $item.After){throw 'ACL changed outside this operation; no rollback.'}}
        foreach($item in $r.Items){$a=Get-Acl -LiteralPath $item.Path;$a.SetSecurityDescriptorSddlForm($item.Before,[Security.AccessControl.AccessControlSections]::Access -bor [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Group);Set-ProofReaderDacl $item.Path $a;if((Get-Acl -LiteralPath $item.Path).Sddl -cne $item.Before){throw 'Rollback readback mismatch; retain evidence.'}}
        $r.RolledBack=$true;$r|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $ReceiptPath -Encoding utf8NoBOM;return
    }
    if(Test-Path -LiteralPath $ReceiptPath){throw 'ACL evidence exists; no retry/overwrite.'}
    $items=@(foreach($path in $paths){$acl=Get-Acl -LiteralPath $path;[void](Get-ProofReaderAcl $acl $RunnerSid ($path -ieq $Root));@{Path=$path;Before=$acl.Sddl;After=$null;Other=(Get-ProofNonReaderRules $acl $RunnerSid);Owner=$acl.Owner;Protected=$acl.AreAccessRulesProtected}})
    $r=@{Root=$Root;RunnerSid=$RunnerSid;Items=$items;Completed=$false;RolledBack=$false}
    $r|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $ReceiptPath -Encoding utf8NoBOM
    foreach($item in $items){
        $acl=Get-Acl -LiteralPath $item.Path
        if((Get-ProofNonReaderRules $acl $RunnerSid) -cne $item.Other -or $acl.Owner -cne $item.Owner -or $acl.AreAccessRulesProtected -ne $item.Protected){throw 'Existing security changed; stop.'}
        $desired=Get-ProofReaderAcl $acl $RunnerSid ($item.Path -ieq $Root);Set-ProofReaderDacl $item.Path $desired
        $actual=Get-Acl -LiteralPath $item.Path
        if((Get-ProofNonReaderRules $actual $RunnerSid) -cne $item.Other -or $actual.Owner -cne $item.Owner -or $actual.AreAccessRulesProtected -ne $item.Protected){throw 'Security preservation readback failed.'}
        [TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($item.Path,$OperatorSid,$ServiceSid,($item.Path -ieq $Root))
        $item.After=$actual.Sddl;$r|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $ReceiptPath -Encoding utf8NoBOM
    }
    $r.Completed=$true;$r|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $ReceiptPath -Encoding utf8NoBOM
}
function Invoke-NativeAtomic([string]$Path,[byte[]]$Data){
    $original=$null
    $temp=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    [IO.File]::WriteAllBytes($temp,$Data)
    if(Test-Path -LiteralPath $Path){
        $original=Get-Acl -LiteralPath $Path;$created=Get-Acl -LiteralPath $temp
        Assert-NativeAtomic ($original.Owner -ceq $created.Owner -and $original.Group -ceq $created.Group) 'Atomic owner/group mismatch; retain temporary evidence.'
        $access=[Security.AccessControl.AccessControlSections]::Access
        $info=[IO.FileInfo]::new($temp);$descriptor=[IO.FileSystemAclExtensions]::GetAccessControl($info,$access)
        $descriptor.SetSecurityDescriptorSddlForm($original.GetSecurityDescriptorSddlForm($access),$access)
        [IO.FileSystemAclExtensions]::SetAccessControl($info,$descriptor)
        Assert-NativeAtomic (Test-NativeAtomicDescriptor (Get-Acl -LiteralPath $temp) $original) 'Atomic DACL preservation failed.'
    }
    [IO.File]::Move($temp,$Path,$true)
    if($null -ne $original){Assert-NativeAtomic (Test-NativeAtomicDescriptor (Get-Acl -LiteralPath $Path) $original) 'Published descriptor mismatch.'}
}
function Assert-NativeAtomic([bool]$ok,[string]$message){if(!$ok){throw $message}}
function Test-NativeAtomic([string]$Parent,[string[]]$Templates=@()){
    $folder=Join-Path $Parent ('TandisAtomicPreflight-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($folder)
    $results=@()
    $receipt=Join-Path $folder 'Sql028.json'
    Invoke-NativeAtomic $receipt ([Text.Encoding]::UTF8.GetBytes('{"Completed":false}'))
    $receiptAcl=Get-Acl $receipt
    foreach($text in @('{"Completed":true}','{"Completed":false}')){
        Invoke-NativeAtomic $receipt ([Text.Encoding]::UTF8.GetBytes($text))
        Assert-NativeAtomic ((Test-NativeAtomicDescriptor $receiptAcl (Get-Acl $receipt)) -and [IO.File]::ReadAllText($receipt) -ceq $text) 'Native receipt lifecycle mismatch.'
    }
    foreach($protected in @($false,$true)){
        $p=Join-Path $folder ([string]$protected+'.txt');[IO.File]::WriteAllText($p,'original')
        $a=Get-Acl $p;if($protected){$a.SetAccessRuleProtection($true,$true)}
        Set-ProofReaderDacl $p $a
        $before=Get-Acl $p
        foreach($text in @('updated','original')){Invoke-NativeAtomic $p ([Text.Encoding]::UTF8.GetBytes($text));Assert-NativeAtomic ((Test-NativeAtomicDescriptor (Get-Acl $p) $before) -and [IO.File]::ReadAllText($p) -ceq $text) 'Native inherited/protected update/rollback failed.'}
        $results+=@{Path=$p;SDDL=$before.Sddl;Passed=$true}
    }
    foreach($template in $Templates){
        $p=Join-Path $folder ([guid]::NewGuid().ToString('N')+'.txt');[IO.File]::WriteAllText($p,'original')
        $a=Get-Acl $template;$created=Get-Acl $p
        Assert-NativeAtomic ($a.Owner -ceq $created.Owner -and $a.Group -ceq $created.Group) 'Native template owner/group mismatch; no installation/SQL change allowed.'
        # Test in the SAME parent as the target so inherited ACEs are reproduced.
        $p=Join-Path (Split-Path -Parent $template) ('TandisAtomicPreflight-'+[guid]::NewGuid().ToString('N')+'.tmp')
        [IO.File]::WriteAllText($p,'original');Set-ProofReaderDacl $p $a
        Assert-NativeAtomic ((Test-NativeAtomicDescriptor (Get-Acl $p) $a)) 'Native target descriptor cannot be reproduced.'
        foreach($text in @('updated','original')){Invoke-NativeAtomic $p ([Text.Encoding]::UTF8.GetBytes($text));Assert-NativeAtomic ((Test-NativeAtomicDescriptor (Get-Acl $p) $a) -and [IO.File]::ReadAllText($p) -ceq $text) 'Native target update/rollback failed.'}
        $results+=@{Path=$p;Template=$template;SDDL=$a.Sddl;Passed=$true}
    }
    $results|ConvertTo-Json -Depth 6|Set-Content (Join-Path $folder 'NativeResults.json') -Encoding utf8NoBOM
    Write-Host ('Native preflight PASS; retained disposable evidence: '+$folder)
}
# Optional machine-local InstallationProfile.json beside this file; never copy credentials.
function Get-InstallationAccountSid([string]$Identity){
    return ([Security.Principal.NTAccount]::new($Identity)).Translate([Security.Principal.SecurityIdentifier]).Value
}
function Resolve-InstallationSqlService([string]$Identity,[string]$Machine,[int]$DomainRole,[string]$PinnedSid='',[switch]$ForInstallation){
    $virtual='NT Service\MSSQL$TANDIS_TEST'
    $isVirtual=$Identity -ieq $virtual
    if($isVirtual){if($DomainRole -in @(4,5)){throw 'Virtual SQL service accounts are not supported on a Domain Controller.'}}
    elseif($Identity -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]*\\[^\\/\r\n"''\x00*?\[\]@]+$' -or $Identity.Split('\')[0] -ieq $Machine -or $Identity.Split('\')[0] -in @('BUILTIN','NT AUTHORITY','NT SERVICE')){throw 'Dedicated qualified domain SQL service account required.'}
    $sid=Get-InstallationAccountSid $Identity
    if(!$isVirtual -and ($sid -notmatch '^S-1-5-21-(\d+-){3}\d+$' -or [int64]($sid.Split('-')[-1]) -lt 1000)){throw 'Built-in/shared SQL service identity refused.'}
    if($PinnedSid){if($PinnedSid -cne $sid){throw 'Pinned SQL service SID mismatch.'}}
    elseif(!$ForInstallation -and !$isVirtual){throw 'Domain SQL service SID pin required.'}
    $services=@(Get-CimInstance Win32_Service -Filter "Name='MSSQL`$TANDIS_TEST'" -ErrorAction Stop)
    if($services.Count -ne 1 -or $services[0].Name -cne 'MSSQL$TANDIS_TEST'){throw 'Exact named SQL service required.'}
    $service=$services[0]
    # Store the service's actual account spelling. Existing compiled validators compare this text.
    if((Get-InstallationAccountSid $service.StartName) -cne $sid){throw 'Actual SQL service SID differs from configured identity.'}
    $actual=$service.StartName
    if($isVirtual){if($actual -ine $virtual){throw 'Virtual SQL account representation mismatch.'}}
    elseif($actual -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]*\\[^\\/\r\n"''\x00*?\[\]@]+$' -or $actual.Split('\')[0] -ieq $Machine){throw 'Actual SQL service must use a qualified domain account.'}
    # SQL metadata may spell the same domain account differently from Win32_Service.
    # Validate that binding by SID; retain the SQL metadata spelling in the pinned profile.
    if($ForInstallation){
        if($service.State -cne 'Running' -or $service.ProcessId -le 0){throw 'SQL service must already be running before installation.'}
        $process=Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$service.ProcessId) -ErrorAction Stop
        if($null -eq $process -or $process.Name -ine 'sqlservr.exe'){throw 'SQL service process identity unavailable.'}
        $owner=Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid -ErrorAction Stop
        if($owner.ReturnValue -ne 0 -or $owner.Sid -cne $sid){throw 'Actual SQL service process owner SID mismatch.'}
    }
    return [pscustomobject]@{Identity=$actual;Sid=$sid}
}
function Resolve-InstallationProfile($Values,[string]$Machine) {
    $p=[ordered]@{ExpectedMachine='AMYR';OperatorIdentity='AMYR\Amyr';SqlServiceIdentity='NT Service\MSSQL$TANDIS_TEST';SqlServiceSid='';ProofRoot='C:\ProgramData\TandisInvoice-SandboxProofs';ChannelRoot='C:\ProgramData\TandisInvoice-BackupChannel';DataProtectionKeyDirectory='';RunnerIdentity='';RunnerSid=''}
    foreach($key in $Values.Keys){if(!$p.Contains($key)){throw 'Unknown installation setting.'};if($Values[$key] -isnot [string]){throw 'Installation settings must be strings.'};$p[$key]=$Values[$key]}
    if($p.ExpectedMachine -notmatch '^[A-Za-z0-9-]{1,63}$' -or $p.ExpectedMachine -ine $Machine){throw 'Installation machine identity mismatch.'}
    foreach($key in @('OperatorIdentity','SqlServiceIdentity')){if($p[$key] -notmatch '^[^\\\r\n"\x00]+\\[^\\\r\n"\x00]+$'){throw 'Invalid installation account.'}}
    $domainRole=[int](Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).DomainRole
    $sql=Resolve-InstallationSqlService $p.SqlServiceIdentity $Machine $domainRole $p.SqlServiceSid
    $operatorSid=Get-InstallationAccountSid $p.OperatorIdentity
    if($operatorSid -ceq $sql.Sid){throw 'SQL service and Operator must be separate.'}
    if($p.OperatorIdentity -ieq ($Machine+'\TandisSandboxRunner')){throw 'API runner cannot be the independent operator.'}
    foreach($key in @('ProofRoot','ChannelRoot','DataProtectionKeyDirectory')){
        if($key -eq 'DataProtectionKeyDirectory' -and !$p[$key]){continue}
        if($p[$key] -notmatch '^[A-Za-z]:\\' -or $p[$key] -match '["\r\n\x00]' -or $p[$key].Substring(2).Contains(':')){throw 'Local absolute private path required.'}
        $p[$key]=[IO.Path]::GetFullPath($p[$key]).TrimEnd('\')
        if($p[$key].Length -le 3){throw 'Volume root cannot be a private directory.'}
    }
    $paths=@($p.ProofRoot,$p.ChannelRoot);if($p.DataProtectionKeyDirectory){$paths+= $p.DataProtectionKeyDirectory}
    for($i=0;$i -lt $paths.Count;$i++){for($j=0;$j -lt $i;$j++){if($paths[$i] -ieq $paths[$j] -or $paths[$i].StartsWith($paths[$j]+'\',[StringComparison]::OrdinalIgnoreCase) -or $paths[$j].StartsWith($paths[$i]+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Private stores must be separate.'}}}
    if($p.RunnerIdentity){
        if($p.RunnerIdentity -notmatch '^[^\\\r\n"''\x00]+\\[^\\\r\n"''\x00]+$' -or $p.RunnerSid -notmatch '^S-1-5-21-(\d+-){3}\d+$'){throw 'Qualified runner and pinned SID required.'}
        $sid=Get-InstallationAccountSid $p.RunnerIdentity
        $serviceSid=$sql.Sid
        if($sid -cne $p.RunnerSid -or $sid -ceq $operatorSid -or $sid -ceq $serviceSid){throw 'Runner identity separation/SID mismatch.'}
    }elseif($p.RunnerSid){throw 'Runner identity missing.'}
    elseif($user=Get-LocalUser -Name TandisSandboxRunner -ErrorAction SilentlyContinue){if($user.SID.Value -ceq $sql.Sid -or $user.SID.Value -ceq $operatorSid){throw 'Local Runner, Operator and SQL service must be separate.'}}
    return [pscustomobject]$p
}
function Get-InstallationProfile {
    $path=Join-Path $PSScriptRoot 'InstallationProfile.json'
    $values=@{}
    if(Test-Path -LiteralPath $path){
        # Configuration is trusted execution input: reject redirection and untrusted mutation.
        $trusted=@([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
        $mutation=[Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
        for($cursor=$path;$cursor -and $cursor -ine 'D:\';$cursor=Split-Path -Parent $cursor){
            if((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected installation profile.'}
            $acl=Get-Acl -LiteralPath $cursor
            if($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted){throw 'Untrusted installation profile owner.'}
            foreach($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){if($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $mutation) -ne 0 -and $rule.IdentityReference.Value -notin $trusted -and !(($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -and $rule.IdentityReference.Value -eq 'S-1-3-0')){throw 'Untrusted installation profile writer.'}}
        }
        $values=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json -AsHashtable
    }
    return Resolve-InstallationProfile $values ([Environment]::MachineName)
}

function Get-InstallationRunnerIdentity {
 $p=Get-InstallationProfile
 if($p.RunnerIdentity){return $p.RunnerIdentity};return $env:COMPUTERNAME+'\TandisSandboxRunner'
}
