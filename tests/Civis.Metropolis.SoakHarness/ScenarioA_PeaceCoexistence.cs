using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.BorderAndIads;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Patrols;
using Civis.Metropolis.CoreAdapter.UrbanDesign;
using Wsii.Civis.Core;

namespace Civis.Metropolis.SoakHarness
{
    internal static class ScenarioA_PeaceCoexistence
    {
        public static void Run(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            GameCapabilityCatalog econCatalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);

            var ctrl = new LivingWorldController();
            var settings = new GodSandboxSettings
            {
                AiAutonomyEnabled = true,
                DifficultyTier = AiDifficultyTier.Standard
            };
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 2026121701UL, cityId: "soak-peace-1000", sandboxSettings: settings);

            // Ensure 4 polities: Player (1) + 3 AI doctrines (2, 3, 4).
            if (ctrl.World.Polities.Count < 4)
            {
                ctrl.SpawnPolity("Bastion Citadel", "expansionist", new TileCoord(4, 18));
            }
            if (ctrl.World.Polities.Count < 4)
            {
                ctrl.SpawnPolity("Meridian League", "mercantile", new TileCoord(18, 4));
            }
            if (ctrl.World.Polities.Count < 4)
            {
                ctrl.SpawnPolity("Frontier Accord", "defensive", new TileCoord(18, 18));
            }
            Program.Assert(ctrl.World.Polities.Count >= 4, "Expected at least 4 polities for Scenario A.");

            // Assign distinct personalities / doctrines to the 3 AI polities.
            var personalities = new[]
            {
                PolityPersonality.Expansionist,
                PolityPersonality.Mercantile,
                PolityPersonality.Fortifier
            };
            var polityIds = new List<uint>();
            var polityPersonalities = new Dictionary<uint, PolityPersonality>();
            int pIdx = 0;
            foreach (PolityState polity in ctrl.World.Polities.Values)
            {
                polityIds.Add(polity.PolityId);
                if (polity.PolityId != LivingWorldController.PlayerPolityId)
                {
                    polityPersonalities[polity.PolityId] = personalities[pIdx % personalities.Length];
                    pIdx++;
                }
                else
                {
                    polityPersonalities[polity.PolityId] = PolityPersonality.Mercantile;
                }
            }
            polityIds.Sort();

            // 1. UrbanBasePlanner: create and validate initial plans for all 4 polities.
            var planner = new UrbanBasePlanner();
            var terrain = new FlatTerrainField(12.0);
            for (int i = 0; i < 4; i++)
            {
                uint pid = polityIds[i];
                PolityPersonality pers = polityPersonalities[pid];
                int baseOffset = i * 600000;
                UrbanBuildPlan plan = planner.CreateInitialPlan(
                    pid,
                    pers,
                    terrain,
                    baseOffset - 180000,
                    baseOffset + 180000,
                    -180000,
                    180000);
                PlanValidationResult validation = plan.Validate(terrain);
                Program.Assert(validation.IsValid, "UrbanBasePlanner initial plan invalid for polity " + pid + ": " + string.Join("; ", validation.Violations));
            }

