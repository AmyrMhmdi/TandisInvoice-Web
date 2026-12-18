# Windows Credential Manager only. No password text in files, arguments or output.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TandisSandboxVault {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    public struct Credential {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias, UserName;
    }
    [DllImport("advapi32.dll", EntryPoint="CredReadW", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern bool Read(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", EntryPoint="CredWriteW", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern bool Write(ref Credential credential, uint flags);
    [DllImport("advapi32.dll")] public static extern void CredFree(IntPtr credential);
}
'@

function Save-SandboxRunnerCredential([Security.SecureString]$Password) {
    $target='TandisInvoice/SandboxDraftRunner/'+[Environment]::MachineName
    $existing=[IntPtr]::Zero
    if([TandisSandboxVault]::Read($target,1,0,[ref]$existing)) {
        [TandisSandboxVault]::CredFree($existing)
        throw 'Sandbox credential already exists; no overwrite allowed.'
    }
    $errorCode=[Runtime.InteropServices.Marshal]::GetLastWin32Error()
    if($errorCode -ne 1168){throw [ComponentModel.Win32Exception]::new($errorCode)}
    $pointer=[Runtime.InteropServices.Marshal]::SecureStringToCoTaskMemUnicode($Password)
    try {
        $value=New-Object TandisSandboxVault+Credential
        $value.Type=1
        $value.TargetName=$target
        $value.UserName=Get-InstallationRunnerIdentity
        $value.Comment='Dedicated local SQL sandbox runner; do not export.'
        $value.CredentialBlob=$pointer
        $value.CredentialBlobSize=$Password.Length*2
        $value.Persist=2
        if(-not [TandisSandboxVault]::Write([ref]$value,0)) {
            throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
        }
    } finally {[Runtime.InteropServices.Marshal]::ZeroFreeCoTaskMemUnicode($pointer)}
}

function Get-SandboxRunnerCredential {
    $pointer=[IntPtr]::Zero
    $target='TandisInvoice/SandboxDraftRunner/'+[Environment]::MachineName
    if(-not [TandisSandboxVault]::Read($target,1,0,[ref]$pointer)) {
        throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    $secret=New-Object Security.SecureString
    try {
        $value=[Runtime.InteropServices.Marshal]::PtrToStructure($pointer,[type][TandisSandboxVault+Credential])
        for($i=0;$i -lt $value.CredentialBlobSize;$i+=2) {
            $secret.AppendChar([char][Runtime.InteropServices.Marshal]::ReadInt16($value.CredentialBlob,$i))
        }
        $secret.MakeReadOnly()
        return [Management.Automation.PSCredential]::new($value.UserName,$secret)
    } finally {
        if($null -ne $value) {
            for($i=0;$i -lt $value.CredentialBlobSize;$i++){[Runtime.InteropServices.Marshal]::WriteByte($value.CredentialBlob,$i,0)}
        }
        [TandisSandboxVault]::CredFree($pointer)
    }
}
