param([Parameter(Mandatory=$true)][string]$ResultPipe,
      [Parameter(Mandatory=$true)][string]$ExpectedOwnerSid,
      [switch]$UsePreparedCredential)
$ErrorActionPreference='Stop'
$pipe=New-Object IO.Pipes.NamedPipeClientStream '.', $ResultPipe, ([IO.Pipes.PipeDirection]::Out)
$status=@{Passed=$false;AccountCreated=$false}
$password=$null
try {
    $pipe.Connect(10000)
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    if($identity.User.Value -ne $ExpectedOwnerSid){throw 'Unexpected UAC identity; credential vault owner would differ.'}
    if(-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'An elevated Windows administrator token is required.'
    }
    . (Join-Path $PSScriptRoot '..\TandisInvoice.LocalHost\InstallationProfile.ps1')
    $installation=Get-InstallationProfile
    if($identity.Name -ine $installation.OperatorIdentity){throw 'Installation operator identity mismatch.'}
    if($installation.RunnerIdentity){
        if(!$UsePreparedCredential){throw 'Pre-provisioned runner requires explicitly prepared credential.'}
        . (Join-Path $PSScriptRoot 'SandboxRunnerCredential.ps1')
        $credential=Get-SandboxRunnerCredential
        try {
            $credentialSid=([Security.Principal.NTAccount]::new($credential.UserName)).Translate([Security.Principal.SecurityIdentifier]).Value
            if($credentialSid -cne $installation.RunnerSid){throw 'Prepared runner credential SID mismatch.'}
            # Probe an actual credentialed non-admin token/profile, without account/group/AD/SQL changes.
            $code='$i=[Security.Principal.WindowsIdentity]::GetCurrent();@{Sid=$i.User.Value;Admin=([Security.Principal.WindowsPrincipal]::new($i)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator);Groups=@($i.Groups|% Value)}|ConvertTo-Json -Compress'
            $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
            $pwsh=(Get-Command pwsh.exe).Source
            $arguments=@('-NoProfile','-NonInteractive','-EncodedCommand',$encoded)
            if(('"'+$pwsh+'" '+($arguments -join ' ')).Length -ge 1024){throw 'Safe credentialed command length exceeded.'}
            $log=[IO.Path]::GetTempFileName();$err=[IO.Path]::GetTempFileName()
            $probe=Start-Process $pwsh -ArgumentList $arguments -Credential $credential -LoadUserProfile -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err -PassThru
            if(!$probe.WaitForExit(30000)){throw 'Runner token probe timed out; retain output for inspection.'}
            if($probe.ExitCode -ne 0){throw "Runner token/profile probe failed; inspect $log and $err"}
            $token=Get-Content $log -Raw|ConvertFrom-Json
            if($token.Sid -cne $installation.RunnerSid -or $token.Admin -isnot [bool] -or $token.Admin -or @($token.Groups|Where-Object {$_ -match '-(512|518|519|520)$|^S-1-5-32-(544|548|549|550|551|552)$'}).Count){throw 'Runner token is incorrect or privileged.'}
            $status.Passed=$true;$status.Sid=$token.Sid;$status.Groups=$token.Groups
        } finally {$credential.Password.Dispose()}
    } else {
    if(Get-LocalUser -Name TandisSandboxRunner -ErrorAction SilentlyContinue){throw 'Account already exists; no overwrite/reset allowed.'}
    . (Join-Path $PSScriptRoot 'SandboxRunnerCredential.ps1')
    if($UsePreparedCredential) {
        $credential=Get-SandboxRunnerCredential
        if($credential.UserName -ine ([Environment]::MachineName+'\TandisSandboxRunner')){throw 'Prepared credential identity mismatch.'}
        $password=$credential.Password.Copy()
    } else {
        $password=New-Object Security.SecureString
        foreach($character in 'Aa1!'.ToCharArray()){$password.AppendChar($character)}
        $random=New-Object byte[] 64
        $generator=[Security.Cryptography.RandomNumberGenerator]::Create()
        try {
            $generator.GetBytes($random)
            $alphabet='ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_'
            foreach($number in $random){$password.AppendChar($alphabet[[int]$number % 64])}
        } finally {$generator.Dispose();[Array]::Clear($random,0,$random.Length)}
        $password.MakeReadOnly()
        Save-SandboxRunnerCredential $password
    }
    $user=New-LocalUser -Name TandisSandboxRunner -Password $password -FullName 'Tandis SQL sandbox runner' -Description 'Local synthetic SQL sandbox runner'
    $status.AccountCreated=$true
    $users=Get-LocalGroup -SID 'S-1-5-32-545'
    if(-not @(Get-LocalGroupMember -Group $users.Name | Where-Object {$_.SID.Value -eq $user.SID.Value}).Count) {
        Add-LocalGroupMember -Group $users.Name -Member $user
    }
    $groups=@(Get-LocalGroup | ForEach-Object {
        $group=$_
        if(@(Get-LocalGroupMember -Group $group.Name | Where-Object {$_.SID.Value -eq $user.SID.Value}).Count){$group.SID.Value}
    })
    if($groups.Count -ne 1 -or $groups[0] -ne 'S-1-5-32-545'){throw 'Unexpected local group membership; STOP.'}
    $status.Passed=$true
    $status.Sid=$user.SID.Value
    $status.Groups=$groups
    }
} catch {$status.Error=$_.Exception.Message}
finally {
    if($password){$password.Dispose()}
    if($pipe.IsConnected) {
        $writer=[IO.StreamWriter]::new($pipe)
        $writer.WriteLine(($status | ConvertTo-Json -Compress))
        $writer.Flush()
        $writer.Dispose()
    }
    $pipe.Dispose()
}
if(-not $status.Passed){exit 1}
