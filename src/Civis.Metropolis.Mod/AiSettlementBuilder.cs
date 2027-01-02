using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.Mod.HarmonyShims;
using Dreamteck.Splines;
using UnityEngine;
using UnityEngine.Rendering;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Materializes host-neutral SettlementBuildOrders into real, save-persistent Citystate Metropolis
    /// connected 3D road networks, compound fences, large structural props (via SGModEdit with
    /// TerritoryBuildGateShim bypass guard), and genuine multi-story modular Citystate Metropolis
    /// buildings assembled from Assets._.allBuildingSets (zero player budget impact).
    /// </summary>
    public sealed class AiSettlementBuilder : IDisposable
    {
        private const float MaxCampSlopeDeltaMeters = 8.5f;
        private const float BuildingCellSizeMeters = 6f;
        private const float RoadEndpointSnapRadiusMeters = 2.5f;
        private const float RoadFallbackSnapRadiusMeters = 8f;
        private const float MinRoadSegmentLengthMeters = 6.5f;
        private const float MaxRoadGradeDeltaMeters = 10.5f;
        private const float DroppedRoadLogIntervalSeconds = 5f;

        private static readonly float[] RoadSampleTs = { 0f, 0.25f, 0.5f, 0.75f, 1f };

        private readonly HashSet<string> _droppedRoadGaps = new HashSet<string>();
        private float _lastDroppedRoadLogTime = -100f;

        /// <summary>Planned connected edges that remained unbuildable after the one-time fallback snap.</summary>
        public IReadOnlyCollection<string> DroppedRoadGaps => _droppedRoadGaps;

        private static readonly string[] LandmarkKeywords =
        {
            "tent", "gazebo", "kiosk", "stall", "shed", "monument", "pavilion",
            "tower", "booth", "shelter", "stage", "arch", "pergola", "warehouse",
            "hangar", "building", "house", "cabin", "depot", "bunker", "hut", "structure"
        };

        private static readonly string[] TinyClutterKeywords =
        {
            "bench", "lamp", "light", "bush", "flower", "bed", "planter", "trash",
            "bin", "table", "chair", "sign", "bollard", "hydrant", "pot", "shrub",
            "hedge", "tree", "grass", "rock", "stone", "fence", "path", "cone",
            "post", "mailbox", "umbrella", "swing", "slide", "sandbox", "seesaw",
            "stool", "can", "crate", "barrel", "vase", "potted", "shrub"
        };

        private readonly CivisMetropolisMod _mod;
        private readonly Queue<SettlementBuildOrder> _orderQueue = new Queue<SettlementBuildOrder>();
        private readonly List<SettlementBuildOrder> _deferredSeedOrders = new List<SettlementBuildOrder>();
        private readonly Dictionary<uint, int> _seedAnchorRetryCounts = new Dictionary<uint, int>();
        private readonly List<int> _largeProps = new List<int>();
        private readonly List<int> _mediumProps = new List<int>();
        private readonly List<int> _smallProps = new List<int>();
        private readonly Dictionary<int, string> _propNames = new Dictionary<int, string>();

        private readonly List<Set> _civicBuildingSets = new List<Set>();
        private readonly List<Set> _commercialBuildingSets = new List<Set>();
        private readonly List<Set> _residentialBuildingSets = new List<Set>();
        private readonly List<Set> _industrialBuildingSets = new List<Set>();
        private readonly List<Set> _fortBuildingSets = new List<Set>();
        private readonly List<Set> _allUsableBuildingSets = new List<Set>();
        private readonly List<LotUnit> _spawnedDetachedLots = new List<LotUnit>();
        private readonly PlacementSpatialIndex _occupied = new PlacementSpatialIndex();
        private readonly List<object> _vpigPropOwnerKeys = new List<object>();
        private readonly HashSet<string> _spawnedBuildingKeys = new HashSet<string>();
        private CivisAssetMeshRegistry _assetRegistry;

        private GameObject _buildingsRoot;
        private byte _roadStyle12;
        private byte _roadStyle6;
        private int _perimeterFenceIdx = -1;
        private bool _catalogReady;
        private bool _disposed;

        /// <summary>
        /// True while AI SGModEdit.Commit() is running so RoadNetworkChanged listeners can ignore AI commits.
        /// </summary>
        public static bool IsAiCommitting { get; private set; }

        public int QueuedOrderCount => _orderQueue.Count;
        public int ExecutedOrdersCount { get; private set; }
        public int SpawnedBuildingsCount { get; private set; }

        public AiSettlementBuilder(CivisMetropolisMod mod)
        {
            _mod = mod;
        }

        public void InitializeCatalog()
        {
            _largeProps.Clear();
            _mediumProps.Clear();
            _smallProps.Clear();
            _propNames.Clear();
            _civicBuildingSets.Clear();
            _commercialBuildingSets.Clear();
            _residentialBuildingSets.Clear();
            _industrialBuildingSets.Clear();
            _fortBuildingSets.Clear();
            _allUsableBuildingSets.Clear();
            _perimeterFenceIdx = -1;

            try
            {
                _roadStyle12 = FindRoadStyle(12, preferFootpath: false);
                _roadStyle6 = FindRoadStyle(6, preferFootpath: false);

                DiscoverBuildingSets();
                DiscoverStructuralProps();
                if (_assetRegistry == null)
                {
                    _assetRegistry = CivisAssetMeshRegistry.AcquireShared(_mod);
                }

                if (Assets._ != null && Assets._.Fences_FenceTool != null)
                {
                    GameObject[] fences = Assets._.Fences_FenceTool;
                    for (int i = 0; i < fences.Length; i++)
                    {
                        GameObject go = fences[i];
                        if (go != null && !Activities.IsPath(go))
                        {
                            _perimeterFenceIdx = i;
                            break;
                        }
                    }
                }

                _catalogReady = true;
                _mod?.Log("[CivisMetropolis] AiSettlementBuilder catalog ready: road12=" + _roadStyle12
                    + ", road6=" + _roadStyle6
                    + ", buildingSets(total/civic/comm/res/ind)=" + _allUsableBuildingSets.Count
                    + "/" + _civicBuildingSets.Count
                    + "/" + _commercialBuildingSets.Count
                    + "/" + _residentialBuildingSets.Count
                    + "/" + _industrialBuildingSets.Count
                    + ", structuralProps(L/M/S)=" + _largeProps.Count + "/" + _mediumProps.Count + "/" + _smallProps.Count
                    + ", fenceIdx=" + _perimeterFenceIdx + ".");
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] AiSettlementBuilder catalog discovery warning: " + ex.Message);
            }
        }

        public void Enqueue(SettlementBuildOrder order)
        {
            if (order != null && !_disposed)
            {
                _orderQueue.Enqueue(order);
            }
        }

        public void EnqueueRange(IEnumerable<SettlementBuildOrder> orders)
        {
            if (orders == null || _disposed)
            {
                return;
            }

            foreach (SettlementBuildOrder order in orders)
            {
                if (order != null)
                {
                    _orderQueue.Enqueue(order);
                }
            }
        }

        public void ClearQueue()
        {
            _orderQueue.Clear();
            _deferredSeedOrders.Clear();
            _seedAnchorRetryCounts.Clear();
        }

        /// <summary>
        /// Spawns one AI building on behalf of another bridge (UrbanPlanBridge) through the
        /// same road-clearance, dedup and detached-lot ownership path as settlement orders.
        /// </summary>
        public bool TrySpawnCoordinatedBuilding(uint polityId, PlannedBuildingPlacement placement)
        {
            if (_disposed || !_catalogReady)
            {
                return false;
            }

            if (!TrySpawnModularBuilding(polityId, SpawnedBuildingsCount, placement, out _))
            {
                return false;
            }

            SpawnedBuildingsCount++;
            return true;
        }

        private struct PropCandidate
        {
            public int Index;
            public string Name;
            public Vector3 Size;
            public float Score;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _orderQueue.Clear();
            _deferredSeedOrders.Clear();
            _seedAnchorRetryCounts.Clear();
            _occupied.ClearDetached();
            _spawnedBuildingKeys.Clear();
            if (_assetRegistry != null)
            {
                _assetRegistry.Release();
                _assetRegistry = null;
            }

            for (int i = 0; i < _vpigPropOwnerKeys.Count; i++)
            {
                try { VPIGPropManager.Unregister(_vpigPropOwnerKeys[i]); } catch { }
            }
            _vpigPropOwnerKeys.Clear();

            for (int i = 0; i < _spawnedDetachedLots.Count; i++)
            {
                DetachedVpigLotSpawner.UnregisterAndDestroy(_spawnedDetachedLots[i]);
            }
            _spawnedDetachedLots.Clear();

            if (_buildingsRoot != null)
            {
                try { UnityEngine.Object.Destroy(_buildingsRoot); } catch { }
                _buildingsRoot = null;
            }
        }

        /// <summary>
        /// Re-materializes persisted architectural buildings when loading an existing Civis Metropolis save
        /// (SGModEdit roads/fences/props are already saved natively by the game; managed rival buildings
        /// are reconstructed cleanly from PolitySettlementState.BuiltBuildings).
        /// </summary>
        public int RestorePersistedBuildings(LivingWorldController controller)
        {
            if (_disposed || controller == null || !controller.IsInitialized)
            {
                return 0;
            }

            if (!_catalogReady)
            {
                InitializeCatalog();
            }

            int restored = 0;
            foreach (KeyValuePair<uint, PolitySettlementState> kv in controller.SettlementStates)
            {
                if (kv.Key == LivingWorldController.PlayerPolityId || kv.Value == null || kv.Value.BuiltBuildings == null)
                {
                    continue;
                }

                List<PlannedBuildingPlacement> list = kv.Value.BuiltBuildings;
                for (int i = 0; i < list.Count; i++)
                {
                    if (TrySpawnModularBuilding(kv.Key, i, list[i], out _))
                    {
                        restored++;
                    }
                }
            }

            if (restored > 0)
            {
                _mod?.Log("[CivisMetropolis] Restored " + restored + " persisted AI architectural buildings across rival polities.");
            }

            return restored;
        }

        /// <summary>
        /// Processes up to <paramref name="maxOrders"/> queued build orders gently per frame
        /// so there is zero frame hitch and RoadTool.isBusy conflicts are cleanly deferred.
        /// </summary>
        public int ProcessQueueBudget(int maxOrders = 2)
        {
            if (_disposed || _orderQueue.Count == 0 || maxOrders <= 0)
            {
                return 0;
            }

            if (DataUI._ == null || !DataUI._.cityApproved)
            {
                return 0;
            }

            if (RoadTool._ != null && RoadTool._.isBusy)
            {
                return 0;
            }

            // Defer all AI HQ/camp/facility placement until the water mask is loaded,
            // otherwise viable land sites are committed before underwater rejection works.
            if (DetachedVpigLotSpawner.WaterDataPending())
            {
                return 0;
            }

            if (!_catalogReady)
            {
                InitializeCatalog();
            }

            int executed = 0;
            PlacementSpatialIndex.RebuildFromHost(_occupied);
            while (executed < maxOrders && _orderQueue.Count > 0)
            {
                if (RoadTool._ != null && RoadTool._.isBusy)
                {
                    break;
                }

                SettlementBuildOrder order = _orderQueue.Dequeue();
                ExecuteBuildOrder(order);
                executed++;
                ExecutedOrdersCount++;
            }

            if (_deferredSeedOrders.Count > 0)
            {
                for (int i = 0; i < _deferredSeedOrders.Count; i++)
                {
                    _orderQueue.Enqueue(_deferredSeedOrders[i]);
                }

                _deferredSeedOrders.Clear();
            }

            return executed;
        }

        /// <summary>
        /// Scans all existing player lots, roads, and props in the live city and claims their
        /// containing tiles for PlayerPolityId so pre-existing cities (e.g. Praxis_CivisTest)
        /// start 100% inside sovereign Player borders.
        /// </summary>
        public int AutoClaimExistingCityForPlayer(LivingWorldController controller)
        {
            if (controller == null || !controller.IsInitialized)
            {
                return 0;
            }

            var positions = new List<(float x, float z)>();

            try
            {
                if (LotManager.lots != null && LotManager._ != null)
                {
                    int limit = Mathf.Min(LotManager._.nextAvailableIndex, LotManager.lots.Length);
                    for (int i = 0; i < limit; i++)
                    {
                        LotUnit lu = LotManager.lots[i];
                        if (lu == null || lu.data == null || lu.data.state == LotState.Provisional)
                        {
                            continue;
                        }

                        positions.Add((lu.data.center.x, lu.data.center.z));
                        if (lu.data.bezierPoints != null)
                        {
                            for (int j = 0; j < lu.data.bezierPoints.Length; j++)
                            {
                                Vector3 bp = lu.data.bezierPoints[j].position;
                                positions.Add((bp.x, bp.z));
                            }
                        }
                    }
                }

                for (int i = 0; i < SGModEdit.RoadSlots; i++)
                {
                    if (!SGModEdit.TryGetRoad(i, out SGModEdit.Road r))
                    {
                        continue;
                    }

                    positions.Add((r.start.x, r.start.z));
                    Vector3 mid = SGModEdit.PointOn(r, 0.5f);
                    positions.Add((mid.x, mid.z));
                    positions.Add((r.end.x, r.end.z));
                }

                if (DataManager._ != null && DataManager._.allProps != null)
                {
                    var allProps = DataManager._.allProps;
                    for (int i = 0; i < allProps.Count; i++)
                    {
                        Vector3 p = allProps[i].data.position;
                        positions.Add((p.x, p.z));
                    }
                }
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] AutoClaimExistingCityForPlayer scan warning: " + ex.Message);
            }

            if (positions.Count == 0)
            {
                return 0;
            }

            int newlyClaimed = controller.SeedPlayerTerritoryFromPositions(positions);
            _mod?.Log("[CivisMetropolis] Auto-claimed " + newlyClaimed + " existing city tiles for Player from "
                + positions.Count + " sampled lots/roads/props.");
            return newlyClaimed;
        }

        public static bool IsDryLand(Vector3 worldPos)
        {
            float half = SG.HALFWORLD > 0 ? SG.HALFWORLD : 4096f;
            if (Mathf.Abs(worldPos.x) > half - 16f || Mathf.Abs(worldPos.z) > half - 16f)
            {
                return false;
            }

            try
            {
                if (TerrainMaskMap._ != null && TerrainMaskMap._.UnderWater(worldPos))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            return true;
        }

        public static bool IsFlatDrySpot(float x, float z)
        {
            Vector3 probe = new Vector3(x, 0f, z);
            if (!IsDryLand(probe))
            {
                return false;
            }

            try
            {
                float h0 = SGModEdit.GroundHeight(probe);
                float h1 = SGModEdit.GroundHeight(new Vector3(x + 16f, 0f, z));
                float h2 = SGModEdit.GroundHeight(new Vector3(x - 16f, 0f, z));
                float h3 = SGModEdit.GroundHeight(new Vector3(x, 0f, z + 16f));
                float h4 = SGModEdit.GroundHeight(new Vector3(x, 0f, z - 16f));

                float maxDelta = Mathf.Max(
                    Mathf.Max(Mathf.Abs(h0 - h1), Mathf.Abs(h0 - h2)),
                    Mathf.Max(Mathf.Abs(h0 - h3), Mathf.Abs(h0 - h4)));

                return maxDelta <= MaxCampSlopeDeltaMeters;
            }
            catch
            {
                return false;
            }
        }

        public bool IsTileDryLand(TileGrid grid, TileCoord tile)
        {
            if (grid == null)
            {
                return true;
            }

            Vec3 center = grid.TileToWorldCenter(tile);
            if (!IsDryLand(new Vector3(center.X, 0f, center.Z)))
            {
                return false;
            }

            float q = grid.TileSizeMeters * 0.25f;
            int dryQuadrants = 0;
            if (IsDryLand(new Vector3(center.X + q, 0f, center.Z + q))) dryQuadrants++;
            if (IsDryLand(new Vector3(center.X - q, 0f, center.Z + q))) dryQuadrants++;
            if (IsDryLand(new Vector3(center.X + q, 0f, center.Z - q))) dryQuadrants++;
            if (IsDryLand(new Vector3(center.X - q, 0f, center.Z - q))) dryQuadrants++;
            return dryQuadrants >= 2;
        }

        private void DiscoverBuildingSets()
        {
            if (Assets._ == null || Assets._.allBuildingSets == null)
            {
                return;
            }

            var setSampleNames = new List<string>();
            BuildingSets[] families = Assets._.allBuildingSets;
            for (int i = 0; i < families.Length; i++)
            {
                BuildingSets fam = families[i];
                if (fam == null || fam.lod0Sets == null || fam.lod0Sets.Length == 0)
                {
                    continue;
                }

                for (int j = 0; j < fam.lod0Sets.Length; j++)
                {
                    Set set = fam.lod0Sets[j];
                    if (!IsUsableBuildingSet(set) || DetachedVpigLotSpawner.IsExcludedRuralSetName(set.name))
                    {
                        continue;
                    }

                    _allUsableBuildingSets.Add(set);
                    if (setSampleNames.Count < 8)
                    {
                        setSampleNames.Add(fam.ToString() + ":" + set.name);
                    }

                    if (fam.service == ServiceType.Police
                        || fam.service == ServiceType.Fire
                        || fam.service == ServiceType.Hospital
                        || fam.service == ServiceType.HighSchool
                        || fam.service == ServiceType.University)
                    {
                        _civicBuildingSets.Add(set);
                        if (fam.service == ServiceType.Police || fam.service == ServiceType.Fire)
                        {
                            _fortBuildingSets.Add(set);
                        }
                    }
                    else if (fam.service == ServiceType.Depot
                        || fam.estate == EstateType.BI
                        || fam.estate == EstateType.AI
                        || fam.estate == EstateType.POW)
                    {
                        _industrialBuildingSets.Add(set);
                        _fortBuildingSets.Add(set);
                    }
                    else if (fam.estate == EstateType.BR
                        || fam.estate == EstateType.AR
                        || fam.estate == EstateType.BO
                        || fam.estate == EstateType.AO)
                    {
                        _commercialBuildingSets.Add(set);
                        if (fam.estate == EstateType.BO || fam.estate == EstateType.AO)
                        {
                            _civicBuildingSets.Add(set);
                        }
                    }
                    else
                    {
                        _residentialBuildingSets.Add(set);
                    }
                }
            }

            if (_allUsableBuildingSets.Count > 0)
            {
                if (_civicBuildingSets.Count == 0) _civicBuildingSets.Add(_allUsableBuildingSets[0]);
                if (_commercialBuildingSets.Count == 0) _commercialBuildingSets.Add(_allUsableBuildingSets[0]);
                if (_residentialBuildingSets.Count == 0) _residentialBuildingSets.Add(_allUsableBuildingSets[0]);
                if (_industrialBuildingSets.Count == 0) _industrialBuildingSets.Add(_allUsableBuildingSets[0]);
                if (_fortBuildingSets.Count == 0) _fortBuildingSets.Add(_industrialBuildingSets[0]);
            }

            if (setSampleNames.Count > 0)
            {
                _mod?.Log("[CivisMetropolis] Discovered modular building Sets (" + _allUsableBuildingSets.Count
                    + "): " + string.Join(", ", setSampleNames) + ".");
            }
        }

        private static bool IsUsableBuildingSet(Set set)
        {
            if (set == null || set.Ground0 == null || set.Roof0 == null)
            {
                return false;
            }

            // Need at least Shape.U (0), Shape.L (1), Shape.H (2), Shape.I (3)
            if (set.Ground0.Length < 4 || set.Roof0.Length < 4)
            {
                return false;
            }

            return set.Ground0[1] != null && set.Roof0[1] != null;
        }

        private void DiscoverStructuralProps()
        {
            if (PropsLibrary._ == null || PropsLibrary._.playerProps == null)
            {
                return;
            }

            var props = PropsLibrary._.playerProps;
            var structural = new List<PropCandidate>();
            var fallbackMedium = new List<PropCandidate>();

            for (int i = 0; i < props.Count; i++)
            {
                PropDefinition def = props[i];
                if (def == null || def.prefab == null)
                {
                    continue;
                }

                string rawName = def.prefab.name ?? ("prop_" + i);
                _propNames[i] = rawName;
                string lowerName = rawName.ToLowerInvariant();

                if (ContainsAnyKeyword(lowerName, TinyClutterKeywords))
                {
                    continue;
                }

                Vector3 size = MeasurePrefabBoundsSize(def.prefab);
                if (DetachedVpigLotSpawner.IsExcludedMegaLandmarkProp(rawName, size, isCoastal: false)
                    || DetachedVpigLotSpawner.IsExcludedRuralSetName(rawName))
                {
                    continue;
                }

                float maxXZ = Mathf.Max(size.x, size.z);
                float volume = Mathf.Max(0.1f, size.x * size.y * size.z);
                bool hasLandmarkWord = ContainsAnyKeyword(lowerName, LandmarkKeywords);

                // Strictly select structural/architectural scale props (never tiny benches/lamps/bushes!)
                if (hasLandmarkWord || size.y >= 2.8f || maxXZ >= 4.0f)
                {
                    float bonus = hasLandmarkWord ? 50f : 0f;
                    structural.Add(new PropCandidate
                    {
                        Index = i,
                        Name = rawName,
                        Size = size,
                        Score = volume + size.y * 4f + bonus
                    });
                }
                else if (def.propSize >= 2 && (size.y >= 1.6f || maxXZ >= 2.2f))
                {
                    fallbackMedium.Add(new PropCandidate
                    {
                        Index = i,
                        Name = rawName,
                        Size = size,
                        Score = volume
                    });
                }
            }

            structural.Sort((a, b) => b.Score.CompareTo(a.Score));
            fallbackMedium.Sort((a, b) => b.Score.CompareTo(a.Score));

            for (int i = 0; i < structural.Count; i++)
            {
                if (i < 16)
                {
                    _largeProps.Add(structural[i].Index);
                }
                else
                {
                    _mediumProps.Add(structural[i].Index);
                }
            }

            for (int i = 0; i < fallbackMedium.Count && _mediumProps.Count < 16; i++)
            {
                _mediumProps.Add(fallbackMedium[i].Index);
            }

            if (_largeProps.Count == 0 && fallbackMedium.Count > 0)
            {
                _largeProps.Add(fallbackMedium[0].Index);
            }

            if (_mediumProps.Count == 0 && _largeProps.Count > 0)
            {
                _mediumProps.Add(_largeProps[0]);
            }

            if (_smallProps.Count == 0 && _mediumProps.Count > 0)
            {
                _smallProps.Add(_mediumProps[0]);
            }

            if (structural.Count > 0)
            {
                var sb = new StringBuilder();
                int show = Math.Min(6, structural.Count);
                for (int i = 0; i < show; i++)
                {
                    if (i > 0) sb.Append(", ");
                    PropCandidate c = structural[i];
                    sb.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "{0}({1:F1}x{2:F1}x{3:F1}m)",
                        c.Name,
                        c.Size.x,
                        c.Size.y,
                        c.Size.z);
                }

                _mod?.Log("[CivisMetropolis] Top structural props selected: " + sb.ToString() + ".");
            }
        }

        private static Vector3 MeasurePrefabBoundsSize(GameObject prefab)
        {
            try
            {
                MeshFilter mf = prefab.GetComponentInChildren<MeshFilter>(includeInactive: true);
                if (mf != null && mf.sharedMesh != null)
                {
                    return mf.sharedMesh.bounds.size;
                }
            }
            catch
            {
                // Ignore if mesh unavailable
            }

            return Vector3.zero;
        }

        private void ExecuteBuildOrder(SettlementBuildOrder order)
        {
            if (order == null)
            {
                return;
            }

            float offsetX = 0f;
            float offsetZ = 0f;

            // ONLY shift world anchor ONCE when founding the polity's seed road graph!
            // Subsequent orders use the locked PolityRoadGraph coordinates so every road endpoint
            // hits an existing RoadIntersection at exact coordinates (zero disconnected stubs!).
            if (order.IsAnchorSeedOrder)
            {
                if (!TryFindDryFlatAnchor(order.CenterX, order.CenterZ, out offsetX, out offsetZ))
                {
                    int attempts = 1;
                    if (_seedAnchorRetryCounts.TryGetValue(order.PolityId, out int prev))
                    {
                        attempts = prev + 1;
                    }
                    _seedAnchorRetryCounts[order.PolityId] = attempts;
                    _deferredSeedOrders.Add(order);
                    if (attempts == 1 || attempts % 10 == 0)
                    {
                        _mod?.Log("[CivisMetropolis] Deferred seed build order " + order.OrderId
                            + " (attempt " + attempts + "): no dry flat ground near ("
                            + Mathf.RoundToInt(order.CenterX) + "," + Mathf.RoundToInt(order.CenterZ) + ").");
                    }
                    return;
                }

                _seedAnchorRetryCounts.Remove(order.PolityId);
                _mod?.Controller?.ApplyPolityAnchorShift(order.PolityId, offsetX, offsetZ);
            }

            int roadsAdded = 0;
            int connectedJunctions = 0;
            int fencesAdded = 0;
            int propsAdded = 0;
            int buildingsBuilt = 0;
            var builtBuildingNames = new List<string>();
            var builtPropNames = new List<string>();
            var touchedJunctions = new HashSet<int>();

            bool previousGate = TerritoryBuildGateShim.BypassTerritoryGate;
            bool previousAiCommit = IsAiCommitting;
            TerritoryBuildGateShim.BypassTerritoryGate = true;
            IsAiCommitting = true;
            try
            {
                // 1. Connected road segments. A silently dropped interior edge splits the
                //    planned graph into fragments, so retry once with a wider junction snap
                //    before recording a gap. Water mask and grade thresholds are unchanged.
                for (int i = 0; i < order.RoadSegments.Count; i++)
                {
                    PlannedRoadSegment seg = order.RoadSegments[i];
                    Vector3 plannedA = GroundSnap(seg.X0 + offsetX, seg.Z0 + offsetZ);
                    Vector3 plannedB = GroundSnap(seg.X1 + offsetX, seg.Z1 + offsetZ);

                    Vector3 a = plannedA;
                    Vector3 b = plannedB;
                    bool snappedA = TrySnapRoadEndpoint(plannedA, RoadEndpointSnapRadiusMeters, out a);
                    bool snappedB = TrySnapRoadEndpoint(plannedB, RoadEndpointSnapRadiusMeters, out b);

                    string dropReason = ValidateRoadSegment(a, b);
                    if (dropReason == null && IsRoadSegmentTooShort(a, b))
                    {
                        dropReason = "too_short";
                    }

                    // One conservative recovery: widen ONLY the junction snap radius. Never
                    // relax the water mask or the 10.5m grade safety cap.
                    if (dropReason != null)
                    {
                        Vector3 fallbackA = plannedA;
                        Vector3 fallbackB = plannedB;
                        bool fallbackSnappedA = TrySnapRoadEndpoint(fallbackA, RoadFallbackSnapRadiusMeters, out fallbackA);
                        bool fallbackSnappedB = TrySnapRoadEndpoint(fallbackB, RoadFallbackSnapRadiusMeters, out fallbackB);

                        if ((fallbackSnappedA || fallbackSnappedB)
                            && ValidateRoadSegment(fallbackA, fallbackB) == null
                            && !IsRoadSegmentTooShort(fallbackA, fallbackB))
                        {
                            a = fallbackA;
                            b = fallbackB;
                            snappedA = fallbackSnappedA;
                            snappedB = fallbackSnappedB;
                            dropReason = null;
                        }
                    }

                    if (dropReason != null)
                    {
                        RecordDroppedRoadGap(order, i, dropReason);
                        continue;
                    }

                    int width = seg.WidthMeters == 6 ? 6 : 12;
                    byte style = width == 6 ? _roadStyle6 : _roadStyle12;
                    SGModEdit.StraightHandles(a, b, out Vector3 h0, out Vector3 h1);

                    if (SGModEdit.TryAddRoad(a, h0, h1, b, width, style, out SGModEdit.Road addedRoad, out _))
                    {
                        roadsAdded++;
                        if (snappedA) connectedJunctions++;
                        if (snappedB) connectedJunctions++;
                        if (addedRoad.startJunction >= 0) touchedJunctions.Add(addedRoad.startJunction);
                        if (addedRoad.endJunction >= 0) touchedJunctions.Add(addedRoad.endJunction);
                    }
                }

                if (roadsAdded > 0)
                {
                    SGModEdit.Commit();
                }

                // 2. Real modular Citystate Metropolis architectural buildings fronting the connected streets
                for (int i = 0; i < order.BuildingPlacements.Count; i++)
                {
                    PlannedBuildingPlacement bp = order.BuildingPlacements[i].Shifted(offsetX, offsetZ);
                    if (TrySpawnModularBuilding(order.PolityId, SpawnedBuildingsCount + i, bp, out string setName))
                    {
                        buildingsBuilt++;
                        if (builtBuildingNames.Count < 4 && !string.IsNullOrEmpty(setName))
                        {
                            builtBuildingNames.Add(setName);
                        }
                    }
                }

                // 3. Compound perimeter fences
                if (_perimeterFenceIdx >= 0)
                {
                    string fenceId = SGModManager.GetFenceID(_perimeterFenceIdx);
                    for (int i = 0; i < order.FencePolylines.Count; i++)
                    {
                        PlannedFencePolyline poly = order.FencePolylines[i];
                        if (poly == null || poly.Points.Count < 2)
                        {
                            continue;
                        }

                        var raw = new List<Vector3>(poly.Points.Count);
                        bool allDry = true;
                        for (int j = 0; j < poly.Points.Count; j++)
                        {
                            Vector3 pt = GroundSnap(poly.Points[j].X + offsetX, poly.Points[j].Z + offsetZ);
                            if (!IsDryLand(pt))
                            {
                                allDry = false;
                                break;
                            }

                            raw.Add(pt);
                        }

                        if (!allDry)
                        {
                            continue;
                        }

                        List<Vector3> conformed = FenceTool.CalculateConformedPoints(raw);
                        if (conformed == null || conformed.Count < 2)
                        {
                            continue;
                        }

                        var bps = new BezierPoint[conformed.Count];
                        for (int j = 0; j < conformed.Count; j++)
                        {
                            bps[j] = new BezierPoint(conformed[j], 4, -1);
                        }

                        var fenceData = new FenceData
                        {
                            fenceIndex = (short)_perimeterFenceIdx,
                            bezierPoints = bps,
                            contentID = fenceId
                        };

                        if (SGModEdit.TryAddFence(fenceData, out _, out _))
                        {
                            fencesAdded++;
                        }
                    }
                }

                // 4. Filtered decorative props strictly via VPIGPropManager (NEVER SGModEdit.TryAddProp for AI buildings!)
                bool anyVpigProp = false;
                var tempPrefabs = new List<GameObject>();
                for (int i = 0; i < order.PropPlacements.Count; i++)
                {
                    PlannedPropPlacement p = order.PropPlacements[i];
                    int propIdx = PickPropIndex(p.SizeTier, (int)order.PolityId + i);
                    if (propIdx < 0 || PropsLibrary._ == null || PropsLibrary._.playerProps == null || propIdx >= PropsLibrary._.playerProps.Count)
                    {
                        continue;
                    }

                    PropDefinition propDef = PropsLibrary._.playerProps[propIdx];
                    if (propDef == null || propDef.prefab == null)
                    {
                        continue;
                    }

                    Vector3 pos = GroundSnap(p.X + offsetX, p.Z + offsetZ);
                    if (!IsDryLand(pos))
                    {
                        continue;
                    }

                    Matrix4x4 trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, p.YawDegrees, 0f), Vector3.one);
                    object ownerKey = new object();
                    try
                    {
                        GameObject prefab = propDef.prefab;
                        string propName;
                        _propNames.TryGetValue(propIdx, out propName);
                        Mesh cleanRoomMesh = _assetRegistry == null
                            ? null
                            : _assetRegistry.GetFortificationMesh(propName);
                        if (cleanRoomMesh != null)
                        {
                            prefab = new GameObject("Civis_Fortification_" + propName);
                            prefab.AddComponent<MeshFilter>().sharedMesh = cleanRoomMesh;
                            prefab.AddComponent<MeshRenderer>().sharedMaterial = _assetRegistry.GetMaterial(false);
                            tempPrefabs.Add(prefab);
                        }
                        VPIGPropManager.Register(ownerKey, prefab, trs, Mathf.Clamp(propDef.propSize, 0, 6));
                        _vpigPropOwnerKeys.Add(ownerKey);
                        anyVpigProp = true;
                        propsAdded++;
                        if (builtPropNames.Count < 3 && _propNames.TryGetValue(propIdx, out string pName))
                        {
                            builtPropNames.Add(pName);
                        }
                    }
                    catch
                    {
                        // Skip prop if VPIGPropManager unavailable
                    }
                }

                if (anyVpigProp)
                {
                    try { VPIGPropManager.Flush(); } catch { }
                }

                // VPIGPropManager consumes temporary prefabs on Flush; destroy only after Flush.
                for (int i = 0; i < tempPrefabs.Count; i++)
                {
                    if (tempPrefabs[i] != null)
                    {
                        try { UnityEngine.Object.Destroy(tempPrefabs[i]); } catch { }
                    }
                }

                if (roadsAdded > 0 || buildingsBuilt > 0 || fencesAdded > 0 || propsAdded > 0)
                {
                    int multiWayCount = CountMultiWayTouchedJunctions(touchedJunctions);
                    _mod?.Log("[CivisMetropolis] Built " + order.Kind + " (" + order.OrderId
                        + "): roads=" + roadsAdded
                        + ", snappedJunctions=" + connectedJunctions
                        + ", multiWayJunctions=" + multiWayCount
                        + ", buildings=" + buildingsBuilt
                        + ", fences=" + fencesAdded
                        + ", props=" + propsAdded
                        + (builtBuildingNames.Count > 0 ? (", sets=[" + string.Join(",", builtBuildingNames) + "]") : string.Empty)
                        + (builtPropNames.Count > 0 ? (", propNames=[" + string.Join(",", builtPropNames) + "]") : string.Empty)
                        + ".");

                    // Emit crisp visual construction pulse ring so player sees live AI expansion across the map
                    EmitConstructionPulse(order, offsetX, offsetZ);
                }
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] ExecuteBuildOrder(" + order.OrderId + ") warning: " + ex.Message);
            }
            finally
            {
                IsAiCommitting = previousAiCommit;
                TerritoryBuildGateShim.BypassTerritoryGate = previousGate;
            }
        }

        private void EmitConstructionPulse(SettlementBuildOrder order, float offsetX, float offsetZ)
        {
            if (_mod?.OverlayRenderer == null)
            {
                return;
            }

            Color pulseColor = new Color(1f, 0.78f, 0.22f);
            if (_mod.Controller != null
                && _mod.Controller.IsInitialized
                && _mod.Controller.World.Polities.TryGetValue(order.PolityId, out PolityState polity))
            {
                pulseColor = TerritoryOverlayRenderer.ParseColor(polity.ColorHex, pulseColor);
            }

            Vector3 pulsePos = new Vector3(order.CenterX + offsetX, 0f, order.CenterZ + offsetZ);
            string label = !string.IsNullOrWhiteSpace(order.ActivityLabel)
                ? ("Constructing: " + order.ActivityLabel)
                : "Constructing...";
            _mod.OverlayRenderer.AddConstructionPulse(pulsePos, label, pulseColor, 4.5f);
        }

        private static int CountMultiWayTouchedJunctions(HashSet<int> junctionIds)
        {
            int multiWay = 0;
            foreach (int jId in junctionIds)
            {
                if (SGModEdit.TryGetJunction(jId, out SGModEdit.Junction j) && j.roads != null && j.roads.Length >= 3)
                {
                    multiWay++;
                }
            }

            return multiWay;
        }

        private bool TrySpawnModularBuilding(
            uint polityId,
            int salt,
            PlannedBuildingPlacement bp,
            out string chosenSetName)
        {
            chosenSetName = string.Empty;
            if (Assets._ == null)
            {
                return false;
            }

            string dedupKey = polityId.ToString(CultureInfo.InvariantCulture)
                + ":" + Mathf.RoundToInt(bp.X)
                + ":" + Mathf.RoundToInt(bp.Z);
            if (_spawnedBuildingKeys.Contains(dedupKey))
            {
                return false;
            }

            Vector3 worldCenter = new Vector3(bp.X, 0f, bp.Z);
            if (!IsDryLand(worldCenter))
            {
                return false;
            }

            EnsureBuildingsRoot();

            // F2: seeded +/-1 cell jitter breaks the uniform 2x2/3x2 box repetition.
            // Polity + salt keeps it deterministic across reloads; upper bound -> 8.
            uint sizeSeed = polityId * 7919u + (uint)Math.Abs(salt) * 104729u;
            int jitterCols = (int)(sizeSeed % 3u) - 1;
            int jitterRows = (int)((sizeSeed / 3u) % 3u) - 1;
            int cols = Mathf.Clamp(bp.FootprintCols + jitterCols, 2, 8);
            int rows = Mathf.Clamp(bp.FootprintRows + jitterRows, 2, 8);
            byte floors = (byte)Mathf.Clamp(bp.Floors, 1, 8);
            Quaternion rot = Quaternion.Euler(0f, bp.YawDegrees, 0f);
            ResolveEstateAndService(bp.Style, out EstateType estate, out ServiceType service);

            float halfW = (cols - 1) * 0.5f * BuildingCellSizeMeters;
            float halfD = (rows - 1) * 0.5f * BuildingCellSizeMeters;
            float baseHalfD = (Mathf.Clamp(bp.FootprintRows, 2, 8) - 1) * 0.5f * BuildingCellSizeMeters;
            // Shift center outward away from the fronting street when jitter adds rows
            // so the street-facing edge never encroaches into road clearance.
            float outwardShift = rows > bp.FootprintRows ? (halfD - baseHalfD) : 0f;
            Vector3 adjustedCenter = worldCenter + (rot * Vector3.forward * outwardShift);
            Vector3 origin = adjustedCenter - (rot * Vector3.right * halfW) - (rot * Vector3.forward * halfD);

            // Check every footprint corner, edge midpoint and center with road-width
            // clearance BEFORE any building is created, not just the center pixel.
            if (!IsFootprintClearOfRoads(origin, rot, cols, rows, BuildingCellSizeMeters))
            {
                return false;
            }

            if (!IsFootprintClearOfOccupants(origin, rot, cols, rows))
            {
                return false;
            }

            byte paletteIdx = (byte)((polityId * 5u + (uint)Math.Abs(salt)) % 12u);

            LotUnit lu = DetachedVpigLotSpawner.SpawnDetachedVpigParcel(
                parent: _buildingsRoot.transform,
                name: "CivisBldg_P" + polityId + "_" + salt,
                originWorld: origin,
                lotRotation: rot,
                cols: cols,
                rows: rows,
                estate: estate,
                service: service,
                floorsReal: floors,
                preferredSetIndex: -1,
                wallPaletteIndex: paletteIdx,
                buildMask: null,
                includeGroundApron: true,
                maxAllowedSlopeMeters: 10.5f);

            if (lu == null)
            {
                return false;
            }

            _spawnedDetachedLots.Add(lu);
            _occupied.RegisterDetachedFootprint(origin, rot, cols, rows, BuildingCellSizeMeters);
            _spawnedBuildingKeys.Add(dedupKey);
            SpawnedBuildingsCount++;
            chosenSetName = bp.Style + ":" + estate;
            return true;
        }

        private static bool IsFootprintClearOfRoads(Vector3 origin, Quaternion rot, int cols, int rows, float cellSizeMeters)
        {
            Vector3 moveX = rot * Vector3.right * cellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * cellSizeMeters;
            Vector3 spanX = moveX * (cols - 1);
            Vector3 spanZ = moveZ * (rows - 1);
            var probes = new List<Vector3>(25);
            // Full perimeter: both X edges and both Z edges at 0/25/50/75/100%.
            for (int s = 0; s < RoadSampleTs.Length; s++)
            {
                probes.Add(origin + spanX * RoadSampleTs[s]);
                probes.Add(origin + spanX * RoadSampleTs[s] + spanZ);
                if (s > 0 && s < RoadSampleTs.Length - 1)
                {
                    probes.Add(origin + spanZ * RoadSampleTs[s]);
                    probes.Add(origin + spanX + spanZ * RoadSampleTs[s]);
                }
            }
            // Interior grid so a road crossing a large footprint is caught too.
            for (int ix = 1; ix < RoadSampleTs.Length - 1; ix++)
            {
                for (int iz = 1; iz < RoadSampleTs.Length - 1; iz++)
                {
                    probes.Add(origin + spanX * RoadSampleTs[ix] + spanZ * RoadSampleTs[iz]);
                }
            }

            for (int i = 0; i < probes.Count; i++)
            {
                if (IsNearRoad(probes[i], cellSizeMeters))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Snaps a planned road endpoint onto the nearest live junction. Returns true only
        /// when a junction was found, so callers can tell a snapped connection from a raw one.
        /// </summary>
        private static bool TrySnapRoadEndpoint(Vector3 point, float radius, out Vector3 snapped)
        {
            snapped = point;
            try
            {
                int junctionId = SGModEdit.JunctionAt(point, radius);
                if (junctionId >= 0 && SGModEdit.TryGetJunction(junctionId, out SGModEdit.Junction junction))
                {
                    snapped = junction.center;
                    return true;
                }
            }
            catch
            {
                // Fail-soft: keep the planned endpoint when the host API is unavailable.
            }

            return false;
        }

        /// <summary>
        /// Applies the unchanged dry-land, water-mask and grade gates to a candidate segment.
        /// Returns null when buildable, otherwise a short reason token for gap diagnostics.
        /// </summary>
        private static string ValidateRoadSegment(Vector3 a, Vector3 b)
        {
            if (!IsDryLand(a) || !IsDryLand(b))
            {
                return "outside_dry_land";
            }

            Vector3 mid = Vector3.Lerp(a, b, 0.5f);
            if (!DetachedVpigLotSpawner.IsDryGround(a)
                || !DetachedVpigLotSpawner.IsDryGround(mid)
                || !DetachedVpigLotSpawner.IsDryGround(b))
            {
                return "water_mask";
            }

            if (!IsRoadGradeWithinBounds(a, mid, b, MaxRoadGradeDeltaMeters))
            {
                return "grade_over_cap";
            }

            return null;
        }

        private static bool IsRoadSegmentTooShort(Vector3 a, Vector3 b)
        {
            return Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z)) < MinRoadSegmentLengthMeters;
        }

        /// <summary>
        /// Records an unbuildable planned edge. Every distinct gap is retained for diagnostics;
        /// the warning log is rate-limited so a wide failed order cannot flood the console.
        /// </summary>
        private void RecordDroppedRoadGap(SettlementBuildOrder order, int segmentIndex, string reason)
        {
            string gapKey = order.PolityId + ":" + order.OrderId + ":" + segmentIndex + ":" + reason;
            _droppedRoadGaps.Add(gapKey);

            try
            {
                if (Time.unscaledTime - _lastDroppedRoadLogTime < DroppedRoadLogIntervalSeconds)
                {
                    return;
                }

                _lastDroppedRoadLogTime = Time.unscaledTime;
            }
            catch
            {
                // No Unity clock in headless harnesses: emit this one warning.
            }

            _mod?.LogWarning("[CivisMetropolis] Road gap polity=" + order.PolityId
                + " order=" + order.OrderId + " seg=" + segmentIndex
                + " reason=" + reason + " (distinct gaps=" + _droppedRoadGaps.Count + ")");
        }

        private static bool IsRoadGradeWithinBounds(Vector3 a, Vector3 mid, Vector3 b, float maxSlopeMeters)
        {
            try
            {
                float ya = SGModEdit.GroundHeight(a);
                float ym = SGModEdit.GroundHeight(mid);
                float yb = SGModEdit.GroundHeight(b);
                float min = Mathf.Min(ya, Mathf.Min(ym, yb));
                float max = Mathf.Max(ya, Mathf.Max(ym, yb));
                return max - min <= maxSlopeMeters;
            }
            catch
            {
                return false;
            }
        }

        private bool IsFootprintClearOfOccupants(Vector3 origin, Quaternion rot, int cols, int rows)
        {
            if (_occupied == null)
            {
                return true;
            }

            Vector3 moveX = rot * Vector3.right * BuildingCellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * BuildingCellSizeMeters;
            for (int ix = 0; ix < cols; ix++)
            {
                for (int iz = 0; iz < rows; iz++)
                {
                    Vector3 probe = origin + moveX * ix + moveZ * iz;
                    if (_occupied.AnyWithin(probe, BuildingCellSizeMeters * 0.75f))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsNearRoad(Vector3 center, float clearanceMeters)
        {
            try
            {
                if (SGModEdit.RoadAt(center) >= 0)
                {
                    return true;
                }

                for (int r = 0; r < SGModEdit.RoadSlots; r++)
                {
                    if (!SGModEdit.TryGetRoad(r, out SGModEdit.Road road))
                    {
                        continue;
                    }

                    float width = road.width > 0f ? road.width : 12f;
                    float limit = clearanceMeters + width * 0.5f;
                    for (int s = 0; s < RoadSampleTs.Length; s++)
                    {
                        Vector3 sample = SGModEdit.PointOn(road, RoadSampleTs[s]);
                        if (Vector2.Distance(new Vector2(center.x, center.z), new Vector2(sample.x, sample.z)) <= limit)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // RoadManager lookup unavailable: fall through to allow the build.
                return false;
            }

            return false;
        }

        private static void ResolveEstateAndService(
            BuildingStyleKind style,
            out EstateType estate,
            out ServiceType service)
        {
            switch (style)
            {
                case BuildingStyleKind.CivicHq:
                    estate = EstateType.POL;
                    service = ServiceType.Police;
                    break;
                case BuildingStyleKind.Commercial:
                    estate = EstateType.BO;
                    service = ServiceType.None;
                    break;
                case BuildingStyleKind.Industrial:
                    estate = EstateType.BI;
                    service = ServiceType.None;
                    break;
                case BuildingStyleKind.Fortification:
                    estate = EstateType.POL;
                    service = ServiceType.Police;
                    break;
                default:
                    estate = EstateType.BR;
                    service = ServiceType.None;
                    break;
            }
        }

        private static float SampleFootprintMinGroundY(
            Vector3 center,
            Quaternion rot,
            float halfW,
            float halfD,
            out float maxY)
        {
            float cY = GroundSnap(center.x, center.z).y;
            float minY = cY;
            maxY = cY;

            Vector3[] offsets =
            {
                new Vector3(halfW, 0f, halfD),
                new Vector3(-halfW, 0f, halfD),
                new Vector3(halfW, 0f, -halfD),
                new Vector3(-halfW, 0f, -halfD)
            };

            for (int i = 0; i < offsets.Length; i++)
            {
                Vector3 wp = center + rot * offsets[i];
                float y = GroundSnap(wp.x, wp.z).y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            return minY;
        }

        private void EnsureBuildingsRoot()
        {
            if (_buildingsRoot == null)
            {
                _buildingsRoot = new GameObject("CivisAiBuildings");
            }
        }

        private static bool TryFindDryFlatAnchor(float centerX, float centerZ, out float offsetX, out float offsetZ)
        {
            if (IsFlatDrySpot(centerX, centerZ))
            {
                offsetX = 0f;
                offsetZ = 0f;
                return true;
            }

            float step = 36f;
            for (int ring = 1; ring <= 4; ring++)
            {
                for (int dx = -ring; dx <= ring; dx++)
                {
                    for (int dz = -ring; dz <= ring; dz++)
                    {
                        if (Mathf.Abs(dx) != ring && Mathf.Abs(dz) != ring)
                        {
                            continue;
                        }

                        float ox = dx * step;
                        float oz = dz * step;
                        if (IsFlatDrySpot(centerX + ox, centerZ + oz))
                        {
                            offsetX = ox;
                            offsetZ = oz;
                            return true;
                        }
                    }
                }
            }

            if (IsDryLand(new Vector3(centerX, 0f, centerZ)))
            {
                offsetX = 0f;
                offsetZ = 0f;
                return true;
            }

            offsetX = 0f;
            offsetZ = 0f;
            return false;
        }

        private int PickPropIndex(int sizeTier, int salt)
        {
            List<int> bucket = sizeTier >= 2
                ? _largeProps
                : (sizeTier == 1 ? _mediumProps : _smallProps);

            if (bucket.Count == 0)
            {
                bucket = _largeProps;
            }

            if (bucket.Count == 0)
            {
                return -1;
            }

            int idx = Math.Abs(salt) % bucket.Count;
            return bucket[idx];
        }

        private static Vector3 GroundSnap(float x, float z)
        {
            float y = 0f;
            try
            {
                y = SGModEdit.GroundHeight(new Vector3(x, 0f, z));
            }
            catch
            {
                y = 0f;
            }

            return new Vector3(x, y, z);
        }

        public static byte FindRoadStyle(int width, bool preferFootpath = false)
        {
            try
            {
                if (Assets._ == null)
                {
                    return 0;
                }

                RoadMesh[] meshes = Assets._.RoadMeshes(width);
                if (meshes == null || meshes.Length == 0)
                {
                    return 0;
                }

                for (byte i = 0; i < meshes.Length; i++)
                {
                    if (meshes[i] == null)
                    {
                        continue;
                    }

                    if (preferFootpath && meshes[i].Footpath)
                    {
                        return i;
                    }

                    if (!preferFootpath
                        && meshes[i].laneType == LaneType.Default
                        && meshes[i].sidewalkType != SidewalkType.Highspeed)
                    {
                        return i;
                    }
                }
            }
            catch
            {
                // Fallback safely to index 0
            }

            return 0;
        }

        private static bool ContainsAnyKeyword(string haystack, string[] keywords)
        {
            if (string.IsNullOrEmpty(haystack))
            {
                return false;
            }

            for (int i = 0; i < keywords.Length; i++)
            {
                if (haystack.Contains(keywords[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
