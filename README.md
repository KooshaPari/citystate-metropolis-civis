# Civis Metropolis

Continuous on-map combined-arms warfare & statecraft mod for **Citystate Metropolis** (Steam AppID `2828020`), powered by the host-neutral `Wsii.Civis.Core` simulation engine (`netstandard2.1`).

See [DECISIONS.md](DECISIONS.md) for locked architectural decisions (`1A`, `2A`, `3B / Today's Modern`, `4A`).

## Repository Layout

- `src/Civis.Metropolis.CoreAdapter/` — Host-neutral adapter (`netstandard2.1;net8.0`, C# 9.0, zero Unity references): dynamic `MapBoundsSnapshot` (8.192 km vanilla & 27.648 km `Meridian`), versioned `CivisMetropolisSaveCodec`, fail-closed `ModernPackLoader`, and deterministic `CoreSelfCheck`.
- `src/Civis.Metropolis.Mod/` — Citystate Metropolis `SGCodeMod` (`netstandard2.1`, C# 9.0): full lifecycle integration, live bounds discovery, atomic save/load, F7 Mod Console diagnostics, and native `OnSettingsUI` Visual Load Proof.
- `data/packs/modern-default/pack.json` — Clean-room Cold War → Today's Modern combined-arms roster and neutral-by-default neighboring polity archetypes with JSON override seam.
- `tests/Civis.Metropolis.Tests/` — Headless `net8.0` verification suite including defect-injection tests.
- `tools/SaveCloner/` — Safe `MemoryPackSerializer` utility that rewrites `SaveInfo.cityName` in cloned saves so Citystate Metropolis never autosaves back into the source city folder.
- `scripts/deploy-mod.ps1` — Transactional build, staging, SHA-256 manifest, backup, and `-Rollback` deployer.
- `scripts/clone-praxis-safe.ps1` — End-to-end safe cloner for `Saves\Praxis` → `Saves\Praxis_CivisTest` with SHA-256 integrity verification.

## Prerequisites (`[desk-win]`)

- `.NET 8.0` SDK (or newer)
- Citystate Metropolis installed at `C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis` (override via `-p:GameDir=...`)
- `Wsii.Civis.Core` (`netstandard2.1`, pinned commit `0735aad18fa72212e6a0f4093c4cbd48eb1c0d59`, PR `KooshaPari/War-Skylines-II#24`) at `..\wsii-netstandard21-wt\src\Wsii.Civis.Core\Wsii.Civis.Core.csproj` (override via `-p:WsiiCoreProject=...` or `-p:WsiiCoreDll=...`)

## Build & Headless Tests

```powershell
# Full Release build (CoreAdapter, Mod, Tests, SaveCloner)
dotnet build Civis.Metropolis.sln -c Release

# Run headless verification suite (including defect-injection checks)
dotnet run --project tests\Civis.Metropolis.Tests\Civis.Metropolis.Tests.csproj -c Release
```

## Transactional Deploy & Rollback

```powershell
# Build Release, backup any prior install, deploy to Mods\civis.metropolis\, write SHA-256 manifest
powershell -ExecutionPolicy Bypass -File scripts\deploy-mod.ps1

# Roll back to the previous installation snapshot
powershell -ExecutionPolicy Bypass -File scripts\deploy-mod.ps1 -Rollback
```

Deployed layout under `C:\Users\koosh\AppData\LocalLow\Andy Sztark\Citystate Metropolis\Mods\civis.metropolis\`:
- `Civis.Metropolis.Mod.dll`
- `mod.json`
- `preview.png`
- `lib\Wsii.Civis.Core.dll`
- `lib\Civis.Metropolis.CoreAdapter.dll`
- `data\packs\modern-default\pack.json`
- `deploy-manifest.json`

## Official `-modcheck` CLI Gate

> **Important:** Never pass `-batchmode` to `Citystate Metropolis.exe`. Always delete any stale `build-report.json` first and wait for the process to exit.

```powershell
$modDir = "C:\Users\koosh\AppData\LocalLow\Andy Sztark\Citystate Metropolis\Mods\civis.metropolis"
$report = Join-Path $modDir "build-report.json"
if (Test-Path $report) { Remove-Item -Force $report }

$p = Start-Process -FilePath "C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis\Citystate Metropolis.exe" `
    -ArgumentList '-modcheck', "`"$modDir`"" -Wait -PassThru
Write-Host "ExitCode=$($p.ExitCode)"
Get-Content $report
```

A passing run returns exit code `0`, writes `build-report.json` with `"category": "code", "ok": true, "details": "Loaded"` and zero warnings, and logs `[CivisMetropolis] CoreSelfCheck PASS` to `Player.log`.

## Safe Save Cloning (`Saves\Praxis` → `Saves\Praxis_CivisTest`)

Citystate Metropolis routes autosaves and manual saves using `SaveInfo.cityName` stored inside `saveInfo.csm` (`MemoryPack`), not the folder name. Naive directory copying causes in-game autosaves to overwrite the original city.

Use the safe cloner to duplicate `Saves\Praxis` into `Saves\Praxis_CivisTest`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\clone-praxis-safe.ps1
```

The script copies `Saves\Praxis` → `Saves\Praxis_CivisTest`, rewrites `SaveInfo.cityName = "Praxis_CivisTest"` inside every cloned slot's `saveInfo.csm` using `tools/SaveCloner`, reads back every cloned `saveInfo.csm` to assert the new `cityName`, and verifies SHA-256 hashes of all original `Saves\Praxis\*\saveInfo.csm` files remain untouched.
