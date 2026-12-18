; V1 and all future in-place upgrades MUST retain the production AppId and x64/admin scope.
#ifndef AppVersion
  #define AppVersion "1.1.3"
#endif
#ifndef OutputName
  #define OutputName "TandisInvoice-V1.1.3-Setup"
#endif
#ifdef SyntheticAudit
  #define InstallerId "TandisInvoice.Audit.9BB05E0B-923E-4DA3-B81D-60CB3244D12C"
  #define InstallDirectory AuditDir
#else
  #define InstallerId "TandisInvoice.93CB6C0E-6877-4686-A438-434B7B5F112B"
  #define InstallDirectory "{autopf}\TandisInvoice"
#endif

[Setup]
AppId={#InstallerId}
AppName=TandisInvoice
AppVersion={#AppVersion}
AppPublisher=TandisInvoice
DefaultDirName={#InstallDirectory}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DefaultGroupName=TandisInvoice
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
#ifdef SyntheticAudit
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
SetupIconFile=..\src\TandisInvoice.App\Assets\TandisInvoice.ico
UninstallDisplayIcon={app}\TandisInvoice.App.exe
UninstallDisplayName=TandisInvoice
UninstallLogMode=append
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
AllowNoIcons=no
WizardStyle=modern
InfoBeforeFile=Prerequisites.txt
OutputDir={#OutputRoot}
OutputBaseFilename={#OutputName}
Compression=lzma2/normal
SolidCompression=yes
SetupLogging=yes

[Files]
; Generated from a validated, clean publish folder; never a project-wide wildcard.
#include PayloadFiles
Source: "Prerequisites.txt"; DestDir: "{app}"; DestName: "Installation.txt"; Flags: ignoreversion

[Icons]
#ifdef SyntheticAudit
Name: "{app}\AuditStartMenu\TandisInvoice"; Filename: "{app}\TandisInvoice.App.exe"; WorkingDir: "{app}"
#else
Name: "{autoprograms}\TandisInvoice\TandisInvoice"; Filename: "{app}\TandisInvoice.App.exe"; WorkingDir: "{app}"
#endif

; Deliberately no Run, Registry, InstallDelete, UninstallDelete, Fonts or AppData entries.
[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#InstallerId}_is1';
#ifdef SyntheticAudit
  UninstallRoot = HKCU;
#else
  UninstallRoot = HKLM64;
#endif

function GetFileAttributes(Name: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function LocationError(): String;
var Current, Parent: String; Attributes: LongWord;
begin
  Result := '';
  Current := ExpandFileName(ExpandConstant('{app}'));
  if CompareText(Current, ExpandFileName(ExpandConstant('{#InstallDirectory}'))) <> 0 then begin
    Result := 'The installation directory is fixed. User data must remain outside Program Files.';
    Exit;
  end;
  while Current <> '' do begin
    Attributes := GetFileAttributes(Current);
    if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then begin
      Result := 'Linked installation directories are not allowed. No user data will be moved.';
      Exit;
    end;
    Parent := ExtractFileDir(Current);
    if Parent = Current then Break;
    Current := Parent;
  end;
end;

function RunningError(): String;
var Locator, Services, Processes: Variant;
begin
  Result := '';
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');
    Processes := Services.ExecQuery('SELECT Name FROM Win32_Process WHERE Name = ''TandisInvoice.App.exe''');
    if Processes.Count > 0 then
      Result := 'Close TandisInvoice in every Windows session after saving your work, then retry. Setup never closes it automatically.';
  except
    Result := 'Setup cannot verify that TandisInvoice is closed. Contact support; no files will be changed.';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var InstalledVersion, InstalledDirectory: String; OldVersion, NewVersion: Int64;
begin
  Result := LocationError();
  if Result <> '' then Exit;
  if RegKeyExists(UninstallRoot, UninstallKey) then begin
    if not RegQueryStringValue(UninstallRoot, UninstallKey, 'InstallLocation', InstalledDirectory) or
       (CompareText(RemoveBackslashUnlessRoot(InstalledDirectory), ExpandConstant('{app}')) <> 0) then begin
      Result := 'Existing installation identity/path is ambiguous. Contact support; no data will be adopted.';
      Exit;
    end;
    if not RegQueryStringValue(UninstallRoot, UninstallKey, 'DisplayVersion', InstalledVersion) or
       not StrToVersion(InstalledVersion, OldVersion) or not StrToVersion('{#AppVersion}', NewVersion) then begin
      Result := 'The installed version cannot be verified. Contact support.';
      Exit;
    end;
    if ComparePackedVersion(OldVersion, NewVersion) > 0 then begin
      Result := 'A newer application is installed. Downgrade is blocked; databases are never downgraded.';
      Exit;
    end;
  end else if FileExists(ExpandConstant('{app}\TandisInvoice.App.exe')) then begin
    Result := 'Unregistered application files already exist. Contact support; Setup will not adopt them.';
    Exit;
  end;
  Result := RunningError();
end;

function InitializeUninstall(): Boolean;
var Problem: String;
begin
  Problem := LocationError();
  if Problem = '' then Problem := RunningError();
  Result := Problem = '';
  if not Result then SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
end;
