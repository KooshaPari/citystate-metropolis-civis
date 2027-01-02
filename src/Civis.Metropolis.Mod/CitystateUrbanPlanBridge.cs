using System;
using System.Collections.Generic;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.UrbanDesign;
using Civis.Metropolis.Mod.HarmonyShims;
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
        private readonly List<LotUnit> _spawnedLots = new List<LotUnit>();
        private readonly PlacementSpatialIndex _occupied = new PlacementSpatialIndex();
        private static readonly PropertyInfo AiCommittingProperty = typeof(AiSettlementBuilder).GetProperty(
            "IsAiCommitting", BindingFlags.Public | BindingFlags.Static);
        private static readonly float[] RoadSampleTs = { 0f, 0.25f, 0.5f, 0.75f, 1f };

        private const float PlanRoadSnapRadiusMeters = 2.5f;

        private readonly HashSet<long> _materializedJunctionPairs = new HashSet<long>();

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

            // Growth is driven by each polity's own treasury/infrastructure milestone,
            // never by the highest phase reached by some other polity.
            foreach (KeyValuePair<uint, UrbanBuildPlan> kv in _plansByPolity)
            {
                UrbanBuildPlan plan = kv.Value;
                if (plan == null || dayCount <= 0)
                {
                    continue;
                }

                int targetPhase = ResolveMilestonePhase(controller, kv.Key, plan);
                if (plan.CurrentPhase >= targetPhase)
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

        /// <summary>
        /// Captures built plan phase and all materialized road/parcel IDs into a host-neutral
        /// state block. The game save already owns the visual road/lot instances; this record
        /// prevents the bridge from regenerating Phase 0 duplicates on reload (P1-9).
        /// </summary>
        public CivisUrbanPersistenceState SnapshotUrbanState()
        {
            var result = new CivisUrbanPersistenceState();
            foreach (KeyValuePair<uint, UrbanBuildPlan> kv in _plansByPolity)
            {
                UrbanBuildPlan plan = kv.Value;
                if (plan == null) continue;

                var persisted = new PersistedUrbanPlan
                {
                    PolityId = plan.PolityId,
                    Personality = (int)plan.Personality,
                    CurrentPhase = plan.CurrentPhase,
                    AnchorXMm = plan.AnchorXMm,
                    AnchorZMm = plan.AnchorZMm,
                    AxisYawMilliDeg = plan.AxisYawMilliDeg
                };

                foreach (RoadJunction j in plan.Junctions)
                {
                    if (j == null) continue;
                    persisted.Junctions.Add(new PersistedUrbanJunction
                    {
                        JunctionId = j.JunctionId,
                        XMm = j.XMm,
                        ZMm = j.ZMm,
                        ElevationMm = j.ElevationMm
                    });
                }

                foreach (RoadSegment s in plan.Segments)
                {
                    if (s == null) continue;
                    persisted.Roads.Add(new PersistedUrbanRoad
                    {
                        SegmentId = s.SegmentId,
                        JunctionA = s.FromJunctionId,
                        JunctionB = s.ToJunctionId,
                        Class = (int)s.Class,
                        WidthMm = s.WidthMm,
                        MaxGradeBp = s.MaxGradeBp,
                        Phase = s.Phase
                    });
                }

                foreach (PlannedParcelLot p in plan.Parcels)
                {
                    if (p == null) continue;
                    persisted.Parcels.Add(new PersistedUrbanParcel
                    {
                        ParcelId = p.ParcelId,
                        PolityId = (int)p.PolityId,
                        ZoneKind = (int)p.ZoneKind,
                        FacilityRole = p.FacilityRole.HasValue ? (int)p.FacilityRole.Value : -1,
                        CenterXMm = p.CenterXMm,
                        CenterZMm = p.CenterZMm,
                        WidthMm = p.WidthMm,
                        DepthMm = p.DepthMm,
                        YawMilliDeg = p.YawMilliDeg,
                        Stories = p.Stories,
                        StyleSeed = p.StyleSeed,
                        NeedsPerimeterFence = p.NeedsPerimeterFence,
                        FrontingSegmentId = p.FrontingSegmentId,
                        Phase = p.Phase
                    });
                }

                result.Plans.Add(persisted);
            }

            return result;
        }

        /// <summary>
        /// Rehydrates persisted plans into the live bridge. Materialized keys are seeded from
        /// the saved IDs so neither roads nor buildings are spawned twice after reload.
        /// </summary>
        public void RestoreUrbanState(CivisUrbanPersistenceState state, LivingWorldController controller)
        {
            if (_disposed || state == null || state.Plans == null || controller == null || !controller.IsInitialized)
            {
                return;
            }

            foreach (PersistedUrbanPlan persisted in state.Plans)
            {
                if (persisted == null || persisted.PolityId == 0u) continue;
                if (!controller.World.Polities.TryGetValue(persisted.PolityId, out PolityState polity) || polity == null)
                {
                    continue;
                }

                try
                {
                    ComputeOwnedBoundsMm(controller.Grid, polity, out int minXMm, out int maxXMm, out int minZMm, out int maxZMm);
                    UrbanBuildPlan plan = _planner.CreateInitialPlan(
                        persisted.PolityId,
                        Enum.IsDefined(typeof(PolityPersonality), persisted.Personality)
                            ? (PolityPersonality)persisted.Personality
                            : PolityDevelopmentEngine.DeterminePersonality(polity),
                        _terrainField,
                        minXMm,
                        maxXMm,
                        minZMm,
                        maxZMm);

                    plan.CurrentPhase = persisted.CurrentPhase;
                    plan.AnchorXMm = persisted.AnchorXMm;
                    plan.AnchorZMm = persisted.AnchorZMm;
                    plan.AxisYawMilliDeg = persisted.AxisYawMilliDeg;
                    plan.Junctions.Clear();
                    plan.Segments.Clear();
                    plan.Parcels.Clear();

                    foreach (PersistedUrbanJunction j in persisted.Junctions ?? new List<PersistedUrbanJunction>())
                    {
                        if (j == null) continue;
                        plan.Junctions.Add(new RoadJunction
                        {
                            JunctionId = j.JunctionId,
                            XMm = j.XMm,
                            ZMm = j.ZMm,
                            ElevationMm = j.ElevationMm
                        });
                    }

                    foreach (PersistedUrbanRoad r in persisted.Roads ?? new List<PersistedUrbanRoad>())
                    {
                        if (r == null) continue;
                        plan.Segments.Add(new RoadSegment
                        {
                            SegmentId = r.SegmentId,
                            FromJunctionId = r.JunctionA,
                            ToJunctionId = r.JunctionB,
                            Class = Enum.IsDefined(typeof(RoadClass), r.Class) ? (RoadClass)r.Class : RoadClass.Local,
                            WidthMm = r.WidthMm,
                            MaxGradeBp = r.MaxGradeBp,
                            Phase = r.Phase
                        });
                        _materializedRoadKeys.Add(persisted.PolityId + ":" + r.SegmentId);
                    }

                    foreach (PersistedUrbanParcel p in persisted.Parcels ?? new List<PersistedUrbanParcel>())
                    {
                        if (p == null) continue;
                        plan.Parcels.Add(new PlannedParcelLot
                        {
                            ParcelId = p.ParcelId,
                            PolityId = (uint)Math.Max(0, p.PolityId),
                            ZoneKind = Enum.IsDefined(typeof(UrbanZoneKind), p.ZoneKind) ? (UrbanZoneKind)p.ZoneKind : UrbanZoneKind.Residential,
                            FacilityRole = p.FacilityRole >= 0 && Enum.IsDefined(typeof(FacilityRole), p.FacilityRole)
                                ? (FacilityRole)p.FacilityRole
                                : (FacilityRole?)null,
                            CenterXMm = p.CenterXMm,
                            CenterZMm = p.CenterZMm,
                            WidthMm = p.WidthMm,
                            DepthMm = p.DepthMm,
                            YawMilliDeg = p.YawMilliDeg,
                            Stories = p.Stories,
                            StyleSeed = p.StyleSeed,
                            NeedsPerimeterFence = p.NeedsPerimeterFence,
                            FrontingSegmentId = p.FrontingSegmentId,
                            Phase = p.Phase
                        });
                        _materializedParcelKeys.Add(persisted.PolityId + ":" + p.ParcelId);
                    }

                    _plansByPolity[persisted.PolityId] = plan;
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] UrbanBasePlanner restore skipped for polity "
                        + persisted.PolityId + ": " + ex.Message);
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
            _occupied.ClearDetached();
            _materializedParcelKeys.Clear();
            _materializedRoadKeys.Clear();
            _materializedJunctionPairs.Clear();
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

            if (DetachedVpigLotSpawner.WaterDataPending())
            {
                return;
            }

            PlacementSpatialIndex.RebuildFromHost(_occupied);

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
                if (_materializedParcelKeys.Contains(key))
                {
                    continue;
                }

                float cx = p.CenterXMm * 0.001f;
                float cz = p.CenterZMm * 0.001f;
                float yawDeg = p.YawMilliDeg * 0.001f;
                // F2: seeded +/-1 cell jitter breaks the 6m-grid quantization that made
                // every parcel resolve to the same 2-3 cell box. StyleSeed keeps it stable
                // across save/reload. Clamp upper bound widened to 8 for larger compounds.
                int jitterCols = (p.StyleSeed % 3) - 1;   // -1 / 0 / +1
                int jitterRows = ((p.StyleSeed / 3) % 3) - 1;
                int baseCols = Mathf.RoundToInt((p.WidthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters);
                int baseRows = Mathf.RoundToInt((p.DepthMm * 0.001f) / DetachedVpigLotSpawner.CellSizeMeters);
                int cols = Mathf.Clamp(baseCols + jitterCols, 2, 8);
                int rows = Mathf.Clamp(baseRows + jitterRows, 2, 8);
                byte floors = (byte)Mathf.Clamp(p.Stories, 1, 10);

                ResolveEstateAndServiceForZone(p.ZoneKind, out EstateType estate, out ServiceType service);
                Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
                float halfW = (cols - 1) * 0.5f * DetachedVpigLotSpawner.CellSizeMeters;
                float halfD = (rows - 1) * 0.5f * DetachedVpigLotSpawner.CellSizeMeters;
                float baseHalfD = (Mathf.Clamp(baseRows, 2, 8) - 1) * 0.5f * DetachedVpigLotSpawner.CellSizeMeters;
                // Shift center outward away from the fronting street when jitter adds rows
                // so the street-facing edge never encroaches into road clearance.
                float outwardShift = rows > baseRows ? (halfD - baseHalfD) : 0f;
                Vector3 adjustedCenter = new Vector3(cx, 0f, cz) + (rot * Vector3.forward * outwardShift);
                Vector3 origin = adjustedCenter - (rot * Vector3.right * halfW) - (rot * Vector3.forward * halfD);
                byte paletteIdx = (byte)((plan.PolityId * 5u + (uint)p.StyleSeed) % 12u);

                if (!IsFootprintClearOfRoads(origin, rot, cols, rows, 6f))
                {
                    continue;
                }

                if (!IsFootprintClearOfOccupants(origin, rot, cols, rows))
                {
                    continue;
                }

                // DetachedVpigLotSpawner is the single visual parcel path for this bridge.
                // AiSettlementBuilder.TrySpawnCoordinatedBuilding would place a second
                // building at the same coordinates, so it is deliberately not called here.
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

                if (lu != null && lu.transform != null)
                {
                    _materializedParcelKeys.Add(key);
                    _spawnedLots.Add(lu);
                    _occupied.RegisterDetachedFootprint(origin, rot, cols, rows, DetachedVpigLotSpawner.CellSizeMeters);
                }
            }
        }

        private void MaterializePlanRoads(UrbanBuildPlan plan)
        {
            if (plan == null || plan.Segments == null || plan.Junctions == null)
            {
                return;
            }

            if (DetachedVpigLotSpawner.WaterDataPending())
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
                if (_materializedRoadKeys.Contains(key))
                {
                    continue;
                }

                Vector3 start = new Vector3(a.XMm * 0.001f, 0f, a.ZMm * 0.001f);
                Vector3 end = new Vector3(b.XMm * 0.001f, 0f, b.ZMm * 0.001f);

                Vector3 mid = Vector3.Lerp(start, end, 0.5f);
                if (!DetachedVpigLotSpawner.IsDryGround(start)
                    || !DetachedVpigLotSpawner.IsDryGround(mid)
                    || !DetachedVpigLotSpawner.IsDryGround(end))
                {
                    continue;
                }

                // Snap onto existing live junctions and reuse their IDs. Plan roads in a
                // different coordinate frame would otherwise spawn near-parallel stubs.
                TrySnapPlanEndpoint(start, out start, out int startJunction);
                TrySnapPlanEndpoint(end, out end, out int endJunction);

                // Cross-materializer guard: if the live network already has a road through
                // this segment's midpoint, it was built by ExecuteBuildOrder (or the player).
                // Skipping avoids the overlapping stubs that split the network visually.
                try
                {
                    if (SGModEdit.RoadAt(Vector3.Lerp(start, end, 0.5f)) >= 0)
                    {
                        continue;
                    }
                }
                catch
                {
                    // Fail-soft: host API unavailable, continue with junction-pair dedup only.
                }

                // Dedup against already-materialized junction pairs so the two materializers
                // cannot lay overlapping roads between the same two live intersections.
                long pairKey = JunctionPairKey(startJunction, endJunction, start, end);
                if (_materializedJunctionPairs.Contains(pairKey))
                {
                    continue;
                }

                int width = seg.Class == RoadClass.Arterial ? 12 : 6;
                byte style = AiSettlementBuilder.FindRoadStyle(width);
                SGModEdit.StraightHandles(start, end, out Vector3 h0, out Vector3 h1);
                bool previousGate = TerritoryBuildGateShim.BypassTerritoryGate;
                bool previousAiCommit = GetAiCommitting();
                TerritoryBuildGateShim.BypassTerritoryGate = true;
                SetAiCommitting(true);
                try
                {
                    if (SGModEdit.TryAddRoad(start, h0, h1, end, width, style,
                        out SGModEdit.Road addedRoad, out _))
                    {
                        _materializedRoadKeys.Add(key);
                        _materializedJunctionPairs.Add(pairKey);
                        // Prefer the junctions the host actually assigned to the new road.
                        if (addedRoad.startJunction >= 0) startJunction = addedRoad.startJunction;
                        if (addedRoad.endJunction >= 0) endJunction = addedRoad.endJunction;
                        long committedKey = JunctionPairKey(startJunction, endJunction, start, end);
                        if (committedKey != pairKey)
                        {
                            _materializedJunctionPairs.Add(committedKey);
                        }

                        SGModEdit.Commit();
                    }
                }
                catch (Exception ex)
                {
                    _mod.LogWarning("[CivisMetropolis] UrbanBasePlanner road " + key + " skipped: " + ex.Message);
                }
                finally
                {
                    SetAiCommitting(previousAiCommit);
                    TerritoryBuildGateShim.BypassTerritoryGate = previousGate;
                }
            }
        }

        /// <summary>
        /// Snaps a planned plan-road endpoint onto a live junction. Junction IDs are reused
        /// where available; otherwise a quantized coordinate key keeps dedup deterministic.
        /// </summary>
        private static bool TrySnapPlanEndpoint(Vector3 point, out Vector3 snapped, out int junctionId)
        {
            snapped = point;
            junctionId = -1;
            try
            {
                int found = SGModEdit.JunctionAt(point, PlanRoadSnapRadiusMeters);
                if (found >= 0 && SGModEdit.TryGetJunction(found, out SGModEdit.Junction junction))
                {
                    snapped = junction.center;
                    junctionId = found;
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
        /// Stable dedup key for a road between two endpoints. Live junction IDs dominate;
        /// unsnapped endpoints fall back to 10cm-quantized coordinates (negative-safe).
        /// </summary>
        private static long JunctionPairKey(int startJunction, int endJunction, Vector3 start, Vector3 end)
        {
            long first = startJunction >= 0
                ? ((long)startJunction << 32) | 0x80000000L
                : CoordinateKey(start);
            long second = endJunction >= 0
                ? ((long)endJunction << 32) | 0x80000000L
                : CoordinateKey(end);

            return first <= second
                ? (first << 1) ^ second
                : (second << 1) ^ first;
        }

        private static long CoordinateKey(Vector3 point)
        {
            long x = (long)Mathf.RoundToInt(point.x * 10f) & 0xFFFFFFFFL;
            long z = (long)Mathf.RoundToInt(point.z * 10f) & 0xFFFFFFFFL;
            return (x << 32) | z;
        }

        /// <summary>
        /// Derives the next phase from real treasury (same 75k-minor-unit wealth step used by
        /// PolityDevelopmentEngine) and already-built road/building infrastructure, capped to
        /// one phase per cadence so a wealthy polity cannot jump the whole build at once.
        /// </summary>
        private static int ResolveMilestonePhase(LivingWorldController controller, uint polityId, UrbanBuildPlan plan)
        {
            int wealthSteps = 0;
            int infrastructureSteps = 0;

            if (controller.World != null && controller.World.Polities != null
                && controller.World.Polities.TryGetValue(polityId, out PolityState polity) && polity != null)
            {
                wealthSteps = (int)Math.Min(4L, Math.Max(0L, polity.TreasuryMinor / 75000L));
            }

            if (controller.SettlementStates != null
                && controller.SettlementStates.TryGetValue(polityId, out PolitySettlementState state) && state != null)
            {
                int built = state.BuiltRoadSpurs + (state.BuiltBuildings == null ? 0 : state.BuiltBuildings.Count)
                    + (state.RoadGraph == null ? 0 : state.RoadGraph.EdgeCount);
                infrastructureSteps = Mathf.Clamp(built / 2, 0, 4);
            }

            int milestone = Mathf.Max(wealthSteps, infrastructureSteps);
            return Mathf.Clamp(Mathf.Min(milestone, plan.CurrentPhase + 1), 0, 4);
        }

        // IsAiCommitting has a private setter; reflection keeps this lane scoped to this file
        // while preserving the previous value even when an AI order is already committing.
        private static bool GetAiCommitting()
        {
            try
            {
                MethodInfo getter = AiCommittingProperty == null ? null : AiCommittingProperty.GetGetMethod(true);
                object value = getter == null ? null : getter.Invoke(null, null);
                return value is bool && (bool)value;
            }
            catch
            {
                return false;
            }
        }

        private static void SetAiCommitting(bool value)
        {
            try
            {
                MethodInfo setter = AiCommittingProperty == null ? null : AiCommittingProperty.GetSetMethod(true);
                if (setter != null)
                {
                    setter.Invoke(null, new object[] { value });
                }
            }
            catch
            {
                // Fail-soft: the territory gate still guards the commit.
            }
        }

        private static bool IsFootprintClearOfRoads(Vector3 origin, Quaternion rot, int cols, int rows, float clearanceMeters)
        {
            Vector3 moveX = rot * Vector3.right * DetachedVpigLotSpawner.CellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * DetachedVpigLotSpawner.CellSizeMeters;
            Vector3 spanX = moveX * (cols - 1);
            Vector3 spanZ = moveZ * (rows - 1);
            var probes = new List<Vector3>(25);
            // Full perimeter: both Z edges and both X edges at 0/25/50/75/100%.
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
            // Interior grid so a road crossing the middle of a large footprint is caught.
            for (int ix = 1; ix < RoadSampleTs.Length - 1; ix++)
            {
                for (int iz = 1; iz < RoadSampleTs.Length - 1; iz++)
                {
                    probes.Add(origin + spanX * RoadSampleTs[ix] + spanZ * RoadSampleTs[iz]);
                }
            }

            for (int i = 0; i < probes.Count; i++)
            {
                if (IsNearRoad(probes[i], clearanceMeters))
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsFootprintClearOfOccupants(Vector3 origin, Quaternion rot, int cols, int rows)
        {
            Vector3 moveX = rot * Vector3.right * DetachedVpigLotSpawner.CellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * DetachedVpigLotSpawner.CellSizeMeters;
            for (int ix = 0; ix < cols; ix++)
            {
                for (int iz = 0; iz < rows; iz++)
                {
                    Vector3 probe = origin + moveX * ix + moveZ * iz;
                    if (_occupied.AnyWithin(probe, DetachedVpigLotSpawner.CellSizeMeters * 0.75f))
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

                for (int i = 0; i < SGModEdit.RoadSlots; i++)
                {
                    if (!SGModEdit.TryGetRoad(i, out SGModEdit.Road road))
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
