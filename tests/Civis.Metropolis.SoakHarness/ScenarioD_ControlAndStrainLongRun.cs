using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.ControlAndStrain;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;

namespace Civis.Metropolis.SoakHarness
{
    /// <summary>
    /// 500-day M6 control/strain deep soak: PolityDevelopmentEngine + DirectControlAuthority +
    /// WorldBoxTraitsOverlay + CivicStrainEngine + SaveCodec round-trip on every day.
    /// </summary>
    internal static class ScenarioD_ControlAndStrainLongRun
    {
        public static void Run(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var settings = new GodSandboxSettings
            {
                AiAutonomyEnabled = true,
                AggressionLevel = 35,
                DifficultyTier = AiDifficultyTier.Standard
            };
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(
                MapBoundsSnapshot.VanillaFallback(),
                pack,
                seed: 2026123001UL,
                cityId: "soak-d-control-strain",
                sandboxSettings: settings);

            Program.Assert(ctrl.World.Polities.Count >= 4,
                "Scenario D expects at least 4 polities, got " + ctrl.World.Polities.Count);

            var authority = new DirectControlAuthority();
            var traits = new WorldBoxTraitsOverlay();
            var strain = new CivicStrainEngine();

            var polityIds = new List<uint>();
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                polityIds.Add(p.PolityId);
            }
            polityIds.Sort();

            uint formationId = 500u;
            for (int i = 0; i < polityIds.Count; i++)
            {
                uint pid = polityIds[i];
                int baseUnitId = 10000 + i * 8;
                for (int u = 0; u < 6; u++)
                {
                    uint unitId = (uint)(baseUnitId + u);
                    bool isTurret = (u == 5);
                    ControlTargetKind kind = isTurret ? ControlTargetKind.Turret : ControlTargetKind.Unit;
                    ControlTier baseline = isTurret ? ControlTier.AiDoctrine : ControlTier.PlayerRts;
                    authority.RegisterTarget(unitId, kind, formationId + (uint)i, baseline);

                    traits.Set(new UnitTraitRecord
                    {
                        Key = new TraitKey(pid, unitId, 1),
                        Skills = new SkillTraits(5000 + ((i + u) * 13) % 4000, 1200 + u * 11),
                        Weaponry = new WeaponryTraits(6000, 5000 + u * 7, 7000 - u * 9),
                        Mind = new MindTraits(5500, 4800 + i * 10, 5100),
                        Lineage = new LineageDna(0x12345678UL + (ulong)(i * 100 + u), i + u, 4000)
                    });
                }
            }

            // Power grid, emergency bonds, and refugee housing lifelines.
            strain.PowerGrid.SetCapacityMw(600);
            for (uint d = 1u; d <= 8u; d++)
            {
                strain.PowerGrid.RegisterOrUpdateDistrict(d, 90 + (int)d * 10);
                strain.Refugees.RegisterOrUpdateHousing(1000u + d, 40 + (int)d * 5);
            }
            strain.Bonds.Issue(25000000L, 350, 40);

