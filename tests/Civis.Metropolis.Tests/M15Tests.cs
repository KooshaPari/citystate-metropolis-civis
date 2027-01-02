using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Tests
{
    internal static class M15Tests
    {
        public static void RegisterAll(Action<string, Action> run, string repoRoot)
        {
            run("M15_TerritoryBuildPolicy_StrictWarnAndGodBypass", () => TestTerritoryBuildPolicy(repoRoot));
            run("M15_SeedPlayerTerritoryFromPositions_AutoClaimsMultiTileCity", () => TestSeedPlayerTerritory(repoRoot));
            run("M15_TryClaimAdjacentTile_ValidatesAdjacencyWaterForeignAndFunds", () => TestTryClaimAdjacentTile(repoRoot));
            run("M15_PolityDevelopmentEngine_StarterCampsDailyGrowthAndCaps", () => TestPolityDevelopmentEngine(repoRoot));
            run("M15_PolityDevelopmentEngine_ObeysAiAutonomyDisabled", () => TestPolityDevelopmentAiDisabled(repoRoot));
            run("M15_PolityDevelopmentEngine_CompactsLeakedSitesBelowSaveCapacity", () => TestWorldSiteCapCompaction(repoRoot));
            run("M15_PolityDevelopmentEngine_CompactionPrunesBuiltSiteIds", () => TestWorldSiteCapCompactionPrunesBuiltSiteIds(repoRoot));
            run("M15_PolityDevelopmentEngine_SharedWorldSiteCapHelper", TestSharedWorldSiteCapHelper);
            run("V073_ContinuousPostStage4GrowthAndScaledSiteCap", () => TestContinuousGrowth(repoRoot));
            run("PR15_ContinuousGrowth_BuiltHqBlocksIncrementsExactlyOnce", () => TestContinuousGrowthHqBlockCount(repoRoot));
            run("PR15_OverlapRejectedBeforeOldestBuildingEvicted", TestBuildingCapOverlap);
            run("V082_BuildingCapEvictsOldestNonCorePreservesHqIndex0", TestBuildingCapPreservesCoreAnchor);
            run("V082_UnmarkSiteBuiltAllowsRetry", TestUnmarkSiteBuiltAllowsRetry);
            run("V082_ContinuousGrowthRespectsRoadSegmentCap", () => TestContinuousGrowthRespectsRoadSegmentCap(repoRoot));
            run("M15_MapModesAndDescribeTileAt_AllModesAndHoverStrings", () => TestMapModesAndDescribeTileAt(repoRoot));
            run("M15_SaveCodec_RoundTripSettlementStates_PreventsDuplicateCamps_AndM1Compat", () => TestSaveCodecM15RoundTripAndCompat(repoRoot));
            run("M15_DefectInjection_TerritoryGateAndSettlementCaps", () => TestDefectInjectionM15(repoRoot));
            run("M15B_PolityRoadGraph_ZeroDisconnectedStubs_AllEmittedSegmentsConnected", () => TestConnectedRoadGraphZeroStubs(repoRoot));
            run("M15B_EarlyGameFoundingRush_15Days_ActiveSpendConnectedStreetsBuildingsAndClaim", () => TestEarlyGameFoundingRush15Days(repoRoot));
            run("M15B_DockedStripLayout_VanillaModernUI_TopCornerModToolbar_AndDefectInjection", TestDockedStripLayoutMath);
            run("M2M3_TandemSaveRoundTrip_AndInfrastructureCatalogLoad", () => TestTandemSaveRoundTripAndCatalog(repoRoot));

            run("M2M3_SaveCodec_CompactsLargeLedger_PreventsMaxFieldsPerBlockOverflow", () => TestSaveCodecLargeLedgerCompaction(repoRoot));
            run("M2M3_SaveCodec_RejectsRootFieldOverflow_WithCapacityDiagnostic", () => TestSaveCodecRootFieldGuard(repoRoot));
            run("V074_SaveCodec_ChunksUrbanStateAboveMaxFieldsPerBlock_AndKeepsLegacyCompat", () => TestSaveCodecUrbanStateChunking(repoRoot));
            run("DEEPSOAK_SaveCodec_SingleHugeSettlementAndPlan_ChunkedRoundTrip", () => TestSaveCodecSingleHugeSettlementAndPlan(repoRoot));
            run("V082_SaveCodec_ChunksTandemStateAboveMaxFieldsPerBlock_AndLegacyCompat", () => TestSaveCodecTandemStateChunking(repoRoot));
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private static void AssertThrows<TException>(Action action, string context) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                return;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    context + ": expected " + typeof(TException).Name + ", got " + ex.GetType().Name + " (" + ex.Message + ")");
            }

            throw new InvalidOperationException(context + ": expected " + typeof(TException).Name + ", but no exception was thrown.");
        }

        private static void TestTerritoryBuildPolicy(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 101UL, cityId: "policy-test");

            TileCoord playerTile = ctrl.Grid.WorldToTile(new Vec3(0f, 0f, 0f));
            Vec3 playerPos = ctrl.Grid.TileToWorldCenter(playerTile);

            // Find an unclaimed tile and a foreign tile
            TileCoord unclaimedTile = default(TileCoord);
            TileCoord foreignTile = default(TileCoord);
            bool foundUnclaimed = false;
            bool foundForeign = false;

            for (int x = 0; x < ctrl.Grid.GridDimension; x++)
            {
                for (int y = 0; y < ctrl.Grid.GridDimension; y++)
                {
                    var t = new TileCoord(x, y);
                    uint owner = ctrl.GetTileOwner(t);
                    if (!foundUnclaimed && owner == LivingWorldController.NeutralOwnerId)
                    {
                        unclaimedTile = t;
                        foundUnclaimed = true;
                    }
                    else if (!foundForeign && owner > LivingWorldController.PlayerPolityId)
                    {
                        foreignTile = t;
                        foundForeign = true;
                    }
                }
            }

            Assert(foundUnclaimed && foundForeign, "Expected both unclaimed and foreign tiles on seeded map");
            Vec3 unclaimedPos = ctrl.Grid.TileToWorldCenter(unclaimedTile);
            Vec3 foreignPos = ctrl.Grid.TileToWorldCenter(foreignTile);

            // StrictBlock
            BuildPermissionResult ownedRes = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, playerPos.X, playerPos.Z, TerritoryEnforcementMode.StrictBlock);
            Assert(ownedRes.Allowed && ownedRes.ReasonCode == "owned" && !ownedRes.TriggersFriction, "StrictBlock must allow owned tile");

            BuildPermissionResult unclaimedRes = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, unclaimedPos.X, unclaimedPos.Z, TerritoryEnforcementMode.StrictBlock);
            Assert(!unclaimedRes.Allowed && unclaimedRes.ReasonCode == "unclaimed_frontier" && unclaimedRes.OwnerPolityId == 0u,
                "StrictBlock must block unclaimed tile");

            BuildPermissionResult foreignRes = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, foreignPos.X, foreignPos.Z, TerritoryEnforcementMode.StrictBlock);
            Assert(!foreignRes.Allowed && foreignRes.ReasonCode == "foreign_territory" && foreignRes.OwnerPolityId > 1u,
                "StrictBlock must block foreign tile");

            // WarnAndFriction
            BuildPermissionResult warnUnclaimed = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, unclaimedPos.X, unclaimedPos.Z, TerritoryEnforcementMode.WarnAndFriction);
            Assert(warnUnclaimed.Allowed && warnUnclaimed.TriggersFriction && warnUnclaimed.ReasonCode == "warn_friction_unclaimed",
                "WarnAndFriction must allow unclaimed tile with friction flag");

            BuildPermissionResult warnForeign = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, foreignPos.X, foreignPos.Z, TerritoryEnforcementMode.WarnAndFriction);
            Assert(warnForeign.Allowed && warnForeign.TriggersFriction && warnForeign.ReasonCode == "warn_friction_foreign",
                "WarnAndFriction must allow foreign tile with friction flag");

            // GodBypass
            BuildPermissionResult godUnclaimed = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, unclaimedPos.X, unclaimedPos.Z, TerritoryEnforcementMode.GodBypass);
            BuildPermissionResult godForeign = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, LivingWorldController.PlayerPolityId, foreignPos.X, foreignPos.Z, TerritoryEnforcementMode.GodBypass);
            Assert(godUnclaimed.Allowed && godForeign.Allowed && godForeign.ReasonCode == "god_bypass",
                "GodBypass must allow all tiles");
        }

        private static void TestSeedPlayerTerritory(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 202UL, cityId: "praxis-autoclaim");

            var existingCityPositions = new List<(float x, float z)>();
            var expectedTiles = new[]
            {
                new TileCoord(5, 8),
                new TileCoord(6, 8),
                new TileCoord(10, 8),
                new TileCoord(11, 8),
                new TileCoord(8, 5),
                new TileCoord(8, 11)
            };

            for (int i = 0; i < expectedTiles.Length; i++)
            {
                Vec3 center = ctrl.Grid.TileToWorldCenter(expectedTiles[i]);
                existingCityPositions.Add((center.X, center.Z));
            }

            // Include out-of-bounds noise to ensure safe skip
            existingCityPositions.Add((99999f, -99999f));

            int claimed = ctrl.SeedPlayerTerritoryFromPositions(existingCityPositions);
            Assert(claimed == expectedTiles.Length, "Expected " + expectedTiles.Length + " newly claimed tiles, got " + claimed);

            for (int i = 0; i < expectedTiles.Length; i++)
            {
                Assert(ctrl.GetTileOwner(expectedTiles[i]) == LivingWorldController.PlayerPolityId,
                    "Expected player ownership on existing city tile " + expectedTiles[i]);
            }

            // Re-running is idempotent (0 newly claimed)
            int claimedAgain = ctrl.SeedPlayerTerritoryFromPositions(existingCityPositions);
            Assert(claimedAgain == 0, "Second SeedPlayerTerritoryFromPositions call must be idempotent");
        }

        private static void TestTryClaimAdjacentTile(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 303UL, cityId: "claim-test");

            PolityState player = ctrl.World.Polities[LivingWorldController.PlayerPolityId];
            long treasuryBefore = player.TreasuryMinor;

            // Player initially owns 3x3 around (8,8) -> (7..9, 7..9). Tile (10,8) is adjacent and unclaimed.
            var adjTile = new TileCoord(10, 8);
            Assert(ctrl.GetTileOwner(adjTile) == LivingWorldController.NeutralOwnerId, "Expected (10,8) unclaimed");

            // 1. Water tile rejected
            bool waterOk = ctrl.TryClaimAdjacentTile(
                LivingWorldController.PlayerPolityId,
                adjTile,
                isLandTile: _ => false,
                chargeCivisLedger: true,
                out _,
                out string waterReason);
            Assert(!waterOk && waterReason.Contains("underwater"), "Water tile claim must be rejected");
            Assert(player.TreasuryMinor == treasuryBefore, "Failed water claim must not deduct treasury");

            // 2. Non-adjacent tile rejected
            var farTile = new TileCoord(12, 8);
            bool farOk = ctrl.TryClaimAdjacentTile(LivingWorldController.PlayerPolityId, farTile, out _, out string farReason);
            Assert(!farOk && farReason.Contains("adjacent"), "Non-adjacent tile claim must be rejected");

            // 3. Adjacent dry tile succeeds and deducts integer cost from CivisLedger
            bool ok = ctrl.TryClaimAdjacentTile(LivingWorldController.PlayerPolityId, adjTile, out long cost, out _);
            Assert(ok && cost == TerritoryBuildPolicy.DefaultTileClaimCostMinor, "Adjacent dry tile claim must succeed");
            Assert(ctrl.GetTileOwner(adjTile) == LivingWorldController.PlayerPolityId, "Claimed tile must belong to Player");
            Assert(player.TreasuryMinor == treasuryBefore - cost, "Treasury must decrease by exact integer cost");
            Assert(ctrl.World.Ledger.Balance("polity:1", "cash") == player.TreasuryMinor, "CivisLedger cash must match TreasuryMinor");

            // 4. Foreign-owned tile rejected (paint (11,8) to polity 2)
            var foreignAdj = new TileCoord(11, 8);
            ctrl.PaintTile(foreignAdj, 2u);
            bool foreignOk = ctrl.TryClaimAdjacentTile(LivingWorldController.PlayerPolityId, foreignAdj, out _, out _);
            Assert(!foreignOk, "Foreign-owned tile claim must be rejected");

            // 5. Insufficient funds rejected
            // Drain player ledger cash below claim cost cleanly via double-entry expense
            long drain = player.TreasuryMinor - 5000L;
            ctrl.World.Ledger.Post("polity:1", "expense", "cash", drain, "test_drain", ctrl.World.CurrentTick);
            player.TreasuryMinor = ctrl.World.Ledger.Balance("polity:1", "cash");

            var nextAdj = new TileCoord(10, 9);
            bool brokeOk = ctrl.TryClaimAdjacentTile(LivingWorldController.PlayerPolityId, nextAdj, out _, out string brokeReason);
            Assert(!brokeOk && brokeReason.Contains("Insufficient"), "Insufficient funds claim must be rejected");
            Assert(ctrl.GetTileOwner(nextAdj) == LivingWorldController.NeutralOwnerId, "Rejected claim must leave tile unclaimed");

            ctrl.World.Ledger.AssertInvariants();
        }

        private static void TestPolityDevelopmentEngine(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 404UL, cityId: "ai-growth");

            // 1. Starter camps emitted immediately for every non-player neighbor HQ
            List<SettlementBuildOrder> initialOrders = ctrl.DrainPendingBuildOrders();
            Assert(initialOrders.Count == pack.PolityArchetypes.Count,
                "Expected starter camp build order for each neighbor polity (" + pack.PolityArchetypes.Count + "), got " + initialOrders.Count);

            for (int i = 0; i < initialOrders.Count; i++)
            {
                SettlementBuildOrder ord = initialOrders[i];
                Assert(ord.Kind == SettlementOrderKind.StarterCamp, "Expected StarterCamp kind");
                Assert(ord.RoadSegments.Count >= 8, "Expected connected starter street grid (>= 8 segments), got " + ord.RoadSegments.Count);
                Assert(ord.FencePolylines.Count == 4, "Expected 4 corner perimeter fences");
                Assert(ord.PropPlacements.Count >= 4, "Expected clustered props");
                Assert(ord.BuildingPlacements.Count >= 8, "Expected >= 8 aligned starter buildings, got " + ord.BuildingPlacements.Count);
            }

            // Record initial neighbor tile & site counts
            var initialTiles = new Dictionary<uint, int>();
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId != LivingWorldController.PlayerPolityId)
                {
                    initialTiles[p.PolityId] = p.OwnedTiles.Count;
                }
            }

            // Mark tile (0,0) as water to verify AI never claims water tiles
            Func<TileCoord, bool> isLand = t => !(t.X == 0 && t.Y == 0);

            int totalOrdersEmitted = 0;
            int totalTilesClaimed = 0;
            int totalSitesBuilt = 0;
            int totalTreatiesSigned = 0;
            long totalIncome = 0L;
            long totalSpend = 0L;

            for (int day = 0; day < 45; day++)
            {
                ctrl.AdvanceDay(isLand, out PolityDevelopmentTickSummary dev);
                totalOrdersEmitted += dev.BuildOrders.Count;
                totalTilesClaimed += dev.TilesClaimed;
                totalSitesBuilt += dev.SitesBuilt;
                totalTreatiesSigned += dev.TreatiesSigned;
                totalIncome += dev.TotalIncomePostedMinor;
                totalSpend += dev.TotalSpendPostedMinor;
            }

            Assert(totalIncome > 0L, "AI polities must earn daily integer income into CivisLedger");
            Assert(totalSpend > 0L, "AI polities must spend real integer treasury from CivisLedger");
            Assert(totalOrdersEmitted > 0, "Expected autonomous growth build orders");
            Assert(totalTilesClaimed > 0, "Expected AI polities to claim adjacent dry tiles");
            Assert(totalSitesBuilt > 0, "Expected Stage 3->4 frontier sites to be built");
            Assert(totalTreatiesSigned > 0, "Expected inter-AI treaties to be signed");
            Assert(ctrl.GetTileOwner(new TileCoord(0, 0)) == LivingWorldController.NeutralOwnerId, "AI must never claim water tile (0,0)");

            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolitySettlementState st = ctrl.SettlementStates[p.PolityId];
                Assert(st.DevelopmentStage >= 4, "Expected polity #" + p.PolityId + " to reach stage 4, got " + st.DevelopmentStage);
                Assert(p.OwnedTiles.Count > initialTiles[p.PolityId], "Expected polity #" + p.PolityId + " to expand territory");
                Assert(p.OwnedTiles.Count <= PolityDevelopmentEngine.MaxOwnedTilesPerPolity, "Owned tiles cap exceeded");
                Assert(st.BuiltRoadSpurs <= PolityDevelopmentEngine.MaxRoadSpursPerPolity, "Road spurs cap exceeded");
                Assert(st.BuiltPropClusters <= PolityDevelopmentEngine.MaxPropClustersPerPolity, "Prop clusters cap exceeded");
                Assert(ctrl.World.Ledger.Balance("polity:" + p.PolityId, "cash") == p.TreasuryMinor,
                    "Zero ledger drift invariant failed for polity #" + p.PolityId);
            }

            ctrl.World.AssertAllInvariants();
        }

        private static void TestPolityDevelopmentAiDisabled(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(
                MapBoundsSnapshot.VanillaFallback(),
                pack,
                seed: 505UL,
                cityId: "ai-disabled",
                sandboxSettings: new GodSandboxSettings { AiAutonomyEnabled = false });

            ctrl.DrainPendingBuildOrders();

            for (int d = 0; d < 25; d++)
            {
                ctrl.AdvanceDay(null, out PolityDevelopmentTickSummary dev);
                Assert(dev.BuildOrders.Count == 0, "AiAutonomyEnabled=false must emit zero build orders");
                Assert(dev.TilesClaimed == 0, "AiAutonomyEnabled=false must claim zero tiles");
                Assert(dev.SitesBuilt == 0, "AiAutonomyEnabled=false must build zero sites");
                Assert(dev.TotalSpendPostedMinor == 0L, "AiAutonomyEnabled=false must spend zero treasury");
            }

            ctrl.World.AssertAllInvariants();
        }

        private static void TestContinuousGrowth(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 4073UL, cityId: "v073-growth");
            ctrl.DrainPendingBuildOrders();

            PolityState neighbor = ctrl.World.Polities[2u];
            PolitySettlementState state = ctrl.SettlementStates[2u];
            state.DevelopmentStage = 4;
            state.BuiltHqBlocks = 4;
            state.LastExpansionDay = 0;
            // Ensure Priority D (tile claiming + arterial push) does not exhaust all 112 road
            // segments before Step 9 continuous growth can run under the enforced cap.
            while (neighbor.OwnedTiles.Count < PolityDevelopmentEngine.MaxOwnedTilesPerPolity)
            {
                neighbor.OwnedTiles.Add(new TileCoord(
                    100 + neighbor.OwnedTiles.Count,
                    100));
            }
            ctrl.World.Ledger.Post("polity:2", "cash", "revenue", 50000000L, "v073_growth_grant", ctrl.World.CurrentTick);
            neighbor.TreasuryMinor = ctrl.World.Ledger.Balance("polity:2", "cash");

            int growthOrders = 0;
            for (int day = 1; day <= 120; day++)
            {
                ctrl.AdvanceDay(null, out PolityDevelopmentTickSummary summary);
                for (int i = 0; i < summary.BuildOrders.Count; i++)
                {
                    SettlementBuildOrder order = summary.BuildOrders[i];
                    if (!string.Equals(order.ActivityLabel, "continuous_district_growth", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    growthOrders++;
                    Assert(order.BuildingPlacements.Count > 0,
                        "Continuous growth order must place perimeter and infill buildings.");
                    Assert(order.RoadSegments.Count > 0,
                        "Continuous growth order must stay road-connected.");
                }
            }

            Assert(growthOrders > 0,
                "Mature Stage-4 polity must keep emitting connected district growth orders. "
                + "stage=" + state.DevelopmentStage
                + " spurs=" + state.BuiltRoadSpurs
                + " edges=" + state.RoadGraph.EdgeCount
                + " last=" + state.LastExpansionDay
                + " treasury=" + neighbor.TreasuryMinor);

            Assert(state.RoadGraph.EdgeCount <= PolityDevelopmentEngine.ResolveRoadSegmentCap(neighbor),
                "Continuous growth must never exceed ResolveRoadSegmentCap.");

            int siteCap = PolityDevelopmentEngine.ResolveSiteCap(neighbor);
            Assert(siteCap >= PolityDevelopmentEngine.MaxSitesPerPolity,
                "Scaled site cap must never shrink below the baseline.");
            Assert(siteCap <= PolityDevelopmentEngine.MaxWorldSites,
                "Scaled site cap must never exceed the save-format world site ceiling.");
            Assert(ctrl.World.Sites.Count <= PolityDevelopmentEngine.MaxWorldSites,
                "World site cap must remain intact after 120 growth days.");
            ctrl.World.AssertAllInvariants();
        }

        private static void TestBuildingCapOverlap()
        {
            var state = new PolitySettlementState { PolityId = 2u };
            var order = new SettlementBuildOrder { PolityId = 2u };
            var oldest = new PlannedBuildingPlacement(0f, 0f, 0f, 2, 2, 2, BuildingStyleKind.CivicHq);
            state.BuiltBuildings.Add(oldest);
            for (int i = 1; i < PolityDevelopmentEngine.MaxBuildingsPerPolity; i++)
            {
                state.BuiltBuildings.Add(new PlannedBuildingPlacement(i * 60f, 0f, 0f, 2, 2, 2, BuildingStyleKind.Residential));
            }

            int beforeCount = state.BuiltBuildings.Count;
            PlannedBuildingPlacement overlapping = new PlannedBuildingPlacement(2f, 2f, 0f, 2, 2, 2, BuildingStyleKind.Industrial);
            PolityDevelopmentEngine.AddBuildingIfUnderCap(order, state, overlapping);

            Assert(state.BuiltBuildings.Count == beforeCount,
                "An overlapping candidate must not change the building count.");
            Assert(state.BuiltBuildings[0].X == oldest.X && state.BuiltBuildings[0].Z == oldest.Z,
                "An overlapping candidate must never evict the oldest valid building.");
            Assert(order.BuildingPlacements.Count == 0, "A rejected candidate must not reach the build order.");

            // A valid candidate at cap must still recycle the oldest non-core entry while preserving index 0.
            PolityDevelopmentEngine.AddBuildingIfUnderCap(order, state,
                new PlannedBuildingPlacement(0f, 500f, 0f, 2, 2, 2, BuildingStyleKind.Industrial));
            Assert(state.BuiltBuildings.Count == beforeCount && order.BuildingPlacements.Count == 1,
                "A valid candidate at cap must be placed by evicting exactly one oldest non-core entry.");
            Assert(state.BuiltBuildings[0].X == oldest.X && state.BuiltBuildings[0].Z == oldest.Z,
                "A valid candidate at cap must never evict index 0 (starter HQ/core anchor).");
            Assert(state.BuiltBuildings[state.BuiltBuildings.Count - 1].Z == 500f,
                "The valid candidate must be appended to the density ledger.");
        }

        private static void TestBuildingCapPreservesCoreAnchor()
        {
            var state = new PolitySettlementState { PolityId = 3u };
            var order = new SettlementBuildOrder { PolityId = 3u };
            var core = new PlannedBuildingPlacement(0f, 0f, 0f, 3, 2, 4, BuildingStyleKind.CivicHq);
            state.BuiltBuildings.Add(core);
            for (int i = 1; i < PolityDevelopmentEngine.MaxBuildingsPerPolity; i++)
            {
                state.BuiltBuildings.Add(new PlannedBuildingPlacement(i * 60f, 0f, 0f, 2, 2, 2, BuildingStyleKind.Residential));
            }

            float secondX = state.BuiltBuildings[1].X;
            float thirdX = state.BuiltBuildings[2].X;
            PolityDevelopmentEngine.AddBuildingIfUnderCap(order, state,
                new PlannedBuildingPlacement(0f, 600f, 0f, 2, 2, 2, BuildingStyleKind.Industrial));

            Assert(state.BuiltBuildings.Count == PolityDevelopmentEngine.MaxBuildingsPerPolity,
                "Count must stay at MaxBuildingsPerPolity after non-core eviction.");
            Assert(state.BuiltBuildings[0].X == core.X && state.BuiltBuildings[0].Z == core.Z,
                "Starter HQ/core anchor at index 0 must never be evicted.");
            Assert(state.BuiltBuildings[1].X == thirdX && state.BuiltBuildings[1].X != secondX,
                "Oldest non-core building at index 1 must be evicted when at cap.");
        }

        private static void TestUnmarkSiteBuiltAllowsRetry()
        {
            var state = new PolitySettlementState { PolityId = 4u };
            state.MarkSiteBuilt(42u);
            Assert(state.HasBuiltSite(42u), "MarkSiteBuilt must record the site id.");
            state.UnmarkSiteBuilt(42u);
            Assert(!state.HasBuiltSite(42u), "UnmarkSiteBuilt must clear the site id so retry is possible.");
            // Idempotent when called again.
            state.UnmarkSiteBuilt(42u);
            Assert(!state.HasBuiltSite(42u), "Repeated UnmarkSiteBuilt must remain safe.");
        }

        private static void TestContinuousGrowthRespectsRoadSegmentCap(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 4082UL, cityId: "v082-growth-cap");
            ctrl.DrainPendingBuildOrders();

            for (int day = 0; day < 5; day++)
            {
                ctrl.AdvanceDay();
            }
            ctrl.DrainPendingBuildOrders();

            PolityState polity = ctrl.World.Polities[2u];
            PolitySettlementState state = ctrl.SettlementStates[2u];
            state.DevelopmentStage = 4;
            state.BuiltRoadSpurs = 0;

            // Fill road graph edges until we hit the resolved road segment cap.
            // Using a fresh growth loop bounded so it terminates quickly.
            int guard = 0;
            while (guard < 200)
            {
                SettlementBuildOrder g = PolityDevelopmentEngine.EmitContinuousGrowthOrder(
                    ctrl.World, ctrl.Grid, polity, state);
                if (g == null)
                {
                    break;
                }
                guard++;
            }

            SettlementBuildOrder capped = PolityDevelopmentEngine.EmitContinuousGrowthOrder(
                ctrl.World, ctrl.Grid, polity, state);
            Assert(capped == null,
                "EmitContinuousGrowthOrder must return null once road segment cap or grid limit is reached.");

            // Ensure LastExpansionDay advances on null growth so daily tick does not churn.
            state.BuiltRoadSpurs = 0;
            state.LastExpansionDay = -100;
            int testDay = 50;
            PolityDevelopmentEngine.AdvancePolityDevelopmentDay(
                ctrl.World, ctrl.Grid, new Dictionary<uint, PolitySettlementState>(ctrl.SettlementStates),
                new GodSandboxSettings { AiAutonomyEnabled = true, AiExpansionCadenceDays = 1 },
                testDay);
            Assert(state.LastExpansionDay == testDay,
                "AdvancePolityDevelopmentDay must advance LastExpansionDay even when continuous growth returns null.");
        }

        private static void TestContinuousGrowthHqBlockCount(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 4073UL, cityId: "pr15-hq-count");
            ctrl.DrainPendingBuildOrders();

            // Develop a connected road graph first so the emitter has a valid anchor edge.
            for (int day = 0; day < 10; day++)
            {
                ctrl.AdvanceDay();
            }
            ctrl.DrainPendingBuildOrders();

            PolityState polity = ctrl.World.Polities[2u];
            PolitySettlementState state = ctrl.SettlementStates[2u];
            state.DevelopmentStage = 4;
            state.BuiltHqBlocks = 2;

            int beforeBlocks = state.BuiltHqBlocks;
            int beforeSpurs = state.BuiltRoadSpurs;
            SettlementBuildOrder growth = PolityDevelopmentEngine.EmitContinuousGrowthOrder(
                ctrl.World, ctrl.Grid, polity, state);

            Assert(growth != null, "Expected a continuous growth order from a developed Stage-4 polity.");
            Assert(state.BuiltHqBlocks == beforeBlocks + 1,
                "One EmitContinuousGrowthOrder call must increment BuiltHqBlocks exactly once (got "
                + (state.BuiltHqBlocks - beforeBlocks) + ").");
            Assert(state.BuiltRoadSpurs == beforeSpurs + 1,
                "One EmitContinuousGrowthOrder call must increment BuiltRoadSpurs exactly once.");

            int secondBefore = state.BuiltHqBlocks;
            PolityDevelopmentEngine.EmitContinuousGrowthOrder(ctrl.World, ctrl.Grid, polity, state);
            Assert(state.BuiltHqBlocks == secondBefore + 1,
                "A second growth ring must still increment BuiltHqBlocks exactly once.");

            ctrl.World.AssertAllInvariants();
        }

        private static void TestWorldSiteCapCompaction(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 808UL, cityId: "site-cap-regression");
            ctrl.DrainPendingBuildOrders();

            uint firstAiPolity = 0u;
            uint firstAiHq = 0u;
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId != LivingWorldController.PlayerPolityId)
                {
                    firstAiPolity = p.PolityId;
                    firstAiHq = p.HqSiteId;
                    break;
                }
            }
            Assert(firstAiPolity != 0u && firstAiHq != 0u, "Expected a non-player polity with an HQ site");

            // Simulate the v0.7.0 leak: a long playtest reached 12,451 sites and every
            // civis-state.dat save failed with the 4096 root-field capacity diagnostic.
            for (uint id = 20000u; id < 20000u + PolityDevelopmentEngine.MaxWorldSites + 80u; id++)
            {
                BaseSiteState leaked = new BaseSiteState
                {
                    SiteId = id,
                    Name = "Leaked FOB #" + id,
                    Type = SiteType.FOB,
                    OwnerPolityId = firstAiPolity,
                    Tile = new TileCoord((int)(id % 16u), (int)((id / 16u) % 16u)),
                    SupplyLevelBp = 0
                };
                ctrl.World.Sites[id] = leaked;
            }
            Assert(ctrl.World.Sites.Count > PolityDevelopmentEngine.MaxWorldSites, "Expected an over-capacity leaked world");

            ctrl.AdvanceDay();

            Assert(ctrl.World.Sites.Count <= PolityDevelopmentEngine.MaxWorldSites,
                "AdvanceDay must compact leaked sites to the save root-field cap, got " + ctrl.World.Sites.Count);
            Assert(ctrl.World.Sites.ContainsKey(firstAiHq), "Compaction must preserve every polity HQ site");
            Assert(!ctrl.World.Sites.ContainsKey(20591u), "Compaction must remove newest non-HQ sites to reclaim capacity");
            Assert(ctrl.World.Sites.Count < 20000u + PolityDevelopmentEngine.MaxWorldSites + 80u,
                "Compaction must actually delete leaked sites, not merely relabel them");
            ctrl.World.AssertAllInvariants();
        }

        private static void TestWorldSiteCapCompactionPrunesBuiltSiteIds(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 809UL, cityId: "site-cap-prune");
            ctrl.DrainPendingBuildOrders();

            uint aiPolity = 0u;
            uint aiHq = 0u;
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId != LivingWorldController.PlayerPolityId)
                {
                    aiPolity = p.PolityId;
                    aiHq = p.HqSiteId;
                    break;
                }
            }
            Assert(aiPolity != 0u && aiHq != 0u, "Expected an AI polity with an HQ for BuiltSiteIds pruning");

            const uint newestLeakedSite = 21000u + PolityDevelopmentEngine.MaxWorldSites + 39u;
            PolitySettlementState state = PolityDevelopmentEngine.EnsureState(
                (Dictionary<uint, PolitySettlementState>)ctrl.SettlementStates,
                ctrl.World.Polities[aiPolity]);
            state.MarkSiteBuilt(aiHq);
            state.MarkSiteBuilt(21001u);
            state.MarkSiteBuilt(newestLeakedSite);

            for (uint id = 21000u; id < 21000u + PolityDevelopmentEngine.MaxWorldSites + 40u; id++)
            {
                ctrl.World.Sites[id] = new BaseSiteState
                {
                    SiteId = id,
                    Name = "Prune-test site #" + id,
                    Type = SiteType.FOB,
                    OwnerPolityId = aiPolity,
                    Tile = new TileCoord((int)(id % 16u), (int)((id / 16u) % 16u)),
                    SupplyLevelBp = 0
                };
            }

            ctrl.AdvanceDay();

            Assert(ctrl.World.Sites.Count <= PolityDevelopmentEngine.MaxWorldSites,
                "Compaction must cap the world before BuiltSiteIds pruning");
            Assert(ctrl.World.Sites.ContainsKey(aiHq), "Compaction must preserve the polity HQ");
            Assert(!ctrl.World.Sites.ContainsKey(newestLeakedSite), "Newest leaked site must be removed");
            Assert(state.HasBuiltSite(aiHq), "Compaction must keep valid HQ BuiltSiteIds references");
            Assert(!state.HasBuiltSite(newestLeakedSite), "Compaction must prune removed site IDs from BuiltSiteIds");
            ctrl.World.AssertAllInvariants();
        }

        private static void TestSharedWorldSiteCapHelper()
        {
            var world = new CivisWorldState();
            world.Sites.Clear();

            Assert(PolityDevelopmentEngine.CanCreateNonHqWorldSite(world, SiteType.FOB),
                "Empty world must allow a non-HQ site");
            Assert(PolityDevelopmentEngine.CanCreateNonHqWorldSite(world, SiteType.MainHQ),
                "HQ sites are protected from the non-HQ cap helper");

            for (uint id = 30000u; id < 30000u + PolityDevelopmentEngine.MaxWorldSites; id++)
            {
                world.Sites[id] = new BaseSiteState
                {
                    SiteId = id,
                    Name = "Cap helper site #" + id,
                    Type = SiteType.FOB,
                    OwnerPolityId = 2u,
                    Tile = new TileCoord((int)(id % 16u), (int)((id / 16u) % 16u)),
                    SupplyLevelBp = 0
                };
            }

            Assert(!PolityDevelopmentEngine.CanCreateNonHqWorldSite(world, SiteType.FOB),
                "World at MaxWorldSites must deny another FOB");
            Assert(!PolityDevelopmentEngine.CanCreateNonHqWorldSite(world, SiteType.SupplyDepot),
                "World at MaxWorldSites must deny another SupplyDepot");
            Assert(PolityDevelopmentEngine.CanCreateNonHqWorldSite(world, SiteType.MainHQ),
                "HQ creation remains allowed at the non-HQ cap");

            HashSet<uint> removed = PolityDevelopmentEngine.CompactWorldSites(world);
            Assert(removed.Count == 0 && world.Sites.Count == PolityDevelopmentEngine.MaxWorldSites,
                "Compacting an already-capped world must not remove sites");
        }

        private static void TestMapModesAndDescribeTileAt(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 606UL, cityId: "map-modes");

            // Make polity 2 at war, polity 3 trade partner
            ctrl.WhisperOfWar(LivingWorldController.PlayerPolityId, 2u);
            ctrl.SignTreaty(LivingWorldController.PlayerPolityId, 3u, TreatyType.Trade, durationDays: 30);

            TerritoryOverlaySnapshot offSnap = TerritoryOverlayBuilder.Build(ctrl.World, ctrl.Grid, CivisMapMode.Off);
            Assert(offSnap.BorderSegments.Count == 0 && offSnap.SiteMarkers.Count == 0 && offSnap.PolityLabels.Count == 0,
                "Off map mode must emit empty overlay snapshot");

            TerritoryOverlaySnapshot dipSnap = TerritoryOverlayBuilder.Build(
                ctrl.World, ctrl.Grid, CivisMapMode.DiplomaticStance, LivingWorldController.PlayerPolityId, 0f, ctrl.SettlementStates);
            bool sawRedWar = false;
            bool sawGreenTrade = false;
            for (int i = 0; i < dipSnap.PolityLabels.Count; i++)
            {
                PolityLabel lbl = dipSnap.PolityLabels[i];
                if (lbl.PolityId == 2u && lbl.ColorHex == "#EF4444") sawRedWar = true;
                if (lbl.PolityId == 3u && lbl.ColorHex == "#22C55E") sawGreenTrade = true;
            }

            Assert(sawRedWar, "DiplomaticStance mode must color ActiveConflict polity red (#EF4444)");
            Assert(sawGreenTrade, "DiplomaticStance mode must color Trade partner green (#22C55E)");

            TerritoryOverlaySnapshot claimsSnap = TerritoryOverlayBuilder.Build(
                ctrl.World, ctrl.Grid, CivisMapMode.BorderFrictionAndClaims, LivingWorldController.PlayerPolityId, 0f, ctrl.SettlementStates);
            Assert(claimsSnap.ClaimableFrontierTiles.Count > 0, "BorderFrictionAndClaims mode must emit claimable frontier tiles");

            // DescribeTileAt hover strings
            Vec3 playerOrigin = ctrl.Grid.TileToWorldCenter(new TileCoord(8, 8));
            string playerDesc = TerritoryOverlayBuilder.DescribeTileAt(
                ctrl.World, ctrl.Grid, playerOrigin.X, playerOrigin.Z, LivingWorldController.PlayerPolityId, ctrl.SettlementStates);
            Assert(playerDesc.Contains("Player Metropolis") && playerDesc.Contains("HQ"),
                "Unexpected player hover string: " + playerDesc);

            PolityState warPolity = ctrl.World.Polities[2u];
            Vec3 warHqPos = ctrl.World.Sites[warPolity.HqSiteId].WorldPosition;
            string warDesc = TerritoryOverlayBuilder.DescribeTileAt(
                ctrl.World, ctrl.Grid, warHqPos.X, warHqPos.Z, LivingWorldController.PlayerPolityId, ctrl.SettlementStates);
            Assert(warDesc.Contains(warPolity.Name) && warDesc.Contains("At War") && warDesc.Contains("Tier 1"),
                "Unexpected foreign war hover string: " + warDesc);

            Vec3 frontierPos = ctrl.Grid.TileToWorldCenter(new TileCoord(10, 8));
            string frontierDesc = TerritoryOverlayBuilder.DescribeTileAt(
                ctrl.World, ctrl.Grid, frontierPos.X, frontierPos.Z, LivingWorldController.PlayerPolityId, ctrl.SettlementStates);
            Assert(frontierDesc.Contains("Unclaimed Frontier") && frontierDesc.Contains("$25,000"),
                "Unexpected unclaimed frontier hover string: " + frontierDesc);
        }

        private static void TestSaveCodecM15RoundTripAndCompat(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 707UL, cityId: "m15-save");
            ctrl.DrainPendingBuildOrders();

            for (int d = 0; d < 20; d++)
            {
                ctrl.AdvanceDay();
            }

            ctrl.ApplySandboxSettings(new GodSandboxSettings
            {
                AiAutonomyEnabled = true,
                AggressionLevel = 42,
                GodInfiniteSupply = false,
                OverlayVisible = true,
                TerritoryEnforcement = TerritoryEnforcementMode.WarnAndFriction,
                MapMode = CivisMapMode.BorderFrictionAndClaims,
                AiExpansionCadenceDays = 14
            });

            var envelope = new CivisMetropolisSaveEnvelope
            {
                ModVersion = "0.2.5",
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = ctrl.SnapshotSettlementStates(),
                World = ctrl.World
            };

            byte[] payload = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope loaded = CivisMetropolisSaveCodec.Deserialize(payload, CivisSaveLoadOptions.StrictTest());

            Assert(loaded.GodSandbox.TerritoryEnforcement == TerritoryEnforcementMode.WarnAndFriction,
                "TerritoryEnforcement must round-trip cleanly");
            Assert(loaded.GodSandbox.MapMode == CivisMapMode.BorderFrictionAndClaims,
                "MapMode must round-trip cleanly");
            Assert(loaded.GodSandbox.AiExpansionCadenceDays == 14,
                "AiExpansionCadenceDays must round-trip cleanly");
            Assert(loaded.SettlementStates.Count == ctrl.World.Polities.Count,
                "Expected all PolitySettlementState records restored");

            // Verify PolityRoadGraph and BuiltBuildings round-trip intact
            foreach (PolitySettlementState restoredSt in loaded.SettlementStates)
            {
                if (restoredSt.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolitySettlementState origSt = ctrl.SettlementStates[restoredSt.PolityId];
                Assert(restoredSt.RoadGraph.EdgeCount == origSt.RoadGraph.EdgeCount && restoredSt.RoadGraph.EdgeCount >= 8,
                    "RoadGraph edges must round-trip intact for polity #" + restoredSt.PolityId);
                Assert(restoredSt.RoadGraph.IsFullyConnected(),
                    "Restored RoadGraph must remain fully connected for polity #" + restoredSt.PolityId);
                Assert(restoredSt.BuiltBuildings.Count == origSt.BuiltBuildings.Count && restoredSt.BuiltBuildings.Count >= 8,
                    "BuiltBuildings must round-trip intact for polity #" + restoredSt.PolityId);
            }

            // Attach restored world -> MUST emit ZERO duplicate starter camp orders!
            var restored = new LivingWorldController();
            restored.AttachExistingWorld(loaded.World, loaded.MapBounds, pack, loaded.GodSandbox, loaded.SettlementStates);
            List<SettlementBuildOrder> postReloadOrders = restored.DrainPendingBuildOrders();
            Assert(postReloadOrders.Count == 0,
                "Reloading M1.5 save must NOT re-emit already-built starter camps (got " + postReloadOrders.Count + ")");

            // Verify M1 backward compatibility (payload with god_sandbox lacking M1.5 keys & no settlement_states block)
            string checksum = KeyedSerializer.WorldChecksum(ctrl.World);
            byte[] legacyM1Payload;
            using (var ms = new MemoryKeyedStream())
            {
                ms.Write(0x4D535643u);
                var h = new KeyedBlockWriter();
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.2.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 8192f);
                h.WriteInt32("map_grid_dim", 16);
                h.WriteBool("map_is_extended", false);
                h.WriteString("saved_utc", "2026-12-14T00:00:00Z");
                h.WriteString("world_checksum", checksum);
                h.WriteBlock("god_sandbox", gs =>
                {
                    gs.WriteBool("ai_autonomy_enabled", true);
                    gs.WriteInt32("aggression_level", 25);
                    gs.WriteBool("god_infinite_supply", false);
                    gs.WriteBool("overlay_visible", true);
                });
                h.FlushTo(ms);
                KeyedSerializer.WriteWorld(ctrl.World, ms);
                legacyM1Payload = ms.ToArray();
            }

            CivisMetropolisSaveEnvelope loadedLegacy = CivisMetropolisSaveCodec.Deserialize(legacyM1Payload, CivisSaveLoadOptions.StrictTest());
            Assert(loadedLegacy.GodSandbox.TerritoryEnforcement == TerritoryEnforcementMode.StrictBlock,
                "Legacy M1 save must default TerritoryEnforcement to StrictBlock");
            Assert(loadedLegacy.GodSandbox.MapMode == CivisMapMode.Political,
                "Legacy M1 save must default MapMode to Political");
            Assert(loadedLegacy.GodSandbox.AiExpansionCadenceDays == 0,
                "Legacy M1 save must default AiExpansionCadenceDays to 0");
            Assert(loadedLegacy.SettlementStates.Count == 0,
                "Legacy M1 save without settlement_states block must deserialize cleanly");
        }

        private static void TestDefectInjectionM15(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 808UL, cityId: "defect-m15");

            // 1. Null guards on TerritoryBuildPolicy
            AssertThrows<ArgumentNullException>(
                () => TerritoryBuildPolicy.EvaluateBuildPermission(null, ctrl.Grid, 1u, 0f, 0f, TerritoryEnforcementMode.StrictBlock),
                "Null world in EvaluateBuildPermission must throw");
            AssertThrows<ArgumentNullException>(
                () => TerritoryBuildPolicy.EvaluateBuildPermission(ctrl.World, null, 1u, 0f, 0f, TerritoryEnforcementMode.StrictBlock),
                "Null grid in EvaluateBuildPermission must throw");

            // 2. Out-of-bounds rejected in StrictBlock
            BuildPermissionResult oob = TerritoryBuildPolicy.EvaluateBuildPermission(
                ctrl.World, ctrl.Grid, 1u, 99999f, 99999f, TerritoryEnforcementMode.StrictBlock);
            Assert(!oob.Allowed && oob.ReasonCode == "out_of_bounds", "Out-of-bounds must be blocked in StrictBlock");

            // 3. P0-1 removed the fixed road-spur parity/cap deadlock. A pre-saturated polity with
            //    a flooded treasury must keep growing past the old fixed cap (no deadlock), while
            //    staying bounded by the wealth/population scaled cap from ResolveRoadSpurCap.
            PolityState neighbor = ctrl.World.Polities[2u];
            PolitySettlementState state = ctrl.SettlementStates[2u];
            state.BuiltRoadSpurs = PolityDevelopmentEngine.MaxRoadSpursPerPolity;
            state.BuiltPropClusters = PolityDevelopmentEngine.MaxPropClustersPerPolity;

            // Flood treasury so money is never the bottleneck
            ctrl.World.Ledger.Post("polity:2", "cash", "revenue", 50000000L, "cap_test_grant", ctrl.World.CurrentTick);
            neighbor.TreasuryMinor = ctrl.World.Ledger.Balance("polity:2", "cash");

            for (int d = 0; d < 100; d++)
            {
                ctrl.AdvanceDay();
            }

            // Mirror PolityDevelopmentEngine.ResolveRoadSpurCap from public state:
            // MaxRoadSpursPerPolity + wealthSteps*4 + populationSteps*4, each step capped at 4.
            int wealthSteps = (int)Math.Min(4L, Math.Max(0L, neighbor.TreasuryMinor / 75000L));
            int populationSteps = Math.Min(4, Math.Max(0, neighbor.OwnedTiles.Count / 4));
            int scaledRoadSpurCap = PolityDevelopmentEngine.MaxRoadSpursPerPolity + wealthSteps * 4 + populationSteps * 4;

            Assert(state.BuiltRoadSpurs > PolityDevelopmentEngine.MaxRoadSpursPerPolity,
                "No fixed-cap deadlock: growth must continue past the old hard cap "
                + PolityDevelopmentEngine.MaxRoadSpursPerPolity + ", got " + state.BuiltRoadSpurs);
            Assert(state.BuiltRoadSpurs <= scaledRoadSpurCap,
                "BuiltRoadSpurs exceeded scaled cap " + scaledRoadSpurCap + ": " + state.BuiltRoadSpurs);
            Assert(state.BuiltPropClusters == PolityDevelopmentEngine.MaxPropClustersPerPolity,
                "BuiltPropClusters cap violated: " + state.BuiltPropClusters);
            Assert(neighbor.OwnedTiles.Count <= PolityDevelopmentEngine.MaxOwnedTilesPerPolity,
                "MaxOwnedTilesPerPolity cap violated: " + neighbor.OwnedTiles.Count);

            ctrl.World.AssertAllInvariants();
        }

        private static void TestConnectedRoadGraphZeroStubs(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 909UL, cityId: "connected-grid");

            // Track every single world endpoint emitted per polity and verify every segment connects to the graph!
            var polityEndpoints = new Dictionary<uint, HashSet<string>>();
            var totalSegmentsPerPolity = new Dictionary<uint, int>();

            Action<List<SettlementBuildOrder>> verifyOrders = orders =>
            {
                for (int i = 0; i < orders.Count; i++)
                {
                    SettlementBuildOrder ord = orders[i];
                    if (!polityEndpoints.TryGetValue(ord.PolityId, out HashSet<string> pts))
                    {
                        pts = new HashSet<string>();
                        polityEndpoints[ord.PolityId] = pts;
                        totalSegmentsPerPolity[ord.PolityId] = 0;
                    }

                    for (int s = 0; s < ord.RoadSegments.Count; s++)
                    {
                        PlannedRoadSegment seg = ord.RoadSegments[s];
                        string k0 = QuantizeKey(seg.X0, seg.Z0);
                        string k1 = QuantizeKey(seg.X1, seg.Z1);
                        Assert(k0 != k1, "Zero-length road segment emitted in " + ord.OrderId);

                        if (pts.Count > 0)
                        {
                            Assert(pts.Contains(k0) || pts.Contains(k1),
                                "Disconnected floating road stub emitted for polity #" + ord.PolityId
                                + " in " + ord.OrderId + ": (" + k0 + " -> " + k1 + ") shares no endpoint with existing graph!");
                        }

                        pts.Add(k0);
                        pts.Add(k1);
                        totalSegmentsPerPolity[ord.PolityId]++;
                    }
                }
            };

            verifyOrders(ctrl.DrainPendingBuildOrders());

            for (int day = 0; day < 30; day++)
            {
                ctrl.AdvanceDay(null, out PolityDevelopmentTickSummary dev);
                verifyOrders(dev.BuildOrders);
            }

            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolitySettlementState st = ctrl.SettlementStates[p.PolityId];
                Assert(st.RoadGraph != null && st.RoadGraph.EdgeCount >= 12,
                    "Expected substantial connected road graph for polity #" + p.PolityId + ", got " + (st.RoadGraph?.EdgeCount ?? 0));
                Assert(st.RoadGraph.IsFullyConnected(),
                    "Polity #" + p.PolityId + " RoadGraph failed BFS single-component connectivity!");
                Assert(st.RoadGraph.CountMultiWayJunctions(3) >= 4,
                    "Polity #" + p.PolityId + " expected >= 4 real 3-way/4-way junctions, got " + st.RoadGraph.CountMultiWayJunctions(3));
                Assert(totalSegmentsPerPolity.ContainsKey(p.PolityId) && totalSegmentsPerPolity[p.PolityId] == st.RoadGraph.EdgeCount,
                    "Emitted road segment count must match RoadGraph.EdgeCount for polity #" + p.PolityId);
            }

            // Explicit defect-injection: PolityRoadGraph must reject a floating disconnected stub!
            var isolatedGraph = new PolityRoadGraph();
            isolatedGraph.InitializeOrigin(0f, 0f, new TileCoord(8, 8));
            bool stubAccepted = isolatedGraph.TryAddConnectedEdge(
                new RoadGridNode(5, 5),
                new RoadGridNode(6, 5),
                12,
                out _);
            Assert(!stubAccepted, "PolityRoadGraph must reject disconnected floating road stub edges");
        }

        private static void TestEarlyGameFoundingRush15Days(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 1111UL, cityId: "founding-rush");

            var initialTiles = new Dictionary<uint, int>();
            var initialTreasury = new Dictionary<uint, long>();
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                Assert(p.TreasuryMinor == LivingWorldController.DefaultNeighborTreasuryMinor,
                    "Expected opposing polity #" + p.PolityId + " starter capital $200,000, got " + p.TreasuryMinor);
                initialTiles[p.PolityId] = p.OwnedTiles.Count;
                initialTreasury[p.PolityId] = p.TreasuryMinor;
            }

            List<SettlementBuildOrder> starterOrders = ctrl.DrainPendingBuildOrders();
            Assert(starterOrders.Count == pack.PolityArchetypes.Count, "Expected immediate starter town orders on Day 0");

            long totalSpend = 0L;
            long totalIncome = 0L;
            int totalTilesClaimed = 0;

            for (int day = 0; day < 15; day++)
            {
                ctrl.AdvanceDay(null, out PolityDevelopmentTickSummary dev);
                totalSpend += dev.TotalSpendPostedMinor;
                totalIncome += dev.TotalIncomePostedMinor;
                totalTilesClaimed += dev.TilesClaimed;
            }

            Assert(totalSpend > 0L, "Expected active AI spending during first 15 days");
            Assert(totalIncome > 0L, "Expected integer daily income during first 15 days");
            Assert(totalTilesClaimed >= pack.PolityArchetypes.Count,
                "Expected active frontier tile claiming across AI polities in 15 days, got " + totalTilesClaimed);

            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId == LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                PolitySettlementState st = ctrl.SettlementStates[p.PolityId];
                Assert(st.RoadGraph.EdgeCount >= 14,
                    "Polity #" + p.PolityId + " should build multiple connected street blocks in 15 days (edges=" + st.RoadGraph.EdgeCount + ")");
                Assert(st.BuiltBuildings.Count >= 14,
                    "Polity #" + p.PolityId + " should raise aligned building structures in 15 days (buildings=" + st.BuiltBuildings.Count + ")");
                Assert(p.OwnedTiles.Count >= initialTiles[p.PolityId] + 1,
                    "Polity #" + p.PolityId + " should claim at least 1 adjacent frontier tile in 15 days");
                Assert(ctrl.World.Ledger.Balance("polity:" + p.PolityId, "cash") == p.TreasuryMinor,
                    "Strict integer CivisLedger conservation failed for polity #" + p.PolityId);
                Assert(st.RoadGraph.IsFullyConnected(),
                    "Polity #" + p.PolityId + " street grid must remain 100% connected");
            }

            ctrl.World.AssertAllInvariants();
        }

        private static void TestDockedStripLayoutMath()
        {
            const float canvasH = 2160f;
            const float stripH = 176f;

            // 1. Vanilla layout: lower bar ~272, modToolBar at 280..392
            DockedStripRect vanilla = DockedStripLayout.ComputeDockedStripRect(
                canvasHeight: canvasH,
                stripHeight: stripH,
                lowerBarTopY: 272f,
                modToolBarBottomY: 280f,
                modToolBarTopY: 392f,
                modToolBarActive: true);
            Assert(vanilla.ModToolBarInBottomZone, "Vanilla modToolBar must be detected in bottom zone");
            Assert(vanilla.BottomY >= 392f + 24f, "Vanilla BottomY must clear modToolBarTopY + 24f (got " + vanilla.BottomY + ")");
            Assert(vanilla.BottomY > 0f && vanilla.TopY < canvasH, "Vanilla strip must remain strictly inside screen");
            Assert(vanilla.ClosedY <= -stripH, "ClosedY must slide strip completely offscreen");

            // 2. Modern UI taller bottom bar / modToolBar (320..448)
            DockedStripRect modernUi = DockedStripLayout.ComputeDockedStripRect(
                canvasHeight: canvasH,
                stripHeight: stripH,
                lowerBarTopY: 340f,
                modToolBarBottomY: 320f,
                modToolBarTopY: 448f,
                modToolBarActive: true);
            Assert(modernUi.ModToolBarInBottomZone, "Modern UI bottom modToolBar must be detected in bottom zone");
            Assert(modernUi.BottomY >= 448f + 24f, "Modern UI BottomY must clear taller bar + 24f (got " + modernUi.BottomY + ")");
            Assert(modernUi.BottomY > 0f && modernUi.TopY < canvasH, "Modern UI strip must remain strictly inside screen");

            // 3. Mod Toolbar Organizer top-right relocation (bottomY=1868, topY=1980 — the exact operator bug!)
            DockedStripRect topCornerModBar = DockedStripLayout.ComputeDockedStripRect(
                canvasHeight: canvasH,
                stripHeight: stripH,
                lowerBarTopY: 272f,
                modToolBarBottomY: 1868f,
                modToolBarTopY: 1980f,
                modToolBarActive: true);
            Assert(!topCornerModBar.ModToolBarInBottomZone, "Top-corner modToolBar must NOT be treated as a bottom obstacle");
            Assert(topCornerModBar.BottomY >= DockedStripLayout.DefaultMinFloorY,
                "Top-corner modToolBar must fall back to safe floor >= 420f (got " + topCornerModBar.BottomY + ")");
            Assert(topCornerModBar.BottomY > 0f && topCornerModBar.TopY < canvasH,
                "Top-corner modToolBar layout must remain strictly inside screen");

            // 4. Defect-injection tests: invalid dimensions must throw ArgumentOutOfRangeException
            AssertThrows<ArgumentOutOfRangeException>(
                () => DockedStripLayout.ComputeDockedStripRect(0f, 176f, 272f, 280f, 392f, true),
                "Zero canvasHeight must throw");
            AssertThrows<ArgumentOutOfRangeException>(
                () => DockedStripLayout.ComputeDockedStripRect(2160f, 0f, 272f, 280f, 392f, true),
                "Zero stripHeight must throw");
            AssertThrows<ArgumentOutOfRangeException>(
                () => DockedStripLayout.ComputeDockedStripRect(2160f, 2150f, 272f, 280f, 392f, true),
                "Oversized stripHeight must throw");
            AssertThrows<ArgumentOutOfRangeException>(
                () => DockedStripLayout.ComputeDockedStripRect(2160f, 176f, 272f, 280f, 392f, true, 420f, -10f),
                "Negative clearanceGap must throw");
            AssertThrows<ArgumentOutOfRangeException>(
                () => DockedStripLayout.ComputeDockedStripRect(float.NaN, 176f, 272f, 280f, 392f, true),
                "NaN canvasHeight must throw");
        }

        private static void TestTandemSaveRoundTripAndCatalog(string repoRoot)
        {
            // 1. Verify data/packs/modern-default/infrastructure.json loads all 12 required structures
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            Assert(catalog != null && catalog.Structures.Count == 12,
                "Expected 12 structures in infrastructure.json, got " + (catalog != null ? catalog.Structures.Count : 0));

            // 2. Verify M1+M2+M3 save round-trip with TandemPersistenceState in StrictTest mode
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 20261216UL, cityId: "tandem-roundtrip");

            var tandem = new TandemPersistenceState();
            tandem.Facilities.Add(new TandemFacilityRecord
            {
                SiteId = 1001u,
                PolityId = LivingWorldController.PlayerPolityId,
                StructureId = "SupplyDepot",
                DisplayName = "Player Supply Depot #1001",
                TileX = 8,
                TileY = 8,
                IsCoastal = false,
                ConstructionDaysRemaining = 2,
                PrimarySupplyDepotSiteId = 1001u
            });
            tandem.Facilities.Add(new TandemFacilityRecord
            {
                SiteId = 1002u,
                PolityId = LivingWorldController.PlayerPolityId,
                StructureId = "RadarStation",
                DisplayName = "Player Radar #1002",
                TileX = 8,
                TileY = 7,
                IsCoastal = false,
                ConstructionDaysRemaining = 0,
                PrimarySupplyDepotSiteId = 1001u
            });
            tandem.PolityTechTiers[LivingWorldController.PlayerPolityId] = 3;
            tandem.PolityTechTiers[2u] = 2;
            tandem.PolityWcon[LivingWorldController.PlayerPolityId] = (int)WeaponsControlOrder.WeaponsTight;

            var envelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.3.0",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = ctrl.SnapshotSettlementStates(),
                TandemState = tandem,
                World = ctrl.World
            };

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());

            Assert(restored.TandemState != null, "Restored TandemState must not be null");
            Assert(restored.TandemState.Facilities.Count == 2,
                "Expected 2 restored facilities, got " + restored.TandemState.Facilities.Count);
            Assert(restored.TandemState.Facilities[0].StructureId == "SupplyDepot"
                && restored.TandemState.Facilities[0].ConstructionDaysRemaining == 2,
                "SupplyDepot record mismatch after round-trip");
            Assert(restored.TandemState.Facilities[1].StructureId == "RadarStation",
                "RadarStation record mismatch after round-trip");
            Assert(restored.TandemState.PolityTechTiers[LivingWorldController.PlayerPolityId] == 3
                && restored.TandemState.PolityTechTiers[2u] == 2,
                "Polity tech tiers mismatch after round-trip");
            Assert(restored.TandemState.PolityWcon[LivingWorldController.PlayerPolityId] == (int)WeaponsControlOrder.WeaponsTight,
                "Polity WCON mismatch after round-trip");
        }



        private static void TestSaveCodecLargeLedgerCompaction(string repoRoot)

        {

            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 20261216UL, cityId: "large-ledger-compact");



            // Simulate a long-running multi-polity world that accumulates > 6000 ledger postings

            // (well above Wsii.Civis.Core's CivisConstants.MaxFieldsPerBlock = 4096).

            var expectedBalances = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);

            foreach (PolityState polity in ctrl.World.Polities.Values)

            {

                string owner = "polity:" + polity.PolityId;

                for (int day = 1; day <= 400; day++)

                {

                    ctrl.World.Ledger.Post(owner, "cash", "revenue", 2500L, "daily_tax_" + day, day);

                    ctrl.World.Ledger.Post(owner, "expense", "cash", 1000L, "daily_upkeep_" + day, day);

                    ctrl.World.Ledger.Post(owner, "inventory", "cash", 500L, "daily_stock_" + day, day);

                }



                polity.TreasuryMinor = ctrl.World.Ledger.Balance(owner, "cash");

            }



            Assert(ctrl.World.Ledger.Postings.Count > 4500,

                "Expected > 4500 ledger postings before save compaction, got " + ctrl.World.Ledger.Postings.Count);



            Dictionary<string, Dictionary<string, long>> beforeSnap = ctrl.World.Ledger.Snapshot();

            foreach (var kv in beforeSnap)

            {

                expectedBalances[kv.Key] = new Dictionary<string, long>(kv.Value, StringComparer.Ordinal);

            }



            var envelope = new CivisMetropolisSaveEnvelope

            {

                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,

                ModVersion = "0.3.0",

                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,

                ActivePackId = pack.PackId,

                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,

                MapGridDimension = ctrl.Grid.GridDimension,

                MapIsExtended = ctrl.Bounds.IsExtendedMap,

                MapBounds = ctrl.Bounds,

                GodSandbox = ctrl.SandboxSettings.Clone(),

                SettlementStates = ctrl.SnapshotSettlementStates(),

                World = ctrl.World

            };



            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);

            Assert(ctrl.World.Ledger.Postings.Count <= CivisMetropolisSaveCodec.MaxRetainedLedgerPostings,

                "Ledger postings must be compacted below MaxRetainedLedgerPostings, got " + ctrl.World.Ledger.Postings.Count);



            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());

            restored.World.Ledger.AssertInvariants();

            List<string> problems = restored.World.Ledger.CheckBalanced();

            Assert(problems.Count == 0, "Restored compacted ledger must be balanced: " + string.Join("; ", problems));



            foreach (var ownerKv in expectedBalances)

            {

                foreach (var acctKv in ownerKv.Value)

                {

                    long restoredBal = restored.World.Ledger.Balance(ownerKv.Key, acctKv.Key);

                    Assert(restoredBal == acctKv.Value,

                        "Account balance mismatch after compaction+reload for " + ownerKv.Key + "/" + acctKv.Key

                        + ": expected=" + acctKv.Value + ", got=" + restoredBal);

                }

            }

        }



        private static void TestSaveCodecRootFieldGuard(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 20261218UL, cityId: "root-field-guard");

            // Pinned Wsii.Civis.Core writes one root field per entity. 4200 units plus the
            // controller's polities/sites/relations push the root above MaxFieldsPerBlock=4096.
            const int extraUnits = 4200;
            for (int i = 0; i < extraUnits; i++)
            {
                var unit = new UnitGroupState
                {
                    UnitId = (uint)(100000 + i),
                    PolityId = LivingWorldController.PlayerPolityId,
                    HomeSiteId = 100u,
                    Tile = new TileCoord(i % 23, i % 23)
                };
                ctrl.World.Units.Add(unit.UnitId, unit);
            }

            int estimated = CivisMetropolisSaveCodec.EstimateRootFieldCount(ctrl.World);
            Assert(estimated > CivisConstants.MaxFieldsPerBlock,
                "Expected root-field estimate above " + CivisConstants.MaxFieldsPerBlock + ", got " + estimated);

            var envelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.3.0",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = ctrl.SnapshotSettlementStates(),
                World = ctrl.World
            };

            // Fail closed with a clear diagnostic instead of throwing an opaque core error
            // mid-write or silently truncating entities.
            try
            {
                CivisMetropolisSaveCodec.Serialize(envelope);
                throw new InvalidOperationException(
                    "Expected CivisSaveCapacityException for " + estimated + " root fields, but Serialize succeeded.");
            }
            catch (CivisSaveCapacityException ex)
            {
                Assert(ex.Message.Contains("root-field capacity"),
                    "Diagnostic must name the root-field capacity limit: " + ex.Message);
                Assert(ex.Message.Contains(estimated.ToString()),
                    "Diagnostic must include the estimated field count: " + ex.Message);
            }

            // Removing the overflowing units restores a lossless, backward-compatible save.
            for (int i = 0; i < extraUnits; i++)
            {
                ctrl.World.Units.Remove((uint)(100000 + i));
            }

            Assert(CivisMetropolisSaveCodec.EstimateRootFieldCount(ctrl.World) <= CivisConstants.MaxFieldsPerBlock,
                "World must fit after removing overflow entities.");

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());
            Assert(restored.World.Units.Count == ctrl.World.Units.Count,
                "Round-trip after guard must preserve every unit.");
            Assert(restored.World.Polities.Count == ctrl.World.Polities.Count
                && restored.World.Sites.Count == ctrl.World.Sites.Count
                && restored.World.Relations.Count == ctrl.World.Relations.Count,
                "Round-trip after guard must preserve polities, sites and relations.");
        }

        private static void TestSaveCodecUrbanStateChunking(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 20261225UL, cityId: "urban-chunking");

            const int planCount = 4200;
            const int damageCount = 4103;
            const int lotDamageCount = 4200;
            const int checkpointCount = 4200;
            var urban = new CivisUrbanPersistenceState();
            for (int i = 0; i < planCount; i++)
            {
                urban.Plans.Add(new PersistedUrbanPlan
                {
                    PolityId = LivingWorldController.PlayerPolityId + (uint)(i % 7),
                    Personality = i % 5,
                    CurrentPhase = i % 4,
                    AnchorXMm = i * 10,
                    AnchorZMm = -i * 7,
                    AxisYawMilliDeg = i % 360000,
                    Junctions = new List<PersistedUrbanJunction> { new PersistedUrbanJunction { JunctionId = i, XMm = i, ZMm = i + 1, ElevationMm = i + 2 } },
                    Roads = new List<PersistedUrbanRoad> { new PersistedUrbanRoad { SegmentId = i, JunctionA = i, JunctionB = i + 1, Class = i % 3, WidthMm = 12000 + i, MaxGradeBp = i % 1200, Phase = i % 4 } },
                    Parcels = new List<PersistedUrbanParcel> { new PersistedUrbanParcel { ParcelId = i, PolityId = i % 7, ZoneKind = i % 4, FacilityRole = i % 3, CenterXMm = i * 3, CenterZMm = i * 5, WidthMm = 1000 + i, DepthMm = 2000 + i, YawMilliDeg = i % 360000, Stories = 1 + i % 6, StyleSeed = i % 11, NeedsPerimeterFence = i % 2 == 0, FrontingSegmentId = i, Phase = i % 4 } }
                });
            }

            for (uint i = 0; i < damageCount; i++)
            {
                urban.PolityDamageBp[100000u + i] = (int)i;
            }

            for (int i = 0; i < lotDamageCount; i++)
            {
                urban.DamagedLots.Add(new PersistedUrbanLotDamage
                {
                    LotId = i + 1,
                    OwnerPolityId = LivingWorldController.PlayerPolityId + (uint)(i % 7),
                    TileX = i % 23,
                    TileY = i / 23,
                    BaseOutputCapacity = 100 + i,
                    BaseHousingCapacity = 10 + i,
                    BaseSteelPartsCost = 5 + i,
                    BaseLaborUnits = 2 + i,
                    StructuralHpBp = 10000 - i
                });
            }

            for (int i = 0; i < checkpointCount; i++)
            {
                urban.Checkpoints.Add(new PersistedBorderCheckpoint
                {
                    CheckpointId = "cp_" + i.ToString(CultureInfo.InvariantCulture),
                    OwnerPolityId = LivingWorldController.PlayerPolityId + (uint)(i % 7),
                    RoadSlotId = i,
                    TileX = i % 23,
                    TileY = i / 23,
                    GateMode = i % 3,
                    TollRateMinorPerVehicle = 1000L + i,
                    HasGuardTowerSupport = i % 2 == 0,
                    HasAntiTankObstacles = i % 3 == 0,
                    IntegrityBp = 10000 - i,
                    GuardTowerCount = i % 4,
                    PerimeterWallSegments = i % 5,
                    BunkerCount = i % 6,
                    DragonsTeethCount = i % 7,
                    CumulativeTollRevenueMinor = 50000L + i,
                    CumulativeVehiclesPassed = 300L + i,
                    CumulativeVehiclesBlocked = 10L + i
                });
            }

            var envelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.7.4",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = ctrl.SnapshotSettlementStates(),
                UrbanState = urban,
                World = ctrl.World
            };

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());
            CivisUrbanPersistenceState u = restored.UrbanState;
            Assert(u.Plans.Count == planCount, "Chunked plans lost: " + u.Plans.Count);
            Assert(u.Plans[0].PolityId == urban.Plans[0].PolityId
                && u.Plans[0].AnchorXMm == urban.Plans[0].AnchorXMm
                && u.Plans[0].Junctions.Count == 1 && u.Plans[0].Junctions[0].JunctionId == 0
                && u.Plans[0].Roads.Count == 1 && u.Plans[0].Roads[0].SegmentId == 0
                && u.Plans[0].Parcels.Count == 1 && u.Plans[0].Parcels[0].ParcelId == 0,
                "First plan details lost across chunk boundary.");
            int midPlan = CivisMetropolisSaveCodec.MaxUrbanStateEntriesPerChunk + 5;
            Assert(u.Plans[midPlan].AxisYawMilliDeg == urban.Plans[midPlan].AxisYawMilliDeg
                && u.Plans[midPlan].Parcels[0].StyleSeed == urban.Plans[midPlan].Parcels[0].StyleSeed,
                "Plan across chunk boundary mismatch.");
            Assert(u.Plans[planCount - 1].AnchorZMm == urban.Plans[planCount - 1].AnchorZMm,
                "Last plan details lost.");

            Assert(u.PolityDamageBp.Count == damageCount,
                "Chunked PolityDamageBp lost: " + u.PolityDamageBp.Count);
            Assert(u.PolityDamageBp[100000u] == 0
                && u.PolityDamageBp[100000u + 1536u] == 1536
                && u.PolityDamageBp[100000u + (uint)(damageCount - 1)] == damageCount - 1,
                "PolityDamageBp values mismatch across chunk boundaries.");

            Assert(u.DamagedLots.Count == lotDamageCount, "Chunked DamagedLots lost: " + u.DamagedLots.Count);
            Assert(u.DamagedLots[0].LotId == 1 && u.DamagedLots[0].StructuralHpBp == 10000
                && u.DamagedLots[midPlan].LotId == midPlan + 1 && u.DamagedLots[midPlan].StructuralHpBp == 10000 - midPlan
                && u.DamagedLots[lotDamageCount - 1].LotId == lotDamageCount,
                "DamagedLots values mismatch across chunk boundaries.");

            Assert(u.Checkpoints.Count == checkpointCount, "Chunked Checkpoints lost: " + u.Checkpoints.Count);
            Assert(u.Checkpoints[0].CheckpointId == "cp_0"
                && u.Checkpoints[midPlan].CheckpointId == "cp_" + midPlan.ToString(CultureInfo.InvariantCulture)
                && u.Checkpoints[midPlan].CumulativeTollRevenueMinor == 50000L + midPlan
                && u.Checkpoints[checkpointCount - 1].CheckpointId == "cp_" + (checkpointCount - 1).ToString(CultureInfo.InvariantCulture),
                "Checkpoints values mismatch across chunk boundaries.");

            // Legacy unchunked payloads must still deserialize with zero data loss.
            using (var stream = new MemoryKeyedStream())
            {
                stream.Write(0x4D535643u);
                var header = new KeyedBlockWriter();
                header.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, CivisMetropolisSaveCodec.CurrentFormatVersion);
                header.WriteString("mod_version", "0.7.3");
                header.WriteString("world_checksum", KeyedSerializer.WorldChecksum(ctrl.World));
                header.WriteBlock("urban_state", us =>
                {
                    us.WriteInt32("plan_count", 1);
                    us.WriteBlock("p_0", pb =>
                    {
                        pb.WriteUInt32("polity_id", LivingWorldController.PlayerPolityId);
                        pb.WriteInt32("personality", 2);
                        pb.WriteInt32("phase", 3);
                        pb.WriteInt32("anchor_x", 42);
                        pb.WriteInt32("anchor_z", 84);
                        pb.WriteInt32("axis_yaw", 90000);
                        pb.WriteInt32("junction_count", 0);
                        pb.WriteInt32("road_count", 0);
                        pb.WriteInt32("parcel_count", 0);
                    });
                    us.WriteInt32("damage_count", 1);
                    us.WriteUInt32("d_0", 321u);
                    us.WriteInt32("v_0", 777);
                    us.WriteInt32("lot_damage_count", 1);
                    us.WriteBlock("l_0", lb =>
                    {
                        lb.WriteInt32("lot_id", 17);
                        lb.WriteUInt32("owner", LivingWorldController.PlayerPolityId);
                        lb.WriteInt32("tile_x", 3);
                        lb.WriteInt32("tile_y", 4);
                        lb.WriteInt32("out", 11);
                        lb.WriteInt32("house", 12);
                        lb.WriteInt32("steel", 13);
                        lb.WriteInt32("labor", 14);
                        lb.WriteInt32("hp_bp", 9876);
                    });
                    us.WriteInt32("checkpoint_count", 1);
                    us.WriteBlock("c_0", cb =>
                    {
                        cb.WriteString("id", "legacy_cp");
                        cb.WriteUInt32("owner", LivingWorldController.PlayerPolityId);
                        cb.WriteInt32("road_slot", 5);
                        cb.WriteInt32("tile_x", 6);
                        cb.WriteInt32("tile_y", 7);
                        cb.WriteInt32("gate", 1);
                        cb.WriteInt64("toll_rate", 91L);
                        cb.WriteBool("tower", true);
                        cb.WriteBool("at", false);
                        cb.WriteInt32("integrity_bp", 8500);
                        cb.WriteInt32("towers", 2);
                        cb.WriteInt32("walls", 3);
                        cb.WriteInt32("bunkers", 4);
                        cb.WriteInt32("dragons", 5);
                        cb.WriteInt64("toll_total", 12345L);
                        cb.WriteInt64("passed", 678L);
                        cb.WriteInt64("blocked", 9L);
                    });
                });
                header.FlushTo(stream);
                KeyedSerializer.WriteWorld(ctrl.World, stream);
                CivisMetropolisSaveEnvelope legacy = CivisMetropolisSaveCodec.Deserialize(stream.ToArray(), CivisSaveLoadOptions.Production());
                Assert(legacy.UrbanState.Plans.Count == 1 && legacy.UrbanState.Plans[0].AnchorXMm == 42,
                    "Legacy plan deserialization failed.");
                Assert(legacy.UrbanState.PolityDamageBp.Count == 1 && legacy.UrbanState.PolityDamageBp[321u] == 777,
                    "Legacy damage deserialization failed.");
                Assert(legacy.UrbanState.DamagedLots.Count == 1 && legacy.UrbanState.DamagedLots[0].StructuralHpBp == 9876,
                    "Legacy lot damage deserialization failed.");
                Assert(legacy.UrbanState.Checkpoints.Count == 1 && legacy.UrbanState.Checkpoints[0].CheckpointId == "legacy_cp"
                    && legacy.UrbanState.Checkpoints[0].CumulativeTollRevenueMinor == 12345L,
                    "Legacy checkpoint deserialization failed.");
            }
        }

        private static void TestSaveCodecSingleHugeSettlementAndPlan(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 20261230UL, cityId: "deep-soak-huge-single");

            const int hugeEdgeCount = 3400;
            const int hugeBuildingCount = 3200;
            const int hugeSiteCount = 3100;
            const int hugeJunctionCount = 3200;
            const int hugeRoadCount = 3100;
            const int hugeParcelCount = 3600;

            var state = new PolitySettlementState { PolityId = LivingWorldController.PlayerPolityId };
            state.RoadGraph.InitializeOrigin(0f, 0f, new TileCoord(8, 8));
            state.RoadGraph.AnchorResolved = true;

            // 3400 edges in a deterministic connected serpentine lattice containing (0,0).
            int sx = 0;
            int sy = 0;
            for (int e = 0; e < hugeEdgeCount; e++)
            {
                int nx = sx + 1;
                int ny = sy;
                if (nx >= 68 || (sy % 2 == 1 && sx == 0))
                {
                    nx = sx;
                    ny = sy + 1;
                }
                else if (sy % 2 == 1)
                {
                    nx = sx - 1;
                    ny = sy;
                }

                state.RoadGraph.RestoreEdge(new RoadGridEdge(sx, sy, nx, ny, 12));
                sx = nx;
                sy = ny;
            }
            for (uint s = 1u; s <= hugeSiteCount; s++)
            {
                state.MarkSiteBuilt(500000u + s);
            }
            for (int i = 0; i < hugeBuildingCount; i++)
            {
                state.BuiltBuildings.Add(new PlannedBuildingPlacement(
                    (i % 64) * 40f,
                    (i / 64) * 40f,
                    (i % 360) * 1f,
                    2 + (i % 3),
                    2 + (i % 3),
                    1 + (i % 8),
                    (BuildingStyleKind)(i % 5)));
            }

            var plan = new PersistedUrbanPlan
            {
                PolityId = LivingWorldController.PlayerPolityId,
                Personality = 2,
                CurrentPhase = 3,
                AnchorXMm = 1000,
                AnchorZMm = -2000,
                AxisYawMilliDeg = 90000
            };
            for (int i = 0; i < hugeJunctionCount; i++)
            {
                plan.Junctions.Add(new PersistedUrbanJunction
                {
                    JunctionId = i + 1, XMm = i * 17, ZMm = -i * 13, ElevationMm = i % 900
                });
            }
            for (int i = 0; i < hugeRoadCount; i++)
            {
                plan.Roads.Add(new PersistedUrbanRoad
                {
                    SegmentId = i + 1, JunctionA = (i % hugeJunctionCount) + 1,
                    JunctionB = ((i + 1) % hugeJunctionCount) + 1,
                    Class = i % 3, WidthMm = 12000 + (i % 500), MaxGradeBp = i % 1200, Phase = i % 4
                });
            }
            for (int i = 0; i < hugeParcelCount; i++)
            {
                plan.Parcels.Add(new PersistedUrbanParcel
                {
                    ParcelId = i + 1, PolityId = (int)LivingWorldController.PlayerPolityId,
                    ZoneKind = i % 4, FacilityRole = (i % 3) - 1,
                    CenterXMm = i * 11, CenterZMm = -i * 7,
                    WidthMm = 4000 + (i % 900), DepthMm = 5000 + (i % 700),
                    YawMilliDeg = i % 360000, Stories = 1 + (i % 9), StyleSeed = i % 23,
                    NeedsPerimeterFence = (i % 2) == 0, FrontingSegmentId = (i % hugeRoadCount) + 1,
                    Phase = i % 4
                });
            }

            // Exactly one SettlementState and one PersistedUrbanPlan carry every oversized list.
            var settlements = new List<PolitySettlementState> { state };
            var urban = new CivisUrbanPersistenceState { Plans = new List<PersistedUrbanPlan> { plan } };
            var envelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.8.0",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = settlements,
                UrbanState = urban,
                World = ctrl.World
            };

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());

            Assert(restored.SettlementStates.Count == 1, "Expected exactly 1 restored settlement state");
            PolitySettlementState rs = restored.SettlementStates[0];
            Assert(rs.RoadGraph.EdgeCount == hugeEdgeCount,
                "Huge RoadGraph edge count lost: " + rs.RoadGraph.EdgeCount + " != " + hugeEdgeCount);
            Assert(rs.RoadGraph.IsFullyConnected(),
                "Restored 3400-edge RoadGraph must remain fully connected");
            Assert(rs.BuiltBuildings.Count == hugeBuildingCount,
                "Huge BuiltBuildings count lost: " + rs.BuiltBuildings.Count + " != " + hugeBuildingCount);
            Assert(rs.BuiltSiteIds.Count == hugeSiteCount,
                "Huge BuiltSiteIds count lost: " + rs.BuiltSiteIds.Count + " != " + hugeSiteCount);

            for (int e = 0; e < hugeEdgeCount; e++)
            {
                RoadGridEdge expected = state.RoadGraph.Edges[e];
                RoadGridEdge actual = rs.RoadGraph.Edges[e];
                Assert(expected.Equals(actual), "RoadGraph edge mismatch at index " + e);
            }
            for (int b = 0; b < hugeBuildingCount; b++)
            {
                PlannedBuildingPlacement expected = state.BuiltBuildings[b];
                PlannedBuildingPlacement actual = rs.BuiltBuildings[b];
                Assert(expected.X == actual.X && expected.Z == actual.Z && expected.YawDegrees == actual.YawDegrees
                    && expected.FootprintCols == actual.FootprintCols && expected.FootprintRows == actual.FootprintRows
                    && expected.Floors == actual.Floors && expected.Style == actual.Style,
                    "BuiltBuildings entry mismatch at index " + b);
            }
            for (uint s = 1u; s <= hugeSiteCount; s++)
            {
                Assert(rs.HasBuiltSite(500000u + s), "BuiltSiteIds entry missing at " + s);
            }

            Assert(restored.UrbanState.Plans.Count == 1, "Expected exactly 1 restored urban plan");
            PersistedUrbanPlan rp = restored.UrbanState.Plans[0];
            Assert(rp.Junctions.Count == hugeJunctionCount, "Huge Junctions lost: " + rp.Junctions.Count);
            Assert(rp.Roads.Count == hugeRoadCount, "Huge Roads lost: " + rp.Roads.Count);
            Assert(rp.Parcels.Count == hugeParcelCount, "Huge Parcels lost: " + rp.Parcels.Count);
            for (int i = 0; i < hugeJunctionCount; i++)
            {
                Assert(rp.Junctions[i].JunctionId == plan.Junctions[i].JunctionId
                    && rp.Junctions[i].XMm == plan.Junctions[i].XMm
                    && rp.Junctions[i].ZMm == plan.Junctions[i].ZMm
                    && rp.Junctions[i].ElevationMm == plan.Junctions[i].ElevationMm,
                    "Junction mismatch at index " + i);
            }
            for (int i = 0; i < hugeRoadCount; i++)
            {
                Assert(rp.Roads[i].SegmentId == plan.Roads[i].SegmentId
                    && rp.Roads[i].JunctionA == plan.Roads[i].JunctionA
                    && rp.Roads[i].JunctionB == plan.Roads[i].JunctionB
                    && rp.Roads[i].Class == plan.Roads[i].Class
                    && rp.Roads[i].WidthMm == plan.Roads[i].WidthMm
                    && rp.Roads[i].MaxGradeBp == plan.Roads[i].MaxGradeBp,
                    "Road mismatch at index " + i);
            }
            for (int i = 0; i < hugeParcelCount; i++)
            {
                Assert(rp.Parcels[i].ParcelId == plan.Parcels[i].ParcelId
                    && rp.Parcels[i].CenterXMm == plan.Parcels[i].CenterXMm
                    && rp.Parcels[i].CenterZMm == plan.Parcels[i].CenterZMm
                    && rp.Parcels[i].StyleSeed == plan.Parcels[i].StyleSeed
                    && rp.Parcels[i].NeedsPerimeterFence == plan.Parcels[i].NeedsPerimeterFence
                    && rp.Parcels[i].FrontingSegmentId == plan.Parcels[i].FrontingSegmentId,
                    "Parcel mismatch at index " + i);
            }

            // Legacy unchunked single-block settlement + plan payload must still deserialize losslessly.
            using (var stream = new MemoryKeyedStream())
            {
                stream.Write(0x4D535643u);
                var header = new KeyedBlockWriter();
                header.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, CivisMetropolisSaveCodec.CurrentFormatVersion);
                header.WriteString("mod_version", "0.7.4");
                header.WriteString("world_checksum", KeyedSerializer.WorldChecksum(ctrl.World));
                header.WriteBlock("settlement_states", ss =>
                {
                    ss.WriteInt32("count", 1);
                    ss.WriteBlock("s_0", item =>
                    {
                        item.WriteUInt32("polity_id", LivingWorldController.PlayerPolityId);
                        item.WriteInt32("dev_stage", 4);
                        item.WriteInt32("built_site_count", 2);
                        item.WriteUInt32("built_site_0", 700u);
                        item.WriteUInt32("built_site_1", 701u);
                        item.WriteBlock("road_graph", rgb =>
                        {
                            rgb.WriteFloat32("ox", 1f);
                            rgb.WriteFloat32("oz", 2f);
                            rgb.WriteInt32("otx", 8);
                            rgb.WriteInt32("oty", 8);
                            rgb.WriteBool("resolved", true);
                            rgb.WriteInt32("edge_count", 1);
                            rgb.WriteBlock("e_0", eb =>
                            {
                                eb.WriteInt32("ax", 0);
                                eb.WriteInt32("ay", 0);
                                eb.WriteInt32("bx", 0);
                                eb.WriteInt32("by", 1);
                                eb.WriteInt32("w", 12);
                            });
                        });
                        item.WriteBlock("buildings", bb =>
                        {
                            bb.WriteInt32("count", 1);
                            bb.WriteBlock("b_0", bitem =>
                            {
                                bitem.WriteFloat32("x", 42f);
                                bitem.WriteFloat32("z", 84f);
                                bitem.WriteFloat32("yaw", 90f);
                                bitem.WriteInt32("cols", 2);
                                bitem.WriteInt32("rows", 2);
                                bitem.WriteInt32("floors", 3);
                                bitem.WriteInt32("style", 2);
                            });
                        });
                    });
                });
                header.WriteBlock("urban_state", us =>
                {
                    us.WriteInt32("plan_count", 1);
                    us.WriteBlock("p_0", pb =>
                    {
                        pb.WriteUInt32("polity_id", LivingWorldController.PlayerPolityId);
                        pb.WriteInt32("junction_count", 1);
                        pb.WriteBlock("j_0", jb =>
                        {
                            jb.WriteInt32("id", 5);
                            jb.WriteInt32("x", 100);
                            jb.WriteInt32("z", 200);
                            jb.WriteInt32("y", 300);
                        });
                        pb.WriteInt32("road_count", 1);
                        pb.WriteBlock("r_0", rb =>
                        {
                            rb.WriteInt32("id", 9);
                            rb.WriteInt32("a", 5);
                            rb.WriteInt32("b", 6);
                            rb.WriteInt32("class", 1);
                            rb.WriteInt32("width_mm", 12000);
                            rb.WriteInt32("grade_bp", 100);
                            rb.WriteInt32("phase", 0);
                        });
                        pb.WriteInt32("parcel_count", 1);
                        pb.WriteBlock("q_0", qb =>
                        {
                            qb.WriteInt32("parcel_id", 17);
                            qb.WriteInt32("polity_id", (int)LivingWorldController.PlayerPolityId);
                            qb.WriteInt32("zone", 2);
                            qb.WriteInt32("role", 1);
                            qb.WriteInt32("cx", 10);
                            qb.WriteInt32("cz", 20);
                            qb.WriteInt32("w", 30);
                            qb.WriteInt32("d", 40);
                            qb.WriteInt32("yaw", 0);
                            qb.WriteInt32("stories", 2);
                            qb.WriteInt32("style", 3);
                            qb.WriteBool("fence", true);
                            qb.WriteInt32("fronting", 9);
                            qb.WriteInt32("phase", 1);
                        });
                    });
                });
                header.FlushTo(stream);
                KeyedSerializer.WriteWorld(ctrl.World, stream);

                CivisMetropolisSaveEnvelope legacy = CivisMetropolisSaveCodec.Deserialize(stream.ToArray(), CivisSaveLoadOptions.Production());
                Assert(legacy.SettlementStates.Count == 1 && legacy.SettlementStates[0].RoadGraph.EdgeCount == 1,
                    "Legacy settlement road graph deserialization failed.");
                Assert(legacy.SettlementStates[0].BuiltBuildings.Count == 1 && legacy.SettlementStates[0].BuiltBuildings[0].X == 42f,
                    "Legacy settlement building deserialization failed.");
                Assert(legacy.SettlementStates[0].BuiltSiteIds.Count == 2 && legacy.SettlementStates[0].HasBuiltSite(701u),
                    "Legacy settlement site IDs deserialization failed.");
                Assert(legacy.UrbanState.Plans.Count == 1 && legacy.UrbanState.Plans[0].Junctions.Count == 1
                    && legacy.UrbanState.Plans[0].Roads.Count == 1 && legacy.UrbanState.Plans[0].Parcels[0].ParcelId == 17,
                    "Legacy urban plan deserialization failed.");
            }

            ctrl.World.AssertAllInvariants();
        }

        private static void TestSaveCodecTandemStateChunking(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 4103UL, cityId: "v082-tandem-chunk");

            const int hugeFacilityCount = 4150;
            var tandem = new TandemPersistenceState();
            for (int i = 0; i < hugeFacilityCount; i++)
            {
                tandem.Facilities.Add(new TandemFacilityRecord
                {
                    SiteId = (uint)(100000 + i),
                    PolityId = (uint)(1 + (i % 4)),
                    StructureId = "fob_alpha",
                    DisplayName = "Facility " + i.ToString(CultureInfo.InvariantCulture),
                    TileX = i % 16,
                    TileY = (i / 16) % 16,
                    IsCoastal = (i % 5) == 0,
                    ConstructionDaysRemaining = i % 7,
                    PrimarySupplyDepotSiteId = (uint)(50 + (i % 3))
                });
            }
            tandem.PolityTechTiers[1u] = 3;
            tandem.PolityTechTiers[2u] = 2;
            tandem.PolityWcon[1u] = 1;
            tandem.PolityWcon[2u] = 2;

            var envelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.8.2",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                TandemState = tandem,
                World = ctrl.World
            };

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());

            Assert(restored.TandemState.Facilities.Count == hugeFacilityCount,
                "Huge tandem_state Facilities count lost: " + restored.TandemState.Facilities.Count + " != " + hugeFacilityCount);
            Assert(restored.TandemState.Facilities[0].SiteId == 100000u
                && restored.TandemState.Facilities[hugeFacilityCount - 1].SiteId == (uint)(100000 + hugeFacilityCount - 1),
                "Chunked tandem_state first/last facility SiteId mismatch.");
            Assert(restored.TandemState.PolityTechTiers[1u] == 3 && restored.TandemState.PolityTechTiers[2u] == 2,
                "Chunked tandem_state PolityTechTiers mismatch.");
            Assert(restored.TandemState.PolityWcon[1u] == 1 && restored.TandemState.PolityWcon[2u] == 2,
                "Chunked tandem_state PolityWcon mismatch.");

            // Legacy unchunked tandem_state payload must still deserialize cleanly.
            using (var stream = new MemoryKeyedStream())
            {
                stream.Write(0x4D535643u);
                var header = new KeyedBlockWriter();
                header.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, CivisMetropolisSaveCodec.CurrentFormatVersion);
                header.WriteString("mod_version", "0.8.1");
                header.WriteString("world_checksum", KeyedSerializer.WorldChecksum(ctrl.World));
                header.WriteBlock("tandem_state", ts =>
                {
                    ts.WriteInt32("facility_count", 1);
                    ts.WriteBlock("f_0", fb =>
                    {
                        fb.WriteUInt32("site_id", 9001u);
                        fb.WriteUInt32("polity_id", 1u);
                        fb.WriteString("structure_id", "depot_alpha");
                        fb.WriteString("display_name", "Legacy Depot");
                        fb.WriteInt32("tx", 4);
                        fb.WriteInt32("ty", 5);
                        fb.WriteBool("is_coastal", true);
                        fb.WriteInt32("build_days_rem", 2);
                        fb.WriteUInt32("primary_depot", 10u);
                    });
                    ts.WriteInt32("tier_count", 1);
                    ts.WriteBlock("t_0", tb =>
                    {
                        tb.WriteUInt32("pid", 1u);
                        tb.WriteInt32("tier", 4);
                    });
                    ts.WriteInt32("wcon_count", 1);
                    ts.WriteBlock("w_0", wb =>
                    {
                        wb.WriteUInt32("pid", 1u);
                        wb.WriteInt32("wcon", 2);
                    });
                });
                header.FlushTo(stream);
                KeyedSerializer.WriteWorld(ctrl.World, stream);

                CivisMetropolisSaveEnvelope legacy = CivisMetropolisSaveCodec.Deserialize(stream.ToArray(), CivisSaveLoadOptions.Production());
                Assert(legacy.TandemState.Facilities.Count == 1 && legacy.TandemState.Facilities[0].SiteId == 9001u,
                    "Legacy unchunked tandem_state facility deserialization failed.");
                Assert(legacy.TandemState.PolityTechTiers[1u] == 4,
                    "Legacy unchunked tandem_state tier deserialization failed.");
                Assert(legacy.TandemState.PolityWcon[1u] == 2,
                    "Legacy unchunked tandem_state wcon deserialization failed.");
            }

            ctrl.World.AssertAllInvariants();
        }

        private static string QuantizeKey(float x, float z)
        {
            return ((int)Math.Round(x * 10f)).ToString() + ":" + ((int)Math.Round(z * 10f)).ToString();
        }
    }
}
