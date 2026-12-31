using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Arsenal;
using Civis.Metropolis.CoreAdapter.Economy;

namespace Civis.Metropolis.ArsenalTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            RunTest("ZeroUnityAndZeroFloatReflectionGuard", TestZeroUnityAndZeroFloatReflectionGuard);
            RunTest("CatalogLoads32PlusUnitsAcrossAll5Categories", TestCatalogLoads32PlusUnits);
            RunTest("CatalogDefectInjectionFailsClosed", TestCatalogDefectInjection);
            RunTest("MobileVsStationaryRangedClassification", TestMobileVsStationaryRangedClassification);
            RunTest("BatchSpamProductionQueueFpvDronesAndAutoPause", TestBatchSpamProductionQueue);
            RunTest("PassiveReplenishmentResumesStalledMunitionsBudget", TestPassiveReplenishmentResumesStalledBudget);
            RunTest("PR15_QuickSpamAliasesResolveToCatalogUnits", TestQuickSpamAliasesResolve);
            RunTest("V081_ArsenalIdAndAliasParityAcrossAllCatalogs", TestArsenalIdAndAliasParityAcrossAllCatalogs);
            RunTest("V081_GameCapabilityCatalogAndArsenalFacilityRoleParity", TestGameCapabilityAndArsenalFacilityRoleParity);
            RunTest("PR15_ExactReplenishmentCreditedOnlyWhatWasRequested", TestExactReplenishment);
            RunTest("HardUnitCapEnforcementPerDomain", TestHardUnitCapEnforcement);
            RunTest("RangedSalvoProfilesAndEngagementValidation", TestRangedSalvoProfilesAndEngagement);

            Console.WriteLine();
            Console.WriteLine($"ArsenalTests summary: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static string ResolveCatalogPath()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8; i++)
            {
                string candidate = Path.Combine(dir, "data", "packs", "modern-default", "arsenal-units.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                DirectoryInfo parent = Directory.GetParent(dir);
                if (parent == null)
                {
                    break;
                }

                dir = parent.FullName;
            }

            throw new FileNotFoundException("Could not locate data/packs/modern-default/arsenal-units.json from " + AppContext.BaseDirectory);
        }

        private static void TestZeroUnityAndZeroFloatReflectionGuard()
        {
            Assembly coreAssembly = typeof(ArsenalCatalog).Assembly;
            AssemblyName[] refs = coreAssembly.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                string name = refs[i].Name ?? string.Empty;
                Assert(!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Unity assemblies, found: " + name);
            }

            Type[] types = coreAssembly.GetTypes();
            int checkedArsenalTypes = 0;
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t.Namespace != "Civis.Metropolis.CoreAdapter.Arsenal")
                {
                    continue;
                }

                checkedArsenalTypes++;
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

                FieldInfo[] fields = t.GetFields(flags);
                for (int f = 0; f < fields.Length; f++)
                {
                    AssertNotFloatingPoint(fields[f].FieldType, t.Name + "." + fields[f].Name);
                }

                PropertyInfo[] props = t.GetProperties(flags);
                for (int p = 0; p < props.Length; p++)
                {
                    AssertNotFloatingPoint(props[p].PropertyType, t.Name + "." + props[p].Name);
                }

                MethodInfo[] methods = t.GetMethods(flags);
                for (int m = 0; m < methods.Length; m++)
                {
                    AssertNotFloatingPoint(methods[m].ReturnType, t.Name + "." + methods[m].Name + " return");
                    ParameterInfo[] parms = methods[m].GetParameters();
                    for (int k = 0; k < parms.Length; k++)
                    {
                        AssertNotFloatingPoint(parms[k].ParameterType, t.Name + "." + methods[m].Name + "(" + parms[k].Name + ")");
                    }
                }
            }

            Assert(checkedArsenalTypes >= 10, "Expected at least 10 types in Arsenal namespace, found " + checkedArsenalTypes);
        }

        private static void AssertNotFloatingPoint(Type type, string memberName)
        {
            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            Assert(underlying != typeof(float) && underlying != typeof(double) && underlying != typeof(decimal),
                "Floating-point type forbidden in Arsenal core: " + memberName + " has type " + underlying.Name);
        }

        private static void TestCatalogLoads32PlusUnits()
        {
            string path = ResolveCatalogPath();
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(path);

            Assert(catalog.SchemaVersion == 1, "Expected schemaVersion 1.");
            Assert(catalog.Units.Count >= 32, "Expected >= 32 units, got " + catalog.Units.Count);

            int ranged = catalog.GetByCategory(ArsenalCategory.RangedIndirectAndMissile).Count;
            int infantry = catalog.GetByCategory(ArsenalCategory.InfantryAndSpecialist).Count;
            int aerial = catalog.GetByCategory(ArsenalCategory.SmallDronesAndAerial).Count;
            int vehicles = catalog.GetByCategory(ArsenalCategory.ArmoredAndTacticalVehicles).Count;
            int naval = catalog.GetByCategory(ArsenalCategory.Naval).Count;

            Assert(ranged >= 10, "Expected >= 10 RangedIndirectAndMissile units, got " + ranged);
            Assert(infantry >= 6, "Expected >= 6 InfantryAndSpecialist units, got " + infantry);
            Assert(aerial >= 8, "Expected >= 8 SmallDronesAndAerial units, got " + aerial);
            Assert(vehicles >= 8, "Expected >= 8 ArmoredAndTacticalVehicles units, got " + vehicles);
            Assert(naval >= 2, "Expected >= 2 Naval units, got " + naval);

            ArsenalUnitDefinition fpv = catalog.GetById("micro_fpv_kamikaze_drone");
            Assert(fpv.BatchSize == 4 && fpv.IsSpammable, "FPV drone must be spammable with BatchSize 4.");
            ArsenalUnitDefinition himars = catalog.GetById("precision_mlrs_himars");
            Assert(himars.IndirectFire && himars.MaxRangeMeters == 80000, "HIMARS range/indirect mismatch.");
        }

        private static void TestCatalogDefectInjection()
        {
            string validUnit = @"{
                ""id"": ""u1"", ""displayName"": ""Unit 1"", ""category"": ""InfantryAndSpecialist"", ""mobility"": ""Foot"",
                ""techTier"": 1, ""requiredFacilityRole"": ""Barracks"", ""moneyCostMinor"": 1000, ""steelCost"": 5,
                ""fuelCost"": 0, ""munitionsCost"": 5, ""buildDays"": 1, ""batchSize"": 2, ""minRangeMeters"": 0,
                ""maxRangeMeters"": 400, ""indirectFire"": false, ""salvoSize"": 2, ""ammoPerSalvo"": 2, ""cooldownTicks"": 3,
                ""antiArmorBp"": 1000, ""antiInfantryBp"": 5000, ""antiAirBp"": 0, ""antiStructureBp"": 1000, ""armorBp"": 1000,
                ""speedMetersPerTick"": 5
            }";

            // 1. Duplicate ID
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + validUnit + "," + validUnit + "] }", "duplicate id");

            // 2. MinRange > MaxRange
            string badRange = validUnit.Replace("\"minRangeMeters\": 0", "\"minRangeMeters\": 500");
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + badRange + "] }", "minRange > maxRange");

            // 3. Zero moneyCostMinor
            string zeroMoney = validUnit.Replace("\"moneyCostMinor\": 1000", "\"moneyCostMinor\": 0");
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + zeroMoney + "] }", "zero moneyCostMinor");

            // 4. Zero batchSize
            string zeroBatch = validUnit.Replace("\"batchSize\": 2", "\"batchSize\": 0");
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + zeroBatch + "] }", "zero batchSize");

            // 5. Stationary with non-zero speed
            string stationaryMoving = validUnit.Replace("\"mobility\": \"Foot\"", "\"mobility\": \"Stationary\"");
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + stationaryMoving + "] }", "stationary with speed > 0");

            // 6. Basis points > 10000
            string badBp = validUnit.Replace("\"antiArmorBp\": 1000", "\"antiArmorBp\": 10001");
            ExpectCatalogError(@"{ ""schemaVersion"": 1, ""packId"": ""test"", ""units"": [" + badBp + "] }", "basis points > 10000");
        }

        private static void ExpectCatalogError(string json, string label)
        {
            bool threw = false;
            try
            {
                ArsenalCatalogLoader.LoadFromJson(json);
            }
            catch (ArsenalCatalogException)
            {
                threw = true;
            }

            Assert(threw, "Expected ArsenalCatalogException for defect: " + label);
        }

        private static void TestMobileVsStationaryRangedClassification()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());

            IReadOnlyList<ArsenalUnitDefinition> stationaryRanged = catalog.GetRangedSystems(stationaryOnly: true);
            IReadOnlyList<ArsenalUnitDefinition> mobileRanged = catalog.GetRangedSystems(stationaryOnly: false);

            Assert(stationaryRanged.Count >= 4, "Expected >= 4 stationary ranged systems, got " + stationaryRanged.Count);
            Assert(mobileRanged.Count >= 6, "Expected >= 6 mobile ranged systems, got " + mobileRanged.Count);

            for (int i = 0; i < stationaryRanged.Count; i++)
            {
                Assert(stationaryRanged[i].IsStationaryRanged && stationaryRanged[i].SpeedMetersPerTick == 0,
                    "Stationary ranged unit must have speed 0: " + stationaryRanged[i].Id);
            }

            for (int i = 0; i < mobileRanged.Count; i++)
            {
                Assert(mobileRanged[i].IsMobileRanged && mobileRanged[i].SpeedMetersPerTick > 0,
                    "Mobile ranged unit must have speed > 0: " + mobileRanged[i].Id);
            }
        }

        private static void TestBatchSpamProductionQueue()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            UnitSpamProductionEngine engine = new UnitSpamProductionEngine(catalog);

            // Micro FPV drone costs: money=6000, steel=4, fuel=1, munitions=8, buildDays=1, batchSize=4.
            // Give enough resources for exactly 2 batches (12000 money, 8 steel, 2 fuel, 16 munitions).
            PolityResourceStock stock = new PolityResourceStock(moneyMinor: 15000, steelParts: 8, fuel: 5, munitions: 16);
            engine.RegisterPolity("polity_alpha", stock);

            ProductionOrder order = engine.EnqueueOrder("polity_alpha", "micro_fpv_kamikaze_drone", 120, 340, repeatProduction: true);

            // Day 1: debits batch 1 and completes (buildDays == 1) -> 4 drones produced.
            IReadOnlyList<ProducedBatchEvent> day1 = engine.AdvanceDay("polity_alpha", 1);
            Assert(day1.Count == 1 && day1[0].QuantityProduced == 4, "Day 1 should produce 4 FPV drones.");
            Assert(day1[0].RallyPointX == 120 && day1[0].RallyPointY == 340, "Rally point must propagate.");
            Assert(stock.MoneyMinor == 9000 && stock.SteelParts == 4 && stock.Fuel == 4 && stock.Munitions == 8,
                "Day 1 resource debit mismatch.");

            // Day 2: debits batch 2 and completes -> 8 drones total.
            IReadOnlyList<ProducedBatchEvent> day2 = engine.AdvanceDay("polity_alpha", 2);
            Assert(day2.Count == 1 && day2[0].QuantityProduced == 4, "Day 2 should produce 4 FPV drones.");
            Assert(engine.GetActiveUnitCount("polity_alpha", ArsenalDomain.SmallDrone) == 8, "Expected 8 active small drones.");
            Assert(stock.SteelParts == 0 && stock.Munitions == 0, "Day 2 should exhaust steel & munitions.");

            // Day 3: repeat is ON, but resources are dry -> must auto-pause, never produce for free!
            IReadOnlyList<ProducedBatchEvent> day3 = engine.AdvanceDay("polity_alpha", 3);
            Assert(day3.Count == 0, "Day 3 must produce 0 when resources are dry.");
            Assert(order.State == ProductionOrderState.PausedInsufficientResources,
                "Order must auto-pause with PausedInsufficientResources.");

            // Restock and advance Day 4 -> automatically resumes and produces batch 3!
            stock.MoneyMinor += 6000;
            stock.SteelParts += 4;
            stock.Munitions += 8;
            IReadOnlyList<ProducedBatchEvent> day4 = engine.AdvanceDay("polity_alpha", 4);
            Assert(day4.Count == 1 && day4[0].QuantityProduced == 4, "Day 4 should resume and produce 4 drones.");
            Assert(order.CompletedBatches == 3 && order.CompletedUnits == 12, "Expected 3 batches / 12 units completed.");
        }

        private static void TestPassiveReplenishmentResumesStalledBudget()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            UnitSpamProductionEngine engine = new UnitSpamProductionEngine(catalog);
            PolityResourceStock stock = new PolityResourceStock(6000L, 0, 0, 0);
            engine.RegisterPolity("resupply", stock);
            ProductionOrder order = engine.EnqueueOrder("resupply", "micro_fpv_kamikaze_drone", 0, 0, true);

            IReadOnlyList<ProducedBatchEvent> dry = engine.AdvanceDay("resupply", 1);
            Assert(dry.Count == 0 && order.State == ProductionOrderState.PausedInsufficientResources,
                "Expected the classic insufficient-munitions stall before replenishment.");

            engine.ReplenishDaily("resupply", industrialSites: 1, supplySites: 1);
            Assert(stock.SteelParts == UnitSpamProductionEngine.DailySteelPerIndustrialSite + UnitSpamProductionEngine.DailySteelPerSupplySite,
                "Passive steel replenishment mismatch.");
            Assert(stock.Fuel == UnitSpamProductionEngine.DailyFuelPerIndustrialSite + UnitSpamProductionEngine.DailyFuelPerSupplySite,
                "Passive fuel replenishment mismatch.");
            Assert(stock.Munitions == UnitSpamProductionEngine.DailyMunitionsPerIndustrialSite + UnitSpamProductionEngine.DailyMunitionsPerSupplySite,
                "Passive munitions replenishment mismatch.");

            IReadOnlyList<ProducedBatchEvent> resumed = engine.AdvanceDay("resupply", 2);
            Assert(resumed.Count == 1 && resumed[0].QuantityProduced == 4,
                "One replenishment day must fund and complete exactly one FPV batch.");
            Assert(order.State == ProductionOrderState.Queued,
                "Repeat production must resume queued state after replenishment.");

            engine.ReplenishDaily("resupply", industrialSites: 10000, supplySites: 10000);
            Assert(stock.Munitions == UnitSpamProductionEngine.ReplenishmentCapPerResource,
                "Replenishment cap must prevent unbounded integer growth.");
        }

        private static void TestQuickSpamAliasesResolve()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            int checkedAliases = 0;
            foreach (KeyValuePair<string, string> alias in ArsenalCatalog.QuickSpamAliases)
            {
                ArsenalUnitDefinition unit;
                Assert(catalog.TryGetById(alias.Value, out unit) && unit != null,
                    "Quick-spam alias '" + alias.Key + "' resolves to unknown arsenal id '" + alias.Value + "'.");
                checkedAliases++;
            }

            Assert(checkedAliases >= 17, "Expected at least 17 canonical quick-spam aliases, got " + checkedAliases);
            Assert(catalog.GetById(ArsenalCatalog.QuickSpamAliases["jet"]).Id == "multirole_strike_jet",
                "jet alias must resolve to the real multirole strike jet id.");
            Assert(catalog.GetById(ArsenalCatalog.QuickSpamAliases["sam_site"]).Id == "mobile_medium_sam_tel",
                "sam_site alias must resolve to the real mobile SAM id.");
        }

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8; i++)
            {
                if (File.Exists(Path.Combine(dir, "data", "packs", "modern-default", "pack.json")))
                {
                    return dir;
                }

                DirectoryInfo parent = Directory.GetParent(dir);
                if (parent == null)
                {
                    break;
                }

                dir = parent.FullName;
            }

            throw new FileNotFoundException("Could not locate repo root containing data/packs/modern-default/pack.json from " + AppContext.BaseDirectory);
        }

        private static void TestArsenalIdAndAliasParityAcrossAllCatalogs()
        {
            string repoRoot = FindRepoRoot();
            ArsenalCatalog arsenal = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            ModernDataPack modern = ModernPackLoader.LoadFromFile(
                Path.Combine(repoRoot, "data", "packs", "modern-default", "pack.json"));
            ModernDataPack coldWar = ModernPackLoader.LoadFromFile(
                Path.Combine(repoRoot, "data", "packs", "modern-default", "pack.json"),
                Path.Combine(repoRoot, "data", "packs", "cold-war-1985", "pack.json"));
            GameCapabilityCatalog capabilities = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);

            var arsenalIds = new HashSet<string>(
                arsenal.Units.Select(u => u.Id), StringComparer.OrdinalIgnoreCase);
            var modernIds = new HashSet<string>(
                modern.Units.Select(u => u.Id), StringComparer.Ordinal);
            var coldWarIds = new HashSet<string>(
                coldWar.Units.Select(u => u.Id), StringComparer.Ordinal);
            var capabilityIds = new HashSet<string>(
                capabilities.Structures.Select(s => s.Id), StringComparer.Ordinal);
            var capabilityRoles = new HashSet<string>(
                capabilities.Structures.SelectMany(s => s.UnlockedUnitRoles), StringComparer.Ordinal);

            Assert(arsenalIds.Count == arsenal.Units.Count, "Arsenal catalog must contain unique unit ids.");
            Assert(modernIds.Count == modern.Units.Count, "modern-default pack must contain unique unit ids.");
            Assert(coldWarIds.Count == coldWar.Units.Count, "cold-war-1985 merged pack must contain unique unit ids.");
            Assert(capabilityIds.Count == capabilities.Structures.Count, "GameCapabilityCatalog must contain unique structure ids.");

            foreach (string requiredStructureId in GameCapabilityCatalogLoader.RequiredStructureIds)
            {
                Assert(capabilityIds.Contains(requiredStructureId),
                    "GameCapabilityCatalog missing required structure id: " + requiredStructureId);
            }

            string[] expectedModernUnitIds =
            {
                "mbt.vanguard_mk4", "mbt.bastion_m80", "ifv.lynx_30", "ifv.strider_8x8",
                "arty.thunder_155", "arty.salvo_mlrs", "sam.aegis_lr", "sam.dart_shorad",
                "radar.horizon_3d", "uav.kestrel_isr", "uav.talon_ucav",
                "naval.sentinel_opv", "naval.corvette_lsm"
            };
            Assert(modernIds.SetEquals(expectedModernUnitIds),
                "modern-default pack unit id set drifted from expected canonical ids.");
            Assert(modern.Units.Any(u => u.Category == "armor"), "modern-default pack missing armor category.");
            Assert(coldWar.Units.Any(u => u.Category == "armor"), "cold-war-1985 pack missing armor category.");
            Assert(capabilityRoles.Contains("armor"), "GameCapabilityCatalog unlockedUnitRoles missing armor category.");
            var modernCategories = new HashSet<string>(modern.Units.Select(u => u.Category), StringComparer.Ordinal);
            var coldWarCategories = new HashSet<string>(coldWar.Units.Select(u => u.Category), StringComparer.Ordinal);
            foreach (string category in modernCategories)
            {
                Assert(coldWarCategories.Contains(category),
                    "cold-war-1985 pack missing modern-default category: " + category);
                Assert(capabilityRoles.Contains(category),
                    "GameCapabilityCatalog unlockedUnitRoles missing pack category: " + category);
            }

            foreach (string id in modernIds)
            {
                if (id == "uav.kestrel_isr" || id == "uav.talon_ucav")
                {
                    continue;
                }

                Assert(coldWarIds.Contains(id), "cold-war-1985 merged pack dropped modern-default unit id: " + id);
            }

            Assert(!coldWarIds.Contains("uav.kestrel_isr"), "cold-war-1985 must disable uav.kestrel_isr.");
            Assert(!coldWarIds.Contains("uav.talon_ucav"), "cold-war-1985 must disable uav.talon_ucav.");
            Assert(coldWarIds.Contains("air.falcon_85_recon"), "cold-war-1985 must add air.falcon_85_recon.");
            Assert(coldWarIds.Contains("air.sabre_85_strike"), "cold-war-1985 must add air.sabre_85_strike.");
            Assert(coldWarIds.Contains("arty.tempest_85_rocket"), "cold-war-1985 must add arty.tempest_85_rocket.");

            int checkedAliases = 0;
            foreach (KeyValuePair<string, string> alias in ArsenalCatalog.QuickSpamAliases)
            {
                Assert(!string.IsNullOrWhiteSpace(alias.Key) && !string.IsNullOrWhiteSpace(alias.Value),
                    "QuickSpamAliases must not contain blank keys or values.");
                Assert(arsenal.TryGetById(alias.Value, out ArsenalUnitDefinition unit) && unit != null,
                    "Quick-spam alias '" + alias.Key + "' resolves to unknown arsenal id '" + alias.Value + "'.");
                Assert(string.Equals(unit.Id, alias.Value, StringComparison.OrdinalIgnoreCase),
                    "Quick-spam alias '" + alias.Key + "' case-mismatches arsenal id '" + alias.Value + "'.");
                checkedAliases++;
            }

            string[] canonicalAliasTargets =
            {
                "micro_fpv_kamikaze_drone", "rifle_squad", "mortar_squad_81mm", "spg_howitzer_155mm",
                "precision_mlrs_himars", "main_battle_tank", "mobile_medium_sam_tel", "attack_helicopter",
                "multirole_strike_jet", "fast_patrol_boat", "tracked_ifv", "male_strike_uav"
            };
            foreach (string target in canonicalAliasTargets)
            {
                Assert(arsenalIds.Contains(target), "QuickSpamAliases canonical target missing from ArsenalCatalog: " + target);
                Assert(ArsenalCatalog.QuickSpamAliases.Values.Contains(target),
                    "QuickSpamAliases missing canonical target: " + target);
            }

            Assert(checkedAliases == ArsenalCatalog.QuickSpamAliases.Count,
                "Every QuickSpamAliases entry must be validated.");
            Assert(checkedAliases >= 17, "Expected at least 17 canonical quick-spam aliases, got " + checkedAliases);
        }

        private static void TestGameCapabilityAndArsenalFacilityRoleParity()
        {
            string repoRoot = FindRepoRoot();
            ArsenalCatalog arsenal = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            GameCapabilityCatalog capabilities = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);

            var arsenalRoles = new HashSet<string>(
                arsenal.Units.Select(u => u.RequiredFacilityRole), StringComparer.Ordinal);
            string[] requiredArsenalRoles =
            {
                "Airbase", "ArmorFactory", "ArtilleryDepot", "Barracks", "CoastalDefense",
                "DroneWorkshop", "FortificationYard", "MissileWorks", "MotorPool", "NavalYard"
            };

            foreach (string role in requiredArsenalRoles)
            {
                Assert(arsenalRoles.Contains(role), "ArsenalCatalog missing requiredFacilityRole: " + role);
            }

            Assert(arsenalRoles.Count == requiredArsenalRoles.Length,
                "ArsenalCatalog requiredFacilityRole set drifted: expected " + requiredArsenalRoles.Length +
                ", got " + arsenalRoles.Count);

            foreach (ArsenalUnitDefinition unit in arsenal.Units)
            {
                Assert(arsenalRoles.Contains(unit.RequiredFacilityRole),
                    "Arsenal unit '" + unit.Id + "' has unregistered facility role: " + unit.RequiredFacilityRole);
            }

            var capabilityRoles = new HashSet<string>(
                capabilities.Structures.SelectMany(s => s.UnlockedUnitRoles), StringComparer.Ordinal);
            foreach (string capabilityRole in capabilityRoles)
            {
                Assert(!string.IsNullOrWhiteSpace(capabilityRole), "GameCapabilityCatalog contains blank unlockedUnitRole.");
            }

            Assert(capabilityRoles.Contains("infantry") && capabilityRoles.Contains("garrison")
                && capabilityRoles.Contains("logistics") && capabilityRoles.Contains("maritime_convoy"),
                "GameCapabilityCatalog missing non-pack support roles.");
        }

        private static void TestExactReplenishment()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            UnitSpamProductionEngine engine = new UnitSpamProductionEngine(catalog);
            PolityResourceStock stock = new PolityResourceStock(1000L, 10, 10, 10);
            engine.RegisterPolity("exact", stock);

            engine.ReplenishExact("exact", steel: 7, fuel: 0, munitions: 3);
            Assert(stock.SteelParts == 17, "Exact steel replenishment mismatch.");
            Assert(stock.Fuel == 10, "Zero-funded fuel must not be credited.");
            Assert(stock.Munitions == 13, "Exact munitions replenishment mismatch.");

            engine.ReplenishExact("exact", steel: -5, fuel: -5, munitions: -5);
            Assert(stock.SteelParts == 17 && stock.Fuel == 10 && stock.Munitions == 13,
                "Negative replenishment must never debit production stock.");
        }

        private static void TestHardUnitCapEnforcement()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());
            DomainUnitCaps caps = new DomainUnitCaps(landCap: 20, smallDroneCap: 6, airCap: 4, navalCap: 2, stationaryDefenseCap: 4);
            UnitSpamProductionEngine engine = new UnitSpamProductionEngine(catalog, caps);

            PolityResourceStock stock = new PolityResourceStock(moneyMinor: 500000, steelParts: 500, fuel: 500, munitions: 500);
            engine.RegisterPolity("polity_beta", stock);

            ProductionOrder order = engine.EnqueueOrder("polity_beta", "micro_fpv_kamikaze_drone", 10, 20, repeatProduction: true);

            // Day 1: 0 + 4 <= 6 -> produces 4 drones.
            IReadOnlyList<ProducedBatchEvent> day1 = engine.AdvanceDay("polity_beta", 1);
            Assert(day1.Count == 1 && engine.GetActiveUnitCount("polity_beta", ArsenalDomain.SmallDrone) == 4,
                "Day 1 should produce 4 drones under cap 6.");

            // Day 2: 4 + 4 = 8 > 6 -> must pause for unit cap without debiting resources.
            long moneyBefore = stock.MoneyMinor;
            IReadOnlyList<ProducedBatchEvent> day2 = engine.AdvanceDay("polity_beta", 2);
            Assert(day2.Count == 0, "Day 2 must not exceed hard unit cap.");
            Assert(order.State == ProductionOrderState.PausedUnitCapReached, "Expected PausedUnitCapReached.");
            Assert(stock.MoneyMinor == moneyBefore, "Must not debit money when paused by unit cap.");

            // Simulate 2 drones lost in combat -> active drops to 2 -> 2 + 4 = 6 <= 6 -> resumes!
            engine.SetActiveUnitCount("polity_beta", ArsenalDomain.SmallDrone, 2);
            IReadOnlyList<ProducedBatchEvent> day3 = engine.AdvanceDay("polity_beta", 3);
            Assert(day3.Count == 1 && engine.GetActiveUnitCount("polity_beta", ArsenalDomain.SmallDrone) == 6,
                "Day 3 should resume production once under cap.");
        }

        private static void TestRangedSalvoProfilesAndEngagement()
        {
            ArsenalCatalog catalog = ArsenalCatalogLoader.LoadFromFile(ResolveCatalogPath());

            ArsenalUnitDefinition mortar = catalog.GetById("mortar_squad_81mm");
            ArsenalUnitDefinition spg = catalog.GetById("spg_howitzer_155mm");
            ArsenalUnitDefinition himars = catalog.GetById("precision_mlrs_himars");
            ArsenalUnitDefinition fpv = catalog.GetById("micro_fpv_kamikaze_drone");

            Assert(RangedSalvoCoordinator.ClassifyProfile(mortar).ArcType == BallisticArcType.HighArcMortar, "Mortar arc mismatch.");
            Assert(RangedSalvoCoordinator.ClassifyProfile(spg).ArcType == BallisticArcType.MidArcHowitzer, "SPG arc mismatch.");
            Assert(RangedSalvoCoordinator.ClassifyProfile(himars).ArcType == BallisticArcType.LongRangeRocketOrMissile, "HIMARS arc mismatch.");
            Assert(RangedSalvoCoordinator.ClassifyProfile(fpv).ArcType == BallisticArcType.FpvDroneDive, "FPV arc mismatch.");

            string reason;
            Assert(!RangedSalvoCoordinator.CanEngage(himars, 1000, 100, 20, out reason) && reason == "below_min_range",
                "HIMARS must reject target below min range.");
            Assert(!RangedSalvoCoordinator.CanEngage(himars, 90000, 100, 20, out reason) && reason == "above_max_range",
                "HIMARS must reject target above max range.");
            Assert(!RangedSalvoCoordinator.CanEngage(himars, 30000, 5, 20, out reason) && reason == "insufficient_ammo",
                "HIMARS must reject when ammo < AmmoPerSalvo.");
            Assert(!RangedSalvoCoordinator.CanEngage(himars, 30000, 100, 5, out reason) && reason == "cooldown_active",
                "HIMARS must reject during cooldown.");
            Assert(RangedSalvoCoordinator.CanEngage(himars, 30000, 100, 16, out reason) && reason == string.Empty,
                "HIMARS must engage valid target.");

            int flightTicks = RangedSalvoCoordinator.ComputeSalvoFlightTicks(himars, 30000);
            Assert(flightTicks == 25, "Expected 25 flight ticks for 30000m HIMARS salvo, got " + flightTicks);
        }
    }
}
