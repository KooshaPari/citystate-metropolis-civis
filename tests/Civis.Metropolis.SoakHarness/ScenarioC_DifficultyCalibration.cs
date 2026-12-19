using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.BorderAndIads;
using Wsii.Civis.Core;

namespace Civis.Metropolis.SoakHarness
{
    internal static class ScenarioC_DifficultyCalibration
    {
        public static void Run(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            FullStructureCatalog structureCatalog = FullStructureCatalogLoader.LoadFromModRoot(repoRoot);
            var coordinator = new DelegatoryBotCoordinator(structureCatalog);

            ulong[] seeds = { 2026121711UL, 2026121712UL, 2026121713UL };
            DifficultyTier[] tiers =
            {
                DifficultyTier.Standard,
                DifficultyTier.Tactical,
                DifficultyTier.GrandCommander
            };

            int sumStdDirectives = 0;
            int sumTacDirectives = 0;
            int sumGcDirectives = 0;

            for (int s = 0; s < seeds.Length; s++)
            {
                ulong seed = seeds[s];
                int[] tierDirectives = new int[tiers.Length];
                long[] tierReservedTreasury = new long[tiers.Length];

                for (int t = 0; t < tiers.Length; t++)
                {
                    DifficultyTier tier = tiers[t];
                    var ctrl = new LivingWorldController();
                    var sandbox = new GodSandboxSettings
                    {
                        AiAutonomyEnabled = true,
                        DifficultyTier = (AiDifficultyTier)(int)tier
                    };
                    ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: seed, cityId: "soak-calib-" + tier, sandboxSettings: sandbox);

                    // Ensure identical opening treasury & ledger state regardless of difficulty tier.
                    const long openingTreasury = 5000000L;
                    string ownerKey = "polity:2";
                    ctrl.World.Ledger.Post(ownerKey, "cash", "equity", openingTreasury, "opening_calib", 0L);

                    var snapshot = new DelegatedPolitySnapshot
                    {
                        PolityId = 2u,
                        IsPlayerPolity = false,
                        Tick = 50L,
                        TechTier = 3,
                        TreasuryMinor = openingTreasury,
                        FoodStock = 800L,
                        FuelStock = 600L,
                        SteelPartsStock = 600L,
                        MunitionsStock = 500L,
                        PowerReserveStock = 600L,
                        Population = 240,
                        CivilianDistrictCount = 2,
                        DamagedLotCount = 1,
                        AvailableManpower = 90,
                        HasCoastalAccess = true,
                        HqTile = new TileCoord(12, 12),
                        CoastalTile = new TileCoord(0, 12)
                    };
                    snapshot.StructureCounts["command_hq"] = 1;
                    snapshot.StructureCounts["supply_depot"] = 1;
                    snapshot.Checkpoints.Add(new BorderCheckpoint
                    {
                        CheckpointId = "cp-calib-1",
                        OwnerPolityId = 2u,
                        RoadSlotId = 1,
                        Tile = new TileCoord(10, 12),
                        GateMode = BorderGateMode.OpenToll,
                        TollRateMinorPerVehicle = 200L
                    });
                    snapshot.Rivals.Add(new DelegatedRivalSnapshot
                    {
                        RivalPolityId = 1u,
                        DiplomaticState = DiplomaticState.ActiveConflict,
                        FrictionMilli = 750,
                        HostileAirThreatBp = 2600,
                        HostileDroneThreatBp = 2200
                    });

                    DelegatedCoordinationPlan plan = coordinator.Evaluate(snapshot, DelegationProfile.FullAi(tier));

                    // Verify zero free-unit / supply cheating.
                    Program.Assert(plan.ZeroCheatBudgetVerified, $"ZeroCheatBudgetVerified failed for {tier} on seed {seed}.");
                    Program.Assert(plan.RemainingTreasuryMinor + plan.ReservedTreasuryMinor == openingTreasury,
                        $"Treasury conservation violated for {tier} on seed {seed}: {plan.RemainingTreasuryMinor} + {plan.ReservedTreasuryMinor} != {openingTreasury}");
                    Program.Assert(plan.ReservedSteelParts <= snapshot.SteelPartsStock,
                        $"Steel reservation exceeded stock for {tier} on seed {seed}.");
                    Program.Assert(plan.ReservedMunitions <= snapshot.MunitionsStock,
                        $"Munitions reservation exceeded stock for {tier} on seed {seed}.");

                    List<string> ledgerErrors = ctrl.World.Ledger.CheckBalanced();
                    Program.Assert(ledgerErrors.Count == 0, $"CivisLedger unbalanced for {tier} on seed {seed}.");

                    // P2-14: every difficulty/seed branch must also serialize under the 4096
                    // root-field ceiling, including all nested root blocks and *_count fields.
                    var saveEnvelope = new CivisMetropolisSaveEnvelope
                    {
                        FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                        ModVersion = "0.7.0",
                        CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                        ActivePackId = pack.PackId,
                        MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                        MapGridDimension = ctrl.Grid.GridDimension,
                        MapIsExtended = ctrl.Bounds.IsExtendedMap,
                        MapBounds = ctrl.Bounds,
                        GodSandbox = ctrl.SandboxSettings.Clone(),
                        SettlementStates = ctrl.SnapshotSettlementStates(),
                        UrbanState = new CivisUrbanPersistenceState(),
                        World = ctrl.World
                    };
                    byte[] payload = CivisMetropolisSaveCodec.Serialize(saveEnvelope);
                    Program.AssertRootFieldCounts(payload, (int)(seed % 1000UL));

                    int totalDir = plan.MayorDirectives.Count + plan.PresidentDirectives.Count + plan.GeneralDirectives.Count;
                    tierDirectives[t] = totalDir;
                    tierReservedTreasury[t] = plan.ReservedTreasuryMinor;
                }

                // Monotonic strategic responsiveness per seed: Standard <= Tactical <= GrandCommander.
                Program.Assert(tierDirectives[0] <= tierDirectives[1] && tierDirectives[1] <= tierDirectives[2],
                    $"Non-monotonic directive count on seed {seed}: Standard={tierDirectives[0]}, Tactical={tierDirectives[1]}, GrandCommander={tierDirectives[2]}");
                Program.Assert(tierDirectives[2] > tierDirectives[0],
                    $"Expected GrandCommander ({tierDirectives[2]}) > Standard ({tierDirectives[0]}) on seed {seed}.");

                sumStdDirectives += tierDirectives[0];
                sumTacDirectives += tierDirectives[1];
                sumGcDirectives += tierDirectives[2];
            }

            Console.WriteLine($"    [ScenarioC Metrics] seeds={seeds.Length}, sumDirectives: Standard={sumStdDirectives}, Tactical={sumTacDirectives}, GrandCommander={sumGcDirectives}, zeroCheat=TRUE");
        }
    }
}
