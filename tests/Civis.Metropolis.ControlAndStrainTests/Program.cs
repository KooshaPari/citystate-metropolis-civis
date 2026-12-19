using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Civis.Metropolis.CoreAdapter.ControlAndStrain;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;

namespace Civis.Metropolis.ControlAndStrainTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.WriteLine("Civis.Metropolis.ControlAndStrainTests (net8.0)");

            Run("CoreAdapter_ZeroUnityOrGameReferences", TestZeroUnityReferences);
            Run("ControlAndStrain_ZeroFloatFields", TestNoFloatOrDoubleFields);
            Run("DirectControl_AntiX4_OnlyTargetedUnitChanges", TestAntiX4Isolation);
            Run("DirectControl_LeaseExpiryAndWconOverride", TestLeaseExpiryAndWconOverride);
            Run("Traits_LineageDna_DeterministicMutation", TestDeterministicLineageMutation);
            Run("Traits_Overlay_Roundtrip_And_UnknownKeySkip", TestTraitsRoundtripAndUnknownKeySkip);
            Run("Strain_PowerGrid_RollingBlackout_Rotation", TestRollingBlackoutRotation);
            Run("Strain_Refugee_Conservation_And_HousingFlow", TestRefugeeConservation);
            Run("Strain_EmergencyBonds_Conservation_And_Service", TestEmergencyBondConservation);
            Run("Strain_WarExhaustion_And_DefectInjection", TestWarExhaustionAndDefects);

            // Targeted PR #11 review-fix regression tests.
            Run("ReviewFix_Traits_CountMetadataValidation", TestTraitsCountMetadataValidation);
            Run("ReviewFix_Traits_MutationClamp64Bit", TestTraitsMutationClamp64Bit);
            Run("ReviewFix_Traits_MissingRecordCountAndVersion", TestTraitsMissingRecordCountAndVersion);
            Run("ReviewFix_Strain_ApplyStrainValidationAtomic", TestApplyStrainValidationAtomic);
            Run("ReviewFix_Strain_GridIntMaxDemandNoOverflow", TestGridIntMaxDemandNoOverflow);
            Run("ReviewFix_Strain_HousingCapacityBeyondInt", TestHousingCapacityBeyondInt);
            Run("ReviewFix_Strain_InterestNoIntermediateOverflow", TestInterestNoIntermediateOverflow);
            Run("ReviewFix_Strain_IssueOverflowLeavesStateUnchanged", TestIssueOverflowLeavesStateUnchanged);
            Run("ReviewFix_Strain_AccrueOverflowLeavesStateUnchanged", TestAccrueOverflowLeavesStateUnchanged);
            Run("ReviewFix_Strain_DisplacementOverflowLeavesStateUnchanged", TestDisplacementOverflowLeavesStateUnchanged);
            Run("ReviewFix_Strain_RotationOrderPreserved", TestRotationOrderPreserved);
            Run("ReviewFix_Strain_ReadOnlyViewsCannotMutate", TestReadOnlyViewsCannotMutate);
            Run("ReviewFix_Control_BaselineTierKindValidation", TestBaselineTierKindValidation);
            Run("ReviewFix_Control_KindChangeReconcilesLease", TestKindChangeReconcilesLease);

            // Second-round PR #11 review-fix regressions: future-tick leases, blackout ratio
            // overflow, and insertion/removal rotation by district identity.
            Run("ReviewFix2_Control_FutureIssuedTickLeaseNotActive", TestFutureIssuedTickLeaseNotActive);
            Run("ReviewFix2_Strain_HugeBlackoutRatioNoOverflow", TestHugeBlackoutRatioNoOverflow);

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
            Assembly asm = typeof(DirectControlAuthority).Assembly;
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

        private static void TestNoFloatOrDoubleFields()
        {
            Type[] types = typeof(DirectControlAuthority).Assembly.GetTypes();
            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t.Namespace == null || !t.Namespace.StartsWith("Civis.Metropolis.CoreAdapter.ControlAndStrain", StringComparison.Ordinal))
                {
                    continue;
                }

                BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                FieldInfo[] fields = t.GetFields(flags);
                for (int f = 0; f < fields.Length; f++)
                {
                    Type ft = fields[f].FieldType;
                    Assert(ft != typeof(float) && ft != typeof(double),
                        "Float field forbidden in " + t.FullName + "." + fields[f].Name + " (" + ft.Name + ")");
                }

                PropertyInfo[] props = t.GetProperties(flags);
                for (int p = 0; p < props.Length; p++)
                {
                    Type pt = props[p].PropertyType;
                    Assert(pt != typeof(float) && pt != typeof(double),
                        "Float property forbidden in " + t.FullName + "." + props[p].Name + " (" + pt.Name + ")");
                }
            }
        }

        private static void TestAntiX4Isolation()
        {
            var authority = new DirectControlAuthority();
            uint formation = 77u;
            uint unitA = 1001u;
            uint unitB = 1002u;
            uint unitC = 1003u;

            authority.RegisterTarget(unitA, ControlTargetKind.Unit, formation, ControlTier.AiDoctrine);
            authority.RegisterTarget(unitB, ControlTargetKind.Unit, formation, ControlTier.PlayerRts);
            authority.RegisterTarget(unitC, ControlTargetKind.Unit, formation, ControlTier.AiDoctrine);

            // Baseline: no direct control.
            Assert(authority.GetEffectiveTier(unitA, 10L) == ControlTier.AiDoctrine, "A baseline must be AiDoctrine.");
            Assert(authority.GetEffectiveTier(unitB, 10L) == ControlTier.PlayerRts, "B baseline must be PlayerRts.");
            Assert(authority.GetEffectiveTier(unitC, 10L) == ControlTier.AiDoctrine, "C baseline must be AiDoctrine.");
            Assert(authority.CountDirectControlledInFormation(formation, 10L) == 0, "No direct control at baseline.");

            // Take direct control of ONLY unitA.
            authority.AcquireLease(unitA, ControlTier.PlayerDirect, 10L, 30, WeaponsControlOrder.WeaponsHold);

            Assert(authority.GetEffectiveTier(unitA, 10L) == ControlTier.PlayerDirect, "A must be PlayerDirect after lease.");
            Assert(authority.GetEffectiveTier(unitB, 10L) == ControlTier.PlayerRts, "B must remain PlayerRts (Anti-X4).");
            Assert(authority.GetEffectiveTier(unitC, 10L) == ControlTier.AiDoctrine, "C must remain AiDoctrine (Anti-X4).");
            Assert(authority.CountDirectControlledInFormation(formation, 10L) == 1, "Only one unit should be direct-controlled.");
            Assert(authority.ResolveWcon(unitA, 10L, WeaponsControlOrder.WeaponsFree) == WeaponsControlOrder.WeaponsHold,
                "Direct-controlled unit should use lease WCON override.");
            Assert(authority.ResolveWcon(unitB, 10L, WeaponsControlOrder.WeaponsFree) == WeaponsControlOrder.WeaponsFree,
                "Sibling unit WCON must remain doctrine/default.");

            // Promote unitB to turret-override style is invalid for Unit kind (defect guard).
            AssertThrows<InvalidOperationException>(
                () => authority.AcquireLease(unitB, ControlTier.TurretOverride, 10L, 5, null),
                "TurretOverride must not apply to non-turret targets.");

            // Releasing A must not touch siblings.
            bool released = authority.ReleaseLease(unitA);
            Assert(released, "Release should report true.");
            Assert(authority.GetEffectiveTier(unitA, 11L) == ControlTier.AiDoctrine, "A returns to baseline after release.");
            Assert(authority.GetEffectiveTier(unitB, 11L) == ControlTier.PlayerRts, "B unaffected by A release.");
            Assert(authority.GetEffectiveTier(unitC, 11L) == ControlTier.AiDoctrine, "C unaffected by A release.");
        }

        private static void TestLeaseExpiryAndWconOverride()
        {
            var authority = new DirectControlAuthority();
            authority.RegisterTarget(55u, ControlTargetKind.Turret, 9u, ControlTier.AiDoctrine);

            authority.AcquireLease(55u, ControlTier.TurretOverride, 100L, 5, WeaponsControlOrder.WeaponsFree);
            Assert(authority.IsDirectControlled(55u, 100L), "Turret should be direct-controlled at issue tick.");
            Assert(authority.IsDirectControlled(55u, 104L), "Turret should still be controlled before timeout.");
            Assert(!authority.IsDirectControlled(55u, 105L), "Turret lease must expire at timeout boundary.");
            Assert(authority.GetEffectiveTier(55u, 105L) == ControlTier.AiDoctrine, "Expired lease falls back to baseline.");

            // Zero-timeout = persistent until release.
            authority.AcquireLease(55u, ControlTier.TurretOverride, 200L, 0, WeaponsControlOrder.WeaponsHold);
            Assert(authority.IsDirectControlled(55u, 999999L), "Zero-timeout lease should persist.");
            Assert(authority.ResolveWcon(55u, 999999L, WeaponsControlOrder.WeaponsFree) == WeaponsControlOrder.WeaponsHold,
                "Persistent lease keeps WCON override.");
        }

        private static void TestDeterministicLineageMutation()
        {
            var dna = new LineageDna(0x12345678ABCDEF01UL, 0, 5000);
            var dnaCopy = new LineageDna(0x12345678ABCDEF01UL, 0, 5000);

            LineageDna childA = dna.DeriveMutation();
            LineageDna childB = dnaCopy.DeriveMutation();

            Assert(childA.Generation == 1 && childB.Generation == 1, "Child generation must increment.");
            Assert(childA.Seed == childB.Seed, "Deterministic mutation must produce identical child seed.");
            Assert(childA.MutationSaltBp == childB.MutationSaltBp, "Deterministic mutation must produce identical salt.");
            Assert(childA.Seed != dna.Seed, "Child seed should differ from parent seed for this known seed.");

            int m1 = childA.MutateBasisPoints(5000, 400);
            int m2 = childB.MutateBasisPoints(5000, 400);
            Assert(m1 == m2, "Mutated trait value must be deterministic.");
            Assert(m1 >= 4600 && m1 <= 5400, "Mutated trait must stay within requested delta bounds.");

            // Clamp edge behavior.
            int nearMax = childA.MutateBasisPoints(9900, 500);
            Assert(nearMax >= 0 && nearMax <= 10000, "Mutation must clamp to 0..10000.");
        }

        private static void TestTraitsRoundtripAndUnknownKeySkip()
        {
            var overlay = new WorldBoxTraitsOverlay();
            overlay.Set(new UnitTraitRecord
            {
                Key = new TraitKey(2u, 10u, 1),
                Skills = new SkillTraits(7000, 1200),
                Weaponry = new WeaponryTraits(6500, 5000, 7200),
                Mind = new MindTraits(5500, 6400, 4800),
                Lineage = new LineageDna(42UL, 3, 3333)
            });
            overlay.Set(new UnitTraitRecord
            {
                Key = new TraitKey(1u, 5u, 2),
                Skills = new SkillTraits(1000, 2000),
                Weaponry = new WeaponryTraits(3000, 4000, 5000),
                Mind = new MindTraits(6000, 7000, 8000),
                Lineage = new LineageDna(99UL, 0, 100)
            });

            byte[] bytes = overlay.Serialize();
            WorldBoxTraitsOverlay restored = WorldBoxTraitsOverlay.Deserialize(bytes);

            Assert(restored.RecordCount == 2, "Roundtrip record count mismatch.");
            Assert(restored.TryGet(2u, 10u, 1, out UnitTraitRecord r1), "Missing record (2,10,v1).");
            Assert(r1.Skills.LogisticsBp == 7000 && r1.Weaponry.ArmorBp == 7200, "Record values mismatch after roundtrip.");
            Assert(r1.Mind.AggressionBp == 6400 && r1.Lineage.Generation == 3 && r1.Lineage.Seed == 42UL,
                "Mind/lineage values mismatch after roundtrip.");

            // Forward-compat: unknown key should be skippable in non-strict mode.
            byte[] injected = InjectUnknownBlock(bytes);
            bool prevStrictUnknown = KeyedCodec.StrictUnknownKeys;
            bool prevStrictTag = KeyedCodec.StrictTagMismatch;
            try
            {
                KeyedCodec.StrictUnknownKeys = false;
                KeyedCodec.StrictTagMismatch = false;
                WorldBoxTraitsOverlay tolerant = WorldBoxTraitsOverlay.Deserialize(injected);
                Assert(tolerant.RecordCount == 2, "Unknown-key tolerant read must preserve known records.");

                KeyedCodec.StrictUnknownKeys = true;
                AssertThrows<InvalidDataException>(
                    () => KeyedBlockReader.ReadFrom(new TestStrictBinaryKeyedReaderAdapter(injected)),
                    "Strict unknown-key mode must reject unknown fields.");
                AssertThrows<InvalidDataException>(
                    () => WorldBoxTraitsOverlay.Deserialize(injected),
                    "Strict overlay deserialization must reject unknown root keys.");
            }
            finally
            {
                KeyedCodec.StrictUnknownKeys = prevStrictUnknown;
                KeyedCodec.StrictTagMismatch = prevStrictTag;
            }
        }

        private static byte[] InjectUnknownBlock(byte[] original)
        {
            using (var readStream = new MemoryStream(original, writable: false))
            using (var reader = new BinaryReader(readStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                IKeyedReader keyedReader = new TestBinaryKeyedReaderAdapter(reader);
                KeyedBlockReader root = KeyedBlockReader.ReadFrom(keyedReader);

                using (var outStream = new MemoryKeyedStream())
                {
                    var writer = new KeyedBlockWriter();
                    writer.WriteInt32(WorldBoxTraitsOverlay.FormatKey, root.GetInt32(WorldBoxTraitsOverlay.FormatKey, 0));
                    writer.WriteInt32("record_count", root.GetInt32("record_count", 0));
                    writer.WriteInt32("polity_count", root.GetInt32("polity_count", 0));
                    writer.WriteBlock("future_unknown", b =>
                    {
                        b.WriteInt32("x", 1);
                        b.WriteString("note", "forward-compat");
                    });

                    int polityCount = root.GetInt32("polity_count", 0);
                    for (int p = 0; p < polityCount; p++)
                    {
                        string key = "p_" + p.ToString();
                        if (root.Contains(key) && root.TryGetBlock(key, out KeyedBlockReader block))
                        {
                            writer.WriteBlock(key, inner => CopyBlock(block, inner));
                        }
                    }

                    writer.FlushTo(outStream);
                    return outStream.ToArray();
                }
            }
        }

        private static void CopyBlock(KeyedBlockReader source, KeyedBlockWriter dest)
        {
            // Minimal copy: re-emit known structure by walking expected keys in this test payload.
            // We only need this for the injected unknown-key roundtrip case.
            foreach (string key in new[] { "polity_id", "unit_count", "unit_id", "version_count", "trait_set_version", "record_count" })
            {
                if (source.Contains(key))
                {
                    KeyedTypeTag tag = source.GetTag(key);
                    if (tag == KeyedTypeTag.UInt32 && source.TryGetUInt32(key, out uint u32))
                    {
                        dest.WriteUInt32(key, u32);
                    }
                    else if (tag == KeyedTypeTag.Int32 && source.TryGetInt32(key, out int i32))
                    {
                        dest.WriteInt32(key, i32);
                    }
                }
            }

            // Nested blocks by known prefixes.
            CopyNestedByPrefix(source, dest, "u_");
            CopyNestedByPrefix(source, dest, "v_");
            CopyNestedByPrefix(source, dest, "skills");
            CopyNestedByPrefix(source, dest, "weaponry");
            CopyNestedByPrefix(source, dest, "mind");
            CopyNestedByPrefix(source, dest, "lineage");
        }

        private static void CopyNestedByPrefix(KeyedBlockReader source, KeyedBlockWriter dest, string prefix)
        {
            if (prefix == "skills" || prefix == "weaponry" || prefix == "mind" || prefix == "lineage")
            {
                if (source.Contains(prefix) && source.TryGetBlock(prefix, out KeyedBlockReader block))
                {
                    dest.WriteBlock(prefix, inner => CopyLeafBlock(block, inner, prefix));
                }
                return;
            }

            for (int i = 0; i < 32; i++)
            {
                string key = prefix + i.ToString();
                if (!source.Contains(key))
                {
                    continue;
                }

                if (source.TryGetBlock(key, out KeyedBlockReader nested))
                {
                    dest.WriteBlock(key, inner => CopyBlock(nested, inner));
                }
            }
        }

        private static void CopyLeafBlock(KeyedBlockReader source, KeyedBlockWriter dest, string name)
        {
            string[] keys;
            if (name == "skills")
            {
                keys = new[] { "logistics_bp", "build_discount_bp" };
            }
            else if (name == "weaponry")
            {
                keys = new[] { "ballistic_bp", "reload_bp", "armor_bp" };
            }
            else if (name == "mind")
            {
                keys = new[] { "doctrine_bp", "aggression_bp", "diplomatic_bias_bp" };
            }
            else
            {
                keys = new[] { "seed", "generation", "mutation_salt_bp" };
            }

            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                if (!source.Contains(key))
                {
                    continue;
                }

                KeyedTypeTag tag = source.GetTag(key);
                if (tag == KeyedTypeTag.Int32 && source.TryGetInt32(key, out int i32))
                {
                    dest.WriteInt32(key, i32);
                }
                else if (tag == KeyedTypeTag.Int64 && source.TryGetInt64(key, out long i64))
                {
                    dest.WriteInt64(key, i64);
                }
            }
        }

        private static void TestRollingBlackoutRotation()
        {
            var grid = new PowerGridState();
            grid.SetCapacityMw(100);
            grid.RegisterOrUpdateDistrict(1u, 50);
            grid.RegisterOrUpdateDistrict(2u, 50);
            grid.RegisterOrUpdateDistrict(3u, 50);
            // Demand 150, capacity 100 => deficit 50, so one 50MW district shed per rebalance.

            grid.Rebalance();
            Assert(grid.DeficitMw == 50, "Deficit should be 50 MW.");
            Assert(grid.BlackedOutDistrictCount == 1, "Exactly one district should be blacked out.");
            uint first = GetSingleBlackedOut(grid);

            grid.Rebalance();
            uint second = GetSingleBlackedOut(grid);
            grid.Rebalance();
            uint third = GetSingleBlackedOut(grid);

            Assert(first != second || second != third, "Rolling blackout should rotate across districts.");
            Assert(new HashSet<uint> { first, second, third }.Count >= 2, "Rotation must hit multiple districts.");

            // Conservation-like invariant: allocated + shed == demand.
            int shed = 0;
            foreach (KeyValuePair<uint, PowerDistrictState> pair in grid.Districts)
            {
                if (pair.Value.IsBlackedOut)
                {
                    shed += pair.Value.DemandMw;
                }
            }

            Assert(grid.TotalAllocatedMw + shed == grid.TotalDemandMw, "Power accounting must conserve demand.");
        }

        private static uint GetSingleBlackedOut(PowerGridState grid)
        {
            uint found = 0u;
            int count = 0;
            foreach (KeyValuePair<uint, PowerDistrictState> pair in grid.Districts)
            {
                if (pair.Value.IsBlackedOut)
                {
                    found = pair.Key;
                    count++;
                }
            }

            Assert(count == 1, "Expected exactly one blacked-out district.");
            return found;
        }

        private static void TestRefugeeConservation()
        {
            var tracker = new RefugeeInflowTracker();
            tracker.RegisterOrUpdateHousing(10u, 40);
            tracker.RegisterOrUpdateHousing(20u, 30);

            tracker.RecordDisplacement(100u, 50, DisplacementCause.ContestedBorderTile);
            tracker.RecordDisplacement(101u, 40, DisplacementCause.CollapsedBorderTile);
            Assert(tracker.TotalDisplaced == 90 && tracker.Pending == 90, "Displacement totals mismatch.");

            RefugeeDistributionResult result = tracker.DistributePending();
            Assert(result.DisplacedThisTick == 90, "Displaced-this-tick mismatch.");
            Assert(result.HousedThisTick == 70, "Should house up to total capacity (70).");
            Assert(result.StrandedThisTick == 20, "Remaining 20 should be stranded.");
            Assert(tracker.TotalHoused == 70 && tracker.TotalStranded == 20 && tracker.Pending == 0,
                "Post-distribution totals mismatch.");
            tracker.AssertConservation();

            // Add more housing and process a second wave.
            tracker.RegisterOrUpdateHousing(30u, 25);
            tracker.RecordDisplacement(102u, 10, DisplacementCause.ContestedBorderTile);
            RefugeeDistributionResult result2 = tracker.DistributePending();
            Assert(result2.HousedThisTick == 10 && result2.StrandedThisTick == 0, "Second wave should be fully housed.");
            tracker.AssertConservation();
        }

        private static void TestEmergencyBondConservation()
        {
            var ledger = new EmergencyBondLedger();
            EmergencyBond b1 = ledger.Issue(100000L, 500, 4); // 5% per period
            EmergencyBond b2 = ledger.Issue(50000L, 200, 2);  // 2% per period
            Assert(b1.BondId != b2.BondId, "Bond IDs must be unique.");
            Assert(ledger.IssuedPrincipalMinor == 150000L, "Issued principal mismatch.");
            Assert(ledger.OutstandingPrincipalMinor == 150000L, "Outstanding principal mismatch.");
            ledger.AssertConservation();

            DebtServiceResult first = ledger.AccrueAndService(40000L);
            Assert(first.BondsServiced == 2, "Both bonds should be serviced.");
            Assert(first.InterestAccruedMinor > 0L, "Interest should accrue.");
            Assert(first.PrincipalPaidMinor > 0L, "Principal should be paid when budget remains.");
            ledger.AssertConservation();

            DebtServiceResult second = ledger.AccrueAndService(200000L);
            Assert(second.PrincipalPaidMinor >= 0L, "Second service should run.");
            Assert(ledger.OutstandingPrincipalMinor >= 0L, "Outstanding must never go negative.");
            Assert(ledger.IssuedPrincipalMinor == ledger.OutstandingPrincipalMinor + ledger.RedeemedPrincipalMinor,
                "Bond conservation invariant violated.");
            ledger.AssertConservation();
        }

        private static void TestWarExhaustionAndDefects()
        {
            var engine = new CivicStrainEngine();
            engine.PowerGrid.SetCapacityMw(100);
            engine.PowerGrid.RegisterOrUpdateDistrict(1u, 80);
            engine.PowerGrid.RegisterOrUpdateDistrict(2u, 60);
            engine.PowerGrid.Rebalance();
            int blackoutStrain = engine.ComputeBlackoutStrainBp();
            Assert(blackoutStrain > 0 && blackoutStrain <= 10000, "Blackout strain should be bounded bp.");

            int ex1 = engine.WarExhaustion.ApplyStrain(7000, blackoutStrain, 6000);
            Assert(ex1 > 0 && ex1 <= 10000, "War exhaustion must rise within bounds.");
            int ex2 = engine.WarExhaustion.ApplyStrain(9000, 9000, 9000);
            Assert(ex2 >= ex1, "Higher strain should not reduce exhaustion.");
            int ex3 = engine.WarExhaustion.ApplyRecovery(5000);
            Assert(ex3 <= ex2, "Recovery should not increase exhaustion.");
            Assert(ex3 >= 0 && ex3 <= 10000, "Exhaustion must remain bounded.");

            engine.Refugees.RegisterOrUpdateHousing(1u, 10);
            engine.Refugees.RecordDisplacement(500u, 5, DisplacementCause.ContestedBorderTile);
            engine.Refugees.DistributePending();
            engine.Bonds.Issue(1000L, 100, 2);
            engine.Bonds.AccrueAndService(100L);
            engine.AssertConservation();

            // Defect injection / invalid inputs.
            AssertThrows<ArgumentOutOfRangeException>(() => new PowerDistrictState(0u, 10), "Zero district id must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.PowerGrid.SetCapacityMw(-1), "Negative capacity must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.Bonds.Issue(-1L, 100, 2), "Negative bond principal must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.Refugees.RecordDisplacement(1u, -1, DisplacementCause.CollapsedBorderTile),
                "Negative refugee population must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => new WarExhaustionState(-1), "Negative initial exhaustion must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.WarExhaustion.ApplyStrain(10001, 0, 0), "Out-of-range strain must throw.");

            // Defect injection: reducing housing capacity below occupancy.
            var tracker = new RefugeeInflowTracker();
            tracker.RegisterOrUpdateHousing(1u, 5);
            tracker.RecordDisplacement(9u, 5, DisplacementCause.CollapsedBorderTile);
            tracker.DistributePending();
            AssertThrows<InvalidOperationException>(() => tracker.RegisterOrUpdateHousing(1u, 1),
                "Cannot shrink occupied housing below occupancy.");
        }

        private static KeyedBlockReader GetBlockForTest(KeyedBlockReader reader, string key)
        {
            KeyedBlockReader block;
            if (!reader.TryGetBlock(key, out block))
            {
                throw new InvalidOperationException("Missing nested block: " + key);
            }

            return block;
        }

        private static void TestTraitsCountMetadataValidation()
        {
            byte[] valid = new WorldBoxTraitsOverlay().Serialize();
            foreach (bool strict in new[] { false, true })
            {
                bool prevStrict = KeyedCodec.StrictUnknownKeys;
                bool prevTag = KeyedCodec.StrictTagMismatch;
                try
                {
                    KeyedCodec.StrictUnknownKeys = strict;
                    KeyedCodec.StrictTagMismatch = false;

                    AssertThrows<InvalidDataException>(
                        () => WorldBoxTraitsOverlay.Deserialize(RewriteInt32(valid, "polity_count", -1)),
                        "Negative polity_count must be rejected before iteration (strict=" + strict + ").");
                    AssertThrows<InvalidDataException>(
                        () => WorldBoxTraitsOverlay.Deserialize(RewriteInt32(valid, "polity_count", Wsii.Civis.Core.CivisConstants.MaxFieldsPerBlock + 1)),
                        "Oversized polity_count must be rejected (strict=" + strict + ").");
                }
                finally
                {
                    KeyedCodec.StrictUnknownKeys = prevStrict;
                    KeyedCodec.StrictTagMismatch = prevTag;
                }
            }

            // Nested counts: build a real one-record overlay, then corrupt unit_count/version_count.
            var overlay = new WorldBoxTraitsOverlay();
            overlay.Set(new UnitTraitRecord
            {
                Key = new TraitKey(1u, 2u, 1),
                Skills = new SkillTraits(100, 200),
                Weaponry = new WeaponryTraits(300, 400, 500),
                Mind = new MindTraits(600, 700, 800),
                Lineage = new LineageDna(1UL, 0, 0)
            });
            byte[] one = overlay.Serialize();

            foreach (bool strict in new[] { false, true })
            {
                bool prevStrict = KeyedCodec.StrictUnknownKeys;
                bool prevTag = KeyedCodec.StrictTagMismatch;
                try
                {
                    KeyedCodec.StrictUnknownKeys = strict;
                    KeyedCodec.StrictTagMismatch = false;
                    AssertThrows<InvalidDataException>(
                        () => WorldBoxTraitsOverlay.Deserialize(RewriteNestedInt32(one, "unit_count", -5)),
                        "Negative unit_count must be rejected (strict=" + strict + ").");
                    AssertThrows<InvalidDataException>(
                        () => WorldBoxTraitsOverlay.Deserialize(RewriteNestedInt32(one, "version_count", int.MaxValue)),
                        "Oversized version_count must be rejected (strict=" + strict + ").");
                }
                finally
                {
                    KeyedCodec.StrictUnknownKeys = prevStrict;
                    KeyedCodec.StrictTagMismatch = prevTag;
                }
            }
        }

        private static byte[] RewriteInt32(byte[] original, string key, int value)
        {
            using (var readStream = new MemoryStream(original, writable: false))
            using (var reader = new BinaryReader(readStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                KeyedBlockReader root = KeyedBlockReader.ReadFrom(new TestBinaryKeyedReaderAdapter(reader));
                using (var outStream = new MemoryKeyedStream())
                {
                    var writer = new KeyedBlockWriter();
                    writer.WriteInt32(WorldBoxTraitsOverlay.FormatKey, root.GetInt32(WorldBoxTraitsOverlay.FormatKey, 1));
                    writer.WriteInt32("record_count", root.GetInt32("record_count", 0));
                    writer.WriteInt32(key, value);
                    writer.FlushTo(outStream);
                    return outStream.ToArray();
                }
            }
        }

        private static byte[] RewriteNestedInt32(byte[] original, string key, int value)
        {
            using (var readStream = new MemoryStream(original, writable: false))
            using (var reader = new BinaryReader(readStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                KeyedBlockReader root = KeyedBlockReader.ReadFrom(new TestBinaryKeyedReaderAdapter(reader));
                using (var outStream = new MemoryKeyedStream())
                {
                    var writer = new KeyedBlockWriter();
                    writer.WriteInt32(WorldBoxTraitsOverlay.FormatKey, root.GetInt32(WorldBoxTraitsOverlay.FormatKey, 1));
                    writer.WriteInt32("record_count", root.GetInt32("record_count", 0));
                    writer.WriteInt32("polity_count", root.GetInt32("polity_count", 0));
                    writer.WriteBlock("p_0", p =>
                    {
                        KeyedBlockReader pBlock = GetBlockForTest(root, "p_0");
                        p.WriteUInt32("polity_id", pBlock.GetUInt32("polity_id", 0u));
                        p.WriteInt32("unit_count", key == "unit_count" ? value : pBlock.GetInt32("unit_count", 0));
                        p.WriteBlock("u_0", u =>
                        {
                            KeyedBlockReader uBlock = GetBlockForTest(pBlock, "u_0");
                            u.WriteUInt32("unit_id", uBlock.GetUInt32("unit_id", 0u));
                            u.WriteInt32("version_count", key == "version_count" ? value : uBlock.GetInt32("version_count", 0));
                            u.WriteBlock("v_0", v =>
                            {
                                KeyedBlockReader vBlock = GetBlockForTest(uBlock, "v_0");
                                v.WriteInt32("trait_set_version", key == "trait_set_version"
                                    ? value : vBlock.GetInt32("trait_set_version", 1));
                                v.WriteBlock("skills", b =>
                                {
                                    KeyedBlockReader s = GetBlockForTest(vBlock, "skills");
                                    b.WriteInt32("logistics_bp", s.GetInt32("logistics_bp", 0));
                                    b.WriteInt32("build_discount_bp", s.GetInt32("build_discount_bp", 0));
                                });
                                v.WriteBlock("weaponry", b =>
                                {
                                    KeyedBlockReader w = GetBlockForTest(vBlock, "weaponry");
                                    b.WriteInt32("ballistic_bp", w.GetInt32("ballistic_bp", 0));
                                    b.WriteInt32("reload_bp", w.GetInt32("reload_bp", 0));
                                    b.WriteInt32("armor_bp", w.GetInt32("armor_bp", 0));
                                });
                                v.WriteBlock("mind", b =>
                                {
                                    KeyedBlockReader m = GetBlockForTest(vBlock, "mind");
                                    b.WriteInt32("doctrine_bp", m.GetInt32("doctrine_bp", 0));
                                    b.WriteInt32("aggression_bp", m.GetInt32("aggression_bp", 0));
                                    b.WriteInt32("diplomatic_bias_bp", m.GetInt32("diplomatic_bias_bp", 0));
                                });
                                v.WriteBlock("lineage", b =>
                                {
                                    KeyedBlockReader l = GetBlockForTest(vBlock, "lineage");
                                    b.WriteInt64("seed", l.GetInt64("seed", 0L));
                                    b.WriteInt32("generation", l.GetInt32("generation", 0));
                                    b.WriteInt32("mutation_salt_bp", l.GetInt32("mutation_salt_bp", 0));
                                });
                            });
                        });
                    });
                    writer.FlushTo(outStream);
                    return outStream.ToArray();
                }
            }
        }

        private static void TestTraitsMutationClamp64Bit()
        {
            // Seed that yields a large positive delta; base near 10000 must not wrap negative.
            var dna = new LineageDna(0x9E3779B97F4A7C15UL, 0, 10000);
            for (int i = 0; i < 4096; i++)
            {
                int mutated = dna.MutateBasisPoints(10000, 20000);
                Assert(mutated >= 0 && mutated <= 10000, "Mutation must clamp in 64-bit without wrap.");
            }

            var dna2 = new LineageDna(12345UL, 0, 10000);
            for (int i = 0; i < 4096; i++)
            {
                int mutated = dna2.MutateBasisPoints(0, 20000);
                Assert(mutated >= 0 && mutated <= 10000, "Mutation must clamp low side without wrap.");
            }
        }

        private static void TestTraitsMissingRecordCountAndVersion()
        {
            // Missing record_count must not bypass count validation: a valid roundtrip still works.
            var overlay = new WorldBoxTraitsOverlay();
            overlay.Set(new UnitTraitRecord
            {
                Key = new TraitKey(1u, 2u, 1),
                Skills = new SkillTraits(10, 20),
                Weaponry = new WeaponryTraits(30, 40, 50),
                Mind = new MindTraits(60, 70, 80),
                Lineage = new LineageDna(7UL, 0, 0)
            });
            byte[] noCount = DropRootKey(overlay.Serialize(), "record_count");
            WorldBoxTraitsOverlay restored = WorldBoxTraitsOverlay.Deserialize(noCount);
            Assert(restored.RecordCount == 1, "Missing record_count must allow valid overlay to load.");

            // Missing trait_set_version must throw InvalidDataException, not ArgumentOutOfRangeException.
            byte[] noVersion = RewriteNestedInt32(overlay.Serialize(), "trait_set_version", 0);
            AssertThrows<InvalidDataException>(
                () => WorldBoxTraitsOverlay.Deserialize(noVersion),
                "Missing trait_set_version must throw InvalidDataException.");
        }

        private static byte[] DropRootKey(byte[] original, string key)
        {
            using (var readStream = new MemoryStream(original, writable: false))
            using (var reader = new BinaryReader(readStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                KeyedBlockReader root = KeyedBlockReader.ReadFrom(new TestBinaryKeyedReaderAdapter(reader));
                using (var outStream = new MemoryKeyedStream())
                {
                    var writer = new KeyedBlockWriter();
                    writer.WriteInt32(WorldBoxTraitsOverlay.FormatKey, root.GetInt32(WorldBoxTraitsOverlay.FormatKey, 1));
                    // Intentionally omit record_count.
                    writer.WriteInt32("polity_count", root.GetInt32("polity_count", 0));
                    for (int p = 0; p < root.GetInt32("polity_count", 0); p++)
                    {
                        string k = "p_" + p;
                        if (root.Contains(k))
                        {
                            writer.WriteBlock(k, inner => CopyBlock(GetBlockForTest(root, k), inner));
                        }
                    }
                    writer.FlushTo(outStream);
                    return outStream.ToArray();
                }
            }
        }

        private static void TestApplyStrainValidationAtomic()
        {
            var state = new WarExhaustionState(2000);
            state.ApplyStrain(5000, 4000, 3000);
            int ex = state.ExhaustionBp;
            int cas = state.CasualtyStrainBp;
            int black = state.BlackoutStrainBp;
            int tax = state.TaxStrainBp;

            AssertThrows<ArgumentOutOfRangeException>(
                () => state.ApplyStrain(10001, 0, 0),
                "Out-of-range casualty strain must throw.");
            Assert(state.ExhaustionBp == ex && state.CasualtyStrainBp == cas
                   && state.BlackoutStrainBp == black && state.TaxStrainBp == tax,
                "Failed ApplyStrain must leave all prior state unchanged.");

            AssertThrows<ArgumentOutOfRangeException>(
                () => state.ApplyStrain(0, -1, 0),
                "Negative blackout strain must throw.");
            Assert(state.ExhaustionBp == ex && state.CasualtyStrainBp == cas
                   && state.BlackoutStrainBp == black && state.TaxStrainBp == tax,
                "Second failed ApplyStrain must leave all prior state unchanged.");
        }

        private static void TestGridIntMaxDemandNoOverflow()
        {
            var grid = new PowerGridState();
            grid.SetCapacityMw(0);
            grid.RegisterOrUpdateDistrict(1u, int.MaxValue);
            grid.Rebalance();

            Assert(grid.TotalDemandMw == (long)int.MaxValue, "A single int.MaxValue district demand must remain valid.");
            Assert(grid.TotalAllocatedMw >= 0L, "Allocated must not overflow negative.");
            Assert(grid.BlackedOutDistrictCount == 1, "Single district must be shed.");

            var engine = new CivicStrainEngine();
            engine.PowerGrid.SetCapacityMw(0);
            engine.PowerGrid.RegisterOrUpdateDistrict(1u, int.MaxValue);
            engine.PowerGrid.Rebalance();
            int bp = engine.ComputeBlackoutStrainBp();
            Assert(bp >= 0 && bp <= 10000, "Blackout strain must stay bounded for int.MaxValue demand.");
        }

        private static void TestHousingCapacityBeyondInt()
        {
            var tracker = new RefugeeInflowTracker();
            tracker.RegisterOrUpdateHousing(1u, int.MaxValue);
            tracker.RegisterOrUpdateHousing(2u, int.MaxValue);
            Assert(tracker.TotalHousingCapacity == (long)int.MaxValue * 2L,
                "Total housing capacity must use long and not overflow.");
        }

        private static void TestInterestNoIntermediateOverflow()
        {
            // principal * rate must not overflow the intermediate (long.MaxValue * 10000).
            // With budget=1, interest paid is capped at 1 and principal stays untouched.
            var ledger = new EmergencyBondLedger();
            EmergencyBond bond = ledger.Issue(long.MaxValue - 1L, 10000, 4);
            DebtServiceResult result = ledger.AccrueAndService(1L);
            Assert(result.InterestPaidMinor == 1L, "Budget=1 must pay interest=1.");
            Assert(result.PrincipalPaidMinor == 0L, "Budget=1 must pay principal=0.");
            Assert(bond.OutstandingPrincipalMinor == long.MaxValue - 1L,
                "Large principal must remain intact when only interest is paid.");
            Assert(result.InterestAccruedMinor == long.MaxValue - 1L,
                "Interest accrual on large principal must not overflow or truncate incorrectly.");
        }

        private static void TestIssueOverflowLeavesStateUnchanged()
        {
            var ledger = new EmergencyBondLedger();
            ledger.Issue(long.MaxValue - 10L, 100, 2);
            long issued = ledger.IssuedPrincipalMinor;
            long outstanding = ledger.OutstandingPrincipalMinor;
            int count = ledger.ActiveBondCount;

            AssertThrows<OverflowException>(
                () => ledger.Issue(100L, 100, 2),
                "Issuing beyond long range must throw OverflowException.");
            Assert(ledger.IssuedPrincipalMinor == issued && ledger.OutstandingPrincipalMinor == outstanding
                   && ledger.ActiveBondCount == count,
                "Failed Issue must leave ledger state unchanged.");
            ledger.AssertConservation();
        }

        private static void TestAccrueOverflowLeavesStateUnchanged()
        {
            var ledger = new EmergencyBondLedger();
            ledger.Issue(1000L, 100, 2);
            ledger.AccrueAndService(10L);

            // Set InterestAccruedMinor near long.MaxValue via reflection, then cause overflow.
            FieldInfo field = typeof(EmergencyBondLedger).GetField("<InterestAccruedMinor>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(field != null, "InterestAccruedMinor backing field must exist.");
            long beforeAccrued = (long)field.GetValue(ledger);
            long beforeIssued = ledger.IssuedPrincipalMinor;
            long beforeOutstanding = ledger.OutstandingPrincipalMinor;
            long beforePaid = ledger.InterestPaidMinor;
            field.SetValue(ledger, long.MaxValue - 1L);

            bool threw = false;
            try { ledger.AccrueAndService(0L); }
            catch (OverflowException) { threw = true; }
            Assert(threw, "AccrueAndService overflow must throw.");
            Assert(ledger.OutstandingPrincipalMinor == beforeOutstanding
                   && ledger.IssuedPrincipalMinor == beforeIssued
                   && ledger.InterestPaidMinor == beforePaid,
                "Failed AccrueAndService must leave aggregate ledger totals unchanged.");
            field.SetValue(ledger, beforeAccrued);
            ledger.AssertConservation();
        }

        private static void TestDisplacementOverflowLeavesStateUnchanged()
        {
            var tracker = new RefugeeInflowTracker();
            tracker.RecordDisplacement(1u, int.MaxValue - 10, DisplacementCause.ContestedBorderTile);
            int displaced = tracker.TotalDisplaced;
            int pending = tracker.Pending;
            int records = tracker.Records.Count;

            AssertThrows<OverflowException>(
                () => tracker.RecordDisplacement(2u, 100, DisplacementCause.CollapsedBorderTile),
                "Displacement beyond int range must throw.");
            Assert(tracker.TotalDisplaced == displaced && tracker.Pending == pending
                   && tracker.Records.Count == records,
                "Failed RecordDisplacement must leave totals and records unchanged.");
            tracker.AssertConservation();
        }

        private static void TestRotationOrderPreserved()
        {
            // Insertion: the previously-next district must stay next by identity.
            var grid = new PowerGridState();
            grid.SetCapacityMw(100);
            grid.RegisterOrUpdateDistrict(10u, 50);
            grid.RegisterOrUpdateDistrict(20u, 50);
            grid.RegisterOrUpdateDistrict(30u, 50);
            grid.Rebalance();
            Assert(GetNextDistrictByCursor(grid) == 20u, "Next district after rebalance must be 20.");

            // District 40 sorts after 30 but has zero demand; 20 must remain the next district.
            grid.RegisterOrUpdateDistrict(40u, 0);
            Assert(GetNextDistrictByCursor(grid) == 20u,
                "Inserting district 40 must keep 20 as the next district, not skip to 30.");

            // Removal: removing the next district must advance to its successor by identity.
            var g2 = new PowerGridState();
            g2.SetCapacityMw(100);
            g2.RegisterOrUpdateDistrict(1u, 50);
            g2.RegisterOrUpdateDistrict(2u, 50);
            g2.RegisterOrUpdateDistrict(3u, 50);
            g2.Rebalance();
            Assert(GetNextDistrictByCursor(g2) == 2u, "Next district after rebalance must be 2.");
            Assert(g2.RemoveDistrict(2u), "Removing next district should succeed.");
            Assert(GetNextDistrictByCursor(g2) == 3u, "Removing district 2 must make 3 the next district.");
        }

        private static uint GetNextDistrictByCursor(PowerGridState grid)
        {
            // Districts is a sorted read-only view; the rotation order follows district ID order.
            uint[] ids = grid.Districts.Keys.ToArray();
            Assert(grid.RotationCursor >= 0 && grid.RotationCursor < ids.Length,
                "Rotation cursor must index a registered district.");
            return ids[grid.RotationCursor];
        }

        private static void TestFutureIssuedTickLeaseNotActive()
        {
            var authority = new DirectControlAuthority();
            authority.RegisterTarget(71u, ControlTargetKind.Turret, 9u, ControlTier.AiDoctrine);
            authority.AcquireLease(71u, ControlTier.TurretOverride, 100L, 10, WeaponsControlOrder.WeaponsFree);

            // A lease issued in the future must not be active before its issue tick.
            Assert(!authority.TryGetLease(71u, 99L, out DirectControlLease before),
                "Future-issued lease must not be returned before its issue tick.");
            Assert(before == null, "No lease should be returned before the issue tick.");
            Assert(!authority.IsDirectControlled(71u, 99L), "Target must not be direct-controlled before issue tick.");
            Assert(authority.GetEffectiveTier(71u, 99L) == ControlTier.AiDoctrine,
                "Baseline must apply before the issue tick.");

            // The pre-issue query must not discard the lease: it activates at IssuedTick.
            Assert(authority.TryGetLease(71u, 100L, out DirectControlLease atIssue),
                "Lease must become active at its issue tick.");
            Assert(atIssue != null && atIssue.IssuedTick == 100L, "Active lease must be the issued one.");
            Assert(authority.IsDirectControlled(71u, 105L), "Lease must remain active within its window.");
            Assert(!authority.IsDirectControlled(71u, 110L), "Lease must expire at the timeout boundary.");
        }

        private static void TestHugeBlackoutRatioNoOverflow()
        {
            var engine = new CivicStrainEngine();
            FieldInfo demandField = typeof(PowerGridState).GetField("<TotalDemandMw>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo allocatedField = typeof(PowerGridState).GetField("<TotalAllocatedMw>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(demandField != null && allocatedField != null,
                "PowerGridState total backing fields must exist for the overflow regression setup.");

            long hugeDemand = long.MaxValue - 100L;
            demandField.SetValue(engine.PowerGrid, hugeDemand);
            allocatedField.SetValue(engine.PowerGrid, 0L);

            int bp = engine.ComputeBlackoutStrainBp();
            Assert(bp == 10000,
                "Fully unserved huge demand must cap at 10000 bp, not overflow to a negative value.");
        }

        private static void TestReadOnlyViewsCannotMutate()
        {
            var grid = new PowerGridState();
            grid.RegisterOrUpdateDistrict(1u, 10);
            IDictionary<uint, PowerDistrictState> dict = (IDictionary<uint, PowerDistrictState>)grid.Districts;
            AssertThrows<NotSupportedException>(
                () => dict.Remove(1u),
                "Districts must not be mutable via IDictionary cast.");
            Assert(grid.Districts.Count == 1, "District collection must remain intact.");

            var tracker = new RefugeeInflowTracker();
            tracker.RecordDisplacement(1u, 5, DisplacementCause.ContestedBorderTile);
            IList<RefugeeDisplacementRecord> list = (IList<RefugeeDisplacementRecord>)tracker.Records;
            AssertThrows<NotSupportedException>(
                () => list.Clear(),
                "Records must not be mutable via IList cast.");
            Assert(tracker.Records.Count == 1, "Record collection must remain intact.");
        }

        private static void TestBaselineTierKindValidation()
        {
            var authority = new DirectControlAuthority();
            AssertThrows<ArgumentException>(
                () => authority.RegisterTarget(1u, ControlTargetKind.Unit, 5u, ControlTier.TurretOverride),
                "RegisterTarget must reject TurretOverride baseline on a unit.");
            Assert(authority.RegisteredTargetCount == 0, "Invalid registration must not mutate state.");

            authority.RegisterTarget(2u, ControlTargetKind.Unit, 5u, ControlTier.PlayerRts);
            AssertThrows<ArgumentException>(
                () => authority.SetBaselineTier(2u, ControlTier.TurretOverride),
                "SetBaselineTier must reject TurretOverride on a unit.");
            Assert(authority.GetBaselineTier(2u) == ControlTier.PlayerRts,
                "Failed SetBaselineTier must leave tier unchanged.");

            authority.RegisterTarget(3u, ControlTargetKind.Turret, 5u, ControlTier.TurretOverride);
            Assert(authority.GetBaselineTier(3u) == ControlTier.TurretOverride,
                "Turret may have TurretOverride baseline.");
        }

        private static void TestKindChangeReconcilesLease()
        {
            var authority = new DirectControlAuthority();
            authority.RegisterTarget(1u, ControlTargetKind.Turret, 5u, ControlTier.AiDoctrine);
            authority.AcquireLease(1u, ControlTier.TurretOverride, 0L, 0);

            AssertThrows<ArgumentException>(
                () => authority.RegisterTarget(1u, ControlTargetKind.Unit, 5u, ControlTier.PlayerRts),
                "Incompatible kind change with active TurretOverride lease must be rejected.");

            Assert(authority.GetEffectiveTier(1u, 0L) == ControlTier.TurretOverride,
                "Rejected kind change must preserve active lease.");

            // Compatible re-registration keeps the lease.
            authority.RegisterTarget(1u, ControlTargetKind.Turret, 6u, ControlTier.AiDoctrine);
            Assert(authority.GetEffectiveTier(1u, 0L) == ControlTier.TurretOverride,
                "Compatible re-registration must preserve active lease.");
            Assert(authority.GetFormationId(1u) == 6u, "Compatible re-registration must update formation.");
        }

        // CoreAdapter.BinaryKeyedReaderAdapter is internal; the test assembly needs its own
        // minimal BinaryReader-backed IKeyedReader to re-read the serialized overlay block.
        private sealed class TestBinaryKeyedReaderAdapter : IKeyedReader
        {
            private readonly BinaryReader _reader;

            public TestBinaryKeyedReaderAdapter(BinaryReader reader)
            {
                _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            }

            public void Read(out bool value) { value = _reader.ReadBoolean(); }
            public void Read(out byte value) { value = _reader.ReadByte(); }
            public void Read(out int value) { value = _reader.ReadInt32(); }
            public void Read(out uint value) { value = _reader.ReadUInt32(); }
            public void Read(out long value) { value = _reader.ReadInt64(); }
            public void Read(out float value) { value = _reader.ReadSingle(); }
            public void Read(out string value) { value = _reader.ReadString(); }
        }

        private sealed class TestStrictBinaryKeyedReaderAdapter : IKeyedReader
        {
            private static readonly HashSet<string> KnownKeys = new HashSet<string>(StringComparer.Ordinal)
            {
                WorldBoxTraitsOverlay.FormatKey,
                "record_count", "polity_count", "polity_id", "unit_count", "unit_id", "version_count",
                "trait_set_version", "skills", "weaponry", "mind", "lineage",
                "logistics_bp", "build_discount_bp", "ballistic_bp", "reload_bp", "armor_bp",
                "doctrine_bp", "aggression_bp", "diplomatic_bias_bp",
                "seed", "generation", "mutation_salt_bp"
            };

            private readonly BinaryReader _reader;

            public TestStrictBinaryKeyedReaderAdapter(byte[] payload)
            {
                _reader = new BinaryReader(new MemoryStream(payload, writable: false), System.Text.Encoding.UTF8);
            }

            public void Read(out bool value) { value = _reader.ReadBoolean(); }
            public void Read(out byte value) { value = _reader.ReadByte(); }
            public void Read(out int value) { value = _reader.ReadInt32(); }
            public void Read(out uint value) { value = _reader.ReadUInt32(); }
            public void Read(out long value) { value = _reader.ReadInt64(); }
            public void Read(out float value) { value = _reader.ReadSingle(); }

            public void Read(out string value)
            {
                value = _reader.ReadString();
                if (KnownKeys.Contains(value)
                    || IsIndexedKey(value, "p_")
                    || IsIndexedKey(value, "u_")
                    || IsIndexedKey(value, "v_"))
                {
                    return;
                }

                throw new InvalidDataException("Strict reader rejected unknown keyed field '" + value + "'.");
            }

            private static bool IsIndexedKey(string value, string prefix)
            {
                if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length == prefix.Length)
                {
                    return false;
                }

                for (int i = prefix.Length; i < value.Length; i++)
                {
                    if (value[i] < '0' || value[i] > '9')
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}
