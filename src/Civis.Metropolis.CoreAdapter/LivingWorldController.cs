using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Host-neutral M1/M1.5 Living World orchestrator owning CivisWorldState, TileGrid,
    /// MapBoundsSnapshot, ModernDataPack, GodSandboxSettings, and per-polity physical
    /// settlement development state (PolityDevelopmentEngine).
    /// Zero Unity references; integer/basis-point math only in diplomacy & economy;
    /// neutral-by-default neighboring polities with zero scripted wave timers.
    /// </summary>
    public sealed class LivingWorldController
    {
        public const uint PlayerPolityId = 1;
        public const uint NeutralOwnerId = 0;
        public const long DefaultPlayerTreasuryMinor = 100000000L;
        public const long DefaultNeighborTreasuryMinor = 200000L;
        private const string PlayerColorHex = "#2563EB";
        private const string RaiderColorHex = "#DC2626";
        private const string RebelColorHex = "#E53E3E";

        private static readonly string[] FallbackPalette =
        {
            "#2B6CB0",
            "#2C7A7B",
            "#975A16",
            "#4A5568",
            "#6B46C1",
            "#2F855A",
            "#B7791F",
            "#9B2C2C"
        };

        private readonly Dictionary<uint, PolitySettlementState> _settlementStates =
            new Dictionary<uint, PolitySettlementState>();
        private readonly List<SettlementBuildOrder> _pendingBuildOrders =
            new List<SettlementBuildOrder>();

        private long _commandSeq;
        private ulong _worldSeed;

        public CivisWorldState World { get; private set; }
        public TileGrid Grid { get; private set; }
        public MapBoundsSnapshot Bounds { get; private set; }
        public ModernDataPack Pack { get; private set; }
        public GodSandboxSettings SandboxSettings { get; private set; } = new GodSandboxSettings();
        public IReadOnlyDictionary<uint, PolitySettlementState> SettlementStates => _settlementStates;
        public IReadOnlyList<SettlementBuildOrder> PendingBuildOrders => _pendingBuildOrders;
        public int DayCount => World == null ? 0 : (int)(World.CurrentTick / CivisConstants.DiplomacyCadenceTicks);
        public bool IsInitialized => World != null && Grid != null && Bounds != null;

        /// <summary>
        /// Seeds a brand-new Living World:
        /// - Player polity (id=1) centered around the world origin tile with a physical MainHQ and cluster.
        /// - Neutral-by-default neighboring polities from pack.PolityArchetypes placed cleanly along
        ///   outer map perimeter tiles (works dynamically for 8.192 km vanilla 16x16 and 27.648 km Meridian 54x54).
        /// - Emits immediate Stage 0 -> 1 Starter Camp build orders for every neighboring polity HQ.
        /// </summary>
        public void InitializeNewWorld(
            MapBoundsSnapshot bounds,
            ModernDataPack pack,
            ulong seed,
            string cityId = "citystate-metropolis-city",
            GodSandboxSettings sandboxSettings = null)
        {
            if (bounds == null)
            {
                throw new ArgumentNullException(nameof(bounds));
            }

            if (pack == null)
            {
                throw new ArgumentNullException(nameof(pack));
            }

            Bounds = bounds;
            Pack = pack;
            _worldSeed = seed;
            SandboxSettings = sandboxSettings != null ? sandboxSettings.Clone() : new GodSandboxSettings();
            Grid = bounds.CreateTileGrid(MapBoundsSnapshot.DefaultTileSizeMeters);
            _commandSeq = 0;
            _settlementStates.Clear();
            _pendingBuildOrders.Clear();

            var world = new CivisWorldState();
            // Remove core's default PolityId=0 genesis state so id=0 is strictly Neutral/Unclaimed
            // and Player is id=1.
            world.Polities.Clear();
            world.Sites.Clear();
            world.Relations.Clear();
            world.Units.Clear();
            world.Ledger.Clear();
            world.Events.Clear();

            world.CityId = string.IsNullOrWhiteSpace(cityId) ? "citystate-metropolis-city" : cityId;
            world.WorldSizeMeters = bounds.WorldSizeMeters;
            world.GridDimension = Grid.GridDimension;
            world.CurrentTick = 0;
            World = world;

            int dim = Grid.GridDimension;
            TileCoord originTile = Grid.WorldToTile(new Vec3(0f, 0f, 0f));

            // 1. Seed Player polity (id=1) at map center
            PolityFlags playerFlags = PolityFlags.TradeEnabled;
            if (SandboxSettings.GodInfiniteSupply)
            {
                playerFlags |= PolityFlags.InfiniteSupply;
            }

            PolityState player = SpawnPolityInternal(
                explicitPolityId: PlayerPolityId,
                name: "Player Metropolis",
                polityType: PolityType.Player,
                tile: originTile,
                colorHex: PlayerColorHex,
                aggressionBp: 2500,
                treasuryMinor: DefaultPlayerTreasuryMinor,
                flags: playerFlags,
                cultureSeed: DeriveCultureSeed(seed, PlayerPolityId));

            int playerClusterRadius = dim >= 8 ? 1 : 0;
            ClaimCluster(player.PolityId, originTile, playerClusterRadius, allowOverwrite: false);

            PolitySettlementState playerState = PolityDevelopmentEngine.EnsureState(_settlementStates, player);
            playerState.DevelopmentStage = 1;
            playerState.MarkSiteBuilt(player.HqSiteId);

            // 2. Seed neutral-by-default neighboring polities from pack along the outer perimeter
            IReadOnlyList<PolityArchetypeDefinition> archetypes = pack.PolityArchetypes;
            if (archetypes != null && archetypes.Count > 0)
            {
                List<TileCoord> perimeterAnchors = ComputePerimeterAnchors(dim, archetypes.Count, seed);
                int neighborClusterRadius = dim >= 10 ? 1 : 0;

                for (int i = 0; i < archetypes.Count; i++)
                {
                    PolityArchetypeDefinition arch = archetypes[i];
                    TileCoord anchor = perimeterAnchors[i];

                    // Respect neutral-by-default invariant: non-raider pack archetypes spawn as neutral Lords
                    bool isRaider = string.Equals(arch.DefaultPosture, "raider", StringComparison.OrdinalIgnoreCase);
                    PolityFlags flags = PolityFlags.TradeEnabled;
                    if (SandboxSettings.AiAutonomyEnabled)
                    {
                        flags |= PolityFlags.AiEnabled;
                    }

                    if (SandboxSettings.GodInfiniteSupply)
                    {
                        flags |= PolityFlags.InfiniteSupply;
                    }

                    uint nextExpectedId = PlayerPolityId + 1u + (uint)i;
                    PolityState neighbor = SpawnPolityInternal(
                        explicitPolityId: 0,
                        name: arch.Name,
                        polityType: isRaider ? PolityType.Raider : PolityType.Lord,
                        tile: anchor,
                        colorHex: string.IsNullOrWhiteSpace(arch.ColorHex) ? FallbackPalette[i % FallbackPalette.Length] : arch.ColorHex,
                        aggressionBp: ContractMath.Clamp(arch.AggressionBp, 0, CivisConstants.BasisPointsMax),
                        treasuryMinor: DefaultNeighborTreasuryMinor,
                        flags: flags,
                        cultureSeed: DeriveCultureSeed(seed, nextExpectedId));

                    ClaimCluster(
                        neighbor.PolityId,
                        anchor,
                        neighborClusterRadius,
                        allowOverwrite: false,
                        minDistanceFromPlayerCenter: playerClusterRadius + 2,
                        playerOrigin: originTile);

                    PolitySettlementState neighborState = PolityDevelopmentEngine.EnsureState(_settlementStates, neighbor, arch);
                    QueueStarterOrderIfNeeded(neighbor, neighbor.HqSiteId, neighborState);
                }
            }

            EnsureAllPairwiseRelationsInitialized();
            World.Ledger.AssertInvariants();
        }

        /// <summary>
        /// Attaches this controller to a restored CivisWorldState from persistence.
        /// Restores PolitySettlementState records so already-built camps/sites are never duplicated on reload.
        /// </summary>
        public void AttachExistingWorld(
            CivisWorldState world,
            MapBoundsSnapshot bounds,
            ModernDataPack pack,
            GodSandboxSettings sandboxSettings = null,
            IEnumerable<PolitySettlementState> settlementStates = null)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (bounds == null)
            {
                throw new ArgumentNullException(nameof(bounds));
            }

            World = world;
            Bounds = bounds;
            Pack = pack;
            SandboxSettings = sandboxSettings != null ? sandboxSettings.Clone() : new GodSandboxSettings();
            Grid = bounds.CreateTileGrid(MapBoundsSnapshot.DefaultTileSizeMeters);
            World.WorldSizeMeters = bounds.WorldSizeMeters;
            World.GridDimension = Grid.GridDimension;
            _commandSeq = World.Commands.Revision;

            _settlementStates.Clear();
            _pendingBuildOrders.Clear();

            if (settlementStates != null)
            {
                foreach (PolitySettlementState st in settlementStates)
                {
                    if (st != null && World.Polities.ContainsKey(st.PolityId))
                    {
                        _settlementStates[st.PolityId] = st.Clone();
                    }
                }
            }

            // Ensure every loaded polity has a settlement state; if none was persisted (e.g., M0/M1 save upgrade),
            // emit starter orders for unbuilt non-player HQs once.
            foreach (PolityState polity in World.Polities.Values)
            {
                PolitySettlementState state = PolityDevelopmentEngine.EnsureState(_settlementStates, polity);
                if (polity.PolityId == PlayerPolityId)
                {
                    state.DevelopmentStage = Math.Max(state.DevelopmentStage, 1);
                    state.MarkSiteBuilt(polity.HqSiteId);
                }
                else
                {
                    QueueStarterOrderIfNeeded(polity, polity.HqSiteId, state);
                }
            }

            EnsureAllPairwiseRelationsInitialized();
        }

        public List<SettlementBuildOrder> DrainPendingBuildOrders()
        {
            if (_pendingBuildOrders.Count == 0)
            {
                return new List<SettlementBuildOrder>();
            }

            var copy = new List<SettlementBuildOrder>(_pendingBuildOrders);
            _pendingBuildOrders.Clear();
            return copy;
        }

        public List<PolitySettlementState> SnapshotSettlementStates()
        {
            var list = new List<PolitySettlementState>(_settlementStates.Count);
            var ids = new List<uint>(_settlementStates.Keys);
            ids.Sort();
            for (int i = 0; i < ids.Count; i++)
            {
                list.Add(_settlementStates[ids[i]].Clone());
            }

            return list;
        }

        /// <summary>
        /// Locks the host's first resolved flat-dry world anchor shift (dx, dz) into the polity's
        /// connected RoadGraph, BuiltBuildings, and HQ WorldPosition so every subsequent road
        /// segment shares exact world endpoints with zero drift across days and save reloads.
        /// </summary>
        public void ApplyPolityAnchorShift(uint polityId, float dx, float dz)
        {
            if (World == null || !_settlementStates.TryGetValue(polityId, out PolitySettlementState state))
            {
                return;
            }

            if (state.RoadGraph == null)
            {
                state.RoadGraph = new PolityRoadGraph();
            }

            if (state.RoadGraph.AnchorResolved)
            {
                return;
            }

            state.RoadGraph.ApplyAnchorOffset(dx, dz);

            if ((dx != 0f || dz != 0f) && state.BuiltBuildings != null)
            {
                for (int i = 0; i < state.BuiltBuildings.Count; i++)
                {
                    state.BuiltBuildings[i] = state.BuiltBuildings[i].Shifted(dx, dz);
                }
            }

            if ((dx != 0f || dz != 0f)
                && World.Polities.TryGetValue(polityId, out PolityState polity)
                && World.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
            {
                hq.WorldPosition = new Vec3(hq.WorldPosition.X + dx, hq.WorldPosition.Y, hq.WorldPosition.Z + dz);
            }
        }

        public BuildPermissionResult EvaluateBuildPermission(uint actorPolityId, float worldX, float worldZ)
        {
            EnsureInitialized();
            return TerritoryBuildPolicy.EvaluateBuildPermission(
                World,
                Grid,
                actorPolityId,
                worldX,
                worldZ,
                SandboxSettings.TerritoryEnforcement);
        }

        /// <summary>
        /// Legitimate tile claiming: requires adjacency to an owned tile (or first tile),
        /// unclaimed (owner == 0), dry land, and pays integer cost from CivisLedger.
        /// </summary>
        public bool TryClaimAdjacentTile(uint polityId, TileCoord tile, out long costMinor, out string reason)
        {
            return TryClaimAdjacentTile(polityId, tile, isLandTile: null, chargeCivisLedger: true, out costMinor, out reason);
        }

        public bool TryClaimAdjacentTile(
            uint polityId,
            TileCoord tile,
            Func<TileCoord, bool> isLandTile,
            bool chargeCivisLedger,
            out long costMinor,
            out string reason)
        {
            EnsureInitialized();
            costMinor = TerritoryBuildPolicy.ComputeTileClaimCost(World, polityId);

            if (!World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                reason = "Unknown polity #" + polityId.ToString(CultureInfo.InvariantCulture) + ".";
                return false;
            }

            if (!IsTileInBounds(tile))
            {
                reason = "Tile " + tile + " is out of map bounds.";
                return false;
            }

            if (isLandTile != null && !isLandTile(tile))
            {
                reason = "Cannot claim underwater or unbuildable tile " + tile + ".";
                return false;
            }

            uint currentOwner = GetTileOwner(tile);
            if (currentOwner == polityId)
            {
                reason = "Tile " + tile + " is already in your territory.";
                return false;
            }

            if (currentOwner != NeutralOwnerId)
            {
                string ownerName = World.Polities.TryGetValue(currentOwner, out PolityState ownerPolity)
                    ? ownerPolity.Name
                    : ("Polity #" + currentOwner.ToString(CultureInfo.InvariantCulture));
                reason = "Tile " + tile + " belongs to " + ownerName + ".";
                return false;
            }

            if (!TerritoryBuildPolicy.IsAdjacentToPolity(polity, tile))
            {
                reason = "Tile " + tile + " must be adjacent to your existing territory.";
                return false;
            }

            if (chargeCivisLedger && costMinor > 0L)
            {
                string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
                long cash = World.Ledger.Balance(ownerKey, "cash");
                if (cash < costMinor || polity.TreasuryMinor < costMinor)
                {
                    reason = "Insufficient funds to claim tile " + tile + " (need $"
                        + costMinor.ToString("N0", CultureInfo.InvariantCulture) + ").";
                    return false;
                }

                World.Ledger.Post(
                    ownerKey,
                    "expense",
                    "cash",
                    costMinor,
                    "claim_tile:" + tile.X + "," + tile.Y,
                    World.CurrentTick);
                polity.TreasuryMinor = World.Ledger.Balance(ownerKey, "cash");
                World.Ledger.AssertInvariants();
            }

            PaintTile(tile, polityId);
            reason = "Claimed frontier tile " + tile + " for $" + costMinor.ToString("N0", CultureInfo.InvariantCulture) + ".";
            return true;
        }

        /// <summary>
        /// Auto-claims every tile containing existing player lots, roads, or props on first attach
        /// so pre-existing cities (e.g. Praxis_CivisTest) start 100% inside Player borders.
        /// </summary>
        public int SeedPlayerTerritoryFromPositions(IEnumerable<(float x, float z)> existingPositions)
        {
            EnsureInitialized();
            if (existingPositions == null || !World.Polities.TryGetValue(PlayerPolityId, out PolityState player))
            {
                return 0;
            }

            var foreignHqTiles = new HashSet<TileCoord>();
            foreach (PolityState other in World.Polities.Values)
            {
                if (other.PolityId != PlayerPolityId
                    && World.Sites.TryGetValue(other.HqSiteId, out BaseSiteState hq))
                {
                    foreignHqTiles.Add(hq.Tile);
                }
            }

            float half = Grid.WorldSizeMeters * 0.5f;
            int newlyClaimed = 0;

            foreach ((float x, float z) pos in existingPositions)
            {
                if (pos.x < -half || pos.x > half || pos.z < -half || pos.z > half)
                {
                    continue;
                }

                TileCoord tile = Grid.WorldToTile(new Vec3(pos.x, 0f, pos.z));
                if (!IsTileInBounds(tile) || player.OwnedTiles.Contains(tile))
                {
                    continue;
                }

                if (foreignHqTiles.Contains(tile))
                {
                    continue;
                }

                RemoveTileFromOtherPolities(tile, PlayerPolityId);
                if (player.OwnedTiles.Add(tile))
                {
                    newlyClaimed++;
                }
            }

            return newlyClaimed;
        }

        public bool IsTileInBounds(TileCoord tile)
        {
            return Grid != null
                && tile.X >= 0
                && tile.Y >= 0
                && tile.X < Grid.GridDimension
                && tile.Y < Grid.GridDimension;
        }

        public uint GetTileOwner(TileCoord tile)
        {
            if (World == null)
            {
                return NeutralOwnerId;
            }

            foreach (PolityState p in World.Polities.Values)
            {
                if (p.OwnedTiles.Contains(tile))
                {
                    return p.PolityId;
                }
            }

            return NeutralOwnerId;
        }

        public BaseSiteState GetSiteAtTile(TileCoord tile)
        {
            if (World == null)
            {
                return null;
            }

            foreach (BaseSiteState site in World.Sites.Values)
            {
                if (site.Tile.Equals(tile))
                {
                    return site;
                }
            }

            return null;
        }

        /// <summary>
        /// WorldBox God Command: spawn a new polity with a physical HQ (or RaiderCamp) at <paramref name="tile"/>.
        /// Immediately queues a Starter Camp physical build order.
        /// </summary>
        public PolityState SpawnPolity(string name, string archetypeId, TileCoord tile, bool isRaider = false)
        {
            EnsureInitialized();
            ValidateTileInBounds(tile);

            PolityArchetypeDefinition arch = FindArchetype(archetypeId);
            string resolvedName = !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : (arch != null ? arch.Name : (isRaider ? "Raider Warband" : "Free Polity"));

            string colorHex = isRaider
                ? RaiderColorHex
                : (arch != null && !string.IsNullOrWhiteSpace(arch.ColorHex)
                    ? arch.ColorHex
                    : FallbackPalette[World.Polities.Count % FallbackPalette.Length]);

            int aggressionBp = isRaider
                ? 8500
                : (arch != null ? arch.AggressionBp : SandboxSettings.AggressionBp);

            PolityFlags flags = PolityFlags.TradeEnabled;
            if (SandboxSettings.AiAutonomyEnabled)
            {
                flags |= PolityFlags.AiEnabled;
            }

            if (SandboxSettings.GodInfiniteSupply)
            {
                flags |= PolityFlags.InfiniteSupply;
            }

            // Ensure tile exclusivity before spawning
            RemoveTileFromAllPolities(tile);

            uint seedTag = World.NextPolityId;
            PolityState created = SpawnPolityInternal(
                explicitPolityId: 0,
                name: resolvedName,
                polityType: isRaider ? PolityType.Raider : PolityType.Lord,
                tile: tile,
                colorHex: colorHex,
                aggressionBp: ContractMath.Clamp(aggressionBp, 0, CivisConstants.BasisPointsMax),
                treasuryMinor: DefaultNeighborTreasuryMinor,
                flags: flags,
                cultureSeed: DeriveCultureSeed(_worldSeed, seedTag));

            PolitySettlementState state = PolityDevelopmentEngine.EnsureState(_settlementStates, created, arch);
            QueueStarterOrderIfNeeded(created, created.HqSiteId, state);
            EnsureAllPairwiseRelationsInitialized();
            return created;
        }

        /// <summary>
        /// WorldBox God Command: place a physical BaseSite (HQ, FOB, SupplyDepot, Airfield, NavalBase, RaiderCamp, etc.).
        /// Queues a physical fortification/camp build order for non-player sites (and FOBs).
        /// </summary>
        public BaseSiteState SpawnSite(uint polityId, SiteType siteType, TileCoord tile, string siteName = null)
        {
            EnsureInitialized();
            ValidatePolityExists(polityId, nameof(polityId));
            ValidateTileInBounds(tile);

            if (!PolityDevelopmentEngine.CanCreateNonHqWorldSite(World, siteType))
            {
                throw new InvalidOperationException(
                    "Cannot spawn " + siteType + ": world site cap "
                    + PolityDevelopmentEngine.MaxWorldSites + " reached.");
            }

            // Keep tile ownership exclusive to the site's owning polity
            RemoveTileFromOtherPolities(tile, polityId);

            uint expectedSiteId = World.NextSiteId;
            while (World.Sites.ContainsKey(expectedSiteId))
            {
                expectedSiteId++;
            }

            var cmd = CreateGodCommand("god.place_base_site");
            cmd.SourcePolityId = polityId;
            cmd.SiteId = expectedSiteId;
            cmd.SiteType = siteType;
            cmd.TileX = tile.X;
            cmd.TileY = tile.Y;
            cmd.Name = string.IsNullOrWhiteSpace(siteName)
                ? FormatDefaultSiteName(World.Polities[polityId].Name, siteType, expectedSiteId)
                : siteName.Trim();
            cmd.PrefabId = "civis:" + siteType;

            AdmitOrThrow(cmd);

            BaseSiteState created = World.Sites[expectedSiteId];
            created.WorldPosition = Grid.TileToWorldCenter(tile);

            if (polityId != PlayerPolityId || siteType == SiteType.FOB || siteType == SiteType.RaiderCamp)
            {
                PolityState owner = World.Polities[polityId];
                PolitySettlementState state = PolityDevelopmentEngine.EnsureState(_settlementStates, owner);
                QueueStarterOrderIfNeeded(owner, created.SiteId, state);
            }

            return created;
        }

        /// <summary>
        /// WorldBox God Command: paint territory tile ownership (ownerPolityId == 0 unclaims/neutralizes the tile).
        /// </summary>
        public void PaintTile(TileCoord tile, uint ownerPolityId)
        {
            EnsureInitialized();
            ValidateTileInBounds(tile);

            if (ownerPolityId != NeutralOwnerId)
            {
                ValidatePolityExists(ownerPolityId, nameof(ownerPolityId));
            }

            var cmd = CreateGodCommand("god.paint_tile");
            cmd.TargetPolityId = ownerPolityId;
            cmd.TileX = tile.X;
            cmd.TileY = tile.Y;

            AdmitOrThrow(cmd);
        }

        /// <summary>
        /// WorldBox God Command: ignite an immediate conflict between two distinct polities.
        /// </summary>
        public DiplomaticRelationState WhisperOfWar(uint polityA, uint polityB)
        {
            EnsureInitialized();
            ValidateDistinctPolities(polityA, polityB);

            var cmd = CreateGodCommand("god.whisper_of_war");
            cmd.SourcePolityId = polityA;
            cmd.TargetPolityId = polityB;
            cmd.CasusBelli = CasusBelli.GodIntervention;
            cmd.WarGoalType = WarGoalType.AnnexTile;

            AdmitOrThrow(cmd);
            return World.GetOrCreateRelation(polityA, polityB);
        }

        /// <summary>
        /// WorldBox God Command: force immediate peace and reset border tension between two distinct polities.
        /// </summary>
        public DiplomaticRelationState ForcePeace(uint polityA, uint polityB)
        {
            EnsureInitialized();
            ValidateDistinctPolities(polityA, polityB);

            var cmd = CreateGodCommand("god.force_peace");
            cmd.SourcePolityId = polityA;
            cmd.TargetPolityId = polityB;

            AdmitOrThrow(cmd);
            return World.GetOrCreateRelation(polityA, polityB);
        }

        /// <summary>
        /// WorldBox God Command: trigger a local faction rebellion against <paramref name="targetPolityId"/>
        /// anchored at <paramref name="seedTile"/>. Rejects MainHQ tiles directly to preserve capital integrity.
        /// </summary>
        public PolityState TriggerRebellion(uint targetPolityId, TileCoord seedTile)
        {
            EnsureInitialized();
            ValidatePolityExists(targetPolityId, nameof(targetPolityId));
            ValidateTileInBounds(seedTile);

            PolityState target = World.Polities[targetPolityId];
            if (World.Sites.TryGetValue(target.HqSiteId, out BaseSiteState hqSite)
                && hqSite.Tile.Equals(seedTile))
            {
                throw new InvalidOperationException(
                    "Cannot trigger rebellion directly on polity " + targetPolityId + "'s MainHQ tile " + seedTile + ".");
            }

            // Core ApplyTriggerRebellion requires an existing non-MainHQ site owned by targetPolityId.
            BaseSiteState seedSite = FindNonHqSiteOwnedByAtTile(targetPolityId, seedTile);
            if (seedSite == null)
            {
                seedSite = SpawnSite(targetPolityId, SiteType.AuxBase, seedTile, target.Name + " Sector");
            }

            var existingIds = new HashSet<uint>(World.Polities.Keys);

            var cmd = CreateGodCommand("god.trigger_rebellion");
            cmd.SourcePolityId = targetPolityId;
            cmd.SiteId = seedSite.SiteId;
            cmd.TileX = seedTile.X;
            cmd.TileY = seedTile.Y;

            AdmitOrThrow(cmd);

            PolityState rebel = null;
            foreach (KeyValuePair<uint, PolityState> kv in World.Polities)
            {
                if (!existingIds.Contains(kv.Key))
                {
                    rebel = kv.Value;
                    break;
                }
            }

            if (rebel == null)
            {
                throw new InvalidOperationException("Rebellion failed to create a rebel polity.");
            }

            rebel.ColorHex = RebelColorHex;
            rebel.CultureSeed = DeriveCultureSeed(_worldSeed, rebel.PolityId ^ 0x9E3779B9u);
            if (!SandboxSettings.AiAutonomyEnabled)
            {
                rebel.Flags &= ~PolityFlags.AiEnabled;
            }

            if (SandboxSettings.GodInfiniteSupply)
            {
                rebel.Flags |= PolityFlags.InfiniteSupply;
            }

            if (World.Sites.TryGetValue(rebel.HqSiteId, out BaseSiteState rebelHq))
            {
                rebelHq.WorldPosition = Grid.TileToWorldCenter(rebelHq.Tile);
            }

            PolitySettlementState rebelState = PolityDevelopmentEngine.EnsureState(_settlementStates, rebel);
            QueueStarterOrderIfNeeded(rebel, rebel.HqSiteId, rebelState);

            EnsureAllPairwiseRelationsInitialized();
            return rebel;
        }

        /// <summary>
        /// Signs a bilateral treaty (Trade, NonAggression, OpenBorders, Peace, Alliance, etc.).
        /// </summary>
        public TreatyRecord SignTreaty(uint polityA, uint polityB, TreatyType treatyType, int durationDays = 0)
        {
            EnsureInitialized();
            ValidateDistinctPolities(polityA, polityB);

            if (durationDays < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(durationDays), "Treaty durationDays cannot be negative.");
            }

            if (treatyType == TreatyType.Peace)
            {
                DiplomaticRelationState peaceRel = ForcePeace(polityA, polityB);
                return FindLatestTreaty(peaceRel, TreatyType.Peace);
            }

            int cycleTicks = durationDays > 0 ? durationDays * CivisConstants.DiplomacyCadenceTicks : 0;

            var cmd = CreateGodCommand("diplomacy.propose_treaty");
            cmd.SourcePolityId = polityA;
            cmd.TargetPolityId = polityB;
            cmd.TreatyType = treatyType;
            cmd.CycleTicks = cycleTicks;
            cmd.TradeRatioLoBp = 5000;
            cmd.TradeRatioHiBp = 5000;
            cmd.CivilianTransit = treatyType == TreatyType.Trade || treatyType == TreatyType.OpenBorders || treatyType == TreatyType.Alliance;
            cmd.MilitaryAccess = treatyType == TreatyType.OpenBorders || treatyType == TreatyType.Alliance;
            cmd.MutualDefense = treatyType == TreatyType.DefensivePact || treatyType == TreatyType.Alliance;

            AdmitOrThrow(cmd);

            DiplomaticRelationState rel = World.GetOrCreateRelation(polityA, polityB);
            if (treatyType == TreatyType.Alliance && rel.State != DiplomaticState.ActiveConflict)
            {
                rel.State = DiplomaticState.Alliance;
            }

            return FindLatestTreaty(rel, treatyType);
        }

        /// <summary>
        /// Applies updated WorldBox sandbox settings across all polities using pure integer basis points.
        /// </summary>
        public void ApplySandboxSettings(GodSandboxSettings updated)
        {
            if (updated == null)
            {
                throw new ArgumentNullException(nameof(updated));
            }

            SandboxSettings = updated.Clone();
            if (World == null)
            {
                return;
            }

            int aggressionBp = SandboxSettings.AggressionBp;
            foreach (PolityState polity in World.Polities.Values)
            {
                if (polity.PolityId != PlayerPolityId)
                {
                    if (SandboxSettings.AiAutonomyEnabled)
                    {
                        polity.Flags |= PolityFlags.AiEnabled;
                    }
                    else
                    {
                        polity.Flags &= ~PolityFlags.AiEnabled;
                    }

                    polity.AggressionBp = aggressionBp;
                }

                if (SandboxSettings.GodInfiniteSupply)
                {
                    polity.Flags |= PolityFlags.InfiniteSupply;
                }
                else
                {
                    polity.Flags &= ~PolityFlags.InfiniteSupply;
                }
            }
        }

        /// <summary>
        /// Advances the Living World by one in-game day (240 ticks):
        /// runs PolityDevelopmentEngine (integer CivisLedger income + autonomous expansion/building)
        /// and Wsii.Civis.Core.DiplomacyEngine. Preserves neutral-by-default peaceful coexistence.
        /// </summary>
        public DiplomacyTickSummary AdvanceDay()
        {
            return AdvanceDay(isLandTile: null, out _);
        }

        public DiplomacyTickSummary AdvanceDay(
            Func<TileCoord, bool> isLandTile,
            out PolityDevelopmentTickSummary developmentSummary)
        {
            EnsureInitialized();
            World.CurrentTick += CivisConstants.DiplomacyCadenceTicks;

            developmentSummary = PolityDevelopmentEngine.AdvancePolityDevelopmentDay(
                World,
                Grid,
                _settlementStates,
                SandboxSettings,
                DayCount,
                isLandTile);

            if (developmentSummary.BuildOrders.Count > 0)
            {
                _pendingBuildOrders.AddRange(developmentSummary.BuildOrders);
            }

            return DiplomacyEngine.AdvanceDay(World, Grid);
        }

        /// <summary>
        /// Returns a read-only summary count of sites owned by a polity.
        /// </summary>
        public int CountSitesForPolity(uint polityId)
        {
            if (World == null)
            {
                return 0;
            }

            int count = 0;
            foreach (BaseSiteState site in World.Sites.Values)
            {
                if (site.OwnerPolityId == polityId)
                {
                    count++;
                }
            }

            return count;
        }

        private void QueueStarterOrderIfNeeded(PolityState polity, uint siteId, PolitySettlementState state)
        {
            if (polity == null || state == null || !World.Sites.TryGetValue(siteId, out BaseSiteState site))
            {
                return;
            }

            SettlementBuildOrder order = PolityDevelopmentEngine.EmitStarterCampOrder(World, Grid, polity, site, state);
            if (order != null)
            {
                _pendingBuildOrders.Add(order);
            }
        }

        private PolityState SpawnPolityInternal(
            uint explicitPolityId,
            string name,
            PolityType polityType,
            TileCoord tile,
            string colorHex,
            int aggressionBp,
            long treasuryMinor,
            PolityFlags flags,
            uint cultureSeed)
        {
            uint targetPid = explicitPolityId != 0 ? explicitPolityId : World.NextPolityId;
            while (World.Polities.ContainsKey(targetPid))
            {
                targetPid++;
            }

            uint targetSiteId = World.NextSiteId;
            while (World.Sites.ContainsKey(targetSiteId))
            {
                targetSiteId++;
            }

            var cmd = CreateGodCommand("god.spawn_polity");
            cmd.SourcePolityId = targetPid;
            cmd.SiteId = targetSiteId;
            cmd.Name = name;
            cmd.PolityType = polityType;
            cmd.TileX = tile.X;
            cmd.TileY = tile.Y;
            cmd.AggressionBp = aggressionBp;
            cmd.TreasuryMinor = treasuryMinor;
            cmd.PolityFlags = flags;
            cmd.PrefabId = polityType == PolityType.Player
                ? "metropolis:CityHall01"
                : (polityType == PolityType.Raider ? "metropolis:RaiderCamp01" : "metropolis:PolityHQ01");

            AdmitOrThrow(cmd);

            PolityState polity = World.Polities[targetPid];
            polity.ColorHex = string.IsNullOrWhiteSpace(colorHex) ? PlayerColorHex : colorHex;
            polity.CultureSeed = cultureSeed;

            if (World.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
            {
                hq.WorldPosition = Grid.TileToWorldCenter(tile);
            }

            return polity;
        }

        private void ClaimCluster(
            uint polityId,
            TileCoord center,
            int radius,
            bool allowOverwrite,
            int minDistanceFromPlayerCenter = 0,
            TileCoord playerOrigin = default(TileCoord))
        {
            if (radius <= 0 || !World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                return;
            }

            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    if (dx == 0 && dy == 0)
                    {
                        continue;
                    }

                    // Keep a compact 5-tile cross for radius 1 on perimeter polities, or full 3x3 for Player
                    if (polityId != PlayerPolityId && Math.Abs(dx) + Math.Abs(dy) > radius)
                    {
                        continue;
                    }

                    var candidate = new TileCoord(center.X + dx, center.Y + dy);
                    if (!IsTileInBounds(candidate))
                    {
                        continue;
                    }

                    if (minDistanceFromPlayerCenter > 0
                        && TileGrid.ChebyshevDistance(candidate, playerOrigin) < minDistanceFromPlayerCenter)
                    {
                        continue;
                    }

                    uint existingOwner = GetTileOwner(candidate);
                    if (existingOwner != NeutralOwnerId && !allowOverwrite)
                    {
                        continue;
                    }

                    if (existingOwner != NeutralOwnerId && existingOwner != polityId)
                    {
                        World.Polities[existingOwner].OwnedTiles.Remove(candidate);
                    }

                    polity.OwnedTiles.Add(candidate);
                }
            }
        }

        private static List<TileCoord> ComputePerimeterAnchors(int dim, int count, ulong seed)
        {
            var anchors = new List<TileCoord>(count);
            if (dim <= 2)
            {
                for (int i = 0; i < count; i++)
                {
                    anchors.Add(new TileCoord(i % Math.Max(1, dim), (i / Math.Max(1, dim)) % Math.Max(1, dim)));
                }

                return anchors;
            }

            // Inset margin scales cleanly: 16x16 -> margin 1 (ring 1..14), 54x54 -> margin 3 (ring 3..50).
            int margin = ContractMath.Clamp(dim / 14, 1, 3);
            int lo = margin;
            int hi = dim - 1 - margin;
            if (hi <= lo)
            {
                lo = 0;
                hi = dim - 1;
            }

            // Build ordered clockwise perimeter ring of candidate tiles
            var ring = new List<TileCoord>();
            for (int x = lo; x < hi; x++) ring.Add(new TileCoord(x, lo));
            for (int y = lo; y < hi; y++) ring.Add(new TileCoord(hi, y));
            for (int x = hi; x > lo; x--) ring.Add(new TileCoord(x, hi));
            for (int y = hi; y > lo; y--) ring.Add(new TileCoord(lo, y));

            int ringLen = ring.Count;
            int startOffset = ringLen > 0 ? (int)(seed % (ulong)ringLen) : 0;

            for (int i = 0; i < count; i++)
            {
                int idx = (startOffset + (i * ringLen) / count) % ringLen;
                anchors.Add(ring[idx]);
            }

            return anchors;
        }

        private void EnsureAllPairwiseRelationsInitialized()
        {
            var ids = new List<uint>(World.Polities.Keys);
            for (int i = 0; i < ids.Count; i++)
            {
                for (int j = i + 1; j < ids.Count; j++)
                {
                    World.GetOrCreateRelation(ids[i], ids[j]);
                }
            }
        }

        private PolityArchetypeDefinition FindArchetype(string archetypeId)
        {
            if (Pack == null || string.IsNullOrWhiteSpace(archetypeId) || Pack.PolityArchetypes == null)
            {
                return null;
            }

            for (int i = 0; i < Pack.PolityArchetypes.Count; i++)
            {
                if (string.Equals(Pack.PolityArchetypes[i].Id, archetypeId, StringComparison.Ordinal))
                {
                    return Pack.PolityArchetypes[i];
                }
            }

            return null;
        }

        private BaseSiteState FindNonHqSiteOwnedByAtTile(uint polityId, TileCoord tile)
        {
            foreach (BaseSiteState site in World.Sites.Values)
            {
                if (site.OwnerPolityId == polityId && site.Type != SiteType.MainHQ && site.Tile.Equals(tile))
                {
                    return site;
                }
            }

            return null;
        }

        private void RemoveTileFromAllPolities(TileCoord tile)
        {
            foreach (PolityState p in World.Polities.Values)
            {
                p.OwnedTiles.Remove(tile);
            }
        }

        private void RemoveTileFromOtherPolities(TileCoord tile, uint keepPolityId)
        {
            foreach (PolityState p in World.Polities.Values)
            {
                if (p.PolityId != keepPolityId)
                {
                    p.OwnedTiles.Remove(tile);
                }
            }
        }

        private CivisCommandEnvelope CreateGodCommand(string type)
        {
            _commandSeq++;
            return new CivisCommandEnvelope
            {
                CityId = World.CityId,
                CommandId = "m1:" + type + ":" + _commandSeq.ToString(CultureInfo.InvariantCulture) + ":" + World.Commands.Revision.ToString(CultureInfo.InvariantCulture),
                ActorKind = CommandActorKind.God,
                ActorId = "worldbox_god",
                ExpectedRevision = World.Commands.Revision,
                RequestedTick = World.CurrentTick,
                Type = type
            };
        }

        private void AdmitOrThrow(CivisCommandEnvelope cmd)
        {
            CommandAdmissionResult result = World.AdmitAndApply(cmd);
            if (result.Status == CommandAdmissionStatus.Rejected)
            {
                throw new InvalidOperationException("Civis command '" + cmd.Type + "' rejected: " + result.Reason);
            }
        }

        private void EnsureInitialized()
        {
            if (World == null || Grid == null || Bounds == null)
            {
                throw new InvalidOperationException("LivingWorldController has not been initialized.");
            }
        }

        private void ValidateTileInBounds(TileCoord tile)
        {
            if (!IsTileInBounds(tile))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(tile),
                    "Tile " + tile + " is out of bounds for grid " + Grid.GridDimension + "x" + Grid.GridDimension + ".");
            }
        }

        private void ValidatePolityExists(uint polityId, string paramName)
        {
            if (!World.Polities.ContainsKey(polityId))
            {
                throw new ArgumentException("Unknown polityId: " + polityId + ".", paramName);
            }
        }

        private void ValidateDistinctPolities(uint polityA, uint polityB)
        {
            ValidatePolityExists(polityA, nameof(polityA));
            ValidatePolityExists(polityB, nameof(polityB));
            if (polityA == polityB)
            {
                throw new ArgumentException("Diplomatic command requires two distinct polities (got " + polityA + ").");
            }
        }

        private static TreatyRecord FindLatestTreaty(DiplomaticRelationState rel, TreatyType type)
        {
            for (int i = rel.Treaties.Count - 1; i >= 0; i--)
            {
                if (rel.Treaties[i].Type == type)
                {
                    return rel.Treaties[i];
                }
            }

            return null;
        }

        private static uint DeriveCultureSeed(ulong seed, uint salt)
        {
            unchecked
            {
                ulong mixed = seed ^ ((ulong)salt * 0x9E3779B97F4A7C15UL);
                mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9UL;
                mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL;
                uint result = (uint)(mixed ^ (mixed >> 31));
                return result == 0 ? 1u : result;
            }
        }

        private static string FormatDefaultSiteName(string polityName, SiteType type, uint siteId)
        {
            string prefix = string.IsNullOrWhiteSpace(polityName) ? "Polity" : polityName;
            return prefix + " " + type + " #" + siteId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