            // 2. MaterialEconomyEngine: initialize accounts, facilities, stock, and road routes.
            var economy = new MaterialEconomyEngine(ctrl.World, econCatalog);
            for (int i = 0; i < 4; i++)
            {
                uint pid = polityIds[i];
                economy.EnsurePolityAccounts(pid, 25000000L);

                uint hqSite = pid * 100u + 1u;
                uint housingSite = pid * 100u + 2u;
                uint yardSite = pid * 100u + 3u;
                uint depotSite = pid * 100u + 4u;

                economy.RegisterFacility(pid, hqSite, "CommandHq", "HQ-" + pid, new TileCoord((int)pid, 1), roadDistanceToHousingMeters: 400);
                economy.RegisterFacility(pid, housingSite, "CivilianDistrict", "District-" + pid, new TileCoord((int)pid, 2), roadDistanceToHousingMeters: 200);
                economy.RegisterFacility(pid, yardSite, "PowerIndustrialYard", "Yard-" + pid, new TileCoord((int)pid, 3), roadDistanceToHousingMeters: 700);
                economy.RegisterFacility(pid, depotSite, "SupplyDepot", "Depot-" + pid, new TileCoord((int)pid, 4), roadDistanceToHousingMeters: 500);

                economy.SeedInitialStock(pid, hqSite, MaterialGood.PowerReserve, 1200);
                economy.SeedInitialStock(pid, housingSite, MaterialGood.Food, 2500);
                economy.SeedInitialStock(pid, housingSite, MaterialGood.PowerReserve, 1200);
                economy.SeedInitialStock(pid, yardSite, MaterialGood.Food, 1200);
                economy.SeedInitialStock(pid, depotSite, MaterialGood.PowerReserve, 1200);
                economy.SeedInitialStock(pid, depotSite, MaterialGood.Food, 600);
                economy.SeedInitialStock(pid, depotSite, MaterialGood.SteelParts, 500);

                economy.Convoys.RegisterRouteEdge(ctrl.World, "road:p" + pid + ":depot-hq", depotSite, hqSite, baseTravelTicks: 3);
            }
            economy.SubmitCityLotSummary(new CityLotSummary(
                polityId: LivingWorldController.PlayerPolityId,
                residentialLotCount: 40,
                commercialLotCount: 16,
                industrialLotCount: 12,
                totalHousingCapacity: 400,
                activePopulation: 340,
                industrialCapacityUnits: 120,
                dailyTaxRevenueMinor: 12000L,
                averageRoadCongestionBp: 1500));

            // 3. BorderCheckpointTollEngine: register 3 border checkpoints for peaceful trade/toll collection.
            var tollEngine = new BorderCheckpointTollEngine();
            for (int i = 1; i < 4; i++)
            {
                uint pid = polityIds[i];
                tollEngine.RegisterCheckpoint(new BorderCheckpoint
                {
                    CheckpointId = "cp-peace-" + pid,
                    OwnerPolityId = LivingWorldController.PlayerPolityId,
                    RoadSlotId = i,
                    Tile = new TileCoord(10 + i, 10),
                    GateMode = BorderGateMode.OpenToll,
                    TollRateMinorPerVehicle = 250L,
                    HasGuardTowerSupport = true,
                    GuardTowerCount = 1
                });
            }

            // 4. LivingPatrolEngine: register peacetime patrol routes and spawn patrols for all 4 polities.
            var patrolEngine = new LivingPatrolEngine();
            for (int i = 0; i < 4; i++)
            {
                uint pid = polityIds[i];
                int baseX = (i + 1) * 100000;
                int routeId = patrolEngine.RegisterWaypointRoute(
                    PatrolDomain.Infantry,
                    pid,
                    new[]
                    {
                        new PatrolWaypoint(baseX, 0, 1400),
                        new PatrolWaypoint(baseX + 40000, 0, 1400),
                        new PatrolWaypoint(baseX + 40000, 40000, 1400),
                        new PatrolWaypoint(baseX, 40000, 1400)
                    },
                    closedLoop: true);
                PatrolAllocationResult alloc = patrolEngine.SpawnPatrol(pid, PatrolEntityKind.InfantryFireteam, routeId);
                Program.Assert(alloc.AssignedPatrolId != 0, "Failed to spawn peacetime patrol for polity " + pid);
                patrolEngine.SetPolityMode(pid, PatrolOperationalMode.Peace, activeAlert: false);
            }

            int compactionChecks = 0;
            long totalTollsCollected = 0L;

