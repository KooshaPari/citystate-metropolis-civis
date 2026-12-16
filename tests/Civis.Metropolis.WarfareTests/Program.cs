using System;
using System.Collections.Generic;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Air;
using Wsii.Civis.Core.Naval;
using Wsii.Civis.Core.Planning;

namespace Civis.Metropolis.WarfareTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            Console.WriteLine("Civis.Metropolis.WarfareTests (net8.0)");

            Run("CoreAdapter_ZeroUnityOrGameReferences", TestZeroUnityReferences);
            Run("TandemAi_EawFocT1ToT4Progression_NeverIdleFromZeroInfra", TestEawFocBaseProgression);
            Run("TandemAi_ThreatVectorOrientation_FacesHighestFrictionRivalBorder", TestThreatVectorOrientation);
            Run("TandemAi_RuleSymmetryUnitProduction_EnforcesInfraFundsAndFifoStocks", TestRuleSymmetryUnitProduction);
            Run("TandemAi_PeacefulCoexistence_ZeroSpontaneousAttacks_SignsPactsAndTrades", TestPeacefulCoexistence);
            Run("TandemAi_WarMobilization_CombinedArms_OutnumberedFallback_AndCeasefire", TestWarMobilizationAndCeasefire);
            Run("TandemWorldTick_IntegratesCoreLordAiPlannerDiplomacyAirAndNaval", TestTandemCoreIntegration);
            Run("Battlefield_WconHoldTightFree_GovernsLandAirAndNavalFire", TestWconFireControl);
            Run("Battlefield_AntiX4DirectControlIsolation_SiblingBattalionContinuesAiDoctrine", TestAntiX4DirectControlIsolation);
            Run("Battlefield_13ZoneHullArmorEraAndComponentKills_AndWaterNavGrid", TestHullArmorAndNavalDraft);
            Run("VfxBudgetGovernor_HardCapPriorityEvictionAndDistanceLod", TestVfxBudgetGovernor);
            Run("UrbanDamageTracker_ProportionalDegradationCollapseAndRepair", TestUrbanDamageTracker);
            Run("Battlefield_ArtilleryUrbanStrike_EnforcesWconAmmoCollapseAndVfx", TestArtilleryUrbanStrikeIntegration);
            Run("Battlefield_AirRoeAndWhisperOfWar_GovernsSortieEngagement", TestAirRoeAndWhisperOfWar);
            Run("DefectInjection_WarfareSubsystems_RejectInvalidInputs", TestDefectInjection);

            Console.WriteLine("SUMMARY: passed=" + _passed + ", failed=" + _failed + ", total=" + (_passed + _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.Error.WriteLine("  [FAIL] " + name + " -> " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private static void AssertThrows<TException>(Action action, string message) where TException : Exception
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
                    message + " (expected " + typeof(TException).Name + ", got " + ex.GetType().Name + ": " + ex.Message + ")");
            }

            throw new InvalidOperationException(message + " (expected " + typeof(TException).Name + " but none thrown)");
        }

        private static void TestZeroUnityReferences()
        {
            Assembly asm = typeof(TandemAiCommander).Assembly;
            AssemblyName[] refs = asm.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                string n = refs[i].Name ?? string.Empty;
                Assert(!n.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Unity assemblies: " + n);
                Assert(!n.StartsWith("Game", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Game assemblies: " + n);
                Assert(!n.StartsWith("Colossal", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Colossal assemblies: " + n);
                Assert(!n.StartsWith("0Harmony", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Harmony: " + n);
            }
        }

        private static void TestEawFocBaseProgression()
        {
            var commander = new TandemAiCommander();

            // Stage 0: Zero infra, starter money only -> must NOT sit idle!
            var sit = new AiPolitySituation
            {
                PolityId = 2,
                Tick = 10,
                Personality = PolityPersonality.Expansionist,
                TechTier = 1,
                TreasuryMinor = 1000000L,
                FuelStock = 0L,
                SteelPartsStock = 0L,
                MunitionsStock = 0L,
                HqTile = new TileCoord(4, 4)
            };
            sit.OwnedTiles.Add(new TileCoord(4, 4));

            List<AiActionOrder> t1Orders = commander.EvaluatePolity(sit);
            Assert(t1Orders.Count >= 4, "Zero-infra polity with starter money must never sit idle.");
            Assert(t1Orders[0].Kind == AiActionKind.BuildStructure && t1Orders[0].StructureRole == AiStructureRole.CommandHq,
                "CommandHq must be the #1 highest priority build order from zero infra.");
            Assert(ContainsBuild(t1Orders, AiStructureRole.SupplyDepot), "SupplyDepot must be queued at T1.");
            Assert(ContainsBuild(t1Orders, AiStructureRole.PowerIndustrialYard), "PowerIndustrialYard must be queued at T1.");
            Assert(ContainsBuild(t1Orders, AiStructureRole.CivilianDistrict), "CivilianDistrict must be queued at T1.");
            Assert(ContainsBuild(t1Orders, AiStructureRole.Barracks), "Barracks must be queued at T1.");

            // Complete T1 core structures + add steel -> should request UpgradeTechTier(2)
            sit.StructureCounts[AiStructureRole.CommandHq] = 1;
            sit.StructureCounts[AiStructureRole.SupplyDepot] = 1;
            sit.StructureCounts[AiStructureRole.PowerIndustrialYard] = 1;
            sit.StructureCounts[AiStructureRole.CivilianDistrict] = 1;
            sit.StructureCounts[AiStructureRole.Barracks] = 1;
            sit.TreasuryMinor = 2000000L;
            sit.SteelPartsStock = 120L;
            sit.FuelStock = 80L;

            List<AiActionOrder> t1ToT2 = commander.EvaluatePolity(sit);
            Assert(ContainsTechUpgrade(t1ToT2, 2), "Completed T1 base must queue UpgradeTechTier to T2.");

            // Inland T2 polity -> MotorPool, RadarStation, SamBattery, FrontierFob, NO NavalPier
            sit.TechTier = 2;
            sit.HasCoastalAccess = false;
            List<AiActionOrder> t2Inland = commander.EvaluatePolity(sit);
            Assert(ContainsBuild(t2Inland, AiStructureRole.MotorPool), "T2 must build MotorPool.");
            Assert(ContainsBuild(t2Inland, AiStructureRole.RadarStation), "T2 must build RadarStation.");
            Assert(ContainsBuild(t2Inland, AiStructureRole.SamBattery), "T2 must build SamBattery.");
            Assert(ContainsBuild(t2Inland, AiStructureRole.FrontierFob), "T2 must build FrontierFob.");
            Assert(!ContainsBuild(t2Inland, AiStructureRole.NavalPier), "Inland polity must NOT build NavalPier.");

            // Coastal T2 polity -> NavalPier queued at coastal tile!
            sit.HasCoastalAccess = true;
            sit.CoastalTile = new TileCoord(0, 4);
            List<AiActionOrder> t2Coastal = commander.EvaluatePolity(sit);
            Assert(ContainsBuild(t2Coastal, AiStructureRole.NavalPier), "Coastal T2 polity must build NavalPier.");

            // Advance to T3 -> ArtilleryFirebase + Airfield + UpgradeTechTier(4)
            sit.StructureCounts[AiStructureRole.MotorPool] = 1;
            sit.StructureCounts[AiStructureRole.RadarStation] = 1;
            sit.StructureCounts[AiStructureRole.SamBattery] = 1;
            sit.StructureCounts[AiStructureRole.FrontierFob] = 1;
            sit.StructureCounts[AiStructureRole.NavalPier] = 1;
            sit.TreasuryMinor = 3000000L;
            sit.SteelPartsStock = 250L;
            sit.FuelStock = 150L;

            List<AiActionOrder> t2ToT3 = commander.EvaluatePolity(sit);
            Assert(ContainsTechUpgrade(t2ToT3, 3), "Completed T2 base must queue UpgradeTechTier to T3.");

            sit.TechTier = 3;
            List<AiActionOrder> t3Orders = commander.EvaluatePolity(sit);
            Assert(ContainsBuild(t3Orders, AiStructureRole.ArtilleryFirebase), "T3 must build ArtilleryFirebase.");
            Assert(ContainsBuild(t3Orders, AiStructureRole.Airfield), "T3 must build Airfield.");

            sit.StructureCounts[AiStructureRole.ArtilleryFirebase] = 1;
            sit.StructureCounts[AiStructureRole.Airfield] = 1;
            List<AiActionOrder> t3ToT4 = commander.EvaluatePolity(sit);
            Assert(ContainsTechUpgrade(t3ToT4, 4), "Completed T3 base must queue UpgradeTechTier to T4.");
        }

        private static void TestThreatVectorOrientation()
        {
            var commander = new TandemAiCommander();

            var sit = new AiPolitySituation
            {
                PolityId = 2,
                Tick = 20,
                Personality = PolityPersonality.Fortifier,
                TechTier = 2,
                TreasuryMinor = 2500000L,
                SteelPartsStock = 200L,
                FuelStock = 100L,
                HqTile = new TileCoord(5, 5)
            };
            sit.StructureCounts[AiStructureRole.CommandHq] = 1;
            sit.StructureCounts[AiStructureRole.SupplyDepot] = 1;
            sit.StructureCounts[AiStructureRole.PowerIndustrialYard] = 1;
            sit.StructureCounts[AiStructureRole.CivilianDistrict] = 1;
            sit.StructureCounts[AiStructureRole.Barracks] = 1;
            sit.StructureCounts[AiStructureRole.MotorPool] = 1;

            // Owned tiles: center (5,5), east frontier (6,5), north frontier (5,6)
            sit.OwnedTiles.Add(new TileCoord(5, 5));
            sit.OwnedTiles.Add(new TileCoord(6, 5));
            sit.OwnedTiles.Add(new TileCoord(5, 6));

            // Rival 3 to North (low friction 150), Rival 4 to East (high friction 850)
            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 3,
                ClosestOwnedTile = new TileCoord(5, 6),
                RivalFrontierTile = new TileCoord(5, 9),
                DistanceTiles = 3,
                FrictionMilli = 150,
                Posture = AiThreatPosture.Tense
            });
            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 4,
                ClosestOwnedTile = new TileCoord(6, 5),
                RivalFrontierTile = new TileCoord(9, 5),
                DistanceTiles = 3,
                FrictionMilli = 850,
                Posture = AiThreatPosture.BorderSkirmish
            });

            List<AiActionOrder> eastOrders = commander.EvaluatePolity(sit);
            AssertDefensePlacementAndHeading(eastOrders, AiStructureRole.RadarStation, new TileCoord(6, 5), 0);
            AssertDefensePlacementAndHeading(eastOrders, AiStructureRole.SamBattery, new TileCoord(6, 5), 0);
            AssertDefensePlacementAndHeading(eastOrders, AiStructureRole.FrontierFob, new TileCoord(6, 5), 0);

            // Flip friction so North rival (3) is highest friction (950) -> defenses must face North (90 deg)!
            sit.RivalBorders[0].FrictionMilli = 950;
            sit.RivalBorders[0].Posture = AiThreatPosture.ActiveConflict;
            List<AiActionOrder> northOrders = commander.EvaluatePolity(sit);
            AssertDefensePlacementAndHeading(northOrders, AiStructureRole.RadarStation, new TileCoord(5, 6), 90);
            AssertDefensePlacementAndHeading(northOrders, AiStructureRole.SamBattery, new TileCoord(5, 6), 90);
            AssertDefensePlacementAndHeading(northOrders, AiStructureRole.FrontierFob, new TileCoord(5, 6), 90);
        }

        private static void TestRuleSymmetryUnitProduction()
        {
            // Verify identical rules for Player (IsPlayerPolity=true) and AI (IsPlayerPolity=false)
            AiPolitySituation aiSit = CreateFullMilitarySituation(polityId: 2, isPlayer: false);
            AiPolitySituation playerSit = CreateFullMilitarySituation(polityId: 1, isPlayer: true);

            UnitProductionValidation aiOk = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            UnitProductionValidation playerOk = TandemAiCommander.ValidateUnitProduction(playerSit, CombinedArmsUnitRole.MBT);
            Assert(aiOk.Allowed && playerOk.Allowed, "Both Player and AI should produce MBT when infra + stocks exist.");
            Assert(aiOk.Spec.TreasuryCostMinor == playerOk.Spec.TreasuryCostMinor
                && aiOk.Spec.SteelPartsCost == playerOk.Spec.SteelPartsCost
                && aiOk.Spec.MunitionsCost == playerOk.Spec.MunitionsCost,
                "Player and AI unit production costs must be 100% identical.");

            // Missing MotorPool -> fails cleanly
            aiSit.StructureCounts[AiStructureRole.MotorPool] = 0;
            UnitProductionValidation noMotorPool = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            Assert(!noMotorPool.Allowed && noMotorPool.Reason.Contains("MotorPool"),
                "MBT production must fail cleanly when MotorPool is missing.");
            aiSit.StructureCounts[AiStructureRole.MotorPool] = 1;

            // Missing SteelParts -> fails cleanly
            aiSit.SteelPartsStock = 5L;
            UnitProductionValidation noSteel = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            Assert(!noSteel.Allowed && noSteel.Reason == "insufficient_steel_parts",
                "MBT production must fail cleanly when SteelParts are missing.");
            aiSit.SteelPartsStock = 100L;

            // Missing Munitions -> fails cleanly
            aiSit.MunitionsStock = 2L;
            UnitProductionValidation noMunitions = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            Assert(!noMunitions.Allowed && noMunitions.Reason == "insufficient_munitions",
                "MBT production must fail cleanly when Munitions are missing.");
            aiSit.MunitionsStock = 100L;

            // Missing Fuel -> fails cleanly
            aiSit.FuelStock = 1L;
            UnitProductionValidation noFuel = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            Assert(!noFuel.Allowed && noFuel.Reason == "insufficient_fuel",
                "MBT production must fail cleanly when Fuel is missing.");
            aiSit.FuelStock = 100L;

            // Missing Treasury -> fails cleanly
            aiSit.TreasuryMinor = 1000L;
            UnitProductionValidation noCash = TandemAiCommander.ValidateUnitProduction(aiSit, CombinedArmsUnitRole.MBT);
            Assert(!noCash.Allowed && noCash.Reason == "insufficient_treasury",
                "MBT production must fail cleanly when Treasury is insufficient.");

            // Live CivisWorldState commit test: deducts real FIFO stock + ledger cash & keeps invariants balanced!
            CivisWorldState world = CreateSeededWarfareWorld();
            var structures = new Dictionary<AiStructureRole, int> { [AiStructureRole.MotorPool] = 1 };

            long cashBefore = world.Ledger.Balance("polity:2", "cash");
            long steelBefore = world.Inventory.Available("construction_materials", "polity:2", "site:200");
            long fuelBefore = world.Inventory.Available("fuel", "polity:2", "site:200");
            long ammoBefore = world.Inventory.Available("heavy_ordnance", "polity:2", "site:200");

            bool spawned = TandemAiCommander.TryCommitUnitProduction(
                world, 2u, 200u, CombinedArmsUnitRole.MBT, structures, techTier: 2,
                hasCoastalAccess: false, tick: 5L, out UnitGroupState mbt, out string reason);
            Assert(spawned && mbt != null && reason == "ok", "Symmetric live MBT production should succeed: " + reason);

            UnitProductionSpec spec = TandemAiCommander.GetUnitSpec(CombinedArmsUnitRole.MBT);
            Assert(world.Ledger.Balance("polity:2", "cash") == cashBefore - spec.TreasuryCostMinor,
                "Cash must decrease by exact MBT treasury cost.");
            Assert(world.Inventory.Available("construction_materials", "polity:2", "site:200") == steelBefore - spec.SteelPartsCost,
                "FIFO SteelParts must decrease by exact MBT steel cost.");
            Assert(world.Inventory.Available("fuel", "polity:2", "site:200") == fuelBefore - spec.FuelCost,
                "FIFO Fuel must decrease by exact MBT fuel cost.");
            Assert(world.Inventory.Available("heavy_ordnance", "polity:2", "site:200") == ammoBefore - spec.MunitionsCost,
                "FIFO Munitions must decrease by exact MBT munitions cost.");
            world.AssertAllInvariants();

            // Drain steel to 0 and verify AI cannot fabricate a free MBT!
            long remainingSteel = world.Inventory.Available("construction_materials", "polity:2", "site:200");
            if (remainingSteel > 0L)
            {
                CivisConsumeResult drained = world.Inventory.Consume("construction_materials", remainingSteel, "polity:2", "site:200");
                world.Ledger.Post("polity:2", "expense", "inventory", drained.CostMinor, "drain_test", 6L);
            }

            bool blocked = TandemAiCommander.TryCommitUnitProduction(
                world, 2u, 200u, CombinedArmsUnitRole.MBT, structures, techTier: 2,
                hasCoastalAccess: false, tick: 7L, out UnitGroupState mbt2, out string failReason);
            Assert(!blocked && mbt2 == null && failReason == "insufficient_steel_parts",
                "AI must fail cleanly without fabricating free MBT when FIFO steel is empty.");
        }

        private static void TestPeacefulCoexistence()
        {
            var commander = new TandemAiCommander();
            AiPolitySituation sit = CreateFullMilitarySituation(polityId: 2, isPlayer: false);
            sit.Personality = PolityPersonality.Mercantile;
            sit.UnitCounts[CombinedArmsUnitRole.IFV] = 2;
            sit.UnitCounts[CombinedArmsUnitRole.MBT] = 1;
            sit.ClaimableFrontierTiles.Add(new TileCoord(5, 6));

            // Neutral Player (1) and neutral AI (3)
            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 1,
                ClosestOwnedTile = new TileCoord(5, 5),
                RivalFrontierTile = new TileCoord(8, 5),
                DistanceTiles = 3,
                FrictionMilli = 40,
                Standing = 100,
                DiplomaticState = DiplomaticState.Cooperative,
                Posture = AiThreatPosture.Peaceful
            });
            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 3,
                ClosestOwnedTile = new TileCoord(5, 5),
                RivalFrontierTile = new TileCoord(5, 8),
                DistanceTiles = 3,
                FrictionMilli = 20,
                Standing = 50,
                DiplomaticState = DiplomaticState.Cooperative,
                Posture = AiThreatPosture.Peaceful
            });

            List<AiActionOrder> orders = commander.EvaluatePolity(sit);
            Assert(!ContainsKind(orders, AiActionKind.AdvanceAlongCorridor), "Peaceful AI must never launch offensive advance.");
            Assert(!ContainsKind(orders, AiActionKind.LaunchStrikeSortie), "Peaceful AI must never launch strike sorties.");
            Assert(!ContainsKind(orders, AiActionKind.FireArtillerySupport), "Peaceful AI must never bombard neutral neighbors.");
            Assert(!ContainsKind(orders, AiActionKind.RallyAtFrontierFob), "Peaceful AI must not mobilize war rally.");

            Assert(ContainsKind(orders, AiActionKind.ClaimFrontierTile), "Peaceful AI should claim frontier tiles.");
            Assert(ContainsKind(orders, AiActionKind.EvaluateBilateralPact), "Peaceful AI should evaluate bilateral pacts.");
            Assert(ContainsKind(orders, AiActionKind.DispatchTradeConvoy), "Peaceful AI should send trade convoys.");
            Assert(ContainsKind(orders, AiActionKind.GarrisonBorder), "Peaceful AI should maintain defensive border garrison.");
        }

        private static void TestWarMobilizationAndCeasefire()
        {
            var commander = new TandemAiCommander();
            AiPolitySituation sit = CreateFullMilitarySituation(polityId: 2, isPlayer: false);
            sit.TechTier = 4;
            sit.UnitCounts[CombinedArmsUnitRole.MBT] = 2;
            sit.UnitCounts[CombinedArmsUnitRole.IFV] = 2;
            sit.UnitCounts[CombinedArmsUnitRole.Artillery] = 1;
            sit.UnitCounts[CombinedArmsUnitRole.ReconUav] = 1;
            sit.UnitCounts[CombinedArmsUnitRole.StrikeUav] = 1;
            sit.FriendlyCombatStrengthBp = 25000;
            sit.HostileCombatStrengthBp = 20000;
            sit.RoadCorridorTiles.Add(new TileCoord(6, 5));
            sit.RoadCorridorTiles.Add(new TileCoord(7, 5));

            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 1,
                ClosestOwnedTile = new TileCoord(5, 5),
                RivalFrontierTile = new TileCoord(8, 5),
                DistanceTiles = 3,
                FrictionMilli = 900,
                DiplomaticState = DiplomaticState.ActiveConflict,
                Posture = AiThreatPosture.ActiveConflict
            });
            sit.ThreatContacts.Add(new ActiveThreatContact
            {
                ContactUnitId = 5001,
                HostilePolityId = 1,
                Tile = new TileCoord(8, 5),
                EstimatedStrengthBp = 10000,
                ThreatensHq = false
            });

            List<AiActionOrder> warOrders = commander.EvaluatePolity(sit);
            Assert(ContainsKind(warOrders, AiActionKind.RallyAtFrontierFob), "Active war must rally battalions at FOB.");
            Assert(ContainsKind(warOrders, AiActionKind.AdvanceAlongCorridor), "Active war must advance along road corridor.");
            Assert(ContainsKind(warOrders, AiActionKind.LaunchReconSortie), "Active war with ReconUav + stocks must launch recon.");
            Assert(ContainsKind(warOrders, AiActionKind.LaunchStrikeSortie), "Active war with StrikeUav + stocks must launch strike.");
            Assert(ContainsKind(warOrders, AiActionKind.FireArtillerySupport), "Active war with Artillery + ammo must fire support.");
            Assert(!ContainsKind(warOrders, AiActionKind.ProposeCeasefire), "Healthy supplied war posture must not propose ceasefire.");

            // Ammo below reserve -> no strike or artillery fire
            sit.MunitionsStock = 5L;
            List<AiActionOrder> lowAmmoOrders = commander.EvaluatePolity(sit);
            Assert(!ContainsKind(lowAmmoOrders, AiActionKind.LaunchStrikeSortie), "Low munitions must block strike sortie.");
            Assert(!ContainsKind(lowAmmoOrders, AiActionKind.FireArtillerySupport), "Low munitions must block artillery support.");
            sit.MunitionsStock = 100L;

            // Outnumbered -> pull back and defend HQ!
            sit.FriendlyCombatStrengthBp = 5000;
            sit.HostileCombatStrengthBp = 25000;
            List<AiActionOrder> outnumberedOrders = commander.EvaluatePolity(sit);
            Assert(ContainsKind(outnumberedOrders, AiActionKind.DefendHqFallback), "Outnumbered polity must defend HQ.");
            Assert(!ContainsKind(outnumberedOrders, AiActionKind.AdvanceAlongCorridor), "Outnumbered polity must not suicide-advance.");

            // Supply collapse -> propose ceasefire!
            sit.FriendlyCombatStrengthBp = 20000;
            sit.HostileCombatStrengthBp = 20000;
            sit.SupplyLevelBp = PlannerConstants.SupplyCollapseBp;
            List<AiActionOrder> collapseOrders = commander.EvaluatePolity(sit);
            Assert(ContainsKind(collapseOrders, AiActionKind.ProposeCeasefire), "Supply collapse must propose ceasefire.");

            // War exhaustion threshold -> propose ceasefire!
            sit.SupplyLevelBp = 8000;
            sit.WarExhaustionBp = TandemAiCommander.CeasefireWarExhaustionBp;
            List<AiActionOrder> exhaustedOrders = commander.EvaluatePolity(sit);
            Assert(ContainsKind(exhaustedOrders, AiActionKind.ProposeCeasefire), "High war exhaustion must propose ceasefire.");
        }

        private static void TestTandemCoreIntegration()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            var grid = world.GetTileGrid();
            var lordPlanner = new LordAiPlannerSystem(world);
            var commander = new TandemAiCommander();

            TandemWorldTickReport report = commander.AdvanceTandemWorldTick(
                world, grid, lordPlanner, tick: 120L, advanceDiplomacyDay: true);

            Assert(report.CorePlannerResult != null && report.CorePlannerResult.PolitiesPlanned >= 1,
                "Core LordAiPlannerSystem must plan AI polity.");
            Assert(report.DiplomacySummary != null && report.DiplomacySummary.RelationsEvaluated >= 1,
                "Core DiplomacyEngine must evaluate bilateral relations.");
            Assert(report.OrdersByPolity.ContainsKey(2u) && report.OrdersByPolity[2u].Count > 0,
                "TandemAiCommander must emit deterministic orders for AI polity 2.");
            world.AssertAllInvariants();
        }

        private static void TestWconFireControl()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            SetActiveWar(world, 1u, 2u);

            // Spawn attacker (Polity 1) and defender (Polity 2) within direct-fire range (200 m apart)
            UnitGroupState attacker = AddLandUnit(world, 6001u, 1u, 100u, UnitClass.Armor, new TileCoord(2, 2));
            UnitGroupState defender = AddLandUnit(world, 6002u, 2u, 200u, UnitClass.Infantry, new TileCoord(2, 2));

            var bf = new CombinedArmsBattlefield(world);
            bf.EnsureLandUnit(attacker.UnitId);
            bf.EnsureLandUnit(defender.UnitId);
            bf.Land.Units[attacker.UnitId].Position = new CombatPoint(128000L, 128000L);
            bf.Land.Units[attacker.UnitId].Destination = new CombatPoint(128000L, 128000L);
            bf.Land.Units[defender.UnitId].Position = new CombatPoint(148000L, 128000L); // 200 m away (< 400 m)
            bf.Land.Units[defender.UnitId].Destination = new CombatPoint(148000L, 128000L);

            // 1. WeaponsHold -> blocks firing cleanly!
            bf.SetPolityWcon(1u, WeaponsControlOrder.WeaponsHold);
            int hpBefore = defender.HealthBp;
            int ammoBefore = attacker.AmmoBp;

            var holdSummary = bf.TickCombinedArms(10L, new[]
            {
                new BattalionOrderRequest
                {
                    UnitId = attacker.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    TargetConfirmedHostile = true,
                    LandCommand = new CombatCommand
                    {
                        UnitId = attacker.UnitId,
                        TargetUnitId = defender.UnitId,
                        Fire = true
                    }
                }
            });

            Assert(holdSummary.OrdersBlockedByWcon == 1, "WeaponsHold must block offensive fire.");
            Assert(holdSummary.LandResult.DirectShots == 0, "WeaponsHold must emit 0 direct shots.");
            Assert(defender.HealthBp == hpBefore && attacker.AmmoBp == ammoBefore,
                "WeaponsHold must neither damage target nor consume ammo.");

            // 2. WeaponsTight with unconfirmed contact -> blocks firing!
            bf.SetPolityWcon(1u, WeaponsControlOrder.WeaponsTight);
            var tightBlocked = bf.TickCombinedArms(11L, new[]
            {
                new BattalionOrderRequest
                {
                    UnitId = attacker.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    TargetConfirmedHostile = false,
                    LandCommand = new CombatCommand
                    {
                        UnitId = attacker.UnitId,
                        TargetUnitId = defender.UnitId,
                        Fire = true
                    }
                }
            });
            Assert(tightBlocked.OrdersBlockedByWcon == 1 && tightBlocked.LandResult.DirectShots == 0,
                "WeaponsTight must block firing at unconfirmed contacts.");

            // 3. Unit override WeaponsFree -> engages cleanly!
            bf.SetUnitWcon(attacker.UnitId, WeaponsControlOrder.WeaponsFree);
            var freeSummary = bf.TickCombinedArms(15L, new[]
            {
                new BattalionOrderRequest
                {
                    UnitId = attacker.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    TargetConfirmedHostile = false,
                    LandCommand = new CombatCommand
                    {
                        UnitId = attacker.UnitId,
                        TargetUnitId = defender.UnitId,
                        Fire = true
                    }
                }
            });
            Assert(freeSummary.OrdersBlockedByWcon == 0 && freeSummary.LandResult.DirectShots == 1,
                "WeaponsFree override must authorize active belligerent engagement.");
            Assert(defender.HealthBp < hpBefore && attacker.AmmoBp < ammoBefore,
                "Authorized WeaponsFree shot must deal damage and consume ammo.");
        }

        private static void TestAntiX4DirectControlIsolation()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            SetActiveWar(world, 1u, 2u);

            UnitGroupState u1 = AddLandUnit(world, 6101u, 1u, 100u, UnitClass.Armor, new TileCoord(2, 2));
            UnitGroupState u2 = AddLandUnit(world, 6102u, 1u, 100u, UnitClass.Armor, new TileCoord(2, 2));
            UnitGroupState u3 = AddLandUnit(world, 6103u, 1u, 100u, UnitClass.Infantry, new TileCoord(2, 2));

            var bf = new CombinedArmsBattlefield(world);
            bf.RegisterBattalion(900u, u1.UnitId, u2.UnitId, u3.UnitId);

            bf.EnsureLandUnit(u1.UnitId);
            bf.EnsureLandUnit(u2.UnitId);
            bf.EnsureLandUnit(u3.UnitId);

            CombatPoint startPos = new CombatPoint(128000L, 128000L);
            bf.Land.Units[u1.UnitId].Position = startPos;
            bf.Land.Units[u1.UnitId].Destination = startPos;
            bf.Land.Units[u2.UnitId].Position = startPos;
            bf.Land.Units[u2.UnitId].Destination = startPos;
            bf.Land.Units[u3.UnitId].Position = startPos;
            bf.Land.Units[u3.UnitId].Destination = startPos;

            // Player takes direct control of ONLY Unit 6101!
            bf.TakeDirectControl(u1.UnitId, tick: 1L);
            Assert(bf.GetUnitAuthority(u1.UnitId) == InputAuthorityTier.PlayerDirect, "Unit 6101 must be PlayerDirect.");
            Assert(bf.GetUnitAuthority(u2.UnitId) == InputAuthorityTier.AiDoctrine, "Sibling 6102 must remain AiDoctrine.");
            Assert(bf.GetUnitAuthority(u3.UnitId) == InputAuthorityTier.AiDoctrine, "Sibling 6103 must remain AiDoctrine.");

            CombatPoint aiGoal = new CombatPoint(192000L, 128000L);
            var orders = new[]
            {
                new BattalionOrderRequest
                {
                    UnitId = u1.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    LandCommand = new CombatCommand { UnitId = u1.UnitId, HasMoveDestination = true, MoveDestination = aiGoal }
                },
                new BattalionOrderRequest
                {
                    UnitId = u2.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    LandCommand = new CombatCommand { UnitId = u2.UnitId, HasMoveDestination = true, MoveDestination = aiGoal }
                },
                new BattalionOrderRequest
                {
                    UnitId = u3.UnitId,
                    Domain = Domain.Land,
                    IssuerTier = InputAuthorityTier.AiDoctrine,
                    LandCommand = new CombatCommand { UnitId = u3.UnitId, HasMoveDestination = true, MoveDestination = aiGoal }
                }
            };

            CombinedArmsTickSummary tickRes = bf.TickCombinedArms(2L, orders);
            Assert(tickRes.OrdersSuppressedByAuthority == 1,
                "Exactly 1 AI order (for PlayerDirect unit 6101) must be suppressed.");
            Assert(tickRes.OrdersExecuted == 2,
                "Both sibling battalion units (6102 & 6103) must execute their AiDoctrine orders uninterrupted.");
            Assert(bf.Land.Units[u1.UnitId].Position.Equals(startPos),
                "PlayerDirect unit 6101 must NOT be moved by suppressed AiDoctrine order.");
            Assert(bf.Land.Units[u2.UnitId].Position.XCm > startPos.XCm,
                "Sibling 6102 must advance under AiDoctrine while player directly drives 6101.");
            Assert(bf.Land.Units[u3.UnitId].Position.XCm > startPos.XCm,
                "Sibling 6103 must advance under AiDoctrine while player directly drives 6101.");

            // Player directly drives Unit 6101 south via GroundDirectDriveController
            DirectDriveResult drive = bf.StepDirectDrive(u1.UnitId, new CombatPoint(128000L, 100000L), 500L,
                InputAuthorityTier.PlayerDirect, tick: 3L);
            Assert(drive.Position.YCm < startPos.YCm, "PlayerDirect StepDirectDrive must move unit 6101 south.");

            // Release direct control -> unit 6101 resumes AiDoctrine cleanly
            bf.ReleaseDirectControl(u1.UnitId, tick: 4L);
            Assert(bf.GetUnitAuthority(u1.UnitId) == InputAuthorityTier.AiDoctrine,
                "Releasing direct control must restore Unit 6101 to AiDoctrine.");
            var resumeRes = bf.TickCombinedArms(5L, new[] { orders[0] });
            Assert(resumeRes.OrdersSuppressedByAuthority == 0 && resumeRes.OrdersExecuted == 1,
                "Released unit must resume accepting AiDoctrine orders.");
        }

        private static void TestHullArmorAndNavalDraft()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            UnitGroupState tank = AddLandUnit(world, 6201u, 2u, 200u, UnitClass.Armor, new TileCoord(3, 3));

            // Water grid with cell (0,0) shallow 300 cm (3m) and cell (1,0) deep 700 cm (7m)
            var waterField = new SampledWaterField(NavalConstants.CellSizeCm);
            var shore = new SampledShoreline(NavalConstants.CellSizeCm);
            waterField.Set(new NavalCellCoord(0, 0), 300);
            waterField.Set(new NavalCellCoord(1, 0), 700);
            var waterGrid = new WaterNavGrid(4, 4, waterField, shore, NavalConstants.CellSizeCm);

            var bf = new CombinedArmsBattlefield(world, waterGrid: waterGrid);
            bf.EnsureLandUnit(tank.UnitId);
            bf.Land.Units[tank.UnitId].HeadingIndex = 0; // Facing East (+X)

            // 1. Frontal hit from East (+X): consumes ERA tile
            CombatPoint frontAttacker = bf.Land.Units[tank.UnitId].Position + new CombatPoint(10000L, 0L);
            CombinedArmsArmorImpactReport frontHit = bf.ResolveDirectionalArmorHit(
                tank.UnitId, frontAttacker, ArmorDamageKind.CE, penetrationMm: 900, damageBp: 2000, tick: 1L);
            Assert(frontHit.EraConsumed, "Frontal CE hit must consume an ERA panel on 13-zone HullArmorState.");

            // 2. Flanking left-side heavy hits until AmmoCookOff component kill triggers
            CombatPoint leftAttacker = bf.Land.Units[tank.UnitId].Position + new CombatPoint(0L, 10000L);
            CombinedArmsArmorImpactReport flankHit = bf.ResolveDirectionalArmorHit(
                tank.UnitId, leftAttacker, ArmorDamageKind.KE, penetrationMm: 800, damageBp: 10000, tick: 2L);
            Assert(flankHit.Penetrated, "Heavy KE flank shot must penetrate HullLeft/TurretLeft.");
            Assert(flankHit.RemainingHealthBp < CivisConstants.BasisPointsMax,
                "Penetrating hull armor hit must reduce canonical UnitGroupState.HealthBp.");

            // 3. Naval draft enforcement via Wsii.Civis.Core.Naval.WaterNavGrid
            Assert(bf.Navy.Grid.CanNavigate(new NavalCellCoord(0, 0), UnitClass.PatrolCraft),
                "PatrolCraft (2m draft) must navigate 3m shallow water cell.");
            Assert(!bf.Navy.Grid.CanNavigate(new NavalCellCoord(0, 0), UnitClass.Frigate),
                "Frigate (5m draft) must be blocked from 3m shallow water cell.");
            Assert(bf.Navy.Grid.CanNavigate(new NavalCellCoord(1, 0), UnitClass.Frigate),
                "Frigate (5m draft) must navigate 7m deep water cell.");
        }

        private static void TestVfxBudgetGovernor()
        {
            var gov = new VfxBudgetGovernor(maxActiveVfx: 4);

            // Distance LOD culling: AmbientSmoke at 900m (> 800m) rejected; CriticalImpact at 900m accepted
            VfxBudgetDecision farSmoke = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.AmbientSmoke, 900L, 5), 0L);
            Assert(!farSmoke.Accepted && farSmoke.Reason == "culled_distance_lod",
                "AmbientSmoke beyond LOD distance must be culled.");

            // Fill cap (4) with AmbientSmoke
            for (int i = 0; i < 4; i++)
            {
                VfxBudgetDecision d = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.AmbientSmoke, 100L + i * 50L, 10), 0L);
                Assert(d.Accepted, "Initial smoke spawn within cap must be accepted.");
            }

            Assert(gov.ActiveCount == 4, "Pool must be at cap (4).");

            // Higher priority Tracer / AaIntercept / CriticalImpact must evict AmbientSmoke without exceeding cap!
            VfxBudgetDecision tracer = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.Tracer, 200L, 10), 1L);
            VfxBudgetDecision aa = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.AaIntercept, 300L, 10), 1L);
            VfxBudgetDecision crit1 = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 400L, 10), 1L);
            VfxBudgetDecision crit2 = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 500L, 10), 1L);

            Assert(tracer.Accepted && tracer.EvictedInstanceId > 0, "Tracer must evict AmbientSmoke.");
            Assert(aa.Accepted && aa.EvictedInstanceId > 0, "AaIntercept must evict lower priority.");
            Assert(crit1.Accepted && crit2.Accepted, "CriticalImpact must evict lower priority.");
            Assert(gov.ActiveCount == 4 && gov.CountByCategory(VfxCategory.AmbientSmoke) == 0,
                "Cap must remain 4 with all AmbientSmoke evicted.");

            // Fill all 4 slots with CriticalImpact -> AmbientSmoke & Tracer must now be rejected (budget full)
            gov.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 100L, 10), 1L);
            gov.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 120L, 10), 1L);
            Assert(gov.CountByCategory(VfxCategory.CriticalImpact) == 4, "All 4 slots should hold CriticalImpact.");

            VfxBudgetDecision rejectedSmoke = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.AmbientSmoke, 50L, 10), 1L);
            Assert(!rejectedSmoke.Accepted && rejectedSmoke.Reason == "culled_budget_full",
                "Low-priority smoke must not evict CriticalImpact.");

            // Massive barrage stress test (1,000 requests) -> ActiveCount NEVER exceeds hard cap!
            for (int i = 0; i < 1000; i++)
            {
                VfxCategory cat = (VfxCategory)(i % 4);
                gov.TrySpawn(new VfxSpawnRequest(cat, (i % 20) * 50L, 5), currentTick: 2L + (i / 100));
                Assert(gov.ActiveCount <= gov.MaxActiveVfx, "VfxBudgetGovernor exceeded hard cap!");
            }

            // Expiry tick clears all elapsed VFX
            int expired = gov.Tick(1000L);
            Assert(expired > 0 && gov.ActiveCount == 0, "Advancing tick past expiry must clear active VFX.");
        }

        private static void TestUrbanDamageTracker()
        {
            var tracker = new UrbanDamageTracker();
            UrbanLotState lot = tracker.RegisterLot(
                lotId: 42,
                ownerPolityId: 1u,
                tile: new TileCoord(3, 3),
                baseOutputCapacity: 200,
                baseHousingCapacity: 100,
                baseSteelPartsCost: 40,
                baseLaborUnits: 20);

            Assert(lot.StructuralHpBp == 10000 && lot.EffectiveOutputCapacity == 200 && lot.EffectiveHousingCapacity == 100,
                "Intact lot must have 100% capacity.");

            // Partial damage: 5000 bp (50%)
            LotDamageResult half = tracker.ApplyStructuralDamage(42, 5000, tick: 10L, attackerUnitId: 7001u);
            Assert(half.RemainingHpBp == 5000 && !half.CollapsedNow, "50% damage must leave 5000 bp intact.");
            Assert(half.EffectiveOutputCapacity == 100 && half.EffectiveHousingCapacity == 50,
                "Output and housing capacity must degrade proportionally at 50% HP.");
            Assert(half.RequiredSteelParts == 20 && half.RequiredLabor == 10,
                "Repair requirement at 50% damage must be 20 steel + 10 labor.");
            Assert(tracker.PendingCollapseEvents.Count == 0, "Partial damage must not emit LotCollapseEvent.");

            // Collapse: apply 6000 bp (clamps to 0 bp)
            LotDamageResult collapse = tracker.ApplyStructuralDamage(42, 6000, tick: 11L, attackerUnitId: 7001u);
            Assert(collapse.RemainingHpBp == 0 && collapse.CollapsedNow, "Lot must collapse at 0 bp.");
            Assert(collapse.EffectiveOutputCapacity == 0 && collapse.EffectiveHousingCapacity == 0,
                "Collapsed lot must have 0 output and 0 housing.");
            Assert(tracker.PendingCollapseEvents.Count == 1, "Collapse must emit exactly one LotCollapseEvent.");
            Assert(tracker.PendingCollapseEvents[0].LotId == 42
                && tracker.PendingCollapseEvents[0].ReconstructionSteelParts == 40
                && tracker.PendingCollapseEvents[0].ReconstructionLabor == 20,
                "LotCollapseEvent must carry LotId and full reconstruction materials.");

            // Additional hit on already-collapsed lot must NOT emit duplicate collapse event
            LotDamageResult repeat = tracker.ApplyStructuralDamage(42, 1000, tick: 12L, attackerUnitId: 7001u);
            Assert(!repeat.CollapsedNow && tracker.PendingCollapseEvents.Count == 1,
                "Repeated damage on collapsed lot must not duplicate LotCollapseEvent.");

            List<LotCollapseEvent> drained = tracker.DrainCollapseEvents();
            Assert(drained.Count == 1 && tracker.PendingCollapseEvents.Count == 0, "DrainCollapseEvents must clear queue.");

            // Insufficient materials repair fails cleanly
            bool badRepair = tracker.TryApplyRepair(42, 5000, steelPartsSupplied: 5, laborSupplied: 10, out _, out _);
            Assert(!badRepair && lot.StructuralHpBp == 0, "Repair without enough SteelParts must fail cleanly.");

            // Valid repair consumes exact materials and restores proportional capacity
            bool okRepair = tracker.TryApplyRepair(42, 5000, steelPartsSupplied: 25, laborSupplied: 15,
                out int steelUsed, out int laborUsed);
            Assert(okRepair && steelUsed == 20 && laborUsed == 10, "Repair must consume exact 20 steel + 10 labor.");
            Assert(lot.StructuralHpBp == 5000 && lot.EffectiveOutputCapacity == 100 && lot.EffectiveHousingCapacity == 50,
                "Repaired lot must restore proportional output/housing.");
        }

        private static void TestArtilleryUrbanStrikeIntegration()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            SetActiveWar(world, 1u, 2u);

            UnitGroupState arty = AddLandUnit(world, 6301u, 1u, 100u, UnitClass.Artillery, new TileCoord(2, 2));
            var bf = new CombinedArmsBattlefield(world);
            bf.EnsureLandUnit(arty.UnitId);
            bf.UrbanDamage.RegisterLot(77, ownerPolityId: 2u, tile: new TileCoord(4, 2),
                baseOutputCapacity: 100, baseHousingCapacity: 80, baseSteelPartsCost: 30, baseLaborUnits: 15);

            // Blocked under WeaponsHold
            bf.SetUnitWcon(arty.UnitId, WeaponsControlOrder.WeaponsHold);
            int ammoBefore = arty.AmmoBp;
            bool held = bf.TryExecuteArtilleryUrbanStrike(arty.UnitId, 77, 5000,
                InputAuthorityTier.AiDoctrine, true, tick: 1L, cameraDistanceMeters: 250L,
                out _, out string holdReason);
            Assert(!held && holdReason == "wcon_hold" && arty.AmmoBp == ammoBefore,
                "Artillery urban strike must be blocked under WeaponsHold without spending ammo.");

            // Authorized under WeaponsFree -> damages lot, consumes ammo, spawns CriticalImpact VFX, collapses on 2nd salvo
            bf.SetUnitWcon(arty.UnitId, WeaponsControlOrder.WeaponsFree);
            bool hit1 = bf.TryExecuteArtilleryUrbanStrike(arty.UnitId, 77, 6000,
                InputAuthorityTier.PlayerRts, true, tick: 2L, cameraDistanceMeters: 250L,
                out LotDamageResult res1, out string ok1);
            Assert(hit1 && ok1 == "ok" && res1.RemainingHpBp == 4000 && !res1.CollapsedNow,
                "First artillery strike must reduce lot HP to 4000 bp.");
            Assert(arty.AmmoBp == ammoBefore - CombatConstants.ArtilleryConsumptionAmmoBp,
                "Artillery strike must deduct real ArtilleryConsumptionAmmoBp.");
            Assert(bf.VfxBudget.CountByCategory(VfxCategory.CriticalImpact) == 1,
                "Artillery strike must budget a CriticalImpact VFX.");

            bool hit2 = bf.TryExecuteArtilleryUrbanStrike(arty.UnitId, 77, 5000,
                InputAuthorityTier.PlayerRts, true, tick: 3L, cameraDistanceMeters: 250L,
                out LotDamageResult res2, out string ok2);
            Assert(hit2 && ok2 == "ok" && res2.RemainingHpBp == 0 && res2.CollapsedNow,
                "Second artillery strike must collapse lot at 0 bp.");
            Assert(bf.UrbanDamage.PendingCollapseEvents.Count == 1
                && bf.UrbanDamage.PendingCollapseEvents[0].LotId == 77,
                "Collapsed urban lot must emit LotCollapseEvent for SGModEdit removal.");
        }

        private static void TestAirRoeAndWhisperOfWar()
        {
            CivisWorldState world = CreateSeededWarfareWorld();
            var airUnit = new UnitGroupState
            {
                UnitId = 6401u,
                PolityId = 1u,
                Domain = Domain.Air,
                Class = UnitClass.CAS,
                HomeSiteId = 100u,
                Tile = new TileCoord(2, 2),
                HealthBp = CivisConstants.BasisPointsMax,
                AmmoBp = CivisConstants.BasisPointsMax,
                SupplyBp = CivisConstants.BasisPointsMax
            };
            world.Units[airUnit.UnitId] = airUnit;

            var bf = new CombinedArmsBattlefield(world);

            // Cooperative relation -> AirEngagementPolicy holds fire
            bool peaceAuth = bf.EvaluateFireAuthorization(airUnit.UnitId, 2u, true, tick: 1L, out string peaceReason);
            Assert(!peaceAuth && peaceReason.StartsWith("air_roe_blocked:", StringComparison.Ordinal),
                "Neutral relation must block air engagement via AirEngagementPolicy.");

            // Escalate to ActiveConflict -> AirEngagementPolicy permits Engage, unless WeaponsHold is active
            SetActiveWar(world, 1u, 2u);
            bool warAuth = bf.EvaluateFireAuthorization(airUnit.UnitId, 2u, true, tick: 2L, out string warReason);
            Assert(warAuth && warReason == "ok", "ActiveConflict + WeaponsFree must permit air engagement.");

            bf.SetPolityWcon(1u, WeaponsControlOrder.WeaponsHold);
            bool holdAuth = bf.EvaluateFireAuthorization(airUnit.UnitId, 2u, true, tick: 3L, out string holdReason);
            Assert(!holdAuth && holdReason == "wcon_hold", "WeaponsHold must override air engagement even at war.");

            // WhisperOfWar posture triggers mobilization in TandemAiCommander
            var commander = new TandemAiCommander();
            AiPolitySituation sit = CreateFullMilitarySituation(polityId: 2u, isPlayer: false);
            sit.UnitCounts[CombinedArmsUnitRole.MBT] = 2;
            sit.FriendlyCombatStrengthBp = 15000;
            sit.RivalBorders.Add(new RivalBorderVector
            {
                RivalPolityId = 1u,
                ClosestOwnedTile = new TileCoord(5, 5),
                RivalFrontierTile = new TileCoord(7, 5),
                DistanceTiles = 2,
                FrictionMilli = 600,
                DiplomaticState = DiplomaticState.Strained,
                Posture = TandemAiCommander.PostureFromDiplomaticState(DiplomaticState.Strained, whisperOfWar: true),
                WhisperOfWarActive = true
            });
            List<AiActionOrder> whisperOrders = commander.EvaluatePolity(sit);
            Assert(ContainsKind(whisperOrders, AiActionKind.RallyAtFrontierFob)
                && ContainsKind(whisperOrders, AiActionKind.AdvanceAlongCorridor),
                "WhisperOfWar trigger must mobilize TandemAiCommander battalions.");
        }

        private static void TestDefectInjection()
        {
            // VfxBudgetGovernor defects
            AssertThrows<ArgumentOutOfRangeException>(() => new VfxBudgetGovernor(0), "Zero VFX cap must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => new VfxBudgetGovernor(-5), "Negative VFX cap must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => new VfxBudgetGovernor(16, -1L), "Negative LOD distance must throw.");
            var gov = new VfxBudgetGovernor(8);
            AssertThrows<ArgumentOutOfRangeException>(() => gov.Tick(-1L), "Negative tick must throw.");
            VfxBudgetDecision badDur = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.Tracer, 100L, 0), 0L);
            Assert(!badDur.Accepted && badDur.Reason == "invalid_request", "Zero duration VFX must be rejected.");
            VfxBudgetDecision negDist = gov.TrySpawn(new VfxSpawnRequest(VfxCategory.Tracer, -10L, 5), 0L);
            Assert(!negDist.Accepted && negDist.Reason == "invalid_request", "Negative distance VFX must be rejected.");

            // UrbanDamageTracker defects
            var tracker = new UrbanDamageTracker();
            AssertThrows<ArgumentOutOfRangeException>(() => tracker.RegisterLot(0, 1u, new TileCoord(0, 0), 10, 10),
                "Non-positive LotId must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => tracker.RegisterLot(1, 1u, new TileCoord(0, 0), -1, 10),
                "Negative capacity must throw.");
            tracker.RegisterLot(1, 1u, new TileCoord(0, 0), 10, 10);
            AssertThrows<ArgumentException>(() => tracker.RegisterLot(1, 1u, new TileCoord(0, 0), 10, 10),
                "Duplicate LotId must throw.");
            AssertThrows<KeyNotFoundException>(() => tracker.ApplyStructuralDamage(999, 100, 0L),
                "Unknown LotId damage must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => tracker.ApplyStructuralDamage(1, 0, 0L),
                "Zero damageBp must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => tracker.ApplyStructuralDamage(1, -50, 0L),
                "Negative damageBp must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => tracker.ApplyStructuralDamage(1, 100, -1L),
                "Negative tick must throw.");

            // TandemAiCommander defects
            var commander = new TandemAiCommander();
            AssertThrows<ArgumentNullException>(() => commander.EvaluatePolity(null), "Null situation must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => commander.EvaluatePolity(new AiPolitySituation { TechTier = 0 }),
                "TechTier 0 must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => commander.EvaluatePolity(new AiPolitySituation { TechTier = 5 }),
                "TechTier 5 must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => commander.EvaluatePolity(new AiPolitySituation { TreasuryMinor = -1L }),
                "Negative treasury must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => commander.EvaluatePolity(new AiPolitySituation { SteelPartsStock = -1L }),
                "Negative steel stock must throw.");

            // CombinedArmsBattlefield defects
            CivisWorldState world = CreateSeededWarfareWorld();
            var bf = new CombinedArmsBattlefield(world);
            AssertThrows<ArgumentOutOfRangeException>(() => bf.SetPolityWcon(1u, (WeaponsControlOrder)99),
                "Invalid WCON enum must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => bf.SetUnitAuthority(6001u, (InputAuthorityTier)99, 0L),
                "Invalid InputAuthorityTier must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => bf.RegisterBattalion(0u, 6001u),
                "Zero battalionId must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => bf.TickCombinedArms(-1L),
                "Negative tick in TickCombinedArms must throw.");
        }

        // --- Helpers ---

        private static bool ContainsBuild(List<AiActionOrder> orders, AiStructureRole role)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                if (orders[i].Kind == AiActionKind.BuildStructure && orders[i].StructureRole == role)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsTechUpgrade(List<AiActionOrder> orders, int targetTier)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                if (orders[i].Kind == AiActionKind.UpgradeTechTier && orders[i].TargetTechTier == targetTier)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsKind(List<AiActionOrder> orders, AiActionKind kind)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                if (orders[i].Kind == kind)
                {
                    return true;
                }
            }

            return false;
        }

        private static void AssertDefensePlacementAndHeading(
            List<AiActionOrder> orders,
            AiStructureRole role,
            TileCoord expectedTile,
            int expectedDegrees)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                if (orders[i].Kind == AiActionKind.BuildStructure && orders[i].StructureRole == role)
                {
                    Assert(orders[i].TargetTile.Equals(expectedTile),
                        role + " expected on frontier tile " + expectedTile + ", got " + orders[i].TargetTile);
                    Assert(orders[i].FacingDegrees == expectedDegrees,
                        role + " expected heading " + expectedDegrees + " deg, got " + orders[i].FacingDegrees);
                    return;
                }
            }

            throw new InvalidOperationException("Expected defensive build order for " + role + " was not emitted.");
        }

        private static AiPolitySituation CreateFullMilitarySituation(uint polityId, bool isPlayer)
        {
            var sit = new AiPolitySituation
            {
                PolityId = polityId,
                Tick = 50L,
                Personality = PolityPersonality.Expansionist,
                TechTier = 3,
                IsPlayerPolity = isPlayer,
                TreasuryMinor = 3000000L,
                SteelPartsStock = 200L,
                FuelStock = 150L,
                MunitionsStock = 150L,
                SupplyLevelBp = 9000,
                HqTile = new TileCoord(5, 5),
                HasCoastalAccess = true,
                CoastalTile = new TileCoord(0, 5)
            };
            sit.OwnedTiles.Add(new TileCoord(5, 5));
            sit.StructureCounts[AiStructureRole.CommandHq] = 1;
            sit.StructureCounts[AiStructureRole.SupplyDepot] = 1;
            sit.StructureCounts[AiStructureRole.PowerIndustrialYard] = 1;
            sit.StructureCounts[AiStructureRole.CivilianDistrict] = 1;
            sit.StructureCounts[AiStructureRole.Barracks] = 1;
            sit.StructureCounts[AiStructureRole.MotorPool] = 1;
            sit.StructureCounts[AiStructureRole.RadarStation] = 1;
            sit.StructureCounts[AiStructureRole.SamBattery] = 1;
            sit.StructureCounts[AiStructureRole.FrontierFob] = 1;
            sit.StructureCounts[AiStructureRole.ArtilleryFirebase] = 1;
            sit.StructureCounts[AiStructureRole.Airfield] = 1;
            sit.StructureCounts[AiStructureRole.NavalPier] = 1;
            return sit;
        }

        private static CivisWorldState CreateSeededWarfareWorld()
        {
            var world = new CivisWorldState();
            world.Polities.Clear();
            world.Sites.Clear();
            world.Relations.Clear();
            world.Units.Clear();
            world.Ledger.Clear();
            world.Events.Clear();
            world.WorldSizeMeters = 8192f;
            world.GridDimension = 16;

            var store = new CivisStore(CivisGoodsCatalog.CreateDefault());
            world.AttachCombat(new FlatTerrainHeightField(), new NoUrbanCoverSampler(), store);

            AddPolityWithHq(world, 1u, "Player Republic", PolityType.Player, 100u, new TileCoord(2, 2), 10000000L);
            AddPolityWithHq(world, 2u, "Iron Directorate", PolityType.Lord, 200u, new TileCoord(10, 10), 10000000L);

            // Stock FIFO goods at site 200 for Polity 2 (matching ledger inventory book value)
            StockSiteGoods(world, 2u, 200u, "construction_materials", 100L, 1000L, 0L);
            StockSiteGoods(world, 2u, 200u, "fuel", 100L, 500L, 0L);
            StockSiteGoods(world, 2u, 200u, "heavy_ordnance", 100L, 30000L, 0L);
            StockSiteGoods(world, 2u, 200u, "small_arms_ammo", 100L, 2500L, 0L);
            StockSiteGoods(world, 2u, 200u, "food", 100L, 200L, 0L);

            world.GetOrCreateRelation(1u, 2u);
            world.AssertAllInvariants();
            return world;
        }

        private static void AddPolityWithHq(
            CivisWorldState world,
            uint polityId,
            string name,
            PolityType type,
            uint hqSiteId,
            TileCoord tile,
            long treasuryMinor)
        {
            var polity = new PolityState
            {
                PolityId = polityId,
                Name = name,
                Type = type,
                HqSiteId = hqSiteId,
                TreasuryMinor = treasuryMinor,
                Flags = type == PolityType.Player
                    ? PolityFlags.TradeEnabled
                    : (PolityFlags.AiEnabled | PolityFlags.TradeEnabled)
            };
            polity.OwnedTiles.Add(tile);
            world.Polities[polityId] = polity;

            world.Sites[hqSiteId] = new BaseSiteState
            {
                SiteId = hqSiteId,
                Name = name + " HQ",
                Type = SiteType.MainHQ,
                OwnerPolityId = polityId,
                Tile = tile,
                WorldPosition = world.GetTileGrid().TileToWorldCenter(tile),
                HealthBp = CivisConstants.BasisPointsMax,
                SupplyLevelBp = 9000
            };

            string ownerKey = "polity:" + polityId;
            world.Ledger.Post(ownerKey, "cash", "opening_equity", treasuryMinor, "seed_cash", 0L);
        }

        private static void StockSiteGoods(
            CivisWorldState world,
            uint polityId,
            uint siteId,
            string resourceId,
            long qty,
            long unitCostMinor,
            long tick)
        {
            string ownerKey = "polity:" + polityId;
            string siteKey = "site:" + siteId;
            world.Inventory.Add(ownerKey, siteKey, siteKey, resourceId, qty, unitCostMinor, tick);
            long totalCost = checked(qty * unitCostMinor);
            world.Ledger.Post(ownerKey, "inventory", "opening_equity", totalCost, "seed_" + resourceId, tick);
        }

        private static UnitGroupState AddLandUnit(
            CivisWorldState world,
            uint unitId,
            uint polityId,
            uint homeSiteId,
            UnitClass unitClass,
            TileCoord tile)
        {
            var unit = new UnitGroupState
            {
                UnitId = unitId,
                PolityId = polityId,
                Domain = Domain.Land,
                Class = unitClass,
                HomeSiteId = homeSiteId,
                Tile = tile,
                WorldPosition = world.GetTileGrid().TileToWorldCenter(tile),
                HealthBp = CivisConstants.BasisPointsMax,
                MoraleBp = CivisConstants.BasisPointsMax,
                AmmoBp = CivisConstants.BasisPointsMax,
                SupplyBp = CivisConstants.BasisPointsMax,
                Order = UnitOrder.Hold,
                SubEntityCount = 8,
                ActiveSubEntities = 8
            };
            world.Units[unitId] = unit;
            return unit;
        }

        private static void SetActiveWar(CivisWorldState world, uint a, uint b)
        {
            DiplomaticRelationState rel = world.GetOrCreateRelation(a, b);
            rel.State = DiplomaticState.ActiveConflict;
            rel.BorderTensionMilli = 1000;
        }
    }
}
