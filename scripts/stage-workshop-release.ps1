<#
.SYNOPSIS
    Stages a clean Steam Workshop / GitHub release folder and ZIP archive for Civis Metropolis.

.DESCRIPTION
    Assembles Civis.Metropolis.Mod.dll, lib/*.dll (Wsii.Civis.Core.dll + Civis.Metropolis.CoreAdapter.dll),
    mod.json, preview.png, Loc/English.json, data/packs/, assets/, Source/*.csmpkg (when present),
    and LICENSE-EVIDENCE.md into a release folder and optional .zip archive while enforcing a strict
    zero-forbidden-game-DLL guard and emitting a SHA-256 release-manifest.json.
#>
param(
    [string]$Configuration = "Release",
    [string]$Version = "0.6.0",
    [string]$OutputRoot = "",
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis",
    [string]$WsiiCoreDll = "",
    [switch]$SkipBuild,
    [switch]$NoZip
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "dist\workshop-v$Version"
}

$commitSha = "dev-local"
try {
    $gitOut = & git -C $repoRoot rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($gitOut)) {
        $commitSha = $gitOut.Trim()
    }
} catch {
    $commitSha = "dev-local"
}

if (-not $SkipBuild) {
    Write-Host "[stage-workshop-release] Building Civis.Metropolis.Mod ($Configuration, commit=$commitSha)..."
    $modProj = Join-Path $repoRoot "src\Civis.Metropolis.Mod\Civis.Metropolis.Mod.csproj"
    $buildArgs = @(
        "build", $modProj,
        "-c", $Configuration,
        "-p:CivisModCommitSha=$commitSha",
        "-p:GameDir=$GameDir"
    )
    if (-not [string]::IsNullOrWhiteSpace($WsiiCoreDll)) {
        $buildArgs += "-p:WsiiCoreDll=$WsiiCoreDll"
    }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE."
    }
}

$modOutDir = Join-Path $repoRoot "src\Civis.Metropolis.Mod\bin\$Configuration\netstandard2.1"
$adapterOutDir = Join-Path $repoRoot "src\Civis.Metropolis.CoreAdapter\bin\$Configuration\netstandard2.1"

$modDll = Join-Path $modOutDir "Civis.Metropolis.Mod.dll"
$adapterDll = Join-Path $adapterOutDir "Civis.Metropolis.CoreAdapter.dll"
$coreDllCandidates = @(
    $WsiiCoreDll,
    (Join-Path $adapterOutDir "Wsii.Civis.Core.dll"),
    (Join-Path $repoRoot "..\wsii-netstandard21-wt\src\Wsii.Civis.Core\bin\$Configuration\netstandard2.1\Wsii.Civis.Core.dll"),
    "C:\Users\koosh\CodeProjects\wsii-netstandard21-wt\src\Wsii.Civis.Core\bin\$Configuration\netstandard2.1\Wsii.Civis.Core.dll"
)
$coreDll = $coreDllCandidates | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path $_) } | Select-Object -First 1

$modJson = Join-Path $repoRoot "src\Civis.Metropolis.Mod\mod.json"
$previewPng = Join-Path $repoRoot "src\Civis.Metropolis.Mod\preview.png"
$locEnJson = Join-Path $repoRoot "src\Civis.Metropolis.Mod\Loc\English.json"
$dataPacksDir = Join-Path $repoRoot "data\packs"
$assetsDir = Join-Path $repoRoot "assets"
$sourceDir = Join-Path $repoRoot "Source"
$licenseEvidence = Join-Path $repoRoot "LICENSE-EVIDENCE.md"

foreach ($required in @($modDll, $adapterDll, $coreDll, $modJson, $previewPng, $locEnJson, $dataPacksDir, $assetsDir, $licenseEvidence)) {
    if ([string]::IsNullOrWhiteSpace($required) -or -not (Test-Path $required)) {
        throw "Required release artifact missing: '$required'"
    }
}

$stageFolder = Join-Path $OutputRoot "civis.metropolis"
if (Test-Path $stageFolder) {
    Remove-Item -Recurse -Force $stageFolder
}

New-Item -ItemType Directory -Path $stageFolder -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageFolder "lib") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageFolder "Loc") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageFolder "data\packs") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageFolder "assets") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageFolder "Source") -Force | Out-Null

# 1. Core mod assembly, metadata, preview, localization, and license evidence
Copy-Item $modDll (Join-Path $stageFolder "Civis.Metropolis.Mod.dll") -Force
Copy-Item $modJson (Join-Path $stageFolder "mod.json") -Force
Copy-Item $previewPng (Join-Path $stageFolder "preview.png") -Force
Copy-Item $locEnJson (Join-Path $stageFolder "Loc\English.json") -Force
Copy-Item $licenseEvidence (Join-Path $stageFolder "LICENSE-EVIDENCE.md") -Force

# 2. Managed library dependencies (strictly allowlisted)
Copy-Item $coreDll (Join-Path $stageFolder "lib\Wsii.Civis.Core.dll") -Force
Copy-Item $adapterDll (Join-Path $stageFolder "lib\Civis.Metropolis.CoreAdapter.dll") -Force

# 3. Data packs and clean-room assets
Copy-Item (Join-Path $dataPacksDir "*") (Join-Path $stageFolder "data\packs") -Recurse -Force
Copy-Item (Join-Path $assetsDir "*") (Join-Path $stageFolder "assets") -Recurse -Force

# 4. Compiled CSMPKG packages (if built under Source/)
$csmpkgFiles = @()
if (Test-Path $sourceDir) {
    $csmpkgFiles = @(Get-ChildItem -Path $sourceDir -Filter "*.csmpkg" -File)
    foreach ($pkg in $csmpkgFiles) {
        Copy-Item $pkg.FullName (Join-Path $stageFolder "Source\$($pkg.Name)") -Force
    }
}
Write-Host "[stage-workshop-release] Staged $($csmpkgFiles.Count) .csmpkg package(s) from Source/."

# 5. Strict forbidden game/Unity DLL guard
$forbiddenNames = @(
    "Assembly-CSharp.dll",
    "Assembly-CSharp-firstpass.dll",
    "0Harmony.dll",
    "Newtonsoft.Json.dll",
    "MemoryPack.dll",
    "MemoryPack.Core.dll",
    "mscorlib.dll",
    "netstandard.dll"
)
$allowedDlls = @(
    "Civis.Metropolis.Mod.dll",
    "Wsii.Civis.Core.dll",
    "Civis.Metropolis.CoreAdapter.dll"
)

$stagedDlls = Get-ChildItem -Path $stageFolder -Recurse -Filter "*.dll" -File
foreach ($dll in $stagedDlls) {
    if (
        ($forbiddenNames -contains $dll.Name) -or
        ($dll.Name -like "UnityEngine*.dll") -or
        ($dll.Name -like "Unity.*.dll") -or
        ($dll.Name -like "System.*.dll") -or
        ($allowedDlls -notcontains $dll.Name)
    ) {
        Remove-Item -Recurse -Force $stageFolder
        throw "Forbidden or unexpected assembly detected in release staging: $($dll.FullName)"
    }
}

# 6. Emit SHA-256 release-manifest.json
$entries = @()
$allFiles = Get-ChildItem -Path $stageFolder -Recurse -File | Sort-Object FullName
foreach ($f in $allFiles) {
    $rel = $f.FullName.Substring($stageFolder.Length + 1).Replace("\", "/")
    $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $entries += [ordered]@{
        path   = $rel
        bytes  = $f.Length
        sha256 = $hash
    }
}

$manifest = [ordered]@{
    stagedUtc          = (Get-Date).ToUniversalTime().ToString("o")
    version            = $Version
    configuration      = $Configuration
    commitSha          = $commitSha
    pinnedWsiiCoreSha  = "0735aad18fa72212e6a0f4093c4cbd48eb1c0d59"
    fileCount          = $entries.Count
    csmpkgCount        = $csmpkgFiles.Count
    files              = $entries
}
$manifestJson = $manifest | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText(
    (Join-Path $stageFolder "release-manifest.json"),
    $manifestJson,
    [System.Text.UTF8Encoding]::new($false)
)

Write-Host "[stage-workshop-release] Staged $($entries.Count) files into '$stageFolder' with 0 forbidden DLLs."

if (-not $NoZip) {
    $zipPath = Join-Path $OutputRoot "civis-metropolis-v$Version-$commitSha.zip"
    if (Test-Path $zipPath) {
        Remove-Item -Force $zipPath
    }
    Compress-Archive -Path $stageFolder -DestinationPath $zipPath -CompressionLevel Optimal
    $zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "[stage-workshop-release] Archive created: $zipPath"
    Write-Host "[stage-workshop-release] Archive SHA-256: $zipHash"
}
