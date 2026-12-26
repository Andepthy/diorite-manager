#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$expectedThumbprint = '__THUMBPRINT__'
$expectedSha256 = '__SHA256__'
$packageName = '__PACKAGE_NAME__'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Administrator rights are required.' -ForegroundColor Yellow
    Write-Host 'Right-click Install.cmd, choose "Run as administrator", then try again.'
    exit 1
}

$packagePath = Join-Path $PSScriptRoot $packageName

if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
    throw "Package file not found: $packagePath"
}

$actualHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
if ($actualHash -ne $expectedSha256) {
    throw 'The package SHA-256 does not match this release.'
}

$storePath = "Cert:\LocalMachine\TrustedPeople\$expectedThumbprint"
if (-not (Test-Path -LiteralPath $storePath)) {
    throw 'The Diorite Manager test certificate is not trusted. Download and extract the separate certificate installer, then run Install-Certificate.cmd as administrator once before installing this package.'
}

Write-Host 'Installing Diorite Manager __ARCHITECTURE__...'
Add-AppxPackage -Path $packagePath
Write-Host ''
Write-Host 'Diorite Manager was installed successfully. Launch it from the Start menu.' -ForegroundColor Green
