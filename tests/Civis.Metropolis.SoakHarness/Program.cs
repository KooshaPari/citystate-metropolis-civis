using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;

namespace Civis.Metropolis.SoakHarness
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            string repoRoot = FindRepoRoot();
            Console.WriteLine("Civis.Metropolis.SoakHarness (net8.0) — RepoRoot: " + repoRoot);

            Run("Boundary_CoreAdapterZeroUnityOrGameReferences", TestZeroUnityReferences);
            Run("ScenarioA_1000DayPeaceCoexistence_ZeroWarsZeroMaxFieldsZeroDrift", () => ScenarioA_PeaceCoexistence.Run(repoRoot));
            Run("ScenarioB_365DayCombinedArmsEscalation_FullStack", () => ScenarioB_CombinedArmsEscalation.Run(repoRoot));
            Run("ScenarioC_DifficultyTierPolicyCalibration_MonotonicZeroCheat", () => ScenarioC_DifficultyCalibration.Run(repoRoot));
            Run("ScenarioD_500DayControlAndStrainLongRun_ZeroExceptionsZeroDrift", () => ScenarioD_ControlAndStrainLongRun.Run(repoRoot));

            Console.WriteLine();
            Console.WriteLine($"SOAK SUMMARY: passed={_passed}, failed={_failed}, total={_passed + _failed}");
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

        internal static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        /// <summary>
        /// P2-14 gate: assert the serialized world root and every named root collection stays
        /// below Wsii.Civis.Core.CivisConstants.MaxFieldsPerBlock (4096) at this soak day.
        /// </summary>
        internal static void AssertRootFieldCounts(byte[] payload, int day)
        {
            Dictionary<string, int> fieldCounts = CivisMetropolisSaveCodec.ReadWorldFieldCounts(payload);
            string[] requiredRootCounts =
            {
                "__root__", "polity_count", "site_count", "unit_count",
                "convoy_count", "posting_count", "inventory"
            };

            foreach (string countKey in requiredRootCounts)
            {
                Assert(fieldCounts.TryGetValue(countKey, out int fieldCount),
                    $"Missing root field count '{countKey}' at day {day}.");
                Assert(fieldCount < 4096,
                    $"Root field count '{countKey}' reached {fieldCount} (>= 4096) at day {day}.");
            }

            foreach (KeyValuePair<string, int> kv in fieldCounts)
            {
                Assert(kv.Value < 4096,
                    $"Root field count '{kv.Key}' reached {kv.Value} (>= 4096) at day {day}.");
            }
        }

        private static void TestZeroUnityReferences()
        {
            Assembly asm = typeof(LivingWorldController).Assembly;
            AssemblyName[] refs = asm.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                string name = refs[i].Name ?? string.Empty;
                Assert(!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Unity assemblies: " + name);
                Assert(!name.StartsWith("Game", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Game assemblies: " + name);
                Assert(!name.StartsWith("Colossal", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Colossal assemblies: " + name);
                Assert(!name.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference BepInEx assemblies: " + name);
                Assert(!string.Equals(name, "0Harmony", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference 0Harmony.");
            }
        }

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "data", "packs", "modern-default", "pack.json")))
                {
                    return dir;
                }

                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent != null ? parent.FullName : null;
            }

            string cwd = Directory.GetCurrentDirectory();
            if (File.Exists(Path.Combine(cwd, "data", "packs", "modern-default", "pack.json")))
            {
                return cwd;
            }

            throw new DirectoryNotFoundException("Could not locate repository root containing data/packs/modern-default/pack.json.");
        }
    }
}
