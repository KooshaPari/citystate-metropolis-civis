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

        // Exact LotBuilding bitwiseData table: bit 1=+Z, bit 2=+X, bit 4=-Z, bit 8=-X outside mask -> (Shape, rotByte)
        private static readonly (byte shape, byte rot)[] BitwiseCellShapes =
        {
            (4, 0), // 0: interior (O)
            (3, 0), // 1: +Z exposed (I)
            (3, 3), // 2: +X exposed (I)
            (1, 0), // 3: +Z,+X corner (L)
            (3, 2), // 4: -Z exposed (I)
            (2, 0), // 5: +Z,-Z corridor (H)
            (1, 3), // 6: +X,-Z corner (L)
            (0, 3), // 7: +Z,+X,-Z endcap (U)
            (3, 1), // 8: -X exposed (I)
            (1, 1), // 9: +Z,-X corner (L)
            (2, 1), // 10: +X,-X corridor (H)
            (0, 0), // 11: +Z,+X,-X endcap (U)
            (1, 2), // 12: -Z,-X corner (L)
            (0, 1), // 13: +Z,-Z,-X endcap (U)
            (0, 2), // 14: +X,-Z,-X endcap (U)
            (5, 0)  // 15: isolated (X)
        };

        private struct PropCandidate
        {
            public int Index;
            public string Name;
            public Vector3 Size;
            public float Score;
        }

        private readonly CivisMetropolisMod _mod;
        private readonly Queue<SettlementBuildOrder> _orderQueue = new Queue<SettlementBuildOrder>();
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
        private readonly Dictionary<string, Material> _cachedBuildingMaterials = new Dictionary<string, Material>();
        private readonly HashSet<string> _spawnedBuildingKeys = new HashSet<string>();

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
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _orderQueue.Clear();
            _spawnedBuildingKeys.Clear();

            if (_buildingsRoot != null)
            {
                try { UnityEngine.Object.Destroy(_buildingsRoot); } catch { }
                _buildingsRoot = null;
            }

            foreach (Material mat in _cachedBuildingMaterials.Values)
            {
                if (mat != null)
                {
                    try { UnityEngine.Object.Destroy(mat); } catch { }
                }
            }

            _cachedBuildingMaterials.Clear();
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

            if (!_catalogReady)
            {
                InitializeCatalog();
            }

            int executed = 0;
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
            if (IsDryLand(new Vector3(center.X, 0f, center.Z)))
            {
                return true;
            }

            float q = grid.TileSizeMeters * 0.25f;
            return IsDryLand(new Vector3(center.X + q, 0f, center.Z + q))
                || IsDryLand(new Vector3(center.X - q, 0f, center.Z + q))
                || IsDryLand(new Vector3(center.X + q, 0f, center.Z - q))
                || IsDryLand(new Vector3(center.X - q, 0f, center.Z - q));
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
                    if (!IsUsableBuildingSet(set))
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
                    _mod?.Log("[CivisMetropolis] Skipped seed build order " + order.OrderId + ": no dry flat ground near ("
                        + Mathf.RoundToInt(order.CenterX) + "," + Mathf.RoundToInt(order.CenterZ) + ").");
                    return;
                }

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

            TerritoryBuildGateShim.BypassTerritoryGate = true;
            IsAiCommitting = true;
            try
            {
                // 1. Connected road segments (snap endpoints within 2.5m to existing RoadIntersections)
                for (int i = 0; i < order.RoadSegments.Count; i++)
                {
                    PlannedRoadSegment seg = order.RoadSegments[i];
                    Vector3 a = GroundSnap(seg.X0 + offsetX, seg.Z0 + offsetZ);
                    Vector3 b = GroundSnap(seg.X1 + offsetX, seg.Z1 + offsetZ);
                    if (!IsDryLand(a) || !IsDryLand(b))
                    {
                        continue;
                    }

                    bool snappedA = false;
                    bool snappedB = false;
                    int jA = SGModEdit.JunctionAt(a, 2.5f);
                    if (jA >= 0 && SGModEdit.TryGetJunction(jA, out SGModEdit.Junction juncA))
                    {
                        a = juncA.center;
                        snappedA = true;
                    }

                    int jB = SGModEdit.JunctionAt(b, 2.5f);
                    if (jB >= 0 && SGModEdit.TryGetJunction(jB, out SGModEdit.Junction juncB))
                    {
                        b = juncB.center;
                        snappedB = true;
                    }

                    if (Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z)) < 6.5f)
                    {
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

                // 4. Filtered large structural props (zero tiny benches/lamps/planters)
                for (int i = 0; i < order.PropPlacements.Count; i++)
                {
                    PlannedPropPlacement p = order.PropPlacements[i];
                    int propIdx = PickPropIndex(p.SizeTier, (int)order.PolityId + i);
                    if (propIdx < 0)
                    {
                        continue;
                    }

                    Vector3 pos = GroundSnap(p.X + offsetX, p.Z + offsetZ);
                    if (!IsDryLand(pos))
                    {
                        continue;
                    }

                    var propData = new PropData
                    {
                        propIndex = (short)propIdx,
                        position = pos,
                        rotation = p.YawDegrees,
                        contentID = SGModManager.GetPropID(propIdx)
                    };

                    if (SGModEdit.TryAddProp(propData, out _, out _))
                    {
                        propsAdded++;
                        if (builtPropNames.Count < 3 && _propNames.TryGetValue(propIdx, out string pName))
                        {
                            builtPropNames.Add(pName);
                        }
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
                IsAiCommitting = false;
                TerritoryBuildGateShim.BypassTerritoryGate = false;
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
            if (_allUsableBuildingSets.Count == 0)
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

            // Never overlap an actual road centerline!
            try
            {
                if (SGModEdit.RoadAt(worldCenter) >= 0)
                {
                    return false;
                }
            }
            catch
            {
                // Ignore if RoadManager lookup unavailable
            }

            Set set = PickBuildingSet(bp.Style, (int)polityId * 31 + salt);
            if (set == null)
            {
                return false;
            }

            chosenSetName = set.name ?? bp.Style.ToString();
            Material wallMat = ResolveBuildingMaterial(set, bp.Style);
            if (wallMat == null)
            {
                return false;
            }

            EnsureBuildingsRoot();

            int cols = Mathf.Clamp(bp.FootprintCols, 2, 3);
            int rows = Mathf.Clamp(bp.FootprintRows, 1, 3);
            int floors = Mathf.Clamp(bp.Floors, 1, 4);

            // Sample ground across building footprint corners; anchor foundation to lowest corner so zero floating
            Quaternion rot = Quaternion.Euler(0f, bp.YawDegrees, 0f);
            float halfW = (cols - 1) * 0.5f * BuildingCellSizeMeters;
            float halfD = (rows - 1) * 0.5f * BuildingCellSizeMeters;
            float minGroundY = SampleFootprintMinGroundY(worldCenter, rot, halfW + 2.5f, halfD + 2.5f, out float maxGroundY);
            if (maxGroundY - minGroundY > 9.0f)
            {
                // Too steep cliffside for a clean building
                return false;
            }

            float baseY = minGroundY + 0.15f;
            float floorHeight = MeasureSetFloorHeight(set);

            var buildingGo = new GameObject("CivisBldg_P" + polityId + "_" + salt);
            buildingGo.transform.SetParent(_buildingsRoot.transform, false);
            buildingGo.transform.SetPositionAndRotation(new Vector3(bp.X, baseY, bp.Z), rot);

            int piecesSpawned = 0;
            for (int cx = 0; cx < cols; cx++)
            {
                for (int cz = 0; cz < rows; cz++)
                {
                    int mask = 0;
                    if (cz == rows - 1) mask |= 1; // +Z outside
                    if (cx == cols - 1) mask |= 2; // +X outside
                    if (cz == 0) mask |= 4;        // -Z outside
                    if (cx == 0) mask |= 8;        // -X outside

                    (byte shape, byte rotByte) = BitwiseCellShapes[mask];
                    if (shape >= 5)
                    {
                        continue;
                    }

                    float lx = (cx - (cols - 1) * 0.5f) * BuildingCellSizeMeters;
                    float lz = (cz - (rows - 1) * 0.5f) * BuildingCellSizeMeters;
                    Quaternion cellRot = Quaternion.Euler(0f, rotByte * 90f, 0f);

                    // 0. Foundation skirt (sinks into gentle terrain slope cleanly)
                    if (Assets._ != null && Assets._.Foundations != null)
                    {
                        GameObject foundPrefab = Assets._.Foundations.GetSubSetOrNull(0, shape);
                        if (foundPrefab != null)
                        {
                            SpawnBlockPiece(foundPrefab, buildingGo.transform, new Vector3(lx, -0.05f, lz), cellRot, wallMat);
                        }
                    }

                    // 1. Ground floor (skip interior Shape.O except for roof)
                    if (shape < 4)
                    {
                        GameObject gPrefab = set.GetSubSetOrNull(0, shape);
                        if (gPrefab != null)
                        {
                            SpawnBlockPiece(gPrefab, buildingGo.transform, new Vector3(lx, 0f, lz), cellRot, wallMat);
                            piecesSpawned++;
                        }

                        // 2. Middle stories
                        GameObject midPrefab = set.GetSubSetOrNull(2, shape) ?? set.GetSubSetOrNull(1, shape) ?? gPrefab;
                        for (int f = 1; f < floors; f++)
                        {
                            if (midPrefab != null)
                            {
                                SpawnBlockPiece(midPrefab, buildingGo.transform, new Vector3(lx, f * floorHeight, lz), cellRot, wallMat);
                                piecesSpawned++;
                            }
                        }
                    }

                    // 3. Roof cap
                    GameObject roofPrefab = set.GetSubSetOrNull(6, shape) ?? set.GetSubSetOrNull(7, shape);
                    if (roofPrefab != null)
                    {
                        SpawnBlockPiece(roofPrefab, buildingGo.transform, new Vector3(lx, floors * floorHeight, lz), cellRot, wallMat);
                        piecesSpawned++;
                    }
                }
            }

            if (piecesSpawned == 0)
            {
                UnityEngine.Object.Destroy(buildingGo);
                return false;
            }

            _spawnedBuildingKeys.Add(dedupKey);
            SpawnedBuildingsCount++;
            return true;
        }

        private static void SpawnBlockPiece(
            GameObject prefab,
            Transform parent,
            Vector3 localPos,
            Quaternion localRot,
            Material material)
        {
            MeshFilter srcMf = prefab.GetComponentInChildren<MeshFilter>(includeInactive: true);
            if (srcMf == null || srcMf.sharedMesh == null)
            {
                return;
            }

            var piece = new GameObject("Blk");
            piece.layer = 0;
            piece.transform.SetParent(parent, false);
            piece.transform.localPosition = localPos;
            piece.transform.localRotation = localRot;
            piece.transform.localScale = Vector3.one;

            MeshFilter mf = piece.AddComponent<MeshFilter>();
            mf.sharedMesh = srcMf.sharedMesh;

            MeshRenderer mr = piece.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
        }

        private float MeasureSetFloorHeight(Set set)
        {
            try
            {
                GameObject sample = set.GetSubSetOrNull(2, 1) ?? set.GetSubSetOrNull(0, 1);
                if (sample != null)
                {
                    MeshFilter mf = sample.GetComponentInChildren<MeshFilter>(includeInactive: true);
                    if (mf != null && mf.sharedMesh != null)
                    {
                        float h = mf.sharedMesh.bounds.size.y;
                        if (h >= 2.5f && h <= 14f)
                        {
                            return h;
                        }
                    }
                }
            }
            catch
            {
                // Fallback safely
            }

            return 6.0f;
        }

        private Set PickBuildingSet(BuildingStyleKind style, int salt)
        {
            List<Set> list;
            switch (style)
            {
                case BuildingStyleKind.CivicHq:
                    list = _civicBuildingSets;
                    break;
                case BuildingStyleKind.Commercial:
                    list = _commercialBuildingSets;
                    break;
                case BuildingStyleKind.Industrial:
                    list = _industrialBuildingSets;
                    break;
                case BuildingStyleKind.Fortification:
                    list = _fortBuildingSets;
                    break;
                default:
                    list = _residentialBuildingSets;
                    break;
            }

            if (list.Count == 0)
            {
                list = _allUsableBuildingSets;
            }

            if (list.Count == 0)
            {
                return null;
            }

            return list[Math.Abs(salt) % list.Count];
        }

        private Material ResolveBuildingMaterial(Set set, BuildingStyleKind style)
        {
            string key = (set.name ?? "set") + ":" + (int)style;
            if (_cachedBuildingMaterials.TryGetValue(key, out Material cached) && cached != null)
            {
                return cached;
            }

            Material mat = null;
            Shader hdrpLit = Shader.Find("HDRP/Lit");
            if (hdrpLit != null)
            {
                mat = new Material(hdrpLit)
                {
                    name = "CivisAiBldg_" + key,
                    enableInstancing = true
                };

                if (set.material != null)
                {
                    CopyTextureIfPresent(set.material, mat, "_AlbedoMap", "_BaseColorMap");
                    if (mat.GetTexture("_BaseColorMap") == null)
                    {
                        CopyTextureIfPresent(set.material, mat, "_BaseColorMap", "_BaseColorMap");
                    }

                    CopyTextureIfPresent(set.material, mat, "_NormalMap", "_NormalMap");
                    CopyTextureIfPresent(set.material, mat, "_MaskMap", "_MaskMap");
                }

                mat.SetColor("_BaseColor", ResolveArchitecturalTint(style));
                mat.SetFloat("_Smoothness", 0.25f);
                mat.SetFloat("_Metallic", style == BuildingStyleKind.Industrial ? 0.2f : 0.05f);
            }
            else if (Assets._ != null && Assets._.Props0 != null)
            {
                mat = new Material(Assets._.Props0)
                {
                    name = "CivisAiBldgFallback_" + key,
                    enableInstancing = true
                };
            }
            else if (set.material != null)
            {
                mat = new Material(set.material)
                {
                    name = "CivisAiBldgSrc_" + key,
                    enableInstancing = true
                };
            }

            if (mat != null)
            {
                _cachedBuildingMaterials[key] = mat;
            }

            return mat;
        }

        private static Color ResolveArchitecturalTint(BuildingStyleKind style)
        {
            switch (style)
            {
                case BuildingStyleKind.CivicHq: return new Color(0.86f, 0.85f, 0.82f, 1f);
                case BuildingStyleKind.Commercial: return new Color(0.82f, 0.84f, 0.88f, 1f);
                case BuildingStyleKind.Industrial: return new Color(0.76f, 0.75f, 0.72f, 1f);
                case BuildingStyleKind.Fortification: return new Color(0.68f, 0.70f, 0.68f, 1f);
                default: return new Color(0.88f, 0.84f, 0.78f, 1f);
            }
        }

        private static void CopyTextureIfPresent(Material src, Material dst, string srcProp, string dstProp)
        {
            if (src == null || dst == null || !src.HasProperty(srcProp) || !dst.HasProperty(dstProp))
            {
                return;
            }

            Texture tex = src.GetTexture(srcProp);
            if (tex != null)
            {
                dst.SetTexture(dstProp, tex);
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
