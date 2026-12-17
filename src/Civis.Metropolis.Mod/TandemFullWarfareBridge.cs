using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Arsenal;
using Civis.Metropolis.CoreAdapter.BorderAndIads;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Patrols;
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
        private UnitSpamProductionEngine _production;

        // Pre-allocated zero-GC render buckets.
        private readonly PatrolRenderTransform[] _transforms = new PatrolRenderTransform[MaxInstancedBucket];
        private readonly Matrix4x4[] _matrices = new Matrix4x4[MaxInstancedBucket];
        private readonly Dictionary<uint, long> _tollBaseline = new Dictionary<uint, long>();
        private readonly Dictionary<string, string> _quickSpamIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _productionRoutes = new Dictionary<string, int>(StringComparer.Ordinal);
        // [0]=moneyMinor, [1]=steelParts, [2]=fuel, [3]=munitions last credited from the economy.
        private readonly Dictionary<string, long[]> _stockCreditBaseline = new Dictionary<string, long[]>(StringComparer.Ordinal);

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
            _bots = new DelegatoryBotCoordinator(structures);
            _production = new UnitSpamProductionEngine(arsenal);

            _mod.Log(LogPrefix + "Full Warfare catalogs loaded: " + StructureCount +
                " structures, " + ArsenalUnitCount + " arsenal units.");

            _quickSpamIds["micro_fpv_kamikaze_drone"] = "micro_fpv_kamikaze_drone";
            _quickSpamIds["rifle_squad"] = "rifle_squad";
            _quickSpamIds["mortar_squad_81mm"] = "mortar_squad_81mm";
            _quickSpamIds["spg_howitzer_155mm"] = "spg_howitzer_155mm";
            _quickSpamIds["precision_mlrs_himars"] = "precision_mlrs_himars";
            _quickSpamIds["main_battle_tank"] = "main_battle_tank";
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
            TotalProducedBatches = 0;
            TotalProducedUnitsSpawned = 0;
            TotalTollRevenueMinor = 0L;

            RegisterPolities(controller);
            SeedAmbientPatrols(controller);
            SeedDefensiveSites(controller);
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

            if (_production != null)
            {
                SyncProductionStocks();
                IReadOnlyList<ProducedBatchEvent> produced = _production.AdvanceDay(_playerPolityKey, _controller.DayCount);
                SpawnProducedBatches(produced);
            }

            CollectTollRevenue();
            EvaluateDelegation();
            _iads.StepTick();
            _fireSupport.StepTick(_controller.DayCount);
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
        public void EnqueueQuickSpam(string unitId, bool repeat = false)
        {
            if (_disposed || _production == null || string.IsNullOrWhiteSpace(unitId))
            {
                return;
            }

            string resolved;
            if (!_quickSpamIds.TryGetValue(unitId, out resolved))
            {
                _mod.LogWarning(LogPrefix + "Unknown quick-spam unit id: " + unitId);
                return;
            }

            try
            {
                int batch = string.Equals(resolved, "micro_fpv_kamikaze_drone", StringComparison.OrdinalIgnoreCase)
                    ? 4
                    : string.Equals(resolved, "rifle_squad", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                for (int i = 0; i < batch; i++)
                {
                    _production.EnqueueOrder(_playerPolityKey, resolved, 0, 0, repeat);
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Quick-spam enqueue failed for " + resolved + ": " + ex.Message);
            }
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
                string key = polityId.ToString(CultureInfo.InvariantCulture);
                if (polityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                try
                {
                    _production.RegisterPolity(key, CreateProductionStock(key, polityId));
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Could not register production polity " + key + ": " + ex.Message);
                }
            }

            // Register the player explicitly so quick-spam always has a stock ledger.
            _production.RegisterPolity(_playerPolityKey, CreateProductionStock(_playerPolityKey, LivingWorldController.PlayerPolityId));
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
                    continue;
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
        /// Turns completed production batches into live patrol entities at their rally points.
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
                if (!TryMapBatchToPatrol(batch.Domain, out kind))
                {
                    continue;
                }

                int routeId = EnsureProductionRoute(polityId, batch.Domain, batch.RallyPointX, batch.RallyPointY);
                if (routeId < 0)
                {
                    continue;
                }

                try
                {
                    _patrols.SpawnPatrol(polityId, kind, routeId, PatrolOperationalMode.Peace);
                    TotalProducedUnitsSpawned += Math.Max(0, batch.QuantityProduced);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Production spawn skipped for " + batch.UnitId + ": " + ex.Message);
                }
            }
        }

        private static bool TryMapBatchToPatrol(ArsenalDomain domain, out PatrolEntityKind kind)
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

        private int EnsureProductionRoute(uint polityId, ArsenalDomain domain, int rallyPointX, int rallyPointY)
        {
            string routeKey = polityId.ToString(CultureInfo.InvariantCulture) + ":" + ((int)domain).ToString(CultureInfo.InvariantCulture);
            int existing;
            if (_productionRoutes.TryGetValue(routeKey, out existing))
            {
                return existing;
            }

            long xCm = rallyPointX;
            long zCm = rallyPointY;
            int routeId = -1;
            switch (domain)
            {
                case ArsenalDomain.Land:
                    routeId = _patrols.RegisterWaypointRoute(
                        PatrolDomain.Infantry,
                        polityId,
                        new[]
                        {
                            new PatrolWaypoint(xCm, 0L, zCm, PatrolAnchorKind.Barracks),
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

                long hqX = (polityId % 8u) * CmPerTile * 16L;
                long hqZ = (polityId / 8u) * CmPerTile * 16L;

                TryGroundRoute(polityId, PatrolEntityKind.InfantryFireteam, hqX, hqZ, 6L);
                TryGroundRoute(polityId, PatrolEntityKind.Mrap, hqX + CmPerTile, hqZ, 8L);
                TryGroundRoute(polityId, PatrolEntityKind.Ifv, hqX, hqZ + CmPerTile, 8L);
                TryGroundRoute(polityId, PatrolEntityKind.SupplyTruck, hqX + CmPerTile, hqZ + CmPerTile, 10L);
                TryAirOrbit(polityId, PatrolEntityKind.AttackHelicopter, hqX, hqZ, 24000L);
                TryAirOrbit(polityId, PatrolEntityKind.ReconUav, hqX, hqZ, 36000L);
                TryAirOrbit(polityId, PatrolEntityKind.CapFighter, hqX, hqZ, 48000L);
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

            foreach (uint polityId in controller.World.Polities.Keys)
            {
                if (polityId == 0u)
                {
                    continue;
                }

                long xCm = (polityId % 8u) * CmPerTile * 16L;
                long zCm = (polityId / 8u) * CmPerTile * 16L;

                try
                {
                    var cp = new BorderCheckpoint
                    {
                        CheckpointId = "fw-cp-" + polityId,
                        OwnerPolityId = polityId,
                        RoadSlotId = -1,
                        Tile = new TileCoord(),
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
            if (_controller.SandboxSettings == null || !_controller.SandboxSettings.AiAutonomyEnabled)
            {
                return;
            }

            GodSandboxSettings sandbox = _controller.SandboxSettings;
            if (sandbox.Delegation == DelegationMask.Manual)
            {
                return;
            }

            foreach (uint polityId in _controller.World.Polities.Keys)
            {
                var snapshot = new DelegatedPolitySnapshot
                {
                    PolityId = polityId,
                    IsPlayerPolity = polityId == LivingWorldController.PlayerPolityId,
                    Tick = _controller.DayCount,
                    TechTier = 1,
                    TreasuryMinor = 0L,
                    FoodStock = 0L,
                    FuelStock = 0L,
                    SteelPartsStock = 0L,
                    MunitionsStock = 0L,
                    PowerReserveStock = 0L,
                    Population = 0
                };

                DelegationProfile profile = DelegationProfile.Selective(
                    (sandbox.Delegation & DelegationMask.MayorBot) != 0,
                    (sandbox.Delegation & DelegationMask.PresidentBot) != 0,
                    (sandbox.Delegation & DelegationMask.GeneralBot) != 0,
                    MapDifficulty(sandbox.DifficultyTier));

                try
                {
                    _bots.Evaluate(snapshot, profile);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning(LogPrefix + "Delegation evaluation failed for " + polityId + ": " + ex.Message);
                }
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
