# Architecture & Product Decisions (`Civis Metropolis`)

This document records the locked Phase M0 design decisions governing `KooshaPari/citystate-metropolis-civis`.

## Locked Choices

| Decision ID | Choice | Rationale & Verification Anchor |
|---|---|---|
| **1A** | **Pinned `Wsii.Civis.Core` (`netstandard2.1` multi-target)** | Reuse the authoritative, zero-Unity simulation core from `KooshaPari/War-Skylines-II` pinned to commit `0735aad18fa72212e6a0f4093c4cbd48eb1c0d59` (PR `KooshaPari/War-Skylines-II#24`, `feat/netstandard21-core`), built for `net8.0;netstandard2.1;net48`. Keeps deterministic integer ledger, FIFO inventory, dynamic `TileGrid`, 4-signal `DiplomacyEngine`, and `KeyedSerializer` shared across hosts without code duplication. |
| **2A** | **Milestone Sequence `M0 → M1 → M2 → M3 → M4 → M5`** | Incremental, gated delivery: **M0** (Core multi-target + SDK contract + repo scaffold + `-modcheck` + safe save clone), **M1** (Live city state sync, spatial overlay & polity borders), **M2** (Diplomacy & logistics/convoys bound to live city economy & road graph), **M3** (Combined-arms land combat + terrain/urban cover), **M4** (Air/SAM/UAV & naval/littoral domains), **M5** (Lord AI strategic planner, polish, Steam Workshop packaging). |
| **3B / Today's Modern** | **Cold War → Today's Modern Combined-Arms Default + JSON Override Seam** | Ships a clean-room `modern-default` data pack (`data/packs/modern-default/pack.json`) spanning late Cold War through Today's Modern combined arms (MBT, IFV, SPH artillery, layered SAM/SHORAD, radar, recon/strike UAV, patrol craft, and neutral-by-default neighboring polity archetypes) with Workshop-safe fictional/generic framing and an explicit data-driven JSON override seam (`override.json`) with fail-closed schema validation. |
| **4A** | **Dual Test Targets: Fresh 8.192 km Vanilla + Cloned `Saves\Praxis_CivisTest`** | Every map-facing subsystem discovers live bounds dynamically (`TerrainManager._.terrainArray` union AABB with `SG.WORLD_SIZE`/`SG.HALFWORLD` fallback; never hardcoding `8192`). Verified against both vanilla 8.192 km (16×16) maps and extended 27.648 km (54×54) `Meridian` maps, using a safely cloned `Saves\Praxis_CivisTest` (with `SaveInfo.cityName` rewritten via `MemoryPackSerializer` so `Saves\Praxis` can never be clobbered) alongside the existing `Meridian` + 12 Workshop mods. |

## Core Invariants

1. **Zero Unity dependencies in `Civis.Metropolis.CoreAdapter`:** Targets `netstandard2.1;net8.0` (C# 9.0) so all adapter logic, save codecs, pack loading, map-bounds math, and `CoreSelfCheck` execute deterministically in headless `net8.0` tests as well as inside Citystate Metropolis's Unity Mono (`netstandard2.1`) runtime.
2. **Versioned, Fail-Closed Keyed Persistence:** Save files use `__civis_metropolis_save_format_version = 1` over `Wsii.Civis.Core`'s `KeyedSerializer` with `StrictTagMismatch` in unit tests, forward-compatible unknown-key skipping in production, checksum verification, and atomic write-to-temp + replace inside `<save>\core\mods\<mod-id>\civis-state.dat`.
3. **Never Bundle Game Assemblies:** `Civis.Metropolis.Mod` never copies `Assembly-CSharp.dll`, `0Harmony.dll`, `Newtonsoft.Json.dll`, `MemoryPack.dll`, or `UnityEngine.*.dll` into the mod folder. Only `lib\Wsii.Civis.Core.dll` and `lib\Civis.Metropolis.CoreAdapter.dll` are deployed in `lib\`.
4. **Save Isolation Guarantee:** `Saves\Praxis` is strictly read-only. All cloning rewrites `SaveInfo.cityName` inside every cloned slot's `saveInfo.csm` via `MemoryPackSerializer` and cryptographically asserts original `Saves\Praxis` SHA-256 hashes remain unchanged.
