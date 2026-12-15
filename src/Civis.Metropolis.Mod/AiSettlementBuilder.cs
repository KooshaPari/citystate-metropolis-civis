using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.Mod.HarmonyShims;
using Dreamteck.Splines;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Materializes host-neutral SettlementBuildOrders into real, save-persistent Citystate Metropolis
    /// 3D roads, fences, and clustered props via SGModEdit (with TerritoryBuildGateShim bypass guard).
    /// Also discovers built-in vanilla asset IDs dynamically at runtime (zero hardcoded prop names)
    /// and auto-claims existing player city territory on first attach.
    /// </summary>
    public sealed class AiSettlementBuilder
    {
        private const float MaxCampSlopeDeltaMeters = 8.5f;

        private static readonly string[] LandmarkKeywords =
        {
            "tent", "gazebo", "kiosk", "stall", "shed", "monument", "fountain",
            "statue", "pavilion", "tower", "booth", "shelter", "stage", "arch", "pergola"
        };

        private readonly CivisMetropolisMod _mod;
        private readonly Queue<SettlementBuildOrder> _orderQueue = new Queue<SettlementBuildOrder>();
        private readonly List<int> _largeProps = new List<int>();
        private readonly List<int> _mediumProps = new List<int>();
        private readonly List<int> _smallProps = new List<int>();

        private byte _roadStyle12;
        private byte _roadStyle6;
        private int _perimeterFenceIdx = -1;
        private bool _catalogReady;

        /// <summary>
        /// True while AI SGModEdit.Commit() is running so RoadNetworkChanged listeners can ignore AI commits.
        /// </summary>
        public static bool IsAiCommitting { get; private set; }

        public int QueuedOrderCount => _orderQueue.Count;
        public int ExecutedOrdersCount { get; private set; }

        public AiSettlementBuilder(CivisMetropolisMod mod)
        {
            _mod = mod;
        }

        public void InitializeCatalog()
        {
            _largeProps.Clear();
            _mediumProps.Clear();
            _smallProps.Clear();
            _perimeterFenceIdx = -1;

            try
            {
                _roadStyle12 = FindRoadStyle(12, preferFootpath: false);
                _roadStyle6 = FindRoadStyle(6, preferFootpath: false);

                if (PropsLibrary._ != null && PropsLibrary._.playerProps != null)
                {
                    var props = PropsLibrary._.playerProps;
                    for (int i = 0; i < props.Count; i++)
                    {
                        PropDefinition def = props[i];
                        if (def == null || def.prefab == null)
                        {
                            continue;
                        }

                        string lowerName = def.prefab.name != null ? def.prefab.name.ToLowerInvariant() : string.Empty;
                        bool isLandmark = def.propSize >= 3 || ContainsAnyKeyword(lowerName, LandmarkKeywords);

                        if (isLandmark)
                        {
                            _largeProps.Add(i);
                        }
                        else if (def.propSize == 2)
                        {
                            _mediumProps.Add(i);
                        }
                        else
                        {
                            _smallProps.Add(i);
                        }
                    }

                    if (props.Count > 0)
                    {
                        if (_largeProps.Count == 0) _largeProps.Add(0);
                        if (_mediumProps.Count == 0) _mediumProps.Add(_largeProps[0]);
                        if (_smallProps.Count == 0) _smallProps.Add(_mediumProps[0]);
                    }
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
                    + ", props(L/M/S)=" + _largeProps.Count + "/" + _mediumProps.Count + "/" + _smallProps.Count
                    + ", fenceIdx=" + _perimeterFenceIdx + ".");
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] AiSettlementBuilder catalog discovery warning: " + ex.Message);
            }
        }

        public void Enqueue(SettlementBuildOrder order)
        {
            if (order != null)
            {
                _orderQueue.Enqueue(order);
            }
        }

        public void EnqueueRange(IEnumerable<SettlementBuildOrder> orders)
        {
            if (orders == null)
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

        /// <summary>
        /// Processes up to <paramref name="maxOrders"/> queued build orders gently per frame/tick
        /// so there is zero frame hitch and RoadTool.isBusy conflicts are cleanly deferred.
        /// </summary>
        public int ProcessQueueBudget(int maxOrders = 1)
        {
            if (_orderQueue.Count == 0 || maxOrders <= 0)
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
                // 1. All existing non-provisional player lots (center + perimeter vertices)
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

                // 2. All existing roads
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

                // 3. All existing props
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

            // Probe 4 inner quadrant offsets in case only a river crosses exact center
            float q = grid.TileSizeMeters * 0.25f;
            return IsDryLand(new Vector3(center.X + q, 0f, center.Z + q))
                || IsDryLand(new Vector3(center.X - q, 0f, center.Z + q))
                || IsDryLand(new Vector3(center.X + q, 0f, center.Z - q))
                || IsDryLand(new Vector3(center.X - q, 0f, center.Z - q));
        }

        private void ExecuteBuildOrder(SettlementBuildOrder order)
        {
            if (order == null)
            {
                return;
            }

            // Locate dry flat anchor near the planned center so camps never spawn underwater or on cliffs
            if (!TryFindDryFlatAnchor(order.CenterX, order.CenterZ, out float offsetX, out float offsetZ))
            {
                _mod?.Log("[CivisMetropolis] Skipped build order " + order.OrderId + ": no dry flat ground near ("
                    + Mathf.RoundToInt(order.CenterX) + "," + Mathf.RoundToInt(order.CenterZ) + ").");
                return;
            }

            int roadsAdded = 0;
            int fencesAdded = 0;
            int propsAdded = 0;

            TerritoryBuildGateShim.BypassTerritoryGate = true;
            IsAiCommitting = true;
            try
            {
                // 1. Roads
                for (int i = 0; i < order.RoadSegments.Count; i++)
                {
                    PlannedRoadSegment seg = order.RoadSegments[i];
                    Vector3 a = GroundSnap(seg.X0 + offsetX, seg.Z0 + offsetZ);
                    Vector3 b = GroundSnap(seg.X1 + offsetX, seg.Z1 + offsetZ);
                    if (!IsDryLand(a) || !IsDryLand(b))
                    {
                        continue;
                    }

                    if (Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z)) < 6.5f)
                    {
                        continue;
                    }

                    int width = seg.WidthMeters == 6 ? 6 : 12;
                    byte style = width == 6 ? _roadStyle6 : _roadStyle12;
                    SGModEdit.StraightHandles(a, b, out Vector3 h0, out Vector3 h1);

                    if (SGModEdit.TryAddRoad(a, h0, h1, b, width, style, out _, out _))
                    {
                        roadsAdded++;
                    }
                }

                if (roadsAdded > 0)
                {
                    SGModEdit.Commit();
                }

                // 2. Perimeter fences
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

                // 3. Clustered props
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
                    }
                }

                if (roadsAdded > 0 || fencesAdded > 0 || propsAdded > 0)
                {
                    _mod?.Log("[CivisMetropolis] Built " + order.Kind + " (" + order.OrderId
                        + "): roads=" + roadsAdded + ", fences=" + fencesAdded + ", props=" + propsAdded + ".");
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

        private static bool TryFindDryFlatAnchor(float centerX, float centerZ, out float offsetX, out float offsetZ)
        {
            if (IsFlatDrySpot(centerX, centerZ))
            {
                offsetX = 0f;
                offsetZ = 0f;
                return true;
            }

            // Spiral probe within the same tile (step 36m, up to 4 rings = 144m radius)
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

            // Fallback: accept any dry land even if slightly sloped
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
