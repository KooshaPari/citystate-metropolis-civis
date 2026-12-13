param(
    [string]$ModFolder = "$env:USERPROFILE\AppData\LocalLow\Andy Sztark\Citystate Metropolis\Mods\civis.metropolis",
    [string]$GameExe = "C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis\Citystate Metropolis.exe",
    [string]$StatusFile = ""
)

$ErrorActionPreference = "Stop"

$reportPath = Join-Path $ModFolder "build-report.json"
if (Test-Path $reportPath) {
    Remove-Item -Force $reportPath
}

$p = Start-Process -FilePath $GameExe -ArgumentList '-modcheck', ('"' + $ModFolder + '"') -Wait -PassThru
$code = $p.ExitCode

if (-not [string]::IsNullOrWhiteSpace($StatusFile)) {
    $parent = Split-Path -Parent $StatusFile
    if (-not (Test-Path $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    Set-Content -Path $StatusFile -Value "EXIT_CODE=$code" -Encoding ASCII
}

Write-Host "MODCHECK_EXIT_CODE=$code"
exit $code
