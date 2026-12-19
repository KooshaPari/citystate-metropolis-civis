param(
    [string]$Configuration = "Release",
    [string]$ModInstallRoot = "$env:USERPROFILE\AppData\LocalLow\Andy Sztark\Citystate Metropolis\Mods\civis.metropolis",
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis",
    [string]$WsiiCoreDll = "",
    [switch]$SkipBuild,
    [switch]$Rollback
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$backupRoot = Join-Path $repoRoot ".mod-backup"
$previousBackup = Join-Path $backupRoot "previous"

if ($Rollback) {
    if (-not (Test-Path $previousBackup)) {
        throw "No previous backup found at '$previousBackup'. Cannot roll back."
    }

    Write-Host "[deploy-mod] Rolling back '$ModInstallRoot' from '$previousBackup'..."
    if (Test-Path $ModInstallRoot) {
        Remove-Item -Recurse -Force $ModInstallRoot
    }
    New-Item -ItemType Directory -Path $ModInstallRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $previousBackup "*") -Destination $ModInstallRoot -Recurse -Force
    Write-Host "[deploy-mod] Rollback complete."
    exit 0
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
    Write-Host "[deploy-mod] Building Civis.Metropolis.Mod ($Configuration, commit=$commitSha)..."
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
    "C:\Users\koosh\CodeProjects\wsii-netstandard21-wt\src\Wsii.Civis.Core\bin\$Configuration\netstandard2.1\Wsii.Civis.Core.dll",
    (Join-Path $previousBackup "lib\Wsii.Civis.Core.dll"),
    (Join-Path $ModInstallRoot "lib\Wsii.Civis.Core.dll")
)
$coreDll = $coreDllCandidates | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path $_) } | Select-Object -First 1

$modJson = Join-Path $repoRoot "src\Civis.Metropolis.Mod\mod.json"
$previewPng = Join-Path $repoRoot "src\Civis.Metropolis.Mod\preview.png"
$packJson = Join-Path $repoRoot "data\packs\modern-default\pack.json"
$infraJson = Join-Path $repoRoot "data\packs\modern-default\infrastructure.json"
$structuresJson = Join-Path $repoRoot "data\packs\modern-default\structures-29.json"
$arsenalJson = Join-Path $repoRoot "data\packs\modern-default\arsenal-units.json"
$locEnJson = Join-Path $repoRoot "src\Civis.Metropolis.Mod\Loc\English.json"
$cleanRoomRoot = Join-Path $repoRoot "assets\civis-modern-props"
$cleanRoomEvidence = Join-Path $repoRoot "LICENSE-EVIDENCE.md"
$cleanRoomSource = Join-Path $repoRoot "Source"

foreach ($required in @($modDll, $adapterDll, $coreDll, $modJson, $previewPng, $packJson, $infraJson, $structuresJson, $arsenalJson, $locEnJson, $cleanRoomEvidence)) {
    if ([string]::IsNullOrWhiteSpace($required) -or -not (Test-Path $required)) {
        throw "Required deployment artifact missing: '$required'"
    }
}

