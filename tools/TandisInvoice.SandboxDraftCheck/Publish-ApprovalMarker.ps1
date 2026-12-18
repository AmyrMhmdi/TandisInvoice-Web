function Publish-ApprovalMarker {
    param([Parameter(Mandatory)][string]$Path,[Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$Token)
    $final=[IO.Path]::GetFullPath($Path);$directory=[IO.Path]::GetDirectoryName($final)
    if([IO.Path]::GetFileName($final) -cnotin @('Backup.allow','Restore.allow','CheckDb.allow','Receipt.allow')){throw 'Invalid approval marker name.'}
    if(![IO.Directory]::Exists($directory) -or ([IO.File]::GetAttributes($directory) -band [IO.FileAttributes]::ReparsePoint)){throw 'Approval directory unavailable or redirected.'}
    if([IO.File]::Exists($final)){throw 'Approval marker already exists; no overwrite.'}
    $temporary=Join-Path $directory ('.'+[IO.Path]::GetFileName($final)+'.'+[guid]::NewGuid().ToString('N')+'.tmp')
    $file=[IO.File]::Open($temporary,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$bytes=[Text.Encoding]::UTF8.GetBytes($Token);$file.Write($bytes,0,$bytes.Length);$file.Flush($true)}finally{$file.Dispose()}
    # Same-directory NTFS rename, after close. The final name is never visible while locked/partial.
    # No overwrite, retry or automatic removal of failed-publication evidence.
    [IO.File]::Move($temporary,$final,$false)
}