            // 5. Run 1,000-day soak.
            for (int day = 1; day <= 1000; day++)
            {
                ctrl.AdvanceDay();

                // Verify no DiplomaticState.ActiveConflict exists anywhere in relations.
                foreach (DiplomaticRelationState rel in ctrl.World.Relations.Values)
                {
                    Program.Assert(rel.State != DiplomaticState.ActiveConflict,
                        "Spontaneous war detected in Relations on day " + day + " for pair " + rel.Pair);
                }

                economy.StepDay(convoyTicks: 1);

                // Daily peaceful border crossings.
                for (int i = 1; i < 4; i++)
                {
                    uint srcPid = polityIds[i];
                    BorderPassageOutcome outcome = tollEngine.EvaluatePassage(ctrl.World, new BorderPassageRequest
                    {
                        CheckpointId = "cp-peace-" + srcPid,
                        SourcePolityId = srcPid,
                        VehicleCount = 2,
                        HasTradePact = true
                    });
                    Program.Assert(outcome.Allowed && !outcome.Blocked, "Peaceful border crossing unexpectedly blocked on day " + day);
                    totalTollsCollected += outcome.TollCollectedMinor;
                }

                patrolEngine.Step(deltaTimeMs: 1000);

                // Check CivisLedger conservation every day.
                List<string> balanceErrors = ctrl.World.Ledger.CheckBalanced();
                Program.Assert(balanceErrors.Count == 0,
                    "CivisLedger conservation drift on day " + day + ": " + string.Join("; ", balanceErrors));
                ctrl.World.Ledger.AssertInvariants();

                // SaveCodec compaction & strict roundtrip check every 100 days.
                if (day % 100 == 0)
                {
                    Dictionary<string, Dictionary<string, long>> preSaveSnapshot = ctrl.World.Ledger.Snapshot();

                    var envelope = new CivisMetropolisSaveEnvelope
                    {
                        FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                        ModVersion = "0.4.0",
                        CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                        ActivePackId = pack.PackId,
                        MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                        MapGridDimension = ctrl.Grid.GridDimension,
                        MapIsExtended = ctrl.Bounds.IsExtendedMap,
                        MapBounds = ctrl.Bounds,
                        GodSandbox = ctrl.SandboxSettings.Clone(),
                        SettlementStates = ctrl.SnapshotSettlementStates(),
                        UrbanState = new CivisUrbanPersistenceState
                        {
                            Plans = new List<PersistedUrbanPlan>
                            {
                                new PersistedUrbanPlan
                                {
                                    PolityId = 1u,
                                    Personality = 1,
                                    CurrentPhase = 3,
                                    AnchorXMm = 1000,
                                    AnchorZMm = 2000,
                                    AxisYawMilliDeg = 90000,
                                    Junctions = new List<PersistedUrbanJunction>
                                    {
                                        new PersistedUrbanJunction { JunctionId = 7, XMm = 1000, ZMm = 2000, ElevationMm = 5 }
                                    },
                                    Roads = new List<PersistedUrbanRoad>
                                    {
                                        new PersistedUrbanRoad { SegmentId = 11, JunctionA = 7, JunctionB = 7, Class = 1, WidthMm = 12000, MaxGradeBp = 100, Phase = 1 }
                                    },
                                    Parcels = new List<PersistedUrbanParcel>
                                    {
                                        new PersistedUrbanParcel { ParcelId = 13, PolityId = 1, ZoneKind = 2, FacilityRole = -1, CenterXMm = 1500, CenterZMm = 2500, WidthMm = 8000, DepthMm = 7000, YawMilliDeg = 0, Stories = 3, StyleSeed = 4, NeedsPerimeterFence = true, FrontingSegmentId = 11, Phase = 2 }
                                    }
                                }
                            },
                            PolityDamageBp = new Dictionary<uint, int> { { 1u, 2500 } },
                            DamagedLots = new List<PersistedUrbanLotDamage>
                            {
                                new PersistedUrbanLotDamage
                                {
                                    LotId = 91,
                                    OwnerPolityId = 1u,
                                    TileX = 12,
                                    TileY = 34,
                                    BaseOutputCapacity = 100,
                                    BaseHousingCapacity = 80,
                                    BaseSteelPartsCost = 40,
                                    BaseLaborUnits = 20,
                                    StructuralHpBp = 7500
                                }
                            },
                            Checkpoints = new List<PersistedBorderCheckpoint>
                            {
                                new PersistedBorderCheckpoint
                                {
                                    CheckpointId = "fw-cp-1",
                                    OwnerPolityId = 1u,
                                    RoadSlotId = 4,
                                    TileX = 20,
                                    TileY = 21,
                                    GateMode = 1,
                                    TollRateMinorPerVehicle = 750L,
                                    IntegrityBp = 8200,
                                    CumulativeTollRevenueMinor = 12000L,
                                    CumulativeVehiclesPassed = 17L,
                                    CumulativeVehiclesBlocked = 2L
                                }
                            }
                        },
                        World = ctrl.World
                    };

                    byte[] payload = CivisMetropolisSaveCodec.Serialize(envelope);
                    CivisMetropolisSaveEnvelope loaded = CivisMetropolisSaveCodec.Deserialize(payload, CivisSaveLoadOptions.StrictTest());
                    Program.Assert(loaded != null && loaded.World != null, "SaveCodec roundtrip returned null at day " + day);
                    Program.Assert(loaded.UrbanState != null && loaded.UrbanState.Plans.Count == 1,
                        "UrbanState plan count did not survive SaveCodec roundtrip at day " + day);
                    PersistedUrbanPlan roundTripPlan = loaded.UrbanState.Plans[0];
                    Program.Assert(roundTripPlan.CurrentPhase == 3 && roundTripPlan.Roads.Count == 1 && roundTripPlan.Parcels.Count == 1,
                        "UrbanState built phase/IDs did not survive SaveCodec roundtrip at day " + day);
                    Program.Assert(loaded.UrbanState.PolityDamageBp.TryGetValue(1u, out int restoredDamageBp) && restoredDamageBp == 2500,
                        "UrbanState damage did not survive SaveCodec roundtrip at day " + day);
                    Program.Assert(loaded.UrbanState.DamagedLots.Count == 1
                        && loaded.UrbanState.DamagedLots[0].LotId == 91
                        && loaded.UrbanState.DamagedLots[0].StructuralHpBp == 7500,
                        "UrbanState lot damage did not survive SaveCodec roundtrip at day " + day);
                    Program.Assert(loaded.UrbanState.Checkpoints.Count == 1
                        && loaded.UrbanState.Checkpoints[0].CheckpointId == "fw-cp-1"
                        && loaded.UrbanState.Checkpoints[0].IntegrityBp == 8200
                        && loaded.UrbanState.Checkpoints[0].CumulativeTollRevenueMinor == 12000L,
                        "UrbanState checkpoint state did not survive SaveCodec roundtrip at day " + day);
                    Program.AssertRootFieldCounts(payload, day);

                    List<string> loadedErrors = loaded.World.Ledger.CheckBalanced();
                    Program.Assert(loadedErrors.Count == 0,
                        "Loaded CivisLedger unbalanced at day " + day + ": " + string.Join("; ", loadedErrors));

                    foreach (var ownerKv in preSaveSnapshot)
                    {
                        foreach (var acctKv in ownerKv.Value)
                        {
                            long afterBal = loaded.World.Ledger.Balance(ownerKv.Key, acctKv.Key);
                            Program.Assert(afterBal == acctKv.Value,
                                $"Ledger balance drift across SaveCodec at day {day} for {ownerKv.Key}.{acctKv.Key}: {acctKv.Value} -> {afterBal}");
                        }
                    }

                    compactionChecks++;
                }
            }

            Program.Assert(compactionChecks == 10, "Expected 10 100-day compaction checks, got " + compactionChecks);
            Program.Assert(totalTollsCollected > 0L, "Expected positive border tolls collected over 1,000 days.");
            Console.WriteLine($"    [ScenarioA Metrics] days=1000, polities={polityIds.Count}, wars=0, compactionChecks={compactionChecks}, tollsMinor={totalTollsCollected}, finalPostings={ctrl.World.Ledger.Postings.Count}");
        }
    }
}
