using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.UrbanDesign;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Live Citystate Metropolis terrain field adapter for UrbanBasePlanner / TerrainSiteAnalyzer.
    /// </summary>
    public sealed class CitystateTerrainSampleField : ITerrainSampleField
    {
        public double SampleHeight(double xMeters, double zMeters)
        {
            try
            {
                return SGModEdit.GroundHeight(new Vector3((float)xMeters, 0f, (float)zMeters));
            }
            catch
            {
                return 40.0;
            }
        }

        public double SampleWaterDepth(double xMeters, double zMeters)
        {
            var pos = new Vector3((float)xMeters, 0f, (float)zMeters);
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

                float h = SGModEdit.GroundHeight(pos);
                float sea = FloraMatrix.oceanLevel;
                if (h < sea)
                {
                    return sea - h;
                }
            }
            catch
            {
                // Fail-soft
            }

            return 0.0;
        }
    }

    /// <summary>
    /// Bridges host-neutral UrbanBasePlanner plans into live Citystate Metropolis AI cities
    /// using DetachedVpigLotSpawner (zero LotManager.lots pollution, 100% native VPIG visuals).
    /// </summary>
    public sealed class CitystateUrbanPlanBridge : IDisposable
    {
        private readonly CivisMetropolisMod _mod;
        private readonly UrbanBasePlanner _planner = new UrbanBasePlanner();
        private readonly CitystateTerrainSampleField _terrainField = new CitystateTerrainSampleField();
        private readonly Dictionary<uint, UrbanBuildPlan> _plansByPolity = new Dictionary<uint, UrbanBuildPlan>();
        private readonly HashSet<string> _materializedParcelKeys = new HashSet<string>();
        private readonly HashSet<string> _materializedRoadKeys = new HashSet<string>();
        private readonly HashSet<string> _coordinatedBuildingKeys = new HashSet<string>();
        private readonly List<LotUnit> _spawnedLots = new List<LotUnit>();

        private GameObject _rootGo;
        private bool _disposed;

        public int ActivePlanCount => _plansByPolity.Count;
        public int MaterializedParcelCount => _spawnedLots.Count;

        public CitystateUrbanPlanBridge(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
        }

        /// <summary>
        /// Ensures every non-player polity has an initial terrain-aligned UrbanBuildPlan
        /// and materializes its Phase 0 parcels via DetachedVpigLotSpawner.
        /// </summary>
        public void InitializeForWorld(LivingWorldController controller)
        {
            if (_disposed || controller == null || !controller.IsInitialized)
            {
                return;
            }

            foreach (KeyValuePair<uint, PolityState> kv in controller.World.Polities)
            {
                uint polityId = kv.Key;
                PolityState polity = kv.Value;
                if (polityId == LivingWorldController.PlayerPolityId || polity == null || polity.OwnedTiles.Count == 0)
                {
                    continue;
                }

                if (_plansByPolity.ContainsKey(polityId))
                {
                    continue;
                }

                ComputeOwnedBoundsMm(controller.Grid, polity, out int minXMm, out int maxXMm, out int minZMm, out int maxZMm);
                try
                {
                    UrbanBuildPlan plan = _planner.CreateInitialPlan(
                        polityId,
                        PolityDevelopmentEngine.DeterminePersonality(polity),
                        _terrainField,
                        minXMm,
                        maxXMm,
                        minZMm,
                        maxZMm);
                    _plansByPolity[polityId] = plan;
                    MaterializeNewParcels(plan);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] UrbanBasePlanner init skipped for polity " + polityId + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Advances AI polities through UrbanBasePlanner development phases (0..4) as days progress.
        /// </summary>
        public void StepDevelopmentPhase(LivingWorldController controller, int dayCount)
        {
            if (_disposed || controller == null || !controller.IsInitialized)
            {
                return;
            }

            // Phase 4 is no longer gated by an arbitrary dayCount/15 ceiling. Each plan
            // advances one phase per cadence while terrain and budget allow, so growth
            // follows the polity instead of a fixed calendar cap.
            int highestPhase = 0;
            foreach (KeyValuePair<uint, UrbanBuildPlan> kv in _plansByPolity)
            {
                if (kv.Value != null && kv.Value.CurrentPhase > highestPhase)
                {
                    highestPhase = kv.Value.CurrentPhase;
                }
            }

            int targetPhase = Mathf.Clamp(highestPhase + 1, 0, 4);
            if (dayCount <= 0)
            {
                targetPhase = 0;
            }
            foreach (KeyValuePair<uint, UrbanBuildPlan> kv in _plansByPolity)
            {
                UrbanBuildPlan plan = kv.Value;
                if (plan == null || plan.CurrentPhase >= targetPhase)
                {
                    continue;
                }

                try
                {
                    _planner.PlanNextDevelopmentPhase(plan, _terrainField, targetPhase);
                    MaterializeNewParcels(plan);
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] UrbanBasePlanner phase advance warning for polity " + kv.Key + ": " + ex.Message);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (int i = 0; i < _spawnedLots.Count; i++)
            {
                DetachedVpigLotSpawner.UnregisterAndDestroy(_spawnedLots[i]);
            }
            _spawnedLots.Clear();
            _materializedParcelKeys.Clear();
            _materializedRoadKeys.Clear();
            _coordinatedBuildingKeys.Clear();
            _plansByPolity.Clear();

            if (_rootGo != null)
            {
                try { UnityEngine.Object.Destroy(_rootGo); } catch { }
                _rootGo = null;
            }
        }

        private void MaterializeNewParcels(UrbanBuildPlan plan)
        {
            if (plan == null || plan.Parcels == null || plan.Parcels.Count == 0 || Assets._ == null)
            {
                return;
            }

            if (_rootGo == null)
            {
                _rootGo = new GameObject("CivisUrbanPlannedCities");
            }

            // Materialize the plan's road graph before any parcel so road-clearance checks
            // see the real roads. TryAddRoad is authoritative; no direct RoadManager mutation.
            MaterializePlanRoads(plan);

            for (int i = 0; i < plan.Parcels.Count; i++)
            {
                PlannedParcelLot p = plan.Parcels[i];
                string key = plan.PolityId + ":" + p.ParcelId;
                if (!_materializedParcelKeys.Add(key))
                {
                    continue;
                }

                float cx = p.CenterXMm * 0.001f;
                float cz = p.CenterZMm * 0.001f;
                float yawDeg = p.YawMilliDeg * 0.001f;
                int cols = Mathf.Clamp(Mathf.RoundToInt((p.WidthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters), 2, 6);
                int rows = Mathf.Clamp(Mathf.RoundToInt((p.DepthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters), 2, 6);
                byte floors = (byte)Mathf.Clamp(p.Stories, 1, 10);

                ResolveEstateAndServiceForZone(p.ZoneKind, out EstateType estate, out ServiceType service);
                Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
                float halfW = (cols - 1) * 0.5f * DetachedVpigLotSpawner.CellSizeMeters;
                float halfD = (rows - 1) * 0.5f * DetachedVpigLotSpawner.CellSizeMeters;
                Vector3 origin = new Vector3(cx, 0f, cz) - (rot * Vector3.right * halfW) - (rot * Vector3.forward * halfD);
                byte paletteIdx = (byte)((plan.PolityId * 5u + (uint)p.StyleSeed) % 12u);

                if (!IsFootprintClearOfRoads(origin, rot, cols, rows, 6f))
                {
                    continue;
                }

                TryCoordinateAiBuilding(plan, p, cx, cz, yawDeg, floors);

                LotUnit lu = DetachedVpigLotSpawner.SpawnDetachedVpigParcel(
                    parent: _rootGo.transform,
                    name: "CivisUrban_P" + plan.PolityId + "_" + p.ParcelId,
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

                if (lu != null)
                {
                    _spawnedLots.Add(lu);
                }
            }
        }

        private void MaterializePlanRoads(UrbanBuildPlan plan)
        {
            if (plan == null || plan.Segments == null || plan.Junctions == null)
            {
                return;
            }

            var junctions = new Dictionary<int, RoadJunction>();
            for (int i = 0; i < plan.Junctions.Count; i++)
            {
                RoadJunction j = plan.Junctions[i];
                if (j != null)
                {
                    junctions[j.JunctionId] = j;
                }
            }

            for (int i = 0; i < plan.Segments.Count; i++)
            {
                RoadSegment seg = plan.Segments[i];
                if (seg == null || !junctions.TryGetValue(seg.FromJunctionId, out RoadJunction a)
                    || !junctions.TryGetValue(seg.ToJunctionId, out RoadJunction b))
                {
                    continue;
                }

                string key = plan.PolityId + ":" + seg.SegmentId;
                if (!_materializedRoadKeys.Add(key))
                {
                    continue;
                }

                Vector3 start = new Vector3(a.XMm * 0.001f, 0f, a.ZMm * 0.001f);
                Vector3 end = new Vector3(b.XMm * 0.001f, 0f, b.ZMm * 0.001f);
                int width = seg.Class == RoadClass.Arterial ? 12 : 6;
                byte style = AiSettlementBuilder.FindRoadStyle(width);
                SGModEdit.StraightHandles(start, end, out Vector3 h0, out Vector3 h1);
                try
                {
                    if (SGModEdit.TryAddRoad(start, h0, h1, end, width, style, out _, out _))
                    {
                        SGModEdit.Commit();
                    }
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] UrbanBasePlanner road " + key + " skipped: " + ex.Message);
                }
            }
        }

        private void TryCoordinateAiBuilding(UrbanBuildPlan plan, PlannedParcelLot parcel, float cx, float cz, float yawDeg, byte floors)
        {
            AiSettlementBuilder builder = _mod?.SettlementBuilder;
            if (builder == null)
            {
                return;
            }

            string key = plan.PolityId + ":" + parcel.ParcelId;
            if (!_coordinatedBuildingKeys.Add(key))
            {
                return;
            }

            BuildingStyleKind style;
            switch (parcel.ZoneKind)
            {
                case UrbanZoneKind.CivicCore:
                case UrbanZoneKind.MilitaryBase:
                    style = BuildingStyleKind.CivicHq;
                    break;
                case UrbanZoneKind.Commercial:
                    style = BuildingStyleKind.Commercial;
                    break;
                case UrbanZoneKind.Industrial:
                case UrbanZoneKind.Logistics:
                case UrbanZoneKind.Waterfront:
                    style = BuildingStyleKind.Industrial;
                    break;
                default:
                    style = BuildingStyleKind.Residential;
                    break;
            }

            var placement = new PlannedBuildingPlacement(
                cx, cz, yawDeg,
                Mathf.Clamp(Mathf.RoundToInt((parcel.WidthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters), 2, 5),
                Mathf.Clamp(Mathf.RoundToInt((parcel.DepthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters), 2, 5),
                floors,
                style);

            if (!builder.TrySpawnCoordinatedBuilding(plan.PolityId, placement))
            {
                _coordinatedBuildingKeys.Remove(key);
            }
        }

        private static bool IsFootprintClearOfRoads(Vector3 origin, Quaternion rot, int cols, int rows, float clearanceMeters)
        {
            Vector3 moveX = rot * Vector3.right * DetachedVpigLotSpawner.CellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * DetachedVpigLotSpawner.CellSizeMeters;
            var probes = new List<Vector3>(9)
            {
                origin,
                origin + moveX * (cols - 1) * 0.5f + moveZ * (rows - 1) * 0.5f,
                origin + moveX * (cols - 1),
                origin + moveZ * (rows - 1),
                origin + moveX * (cols - 1) + moveZ * (rows - 1),
                origin + moveX * (cols - 1) * 0.5f,
                origin + moveX * (cols - 1) + moveZ * (rows - 1) * 0.5f,
                origin + moveX * (cols - 1) * 0.5f + moveZ * (rows - 1),
                origin + moveZ * (rows - 1) * 0.5f
            };
            for (int i = 0; i < probes.Count; i++)
            {
                if (IsNearRoad(probes[i], clearanceMeters))
                {
                    return false;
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

                for (int i = 0; i < SGModEdit.RoadSlots; i++)
                {
                    if (!SGModEdit.TryGetRoad(i, out SGModEdit.Road road))
                    {
                        continue;
                    }

                    Vector3 mid = SGModEdit.PointOn(road, 0.5f);
                    float width = road.width > 0f ? road.width : 12f;
                    if (Vector2.Distance(new Vector2(center.x, center.z), new Vector2(mid.x, mid.z))
                        <= clearanceMeters + width * 0.5f)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private static void ResolveEstateAndServiceForZone(
            UrbanZoneKind zone,
            out EstateType estate,
            out ServiceType service)
        {
            switch (zone)
            {
                case UrbanZoneKind.CivicCore:
                case UrbanZoneKind.MilitaryBase:
                    estate = EstateType.POL;
                    service = ServiceType.Police;
                    break;
                case UrbanZoneKind.Commercial:
                    estate = EstateType.BO;
                    service = ServiceType.None;
                    break;
                case UrbanZoneKind.Industrial:
                case UrbanZoneKind.Logistics:
                case UrbanZoneKind.Waterfront:
                    estate = EstateType.BI;
                    service = ServiceType.None;
                    break;
                default:
                    estate = EstateType.BR;
                    service = ServiceType.None;
                    break;
            }
        }

        private static void ComputeOwnedBoundsMm(
            TileGrid grid,
            PolityState polity,
            out int minXMm,
            out int maxXMm,
            out int minZMm,
            out int maxZMm)
        {
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            float halfTile = grid.TileSizeMeters * 0.5f;

            foreach (TileCoord tile in polity.OwnedTiles)
            {
                Vec3 c = grid.TileToWorldCenter(tile);
                if (c.X - halfTile < minX) minX = c.X - halfTile;
                if (c.X + halfTile > maxX) maxX = c.X + halfTile;
                if (c.Z - halfTile < minZ) minZ = c.Z - halfTile;
                if (c.Z + halfTile > maxZ) maxZ = c.Z + halfTile;
            }

            minXMm = Mathf.RoundToInt(minX * 1000f);
            maxXMm = Mathf.RoundToInt(maxX * 1000f);
            minZMm = Mathf.RoundToInt(minZ * 1000f);
            maxZMm = Mathf.RoundToInt(maxZ * 1000f);
        }
    }
}