            var ledgerOwner = "polity:" + polityIds[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
            long stream = 0L;
            int controlAcquisitions = 0;
            int traitMutations = 0;
            int bondServices = 0;
            int refugeeEvents = 0;
            int traumaEvents = 0;
            int roundTrips = 0;

            for (int day = 1; day <= 500; day++)
            {
                long tick = ctrl.World.CurrentTick;

                // 1. PolityDevelopmentEngine: daily autonomous AI development.
                ctrl.AdvanceDay();
                ctrl.DrainPendingBuildOrders();

                // 2. DirectControlAuthority: targeted single-unit lease acquisition/expiry,
                //    keeping Anti-X4 sibling isolation intact every day.
                int polityIdx = day % polityIds.Count;
                uint soleTarget = (uint)(10000 + polityIdx * 8 + (day % 5));
                authority.AcquireLease(
                    soleTarget,
                    ControlTier.PlayerDirect,
                    tick,
                    3,
                    (WeaponsControlOrder)(1 + (day % 2)));
                controlAcquisitions++;
                authority.ExpireLeases(tick);

                int formationControlled = authority.CountDirectControlledInFormation(formationId + (uint)polityIdx, tick);
                Program.Assert(formationControlled <= 1,
                    "Anti-X4 violation: formation had " + formationControlled + " direct-controlled targets on day " + day);
                for (int u = 0; u < 5; u++)
                {
                    uint sibling = (uint)(10000 + polityIdx * 8 + u);
                    if (sibling == soleTarget) continue;
                    Program.Assert(!authority.IsDirectControlled(sibling, tick),
                        "Sibling target was directly controlled on day " + day);
                }

                // 3. WorldBoxTraitsOverlay: deterministic lineage mutation + serialize/deserialize.
                uint mutPolity = polityIds[(day + 1) % polityIds.Count];
                uint mutUnit = (uint)(10000 + ((day + 1) % polityIds.Count) * 8 + (day % 5));
                Program.Assert(traits.TryGet(mutPolity, mutUnit, 1, out UnitTraitRecord baseRecord),
                    "Missing trait record on day " + day);
                UnitTraitRecord mutated = baseRecord.Clone();
                mutated.Lineage = baseRecord.Lineage.DeriveMutation();
                mutated.Skills = new SkillTraits(
                    baseRecord.Lineage.MutateBasisPoints(baseRecord.Skills.LogisticsBp, 50),
                    baseRecord.Skills.BuildDiscountBp);
                traits.Set(mutated);
                traitMutations++;
                byte[] traitBytes = traits.Serialize();
                WorldBoxTraitsOverlay traitRestored = WorldBoxTraitsOverlay.Deserialize(traitBytes);
                Program.Assert(traitRestored.RecordCount == traits.RecordCount,
                    "Traits overlay record count drift on day " + day);
                Program.Assert(traitRestored.TryGet(mutated.Key.PolityId, mutated.Key.UnitId, mutated.Key.TraitSetVersion, out UnitTraitRecord restoredMutated)
                    && restoredMutated.Lineage.Seed == mutated.Lineage.Seed,
                    "Trait lineage mutation did not survive round-trip on day " + day);

                // 4. CivicStrainEngine: rolling blackout, bond service, refugee conservation.
                strain.PowerGrid.SetCapacityMw(420 + (day % 5) * 70);
                strain.PowerGrid.RegisterOrUpdateDistrict(1u + (uint)(day % 8), 80 + (day % 9) * 12);
                strain.PowerGrid.Rebalance();
                int blackoutBp = strain.ComputeBlackoutStrainBp();
                Program.Assert(blackoutBp >= 0 && blackoutBp <= 10000,
                    "Blackout strain basis points out of range on day " + day);

                if (day % 25 == 0)
                {
                    long budget = 400000L + (day % 4) * 100000L;
                    DebtServiceResult service = strain.Bonds.AccrueAndService(budget);
                    Program.Assert(service.BudgetRemainingMinor >= 0L,
                        "Debt service budget went negative on day " + day);
                    bondServices++;
                }

                if (day % 10 == 0)
                {
                    strain.Refugees.RecordDisplacement((uint)(1000 + day), 12 + (day % 7), DisplacementCause.ContestedBorderTile);
                    strain.Refugees.DistributePending();
                    refugeeEvents++;
                }

                int exhaustion = strain.WarExhaustion.ApplyStrain(
                    (day % 3) * 15,
                    blackoutBp / 20,
                    (day % 5) * 4);
                strain.WarExhaustion.ApplyRecovery(blackoutBp / 25 + 5);
                Program.Assert(exhaustion >= 0 && exhaustion <= 10000,
                    "War exhaustion out of range on day " + day);
                traumaEvents++;
                strain.AssertConservation();

                // 5. Conservation and cap assertions.
                List<string> balanceErrors = ctrl.World.Ledger.CheckBalanced();
                Program.Assert(balanceErrors.Count == 0,
                    "CivisLedger conservation drift on day " + day + ": " + string.Join("; ", balanceErrors));
                ctrl.World.Ledger.AssertInvariants();
                foreach (PolityState p in ctrl.World.Polities.Values)
                {
                    Program.Assert(ctrl.World.Ledger.Balance("polity:" + p.PolityId, "cash") == p.TreasuryMinor,
                        "Treasury/ledger drift for polity " + p.PolityId + " on day " + day);
                    Program.Assert(p.OwnedTiles.Count <= PolityDevelopmentEngine.MaxOwnedTilesPerPolity,
                        "OwnedTiles cap drift for polity " + p.PolityId + " on day " + day);
                }
                Program.Assert(ctrl.World.Sites.Count <= PolityDevelopmentEngine.MaxWorldSites,
                    "World site cap drift on day " + day);
                foreach (PolitySettlementState st in ctrl.SnapshotSettlementStates())
                {
                    Program.Assert(st.BuiltBuildings.Count <= PolityDevelopmentEngine.MaxBuildingsPerPolity,
                        "BuiltBuildings cap drift on day " + day);
                    Program.Assert(st.BuiltRoadSpurs <= PolityDevelopmentEngine.MaxRoadSpursPerPolity + 32,
                        "Road spur cap drift on day " + day);
                }

                // 6. SaveCodec round-trip on every simulated day.
                Dictionary<string, Dictionary<string, long>> preSave = ctrl.World.Ledger.Snapshot();
                var urban = new CivisUrbanPersistenceState
                {
                    Plans = new List<PersistedUrbanPlan>
                    {
                        new PersistedUrbanPlan
                        {
                            PolityId = polityIds[0],
                            Personality = (int)ctrl.SettlementStates[polityIds[0]].Personality,
                            CurrentPhase = ctrl.SettlementStates[polityIds[0]].DevelopmentStage,
                            AnchorXMm = day * 10,
                            AnchorZMm = -day * 7,
                            AxisYawMilliDeg = (day * 1000) % 360000,
                            Junctions = new List<PersistedUrbanJunction>
                            {
                                new PersistedUrbanJunction { JunctionId = day, XMm = day, ZMm = -day, ElevationMm = day % 100 }
                            },
                            Roads = new List<PersistedUrbanRoad>
                            {
                                new PersistedUrbanRoad { SegmentId = day, JunctionA = day, JunctionB = day + 1, Class = day % 3, WidthMm = 12000, MaxGradeBp = day % 1200, Phase = day % 4 }
                            },
                            Parcels = new List<PersistedUrbanParcel>
                            {
                                new PersistedUrbanParcel { ParcelId = day, PolityId = (int)polityIds[0], ZoneKind = day % 4, FacilityRole = -1, CenterXMm = day * 3, CenterZMm = -day * 5, WidthMm = 6000, DepthMm = 5000, YawMilliDeg = 0, Stories = 1 + day % 6, StyleSeed = day % 13, NeedsPerimeterFence = true, FrontingSegmentId = day, Phase = day % 4 }
                            }
                        }
                    },
                    PolityDamageBp = new Dictionary<uint, int> { { polityIds[0], blackoutBp } }
                };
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
                    SettlementStates = ctrl.SnapshotSettlementStates(),
                    UrbanState = urban,
                    World = ctrl.World
                };

                byte[] payload = CivisMetropolisSaveCodec.Serialize(envelope);
                CivisMetropolisSaveEnvelope loaded = CivisMetropolisSaveCodec.Deserialize(payload, CivisSaveLoadOptions.StrictTest());
                Program.Assert(loaded.World != null, "SaveCodec restored null world on day " + day);
                Program.Assert(loaded.SettlementStates.Count == envelope.SettlementStates.Count,
                    "SettlementStates count drift on day " + day);
                Program.Assert(loaded.UrbanState.Plans.Count == 1
                    && loaded.UrbanState.Plans[0].Junctions.Count == 1
                    && loaded.UrbanState.Plans[0].Roads.Count == 1
                    && loaded.UrbanState.Plans[0].Parcels.Count == 1,
                    "UrbanState drift on day " + day);
                Program.Assert(loaded.UrbanState.PolityDamageBp[polityIds[0]] == blackoutBp,
                    "UrbanState damage drift on day " + day);
                Program.AssertRootFieldCounts(payload, day);

                foreach (var ownerKv in preSave)
                {
                    foreach (var acctKv in ownerKv.Value)
                    {
                        Program.Assert(loaded.World.Ledger.Balance(ownerKv.Key, acctKv.Key) == acctKv.Value,
                            "Ledger balance drift across SaveCodec on day " + day
                            + " for " + ownerKv.Key + "." + acctKv.Key);
                    }
                }
                roundTrips++;

                // Keep the ledger from saturating the 1024-posting compaction band over 500 days.
                if (day % 50 == 0)
                {
                    stream += 1000000L;
                    ctrl.World.Ledger.Post(ledgerOwner, "cash", "revenue", 1000000L, "soak_d_grant_" + day, tick);
                    ctrl.World.Polities[polityIds[0]].TreasuryMinor =
                        ctrl.World.Ledger.Balance(ledgerOwner, "cash");
                }
            }

