# One offline regression scenario; never opens SQL or the real protected evidence directory.
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$project=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $project 'tools\TandisInvoice.SandboxDraftCheck\Publish-ApprovalMarker.ps1')
Add-Type -Path (Join-Path $project 'tools\TandisInvoice.SandboxDraftCheck\ApprovalMarkerReader.cs')
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
public static class ApprovalRaceObserver {
 public static void Run(string[] paths,string token,Func<string,string> read,Action publish) {
  using var ready=new ManualResetEventSlim();using var completed=new ManualResetEventSlim();
  var observer=Task.Run(()=>{
   ready.Set();var seen=new bool[paths.Length];int count=0;var until=DateTime.UtcNow.AddSeconds(15);
   while(count<paths.Length){
    for(int i=0;i<paths.Length;i++)if(!seen[i]&&File.Exists(paths[i])){
     // Exercise the production reader: permit rename completion, never concurrent writes/retries.
     if(read(paths[i])!=token)throw new Exception("Partial marker observed.");seen[i]=true;count++;
    }
    if(DateTime.UtcNow>=until)throw new Exception("Missing final marker or observer timeout.");
    Thread.Yield();
   }
  });
  ready.Wait();try{publish();}finally{completed.Set();}
  if(!observer.Wait(TimeSpan.FromSeconds(20)))throw new Exception("Observer timeout.");
 }
}
'@
$root=Join-Path ([IO.Path]::GetTempPath()) ('TandisAtomicApproval-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$paths=@(0..99|ForEach-Object {$d=Join-Path $root ([string]$_);[void][IO.Directory]::CreateDirectory($d);Join-Path $d 'Restore.allow'})
$token='0123456789abcdef0123456789abcdef'
$reader=[Delegate]::CreateDelegate([Func[string,string]],[ApprovalMarkerReader].GetMethod('Read'))
[ApprovalRaceObserver]::Run([string[]]$paths,$token,$reader,[Action]{foreach($path in $paths){Publish-ApprovalMarker -Path $path -Token $token}})
$blocked=$false;try{Publish-ApprovalMarker -Path $paths[0] -Token ('a'*32)}catch{$blocked=$true}
if(!$blocked -or [IO.File]::ReadAllText($paths[0]) -cne $token){throw 'Conflicting marker was not preserved.'}
$bad=Join-Path $root 'Receipt.allow';$blocked=$false;try{Publish-ApprovalMarker -Path $bad -Token 'incomplete'}catch{$blocked=$true}
if(!$blocked -or [IO.File]::Exists($bad)){throw 'Incomplete approval was published.'}
$badBytes=[Text.Encoding]::UTF8.GetBytes('partial');[IO.File]::WriteAllBytes($bad,$badBytes)
$blocked=$false;try{[void][ApprovalMarkerReader]::Read($bad)}catch{$blocked=$true}
if(!$blocked){throw 'Reader accepted an incomplete final marker.'}
$locked=[IO.File]::Open($paths[1],[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::None)
try{$blocked=$false;try{[void][ApprovalMarkerReader]::Read($paths[1])}catch{$blocked=$true};if(!$blocked){throw 'Reader bypassed inaccessible writer-locked marker.'}}finally{$locked.Dispose()}
if(@(Get-ChildItem -LiteralPath $root -Recurse -Filter *.tmp).Count){throw 'Successful publication left a temporary marker.'}
'PASS: one regression scenario; 100 atomic concurrent-reader publications, exact contents, no retries, conflict/no-overwrite, incomplete and inaccessible marker rejection.'
'Synthetic offline evidence retained: '+$root
