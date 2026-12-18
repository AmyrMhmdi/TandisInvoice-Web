# Installer-only provisioning; no certificate creation, authentication changes or SQL access.
function New-SecureLanProfile([string]$Hostname,[string]$Address,[int]$Port,[string]$Thumbprint,[string[]]$Clients,[string]$FirewallProfile,[switch]$InternalOnlyConfirmed){
 $uri=$null
 if($Hostname -cnotmatch '^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+$' -or $Port -lt 1024 -or $Port -gt 65535 -or $Port -eq 5190){throw 'Explicit lowercase DNS hostname and separate HTTPS port required.'}
 $ip=$null
 if(![Net.IPAddress]::TryParse($Address,[ref]$ip) -or $ip.AddressFamily -ne 'InterNetwork'){throw 'Explicit IPv4 address required.'}
 $b=$ip.GetAddressBytes()
 if(!($b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168))){throw 'Private LAN IPv4 required.'}
 if($Thumbprint -cnotmatch '^[A-Fa-f0-9]{40}$' -or !$InternalOnlyConfirmed){throw 'Existing certificate and explicit internal-only reachability confirmation required.'}
 return @{Enabled=$true;Prefix="https://${Hostname}:$Port/";Address=$Address;Port=$Port;Thumbprint=$Thumbprint.ToUpperInvariant();InternalOnlyConfirmed=$true;FirewallManaged=$false}
}
function Assert-SecureLanServerEku([Security.Cryptography.X509Certificates.X509Certificate2]$Certificate){
 $extensions=@($Certificate.Extensions|Where-Object {$_.Oid.Value -ceq '2.5.29.37'})
 if($extensions.Count -ne 1){throw 'Server Authentication EKU required.'}
 $eku=[Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($extensions[0],$extensions[0].Critical)
 if('1.3.6.1.5.5.7.3.1' -notin @($eku.EnhancedKeyUsages|ForEach-Object {$_.Value})){throw 'Server Authentication EKU required.'}
}
function Assert-SecureLanCertificate($Profile){
 $cert=Get-Item -LiteralPath ('Cert:\LocalMachine\My\'+$Profile.Thumbprint)
 if(!$cert.HasPrivateKey -or $cert.NotBefore.ToUniversalTime() -gt [DateTime]::UtcNow -or $cert.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow){throw 'Valid existing machine certificate/private key required.'}
 $uri=[uri]$Profile.Prefix
 if(!$cert.MatchesHostname($uri.DnsSafeHost,$false,$false)){throw 'Certificate SAN must explicitly match hostname; wildcard/CN fallback refused.'}
 Assert-SecureLanServerEku $cert
 $chain=[Security.Cryptography.X509Certificates.X509Chain]::new()
 try{$chain.ChainPolicy.RevocationMode='Online';$chain.ChainPolicy.UrlRetrievalTimeout=[TimeSpan]::FromSeconds(15);if(!$chain.Build($cert)){throw 'Certificate chain/trust/revocation verification failed.'}}finally{$chain.Dispose()}
 if(!(Get-NetIPAddress -AddressFamily IPv4 -IPAddress $Profile.Address -ErrorAction SilentlyContinue)){throw 'Configured LAN IP is not assigned locally.'}
}
function Install-SecureLan($Profile,[string]$Runner){
 . (Join-Path $PSScriptRoot 'OptionalResources.ps1')
 Assert-SecureLanCertificate $Profile
 # netsh add refuses existing reservations/bindings; never delete or replace another owner.
 Invoke-OptionalCreate 'LanUrl' 'Url' $Profile.Prefix {
  & netsh.exe http add urlacl "url=$($Profile.Prefix)" "user=$Runner" listen=yes delegate=no
  if($LASTEXITCODE){throw 'HTTPS URL reservation failed.'}
 }
 Invoke-OptionalCreate 'LanTls' 'Tls' "$($Profile.Address):$($Profile.Port)" {
  & netsh.exe http add sslcert "ipport=$($Profile.Address):$($Profile.Port)" "certhash=$($Profile.Thumbprint)" 'appid={91129DBB-63D5-486F-91F6-C612E7217231}' certstorename=MY
  if($LASTEXITCODE){throw 'HTTPS certificate binding failed.'}
 }
}
