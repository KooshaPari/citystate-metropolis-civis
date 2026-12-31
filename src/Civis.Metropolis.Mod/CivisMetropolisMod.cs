using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.ControlAndStrain;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
using Civis.Metropolis.Mod.HarmonyShims;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    [Serializable]
    public sealed class CivisModSettings
    {
        // SGModSettings uses JsonUtility: all fields must have safe defaults so older
        // settings.json files load without losing new gameplay knobs.
        public bool diagnosticLogging = true;
        public bool defaultOverlayVisible = true;
        public int defaultTerritoryEnforcement = (int)TerritoryEnforcementMode.StrictBlock;
        public bool aiAutonomyEnabled = true;
        public int aiDifficultyTier = (int)AiDifficultyTier.Tactical;
        public int warfareAggressionPct = 100;
        public int aiExpansionCadenceDays = 2;
        public int startingTreasuryThousands = 1000;
        public int startingMunitionsAndSteel = 1000;
        public int maxActivePatrols = 120;

        public void ClampToValidRange()
        {
            if (!Enum.IsDefined(typeof(TerritoryEnforcementMode), defaultTerritoryEnforcement))
            {
                defaultTerritoryEnforcement = (int)TerritoryEnforcementMode.StrictBlock;
            }
            if (!Enum.IsDefined(typeof(AiDifficultyTier), aiDifficultyTier)) aiDifficultyTier = (int)AiDifficultyTier.Tactical;
            warfareAggressionPct = Mathf.Clamp(warfareAggressionPct, 25, 200);
            aiExpansionCadenceDays = Mathf.Clamp(aiExpansionCadenceDays, 1, 14);
            startingTreasuryThousands = Mathf.Clamp(startingTreasuryThousands, 100, 5000);
            startingMunitionsAndSteel = Mathf.Clamp(startingMunitionsAndSteel, 100, 5000);
            maxActivePatrols = Mathf.Clamp(maxActivePatrols, 20, 250);
        }

        public long StartingTreasuryMinor => (long)startingTreasuryThousands * 100000L;
        public int StartingMaterialUnits => Mathf.Max(10, startingMunitionsAndSteel / 20);
    }

    /// <summary>
    /// Citystate Metropolis entry point for Civis Metropolis (Phase M1.5 - Playtest Feedback Upgrade:
    /// Native Docked UX, Sovereign Territory Build Gating, Physical Starter Camps & Autonomous AI).
    /// </summary>
    public sealed class CivisMetropolisMod : SGCodeMod
    {
        public const string ModVersion = "0.8.1";
        // v0.8.1 settings knobs (applied to fresh worlds via OnCityReady).
        public int EffectiveAiExpansionCadenceDays => _settings != null ? _settings.aiExpansionCadenceDays : 2;
        public int EffectiveMaxActivePatrols => _settings != null ? _settings.maxActivePatrols : 120;
        public int EffectiveStartingMaterialUnits => _settings != null ? _settings.StartingMaterialUnits : 50;
        public CivisModSettings Settings => _settings;

        public void ApplyDifficultySetting()
        {
            if (Controller == null || !Controller.IsInitialized) return;
            var next = Controller.SandboxSettings.Clone();
            next.DifficultyTier = (AiDifficultyTier)_settings.aiDifficultyTier;
            Controller.ApplySandboxSettings(next);
            FullWarfareBridge?.EvaluateDelegationNow();
        }
        private const string TraitsSidecarFileName = "civis-traits.dat";
        private const string LogPrefix = "[CivisMetropolis] ";

        public static CivisMetropolisMod Instance { get; private set; }

        private CivisModSettings _settings = new CivisModSettings();
        private CoreSelfCheckReport _selfCheckReport;
        private ModernDataPack _activePack;
        private GameCapabilityCatalog _baseCatalog;
        private string _packError = string.Empty;
        private string _catalogError = string.Empty;

        // Rebindable keys registered once in OnLoad (avoids F7 Mod Console and F8)
        public SGModKey OverlayKey { get; private set; }
        public SGModKey PanelKey { get; private set; }

        // Per-city runtime state (strictly reset in OnSceneReady and disposed in OnSceneUnloading)
        public LivingWorldController Controller { get; private set; }
        public TerritoryOverlayRenderer OverlayRenderer { get; private set; }
        public WorldBoxGodTool GodTool { get; private set; }
        public ICivisToolbarSurface DockedToolbar { get; private set; }
        public NativeCivisBottomToolbar NativeBottomToolbar { get; private set; }
        public ICivisDrawerSurface DiplomacyDrawer { get; private set; }
        public AiSettlementBuilder SettlementBuilder { get; private set; }
        public CitystateUrbanPlanBridge UrbanPlanBridge { get; private set; }
        public ITandemFacilityHost FacilityBridge { get; private set; }
        public TandemEconomyTrafficBridge EconomyBridge { get; private set; }
        public TandemWarfareBridge WarfareBridge { get; private set; }
        public TandemFullWarfareBridge FullWarfareBridge { get; private set; }

        private GameObject _sceneHost;
        private MapBoundsSnapshot _liveBounds;
        private CivisWorldState _loadedWorld;
        private GodSandboxSettings _loadedSandbox;
        private List<PolitySettlementState> _loadedSettlements;
        private TandemPersistenceState _loadedTandemState;
        private CivisUrbanPersistenceState _loadedUrbanState;
        private WorldBoxTraitsOverlay _loadedTraitsOverlay;
        private string _loadedSaveFolder;
        private bool _loadedFromSaveFile;
        private CivisSmokeProbe _smokeProbe;

        public override void OnLoad()
        {
            Instance = this;
            _settings = SGModSettings.Load<CivisModSettings>(this) ?? new CivisModSettings();
            _settings.ClampToValidRange();
            SGModSettings.Save(this, _settings);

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

            try
            {
                _baseCatalog = TandemFacilityBridge.LoadCatalogFromModRoot(Folder);
                _catalogError = string.Empty;
                Log(LogPrefix + "GameCapabilityCatalog loaded: pack=" + _baseCatalog.PackId
                    + ", facilities=" + _baseCatalog.Structures.Count
                    + ", schema=v" + _baseCatalog.SchemaVersion);
            }
            catch (Exception ex)
            {
                _baseCatalog = null;
                _catalogError = ex.Message;
                LogError(LogPrefix + "Failed to load infrastructure.json from '" + Folder + "': " + ex.Message);
                throw;
            }

            // Install fail-soft Harmony sovereign territory build gating & native toolbar/parcel patches
            TerritoryBuildGateShim.Install(this);
            NativeToolbarAndParcelShim.Install(this);

            CivisAssetMeshRegistry.VerifyAtBoot(this);

            // Register rebindable hotkeys (avoiding F7 Mod Console and F8)
            OverlayKey = SGModAPI.RegisterKey(this, "civis_overlay_toggle", "Civis: Toggle Territory Overlay", KeyCode.F9);
            PanelKey = SGModAPI.RegisterKey(this, "civis_god_panel", "Civis: Territory & Diplomacy Strip", KeyCode.F10);

            // Subscribe once in OnLoad (wrapped in try/catch by game; guarded internally too)
            SGModAPI.DayPassed += OnDayPassed;
            SGModAPI.TrafficUpdated += OnTrafficUpdated;
            SGModAPI.RoadNetworkChanged += OnRoadNetworkChanged;

            Log(LogPrefix + "M2+M3 Tandem initialized (hotkeys: Overlay=F9, CivisTool=F10; Harmony=" + TerritoryBuildGateShim.StatusSummary + ").");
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

                DockedToolbar = new DockedCivisToolbarUI(this);
                DiplomacyDrawer = new DockedDiplomacyDrawerUI(this);
                SettlementBuilder = new AiSettlementBuilder(this);
                UrbanPlanBridge = new CitystateUrbanPlanBridge(this);
                if (_baseCatalog != null)
                {
                    FacilityBridge = new TandemFacilityBridge(this, _baseCatalog);
                }
                EconomyBridge = new TandemEconomyTrafficBridge(this);
                WarfareBridge = new TandemWarfareBridge(this);
                FullWarfareBridge = new TandemFullWarfareBridge(this);

                Sprite toolIcon = LoadToolbarSprite();
                NativeBottomToolbar = new NativeCivisBottomToolbar(this);
                bool nativeInstalled = NativeBottomToolbar.TryInstall(toolIcon);
                if (!nativeInstalled)
                {
                    // PR #15: Civis buttons live ONLY in the native ToolManager surfaces.
                    // Never call SGModAPI.AddToolButton: that routes Civis into ModDock.
                    // F10 remains the fail-soft toggle through CivisHotkeyController.
                    Log("[CivisMetropolis] Native toolbar unavailable; Civis reachable via F10 fallback.");
                }
            }
            catch (Exception ex)
            {
                LogWarning(LogPrefix + "OnSceneReady UI/tool bootstrap deferred: " + ex.Message);
            }

            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneReady: per-city state reset and M1.5 docked UI ready.");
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
                    _loadedSettlements = envelope.SettlementStates ?? new List<PolitySettlementState>();
                    _loadedTandemState = envelope.TandemState ?? new TandemPersistenceState();
                    _loadedUrbanState = envelope.UrbanState ?? new CivisUrbanPersistenceState();
                    _loadedTraitsOverlay = LoadTraitsSidecar(folder);
                    _loadedSaveFolder = folder;
                    _loadedFromSaveFile = true;
                    Log(LogPrefix + "Loaded civis-state.dat from save (v" + envelope.FormatVersion
                        + ", tick=" + _loadedWorld.CurrentTick
                        + ", polities=" + _loadedWorld.Polities.Count
                        + ", settlements=" + _loadedSettlements.Count
                        + ", enforcement=" + _loadedSandbox.TerritoryEnforcement
                        + ", checksum=" + ShortChecksum(envelope.WorldChecksum) + ").");
                }
                else if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "No existing civis-state.dat in save folder; clean M1.5 seed + auto-claim pending OnCityReady.");
                }
            }
            catch (Exception ex)
            {
                _loadedWorld = null;
                _loadedSandbox = null;
                _loadedSettlements = null;
                _loadedTandemState = null;
                _loadedUrbanState = null;
                _loadedTraitsOverlay = null;
                _loadedFromSaveFile = false;
                LogError(LogPrefix + "Failed to load civis-state.dat from '" + folder + "': " + ex.Message);
            }
        }

        public override void OnCityReady(bool loadedFromSave)
        {
            _liveBounds = ReadLiveMapBounds();
            string cityId = ResolveCityId();
            Controller = new LivingWorldController();

            if (SettlementBuilder == null)
            {
                SettlementBuilder = new AiSettlementBuilder(this);
                UrbanPlanBridge = new CitystateUrbanPlanBridge(this);
            }

            SettlementBuilder.InitializeCatalog();
            SettlementBuilder.ClearQueue();

            if (_loadedWorld != null && _loadedFromSaveFile)
            {
                Controller.AttachExistingWorld(_loadedWorld, _liveBounds, _activePack, _loadedSandbox, _loadedSettlements);
                SettlementBuilder.RestorePersistedBuildings(Controller);
                NativeBottomToolbar?.LoadSidecar(_loadedSaveFolder);
            }
            else
            {
                TerritoryEnforcementMode defaultEnforcement = Enum.IsDefined(typeof(TerritoryEnforcementMode), _settings.defaultTerritoryEnforcement)
                    ? (TerritoryEnforcementMode)_settings.defaultTerritoryEnforcement
                    : TerritoryEnforcementMode.StrictBlock;

                var initialSettings = new GodSandboxSettings
                {
                    AiAutonomyEnabled = _settings.aiAutonomyEnabled,
                    AggressionLevel = Mathf.Clamp((_settings.warfareAggressionPct * 25) / 100, 0, 100),
                    DifficultyTier = (AiDifficultyTier)_settings.aiDifficultyTier,
                    AiExpansionCadenceDays = _settings.aiExpansionCadenceDays,
                    OverlayVisible = _settings != null ? _settings.defaultOverlayVisible : true,
                    TerritoryEnforcement = defaultEnforcement,
                    MapMode = (_settings != null && !_settings.defaultOverlayVisible) ? CivisMapMode.Off : CivisMapMode.Political
                };

                string runNonce = Guid.NewGuid().ToString("N");
                ulong seed = DeriveSeedFromCityId(cityId + "|" + runNonce);
                Controller.InitializeNewWorld(_liveBounds, _activePack, seed, cityId, initialSettings);

                // Apply starting treasury to the player, neighbors and double-entry economy
                // accounts on fresh worlds. All downstream AI expansion reads these balances.
                long startingTreasury = _settings.StartingTreasuryMinor;
                if (startingTreasury > 0L)
                {
                    foreach (PolityState polity in Controller.World.Polities.Values)
                    {
                        long delta = startingTreasury - polity.TreasuryMinor;
                        if (delta != 0L)
                        {
                            string ownerKey = "polity:" + polity.PolityId.ToString(CultureInfo.InvariantCulture);
                            if (delta > 0L)
                            {
                                Controller.World.Ledger.Post(ownerKey, "cash", "revenue", delta, "settings:initial_treasury", Controller.World.CurrentTick);
                            }
                            else
                            {
                                Controller.World.Ledger.Post(ownerKey, "expense", "cash", -delta, "settings:initial_treasury", Controller.World.CurrentTick);
                            }
                            polity.TreasuryMinor = Controller.World.Ledger.Balance(ownerKey, "cash");
                        }
                    }
                }

                // Auto-claim every tile containing existing player lots, roads, and props
                // so pre-existing saves (e.g. Praxis_CivisTest) start 100% inside Player borders!
                SettlementBuilder.AutoClaimExistingCityForPlayer(Controller);
            }

            // Enqueue any newly emitted starter camp orders (zero duplicates on M1.5 save reload!)
            EnqueuePendingSettlementOrders();

            // Restore persisted plan phase/built IDs on reload; only fresh worlds get Phase 0 generation.
            if (UrbanPlanBridge == null) UrbanPlanBridge = new CitystateUrbanPlanBridge(this);
            if (_loadedFromSaveFile && _loadedUrbanState != null)
            {
                UrbanPlanBridge.RestoreUrbanState(_loadedUrbanState, Controller);
                UrbanPlanBridge.InitializeForWorld(Controller);
            }
            else
            {
                UrbanPlanBridge.InitializeForWorld(Controller);
            }

            // Initialize unified M2+M3 Tandem bridges (Facility Catalog, Economy/Traffic, Warfare/AI)
            if (_baseCatalog != null)
            {
                if (FacilityBridge == null) FacilityBridge = new TandemFacilityBridge(this, _baseCatalog);
                if (EconomyBridge == null) EconomyBridge = new TandemEconomyTrafficBridge(this);
                if (WarfareBridge == null) WarfareBridge = new TandemWarfareBridge(this);

                FacilityBridge.InitializeForCity(Controller);
                EconomyBridge.InitializeForCity(Controller, FacilityBridge.MergedCatalog, FacilityBridge, _loadedTandemState);
                WarfareBridge.InitializeForCity(Controller, EconomyBridge, FacilityBridge, _loadedTandemState);
                if (FullWarfareBridge == null) FullWarfareBridge = new TandemFullWarfareBridge(this);
                FullWarfareBridge.InitializeForCity(Controller, EconomyBridge, FacilityBridge, _loadedTandemState);
                if (_loadedFromSaveFile && _loadedTraitsOverlay != null)
                {
                    FullWarfareBridge.RestoreTraitsOverlay(_loadedTraitsOverlay);
                }

                if (_loadedFromSaveFile && _loadedUrbanState != null)
                {
                    WarfareBridge.RestoreUrbanDamage(_loadedUrbanState.DamagedLots);
                    FullWarfareBridge.RestoreCheckpoints(_loadedUrbanState.Checkpoints);
                }
            }

            if (OverlayRenderer != null)
            {
                OverlayRenderer.SyncVisibility(Controller.SandboxSettings.OverlayVisible);
                OverlayRenderer.MarkDirty();
                OverlayRenderer.RenderIfDirty(Controller);
            }

            DockedToolbar?.Refresh();
            DiplomacyDrawer?.Refresh();

            if (CivisSmokeProbe.Enabled)
            {
                _smokeProbe = new CivisSmokeProbe(this);
                Log(LogPrefix + "CIVIS_SMOKE_TEST=1 detected; deterministic smoke probe will run during play frames.");
            }
            else
            {
                _smokeProbe = null;
            }

            string mode = _loadedFromSaveFile
                ? "restored-from-civis-state"
                : (loadedFromSave ? "fresh-attach-to-existing-save" : "new-city");

            Log(LogPrefix + "OnCityReady (" + mode + "): bounds=" + _liveBounds.FormatSummary()
                + ", tileGrid=" + Controller.Grid.GridDimension + "x" + Controller.Grid.GridDimension
                + ", polities=" + Controller.World.Polities.Count
                + ", sites=" + Controller.World.Sites.Count
                + ", queuedCamps=" + SettlementBuilder.QueuedOrderCount
                + ", enforcement=" + Controller.SandboxSettings.TerritoryEnforcement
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
                    SettlementStates = Controller.SnapshotSettlementStates(),
                    TandemState = new TandemPersistenceState
                    {
                        Facilities = EconomyBridge != null ? EconomyBridge.SnapshotFacilities() : new List<TandemFacilityRecord>(),
                        PolityTechTiers = WarfareBridge != null ? WarfareBridge.SnapshotTechTiers() : new Dictionary<uint, int>(),
                        PolityWcon = WarfareBridge != null ? WarfareBridge.SnapshotWcon() : new Dictionary<uint, int>()
                    },
                    UrbanState = BuildUrbanPersistenceSnapshot(),
                    SavedUtc = DateTime.UtcNow.ToString("O"),
                    World = Controller.World
                };

                string writtenPath = CivisMetropolisSaveCodec.SaveToFolder(folder, envelope);
                NativeBottomToolbar?.SaveSidecar(folder);
                SaveTraitsSidecar(folder);
                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + "Saved civis-state.dat atomically to " + writtenPath
                        + " (day=" + Controller.DayCount
                        + ", polities=" + Controller.World.Polities.Count
                        + ", settlements=" + envelope.SettlementStates.Count + ").");
                }
            }
            catch (Exception ex)
            {
                LogError(LogPrefix + "Failed to save civis-state.dat: " + ex.Message);
            }
        }

        private WorldBoxTraitsOverlay LoadTraitsSidecar(string folder)
        {
            string path = Path.Combine(folder, TraitsSidecarFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                WorldBoxTraitsOverlay overlay = WorldBoxTraitsOverlay.Deserialize(File.ReadAllBytes(path));
                Log(LogPrefix + "Loaded civis-traits.dat (traits.v1 records=" + overlay.RecordCount + ").");
                return overlay;
            }
            catch (Exception ex)
            {
                LogWarning(LogPrefix + "Ignored unreadable civis-traits.dat: " + ex.Message);
                return null;
            }
        }

        private void SaveTraitsSidecar(string folder)
        {
            if (FullWarfareBridge == null || string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            try
            {
                byte[] payload = FullWarfareBridge.SerializeTraitsOverlay();
                string path = Path.Combine(folder, TraitsSidecarFileName);
                string tempPath = path + ".tmp";
                File.WriteAllBytes(tempPath, payload);
                File.Copy(tempPath, path, true);
                File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                LogWarning(LogPrefix + "Failed to save civis-traits.dat: " + ex.Message);
            }
        }

        private CivisUrbanPersistenceState BuildUrbanPersistenceSnapshot()
        {
            var state = UrbanPlanBridge != null
                ? UrbanPlanBridge.SnapshotUrbanState()
                : new CivisUrbanPersistenceState();

            if (WarfareBridge != null)
            {
                state.DamagedLots = WarfareBridge.SnapshotUrbanDamage();
                state.PolityDamageBp = new Dictionary<uint, int>();
                foreach (PersistedUrbanLotDamage lot in state.DamagedLots)
                {
                    int maxHp = CivisConstants.BasisPointsMax;
                    int missingHp = Math.Max(0, maxHp - Math.Min(maxHp, lot.StructuralHpBp));
                    if (missingHp <= 0) continue;
                    state.PolityDamageBp[lot.OwnerPolityId] =
                        (state.PolityDamageBp.TryGetValue(lot.OwnerPolityId, out int prior) ? prior : 0) + missingHp;
                }
            }

            if (FullWarfareBridge != null)
            {
                state.Checkpoints = FullWarfareBridge.SnapshotCheckpoints();
            }

            return state;
        }

        public override void OnSceneUnloading()
        {
            CleanupSceneResources();
            ResetPerCityState();
            if (_settings != null && _settings.diagnosticLogging)
            {
                Log(LogPrefix + "OnSceneUnloading: M1.5 resources disposed and per-city state cleared.");
            }
        }

        public override void OnSettingsUI(SGModSettingsUI ui)
        {
            if (ui == null)
            {
                return;
            }

            string commitSha = GetAssemblyMetadata("CivisModCommitSha", "dev-local");
            string selfCheckStatus = _selfCheckReport != null ? _selfCheckReport.SummaryLine : "NOT RUN";
            string packSummary = _activePack != null
                ? (_activePack.PackId + " (" + _activePack.DisplayName + ") â€” "
                    + _activePack.Units.Count + " units, "
                    + _activePack.PolityArchetypes.Count + " polity archetypes"
                    + (_activePack.OverrideApplied ? ", override=" + _activePack.OverridePackId : string.Empty))
                : ("FAILED: " + _packError);
            string boundsSummary = _liveBounds != null
                ? _liveBounds.FormatSummary()
                : "No city loaded yet (discovered live on OnCityReady)";

            ui.AddHeader("Civis Metropolis â€” M1.5 Status & Health");
            ui.AddText("Mod Version: v" + ModVersion + "  |  Commit: " + commitSha);
            ui.AddText("Pinned Core: Wsii.Civis.Core @ " + CoreSelfCheck.PinnedCoreShortSha + " (netstandard2.1)");
            ui.AddText("CoreSelfCheck: " + selfCheckStatus);
            ui.AddText("Territory Gate Harmony Shims: " + TerritoryBuildGateShim.StatusSummary);
            ui.AddText("Active Data Pack: " + packSummary);
            string catalogSummary = _baseCatalog != null
                ? (_baseCatalog.Structures.Count + " functional facilities (schema v" + _baseCatalog.SchemaVersion + ")")
                : ("FAILED: " + _catalogError);
            ui.AddText("GameCapabilityCatalog: " + catalogSummary);
            ui.AddText("Live Map Bounds: " + boundsSummary);

            ui.AddHeader("Territory Build Gating & Living World");
            ui.AddHeader("Gameplay & AI Settings (saved to settings.json)");
            ui.AddToggle("AI Autonomy (neighboring polities expand & fight)", _settings.aiAutonomyEnabled, enabled =>
            {
                _settings.aiAutonomyEnabled = enabled;
                SGModSettings.Save(this, _settings);
                if (Controller != null && Controller.IsInitialized)
                {
                    var next = Controller.SandboxSettings.Clone();
                    next.AiAutonomyEnabled = enabled;
                    Controller.ApplySandboxSettings(next);
                }
                SGModAPI.Notify("AI autonomy " + (enabled ? "enabled" : "disabled") + ".", 3f);
            });
            ui.AddDropdown("AI Difficulty Tier",
                new List<string> { "Standard", "Tactical", "GrandCommander" },
                _settings.aiDifficultyTier,
                idx =>
                {
                    _settings.aiDifficultyTier = Mathf.Clamp(idx, 0, 2);
                    SGModSettings.Save(this, _settings);
                    ApplyDifficultySetting();
                });
            ui.AddSlider("Warfare Aggression", 25f, 200f, _settings.warfareAggressionPct, value =>
            {
                _settings.warfareAggressionPct = Mathf.RoundToInt(Mathf.Clamp(value, 25f, 200f));
                SGModSettings.Save(this, _settings);
                if (Controller != null && Controller.IsInitialized)
                {
                    var next = Controller.SandboxSettings.Clone();
                    next.AggressionLevel = Mathf.Clamp((_settings.warfareAggressionPct * 25) / 100, 0, 100);
                    Controller.ApplySandboxSettings(next);
                }
            }, wholeNumbers: true);
            ui.AddSlider("AI Expansion Cadence (days)", 1f, 14f, _settings.aiExpansionCadenceDays, value =>
            {
                _settings.aiExpansionCadenceDays = Mathf.RoundToInt(Mathf.Clamp(value, 1f, 14f));
                SGModSettings.Save(this, _settings);
                if (Controller != null && Controller.IsInitialized)
                {
                    var next = Controller.SandboxSettings.Clone();
                    next.AiExpansionCadenceDays = _settings.aiExpansionCadenceDays;
                    Controller.ApplySandboxSettings(next);
                }
                SGModAPI.Notify("AI expansion cadence: " + _settings.aiExpansionCadenceDays + " days.", 3f);
            }, wholeNumbers: true);
            ui.AddSlider("Starting Treasury (thousands)", 100f, 5000f, _settings.startingTreasuryThousands, value =>
            {
                _settings.startingTreasuryThousands = Mathf.RoundToInt(Mathf.Clamp(value, 100f, 5000f));
                SGModSettings.Save(this, _settings);
            }, wholeNumbers: true);
            ui.AddSlider("Starting Munitions & Steel", 100f, 5000f, _settings.startingMunitionsAndSteel, value =>
            {
                _settings.startingMunitionsAndSteel = Mathf.RoundToInt(Mathf.Clamp(value, 100f, 5000f));
                SGModSettings.Save(this, _settings);
            }, wholeNumbers: true);
            ui.AddSlider("Max Active Patrols", 20f, 250f, _settings.maxActivePatrols, value =>
            {
                _settings.maxActivePatrols = Mathf.RoundToInt(Mathf.Clamp(value, 20f, 250f));
                SGModSettings.Save(this, _settings);
            }, wholeNumbers: true);
            ui.AddText("Starting treasury / stock / patrol caps apply on the next fresh city; cadence, aggression, autonomy and difficulty apply immediately.");

            if (Controller != null && Controller.IsInitialized)
            {
                int activeUnits = Controller.World.Units.Count;
                int activeConvoys = Controller.World.Convoys.Count;
                int vfxCap = WarfareBridge?.Battlefield?.VfxBudget?.MaxActiveVfx ?? VfxBudgetGovernor.DefaultMaxActiveVfx;
                ui.AddText(
                    "Active Day: " + Controller.DayCount
                    + "  |  Polities: " + Controller.World.Polities.Count
                    + "  |  Sites: " + Controller.World.Sites.Count
                    + "  |  Camps Built: " + (SettlementBuilder != null ? SettlementBuilder.ExecutedOrdersCount : 0));
                ui.AddText(
                    "Tandem Forces: Units=" + activeUnits
                    + "  |  Convoys=" + activeConvoys
                    + "  |  Facilities=" + (EconomyBridge?.Engine?.Facilities.Count ?? 0)
                    + "  |  VFX Cap=" + vfxCap);
            }
            else
            {
                ui.AddText("Living World Status: Idle (load or start a city to seed polities & camps).");
            }

            ui.AddText(
                "Hotkeys (rebind in Settings > Input > Mods): Overlay = "
                + FormatKeyLabel(OverlayKey, "F9")
                + "  |  Civis Docked Strip = "
                + FormatKeyLabel(PanelKey, "F10"));

            TerritoryEnforcementMode curEnf = Controller != null && Controller.IsInitialized
                ? Controller.SandboxSettings.TerritoryEnforcement
                : (TerritoryEnforcementMode)_settings.defaultTerritoryEnforcement;

            ui.AddDropdown(
                "Territory Enforcement",
                new List<string> { "StrictBlock (Sovereign Borders)", "WarnAndFriction (Allow + Tension)", "GodBypass (Unrestricted)" },
                (int)curEnf,
                idx =>
                {
                    TerritoryEnforcementMode mode = Enum.IsDefined(typeof(TerritoryEnforcementMode), idx)
                        ? (TerritoryEnforcementMode)idx
                        : TerritoryEnforcementMode.StrictBlock;
                    SetTerritoryEnforcement(mode);
                });

            bool currentOverlay = Controller != null && Controller.IsInitialized
                ? Controller.SandboxSettings.OverlayVisible
                : _settings.defaultOverlayVisible;
            ui.AddToggle("Show Territory Border Overlay", currentOverlay, enabled =>
            {
                _settings.defaultOverlayVisible = enabled;
                SGModSettings.Save(this, _settings);
                if (Controller != null && Controller.IsInitialized)
                {
                    SetMapMode(enabled ? CivisMapMode.Political : CivisMapMode.Off);
                }
            });

            ui.AddButton("Open / Toggle Civis Territory & Diplomacy Tool", ToggleCivisTool);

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

            ui.AddHeader("M4/M5 Full Warfare");
            ui.AddText("Structures: " + (FullWarfareBridge?.StructureCount ?? 0) +
                "   Units: " + (FullWarfareBridge?.ArsenalUnitCount ?? 0) +
                "   Patrols: " + (FullWarfareBridge?.ActivePatrolCount ?? 0) +
                "   Queued: " + (FullWarfareBridge?.QueuedOrderCount ?? 0));
            ui.AddToggle("Delegation Hat (auto-manage borders, IADS, fire support)",
                FullWarfareBridge != null && FullWarfareBridge.DelegationHatEnabled, enabled =>
                {
                    FullWarfareBridge?.ToggleDelegationHat();
                });
            ui.AddButton("Queue Quick Spam Set (drones, squads, artillery, tanks)", () =>
            {
                int count = FullWarfareBridge?.EnqueueQuickSpam() ?? 0;
                SGModAPI.Notify("Queued " + count + " full-warfare production orders.", 4f);
            });
        }

        public void ToggleCivisTool()
        {
            if (GodTool == null)
            {
                return;
            }

            if (SGModAPI.ActiveTool == GodTool)
            {
                SGModAPI.CloseTool();
                NativeBottomToolbar?.SetCivisSubBarActive(false);
            }
            else
            {
                SGModAPI.OpenTool(GodTool);
                NativeBottomToolbar?.SetCivisSubBarActive(true);
                if (ToolManager._ != null)
                {
                    ToolManager._.OpenBottomRight(true);
                }
            }
        }

        internal void TickSmokeProbe()
        {
            if (_smokeProbe == null || _smokeProbe.IsCompleted)
            {
                return;
            }

            _smokeProbe.Tick();
        }

        public void OnCivisToolOpened()
        {
            DockedToolbar?.SetOpen(true);
        }

        public void OnCivisToolClosed()
        {
            DockedToolbar?.SetOpen(false);
        }

        public void ToggleDiplomacyDrawer()
        {
            DiplomacyDrawer?.Toggle();
        }

        public void SetToolbarSurface(ICivisToolbarSurface toolbar)
        {
            if (DockedToolbar != null && !ReferenceEquals(DockedToolbar, toolbar))
            {
                DockedToolbar.Dispose();
            }
            DockedToolbar = toolbar;
        }

        public void SetDrawerSurface(ICivisDrawerSurface drawer)
        {
            if (DiplomacyDrawer != null && !ReferenceEquals(DiplomacyDrawer, drawer))
            {
                DiplomacyDrawer.Dispose();
            }
            DiplomacyDrawer = drawer;
        }

        public void SetFacilityHost(ITandemFacilityHost host)
        {
            if (FacilityBridge != null && !ReferenceEquals(FacilityBridge, host))
            {
                FacilityBridge.Dispose();
            }
            FacilityBridge = host;
        }

        public void SetMapMode(CivisMapMode mode)
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            GodSandboxSettings updated = Controller.SandboxSettings.Clone();
            updated.MapMode = mode;
            updated.OverlayVisible = mode != CivisMapMode.Off;
            Controller.ApplySandboxSettings(updated);

            OverlayRenderer?.SyncVisibility(updated.OverlayVisible);
            OverlayRenderer?.MarkDirty();
            DockedToolbar?.Refresh();
            DiplomacyDrawer?.Refresh();
        }

        public void SetTerritoryEnforcement(TerritoryEnforcementMode mode)
        {
            _settings.defaultTerritoryEnforcement = (int)mode;
            SGModSettings.Save(this, _settings);

            if (Controller != null && Controller.IsInitialized)
            {
                GodSandboxSettings updated = Controller.SandboxSettings.Clone();
                updated.TerritoryEnforcement = mode;
                Controller.ApplySandboxSettings(updated);
                DockedToolbar?.Refresh();
                DiplomacyDrawer?.Refresh();
                SGModAPI.Notify("Civis Territory Enforcement: " + mode, 2.5f);
            }
        }

        public void ToggleTerritoryOverlay()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            CivisMapMode next = Controller.SandboxSettings.OverlayVisible
                ? CivisMapMode.Off
                : (Controller.SandboxSettings.MapMode == CivisMapMode.Off
                    ? CivisMapMode.Political
                    : Controller.SandboxSettings.MapMode);

            SetMapMode(next);
            SGModAPI.Notify("Civis Map Overlay: " + next, 2.5f);
        }

        public bool TryPlayerClaimTile(TileCoord tile, Vector3 hitPoint)
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return false;
            }

            long claimCost = TerritoryBuildPolicy.ComputeTileClaimCost(Controller.World, LivingWorldController.PlayerPolityId);
            if (Budget._ != null && !Budget._.CanAfford(claimCost))
            {
                try { SFX._?.PlayUI("wrong"); } catch { }
                SGModAPI.Notify("Insufficient city funds to claim tile (need $"
                    + claimCost.ToString("N0", CultureInfo.InvariantCulture) + ").", 3f);
                return false;
            }

            bool claimed = Controller.TryClaimAdjacentTile(
                LivingWorldController.PlayerPolityId,
                tile,
                t => SettlementBuilder == null || SettlementBuilder.IsTileDryLand(Controller.Grid, t),
                chargeCivisLedger: false,
                out long actualCost,
                out string reason);

            if (!claimed)
            {
                try { SFX._?.PlayUI("wrong"); } catch { }
                SGModAPI.Notify(reason, 3f);
                return false;
            }

            if (Budget._ != null && actualCost > 0L)
            {
                Budget._.Charge(actualCost);
            }

            try { SFX._?.PlayUI("click"); } catch { }
            NotifyWorldMutated(reason);
            return true;
        }

        public void EnqueuePendingSettlementOrders()
        {
            if (Controller == null || SettlementBuilder == null)
            {
                return;
            }

            List<SettlementBuildOrder> orders = Controller.DrainPendingBuildOrders();
            if (orders.Count > 0)
            {
                SettlementBuilder.EnqueueRange(orders);
            }
        }

        public void NotifyWorldMutated(string toastMessage)
        {
            OverlayRenderer?.MarkDirty();
            DockedToolbar?.Refresh();
            DiplomacyDrawer?.Refresh();
            if (!string.IsNullOrWhiteSpace(toastMessage))
            {
                SGModAPI.Notify(toastMessage, 3.5f);
                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + toastMessage);
                }
            }
        }

        public bool TryPlayerBuildFacility(string structureId, TileCoord tile, Vector3 hitPoint)
        {
            if (Controller == null || !Controller.IsInitialized || FacilityBridge == null || EconomyBridge == null)
            {
                return false;
            }

            bool ok = FacilityBridge.TryPlacePlayerFacility(Controller, EconomyBridge, structureId, tile, hitPoint, out string message);
            if (!ok)
            {
                try { SFX._?.PlayUI("wrong"); } catch { }
                SGModAPI.Notify(message, 3f);
                return false;
            }

            try { SFX._?.PlayUI("click"); } catch { }
            NotifyWorldMutated(message);
            return true;
        }

        public void CyclePlayerWcon()
        {
            if (WarfareBridge == null)
            {
                return;
            }

            WeaponsControlOrder next = WarfareBridge.CyclePlayerWcon();
            DockedToolbar?.Refresh();
            DiplomacyDrawer?.Refresh();
            SGModAPI.Notify("Civis WCON: " + next, 2.5f);
        }

        public bool TryPlayerProduceUnit(CombinedArmsUnitRole role)
        {
            if (WarfareBridge == null)
            {
                return false;
            }

            bool ok = WarfareBridge.TryProducePlayerUnit(role, out string message);
            if (!ok)
            {
                try { SFX._?.PlayUI("wrong"); } catch { }
                SGModAPI.Notify(message, 3.5f);
                return false;
            }

            try { SFX._?.PlayUI("click"); } catch { }
            NotifyWorldMutated(message);
            return true;
        }

        private void OnTrafficUpdated()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            EconomyBridge?.OnTrafficUpdated();
            FullWarfareBridge?.OnTrafficUpdated();
        }

        private void OnRoadNetworkChanged()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            EconomyBridge?.MarkRoadGraphDirty();
        }

        internal void OnDayPassed()
        {
            if (Controller == null || !Controller.IsInitialized)
            {
                return;
            }

            Func<TileCoord, bool> dryLandCheck = SettlementBuilder != null
                ? (Func<TileCoord, bool>)(t => SettlementBuilder.IsTileDryLand(Controller.Grid, t))
                : null;

            DiplomacyTickSummary dipSummary = Controller.AdvanceDay(dryLandCheck, out PolityDevelopmentTickSummary devSummary);
            EnqueuePendingSettlementOrders();

            // Step M2 Material Economy, UrbanBasePlanner & M3 Tandem AI Commander / Combined-Arms Battlefield
            UrbanPlanBridge?.StepDevelopmentPhase(Controller, Controller.DayCount);
            EconomyBridge?.StepDay();
            WarfareBridge?.StepDay();
            FullWarfareBridge?.StepDay();

            OverlayRenderer?.MarkDirty();
            DockedToolbar?.Refresh();
            DiplomacyDrawer?.Refresh();

            if (devSummary != null && (devSummary.TilesClaimed > 0 || devSummary.SitesBuilt > 0 || devSummary.TreatiesSigned > 0))
            {
                string alert = string.Format(
                    CultureInfo.InvariantCulture,
                    "Civis Day {0}: AI claimed {1} tile(s), built {2} outpost(s), signed {3} treaty(ies).",
                    Controller.DayCount,
                    devSummary.TilesClaimed,
                    devSummary.SitesBuilt,
                    devSummary.TreatiesSigned);
                SGModAPI.Notify(alert, 3.5f);

                if (_settings != null && _settings.diagnosticLogging)
                {
                    Log(LogPrefix + alert);
                }
            }

            if (_settings != null && _settings.diagnosticLogging
                && (dipSummary.EscalationsTriggered > 0 || dipSummary.DeescalationsCompleted > 0 || dipSummary.TreatiesExpired > 0))
            {
                Log(LogPrefix + "Day " + Controller.DayCount
                    + " diplomacy tick: relations=" + dipSummary.RelationsEvaluated
                    + ", escalations=" + dipSummary.EscalationsTriggered
                    + ", deescalations=" + dipSummary.DeescalationsCompleted
                    + ", expired=" + dipSummary.TreatiesExpired + ".");
            }
        }

        private void CleanupSceneResources()
        {
            if (SGModAPI.ActiveTool == GodTool && GodTool != null)
            {
                try { SGModAPI.CloseTool(); } catch { }
            }

            if (NativeBottomToolbar != null)
            {
                NativeBottomToolbar.Dispose();
                NativeBottomToolbar = null;
            }

            if (DockedToolbar != null)
            {
                DockedToolbar.Dispose();
                DockedToolbar = null;
            }

            if (DiplomacyDrawer != null)
            {
                DiplomacyDrawer.Dispose();
                DiplomacyDrawer = null;
            }

            if (WarfareBridge != null)
            {
                WarfareBridge.Dispose();
                WarfareBridge = null;
            }

            if (FullWarfareBridge != null)
            {
                FullWarfareBridge.Dispose();
                FullWarfareBridge = null;
            }

            if (EconomyBridge != null)
            {
                EconomyBridge.Dispose();
                EconomyBridge = null;
            }

            if (FacilityBridge != null)
            {
                FacilityBridge.Dispose();
                FacilityBridge = null;
            }

            if (UrbanPlanBridge != null)
            {
                UrbanPlanBridge.Dispose();
                UrbanPlanBridge = null;
            }

            if (SettlementBuilder != null)
            {
                SettlementBuilder.Dispose();
                SettlementBuilder = null;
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
            _loadedSettlements = null;
            _loadedTandemState = null;
            _loadedUrbanState = null;
            _loadedTraitsOverlay = null;
            _loadedSaveFolder = null;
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
