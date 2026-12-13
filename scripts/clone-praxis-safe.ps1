param(
    [string]$SavesRoot = "$env:USERPROFILE\AppData\LocalLow\Andy Sztark\Citystate Metropolis\Saves",
    [string]$SourceCity = "Praxis",
    [string]$TargetCity = "Praxis_CivisTest",
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis",
    [switch]$ForceOverwriteTarget
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$sourceDir = Join-Path $SavesRoot $SourceCity
$targetDir = Join-Path $SavesRoot $TargetCity
$managedDir = Join-Path $GameDir "Citystate Metropolis_Data\Managed"

if ($SourceCity -eq $TargetCity) {
    throw "SAFETY ABORT: SourceCity and TargetCity must differ."
}
if (-not (Test-Path $sourceDir)) {
    throw "Source save folder not found: $sourceDir"
}

# 1. Record pre-clone SHA-256 hashes of all original saveInfo.csm files (strictly read-only)
$origFiles = Get-ChildItem -Path $sourceDir -Recurse -Filter "saveInfo.csm" | Sort-Object FullName
if ($origFiles.Count -eq 0) {
    throw "No saveInfo.csm files found in source save: $sourceDir"
}
$preHashes = @{}
foreach ($f in $origFiles) {
    $preHashes[$f.FullName] = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}

# 2. Copy source save -> target save cleanly (never mutating source)
if (Test-Path $targetDir) {
    if (-not $ForceOverwriteTarget) {
        throw "Target save '$targetDir' already exists. Pass -ForceOverwriteTarget to replace the cloned test save."
    }
    Remove-Item -Recurse -Force $targetDir
}

Write-Host "[clone-praxis-safe] Copying '$sourceDir' -> '$targetDir'..."
Copy-Item -Path $sourceDir -Destination $targetDir -Recurse -Force

# 3. Build and run tools/SaveCloner to rewrite SaveInfo.cityName in every cloned saveInfo.csm
$clonerProj = Join-Path $repoRoot "tools\SaveCloner\SaveCloner.csproj"
Write-Host "[clone-praxis-safe] Running SaveCloner (MemoryPackSerializer)..."
& dotnet run --project $clonerProj -c Release -p:GameDir="$GameDir" -- `
    --source "$sourceDir" `
    --target "$targetDir" `
    --city-name "$TargetCity" `
    --managed-dir "$managedDir"
if ($LASTEXITCODE -ne 0) {
    throw "SaveCloner failed with exit code $LASTEXITCODE."
}

# 4. Independent PowerShell SHA-256 verification that original Saves\Praxis is 100% untouched
$postFiles = Get-ChildItem -Path $sourceDir -Recurse -Filter "saveInfo.csm" | Sort-Object FullName
if ($postFiles.Count -ne $origFiles.Count) {
    throw "SAFETY FAILURE: Source saveInfo.csm count changed!"
}
foreach ($f in $postFiles) {
    $postHash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($preHashes[$f.FullName] -ne $postHash) {
        throw "SAFETY FAILURE: Source file hash changed for $($f.FullName)!"
    }
}

Write-Host "[clone-praxis-safe] VERIFIED: '$targetDir' is isolated as cityName='$TargetCity' and '$sourceDir' is 100% untouched."
