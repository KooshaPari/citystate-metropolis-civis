using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Host-neutral representation of a single Unity Terrain tile's world-space AABB.
    /// </summary>
    public readonly struct TerrainTileRect
    {
        public readonly float PosX;
        public readonly float PosZ;
        public readonly float SizeX;
        public readonly float SizeY;
        public readonly float SizeZ;

        public TerrainTileRect(float posX, float posZ, float sizeX, float sizeY, float sizeZ)
        {
            PosX = posX;
            PosZ = posZ;
            SizeX = sizeX;
            SizeY = sizeY;
            SizeZ = sizeZ;
        }
    }

    /// <summary>
    /// Immutable snapshot of live Citystate Metropolis map bounds.
    /// Supports vanilla 8.192 km (16x16) and extended Meridian maps (e.g. 27.648 km / 54x54)
    /// uniformly without hardcoding 8192m or 16x16 limits.
    /// </summary>
    public sealed class MapBoundsSnapshot
    {
        public const float DefaultTileSizeMeters = 512f;
        public const float VanillaWorldSizeMeters = 8192f;
        public const float DefaultMaxHeightMeters = 1500f;

        public float MinX { get; }
        public float MaxX { get; }
        public float MinZ { get; }
        public float MaxZ { get; }
        public float WidthMeters => MaxX - MinX;
        public float DepthMeters => MaxZ - MinZ;
        public float WorldSizeMeters { get; }
        public float MaxHeightMeters { get; }
        public int TileCount { get; }
        public int TerrainsPerRow { get; }
        public float TileSizeMeters { get; }
        public bool IsExtendedMap { get; }
        public string Source { get; }

        public MapBoundsSnapshot(
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            float maxHeightMeters,
            int tileCount,
            int terrainsPerRow,
            float tileSizeMeters,
            string source)
        {
            if (float.IsNaN(minX) || float.IsInfinity(minX) || float.IsNaN(maxX) || float.IsInfinity(maxX))
            {
                throw new ArgumentException("X bounds must be finite.");
            }

            if (float.IsNaN(minZ) || float.IsInfinity(minZ) || float.IsNaN(maxZ) || float.IsInfinity(maxZ))
            {
                throw new ArgumentException("Z bounds must be finite.");
            }

            if (maxX <= minX)
            {
                throw new ArgumentOutOfRangeException(nameof(maxX), "MaxX must exceed MinX.");
            }

            if (maxZ <= minZ)
            {
                throw new ArgumentOutOfRangeException(nameof(maxZ), "MaxZ must exceed MinZ.");
            }

            MinX = minX;
            MaxX = maxX;
            MinZ = minZ;
            MaxZ = maxZ;
            WorldSizeMeters = Math.Max(maxX - minX, maxZ - minZ);
            MaxHeightMeters = maxHeightMeters > 0f && !float.IsNaN(maxHeightMeters) && !float.IsInfinity(maxHeightMeters)
                ? maxHeightMeters
                : DefaultMaxHeightMeters;
            TileSizeMeters = tileSizeMeters > 0f && !float.IsNaN(tileSizeMeters) && !float.IsInfinity(tileSizeMeters)
                ? tileSizeMeters
                : DefaultTileSizeMeters;
            TerrainsPerRow = terrainsPerRow > 0
                ? terrainsPerRow
                : Math.Max(1, (int)Math.Round(WorldSizeMeters / TileSizeMeters));
            TileCount = tileCount > 0 ? tileCount : TerrainsPerRow * TerrainsPerRow;
            IsExtendedMap = WorldSizeMeters > VanillaWorldSizeMeters + 0.5f;
            Source = string.IsNullOrWhiteSpace(source) ? "unknown" : source;
        }

        /// <summary>
        /// Unions live Terrain tile AABBs (primary path matching TerrainManager._.terrainArray).
        /// Falls back to <see cref="FromWorldSize"/> if no valid tiles are present.
        /// </summary>
        public static MapBoundsSnapshot FromTerrainTiles(
            IEnumerable<TerrainTileRect> tiles,
            int terrainsPerRowHint = 0,
            float fallbackWorldSizeMeters = 0f,
            float fallbackHalfWorldMeters = 0f)
        {
            if (tiles != null)
            {
                float minX = float.PositiveInfinity;
                float maxX = float.NegativeInfinity;
                float minZ = float.PositiveInfinity;
                float maxZ = float.NegativeInfinity;
                float maxY = 0f;
                float tileSize = DefaultTileSizeMeters;
                int count = 0;

                foreach (TerrainTileRect t in tiles)
                {
                    if (t.SizeX <= 0f || t.SizeZ <= 0f)
                    {
                        continue;
                    }

                    if (t.PosX < minX) minX = t.PosX;
                    if (t.PosZ < minZ) minZ = t.PosZ;
                    if (t.PosX + t.SizeX > maxX) maxX = t.PosX + t.SizeX;
                    if (t.PosZ + t.SizeZ > maxZ) maxZ = t.PosZ + t.SizeZ;
                    if (t.SizeY > maxY) maxY = t.SizeY;
                    tileSize = t.SizeX;
                    count++;
                }

                if (count > 0)
                {
                    int perRow = terrainsPerRowHint > 0
                        ? terrainsPerRowHint
                        : Math.Max(1, (int)Math.Round(Math.Sqrt(count)));
                    return new MapBoundsSnapshot(
                        minX,
                        maxX,
                        minZ,
                        maxZ,
                        maxY > 0f ? maxY : DefaultMaxHeightMeters,
                        count,
                        perRow,
                        tileSize,
                        "TerrainManager.terrainArray");
                }
            }

            return FromWorldSize(
                fallbackWorldSizeMeters,
                fallbackHalfWorldMeters,
                terrainsPerRowHint,
                DefaultTileSizeMeters,
                DefaultMaxHeightMeters,
                fallbackWorldSizeMeters > 0f ? "SG.WORLD_SIZE" : "VanillaFallback");
        }

        /// <summary>
        /// Fallback constructor driven by mutable SG.WORLD_SIZE / SG.HALFWORLD globals.
        /// </summary>
        public static MapBoundsSnapshot FromWorldSize(
            float worldSizeMeters,
            float halfWorldMeters = 0f,
            int terrainsPerRow = 0,
            float tileSizeMeters = DefaultTileSizeMeters,
            float maxHeightMeters = DefaultMaxHeightMeters,
            string source = "SG.WORLD_SIZE")
        {
            float tileSize = tileSizeMeters > 0f ? tileSizeMeters : DefaultTileSizeMeters;
            float resolvedWorldSize = worldSizeMeters > 0f
                ? worldSizeMeters
                : (terrainsPerRow > 0 ? terrainsPerRow * tileSize : VanillaWorldSizeMeters);
            float half = halfWorldMeters > 0f ? halfWorldMeters : resolvedWorldSize * 0.5f;
            int resolvedPerRow = terrainsPerRow > 0
                ? terrainsPerRow
                : Math.Max(1, (int)Math.Round(resolvedWorldSize / tileSize));

            return new MapBoundsSnapshot(
                -half,
                half,
                -half,
                half,
                maxHeightMeters,
                resolvedPerRow * resolvedPerRow,
                resolvedPerRow,
                tileSize,
                source);
        }

        public static MapBoundsSnapshot VanillaFallback()
        {
            return FromWorldSize(
                VanillaWorldSizeMeters,
                VanillaWorldSizeMeters * 0.5f,
                16,
                DefaultTileSizeMeters,
                DefaultMaxHeightMeters,
                "VanillaFallback");
        }

        /// <summary>
        /// Derives a Wsii.Civis.Core TileGrid sized dynamically to this map snapshot.
        /// Default target tile size matches Citystate Metropolis's 512m terrain tiles
        /// (16x16 for 8.192 km vanilla, 54x54 for 27.648 km Meridian).
        /// </summary>
        public TileGrid CreateTileGrid(float targetTileMeters = 0f)
        {
            float desiredTileSize = targetTileMeters > 0f ? targetTileMeters : TileSizeMeters;
            int dimension = desiredTileSize > 0f
                ? Math.Max(1, (int)Math.Round(WorldSizeMeters / desiredTileSize))
                : Math.Max(1, TerrainsPerRow);
            return new TileGrid(WorldSizeMeters, dimension);
        }

        public bool Contains(float x, float z)
        {
            return x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
        }

        public string FormatSummary()
        {
            float km = WorldSizeMeters / 1000f;
            string kind = IsExtendedMap ? "Extended/Meridian" : "Vanilla";
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:0.000} km ({1}x{1}, {2} tiles, {3}, X=[{4:0},{5:0}], Z=[{6:0},{7:0}], src={8})",
                km,
                TerrainsPerRow,
                TileCount,
                kind,
                MinX,
                MaxX,
                MinZ,
                MaxZ,
                Source);
        }
    }
}
