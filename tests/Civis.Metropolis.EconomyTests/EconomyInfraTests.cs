using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Wsii.Civis.Core;

namespace Civis.Metropolis.EconomyTests
{
    internal static class EconomyInfraTests
    {
        public static void RegisterAll(Action<string, Action> run, string repoRoot)
        {
            run("Economy_ZeroUnityRefsAndZeroFloatTypesInEconomyNamespace", TestZeroUnityAndZeroFloat);
            run("Catalog_LoadDefaultInfrastructureJson_All12StructuresValid", () => TestCatalogLoadsAll12Structures(repoRoot));
            run("Catalog_MergeHostCapabilityProfile_CoastPrefabsAndRoadWidths", () => TestCatalogHostMerge(repoRoot));
            run("DefectInjection_Catalog_FailClosedOnInvalidJsonSchemaFloatsAndMissingRequired", () => TestCatalogDefectInjection(repoRoot));
            run("Economy_FiveGoodRecipes_FifoValuationAtomicStallAndPlayerAiSymmetry", () => TestFiveGoodRecipesFifoAndSymmetry(repoRoot));
            run("Economy_365DaysAcross4Polities_ZeroSumLedgerAndInventoryConservation", () => Test365DayConservationAcross4Polities(repoRoot));
            run("V073_MaterialEconomy_NonNegativeStocksAfterLongRun", () => TestMaterialEconomyNonNegativeStocks(repoRoot));
            run("Logistics_RoadCongestionSlowsConvoy_AndMaritimeRouteEnforced", () => TestRoadCongestionAndMaritimeConvoy(repoRoot));
            run("Logistics_RoadSeveranceAndInterdiction_StarveFobSupplyToZero", () => TestRoadSeveranceAndInterdictionStarvation(repoRoot));
            run("Labor_CommutingPenaltyAndForeignGuestWorkerWartimeRecall", () => TestCommutingAndGuestWorkerRecall(repoRoot));
            run("CausalShortageTracer_MultiHopCongestionDepotDeficitAndGuestWorkerRecall", () => TestCausalShortageTracerMultiHop(repoRoot));
            run("CausalShortageTracer_SeveredRoadAndInterdictedConvoyAndHealthySite", () => TestCausalShortageTracerSeveranceInterdictionHealthy(repoRoot));
            run("Munitions_RegistryResourceIds_MatchInventoryCoreIds", TestMunitionsResourceIdsMatchInventory);
        }

        private static void TestMunitionsResourceIdsMatchInventory()
        {
            // Regression for v0.8.0: TandemFullWarfareBridge passed "munitions" to
            // CivisStore.AddLot/Consume while the core registry only knows "small_arms_ammo",
            // throwing "unknown resource munitions" and halting all AI unit production.
            string steelId = MaterialGoodRegistry.ToCoreResourceId(MaterialGood.SteelParts);
            string fuelId = MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Fuel);
            string munitionsId = MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Munitions);
            Assert(steelId == "construction_materials", "SteelParts must map to construction_materials, got " + steelId);
            Assert(fuelId == "fuel", "Fuel must map to fuel, got " + fuelId);
            Assert(munitionsId == "small_arms_ammo", "Munitions must map to small_arms_ammo, got " + munitionsId);

            var store = new CivisStore(CivisGoodsCatalog.CreateDefault());
            store.AddLot("polity:1", "site:100", 100u, steelId, 10, 1000L, 1u);
            store.AddLot("polity:1", "site:100", 100u, fuelId, 10, 1000L, 1u);
            store.AddLot("polity:1", "site:100", 100u, munitionsId, 10, 1000L, 1u);
            Assert(store.Available(steelId, "polity:1", "site:100") == 10, "SteelParts lot must be consumable.");
            Assert(store.Available(fuelId, "polity:1", "site:100") == 10, "Fuel lot must be consumable.");
            Assert(store.Available(munitionsId, "polity:1", "site:100") == 10, "Munitions lot must be consumable.");

            bool threwUnknown = false;
            try
            {
                store.Consume("munitions", 1, "polity:1", "site:100");
            }
            catch (Exception)
            {
                threwUnknown = true;
            }

