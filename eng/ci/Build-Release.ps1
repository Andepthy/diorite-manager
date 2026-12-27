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
if ($settingsText -notmatch [regex]::Escape('Diorite Manager {FormatVersion()}')) {
    throw "SettingsViewModel AboutVersionText must render 'Diorite Manager {FormatVersion()}' from the assembly version."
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

try {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $output = (Resolve-Path $OutputDirectory).Path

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
        $certificateName = 'DioriteManager-Preview-Test.cer'
        $certificatePath = Join-Path $output $certificateName
        [IO.File]::WriteAllBytes(
            $certificatePath,
            $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    finally {
        $certificate.Dispose()
    }

    $summary = [Collections.Generic.List[string]]::new()
    $summary.Add("Certificate: $certificateName")
    $summary.Add("Certificate thumbprint: $thumbprint")

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $architectures = @('x64', 'x86', 'arm64')
    foreach ($architecture in $architectures) {
        Write-Host "Packaging Diorite Manager $Version ($architecture)..."
        $packageName = "DioriteManager-$Version-$architecture.msix"
        $packagePath = Join-Path $output $packageName
        if (Test-Path -LiteralPath $packagePath) {
            Remove-Item -LiteralPath $packagePath -Force
        }

        & $resolvedWinApp package $projectPath `
            -c Release `
            --arch $architecture `
            --self-contained `
            -p:SelfContained=true `
            -p:PublishTrimmed=false `
            --cert $temporaryCertificate `
            --cert-password $certificatePassword `
            --output $packagePath
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
            throw "WinApp packaging failed for $architecture with exit code $LASTEXITCODE."
        }

        $packageArchive = [IO.Compression.ZipFile]::OpenRead($packagePath)
        try {
            $packageEntries = @($packageArchive.Entries | ForEach-Object { $_.FullName })
        }
        finally {
            $packageArchive.Dispose()
        }
        if ($packageEntries -notcontains 'AppxManifest.xml') {
            throw "The signed $architecture package does not contain AppxManifest.xml."
        }

        $packageHash = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
        $summary.Add("Package ($architecture): $packageName")
        $summary.Add("Package ($architecture) SHA256: $packageHash")
        if ($env:GITHUB_OUTPUT) {
            "package_$architecture=$packageName" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
            "package_${architecture}_sha256=$packageHash" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        }
    }

    if ($env:GITHUB_OUTPUT) {
        "certificate=$certificateName" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        "certificate_thumbprint=$thumbprint" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
    }

    $summary | ForEach-Object { Write-Host $_ }
}
finally {
    if (Test-Path -LiteralPath $temporaryCertificate) {
        Remove-Item -LiteralPath $temporaryCertificate -Force -ErrorAction SilentlyContinue
    }
}