$stageDir = Join-Path $backupRoot ("stage-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "lib") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "data\packs\modern-default") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "Loc") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "Source") -Force | Out-Null

try {
    Copy-Item $modDll (Join-Path $stageDir "Civis.Metropolis.Mod.dll") -Force
    Copy-Item $modJson (Join-Path $stageDir "mod.json") -Force
    Copy-Item $previewPng (Join-Path $stageDir "preview.png") -Force
    Copy-Item $coreDll (Join-Path $stageDir "lib\Wsii.Civis.Core.dll") -Force
    Copy-Item $adapterDll (Join-Path $stageDir "lib\Civis.Metropolis.CoreAdapter.dll") -Force
    Copy-Item $packJson (Join-Path $stageDir "data\packs\modern-default\pack.json") -Force
    Copy-Item $infraJson (Join-Path $stageDir "data\packs\modern-default\infrastructure.json") -Force
    Copy-Item $structuresJson (Join-Path $stageDir "data\packs\modern-default\structures-29.json") -Force
    Copy-Item $arsenalJson (Join-Path $stageDir "data\packs\modern-default\arsenal-units.json") -Force
    Copy-Item $locEnJson (Join-Path $stageDir "Loc\English.json") -Force
    New-Item -ItemType Directory -Path (Join-Path $stageDir "assets\models") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stageDir "assets\textures") -Force | Out-Null
    # Stage clean-room assets into both supported layouts. The runtime resolves
    # assets/civis-modern-props/{models,textures} first and falls back to assets/{models,textures};
    # copying both keeps existing installations unchanged and accepts either staged source layout.
    $assetSources = @(
        (Join-Path $repoRoot "assets\civis-modern-props"),
        (Join-Path $repoRoot "assets")
    )
    $assetLayouts = @(
        @{ Source = "models"; Destination = (Join-Path $stageDir "assets\models"); Pattern = "*.fbx" },
        @{ Source = "textures"; Destination = (Join-Path $stageDir "assets\textures"); Pattern = "*.png" }
    )
    foreach ($assetSource in $assetSources) {
        foreach ($layout in $assetLayouts) {
            $sourceDir = Join-Path $assetSource $layout.Source
            if (-not (Test-Path $sourceDir)) {
                continue
            }
            New-Item -ItemType Directory -Path $layout.Destination -Force | Out-Null
            $files = Get-ChildItem -Path $sourceDir -Filter $layout.Pattern -File
            if ($files.Count -gt 0) {
                Copy-Item -Path $files.FullName -Destination $layout.Destination -Force
            }
        }
    }
    # Also preserve the nested layout installed on disk for runtimes that prefer it.
    foreach ($assetSource in $assetSources) {
        foreach ($layout in $assetLayouts) {
            $sourceDir = Join-Path $assetSource $layout.Source
            if (-not (Test-Path $sourceDir)) {
                continue
            }
            $nestedDestination = Join-Path (Join-Path $stageDir "assets\civis-modern-props") $layout.Source
            New-Item -ItemType Directory -Path $nestedDestination -Force | Out-Null
            $files = Get-ChildItem -Path $sourceDir -Filter $layout.Pattern -File
            if ($files.Count -gt 0) {
                Copy-Item -Path $files.FullName -Destination $nestedDestination -Force
            }
        }
    }
    Copy-Item $cleanRoomEvidence (Join-Path $stageDir "LICENSE-EVIDENCE.md") -Force
    Copy-Item (Join-Path $cleanRoomSource "*.json") (Join-Path $stageDir "Source") -Force
    Copy-Item (Join-Path $cleanRoomSource "*.fbx") (Join-Path $stageDir "Source") -Force

    # Guard: ensure zero forbidden game/Unity DLLs were staged
    $forbidden = @("Assembly-CSharp.dll", "0Harmony.dll", "Newtonsoft.Json.dll", "MemoryPack.dll")
    $stagedDlls = Get-ChildItem -Path $stageDir -Recurse -Filter "*.dll"
    foreach ($dll in $stagedDlls) {
        if ($forbidden -contains $dll.Name -or $dll.Name -like "UnityEngine*.dll" -or $dll.Name -like "Unity.*.dll") {
            throw "Forbidden game/Unity assembly staged: $($dll.FullName)"
        }
    }

    # Build SHA-256 manifest
    $entries = @()
    $allFiles = Get-ChildItem -Path $stageDir -Recurse -File | Sort-Object FullName
    foreach ($f in $allFiles) {
        $rel = $f.FullName.Substring($stageDir.Length + 1).Replace("\", "/")
        $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $entries += [ordered]@{
            path = $rel
            bytes = $f.Length
            sha256 = $hash
        }
    }

    $manifest = [ordered]@{
        deployedUtc = (Get-Date).ToUniversalTime().ToString("o")
        configuration = $Configuration
        commitSha = $commitSha
        pinnedWsiiCoreSha = "0735aad18fa72212e6a0f4093c4cbd48eb1c0d59"
        targetFolder = $ModInstallRoot
        files = $entries
    }
    $manifestJson = $manifest | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText((Join-Path $stageDir "deploy-manifest.json"), $manifestJson, [System.Text.UTF8Encoding]::new($false))

    # Backup any prior live installation outside Mods\
    if (Test-Path $ModInstallRoot) {
        if (Test-Path $previousBackup) {
            Remove-Item -Recurse -Force $previousBackup
        }
        New-Item -ItemType Directory -Path $previousBackup -Force | Out-Null
        Copy-Item -Path (Join-Path $ModInstallRoot "*") -Destination $previousBackup -Recurse -Force
        Write-Host "[deploy-mod] Prior install backed up to '$previousBackup'."
    }

    # Transactional replace into ModInstallRoot
    $modsParent = Split-Path -Parent $ModInstallRoot
    if (-not (Test-Path $modsParent)) {
        New-Item -ItemType Directory -Path $modsParent -Force | Out-Null
    }
    if (Test-Path $ModInstallRoot) {
        Remove-Item -Recurse -Force $ModInstallRoot
    }
    Move-Item -Path $stageDir -Destination $ModInstallRoot

    Write-Host "[deploy-mod] Deployed Civis Metropolis cleanly to '$ModInstallRoot':"
    foreach ($e in $entries) {
        Write-Host ("  {0,-42} {1,9} B  {2}" -f $e.path, $e.bytes, $e.sha256)
    }
}
catch {
    if (Test-Path $stageDir) {
        Remove-Item -Recurse -Force $stageDir
    }
    throw
}
