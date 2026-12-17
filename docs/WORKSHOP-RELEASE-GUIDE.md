# Civis Metropolis — Steam Workshop & Release Guide (`v0.6.0`)

This guide covers the Steam Workshop listing copy (BBCode), `v0.6.0` feature overview, playset compatibility notes, safe save-cloning instructions, release staging, and troubleshooting for **Civis Metropolis** (Citystate Metropolis, Steam AppID `2828020`).

---

## 1. Steam Workshop BBCode Description

Copy and paste the block below directly into the Steam Workshop item description field:

```bbcode
[h1]Civis Metropolis (v0.6.0)[/h1]
[b]Continuous on-map combined-arms warfare, border statecraft, and dynamic polity simulation for Citystate Metropolis[/b] — powered by the host-neutral [b]Wsii.Civis.Core[/b] engine.

[h2]What's New in v0.6.0[/h2]
[list]
[*][b]Today's Modern Combined-Arms Roster:[/b] Main Battle Tanks, IFVs, Self-Propelled Artillery, HIMARS, SAM Batteries, MRAPs, Infantry, FPV Drones, Attack Helicopters, Jets, and Patrol Boats with clean-room CC0-1.0 3D models and PBR textures.
[*][b]68 Clean-Room CC0-1.0 Assets:[/b] 17 procedural FBX models + 51 deterministic PBR textures (albedo, normal, mask), 100% verified by SHA-256 in [code]LICENSE-EVIDENCE.md[/code].
[*][b]Fortifications & Border Infrastructure:[/b] Guard Towers, Perimeter Walls, Border Checkpoints, Radar Dishes, Bunkers, and Dragon's Teeth packaged for native placement.
[*][b]Tandem Economy, Traffic & Warfare Bridges:[/b] Live integration between your city's budget/infrastructure and active military logistics, supply lines, and neighboring polities.
[*][b]Docked Civis Toolbar & Diplomacy Drawer:[/b] Native-style bottom toolbar and slide-out diplomacy/statecraft drawer plus WorldBox-style sandbox god tools.
[*][b]Dynamic Map Bounds:[/b] Automatically adapts to both vanilla [b]8.192 km[/b] maps and expanded [b]27.648 km[/b] ([i]Meridian[/i]) maps with zero manual configuration.
[*][b]Atomic Save/Load Codec:[/b] Versioned sidecar state persistence that never corrupts base city saves.
[/list]

[h2]Playset Compatibility[/h2]
[list]
[*][b]Meridian (27.648 km Expanded Maps):[/b] [b]Fully Supported.[/b] Bounds are discovered dynamically at runtime; territory overlays, patrol buckets, and AI settlement builders scale cleanly across the full 27.648 km playable grid.
[*][b]Modern UI:[/b] [b]Compatible.[/b] Civis Metropolis docks its toolbar and diplomacy drawer without replacing core HUD prefabs. If another HUD mod overlaps the bottom edge, toggle the Civis drawer via the toolbar button or F7 console.
[*][b]Plots Plus:[/b] [b]Compatible.[/b] Detached VPIG lot spawners and fortification placements respect custom plot boundaries and do not patch Plots Plus Harmony targets.
[/list]

[h2]Before You Play: Clone Your Save Safely[/h2]
Citystate Metropolis routes autosaves using [code]SaveInfo.cityName[/code] inside [code]saveInfo.csm[/code], [b]not[/b] the folder name. Simply copying a save folder in Windows Explorer will cause autosaves to overwrite your original city!
[list]
[*]Always test on a new city or clone your existing city with the included [code]scripts/clone-praxis-safe.ps1[/code] (or [code]tools/SaveCloner[/code]) utility so [code]SaveInfo.cityName[/code] is rewritten safely.
[/list]

[h2]Troubleshooting & Diagnostics[/h2]
[list]
[*]Press [b]F7[/b] to open the Mod Console and inspect [code][CivisMetropolis][/code] status lines.
[*]Verify [code][CivisMetropolis] CoreSelfCheck PASS[/code] appears in [code]Player.log[/code].
[*]Check [b]Settings → Mods → Civis Metropolis[/b] for the live Visual Load Proof panel (commit SHA, active bounds, and loaded pack counts).
[/list]

[h2]License & Clean-Room Provenance[/h2]
All bundled 3D models and textures are original CC0-1.0 clean-room assets. Full SHA-256 provenance is included in [code]LICENSE-EVIDENCE.md[/code].
```

---

## 2. `v0.6.0` Feature Overview