            Program.Assert(controlAcquisitions == 500, "Expected 500 control acquisitions, got " + controlAcquisitions);
            Program.Assert(traitMutations == 500, "Expected 500 trait mutations, got " + traitMutations);
            Program.Assert(bondServices == 20, "Expected 20 bond debt-service cycles, got " + bondServices);
            Program.Assert(refugeeEvents == 50, "Expected 50 refugee events, got " + refugeeEvents);
            Program.Assert(traumaEvents == 500, "Expected 500 war-exhaustion updates, got " + traumaEvents);
            Program.Assert(roundTrips == 500, "Expected 500 SaveCodec round-trips, got " + roundTrips);
            Program.Assert(stream == 10000000L, "Integer stream accounting drift");
            strain.AssertConservation();
            ctrl.World.AssertAllInvariants();

            Console.WriteLine(
                $"    [ScenarioD Metrics] days=500, controlAcquisitions={controlAcquisitions}, traitMutations={traitMutations}, "
                + $"traitRecords={traits.RecordCount}, bondServices={bondServices}, bondIssuedMinor={strain.Bonds.IssuedPrincipalMinor}, "
                + $"refugeeEvents={refugeeEvents}, housed={strain.Refugees.TotalHoused}, "
                + $"roundTrips={roundTrips}, finalPostings={ctrl.World.Ledger.Postings.Count}, exceptions=0, drift=0");
        }
    }
}
