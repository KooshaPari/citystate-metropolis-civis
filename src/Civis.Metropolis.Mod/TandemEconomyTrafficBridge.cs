using System;
using System.Collections.Generic;
using System.Globalization;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// M2+M3 Material Economy &amp; Road-Coupled Traffic Convoy Bridge.
    /// - Owns MaterialEconomyEngine (and its CommutingAndLaborService, RoadConvoyCoordinator, CausalShortageTracer).
    /// - Syncs player LotManager.lots in staggered batches (never 10k lots/frame) into CityLotSummary,
    ///   and derives AI polity summaries via DeriveCityLotSummaryFromFacilities.
    /// - Rebuilds convoy route graph on OnCityReady and SGModAPI.RoadNetworkChanged via SGModEdit road/junction slots.
    /// - Inside SGModAPI.TrafficUpdated (strictly main-thread safe window), reads inverted TrafficNetwork.roadFlows[r]
    ///   (1.0 = free flow, 0.0 = gridlock) and live lane agent speeds on active convoy roads, converting to
    ///   congestionBp = Clamp(RoundToInt((1f - effectiveFlow) * 10000f), 0, 10000) and feeding RoadConvoyCoordinator!
    /// </summary>
    public sealed class TandemEconomyTrafficBridge : IDisposable
    {
        private const int DefaultConvoyTravelTicks = 4;

        private readonly CivisMetropolisMod _mod;

        // Pre-allocated zero-GC traffic sampling buffers (strictly main-thread inside SGModAPI.TrafficUpdated)
        private readonly int[] _roadCongestionBp = new int[SG.MAX_ROADS];
        private readonly List<int> _activeConvoyRoadSlots = new List<int>(64);
        private readonly List<TrafficEdgeSample> _trafficSamplesBuffer = new List<TrafficEdgeSample>(64);
        private readonly Dictionary<string, int> _edgeToRoadSlot = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _registeredRouteEdges = new HashSet<string>(StringComparer.Ordinal);

        // Rolling staggered LotManager.lots telemetry state
        private int _lotSweepCursor;
        private int _accResLots;
        private int _accComLots;
        private int _accIndLots;
        private int _accHousingCap;
        private int _accActivePop;
        private int _accIndCap;
        private long _accTaxBase;
        private long _accRoadCongSum;
        private int _accRoadCongCount;

        private LivingWorldController _controller;
        private bool _roadGraphDirty;
        private bool _disposed;

        public GameCapabilityCatalog Catalog { get; private set; }
        public MaterialEconomyEngine Engine { get; private set; }
        public CommutingAndLaborService Labor => Engine?.Labor;
        public RoadConvoyCoordinator Convoys => Engine?.Convoys;
        public CausalShortageTracer ShortageTracer => Engine?.ShortageTracer;
        public DailyEconomyReport LastDailyReport { get; private set; }
        public int LastObservedAvgCongestionBp { get; private set; }
        public int ActiveRouteEdgeCount => _registeredRouteEdges.Count;

        public TandemEconomyTrafficBridge(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
        }

        public void InitializeForCity(
            LivingWorldController controller,
            GameCapabilityCatalog catalog,
            ITandemFacilityHost facilityBridge,
            TandemPersistenceState persisted)
        {
            if (controller == null || !controller.IsInitialized || catalog == null)
            {
                return;
            }

            _controller = controller;
            Catalog = catalog;
            _roadGraphDirty = false;
            ResetLotSweepAccumulators();
            Array.Clear(_roadCongestionBp, 0, _roadCongestionBp.Length);
            _activeConvoyRoadSlots.Clear();
            _trafficSamplesBuffer.Clear();
            _edgeToRoadSlot.Clear();
            _registeredRouteEdges.Clear();

            Engine = new MaterialEconomyEngine(controller.World, catalog);

            // 1. Ensure double-entry accounts and starter stocks for every polity
            foreach (PolityState polity in controller.World.Polities.Values)
            {
                long openingCash = polity.PolityId == LivingWorldController.PlayerPolityId
                    ? LivingWorldController.DefaultPlayerTreasuryMinor
                    : LivingWorldController.DefaultNeighborTreasuryMinor;

                Engine.EnsurePolityAccounts(polity.PolityId, openingCash);

                if (polity.HqSiteId != 0u && controller.World.Sites.ContainsKey(polity.HqSiteId))
                {
                    bool isFreshWorld = persisted == null
                        || persisted.Facilities == null
                        || persisted.Facilities.Count == 0;
                    SeedStarterStocksIfEmpty(polity.PolityId, polity.HqSiteId, isFreshWorld);
                }
            }

            // 2. Restore persisted facilities if present; otherwise bootstrap starter HQ/Depot facilities
            bool restoredAny = false;
            if (persisted != null && persisted.Facilities != null && persisted.Facilities.Count > 0)
            {
                for (int i = 0; i < persisted.Facilities.Count; i++)
                {
                    TandemFacilityRecord rec = persisted.Facilities[i];
                    if (rec == null || !controller.World.Polities.ContainsKey(rec.PolityId))
                    {
                        continue;
                    }

                    if (!catalog.TryGet(rec.StructureId, out _))
                    {
                        continue;
                    }

                    if (Engine.Facilities.ContainsKey(rec.SiteId))
                    {
                        continue;
                    }

                    try
                    {
                        FacilityInstance inst = Engine.RegisterFacility(
                            polityId: rec.PolityId,
                            siteId: rec.SiteId,
                            structureId: rec.StructureId,
                            displayName: string.IsNullOrWhiteSpace(rec.DisplayName) ? rec.StructureId : rec.DisplayName,
                            tile: new TileCoord(rec.TileX, rec.TileY),
                            isCoastal: rec.IsCoastal,
                            roadDistanceToHousingMeters: 400,
                            accessRoadEdgeId: string.Empty,
                            primarySupplyDepotSiteId: rec.PrimarySupplyDepotSiteId,
                            alreadyConstructed: rec.ConstructionDaysRemaining <= 0);
                        inst.ConstructionDaysRemaining = Math.Max(0, rec.ConstructionDaysRemaining);
                        restoredAny = true;

                        if (facilityBridge != null)
                        {
                            Color col = ResolvePolityColor(controller.World, rec.PolityId);
                            facilityBridge.RenderFacilityVisual(inst, controller.Grid, col);
                        }
                    }
                    catch (Exception ex)
                    {
                        _mod.LogWarning("[CivisMetropolis] Skipped persisted facility #" + rec.SiteId + ": " + ex.Message);
                    }
                }
            }

            if (!restoredAny)
            {
                BootstrapStarterFacilities(controller, facilityBridge);
            }

            // 3. Build initial convoy road graph from live SGModEdit road slots
            RebuildConvoyRoadGraph();

            // 4. Seed initial derived lot summaries for AI polities
            RefreshAiLotSummaries();

            _mod.Log("[CivisMetropolis] TandemEconomyTrafficBridge ready: facilities=" + Engine.Facilities.Count
                + ", routeEdges=" + _registeredRouteEdges.Count + ".");
        }

        public void MarkRoadGraphDirty()
        {
            if (AiSettlementBuilder.IsAiCommitting)
            {
                return;
            }

            _roadGraphDirty = true;
        }

        /// <summary>
        /// Staggered/batched LotManager.lots scan (called from Update; never scans 10k lots in one frame).
        /// Also lazily rebuilds the convoy road graph if RoadNetworkChanged fired.
        /// </summary>
        public void PumpLotTelemetryBatch(int batchSize = 256)
        {
            if (_disposed || Engine == null || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            if (_roadGraphDirty)
            {
                _roadGraphDirty = false;
                RebuildConvoyRoadGraph();
            }

            LotManager lm = LotManager._;
            LotUnit[] lots = LotManager.lots;
            if (lm == null || lots == null)
            {
                return;
            }

            int upper = Math.Min(lm.nextAvailableIndex, lots.Length);
            if (upper <= 0)
            {
                return;
            }

            int processed = 0;
            while (_lotSweepCursor < upper && processed < batchSize)
            {
                LotUnit lot = lots[_lotSweepCursor++];
                processed++;

                if (lot == null || lot.data == null || lot.data.state != LotState.Built)
                {
                    continue;
                }

                switch (lot.rci)
                {
                    case RCI.R:
                        _accResLots++;
                        _accHousingCap += Math.Max(0, lot.data.BuiltCapacity());
                        _accActivePop += Math.Max(0, lot.data.residents);
                        _accTaxBase += Math.Max(10L, lot.data.residents * 12L);
                        break;

                    case RCI.C:
                    case RCI.O:
                        _accComLots++;
                        _accTaxBase += Math.Max(20L, lot.data.jobs * 18L);
                        break;

                    case RCI.I:
                        _accIndLots++;
                        _accIndCap += Math.Max(1, lot.data.jobs / 4 + lot.data.deliveries);
                        _accTaxBase += Math.Max(25L, lot.data.jobs * 15L);
                        break;
                }

                int roadIdx = lot.data.accessAllRoadsIndex;
                if ((uint)roadIdx < (uint)_roadCongestionBp.Length)
                {
                    _accRoadCongSum += _roadCongestionBp[roadIdx];
                    _accRoadCongCount++;
                }
            }

            if (_lotSweepCursor >= upper)
            {
                CommitPlayerLotSummary();
                ResetLotSweepAccumulators();
            }
        }

        /// <summary>
        /// Main-thread safe handler invoked strictly from SGModAPI.TrafficUpdated
        /// (after TrafficManager.LateUpdate completes its job handle).
        /// Converts inverted TrafficNetwork.roadFlows[r] (1.0=free, 0.0=gridlock) into 0..10000 bp
        /// congestion and feeds RoadConvoyCoordinator.UpdateTrafficSamples with zero per-frame GC.
        /// </summary>
        public void OnTrafficUpdated()
        {
            if (_disposed || Engine == null || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            if (TrafficManager._ == null || !TrafficManager.allAgents.IsCreated)
            {
                return;
            }

            var trafficData = TrafficManager._.GetTrafficData();
            var allAgents = TrafficManager.allAgents;
            TrafficNode[] allNodes = TrafficManager.allNodes;
            float[] roadFlows = TrafficNetwork.roadFlows;
            float[] drivingSpeeds = TrafficNetwork.roadDrivingSpeeds;
            int maxRoad = Math.Min(SGModEdit.RoadSlots, SG.MAX_ROADS);

            if (allNodes == null || roadFlows == null || drivingSpeeds == null || maxRoad <= 0)
            {
                return;
            }

            // 1. Sample live instantaneous lane speed + EMA roadFlows ONLY on active convoy roads
            long bpSum = 0L;
            int bpCount = 0;

            for (int k = 0; k < _activeConvoyRoadSlots.Count; k++)
            {
                int r = _activeConvoyRoadSlots[k];
                if ((uint)r >= (uint)maxRoad)
                {
                    continue;
                }

                float targetSpeed = drivingSpeeds[r];
                float emaFlow = Mathf.Clamp01(roadFlows[r]);
                float effectiveFlow = emaFlow;

                if (targetSpeed > 0.1f)
                {
                    float speedSum = 0f;
                    int sampled = 0;
                    int baseIdx = r * SG.NODES_PER_ROAD;
                    for (int j = 0; j < SG.NODES_PER_ROAD; j++)
                    {
                        int nodeIdx = baseIdx + j;
                        if ((uint)nodeIdx >= (uint)allNodes.Length)
                        {
                            break;
                        }

                        ref TrafficNode node = ref allNodes[nodeIdx];
                        if (!node.exists || node.commute != 0 || node.connections == null || node.connections.Length == 0)
                        {
                            continue;
                        }

                        int laneSamples = 0;
                        foreach (int agentIdx in trafficData.GetValuesForKey(nodeIdx))
                        {
                            if ((uint)agentIdx < (uint)allAgents.Length)
                            {
                                speedSum += allAgents[agentIdx].speed;
                                sampled++;
                                if (++laneSamples == 8)
                                {
                                    break;
                                }
                            }
                        }
                    }

                    if (sampled >= 2)
                    {
                        float liveFlow = Mathf.Clamp01((speedSum / sampled) / targetSpeed);
                        effectiveFlow = Mathf.Lerp(emaFlow, liveFlow, 0.65f);
                    }
                }

                // CRITICAL T1 INVERT: 1.0 = free flow => 0 bp congestion; 0.0 = gridlock => 10000 bp
                int congBp = Mathf.Clamp(Mathf.RoundToInt((1f - effectiveFlow) * 10000f), 0, 10000);
                _roadCongestionBp[r] = congBp;
                bpSum += congBp;
                bpCount++;
            }

            if (bpCount > 0)
            {
                LastObservedAvgCongestionBp = (int)(bpSum / bpCount);
            }

            // 2. Push road congestion samples into RoadConvoyCoordinator (reusing pre-allocated buffer)
            _trafficSamplesBuffer.Clear();
            foreach (KeyValuePair<string, int> kv in _edgeToRoadSlot)
            {
                int slot = kv.Value;
                int cong = (uint)slot < (uint)_roadCongestionBp.Length ? _roadCongestionBp[slot] : 0;
                _trafficSamplesBuffer.Add(new TrafficEdgeSample(kv.Key, cong, roadClosed: false));
            }

            if (_trafficSamplesBuffer.Count > 0)
            {
                Engine.Convoys.UpdateTrafficSamples(_controller.World, _trafficSamplesBuffer);
            }
        }

        /// <summary>
        /// Steps the daily material economy, refreshes AI summaries, dispatches automated supply
        /// convoys where needed, and advances road-coupled convoys.
        /// </summary>
        public DailyEconomyReport StepDay()
        {
            if (_disposed || Engine == null || _controller == null || !_controller.IsInitialized)
            {
                return null;
            }

            RefreshAiLotSummaries();
            DispatchNeededSupplyConvoys();
            LastDailyReport = Engine.StepDay(convoyTicks: 2);
            return LastDailyReport;
        }

        public void RebuildConvoyRoadGraph()
        {
            if (Engine == null || _controller == null || !_controller.IsInitialized)
            {
                return;
            }

            _edgeToRoadSlot.Clear();
            _activeConvoyRoadSlots.Clear();

            // Collect valid live road slots and their midpoints
            int roadSlots = 0;
            try { roadSlots = Math.Min(SGModEdit.RoadSlots, SG.MAX_ROADS); } catch { roadSlots = 0; }

            var validRoads = new List<(int slot, Vector3 mid)>(Math.Min(roadSlots, 256));
            for (int r = 0; r < roadSlots; r++)
            {
                if (SGModEdit.TryGetRoad(r, out SGModEdit.Road road) && road.length > 1f)
                {
                    Vector3 mid = (road.start + road.end) * 0.5f;
                    validRoads.Add((r, mid));
                }
            }

            // Connect every registered facility to its polity HQ / primary supply depot
            var seenRoadSlots = new HashSet<int>();
            foreach (FacilityInstance fac in Engine.Facilities.Values)
            {
                uint hubSiteId = fac.PrimarySupplyDepotSiteId != 0u
                    ? fac.PrimarySupplyDepotSiteId
                    : FindPolitySupplyDepotOrHq(fac.PolityId);

                if (hubSiteId == 0u || hubSiteId == fac.SiteId)
                {
                    continue;
                }

                RegisterLinkBetweenSites(fac.SiteId, hubSiteId, validRoads, seenRoadSlots, isWater: false);
            }

            // Connect neighboring polity HQs with regional trade corridors
            var hqSites = new List<uint>();
            foreach (PolityState p in _controller.World.Polities.Values)
            {
                if (p.HqSiteId != 0u && _controller.World.Sites.ContainsKey(p.HqSiteId))
                {
                    hqSites.Add(p.HqSiteId);
                }
            }

            for (int i = 0; i < hqSites.Count; i++)
            {
                for (int j = i + 1; j < hqSites.Count; j++)
                {
                    RegisterLinkBetweenSites(hqSites[i], hqSites[j], validRoads, seenRoadSlots, isWater: false);
                }
            }
        }

        public void ConnectFacilityToRoadGraph(FacilityInstance fac)
        {
            if (Engine == null || _controller == null || fac == null)
            {
                return;
            }

            uint hub = fac.PrimarySupplyDepotSiteId != 0u
                ? fac.PrimarySupplyDepotSiteId
                : FindPolitySupplyDepotOrHq(fac.PolityId);
            if (hub == 0u || hub == fac.SiteId)
            {
                return;
            }

            string edgeId = MakeEdgeId(hub, fac.SiteId);
            if (!_registeredRouteEdges.Contains(edgeId))
            {
                Engine.Convoys.RegisterRouteEdge(
                    _controller.World,
                    edgeId,
                    hub,
                    fac.SiteId,
                    DefaultConvoyTravelTicks,
                    isWaterRoute: fac.IsCoastal && string.Equals(fac.StructureId, "NavalPier", StringComparison.Ordinal),
                    bidirectional: true);
                _registeredRouteEdges.Add(edgeId);
                fac.AccessRoadEdgeId = edgeId;
                _roadGraphDirty = true;
            }
        }

        public uint FindPolitySupplyDepotOrHq(uint polityId)
        {
            if (Engine != null)
            {
                foreach (FacilityInstance fac in Engine.Facilities.Values)
                {
                    if (fac.PolityId == polityId && string.Equals(fac.StructureId, "SupplyDepot", StringComparison.Ordinal))
                    {
                        return fac.SiteId;
                    }
                }
            }

            if (_controller != null && _controller.World.Polities.TryGetValue(polityId, out PolityState p))
            {
                return p.HqSiteId;
            }

            return 0u;
        }

        public List<TandemFacilityRecord> SnapshotFacilities()
        {
            var list = new List<TandemFacilityRecord>();
            if (Engine == null)
            {
                return list;
            }

            foreach (FacilityInstance f in Engine.Facilities.Values)
            {
                list.Add(new TandemFacilityRecord
                {
                    SiteId = f.SiteId,
                    PolityId = f.PolityId,
                    StructureId = f.StructureId,
                    DisplayName = f.DisplayName,
                    TileX = f.Tile.X,
                    TileY = f.Tile.Y,
                    IsCoastal = f.IsCoastal,
                    ConstructionDaysRemaining = f.ConstructionDaysRemaining,
                    PrimarySupplyDepotSiteId = f.PrimarySupplyDepotSiteId
                });
            }

            list.Sort((a, b) => a.SiteId.CompareTo(b.SiteId));
            return list;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Catalog = null;
            Engine = null;
            LastDailyReport = null;
            _controller = null;
            _activeConvoyRoadSlots.Clear();
            _trafficSamplesBuffer.Clear();
            _edgeToRoadSlot.Clear();
            _registeredRouteEdges.Clear();
        }

        private void BootstrapStarterFacilities(LivingWorldController controller, ITandemFacilityHost facilityBridge)
        {
            foreach (PolityState polity in controller.World.Polities.Values)
            {
                if (polity.HqSiteId == 0u || !controller.World.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
                {
                    continue;
                }

                if (Engine.Facilities.ContainsKey(hq.SiteId))
                {
                    continue;
                }

                FacilityInstance hqFac = Engine.RegisterFacility(
                    polityId: polity.PolityId,
                    siteId: hq.SiteId,
                    structureId: "CommandHq",
                    displayName: polity.Name + " Command HQ",
                    tile: hq.Tile,
                    isCoastal: false,
                    roadDistanceToHousingMeters: 200,
                    accessRoadEdgeId: string.Empty,
                    primarySupplyDepotSiteId: hq.SiteId,
                    alreadyConstructed: true);

                if (facilityBridge != null && polity.PolityId != LivingWorldController.PlayerPolityId)
                {
                    facilityBridge.RenderFacilityVisual(hqFac, controller.Grid, ResolvePolityColor(controller.World, polity.PolityId));
                }
            }
        }

        private void SeedStarterStocksIfEmpty(uint polityId, uint hqSiteId, bool isFreshWorld)
        {
            int existingSteel = Engine.GetSiteGoodQuantity(hqSiteId, MaterialGood.SteelParts);
            int existingFuel = Engine.GetSiteGoodQuantity(hqSiteId, MaterialGood.Fuel);
            if (existingSteel > 0 || existingFuel > 0)
            {
                return;
            }

            bool isPlayer = polityId == LivingWorldController.PlayerPolityId;
            int mult = isPlayer ? 2 : 1;
            int bonus = isFreshWorld && _mod.Settings != null ? _mod.Settings.StartingMaterialUnits : 0;

            Engine.SeedInitialStock(polityId, hqSiteId, MaterialGood.Food, 40 * mult);
            Engine.SeedInitialStock(polityId, hqSiteId, MaterialGood.Fuel, 35 * mult);
            Engine.SeedInitialStock(polityId, hqSiteId, MaterialGood.SteelParts, 45 * mult + bonus);
            Engine.SeedInitialStock(polityId, hqSiteId, MaterialGood.Munitions, 30 * mult + bonus);
            Engine.SeedInitialStock(polityId, hqSiteId, MaterialGood.PowerReserve, 30 * mult);
        }

        private void CommitPlayerLotSummary()
        {
            if (Engine == null || _controller == null)
            {
                return;
            }

            int avgCong = _accRoadCongCount > 0 ? (int)(_accRoadCongSum / _accRoadCongCount) : LastObservedAvgCongestionBp;
            var summary = new CityLotSummary(
                polityId: LivingWorldController.PlayerPolityId,
                residentialLotCount: _accResLots,
                commercialLotCount: _accComLots,
                industrialLotCount: _accIndLots,
                totalHousingCapacity: Math.Max(100, _accHousingCap),
                activePopulation: Math.Max(80, _accActivePop),
                industrialCapacityUnits: Math.Max(10, _accIndCap),
                dailyTaxRevenueMinor: Math.Max(5000L, _accTaxBase),
                averageRoadCongestionBp: Mathf.Clamp(avgCong, 0, 10000));

            Engine.SubmitCityLotSummary(summary);
        }

        private void RefreshAiLotSummaries()
        {
            if (Engine == null || _controller == null)
            {
                return;
            }

            foreach (PolityState polity in _controller.World.Polities.Values)
            {
                if (polity.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                CityLotSummary derived = Engine.DeriveCityLotSummaryFromFacilities(polity.PolityId);
                Engine.SubmitCityLotSummary(derived);
            }
        }

        private void DispatchNeededSupplyConvoys()
        {
            if (Engine == null || _controller == null)
            {
                return;
            }

            // Keep convoy count bounded and dispatch when a non-HQ facility is low on Fuel or Munitions
            int dispatched = 0;
            foreach (FacilityInstance fac in Engine.Facilities.Values)
            {
                if (dispatched >= 4)
                {
                    break;
                }

                if (!fac.IsOperational)
                {
                    continue;
                }

                uint hub = fac.PrimarySupplyDepotSiteId != 0u
                    ? fac.PrimarySupplyDepotSiteId
                    : FindPolitySupplyDepotOrHq(fac.PolityId);

                if (hub == 0u || hub == fac.SiteId)
                {
                    continue;
                }

                MaterialGood needed = fac.LastShortageGood ?? MaterialGood.Fuel;
                int destQty = Engine.GetSiteGoodQuantity(fac.SiteId, needed);
                int hubQty = Engine.GetSiteGoodQuantity(hub, needed);
                if (destQty < 4 && hubQty >= 8)
                {
                    try
                    {
                        Engine.Convoys.DispatchSupplyConvoy(
                            _controller.World,
                            fac.PolityId,
                            hub,
                            fac.SiteId,
                            needed,
                            quantity: 5,
                            maritimeOnly: false);
                        dispatched++;
                    }
                    catch
                    {
                        // Route may not yet be connected or stock reserved
                    }
                }
            }
        }

        private void RegisterLinkBetweenSites(
            uint siteA,
            uint siteB,
            List<(int slot, Vector3 mid)> validRoads,
            HashSet<int> seenRoadSlots,
            bool isWater)
        {
            if (siteA == 0u || siteB == 0u || siteA == siteB)
            {
                return;
            }

            string edgeId = MakeEdgeId(siteA, siteB);
            if (!_registeredRouteEdges.Contains(edgeId))
            {
                Engine.Convoys.RegisterRouteEdge(
                    _controller.World,
                    edgeId,
                    siteA,
                    siteB,
                    DefaultConvoyTravelTicks,
                    isWaterRoute: isWater,
                    bidirectional: true);
                _registeredRouteEdges.Add(edgeId);
            }

            // Map edge to nearest live road slot so TrafficUpdated congestion physically slows convoys on this edge
            if (validRoads.Count > 0
                && _controller.World.Sites.TryGetValue(siteA, out BaseSiteState sA)
                && _controller.World.Sites.TryGetValue(siteB, out BaseSiteState sB))
            {
                Vec3 pA = _controller.Grid.TileToWorldCenter(sA.Tile);
                Vec3 pB = _controller.Grid.TileToWorldCenter(sB.Tile);
                Vector3 targetMid = new Vector3((pA.X + pB.X) * 0.5f, 0f, (pA.Z + pB.Z) * 0.5f);

                int bestSlot = validRoads[0].slot;
                float bestDistSq = float.MaxValue;
                for (int i = 0; i < validRoads.Count; i++)
                {
                    Vector3 d = validRoads[i].mid - targetMid;
                    float distSq = d.x * d.x + d.z * d.z;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestSlot = validRoads[i].slot;
                    }
                }

                _edgeToRoadSlot[edgeId] = bestSlot;
                if (seenRoadSlots.Add(bestSlot))
                {
                    _activeConvoyRoadSlots.Add(bestSlot);
                }
            }
        }

        private void ResetLotSweepAccumulators()
        {
            _lotSweepCursor = 0;
            _accResLots = 0;
            _accComLots = 0;
            _accIndLots = 0;
            _accHousingCap = 0;
            _accActivePop = 0;
            _accIndCap = 0;
            _accTaxBase = 0L;
            _accRoadCongSum = 0L;
            _accRoadCongCount = 0;
        }

        private static string MakeEdgeId(uint a, uint b)
        {
            uint lo = a < b ? a : b;
            uint hi = a < b ? b : a;
            return "road_" + lo.ToString(CultureInfo.InvariantCulture) + "_" + hi.ToString(CultureInfo.InvariantCulture);
        }

        private static Color ResolvePolityColor(CivisWorldState world, uint polityId)
        {
            if (world != null && world.Polities.TryGetValue(polityId, out PolityState p)
                && !string.IsNullOrWhiteSpace(p.ColorHex)
                && ColorUtility.TryParseHtmlString(p.ColorHex, out Color parsed))
            {
                return parsed;
            }

            return polityId == LivingWorldController.PlayerPolityId
                ? new Color(0.15f, 0.45f, 0.92f, 1f)
                : new Color(0.75f, 0.35f, 0.25f, 1f);
        }
    }
}
