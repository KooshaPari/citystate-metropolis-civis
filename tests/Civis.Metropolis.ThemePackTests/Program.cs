using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Civis.Metropolis.CoreAdapter;

namespace Civis.Metropolis.ThemePackTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        public static int Main()
        {
            string repoRoot = FindRepoRoot();
            string basePackPath = Path.Combine(repoRoot, "data", "packs", "modern-default", "pack.json");
            string coldWarPackPath = Path.Combine(repoRoot, "data", "packs", "cold-war-1985", "pack.json");

            Run("BaseModernPackLoadsCleanly", () => TestBaseModernPackLoadsCleanly(repoRoot));
            Run("ColdWar1985OverrideMergesCleanly", () => TestColdWar1985OverrideMergesCleanly(repoRoot, coldWarPackPath));
            Run("ColdWar1985DisablesModernUavsAndAdds1985Air", () => TestColdWar1985DisablesModernUavsAndAdds1985Air(basePackPath, coldWarPackPath));
            Run("ColdWar1985ReplacesAndAppendsUnitsAndPolities", () => TestColdWar1985ReplacesAndAppendsUnitsAndPolities(basePackPath, coldWarPackPath));
            Run("ColdWar1985PreservesAllCombinedArmsCategories", () => TestColdWar1985PreservesAllCombinedArmsCategories(basePackPath, coldWarPackPath));
            Run("DefectUnknownDisabledUnitIdFailsClosed", () => TestDefectUnknownDisabledUnitIdFailsClosed(basePackPath));
            Run("DefectUnsupportedOverrideSchemaVersionFailsClosed", () => TestDefectUnsupportedOverrideSchemaVersionFailsClosed(basePackPath));
            Run("DefectDuplicateOverrideUnitIdFailsClosed", () => TestDefectDuplicateOverrideUnitIdFailsClosed(basePackPath));
            Run("DefectInvalidPolityColorHexFailsClosed", () => TestDefectInvalidPolityColorHexFailsClosed(basePackPath));
            Run("DefectMalformedOverrideJsonFailsClosed", () => TestDefectMalformedOverrideJsonFailsClosed(basePackPath));
            Run("DefectMissingExplicitOverrideFileFailsClosed", () => TestDefectMissingExplicitOverrideFileFailsClosed(repoRoot));

            Console.WriteLine("ThemePackTests summary: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void TestBaseModernPackLoadsCleanly(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            AssertEqual("modern-default", pack.PackId, "Base packId");
            AssertTrue(!pack.OverrideApplied, "Base pack should not have OverrideApplied");
            AssertEqual(string.Empty, pack.OverridePackId, "Base overridePackId should be empty");
            AssertEqual(13, pack.Units.Count, "Base unit count");
            AssertEqual(4, pack.PolityArchetypes.Count, "Base polity count");
        }

        private static void TestColdWar1985OverrideMergesCleanly(string repoRoot, string coldWarPackPath)
        {
            ModernDataPack merged = ModernPackLoader.LoadFromModRoot(repoRoot, coldWarPackPath);
            AssertEqual("modern-default", merged.PackId, "Merged base packId");
            AssertTrue(merged.OverrideApplied, "OverrideApplied must be true");
            AssertEqual("cold-war-1985", merged.OverridePackId, "OverridePackId");
            AssertEqual("Civis Cold War 1985 Combined Arms", merged.DisplayName, "Overridden displayName");
            AssertEqual(1, merged.SchemaVersion, "SchemaVersion");
            AssertTrue(merged.WorkshopSafe, "WorkshopSafe preserved");
        }

        private static void TestColdWar1985DisablesModernUavsAndAdds1985Air(string basePackPath, string coldWarPackPath)
        {
            ModernDataPack merged = ModernPackLoader.LoadFromFile(basePackPath, coldWarPackPath);
            AssertTrue(!merged.Units.Any(u => u.Id == "uav.kestrel_isr"), "uav.kestrel_isr must be disabled");
            AssertTrue(!merged.Units.Any(u => u.Id == "uav.talon_ucav"), "uav.talon_ucav must be disabled");

            UnitArchetypeDefinition recon = merged.Units.SingleOrDefault(u => u.Id == "air.falcon_85_recon");
            AssertTrue(recon != null, "air.falcon_85_recon must be added");
            AssertEqual("cold_war_1985", recon.EraTag, "recon eraTag");
            AssertEqual("air", recon.Domain, "recon domain");

            UnitArchetypeDefinition strike = merged.Units.SingleOrDefault(u => u.Id == "air.sabre_85_strike");
            AssertTrue(strike != null, "air.sabre_85_strike must be added");
            AssertEqual(810, strike.Firepower, "strike firepower");
        }

        private static void TestColdWar1985ReplacesAndAppendsUnitsAndPolities(string basePackPath, string coldWarPackPath)
        {
            ModernDataPack merged = ModernPackLoader.LoadFromFile(basePackPath, coldWarPackPath);

            // Base 13 - 2 disabled + 3 new = 14 (3 replaced in-place)
            AssertEqual(14, merged.Units.Count, "Merged unit count");

            UnitArchetypeDefinition mbt = merged.Units.Single(u => u.Id == "mbt.vanguard_mk4");
            AssertEqual("Centurion-85 Main Battle Tank", mbt.Name, "Overridden MBT name");
            AssertEqual("cold_war_1985", mbt.EraTag, "Overridden MBT eraTag");
            AssertEqual(900, mbt.MaxHealth, "Overridden MBT maxHealth");

            UnitArchetypeDefinition rocket = merged.Units.Single(u => u.Id == "arty.tempest_85_rocket");
            AssertEqual("artillery", rocket.Category, "Appended rocket artillery category");

            // Base 4 + 1 new = 5 (2 replaced in-place)
            AssertEqual(5, merged.PolityArchetypes.Count, "Merged polity count");

            PolityArchetypeDefinition civic = merged.PolityArchetypes.Single(p => p.Id == "polity.civic_league");
            AssertEqual("Western Civic Accord", civic.Name, "Overridden polity name");
            AssertEqual("defensive", civic.DefaultPosture, "Overridden polity posture");
            AssertEqual("#1E4E8C", civic.ColorHex, "Overridden polity color");

            PolityArchetypeDefinition nonaligned = merged.PolityArchetypes.Single(p => p.Id == "polity.nonaligned_pact");
            AssertEqual("Non-Aligned Transit Pact", nonaligned.Name, "Appended polity name");
        }

        private static void TestColdWar1985PreservesAllCombinedArmsCategories(string basePackPath, string coldWarPackPath)
        {
            ModernDataPack merged = ModernPackLoader.LoadFromFile(basePackPath, coldWarPackPath);
            var categories = new HashSet<string>(merged.Units.Select(u => u.Category), StringComparer.Ordinal);
            string[] required = { "armor", "ifv", "artillery", "sam_radar", "uav_air", "naval" };
            foreach (string cat in required)
            {
                AssertTrue(categories.Contains(cat), "Merged pack missing combined-arms category: " + cat);
            }
        }

        private static void TestDefectUnknownDisabledUnitIdFailsClosed(string basePackPath)
        {
            string baseJson = File.ReadAllText(basePackPath);
            string badOverride = @"{
                ""schemaVersion"": 1,
                ""overridePackId"": ""bad-disabled"",
                ""disabledUnitIds"": [""nonexistent.unit_id""]
            }";
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromJson(baseJson, badOverride), "unknown unit");
        }

        private static void TestDefectUnsupportedOverrideSchemaVersionFailsClosed(string basePackPath)
        {
            string baseJson = File.ReadAllText(basePackPath);
            string badOverride = @"{
                ""schemaVersion"": 99,
                ""overridePackId"": ""bad-schema""
            }";
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromJson(baseJson, badOverride), "schemaVersion");
        }

        private static void TestDefectDuplicateOverrideUnitIdFailsClosed(string basePackPath)
        {
            string baseJson = File.ReadAllText(basePackPath);
            string badOverride = @"{
                ""schemaVersion"": 1,
                ""overridePackId"": ""dup-unit"",
                ""units"": [
                    { ""id"": ""air.dup"", ""name"": ""A"", ""category"": ""uav_air"", ""domain"": ""air"", ""eraTag"": ""cold_war_1985"", ""maxHealth"": 100, ""firepower"": 50, ""rangeMeters"": 1000, ""speedKph"": 500, ""upkeepMinor"": 1000, ""supplyConsumption"": 5 },
                    { ""id"": ""air.dup"", ""name"": ""B"", ""category"": ""uav_air"", ""domain"": ""air"", ""eraTag"": ""cold_war_1985"", ""maxHealth"": 100, ""firepower"": 50, ""rangeMeters"": 1000, ""speedKph"": 500, ""upkeepMinor"": 1000, ""supplyConsumption"": 5 }
                ]
            }";
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromJson(baseJson, badOverride), "Duplicate unit id");
        }

        private static void TestDefectInvalidPolityColorHexFailsClosed(string basePackPath)
        {
            string baseJson = File.ReadAllText(basePackPath);
            string badOverride = @"{
                ""schemaVersion"": 1,
                ""overridePackId"": ""bad-color"",
                ""polityArchetypes"": [
                    { ""id"": ""polity.bad"", ""name"": ""Bad"", ""defaultPosture"": ""neutral"", ""aggressionBp"": 1000, ""tradeBiasBp"": 1000, ""colorHex"": ""123456"" }
                ]
            }";
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromJson(baseJson, badOverride), "colorHex");
        }

        private static void TestDefectMalformedOverrideJsonFailsClosed(string basePackPath)
        {
            string baseJson = File.ReadAllText(basePackPath);
            string badOverride = "{ \"schemaVersion\": 1, \"overridePackId\": ";
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromJson(baseJson, badOverride), "Malformed JSON");
        }

        private static void TestDefectMissingExplicitOverrideFileFailsClosed(string repoRoot)
        {
            string missingPath = Path.Combine(repoRoot, "data", "packs", "does-not-exist", "pack.json");
            AssertThrows<PackValidationException>(() => ModernPackLoader.LoadFromModRoot(repoRoot, missingPath), "not found");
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

            throw new InvalidOperationException("Could not locate repo root containing data/packs/modern-default/pack.json.");
        }

        private static void Run(string name, Action test)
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
                Console.Error.WriteLine("[FAIL] " + name + ": " + ex.Message);
            }
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException(label + ": expected '" + expected + "', got '" + actual + "'.");
            }
        }

        private static void AssertThrows<TException>(Action action, string expectedMessageSubstring) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                if (!string.IsNullOrEmpty(expectedMessageSubstring) &&
                    ex.Message.IndexOf(expectedMessageSubstring, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    throw new InvalidOperationException(
                        "Expected exception message containing '" + expectedMessageSubstring + "', got: " + ex.Message);
                }

                return;
            }

            throw new InvalidOperationException("Expected exception " + typeof(TException).Name + " was not thrown.");
        }
    }
}
