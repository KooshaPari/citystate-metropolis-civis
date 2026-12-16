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
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private readonly List<Mesh> _ownedMeshes = new List<Mesh>();
        private readonly Dictionary<uint, GameObject> _facilityVisuals = new Dictionary<uint, GameObject>();
        private readonly Dictionary<string, Set> _styleToBuildingSet = new Dictionary<string, Set>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Set> _fallbackBuildingSets = new List<Set>();
        private readonly List<PropDefinition> _decorativeProps = new List<PropDefinition>();

        private GameObject _rootObject;
        private bool _disposed;

        public GameCapabilityCatalog BaseCatalog { get; private set; }
        public GameCapabilityCatalog MergedCatalog { get; private set; }
        public HostCapabilityProfile HostProfile { get; private set; }
        public int RenderedFacilityCount => _facilityVisuals.Count;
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

            if (_facilityVisuals.ContainsKey(facility.SiteId))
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

            GameObject go = BuildModularFacilityObject(facility, def, worldPos, factionColor);
            if (go != null)
            {
                _facilityVisuals[facility.SiteId] = go;
            }

            // Register lightweight GPU-instanced perimeter props strictly via VPIGPropManager
            // (bypasses DataManager._.allProps and LotManager.propAreaData => $0 player upkeep!)
            RegisterDecorativeVpigProps(facility, def, worldPos);
            return go != null;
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

            for (int i = 0; i < _vpigPropOwnerKeys.Count; i++)
            {
                try { VPIGPropManager.Unregister(_vpigPropOwnerKeys[i]); } catch { }
            }
            _vpigPropOwnerKeys.Clear();

            foreach (GameObject go in _facilityVisuals.Values)
            {
                if (go != null)
                {
                    try { UnityEngine.Object.Destroy(go); } catch { }
                }
            }
            _facilityVisuals.Clear();

            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                if (_ownedMaterials[i] != null)
                {
                    try { UnityEngine.Object.Destroy(_ownedMaterials[i]); } catch { }
                }
            }
            _ownedMaterials.Clear();

            for (int i = 0; i < _ownedMeshes.Count; i++)
            {
                if (_ownedMeshes[i] != null)
                {
                    try { UnityEngine.Object.Destroy(_ownedMeshes[i]); } catch { }
                }
            }
            _ownedMeshes.Clear();

            if (_rootObject != null)
            {
                try { UnityEngine.Object.Destroy(_rootObject); } catch { }
                _rootObject = null;
            }

            _styleToBuildingSet.Clear();
            _fallbackBuildingSets.Clear();
            _decorativeProps.Clear();
        }

        private GameObject BuildModularFacilityObject(
            FacilityInstance facility,
            InfrastructureDefinition def,
            Vector3 worldPos,
            Color factionColor)
        {
            Set buildingSet = ResolveBuildingSet(def.PreferredStructureStyle);
            int footprintCells = Mathf.Clamp(Mathf.RoundToInt(def.FootprintMeters / BuildingCellSizeMeters), 2, 5);
            int floors = ResolveFloorsForRole(def.Role);

            Mesh combinedMesh = null;
            Material clonedMat = null;

            if (buildingSet != null && buildingSet.material != null)
            {
                combinedMesh = CombineModularSetMesh(buildingSet, footprintCells, floors);
                if (combinedMesh != null)
                {
                    clonedMat = new Material(buildingSet.material)
                    {
                        name = "CivisFacilityMat_" + def.Id + "_" + facility.SiteId,
                        enableInstancing = true
                    };
                    _ownedMaterials.Add(clonedMat);
                }
            }

            if (combinedMesh == null)
            {
                combinedMesh = BuildProceduralFacilityMesh(footprintCells * BuildingCellSizeMeters, floors * 4.5f);
                Material template = Assets._ != null ? Assets._.construction : null;
                if (template != null)
                {
                    clonedMat = CreateTintedMaterial(template, "CivisFacilityFallback_" + facility.SiteId, clearTexture: true);
                    _ownedMaterials.Add(clonedMat);
                }
            }

            if (combinedMesh == null || clonedMat == null)
            {
                return null;
            }

            _ownedMeshes.Add(combinedMesh);

            var go = new GameObject("CivisFacility_" + facility.PolityId + "_" + def.Id + "_" + facility.SiteId);
            go.transform.SetParent(_rootObject.transform, false);
            go.transform.position = worldPos;
            go.transform.rotation = Quaternion.Euler(0f, (facility.SiteId * 90u) % 360u, 0f);

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = combinedMesh;

            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = clonedMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            // Subtle faction accent via MaterialPropertyBlock (respecting _BColor/_RColor/_Tint/_BaseColor)
            var mpb = new MaterialPropertyBlock();
            Color accent = Color.Lerp(Color.white, factionColor, 0.45f);
            if (clonedMat.HasProperty("_RColor"))
            {
                mpb.SetColor("_RColor", factionColor);
            }
            if (clonedMat.HasProperty("_BColor"))
            {
                mpb.SetColor("_BColor", accent);
            }
            int tintProp = ResolveColorPropertyId(clonedMat);
            if (clonedMat.HasProperty(tintProp))
            {
                mpb.SetColor(tintProp, accent);
            }
            mr.SetPropertyBlock(mpb);

            return go;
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
            _styleToBuildingSet.Clear();
            _fallbackBuildingSets.Clear();
            _decorativeProps.Clear();
            availablePrefabs = new List<string>();

            try
            {
                if (Assets._ != null && Assets._.allBuildingSets != null)
                {
                    for (int i = 0; i < Assets._.allBuildingSets.Length; i++)
                    {
                        BuildingSets bs = Assets._.allBuildingSets[i];
                        if (bs == null || bs.lod0Sets == null || bs.lod0Sets.Length == 0)
                        {
                            continue;
                        }

                        Set chosen = null;
                        for (int s = 0; s < bs.lod0Sets.Length; s++)
                        {
                            if (bs.lod0Sets[s] != null && bs.lod0Sets[s].material != null)
                            {
                                chosen = bs.lod0Sets[s];
                                break;
                            }
                        }

                        if (chosen == null)
                        {
                            continue;
                        }

                        _fallbackBuildingSets.Add(chosen);
                        string styleKey = bs.service != 0
                            ? bs.service.ToString()
                            : bs.estate.ToString();
                        if (!_styleToBuildingSet.ContainsKey(styleKey))
                        {
                            _styleToBuildingSet[styleKey] = chosen;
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
                        if (p != null && p.prefab != null && p.propSize >= 1 && p.propSize <= 4)
                        {
                            _decorativeProps.Add(p);
                        }
                    }
                }
            }
            catch
            {
                // Optional decorative props; safe to skip
            }
        }

        private Set ResolveBuildingSet(string preferredStyle)
        {
            if (!string.IsNullOrWhiteSpace(preferredStyle)
                && _styleToBuildingSet.TryGetValue(preferredStyle, out Set exact))
            {
                return exact;
            }

            if (_fallbackBuildingSets.Count > 0)
            {
                int idx = Math.Abs((preferredStyle ?? string.Empty).GetHashCode()) % _fallbackBuildingSets.Count;
                return _fallbackBuildingSets[idx];
            }

            return null;
        }

        private static Mesh CombineModularSetMesh(Set set, int cells, int floors)
        {
            var combines = new List<CombineInstance>();
            float blockHeight = 5f;
            float halfSpan = (cells - 1) * BuildingCellSizeMeters * 0.5f;

            for (int gx = 0; gx < cells; gx++)
            {
                for (int gz = 0; gz < cells; gz++)
                {
                    float lx = gx * BuildingCellSizeMeters - halfSpan;
                    float lz = gz * BuildingCellSizeMeters - halfSpan;

                    // Ground block
                    GameObject groundPrefab = set.GetSubSetOrNull(0, 4) ?? set.GetSubSetOrNull(0, 5);
                    AppendPrefabMeshes(combines, groundPrefab, new Vector3(lx, 0f, lz));

                    // Middle floors
                    for (int f = 1; f < floors; f++)
                    {
                        GameObject midPrefab = set.GetSubSetOrNull(2, 4) ?? groundPrefab;
                        AppendPrefabMeshes(combines, midPrefab, new Vector3(lx, f * blockHeight, lz));
                    }

                    // Roof
                    GameObject roofPrefab = set.GetSubSetOrNull(6, 4) ?? set.GetSubSetOrNull(6, 5);
                    AppendPrefabMeshes(combines, roofPrefab, new Vector3(lx, floors * blockHeight, lz));
                }
            }

            if (combines.Count == 0)
            {
                return null;
            }

            var mesh = new Mesh { name = "CivisModularFacility" };
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.CombineMeshes(combines.ToArray(), mergeSubMeshes: true, useMatrices: true);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AppendPrefabMeshes(List<CombineInstance> combines, GameObject prefab, Vector3 localOffset)
        {
            if (prefab == null)
            {
                return;
            }

            MeshFilter mf = prefab.GetComponentInChildren<MeshFilter>();
            if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable)
            {
                return;
            }

            combines.Add(new CombineInstance
            {
                mesh = mf.sharedMesh,
                transform = Matrix4x4.TRS(localOffset, Quaternion.identity, Vector3.one)
            });
        }

        private static Mesh BuildProceduralFacilityMesh(float widthMeters, float heightMeters)
        {
            float hx = widthMeters * 0.5f;
            float hz = widthMeters * 0.5f;
            float h = Mathf.Max(4f, heightMeters);

            Vector3[] verts =
            {
                new Vector3(-hx, 0f, -hz), new Vector3( hx, 0f, -hz), new Vector3( hx, h, -hz), new Vector3(-hx, h, -hz),
                new Vector3(-hx, 0f,  hz), new Vector3( hx, 0f,  hz), new Vector3( hx, h,  hz), new Vector3(-hx, h,  hz)
            };

            int[] tris =
            {
                0, 2, 1, 0, 3, 2,
                5, 7, 4, 5, 6, 7,
                4, 3, 0, 4, 7, 3,
                1, 6, 5, 1, 2, 6,
                3, 6, 2, 3, 7, 6
            };

            var mesh = new Mesh { name = "CivisFacilityBox" };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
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
