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
        public bool IsAnchorSeedOrder { get; set; }
        public string ActivityLabel { get; set; } = string.Empty;
        public List<PlannedRoadSegment> RoadSegments { get; } = new List<PlannedRoadSegment>();
        public List<PlannedFencePolyline> FencePolylines { get; } = new List<PlannedFencePolyline>();
        public List<PlannedPropPlacement> PropPlacements { get; } = new List<PlannedPropPlacement>();
        public List<PlannedBuildingPlacement> BuildingPlacements { get; } = new List<PlannedBuildingPlacement>();
    }

    /// <summary>
    /// Per-polity physical development state persisted in CivisMetropolisSaveCodec
    /// so save reloads never duplicate starter towns, road blocks, or architectural structures.
    /// </summary>
    public sealed class PolitySettlementState
    {
        public uint PolityId { get; set; }
        public int DevelopmentStage { get; set; }
        public List<uint> BuiltSiteIds { get; set; } = new List<uint>();
        public int BuiltRoadSpurs { get; set; }
        public int BuiltPropClusters { get; set; }
        public int BuiltHqBlocks { get; set; }
        public int LastExpansionDay { get; set; }
        public PolityPersonality Personality { get; set; }
        public bool HasArterialTarget { get; set; }
        public TileCoord ArterialTargetTile { get; set; }
        public PolityRoadGraph RoadGraph { get; set; } = new PolityRoadGraph();
        public List<PlannedBuildingPlacement> BuiltBuildings { get; set; } = new List<PlannedBuildingPlacement>();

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

        public void UnmarkSiteBuilt(uint siteId)
        {
            BuiltSiteIds?.Remove(siteId);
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
                BuiltHqBlocks = BuiltHqBlocks,
                LastExpansionDay = LastExpansionDay,
                Personality = Personality,
                HasArterialTarget = HasArterialTarget,
                ArterialTargetTile = ArterialTargetTile,
                RoadGraph = RoadGraph != null ? RoadGraph.Clone() : new PolityRoadGraph(),
                BuiltBuildings = BuiltBuildings != null ? new List<PlannedBuildingPlacement>(BuiltBuildings) : new List<PlannedBuildingPlacement>()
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
    /// real integer costs from CivisLedger for every connected street block, building cluster,
    /// tile claim, arterial road corridor, and frontier FOB/depot.
    /// Every emitted road segment attaches strictly to the polity's connected PolityRoadGraph.
    /// </summary>
    public static class PolityDevelopmentEngine
    {
        public const int MaxRoadSpursPerPolity = 24;
        public const int MaxPropClustersPerPolity = 24;
        public const int MaxRoadSegmentsPerPolity = 48;
        public const int MaxBuildingsPerPolity = 48;
        public const int MaxOwnedTilesPerPolity = 24;
        public const int MaxSitesPerPolity = 3;

        /// <summary>
        /// Hard world-wide site ceiling. The Civis save format owns a fixed root-field
        /// budget (4096); a long playtest previously leaked to 13,891 sites and made every
        /// save fail. This is a save-format invariant, not a gameplay tuning value.
        /// </summary>
        public const int MaxWorldSites = 512;

        /// <summary>
        /// Shared Unity-free capacity check for non-HQ world sites. HQ/MainHQ sites are
        /// exempt because save identity depends on them. Other site types must refuse to create
        /// a site once the world is at or above the save-format cap.
        /// </summary>
        public static bool CanCreateNonHqWorldSite(CivisWorldState world, SiteType siteType)
        {
            if (world == null || world.Sites == null)
            {
                return false;
            }

            // HQ/MainHQ sites carry save identity and are exempt from the non-HQ cap.
            if (IsProtectedWorldSite(siteType))
            {
                return true;
            }

            return world.Sites.Count < MaxWorldSites;
        }

        /// <summary>
        /// Shared Unity-free capacity check for callers that create a site before knowing its
        /// concrete type. HQ creation is allowed past the cap; all other types obey the cap.
        /// </summary>
        public static bool CanCreateNonHqWorldSite(CivisWorldState world, uint siteId)
        {
            if (world == null || world.Sites == null)
            {
                return false;
            }

            SiteType siteType = world.Sites.TryGetValue(siteId, out BaseSiteState site)
                ? site.Type
                : SiteType.AuxBase;
            return CanCreateNonHqWorldSite(world, siteType);
        }

        /// <summary>
        /// Removes world sites beyond the save-format cap, newest non-HQ first. Returns the
        /// IDs actually removed so callers can prune their own site-ID tracking sets. If every
        /// excess site is HQ-protected, the world is left unchanged instead of throwing.
        /// </summary>
        public static HashSet<uint> CompactWorldSites(CivisWorldState world)
        {
            var removed = new HashSet<uint>();
            if (world == null || world.Sites == null || world.Sites.Count <= MaxWorldSites)
            {
                return removed;
            }

            var protectedIds = new HashSet<uint>();
            if (world.Polities != null)
            {
                foreach (PolityState polity in world.Polities.Values)
                {
                    if (polity != null && polity.HqSiteId != 0u)
                    {
                        protectedIds.Add(polity.HqSiteId);
                    }
                }
            }

            var removable = new List<uint>();
            foreach (KeyValuePair<uint, BaseSiteState> kv in world.Sites)
            {
                if (!protectedIds.Contains(kv.Key)
                    && (kv.Value == null || !IsProtectedWorldSite(kv.Value.Type)))
                {
                    removable.Add(kv.Key);
                }
            }

            // Every excess site is an HQ identity. Skip rather than throw so a protected-only
            // world still ticks and the diagnostic is visible in the tick summary/log.
            if (removable.Count == 0)
            {
                return removed;
            }

            removable.Sort((a, b) => b.CompareTo(a));
            int toRemove = world.Sites.Count - MaxWorldSites;
            int skippedByProtection = Math.Min(toRemove, removable.Count < toRemove ? toRemove - removable.Count : 0);
            for (int i = 0; i < removable.Count && toRemove > 0; i++, toRemove--)
            {
                if (world.Sites.Remove(removable[i]))
                {
                    removed.Add(removable[i]);
                }
            }

            if (skippedByProtection > 0)
            {
                Console.Error.WriteLine(
                    "PolityDevelopmentEngine: world site cap " + MaxWorldSites
                    + " exceeded; " + skippedByProtection + " protected HQ site(s) retained.");
            }

            return removed;
        }

        /// <summary>
        /// Prunes a tracked site-ID set after world-site compaction. Null-tolerant and
        /// idempotent so callers can wire it to every persisted site reference.
        /// </summary>
        public static void PruneRemovedSiteIds(ICollection<uint> siteIds, HashSet<uint> removedSiteIds)
        {
            if (siteIds == null || removedSiteIds == null || removedSiteIds.Count == 0)
            {
                return;
            }

            var survivors = new List<uint>(siteIds.Count);
            foreach (uint id in siteIds)
            {
                if (!removedSiteIds.Contains(id))
                {
                    survivors.Add(id);
                }
            }

            if (survivors.Count == siteIds.Count)
            {
                return;
            }

            siteIds.Clear();
            for (int i = 0; i < survivors.Count; i++)
            {
                siteIds.Add(survivors[i]);
            }
        }

        /// <summary>
        /// Prunes every CoreAdapter-owned site-ID reference after compaction so no dangling
        /// IDs survive in settlement states, road/convoy links, or unit home-site fields.
        /// </summary>
        public static void PruneCompactWorldSiteReferences(
            CivisWorldState world,
            IDictionary<uint, PolitySettlementState> states,
            HashSet<uint> removedSiteIds)
        {
            if (removedSiteIds == null || removedSiteIds.Count == 0)
            {
                return;
            }

            if (states != null)
            {
                foreach (PolitySettlementState state in states.Values)
                {
                    if (state == null)
                    {
                        continue;
                    }

                    PruneRemovedSiteIds(state.BuiltSiteIds, removedSiteIds);
                }
            }

            if (world == null)
            {
                return;
            }

            if (world.Units != null)
            {
                foreach (UnitGroupState unit in world.Units.Values)
                {
                    if (unit != null && removedSiteIds.Contains(unit.HomeSiteId))
                    {
                        unit.HomeSiteId = 0u;
                    }
                }
            }

            if (world.Routes != null && world.Routes.Edges != null)
            {
                var danglingEdges = new List<string>();
                foreach (KeyValuePair<string, RouteEdge> edge in world.Routes.Edges)
                {
                    if (removedSiteIds.Contains(edge.Value.FromSiteId)
                        || removedSiteIds.Contains(edge.Value.ToSiteId))
                    {
                        danglingEdges.Add(edge.Key);
                    }
                }

                for (int i = 0; i < danglingEdges.Count; i++)
                {
                    world.Routes.Edges.Remove(danglingEdges[i]);
                }
            }
        }

        private static bool IsProtectedWorldSite(SiteType siteType)
        {
            return siteType == SiteType.MainHQ;
        }

        public const long DailyIncomePerTileMinor = 4000L;
        public const long DailyIncomePerSiteMinor = 6000L;
        public const long RoadSpurCostMinor = 12000L;
        public const long PropClusterCostMinor = 8000L;
        public const long TileClaimCostMinor = TerritoryBuildPolicy.DefaultTileClaimCostMinor;
        public const long OutpostCostMinor = 45000L;
        public const long ReserveTreasuryMinor = 15000L;

        private const float BuildingRoadSetbackMeters = 17f;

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

            if (state.RoadGraph == null)
            {
                state.RoadGraph = new PolityRoadGraph();
            }

            if (state.BuiltBuildings == null)
            {
                state.BuiltBuildings = new List<PlannedBuildingPlacement>();
            }

            return state;
        }

        /// <summary>
        /// Emits a deterministic connected physical Starter Town Grid build order (Stage 0 -> 1)
        /// for a polity HQ, FOB, SupplyDepot, or RaiderCamp.
        /// Returns null if the site was already materialized (prevents duplicates on save reload).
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

            if (state.RoadGraph == null)
            {
                state.RoadGraph = new PolityRoadGraph();
            }

            if (state.BuiltBuildings == null)
            {
                state.BuiltBuildings = new List<PlannedBuildingPlacement>();
            }

            Vec3 center = ResolveSiteCenter(site, grid);
            float cx = center.X;
            float cz = center.Z;
            bool isMainHq = site.Type == SiteType.MainHQ;
            bool isRaider = site.Type == SiteType.RaiderCamp || polity.Type == PolityType.Raider;
            int roadWidth = isRaider ? 6 : 12;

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
                CenterZ = cz,
                IsAnchorSeedOrder = state.RoadGraph.EdgeCount == 0,
                ActivityLabel = "Founding " + polity.Name + (isMainHq ? " HQ" : " " + site.Type)
            };

            List<RoadGridEdge> newEdges;
            if (state.RoadGraph.EdgeCount == 0)
            {
                // Seed the polity's connected road graph at HQ center (0,0) with a real 2x2 street grid!
                state.RoadGraph.InitializeOrigin(cx, cz, site.Tile);
                newEdges = state.RoadGraph.PlanStarterTownGrid(compactRaider: isRaider, roadWidth: roadWidth);
            }
            else
            {
                // Connect secondary frontier sites directly onto the existing connected PolityRoadGraph!
                RoadGridNode targetNode = state.RoadGraph.TileCenterNode(site.Tile);
                newEdges = new List<RoadGridEdge>();
                int edgeBudget = Math.Max(0, ResolveRoadSegmentCap(polity) - state.RoadGraph.EdgeCount);
                if (edgeBudget > 0)
                {
                    List<RoadGridEdge> arterial = state.RoadGraph.AdvanceArterialToward(
                        targetNode,
                        Math.Min(12, edgeBudget),
                        roadWidth,
                        out bool reached);
                    newEdges.AddRange(arterial);

                    int rem = Math.Max(0, ResolveRoadSegmentCap(polity) - state.RoadGraph.EdgeCount);
                    if (reached && rem > 0)
                    {
                        List<RoadGridEdge> cross = state.RoadGraph.PlanConnectedDistrictCross(
                            targetNode,
                            roadWidth,
                            Math.Min(5, rem));
                        newEdges.AddRange(cross);
                    }
                }

                PlannedPoint siteWorld = state.RoadGraph.NodeToWorld(targetNode);
                cx = siteWorld.X;
                cz = siteWorld.Z;
                order.CenterX = cx;
                order.CenterZ = cz;
            }

            for (int i = 0; i < newEdges.Count; i++)
            {
                order.RoadSegments.Add(state.RoadGraph.EdgeToRoadSegment(newEdges[i]));
            }

            // Perimeter command compound fences framing the 4 inner quadrants around (cx, cz)
            // Kept strictly clear of 12m roads (road half-width = 6m, setback = 11m..53m inside 64m block!)
            float fInner = 11f;
            float fOuter = isMainHq ? 51f : 44f;
            AddCornerFence(order, cx, cz, +1f, +1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, -1f, +1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, +1f, -1f, fInner, fOuter);
            AddCornerFence(order, cx, cz, -1f, -1f, fInner, fOuter);

            // Aligned street-front architectural buildings (10-12 on starter HQ, 6 on FOB/Depot)
            if (isMainHq || site.Type == SiteType.RaiderCamp)
            {
                AddStarterTownBuildings(order, state, cx, cz, isRaider);
            }
            else
            {
                AddOutpostBuildings(order, state, cx, cz, site.Type == SiteType.FOB);
            }

            // Structural courtyard props placed strictly inside the 4 inner quadrants
            float pCourtyard = 24f;
            order.PropPlacements.Add(new PlannedPropPlacement(cx + pCourtyard, cz + pCourtyard, 225f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(cx - pCourtyard, cz + pCourtyard, 135f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(cx + pCourtyard, cz - pCourtyard, 315f, 2));
            order.PropPlacements.Add(new PlannedPropPlacement(cx - pCourtyard, cz - pCourtyard, 45f, 1));
            if (isMainHq)
            {
                order.PropPlacements.Add(new PlannedPropPlacement(cx + 38f, cz + 24f, 270f, 1));
                order.PropPlacements.Add(new PlannedPropPlacement(cx - 38f, cz - 24f, 90f, 1));
            }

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
        /// Daily WorldBox + Paradox-RTS autonomous polity tick with Founding Rush energy:
        /// opposing AI polities immediately spend their starter capital and earned daily income
        /// every 1-2 in-game days to lay connected street blocks, raise architectural buildings,
        /// claim adjacent frontier tiles, push connected arterial corridors across borders,
        /// and erect frontier FOBs / Supply Depots.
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

            var polityIds = new List<uint>(world.Polities.Keys);
            polityIds.Sort();

            // Compact loaded saves that already exceed the root-field budget. Remove the
            // newest non-HQ sites first so capitals, HQ identity and faction ownership stay
            // intact; this is idempotent and runs before any new AI expansion can add more.
            HashSet<uint> removedSiteIds = CompactWorldSites(world);
            PruneCompactWorldSiteReferences(world, states, removedSiteIds);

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

                // 3. Stage 0 -> 1: materialize Starter Town Grid for HQ if not built yet
                if (world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq) && !state.HasBuiltSite(hq.SiteId))
                {
                    SettlementBuildOrder starter = EmitStarterCampOrder(world, grid, polity, hq, state);
                    if (starter != null)
                    {
                        summary.BuildOrders.Add(starter);
                    }
                }

                // Ensure road graph origin exists for upgraded pre-M1.5b saves
                if (state.RoadGraph.EdgeCount == 0 && world.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState existingHq))
                {
                    Vec3 hqCenter = ResolveSiteCenter(existingHq, grid);
                    state.RoadGraph.InitializeOrigin(hqCenter.X, hqCenter.Z, existingHq.Tile);
                }

                int daysSinceLast = currentDay - state.LastExpansionDay;
                int cadenceDays = effectiveSettings.AiExpansionCadenceDays > 0
                    ? effectiveSettings.AiExpansionCadenceDays
                    : ResolveExpansionCadenceDays(state);
                if (daysSinceLast < cadenceDays)
                {
                    continue;
                }

                bool allowBorderContact = ShouldAllowBorderContact(world, polity, effectiveSettings);
                int targetHqBlocks = ResolveTargetHqBlocksBeforeClaim(state.Personality);
                int siteCap = ResolveSiteCap(polity);
                int roadSpurCap = ResolveRoadSpurCap(polity);
                int roadSegmentCap = ResolveRoadSegmentCap(polity);
                bool didAction = false;

                // 4. Priority A: Continue an in-flight connected arterial road into a newly claimed frontier tile!
                if (state.HasArterialTarget
                    && state.BuiltRoadSpurs < roadSpurCap
                    && state.RoadGraph.EdgeCount < roadSegmentCap
                    && CanAffordWithReserve(world, polity, RoadSpurCostMinor))
                {
                    SettlementBuildOrder arterialOrder = BuildConnectedArterialStepOrder(
                        grid,
                        polity,
                        state,
                        state.ArterialTargetTile,
                        isLandTile,
                        out bool reachedTarget);

                    if (arterialOrder != null && arterialOrder.RoadSegments.Count > 0)
                    {
                        long cost = RoadSpurCostMinor;
                        if (arterialOrder.PropPlacements.Count > 0 && state.BuiltPropClusters < MaxPropClustersPerPolity)
                        {
                            cost += PropClusterCostMinor;
                            state.BuiltPropClusters++;
                        }

                        if (!CanAfford(world, polity, cost))
                        {
                            cost = RoadSpurCostMinor;
                        }

                        PostSpend(world, polity, cost, "ai_arterial_corridor");
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + cost);
                        summary.BuildOrders.Add(arterialOrder);

                        state.BuiltRoadSpurs++;
                        if (reachedTarget)
                        {
                            state.HasArterialTarget = false;
                        }

                        state.LastExpansionDay = currentDay;
                        didAction = true;
                    }
                    else
                    {
                        // Target unreachable or already reached
                        state.HasArterialTarget = false;
                    }
                }

                // 5. Priority B: Frontier Site (Stage 3 -> 4 FOB or SupplyDepot on connected frontier tile)
                SiteType outpostType = (!allowBorderContact || state.Personality == PolityPersonality.Mercantile)
                    ? SiteType.SupplyDepot
                    : SiteType.FOB;

                if (!didAction
                    && state.DevelopmentStage == 3
                    && !state.HasArterialTarget
                    && siteCount < siteCap
                    && CanCreateNonHqWorldSite(world, outpostType)
                    && CanAffordWithReserve(world, polity, OutpostCostMinor)
                    && TryPickFrontierSiteTile(world, polity, state, allowBorderContact, isLandTile, out TileCoord frontierTile))
                {
                    PostSpend(world, polity, OutpostCostMinor, "ai_stage4_frontier_outpost");
                    summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + OutpostCostMinor);

                    BaseSiteState createdSite = CreateFrontierSite(world, grid, polity, frontierTile, outpostType);
                    summary.SitesBuilt++;

                    SettlementBuildOrder fortOrder = EmitStarterCampOrder(world, grid, polity, createdSite, state);
                    if (fortOrder != null)
                    {
                        summary.BuildOrders.Add(fortOrder);
                    }

                    state.DevelopmentStage = 4;
                    state.LastExpansionDay = currentDay;
                    summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                    didAction = true;
                }

                // 6. Priority C: Expand HQ connected town street grid + street-front architectural buildings.
                // Town blocks are driven by the HQ target and live capacity, never by BuiltRoadSpurs parity:
                // an odd spur count used to leave a permanent "want" that could never be satisfied.
                bool wantTownBlock = state.BuiltHqBlocks < targetHqBlocks;
                if (!didAction
                    && wantTownBlock
                    && state.BuiltRoadSpurs < roadSpurCap
                    && state.RoadGraph.EdgeCount < ResolveRoadSegmentCap(polity))
                {
                    long blockCost = RoadSpurCostMinor + PropClusterCostMinor;
                    if (CanAffordWithReserve(world, polity, blockCost))
                    {
                        SettlementBuildOrder townOrder = BuildConnectedTownExpansionOrder(grid, polity, state, isLandTile);
                        if (townOrder != null && townOrder.RoadSegments.Count > 0)
                        {
                            PostSpend(world, polity, blockCost, "ai_town_grid_block");
                            summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + blockCost);
                            summary.BuildOrders.Add(townOrder);

                            state.BuiltRoadSpurs++;
                            state.BuiltHqBlocks++;
                            if (state.BuiltPropClusters < MaxPropClustersPerPolity)
                            {
                                state.BuiltPropClusters++;
                            }

                            if (state.DevelopmentStage < 2)
                            {
                                state.DevelopmentStage = 2;
                            }

                            state.LastExpansionDay = currentDay;
                            didAction = true;
                        }
                    }
                }

                // 7. Priority D: Claim an adjacent dry frontier tile ($25,000) & start connected arterial push!
                if (!didAction
                    && state.DevelopmentStage >= 2
                    && polity.OwnedTiles.Count < MaxOwnedTilesPerPolity
                    && CanAffordWithReserve(world, polity, TileClaimCostMinor)
                    && TryPickExpansionTile(world, grid, polity, state, allowBorderContact, isLandTile, out TileCoord chosen))
                {
                    PostSpend(world, polity, TileClaimCostMinor, "ai_claim_tile:" + chosen.X + "," + chosen.Y);
                    summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + TileClaimCostMinor);

                    polity.OwnedTiles.Add(chosen);
                    summary.TilesClaimed++;

                    // Immediately start pushing a connected arterial road from the polity's road graph toward chosen!
                    if (state.BuiltRoadSpurs < roadSpurCap
                        && state.RoadGraph.EdgeCount < roadSegmentCap
                        && CanAfford(world, polity, RoadSpurCostMinor))
                    {
                        SettlementBuildOrder pushOrder = BuildConnectedArterialStepOrder(
                            grid,
                            polity,
                            state,
                            chosen,
                            isLandTile,
                            out bool reachedNow);

                        if (pushOrder != null && pushOrder.RoadSegments.Count > 0)
                        {
                            PostSpend(world, polity, RoadSpurCostMinor, "ai_arterial_start");
                            summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + RoadSpurCostMinor);
                            summary.BuildOrders.Add(pushOrder);
                            state.BuiltRoadSpurs++;
                            if (state.BuiltPropClusters < MaxPropClustersPerPolity && pushOrder.PropPlacements.Count > 0)
                            {
                                state.BuiltPropClusters++;
                            }

                            state.HasArterialTarget = !reachedNow;
                            state.ArterialTargetTile = chosen;
                        }
                    }

                    if (state.DevelopmentStage < 3)
                    {
                        state.DevelopmentStage = 3;
                    }

                    state.LastExpansionDay = currentDay;
                    didAction = true;
                }

                // 8. Fallback: If Stage 3 couldn't claim or place a frontier site (e.g., island/tiny map), advance to Stage 4 diplomacy
                if (!didAction && state.DevelopmentStage == 3 && daysSinceLast >= 4)
                {
                    state.DevelopmentStage = 4;
                    state.LastExpansionDay = currentDay;
                    summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                }
                else if (state.DevelopmentStage >= 4 && (didAction || daysSinceLast >= 5))
                {
                    summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                }

                // 9. Continuous growth after Stage 4: mature polities keep adding
                //    connected district rings, industrial/logistics yards and border
                //    fortifications instead of freezing at a fixed cap.
                // Also allows a Stage 2/3 polity with maxed road spurs to keep claiming land
                // and creating frontier sites instead of stalling at StarterCamp + RoadSpurs.
                bool hasGrowthCapacity = state.BuiltRoadSpurs < roadSpurCap
                    && state.RoadGraph.EdgeCount < roadSegmentCap;
                if (state.DevelopmentStage >= 2
                    && hasGrowthCapacity
                    && !didAction
                    && CanAffordWithReserve(world, polity, RoadSpurCostMinor + PropClusterCostMinor))
                {
                    SettlementBuildOrder growth = EmitContinuousGrowthOrder(
                        world, grid, polity, state, isLandTile, currentDay);
                    if (growth != null && growth.RoadSegments.Count > 0)
                    {
                        long growthCost = RoadSpurCostMinor + PropClusterCostMinor;
                        PostSpend(world, polity, growthCost, "ai_continuous_growth_ring");
                        summary.TotalSpendPostedMinor = checked(summary.TotalSpendPostedMinor + growthCost);
                        summary.BuildOrders.Add(growth);
                        // EmitContinuousGrowthOrder already increments BuiltHqBlocks exactly once
                        // on success. Incrementing here double-counted every mature ring.
                        state.LastExpansionDay = currentDay;
                        summary.TreatiesSigned += EvaluateInterAiDiplomacy(world, polity, state, effectiveSettings);
                    }
                    else
                    {
                        // Avoid churning every day when continuous growth cannot place new edges/buildings.
                        state.LastExpansionDay = currentDay;
                    }
                }
            }

            world.Ledger.AssertInvariants();
            return summary;
        }

        private static int ResolveExpansionCadenceDays(PolitySettlementState state)
        {
            bool foundingRush = state.DevelopmentStage < 4;
            if (foundingRush)
            {
                return state.Personality == PolityPersonality.Fortifier ? 2 : 1;
            }

            return (state.Personality == PolityPersonality.Expansionist || state.Personality == PolityPersonality.Raider)
                ? 2
                : 3;
        }

        private static int ResolveTargetHqBlocksBeforeClaim(PolityPersonality personality)
        {
            switch (personality)
            {
                case PolityPersonality.Expansionist:
                case PolityPersonality.Raider:
                    return 2;
                case PolityPersonality.Fortifier:
                    return 3;
                default: // Mercantile builds dense core town grid first
                    return 4;
            }
        }

        // Hard caps scale with a polity's real wealth and size so a thriving AI never
        // perma-stops simply because it hit a fixed constant. Treasury is in minor units;
        // owned tiles are the population footprint proxy available in the host-neutral model.
        private static int ResolveRoadSpurCap(PolityState polity)
        {
            int wealthSteps = polity == null ? 0 : (int)Math.Min(4L, Math.Max(0L, polity.TreasuryMinor / 75000L));
            int populationSteps = polity == null ? 0 : Math.Min(4, Math.Max(0, polity.OwnedTiles.Count / 4));
            return MaxRoadSpursPerPolity + wealthSteps * 4 + populationSteps * 4;
        }

        public static int ResolveRoadSegmentCap(PolityState polity)
        {
            int wealthSteps = polity == null ? 0 : (int)Math.Min(4L, Math.Max(0L, polity.TreasuryMinor / 75000L));
            int populationSteps = polity == null ? 0 : Math.Min(4, Math.Max(0, polity.OwnedTiles.Count / 4));
            return MaxRoadSegmentsPerPolity + wealthSteps * 8 + populationSteps * 8;
        }

        /// <summary>
        /// Non-HQ site capacity scales with territory and treasury. Always clamped below
        /// the global save-format world site ceiling so a thriving AI cannot leak sites
        /// into an unloadable save.
        /// </summary>
        public static int ResolveSiteCap(PolityState polity)
        {
            int wealthSteps = polity == null ? 0 : (int)Math.Min(3L, Math.Max(0L, polity.TreasuryMinor / 150000L));
            int populationSteps = polity == null ? 0 : Math.Min(3, Math.Max(0, polity.OwnedTiles.Count / 8));
            return Math.Min(MaxSitesPerPolity + wealthSteps + populationSteps, MaxWorldSites);
        }

        /// <summary>
        /// Continuous post-Stage-4 growth: emits a connected multi-ring district order
        /// (inner civic/commercial core, industrial/logistics, residential, outer
        /// fortification ring) so a mature polity never freezes. Returns null when the
        /// polity is at its infrastructure caps. Deterministic from polity id and state.
        /// </summary>
        public static SettlementBuildOrder EmitContinuousGrowthOrder(
            CivisWorldState world,
            TileGrid grid,
            PolityState polity,
            PolitySettlementState state,
            Func<TileCoord, bool> isLandTile = null,
            int currentDay = -1)
        {
            if (world == null || grid == null || polity == null || state == null)
            {
                return null;
            }

            SettlementBuildOrder order = BuildConnectedTownExpansionOrder(
                grid, polity, state, isLandTile ?? (t => true), useGrowthBudget: true);
            if (order == null || order.RoadSegments.Count == 0)
            {
                return null;
            }

            int ring = state.BuiltHqBlocks;
            int salt = (int)(polity.PolityId + (uint)ring * 7u);
            BuildingStyleKind outerStyle = state.Personality == PolityPersonality.Fortifier
                || state.Personality == PolityPersonality.Raider
                ? BuildingStyleKind.Fortification
                : BuildingStyleKind.Industrial;

            float cx = state.RoadGraph.OriginX;
            float cz = state.RoadGraph.OriginZ;
            float outerRadius = 48f + (ring % 4) * 22f;

            // Outer perimeter wall / guard tower / checkpoint ring.
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx + outerRadius, cz, 90f, 2, 1, 2, outerStyle));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx - outerRadius, cz, 270f, 2, 1, 2, outerStyle));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx, cz + outerRadius, 180f, 2, 1, 2, BuildingStyleKind.Fortification));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx, cz - outerRadius, 0f, 2, 1, 2, BuildingStyleKind.Fortification));

            // Industrial/logistics yard and residential infill tied to the new ring.
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx + 22f + (ring % 3) * 6f, cz + 22f, 90f, 3, 2, 2, BuildingStyleKind.Industrial));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                cx - 22f, cz - 22f - (ring % 3) * 6f, 270f, 2, 2, 3, BuildingStyleKind.Residential));

            if (order.BuildingPlacements.Count == 0)
            {
                return null;
            }

            order.OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                + ":growth_ring:" + ring.ToString(CultureInfo.InvariantCulture);
            order.ActivityLabel = "continuous_district_growth";
            state.BuiltRoadSpurs++;
            state.BuiltHqBlocks++;
            state.LastExpansionDay = currentDay >= 0 ? currentDay : (int)world.CurrentTick;
            return order;
        }

        private static SettlementBuildOrder BuildConnectedTownExpansionOrder(
            TileGrid grid,
            PolityState polity,
            PolitySettlementState state,
            Func<TileCoord, bool> isLandTile,
            bool useGrowthBudget = false)
        {
            int roadWidth = polity.Type == PolityType.Raider ? 6 : 12;
            int maxEdges = Math.Min(3, Math.Max(0, ResolveRoadSegmentCap(polity) - state.RoadGraph.EdgeCount));
            if (maxEdges <= 0)
            {
                return null;
            }

            int maxRadius = state.Personality == PolityPersonality.Mercantile ? 4 : 3;
            // Mature, wealthy polities extend the grid outward instead of freezing when
            // the original 3-4 block starter radius is fully connected.
            maxRadius = Math.Min(10, maxRadius + Math.Min(7, (int)Math.Max(0L, polity.TreasuryMinor / 5000000L)));
            int dirOffset = (int)(polity.PolityId + (uint)state.BuiltRoadSpurs) % 4;
            Func<PlannedPoint, bool> pointCheck = BuildPointValidator(grid, isLandTile);

            List<RoadGridEdge> newEdges = state.RoadGraph.ExtendConnectedTownBlock(
                maxRadiusBlocks: maxRadius,
                roadWidth: roadWidth,
                preferredDirOffset: dirOffset,
                maxNewEdges: maxEdges,
                isPointValid: pointCheck);

            if (newEdges.Count == 0)
            {
                return null;
            }

            PlannedRoadSegment firstSeg = state.RoadGraph.EdgeToRoadSegment(newEdges[0]);
            float midX = (firstSeg.X0 + firstSeg.X1) * 0.5f;
            float midZ = (firstSeg.Z0 + firstSeg.Z1) * 0.5f;
            TileCoord tile = grid.WorldToTile(new Vec3(midX, 0f, midZ));

            var order = new SettlementBuildOrder
            {
                OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                    + ":town_block:" + state.BuiltRoadSpurs.ToString(CultureInfo.InvariantCulture),
                PolityId = polity.PolityId,
                SiteId = polity.HqSiteId,
                Kind = SettlementOrderKind.RoadSpur,
                Tile = tile,
                CenterX = midX,
                CenterZ = midZ,
                IsAnchorSeedOrder = false,
                ActivityLabel = "Expanding " + polity.Name + " Streets"
            };

            for (int i = 0; i < newEdges.Count; i++)
            {
                PlannedRoadSegment seg = state.RoadGraph.EdgeToRoadSegment(newEdges[i]);
                order.RoadSegments.Add(seg);
                AddStreetFrontBuildingsForSegment(order, state, seg, state.BuiltRoadSpurs + i, isFrontier: false);
            }

            // Add 2 structural props near the newly paved street block
            AddStreetCourtyardProps(order, firstSeg, count: 2);

            // Fortifiers & Raiders occasionally enclose new blocks with corner security fences
            if (state.Personality == PolityPersonality.Fortifier || state.Personality == PolityPersonality.Raider)
            {
                AddSideFenceAlongSegment(order, firstSeg);
            }

            return order;
        }

        private static SettlementBuildOrder BuildConnectedArterialStepOrder(
            TileGrid grid,
            PolityState polity,
            PolitySettlementState state,
            TileCoord targetTile,
            Func<TileCoord, bool> isLandTile,
            out bool reachedTarget)
        {
            reachedTarget = false;
            int roadWidth = polity.Type == PolityType.Raider ? 6 : 12;
            int budget = Math.Max(0, ResolveRoadSegmentCap(polity) - state.RoadGraph.EdgeCount);
            if (budget <= 0)
            {
                return null;
            }

            RoadGridNode targetNode = state.RoadGraph.TileCenterNode(targetTile);
            Func<PlannedPoint, bool> pointCheck = BuildPointValidator(grid, isLandTile);

            int stepLimit = Math.Min(4, budget);
            List<RoadGridEdge> newEdges = state.RoadGraph.AdvanceArterialToward(
                targetNode,
                stepLimit,
                roadWidth,
                out reachedTarget,
                isPointValid: pointCheck);

            if (reachedTarget)
            {
                int remaining = Math.Max(0, ResolveRoadSegmentCap(polity) - state.RoadGraph.EdgeCount);
                if (remaining > 0)
                {
                    List<RoadGridEdge> districtCross = state.RoadGraph.PlanConnectedDistrictCross(
                        targetNode,
                        roadWidth,
                        Math.Min(4, remaining),
                        isPointValid: pointCheck);
                    newEdges.AddRange(districtCross);
                }
            }

            if (newEdges.Count == 0)
            {
                return null;
            }

            PlannedRoadSegment leadSeg = state.RoadGraph.EdgeToRoadSegment(newEdges[newEdges.Count - 1]);
            float cx = (leadSeg.X0 + leadSeg.X1) * 0.5f;
            float cz = (leadSeg.Z0 + leadSeg.Z1) * 0.5f;

            var order = new SettlementBuildOrder
            {
                OrderId = "p" + polity.PolityId.ToString(CultureInfo.InvariantCulture)
                    + ":arterial:" + targetTile.X.ToString(CultureInfo.InvariantCulture)
                    + "_" + targetTile.Y.ToString(CultureInfo.InvariantCulture)
                    + ":" + state.BuiltRoadSpurs.ToString(CultureInfo.InvariantCulture),
                PolityId = polity.PolityId,
                SiteId = 0,
                Kind = reachedTarget ? SettlementOrderKind.OutpostCluster : SettlementOrderKind.RoadSpur,
                Tile = targetTile,
                CenterX = cx,
                CenterZ = cz,
                IsAnchorSeedOrder = false,
                ActivityLabel = reachedTarget
                    ? ("Raising " + polity.Name + " District")
                    : ("Extending " + polity.Name + " Arterial")
            };

            for (int i = 0; i < newEdges.Count; i++)
            {
                PlannedRoadSegment seg = state.RoadGraph.EdgeToRoadSegment(newEdges[i]);
                order.RoadSegments.Add(seg);

                // Line roadside hubs and district arrival streets with aligned buildings
                if (reachedTarget || (i == newEdges.Count - 1))
                {
                    AddStreetFrontBuildingsForSegment(order, state, seg, state.BuiltRoadSpurs + i, isFrontier: true);
                }
            }

            if (reachedTarget)
            {
                PlannedPoint hub = state.RoadGraph.NodeToWorld(targetNode);
                AddOutpostBuildings(order, state, hub.X, hub.Z, isFortified: state.Personality == PolityPersonality.Fortifier || state.Personality == PolityPersonality.Raider);
                AddStreetCourtyardProps(order, leadSeg, count: 2);
            }
            else
            {
                AddStreetCourtyardProps(order, leadSeg, count: 1);
            }

            return order;
        }

        private static void AddStarterTownBuildings(
            SettlementBuildOrder order,
            PolitySettlementState state,
            float cx,
            float cz,
            bool isRaider)
        {
            // Place 10-12 unmistakable architectural buildings neatly inside the 4 quadrants of the 2x2 starter grid,
            // setback 17-20m from road centerlines (0, ±64m) and rotated cleanly parallel to streets!
            // Quadrant centers are at (±32, ±32); street lines are at x = -64, 0, +64 and z = -64, 0, +64.
            var planned = new List<PlannedBuildingPlacement>(12)
            {
                // NE Quadrant (HQ Command Core): HQ Command Hall + Civic Annex
                new PlannedBuildingPlacement(cx + 22f, cz + 22f, 180f, 3, 2, isRaider ? 2 : 4, BuildingStyleKind.CivicHq),
                new PlannedBuildingPlacement(cx + 44f, cz + 22f, 270f, 2, 2, isRaider ? 2 : 3, BuildingStyleKind.Commercial),
                new PlannedBuildingPlacement(cx + 22f, cz + 44f, 0f,   2, 2, isRaider ? 1 : 2, BuildingStyleKind.Residential),

                // NW Quadrant (Commercial / Supply District)
                new PlannedBuildingPlacement(cx - 22f, cz + 22f, 180f, 3, 2, isRaider ? 2 : 3, BuildingStyleKind.Commercial),
                new PlannedBuildingPlacement(cx - 44f, cz + 22f, 90f,  2, 2, isRaider ? 1 : 2, BuildingStyleKind.Industrial),
                new PlannedBuildingPlacement(cx - 22f, cz + 44f, 0f,   2, 2, 2, BuildingStyleKind.Residential),

                // SE Quadrant (Industrial Warehouses / Logistics)
                new PlannedBuildingPlacement(cx + 22f, cz - 22f, 0f,   3, 2, isRaider ? 1 : 2, BuildingStyleKind.Industrial),
                new PlannedBuildingPlacement(cx + 44f, cz - 22f, 270f, 2, 2, isRaider ? 1 : 2, BuildingStyleKind.Industrial),
                new PlannedBuildingPlacement(cx + 22f, cz - 44f, 180f, 2, 1, 2, BuildingStyleKind.Residential),

                // SW Quadrant (Residential / Garrison Quarters)
                new PlannedBuildingPlacement(cx - 22f, cz - 22f, 0f,   2, 2, isRaider ? 2 : 3, isRaider ? BuildingStyleKind.Fortification : BuildingStyleKind.Residential),
                new PlannedBuildingPlacement(cx - 44f, cz - 22f, 90f,  2, 2, 2, BuildingStyleKind.Residential)
            };

            if (!isRaider)
            {
                planned.Add(new PlannedBuildingPlacement(cx - 22f, cz - 44f, 180f, 2, 2, 2, BuildingStyleKind.Commercial));
            }

            for (int i = 0; i < planned.Count; i++)
            {
                AddBuildingIfUnderCap(order, state, planned[i]);
            }
        }

        private static void AddOutpostBuildings(
            SettlementBuildOrder order,
            PolitySettlementState state,
            float cx,
            float cz,
            bool isFortified)
        {
            BuildingStyleKind primaryStyle = isFortified ? BuildingStyleKind.Fortification : BuildingStyleKind.Industrial;
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(cx + 20f, cz + 20f, 180f, 3, 2, isFortified ? 3 : 2, primaryStyle));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(cx - 20f, cz + 20f, 180f, 2, 2, 2, BuildingStyleKind.Industrial));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(cx + 20f, cz - 20f, 0f,   2, 2, 2, BuildingStyleKind.Commercial));
            AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(cx - 20f, cz - 20f, 0f,   2, 1, 1, BuildingStyleKind.Residential));
        }

        private static void AddStreetFrontBuildingsForSegment(
            SettlementBuildOrder order,
            PolitySettlementState state,
            PlannedRoadSegment seg,
            int salt,
            bool isFrontier)
        {
            float dx = seg.X1 - seg.X0;
            float dz = seg.Z1 - seg.Z0;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len < 24f)
            {
                return;
            }

            float ux = dx / len;
            float uz = dz / len;
            float perpX = -uz;
            float perpZ = ux;

            // Parallel street yaw (0° for E-W streets, 90° for N-S streets)
            bool eastWest = Math.Abs(ux) >= Math.Abs(uz);
            float yawLeft = eastWest ? 180f : 90f;
            float yawRight = eastWest ? 0f : 270f;

            // Place 2 aligned buildings on opposite sides at t=0.35 and t=0.65 along the 64m block
            float[] tPositions = isFrontier ? new[] { 0.50f } : new[] { 0.34f, 0.66f };
            for (int i = 0; i < tPositions.Length; i++)
            {
                float px = seg.X0 + dx * tPositions[i];
                float pz = seg.Z0 + dz * tPositions[i];

                BuildingStyleKind styleA = PickBuildingStyle(state.Personality, salt + i * 2, isFrontier);
                BuildingStyleKind styleB = PickBuildingStyle(state.Personality, salt + i * 2 + 1, isFrontier);
                int floorsA = PickBuildingFloors(state.Personality, styleA, salt + i);
                int floorsB = PickBuildingFloors(state.Personality, styleB, salt + i + 3);

                AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                    px + perpX * BuildingRoadSetbackMeters,
                    pz + perpZ * BuildingRoadSetbackMeters,
                    yawLeft,
                    styleA == BuildingStyleKind.Industrial ? 3 : 2,
                    2,
                    floorsA,
                    styleA));

                AddBuildingIfUnderCap(order, state, new PlannedBuildingPlacement(
                    px - perpX * BuildingRoadSetbackMeters,
                    pz - perpZ * BuildingRoadSetbackMeters,
                    yawRight,
                    2,
                    2,
                    floorsB,
                    styleB));
            }
        }

        /// <summary>
        /// PR #15: public for regression tests. Rejects overlapping candidates BEFORE
        /// evicting the oldest building so invalid placements never destroy valid density.
        /// </summary>
        public static void AddBuildingIfUnderCap(
            SettlementBuildOrder order,
            PolitySettlementState state,
            PlannedBuildingPlacement candidate)
        {
            // PR #15: validate BEFORE eviction. The old order removed the oldest building
            // first, so an overlapping/rejected candidate silently evicted a valid building.
            for (int i = 0; i < state.BuiltBuildings.Count; i++)
            {
                PlannedBuildingPlacement existing = state.BuiltBuildings[i];
                float dx = existing.X - candidate.X;
                float dz = existing.Z - candidate.Z;
                if (dx * dx + dz * dz < 169f)
                {
                    return;
                }
            }

            if (state.BuiltBuildings.Count >= MaxBuildingsPerPolity)
            {
                // Continuous growth recycles the oldest non-core building only for a candidate
                // that passed validation and is actually being placed. Index 0 is the starter
                // HQ/core anchor and must never be evicted.
                if (state.BuiltBuildings.Count > 1)
                {
                    state.BuiltBuildings.RemoveAt(1);
                }
                else
                {
                    return;
                }
            }

            state.BuiltBuildings.Add(candidate);
            order.BuildingPlacements.Add(candidate);
        }

        private static BuildingStyleKind PickBuildingStyle(PolityPersonality personality, int salt, bool isFrontier)
        {
            int bucket = Math.Abs(salt) % 4;
            switch (personality)
            {
                case PolityPersonality.Mercantile:
                    if (bucket == 0) return BuildingStyleKind.Commercial;
                    if (bucket == 1) return BuildingStyleKind.Residential;
                    if (bucket == 2) return BuildingStyleKind.Commercial;
                    return BuildingStyleKind.Industrial;
                case PolityPersonality.Fortifier:
                    if (isFrontier || bucket == 0) return BuildingStyleKind.Fortification;
                    if (bucket == 1) return BuildingStyleKind.Industrial;
                    return BuildingStyleKind.Residential;
                case PolityPersonality.Raider:
                    return bucket == 0 ? BuildingStyleKind.Fortification : BuildingStyleKind.Industrial;
                default: // Expansionist
                    if (bucket == 0) return BuildingStyleKind.Residential;
                    if (bucket == 1) return BuildingStyleKind.Commercial;
                    if (bucket == 2) return BuildingStyleKind.Industrial;
                    return BuildingStyleKind.Residential;
            }
        }

        private static int PickBuildingFloors(PolityPersonality personality, BuildingStyleKind style, int salt)
        {
            if (style == BuildingStyleKind.Industrial)
            {
                return 1 + (Math.Abs(salt) % 2);
            }

            if (personality == PolityPersonality.Raider)
            {
                return 1 + (Math.Abs(salt) % 2);
            }

            if (style == BuildingStyleKind.CivicHq || style == BuildingStyleKind.Commercial)
            {
                return 2 + (Math.Abs(salt) % 3);
            }

            return 1 + (Math.Abs(salt) % 3);
        }

        private static void AddStreetCourtyardProps(SettlementBuildOrder order, PlannedRoadSegment seg, int count)
        {
            float dx = seg.X1 - seg.X0;
            float dz = seg.Z1 - seg.Z0;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len < 12f)
            {
                return;
            }

            float perpX = -dz / len;
            float perpZ = dx / len;
            float midX = (seg.X0 + seg.X1) * 0.5f;
            float midZ = (seg.Z0 + seg.Z1) * 0.5f;

            order.PropPlacements.Add(new PlannedPropPlacement(midX + perpX * 26f, midZ + perpZ * 26f, 0f, 2));
            if (count >= 2)
            {
                order.PropPlacements.Add(new PlannedPropPlacement(midX - perpX * 26f, midZ - perpZ * 26f, 180f, 1));
            }
        }

        private static void AddSideFenceAlongSegment(SettlementBuildOrder order, PlannedRoadSegment seg)
        {
            float dx = seg.X1 - seg.X0;
            float dz = seg.Z1 - seg.Z0;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len < 30f)
            {
                return;
            }

            float ux = dx / len;
            float uz = dz / len;
            float perpX = -uz;
            float perpZ = ux;

            var fence = new PlannedFencePolyline();
            fence.Points.Add(new PlannedPoint(seg.X0 + ux * 12f + perpX * 10f, seg.Z0 + uz * 12f + perpZ * 10f));
            fence.Points.Add(new PlannedPoint(seg.X1 - ux * 12f + perpX * 10f, seg.Z1 - uz * 12f + perpZ * 10f));
            order.FencePolylines.Add(fence);
        }

        private static Func<PlannedPoint, bool> BuildPointValidator(TileGrid grid, Func<TileCoord, bool> isLandTile)
        {
            float half = grid.WorldSizeMeters * 0.5f - 32f;
            return pt =>
            {
                if (pt.X < -half || pt.X > half || pt.Z < -half || pt.Z > half)
                {
                    return false;
                }

                if (isLandTile == null)
                {
                    return true;
                }

                TileCoord tile = grid.WorldToTile(new Vec3(pt.X, 0f, pt.Z));
                if (tile.X < 0 || tile.Y < 0 || tile.X >= grid.GridDimension || tile.Y >= grid.GridDimension)
                {
                    return false;
                }

                return isLandTile(tile);
            };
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
                        default:
                            score = 1000 - (distFromHq * 20) - (distFromCenter * 8);
                            break;
                    }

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
            PolitySettlementState state,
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
                // Strongly prefer tiles that are already connected to the polity's RoadGraph!
                bool hasRoadNode = state.RoadGraph != null && state.RoadGraph.ContainsNode(state.RoadGraph.TileCenterNode(tile));
                int roadBonus = hasRoadNode ? 400 : 0;
                int score = roadBonus + (distFromHq * 25) - Math.Min(minOtherDist, 20) * 15;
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

        private static bool CanAffordWithReserve(CivisWorldState world, PolityState polity, long amountMinor)
        {
            return CanAfford(world, polity, checked(amountMinor + ReserveTreasuryMinor));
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
