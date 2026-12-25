#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$expectedThumbprint = '__THUMBPRINT__'
$expectedSha256 = '__SHA256__'
$packageName = '__PACKAGE_NAME__'
$certificateName = 'DioriteManager-Preview-Test.cer'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Administrator rights are required.' -ForegroundColor Yellow
    Write-Host 'Right-click Install.cmd, choose "Run as administrator", then try again.'
    exit 1
}

$certificatePath = Join-Path $PSScriptRoot $certificateName
$packagePath = Join-Path $PSScriptRoot $packageName

if (-not (Test-Path -LiteralPath $certificatePath -PathType Leaf)) {
    throw "Certificate file not found: $certificatePath"
}
if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
    throw "Package file not found: $packagePath"
}

$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($certificatePath)
if ($certificate.Thumbprint -ne $expectedThumbprint) {
    throw 'The certificate thumbprint does not match this release.'
}

$actualHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
if ($actualHash -ne $expectedSha256) {
    throw 'The package SHA-256 does not match this release.'
}

$storePath = "Cert:\LocalMachine\TrustedPeople\$expectedThumbprint"
if (Test-Path -LiteralPath $storePath) {
    Write-Host 'The Diorite Manager test certificate is already trusted.'
}
else {
    Write-Host 'Trusting the Diorite Manager test certificate (LocalMachine\TrustedPeople)...'
    Import-Certificate -FilePath $certificatePath -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
}

Write-Host 'Installing Diorite Manager...'
Add-AppxPackage -Path $packagePath
Write-Host ''
Write-Host 'Diorite Manager was installed successfully. Launch it from the Start menu.' -ForegroundColor Green
