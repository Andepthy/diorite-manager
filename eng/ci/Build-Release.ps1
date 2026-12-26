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

function New-InstallerZip {
    param(
        [Parameter(Mandatory)][string]$StagingDirectory,
        [Parameter(Mandatory)][string]$ZipPath
    )

    if (Test-Path -LiteralPath $ZipPath) {
        Remove-Item -LiteralPath $ZipPath -Force
    }

    Compress-Archive -Path (Join-Path $StagingDirectory '*') -DestinationPath $ZipPath -CompressionLevel Optimal
    if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) {
        throw "Installer archive was not created: $ZipPath"
    }
}

try {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $output = (Resolve-Path $OutputDirectory).Path
    $work = Join-Path $output 'build'
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
    New-Item -ItemType Directory -Path $work -Force | Out-Null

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
        $certificateStaging = Join-Path $work 'certificate'
        New-Item -ItemType Directory -Path $certificateStaging -Force | Out-Null
        $certificateFileName = 'DioriteManager-Preview-Test.cer'
        $certificatePath = Join-Path $certificateStaging $certificateFileName
        [IO.File]::WriteAllBytes(
            $certificatePath,
            $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    }
    finally {
        $certificate.Dispose()
    }

    $templates = Join-Path $PSScriptRoot 'templates'
    $certificateTokens = @{
        '__VERSION__' = $Version
        '__THUMBPRINT__' = $thumbprint
    }
    Set-TemplateText -TemplatePath (Join-Path $templates 'Install-Certificate.ps1') -DestinationPath (Join-Path $certificateStaging 'Install-Certificate.ps1') -Tokens $certificateTokens -Ascii
    Set-TemplateText -TemplatePath (Join-Path $templates 'Install-Certificate.cmd') -DestinationPath (Join-Path $certificateStaging 'Install-Certificate.cmd') -Tokens $certificateTokens -Ascii
    Set-TemplateText -TemplatePath (Join-Path $templates 'README-CERTIFICATE.md') -DestinationPath (Join-Path $certificateStaging 'README-CERTIFICATE.md') -Tokens $certificateTokens

    $certificateZipName = "DioriteManager-Certificate-$Version.zip"
    $certificateZipPath = Join-Path $output $certificateZipName
    New-InstallerZip -StagingDirectory $certificateStaging -ZipPath $certificateZipPath
    $certificateZipHash = (Get-FileHash -LiteralPath $certificateZipPath -Algorithm SHA256).Hash

    $summary = [Collections.Generic.List[string]]::new()
    $summary.Add("Certificate installer: $certificateZipName")
    $summary.Add("Certificate installer SHA256: $certificateZipHash")
    $summary.Add("Certificate thumbprint: $thumbprint")

    $architectures = @('x64', 'x86', 'arm64')
    foreach ($architecture in $architectures) {
        Write-Host "Packaging Diorite Manager $Version ($architecture)..."
        $packageDirectory = Join-Path $work "package-$architecture"
        New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
        $packageName = "DioriteManager-$Version-$architecture.msix"
        $packagePath = Join-Path $packageDirectory $packageName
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

        Add-Type -AssemblyName System.IO.Compression.FileSystem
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
        $staging = Join-Path $work "install-$architecture"
        New-Item -ItemType Directory -Path $staging -Force | Out-Null
        Copy-Item -LiteralPath $packagePath -Destination (Join-Path $staging $packageName)
        $tokens = @{
            '__VERSION__' = $Version
            '__ARCHITECTURE__' = $architecture
            '__PACKAGE_NAME__' = $packageName
            '__SHA256__' = $packageHash
            '__THUMBPRINT__' = $thumbprint
        }
        Set-TemplateText -TemplatePath (Join-Path $templates 'Install.ps1') -DestinationPath (Join-Path $staging 'Install.ps1') -Tokens $tokens -Ascii
        Set-TemplateText -TemplatePath (Join-Path $templates 'Install.cmd') -DestinationPath (Join-Path $staging 'Install.cmd') -Tokens $tokens -Ascii
        Set-TemplateText -TemplatePath (Join-Path $templates 'README-INSTALL.md') -DestinationPath (Join-Path $staging 'README-INSTALL.md') -Tokens $tokens

        $zipName = "DioriteManager-$Version-windows-$architecture.zip"
        $zipPath = Join-Path $output $zipName
        New-InstallerZip -StagingDirectory $staging -ZipPath $zipPath
        $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
        $summary.Add("Package ($architecture): $packageName")
        $summary.Add("Package ($architecture) SHA256: $packageHash")
        $summary.Add("Installer ($architecture): $zipName")
        $summary.Add("Installer ($architecture) SHA256: $zipHash")
        if ($env:GITHUB_OUTPUT) {
            "installer_$architecture=$zipName" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
            "installer_${architecture}_sha256=$zipHash" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        }
    }

    if ($env:GITHUB_OUTPUT) {
        "certificate_installer=$certificateZipName" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        "certificate_installer_sha256=$certificateZipHash" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
        "certificate_thumbprint=$thumbprint" | Add-Content -LiteralPath $env:GITHUB_OUTPUT
    }

    $summary | ForEach-Object { Write-Host $_ }
}
finally {
    if (Test-Path -LiteralPath $temporaryCertificate) {
        Remove-Item -LiteralPath $temporaryCertificate -Force -ErrorAction SilentlyContinue
    }
}
