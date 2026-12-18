# Offline only: defines launcher helpers but never calls startup/stop, SQL or credentials.
$ErrorActionPreference='Stop'
$project=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if($project -ine 'D:\TandisInvoice-Web'){throw 'Unexpected test worktree.'}
foreach($name in @('Run-TandisWeb.ps1','Deployment.ps1')){
    $tokens=$null;$errorsFound=$null
    $parsed=[System.Management.Automation.Language.Parser]::ParseFile((Join-Path $project ('tools\TandisInvoice.LocalHost\'+$name)),[ref]$tokens,[ref]$errorsFound)
    if($errorsFound.Count){throw ('Syntax: '+$name)}
    if($name -eq 'Deployment.ps1'){$deployment=$parsed}
}
foreach($statement in $deployment.EndBlock.Statements){
    if($statement -isnot [System.Management.Automation.Language.FunctionDefinitionAst] -and $statement -isnot [System.Management.Automation.Language.AssignmentStatementAst]){throw 'Unexpected launcher top-level execution.'}
}
$script:RuntimeRoot=Join-Path $project '.local\TandisWebLauncher'
function Assert-Launcher([bool]$Condition,[string]$Message){if(!$Condition){throw $Message}}
. (Join-Path $project 'tools\TandisInvoice.LocalHost\Deployment.ps1')
$assignments=$deployment.FindAll({param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and $n.Left.VariablePath.UserPath -eq 'arguments' -and $n.Right.Extent.Text.StartsWith('@(')},$true)
[string[]]$original=@($assignments | ForEach-Object {$_.Right.FindAll({param($n) $n -is [System.Management.Automation.Language.StringConstantExpressionAst]},$true)} | ForEach-Object Value)
$envBefore=[Environment]::GetEnvironmentVariable('SandboxInvoiceLifecycle__CheckpointDirectory')
$normal=Get-CorrectionLaunchOptions $original $false
$enabled=Get-CorrectionLaunchOptions $original $true
$routine=Get-CorrectionLaunchOptions $original $false $true
$routineEnvBefore=[Environment]::GetEnvironmentVariable('SandboxInvoiceLifecycle__AtomicCorrectionEnabled')
if(($routine.Arguments -join [char]0) -cne ($original -join [char]0) -or $routine.Environment.Count -ne 1 -or $routine.Environment.SandboxInvoiceLifecycle__AtomicCorrectionEnabled -cne 'true'){throw 'Routine profile changed existing arguments or environment.'}
$rejected=$false;try{Get-CorrectionLaunchOptions $original $true $true|Out-Null}catch{$rejected=$true};if(!$rejected){throw 'Conflicting modes accepted.'}
foreach($required in @('--environment=Development','--SandboxDraft:Enabled=true','--SandboxDraft:WindowsHttp=true','--SandboxInvoiceLifecycle:StorageEnabled=true','--SandboxInvoiceLifecycle:WritesEnabled=true')){
    $rejected=$false;try{Get-CorrectionLaunchOptions @($original|Where-Object {$_ -cne $required}) $false $true|Out-Null}catch{$rejected=$true};if(!$rejected){throw ('Unsafe routine arguments accepted: '+$required)}
}
$routineState=[pscustomobject]@{CorrectionEnabled=$false;AtomicCorrectionEnabled=$true}
if(!(Test-CorrectionProfileMatch $routineState $false $true) -or (Test-CorrectionProfileMatch $routineState $false) -or (Test-CorrectionProfileMatch $routineState $true) -or (Test-CorrectionProfileMatch ([pscustomobject]@{}) $false $true)){throw 'Routine mode change must restart, not reuse.'}
if(($normal.Arguments -join [char]0) -cne ($original -join [char]0) -or $normal.Environment.Count){throw 'Normal profile changed.'}
if($original.Count -ne 25 -or $enabled.Arguments.Count -ne 24){throw 'Profile argument count mismatch.'}
if(!(Test-CorrectionProfileMatch ([pscustomobject]@{}) $false) -or (Test-CorrectionProfileMatch ([pscustomobject]@{}) $true) -or !(Test-CorrectionProfileMatch ([pscustomobject]@{CorrectionEnabled=$true}) $true) -or (Test-CorrectionProfileMatch ([pscustomobject]@{CorrectionEnabled=$true}) $false)){throw 'Profile reuse isolation failed.'}
$compatible=@((Get-Command Start-Process).ParameterSets | Where-Object {($_.Parameters.Name -contains 'Credential') -and ($_.Parameters.Name -contains 'Environment')})
if(!$compatible.Count){throw 'Credential/environment combination unsupported.'}
$framework='C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App\10.0.13'
foreach($dll in @('Microsoft.Extensions.Primitives.dll','Microsoft.Extensions.Configuration.Abstractions.dll','Microsoft.Extensions.Configuration.dll','Microsoft.Extensions.Configuration.CommandLine.dll','Microsoft.Extensions.Configuration.EnvironmentVariables.dll')){$null=[Reflection.Assembly]::LoadFrom((Join-Path $framework $dll))}
$provider=[Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationProvider]::new()
$load=$provider.GetType().GetMethods([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object {$_.Name -eq 'Load' -and $_.GetParameters().Count -eq 1}
if(@($load).Count -ne 1){throw 'Environment parser not inspectable.'}
$null=$load.Invoke($provider,@($enabled.Environment));$resolved=$null
$routineProvider=[Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationProvider]::new()
$null=$load.Invoke($routineProvider,@($routine.Environment));$routineResolved=$null
if(!$routineProvider.TryGet('SandboxInvoiceLifecycle:AtomicCorrectionEnabled',[ref]$routineResolved) -or $routineResolved -cne 'true'){throw 'Routine child environment mapping failed.'}
if(!$provider.TryGet('SandboxInvoiceLifecycle:CheckpointDirectory',[ref]$resolved) -or $resolved -cne 'C:\ProgramData\TandisInvoice-SandboxProofs'){throw 'Child environment mapping failed.'}
$values=[Collections.Generic.Dictionary[string,string]]::new();$values.Add('SandboxInvoiceLifecycle:CheckpointDirectory',$resolved)
$builder=[Microsoft.Extensions.Configuration.ConfigurationBuilder]::new()
$null=[Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions]::AddInMemoryCollection($builder,$values)
$null=[Microsoft.Extensions.Configuration.CommandLineConfigurationExtensions]::AddCommandLine($builder,[string[]]$enabled.Arguments)
$config=$builder.Build()
try{foreach($arg in $original){
    $eq=$arg.IndexOf('=');$key=$arg.Substring(2,$eq-2);$wanted=$arg.Substring($eq+1)
    if($key -eq 'SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled'){$wanted='true'}elseif($key -eq 'SandboxInvoiceLifecycle:CheckpointDirectory'){$wanted=$resolved}
    if($config[$key] -cne $wanted){throw ('Unexpected configuration change: '+$key)}
}}finally{$config.Dispose()}
if([Environment]::GetEnvironmentVariable('SandboxInvoiceLifecycle__CheckpointDirectory') -cne $envBefore){throw 'Parent environment changed.'}
if([Environment]::GetEnvironmentVariable('SandboxInvoiceLifecycle__AtomicCorrectionEnabled') -cne $routineEnvBefore){throw 'Routine changed parent environment.'}
$api=Join-Path $project '.local\TandisWebLauncher\releases\975ab46132414832b58fdcf524ea4228\api\TandisInvoice.Api.exe'
$length=('"'+$api+'" '+($enabled.Arguments -join ' ')).Length
if($length -ge 1024){throw 'Correction command exceeds native limit.'}
$routineLength=('"'+$api+'" '+((@($routine.Arguments|ForEach-Object {$_.Substring(2)})) -join ' ')).Length
if($routineLength -ge 1024){throw 'Routine command exceeds native limit.'}
'PASS: normal/legacy preserved; routine opt-in, sandbox guards, exclusive modes, child configuration mapping, credential compatibility, restart/reuse and native lengths legacy='+$length+', routine='+$routineLength+'. No host, SQL, credentials, files or parent configuration changed.'
