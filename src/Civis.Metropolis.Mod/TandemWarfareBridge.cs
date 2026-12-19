using System;
using System.Collections.Generic;
using System.Globalization;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
using UnityEngine;
using UnityEngine.Rendering;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Naval;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// M2+M3 Combined-Arms Warfare, Autonomous Tandem AI Commander, Pooled HDRP Rendering &amp; Urban Damage Bridge.
    /// Strictly obeys T1 verified Citystate Metropolis API contracts:
    /// - Lazily bakes WaterNavGrid once TerrainMaskMap._.WaterDataReady is true via O(1) GetWaterDepthAtWorldPosition
    ///   using dynamic SG.WORLD_SIZE (vanilla 8.192 km &amp; Meridian 27.648 km compatible!).
    /// - Evaluates TandemAiCommander.AdvanceTandemWorldTick on DayPassed under strict Player/AI integer rule symmetry.
    /// - Renders active convoys, combat units (MBT/IFV/Artillery/SAM/UAV/PatrolBoat), and shells in LateUpdate()
    ///   via zero-GC Graphics.RenderMeshInstanced using pre-allocated Matrix4x4[] buckets and cloned
    ///   Assets._.construction (_Tint + enableInstancing = true, NOT _BaseColor!).
    /// - Draws Radar detection rings, SAM engagement rings, active convoy routes, and tactical fire arcs via SGModDraw.
    /// - Spawns native GPU-instanced battle smoke via Smoke.Register governed by VfxBudgetGovernor hard caps
    ///   (all unregistered in Dispose / OnSceneUnloading).
    /// - Processes UrbanDamageTracker.DrainCollapseEvents via SGModEdit.TryRemoveLot guarded by _pendingDemolitionLots.
    /// </summary>
    public sealed class TandemWarfareBridge : IDisposable
    {
        private const int WaterGridResolution = 64;
        private const int MaxInstancedBucket = 256;
        private const float WaterReadyFallbackSeconds = 10f;

        private readonly CivisMetropolisMod _mod;
        private readonly Dictionary<uint, int> _polityTechTiers = new Dictionary<uint, int>();
        private readonly Dictionary<uint, WeaponsControlOrder> _polityWcon = new Dictionary<uint, WeaponsControlOrder>();
        private readonly HashSet<int> _pendingDemolitionLots = new HashSet<int>();
        private readonly List<object> _activeSmokeKeys = new List<object>();

        // Pre-allocated zero-GC instanced rendering buckets
        private readonly Matrix4x4[] _unitMatricesPlayer = new Matrix4x4[MaxInstancedBucket];
        private readonly Matrix4x4[] _unitMatricesAi = new Matrix4x4[MaxInstancedBucket];
        private readonly Matrix4x4[] _convoyMatrices = new Matrix4x4[MaxInstancedBucket];
        private readonly Matrix4x4[] _shellMatrices = new Matrix4x4[MaxInstancedBucket];

        private readonly List<FireArcVisual> _activeFireArcs = new List<FireArcVisual>(32);

        private LivingWorldController _controller;
        private TandemEconomyTrafficBridge _econBridge;
        private ITandemFacilityHost _facilityBridge;

        // Owned GPU resources (explicitly destroyed in Dispose / OnSceneUnloading)
        private Mesh _unitHullMesh;
        private Mesh _convoyTruckMesh;
        private Mesh _shellMesh;
        private CivisAssetMeshRegistry _assetRegistry;
        private Material _playerUnitMat;
        private Material _aiUnitMat;
        private Material _convoyMat;
        private Material _shellMat;
        private SGModDraw _tacticalDraw;

        // Lazy WaterNavGrid baking state
        private bool _waterBakeStarted;
        private bool _waterBakeComplete;
        private float _cityReadyTime;
        private int _waterBakeRow;
        private SampledWaterField _waterField;
        private SampledShoreline _waterShore;

        private bool _tacticalOverlayDirty = true;
        private float _lastTacticalRedrawTime;
        private bool _disposed;

        private struct FireArcVisual
        {
            public Vector3 From;
            public Vector3 To;
            public Color Color;
            public float ExpiresAt;
        }

        public TandemAiCommander AiCommander { get; private set; }
        public CombinedArmsBattlefield Battlefield { get; private set; }
        public IAiFacilitySitePlanner SitePlanner { get; private set; }
        public TandemWorldTickReport LastAiTickReport { get; private set; }
        public CombinedArmsTickSummary LastCombatSummary { get; private set; }
        public bool WaterGridBaked => _waterBakeComplete;
        public int ActiveSmokeCount => _activeSmokeKeys.Count;
        internal bool ConvoyMaterialReady => _convoyMat != null;
        internal bool ShellMaterialReady => _shellMat != null;

        public void SetSitePlanner(IAiFacilitySitePlanner planner)
        {
            SitePlanner = planner;
        }

        public TandemWarfareBridge(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
        }

        public void InitializeForCity(
            LivingWorldController controller,
            TandemEconomyTrafficBridge econBridge,
            ITandemFacilityHost facilityBridge,
            TandemPersistenceState persisted)
        {
            if (controller == null || !controller.IsInitialized)
            {
                return;
            }

            _controller = controller;
            _econBridge = econBridge;
            _facilityBridge = facilityBridge;
            _cityReadyTime = Time.unscaledTime;
            _waterBakeStarted = false;
            _waterBakeComplete = false;
            _waterBakeRow = 0;
            _pendingDemolitionLots.Clear();
            _activeFireArcs.Clear();
            _polityTechTiers.Clear();
            _polityWcon.Clear();

            AiCommander = new TandemAiCommander();
            Battlefield = new CombinedArmsBattlefield(
                controller.World,
                vfxBudget: new VfxBudgetGovernor(VfxBudgetGovernor.DefaultMaxActiveVfx),
                urbanDamage: new UrbanDamageTracker());

            // Initialize per-polity tech tiers & WCON from persisted state or defaults
            foreach (uint pid in controller.World.Polities.Keys)
            {
                int tier = 1;
                if (persisted != null && persisted.PolityTechTiers != null
                    && persisted.PolityTechTiers.TryGetValue(pid, out int savedTier))
                {
                    tier = Math.Max(TandemAiCommander.MinTechTier, Math.Min(TandemAiCommander.MaxTechTier, savedTier));
                }
                _polityTechTiers[pid] = tier;

                WeaponsControlOrder wcon = WeaponsControlOrder.WeaponsFree;
                if (persisted != null && persisted.PolityWcon != null
                    && persisted.PolityWcon.TryGetValue(pid, out int savedWcon)
                    && Enum.IsDefined(typeof(WeaponsControlOrder), (byte)savedWcon))
                {
                    wcon = (WeaponsControlOrder)(byte)savedWcon;
                }
                _polityWcon[pid] = wcon;
                Battlefield.SetPolityWcon(pid, wcon);
            }

            _assetRegistry = CivisAssetMeshRegistry.AcquireShared(_mod);
            InitializeRenderResources();
            _tacticalOverlayDirty = true;

            _mod.Log("[CivisMetropolis] TandemWarfareBridge ready: polities=" + _polityTechTiers.Count
                + ", vfxCap=" + Battlefield.VfxBudget.MaxActiveVfx + ".");
        }

        public WeaponsControlOrder GetPlayerWcon()
        {
            return _polityWcon.TryGetValue(LivingWorldController.PlayerPolityId, out WeaponsControlOrder order)
                ? order
                : WeaponsControlOrder.WeaponsFree;
        }

        public int GetPolityTechTier(uint polityId)
        {
            return _polityTechTiers.TryGetValue(polityId, out int tier) ? tier : 1;
        }

        /// <summary>
        /// Captures per-lot structural HP from the live UrbanDamageTracker.
        /// </summary>
        public List<PersistedUrbanLotDamage> SnapshotUrbanDamage()
        {
            var result = new List<PersistedUrbanLotDamage>();
            if (Battlefield == null || Battlefield.UrbanDamage == null)
            {
                return result;
            }

            foreach (UrbanLotState lot in Battlefield.UrbanDamage.Lots.Values)
            {
                if (lot == null) continue;
                result.Add(new PersistedUrbanLotDamage
                {
                    LotId = lot.LotId,
                    OwnerPolityId = lot.OwnerPolityId,
                    TileX = lot.Tile.X,
                    TileY = lot.Tile.Y,
                    BaseOutputCapacity = lot.BaseOutputCapacity,
                    BaseHousingCapacity = lot.BaseHousingCapacity,
                    BaseSteelPartsCost = lot.BaseSteelPartsCost,
                    BaseLaborUnits = lot.BaseLaborUnits,
                    StructuralHpBp = lot.StructuralHpBp
                });
            }

            result.Sort((a, b) => a.LotId.CompareTo(b.LotId));
            return result;
        }

        /// <summary>
        /// Rehydrates structural HP into a fresh UrbanDamageTracker without emitting
        /// collapse events for lots that were already damaged before the save.
        /// </summary>
        public void RestoreUrbanDamage(List<PersistedUrbanLotDamage> savedLots)
        {
            if (savedLots == null || Battlefield == null || Battlefield.UrbanDamage == null)
            {
                return;
            }

            foreach (PersistedUrbanLotDamage lot in savedLots)
            {
                if (lot == null || lot.LotId <= 0 || Battlefield.UrbanDamage.TryGetLot(lot.LotId, out _))
                {
                    continue;
                }

                try
                {
                    UrbanLotState restoredLot = Battlefield.UrbanDamage.RegisterLot(
                        lot.LotId,
                        lot.OwnerPolityId,
                        new TileCoord(lot.TileX, lot.TileY),
                        Math.Max(0, lot.BaseOutputCapacity),
                        Math.Max(0, lot.BaseHousingCapacity),
                        Math.Max(0, lot.BaseSteelPartsCost),
                        Math.Max(0, lot.BaseLaborUnits));
                    restoredLot.RestoreStructuralHpBpForPersistence(lot.StructuralHpBp);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] Urban damage restore skipped for lot " + lot.LotId + ": " + ex.Message);
                }
            }
        }

        public WeaponsControlOrder CyclePlayerWcon()
        {
            WeaponsControlOrder cur = GetPlayerWcon();
            WeaponsControlOrder next;
            switch (cur)
            {
                case WeaponsControlOrder.WeaponsFree:
                    next = WeaponsControlOrder.WeaponsTight;
                    break;
                case WeaponsControlOrder.WeaponsTight:
                    next = WeaponsControlOrder.WeaponsHold;
                    break;
                default:
                    next = WeaponsControlOrder.WeaponsFree;
                    break;
            }

            uint playerId = LivingWorldController.PlayerPolityId;
            _polityWcon[playerId] = next;
            Battlefield?.SetPolityWcon(playerId, next);
            return next;
        }

        /// <summary>
        /// Produces a combined-arms unit for the Player under strict rule symmetry
        /// (requires built facility, real integer funds, and FIFO SteelParts/Fuel/Munitions).
        /// </summary>
        public bool TryProducePlayerUnit(CombinedArmsUnitRole role, out string message)
        {
            message = string.Empty;
            if (_controller == null || !_controller.IsInitialized || _econBridge == null || _econBridge.Engine == null)
            {
                message = "Warfare engine not ready.";
                return false;
            }

            uint playerId = LivingWorldController.PlayerPolityId;
            if (!_controller.World.Polities.TryGetValue(playerId, out PolityState player))
            {
                message = "Player polity missing.";
                return false;
            }

            Dictionary<AiStructureRole, int> structureCounts = CountPolityStructures(playerId);
            int techTier = GetPolityTechTier(playerId);
            bool hasCoast = HasCoastalFacility(playerId);
            uint homeSiteId = player.HqSiteId;

            bool ok = TandemAiCommander.TryCommitUnitProduction(
                _controller.World,
                playerId,
                homeSiteId,
                role,
                structureCounts,
                techTier,
                hasCoast,
                _controller.World.CurrentTick,
                out UnitGroupState spawned,
                out string reason);

            if (!ok)
            {
                UnitProductionSpec spec = TandemAiCommander.GetUnitSpec(role);
                message = "Cannot produce " + role + " (" + reason + "; requires " + spec.RequiredStructure + ", T" + spec.MinTechTier + ").";
                return false;
            }

            Battlefield?.EnsureLandUnit(spawned.UnitId);
            _tacticalOverlayDirty = true;
            message = "Produced " + role + " (Unit #" + spawned.UnitId + ") at " + player.Name + ".";
            return true;
        }

        /// <summary>
        /// Incremental main-thread WaterNavGrid baking (waits for TerrainMaskMap._.WaterDataReady,
        /// probes 8 rows/frame using O(1) GetWaterDepthAtWorldPosition across dynamic SG.WORLD_SIZE).
        /// Also clears single-frame _pendingDemolitionLots double-destroy guard.
        /// </summary>
        public void PumpWaterNavGridBake()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            // Clear previous frame's demolition guard (WaitForEndOfFrame has now completed)
            if (_pendingDemolitionLots.Count > 0)
            {
                _pendingDemolitionLots.Clear();
            }

            if (_waterBakeComplete)
            {
                return;
            }

            bool ready = TerrainMaskMap._ != null && TerrainMaskMap._.WaterDataReady;
            bool timedOut = (Time.unscaledTime - _cityReadyTime) >= WaterReadyFallbackSeconds;
            if (!ready && !timedOut)
            {
                return;
            }

            if (!_waterBakeStarted)
            {
                _waterBakeStarted = true;
                _waterBakeRow = 0;
                _waterField = new SampledWaterField(NavalConstants.CellSizeCm);
                _waterShore = new SampledShoreline(NavalConstants.CellSizeCm);
            }

            float worldSize = SG.WORLD_SIZE > 0
                ? SG.WORLD_SIZE
                : (_controller.Bounds != null ? _controller.Bounds.WorldSizeMeters : MapBoundsSnapshot.VanillaWorldSizeMeters);
            float halfWorld = SG.HALFWORLD > 0 ? SG.HALFWORLD : worldSize * 0.5f;
            float cellStep = worldSize / WaterGridResolution;

            int rowsThisFrame = 8;
            int endRow = Math.Min(WaterGridResolution, _waterBakeRow + rowsThisFrame);

            for (int r = _waterBakeRow; r < endRow; r++)
            {
                float wz = -halfWorld + (r + 0.5f) * cellStep;
                for (int c = 0; c < WaterGridResolution; c++)
                {
                    float wx = -halfWorld + (c + 0.5f) * cellStep;
                    float depthMeters = ProbeWaterDepthMeters(new Vector3(wx, 0f, wz));
                    if (depthMeters > 0.1f)
                    {
                        int depthCm = Mathf.Clamp(Mathf.RoundToInt(depthMeters * 100f), 10, 50000);
                        _waterField.Set(new NavalCellCoord(c, r), depthCm);
                    }
                }
            }

            _waterBakeRow = endRow;
            if (_waterBakeRow >= WaterGridResolution)
            {
                var waterGrid = new WaterNavGrid(
                    WaterGridResolution,
                    WaterGridResolution,
                    _waterField,
                    _waterShore,
                    NavalConstants.CellSizeCm);
                _controller.World.AttachNavy(waterGrid, _controller.World.Inventory);
                _waterBakeComplete = true;
                _mod.Log("[CivisMetropolis] WaterNavGrid baked lazily (" + WaterGridResolution + "x" + WaterGridResolution
                    + ", worldSize=" + Mathf.RoundToInt(worldSize) + "m, waterDataReady=" + ready + ").");
            }
        }

        /// <summary>
        /// Steps TandemAiCommander for all autonomous AI polities, executes emitted orders under
        /// strict integer rule symmetry, ticks CombinedArmsBattlefield, and processes urban collapses.
        /// </summary>
        public void StepDay()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized || AiCommander == null || Battlefield == null)
            {
                return;
            }

            if (!_controller.SandboxSettings.AiAutonomyEnabled)
            {
                LastCombatSummary = Battlefield.TickCombinedArms(_controller.World.CurrentTick);
                ProcessUrbanCollapses();
                return;
            }

            var personalities = new Dictionary<uint, PolityPersonality>();
            foreach (KeyValuePair<uint, PolitySettlementState> kv in _controller.SettlementStates)
            {
                personalities[kv.Key] = kv.Value.Personality;
            }

            LastAiTickReport = AiCommander.AdvanceTandemWorldTick(
                _controller.World,
                _controller.Grid,
                lordPlanner: null,
                tick: _controller.World.CurrentTick,
                advanceDiplomacyDay: false,
                personalities: personalities,
                techTiers: _polityTechTiers);

            foreach (KeyValuePair<uint, List<AiActionOrder>> kv in LastAiTickReport.OrdersByPolity)
            {
                ExecuteAiOrders(kv.Key, kv.Value);
            }

            LastCombatSummary = Battlefield.TickCombinedArms(_controller.World.CurrentTick);
            ProcessUrbanCollapses();
            _tacticalOverlayDirty = true;
        }

        /// <summary>
        /// Zero-GC LateUpdate rendering: draws active combat units, convoys, and shells via
        /// Graphics.RenderMeshInstanced (cloned Assets._.construction with _Tint + enableInstancing = true)
        /// and refreshes SGModDraw tactical overlays (Radar/SAM rings, convoy routes, fire arcs).
        /// </summary>
        public void RenderFrame()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            Camera cam = Metropolis_Camera.cam;
            if (cam == null)
            {
                return;
            }

            float worldSpan = SG.WORLD_SIZE > 0 ? SG.WORLD_SIZE : 8192f;
            var bounds = new Bounds(Vector3.zero, new Vector3(worldSpan, 2000f, worldSpan));

            // 1. Gather combat units into pre-allocated Player / AI Matrix4x4 buckets (zero GC)
            int playerCount = 0;
            int aiCount = 0;
            foreach (UnitGroupState unit in _controller.World.Units.Values)
            {
                if (unit.HealthBp <= 0)
                {
                    continue;
                }

                Vector3 pos = ResolveUnitWorldPos(unit);
                Vector3 scale = ResolveUnitScale(unit);
                Matrix4x4 trs = Matrix4x4.TRS(pos, Quaternion.identity, scale);

                if (unit.PolityId == LivingWorldController.PlayerPolityId)
                {
                    if (playerCount < MaxInstancedBucket)
                    {
                        _unitMatricesPlayer[playerCount++] = trs;
                    }
                }
                else
                {
                    if (aiCount < MaxInstancedBucket)
                    {
                        _unitMatricesAi[aiCount++] = trs;
                    }
                }
            }

            if (playerCount > 0 && _unitHullMesh != null && _playerUnitMat != null)
            {
                var rp = new RenderParams(_playerUnitMat)
                {
                    camera = cam,
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true
                };
                Graphics.RenderMeshInstanced(in rp, _unitHullMesh, 0, _unitMatricesPlayer, playerCount);
            }

            if (aiCount > 0 && _unitHullMesh != null && _aiUnitMat != null)
            {
                var rp = new RenderParams(_aiUnitMat)
                {
                    camera = cam,
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true
                };
                Graphics.RenderMeshInstanced(in rp, _unitHullMesh, 0, _unitMatricesAi, aiCount);
            }

            // 2. Gather active convoys into pre-allocated Matrix4x4 bucket (zero GC)
            int convoyCount = 0;
            foreach (SliceConvoyState convoy in _controller.World.Convoys.Values)
            {
                if (convoy.Status != ConvoyStatus.InTransit && convoy.Status != ConvoyStatus.Held)
                {
                    continue;
                }

                if (TryComputeConvoyWorldPos(convoy, out Vector3 cPos, out Quaternion cRot)
                    && convoyCount < MaxInstancedBucket)
                {
                    _convoyMatrices[convoyCount++] = Matrix4x4.TRS(cPos, cRot, new Vector3(4.5f, 3.2f, 9.5f));
                }
            }

            if (convoyCount > 0 && _convoyTruckMesh != null && _convoyMat != null)
            {
                var rp = new RenderParams(_convoyMat)
                {
                    camera = cam,
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true
                };
                Graphics.RenderMeshInstanced(in rp, _convoyTruckMesh, 0, _convoyMatrices, convoyCount);
            }

            // 3. Render active glowing shells along fire arcs (zero GC)
            float now = Time.unscaledTime;
            int shellCount = 0;
            for (int i = _activeFireArcs.Count - 1; i >= 0; i--)
            {
                FireArcVisual arc = _activeFireArcs[i];
                if (now >= arc.ExpiresAt)
                {
                    _activeFireArcs.RemoveAt(i);
                    _tacticalOverlayDirty = true;
                    continue;
                }

                if (shellCount < MaxInstancedBucket)
                {
                    float t = Mathf.Clamp01(1f - (arc.ExpiresAt - now) / 4f);
                    Vector3 p = Vector3.Lerp(arc.From, arc.To, t);
                    p.y += Mathf.Sin(t * Mathf.PI) * 65f;
                    _shellMatrices[shellCount++] = Matrix4x4.TRS(p, Quaternion.identity, new Vector3(2.2f, 2.2f, 2.2f));
                }
            }

            if (shellCount > 0 && _shellMesh != null && _shellMat != null)
            {
                var rp = new RenderParams(_shellMat)
                {
                    camera = cam,
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false
                };
                Graphics.RenderMeshInstanced(in rp, _shellMesh, 0, _shellMatrices, shellCount);
            }

            // 4. Refresh SGModDraw tactical rings (Radar, SAM, convoy routes, fire arcs) gently
            if (_tacticalOverlayDirty || (now - _lastTacticalRedrawTime) > 1.0f)
            {
                RedrawTacticalOverlay();
                _tacticalOverlayDirty = false;
                _lastTacticalRedrawTime = now;
            }
        }

        public Dictionary<uint, int> SnapshotTechTiers()
        {
            return new Dictionary<uint, int>(_polityTechTiers);
        }

        public Dictionary<uint, int> SnapshotWcon()
        {
            var dict = new Dictionary<uint, int>();
            foreach (KeyValuePair<uint, WeaponsControlOrder> kv in _polityWcon)
            {
                dict[kv.Key] = (int)kv.Value;
            }
            return dict;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_assetRegistry != null)
            {
                _playerUnitMat = null;
                _aiUnitMat = null;
                _unitHullMesh = null;
                _assetRegistry.Release();
                _assetRegistry = null;
            }

            for (int i = 0; i < _activeSmokeKeys.Count; i++)
            {
                try { Smoke.Unregister(_activeSmokeKeys[i]); } catch { }
            }
            _activeSmokeKeys.Clear();

            if (_tacticalDraw != null)
            {
                try { _tacticalDraw.Dispose(); } catch { }
                _tacticalDraw = null;
            }

            DestroyUnityObject(ref _playerUnitMat);
            DestroyUnityObject(ref _aiUnitMat);
            DestroyUnityObject(ref _convoyMat);
            DestroyUnityObject(ref _shellMat);
            DestroyUnityObject(ref _unitHullMesh);
            DestroyUnityObject(ref _convoyTruckMesh);
            DestroyUnityObject(ref _shellMesh);

            _pendingDemolitionLots.Clear();
            _activeFireArcs.Clear();
            _polityTechTiers.Clear();
            _polityWcon.Clear();
            Battlefield = null;
            AiCommander = null;
            _controller = null;
            _econBridge = null;
            _facilityBridge = null;
        }

        private void ExecuteAiOrders(uint polityId, List<AiActionOrder> orders)
        {
            if (orders == null || orders.Count == 0 || _econBridge == null || _econBridge.Engine == null)
            {
                return;
            }

            int executed = 0;
            for (int i = 0; i < orders.Count && executed < 3; i++)
            {
                AiActionOrder order = orders[i];
                switch (order.Kind)
                {
                    case AiActionKind.BuildStructure:
                        if (order.StructureRole.HasValue && TryExecuteAiBuildStructure(polityId, order))
                        {
                            executed++;
                        }
                        break;

                    case AiActionKind.UpgradeTechTier:
                        if (TryExecuteAiTechUpgrade(polityId, order))
                        {
                            executed++;
                        }
                        break;

                    case AiActionKind.ProduceUnit:
                        if (order.UnitRole.HasValue && TryExecuteAiProduceUnit(polityId, order.UnitRole.Value))
                        {
                            executed++;
                        }
                        break;

                    case AiActionKind.ClaimFrontierTile:
                        if (order.HasTargetTile && _controller.TryClaimAdjacentTile(
                            polityId,
                            order.TargetTile,
                            t => _mod.SettlementBuilder == null || _mod.SettlementBuilder.IsTileDryLand(_controller.Grid, t),
                            chargeCivisLedger: true,
                            out _,
                            out _))
                        {
                            executed++;
                        }
                        break;

                    case AiActionKind.FireArtillerySupport:
                    case AiActionKind.LaunchStrikeSortie:
                        if (order.HasTargetTile)
                        {
                            EmitFireArcVisual(polityId, order.TargetTile);
                            executed++;
                        }
                        break;
                }
            }
        }

        private bool TryExecuteAiTechUpgrade(uint polityId, AiActionOrder order)
        {
            if (order.TargetTechTier <= GetPolityTechTier(polityId)
                || order.TargetTechTier > TandemAiCommander.MaxTechTier
                || !_controller.World.Polities.TryGetValue(polityId, out PolityState polity)
                || polity.HqSiteId == 0u)
            {
                return false;
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            string siteKey = "site:" + polity.HqSiteId.ToString(CultureInfo.InvariantCulture);
            long cashCost = Math.Max(0L, order.TreasuryCostMinor);
            int steelCost = (int)Math.Max(0L, order.SteelPartsCost);

            long ledgerCash = _controller.World.Ledger.Balance(ownerKey, "cash");
            long steelAvailable = _controller.World.Inventory.Available("construction_materials", ownerKey, siteKey);
            if (ledgerCash < cashCost || steelAvailable < steelCost)
            {
                return false;
            }

            if (steelCost > 0)
            {
                CivisConsumeResult consumed = _controller.World.Inventory.Consume(
                    "construction_materials", steelCost, ownerKey, siteKey);
                if (consumed.CostMinor > 0L)
                {
                    _controller.World.Ledger.Post(
                        ownerKey, "expense", "inventory", consumed.CostMinor,
                        "tech_upgrade_materials:T" + order.TargetTechTier.ToString(CultureInfo.InvariantCulture),
                        _controller.World.CurrentTick);
                }
            }

            if (cashCost > 0L)
            {
                _controller.World.Ledger.Post(
                    ownerKey, "expense", "cash", cashCost,
                    "tech_upgrade_cash:T" + order.TargetTechTier.ToString(CultureInfo.InvariantCulture),
                    _controller.World.CurrentTick);
                polity.TreasuryMinor = _controller.World.Ledger.Balance(ownerKey, "cash");
            }

            _controller.World.AssertAllInvariants();
            _polityTechTiers[polityId] = order.TargetTechTier;
            return true;
        }

        private bool TryExecuteAiBuildStructure(uint polityId, AiActionOrder order)
        {
            if (_facilityBridge == null || _econBridge == null || _econBridge.Engine == null)
            {
                return false;
            }

            if (!_controller.World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                return false;
            }

            string structureId = order.StructureRole.Value.ToString();
            TileCoord tile = order.HasTargetTile ? order.TargetTile : ResolvePolityHqTile(polityId);
            Vector3 worldHint = Vector3.zero;
            bool hasWorldHint = false;
            if (SitePlanner != null
                && SitePlanner.TrySelectFacilitySite(_controller, polityId, order, out TileCoord plannedTile, out Vector3 plannedHint))
            {
                tile = plannedTile;
                worldHint = plannedHint;
                hasWorldHint = true;
            }

            bool isCoastal = _facilityBridge.IsTileCoastal(_controller.Grid, tile);
            if (!_facilityBridge.MergedCatalog.IsBuildable(structureId, isCoastal, out _)
                || !_facilityBridge.MergedCatalog.TryGet(structureId, out InfrastructureDefinition def))
            {
                return false;
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            long buildCost = Math.Max(0L, def.BuildCostMinor);
            long ledgerCash = _controller.World.Ledger.Balance(ownerKey, "cash");
            if (ledgerCash < buildCost)
            {
                return false;
            }

            uint siteId = 2000u;
            foreach (uint existing in _controller.World.Sites.Keys)
            {
                if (existing >= siteId) siteId = existing + 1u;
            }

            try
            {
                uint hub = _econBridge.FindPolitySupplyDepotOrHq(polityId);
                FacilityInstance fac = _econBridge.Engine.RegisterFacility(
                    polityId: polityId,
                    siteId: siteId,
                    structureId: structureId,
                    displayName: "Polity #" + polityId + " " + structureId,
                    tile: tile,
                    isCoastal: isCoastal,
                    roadDistanceToHousingMeters: 450,
                    accessRoadEdgeId: string.Empty,
                    primarySupplyDepotSiteId: hub,
                    alreadyConstructed: false);

                if (hasWorldHint && _controller.World.Sites.TryGetValue(siteId, out BaseSiteState siteState))
                {
                    siteState.WorldPosition = new Vec3(worldHint.x, worldHint.y, worldHint.z);
                }

                if (buildCost > 0L)
                {
                    _controller.World.Ledger.Post(
                        ownerKey, "expense", "cash", buildCost,
                        "facility_build:" + structureId,
                        _controller.World.CurrentTick);
                    polity.TreasuryMinor = _controller.World.Ledger.Balance(ownerKey, "cash");
                }

                _controller.World.AssertAllInvariants();
                _econBridge.ConnectFacilityToRoadGraph(fac);

                Color col = new Color(0.82f, 0.32f, 0.25f, 1f);
                if (ColorUtility.TryParseHtmlString(polity.ColorHex, out Color parsed))
                {
                    col = parsed;
                }
                _facilityBridge.RenderFacilityVisual(fac, _controller.Grid, col);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryExecuteAiProduceUnit(uint polityId, CombinedArmsUnitRole role)
        {
            if (!_controller.World.Polities.TryGetValue(polityId, out PolityState polity) || polity.HqSiteId == 0u)
            {
                return false;
            }

            Dictionary<AiStructureRole, int> counts = CountPolityStructures(polityId);
            bool ok = TandemAiCommander.TryCommitUnitProduction(
                _controller.World,
                polityId,
                polity.HqSiteId,
                role,
                counts,
                GetPolityTechTier(polityId),
                HasCoastalFacility(polityId),
                _controller.World.CurrentTick,
                out UnitGroupState unit,
                out _);

            if (ok && unit != null)
            {
                Battlefield?.EnsureLandUnit(unit.UnitId);
            }

            return ok;
        }

        private void EmitFireArcVisual(uint attackerPolityId, TileCoord targetTile)
        {
            Vec3 fromV = _controller.Grid.TileToWorldCenter(ResolvePolityHqTile(attackerPolityId));
            Vec3 toV = _controller.Grid.TileToWorldCenter(targetTile);

            Vector3 from = new Vector3(fromV.X, SafeGroundHeight(fromV.X, fromV.Z) + 4f, fromV.Z);
            Vector3 to = new Vector3(toV.X, SafeGroundHeight(toV.X, toV.Z) + 4f, toV.Z);

            long distMeters = (long)Vector3.Distance(from, to);
            VfxBudgetDecision decision = Battlefield.VfxBudget.TrySpawn(
                new VfxSpawnRequest(VfxCategory.Tracer, distMeters, 12, attackerPolityId, (long)(to.x * 100f), (long)(to.z * 100f)),
                _controller.World.CurrentTick);

            if (decision.Accepted)
            {
                _activeFireArcs.Add(new FireArcVisual
                {
                    From = from,
                    To = to,
                    Color = new Color(1f, 0.55f, 0.15f, 0.95f),
                    ExpiresAt = Time.unscaledTime + 4f
                });
            }
        }

        private void ProcessUrbanCollapses()
        {
            if (Battlefield == null)
            {
                return;
            }

            List<LotCollapseEvent> collapses = Battlefield.UrbanDamage.DrainCollapseEvents();
            if (collapses == null || collapses.Count == 0)
            {
                return;
            }

            LotUnit[] lots = LotManager.lots;
            if (lots == null)
            {
                return;
            }

            for (int i = 0; i < collapses.Count; i++)
            {
                int lotId = collapses[i].LotId;
                if ((uint)lotId >= (uint)lots.Length)
                {
                    continue;
                }

                LotUnit lot = lots[lotId];
                TryDestroyBuildingAt(lot);
            }
        }

        /// <summary>
        /// T1 verified double-destroy-safe urban lot collapse via SGModEdit.TryRemoveLot
        /// + native GPU-instanced Smoke.Register governed by VfxBudgetGovernor!
        /// </summary>
        public bool TryDestroyBuildingAt(LotUnit lot)
        {
            if (lot == null || lot.data == null)
            {
                return false;
            }

            int idx = lot.data.lotIndex;
            if (idx < 0 || !_pendingDemolitionLots.Add(idx))
            {
                return false;
            }

            Vector3 rubblePos = lot.data.center;
            rubblePos.y = lot.data.height;

            if (!SGModEdit.TryRemoveLot(lot, out _))
            {
                _pendingDemolitionLots.Remove(idx);
                return false;
            }

            SpawnGovernedBattleSmoke(rubblePos);
            return true;
        }

        private void SpawnGovernedBattleSmoke(Vector3 pos)
        {
            if (Battlefield == null)
            {
                return;
            }

            Camera cam = Metropolis_Camera.cam;
            long dist = cam != null ? (long)Vector3.Distance(cam.transform.position, pos) : 250L;
            VfxBudgetDecision decision = Battlefield.VfxBudget.TrySpawn(
                new VfxSpawnRequest(VfxCategory.AmbientSmoke, dist, 60, 0u, (long)(pos.x * 100f), (long)(pos.z * 100f)),
                _controller.World.CurrentTick);

            if (!decision.Accepted)
            {
                return;
            }

            try
            {
                // Cap registered smoke plumes strictly to VfxBudgetGovernor.MaxActiveVfx
                if (_activeSmokeKeys.Count >= Battlefield.VfxBudget.MaxActiveVfx)
                {
                    object oldest = _activeSmokeKeys[0];
                    _activeSmokeKeys.RemoveAt(0);
                    try { Smoke.Unregister(oldest); } catch { }
                }

                object ownerKey = new object();
                Smoke.Register(ownerKey, pos, 5); // space 5 = medium dark battle smoke
                _activeSmokeKeys.Add(ownerKey);
            }
            catch
            {
                // Safe if Smoke singleton unavailable
            }
        }

        private void RedrawTacticalOverlay()
        {
            if (_tacticalDraw == null)
            {
                try { _tacticalDraw = new SGModDraw(); } catch { return; }
            }

            _tacticalDraw.Clear();

            // 1. Radar detection rings & SAM engagement rings for built facilities
            if (_econBridge != null && _econBridge.Engine != null && _facilityBridge != null)
            {
                foreach (FacilityInstance fac in _econBridge.Engine.Facilities.Values)
                {
                    if (!_facilityBridge.MergedCatalog.TryGet(fac.StructureId, out InfrastructureDefinition def))
                    {
                        continue;
                    }

                    Vec3 c = _controller.Grid.TileToWorldCenter(fac.Tile);
                    Vector3 center = new Vector3(c.X, SafeGroundHeight(c.X, c.Z) + 2.5f, c.Z);

                    if (def.DetectionRadiusMeters > 0)
                    {
                        _tacticalDraw.Circle(center, def.DetectionRadiusMeters, new Color(0.20f, 0.85f, 0.95f, 0.55f), width: 1.5f);
                    }

                    if (def.DefenseRadiusMeters > 0)
                    {
                        _tacticalDraw.Circle(center, def.DefenseRadiusMeters, new Color(0.95f, 0.30f, 0.25f, 0.65f), width: 2.0f);
                    }
                }
            }

            // 2. Active convoy route lines
            foreach (SliceConvoyState convoy in _controller.World.Convoys.Values)
            {
                if (convoy.Status != ConvoyStatus.InTransit && convoy.Status != ConvoyStatus.Held)
                {
                    continue;
                }

                if (_controller.World.Sites.TryGetValue(convoy.OriginSiteId, out BaseSiteState fromSite)
                    && _controller.World.Sites.TryGetValue(convoy.DestSiteId, out BaseSiteState toSite))
                {
                    Vec3 a = _controller.Grid.TileToWorldCenter(fromSite.Tile);
                    Vec3 b = _controller.Grid.TileToWorldCenter(toSite.Tile);
                    Vector3 pa = new Vector3(a.X, SafeGroundHeight(a.X, a.Z) + 3f, a.Z);
                    Vector3 pb = new Vector3(b.X, SafeGroundHeight(b.X, b.Z) + 3f, b.Z);
                    Color routeCol = convoy.Status == ConvoyStatus.Held
                        ? new Color(1f, 0.25f, 0.25f, 0.8f)
                        : new Color(0.95f, 0.80f, 0.20f, 0.75f);
                    _tacticalDraw.Line(pa, pb, routeCol, width: 2.2f);
                }
            }

            // 3. Active tactical fire arcs
            for (int i = 0; i < _activeFireArcs.Count; i++)
            {
                FireArcVisual arc = _activeFireArcs[i];
                Vector3 mid = (arc.From + arc.To) * 0.5f + Vector3.up * 65f;
                _tacticalDraw.Line(arc.From, mid, arc.Color, width: 2.5f);
                _tacticalDraw.Line(mid, arc.To, arc.Color, width: 2.5f);
            }
        }

        private void InitializeRenderResources()
        {
            CivisAssetMeshRegistry cleanRoom = _assetRegistry;
            _unitHullMesh = cleanRoom != null && cleanRoom.PrimaryUnitMesh != null
                ? cleanRoom.PrimaryUnitMesh
                : BuildBoxMesh("CivisUnitHullMesh", 1f, 1f, 1f);
            _convoyTruckMesh = BuildBoxMesh("CivisConvoyMesh", 1f, 1f, 1f);
            _shellMesh = BuildBoxMesh("CivisShellMesh", 1f, 1f, 1f);

            Material template = Assets._ != null ? Assets._.construction : null;
            if (cleanRoom != null && cleanRoom.PlayerMaterial != null && cleanRoom.AiMaterial != null)
            {
                _playerUnitMat = cleanRoom.PlayerMaterial;
                _aiUnitMat = cleanRoom.AiMaterial;
            }
            else if (template != null)
            {
                _playerUnitMat = CreateInstancedTintedMaterial(template, "CivisUnitMat_Player", new Color(0.18f, 0.52f, 0.96f, 1f));
                _aiUnitMat = CreateInstancedTintedMaterial(template, "CivisUnitMat_AI", new Color(0.88f, 0.26f, 0.22f, 1f));
            }

            // Convoy and shell materials are needed even when clean-room unit materials
            // load; they are independent of that branch and must never stay null.
            if (template != null)
            {
                if (_convoyMat == null)
                {
                    _convoyMat = CreateInstancedTintedMaterial(template, "CivisConvoyMat", new Color(0.95f, 0.78f, 0.22f, 1f));
                }
                if (_shellMat == null)
                {
                    _shellMat = CreateInstancedTintedMaterial(template, "CivisShellMat", new Color(2.2f, 1.1f, 0.25f, 1f));
                }
            }
        }

        private static Material CreateInstancedTintedMaterial(Material template, string name, Color tint)
        {
            Material mat = TandemFacilityBridge.CreateTintedMaterial(template, name, clearTexture: true);
            int propId = TandemFacilityBridge.ResolveColorPropertyId(mat);
            mat.SetColor(propId, tint);
            return mat;
        }

        private Dictionary<AiStructureRole, int> CountPolityStructures(uint polityId)
        {
            var counts = new Dictionary<AiStructureRole, int>();
            if (_econBridge == null || _econBridge.Engine == null)
            {
                return counts;
            }

            foreach (FacilityInstance fac in _econBridge.Engine.Facilities.Values)
            {
                if (fac.PolityId != polityId || !fac.IsOperational)
                {
                    continue;
                }

                if (Enum.TryParse(fac.StructureId, ignoreCase: true, out AiStructureRole role))
                {
                    counts.TryGetValue(role, out int cur);
                    counts[role] = cur + 1;
                }
            }

            return counts;
        }

        private bool HasCoastalFacility(uint polityId)
        {
            if (_econBridge == null || _econBridge.Engine == null)
            {
                return false;
            }

            foreach (FacilityInstance fac in _econBridge.Engine.Facilities.Values)
            {
                if (fac.PolityId == polityId && fac.IsCoastal)
                {
                    return true;
                }
            }

            return false;
        }

        private TileCoord ResolvePolityHqTile(uint polityId)
        {
            if (_controller.World.Polities.TryGetValue(polityId, out PolityState p)
                && _controller.World.Sites.TryGetValue(p.HqSiteId, out BaseSiteState hq))
            {
                return hq.Tile;
            }
            return default(TileCoord);
        }

        private Vector3 ResolveUnitWorldPos(UnitGroupState unit)
        {
            Vec3 center = _controller.Grid.TileToWorldCenter(unit.Tile);
            float ox = ((int)(unit.UnitId % 5u) - 2) * 14f;
            float oz = ((int)((unit.UnitId / 5u) % 5u) - 2) * 14f;
            float wx = center.X + ox;
            float wz = center.Z + oz;
            float wy = SafeGroundHeight(wx, wz) + (unit.Domain == Domain.Air ? 65f : 2.2f);
            return new Vector3(wx, wy, wz);
        }

        private static Vector3 ResolveUnitScale(UnitGroupState unit)
        {
            switch (unit.Domain)
            {
                case Domain.Air: return new Vector3(7f, 2f, 9f);
                case Domain.Sea: return new Vector3(6f, 3.5f, 16f);
                default: return new Vector3(5f, 3.2f, 8.5f);
            }
        }

        private bool TryComputeConvoyWorldPos(SliceConvoyState convoy, out Vector3 pos, out Quaternion rot)
        {
            pos = Vector3.zero;
            rot = Quaternion.identity;

            if (!_controller.World.Sites.TryGetValue(convoy.OriginSiteId, out BaseSiteState fromSite)
                || !_controller.World.Sites.TryGetValue(convoy.DestSiteId, out BaseSiteState toSite))
            {
                return false;
            }

            Vec3 a = _controller.Grid.TileToWorldCenter(fromSite.Tile);
            Vec3 b = _controller.Grid.TileToWorldCenter(toSite.Tile);
            float t = Mathf.Clamp01((Time.unscaledTime * 0.08f + (convoy.ConvoyId % 10u) * 0.1f) % 1f);
            float wx = Mathf.Lerp(a.X, b.X, t);
            float wz = Mathf.Lerp(a.Z, b.Z, t);
            float wy = SafeGroundHeight(wx, wz) + 2f;
            pos = new Vector3(wx, wy, wz);

            Vector3 dir = new Vector3(b.X - a.X, 0f, b.Z - a.Z);
            if (dir.sqrMagnitude > 0.01f)
            {
                rot = Quaternion.LookRotation(dir.normalized, Vector3.up);
            }
            return true;
        }

        private static float ProbeWaterDepthMeters(Vector3 pos)
        {
            try
            {
                if (TerrainMaskMap._ != null && TerrainMaskMap._.WaterDataReady)
                {
                    float d = TerrainMaskMap._.GetWaterDepthAtWorldPosition(pos);
                    if (d > 0f)
                    {
                        return d;
                    }
                }

                float groundY = SafeGroundHeight(pos.x, pos.z);
                float sea = FloraMatrix.oceanLevel;
                if (groundY < sea)
                {
                    return sea - groundY;
                }
            }
            catch
            {
                // Ignore early terrain queries
            }

            return 0f;
        }

        private static Mesh BuildBoxMesh(string name, float sx, float sy, float sz)
        {
            float hx = sx * 0.5f;
            float hy = sy * 0.5f;
            float hz = sz * 0.5f;

            Vector3[] verts =
            {
                new Vector3(-hx, -hy, -hz), new Vector3( hx, -hy, -hz), new Vector3( hx,  hy, -hz), new Vector3(-hx,  hy, -hz),
                new Vector3(-hx, -hy,  hz), new Vector3( hx, -hy,  hz), new Vector3( hx,  hy,  hz), new Vector3(-hx,  hy,  hz)
            };

            int[] tris =
            {
                0, 2, 1, 0, 3, 2,
                5, 7, 4, 5, 6, 7,
                4, 3, 0, 4, 7, 3,
                1, 6, 5, 1, 2, 6,
                3, 6, 2, 3, 7, 6,
                4, 1, 5, 4, 0, 1
            };

            var mesh = new Mesh { name = name };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static float SafeGroundHeight(float x, float z)
        {
            try { return SGModEdit.GroundHeight(new Vector3(x, 0f, z)); }
            catch { return 0f; }
        }

        private static void DestroyUnityObject<T>(ref T obj) where T : UnityEngine.Object
        {
            if (obj != null)
            {
                try { UnityEngine.Object.Destroy(obj); } catch { }
                obj = null;
            }
        }
    }
}
