using System;
using System.Collections.Generic;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Host-neutral world-space outer territory border segment (X1, Z1) -> (X2, Z2).
    /// Emitted only where an adjacent cardinal tile belongs to a different owner (or neutral).
    /// </summary>
    public readonly struct BorderSegment
    {
        public readonly float X1;
        public readonly float Z1;
        public readonly float X2;
        public readonly float Z2;
        public readonly uint PolityId;
        public readonly string ColorHex;

        public BorderSegment(float x1, float z1, float x2, float z2, uint polityId, string colorHex)
        {
            X1 = x1;
            Z1 = z1;
            X2 = x2;
            Z2 = z2;
            PolityId = polityId;
            ColorHex = colorHex ?? "#2B6CB0";
        }
    }

    /// <summary>
    /// Host-neutral site marker primitive (HQ, FOB, SupplyDepot, Airfield, NavalBase, RaiderCamp, etc.).
    /// </summary>
    public readonly struct SiteMarker
    {
        public readonly uint SiteId;
        public readonly uint PolityId;
        public readonly SiteType SiteType;
        public readonly float X;
        public readonly float Z;
        public readonly string Label;
        public readonly string ColorHex;

        public SiteMarker(
            uint siteId,
            uint polityId,
            SiteType siteType,
            float x,
            float z,
            string label,
            string colorHex)
        {
            SiteId = siteId;
            PolityId = polityId;
            SiteType = siteType;
            X = x;
            Z = z;
            Label = label ?? string.Empty;
            ColorHex = colorHex ?? "#2B6CB0";
        }
    }

    /// <summary>
    /// Host-neutral polity centroid label primitive carrying tile count and relation to Player.
    /// </summary>
    public readonly struct PolityLabel
    {
        public readonly uint PolityId;
        public readonly float X;
        public readonly float Z;
        public readonly string Name;
        public readonly int TileCount;
        public readonly int SiteCount;
        public readonly DiplomaticState RelationToPlayer;
        public readonly string ColorHex;
        public readonly bool IsPlayer;

        public PolityLabel(
            uint polityId,
            float x,
            float z,
            string name,
            int tileCount,
            int siteCount,
            DiplomaticState relationToPlayer,
            string colorHex,
            bool isPlayer)
        {
            PolityId = polityId;
            X = x;
            Z = z;
            Name = name ?? string.Empty;
            TileCount = tileCount;
            SiteCount = siteCount;
            RelationToPlayer = relationToPlayer;
            ColorHex = colorHex ?? "#2B6CB0";
            IsPlayer = isPlayer;
        }
    }

    public sealed class TerritoryOverlaySnapshot
    {
        public IReadOnlyList<BorderSegment> BorderSegments { get; }
        public IReadOnlyList<SiteMarker> SiteMarkers { get; }
        public IReadOnlyList<PolityLabel> PolityLabels { get; }

        public TerritoryOverlaySnapshot(
            IReadOnlyList<BorderSegment> borderSegments,
            IReadOnlyList<SiteMarker> siteMarkers,
            IReadOnlyList<PolityLabel> polityLabels)
        {
            BorderSegments = borderSegments ?? Array.Empty<BorderSegment>();
            SiteMarkers = siteMarkers ?? Array.Empty<SiteMarker>();
            PolityLabels = polityLabels ?? Array.Empty<PolityLabel>();
        }
    }

    /// <summary>
    /// Pure host-neutral geometry builder emitting compact outer-border segments,
    /// site markers, and polity centroid labels from CivisWorldState + TileGrid.
    /// Zero Unity dependencies.
    /// </summary>
    public static class TerritoryOverlayBuilder
    {
        public static TerritoryOverlaySnapshot Build(
            CivisWorldState world,
            TileGrid grid,
            uint playerPolityId = LivingWorldController.PlayerPolityId,
            float borderInsetMeters = 0f)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (grid == null)
            {
                throw new ArgumentNullException(nameof(grid));
            }

            float half = grid.WorldSizeMeters * 0.5f;
            float tileSize = grid.TileSizeMeters;
            float inset = borderInsetMeters > 0f && borderInsetMeters < tileSize * 0.25f
                ? borderInsetMeters
                : 0f;

            // 1. Build fast tile -> owner lookup and site counts per polity
            var tileOwner = new Dictionary<TileCoord, uint>();
            foreach (PolityState p in world.Polities.Values)
            {
                foreach (TileCoord tile in p.OwnedTiles)
                {
                    tileOwner[tile] = p.PolityId;
                }
            }

            var siteCounts = new Dictionary<uint, int>();
            foreach (BaseSiteState site in world.Sites.Values)
            {
                siteCounts.TryGetValue(site.OwnerPolityId, out int current);
                siteCounts[site.OwnerPolityId] = current + 1;
            }

            var borders = new List<BorderSegment>();
            var labels = new List<PolityLabel>(world.Polities.Count);

            // 2. Emit outer border segments (zero interior clutter) and polity centroid labels
            foreach (PolityState polity in world.Polities.Values)
            {
                string colorHex = string.IsNullOrWhiteSpace(polity.ColorHex) ? "#2B6CB0" : polity.ColorHex;
                double sumX = 0d;
                double sumZ = 0d;
                int tileCount = 0;

                foreach (TileCoord tile in polity.OwnedTiles)
                {
                    float xMin = -half + tile.X * tileSize;
                    float xMax = xMin + tileSize;
                    float zMin = -half + tile.Y * tileSize;
                    float zMax = zMin + tileSize;

                    sumX += (xMin + xMax) * 0.5d;
                    sumZ += (zMin + zMax) * 0.5d;
                    tileCount++;

                    // West edge (tx - 1, ty)
                    if (!IsOwnedBy(tileOwner, tile.X - 1, tile.Y, polity.PolityId))
                    {
                        borders.Add(new BorderSegment(
                            xMin + inset, zMin + inset,
                            xMin + inset, zMax - inset,
                            polity.PolityId, colorHex));
                    }

                    // East edge (tx + 1, ty)
                    if (!IsOwnedBy(tileOwner, tile.X + 1, tile.Y, polity.PolityId))
                    {
                        borders.Add(new BorderSegment(
                            xMax - inset, zMin + inset,
                            xMax - inset, zMax - inset,
                            polity.PolityId, colorHex));
                    }

                    // South edge (tx, ty - 1)
                    if (!IsOwnedBy(tileOwner, tile.X, tile.Y - 1, polity.PolityId))
                    {
                        borders.Add(new BorderSegment(
                            xMin + inset, zMin + inset,
                            xMax - inset, zMin + inset,
                            polity.PolityId, colorHex));
                    }

                    // North edge (tx, ty + 1)
                    if (!IsOwnedBy(tileOwner, tile.X, tile.Y + 1, polity.PolityId))
                    {
                        borders.Add(new BorderSegment(
                            xMin + inset, zMax - inset,
                            xMax - inset, zMax - inset,
                            polity.PolityId, colorHex));
                    }
                }

                float centroidX = 0f;
                float centroidZ = 0f;
                if (tileCount > 0)
                {
                    centroidX = (float)(sumX / tileCount);
                    centroidZ = (float)(sumZ / tileCount);
                }
                else if (world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
                {
                    Vec3 pos = ResolveSiteWorldPos(hq, grid);
                    centroidX = pos.X;
                    centroidZ = pos.Z;
                }

                bool isPlayer = polity.PolityId == playerPolityId;
                DiplomaticState relation = DiplomaticState.Cooperative;
                if (!isPlayer && world.Polities.ContainsKey(playerPolityId))
                {
                    var pair = new PolityPair(playerPolityId, polity.PolityId);
                    if (world.Relations.TryGetValue(pair, out DiplomaticRelationState rel))
                    {
                        relation = rel.State;
                    }
                    else if (polity.Type == PolityType.Raider)
                    {
                        relation = DiplomaticState.ActiveConflict;
                    }
                }

                siteCounts.TryGetValue(polity.PolityId, out int ownedSiteCount);
                labels.Add(new PolityLabel(
                    polity.PolityId,
                    centroidX,
                    centroidZ,
                    polity.Name,
                    tileCount,
                    ownedSiteCount,
                    relation,
                    colorHex,
                    isPlayer));
            }

            // 3. Emit physical site markers
            var markers = new List<SiteMarker>(world.Sites.Count);
            foreach (BaseSiteState site in world.Sites.Values)
            {
                string colorHex = "#2B6CB0";
                if (world.Polities.TryGetValue(site.OwnerPolityId, out PolityState owner)
                    && !string.IsNullOrWhiteSpace(owner.ColorHex))
                {
                    colorHex = owner.ColorHex;
                }

                Vec3 worldPos = ResolveSiteWorldPos(site, grid);
                string tag = FormatSiteTag(site.Type);
                string label = string.IsNullOrWhiteSpace(site.Name) ? tag : (tag + " " + site.Name);

                markers.Add(new SiteMarker(
                    site.SiteId,
                    site.OwnerPolityId,
                    site.Type,
                    worldPos.X,
                    worldPos.Z,
                    label,
                    colorHex));
            }

            return new TerritoryOverlaySnapshot(borders, markers, labels);
        }

        private static bool IsOwnedBy(Dictionary<TileCoord, uint> tileOwner, int tx, int ty, uint polityId)
        {
            return tileOwner.TryGetValue(new TileCoord(tx, ty), out uint owner) && owner == polityId;
        }

        private static Vec3 ResolveSiteWorldPos(BaseSiteState site, TileGrid grid)
        {
            if (site.WorldPosition.X != 0f || site.WorldPosition.Z != 0f)
            {
                return site.WorldPosition;
            }

            return grid.TileToWorldCenter(site.Tile);
        }

        private static string FormatSiteTag(SiteType type)
        {
            switch (type)
            {
                case SiteType.MainHQ: return "[HQ]";
                case SiteType.FOB: return "[FOB]";
                case SiteType.SupplyDepot: return "[DEPOT]";
                case SiteType.Airfield: return "[AIR]";
                case SiteType.NavalBase: return "[NAVAL]";
                case SiteType.RaiderCamp: return "[RAIDER]";
                case SiteType.Fort: return "[FORT]";
                case SiteType.Port: return "[PORT]";
                default: return "[SITE]";
            }
        }
    }
}
