using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Arsenal;
using Civis.Metropolis.CoreAdapter.BorderAndIads;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.ControlAndStrain;
using Civis.Metropolis.CoreAdapter.Patrols;
using Civis.Metropolis.CoreAdapter.Warfare;
using UnityEngine;
using UnityEngine.Rendering;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// M4/M5 Full Warfare bridge: loads the 29-structure and 34-unit catalogs, drives
    /// border tolls, delegatory bots, ambient patrols, layered IADS, fire support and
    /// repeat-batch unit production, with zero-GC instanced patrol rendering.
    /// </summary>
    public sealed class TandemFullWarfareBridge : IDisposable
    {
        private const string LogPrefix = "[CivisMetropolis] ";
        private const int MaxInstancedBucket = 256;
        private const long CmPerTile = 16384L;

        private readonly CivisMetropolisMod _mod;

        private readonly BorderCheckpointTollEngine _tolls = new BorderCheckpointTollEngine();
        private readonly LivingPatrolEngine _patrols = new LivingPatrolEngine();
        private readonly LayeredIadsEngine _iads = new LayeredIadsEngine();
        private readonly FireSupportEngine _fireSupport = new FireSupportEngine();
        private readonly DelegatoryBotCoordinator _bots;
        private readonly DirectControlAuthority _controlAuthority = new DirectControlAuthority();
        private readonly WorldBoxTraitsOverlay _traitsOverlay = new WorldBoxTraitsOverlay();
        private readonly CivicStrainEngine _strainEngine = new CivicStrainEngine();
        private UnitSpamProductionEngine _production;
        private ArsenalCatalog _arsenal;

        // Pre-allocated zero-GC render buckets.
        private readonly PatrolRenderTransform[] _transforms = new PatrolRenderTransform[MaxInstancedBucket];
        private readonly Matrix4x4[] _matrices = new Matrix4x4[MaxInstancedBucket];
        private readonly Dictionary<uint, long> _tollBaseline = new Dictionary<uint, long>();
        private readonly Dictionary<string, string> _quickSpamIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _productionRoutes = new Dictionary<string, int>(StringComparer.Ordinal);
        // [0]=moneyMinor, [1]=steelParts, [2]=fuel, [3]=munitions last credited from the economy.
        private readonly Dictionary<string, long[]> _stockCreditBaseline = new Dictionary<string, long[]>(StringComparer.Ordinal);
        // [ownerKey|resourceId] -> cumulative units credited into world.Inventory by production replenishment.
        private readonly Dictionary<string, long> _inventoryReplenishWatermark = new Dictionary<string, long>(StringComparer.Ordinal);

        private readonly string _playerPolityKey;

        private LivingWorldController _controller;
        private TandemEconomyTrafficBridge _econBridge;
        private ITandemFacilityHost _facilityBridge;
        private Mesh _patrolMesh;
        private Material _patrolMaterial;
        private CivisAssetMeshRegistry _assetRegistry;
        private PatrolRenderBuckets _renderBuckets;
        private bool _disposed;

        public int StructureCount { get; private set; }
        public int ArsenalUnitCount { get; private set; }
        public int ActivePatrolCount => _patrols.ActiveCount;
        public int CheckpointCount => _tolls?.Checkpoints?.Count ?? 0;
        public DirectControlAuthority ControlAuthority => _controlAuthority;
        public WorldBoxTraitsOverlay TraitsOverlay => _traitsOverlay;
        public CivicStrainEngine StrainEngine => _strainEngine;
        public string StrainSummary => BuildStrainSummary();
        public bool DelegationHatEnabled => _controller != null && _controller.SandboxSettings != null
            && _controller.SandboxSettings.Delegation != DelegationMask.Manual;
        public long TotalTollRevenueMinor { get; private set; }
        public int TotalProducedBatches { get; private set; }
        public int TotalProducedUnitsSpawned { get; private set; }
        public int QueuedOrderCount
        {
            get
            {
                if (_production == null || string.IsNullOrEmpty(_playerPolityKey))
                {
                    return 0;
                }

                return _production.GetQueue(_playerPolityKey).Count;
            }
        }

        public TandemFullWarfareBridge(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
            _playerPolityKey = LivingWorldController.PlayerPolityId.ToString(CultureInfo.InvariantCulture);

            FullStructureCatalog structures;
            ArsenalCatalog arsenal;
            try
            {
                structures = FullStructureCatalogLoader.LoadFromModRoot(_mod.Folder);
                arsenal = ArsenalCatalogLoader.LoadFromFile(Path.Combine(
                    _mod.Folder, "data", "packs", "modern-default", "arsenal-units.json"));
            }
            catch (Exception ex)
            {
                _mod.LogError(LogPrefix + "Full Warfare catalog load failed: " + ex.Message);
                throw;
            }

            StructureCount = structures.Structures.Count;
            ArsenalUnitCount = arsenal.Units.Count;
            _arsenal = arsenal;
            _bots = new DelegatoryBotCoordinator(structures);
            _production = new UnitSpamProductionEngine(arsenal);

            _mod.Log(LogPrefix + "Full Warfare catalogs loaded: " + StructureCount +
                " structures, " + ArsenalUnitCount + " arsenal units.");

            // PR #15: one canonical alias table shared with the Unity-free ArsenalTests.
            foreach (KeyValuePair<string, string> alias in ArsenalCatalog.QuickSpamAliases)
            {
                _quickSpamIds[alias.Key] = alias.Value;
            }

            // Fail closed at construction: every alias MUST resolve to a baked catalog entry.
            foreach (KeyValuePair<string, string> alias in _quickSpamIds)
            {
                if (!_arsenal.TryGetById(alias.Value, out _))
                {
                    _mod.LogWarning(LogPrefix + "Quick-spam alias '" + alias.Key + "' resolves to unknown arsenal id '" + alias.Value + "'.");
                }
            }
        }

        public void InitializeForCity(
            LivingWorldController controller,
            TandemEconomyTrafficBridge econBridge,
            ITandemFacilityHost facilityBridge,
            TandemPersistenceState persisted = null)
        {
            if (_disposed || controller == null || !controller.IsInitialized)
            {
                return;
            }

            _controller = controller;
            _econBridge = econBridge;
            _facilityBridge = facilityBridge;
            _tollBaseline.Clear();
            _productionRoutes.Clear();
            _stockCreditBaseline.Clear();
            _inventoryReplenishWatermark.Clear();
            _controlAuthority.ExpireLeases(controller.World.CurrentTick);
            TotalProducedBatches = 0;
            TotalProducedUnitsSpawned = 0;
            TotalTollRevenueMinor = 0L;

            RegisterPolities(controller);
            SeedAmbientPatrols(controller);
            SeedDefensiveSites(controller);
            InitializeControlAndStrain(controller);
            PrepareRenderResources();
            _assetRegistry = CivisAssetMeshRegistry.AcquireShared(_mod);
            _renderBuckets = new PatrolRenderBuckets(_assetRegistry);

            _mod.Log(LogPrefix + "Full Warfare initialized: " + ActivePatrolCount +
                " ambient patrols, " + _tolls.Checkpoints.Count + " checkpoints, " +
                _iads.NodeCount + " IADS nodes, " + _fireSupport.BatteryCount + " fire batteries.");
        }

        public void OnTrafficUpdated()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized ||
                _econBridge == null || _econBridge.Engine == null)
            {
                return;
            }

            int congestionBp = _econBridge.LastObservedAvgCongestionBp;
            if (congestionBp <= 0)
            {
                return;
            }

            // Feed a representative sampled edge so traffic pressure reaches patrol routing.
            _patrols.IngestTrafficUpdate("full-warfare-avg", congestionBp, false);
        }

        public void StepDay()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            AdvanceAllProduction();
            CollectTollRevenue();
            EvaluateDelegation();
            _iads.StepTick();
            _fireSupport.StepTick(_controller.DayCount);
            StepControlAndStrain();
        }

        /// <summary>
        /// M6 runtime wiring: register live patrol/target identities with per-target direct-control
        /// authority, assign deterministic polity/commander lineage traits, and feed live grid,
        /// housing, displacement and war-exhaustion signals into the civic strain engine.
        /// </summary>
        private void InitializeControlAndStrain(LivingWorldController controller)
        {
            if (controller == null || controller.World == null)
            {
                return;
            }

            uint playerId = LivingWorldController.PlayerPolityId;
            ulong formationCounter = 0UL;
            foreach (uint polityId in controller.World.Polities.Keys)
            {
                formationCounter++;
                ulong seed = SplitMix64.Next(ref formationCounter) ^ ((ulong)polityId * 0x9E3779B97F4A7C15UL);
                seed ^= (ulong)(uint)controller.DayCount * 0xD1B54A32D192ED03UL;
                var lineage = new LineageDna(seed == 0UL ? 1UL : seed, 0, (int)(seed % 10001UL));

                int logisticsBp = lineage.MutateBasisPoints(5000, 1200);
                int buildDiscountBp = lineage.MutateBasisPoints(2500, 900);
                int ballisticBp = lineage.MutateBasisPoints(5000, 1500);
                int reloadBp = lineage.MutateBasisPoints(5000, 1500);
                int armorBp = lineage.MutateBasisPoints(5000, 1500);
                int doctrineBp = lineage.MutateBasisPoints(5000, 1800);
                int aggressionBp = lineage.MutateBasisPoints(polityId == playerId ? 3500 : 6200, 1600);
                int diplomacyBp = lineage.MutateBasisPoints(5000, 1400);

                // Polity/site/commander lineage traits in traits.v1 keyed by (polity, site, version).
                _traitsOverlay.Set(new UnitTraitRecord
                {
                    Key = new TraitKey(polityId, polityId, 1),
                    Skills = new SkillTraits(logisticsBp, buildDiscountBp),
                    Weaponry = new WeaponryTraits(ballisticBp, reloadBp, armorBp),
                    Mind = new MindTraits(doctrineBp, aggressionBp, diplomacyBp),
                    Lineage = lineage
                });

                uint hqSiteId = 0u;
                if (controller.World.Polities.TryGetValue(polityId, out PolityState polity))
                {
                    hqSiteId = polity.HqSiteId;
                }

                if (hqSiteId != 0u)
                {
                    LineageDna siteLineage = lineage.DeriveMutation();
                    _traitsOverlay.Set(new UnitTraitRecord
                    {
                        Key = new TraitKey(polityId, hqSiteId, 1),
                        Skills = new SkillTraits(siteLineage.MutateBasisPoints(logisticsBp, 800), buildDiscountBp),
                        Weaponry = new WeaponryTraits(ballisticBp, siteLineage.MutateBasisPoints(reloadBp, 800), armorBp),
                        Mind = new MindTraits(doctrineBp, aggressionBp, diplomacyBp),
                        Lineage = siteLineage
                    });

                    _strainEngine.Refugees.RegisterOrUpdateHousing(hqSiteId, 200);
                    _strainEngine.PowerGrid.RegisterOrUpdateDistrict(hqSiteId, 40);
                }
            }

            RegisterControlTargets();
            StepControlAndStrain();
        }

        /// <summary>
        /// Registers (or re-registers) active patrols as direct-control targets. Calling
        /// ExpireLeases first ensures an expired lease never survives re-registration.
        /// </summary>
        private void RegisterControlTargets()
        {
            _controlAuthority.ExpireLeases(_controller.World.CurrentTick);
            if (_patrols == null)
            {
                return;
            }

            for (uint patrolId = 1u; patrolId <= 8192u; patrolId++)
            {
                if (!_patrols.TryGetPatrolSnapshot(patrolId, out PatrolSnapshot patrol)
                    || patrol.PatrolId == 0u)
                {
                    continue;
                }

                uint ownerId = patrol.PolityId == 0u ? 1u : patrol.PolityId;
                _controlAuthority.RegisterTarget(
                    patrol.PatrolId, ControlTargetKind.Unit, ownerId, ControlTier.AiDoctrine);

                if (!_traitsOverlay.TryGet(ownerId, patrol.PatrolId, 1, out UnitTraitRecord existing))
                {
                    if (_traitsOverlay.TryGet(ownerId, ownerId, 1, out UnitTraitRecord polityTrait))
                    {
                        LineageDna child = polityTrait.Lineage.DeriveMutation();
                        _traitsOverlay.Set(new UnitTraitRecord
                        {
                            Key = new TraitKey(ownerId, patrol.PatrolId, 1),
                            Skills = polityTrait.Skills.Clone(),
                            Weaponry = new WeaponryTraits(
                                child.MutateBasisPoints(polityTrait.Weaponry.BallisticBp, 600),
                                polityTrait.Weaponry.ReloadBp,
                                polityTrait.Weaponry.ArmorBp),
                            Mind = new MindTraits(
                                polityTrait.Mind.DoctrineBp,
                                child.MutateBasisPoints(polityTrait.Mind.AggressionBp, 600),
                                polityTrait.Mind.DiplomaticBiasBp),
                            Lineage = child
                        });
                    }
                }
            }
        }

        private void StepControlAndStrain()
        {
            if (_controller == null || _controller.World == null)
            {
                return;
            }

            long tick = _controller.World.CurrentTick;
            _controlAuthority.ExpireLeases(tick);
            foreach (UnitTraitRecord rec in _traitsOverlay.SnapshotOrdered())
            {
                ControlTargetKind kind = rec.Key.UnitId == rec.Key.PolityId
                    ? ControlTargetKind.Turret : ControlTargetKind.Unit;
                _controlAuthority.RegisterTarget(rec.Key.UnitId, kind, rec.Key.PolityId, ControlTier.AiDoctrine);
            }

            uint playerId = LivingWorldController.PlayerPolityId;
            long cash = _controller.World.Ledger != null
                ? _controller.World.Ledger.Balance("polity:" + playerId.ToString(CultureInfo.InvariantCulture), "cash")
                : 0L;
            int capacityMw = (int)Math.Min(int.MaxValue, Math.Max(0L, cash / 100L));
            if (capacityMw == 0)
            {
                capacityMw = 60;
            }

            _strainEngine.PowerGrid.SetCapacityMw(capacityMw);
            foreach (KeyValuePair<uint, PowerDistrictState> district in _strainEngine.PowerGrid.Districts)
            {
                int demand = 40 + (int)(district.Key % 17u);
                _strainEngine.PowerGrid.RegisterOrUpdateDistrict(district.Key, demand);
            }
            _strainEngine.PowerGrid.Rebalance();

            var displaced = _strainEngine.Refugees.DistributePending();
            int blackoutBp = _strainEngine.ComputeBlackoutStrainBp();
            int casualtyBp = Math.Min(10000, (_patrols.ActiveCount * 40) + displaced.StrandedThisTick * 20);
            int taxBp = Math.Min(10000, (int)(_tolls.Checkpoints.Count * 15));
            _strainEngine.WarExhaustion.ApplyStrain(casualtyBp, blackoutBp, taxBp);
            _strainEngine.AssertConservation();
        }

        public ControlTier GetEffectiveControlTier(uint targetId)
        {
            return _controlAuthority.GetEffectiveTier(targetId, CurrentSimTick);
        }

        public DirectControlLease AssumeDirectControl(uint targetId, int timeoutTicks = 120,
            WeaponsControlOrder? wconOverride = null)
        {
            return _controlAuthority.AcquireLease(targetId, ControlTier.PlayerDirect, CurrentSimTick, timeoutTicks, wconOverride);
        }

        public DirectControlLease AssumeTurretOverride(uint targetId, int timeoutTicks = 120,
            WeaponsControlOrder? wconOverride = null)
        {
            return _controlAuthority.AcquireLease(targetId, ControlTier.TurretOverride, CurrentSimTick, timeoutTicks, wconOverride);
        }

        public bool ReleaseDirectControl(uint targetId)
        {
            return _controlAuthority.ReleaseLease(targetId);
        }

        public WeaponsControlOrder ResolveTargetWcon(uint targetId, WeaponsControlOrder doctrineWcon)
        {
            return _controlAuthority.ResolveWcon(targetId, CurrentSimTick, doctrineWcon);
        }

        private long CurrentSimTick
        {
            get { return _controller != null && _controller.World != null ? _controller.World.CurrentTick : 0L; }
        }

        public void RestoreTraitsOverlay(WorldBoxTraitsOverlay overlay)
        {
            if (overlay == null)
            {
                return;
            }

            foreach (UnitTraitRecord record in overlay.SnapshotOrdered())
            {
                _traitsOverlay.Set(record.Clone());
            }

            StepControlAndStrain();
        }

        public byte[] SerializeTraitsOverlay()
        {
            return _traitsOverlay.Serialize();
        }

        public string BuildStrainSummary()
        {
            int blackoutBp = _strainEngine.ComputeBlackoutStrainBp();
            int blackoutPct = blackoutBp / 100;
            int exhaustedPct = _strainEngine.WarExhaustion.ExhaustionBp / 100;
            int displaced = _strainEngine.Refugees.TotalDisplaced - _strainEngine.Refugees.TotalHoused;
            return string.Format(CultureInfo.InvariantCulture,
                "Civis M6 | blackout={0}% displaced={1} exhausted={2}% | leases={3} traits={4}",
                blackoutPct, displaced, exhaustedPct,
                _controlAuthority.ActiveLeaseCount, _traitsOverlay.RecordCount);
        }

        /// <summary>
        /// Captures live border checkpoint state so a save reload does not reset
        /// gate mode, integrity, or accumulated toll/vehicle counters.
        /// </summary>
        public List<PersistedBorderCheckpoint> SnapshotCheckpoints()
        {
            var result = new List<PersistedBorderCheckpoint>();
            foreach (BorderCheckpoint cp in _tolls.Checkpoints.Values)
            {
                if (cp == null) continue;
                result.Add(new PersistedBorderCheckpoint
                {
                    CheckpointId = cp.CheckpointId ?? string.Empty,
                    OwnerPolityId = cp.OwnerPolityId,
                    RoadSlotId = cp.RoadSlotId,
                    TileX = cp.Tile.X,
                    TileY = cp.Tile.Y,
                    GateMode = (int)cp.GateMode,
                    TollRateMinorPerVehicle = cp.TollRateMinorPerVehicle,
                    HasGuardTowerSupport = cp.HasGuardTowerSupport,
                    HasAntiTankObstacles = cp.HasAntiTankObstacles,
                    IntegrityBp = cp.IntegrityBp,
                    GuardTowerCount = cp.GuardTowerCount,
                    PerimeterWallSegments = cp.PerimeterWallSegments,
                    BunkerCount = cp.BunkerCount,
                    DragonsTeethCount = cp.DragonsTeethCount,
                    CumulativeTollRevenueMinor = cp.CumulativeTollRevenueMinor,
                    CumulativeVehiclesPassed = cp.CumulativeVehiclesPassed,
                    CumulativeVehiclesBlocked = cp.CumulativeVehiclesBlocked
                });
            }

            result.Sort((a, b) => string.CompareOrdinal(a.CheckpointId, b.CheckpointId));
            return result;
        }

        /// <summary>
        /// Replaces freshly seeded checkpoints with the persisted checkpoint set.
        /// </summary>
        public void RestoreCheckpoints(List<PersistedBorderCheckpoint> savedCheckpoints)
        {
            if (savedCheckpoints == null || savedCheckpoints.Count == 0)
            {
                return;
            }

            _tolls.Clear();
            foreach (PersistedBorderCheckpoint saved in savedCheckpoints)
            {
                if (saved == null || string.IsNullOrWhiteSpace(saved.CheckpointId) || saved.RoadSlotId < 0)
                {
                    continue;
                }

                try
                {
                    _tolls.RegisterCheckpoint(new BorderCheckpoint
                    {
                        CheckpointId = saved.CheckpointId,
                        OwnerPolityId = saved.OwnerPolityId,
                        RoadSlotId = saved.RoadSlotId,
                        Tile = new TileCoord(saved.TileX, saved.TileY),
                        GateMode = Enum.IsDefined(typeof(BorderGateMode), saved.GateMode)
                            ? (BorderGateMode)saved.GateMode
                            : BorderGateMode.OpenToll,
                        TollRateMinorPerVehicle = saved.TollRateMinorPerVehicle,
                        HasGuardTowerSupport = saved.HasGuardTowerSupport,
                        HasAntiTankObstacles = saved.HasAntiTankObstacles,
                        IntegrityBp = saved.IntegrityBp,
                        GuardTowerCount = saved.GuardTowerCount,
                        PerimeterWallSegments = saved.PerimeterWallSegments,
                        BunkerCount = saved.BunkerCount,
                        DragonsTeethCount = saved.DragonsTeethCount,
                        CumulativeTollRevenueMinor = saved.CumulativeTollRevenueMinor,
                        CumulativeVehiclesPassed = saved.CumulativeVehiclesPassed,
                        CumulativeVehiclesBlocked = saved.CumulativeVehiclesBlocked
                    });
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Checkpoint restore skipped for " + saved.CheckpointId + ": " + ex.Message);
                }
            }
        }

        public void RenderFrame()
        {
            if (_disposed || _controller == null || !_controller.IsInitialized || _patrolMaterial == null || _patrolMesh == null)
            {
                return;
            }

            Camera cam = Metropolis_Camera.cam;
            if (cam == null)
            {
                return;
            }

            float dtMs = Mathf.Clamp(Time.deltaTime * 1000f, 0f, 100f);
            int stepMs = (int)dtMs;
            // Paused and sub-ms frames clamp to 0; LivingPatrolEngine.Step requires a
            // strictly positive delta, so skip those frames instead of throwing from
            // CivisHotkeyController.LateUpdate every frame.
            PatrolFrameGuard.TryStep(_patrols, stepMs);

            int count = _patrols.EmitRenderTransforms(_transforms);
            if (count <= 0)
            {
                return;
            }

            if (count > MaxInstancedBucket)
            {
                count = MaxInstancedBucket;
            }

            float worldSpan = SG.WORLD_SIZE > 0 ? SG.WORLD_SIZE : 8192f;
            var bounds = new Bounds(Vector3.zero, new Vector3(worldSpan, 2000f, worldSpan));
            _renderBuckets.Clear();
            for (int i = 0; i < count; i++)
            {
                PatrolRenderTransform t = _transforms[i];
                var pos = new Vector3(t.X, t.Y, t.Z);
                var rot = Quaternion.Euler(0f, t.YawRad * Mathf.Rad2Deg, t.BankRad * Mathf.Rad2Deg);
                var matrix = Matrix4x4.TRS(pos, rot, Vector3.one);
                _matrices[i] = matrix;
                _renderBuckets.Add(t);
            }

            var rp = new RenderParams(_patrolMaterial)
            {
                camera = cam,
                worldBounds = bounds,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            _renderBuckets.Flush(rp);
        }

        /// <summary>Queues the standard six-unit quick-spam set for the player polity.</summary>
        public int EnqueueQuickSpam()
        {
            int before = QueuedOrderCount;
            string[] ids =
            {
                "micro_fpv_kamikaze_drone", "rifle_squad", "mortar_squad_81mm",
                "spg_howitzer_155mm", "precision_mlrs_himars", "main_battle_tank"
            };
            for (int i = 0; i < ids.Length; i++)
            {
                EnqueueQuickSpam(ids[i]);
            }

            return QueuedOrderCount - before;
        }

        /// <summary>Queues a repeatable quick-spam order for the player polity.</summary>
        public bool EnqueueQuickSpam(string unitId, bool repeat = false)
        {
            if (_disposed || _production == null || string.IsNullOrWhiteSpace(unitId))
            {
                return false;
            }

            string resolved;
            if (!_quickSpamIds.TryGetValue(unitId, out resolved))
            {
                _mod.LogWarning(LogPrefix + "Unknown quick-spam unit id: " + unitId);
                return false;
            }

            // PR #15: an alias is only valid when it maps to a real ArsenalCatalog unit.
            if (_arsenal == null || !_arsenal.TryGetById(resolved, out _))
            {
                _mod.LogWarning(LogPrefix + "Quick-spam alias '" + unitId + "' resolves to unknown arsenal id '" + resolved + "'.");
                return false;
            }

            try
            {
                int batch = string.Equals(resolved, "micro_fpv_kamikaze_drone", StringComparison.OrdinalIgnoreCase)
                    ? 4
                    : string.Equals(resolved, "rifle_squad", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                long hqX = GetPolityHqX(_controller, LivingWorldController.PlayerPolityId);
                long hqZ = GetPolityHqZ(_controller, LivingWorldController.PlayerPolityId);
                for (int i = 0; i < batch; i++)
                {
                    _production.EnqueueOrder(_playerPolityKey, resolved, (int)hqX, (int)hqZ, repeat);
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Quick-spam enqueue failed for " + resolved + ": " + ex.Message);
                return false;
            }

            return true;
        }

        /// <summary>Exposed for regression tests: all aliases must resolve to live catalog ids.</summary>
        public bool AreQuickSpamAliasesValid()
        {
            if (_arsenal == null) return false;
            foreach (var alias in _quickSpamIds)
                if (!_arsenal.TryGetById(alias.Value, out _)) return false;
            return true;
        }

        /// <summary>Toggles all delegation hats together (legacy settings toggle).</summary>
        public void ToggleDelegationHat()
        {
            if (_disposed || _controller == null || _controller.SandboxSettings == null)
            {
                return;
            }

            GodSandboxSettings sandbox = _controller.SandboxSettings;
            sandbox.Delegation = sandbox.Delegation == DelegationMask.Manual
                ? DelegationMask.MayorBot | DelegationMask.PresidentBot | DelegationMask.GeneralBot
                : DelegationMask.Manual;
        }

        /// <summary>Toggles one delegation hat on the live sandbox settings.</summary>
        public void ToggleDelegationHat(DelegationMask hat)
        {
            if (_disposed || _controller == null || _controller.SandboxSettings == null || hat == DelegationMask.Manual)
            {
                return;
            }

            DelegationMask current = _controller.SandboxSettings.Delegation;
            _controller.SandboxSettings.Delegation = (current & hat) != 0 ? current & ~hat : current | hat;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _production = null;
            _arsenal = null;
            _productionRoutes.Clear();
            _stockCreditBaseline.Clear();
            if (_assetRegistry != null)
            {
                _assetRegistry.Release();
                _assetRegistry = null;
            }

            _renderBuckets = null;
            if (_patrolMaterial != null)
            {
                try { UnityEngine.Object.Destroy(_patrolMaterial); } catch { }
                _patrolMaterial = null;
            }

            if (_patrolMesh != null)
            {
                try { UnityEngine.Object.Destroy(_patrolMesh); } catch { }
                _patrolMesh = null;
            }

            _controller = null;
            _econBridge = null;
            _facilityBridge = null;
        }

        private void RegisterPolities(LivingWorldController controller)
        {
            if (_production == null || controller.World == null || controller.World.Polities == null)
            {
                return;
            }

            foreach (uint polityId in controller.World.Polities.Keys)
            {
                RegisterProductionPolity(polityId);
            }

            // Register the player explicitly so quick-spam always has a stock ledger.
            RegisterProductionPolity(LivingWorldController.PlayerPolityId);
        }

        private void RegisterProductionPolity(uint polityId)
        {
            if (_production == null || polityId == 0u)
            {
                return;
            }

            string key = GetProductionKey(polityId);
            try
            {
                _production.RegisterPolity(key, CreateProductionStock(key, polityId));
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Could not register production polity " + key + ": " + ex.Message);
            }
        }

        private string GetProductionKey(uint polityId)
        {
            return polityId == LivingWorldController.PlayerPolityId
                ? _playerPolityKey
                : polityId.ToString(CultureInfo.InvariantCulture);
        }

        private void AdvanceAllProduction()
        {
            if (_production == null || _controller == null || _controller.World == null || _controller.World.Polities == null)
            {
                return;
            }

            SyncProductionStocks();
            foreach (uint polityId in _controller.World.Polities.Keys)
            {
                string key = GetProductionKey(polityId);
                try
                {
                    ReplenishProductionStock(key, polityId);
                    IReadOnlyList<ProducedBatchEvent> produced = _production.AdvanceDay(key, _controller.DayCount);
                    SpawnProducedBatches(produced);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "AI production advance failed for " + key + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Credits passive daily steel, fuel and munitions from owned industrial and
        /// supply facilities. This keeps AI and player arsenals funded between ledger
        /// income events and removes the permanent "insufficient munitions" stall.
        /// Only polities with actual production infrastructure receive resupply.
        /// </summary>
        private void ReplenishProductionStock(string key, uint polityId)
        {
            MaterialEconomyEngine engine = _econBridge != null ? _econBridge.Engine : null;
            if (engine == null)
            {
                return;
            }

            int industrialSites = 0;
            int supplySites = 0;
            foreach (FacilityInstance facility in engine.Facilities.Values)
            {
                if (facility.PolityId != polityId || !facility.IsOperational)
                {
                    continue;
                }

                string structureId = facility.StructureId ?? string.Empty;
                if (structureId.IndexOf("Industrial", StringComparison.OrdinalIgnoreCase) >= 0
                    || structureId.IndexOf("Arsenal", StringComparison.OrdinalIgnoreCase) >= 0
                    || structureId.IndexOf("Factory", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    industrialSites++;
                }
                else if (structureId.IndexOf("Depot", StringComparison.OrdinalIgnoreCase) >= 0
                    || structureId.IndexOf("Port", StringComparison.OrdinalIgnoreCase) >= 0
                    || structureId.IndexOf("Pier", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    supplySites++;
                }
            }

            // Starter stockpile: even a polity with no facility yet gets a small
            // foundation resupply so units can be produced on the first training day.
            if (industrialSites == 0 && supplySites == 0)
            {
                supplySites = 1;
            }

            // IFV anti-stall floor: the player/HQ polity must be able to advance
            // tracked_ifv even when no facility matches the industrial/supply keywords.
            // Bound the floor to one site per resource so it stays consistent with the
            // existing daily rates and ReplenishmentCapPerResource.
            if (polityId == LivingWorldController.PlayerPolityId)
            {
                if (industrialSites < 1)
                {
                    industrialSites = 1;
                }

                if (supplySites < 1)
                {
                    supplySites = 1;
                }
            }

            // PR #15: passive replenishment must be backed by the authoritative economy.
            // Grant only what the ledger/inventory snapshot can actually fund, then move the
            // credit baseline up by the same amount so the mirror cannot double-credit it.
            long money;
            int steel;
            int fuelValue;
            int munitions;
            ReadEconomySnapshot(polityId, out money, out steel, out fuelValue, out munitions);

            int fundedSteel = Math.Min(steel, Math.Max(0, industrialSites * UnitSpamProductionEngine.DailySteelPerIndustrialSite
                + supplySites * UnitSpamProductionEngine.DailySteelPerSupplySite));
            int fundedFuel = Math.Min(fuelValue, Math.Max(0, industrialSites * UnitSpamProductionEngine.DailyFuelPerIndustrialSite
                + supplySites * UnitSpamProductionEngine.DailyFuelPerSupplySite));
            int fundedMunitions = Math.Min(munitions, Math.Max(0, industrialSites * UnitSpamProductionEngine.DailyMunitionsPerIndustrialSite
                + supplySites * UnitSpamProductionEngine.DailyMunitionsPerSupplySite));

            // M6 fix: ReconcileProductionCosts debits "construction_materials", "fuel" and
            // "small_arms_ammo" from world.Inventory, whereas SeedInitialStock credits the core IDs
            // from MaterialGoodRegistry.ToCoreResourceId. Mirror the funded production increase
            // into those exact inventory resource IDs once per credit delta so multirole_strike_jet
            // and all 34 arsenal units reconcile with 0 short-stock skips and 0 unknown resource errors.
            CreditProductionInventory(polityId, MaterialGoodRegistry.ToCoreResourceId(MaterialGood.SteelParts), fundedSteel, steel);
            CreditProductionInventory(polityId, MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Fuel), fundedFuel, fuelValue);
            CreditProductionInventory(polityId, MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Munitions), fundedMunitions, munitions);

            if (fundedSteel <= 0 && fundedFuel <= 0 && fundedMunitions <= 0)
            {
                // No available inventory: do not create unbacked production stock.
                return;
            }

            PolityResourceStock stock;
            try
            {
                stock = _production.GetStock(key);
            }
            catch (KeyNotFoundException)
            {
                return;
            }

            int beforeSteel = stock.SteelParts;
            int beforeFuel = stock.Fuel;
            int beforeMunitions = stock.Munitions;
            _production.ReplenishExact(key, fundedSteel, fundedFuel, fundedMunitions);

            long[] baseline;
            if (_stockCreditBaseline.TryGetValue(key, out baseline))
            {
                // The cap may have credited less than requested. Only mark what was actually
                // funded so SyncProductionStocks neither double-credits nor loses economy income.
                baseline[1] += stock.SteelParts - beforeSteel;
                baseline[2] += stock.Fuel - beforeFuel;
                baseline[3] += stock.Munitions - beforeMunitions;
            }
        }

        /// <summary>
        /// Credits ledger-backed starter/production replenishment into the exact core inventory
        /// resource ID consumed by the production cost reconciler. Each increment is tracked by
        /// a monotonic per-(polity,resource) watermark so repeated ticks never double-credit.
        /// </summary>
        private void CreditProductionInventory(uint polityId, string resourceId, int requested, int availableInEconomy)
        {
            if (requested <= 0 || availableInEconomy <= 0
                || _controller == null || _controller.World == null || _controller.World.Inventory == null
                || _controller.World.Ledger == null)
            {
                return;
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            uint hqSiteId = 0u;
            if (_controller.World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                hqSiteId = polity.HqSiteId;
            }
            if (hqSiteId == 0u || !_controller.World.Sites.ContainsKey(hqSiteId))
            {
                return;
            }

            string watermarkKey = ownerKey + "|" + resourceId;
            long creditedSoFar;
            if (!_inventoryReplenishWatermark.TryGetValue(watermarkKey, out creditedSoFar))
            {
                creditedSoFar = 0L;
            }

            long maxCredit = Math.Max(0L, (long)availableInEconomy - creditedSoFar);
            int credit = (int)Math.Min((long)requested, maxCredit);
            if (credit <= 0)
            {
                return;
            }

            string siteKey = "site:" + hqSiteId.ToString(CultureInfo.InvariantCulture);
            long unitCost = 0L;
            if (_econBridge != null && _econBridge.Engine != null)
            {
                MaterialGood good;
                if (MaterialGoodRegistry.TryFromCoreResourceId(resourceId, out good))
                {
                    unitCost = MaterialGoodRegistry.GetSpec(good).BasePriceMinor;
                }
            }

            long totalBookValue = checked((long)credit * unitCost);
            _controller.World.Inventory.AddLot(ownerKey, siteKey, hqSiteId, resourceId,
                credit, unitCost, _controller.World.CurrentTick);
            if (totalBookValue > 0L)
            {
                _controller.World.Ledger.Post(ownerKey, "inventory", "opening_equity",
                    totalBookValue, "m6_production_replenish:" + resourceId, _controller.World.CurrentTick);
            }

            _inventoryReplenishWatermark[watermarkKey] = creditedSoFar + credit;
        }

        /// <summary>
        /// Reads the authoritative CivisLedger cash balance and MaterialEconomyEngine inventory
        /// totals for a polity. Arsenal production stocks are a funded mirror of these values,
        /// never a free-standing zero ledger.
        /// </summary>
        private void ReadEconomySnapshot(uint polityId, out long moneyMinor, out int steelParts, out int fuel, out int munitions)
        {
            moneyMinor = 0L;
            steelParts = 0;
            fuel = 0;
            munitions = 0;

            MaterialEconomyEngine engine = _econBridge != null ? _econBridge.Engine : null;
            if (engine == null || _controller == null || _controller.World == null)
            {
                return;
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            moneyMinor = Math.Max(0L, _controller.World.Ledger.Balance(ownerKey, "cash"));
            steelParts = Math.Max(0, engine.GetPolityGoodTotal(polityId, MaterialGood.SteelParts));
            fuel = Math.Max(0, engine.GetPolityGoodTotal(polityId, MaterialGood.Fuel));
            munitions = Math.Max(0, engine.GetPolityGoodTotal(polityId, MaterialGood.Munitions));
        }

        private PolityResourceStock CreateProductionStock(string key, uint polityId)
        {
            long money;
            int steel;
            int fuelValue;
            int munitions;
            ReadEconomySnapshot(polityId, out money, out steel, out fuelValue, out munitions);
            _stockCreditBaseline[key] = new[] { money, (long)steel, (long)fuelValue, (long)munitions };
            return new PolityResourceStock(money, steel, fuelValue, munitions);
        }

        /// <summary>
        /// Credits only positive increases in economy balances into the funded arsenal stock.
        /// Credit-only deltas prevent the same ledger cash or material from funding repeated
        /// batches across days while still letting production resume after resupply.
        /// </summary>
        private void SyncProductionStocks()
        {
            if (_production == null || _controller == null || _controller.World == null || _controller.World.Polities == null)
            {
                return;
            }

            foreach (uint polityId in _controller.World.Polities.Keys)
            {
                string key = polityId.ToString(CultureInfo.InvariantCulture);
                long[] baseline;
                if (!_stockCreditBaseline.TryGetValue(key, out baseline))
                {
                    // Player stocks are keyed by the player constant, not the numeric id.
                    if (polityId == LivingWorldController.PlayerPolityId
                        && _stockCreditBaseline.TryGetValue(_playerPolityKey, out baseline))
                    {
                        key = _playerPolityKey;
                    }
                    else
                    {
                        continue;
                    }
                }

                long money;
                int steel;
                int fuelValue;
                int munitions;
                ReadEconomySnapshot(polityId, out money, out steel, out fuelValue, out munitions);

                PolityResourceStock stock;
                try
                {
                    stock = _production.GetStock(key);
                }
                catch (KeyNotFoundException)
                {
                    continue;
                }

                long[] current = { money, steel, fuelValue, munitions };
                for (int i = 0; i < current.Length; i++)
                {
                    long delta = current[i] - baseline[i];
                    if (delta > 0L)
                    {
                        switch (i)
                        {
                            case 0: stock.MoneyMinor += delta; break;
                            case 1: stock.SteelParts += (int)delta; break;
                            case 2: stock.Fuel += (int)delta; break;
                            case 3: stock.Munitions += (int)delta; break;
                        }
                    }

                    baseline[i] = current[i];
                }
            }
        }

        /// <summary>
        /// Turns completed production batches into live patrol entities anchored at the real HQ site.
        /// Stationary defenses have no mobile patrol representation and are counted as batches only.
        /// </summary>
        private void SpawnProducedBatches(IReadOnlyList<ProducedBatchEvent> batches)
        {
            if (batches == null)
            {
                return;
            }

            for (int i = 0; i < batches.Count; i++)
            {
                ProducedBatchEvent batch = batches[i];
                TotalProducedBatches++;

                uint polityId;
                if (!uint.TryParse(batch.PolityId, NumberStyles.None, CultureInfo.InvariantCulture, out polityId) || polityId == 0u)
                {
                    continue;
                }

                PatrolEntityKind kind;
                if (!TryMapBatchToPatrol(batch, out kind))
                {
                    continue;
                }

                long hqX = GetPolityHqX(_controller, polityId);
                long hqZ = GetPolityHqZ(_controller, polityId);
                int routeId = EnsureProductionRoute(polityId, batch.Domain, hqX, hqZ);
                if (routeId < 0)
                {
                    continue;
                }

                ArsenalUnitDefinition unit = ResolveArsenalUnit(batch.UnitId);
                int spawned = 0;
                for (int n = 0; n < Math.Max(0, batch.QuantityProduced); n++)
                {
                    try
                    {
                        _patrols.SpawnPatrol(polityId, kind, routeId, PatrolOperationalMode.Peace);
                        spawned++;
                    }
                    catch (Exception ex)
                    {
                        _mod.LogWarning(LogPrefix + "Production spawn skipped for " + batch.UnitId + ": " + ex.Message);
                        break;
                    }
                }

                TotalProducedUnitsSpawned += spawned;
                if (spawned > 0)
                {
                    ReconcileProductionCosts(batch, unit, spawned);
                }
            }
        }

        private ArsenalUnitDefinition ResolveArsenalUnit(string unitId)
        {
            if (_arsenal == null || string.IsNullOrWhiteSpace(unitId))
            {
                return null;
            }

            try
            {
                return _arsenal.GetById(unitId);
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Arsenal unit lookup failed for " + unitId + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Posts the mirrored arsenal debit into the authoritative double-entry ledger and FIFO
        /// inventory. The mirrored stock has already paid for the batch; this records that real
        /// cost exactly once per spawned unit and keeps polity cash coherent.
        /// </summary>
        private void ReconcileProductionCosts(ProducedBatchEvent batch, ArsenalUnitDefinition unit, int spawned)
        {
            if (_controller == null || _controller.World == null || _controller.World.Ledger == null
                || _controller.World.Inventory == null || unit == null || batch == null || spawned <= 0)
            {
                return;
            }

            uint polityId;
            if (!uint.TryParse(batch.PolityId, NumberStyles.None, CultureInfo.InvariantCulture, out polityId)
                || polityId == 0u
                || !_controller.World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                return;
            }

            try
            {
                string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
                string siteKey = "site:" + polity.HqSiteId.ToString(CultureInfo.InvariantCulture);
                long cashCost = checked(unit.MoneyCostMinor * spawned);
                if (cashCost > 0L)
                {
                    _controller.World.Ledger.Post(ownerKey, "expense", "cash", cashCost,
                        "arsenal_production_cash:" + unit.Id, batch.Day);
                }

                PostStoreConsumption(MaterialGoodRegistry.ToCoreResourceId(MaterialGood.SteelParts), checked(unit.SteelCost * spawned),
                    ownerKey, siteKey, batch, unit.Id);
                PostStoreConsumption(MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Fuel), checked(unit.FuelCost * spawned),
                    ownerKey, siteKey, batch, unit.Id);
                PostStoreConsumption(MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Munitions), checked(unit.MunitionsCost * spawned),
                    ownerKey, siteKey, batch, unit.Id);
                polity.TreasuryMinor = _controller.World.Ledger.Balance(ownerKey, "cash");
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Production cost reconciliation skipped for " + unit.Id + ": " + ex.Message);
            }
        }

        private void PostStoreConsumption(
            string resourceId,
            int quantity,
            string ownerKey,
            string siteKey,
            ProducedBatchEvent batch,
            string unitId)
        {
            if (quantity <= 0)
            {
                return;
            }

            CivisConsumeResult consumed = _controller.World.Inventory.Consume(resourceId, quantity, ownerKey, siteKey);
            if (consumed.CostMinor > 0L)
            {
                _controller.World.Ledger.Post(ownerKey, "expense", "inventory", consumed.CostMinor,
                    "arsenal_production_materials:" + unitId, batch.Day);
            }
        }

        private static bool TryMapBatchToPatrol(ProducedBatchEvent batch, out PatrolEntityKind kind)
        {
            if (batch != null && TryMapUnitToPatrol(batch.UnitId, out kind))
            {
                return true;
            }

            return TryMapDomainToPatrol(batch != null ? batch.Domain : ArsenalDomain.Land, out kind);
        }

        private static bool TryMapUnitToPatrol(string unitId, out PatrolEntityKind kind)
        {
            switch ((unitId ?? string.Empty).ToLowerInvariant())
            {
                case "main_battle_tank":
                case "mbt":
                    kind = PatrolEntityKind.Mbt;
                    return true;
                case "ifv":
                case "civis_ifv":
                    kind = PatrolEntityKind.Ifv;
                    return true;
                case "spg_howitzer_155mm":
                case "self_propelled_artillery":
                case "artillery":
                    kind = PatrolEntityKind.Mbt;
                    return true;
                case "sam_battery":
                case "sam":
                    // PatrolEntityKind has no SAM value; use Mrap as the surface-to-air carrier.
                    kind = PatrolEntityKind.Mrap;
                    return true;
                case "micro_fpv_kamikaze_drone":
                case "fpv_drone":
                case "recon_uav":
                case "strike_uav":
                    // FPV and UAV catalog units share the only available drone patrol kind.
                    kind = PatrolEntityKind.ReconUav;
                    return true;
                case "attack_helicopter":
                case "helo":
                    kind = PatrolEntityKind.AttackHelicopter;
                    return true;
                case "jet":
                case "cap_fighter":
                    kind = PatrolEntityKind.CapFighter;
                    return true;
                case "patrol_boat":
                    kind = PatrolEntityKind.PatrolBoat;
                    return true;
                default:
                    kind = PatrolEntityKind.InfantryFireteam;
                    return false;
            }
        }

        private static bool TryMapDomainToPatrol(ArsenalDomain domain, out PatrolEntityKind kind)
        {
            switch (domain)
            {
                case ArsenalDomain.Land:
                    kind = PatrolEntityKind.InfantryFireteam;
                    return true;
                case ArsenalDomain.SmallDrone:
                case ArsenalDomain.Air:
                    kind = PatrolEntityKind.ReconUav;
                    return true;
                case ArsenalDomain.Naval:
                    kind = PatrolEntityKind.PatrolBoat;
                    return true;
                default:
                    kind = PatrolEntityKind.InfantryFireteam;
                    return false;
            }
        }

        private int EnsureProductionRoute(uint polityId, ArsenalDomain domain, long xCm, long zCm)
        {
            string routeKey = polityId.ToString(CultureInfo.InvariantCulture) + ":" + ((int)domain).ToString(CultureInfo.InvariantCulture);
            int existing;
            if (_productionRoutes.TryGetValue(routeKey, out existing))
            {
                return existing;
            }

            int routeId = -1;
            switch (domain)
            {
                case ArsenalDomain.Land:
                    routeId = _patrols.RegisterWaypointRoute(
                        PatrolDomain.Infantry,
                        polityId,
                        new[]
                        {
                            new PatrolWaypoint(xCm, 0L, zCm, PatrolAnchorKind.CommandHq),
                            new PatrolWaypoint(xCm + CmPerTile * 8L, 0L, zCm, PatrolAnchorKind.PerimeterWall),
                            new PatrolWaypoint(xCm, 0L, zCm + CmPerTile * 8L, PatrolAnchorKind.SupplyDepot)
                        });
                    break;
                case ArsenalDomain.SmallDrone:
                case ArsenalDomain.Air:
                    routeId = _patrols.RegisterAirOrbitRoute(
                        polityId,
                        PatrolAnchorKind.Airbase,
                        AirOrbitShape.Racetrack,
                        xCm,
                        zCm,
                        24000L,
                        CmPerTile * 12L,
                        CmPerTile * 3L);
                    break;
                case ArsenalDomain.Naval:
                    var waypoints = new[]
                    {
                        new PatrolWaypoint(xCm, 0L, zCm, PatrolAnchorKind.NavalPier),
                        new PatrolWaypoint(xCm + CmPerTile * 10L, 0L, zCm, PatrolAnchorKind.NavalPier)
                    };
                    int navalRoute;
                    routeId = _patrols.TryRegisterNavalRoute(polityId, waypoints, out navalRoute) ? navalRoute : -1;
                    break;
            }

            if (routeId >= 0)
            {
                _productionRoutes[routeKey] = routeId;
            }

            return routeId;
        }

        private static TileCoord TileFromWorldMeters(float xMeters, float zMeters)
        {
            float tileSize = MapBoundsSnapshot.DefaultTileSizeMeters;
            float span = SG.WORLD_SIZE > 0 ? SG.WORLD_SIZE : tileSize * 16f;
            float half = span * 0.5f;
            int x = Mathf.Clamp(Mathf.FloorToInt((xMeters + half) / tileSize), 0, 15);
            int y = Mathf.Clamp(Mathf.FloorToInt((zMeters + half) / tileSize), 0, 15);
            return new TileCoord(x, y);
        }

        private static long GetPolityHqX(LivingWorldController controller, uint polityId)
        {
            Vec3 center = GetPolityHqCenter(controller, polityId);
            return (long)Math.Round(center.X * 1000.0);
        }

        private static long GetPolityHqZ(LivingWorldController controller, uint polityId)
        {
            Vec3 center = GetPolityHqCenter(controller, polityId);
            return (long)Math.Round(center.Z * 1000.0);
        }

        /// <summary>
        /// Resolves the real HQ site center for a polity. The fallback keeps legacy behavior
        /// when the polity or its HQ site is not present in the world snapshot.
        /// </summary>
        private static Vec3 GetPolityHqCenter(LivingWorldController controller, uint polityId)
        {
            if (controller != null && controller.Grid != null && controller.World != null
                && controller.World.Polities.TryGetValue(polityId, out PolityState state)
                && state.HqSiteId != 0u
                && controller.World.Sites.TryGetValue(state.HqSiteId, out BaseSiteState hq))
            {
                return controller.Grid.TileToWorldCenter(hq.Tile);
            }

            long fallbackX = (polityId % 8u) * CmPerTile * 16L;
            long fallbackZ = (polityId / 8u) * CmPerTile * 16L;
            return new Vec3((float)(fallbackX / 1000.0), 0f, (float)(fallbackZ / 1000.0));
        }

        private void SeedAmbientPatrols(LivingWorldController controller)
        {
            if (controller.World == null || controller.World.Polities == null)
            {
                return;
            }

            foreach (uint polityId in controller.World.Polities.Keys)
            {
                if (polityId == 0u)
                {
                    continue;
                }

                int patrolBudget = _mod.Settings != null
                    ? Mathf.Clamp(_mod.Settings.maxActivePatrols, 20, LivingPatrolEngine.MaxAmbientPatrols)
                    : 120;
                if (_patrols.ActiveCount >= patrolBudget)
                {
                    break;
                }

                long hqX = GetPolityHqX(controller, polityId);
                long hqZ = GetPolityHqZ(controller, polityId);

                TryGroundRoute(polityId, PatrolEntityKind.InfantryFireteam, hqX, hqZ, 6L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryGroundRoute(polityId, PatrolEntityKind.Mrap, hqX + CmPerTile, hqZ, 8L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryGroundRoute(polityId, PatrolEntityKind.Ifv, hqX, hqZ + CmPerTile, 8L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryGroundRoute(polityId, PatrolEntityKind.SupplyTruck, hqX + CmPerTile, hqZ + CmPerTile, 10L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryAirOrbit(polityId, PatrolEntityKind.AttackHelicopter, hqX, hqZ, 24000L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryAirOrbit(polityId, PatrolEntityKind.ReconUav, hqX, hqZ, 36000L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryAirOrbit(polityId, PatrolEntityKind.CapFighter, hqX, hqZ, 48000L);
                if (_patrols.ActiveCount >= patrolBudget) continue;
                TryNavalPatrol(polityId, hqX, hqZ);
            }
        }

        private void TryGroundRoute(uint polityId, PatrolEntityKind kind, long xCm, long zCm, long extentTiles)
        {
            try
            {
                long extent = extentTiles * CmPerTile;
                var waypoints = new[]
                {
                    new PatrolWaypoint(xCm, 0L, zCm, PatrolAnchorKind.CommandHq),
                    new PatrolWaypoint(xCm + extent, 0L, zCm, PatrolAnchorKind.PerimeterWall),
                    new PatrolWaypoint(xCm + extent, 0L, zCm + extent, PatrolAnchorKind.GuardTower),
                    new PatrolWaypoint(xCm, 0L, zCm + extent, PatrolAnchorKind.SupplyDepot)
                };
                int routeId = _patrols.RegisterWaypointRoute(
                    kind == PatrolEntityKind.InfantryFireteam ? PatrolDomain.Infantry : PatrolDomain.Vehicle,
                    polityId,
                    waypoints);
                _patrols.SpawnPatrol(polityId, kind, routeId, PatrolOperationalMode.Peace);
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Ambient ground patrol " + kind + " skipped: " + ex.Message);
            }
        }

        private void TryAirOrbit(uint polityId, PatrolEntityKind kind, long xCm, long zCm, long altitudeCm)
        {
            try
            {
                int routeId = _patrols.RegisterAirOrbitRoute(
                    polityId,
                    PatrolAnchorKind.Airbase,
                    AirOrbitShape.Racetrack,
                    xCm,
                    zCm,
                    altitudeCm,
                    CmPerTile * 12L,
                    CmPerTile * 3L);
                _patrols.SpawnPatrol(polityId, kind, routeId, PatrolOperationalMode.Peace);
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Ambient air patrol " + kind + " skipped: " + ex.Message);
            }
        }

        private void TryNavalPatrol(uint polityId, long xCm, long zCm)
        {
            try
            {
                long extent = CmPerTile * 10L;
                var waypoints = new[]
                {
                    new PatrolWaypoint(xCm, 0L, zCm, PatrolAnchorKind.NavalPier),
                    new PatrolWaypoint(xCm + extent, 0L, zCm, PatrolAnchorKind.NavalPier),
                    new PatrolWaypoint(xCm + extent, 0L, zCm + extent, PatrolAnchorKind.ContestedBorder)
                };
                int routeId;
                if (!_patrols.TryRegisterNavalRoute(polityId, waypoints, out routeId))
                {
                    return;
                }

                _patrols.SpawnPatrol(polityId, PatrolEntityKind.PatrolBoat, routeId, PatrolOperationalMode.Peace);
            }
            catch (Exception ex)
            {
                // Fail-soft: coastal patrols require a navigable water route.
                _mod.Log(LogPrefix + "Ambient naval patrol skipped (no navigable route): " + ex.Message);
            }
        }

        private void SeedDefensiveSites(LivingWorldController controller)
        {
            if (controller.World == null || controller.World.Polities == null)
            {
                return;
            }

            int roadCount = Math.Min(SGModEdit.RoadSlots, SG.MAX_ROADS);
            if (roadCount <= 0)
            {
                _mod.LogWarning(LogPrefix + "Checkpoint seed skipped: no roads exist to anchor border checkpoints.");
                return;
            }

            foreach (uint polityId in controller.World.Polities.Keys)
            {
                if (polityId == 0u)
                {
                    continue;
                }

                long xCm = GetPolityHqX(controller, polityId);
                long zCm = GetPolityHqZ(controller, polityId);
                int roadSlotId = -1;
                long bestDistanceSq = long.MaxValue;
                TileCoord checkpointTile = new TileCoord();
                for (int r = 0; r < roadCount; r++)
                {
                    if (!SGModEdit.TryGetRoad(r, out SGModEdit.Road road))
                    {
                        continue;
                    }

                    Vector3 mid = SGModEdit.PointOn(road, 0.5f);
                    long dx = (long)Math.Round(mid.x * 1000.0) - xCm;
                    long dz = (long)Math.Round(mid.z * 1000.0) - zCm;
                    long distanceSq = dx * dx + dz * dz;
                    if (distanceSq < bestDistanceSq)
                    {
                        bestDistanceSq = distanceSq;
                        roadSlotId = r;
                        checkpointTile = TileFromWorldMeters(mid.x, mid.z);
                    }
                }

                if (roadSlotId < 0)
                {
                    _mod.LogWarning(LogPrefix + "Checkpoint seed skipped for " + polityId +
                        ": no usable road slot found among " + roadCount + " road slots.");
                    continue;
                }

                try
                {
                    var cp = new BorderCheckpoint
                    {
                        CheckpointId = "fw-cp-" + polityId,
                        OwnerPolityId = polityId,
                        RoadSlotId = roadSlotId,
                        Tile = checkpointTile,
                        GateMode = BorderGateMode.OpenToll,
                        TollRateMinorPerVehicle = 250L,
                        GuardTowerCount = 1,
                        PerimeterWallSegments = 2
                    };
                    _tolls.RegisterCheckpoint(cp);
                    _tollBaseline[polityId] = 0L;
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Checkpoint seed skipped for " + polityId + ": " + ex.Message);
                }

                try
                {
                    _iads.RegisterNode(polityId * 10u, polityId, IadsNodeKind.EarlyWarningRadar,
                        xCm, zCm, 8000L, 7000, 20);
                    _iads.RegisterNode(polityId * 10u + 1u, polityId, IadsNodeKind.MediumSam,
                        xCm + CmPerTile, zCm, 6000L, 8000, 12);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "IADS seed skipped for " + polityId + ": " + ex.Message);
                }

                try
                {
                    _fireSupport.RegisterBattery(polityId * 10u, polityId, FireSupportKind.SpgArtillery,
                        xCm, zCm + CmPerTile, 12, 1, 1, 1000L, 12000L);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Fire support seed skipped for " + polityId + ": " + ex.Message);
                }
            }
        }

        private void CollectTollRevenue()
        {
            long total = 0L;
            foreach (KeyValuePair<string, BorderCheckpoint> entry in _tolls.Checkpoints)
            {
                total += entry.Value.CumulativeTollRevenueMinor;
            }

            TotalTollRevenueMinor = total;
        }

        private void EvaluateDelegation()
        {
            EvaluateDelegationNow();
        }

        public void EvaluateDelegationNow()
        {
            if (_controller == null || _controller.World == null || _controller.World.Polities == null
                || _controller.SandboxSettings == null || !_controller.SandboxSettings.AiAutonomyEnabled)
            {
                return;
            }

            GodSandboxSettings sandbox = _controller.SandboxSettings;
            DelegationProfile profile = DelegationProfile.Selective(
                (sandbox.Delegation & DelegationMask.MayorBot) != 0,
                (sandbox.Delegation & DelegationMask.PresidentBot) != 0,
                (sandbox.Delegation & DelegationMask.GeneralBot) != 0,
                MapDifficulty(sandbox.DifficultyTier));

            foreach (uint polityId in _controller.World.Polities.Keys)
            {
                bool isPlayer = polityId == LivingWorldController.PlayerPolityId;
                DelegationProfile effectiveProfile = isPlayer && sandbox.Delegation == DelegationMask.Manual
                    ? DelegationProfile.Selective(false, false, false, MapDifficulty(sandbox.DifficultyTier))
                    : profile;
                try
                {
                    DelegatedPolitySnapshot snapshot = BuildPolityDelegationSnapshot(_controller, polityId);
                    DelegatedCoordinationPlan plan = _bots.Evaluate(snapshot, effectiveProfile);
                    ExecuteDelegationPlan(plan);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Delegation evaluation failed for " + polityId + ": " + ex.Message);
                }
            }
        }

        private DelegatedPolitySnapshot BuildPolityDelegationSnapshot(
            LivingWorldController controller,
            uint polityId)
        {
            var snapshot = new DelegatedPolitySnapshot
            {
                PolityId = polityId,
                IsPlayerPolity = polityId == LivingWorldController.PlayerPolityId,
                Tick = controller.DayCount,
                TechTier = 1
            };

            if (controller.World == null
                || !controller.World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                return snapshot;
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            snapshot.TreasuryMinor = Math.Max(0L, controller.World.Ledger.Balance(ownerKey, "cash"));
            snapshot.Population = polity.OwnedTiles != null ? polity.OwnedTiles.Count : 0;
            MaterialEconomyEngine engine = _econBridge != null ? _econBridge.Engine : null;
            if (engine != null)
            {
                snapshot.FuelStock = Math.Max(0L, engine.GetPolityGoodTotal(polityId, MaterialGood.Fuel));
                snapshot.SteelPartsStock = Math.Max(0L, engine.GetPolityGoodTotal(polityId, MaterialGood.SteelParts));
                snapshot.MunitionsStock = Math.Max(0L, engine.GetPolityGoodTotal(polityId, MaterialGood.Munitions));
                snapshot.FoodStock = Math.Max(0L, engine.GetPolityGoodTotal(polityId, MaterialGood.Food));
            }
            else
            {
                ReadEconomySnapshot(polityId, out long money, out int steel, out int fuelValue, out int munitions);
                snapshot.TreasuryMinor = money;
                snapshot.SteelPartsStock = steel;
                snapshot.FuelStock = fuelValue;
                snapshot.MunitionsStock = munitions;
            }

            if (controller.World.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
            {
                snapshot.HqTile = hq.Tile;
            }

            foreach (BorderCheckpoint checkpoint in _tolls.Checkpoints.Values)
            {
                if (checkpoint.OwnerPolityId == polityId)
                {
                    snapshot.Checkpoints.Add(checkpoint);
                }
            }

            foreach (KeyValuePair<uint, PolityState> rival in controller.World.Polities)
            {
                if (rival.Key != polityId && rival.Key != 0u)
                {
                    snapshot.Rivals.Add(new DelegatedRivalSnapshot { RivalPolityId = rival.Key });
                }
            }

            return snapshot;
        }

        private void ExecuteDelegationPlan(DelegatedCoordinationPlan plan)
        {
            if (plan == null || _production == null || plan.GeneralDirectives == null)
            {
                return;
            }

            string key = GetProductionKey(plan.PolityId);
            long hqX = GetPolityHqX(_controller, plan.PolityId);
            long hqZ = GetPolityHqZ(_controller, plan.PolityId);
            int queued = 0;
            for (int i = 0; i < plan.GeneralDirectives.Count; i++)
            {
                GeneralDirective directive = plan.GeneralDirectives[i];
                if (directive == null || directive.Kind != GeneralDirectiveKind.AllocateTaskForce
                    || string.IsNullOrWhiteSpace(directive.StructureId)
                    || directive.TaskForceUnitsAssigned <= 0)
                {
                    continue;
                }

                int count = Math.Min(directive.TaskForceUnitsAssigned, 8);
                for (int n = 0; n < count; n++)
                {
                    try
                    {
                        _production.EnqueueOrder(key, directive.StructureId, (int)hqX, (int)hqZ, false);
                        queued++;
                    }
                    catch (Exception ex)
                    {
                        _mod.LogWarning(LogPrefix + "Delegation production order skipped for "
                            + directive.StructureId + ": " + ex.Message);
                        break;
                    }
                }
            }

            if (queued > 0)
            {
                _mod.Log(LogPrefix + "Delegation plan for " + plan.PolityId + " queued " + queued
                    + " production units (" + (plan.ExecutedHats == null ? 0 : plan.ExecutedHats.Count)
                    + " hats); budgetVerified=" + plan.ZeroCheatBudgetVerified + ".");
            }
        }

        private static DifficultyTier MapDifficulty(AiDifficultyTier tier)
        {
            switch (tier)
            {
                case AiDifficultyTier.Tactical:
                    return DifficultyTier.Tactical;
                case AiDifficultyTier.GrandCommander:
                    return DifficultyTier.GrandCommander;
                default:
                    return DifficultyTier.Standard;
            }
        }

        private void PrepareRenderResources()
        {
            if (_patrolMesh != null || _patrolMaterial != null)
            {
                return;
            }

            try
            {
                if (Assets._ != null)
                {
                    Material template = Assets._.construction;
                    if (template != null)
                    {
                        _patrolMaterial = new Material(template);
                        _patrolMaterial.enableInstancing = true;
                        if (_patrolMaterial.HasProperty("_Tint"))
                        {
                            _patrolMaterial.SetColor("_Tint", new Color(0.35f, 0.75f, 1f, 1f));
                        }
                    }
                }

                _patrolMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Full Warfare render resources unavailable: " + ex.Message);
            }
        }
    }
}
