# Offline only: pure profile resolver, no accounts, ACL changes, registry or launcher.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\..\tools\TandisInvoice.LocalHost\InstallationProfile.ps1')
function Check($condition){if(!$condition){throw 'Installation profile regression.'}}
function Reject([scriptblock]$action){$failed=$false;try{& $action}catch{$failed=$true};Check $failed}
$p=Resolve-InstallationProfile @{} 'AMYR'
Check ($p.OperatorIdentity -ceq 'AMYR\Amyr' -and $p.ProofRoot -ceq 'C:\ProgramData\TandisInvoice-SandboxProofs' -and $p.SqlServiceIdentity -ceq 'NT Service\MSSQL$TANDIS_TEST')
$p=Resolve-InstallationProfile @{ExpectedMachine='VM01';OperatorIdentity='VM01\Operator';ProofRoot='E:\Private\Proofs';ChannelRoot='E:\Private\Channel'} 'VM01'
Check ($p.ExpectedMachine -ceq 'VM01' -and $p.ProofRoot -ceq 'E:\Private\Proofs')
Reject {Resolve-InstallationProfile @{} 'VM01'}
Reject {Resolve-InstallationProfile @{OperatorIdentity='AMYR\TandisSandboxRunner'} 'AMYR'}
Reject {Resolve-InstallationProfile @{ProofRoot='\\server\share'} 'AMYR'}
Reject {Resolve-InstallationProfile @{ProofRoot='C:\'} 'AMYR'}
Reject {Resolve-InstallationProfile @{ProofRoot='C:\Private';ChannelRoot='C:\Private\Channel'} 'AMYR'}
Reject {Resolve-InstallationProfile @{SqlInstance='OTHER'} 'AMYR'}
'PASS: preserved defaults, explicit VM identity, separate local stores and rejected unsafe inputs.'