| Subsystem | Description |
|---|---|
| **Core Engine (`Wsii.Civis.Core`)** | Host-neutral `netstandard2.1` simulation core (pinned commit `0735aad18fa72212e6a0f4093c4cbd48eb1c0d59`). |
| **Core Adapter (`Civis.Metropolis.CoreAdapter`)** | Dynamic `MapBoundsSnapshot` (8.192 km vanilla / 27.648 km `Meridian`), versioned `CivisMetropolisSaveCodec`, fail-closed `ModernPackLoader`, and deterministic `CoreSelfCheck`. |
| **Tandem Bridges** | `TandemEconomyTrafficBridge`, `TandemFacilityBridge`, `TandemWarfareBridge`, and `TandemFullWarfareBridge` connecting city economy, traffic, and combat state. |
| **UI & Sandbox Tools** | `NativeCivisBottomToolbar`, `DockedCivisToolbarUI`, `DockedDiplomacyDrawerUI`, `TerritoryOverlayRenderer`, and `WorldBoxGodTool`. |
| **Clean-Room Assets (68 files)** | 17 procedural FBX models and 51 PBR textures (`albedo`, `normal`, `mask`) under `assets/civis-modern-props/`, plus fortification source packages under `Source/`. |

---

## 3. Playset Compatibility Notes

- **`Meridian`**: Fully supported. `MapBoundsSnapshot` queries live terrain/map extents at load time rather than hardcoding 8.192 km, so 27.648 km maps work out of the box.
- **`Modern UI`**: Compatible. Civis Metropolis injects its own docked toolbar and diplomacy drawer without destructively replacing vanilla HUD hierarchies.
- **`Plots Plus`**: Compatible. Custom lot/fortification placement uses isolated spawner hooks (`DetachedVpigLotSpawner`, `AiSettlementBuilder`) with no conflicting Harmony patches.

---

## 4. Safe Save-Cloning Instructions

Citystate Metropolis routes manual saves and autosaves by reading `SaveInfo.cityName` from `saveInfo.csm` (`MemoryPack`), **not** from the directory name.

To safely clone an existing city (e.g., `Saves\Praxis` → `Saves\Praxis_CivisTest`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\clone-praxis-safe.ps1
```

The script:
1. Copies `Saves\Praxis` to `Saves\Praxis_CivisTest`.
2. Rewrites `SaveInfo.cityName` to `"Praxis_CivisTest"` inside every cloned slot's `saveInfo.csm` via `tools/SaveCloner`.
3. Reads back every cloned `saveInfo.csm` to confirm the updated `cityName`.
4. Verifies SHA-256 hashes of every original `Saves\Praxis\*\saveInfo.csm` file to guarantee the source save is untouched.

---

## 5. Release Staging & Verification Checklist

1. **Verify all 68 clean-room assets against `LICENSE-EVIDENCE.md`:**
   ```bash
   python3 scripts/verify-license-evidence.py
   ```
   Expected output: `[PASS] LICENSE-EVIDENCE SHA-256 verification: 68/68 assets passed, 0 failed.`

2. **Stage the clean Workshop release folder & ZIP archive (Windows `[desk-win]`):**
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\stage-workshop-release.ps1 -Version 0.6.0
   ```
   The staging script enforces a strict allowlist of managed DLLs (`Civis.Metropolis.Mod.dll`, `lib/Wsii.Civis.Core.dll`, `lib/Civis.Metropolis.CoreAdapter.dll`) and aborts if any forbidden game or Unity DLL (`Assembly-CSharp.dll`, `0Harmony.dll`, `Newtonsoft.Json.dll`, `MemoryPack.dll`, `UnityEngine*.dll`, `Unity.*.dll`) is present.

3. **Run the official `-modcheck` CLI gate before uploading:**
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\run-modcheck.ps1
   ```
   Confirm exit code `0`, `"ok": true` in `build-report.json`, and `[CivisMetropolis] CoreSelfCheck PASS` in `Player.log`.

---

## 6. Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Mod does not appear in Mods list | Missing `mod.json` or wrong folder depth | Ensure `mod.json` and `Civis.Metropolis.Mod.dll` sit directly inside `Mods\civis.metropolis\`. |
| `TypeLoadException` or assembly load failure | Forbidden game DLL bundled in `lib/` | Re-stage using `scripts/stage-workshop-release.ps1`; never copy `Assembly-CSharp.dll`, `0Harmony.dll`, `Newtonsoft.Json.dll`, or `UnityEngine*.dll`. |
| Autosave overwrote original city | Save folder was copied manually in Explorer | Always use `scripts/clone-praxis-safe.ps1` / `tools/SaveCloner` so `SaveInfo.cityName` is rewritten. |
| `-modcheck` hangs or produces stale report | `-batchmode` was passed or old `build-report.json` existed | Never pass `-batchmode`; delete `build-report.json` before invoking `Citystate Metropolis.exe -modcheck`. |
