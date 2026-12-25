using System;
using System.Collections.Generic;
using UnityEngine;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Unified Detached VPIG Building Spawner (P4a).
    /// Compiles buildings through Citystate Metropolis's native LotBuilding pipeline and registers
    /// them directly into VPIGBuildingManager + VPIGGroundManager + LotBuildingCollision WITHOUT
    /// adding them to LotManager.lots (lotIndex = -1 => $0 player budget, 0 utility alerts, 100%
    /// native GPU-instanced VPIG visuals, LOD0/LOD1 crossfade, glass, doors, and foundations).
    /// </summary>
    public static class DetachedVpigLotSpawner
    {
        public const float CellSizeMeters = 6f;

        // Only the first five stack traces are logged. Later failures keep the concise
        // warning so a bad save cannot flood Player.log with megabytes of duplicates.
        private const int MaxDetailedExceptionLogs = 5;
        private static int _exceptionLogCount;

        /// <summary>
        /// Clamps a computed palette index to the real wall palette length. The game's
        /// PickFacadeColors indexes ColorManager._.wallColorSets directly, so an index
        /// produced by a modulo of a smaller assumed palette can throw IndexOutOfRangeException.
        /// </summary>
        public static byte ClampWallPaletteIndex(byte index)
        {
            int length = 0;
            try
            {
                if (ColorManager._ != null && ColorManager._.wallColorSets != null)
                {
                    length = ColorManager._.wallColorSets.Length;
                }
            }
            catch
            {
                length = 0;
            }

            if (length <= 0)
            {
                // Fail closed: % 12u reintroduced the original out-of-bounds bug when
                // the palette is not populated yet. Palette slot 0 is always valid.
                return 0;
            }

            return (byte)(index % (uint)length);
        }

        /// <summary>
        /// Clamps an asphalt/sidewalk palette slot pair against the live ColorManager colorSet
        /// lengths. ColorManager.GetAsphaltColors replaces byte.MaxValue in colors[3] and
        /// colors[4] with (7|8, EstateUtils.GetBaseEstateWealth(lu.estate)); wealth can exceed
        /// sidewalk.colorSet.Length or asphalt.colorSet.Length, causing
        /// GetSidewalkColor / GetAsphaltColor to throw IndexOutOfRangeException during
        /// VPIGGroundManager.RegisterLot. A bounded fallback makes registration deterministic.
        /// </summary>
        private static (byte, byte) ClampGroundPaletteSlot(byte tag, byte slot, byte fallbackSlot)
        {
            int length = 0;
            try
            {
                ColorManager cm = ColorManager._;
                if (cm != null)
                {
                    ColorSet set = tag == 7 ? cm.sidewalk : cm.asphalt;
                    if (set != null && set.colorSet != null)
                    {
                        length = set.colorSet.Length;
                    }
                }
            }
            catch
            {
                length = 0;
            }

            if (length <= 0)
            {
                return (tag, fallbackSlot);
            }

            return (tag, (byte)(slot % (uint)length));
        }

        /// <summary>
        /// LotTile.shape and LotTile.rotation are fixed 3-element section arrays, so
        /// tile.level is a section index in [0, 2], NOT a floor count. Native
        /// LotBuilding.UpdateAllTileShapes and SetBuildingEntrance index
        /// tile.shape[tile.level] and tile.rotation[tile.level] directly; writing floorsReal
        /// (up to 18) there throws IndexOutOfRangeException on the first building cell.
        /// Map the building's section count (EstateUtils.SectionsForThisBuilding returns 0..2)
        /// into that 3-slot grid, keeping the podium step on section 0 when available.
        /// </summary>
        public static byte SectionLevelForFloors(LotUnit lu, byte floorsReal, bool isPodium)
        {
            int sections = 0;
            try
            {
                if (lu != null)
                {
                    sections = EstateUtils.SectionsForThisBuilding(lu);
                }
            }
            catch
            {
                sections = 0;
            }

            if (sections < 0) sections = 0;
            if (sections > 2) sections = 2;
            if (sections == 0)
            {
                return 0;
            }

            // For 2-section buildings, keep a podium step on section 0 and put the
            // tower on section 1; the top (setback) section stays empty so the native
            // shape/rotation arrays remain in bounds.
            if (sections == 1)
            {
                return (byte)(isPodium && floorsReal > 1 ? 1 : 0);
            }

            return (byte)(isPodium ? 0 : 1);
        }

        /// <summary>
        /// True when TerrainMaskMap water data is not ready yet. Building placement must
        /// defer until the water mask is loaded, otherwise underwater HQ and facility
        /// spawns are committed before the mask can reject them.
        /// </summary>
        public static bool WaterDataPending()
        {
            try
            {
                return TerrainMaskMap._ == null || !TerrainMaskMap._.WaterDataReady;
            }
            catch
            {
                return true;
            }
        }

        public static bool IsDryGround(Vector3 worldPos, float maxWaterDepth = 0.05f)
        {
            try
            {
                if (TerrainMaskMap._ != null && TerrainMaskMap._.WaterDataReady)
                {
                    if (TerrainMaskMap._.UnderWater(worldPos))
                    {
                        return false;
                    }

                    if (TerrainMaskMap._.GetWaterDepthAtWorldPosition(worldPos) > maxWaterDepth)
                    {
                        return false;
                    }
                }
            }
            catch
            {
                return false;
            }

            return true;
        }

        private static void LogSpawnFailure(string name, Exception ex)
        {
            int count = ++_exceptionLogCount;
            if (count <= MaxDetailedExceptionLogs)
            {
                Debug.LogWarning("[CivisMetropolis] DetachedVpigLotSpawner.SpawnDetachedVpigParcel failed for '"
                    + name + "' (" + count + "/" + MaxDetailedExceptionLogs + "): " + ex);
                return;
            }

            if (count == MaxDetailedExceptionLogs + 1)
            {
                Debug.LogWarning("[CivisMetropolis] DetachedVpigLotSpawner: further spawn stack traces suppressed.");
            }
        }

        private static readonly string[] ExcludedRuralSetKeywords =
        {
            "farm", "forestry", "barn", "silo", "rural", "orchard", "pasture", "greenhouse"
        };

        private static readonly string[] ExcludedMegaLandmarkPropKeywords =
        {
            "parliament", "chateau", "cathedral", "cityhall", "city_hall", "city hall",
            "centre block", "peace tower", "library of parliament"
        };

        public static bool IsExcludedRuralSetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string lower = name.ToLowerInvariant();
            for (int i = 0; i < ExcludedRuralSetKeywords.Length; i++)
            {
                if (lower.Contains(ExcludedRuralSetKeywords[i]))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsExcludedMegaLandmarkProp(string name, Vector3 size, bool isCoastal)
        {
            float maxXZ = Mathf.Max(size.x, size.z);
            if (maxXZ > 28f || size.y > 22f)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string lower = name.ToLowerInvariant();
            if (!isCoastal && (lower.Contains("pier") || lower.Contains("dock") || lower.Contains("harbor") || lower.Contains("harbour")))
            {
                return true;
            }

            for (int i = 0; i < ExcludedMegaLandmarkPropKeywords.Length; i++)
            {
                if (lower.Contains(ExcludedMegaLandmarkPropKeywords[i]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// F1: deterministic footprint mask for procedurally placed virtual-user lots.
        /// Guarantees all building cells stay 4-connected and that at least ~55% of a
        /// lot remains buildable, while carving one seeded notch/courtyard so the massing
        /// is not a uniform box. Seed = world position + floor count -> stable on reload.
        /// </summary>
        public static bool[,] BuildDeterministicMask(int cols, int rows, byte floorsReal, Vector3 groundedOrigin)
        {
            var mask = new bool[cols, rows];
            for (int x = 0; x < cols; x++)
                for (int z = 0; z < rows; z++)
                    mask[x, z] = true;

            // Tiny lots and 1xN strips cannot afford a notch without risking disconnect.
            if (cols < 3 || rows < 3)
            {
                return mask;
            }

            unchecked
            {
                int seed = Mathf.RoundToInt(groundedOrigin.x) * 73856093
                    ^ Mathf.RoundToInt(groundedOrigin.z) * 19349663
                    ^ floorsReal * 83492791;
                seed = seed == int.MinValue ? 0 : Mathf.Abs(seed);

                int carveCells = Mathf.Clamp((cols * rows) / 5, 1, Mathf.Max(1, (cols * rows * 2) / 5));
                int variant = seed % 3;
                int x0 = seed % cols;
                int z0 = (seed / cols) % rows;

                if (variant == 0)
                {
                    // Corner notch: remove a small rectangle from one corner.
                    bool fromMinX = (seed & 4) == 0;
                    bool fromMinZ = (seed & 8) == 0;
                    int nx = Mathf.Clamp(cols / 2, 1, cols - 1);
                    int nz = Mathf.Clamp(rows / 2, 1, rows - 1);
                    for (int x = 0; x < nx; x++)
                        for (int z = 0; z < nz; z++)
                            mask[fromMinX ? x : cols - 1 - x, fromMinZ ? z : rows - 1 - z] = false;
                }
                else if (variant == 1)
                {
                    // Interior light-well courtyard: a single cell on odd footprints,
                    // otherwise a 1x2 slot. Never touches the boundary ring.
                    int cx = Mathf.Clamp(x0, 1, cols - 2);
                    int cz = Mathf.Clamp(z0, 1, rows - 2);
                    mask[cx, cz] = false;
                    if (carveCells > 1 && cols > 3)
                    {
                        mask[Mathf.Clamp(cx + 1, 1, cols - 2), cz] = false;
                    }
                }
                else
                {
                    // Edge setback: remove a short run along one side, leaving the
                    // opposite side and both corners intact for connectivity.
                    int run = Mathf.Clamp(carveCells, 1, Mathf.Max(1, cols - 2));
                    int start = Mathf.Clamp(x0, 0, Mathf.Max(0, cols - run));
                    bool north = (seed & 16) == 0;
                    for (int x = start; x < start + run; x++)
                    {
                        mask[x, north ? 0 : rows - 1] = false;
                    }
                }

                // Safety: never all-free and never below ~55% building coverage.
                int built = 0;
                for (int x = 0; x < cols; x++)
                    for (int z = 0; z < rows; z++)
                        if (mask[x, z]) built++;

                if (built * 2 < cols * rows)
                {
                    for (int x = 0; x < cols; x++)
                        for (int z = 0; z < rows; z++)
                            mask[x, z] = true;
                }
            }

            return mask;
        }

        /// <summary>
        /// F1: seeded podium/tower selector. Keeps the center of the footprint tall
        /// and drops one floor on seeded perimeter cells, producing a stepped profile.
        /// </summary>
        public static bool IsPodiumCell(int x, int z, int cols, int rows, byte floorsReal, Vector3 groundedOrigin)
        {
            if (floorsReal <= 1)
            {
                return false;
            }

            unchecked
            {
                int seed = Mathf.RoundToInt(groundedOrigin.x) * unchecked((int)2246822519u)
                    ^ Mathf.RoundToInt(groundedOrigin.z) * unchecked((int)3266489917u)
                    ^ (x + 1) * 668265263
                    ^ (z + 1) * 374761393;
                seed = seed == int.MinValue ? 0 : Mathf.Abs(seed);
                int cx = (cols - 1) / 2;
                int cz = (rows - 1) / 2;
                bool onPerimeter = x == 0 || z == 0 || x == cols - 1 || z == rows - 1;
                return onPerimeter && !(x == cx && z == cz) && (seed & 3) != 0;
            }
        }

        public static int PickVettedSetIndex(BuildingSets family, int seed)
        {
            if (family == null || family.lod0Sets == null || family.lod0Sets.Length == 0)
            {
                return -1;
            }

            var vetted = new List<int>(family.lod0Sets.Length);
            for (int i = 0; i < family.lod0Sets.Length; i++)
            {
                Set s = family.lod0Sets[i];
                if (s == null || s.material == null)
                {
                    continue;
                }

                if (IsExcludedRuralSetName(s.name))
                {
                    continue;
                }

                vetted.Add(i);
            }

            if (vetted.Count == 0)
            {
                return 0;
            }

            int idx = Mathf.Abs(seed) % vetted.Count;
            return vetted[idx];
        }

        public static float SampleMinFootprintGroundY(
            Vector3 originWorld,
            Vector3 moveX,
            Vector3 moveZ,
            int cols,
            int rows,
            out float maxGroundY)
        {
            float minY = float.MaxValue;
            float maxY = float.MinValue;

            for (int x = 0; x < cols; x++)
            {
                for (int z = 0; z < rows; z++)
                {
                    Vector3 p = originWorld + moveX * x + moveZ * z;
                    float y = SafeGroundHeight(p.x, p.z);
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (minY == float.MaxValue)
            {
                minY = SafeGroundHeight(originWorld.x, originWorld.z);
                maxY = minY;
            }

            maxGroundY = maxY;
            return minY;
        }

        public static LotUnit SpawnDetachedVpigParcel(
            Transform parent,
            string name,
            Vector3 originWorld,
            Quaternion lotRotation,
            int cols,
            int rows,
            EstateType estate,
            ServiceType service,
            byte floorsReal,
            int preferredSetIndex,
            byte wallPaletteIndex,
            bool[,] buildMask = null,
            bool includeGroundApron = true,
            float maxAllowedSlopeMeters = 10.5f)
        {
            if (Assets._ == null)
            {
                return null;
            }

            if (WaterDataPending())
            {
                return null;
            }

            cols = Mathf.Clamp(cols, 1, 16);
            rows = Mathf.Clamp(rows, 1, 16);
            floorsReal = (byte)Mathf.Clamp(floorsReal, 1, 18);

            Vector3 moveX = lotRotation * Vector3.right * CellSizeMeters;
            Vector3 moveZ = lotRotation * Vector3.forward * CellSizeMeters;
            float baseY = SampleMinFootprintGroundY(originWorld, moveX, moveZ, cols, rows, out float maxGroundY);
            if (maxAllowedSlopeMeters > 0f && (maxGroundY - baseY) > maxAllowedSlopeMeters)
            {
                return null;
            }

            // Gate every footprint cell, not only the origin. Roads and buildings are
            // never allowed to cross a water mask cell or a steep ground step.
            for (int gx = 0; gx < cols; gx++)
            {
                for (int gz = 0; gz < rows; gz++)
                {
                    if (!IsDryGround(originWorld + moveX * gx + moveZ * gz))
                    {
                        return null;
                    }
                }
            }

            wallPaletteIndex = ClampWallPaletteIndex(wallPaletteIndex);

            Vector3 groundedOrigin = new Vector3(originWorld.x, baseY, originWorld.z);

            // F1: when no explicit mask is supplied, synthesize a seeded footprint with
            // courtyards/notches so virtual-user buildings are not all solid boxes.
            // The caller's floorsReal doubles as part of the seed so taller/shorter lots
            // on the same coordinates still differ. Kept deterministic for save reloads.
            if (buildMask == null)
            {
                buildMask = BuildDeterministicMask(cols, rows, floorsReal, groundedOrigin);
            }
            var go = new GameObject(string.IsNullOrWhiteSpace(name) ? "CivisDetachedVpigLot" : name);
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
            }

            go.transform.SetPositionAndRotation(groundedOrigin, lotRotation);
            go.layer = 8;

            try
            {
                var lu = go.AddComponent<LotUnit>();
                lu.CreateSubParents();

                var ld = new LotData
                {
                    lotIndex = -1, // NEVER in LotManager.lots
                    state = LotState.Built,
                    estate = (byte)estate,
                    service = (byte)service,
                    floorsReal = floorsReal,
                    zoningMinFloors = floorsReal,
                    zoningMaxFloors = floorsReal,
                    xSize = cols,
                    zSize = rows,
                    lotRotation = lotRotation,
                    moveX = moveX,
                    moveZ = moveZ,
                    height = baseY,
                    houseRise = 0f,
                    center = groundedOrigin + moveX * ((cols - 1) * 0.5f) + moveZ * ((rows - 1) * 0.5f),
                    grid = new LotTile[cols, rows],
                    set = new byte[12],
                    booleans = new bool[12],
                    colors = new (byte, byte)[5]
                    {
                        (ClampWallPaletteIndex(wallPaletteIndex), byte.MaxValue),
                        (ClampWallPaletteIndex(byte.MaxValue), byte.MaxValue),
                        (ClampWallPaletteIndex(wallPaletteIndex), byte.MaxValue),
                        (7, 0),
                        (8, 0)
                    }
                };

                // Clamp ground color slots to the live palette sizes before native
                // GetAsphaltColors / GetWallColors can index into them.
                ld.colors[3] = ClampGroundPaletteSlot(7, (byte)EstateUtils.GetBaseEstateWealth(estate), (byte)0);
                ld.colors[4] = ClampGroundPaletteSlot(8, (byte)EstateUtils.GetBaseEstateWealth(estate), (byte)0);

                for (int x = 0; x < cols; x++)
                {
                    for (int z = 0; z < rows; z++)
                    {
                        Vector3 cellPos = groundedOrigin + moveX * x + moveZ * z;
                        cellPos.y = baseY;
                        var tile = new LotTile((sbyte)x, (sbyte)z, cellPos);
                        bool isBldg = buildMask[x, z];
                        tile.type = isBldg ? (byte)TileType.Building : (byte)TileType.Free;
                        // Seeded podium/tower step in the native 0..2 section grid.
                        bool isPodium = isBldg && IsPodiumCell(x, z, cols, rows, floorsReal, groundedOrigin);
                        tile.level = isBldg ? SectionLevelForFloors(lu, floorsReal, isPodium) : (byte)0;
                        ld.grid[x, z] = tile;
                    }
                }

                lu.data = ld;

                LotBuilding lb = LotManager.building ?? new LotBuilding();
                lb.UpdateAllTileShapes(lu);
                if (lu.isHouse || lu.rci == RCI.S)
                {
                    lb.SetBuildingEntrance(lu);
                }

                // Pick the actual building set before style picking and BlockDataOf so the
                // resulting model matches the chosen set and its floor count.
                BuildingSets fam = Assets._.GetBuildingSets(lu);
                int chosenIdx = -1;
                if (fam != null && fam.lod0Sets != null && fam.lod0Sets.Length > 0)
                {
                    // F3: wallPaletteIndex is derived from the caller's StyleSeed/polity+salt,
                    // so mixing it in stops identical-coordinate lots from picking the same
                    // building family every load. ABI set[0] restore below is unchanged.
                    int setSeed = (Mathf.RoundToInt(groundedOrigin.x) * 31
                        + Mathf.RoundToInt(groundedOrigin.z)) ^ wallPaletteIndex;
                    chosenIdx = preferredSetIndex >= 0 && preferredSetIndex < fam.lod0Sets.Length
                        ? preferredSetIndex
                        : PickVettedSetIndex(fam, setSeed);

                    if (chosenIdx >= 0 && chosenIdx < fam.lod0Sets.Length)
                    {
                        lu.data.set[0] = (byte)chosenIdx;
                        lu.data.buildingSetID = SGModBuilding.GetID(fam, chosenIdx);
                    }
                }

                var styleSeed = new Vector2Int(Mathf.RoundToInt(groundedOrigin.x), Mathf.RoundToInt(groundedOrigin.z));
                lb.PickStyles(lu, styleSeed);

                // PickStyles randomizes data.set[0] against the game's own family. A detached lot
                // may use a Civis service mapping whose family has fewer lod0Sets than the index
                // PickStyles chose, so restore the vetted index into the exact family that
                // VPIGBuildingRecordBuilder and LotBuilding.InstantiateBlocks will read later.
                if (fam != null && fam.lod0Sets != null && fam.lod0Sets.Length > 0
                    && chosenIdx >= 0 && chosenIdx < fam.lod0Sets.Length
                    && fam.lod0Sets[chosenIdx] != null)
                {
                    lu.data.set[0] = (byte)chosenIdx;
                    lu.data.buildingSetID = SGModBuilding.GetID(fam, chosenIdx);
                }

                lu.data.blockData = lb.BlockDataOf(lu);
                if (lu.data.blockData == null || lu.data.blockData.Length == 0)
                {
                    UnityEngine.Object.Destroy(go);
                    return null;
                }

                // PickFacadeColors indexes the game's wall palette directly. If a palette
                // mismatch still throws, zero every wall slot and retry once before letting
                // the outer catch rate-limit the failure. This keeps the 5-log rate limit intact.
                try
                {
                    ColorManager.PickFacadeColors(lu);
                }
                catch (IndexOutOfRangeException)
                {
                    for (int c = 0; c < lu.data.colors.Length; c++)
                    {
                        lu.data.colors[c].Item1 = 0;
                    }

                    ColorManager.PickFacadeColors(lu);
                }

                VPIGBuildingManager.RegisterLot(lu);
                if (includeGroundApron)
                {
                    VPIGGroundManager.RegisterLot(lu);
                }

                // Detached lots are absent from LotManager.lots, so Raycaster.HoverLot sees a
                // LotUnit whose lineRenderer was never created. Give it the same inert renderer
                // that the native path expects before any mouse hover can reach it.
                if (lu.lineRenderer == null)
                {
                    LineRenderer line = go.AddComponent<LineRenderer>();
                    line.enabled = false;
                    line.positionCount = 0;
                    lu.lineRenderer = line;
                }

                LotBuildingCollision.Build(lu);
                return lu;
            }
            catch (Exception ex)
            {
                LogSpawnFailure(name, ex);
                try { UnityEngine.Object.Destroy(go); } catch { }
                return null;
            }
        }

        public static void UnregisterAndDestroy(LotUnit lu)
        {
            if (lu == null)
            {
                return;
            }

            try { VPIGBuildingManager.UnregisterLot(lu); } catch { }
            try { VPIGGroundManager.UnregisterLot(lu); } catch { }
            try { LotBuildingCollision.Clear(lu); } catch { }
            try
            {
                if (lu.gameObject != null)
                {
                    UnityEngine.Object.Destroy(lu.gameObject);
                }
            }
            catch { }
        }

        private static float SafeGroundHeight(float x, float z)
        {
            try
            {
                return SGModEdit.GroundHeight(new Vector3(x, 0f, z));
            }
            catch
            {
                return 40f;
            }
        }
    }
}