            Assert(threwUnknown, "Legacy 'munitions' ID must not be a valid CivisStore resource.");
            Assert(store.Consume(munitionsId, 4, "polity:1", "site:100").CostMinor > 0L,
                "Registered small_arms_ammo ID must be consumable without throwing.");
        }

        private static void TestZeroUnityAndZeroFloat()
        {
            Assembly coreAdapterAsm = typeof(MaterialEconomyEngine).Assembly;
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
            }

            Type[] types = coreAdapterAsm.GetTypes();
            int economyTypeCount = 0;
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (!string.Equals(t.Namespace, "Civis.Metropolis.CoreAdapter.Economy", StringComparison.Ordinal))
                {
                    continue;
                }

                economyTypeCount++;
                FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                for (int f = 0; f < fields.Length; f++)
                {
                    Type ft = fields[f].FieldType;
                    Assert(ft != typeof(float) && ft != typeof(double) && ft != typeof(decimal),
                        "Floating-point field forbidden in Economy namespace: " + t.Name + "." + fields[f].Name);
                }

                PropertyInfo[] props = t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                for (int p = 0; p < props.Length; p++)
                {
                    Type pt = props[p].PropertyType;
                    Assert(pt != typeof(float) && pt != typeof(double) && pt != typeof(decimal),
                        "Floating-point property forbidden in Economy namespace: " + t.Name + "." + props[p].Name);
                }
            }

            Assert(economyTypeCount >= 10, "Expected >= 10 types in Economy namespace, found " + economyTypeCount);
        }

        private static void TestCatalogLoadsAll12Structures(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            Assert(catalog.PackId == "modern-default", "Expected packId modern-default.");
            Assert(catalog.SchemaVersion == 1, "Expected schemaVersion 1.");
            Assert(catalog.Structures.Count == 12, "Expected 12 structures, got " + catalog.Structures.Count);

            for (int i = 0; i < GameCapabilityCatalogLoader.RequiredStructureIds.Length; i++)
            {
                string id = GameCapabilityCatalogLoader.RequiredStructureIds[i];
                InfrastructureDefinition def = catalog.GetRequired(id);
                Assert(!string.IsNullOrWhiteSpace(def.DisplayName), id + " missing DisplayName.");
                Assert(def.TechTier >= 1 && def.TechTier <= 4, id + " invalid TechTier.");
                Assert(def.BuildCostMinor > 0L, id + " must have positive BuildCostMinor.");
                Assert(def.BuildDays > 0, id + " must have positive BuildDays.");
                Assert(def.FootprintMeters > 0, id + " must have positive FootprintMeters.");
                Assert(!string.IsNullOrWhiteSpace(def.PreferredStructureStyle), id + " missing PreferredStructureStyle.");
            }

            InfrastructureDefinition radar = catalog.GetRequired("RadarStation");
            Assert(radar.RadarRadiusMeters == 16000 && radar.DetectionRadiusMeters == 16000,
                "RadarStation must expose RadarRadiusMeters=16000.");

            InfrastructureDefinition pier = catalog.GetRequired("NavalPier");
            Assert(pier.RequiresCoast, "NavalPier must require coast.");
            Assert(!catalog.IsBuildable("NavalPier", tileIsCoastal: false, out string reason) && reason == "requires_coastal_tile",
                "NavalPier must reject non-coastal tile.");
            Assert(catalog.IsBuildable("NavalPier", tileIsCoastal: true, out _),
                "NavalPier must be buildable on coastal tile.");

            InfrastructureDefinition sam = catalog.GetRequired("SamBattery");
            Assert(sam.TechTier == 3 && sam.InputsPerDay.ContainsKey(MaterialGood.Munitions) && sam.DefenseRadiusMeters > 0,
                "SamBattery must be Tier 3 air defense consuming Munitions.");

            InfrastructureDefinition motorPool = catalog.GetRequired("MotorPool");
            Assert(motorPool.InputsPerDay.ContainsKey(MaterialGood.SteelParts) && motorPool.InputsPerDay.ContainsKey(MaterialGood.Fuel),
                "MotorPool must consume SteelParts and Fuel.");
        }

        private static void TestCatalogHostMerge(string repoRoot)
        {
            GameCapabilityCatalog baseCatalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            var landlockedHost = new HostCapabilityProfile(
                mapSizeMeters: 8192,
                coastalTileCount: 0,
                availableRoadWidthsMeters: new[] { 10, 14 },
                availableBuildingPrefabs: new[] { "generic_civic_box", "industrial_plant" },
                maxBuildingFootprintMeters: 100,
                maritimeRoutesSupported: false);

            GameCapabilityCatalog merged = baseCatalog.MergeHostCapabilities(landlockedHost);
            Assert(merged.HostProfile == landlockedHost, "HostProfile must be attached.");
            Assert(!merged.IsBuildable("NavalPier", tileIsCoastal: true, out string coastalReason)
                && coastalReason == "host_has_no_coastal_maritime_support",
                "NavalPier must be unbuildable on landlocked host.");
            Assert(!merged.IsBuildable("Airfield", tileIsCoastal: false, out string footprintReason)
                && footprintReason == "footprint_exceeds_host_limit",
                "Airfield (128m) must be unbuildable when host MaxBuildingFootprintMeters=100.");

            ResolvedInfrastructureCapability yardCap = merged.ResolvedCapabilities["PowerIndustrialYard"];
            Assert(yardCap.IsBuildableOnHost && !yardCap.UsedFallbackPrefab && yardCap.ResolvedBuildingPrefab == "industrial_plant",
                "PowerIndustrialYard should match exact host prefab.");
            Assert(yardCap.RecommendedRoadWidthMeters == 14,
                "Expected smallest host road width >= 12m to be 14m, got " + yardCap.RecommendedRoadWidthMeters);

            ResolvedInfrastructureCapability hqCap = merged.ResolvedCapabilities["CommandHq"];
            Assert(hqCap.IsBuildableOnHost && hqCap.UsedFallbackPrefab && hqCap.ResolvedBuildingPrefab == "generic_civic_box",
                "CommandHq should deterministically fall back to available host prefab.");
        }

        private static void TestCatalogDefectInjection(string repoRoot)
        {
            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromFile(Path.Combine(repoRoot, "does-not-exist-infra.json")),
                "Missing file must throw PackValidationException.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson("{bad json"),
                "Malformed JSON must throw PackValidationException.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson("{\"packId\":\"a\",\"packId\":\"b\",\"schemaVersion\":1,\"structures\":[]}"),
                "Duplicate JSON key must throw PackValidationException.");

            string validJson = File.ReadAllText(Path.Combine(repoRoot, "data", "packs", "modern-default", "infrastructure.json"));

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99")),
                "Unsupported schemaVersion must fail closed.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"buildCostMinor\": 500000", "\"buildCostMinor\": 500000.5")),
                "Floating-point buildCostMinor must fail closed.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"buildCostMinor\": 500000", "\"buildCostMinor\": -10")),
                "Negative buildCostMinor must fail closed.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"techTier\": 3", "\"techTier\": 5")),
                "techTier > 4 must fail closed.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"PowerReserve\": 2", "\"Unobtanium\": 2")),
                "Unknown good name must fail closed.");

            AssertThrows<PackValidationException>(
                () => GameCapabilityCatalogLoader.LoadFromJson(validJson.Replace("\"id\": \"FrontierFob\"", "\"id\": \"ExtraOutpost\"")),
                "Missing required structure id FrontierFob must fail closed.");
        }

        private static void TestFiveGoodRecipesFifoAndSymmetry(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Player Republic", PolityType.Player),
                (2u, "Ironbridge AI", PolityType.Lord)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 5000000L);
            engine.EnsurePolityAccounts(2, 5000000L);

            // Identical structures for Player (id=1) and AI (id=2) to prove strict rule symmetry.
            SetupIdenticalIndustrialPair(engine, polityId: 1, baseSiteId: 100);
            SetupIdenticalIndustrialPair(engine, polityId: 2, baseSiteId: 200);

            // Seed two differently priced FIFO lots of Food at each PowerIndustrialYard (site 102 & 202)
            // at ticks 0 and 1 so FIFO must consume the older cheaper lot first!
            engine.SeedInitialStock(1, 102, MaterialGood.Food, 2, overrideUnitCostMinor: 150L);
            engine.SeedInitialStock(2, 202, MaterialGood.Food, 2, overrideUnitCostMinor: 150L);
            world.CurrentTick = 1;
            engine.SeedInitialStock(1, 102, MaterialGood.Food, 4, overrideUnitCostMinor: 400L);
            engine.SeedInitialStock(2, 202, MaterialGood.Food, 4, overrideUnitCostMinor: 400L);

            // Also seed inputs for MotorPool (site 103 & 203): needs 8 SteelParts, 4 Fuel, 6 PowerReserve.
            engine.SeedInitialStock(1, 103, MaterialGood.SteelParts, 8, overrideUnitCostMinor: 1100L);
            engine.SeedInitialStock(1, 103, MaterialGood.Fuel, 4, overrideUnitCostMinor: 550L);
            engine.SeedInitialStock(1, 103, MaterialGood.PowerReserve, 6, overrideUnitCostMinor: 8000L);

            engine.SeedInitialStock(2, 203, MaterialGood.SteelParts, 8, overrideUnitCostMinor: 1100L);
            engine.SeedInitialStock(2, 203, MaterialGood.Fuel, 4, overrideUnitCostMinor: 550L);
            engine.SeedInitialStock(2, 203, MaterialGood.PowerReserve, 6, overrideUnitCostMinor: 8000L);

            DailyEconomyReport day1 = engine.StepDay(convoyTicks: 0);
            Assert(day1.OperationalFacilities >= 4, "Expected operational facilities across both polities.");

            // Verify FIFO consumed the older 150-minor Food lot first, leaving 4 units @ 400 minor.
            Assert(engine.GetSiteGoodQuantity(102, MaterialGood.Food) == 4, "Expected 4 Food remaining at site 102.");
            Assert(engine.GetSiteGoodQuantity(102, MaterialGood.SteelParts) > 0, "PowerIndustrialYard must produce SteelParts.");
            Assert(engine.GetSiteGoodQuantity(102, MaterialGood.PowerReserve) > 0, "PowerIndustrialYard must produce PowerReserve.");
            Assert(engine.GetSiteGoodQuantity(103, MaterialGood.Munitions) > 0, "MotorPool must produce Munitions.");

            // Verify strict Player/AI symmetry: identical cash, inventory book value, and good stocks!
            Assert(world.Ledger.Balance("polity:1", "cash") == world.Ledger.Balance("polity:2", "cash"),
                "Player and AI must have identical cash under identical setups.");
            Assert(world.Ledger.Balance("polity:1", "inventory") == world.Ledger.Balance("polity:2", "inventory"),
                "Player and AI must have identical FIFO inventory value under identical setups.");
            Assert(engine.GetSiteGoodQuantity(103, MaterialGood.Munitions) == engine.GetSiteGoodQuantity(203, MaterialGood.Munitions),
                "Player and AI MotorPools must produce identical Munitions.");

            // Day 2: MotorPool (site 103) now has 0 SteelParts -> must stall atomically without consuming other goods.
            engine.SeedInitialStock(1, 103, MaterialGood.Fuel, 4);
            int fuelBeforeStall = engine.GetSiteGoodQuantity(103, MaterialGood.Fuel);
            engine.StepDay(convoyTicks: 0);
            Assert(engine.Facilities[103].IsStalled && engine.Facilities[103].LastShortageGood == MaterialGood.SteelParts,
                "MotorPool must stall on missing SteelParts.");
            Assert(engine.GetSiteGoodQuantity(103, MaterialGood.Fuel) == fuelBeforeStall,
                "Stalled MotorPool must not partially consume Fuel (atomic recipe rollback).");

            AssertConservation(world);
        }

        private static void Test365DayConservationAcross4Polities(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Player Metropolis", PolityType.Player),
                (2u, "Freeport Civic League", PolityType.Lord),
                (3u, "Ironbridge Canton", PolityType.Lord),
                (4u, "Aurelia Maritime Charter", PolityType.Lord)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            for (uint p = 1; p <= 4; p++)
            {
                engine.EnsurePolityAccounts(p, 20000000L);
                uint hqSite = p * 100u + 1u;
                uint housingSite = p * 100u + 2u;
                uint yardSite = p * 100u + 3u;
                uint depotSite = p * 100u + 4u;

                engine.RegisterFacility(p, hqSite, "CommandHq", "HQ-" + p, new TileCoord((int)p, 1), roadDistanceToHousingMeters: 400);
                engine.RegisterFacility(p, housingSite, "CivilianDistrict", "District-" + p, new TileCoord((int)p, 2), roadDistanceToHousingMeters: 200);
                engine.RegisterFacility(p, yardSite, "PowerIndustrialYard", "Yard-" + p, new TileCoord((int)p, 3), roadDistanceToHousingMeters: 800);
                engine.RegisterFacility(p, depotSite, "SupplyDepot", "Depot-" + p, new TileCoord((int)p, 4), roadDistanceToHousingMeters: 600);

                engine.SeedInitialStock(p, hqSite, MaterialGood.PowerReserve, 1000);
                engine.SeedInitialStock(p, housingSite, MaterialGood.Food, 2000);
                engine.SeedInitialStock(p, housingSite, MaterialGood.PowerReserve, 1000);
                engine.SeedInitialStock(p, yardSite, MaterialGood.Food, 1000);
                engine.SeedInitialStock(p, depotSite, MaterialGood.PowerReserve, 1000);
                engine.SeedInitialStock(p, depotSite, MaterialGood.Food, 500);
                engine.SeedInitialStock(p, depotSite, MaterialGood.SteelParts, 400);

                engine.Convoys.RegisterRouteEdge(world, "road:p" + p + ":depot-hq", depotSite, hqSite, baseTravelTicks: 3);
            }

            // Player uses CityLotSummary (LotManager.lots bridge).
            engine.SubmitCityLotSummary(new CityLotSummary(
                polityId: 1,
                residentialLotCount: 45,
                commercialLotCount: 18,
                industrialLotCount: 12,
                totalHousingCapacity: 600,
                activePopulation: 540,
                industrialCapacityUnits: 120,
                dailyTaxRevenueMinor: 42000L,
                averageRoadCongestionBp: 1500));

            // Cross-polity road + trade treaty between Polity 2 and Polity 3 + guest worker treaty 1 <- 4.
            engine.Convoys.RegisterRouteEdge(world, "road:p2-p3", 204, 304, baseTravelTicks: 4);
            DiplomaticRelationState rel23 = world.GetOrCreateRelation(2, 3);
            rel23.State = DiplomaticState.Cooperative;
            rel23.Treaties.Add(new TreatyRecord { TreatyId = 1, Type = TreatyType.Trade, Status = TreatyStatus.Active });

            engine.Labor.SignGuestWorkerTreaty(world, hostPolityId: 1, senderPolityId: 4, maxWorkers: 50, dailyWageMinorPerWorker: 25L, currentDay: 0);

            for (int day = 1; day <= 365; day++)
            {
                if (day % 30 == 0 && engine.GetSiteGoodQuantity(104, MaterialGood.Food) >= 10)
                {
                    engine.Convoys.DispatchSupplyConvoy(world, 1, 104, 101, MaterialGood.Food, 10);
                }

                if (day % 45 == 0 && engine.GetSiteGoodQuantity(204, MaterialGood.SteelParts) >= 5)
                {
                    engine.Convoys.DispatchTradeConvoy(world, 2, 3, 204, 304, MaterialGood.SteelParts, 5);
                }

                engine.StepDay(convoyTicks: 2);
                AssertConservation(world);
            }

            Assert(engine.CurrentDay == 365, "Expected 365 simulated days.");
            for (uint p = 1; p <= 4; p++)
            {
                string key = "polity:" + p;
                Assert(world.Ledger.OwnerTotal(key) == 0L, "Zero-sum violated for " + key);
                Assert(world.Ledger.Balance(key, "cash") > 0L, "Expected positive cash for " + key);
                Assert(world.Ledger.Balance(key, "inventory") == world.Inventory.ValueMinor(key),
                    "Book-to-lot inventory mismatch for " + key);
            }
        }

        private static void TestRoadCongestionAndMaritimeConvoy(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[] { (1u, "Player", PolityType.Player) });
            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 5000000L);

            engine.RegisterFacility(1, 101, "SupplyDepot", "Depot Clear", new TileCoord(1, 1));
            engine.RegisterFacility(1, 102, "FrontierFob", "FOB Clear", new TileCoord(2, 1));
            engine.RegisterFacility(1, 103, "SupplyDepot", "Depot Congested", new TileCoord(1, 2));
            engine.RegisterFacility(1, 104, "FrontierFob", "FOB Congested", new TileCoord(2, 2));
            engine.RegisterFacility(1, 105, "NavalPier", "Pier Alpha", new TileCoord(0, 0), isCoastal: true);
            engine.RegisterFacility(1, 106, "NavalPier", "Pier Beta", new TileCoord(0, 5), isCoastal: true);

            engine.SeedInitialStock(1, 101, MaterialGood.Munitions, 40);
            engine.SeedInitialStock(1, 103, MaterialGood.Munitions, 40);
            engine.SeedInitialStock(1, 105, MaterialGood.Fuel, 40);

            engine.Convoys.RegisterRouteEdge(world, "road:clear", 101, 102, baseTravelTicks: 4, isWaterRoute: false);
            engine.Convoys.RegisterRouteEdge(world, "road:jammed", 103, 104, baseTravelTicks: 4, isWaterRoute: false);
            engine.Convoys.RegisterRouteEdge(world, "sea:alpha-beta", 105, 106, baseTravelTicks: 4, isWaterRoute: true);

            engine.Convoys.UpdateTrafficSamples(world, new[]
            {
                new TrafficEdgeSample("road:clear", congestionBp: 0, roadClosed: false),
                new TrafficEdgeSample("road:jammed", congestionBp: 7800, roadClosed: false)
            });

            SliceConvoyState clearConvoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 101, 102, MaterialGood.Munitions, 20);
            SliceConvoyState jammedConvoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 103, 104, MaterialGood.Munitions, 20);
            SliceConvoyState seaConvoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 105, 106, MaterialGood.Fuel, 20, maritimeOnly: true);

            // Maritime dispatch over land-only route must fail closed.
            AssertThrows<InvalidOperationException>(
                () => engine.Convoys.DispatchSupplyConvoy(world, 1, 101, 102, MaterialGood.Munitions, 5, maritimeOnly: true),
                "MaritimeConvoy must reject land-only route.");

            // After 4 ticks: clearConvoy and seaConvoy must have arrived (Returning/Returned), jammedConvoy still InTransit!
            engine.AdvanceConvoyTicks(4);
            Assert(clearConvoy.Status == ConvoyStatus.Returning || clearConvoy.Status == ConvoyStatus.Returned,
                "Clear road convoy must arrive in 4 ticks.");
            Assert(seaConvoy.Status == ConvoyStatus.Returning || seaConvoy.Status == ConvoyStatus.Returned,
                "Maritime convoy must arrive in 4 ticks.");
            Assert(jammedConvoy.Status == ConvoyStatus.InTransit,
                "78%-congested road convoy must still be in transit after 4 ticks (status=" + jammedConvoy.Status + ").");
            Assert(engine.GetSiteGoodQuantity(102, MaterialGood.Munitions) == 20, "FOB Clear must have received 20 Munitions.");
            Assert(engine.GetSiteGoodQuantity(104, MaterialGood.Munitions) == 0, "FOB Congested must not have received cargo yet.");

            // Advance more ticks until jammed convoy finally delivers.
            engine.AdvanceConvoyTicks(12);
            Assert(jammedConvoy.Status == ConvoyStatus.Returning || jammedConvoy.Status == ConvoyStatus.Returned,
                "Congested convoy must eventually arrive after delay.");
            Assert(engine.GetSiteGoodQuantity(104, MaterialGood.Munitions) == 20, "FOB Congested must receive 20 Munitions.");
            AssertConservation(world);
        }

        private static void TestRoadSeveranceAndInterdictionStarvation(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Defender", PolityType.Player),
                (2u, "Raider", PolityType.Raider)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 5000000L);
            engine.EnsurePolityAccounts(2, 1000000L);

            engine.RegisterFacility(1, 101, "CivilianDistrict", "Town", new TileCoord(1, 1));
            engine.RegisterFacility(1, 102, "SupplyDepot", "Depot West", new TileCoord(2, 1));
            engine.RegisterFacility(1, 103, "FrontierFob", "FOB North", new TileCoord(3, 1), primarySupplyDepotSiteId: 102);

            engine.SeedInitialStock(1, 101, MaterialGood.Food, 100);
            engine.SeedInitialStock(1, 101, MaterialGood.PowerReserve, 100);
            engine.SeedInitialStock(1, 102, MaterialGood.PowerReserve, 100);
            engine.SeedInitialStock(1, 102, MaterialGood.Munitions, 40);
            // FOB North starts with just 1 day of supplies (Food=2, Fuel=2, Munitions=4).
            engine.SeedInitialStock(1, 103, MaterialGood.Food, 2);
            engine.SeedInitialStock(1, 103, MaterialGood.Fuel, 2);
            engine.SeedInitialStock(1, 103, MaterialGood.Munitions, 4);

            engine.Convoys.RegisterRouteEdge(world, "road:west-north", 102, 103, baseTravelTicks: 3);
            SliceConvoyState convoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 102, 103, MaterialGood.Munitions, 20);

            // Sever road immediately -> convoy must become Held and never reach FOB North!
            engine.Convoys.SeverRoadEdge(world, "road:west-north");

            // Step 2 days: FOB North burns its 1-day reserve on Day 1, then hits SupplyLevelBp=0 and stalls on Day 2!
            engine.StepDay(convoyTicks: 2);
            engine.StepDay(convoyTicks: 2);

            Assert(convoy.Status == ConvoyStatus.Held && convoy.HoldTicks >= 4, "Convoy must remain Held on severed road.");
            Assert(world.Sites[103].SupplyLevelBp == 0, "FOB North SupplyLevelBp must drop to 0 when cut off.");
            Assert(!ConvoyService.CanSiteSpawnOrRearm(world, 103), "Starved FOB must not be able to spawn or rearm.");
            Assert(engine.Facilities[103].IsStalled, "Starved FOB must be stalled.");

            // Interdict the stranded convoy -> cargo written off, escrow settled, invariants intact!
            bool interdicted = engine.Convoys.InterdictConvoy(world, convoy.ConvoyId, attackerPolityId: 2);
            Assert(interdicted && convoy.Status == ConvoyStatus.Interdicted, "Convoy must transition to Interdicted.");
            AssertConservation(world);
        }

        private static void TestCommutingAndGuestWorkerRecall(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Host Republic", PolityType.Player),
                (2u, "Friendly Ally", PolityType.Lord)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 5000000L);
            engine.EnsurePolityAccounts(2, 5000000L);

            // Commuting distance & congestion penalty monotonicity check.
            int penNearClear = CommutingAndLaborService.ComputeCommutePenaltyBp(500, 0);
            int penFarClear = CommutingAndLaborService.ComputeCommutePenaltyBp(5000, 0);
            int penFarCongested = CommutingAndLaborService.ComputeCommutePenaltyBp(5000, 8000);
            Assert(penNearClear < penFarClear && penFarClear < penFarCongested,
                "Commute penalty must increase strictly with road distance and congestion.");

            // Host has only 40 domestic workers (CommandHq housing=120? No, use a yard requiring 80 + barracks requiring 60 = 140 workers,
            // with only 80 domestic housing via CityLotSummary -> needs 60 guest workers from Friendly Ally!).
            engine.RegisterFacility(1, 101, "PowerIndustrialYard", "Host Yard", new TileCoord(1, 1), roadDistanceToHousingMeters: 500);
            engine.RegisterFacility(1, 102, "Barracks", "Host Barracks", new TileCoord(1, 2), roadDistanceToHousingMeters: 500);
            engine.SubmitCityLotSummary(new CityLotSummary(1, 5, 0, 0, totalHousingCapacity: 0, activePopulation: 0, industrialCapacityUnits: 0, dailyTaxRevenueMinor: 0));
            // Barracks itself gives 80 housing; total manpower required = 80 + 60 = 140 -> shortfall 60!

            // Friendly Ally has 400 domestic workers (CivilianDistrict).
            engine.RegisterFacility(2, 201, "CivilianDistrict", "Ally District", new TileCoord(5, 5));
            engine.SeedInitialStock(1, 101, MaterialGood.Food, 200);
            engine.SeedInitialStock(2, 201, MaterialGood.Food, 200);
            engine.SeedInitialStock(2, 201, MaterialGood.PowerReserve, 200);

            DiplomaticRelationState rel = world.GetOrCreateRelation(1, 2);
            rel.State = DiplomaticState.Cooperative;
            ForeignGuestWorkerTreaty treaty = engine.Labor.SignGuestWorkerTreaty(
                world, hostPolityId: 1, senderPolityId: 2, maxWorkers: 60, dailyWageMinorPerWorker: 100L, currentDay: 0);

            long allyCashBefore = world.Ledger.Balance("polity:2", "cash");
            DailyEconomyReport day1 = engine.StepDay(convoyTicks: 0);
            PolityLaborSnapshot hostSnap1 = day1.LaborSnapshots[1];

            Assert(treaty.Active && hostSnap1.ForeignGuestWorkersImported == 60,
                "Expected 60 foreign guest workers imported, got " + hostSnap1.ForeignGuestWorkersImported);
            Assert(hostSnap1.DailyGuestWagePaidMinor == 6000L,
                "Expected 6000 minor guest worker wages paid, got " + hostSnap1.DailyGuestWagePaidMinor);
            Assert(world.Ledger.Balance("polity:2", "cash") > allyCashBefore,
                "Sender polity must receive guest-worker remittance into cash via CivisLedger.");

            // Diplomacy degrades to ActiveConflict -> guest workers MUST be automatically recalled!
            rel.State = DiplomaticState.ActiveConflict;
            DailyEconomyReport day2 = engine.StepDay(convoyTicks: 0);
            PolityLaborSnapshot hostSnap2 = day2.LaborSnapshots[1];

            Assert(!treaty.Active && treaty.ActiveWorkers == 0, "Guest worker treaty must terminate on ActiveConflict.");
            Assert(day2.GuestWorkersRecalled == 60, "Expected 60 guest workers recalled, got " + day2.GuestWorkersRecalled);
            Assert(hostSnap2.ForeignGuestWorkersImported == 0, "Host must have 0 imported guest workers after recall.");
            Assert(hostSnap2.LaborEfficiencyBp < hostSnap1.LaborEfficiencyBp,
                "Host labor efficiency must drop after guest workers are recalled.");
            AssertConservation(world);
        }

        private static void TestCausalShortageTracerMultiHop(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Player", PolityType.Player),
                (2u, "Neighbor", PolityType.Lord)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 10000000L);
            engine.EnsurePolityAccounts(2, 5000000L);

            // Layout:
            // - Site 101: MotorPool ("Depot West") produces Munitions from SteelParts + Fuel + PowerReserve (manpower 110)
            // - Site 102: FrontierFob ("FOB Alpha") consumes Food + Fuel + Munitions (manpower 40)
            // - Site 201: Neighbor CivilianDistrict (400 workers) exporting guest workers to Player.
            engine.RegisterFacility(1, 101, "MotorPool", "Depot West", new TileCoord(2, 2), roadDistanceToHousingMeters: 600);
            engine.RegisterFacility(1, 102, "FrontierFob", "FOB Alpha", new TileCoord(4, 2), roadDistanceToHousingMeters: 400, primarySupplyDepotSiteId: 101);
            engine.RegisterFacility(2, 201, "CivilianDistrict", "Neighbor City", new TileCoord(8, 8));

            // Player has 40 domestic housing (from FOB) + 60 from CityLotSummary = 100 domestic vs 150 required -> relies on 50 guest workers.
            engine.SubmitCityLotSummary(new CityLotSummary(1, 10, 0, 0, totalHousingCapacity: 60, activePopulation: 60, industrialCapacityUnits: 0, dailyTaxRevenueMinor: 10000L));

            // Seed Depot West with Munitions to dispatch a convoy, Fuel & PowerReserve, but ZERO SteelParts so Depot West stalls on SteelParts!
            engine.SeedInitialStock(1, 101, MaterialGood.Munitions, 10);
            engine.SeedInitialStock(1, 101, MaterialGood.Fuel, 50);
            engine.SeedInitialStock(1, 101, MaterialGood.PowerReserve, 50);
            // Seed FOB Alpha with Food & Fuel but ZERO Munitions so FOB Alpha stalls on Munitions=0!
            engine.SeedInitialStock(1, 102, MaterialGood.Food, 20);
            engine.SeedInitialStock(1, 102, MaterialGood.Fuel, 20);
            engine.SeedInitialStock(2, 201, MaterialGood.Food, 50);
            engine.SeedInitialStock(2, 201, MaterialGood.PowerReserve, 50);

            DiplomaticRelationState rel = world.GetOrCreateRelation(1, 2);
            rel.State = DiplomaticState.Cooperative;
            engine.Labor.SignGuestWorkerTreaty(world, 1, 2, maxWorkers: 50, dailyWageMinorPerWorker: 50L, currentDay: 0);

            // Connect Depot West -> FOB Alpha with 78% road congestion and dispatch Munitions convoy.
            engine.Convoys.RegisterRouteEdge(world, "road:west-alpha", 101, 102, baseTravelTicks: 5);
            engine.Convoys.UpdateTrafficSamples(world, new[] { new TrafficEdgeSample("road:west-alpha", congestionBp: 7800) });
            SliceConvoyState convoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 101, 102, MaterialGood.Munitions, 10);

            // Run Day 1 with active guest workers, then degrade diplomacy to ActiveConflict and run Day 2 so guest workers recall!
            engine.StepDay(convoyTicks: 1);
            rel.State = DiplomaticState.ActiveConflict;
            engine.StepDay(convoyTicks: 1);

            CausalShortageTrace trace = engine.ShortageTracer.TraceSiteShortage(102);
            Assert(trace.HasShortage, "FOB Alpha must report a shortage.");
            Assert(trace.ShortageGood == MaterialGood.Munitions, "FOB Alpha shortage good must be Munitions.");
            Assert(trace.SummaryLine.Contains("FOB Alpha: Munitions=0", StringComparison.Ordinal),
                "Trace must report FOB Alpha Munitions=0. Got: " + trace.SummaryLine);
            Assert(trace.SummaryLine.Contains("Convoy #" + convoy.ConvoyId + " delayed (congestion 78%)", StringComparison.Ordinal),
                "Trace must report congested convoy at 78%. Got: " + trace.SummaryLine);
            Assert(trace.SummaryLine.Contains("Depot West: SteelParts deficit", StringComparison.Ordinal),
                "Trace must walk upstream to Depot West SteelParts deficit. Got: " + trace.SummaryLine);
            Assert(trace.SummaryLine.Contains("guest workers recalled", StringComparison.Ordinal),
                "Trace must walk to recalled guest workers labor root cause. Got: " + trace.SummaryLine);
            Assert(trace.Nodes.Count >= 4, "Expected at least 4 causal nodes, got " + trace.Nodes.Count);
        }

        private static void TestCausalShortageTracerSeveranceInterdictionHealthy(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Player", PolityType.Player),
                (2u, "Raider", PolityType.Raider)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            engine.EnsurePolityAccounts(1, 5000000L);
            engine.EnsurePolityAccounts(2, 1000000L);

            engine.RegisterFacility(1, 101, "CivilianDistrict", "Capital", new TileCoord(1, 1));
            engine.RegisterFacility(1, 102, "SupplyDepot", "Depot East", new TileCoord(2, 1));
            engine.RegisterFacility(1, 103, "FrontierFob", "FOB Bravo", new TileCoord(3, 1), primarySupplyDepotSiteId: 102);

            engine.SeedInitialStock(1, 101, MaterialGood.Food, 100);
            engine.SeedInitialStock(1, 101, MaterialGood.PowerReserve, 100);
            engine.SeedInitialStock(1, 102, MaterialGood.PowerReserve, 100);
            engine.SeedInitialStock(1, 102, MaterialGood.Munitions, 20);
            engine.SeedInitialStock(1, 103, MaterialGood.Food, 20);
            engine.SeedInitialStock(1, 103, MaterialGood.Fuel, 20);
            engine.SeedInitialStock(1, 103, MaterialGood.Munitions, 20);

            // Healthy FOB Bravo first -> no shortage!
            engine.StepDay(convoyTicks: 0);
            CausalShortageTrace healthy = engine.ShortageTracer.TraceSiteShortage(103);
            Assert(!healthy.HasShortage, "Healthy FOB must report HasShortage=false.");

            // Drain FOB Munitions to 0, dispatch convoy, then sever road -> trace must report blocked/severed road.
            ConvoyService.ConsumeSiteCombatSupply(world, 103, MaterialGoodRegistry.ToCoreResourceId(MaterialGood.Munitions), 16);
            engine.Convoys.RegisterRouteEdge(world, "road:east-bravo", 102, 103, baseTravelTicks: 4);
            SliceConvoyState convoy = engine.Convoys.DispatchSupplyConvoy(world, 1, 102, 103, MaterialGood.Munitions, 12);
            engine.Convoys.SeverRoadEdge(world, "road:east-bravo");
            engine.StepDay(convoyTicks: 1);

            CausalShortageTrace severedTrace = engine.ShortageTracer.TraceSiteShortage(103);
            Assert(severedTrace.HasShortage && severedTrace.SummaryLine.Contains("severed", StringComparison.Ordinal),
                "Trace must report severed road blocking convoy. Got: " + severedTrace.SummaryLine);

            // Interdict convoy -> trace must report interdiction!
            engine.Convoys.InterdictConvoy(world, convoy.ConvoyId, attackerPolityId: 2);
            CausalShortageTrace interdictedTrace = engine.ShortageTracer.TraceSiteShortage(103);
            Assert(interdictedTrace.HasShortage && interdictedTrace.SummaryLine.Contains("interdicted", StringComparison.Ordinal),
                "Trace must report interdicted convoy. Got: " + interdictedTrace.SummaryLine);
        }

        private static void SetupIdenticalIndustrialPair(MaterialEconomyEngine engine, uint polityId, uint baseSiteId)
        {
            engine.RegisterFacility(polityId, baseSiteId + 1, "CivilianDistrict", "Res-" + polityId, new TileCoord((int)polityId, 1), roadDistanceToHousingMeters: 400);
            engine.RegisterFacility(polityId, baseSiteId + 2, "PowerIndustrialYard", "Yard-" + polityId, new TileCoord((int)polityId, 2), roadDistanceToHousingMeters: 400);
            engine.RegisterFacility(polityId, baseSiteId + 3, "MotorPool", "Pool-" + polityId, new TileCoord((int)polityId, 3), roadDistanceToHousingMeters: 400);

            engine.SeedInitialStock(polityId, baseSiteId + 1, MaterialGood.Food, 40);
            engine.SeedInitialStock(polityId, baseSiteId + 1, MaterialGood.PowerReserve, 40);
        }

        private static CivisWorldState CreateCleanWorld((uint Id, string Name, PolityType Type)[] polities)
        {
            var world = new CivisWorldState();
            world.Polities.Clear();
            world.Sites.Clear();
            world.Relations.Clear();
            world.Units.Clear();
            world.Convoys.Clear();
            world.Ledger.Clear();
            world.Events.Clear();
            world.AttachCombat(null, null, new CivisStore(CivisGoodsCatalog.CreateDefault()));

            for (int i = 0; i < polities.Length; i++)
            {
                var p = polities[i];
                world.Polities[p.Id] = new PolityState
                {
                    PolityId = p.Id,
                    Name = p.Name,
                    Type = p.Type,
                    Flags = p.Type == PolityType.Player
                        ? PolityFlags.TradeEnabled
                        : (PolityFlags.AiEnabled | PolityFlags.TradeEnabled)
                };
            }

            return world;
        }

        private static void TestMaterialEconomyNonNegativeStocks(string repoRoot)
        {
            GameCapabilityCatalog catalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            CivisWorldState world = CreateCleanWorld(new[]
            {
                (1u, "Player Republic", PolityType.Player),
                (2u, "Ironbridge AI", PolityType.Lord)
            });

            var engine = new MaterialEconomyEngine(world, catalog);
            for (uint p = 1; p <= 2; p++)
            {
                engine.EnsurePolityAccounts(p, 5000000L);
                uint depot = p * 100u + 4u;
                engine.RegisterFacility(p, depot, "SupplyDepot", "Depot-" + p, new TileCoord((int)p, 4), roadDistanceToHousingMeters: 600);
                engine.SeedInitialStock(p, depot, MaterialGood.SteelParts, 100);
                engine.SeedInitialStock(p, depot, MaterialGood.Fuel, 100);
                engine.SeedInitialStock(p, depot, MaterialGood.Munitions, 100);
            }

            for (int day = 0; day < 90; day++)
            {
                engine.StepDay();
            }

            for (uint p = 1; p <= 2; p++)
            {
                Assert(engine.GetPolityGoodTotal(p, MaterialGood.SteelParts) >= 0, "Steel must never go negative.");
                Assert(engine.GetPolityGoodTotal(p, MaterialGood.Fuel) >= 0, "Fuel must never go negative.");
                Assert(engine.GetPolityGoodTotal(p, MaterialGood.Munitions) >= 0, "Munitions must never go negative.");
            }

            AssertConservation(world);
        }

        private static void AssertConservation(CivisWorldState world)
        {
            world.AssertAllInvariants();
            List<string> ledgerProblems = world.Ledger.CheckBalanced();
            Assert(ledgerProblems.Count == 0, "Ledger not balanced: " + string.Join("; ", ledgerProblems));
            List<string> invProblems = world.Inventory.ReconcileInventory(world.Ledger);
            Assert(invProblems.Count == 0, "Inventory reconciliation mismatch: " + string.Join("; ", invProblems));
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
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

            throw new InvalidOperationException(message + " (no exception thrown).");
        }
    }
}
