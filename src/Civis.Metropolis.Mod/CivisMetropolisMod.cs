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
        public bool defaultOverlayVisible = true;
    }

    /// <summary>
    /// Citystate Metropolis entry point for Civis Metropolis (Phase M1 — Living World Layer).
    /// Zero Harmony patches; uses official SGModAPI, SGModDraw, SGModUIResources, SGModEdit, and Raycaster.
    /// </summary>
    public sealed class CivisMetropolisMod : SGCodeMod
    {
        public const string ModVersion = "0.2.0";
        private const string LogPrefix = "[CivisMetropolis] ";

        public static CivisMetropolisMod Instance { get; private set; }

        private CivisModSettings _settings = new CivisModSettings();
        private CoreSelfCheckReport _selfCheckReport;
        private ModernDataPack _activePack;
        private string _packError = string.Empty;

        // Rebindable keys registered once in OnLoad (avoids F7 Mod Console and F8)
        public SGModKey OverlayKey { get; private set; }
        public SGModKey PanelKey { get; private set; }

        // Per-city runtime state (strictly reset in OnSceneReady and disposed in OnSceneUnloading)
        public LivingWorldController Controller { get; private set; }
        public TerritoryOverlayRenderer OverlayRenderer { get; private set; }
        public WorldBoxGodTool GodTool { get; private set; }

        private WorldBoxGodToolbarUI _godToolbarUI;
        private GameObject _sceneHost;
        private MapBoundsSnapshot _liveBounds;
        private CivisWorldState _loadedWorld;
        private GodSandboxSettings _loadedSandbox;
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

            // Register rebindable hotkeys (avoiding F7 Mod Console and F8)
            OverlayKey = SGModAPI.RegisterKey(this, "civis_overlay_toggle", "Civis: Toggle Territory Overlay", KeyCode.F9);
            PanelKey = SGModAPI.RegisterKey(this, "civis_god_panel", "Civis: God & Diplomacy Panel", KeyCode.F10);

            // Subscribe once in OnLoad (wrapped in try/catch by game; guarded internally too)
            SGModAPI.DayPassed += OnDayPassed;

            Log(LogPrefix + "M1 Living World initialized (hotkeys: Overlay=F9, GodPanel=F10; DayPassed subscribed).");
        }

        public override void OnSceneReady()
        {
            CleanupSceneResources();
            ResetPerCityState();

            try
            {
                OverlayRenderer = new TerritoryOverlayRenderer();
                OverlayRenderer.SyncVisibility(_settings != null ? _settings.defaultOverlayVisible : true);

                _sceneHost = new GameObject("CivisMetropolisHost");
                GodTool = _sceneHost.AddComponent<WorldBoxGodTool>();
                GodTool.enabled = false;
                _sceneHost.AddComponent<CivisHotkeyController>();

                _godToolbarUI = new WorldBoxGodToolbarUI(this);

                Sprite toolIcon = LoadToolbarSprite();
                SGModAPI.AddToolButton(toolIcon, "Civis God & Diplomacy (" + FormatKeyLabel(PanelKey, "F10") + ")", ToggleGodPanel);
            }
            catch (Exception ex)
            {
                LogWarning(LogPrefix + "OnSceneReady UI/tool bootstrap deferred: " + ex.Message);
            }

            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneReady: per-city state reset and M1 scene host ready.");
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
                    _loadedWorld = envelope.World;
                    _loadedSandbox = envelope.GodSandbox ?? new GodSandboxSettings();
                    _loadedFromSaveFile = true;
                    Log(LogPrefix + "Loaded civis-state.dat from save (v" + envelope.FormatVersion
                        + ", tick=" + _loadedWorld.CurrentTick
                        + ", polities=" + _loadedWorld.Polities.Count
                        + ", overlay=" + _loadedSandbox.OverlayVisible
                        + ", checksum=" + ShortChecksum(envelope.WorldChecksum) + ").");
                }
                else if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "No existing civis-state.dat in save folder; clean M1 world seed pending OnCityReady.");
                }
            }
            catch (Exception ex)
            {
                _loadedWorld = null;
                _loadedSandbox = null;
                _loadedFromSaveFile = false;
                LogError(LogPrefix + "Failed to load civis-state.dat from '" + folder + "': " + ex.Message);
            }
        }

        public override void OnCityReady(bool loadedFromSave)
        {
            _liveBounds = ReadLiveMapBounds();
            string cityId = ResolveCityId();
            Controller = new LivingWorldController();

            if (_loadedWorld != null && _loadedFromSaveFile)
            {
                Controller.AttachExistingWorld(_loadedWorld, _liveBounds, _activePack, _loadedSandbox);
            }
            else
            {
                var initialSettings = new GodSandboxSettings
                {
                    OverlayVisible = _settings != null ? _settings.defaultOverlayVisible : true
                };
                ulong seed = DeriveSeedFromCityId(cityId);
                Controller.InitializeNewWorld(_liveBounds, _activePack, seed, cityId, initialSettings);
            }

            if (OverlayRenderer != null)
            {
                OverlayRenderer.SyncVisibility(Controller.SandboxSettings.OverlayVisible);
                OverlayRenderer.MarkDirty();
                OverlayRenderer.RenderIfDirty(Controller);
            }

            _godToolbarUI?.Refresh();

            string mode = _loadedFromSaveFile
                ? "restored-from-civis-state"
                : (loadedFromSave ? "fresh-attach-to-existing-save" : "new-city");

            Log(LogPrefix + "OnCityReady (" + mode + "): bounds=" + _liveBounds.FormatSummary()
                + ", tileGrid=" + Controller.Grid.GridDimension + "x" + Controller.Grid.GridDimension
                + ", polities=" + Controller.World.Polities.Count
                + ", sites=" + Controller.World.Sites.Count
                + ", day=" + Controller.DayCount + ".");
        }

        public override void OnSave(string folder)
        {
            if (Controller == null || !Controller.IsInitialized || string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            try
            {
                MapBoundsSnapshot bounds = Controller.Bounds ?? _liveBounds ?? ReadLiveMapBounds();
                var envelope = new CivisMetropolisSaveEnvelope
                {
                    FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                    ModVersion = ModVersion,
                    CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                    ActivePackId = _activePack != null ? _activePack.PackId : "modern-default",
                    MapWorldSizeMeters = bounds.WorldSizeMeters,
                    MapGridDimension = Controller.Grid.GridDimension,
                    MapIsExtended = bounds.IsExtendedMap,
                    MapBounds = bounds,
                    GodSandbox = Controller.SandboxSettings.Clone(),
                    SavedUtc = DateTime.UtcNow.ToString("O"),
                    World = Controller.World
                };

                string writtenPath = CivisMetropolisSaveCodec.SaveToFolder(folder, envelope);
                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "Saved civis-state.dat atomically to " + writtenPath
                        + " (day=" + Controller.DayCount
                        + ", polities=" + Controller.World.Polities.Count + ").");
                }
            }
            catch (Exception ex)
            {
                LogError(LogPrefix + "Failed to save civis-state.dat: " + ex.Message);
            }
        }

        public override void OnSceneUnloading()
        {
            CleanupSceneResources();
            ResetPerCityState();
            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneUnloading: M1 resources disposed and per-city state cleared.");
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

            ui.AddHeader("M1 Living World & WorldBox God Controls");
            if (Controller != null && Controller.IsInitialized)
            {
                ui.AddText(
                    "Active Day: " + Controller.DayCount
                    + "  |  Polities: " + Controller.World.Polities.Count
                    + "  |  Sites: " + Controller.World.Sites.Count
                    + "  |  Relations: " + Controller.World.Relations.Count);
            }
            else
            {
                ui.AddText("Living World Status: Idle (load or start a city to seed neutral polities).");
            }

            ui.AddText(
                "Hotkeys (rebind in Settings > Input > Mods): Territory Overlay = "
                + FormatKeyLabel(OverlayKey, "F9")
                + "  |  God & Diplomacy Panel = "
                + FormatKeyLabel(PanelKey, "F10"));

            bool currentOverlay = Controller != null && Controller.IsInitialized
                ? Controller.SandboxSettings.OverlayVisible
                : _settings.defaultOverlayVisible;
            ui.AddToggle("Show Territory Border Overlay", currentOverlay, enabled =>
            {
                _settings.defaultOverlayVisible = enabled;
                SGModSettings.Save(this, _settings);
                if (Controller != null && Controller.IsInitialized)
                {
                    GodSandboxSettings updated = Controller.SandboxSettings.Clone();
                    updated.OverlayVisible = enabled;
                    Controller.ApplySandboxSettings(updated);
                    OverlayRenderer?.SyncVisibility(enabled);
                    OverlayRenderer?.MarkDirty();
                    _godToolbarUI?.Refresh();
                }
            });

            ui.AddButton("Open / Toggle Civis God & Diplomacy Panel", ToggleGodPanel);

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

        public void ToggleTerritoryOverlay()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            GodSandboxSettings updated = Controller.SandboxSettings.Clone();
            updated.OverlayVisible = !updated.OverlayVisible;
            Controller.ApplySandboxSettings(updated);
            OverlayRenderer?.SyncVisibility(updated.OverlayVisible);
            OverlayRenderer?.MarkDirty();
            _godToolbarUI?.Refresh();
            SGModAPI.Notify("Civis Territory Overlay: " + (updated.OverlayVisible ? "VISIBLE" : "HIDDEN"), 2.5f);
        }

        public void ToggleGodPanel()
        {
            if (_godToolbarUI == null)
            {
                return;
            }

            _godToolbarUI.Toggle();
        }

        public void NotifyWorldMutated(string toastMessage)
        {
            OverlayRenderer?.MarkDirty();
            _godToolbarUI?.Refresh();
            if (!string.IsNullOrWhiteSpace(toastMessage))
            {
                SGModAPI.Notify(toastMessage, 3.5f);
                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + toastMessage);
                }
            }
        }

        private void OnDayPassed()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            DiplomacyTickSummary summary = Controller.AdvanceDay();
            OverlayRenderer?.MarkDirty();
            _godToolbarUI?.Refresh();

            if (_settings != null && _settings.diagnosticLogging && (summary.EscalationsTriggered > 0 || summary.DeescalationsCompleted > 0 || summary.TreatiesExpired > 0))
            {
                Log(LogPrefix + "Day " + Controller.DayCount
                    + " diplomacy tick: relations=" + summary.RelationsEvaluated
                    + ", escalations=" + summary.EscalationsTriggered
                    + ", deescalations=" + summary.DeescalationsCompleted
                    + ", expired=" + summary.TreatiesExpired + ".");
            }
        }

        private void CleanupSceneResources()
        {
            if (_godToolbarUI != null)
            {
                _godToolbarUI.Dispose();
                _godToolbarUI = null;
            }

            if (OverlayRenderer != null)
            {
                OverlayRenderer.Dispose();
                OverlayRenderer = null;
            }

            if (_sceneHost != null)
            {
                try { UnityEngine.Object.Destroy(_sceneHost); } catch { }
                _sceneHost = null;
            }

            GodTool = null;
        }

        private void ResetPerCityState()
        {
            Controller = null;
            _liveBounds = null;
            _loadedWorld = null;
            _loadedSandbox = null;
            _loadedFromSaveFile = false;
        }

        private Sprite LoadToolbarSprite()
        {
            if (string.IsNullOrWhiteSpace(Folder))
            {
                return null;
            }

            string iconPath = Path.Combine(Folder, "icon.png");
            if (File.Exists(iconPath))
            {
                return SGModAPI.LoadSprite(iconPath);
            }

            string previewPath = Path.Combine(Folder, "preview.png");
            if (File.Exists(previewPath))
            {
                return SGModAPI.LoadSprite(previewPath);
            }

            return null;
        }

        private static string FormatKeyLabel(SGModKey modKey, string fallback)
        {
            if (modKey == null)
            {
                return fallback;
            }

            try
            {
                if (SGInput._ != null)
                {
                    string formatted = SGInput._.FormatInputKey(modKey.key);
                    if (!string.IsNullOrWhiteSpace(formatted))
                    {
                        return formatted;
                    }
                }
            }
            catch
            {
                // Ignore if SGInput is not initialized yet
            }

            return modKey.key.ToString();
        }

        private static ulong DeriveSeedFromCityId(string cityId)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                string src = string.IsNullOrWhiteSpace(cityId) ? "civis-metropolis" : cityId;
                for (int i = 0; i < src.Length; i++)
                {
                    hash ^= src[i];
                    hash *= 1099511628211UL;
                }

                return hash == 0UL ? 20261213UL : hash;
            }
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
