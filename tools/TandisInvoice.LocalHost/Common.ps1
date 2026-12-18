$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($PSVersionTable.PSVersion -lt [version]'7.5'){throw 'PowerShell 7.5 یا جدیدتر لازم است؛ نسخه یا سیاست اجرا خودکار تغییر نمی‌کند.'}
$script:ProjectRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if($script:ProjectRoot -ine 'D:\TandisInvoice-Web'){throw 'مسیر پروژه باید D:\TandisInvoice-Web باشد.'}
$script:ApiPath=Join-Path $script:ProjectRoot 'src\TandisInvoice.Api\bin\Debug\net10.0\TandisInvoice.Api.exe'
$script:IndexPath=Join-Path $script:ProjectRoot 'src\TandisInvoice.Frontend\dist\index.html'
$script:RuntimeRoot=Join-Path $script:ProjectRoot '.local\TandisWebLauncher'
$script:AppUrl='http://127.0.0.1:5190/'
. (Join-Path $PSScriptRoot 'InstallationProfile.ps1')
function Assert-Launcher([bool]$Condition,[string]$Message){if(!$Condition){throw $Message}}
function Show-LauncherMessage([string]$Message,[bool]$Failed=$false){
    Write-Host $Message
    try{Add-Type -AssemblyName System.Windows.Forms;[void][Windows.Forms.MessageBox]::Show($Message,'تندیس',[Windows.Forms.MessageBoxButtons]::OK,$(if($Failed){[Windows.Forms.MessageBoxIcon]::Error}else{[Windows.Forms.MessageBoxIcon]::Information}),[Windows.Forms.MessageBoxDefaultButton]::Button1,([Windows.Forms.MessageBoxOptions]::RightAlign -bor [Windows.Forms.MessageBoxOptions]::RtlReading))}catch{Write-Warning 'پیام پنجره‌ای نمایش داده نشد؛ متن خطا در همین پنجره است.'}
}
function Assert-LocalPath([string]$Path){
    $full=[IO.Path]::GetFullPath($Path)
    Assert-Launcher ($full.StartsWith($script:ProjectRoot+'\',[StringComparison]::OrdinalIgnoreCase)) 'مسیر فایل خارج از پروژه است.'
    $item=$full
    while($item -and $item -ine $script:ProjectRoot){
        if(Test-Path -LiteralPath $item){Assert-Launcher (((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'مسیر میان‌بر یا تغییرمسیر داده‌شده پذیرفته نیست.'}
        $item=Split-Path -Parent $item
    }
}
function Write-LauncherJson([string]$Path,$Value){
    Assert-LocalPath $Path
    $temp=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    [IO.File]::WriteAllText($temp,($Value|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temp,$Path,$true)
}
function Read-LauncherSession {
    $active=Join-Path $script:RuntimeRoot 'Active.json'
    if(!(Test-Path -LiteralPath $active)){return $null}
    Assert-LocalPath $active
    $pointer=Get-Content -LiteralPath $active -Raw|ConvertFrom-Json -Depth 8 -DateKind String
    Assert-Launcher ($pointer.SessionId -match '^[a-f0-9]{32}$') 'شناسهٔ نشست لانچر معتبر نیست.'
    $folder=Join-Path $script:RuntimeRoot $pointer.SessionId;Assert-LocalPath $folder
    $state=Get-Content -LiteralPath (Join-Path $folder 'Session.json') -Raw|ConvertFrom-Json -Depth 8 -DateKind String
    Assert-Launcher ($state.SessionId -ceq $pointer.SessionId -and $state.Project -ieq $script:ProjectRoot -and $state.Url -ceq $script:AppUrl -and $state.OwnsHost -is [bool]) 'شواهد مالکیت نشست معتبر نیست.'
    return [pscustomobject]@{State=$state;Folder=$folder}
}
function Find-LauncherBrowser {
    foreach($path in @((Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),(Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),(Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),(Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe'))){if(Test-Path -LiteralPath $path -PathType Leaf){return [IO.Path]::GetFullPath($path)}}
    throw 'Chrome یا Edge نصب‌شده پیدا نشد؛ مرورگر خودکار نصب نمی‌شود.'
}
if(!('TandisLocal.Native' -as [type])){
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace TandisLocal {
 public sealed class Identity { public int ProcessId; public string ImagePath; public string StartFileTime; }
 public static class Native {
  [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,int id);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryFullProcessImageName(IntPtr h,uint flags,StringBuilder text,ref int size);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(IntPtr h,out long start,out long exit,out long kernel,out long user);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetExitCodeProcess(IntPtr h,out uint code);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(IntPtr h,uint code);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint timeout);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool FreeConsole();
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool AttachConsole(uint id);
  [DllImport("kernel32.dll",SetLastError=true)] static extern uint GetConsoleProcessList([Out] uint[] ids,uint count);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetConsoleCtrlHandler(IntPtr handler,bool add);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GenerateConsoleCtrlEvent(uint code,uint group);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint id);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int mode);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
  static Identity FromHandle(IntPtr h,int id) {
   uint code;if(!GetExitCodeProcess(h,out code))throw new Win32Exception();if(code!=259)return null;
   var text=new StringBuilder(32768);int size=text.Capacity;long start,exit,kernel,user;
   if(!QueryFullProcessImageName(h,0,text,ref size)||!GetProcessTimes(h,out start,out exit,out kernel,out user))throw new Win32Exception();
   return new Identity{ProcessId=id,ImagePath=text.ToString(),StartFileTime=start.ToString(System.Globalization.CultureInfo.InvariantCulture)};
  }
  public static Identity Read(int id) {
   var h=OpenProcess(0x1000,false,id);if(h==IntPtr.Zero){if(Marshal.GetLastWin32Error()==87)return null;throw new Win32Exception();}
   try{return FromHandle(h,id);}finally{CloseHandle(h);}
  }
  public static bool Matches(int id,string image,string start) {var p=Read(id);return p!=null&&p.StartFileTime==start&&String.Equals(p.ImagePath,image,StringComparison.OrdinalIgnoreCase);}
  public static bool WindowOwned(IntPtr window,int id) {uint owner;return IsWindow(window)&&GetWindowThreadProcessId(window,out owner)!=0&&owner==id;}
  public static void SignalStop(int id,string image,string start) {
   SignalStop(id,image,start,null);
  }
  public static void SignalStop(int id,string image,string start,Action<string> trace) {
   var clock=System.Diagnostics.Stopwatch.StartNew();
   Action<string,string,int> record=(op,result,error)=>{if(trace!=null)trace("operation="+op+" result="+result+" native="+error+" elapsedMs="+clock.ElapsedMilliseconds);};
   record("Matches","begin",0);
   bool match=Matches(id,image,start);record("Matches",match.ToString(),0);
   if(!match)throw new InvalidOperationException("Host identity changed; no signal sent.");
   bool ok=FreeConsole();int error=ok?0:Marshal.GetLastWin32Error();record("FreeConsole.initial",ok.ToString(),error);
   ok=AttachConsole((uint)id);error=ok?0:Marshal.GetLastWin32Error();record("AttachConsole",ok.ToString(),error);
   if(!ok)throw new Win32Exception(error);
   try {
    uint[] ids=new uint[32];uint count=GetConsoleProcessList(ids,32);
    error=count==0?Marshal.GetLastWin32Error():0;record("GetConsoleProcessList",count.ToString(),error);
    if(count==0||count>32)throw new InvalidOperationException("Cannot verify private host console.");
    bool found=false;uint self=(uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    for(int i=0;i<count;i++){if(ids[i]==id)found=true;else if(ids[i]!=self)throw new InvalidOperationException("Console contains another process; no signal sent.");}
    match=found&&Matches(id,image,start);record("PrivateConsoleAndIdentity",match.ToString(),0);
    if(!match)throw new InvalidOperationException("Console/host identity changed.");
    ok=SetConsoleCtrlHandler(IntPtr.Zero,true);error=ok?0:Marshal.GetLastWin32Error();record("SetConsoleCtrlHandler",ok.ToString(),error);if(!ok)throw new Win32Exception(error);
    ok=GenerateConsoleCtrlEvent(0,0);error=ok?0:Marshal.GetLastWin32Error();record("GenerateConsoleCtrlEvent",ok.ToString(),error);if(!ok)throw new Win32Exception(error);
    System.Threading.Thread.Sleep(300);
   }finally{ok=FreeConsole();error=ok?0:Marshal.GetLastWin32Error();record("FreeConsole.final",ok.ToString(),error);}
  }
  public static bool Stop(int id,string image,string start) {
   // No elevation/debug privilege, name kill or port kill. Verify and terminate on THE SAME handle.
   var h=OpenProcess(0x1000|0x0001|0x00100000,false,id);
   if(h==IntPtr.Zero){if(Marshal.GetLastWin32Error()==87)return false;throw new Win32Exception();}
   try{var p=FromHandle(h,id);if(p==null)return false;
    if(p.StartFileTime!=start||!String.Equals(p.ImagePath,image,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Process identity differs; nothing stopped.");
    if(!TerminateProcess(h,0))throw new Win32Exception();if(WaitForSingleObject(h,5000)!=0)throw new TimeoutException("Owned process stop timeout.");return true;
   }finally{CloseHandle(h);}
  }
 }
}
'@
}
function Test-LauncherProcess($Identity){
    return $null -ne $Identity -and [TandisLocal.Native]::Matches([int]$Identity.ProcessId,[string]$Identity.ImagePath,[string]$Identity.StartFileTime)
}
function Confirm-LauncherStopOutcome($Original,$Signal,[bool]$HelperFinished,$HelperExit,[string]$Log){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $helperResult=if($HelperFinished -and $null -ne $HelperExit){[string]$HelperExit}else{'unavailable'}
    [IO.File]::AppendAllText($Log,"helperTimeout=$(!$HelperFinished) helperExit=$helperResult`r`n")
    while(!$Original.WaitForExit(250)){
        if($clock.ElapsedMilliseconds -ge 40000){
            [IO.File]::AppendAllText($Log,"outcome=owned-host-still-running elapsedMs=$($clock.ElapsedMilliseconds)`r`n")
            throw ('پایان میزبان تأیید نشد؛ توقف اجباری انجام نشد. '+$Log)
        }
    }
    [IO.File]::AppendAllText($Log,"outcome=original-owned-process-exited elapsedMs=$($clock.ElapsedMilliseconds)`r`n")
    # Share the existing 40-second outcome window; never add a new timeout budget.
    $remaining=[int][Math]::Max(0,40000-$clock.ElapsedMilliseconds)
    $finalFinished=$Signal.WaitForExit($remaining)
    $finalExit=if($finalFinished){$Signal.ExitCode}else{$null}
    $finalCode=if($null -ne $finalExit){[string]$finalExit}else{'unavailable'}
    [IO.File]::AppendAllText($Log,"finalHelperTimeout=$(!$finalFinished) finalHelperExit=$finalCode outcomeWindowMs=$($clock.ElapsedMilliseconds)`r`n")
    Assert-Launcher $finalFinished ('میزبان پایان یافته ولی پایان کمک‌فرایند در مهلت موجود تأیید نشد. '+$Log)
    if($null -eq $finalExit -or $finalExit -ne 0){
        Write-Warning ('میزبان اصلی پایان یافته است؛ نتیجهٔ ارسال سیگنال عادی نبود یا توقف از قبل در جریان بوده است. '+$Log)
        return 'پایان فرایند اصلی تأیید شد؛ هشدار ارسال سیگنال در گزارش محفوظ است.'
    }
    if(!$HelperFinished){[IO.File]::AppendAllText($Log,"outcome=verified-shutdown-helper-completed-after-initial-wait`r`n")}
    return 'پایان فرایند اصلی پس از درخواست توقف امن تأیید شد.'
}
function Stop-LauncherHost($State){
    if(!$State.OwnsHost){return 'میزبان از قبل فعال بوده است و متوقف نشد.'}
    Assert-ManagedIdentity $State.Host
    if(!(Test-LauncherProcess $State.Host)){return 'میزبان ثبت‌شده قبلاً متوقف شده است.'}
    Assert-RunnerOwner $State.Host
    $original=[Diagnostics.Process]::GetProcessById([int]$State.Host.ProcessId)
    try{
    $null=$original.Handle
    Assert-Launcher ($original.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture) -ceq [string]$State.Host.StartFileTime -and $original.MainModule.FileName -ieq $State.Host.ImagePath) 'هویت فرایند اصلی برای انتظار تأیید نشد.'
    $log=Join-Path $script:RuntimeRoot ('Stop-'+[guid]::NewGuid().ToString('N')+'.log')
    [IO.File]::AppendAllText($log,"operation=launch-signal-helper`r`n")
    $signal=Start-Process -FilePath (Get-Command pwsh.exe -CommandType Application|Select-Object -First 1).Source -WindowStyle Hidden -ArgumentList @('-NoProfile','-NonInteractive','-File',('"'+(Join-Path $PSScriptRoot 'Signal-HostStop.ps1')+'"'),'-ProcessId',([string]$State.Host.ProcessId),'-ImagePath',('"'+$State.Host.ImagePath+'"'),'-StartFileTime',([string]$State.Host.StartFileTime),'-DiagnosticPath',('"'+$log+'.signal"')) -RedirectStandardOutput ($log+'.out') -RedirectStandardError ($log+'.err') -PassThru
    try{
        $null=$signal.Handle;$clock=[Diagnostics.Stopwatch]::StartNew()
        $finished=$signal.WaitForExit(10000);$exit=if($finished){$signal.ExitCode}else{$null}
        [IO.File]::AppendAllText($log,"helperWaitMs=$($clock.ElapsedMilliseconds)`r`n")
        return Confirm-LauncherStopOutcome $original $signal $finished $exit $log
    }finally{$signal.Dispose()}
    }finally{$original.Dispose()}
}
function Test-LauncherPort {return @([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -eq 5190).Count -gt 0}
function Confirm-LauncherHttp([bool]$EnableHistoricalSummaryImport=$false,[bool]$EnableHistoricalTaxStatus=$false,[bool]$EnableUnitDeactivation=$false){
    $handler=[Net.Http.HttpClientHandler]::new();$handler.UseDefaultCredentials=$true;$handler.UseProxy=$false;$handler.AllowAutoRedirect=$false
    $client=[Net.Http.HttpClient]::new($handler);$client.Timeout=[TimeSpan]::FromSeconds(5)
    try{
        function Read-Local([string]$Path){$r=$client.GetAsync($script:AppUrl.TrimEnd('/')+$Path).GetAwaiter().GetResult();try{Assert-Launcher ([int]$r.StatusCode -eq 200) ('آمادگی HTTP تأیید نشد: '+$Path+' — '+[int]$r.StatusCode);return $r.Content.ReadAsStringAsync().GetAwaiter().GetResult()}finally{$r.Dispose()}}
        $html=Read-Local '/';Assert-Launcher ($html.Trim() -ceq (Get-Content -LiteralPath $script:IndexPath -Raw).Trim()) 'صفحهٔ میزبان با نسخهٔ نصب‌شدهٔ پروژه تطابق ندارد.'
        foreach($path in @('/api/sandbox/drafts/capabilities','/api/sandbox/customers','/api/sandbox/products','/api/sandbox/company-settings','/api/sandbox/bank-accounts','/api/sandbox/invoice-numbering')){
            $v=Read-Local $path|ConvertFrom-Json -Depth 30 -DateKind String
            Assert-Launcher ($v.scope -ceq 'local-sql-sandbox' -and $v.writesEnabled -eq $true) ('عملیات معمول این میزبان فعال نیست: '+$path)
            if($path -eq '/api/sandbox/products'){Assert-Launcher ($v.unitDeleteEnabled -eq $false -and ([bool]$v.unitDeactivateEnabled -eq $EnableUnitDeactivation)) 'حالت مدیریت واحدهای نصب‌شده با نشست درخواستی تطابق ندارد.'}
        }
        $issue=Read-Local '/api/sandbox/issue/capabilities'|ConvertFrom-Json -Depth 8 -DateKind String
        Assert-Launcher ($issue.enabled -eq $true) 'صدور عادی در میزبان موجود فعال نیست؛ میزبانِ دیگر خودکار تغییر نمی‌کند.'
        $excel=Read-Local '/api/sandbox/excel/state'|ConvertFrom-Json -Depth 30 -DateKind String
        Assert-Launcher ($excel.writesEnabled -and ([bool]$excel.taxStatusWritesEnabled -eq $EnableHistoricalTaxStatus) -and ([bool]$excel.importsEnabled -eq $EnableHistoricalSummaryImport) -and !$excel.syncEnabled -and ([bool]$excel.backupConfigured -eq $EnableHistoricalSummaryImport) -and !$excel.templateConfigured -and !$excel.testRootConfigured) 'دروازه‌های عملیات محافظت‌شده مطابق نشست امن نیستند.'
    }finally{$client.Dispose()}
    $anonymousHandler=[Net.Http.HttpClientHandler]::new();$anonymousHandler.UseProxy=$false;$anonymousHandler.AllowAutoRedirect=$false
    $anonymous=[Net.Http.HttpClient]::new($anonymousHandler);$anonymous.Timeout=[TimeSpan]::FromSeconds(5)
    try{$r=$anonymous.GetAsync($script:AppUrl).GetAwaiter().GetResult();try{Assert-Launcher ([int]$r.StatusCode -in @(401,403)) 'دسترسی ناشناس بسته نیست؛ اجرا متوقف شد.'}finally{$r.Dispose()}}finally{$anonymous.Dispose()}
}
