using System;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Enforcement policy governing where the player may build roads, lots, props, and fences.
    /// </summary>
    public enum TerritoryEnforcementMode
    {
        StrictBlock = 0,
        WarnAndFriction = 1,
        GodBypass = 2
    }

    /// <summary>
    /// Host-neutral evaluation result for a world-space construction attempt.
    /// </summary>
    public readonly struct BuildPermissionResult
    {
        public readonly bool Allowed;
        public readonly string ReasonCode;
        public readonly uint OwnerPolityId;
        public readonly string OwnerName;
        public readonly TileCoord Tile;
        public readonly string UserMessage;
        public readonly bool TriggersFriction;

        public BuildPermissionResult(
            bool allowed,
            string reasonCode,
            uint ownerPolityId,
            string ownerName,
            TileCoord tile,
            string userMessage,
            bool triggersFriction = false)
        {
            Allowed = allowed;
            ReasonCode = reasonCode ?? string.Empty;
            OwnerPolityId = ownerPolityId;
            OwnerName = ownerName ?? string.Empty;
            Tile = tile;
            UserMessage = userMessage ?? string.Empty;
            TriggersFriction = triggersFriction;
        }
    }

    /// <summary>
    /// Pure host-neutral territory build permission & tile claim cost policy.
    /// Zero Unity references; integer minor units only.
    /// </summary>
    public static class TerritoryBuildPolicy
    {
        /// <summary>
        /// Integer minor cost to claim one adjacent dry unclaimed frontier tile ($25,000).
        /// </summary>
        public const long DefaultTileClaimCostMinor = 25000L;

        public static long ComputeTileClaimCost(CivisWorldState world, uint polityId)
        {
            // Keep cost deterministic and pure integer so UI badges, Player Budget, and AI CivisLedger match exactly.
            return DefaultTileClaimCostMinor;
        }

        public static uint FindTileOwner(CivisWorldState world, TileCoord tile)
        {
            if (world == null)
            {
                return LivingWorldController.NeutralOwnerId;
            }

            foreach (PolityState polity in world.Polities.Values)
            {
                if (polity.OwnedTiles.Contains(tile))
                {
                    return polity.PolityId;
                }
            }

            return LivingWorldController.NeutralOwnerId;
        }

        public static bool IsAdjacentToPolity(PolityState polity, TileCoord tile)
        {
            if (polity == null)
            {
                return false;
            }

            if (polity.OwnedTiles.Count == 0)
            {
                return true;
            }

            foreach (TileCoord owned in polity.OwnedTiles)
            {
                if (TileGrid.AreAdjacent(owned, tile))
                {
                    return true;
                }
            }

            return false;
        }

        public static BuildPermissionResult EvaluateBuildPermission(
            CivisWorldState world,
            TileGrid grid,
            uint actorPolityId,
            float worldX,
            float worldZ,
            TerritoryEnforcementMode mode)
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
            if (worldX < -half || worldX > half || worldZ < -half || worldZ > half)
            {
                TileCoord clamped = grid.WorldToTile(new Vec3(worldX, 0f, worldZ));
                if (mode == TerritoryEnforcementMode.GodBypass)
                {
                    return new BuildPermissionResult(
                        allowed: true,
                        reasonCode: "god_bypass",
                        ownerPolityId: LivingWorldController.NeutralOwnerId,
                        ownerName: "Out of Bounds",
                        tile: clamped,
                        userMessage: string.Empty);
                }

                return new BuildPermissionResult(
                    allowed: false,
                    reasonCode: "out_of_bounds",
                    ownerPolityId: LivingWorldController.NeutralOwnerId,
                    ownerName: "Out of Bounds",
                    tile: clamped,
                    userMessage: "Outside map bounds.");
            }

            TileCoord tile = grid.WorldToTile(new Vec3(worldX, 0f, worldZ));
            uint ownerId = FindTileOwner(world, tile);
            string ownerName = ownerId == LivingWorldController.NeutralOwnerId
                ? "Unclaimed Frontier"
                : (world.Polities.TryGetValue(ownerId, out PolityState ownerPolity)
                    ? ownerPolity.Name
                    : ("Polity #" + ownerId.ToString(CultureInfo.InvariantCulture)));

            if (ownerId == actorPolityId)
            {
                return new BuildPermissionResult(
                    allowed: true,
                    reasonCode: "owned",
                    ownerPolityId: ownerId,
                    ownerName: ownerName,
                    tile: tile,
                    userMessage: string.Empty);
            }

            if (mode == TerritoryEnforcementMode.GodBypass)
            {
                return new BuildPermissionResult(
                    allowed: true,
                    reasonCode: "god_bypass",
                    ownerPolityId: ownerId,
                    ownerName: ownerName,
                    tile: tile,
                    userMessage: string.Empty);
            }

            string tileTag = "(" + tile.X.ToString(CultureInfo.InvariantCulture) + "," + tile.Y.ToString(CultureInfo.InvariantCulture) + ")";
            long claimCost = ComputeTileClaimCost(world, actorPolityId);
            string formattedCost = "$" + claimCost.ToString("N0", CultureInfo.InvariantCulture);

            if (ownerId == LivingWorldController.NeutralOwnerId)
            {
                if (mode == TerritoryEnforcementMode.WarnAndFriction)
                {
                    return new BuildPermissionResult(
                        allowed: true,
                        reasonCode: "warn_friction_unclaimed",
                        ownerPolityId: ownerId,
                        ownerName: ownerName,
                        tile: tile,
                        userMessage: "Frontier build on unclaimed tile " + tileTag + " — claim for " + formattedCost + " to secure borders.",
                        triggersFriction: true);
                }

                return new BuildPermissionResult(
                    allowed: false,
                    reasonCode: "unclaimed_frontier",
                    ownerPolityId: ownerId,
                    ownerName: ownerName,
                    tile: tile,
                    userMessage: "Outside your territory! Claim adjacent frontier tile " + tileTag + " (" + formattedCost + ") first.");
            }

            if (mode == TerritoryEnforcementMode.WarnAndFriction)
            {
                return new BuildPermissionResult(
                    allowed: true,
                    reasonCode: "warn_friction_foreign",
                    ownerPolityId: ownerId,
                    ownerName: ownerName,
                    tile: tile,
                    userMessage: "Encroaching on " + ownerName + " territory at " + tileTag + " — border friction rising!",
                    triggersFriction: true);
            }

            return new BuildPermissionResult(
                allowed: false,
                reasonCode: "foreign_territory",
                ownerPolityId: ownerId,
                ownerName: ownerName,
                tile: tile,
                userMessage: "Outside your territory! Tile " + tileTag + " belongs to " + ownerName + ".");
        }
    }
}
