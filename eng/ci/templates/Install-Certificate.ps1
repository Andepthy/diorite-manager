#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$expectedThumbprint = '__THUMBPRINT__'
$certificateName = 'DioriteManager-Preview-Test.cer'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Administrator rights are required.' -ForegroundColor Yellow
    Write-Host 'Right-click Install-Certificate.cmd, choose "Run as administrator", then try again.'
    exit 1
}

$certificatePath = Join-Path $PSScriptRoot $certificateName
if (-not (Test-Path -LiteralPath $certificatePath -PathType Leaf)) {
    throw "Certificate file not found: $certificatePath"
}

$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($certificatePath)
if ($certificate.Thumbprint -ne $expectedThumbprint) {
    throw 'The certificate thumbprint does not match this release.'
}

$storePath = "Cert:\LocalMachine\TrustedPeople\$expectedThumbprint"
if (Test-Path -LiteralPath $storePath) {
    Write-Host 'The Diorite Manager test certificate is already trusted. No change was made.'
}
else {
    Write-Host 'Trusting the Diorite Manager test certificate (LocalMachine\TrustedPeople)...'
    Import-Certificate -FilePath $certificatePath -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    Write-Host 'Certificate trusted. This is only needed once per computer.' -ForegroundColor Green
}
