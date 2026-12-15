using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    public enum PolityPersonality
    {
        Expansionist = 0,
        Mercantile = 1,
        Fortifier = 2,
        Raider = 3
    }

    public enum SettlementOrderKind
    {
        StarterCamp = 0,
        RoadSpur = 1,
        BuildingCluster = 2,
        OutpostCluster = 3,
        FrontierFortification = 4
    }

    public readonly struct PlannedPoint
    {
        public readonly float X;
        public readonly float Z;

        public PlannedPoint(float x, float z)
        {
            X = x;
            Z = z;
        }
    }

    public readonly struct PlannedRoadSegment
    {
        public readonly float X0;
        public readonly float Z0;
        public readonly float X1;
        public readonly float Z1;
        public readonly int WidthMeters;

        public PlannedRoadSegment(float x0, float z0, float x1, float z1, int widthMeters = 12)
        {
            X0 = x0;
            Z0 = z0;
            X1 = x1;
            Z1 = z1;
            WidthMeters = widthMeters;
        }
    }

    public sealed class PlannedFencePolyline
    {
        public List<PlannedPoint> Points { get; } = new List<PlannedPoint>();
    }

    public readonly struct PlannedPropPlacement
    {
        public readonly float X;
        public readonly float Z;
        public readonly float YawDegrees;
        public readonly int SizeTier; // 0 = Small, 1 = Medium, 2 = Large landmark

        public PlannedPropPlacement(float x, float z, float yawDegrees, int sizeTier)
        {
            X = x;
            Z = z;
            YawDegrees = yawDegrees;
            SizeTier = sizeTier;
        }
    }

    /// <summary>
    /// Host-neutral physical settlement build order consumed by AiSettlementBuilder in Unity.
    /// Zero Unity references; all coordinates in world metres.
    /// </summary>
    public sealed class SettlementBuildOrder
    {
        public string OrderId { get; set; } = string.Empty;
        public uint PolityId { get; set; }
        public uint SiteId { get; set; }
        public SettlementOrderKind Kind { get; set; }
        public TileCoord Tile { get; set; }
        public float CenterX { get; set; }
        public float CenterZ { get; set; }
        public List<PlannedRoadSegment> RoadSegments { get; } = new List<PlannedRoadSegment>();
        public List<PlannedFencePolyline> FencePolylines { get; } = new List<PlannedFencePolyline>();
        public List<PlannedPropPlacement> PropPlacements { get; } = new List<PlannedPropPlacement>();
    }

    /// <summary>
    /// Per-polity physical development state persisted in CivisMetropolisSaveCodec
    /// so save reloads never duplicate starter camps, road spurs, or prop clusters.
    /// </summary>
    public sealed class PolitySettlementState
    {
        public uint PolityId { get; set; }
        public int DevelopmentStage { get; set; }
        public List<uint> BuiltSiteIds { get; set; } = new List<uint>();
        public int BuiltRoadSpurs { get; set; }
        public int BuiltPropClusters { get; set; }
        public int LastExpansionDay { get; set; }
        public PolityPersonality Personality { get; set; }

        public bool HasBuiltSite(uint siteId)
        {
            return BuiltSiteIds != null && BuiltSiteIds.Contains(siteId);
        }

        public void MarkSiteBuilt(uint siteId)
        {
            if (BuiltSiteIds == null)
            {
                BuiltSiteIds = new List<uint>();
            }

            if (!BuiltSiteIds.Contains(siteId))
            {
                BuiltSiteIds.Add(siteId);
            }
        }

        public PolitySettlementState Clone()
        {
            return new PolitySettlementState
            {
                PolityId = PolityId,
                DevelopmentStage = DevelopmentStage,
                BuiltSiteIds = BuiltSiteIds != null ? new List<uint>(BuiltSiteIds) : new List<uint>(),
                BuiltRoadSpurs = BuiltRoadSpurs,
                BuiltPropClusters = BuiltPropClusters,
                LastExpansionDay = LastExpansionDay,
                Personality = Personality
            };
        }
    }

    public sealed class PolityDevelopmentTickSummary
    {
        public List<SettlementBuildOrder> BuildOrders { get; } = new List<SettlementBuildOrder>();
        public int TilesClaimed { get; set; }
        public int SitesBuilt { get; set; }
        public int TreatiesSigned { get; set; }
        public long TotalIncomePostedMinor { get; set; }
        public long TotalSpendPostedMinor { get; set; }
    }

    /// <summary>
    /// WorldBox + Paradox-RTS autonomous opposing polity growth engine.
    /// Strict rule symmetry: every AI polity earns integer income into CivisLedger and pays
    /// real integer costs from CivisLedger for every road spur, prop cluster, tile claim, and FOB/depot.
    /// Hard caps keep FPS and save sizes lean. Zero floats in economy/diplomacy math.
    /// </summary>
    public static class PolityDevelopmentEngine
    {
        public const int MaxRoadSpursPerPolity = 8;
        public const int MaxPropClustersPerPolity = 12;
        public const int MaxOwnedTilesPerPolity = 24;
        public const int MaxSitesPerPolity = 3;

        public const long DailyIncomePerTileMinor = 4000L;
        public const long DailyIncomePerSiteMinor = 6000L;
        public const long RoadSpurCostMinor = 15000L;
        public const long PropClusterCostMinor = 12000L;
        public const long TileClaimCostMinor = TerritoryBuildPolicy.DefaultTileClaimCostMinor;
        public const long OutpostCostMinor = 45000L;

        private static readonly int[] CardinalDx = { 1, -1, 0, 0 };
        private static readonly int[] CardinalDy = { 0, 0, 1, -1 };

        public static PolityPersonality DeterminePersonality(PolityState polity, PolityArchetypeDefinition archetype = null)
        {
            if (polity == null)
            {
                return PolityPersonality.Expansionist;
            }

            if (polity.Type == PolityType.Raider)
            {
                return PolityPersonality.Raider;
            }

            if (archetype != null)
            {
                if (string.Equals(archetype.DefaultPosture, "raider", StringComparison.OrdinalIgnoreCase))
                {
                    return PolityPersonality.Raider;
                }

                if (string.Equals(archetype.DefaultPosture, "defensive", StringComparison.OrdinalIgnoreCase))
                {
                    return PolityPersonality.Fortifier;
                }

                if (archetype.TradeBiasBp >= 7500)
                {
                    return PolityPersonality.Mercantile;
                }

                if (archetype.AggressionBp >= 2600)
                {
                    return PolityPersonality.Expansionist;
                }
            }

            switch (polity.CultureSeed % 3u)
            {
                case 0u: return PolityPersonality.Expansionist;
                case 1u: return PolityPersonality.Mercantile;
                default: return PolityPersonality.Fortifier;
            }
        }

        public static PolitySettlementState EnsureState(
            Dictionary<uint, PolitySettlementState> states,
            PolityState polity,
            PolityArchetypeDefinition archetype = null)
        {
            if (states == null)
            {
                throw new ArgumentNullException(nameof(states));
            }

            if (polity == null)
            {
                throw new ArgumentNullException(nameof(polity));
            }

            if (!states.TryGetValue(polity.PolityId, out PolitySettlementState state))
            {
                state = new PolitySettlementState
                {
                    PolityId = polity.PolityId,
                    DevelopmentStage = 0,
                    Personality = DeterminePersonality(polity, archetype),
                    LastExpansionDay = 0
                };
                states[polity.PolityId] = state;
            }

            return state;
        }

        /// <summary>
        /// Emits a deterministic physical Starter Camp build order (Stage 0 -> 1) for a polity HQ, FOB, or RaiderCamp.
        /// Returns null if the site was already materialized (prevents duplicate roads/props on save reload).
        /// </summary>
        public static SettlementBuildOrder EmitStarterCampOrder(
            CivisWorldState world,
            TileGrid grid,
            PolityState polity,
            BaseSiteState site,
            PolitySettlementState state)
        {
            if (world == null || grid == null || polity == null || site == null || state == null)
            {
                return null;
            }

            if (state.HasBuiltSite(site.SiteId))
            {
                return null;
            }

            Vec3 center = ResolveSiteCenter(site, grid);
            float cx = center.X;
            float cz = center.Z;
            bool isMainHq = site.Type == SiteType.MainHQ;
            float armLen = isMainHq ? 28f : 22f;
            int roadWidth = site.Type == SiteType.RaiderCamp ? 6 : 12;

            var order = new SettlementBuildOrder
            {
                OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                    + ":starter:s" + site.SiteId.ToString(CultureInfo.InvariantCulture),
                PolityId = polity.PolityId,
                SiteId = site.SiteId,
                Kind = isMainHq || site.Type == SiteType.RaiderCamp
                    ? SettlementOrderKind.StarterCamp
                    : SettlementOrderKind.FrontierFortification,
                Tile = site.Tile,
                CenterX = cx,
                CenterZ = cz
            };

            // 4-arm crossroad meeting cleanly at (cx, cz) — every arm >= 22m (>= 6m min)
            order.RoadSegments.Add(new PlannedRoadSegment(cx, cz, cx + armLen, cz, roadWidth));
            order.RoadSegments.Add(new PlannedRoadSegment(cx, cz, cx - armLen, cz, roadWidth));
            order.RoadSegments.Add(new PlannedRoadSegment(cx, cz, cx, cz + armLen, roadWidth));
            order.RoadSegments.Add(new PlannedRoadSegment(cx, cz, cx, cz - armLen, roadWidth));

            // 4 L-shaped perimeter fence corners leaving wide openings along the 4 road arms
            float fInner = 14f;
            float fOuter = isMainHq ? 34f : 28f;
            AddCornerFence(order, cx, cz, +1f, +1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, -1f, +1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, +1f, -1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, -1f, -1f, fInner, fOuter);

            // Clustered camp props inside the 4 quadrants (clear of 12m road half-width = 6m)
            float pNear = 15f;
            float pFar = isMainHq ? 23f : 19f;
            order.PropPlacements.Add(new PlannedPropPlacement(cx + pNear, cz + pNear, 225f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(cx - pNear, cz + pNear, 135f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(cx + pNear, cz - pNear, 315f, 1));
            order.PropPlacements.Add(new PlannedPropPlacement(cx - pNear, cz - pNear, 45f, 1));
            order.PropPlacements.Add(new PlannedPropPlacement(cx + pFar, cz + 14f, 270f, 0));
            order.PropPlacements.Add(new PlannedPropPlacement(cx - pFar, cz - 14f, 90f, 0));

            state.MarkSiteBuilt(site.SiteId);
            if (state.DevelopmentStage < 1)
            {
                state.DevelopmentStage = 1;
            }

            if (state.BuiltPropClusters < MaxPropClustersPerPolity)
            {
                state.BuiltPropClusters++;
            }

            return order;
        }

        /// <summary>
        /// Daily WorldBox + Paradox-RTS autonomous polity tick.
        /// </summary>
        public static PolityDevelopmentTickSummary AdvancePolityDevelopmentDay(
            CivisWorldState world,
            TileGrid grid,
            Dictionary<uint, PolitySettlementState> states,
            GodSandboxSettings settings,
            int currentDay,
            Func<TileCoord, bool> isLandTile = null)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (grid == null)
            {
                throw new ArgumentNullException(nameof(grid));
            }

            if (states == null)
            {
                throw new ArgumentNullException(nameof(states));
            }

            GodSandboxSettings effectiveSettings = settings ?? new GodSandboxSettings();
            var summary = new PolityDevelopmentTickSummary();

            // Deterministic iteration order by PolityId
            var polityIds = new List<uint>(world.Polities.Keys);
            polityIds.Sort();

            for (int i = 0; i < polityIds.Count; i++)
            {
                uint pid = polityIds[i];
                if (pid == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolityState polity = world.Polities[pid];
                PolitySettlementState state = EnsureState(states, polity);

                // 1. Strict rule symmetry: daily integer income proportional to owned tiles + built sites
                int siteCount = CountSites(world, pid);
                long dailyIncome = checked(
                    (long)polity.OwnedTiles.Count * DailyIncomePerTileMinor
                    + (long)siteCount * DailyIncomePerSiteMinor);

                if (dailyIncome > 0L)
                {
                    PostIncome(world, polity, dailyIncome, "daily_polity_income");
                    summary.TotalIncomePostedMinor = checked(summary.TotalIncomePostedMinor + dailyIncome);
                }

                // 2. Respect WorldBox AI Autonomy switch
                if (!effectiveSettings.AiAutonomyEnabled || (polity.Flags & PolityFlags.AiEnabled) == 0)
                {
                    continue;
                }

                // 3. Stage 0 -> 1: materialize Starter Camp for HQ if not built yet
                if (world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq) && !state.HasBuiltSite(hq.SiteId))
                {
                    SettlementBuildOrder starter = EmitStarterCampOrder(world, grid, polity, hq, state);
                    if (starter != null)
                    {
                        summary.BuildOrders.Add(starter);
                    }
                }

                int daysSinceLast = currentDay - state.LastExpansionDay;
                bool allowBorderContact = ShouldAllowBorderContact(world, polity, effectiveSettings);

                // 4. Stage 1 -> 2: Settlement Growth (RoadSpur + BuildingCluster on HQ tile)
                if (state.DevelopmentStage == 1 && daysSinceLast >= 3)
                {
                    long stage2Cost = RoadSpurCostMinor + PropClusterCostMinor;
                    if (state.BuiltRoadSpurs < MaxRoadSpursPerPolity
                        && state.BuiltPropClusters < MaxPropClustersPerPolity
                        && CanAfford(world, polity, stage2Cost)
                        && world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hqSite))
                    {
                        PostSpend(world, polity, stage2Cost, "ai_stage2_settlement_growth");
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + stage2Cost);

                        SettlementBuildOrder growthOrder = BuildHqGrowthSpurOrder(grid, polity, hqSite, state.BuiltRoadSpurs);
                        summary.BuildOrders.Add(growthOrder);

                        state.BuiltRoadSpurs++;
                        state.BuiltPropClusters++;
                        state.DevelopmentStage = 2;
                        state.LastExpansionDay = currentDay;
                    }
                }
                // 5. Stage 2 -> 3: Territorial Expansion (claim adjacent dry unclaimed tile + outpost cluster)
                else if (state.DevelopmentStage == 2 && daysSinceLast >= 4)
                {
                    if (polity.OwnedTiles.Count < MaxOwnedTilesPerPolity
                        && CanAfford(world, polity, TileClaimCostMinor)
                        && TryPickExpansionTile(world, grid, polity, state, allowBorderContact, isLandTile, out TileCoord chosen))
                    {
                        PostSpend(world, polity, TileClaimCostMinor, "ai_claim_tile:" + chosen.X + "," + chosen.Y);
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + TileClaimCostMinor);

                        polity.OwnedTiles.Add(chosen);
                        summary.TilesClaimed++;

                        if (state.BuiltRoadSpurs < MaxRoadSpursPerPolity && state.BuiltPropClusters < MaxPropClustersPerPolity)
                        {
                            SettlementBuildOrder outpostOrder = BuildOutpostClusterOrder(grid, polity, chosen, state.BuiltRoadSpurs);
                            summary.BuildOrders.Add(outpostOrder);
                            state.BuiltRoadSpurs++;
                            state.BuiltPropClusters++;
                        }

                        state.DevelopmentStage = 3;
                        state.LastExpansionDay = currentDay;
                    }
                }
                // 6. Stage 3 -> 4: FOB / SupplyDepot Fortification & Inter-AI Diplomacy
                else if (state.DevelopmentStage == 3 && daysSinceLast >= 5)
                {
                    if (siteCount < MaxSitesPerPolity
                        && CanAfford(world, polity, OutpostCostMinor)
                        && TryPickFrontierSiteTile(world, polity, allowBorderContact, isLandTile, out TileCoord frontierTile))
                    {
                        PostSpend(world, polity, OutpostCostMinor, "ai_stage4_frontier_outpost");
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + OutpostCostMinor);

                        // Peaceful low-aggression or Mercantile polities build SupplyDepot (non-military -> zero border friction);
                        // aggressive/Fortifier/Raider polities erect forward FOBs.
                        SiteType outpostType = (!allowBorderContact || state.Personality == PolityPersonality.Mercantile)
                            ? SiteType.SupplyDepot
                            : SiteType.FOB;

                        BaseSiteState createdSite = CreateFrontierSite(world, grid, polity, frontierTile, outpostType);
                        summary.SitesBuilt++;

                        SettlementBuildOrder fortOrder = EmitStarterCampOrder(world, grid, polity, createdSite, state);
                        if (fortOrder != null)
                        {
                            summary.BuildOrders.Add(fortOrder);
                        }

                        state.DevelopmentStage = 4;
                        state.LastExpansionDay = currentDay;
                    }
                    else
                    {
                        // Even if no eligible frontier tile exists (tiny map / water), advance to Stage 4 diplomacy
                        state.DevelopmentStage = 4;
                        state.LastExpansionDay = currentDay;
                    }

                    summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                }
                // 7. Stage 4 ongoing growth (respecting hard caps)
                else if (state.DevelopmentStage >= 4 && daysSinceLast >= 7)
                {
                    bool didWork = false;
                    if (polity.OwnedTiles.Count < MaxOwnedTilesPerPolity
                        && CanAfford(world, polity, TileClaimCostMinor)
                        && TryPickExpansionTile(world, grid, polity, state, allowBorderContact, isLandTile, out TileCoord nextTile))
                    {
                        PostSpend(world, polity, TileClaimCostMinor, "ai_claim_tile:" + nextTile.X + "," + nextTile.Y);
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + TileClaimCostMinor);

                        polity.OwnedTiles.Add(nextTile);
                        summary.TilesClaimed++;
                        didWork = true;

                        if (state.BuiltRoadSpurs < MaxRoadSpursPerPolity && state.BuiltPropClusters < MaxPropClustersPerPolity)
                        {
                            SettlementBuildOrder spur = BuildOutpostClusterOrder(grid, polity, nextTile, state.BuiltRoadSpurs);
                            summary.BuildOrders.Add(spur);
                            state.BuiltRoadSpurs++;
                            state.BuiltPropClusters++;
                        }
                    }

                    summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                    if (didWork)
                    {
                        state.LastExpansionDay = currentDay;
                    }
                }
            }

            world.Ledger.AssertInvariants();
            return summary;
        }

        private static bool ShouldAllowBorderContact(CivisWorldState world, PolityState polity, GodSandboxSettings settings)
        {
            if (polity.Type == PolityType.Raider || settings.AggressionLevel >= 50)
            {
                return true;
            }

            foreach (DiplomaticRelationState rel in world.Relations.Values)
            {
                if ((rel.Pair.Lo == polity.PolityId || rel.Pair.Hi == polity.PolityId)
                    && rel.State == DiplomaticState.ActiveConflict)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryPickExpansionTile(
            CivisWorldState world,
            TileGrid grid,
            PolityState polity,
            PolitySettlementState state,
            bool allowBorderContact,
            Func<TileCoord, bool> isLandTile,
            out TileCoord chosen)
        {
            chosen = default(TileCoord);
            bool found = false;
            int bestScore = int.MinValue;

            // Compute owned tiles of all other polities once for fast buffer distance check
            var otherTiles = new List<TileCoord>();
            foreach (PolityState other in world.Polities.Values)
            {
                if (other.PolityId == polity.PolityId)
                {
                    continue;
                }

                foreach (TileCoord t in other.OwnedTiles)
                {
                    otherTiles.Add(t);
                }
            }

            var seen = new HashSet<TileCoord>();
            TileCoord hqTile = world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq) ? hq.Tile : new TileCoord(0, 0);
            TileCoord mapCenter = new TileCoord(grid.GridDimension / 2, grid.GridDimension / 2);

            foreach (TileCoord owned in polity.OwnedTiles)
            {
                for (int d = 0; d < 4; d++)
                {
                    var cand = new TileCoord(owned.X + CardinalDx[d], owned.Y + CardinalDy[d]);
                    if (cand.X < 0 || cand.Y < 0 || cand.X >= grid.GridDimension || cand.Y >= grid.GridDimension)
                    {
                        continue;
                    }

                    if (!seen.Add(cand))
                    {
                        continue;
                    }

                    if (TerritoryBuildPolicy.FindTileOwner(world, cand) != LivingWorldController.NeutralOwnerId)
                    {
                        continue;
                    }

                    if (isLandTile != null && !isLandTile(cand))
                    {
                        continue;
                    }

                    int minOtherDist = int.MaxValue;
                    for (int k = 0; k < otherTiles.Count; k++)
                    {
                        int dist = TileGrid.ChebyshevDistance(cand, otherTiles[k]);
                        if (dist < minOtherDist)
                        {
                            minOtherDist = dist;
                        }
                    }

                    // Peaceful coexistence buffer: stay at least 2 tiles away from other polities' borders
                    if (!allowBorderContact && minOtherDist < 2)
                    {
                        continue;
                    }

                    int distFromHq = TileGrid.ChebyshevDistance(cand, hqTile);
                    int distFromCenter = TileGrid.ChebyshevDistance(cand, mapCenter);
                    int score;

                    switch (state.Personality)
                    {
                        case PolityPersonality.Expansionist:
                        case PolityPersonality.Raider:
                            score = 1000 - (distFromCenter * 20) - (distFromHq * 5);
                            break;
                        case PolityPersonality.Fortifier:
                            score = 1000 - (distFromHq * 30) + Math.Min(minOtherDist, 6) * 5;
                            break;
                        default: // Mercantile
                            score = 1000 - (distFromHq * 20) - (distFromCenter * 8);
                            break;
                    }

                    // Deterministic tie-breaker
                    score = (score * 1024) - (cand.X * 32 + cand.Y);

                    if (!found || score > bestScore)
                    {
                        bestScore = score;
                        chosen = cand;
                        found = true;
                    }
                }
            }

            return found;
        }

        private static bool TryPickFrontierSiteTile(
            CivisWorldState world,
            PolityState polity,
            bool allowBorderContact,
            Func<TileCoord, bool> isLandTile,
            out TileCoord chosen)
        {
            chosen = default(TileCoord);
            bool found = false;
            int bestScore = int.MinValue;

            var occupiedSiteTiles = new HashSet<TileCoord>();
            foreach (BaseSiteState site in world.Sites.Values)
            {
                occupiedSiteTiles.Add(site.Tile);
            }

            var otherTiles = new List<TileCoord>();
            foreach (PolityState other in world.Polities.Values)
            {
                if (other.PolityId == polity.PolityId)
                {
                    continue;
                }

                foreach (TileCoord t in other.OwnedTiles)
                {
                    otherTiles.Add(t);
                }
            }

            TileCoord hqTile = world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq) ? hq.Tile : new TileCoord(0, 0);

            foreach (TileCoord tile in polity.OwnedTiles)
            {
                if (occupiedSiteTiles.Contains(tile))
                {
                    continue;
                }

                if (isLandTile != null && !isLandTile(tile))
                {
                    continue;
                }

                int minOtherDist = int.MaxValue;
                for (int k = 0; k < otherTiles.Count; k++)
                {
                    int dist = TileGrid.ChebyshevDistance(tile, otherTiles[k]);
                    if (dist < minOtherDist)
                    {
                        minOtherDist = dist;
                    }
                }

                if (!allowBorderContact && minOtherDist < 2)
                {
                    continue;
                }

                int distFromHq = TileGrid.ChebyshevDistance(tile, hqTile);
                int score = (distFromHq * 25) - Math.Min(minOtherDist, 20) * 15;
                score = (score * 1024) - (tile.X * 32 + tile.Y);

                if (!found || score > bestScore)
                {
                    bestScore = score;
                    chosen = tile;
                    found = true;
                }
            }

            return found;
        }

        private static BaseSiteState CreateFrontierSite(
            CivisWorldState world,
            TileGrid grid,
            PolityState polity,
            TileCoord tile,
            SiteType type)
        {
            uint siteId = world.NextSiteId;
            while (world.Sites.ContainsKey(siteId))
            {
                siteId++;
            }

            var site = new BaseSiteState
            {
                SiteId = siteId,
                Name = polity.Name + " " + type + " #" + siteId.ToString(CultureInfo.InvariantCulture),
                Type = type,
                OwnerPolityId = polity.PolityId,
                Tile = tile,
                WorldPosition = grid.TileToWorldCenter(tile),
                HealthBp = CivisConstants.BasisPointsMax,
                MaxHealth = type == SiteType.FOB ? 1500 : 1000,
                SupplyLevelBp = CivisConstants.BasisPointsMax,
                CaptureProgressBp = CivisConstants.BasisPointsMax,
                CapturingPolityId = BaseSiteData.NoCapturer,
                GarrisonCap = type == SiteType.FOB ? (byte)6 : (byte)3,
                PrefabId = "civis:" + type
            };

            world.Sites[siteId] = site;
            return site;
        }

        private static int EvaluateInterAiDiplomacy(
            CivisWorldState world,
            PolityState polity,
            PolitySettlementState state,
            GodSandboxSettings settings)
        {
            if (polity.Type == PolityType.Raider)
            {
                return 0;
            }

            int treatiesSigned = 0;
            var otherIds = new List<uint>(world.Polities.Keys);
            otherIds.Sort();

            for (int i = 0; i < otherIds.Count; i++)
            {
                uint otherId = otherIds[i];
                if (otherId == polity.PolityId || otherId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolityState other = world.Polities[otherId];
                if (other.Type == PolityType.Raider)
                {
                    continue;
                }

                DiplomaticRelationState rel = world.GetOrCreateRelation(polity.PolityId, otherId);
                if (rel.State == DiplomaticState.ActiveConflict)
                {
                    continue;
                }

                if (state.Personality == PolityPersonality.Mercantile && !HasActiveTreaty(rel, TreatyType.Trade))
                {
                    rel.Treaties.Add(new TreatyRecord
                    {
                        TreatyId = world.NextTreatyId,
                        Type = TreatyType.Trade,
                        Status = TreatyStatus.Active,
                        SignedTick = world.CurrentTick,
                        ExpirationTick = world.CurrentTick + (60L * CivisConstants.DiplomacyCadenceTicks),
                        TradeRatioLoBp = 5000,
                        TradeRatioHiBp = 5000,
                        CivilianTransit = true
                    });
                    treatiesSigned++;
                    break;
                }

                if (state.Personality == PolityPersonality.Fortifier && !HasActiveTreaty(rel, TreatyType.NonAggression))
                {
                    rel.Treaties.Add(new TreatyRecord
                    {
                        TreatyId = world.NextTreatyId,
                        Type = TreatyType.NonAggression,
                        Status = TreatyStatus.Active,
                        SignedTick = world.CurrentTick,
                        ExpirationTick = world.CurrentTick + (90L * CivisConstants.DiplomacyCadenceTicks)
                    });
                    treatiesSigned++;
                    break;
                }

                // High-aggression Expansionists develop border rivalry with adjacent AI neighbors
                if (state.Personality == PolityPersonality.Expansionist && settings.AggressionLevel >= 65)
                {
                    int adj = TileGrid.CountBorderAdjacencies(polity.OwnedTiles, other.OwnedTiles);
                    if (adj > 0)
                    {
                        rel.Standing = ContractMath.Clamp(rel.Standing - 25, CivisConstants.StandingMin, CivisConstants.StandingMax);
                    }
                }
            }

            return treatiesSigned;
        }

        private static SettlementBuildOrder BuildHqGrowthSpurOrder(
            TileGrid grid,
            PolityState polity,
            BaseSiteState hq,
            int spurIndex)
        {
            Vec3 center = ResolveSiteCenter(hq, grid);
            int dir = spurIndex % 4;
            float dx = CardinalDx[dir];
            float dz = CardinalDy[dir];
            float perpX = -dz;
            float perpZ = dx;

            float startOffset = 28f;
            float spurLen = 36f;
            float x0 = center.X + dx * startOffset;
            float z0 = center.Z + dz * startOffset;
            float x1 = x0 + dx * spurLen;
            float z1 = z0 + dz * spurLen;
            float midX = (x0 + x1) * 0.5f;
            float midZ = (z0 + z1) * 0.5f;

            var order = new SettlementBuildOrder
            {
                OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                    + ":hq_spur:" + spurIndex.ToString(CultureInfo.InvariantCulture),
                PolityId = polity.PolityId,
                SiteId = hq.SiteId,
                Kind = SettlementOrderKind.RoadSpur,
                Tile = hq.Tile,
                CenterX = midX,
                CenterZ = midZ
            };

            order.RoadSegments.Add(new PlannedRoadSegment(x0, z0, x1, z1, 12));
            order.PropPlacements.Add(new PlannedPropPlacement(midX + perpX * 14f, midZ + perpZ * 14f, 0f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(midX - perpX * 14f, midZ - perpZ * 14f, 180f, 1));
            order.PropPlacements.Add(new PlannedPropPlacement(x1 + perpX * 12f, z1 + perpZ * 12f, 90f, 0));
            return order;
        }

        private static SettlementBuildOrder BuildOutpostClusterOrder(
            TileGrid grid,
            PolityState polity,
            TileCoord tile,
            int spurIndex)
        {
            Vec3 center = grid.TileToWorldCenter(tile);
            float cx = center.X;
            float cz = center.Z;
            bool horizontal = (spurIndex & 1) == 0;

            var order = new SettlementBuildOrder
            {
                OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                    + ":outpost:" + tile.X.ToString(CultureInfo.InvariantCulture)
                    + "_" + tile.Y.ToString(CultureInfo.InvariantCulture),
                PolityId = polity.PolityId,
                SiteId = 0,
                Kind = SettlementOrderKind.OutpostCluster,
                Tile = tile,
                CenterX = cx,
                CenterZ = cz
            };

            if (horizontal)
            {
                order.RoadSegments.Add(new PlannedRoadSegment(cx - 18f, cz, cx + 18f, cz, 12));
                order.PropPlacements.Add(new PlannedPropPlacement(cx, cz + 14f, 180f, 2));
                order.PropPlacements.Add(new PlannedPropPlacement(cx - 10f, cz - 14f, 0f, 1));
                order.PropPlacements.Add(new PlannedPropPlacement(cx + 10f, cz - 14f, 0f, 0));
            }
            else
            {
                order.RoadSegments.Add(new PlannedRoadSegment(cx, cz - 18f, cx, cz + 18f, 12));
                order.PropPlacements.Add(new PlannedPropPlacement(cx + 14f, cz, 270f, 2));
                order.PropPlacements.Add(new PlannedPropPlacement(cx - 14f, cz - 10f, 90f, 1));
                order.PropPlacements.Add(new PlannedPropPlacement(cx - 14f, cz + 10f, 90f, 0));
            }

            return order;
        }

        private static void AddCornerFence(
            SettlementBuildOrder order,
            float cx,
            float cz,
            float sx,
            float sz,
            float inner,
            float outer)
        {
            var fence = new PlannedFencePolyline();
            fence.Points.Add(new PlannedPoint(cx + sx * inner, cz + sz * outer));
            fence.Points.Add(new PlannedPoint(cx + sx * outer, cz + sz * outer));
            fence.Points.Add(new PlannedPoint(cx + sx * outer, cz + sz * inner));
            order.FencePolylines.Add(fence);
        }

        private static Vec3 ResolveSiteCenter(BaseSiteState site, TileGrid grid)
        {
            if (site.WorldPosition.X != 0f || site.WorldPosition.Z != 0f)
            {
                return site.WorldPosition;
            }

            return grid.TileToWorldCenter(site.Tile);
        }

        private static bool CanAfford(CivisWorldState world, PolityState polity, long amountMinor)
        {
            if (amountMinor <= 0L)
            {
                return true;
            }

            string ownerKey = "polity:" + polity.PolityId.ToString(CultureInfo.InvariantCulture);
            long cash = world.Ledger.Balance(ownerKey, "cash");
            return cash >= amountMinor && polity.TreasuryMinor >= amountMinor;
        }

        private static void PostIncome(CivisWorldState world, PolityState polity, long amountMinor, string memo)
        {
            string ownerKey = "polity:" + polity.PolityId.ToString(CultureInfo.InvariantCulture);
            world.Ledger.Post(ownerKey, "cash", "revenue", amountMinor, memo, world.CurrentTick);
            polity.TreasuryMinor = world.Ledger.Balance(ownerKey, "cash");
        }

        private static void PostSpend(CivisWorldState world, PolityState polity, long amountMinor, string memo)
        {
            string ownerKey = "polity:" + polity.PolityId.ToString(CultureInfo.InvariantCulture);
            world.Ledger.Post(ownerKey, "expense", "cash", amountMinor, memo, world.CurrentTick);
            polity.TreasuryMinor = world.Ledger.Balance(ownerKey, "cash");
        }

        private static int CountSites(CivisWorldState world, uint polityId)
        {
            int count = 0;
            foreach (BaseSiteState site in world.Sites.Values)
            {
                if (site.OwnerPolityId == polityId)
                {
                    count++;
                }
            }

            return count;
        }

        private static bool HasActiveTreaty(DiplomaticRelationState rel, TreatyType type)
        {
            for (int i = 0; i < rel.Treaties.Count; i++)
            {
                if (rel.Treaties[i].Status == TreatyStatus.Active && rel.Treaties[i].Type == type)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
