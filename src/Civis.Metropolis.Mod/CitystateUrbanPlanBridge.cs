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

            int targetPhase = Mathf.Clamp(dayCount / 15, 0, 4);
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
