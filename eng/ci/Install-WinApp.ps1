[CmdletBinding()]
param(
    [string]$Version = '0.9.0'
)

$ErrorActionPreference = 'Stop'
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$toolDirectory = Join-Path $tempRoot "winapp-$Version"
$downloadPath = Join-Path $tempRoot "winapp-$Version.zip"
$packageUrl = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools.winapp/$Version/microsoft.windows.sdk.buildtools.winapp.$Version.nupkg"

Write-Host "Downloading WinApp CLI $Version..."
Invoke-WebRequest -Uri $packageUrl -OutFile $downloadPath

if (Test-Path -LiteralPath $toolDirectory) {
    Remove-Item -LiteralPath $toolDirectory -Recurse -Force
}

Expand-Archive -LiteralPath $downloadPath -DestinationPath $toolDirectory
$executable = Join-Path $toolDirectory 'tools\win-x64\winapp.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
    throw "WinApp CLI executable was not found at $executable"
}

$reportedOutput = (& $executable --version 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0 -or $reportedOutput -notmatch "Version\s+$([regex]::Escape($Version))\b") {
    throw "WinApp CLI $Version did not report the expected version. Output: $reportedOutput"
}

if ($env:GITHUB_PATH) {
    Add-Content -LiteralPath $env:GITHUB_PATH -Value (Split-Path -Parent $executable)
}

Write-Host "WinApp CLI $Version is ready at $executable"
