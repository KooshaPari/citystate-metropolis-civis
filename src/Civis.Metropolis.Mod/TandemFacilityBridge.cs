using System;
using System.Collections.Generic;
using System.Globalization;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using UnityEngine;
using UnityEngine.Rendering;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// M2+M3 Functional Military &amp; Civic Facility Unity Bridge.
    /// - Loads data/packs/modern-default/infrastructure.json via GameCapabilityCatalogLoader in OnLoad.
    /// - Discovers live HostCapabilityProfile at OnCityReady and merges into GameCapabilityCatalog.
    /// - Renders Player &amp; AI functional facilities via Assets._.allBuildingSets modular buildings
    ///   (Mesh.CombineMeshes, zero Colliders, cloned HDRP materials) plus VPIGPropManager.Register/Flush
    ///   (NEVER SGModEdit.TryAddProp so Budget._.parksUpkeep and props.csm are never polluted!).
    /// - Cleanly unregisters all VPIGPropManager entries and destroys all custom Materials/Meshes/GameObjects
    ///   in Dispose() (called from OnSceneUnloading).
    /// </summary>
    public sealed class TandemFacilityBridge : ITandemFacilityHost
    {
        private const float BuildingCellSizeMeters = 6f;

        private readonly CivisMetropolisMod _mod;
        private readonly List<object> _vpigPropOwnerKeys = new List<object>();
        private readonly Dictionary<uint, LotUnit> _facilityLots = new Dictionary<uint, LotUnit>();
        private readonly List<PropDefinition> _decorativeProps = new List<PropDefinition>();
        private CivisAssetMeshRegistry _assetRegistry;

        private GameObject _rootObject;
        private bool _disposed;

        public GameCapabilityCatalog BaseCatalog { get; private set; }
        public GameCapabilityCatalog MergedCatalog { get; private set; }
        public HostCapabilityProfile HostProfile { get; private set; }
        public int RenderedFacilityCount => _facilityLots.Count;
        public int RegisteredVpigPropCount => _vpigPropOwnerKeys.Count;

        public TandemFacilityBridge(CivisMetropolisMod mod, GameCapabilityCatalog baseCatalog)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
            BaseCatalog = baseCatalog ?? throw new ArgumentNullException(nameof(baseCatalog));
            MergedCatalog = baseCatalog;
        }

        /// <summary>
        /// Fail-closed catalog loader called once during SGCodeMod.OnLoad().
        /// </summary>
        public static GameCapabilityCatalog LoadCatalogFromModRoot(string modRootFolder)
        {
            return GameCapabilityCatalogLoader.LoadFromModRoot(modRootFolder);
        }

        /// <summary>
        /// Discovers live host capabilities (map size, coastal tiles, building sets, road widths)
        /// and merges them into BaseCatalog on OnCityReady.
        /// </summary>
        public void InitializeForCity(LivingWorldController controller)
        {
            if (controller == null || !controller.IsInitialized)
            {
                return;
            }

            DiscoverBuildingSetsAndProps(out List<string> availablePrefabs);
            // Share one registry with the other bridges; duplicate loads doubled GPU allocations.
            _assetRegistry = CivisAssetMeshRegistry.AcquireShared(_mod);

            int mapSizeMeters = SG.WORLD_SIZE > 0
                ? SG.WORLD_SIZE
                : Mathf.RoundToInt(controller.Bounds != null ? controller.Bounds.WorldSizeMeters : MapBoundsSnapshot.VanillaWorldSizeMeters);

            int coastalTileCount = ProbeCoastalTileCount(controller.Grid);
            int[] roadWidths = DiscoverAvailableRoadWidths();
            bool maritimeSupported = coastalTileCount > 0;

            HostProfile = new HostCapabilityProfile(
                mapSizeMeters: mapSizeMeters,
                coastalTileCount: coastalTileCount,
                availableRoadWidthsMeters: roadWidths,
                availableBuildingPrefabs: availablePrefabs,
                maxBuildingFootprintMeters: 120,
                maritimeRoutesSupported: maritimeSupported);

            MergedCatalog = BaseCatalog.MergeHostCapabilities(HostProfile);

            _mod.Log("[CivisMetropolis] TandemFacilityBridge ready: catalog=" + MergedCatalog.Structures.Count
                + " structures, mapSize=" + mapSizeMeters + "m, coastalTiles=" + coastalTileCount
                + ", prefabs=" + availablePrefabs.Count + ", maritime=" + maritimeSupported + ".");
        }

        /// <summary>
        /// Checks whether a given tile has coastal/water access (for NavalPier buildability).
        /// </summary>
        public bool IsTileCoastal(TileGrid grid, TileCoord tile)
        {
            if (grid == null)
            {
                return false;
            }

            Vec3 center = grid.TileToWorldCenter(tile);
            float half = grid.TileSizeMeters * 0.42f;
            Vector3[] probes =
            {
                new Vector3(center.X, 0f, center.Z),
                new Vector3(center.X + half, 0f, center.Z),
                new Vector3(center.X - half, 0f, center.Z),
                new Vector3(center.X, 0f, center.Z + half),
                new Vector3(center.X, 0f, center.Z - half)
            };

            bool hasDry = false;
            bool hasWater = false;
            for (int i = 0; i < probes.Length; i++)
            {
                float depth = SampleWaterDepth(probes[i]);
                if (depth >= 1.5f)
                {
                    hasWater = true;
                }
                else
                {
                    hasDry = true;
                }
            }

            return hasDry && hasWater;
        }

        /// <summary>
        /// Renders a functional Player or AI military/civic facility at its tile using modular
        /// Assets._.allBuildingSets meshes + VPIGPropManager.Register (ZERO upkeep / ZERO save bloat).
        /// Idempotent per SiteId.
        /// </summary>
        public bool RenderFacilityVisual(
            FacilityInstance facility,
            TileGrid grid,
            Color factionColor)
        {
            if (_disposed || facility == null || grid == null)
            {
                return false;
            }

            if (_facilityLots.ContainsKey(facility.SiteId))
            {
                return true;
            }

            if (!MergedCatalog.TryGet(facility.StructureId, out InfrastructureDefinition def))
            {
                return false;
            }

            EnsureRootObject();

            Vec3 tileCenter = grid.TileToWorldCenter(facility.Tile);
            // Deterministic micro-offset inside tile based on siteId so multiple facilities on one tile never z-fight
            int slot = (int)(facility.SiteId % 9u);
            float offsetX = ((slot % 3) - 1) * 44f;
            float offsetZ = ((slot / 3) - 1) * 44f;
            float wx = tileCenter.X + offsetX;
            float wz = tileCenter.Z + offsetZ;
            float wy = SafeGroundHeight(wx, wz);
            Vector3 worldPos = new Vector3(wx, wy, wz);

            // Military facility placement must never happen before the water mask is
            // loaded or on a flooded footprint, including loaded-save HQ relocations.
            if (DetachedVpigLotSpawner.WaterDataPending()
                || !DetachedVpigLotSpawner.IsDryGround(worldPos))
            {
                return false;
            }

            LotUnit lu = SpawnDetachedFacilityLot(facility, def, worldPos);
            if (lu != null)
            {
                _facilityLots[facility.SiteId] = lu;
            }

            // Register lightweight GPU-instanced perimeter props strictly via VPIGPropManager
            // (bypasses DataManager._.allProps and LotManager.propAreaData => $0 player upkeep!)
            RegisterDecorativeVpigProps(facility, def, worldPos);
            RegisterCleanRoomFortification(facility, def.Id ?? facility.StructureId, worldPos,
                facility.PolityId == LivingWorldController.PlayerPolityId);
            return lu != null;
        }

        /// <summary>
        /// Registers clean-room fortification meshes through VPIGPropManager. A mesh is used
        /// only when its structure id maps to one of the six generated defensive props;
        /// all unrelated facilities keep the existing decorative path.
        /// </summary>
        private void RegisterCleanRoomFortification(FacilityInstance facility, string structureId, Vector3 worldPos, bool isPlayer)
        {
            if (_assetRegistry == null)
            {
                return;
            }

            Mesh mesh = _assetRegistry.GetFortificationMesh(structureId);
            if (mesh == null)
            {
                return;
            }

            try
            {
                float angle = ((facility.SiteId * 37u) % 360u) * Mathf.Deg2Rad;
                var matrix = Matrix4x4.TRS(
                    worldPos + new Vector3(Mathf.Cos(angle) * 12f, 0f, Mathf.Sin(angle) * 12f),
                    Quaternion.Euler(0f, angle * Mathf.Rad2Deg, 0f),
                    Vector3.one);
                GameObject prefab = new GameObject("Civis_Fortification_" + structureId);
                prefab.AddComponent<MeshFilter>().sharedMesh = mesh;
                prefab.AddComponent<MeshRenderer>().sharedMaterial = _assetRegistry.GetMaterial(isPlayer);
                object ownerKey = new object();
                VPIGPropManager.Register(ownerKey, prefab, matrix, 4);
                _vpigPropOwnerKeys.Add(ownerKey);
                VPIGPropManager.Flush();
                // VPIGPropManager consumes the prefab on Flush; destroying it before
                // Flush left registered props pointing at a destroyed GameObject.
                UnityEngine.Object.Destroy(prefab);
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] Clean-room fortification registration skipped: " + ex.Message);
            }
        }

        /// <summary>
        /// Places a player-owned functional facility on an owned tile, charging real city funds
        /// (Budget._.Charge) and registering into MaterialEconomyEngine + rendering visuals.
        /// </summary>
        public bool TryPlacePlayerFacility(
            LivingWorldController controller,
            TandemEconomyTrafficBridge econBridge,
            string structureId,
            TileCoord tile,
            Vector3 hitPoint,
            out string message)
        {
            message = string.Empty;
            if (controller == null || !controller.IsInitialized || econBridge == null || econBridge.Engine == null)
            {
                message = "Economy engine not ready.";
                return false;
            }

            if (!MergedCatalog.TryGet(structureId, out InfrastructureDefinition def))
            {
                message = "Unknown facility '" + structureId + "'.";
                return false;
            }

            uint playerId = LivingWorldController.PlayerPolityId;
            if (!controller.World.Polities.TryGetValue(playerId, out PolityState playerPolity)
                || !playerPolity.OwnedTiles.Contains(tile))
            {
                message = "Facility must be placed inside your sovereign territory.";
                return false;
            }

            bool isCoastal = IsTileCoastal(controller.Grid, tile);
            if (!MergedCatalog.IsBuildable(structureId, isCoastal, out string reason))
            {
                message = "Cannot build " + def.DisplayName + ": " + reason;
                return false;
            }

            long cost = def.BuildCostMinor;
            if (Budget._ != null && cost > 0L && !Budget._.CanAfford(cost))
            {
                message = "Insufficient city funds for " + def.DisplayName
                    + " (need $" + cost.ToString("N0", CultureInfo.InvariantCulture) + ").";
                return false;
            }

            uint nextSiteId = AllocateNextSiteId(controller.World);
            uint primaryDepot = econBridge.FindPolitySupplyDepotOrHq(playerId);

            FacilityInstance inst = econBridge.Engine.RegisterFacility(
                polityId: playerId,
                siteId: nextSiteId,
                structureId: def.Id,
                displayName: "Player " + def.DisplayName + " #" + nextSiteId.ToString(CultureInfo.InvariantCulture),
                tile: tile,
                isCoastal: isCoastal,
                roadDistanceToHousingMeters: 350,
                accessRoadEdgeId: string.Empty,
                primarySupplyDepotSiteId: primaryDepot,
                alreadyConstructed: def.BuildDays <= 0);

            if (controller.World.Sites.TryGetValue(nextSiteId, out BaseSiteState siteState))
            {
                siteState.WorldPosition = new Vec3(hitPoint.x, hitPoint.y, hitPoint.z);
            }

            if (Budget._ != null && cost > 0L)
            {
                Budget._.Charge(cost);
            }

            // Connect new facility into convoy route graph
            econBridge.ConnectFacilityToRoadGraph(inst);

            // Render immediately with player faction tint
            RenderFacilityVisual(inst, controller.Grid, new Color(0.15f, 0.45f, 0.92f, 1f));

            message = "Constructed " + def.DisplayName + " at " + tile
                + " ($" + cost.ToString("N0", CultureInfo.InvariantCulture) + ").";
            return true;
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
                _assetRegistry.Release();
                _assetRegistry = null;
            }

            for (int i = 0; i < _vpigPropOwnerKeys.Count; i++)
            {
                try { VPIGPropManager.Unregister(_vpigPropOwnerKeys[i]); } catch { }
            }
            _vpigPropOwnerKeys.Clear();

            foreach (LotUnit lu in _facilityLots.Values)
            {
                DetachedVpigLotSpawner.UnregisterAndDestroy(lu);
            }
            _facilityLots.Clear();

            if (_rootObject != null)
            {
                try { UnityEngine.Object.Destroy(_rootObject); } catch { }
                _rootObject = null;
            }

            _decorativeProps.Clear();
        }

        private LotUnit SpawnDetachedFacilityLot(
            FacilityInstance facility,
            InfrastructureDefinition def,
            Vector3 worldPos)
        {
            int footprintCells = Mathf.Clamp(Mathf.RoundToInt(def.FootprintMeters / BuildingCellSizeMeters), 2, 5);
            byte floors = (byte)Mathf.Clamp(ResolveFloorsForRole(def.Role), 1, 5);
            Quaternion rot = Quaternion.Euler(0f, (facility.SiteId * 90u) % 360u, 0f);
            ResolveEstateAndServiceForRole(def.Role, out EstateType estate, out ServiceType service);

            float halfOffset = (footprintCells - 1) * 0.5f * BuildingCellSizeMeters;
            Vector3 origin = worldPos - (rot * Vector3.right * halfOffset) - (rot * Vector3.forward * halfOffset);
            byte paletteIdx = (byte)((facility.PolityId * 7u + facility.SiteId) % 12u);

            return DetachedVpigLotSpawner.SpawnDetachedVpigParcel(
                parent: _rootObject.transform,
                name: "CivisFacility_" + facility.PolityId + "_" + def.Id + "_" + facility.SiteId,
                originWorld: origin,
                lotRotation: rot,
                cols: footprintCells,
                rows: footprintCells,
                estate: estate,
                service: service,
                floorsReal: floors,
                preferredSetIndex: -1,
                wallPaletteIndex: paletteIdx,
                buildMask: null,
                includeGroundApron: true,
                maxAllowedSlopeMeters: 14f);
        }

        private static void ResolveEstateAndServiceForRole(
            InfrastructureRole role,
            out EstateType estate,
            out ServiceType service)
        {
            switch (role)
            {
                case InfrastructureRole.CivicAdmin:
                    estate = EstateType.POL;
                    service = ServiceType.Police;
                    break;
                case InfrastructureRole.InfantryTraining:
                    estate = EstateType.POL;
                    service = ServiceType.Police;
                    break;
                case InfrastructureRole.Industry:
                case InfrastructureRole.AirOperations:
                case InfrastructureRole.NavalOperations:
                    estate = EstateType.BI;
                    service = ServiceType.None;
                    break;
                case InfrastructureRole.Housing:
                    estate = EstateType.BR;
                    service = ServiceType.None;
                    break;
                default:
                    estate = EstateType.BI;
                    service = ServiceType.None;
                    break;
            }
        }

        private void RegisterDecorativeVpigProps(
            FacilityInstance facility,
            InfrastructureDefinition def,
            Vector3 worldPos)
        {
            if (_decorativeProps.Count == 0)
            {
                return;
            }

            try
            {
                float radius = Mathf.Max(8f, def.FootprintMeters * 0.55f);
                int count = 2;
                bool anyRegistered = false;
                for (int i = 0; i < count; i++)
                {
                    PropDefinition prop = _decorativeProps[(int)((facility.SiteId + (uint)i) % (uint)_decorativeProps.Count)];
                    if (prop == null || prop.prefab == null)
                    {
                        continue;
                    }

                    float angle = (i * 180f + (facility.SiteId * 37u) % 360u) * Mathf.Deg2Rad;
                    float px = worldPos.x + Mathf.Cos(angle) * radius;
                    float pz = worldPos.z + Mathf.Sin(angle) * radius;
                    float py = SafeGroundHeight(px, pz);

                    Matrix4x4 mat = Matrix4x4.TRS(
                        new Vector3(px, py, pz),
                        Quaternion.Euler(0f, angle * Mathf.Rad2Deg, 0f),
                        Vector3.one);

                    object ownerKey = new object();
                    VPIGPropManager.Register(ownerKey, prop.prefab, mat, Mathf.Clamp(prop.propSize, 0, 6));
                    _vpigPropOwnerKeys.Add(ownerKey);
                    anyRegistered = true;
                }

                if (anyRegistered)
                {
                    VPIGPropManager.Flush();
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] VPIGPropManager decoration skipped: " + ex.Message);
            }
        }

        private void DiscoverBuildingSetsAndProps(out List<string> availablePrefabs)
        {
            _decorativeProps.Clear();
            availablePrefabs = new List<string>();

            try
            {
                if (Assets._ != null && Assets._.allBuildingSets != null)
                {
                    var seenStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < Assets._.allBuildingSets.Length; i++)
                    {
                        BuildingSets bs = Assets._.allBuildingSets[i];
                        if (bs == null || bs.lod0Sets == null || bs.lod0Sets.Length == 0)
                        {
                            continue;
                        }

                        string styleKey = bs.service != 0
                            ? bs.service.ToString()
                            : bs.estate.ToString();
                        if (seenStyles.Add(styleKey))
                        {
                            availablePrefabs.Add(styleKey);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] BuildingSet discovery fallback: " + ex.Message);
            }

            // Also include canonical style aliases so GameCapabilityCatalog resolves cleanly
            string[] canonicalAliases =
            {
                "Civic", "Residential", "Industrial", "Fortification", "Warehouse", "Military"
            };
            for (int i = 0; i < canonicalAliases.Length; i++)
            {
                if (!availablePrefabs.Contains(canonicalAliases[i]))
                {
                    availablePrefabs.Add(canonicalAliases[i]);
                }
            }

            try
            {
                if (PropsLibrary._ != null && PropsLibrary._.allProps != null)
                {
                    for (int i = 0; i < PropsLibrary._.allProps.Count && _decorativeProps.Count < 16; i++)
                    {
                        PropDefinition p = PropsLibrary._.allProps[i];
                        if (p == null || p.prefab == null || p.propSize < 1 || p.propSize > 4)
                        {
                            continue;
                        }

                        // Filter out mega-landmarks (maxXZ > 28m) and rural farm/forestry props
                        Vector3 size = Vector3.one;
                        MeshFilter mf = p.prefab.GetComponentInChildren<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null)
                        {
                            size = Vector3.Scale(mf.sharedMesh.bounds.size, mf.transform.lossyScale);
                        }

                        if (DetachedVpigLotSpawner.IsExcludedMegaLandmarkProp(p.prefab.name, size, isCoastal: false)
                            || DetachedVpigLotSpawner.IsExcludedRuralSetName(p.prefab.name))
                        {
                            continue;
                        }

                        _decorativeProps.Add(p);
                    }
                }
            }
            catch
            {
                // Optional decorative props; safe to skip
            }
        }

        private static int ResolveFloorsForRole(InfrastructureRole role)
        {
            switch (role)
            {
                case InfrastructureRole.CivicAdmin: return 3;
                case InfrastructureRole.Housing: return 3;
                case InfrastructureRole.AirDetection: return 3;
                case InfrastructureRole.Industry: return 2;
                case InfrastructureRole.InfantryTraining: return 2;
                case InfrastructureRole.AirOperations: return 1;
                case InfrastructureRole.NavalOperations: return 1;
                default: return 2;
            }
        }

        private static int ProbeCoastalTileCount(TileGrid grid)
        {
            if (grid == null)
            {
                return 0;
            }

            int count = 0;
            int step = Math.Max(1, grid.GridDimension / 12);
            for (int tx = 0; tx < grid.GridDimension; tx += step)
            {
                for (int ty = 0; ty < grid.GridDimension; ty += step)
                {
                    Vec3 c = grid.TileToWorldCenter(new TileCoord(tx, ty));
                    float depth = SampleWaterDepth(new Vector3(c.X, 0f, c.Z));
                    if (depth >= 1.5f)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static float SampleWaterDepth(Vector3 pos)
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

                float terrainY = SafeGroundHeight(pos.x, pos.z);
                float sea = FloraMatrix.oceanLevel;
                if (terrainY < sea)
                {
                    return sea - terrainY;
                }
            }
            catch
            {
                // Ignore if terrain/water singletons not yet initialized
            }

            return 0f;
        }

        private static int[] DiscoverAvailableRoadWidths()
        {
            var widths = new List<int>(4);
            int[] candidates = { 6, 12, 18, 24 };
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    if (Assets._ != null)
                    {
                        RoadMesh[] rm = Assets._.RoadMeshes(candidates[i]);
                        if (rm != null && rm.Length > 0)
                        {
                            widths.Add(candidates[i]);
                        }
                    }
                }
                catch
                {
                    // Skip unavailable width
                }
            }

            return widths.Count > 0 ? widths.ToArray() : new[] { 6, 12, 18, 24 };
        }

        private void EnsureRootObject()
        {
            if (_rootObject == null)
            {
                _rootObject = new GameObject("CivisTandemFacilities");
            }
        }

        private static uint AllocateNextSiteId(CivisWorldState world)
        {
            uint maxId = 1000u;
            foreach (uint id in world.Sites.Keys)
            {
                if (id >= maxId)
                {
                    maxId = id + 1u;
                }
            }
            return maxId;
        }

        private static float SafeGroundHeight(float x, float z)
        {
            try { return SGModEdit.GroundHeight(new Vector3(x, 0f, z)); }
            catch { return 0f; }
        }

        /// <summary>
        /// Verified HDRP material clone helper (T1 contract): sets enableInstancing = true
        /// and clears texture to whiteTexture for clean faction tinting.
        /// </summary>
        public static Material CreateTintedMaterial(Material template, string name, bool clearTexture = true)
        {
            var mat = new Material(template) { name = name, enableInstancing = true };
            if (clearTexture)
            {
                mat.mainTexture = Texture2D.whiteTexture;
            }
            mat.color = Color.white;
            return mat;
        }

        /// <summary>
        /// Verified shader color property resolver (T1 contract):
        /// Assets._.construction uses _Tint (NOT _BaseColor!), Assets._.Props0 uses _BaseColor.
        /// </summary>
        public static int ResolveColorPropertyId(Material mat)
        {
            if (mat.HasProperty("_Tint")) return Shader.PropertyToID("_Tint");
            if (mat.HasProperty("_BaseColor")) return Shader.PropertyToID("_BaseColor");
            return Shader.PropertyToID("_Color");
        }
    }
}
