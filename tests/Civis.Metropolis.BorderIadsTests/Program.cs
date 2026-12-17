using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.BorderAndIads;
using Civis.Metropolis.CoreAdapter.Economy;
using Wsii.Civis.Core;

namespace Civis.Metropolis.BorderIadsTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            string repoRoot = LocateRepoRoot();
            Console.WriteLine("[BorderIadsTests] Repo root: " + repoRoot);

            Run("BorderIads_ZeroUnityRefsAndZeroFloatTypes", TestZeroUnityAndZeroFloat);
            Run("Catalog29_LoadsAll29StructuresAcross6Families_ValidSlotsAndRenderPaths", () => TestCatalog29LoadsAndValidates(repoRoot));
            Run("Catalog29_DefectInjection_FailClosedOnDuplicatesBadSlotsFloatsAndBadGoods", () => TestCatalog29DefectInjection(repoRoot));
            Run("BorderCheckpoint_TollCollectionIntoCivisLedger_ZeroSumPreserved", TestBorderCheckpointTollsAndLedger);
            Run("BorderCheckpoint_EmbargoBlockedAndWartimeLockdown_BlockHostileAndSanctioned", TestEmbargoAndWartimeLockdown);
            Run("BorderCheckpoint_FortificationSynergy_GuardTowersWallsBunkersDragonsTeeth", TestFortificationSynergy);
            Run("DelegatoryBot_SelectivePlayerDelegation_IsolatesManualHats", () => TestSelectivePlayerDelegation(repoRoot));
            Run("DelegatoryBot_PlayerAiSymmetryAndZeroCheatBudgetGuard", () => TestPlayerAiSymmetryAndZeroCheat(repoRoot));
            Run("DelegatoryBot_Full3HatCoordinatedPlan_MayorPresidentGeneralWarAndPeace", () => TestFull3HatCoordinatedPlan(repoRoot));

            Console.WriteLine();
            Console.WriteLine($"[BorderIadsTests] Summary: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex);
            }
        }

        private static void TestZeroUnityAndZeroFloat()
        {
            Assembly coreAdapterAsm = typeof(FullStructureCatalog).Assembly;
            AssemblyName[] refs = coreAdapterAsm.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                string name = refs[i].Name ?? string.Empty;
                Assert(!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Unity assemblies: " + name);
                Assert(!name.StartsWith("Game", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Game assemblies: " + name);
                Assert(!name.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference BepInEx assemblies: " + name);
                Assert(!string.Equals(name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Assembly-CSharp.");
                Assert(!string.Equals(name, "0Harmony", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference 0Harmony.");
                Assert(!string.Equals(name, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Newtonsoft.Json.");
            }

            Type[] types = coreAdapterAsm.GetTypes();
            int count = 0;
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (!string.Equals(t.Namespace, "Civis.Metropolis.CoreAdapter.BorderAndIads", StringComparison.Ordinal))
                {
                    continue;
                }

                count++;
                FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                for (int f = 0; f < fields.Length; f++)
                {
                    AssertNoFloat(fields[f].FieldType, t.Name + "." + fields[f].Name);
                }

                PropertyInfo[] props = t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                for (int p = 0; p < props.Length; p++)
                {
                    AssertNoFloat(props[p].PropertyType, t.Name + "." + props[p].Name);
                }

                MethodInfo[] methods = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                for (int m = 0; m < methods.Length; m++)
                {
                    MethodInfo mi = methods[m];
                    AssertNoFloat(mi.ReturnType, t.Name + "." + mi.Name + " return");
                    ParameterInfo[] parms = mi.GetParameters();
                    for (int pi = 0; pi < parms.Length; pi++)
                    {
                        AssertNoFloat(parms[pi].ParameterType, t.Name + "." + mi.Name + "(" + parms[pi].Name + ")");
                    }
                }
            }

            Assert(count >= 12, "Expected >= 12 types in BorderAndIads namespace, found " + count);
        }

        private static void AssertNoFloat(Type type, string label)
        {
            Assert(type != typeof(float) && type != typeof(double) && type != typeof(decimal),
                "Floating-point type forbidden in BorderAndIads namespace: " + label + " (" + type.Name + ")");
        }

        private static void TestCatalog29LoadsAndValidates(string repoRoot)
        {
            FullStructureCatalog catalog = FullStructureCatalogLoader.LoadFromModRoot(repoRoot);
            Assert(catalog.SchemaVersion == 1, "Expected schemaVersion 1.");
            Assert(catalog.PackId == "modern-default-structures-29", "Unexpected PackId: " + catalog.PackId);
            Assert(catalog.Structures.Count == 29, "Expected 29 structures, got " + catalog.Structures.Count);

            Assert(catalog.GetByFamily(StructureFamily.CommandIntelCivilDefense).Count == 4, "Expected 4 CommandIntelCivilDefense.");
            Assert(catalog.GetByFamily(StructureFamily.LayeredIadsAndEw).Count == 6, "Expected 6 LayeredIadsAndEw.");
            Assert(catalog.GetByFamily(StructureFamily.OffenseAndFireSupport).Count == 6, "Expected 6 OffenseAndFireSupport.");
            Assert(catalog.GetByFamily(StructureFamily.FortificationsAndBorder).Count == 5, "Expected 5 FortificationsAndBorder.");
            Assert(catalog.GetByFamily(StructureFamily.WarEconomyAndLogistics).Count == 4, "Expected 4 WarEconomyAndLogistics.");
            Assert(catalog.GetByFamily(StructureFamily.AirAndNaval).Count == 4, "Expected 4 AirAndNaval.");

            IReadOnlyList<CatalogStructureDefinition> parcels = catalog.GetByRenderPath(StructureRenderPath.ParcelBuilding);
            IReadOnlyList<CatalogStructureDefinition> props = catalog.GetByRenderPath(StructureRenderPath.VpigProp);
            Assert(parcels.Count == 20, "Expected 20 ParcelBuilding entries, got " + parcels.Count);
            Assert(props.Count == 9, "Expected 9 VpigProp entries, got " + props.Count);

            for (int slot = 40; slot <= 59; slot++)
            {
                CatalogStructureDefinition bySlot = catalog.GetByServiceSlot(slot);
                Assert(bySlot.RenderPath == StructureRenderPath.ParcelBuilding, "Slot " + slot + " must be ParcelBuilding.");
                Assert(bySlot.ServiceSlot == slot, "Slot mismatch for " + bySlot.Id);
            }

            CatalogStructureDefinition checkpoint = catalog.GetRequired("border_checkpoint_toll_gate");
            Assert(checkpoint.Code == "D5", "Expected D5 for border_checkpoint_toll_gate.");
            Assert(checkpoint.RoadSnapped, "Border checkpoint must be roadSnapped=true.");
            Assert(checkpoint.RenderPath == StructureRenderPath.VpigProp, "Border checkpoint must use VpigProp.");
            Assert(checkpoint.ServiceSlot == null, "Border checkpoint must have null ServiceSlot.");

            CatalogStructureDefinition pier = catalog.GetRequired("naval_dockyard_pier");
            Assert(pier.RequiresCoast && pier.ServiceSlot == 59, "F3 Naval Pier must require coast and occupy None59.");

            CatalogStructureDefinition antiship = catalog.GetRequired("coastal_antiship_battery");
            Assert(antiship.RequiresCoast && antiship.RenderPath == StructureRenderPath.VpigProp, "F4 must require coast and VpigProp.");

            Assert(catalog.GetUnlockedAtTier(1).Count >= 8, "Expected T1 Early Cold War baseline structures.");
            Assert(catalog.GetUnlockedAtTier(4).Count == 29, "Expected all 29 structures unlocked by T4.");
        }

        private static void TestCatalog29DefectInjection(string repoRoot)
        {
            string path = Path.Combine(repoRoot, "data", "packs", "modern-default", "structures-29.json");
            string validJson = File.ReadAllText(path);

            // 1. Duplicate ID
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"id\": \"intel_sigint_center\"", "\"id\": \"command_hq\""),
                "duplicate id");

            // 2. Duplicate ServiceType slot
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"serviceSlot\": 41", "\"serviceSlot\": 40"),
                "duplicate serviceSlot");

            // 3. Out-of-range ServiceType slot (60 > 59)
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"serviceSlot\": 59", "\"serviceSlot\": 60"),
                "out-of-range serviceSlot");

            // 4. VpigProp assigned a Parcel ServiceSlot
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"code\": \"B2\",\n      \"id\": \"shorad_spaag\",\n      \"displayName\": \"SHORAD / C-RAM / SPAAG (Gepard / Pantsir)\",\n      \"family\": \"LayeredIadsAndEw\",\n      \"techTier\": 1,\n      \"era\": \"EarlyColdWar\",\n      \"renderPath\": \"VpigProp\",\n      \"placementKind\": \"PointProp\",\n      \"serviceSlot\": null",
                    "\"code\": \"B2\",\n      \"id\": \"shorad_spaag\",\n      \"displayName\": \"SHORAD / C-RAM / SPAAG (Gepard / Pantsir)\",\n      \"family\": \"LayeredIadsAndEw\",\n      \"techTier\": 1,\n      \"era\": \"EarlyColdWar\",\n      \"renderPath\": \"VpigProp\",\n      \"placementKind\": \"PointProp\",\n      \"serviceSlot\": 40"),
                "vpig prop with serviceSlot");

            // 5. Floating-point build cost forbidden
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"buildCostMinor\": 500000", "\"buildCostMinor\": 500000.5"),
                "floating-point number");

            // 6. Unknown material good in inputsPerDay
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"PowerReserve\": 6", "\"Unobtanium\": 6"),
                "unknown material good");

            // 7. Invalid renderPath
            ExpectValidationFailure(
                ReplaceFirst(validJson, "\"renderPath\": \"VpigProp\"", "\"renderPath\": \"RawBoxMesh\""),
                "invalid renderPath");
        }

        private static void TestBorderCheckpointTollsAndLedger()
        {
            CivisWorldState world = CreateWorldWithTwoPolities(500000L, 300000L);
            var engine = new BorderCheckpointTollEngine();

            engine.RegisterCheckpoint(new BorderCheckpoint
            {
                CheckpointId = "cp_east_1",
                OwnerPolityId = 1u,
                RoadSlotId = 7,
                Tile = new TileCoord(12, 10),
                GateMode = BorderGateMode.OpenToll,
                TollRateMinorPerVehicle = 200L,
                HasGuardTowerSupport = true,
                HasAntiTankObstacles = false,
                IntegrityBp = CivisConstants.BasisPointsMax
            });

            // 1. Cross-border polity 2 vehicles pay integer toll into polity 1's CivisLedger ("toll_revenue").
            BorderPassageOutcome tradeOutcome = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_east_1",
                SourcePolityId = 2u,
                VehicleCount = 10,
                HasTradePact = false
            });

            Assert(tradeOutcome.Allowed && !tradeOutcome.Blocked, "OpenToll cross-border traffic should pass.");
            Assert(tradeOutcome.VehiclesPassed == 10 && tradeOutcome.TollCollectedMinor == 2000L,
                "Expected 10 * 200 = 2000 toll, got " + tradeOutcome.TollCollectedMinor);
            Assert(world.Ledger.Balance("polity:1", "cash") == 502000L, "Polity 1 cash should rise by 2000.");
            Assert(world.Ledger.Balance("polity:1", "revenue") == -2000L, "Polity 1 revenue credit should equal -2000.");
            Assert(SumTollRevenuePostings(world.Ledger, "polity:1") == 2000L, "Ledger must record 2000 under toll_revenue memo.");
            Assert(world.Ledger.Balance("polity:2", "cash") == 298000L, "Polity 2 cash should drop by 2000.");
            Assert(world.Polities[1u].TreasuryMinor == 502000L, "Polity 1 TreasuryMinor synced.");
            Assert(world.Polities[2u].TreasuryMinor == 298000L, "Polity 2 TreasuryMinor synced.");

            // 2. CustomsInspection with Trade Pact (8000 bp tariff discount) + friction delay.
            engine.SetGateMode("cp_east_1", BorderGateMode.CustomsInspection);
            BorderPassageOutcome customsOutcome = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_east_1",
                SourcePolityId = 2u,
                VehicleCount = 5,
                HasTradePact = true,
                DiplomaticFrictionMilli = 200
            });

            Assert(customsOutcome.Allowed && customsOutcome.TollCollectedMinor == 800L,
                "Expected 5 * 200 * 80% = 800 toll, got " + customsOutcome.TollCollectedMinor);
            Assert(customsOutcome.CustomsDelayBp > 0 && customsOutcome.CustomsDelayBp <= 10000,
                "Customs delay must be in 0..10000 bp, got " + customsOutcome.CustomsDelayBp);

            // 3. Unaligned civilian traffic pays toll directly into CivisLedger toll_revenue.
            BorderPassageOutcome civOutcome = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_east_1",
                SourcePolityId = 0u,
                IsUnalignedCivilianTraffic = true,
                VehicleCount = 4
            });
            Assert(civOutcome.Allowed && civOutcome.TollCollectedMinor == 800L, "Civilian cross-border traffic should pay 800.");
            Assert(world.Ledger.Balance("polity:1", "revenue") == -3600L, "Cumulative revenue credit should be -3600.");
            Assert(SumTollRevenuePostings(world.Ledger, "polity:1") == 3600L, "Cumulative toll_revenue postings should equal 3600.");

            // 4. Contraband interdicted in CustomsInspection.
            BorderPassageOutcome contraband = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_east_1",
                SourcePolityId = 2u,
                VehicleCount = 3,
                IsContraband = true
            });
            Assert(contraband.Blocked && contraband.TollCollectedMinor == 0L && contraband.CustomsDelayBp == 10000,
                "Contraband must be blocked with 0 toll and 10000 bp delay.");

            // 5. Insufficient funds rejected without overdrafting CivisLedger.
            BorderPassageOutcome broke = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_east_1",
                SourcePolityId = 2u,
                VehicleCount = 50000
            });
            Assert(broke.Blocked && broke.BlockReason == "insufficient_funds", "Over-budget toll must block cleanly.");
            Assert(world.Ledger.CheckBalanced().Count == 0, "Ledger must remain zero-sum balanced.");
            world.AssertAllInvariants();
        }

        private static void TestEmbargoAndWartimeLockdown()
        {
            CivisWorldState world = CreateWorldWithTwoPolities(500000L, 500000L);
            var engine = new BorderCheckpointTollEngine();
            BorderCheckpoint cp = engine.RegisterCheckpoint(new BorderCheckpoint
            {
                CheckpointId = "cp_south_2",
                OwnerPolityId = 1u,
                RoadSlotId = 11,
                Tile = new TileCoord(8, 2),
                GateMode = BorderGateMode.EmbargoBlocked,
                TollRateMinorPerVehicle = 300L,
                IntegrityBp = CivisConstants.BasisPointsMax
            });

            engine.SetPolityEmbargo("cp_south_2", 2u, true);

            BorderPassageOutcome embargoed = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_south_2",
                SourcePolityId = 2u,
                VehicleCount = 6
            });
            Assert(embargoed.Blocked && embargoed.BlockReason == "embargo_sanctioned" && embargoed.TollCollectedMinor == 0L,
                "Embargoed polity must be blocked in EmbargoBlocked mode.");

            // WartimeLockdown blocks all non-friendly-military traffic, allows own military.
            engine.SetGateMode("cp_south_2", BorderGateMode.WartimeLockdown);
            BorderPassageOutcome foreignLockdown = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_south_2",
                SourcePolityId = 0u,
                IsUnalignedCivilianTraffic = true,
                VehicleCount = 4
            });
            Assert(foreignLockdown.Blocked && foreignLockdown.BlockReason == "wartime_lockdown",
                "WartimeLockdown must block non-friendly traffic.");

            BorderPassageOutcome friendlyMilitary = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_south_2",
                SourcePolityId = 1u,
                IsFriendlyMilitary = true,
                VehicleCount = 4
            });
            Assert(friendlyMilitary.Allowed && friendlyMilitary.TollCollectedMinor == 0L,
                "Friendly military convoys should pass own WartimeLockdown checkpoint.");

            // Breached checkpoint (IntegrityBp == 0) cannot block or collect tolls.
            cp.IntegrityBp = 0;
            BorderPassageOutcome breached = engine.EvaluatePassage(world, new BorderPassageRequest
            {
                CheckpointId = "cp_south_2",
                SourcePolityId = 2u,
                VehicleCount = 4
            });
            Assert(breached.Allowed && breached.BlockReason == "checkpoint_destroyed" && breached.TollCollectedMinor == 0L,
                "Destroyed checkpoint must neither block nor collect tolls.");
        }

        private static void TestFortificationSynergy()
        {
            var engine = new BorderCheckpointTollEngine();
            engine.RegisterCheckpoint(new BorderCheckpoint
            {
                CheckpointId = "cp_fort_1",
                OwnerPolityId = 1u,
                RoadSlotId = 3,
                Tile = new TileCoord(5, 5),
                GateMode = BorderGateMode.OpenToll,
                TollRateMinorPerVehicle = 150L,
                HasGuardTowerSupport = false,
                HasAntiTankObstacles = false,
                IntegrityBp = CivisConstants.BasisPointsMax
            });

            RoadblockStrengthReport bareOpen = engine.ComputeRoadblockStrength("cp_fort_1");
            Assert(!bareOpen.IsFortifiedRoadblock && bareOpen.ArmorSlowBp == 0,
                "Bare OpenToll checkpoint should not be a fortified roadblock.");

            engine.PairFortifications("cp_fort_1", guardTowerCount: 2, perimeterWallSegments: 6, bunkerCount: 2, dragonsTeethCount: 2);
            engine.SetGateMode("cp_fort_1", BorderGateMode.WartimeLockdown);

            RoadblockStrengthReport fortifiedLockdown = engine.ComputeRoadblockStrength("cp_fort_1");
            Assert(fortifiedLockdown.IsFortifiedRoadblock, "Paired WartimeLockdown checkpoint must be fortified roadblock.");
            Assert(fortifiedLockdown.TotalDefenseStrengthBp > bareOpen.TotalDefenseStrengthBp * 4,
                "Fortified lockdown roadblock strength should scale strongly with Guard Towers, Walls, Bunkers, and Dragon's Teeth.");
            Assert(fortifiedLockdown.ArmorSlowBp == 8000, "Dragon's Teeth must apply 8000 bp (80%) armor slow.");
            Assert(fortifiedLockdown.DetectionRadiusMeters == 1050, "Guard Tower + Bunker pairing must extend detection to 1050m.");
        }

        private static void TestSelectivePlayerDelegation(string repoRoot)
        {
            FullStructureCatalog catalog = FullStructureCatalogLoader.LoadFromModRoot(repoRoot);
            var coordinator = new DelegatoryBotCoordinator(catalog);

            DelegatedPolitySnapshot playerSnap = CreateRichWarSnapshot(isPlayer: true);

            // Player delegates ONLY GeneralBot while keeping manual Mayor + President.
            DelegatedCoordinationPlan generalOnly = coordinator.Evaluate(
                playerSnap,
                DelegationProfile.Selective(delegateMayor: false, delegatePresident: false, delegateGeneral: true, DifficultyTier.Tactical));

            Assert(generalOnly.ExecutedHats.Count == 1 && generalOnly.ExecutedHats[0] == DelegationHat.General,
                "Only General hat should execute.");
            Assert(generalOnly.MayorDirectives.Count == 0, "Manual Mayor must receive 0 bot directives.");
            Assert(generalOnly.PresidentDirectives.Count == 0, "Manual President must receive 0 bot directives.");
            Assert(generalOnly.GeneralDirectives.Count > 0, "Delegated GeneralBot must produce directives.");
            Assert(generalOnly.ZeroCheatBudgetVerified, "Player GeneralBot must respect real budget.");

            // Player keeps everything manual.
            DelegatedCoordinationPlan manual = coordinator.Evaluate(playerSnap, DelegationProfile.PlayerManual());
            Assert(manual.ExecutedHats.Count == 0
                && manual.MayorDirectives.Count == 0
                && manual.PresidentDirectives.Count == 0
                && manual.GeneralDirectives.Count == 0,
                "Full manual player must emit zero bot directives.");
        }

        private static void TestPlayerAiSymmetryAndZeroCheat(string repoRoot)
        {
            FullStructureCatalog catalog = FullStructureCatalogLoader.LoadFromModRoot(repoRoot);
            var coordinator = new DelegatoryBotCoordinator(catalog);
            DelegationProfile profile = DelegationProfile.FullAi(DifficultyTier.GrandCommander);

            DelegatedPolitySnapshot playerSnap = CreateRichWarSnapshot(isPlayer: true);
            DelegatedPolitySnapshot aiSnap = CreateRichWarSnapshot(isPlayer: false);

            DelegatedCoordinationPlan playerPlan = coordinator.Evaluate(playerSnap, profile);
            DelegatedCoordinationPlan aiPlan = coordinator.Evaluate(aiSnap, profile);

            Assert(playerPlan.MayorDirectives.Count == aiPlan.MayorDirectives.Count, "Mayor directive symmetry mismatch.");
            Assert(playerPlan.PresidentDirectives.Count == aiPlan.PresidentDirectives.Count, "President directive symmetry mismatch.");
            Assert(playerPlan.GeneralDirectives.Count == aiPlan.GeneralDirectives.Count, "General directive symmetry mismatch.");
            Assert(playerPlan.ReservedTreasuryMinor == aiPlan.ReservedTreasuryMinor, "Treasury reservation symmetry mismatch.");
            Assert(playerPlan.ReservedSteelParts == aiPlan.ReservedSteelParts, "Steel reservation symmetry mismatch.");
            Assert(playerPlan.ZeroCheatBudgetVerified && aiPlan.ZeroCheatBudgetVerified, "Zero-cheat budget check must pass.");

            // Broke AI must NOT cheat or spend nonexistent cash/steel.
            DelegatedPolitySnapshot brokeAi = CreateRichWarSnapshot(isPlayer: false);
            brokeAi.TreasuryMinor = 5000L;
            brokeAi.SteelPartsStock = 1L;
            DelegatedCoordinationPlan brokePlan = coordinator.Evaluate(brokeAi, profile);
            Assert(brokePlan.ZeroCheatBudgetVerified, "Broke AI zero-cheat check failed.");
            Assert(brokePlan.ReservedTreasuryMinor <= 5000L && brokePlan.ReservedSteelParts <= 1L,
                "Broke AI must never exceed actual treasury or steel stock.");
            Assert(brokePlan.MayorDirectives.Count == 0, "Broke AI cannot build or repair without funds.");
        }

        private static void TestFull3HatCoordinatedPlan(string repoRoot)
        {
            FullStructureCatalog catalog = FullStructureCatalogLoader.LoadFromModRoot(repoRoot);
            var coordinator = new DelegatoryBotCoordinator(catalog);

            // 1. Peacetime reconstruction + cooperative pacts.
            var peaceSnap = new DelegatedPolitySnapshot
            {
                PolityId = 2u,
                IsPlayerPolity = false,
                TechTier = 2,
                TreasuryMinor = 2500000L,
                FoodStock = 100L,
                FuelStock = 10L,
                SteelPartsStock = 200L,
                MunitionsStock = 50L,
                PowerReserveStock = 10L,
                Population = 1200,
                CivilianDistrictCount = 1,
                DamagedLotCount = 3,
                AvailableManpower = 80
            };
            peaceSnap.Checkpoints.Add(new BorderCheckpoint
            {
                CheckpointId = "cp_peace",
                OwnerPolityId = 2u,
                RoadSlotId = 1,
                GateMode = BorderGateMode.CustomsInspection,
                TollRateMinorPerVehicle = 250L
            });
            peaceSnap.Rivals.Add(new DelegatedRivalSnapshot
            {
                RivalPolityId = 1u,
                DiplomaticState = DiplomaticState.Cooperative,
                Standing = 300,
                FrictionMilli = 50
            });

            DelegatedCoordinationPlan peacePlan = coordinator.Evaluate(peaceSnap, DelegationProfile.FullAi(DifficultyTier.Tactical));
            Assert(HasMayorKind(peacePlan, MayorDirectiveKind.RepairPostWarLots), "MayorBot should prioritize post-war lot repairs.");
            Assert(HasMayorKind(peacePlan, MayorDirectiveKind.BuildSupplyDepot), "MayorBot should build Supply Depot.");
            Assert(HasPresidentKind(peacePlan, PresidentDirectiveKind.ProposeTradePact), "PresidentBot should propose Trade Pact.");
            Assert(HasPresidentKind(peacePlan, PresidentDirectiveKind.ProposeNonAggressionPact), "PresidentBot should propose NAP.");
            Assert(HasPresidentKind(peacePlan, PresidentDirectiveKind.ProposeGuestWorkerPact), "PresidentBot should propose Guest-Worker Pact.");
            Assert(HasPresidentKind(peacePlan, PresidentDirectiveKind.SetCheckpointGateMode), "PresidentBot should switch cooperative border to OpenToll.");

            // 2. Wartime GrandCommander: layered IADS + artillery + coastal + embargo + WartimeLockdown.
            DelegatedPolitySnapshot warSnap = CreateRichWarSnapshot(isPlayer: false);
            DelegatedCoordinationPlan warPlan = coordinator.Evaluate(warSnap, DelegationProfile.FullAi(DifficultyTier.GrandCommander));

            Assert(warPlan.ExecutedHats.Count == 3, "All 3 hats must run for GrandCommander AI.");
            Assert(HasPresidentKind(warPlan, PresidentDirectiveKind.EnactEmbargo), "PresidentBot must enact embargo in active war.");
            Assert(HasPresidentGateMode(warPlan, BorderGateMode.WartimeLockdown), "PresidentBot must lock down checkpoints in war.");
            Assert(HasGeneralStructure(warPlan, "early_warning_radar"), "GeneralBot must deploy Early-Warning Radar.");
            Assert(HasGeneralStructure(warPlan, "shorad_spaag") || HasGeneralStructure(warPlan, "medium_sam_battery"),
                "GeneralBot must deploy layered air defense.");
            Assert(HasGeneralKind(warPlan, GeneralDirectiveKind.AllocateTaskForce), "GeneralBot must allocate real task forces.");
            Assert(warPlan.ZeroCheatBudgetVerified, "GrandCommander war plan must satisfy zero-cheat budget invariant.");
        }

        private static DelegatedPolitySnapshot CreateRichWarSnapshot(bool isPlayer)
        {
            var snap = new DelegatedPolitySnapshot
            {
                PolityId = isPlayer ? 1u : 2u,
                IsPlayerPolity = isPlayer,
                Tick = 500L,
                TechTier = 4,
                TreasuryMinor = 8000000L,
                FoodStock = 300L,
                FuelStock = 200L,
                SteelPartsStock = 600L,
                MunitionsStock = 300L,
                PowerReserveStock = 150L,
                Population = 2400,
                CivilianDistrictCount = 3,
                DamagedLotCount = 1,
                AvailableManpower = 400,
                HasCoastalAccess = true,
                HqTile = new TileCoord(10, 10),
                CoastalTile = new TileCoord(10, 0)
            };
            snap.StructureCounts["command_hq"] = 1;
            snap.StructureCounts["barracks_garrison"] = 1;
            snap.StructureCounts["supply_depot_logistics"] = 1;
            snap.Checkpoints.Add(new BorderCheckpoint
            {
                CheckpointId = "cp_front_1",
                OwnerPolityId = snap.PolityId,
                RoadSlotId = 4,
                Tile = new TileCoord(10, 20),
                GateMode = BorderGateMode.OpenToll,
                TollRateMinorPerVehicle = 150L
            });
            snap.Rivals.Add(new DelegatedRivalSnapshot
            {
                RivalPolityId = isPlayer ? 2u : 1u,
                DiplomaticState = DiplomaticState.ActiveConflict,
                Standing = -400,
                FrictionMilli = 900,
                HostileAirThreatBp = 5000,
                HostileDroneThreatBp = 3500,
                HostileArmorThreatBp = 4500,
                HostileNavalThreatBp = 2500
            });
            return snap;
        }

        private static CivisWorldState CreateWorldWithTwoPolities(long treasury1, long treasury2)
        {
            var world = new CivisWorldState();
            AddPolity(world, 1u, "Republic of Valen", PolityType.Player, new TileCoord(10, 10), treasury1);
            AddPolity(world, 2u, "Freeport League", PolityType.Lord, new TileCoord(20, 10), treasury2);
            world.AssertAllInvariants();
            return world;
        }

        private static void AddPolity(
            CivisWorldState world,
            uint polityId,
            string name,
            PolityType type,
            TileCoord tile,
            long treasuryMinor)
        {
            var polity = new PolityState
            {
                PolityId = polityId,
                Name = name,
                Type = type,
                HqSiteId = polityId * 100u,
                TreasuryMinor = treasuryMinor,
                Flags = type == PolityType.Player
                    ? PolityFlags.TradeEnabled
                    : (PolityFlags.AiEnabled | PolityFlags.TradeEnabled)
            };
            polity.OwnedTiles.Add(tile);
            world.Polities[polityId] = polity;
            world.Sites[polity.HqSiteId] = new BaseSiteState
            {
                SiteId = polity.HqSiteId,
                Name = name + " HQ",
                Type = SiteType.MainHQ,
                OwnerPolityId = polityId,
                Tile = tile,
                HealthBp = CivisConstants.BasisPointsMax,
                SupplyLevelBp = CivisConstants.BasisPointsMax
            };
            world.Ledger.Post("polity:" + polityId, "cash", "opening_equity", treasuryMinor, "seed_cash", 0L);
        }

        private static bool HasMayorKind(DelegatedCoordinationPlan plan, MayorDirectiveKind kind)
        {
            for (int i = 0; i < plan.MayorDirectives.Count; i++)
            {
                if (plan.MayorDirectives[i].Kind == kind)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasPresidentKind(DelegatedCoordinationPlan plan, PresidentDirectiveKind kind)
        {
            for (int i = 0; i < plan.PresidentDirectives.Count; i++)
            {
                if (plan.PresidentDirectives[i].Kind == kind)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasPresidentGateMode(DelegatedCoordinationPlan plan, BorderGateMode mode)
        {
            for (int i = 0; i < plan.PresidentDirectives.Count; i++)
            {
                if (plan.PresidentDirectives[i].Kind == PresidentDirectiveKind.SetCheckpointGateMode
                    && plan.PresidentDirectives[i].TargetGateMode == mode)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasGeneralStructure(DelegatedCoordinationPlan plan, string structureId)
        {
            for (int i = 0; i < plan.GeneralDirectives.Count; i++)
            {
                if (string.Equals(plan.GeneralDirectives[i].StructureId, structureId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasGeneralKind(DelegatedCoordinationPlan plan, GeneralDirectiveKind kind)
        {
            for (int i = 0; i < plan.GeneralDirectives.Count; i++)
            {
                if (plan.GeneralDirectives[i].Kind == kind)
                {
                    return true;
                }
            }

            return false;
        }

        private static void ExpectValidationFailure(string badJson, string label)
        {
            bool threw = false;
            try
            {
                FullStructureCatalogLoader.LoadFromJson(badJson);
            }
            catch (StructureCatalogValidationException)
            {
                threw = true;
            }

            Assert(threw, "Expected StructureCatalogValidationException for defect: " + label);
        }

        private static string ReplaceFirst(string text, string oldValue, string newValue)
        {
            string normalized = text.Replace("\r\n", "\n");
            int idx = normalized.IndexOf(oldValue, StringComparison.Ordinal);
            if (idx < 0)
            {
                throw new InvalidOperationException("Test fixture replacement target not found: " + oldValue);
            }

            return normalized.Substring(0, idx) + newValue + normalized.Substring(idx + oldValue.Length);
        }

        private static string LocateRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "data", "packs", "modern-default", "structures-29.json")))
                {
                    return dir;
                }

                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent != null ? parent.FullName : null;
            }

            string cwd = Directory.GetCurrentDirectory();
            if (File.Exists(Path.Combine(cwd, "data", "packs", "modern-default", "structures-29.json")))
            {
                return cwd;
            }

            throw new DirectoryNotFoundException("Could not locate repo root containing data/packs/modern-default/structures-29.json.");
        }

        private static long SumTollRevenuePostings(CivisLedger ledger, string ownerKey)
        {
            long sum = 0L;
            for (int i = 0; i < ledger.Postings.Count; i++)
            {
                Posting p = ledger.Postings[i];
                if (string.Equals(p.OwnerId, ownerKey, StringComparison.Ordinal)
                    && p.Memo != null
                    && p.Memo.StartsWith("toll_revenue:", StringComparison.Ordinal))
                {
                    sum = checked(sum + p.AmountMinor);
                }
            }

            return sum;
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }
    }
}

