using System;
using System.Collections.Generic;
using System.Globalization;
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
        public CivisMapMode MapMode { get; }
        public IReadOnlyList<BorderSegment> BorderSegments { get; }
        public IReadOnlyList<SiteMarker> SiteMarkers { get; }
        public IReadOnlyList<PolityLabel> PolityLabels { get; }
        public IReadOnlyList<TileCoord> ClaimableFrontierTiles { get; }

        public TerritoryOverlaySnapshot(
            IReadOnlyList<BorderSegment> borderSegments,
            IReadOnlyList<SiteMarker> siteMarkers,
            IReadOnlyList<PolityLabel> polityLabels,
            CivisMapMode mapMode = CivisMapMode.Political,
            IReadOnlyList<TileCoord> claimableFrontierTiles = null)
        {
            MapMode = mapMode;
            BorderSegments = borderSegments ?? Array.Empty<BorderSegment>();
            SiteMarkers = siteMarkers ?? Array.Empty<SiteMarker>();
            PolityLabels = polityLabels ?? Array.Empty<PolityLabel>();
            ClaimableFrontierTiles = claimableFrontierTiles ?? Array.Empty<TileCoord>();
        }
    }

    /// <summary>
    /// Pure host-neutral geometry builder emitting compact outer-border segments,
    /// site markers, polity centroid labels, and 1-line cursor tile descriptions
    /// across Paradox map modes (Political, DiplomaticStance, BorderFrictionAndClaims, Off).
    /// Zero Unity dependencies.
    /// </summary>
    public static class TerritoryOverlayBuilder
    {
        private const string PlayerBlueHex = "#2563EB";
        private const string AllianceGreenHex = "#16A34A";
        private const string TreatyGreenHex = "#22C55E";
        private const string NeutralCyanHex = "#38BDF8";
        private const string DeescalatingLimeHex = "#A3E635";
        private const string StrainedAmberHex = "#F59E0B";
        private const string EscalatingOrangeHex = "#F97316";
        private const string ConflictRedHex = "#EF4444";
        private const string ContestedYellowHex = "#FACC15";
        private const string UnclaimedSlateHex = "#94A3B8";

        public static TerritoryOverlaySnapshot Build(
            CivisWorldState world,
            TileGrid grid,
            uint playerPolityId = LivingWorldController.PlayerPolityId,
            float borderInsetMeters = 0f)
        {
            return Build(world, grid, CivisMapMode.Political, playerPolityId, borderInsetMeters, settlementStates: null);
        }

        public static TerritoryOverlaySnapshot Build(
            CivisWorldState world,
            TileGrid grid,
            CivisMapMode mapMode,
            uint playerPolityId = LivingWorldController.PlayerPolityId,
            float borderInsetMeters = 0f,
            IReadOnlyDictionary<uint, PolitySettlementState> settlementStates = null)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (grid == null)
            {
                throw new ArgumentNullException(nameof(grid));
            }

            if (mapMode == CivisMapMode.Off)
            {
                return new TerritoryOverlaySnapshot(
                    Array.Empty<BorderSegment>(),
                    Array.Empty<SiteMarker>(),
                    Array.Empty<PolityLabel>(),
                    CivisMapMode.Off,
                    Array.Empty<TileCoord>());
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
            var claimableSet = new HashSet<TileCoord>();
            var claimableList = new List<TileCoord>();

            // 2. Emit outer border segments (zero interior clutter) and polity centroid labels
            foreach (PolityState polity in world.Polities.Values)
            {
                bool isPlayer = polity.PolityId == playerPolityId;
                DiplomaticState relation = ResolveRelationToPlayer(world, polity, playerPolityId, out DiplomaticRelationState relRecord);
                string polityColorHex = ResolvePolityColorHex(polity, mapMode, isPlayer, relation, relRecord);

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
                    EmitEdgeIfOuter(
                        world, grid, tileOwner, borders, claimableSet, claimableList,
                        polity.PolityId, isPlayer, mapMode, polityColorHex,
                        tile.X - 1, tile.Y,
                        xMin + inset, zMin + inset, xMin + inset, zMax - inset);

                    // East edge (tx + 1, ty)
                    EmitEdgeIfOuter(
                        world, grid, tileOwner, borders, claimableSet, claimableList,
                        polity.PolityId, isPlayer, mapMode, polityColorHex,
                        tile.X + 1, tile.Y,
                        xMax - inset, zMin + inset, xMax - inset, zMax - inset);

                    // South edge (tx, ty - 1)
                    EmitEdgeIfOuter(
                        world, grid, tileOwner, borders, claimableSet, claimableList,
                        polity.PolityId, isPlayer, mapMode, polityColorHex,
                        tile.X, tile.Y - 1,
                        xMin + inset, zMin + inset, xMax - inset, zMin + inset);

                    // North edge (tx, ty + 1)
                    EmitEdgeIfOuter(
                        world, grid, tileOwner, borders, claimableSet, claimableList,
                        polity.PolityId, isPlayer, mapMode, polityColorHex,
                        tile.X, tile.Y + 1,
                        xMin + inset, zMax - inset, xMax - inset, zMax - inset);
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

                siteCounts.TryGetValue(polity.PolityId, out int ownedSiteCount);
                labels.Add(new PolityLabel(
                    polity.PolityId,
                    centroidX,
                    centroidZ,
                    polity.Name,
                    tileCount,
                    ownedSiteCount,
                    relation,
                    polityColorHex,
                    isPlayer));
            }

            // 3. Emit physical site markers
            var markers = new List<SiteMarker>(world.Sites.Count);
            foreach (BaseSiteState site in world.Sites.Values)
            {
                string colorHex = "#2B6CB0";
                if (world.Polities.TryGetValue(site.OwnerPolityId, out PolityState owner))
                {
                    bool isPlayer = owner.PolityId == playerPolityId;
                    DiplomaticState rel = ResolveRelationToPlayer(world, owner, playerPolityId, out DiplomaticRelationState relRec);
                    colorHex = ResolvePolityColorHex(owner, mapMode, isPlayer, rel, relRec);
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

            return new TerritoryOverlaySnapshot(borders, markers, labels, mapMode, claimableList);
        }

        /// <summary>
        /// Returns a concise 1-line Paradox-style hover badge describing the tile at (worldX, worldZ).
        /// </summary>
        public static string DescribeTileAt(
            CivisWorldState world,
            TileGrid grid,
            float worldX,
            float worldZ,
            uint playerPolityId = LivingWorldController.PlayerPolityId,
            IReadOnlyDictionary<uint, PolitySettlementState> settlementStates = null)
        {
            if (world == null || grid == null)
            {
                return string.Empty;
            }

            float half = grid.WorldSizeMeters * 0.5f;
            if (worldX < -half || worldX > half || worldZ < -half || worldZ > half)
            {
                return "Out of Map Bounds";
            }

            TileCoord tile = grid.WorldToTile(new Vec3(worldX, 0f, worldZ));
            string tileTag = "Tile (" + tile.X.ToString(CultureInfo.InvariantCulture) + "," + tile.Y.ToString(CultureInfo.InvariantCulture) + ")";

            uint ownerId = TerritoryBuildPolicy.FindTileOwner(world, tile);
            if (ownerId == LivingWorldController.NeutralOwnerId)
            {
                long claimCost = TerritoryBuildPolicy.ComputeTileClaimCost(world, playerPolityId);
                string costStr = "$" + claimCost.ToString("N0", CultureInfo.InvariantCulture);
                bool adjacentToPlayer = world.Polities.TryGetValue(playerPolityId, out PolityState playerPolity)
                    && TerritoryBuildPolicy.IsAdjacentToPolity(playerPolity, tile);
                return adjacentToPlayer
                    ? ("Unclaimed Frontier · Claim: " + costStr + " · " + tileTag)
                    : ("Unclaimed Frontier · Claim: " + costStr + " (Distant) · " + tileTag);
            }

            if (!world.Polities.TryGetValue(ownerId, out PolityState owner))
            {
                return "Polity #" + ownerId.ToString(CultureInfo.InvariantCulture) + " · " + tileTag;
            }

            bool isPlayer = owner.PolityId == playerPolityId;
            string stanceTag;
            if (isPlayer)
            {
                stanceTag = "Your Territory";
            }
            else if (owner.Type == PolityType.Raider)
            {
                stanceTag = "Raider";
            }
            else
            {
                DiplomaticState rel = ResolveRelationToPlayer(world, owner, playerPolityId, out _);
                stanceTag = FormatRelationTag(rel);
            }

            string sitePart = string.Empty;
            foreach (BaseSiteState site in world.Sites.Values)
            {
                if (site.Tile.Equals(tile))
                {
                    sitePart = " · " + FormatSiteShort(site.Type);
                    break;
                }
            }

            if (string.IsNullOrEmpty(sitePart)
                && settlementStates != null
                && settlementStates.TryGetValue(owner.PolityId, out PolitySettlementState st)
                && st.DevelopmentStage > 0)
            {
                sitePart = " · Tier " + st.DevelopmentStage.ToString(CultureInfo.InvariantCulture);
            }
            else if (!string.IsNullOrEmpty(sitePart)
                && settlementStates != null
                && settlementStates.TryGetValue(owner.PolityId, out PolitySettlementState st2)
                && st2.DevelopmentStage > 0)
            {
                sitePart += " Tier " + st2.DevelopmentStage.ToString(CultureInfo.InvariantCulture);
            }

            return owner.Name + " [" + stanceTag + "]" + sitePart + " · " + tileTag;
        }

        private static void EmitEdgeIfOuter(
            CivisWorldState world,
            TileGrid grid,
            Dictionary<TileCoord, uint> tileOwner,
            List<BorderSegment> borders,
            HashSet<TileCoord> claimableSet,
            List<TileCoord> claimableList,
            uint polityId,
            bool isPlayer,
            CivisMapMode mapMode,
            string polityColorHex,
            int neighborX,
            int neighborY,
            float x1,
            float z1,
            float x2,
            float z2)
        {
            var neighborTile = new TileCoord(neighborX, neighborY);
            tileOwner.TryGetValue(neighborTile, out uint neighborOwner);
            if (neighborOwner == polityId)
            {
                return;
            }

            string segColor = polityColorHex;
            if (mapMode == CivisMapMode.BorderFrictionAndClaims)
            {
                if (neighborOwner == LivingWorldController.NeutralOwnerId)
                {
                    segColor = isPlayer ? NeutralCyanHex : UnclaimedSlateHex;
                    if (isPlayer
                        && neighborX >= 0 && neighborY >= 0
                        && neighborX < grid.GridDimension && neighborY < grid.GridDimension
                        && claimableSet.Add(neighborTile))
                    {
                        claimableList.Add(neighborTile);
                    }
                }
                else
                {
                    var pair = new PolityPair(polityId, neighborOwner);
                    if (world.Relations.TryGetValue(pair, out DiplomaticRelationState rel))
                    {
                        if (rel.State == DiplomaticState.ActiveConflict || rel.BorderTensionMilli >= 600)
                        {
                            segColor = ConflictRedHex;
                        }
                        else if (rel.BorderTensionMilli >= 200 || rel.State == DiplomaticState.Strained || rel.State == DiplomaticState.Escalating)
                        {
                            segColor = StrainedAmberHex;
                        }
                        else
                        {
                            segColor = ContestedYellowHex;
                        }
                    }
                    else
                    {
                        segColor = ContestedYellowHex;
                    }
                }
            }

            borders.Add(new BorderSegment(x1, z1, x2, z2, polityId, segColor));
        }

        private static DiplomaticState ResolveRelationToPlayer(
            CivisWorldState world,
            PolityState polity,
            uint playerPolityId,
            out DiplomaticRelationState relRecord)
        {
            relRecord = null;
            if (polity.PolityId == playerPolityId)
            {
                return DiplomaticState.Cooperative;
            }

            if (world.Polities.ContainsKey(playerPolityId))
            {
                var pair = new PolityPair(playerPolityId, polity.PolityId);
                if (world.Relations.TryGetValue(pair, out relRecord))
                {
                    return relRecord.State;
                }
            }

            return polity.Type == PolityType.Raider
                ? DiplomaticState.ActiveConflict
                : DiplomaticState.Cooperative;
        }

        private static string ResolvePolityColorHex(
            PolityState polity,
            CivisMapMode mapMode,
            bool isPlayer,
            DiplomaticState relation,
            DiplomaticRelationState relRecord)
        {
            if (mapMode == CivisMapMode.Political)
            {
                return string.IsNullOrWhiteSpace(polity.ColorHex) ? "#2B6CB0" : polity.ColorHex;
            }

            if (mapMode == CivisMapMode.DiplomaticStance)
            {
                if (isPlayer)
                {
                    return PlayerBlueHex;
                }

                if (polity.Type == PolityType.Raider)
                {
                    return ConflictRedHex;
                }

                switch (relation)
                {
                    case DiplomaticState.Alliance: return AllianceGreenHex;
                    case DiplomaticState.Deescalating: return DeescalatingLimeHex;
                    case DiplomaticState.Strained: return StrainedAmberHex;
                    case DiplomaticState.Escalating: return EscalatingOrangeHex;
                    case DiplomaticState.ActiveConflict: return ConflictRedHex;
                    default:
                        if (relRecord != null && HasFriendlyTreaty(relRecord))
                        {
                            return TreatyGreenHex;
                        }

                        return NeutralCyanHex;
                }
            }

            // BorderFrictionAndClaims default polity color for markers/labels
            if (isPlayer)
            {
                return PlayerBlueHex;
            }

            return relation == DiplomaticState.ActiveConflict || polity.Type == PolityType.Raider
                ? ConflictRedHex
                : UnclaimedSlateHex;
        }

        private static bool HasFriendlyTreaty(DiplomaticRelationState rel)
        {
            for (int i = 0; i < rel.Treaties.Count; i++)
            {
                TreatyRecord t = rel.Treaties[i];
                if (t.Status == TreatyStatus.Active
                    && (t.Type == TreatyType.Trade || t.Type == TreatyType.NonAggression || t.Type == TreatyType.OpenBorders || t.Type == TreatyType.Alliance))
                {
                    return true;
                }
            }

            return false;
        }

        private static Vec3 ResolveSiteWorldPos(BaseSiteState site, TileGrid grid)
        {
            if (site.WorldPosition.X != 0f || site.WorldPosition.Z != 0f)
            {
                return site.WorldPosition;
            }

            return grid.TileToWorldCenter(site.Tile);
        }

        private static string FormatRelationTag(DiplomaticState state)
        {
            switch (state)
            {
                case DiplomaticState.Cooperative: return "Neutral";
                case DiplomaticState.Alliance: return "Allied";
                case DiplomaticState.Strained: return "Strained";
                case DiplomaticState.Escalating: return "Escalating";
                case DiplomaticState.ActiveConflict: return "At War";
                case DiplomaticState.Deescalating: return "Cooling";
                default: return state.ToString();
            }
        }

        private static string FormatSiteShort(SiteType type)
        {
            switch (type)
            {
                case SiteType.MainHQ: return "HQ";
                case SiteType.FOB: return "FOB";
                case SiteType.SupplyDepot: return "Depot";
                case SiteType.Airfield: return "Airfield";
                case SiteType.NavalBase: return "Naval Base";
                case SiteType.RaiderCamp: return "Raider Camp";
                case SiteType.Fort: return "Fort";
                case SiteType.Port: return "Port";
                default: return type.ToString();
            }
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
