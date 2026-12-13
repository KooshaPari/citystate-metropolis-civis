using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    [Serializable]
    public sealed class CivisModSettings
    {
        public bool diagnosticLogging = true;
    }

    /// <summary>
    /// Citystate Metropolis entry point for Civis Metropolis (Phase M0).
    /// Zero Harmony patches in M0; loads modern-default pack via this.Folder, runs CoreSelfCheck,
    /// discovers live map bounds in OnCityReady, persists state atomically, and renders native
    /// Visual Load Proof in Mods -> Installed -> Options.
    /// </summary>
    public sealed class CivisMetropolisMod : SGCodeMod
    {
        public const string ModVersion = "0.1.0";
        private const string LogPrefix = "[CivisMetropolis] ";

        public static CivisMetropolisMod Instance { get; private set; }

        private CivisModSettings _settings = new CivisModSettings();
        private CoreSelfCheckReport _selfCheckReport;
        private ModernDataPack _activePack;
        private string _packError = string.Empty;

        // Per-city state (strictly reset in OnSceneReady and OnSceneUnloading)
        private MapBoundsSnapshot _liveBounds;
        private TileGrid _tileGrid;
        private CivisWorldState _world;
        private bool _loadedFromSaveFile;

        public override void OnLoad()
        {
            Instance = this;
            _settings = SGModSettings.Load<CivisModSettings>(this) ?? new CivisModSettings();

            string commitSha = GetAssemblyMetadata("CivisModCommitSha", "dev-local");
            _selfCheckReport = CoreSelfCheck.RunAll();

            Log(LogPrefix + "Booting Civis Metropolis v" + ModVersion
                + " (commit=" + commitSha
                + ", core=" + CoreSelfCheck.PinnedCoreShortSha
                + ", folder=" + (Folder ?? "<null>") + ")");

            if (_selfCheckReport.Passed)
            {
                Log(LogPrefix + "CoreSelfCheck " + _selfCheckReport.SummaryLine);
                if (_settings.diagnosticLogging)
                {
                    foreach (CoreSelfCheckItem item in _selfCheckReport.Items)
                    {
                        Log(LogPrefix + "  [PASS] " + item.Name + ": " + item.Detail);
                    }
                }
            }
            else
            {
                LogError(LogPrefix + "CoreSelfCheck " + _selfCheckReport.SummaryLine);
                foreach (CoreSelfCheckItem item in _selfCheckReport.Items)
                {
                    if (!item.Passed)
                    {
                        LogError(LogPrefix + "  [FAIL] " + item.Name + ": " + item.Detail);
                    }
                }

                throw new InvalidOperationException("Civis Metropolis CoreSelfCheck failed: " + _selfCheckReport.SummaryLine);
            }

            try
            {
                _activePack = ModernPackLoader.LoadFromModRoot(Folder);
                _packError = string.Empty;
                Log(LogPrefix + "DataPack loaded: id=" + _activePack.PackId
                    + ", era=" + _activePack.Era
                    + ", units=" + _activePack.Units.Count
                    + ", polities=" + _activePack.PolityArchetypes.Count
                    + ", override=" + (_activePack.OverrideApplied ? _activePack.OverridePackId : "none"));
            }
            catch (Exception ex)
            {
                _activePack = null;
                _packError = ex.Message;
                LogError(LogPrefix + "Failed to load modern-default data pack from '" + Folder + "': " + ex.Message);
                throw;
            }
        }

        public override void OnSceneReady()
        {
            ResetPerCityState();
            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneReady: per-city state reset.");
            }
        }

        public override void OnLoadData(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            try
            {
                if (CivisMetropolisSaveCodec.TryLoadFromFolder(
                    folder,
                    out CivisMetropolisSaveEnvelope envelope,
                    CivisSaveLoadOptions.Production()))
                {
                    _world = envelope.World;
                    _loadedFromSaveFile = true;
                    Log(LogPrefix + "Loaded civis-state.dat from save (v" + envelope.FormatVersion
                        + ", tick=" + _world.CurrentTick
                        + ", pack=" + envelope.ActivePackId
                        + ", checksum=" + ShortChecksum(envelope.WorldChecksum) + ").");
                }
                else if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "No existing civis-state.dat in save folder; clean first-time init pending OnCityReady.");
                }
            }
            catch (Exception ex)
            {
                _world = null;
                _loadedFromSaveFile = false;
                LogError(LogPrefix + "Failed to load civis-state.dat from '" + folder + "': " + ex.Message);
            }
        }

        public override void OnCityReady(bool loadedFromSave)
        {
            _liveBounds = ReadLiveMapBounds();
            _tileGrid = _liveBounds.CreateTileGrid(MapBoundsSnapshot.DefaultTileSizeMeters);

            if (_world == null)
            {
                _world = new CivisWorldState
                {
                    CityId = ResolveCityId(),
                    WorldSizeMeters = _liveBounds.WorldSizeMeters,
                    GridDimension = _tileGrid.GridDimension
                };
            }
            else
            {
                _world.WorldSizeMeters = _liveBounds.WorldSizeMeters;
                _world.GridDimension = _tileGrid.GridDimension;
            }

            string mode = _loadedFromSaveFile
                ? "restored-from-civis-state"
                : (loadedFromSave ? "fresh-attach-to-existing-save" : "new-city");

            Log(LogPrefix + "OnCityReady (" + mode + "): bounds=" + _liveBounds.FormatSummary()
                + ", tileGrid=" + _tileGrid.GridDimension + "x" + _tileGrid.GridDimension
                + " (" + _tileGrid.TileSizeMeters.ToString("0.#") + " m/tile).");
        }

        public override void OnSave(string folder)
        {
            if (_world == null || string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            try
            {
                MapBoundsSnapshot bounds = _liveBounds ?? ReadLiveMapBounds();
                TileGrid grid = _tileGrid ?? bounds.CreateTileGrid(MapBoundsSnapshot.DefaultTileSizeMeters);

                var envelope = new CivisMetropolisSaveEnvelope
                {
                    FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                    ModVersion = ModVersion,
                    CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                    ActivePackId = _activePack != null ? _activePack.PackId : "modern-default",
                    MapWorldSizeMeters = bounds.WorldSizeMeters,
                    MapGridDimension = grid.GridDimension,
                    MapIsExtended = bounds.IsExtendedMap,
                    SavedUtc = DateTime.UtcNow.ToString("O"),
                    World = _world
                };

                string writtenPath = CivisMetropolisSaveCodec.SaveToFolder(folder, envelope);
                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "Saved civis-state.dat atomically to " + writtenPath
                        + " (tick=" + _world.CurrentTick + ").");
                }
            }
            catch (Exception ex)
            {
                LogError(LogPrefix + "Failed to save civis-state.dat: " + ex.Message);
            }
        }

        public override void OnSceneUnloading()
        {
            ResetPerCityState();
            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneUnloading: per-city state cleared.");
            }
        }

        public override void OnSettingsUI(SGModSettingsUI ui)
        {
            if (ui == null)
            {
                return;
            }

            string commitSha = GetAssemblyMetadata("CivisModCommitSha", "dev-local");
            string selfCheckStatus = _selfCheckReport != null
                ? _selfCheckReport.SummaryLine
                : "NOT RUN";
            string packSummary = _activePack != null
                ? (_activePack.PackId + " (" + _activePack.DisplayName + ") — "
                    + _activePack.Units.Count + " units, "
                    + _activePack.PolityArchetypes.Count + " polity archetypes"
                    + (_activePack.OverrideApplied ? ", override=" + _activePack.OverridePackId : string.Empty))
                : ("FAILED: " + _packError);
            string boundsSummary = _liveBounds != null
                ? _liveBounds.FormatSummary()
                : "No city loaded yet (discovered live on OnCityReady)";

            ui.AddHeader("Civis Metropolis — Visual Load Proof");
            ui.AddText("Mod Version: v" + ModVersion + "  |  Commit: " + commitSha);
            ui.AddText("Pinned Core: Wsii.Civis.Core @ " + CoreSelfCheck.PinnedCoreShortSha + " (netstandard2.1)");
            ui.AddText("CoreSelfCheck: " + selfCheckStatus);
            ui.AddText("Active Data Pack: " + packSummary);
            ui.AddText("Live Map Bounds: " + boundsSummary);

            ui.AddHeader("Diagnostics & Persistence");
            ui.AddToggle("Enable Diagnostic Logging (F7 Mod Console)", _settings.diagnosticLogging, enabled =>
            {
                _settings.diagnosticLogging = enabled;
                SGModSettings.Save(this, _settings);
                Log(LogPrefix + "Diagnostic logging set to " + enabled + ".");
            });

            ui.AddButton("Re-run CoreSelfCheck Now", () =>
            {
                _selfCheckReport = CoreSelfCheck.RunAll();
                string msg = "Civis CoreSelfCheck: " + _selfCheckReport.SummaryLine;
                Log(LogPrefix + msg);
                SGModAPI.Notify(msg, 4f);
            });
        }

        private void ResetPerCityState()
        {
            _liveBounds = null;
            _tileGrid = null;
            _world = null;
            _loadedFromSaveFile = false;
        }

        private static MapBoundsSnapshot ReadLiveMapBounds()
        {
            TerrainManager tm = TerrainManager._;
            if (tm != null && tm.terrainArray != null && tm.terrainArray.Length > 0)
            {
                var rects = new List<TerrainTileRect>(tm.terrainArray.Length);
                for (int i = 0; i < tm.terrainArray.Length; i++)
                {
                    Terrain t = tm.terrainArray[i];
                    if (t == null || t.terrainData == null)
                    {
                        continue;
                    }

                    Vector3 pos = t.transform.position;
                    Vector3 size = t.terrainData.size;
                    rects.Add(new TerrainTileRect(pos.x, pos.z, size.x, size.y, size.z));
                }

                if (rects.Count > 0)
                {
                    return MapBoundsSnapshot.FromTerrainTiles(
                        rects,
                        tm.terrainsPerRow,
                        SG.WORLD_SIZE,
                        SG.HALFWORLD);
                }
            }

            float fallbackWorldSize = SG.WORLD_SIZE > 0
                ? SG.WORLD_SIZE
                : (tm != null && tm.terrainsPerRow > 0 ? tm.terrainsPerRow * SG.TERRAIN_SIZE : MapBoundsSnapshot.VanillaWorldSizeMeters);
            float fallbackHalf = SG.HALFWORLD > 0 ? SG.HALFWORLD : fallbackWorldSize * 0.5f;
            int perRow = tm != null && tm.terrainsPerRow > 0 ? tm.terrainsPerRow : 0;

            return MapBoundsSnapshot.FromWorldSize(
                fallbackWorldSize,
                fallbackHalf,
                perRow,
                SG.TERRAIN_SIZE,
                SG.HEIGHTMAP_Y_SCALE,
                SG.WORLD_SIZE > 0 ? "SG.WORLD_SIZE" : "VanillaFallback");
        }

        private static string ResolveCityId()
        {
            try
            {
                if (DataManager._ != null && !string.IsNullOrWhiteSpace(DataManager._.saveFolder))
                {
                    return Path.GetFileName(DataManager._.saveFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
            catch
            {
                // Ignore if DataManager is unavailable during early lifecycle.
            }

            return "citystate-metropolis-city";
        }

        private static string GetAssemblyMetadata(string key, string fallback)
        {
            object[] attrs = typeof(CivisMetropolisMod).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false);
            for (int i = 0; i < attrs.Length; i++)
            {
                if (attrs[i] is AssemblyMetadataAttribute meta
                    && string.Equals(meta.Key, key, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(meta.Value))
                {
                    return meta.Value;
                }
            }

            return fallback;
        }

        private static string ShortChecksum(string checksum)
        {
            if (string.IsNullOrEmpty(checksum))
            {
                return "none";
            }

            return checksum.Length > 12 ? checksum.Substring(0, 12) : checksum;
        }
    }
}
