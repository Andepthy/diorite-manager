[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [string]$WinAppPath = 'winapp'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$projectPath = Join-Path $repoRoot 'src\DioriteManager.App\DioriteManager.App.csproj'
$manifestPath = Join-Path $repoRoot 'src\DioriteManager.App\Package.appxmanifest'
$settingsPath = Join-Path $repoRoot 'src\DioriteManager.App\ViewModels\SettingsViewModel.cs'
$notesPath = Join-Path $repoRoot "release-notes\$Version.md"

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must contain exactly three numeric parts: $Version"
}

[xml]$project = Get-Content -LiteralPath $projectPath -Raw
$declaredVersion = @($project.Project.PropertyGroup.Version | Where-Object { $_ }) | Select-Object -First 1
if ($declaredVersion -ne $Version) {
    throw "csproj Version '$declaredVersion' does not match release '$Version'."
}

[xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw
$manifestVersion = [string]$manifest.Package.Identity.Version
if ($manifestVersion -ne "$Version.0") {
    throw "Package.appxmanifest Version '$manifestVersion' must be '$Version.0' (Windows requires four numeric parts)."
}

$settingsText = Get-Content -LiteralPath $settingsPath -Raw
if ($settingsText -notmatch [regex]::Escape("Diorite Manager $Version")) {
    throw "SettingsViewModel AboutVersionText does not contain 'Diorite Manager $Version'."
}

if (-not (Test-Path -LiteralPath $notesPath -PathType Leaf)) {
    throw "Release notes were not found at $notesPath"
}

if ([string]::IsNullOrWhiteSpace($env:MSIX_CERTIFICATE_BASE64)) {
    throw 'MSIX_CERTIFICATE_BASE64 secret is missing.'
}
if ([string]::IsNullOrEmpty($env:MSIX_CERTIFICATE_PASSWORD)) {
    throw 'MSIX_CERTIFICATE_PASSWORD secret is missing.'
}

$resolvedWinApp = (Get-Command $WinAppPath -ErrorAction Stop).Source
$certificatePassword = $env:MSIX_CERTIFICATE_PASSWORD
$temporaryCertificate = Join-Path ([IO.Path]::GetTempPath()) "diorite-release-$([guid]::NewGuid().ToString('N')).pfx"

function Set-TemplateText {
    param(
        [Parameter(Mandatory)][string]$TemplatePath,
        [Parameter(Mandatory)][string]$DestinationPath,
        [Parameter(Mandatory)][hashtable]$Tokens,
        [switch]$Ascii
    )

    $text = Get-Content -LiteralPath $TemplatePath -Raw
    foreach ($entry in $Tokens.GetEnumerator()) {
        $text = $text.Replace([string]$entry.Key, [string]$entry.Value)
    }

    if ($Ascii) {
        $text = $text -replace "`r?`n", "`r`n"
        [IO.File]::WriteAllText($DestinationPath, $text, [Text.Encoding]::ASCII)
    }
    else {
        [IO.File]::WriteAllText($DestinationPath, $text, [Text.UTF8Encoding]::new($false))
    }
}

try {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $output = (Resolve-Path $OutputDirectory).Path
    $staging = Join-Path $output 'bundle'
    $bundleName = "DioriteManager-$Version-windows.msixbundle"
    $bundlePath = Join-Path $output $bundleName
    $zipName = "DioriteManager-$Version-windows.zip"
    $zipPath = Join-Path $output $zipName
    $certificateName = 'DioriteManager-Preview-Test.cer'
    $certificatePath = Join-Path $output $certificateName

    [IO.File]::WriteAllBytes(
        $temporaryCertificate,
        [Convert]::FromBase64String($env:MSIX_CERTIFICATE_BASE64.Trim()))
    $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
        $temporaryCertificate,
        $certificatePassword)
    try {
        $publisher = [string]$manifest.Package.Identity.Publisher
        if ($certificate.Subject -ne $publisher) {
            throw "Signing certificate subject '$($certificate.Subject)' does not match manifest publisher '$publisher'."
        }

        $thumbprint = $certificate.Thumbprint
        [IO.File]::WriteAllBytes(
            $certificatePath,
            $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    finally {
        $certificate.Dispose()
    }

    Write-Host "Packaging Diorite Manager $Version (x64, x86, arm64)..."
    & $resolvedWinApp package $projectPath `
        -c Release `
        --arch x64 `
        --arch x86 `
        --arch arm64 `
        --self-contained `
        -p:SelfContained=true `
        -p:PublishTrimmed=false `
        --cert $temporaryCertificate `
        --cert-password $certificatePassword `
        --output $bundlePath
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $bundlePath -PathType Leaf)) {
        throw "WinApp packaging failed with exit code $LASTEXITCODE."
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($bundlePath)
    try {
        $entryNames = @($archive.Entries | ForEach-Object { $_.FullName })
    }
    finally {
        $archive.Dispose()
    }

    foreach ($architecture in 'x64', 'x86', 'arm64') {
        $expectedEntry = "DioriteManager.App_${manifestVersion}_$architecture.msix"
        if ($entryNames -notcontains $expectedEntry) {
            throw "The signed bundle does not contain the expected $architecture package: $expectedEntry"
        }
    }

    $bundleHash = (Get-FileHash -LiteralPath $bundlePath -Algorithm SHA256).Hash
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
    New-Item -ItemType Directory -Path $staging -Force | Out-Null

    Copy-Item -LiteralPath $bundlePath -Destination (Join-Path $staging $bundleName)
    Copy-Item -LiteralPath $certificatePath -Destination (Join-Path $staging $certificateName)
    $tokens = @{
        '__VERSION__' = $Version
        '__PACKAGE_NAME__' = $bundleName
        '__SHA256__' = $bundleHash
        '__THUMBPRINT__' = $thumbprint
    }
    $templates = Join-Path $PSScriptRoot 'templates'
    Set-TemplateText -TemplatePath (Join-Path $templates 'Install.ps1') -DestinationPath (Join-Path $staging 'Install.ps1') -Tokens $tokens -Ascii
    Set-TemplateText -TemplatePath (Join-Path $templates 'Install.cmd') -DestinationPath (Join-Path $staging 'Install.cmd') -Tokens $tokens -Ascii
    Set-TemplateText -TemplatePath (Join-Path $templates 'README-INSTALL.md') -DestinationPath (Join-Path $staging 'README-INSTALL.md') -Tokens $tokens

    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zipPath -CompressionLevel Optimal
    if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        throw "Installer archive was not created: $zipPath"
    }

    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    $summary = @(
        "Bundle: $bundleName"
        "Bundle SHA256: $bundleHash"
        "Zip: $zipName"
        "Zip SHA256: $zipHash"
        "Certificate: $certificateName"
        "Certificate thumbprint: $thumbprint"
    )
    $summary | ForEach-Object { Write-Host $_ }
    if ($env:GITHUB_OUTPUT) {
        @(
            "bundle_name=$bundleName"
            "bundle_sha256=$bundleHash"
            "zip_name=$zipName"
            "zip_sha256=$zipHash"
            "certificate_name=$certificateName"
        ) | Add-Content -LiteralPath $env:GITHUB_OUTPUT
    }
}
finally {
    if (Test-Path -LiteralPath $temporaryCertificate) {
        Remove-Item -LiteralPath $temporaryCertificate -Force -ErrorAction SilentlyContinue
    }
}
