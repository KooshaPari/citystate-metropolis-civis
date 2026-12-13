using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            string repoRoot = FindRepoRoot();
            Console.WriteLine("Civis.Metropolis.Tests (net8.0) — RepoRoot: " + repoRoot);

            // 1. CoreAdapter zero-Unity boundary test
            Run("CoreAdapter_HasZeroUnityOrGameReferences", TestZeroUnityReferences);

            // 2. MapBoundsSnapshot tests
            Run("MapBounds_Vanilla8192_TileUnion", TestMapBoundsVanilla);
            Run("MapBounds_Meridian27648_TileUnion", TestMapBoundsMeridian);
            Run("MapBounds_FallbackWhenTilesMissing", TestMapBoundsFallback);
            Run("DefectInjection_MapBounds_InvalidDimensionsRejected", TestMapBoundsDefectInjection);

            // 3. CivisMetropolisSaveCodec tests
            Run("SaveCodec_StrictRoundTrip_PreservesWorldAndMetadata", TestSaveCodecRoundTrip);
            Run("SaveCodec_AtomicFolderSaveAndOverwrite_LeavesNoTempFiles", TestSaveCodecAtomicFolder);
            Run("SaveCodec_UnknownKeySkippedInProduction", TestSaveCodecUnknownKeyProduction);
            Run("SaveCodec_StrictTagMismatchThrows_ProductionSkips", TestSaveCodecStrictTagMismatch);
            Run("DefectInjection_SaveCodec_VersionMismatchRejected", TestSaveCodecVersionMismatchDefect);
            Run("DefectInjection_SaveCodec_CorruptMagicAndTruncationRejected", TestSaveCodecCorruptionDefect);
            Run("DefectInjection_SaveCodec_ChecksumTamperingRejected", TestSaveCodecChecksumTamperDefect);

            // 4. ModernPackLoader tests
            Run("ModernPack_DefaultPackLoadsAndHasAllCombinedArmsCategories", () => TestDefaultPackLoads(repoRoot));
            Run("ModernPack_OverrideMergeReplacesAddsAndDisablesUnits", () => TestPackOverrideMerge(repoRoot));
            Run("DefectInjection_ModernPack_MissingFileRejected", TestPackMissingFileDefect);
            Run("DefectInjection_ModernPack_MalformedJsonAndDuplicateKeysRejected", TestPackMalformedJsonDefect);
            Run("DefectInjection_ModernPack_SchemaVersionAndInvalidCategoryRejected", TestPackInvalidSchemaAndCategoryDefect);
            Run("DefectInjection_ModernPack_MissingRequiredCategoryRejected", TestPackMissingRequiredCategoryDefect);
            Run("DefectInjection_ModernPack_UnknownDisabledUnitInOverrideRejected", () => TestPackUnknownOverrideDisableDefect(repoRoot));

            // 5. CoreSelfCheck tests
            Run("CoreSelfCheck_AllFiveSubsystemsPass", TestCoreSelfCheck);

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

        private static void AssertThrows<TException>(Action action, string context) where TException : Exception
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
                    context + ": expected " + typeof(TException).Name + " but got " + ex.GetType().Name + ": " + ex.Message);
            }

            throw new InvalidOperationException(context + ": expected " + typeof(TException).Name + " but no exception was thrown.");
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
                dir = parent?.FullName;
            }

            throw new DirectoryNotFoundException("Could not locate repository root containing data/packs/modern-default/pack.json.");
        }

        private static void TestZeroUnityReferences()
        {
            AssemblyName[] refs = typeof(MapBoundsSnapshot).Assembly.GetReferencedAssemblies();
            foreach (AssemblyName r in refs)
            {
                string n = r.Name ?? string.Empty;
                Assert(!n.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase), "Unexpected UnityEngine ref: " + n);
                Assert(!n.StartsWith("Unity.", StringComparison.OrdinalIgnoreCase), "Unexpected Unity.* ref: " + n);
                Assert(!string.Equals(n, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase), "Unexpected Assembly-CSharp ref.");
                Assert(!string.Equals(n, "0Harmony", StringComparison.OrdinalIgnoreCase), "Unexpected 0Harmony ref.");
                Assert(!string.Equals(n, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase), "Unexpected Newtonsoft.Json ref.");
            }
        }

        private static List<TerrainTileRect> BuildSquareGridTiles(int perRow, float tileSize)
        {
            float half = perRow * tileSize * 0.5f;
            var tiles = new List<TerrainTileRect>(perRow * perRow);
            for (int r = 0; r < perRow; r++)
            {
                for (int c = 0; c < perRow; c++)
                {
                    tiles.Add(new TerrainTileRect(-half + c * tileSize, -half + r * tileSize, tileSize, 1500f, tileSize));
                }
            }

            return tiles;
        }

        private static void TestMapBoundsVanilla()
        {
            List<TerrainTileRect> tiles = BuildSquareGridTiles(16, 512f);
            MapBoundsSnapshot snap = MapBoundsSnapshot.FromTerrainTiles(tiles, 16);

            Assert(Math.Abs(snap.MinX - (-4096f)) < 0.01f, "MinX expected -4096");
            Assert(Math.Abs(snap.MaxX - 4096f) < 0.01f, "MaxX expected 4096");
            Assert(Math.Abs(snap.WorldSizeMeters - 8192f) < 0.01f, "WorldSizeMeters expected 8192");
            Assert(!snap.IsExtendedMap, "Vanilla 8.192 km must not be flagged extended");
            Assert(snap.TileCount == 256, "Expected 256 tiles");

            TileGrid grid = snap.CreateTileGrid();
            Assert(grid.GridDimension == 16, "Expected 16x16 TileGrid");
            Assert(Math.Abs(grid.TileSizeMeters - 512f) < 0.01f, "Expected 512m tile size");
        }

        private static void TestMapBoundsMeridian()
        {
            List<TerrainTileRect> tiles = BuildSquareGridTiles(54, 512f);
            MapBoundsSnapshot snap = MapBoundsSnapshot.FromTerrainTiles(tiles, 54);

            Assert(Math.Abs(snap.MinX - (-13824f)) < 0.01f, "MinX expected -13824");
            Assert(Math.Abs(snap.MaxX - 13824f) < 0.01f, "MaxX expected 13824");
            Assert(Math.Abs(snap.WorldSizeMeters - 27648f) < 0.01f, "WorldSizeMeters expected 27648");
            Assert(snap.IsExtendedMap, "Meridian 27.648 km must be flagged extended");
            Assert(snap.TileCount == 2916, "Expected 2916 tiles");

            TileGrid grid = snap.CreateTileGrid();
            Assert(grid.GridDimension == 54, "Expected 54x54 TileGrid");

            TileCoord farTile = grid.WorldToTile(new Vec3(13500f, 0f, -13500f));
            Assert(farTile.X == 53 && farTile.Y == 0, "Expected corner tile (53,0) on Meridian map, got " + farTile);
            Assert(snap.Contains(13500f, -13500f), "Expected point inside Meridian bounds");
            Assert(!snap.Contains(14000f, 0f), "Expected point outside Meridian bounds");
        }

        private static void TestMapBoundsFallback()
        {
            MapBoundsSnapshot sgFallback = MapBoundsSnapshot.FromTerrainTiles(null, 54, 27648f, 13824f);
            Assert(Math.Abs(sgFallback.WorldSizeMeters - 27648f) < 0.01f, "Expected SG.WORLD_SIZE fallback 27648");
            Assert(sgFallback.IsExtendedMap, "Expected extended flag on SG fallback");
            Assert(sgFallback.Source == "SG.WORLD_SIZE", "Expected SG.WORLD_SIZE source");

            MapBoundsSnapshot vanillaFallback = MapBoundsSnapshot.FromTerrainTiles(Array.Empty<TerrainTileRect>());
            Assert(Math.Abs(vanillaFallback.WorldSizeMeters - 8192f) < 0.01f, "Expected 8192 vanilla fallback");
            Assert(!vanillaFallback.IsExtendedMap, "Expected non-extended vanilla fallback");
            Assert(vanillaFallback.Source == "VanillaFallback", "Expected VanillaFallback source");
        }

        private static void TestMapBoundsDefectInjection()
        {
            AssertThrows<ArgumentOutOfRangeException>(
                () => new MapBoundsSnapshot(100f, 100f, -100f, 100f, 1500f, 1, 1, 512f, "test"),
                "Zero width bounds");
            AssertThrows<ArgumentException>(
                () => new MapBoundsSnapshot(float.NaN, 100f, -100f, 100f, 1500f, 1, 1, 512f, "test"),
                "NaN bounds");
        }

        private static CivisWorldState BuildSampleWorld()
        {
            var world = new CivisWorldState
            {
                CityId = "praxis-civis-test",
                CurrentTick = 720,
                WorldSizeMeters = 27648f,
                GridDimension = 54
            };
            world.Events.Add("civis.m0.initialized");
            return world;
        }

        private static void TestSaveCodecRoundTrip()
        {
            CivisWorldState world = BuildSampleWorld();
            string expectedChecksum = KeyedSerializer.WorldChecksum(world);

            var envelope = new CivisMetropolisSaveEnvelope
            {
                ModVersion = "0.1.0",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = "modern-default",
                MapWorldSizeMeters = 27648f,
                MapGridDimension = 54,
                MapIsExtended = true,
                World = world
            };

            byte[] bytes = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(bytes, CivisSaveLoadOptions.StrictTest());

            Assert(restored.FormatVersion == CivisMetropolisSaveCodec.CurrentFormatVersion, "FormatVersion mismatch");
            Assert(restored.ActivePackId == "modern-default", "ActivePackId mismatch");
            Assert(Math.Abs(restored.MapWorldSizeMeters - 27648f) < 0.01f, "MapWorldSizeMeters mismatch");
            Assert(restored.MapGridDimension == 54, "MapGridDimension mismatch");
            Assert(restored.MapIsExtended, "MapIsExtended mismatch");
            Assert(restored.World.CurrentTick == 720, "World.CurrentTick mismatch");
            Assert(KeyedSerializer.ChecksumsMatch(expectedChecksum, restored.WorldChecksum), "World checksum mismatch");
        }

        private static void TestSaveCodecAtomicFolder()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "civis_metropolis_codec_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                bool foundInitial = CivisMetropolisSaveCodec.TryLoadFromFolder(tempRoot, out CivisMetropolisSaveEnvelope missing);
                Assert(!foundInitial && missing == null, "Expected false for non-existent folder");

                CivisWorldState w1 = BuildSampleWorld();
                w1.CurrentTick = 100;
                CivisMetropolisSaveCodec.SaveToFolder(tempRoot, new CivisMetropolisSaveEnvelope { World = w1 });

                CivisWorldState w2 = BuildSampleWorld();
                w2.CurrentTick = 250;
                CivisMetropolisSaveCodec.SaveToFolder(tempRoot, new CivisMetropolisSaveEnvelope { World = w2 });

                bool foundAfter = CivisMetropolisSaveCodec.TryLoadFromFolder(tempRoot, out CivisMetropolisSaveEnvelope loaded, CivisSaveLoadOptions.StrictTest());
                Assert(foundAfter && loaded != null, "Expected loaded envelope");
                Assert(loaded.World.CurrentTick == 250, "Expected overwritten tick 250");

                string[] files = Directory.GetFiles(tempRoot);
                Assert(files.Length == 1 && Path.GetFileName(files[0]) == CivisMetropolisSaveCodec.DefaultFileName,
                    "Expected only civis-state.dat with zero leftover temp/bak files");
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        private static byte[] BuildCustomEnvelopeBytes(Action<KeyedBlockWriter> writeHeader, CivisWorldState world)
        {
            using (var stream = new MemoryKeyedStream())
            {
                stream.Write(0x4D535643u); // "CVSM"
                var header = new KeyedBlockWriter();
                writeHeader(header);
                header.FlushTo(stream);
                KeyedSerializer.WriteWorld(world, stream);
                return stream.ToArray();
            }
        }

        private static void TestSaveCodecUnknownKeyProduction()
        {
            CivisWorldState world = BuildSampleWorld();
            string checksum = KeyedSerializer.WorldChecksum(world);

            byte[] futurePayload = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.2.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 8192f);
                h.WriteInt32("map_grid_dim", 16);
                h.WriteBool("map_is_extended", false);
                h.WriteString("saved_utc", "2026-12-13T00:00:00Z");
                h.WriteString("world_checksum", checksum);
                h.WriteString("future_unknown_key_v1_1", "ignored_in_production");
                h.WriteInt64("future_numeric_flag", 999999L);
            }, world);

            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(futurePayload, CivisSaveLoadOptions.Production());
            Assert(restored.FormatVersion == 1, "Expected v1 load with unknown keys skipped");
            Assert(KeyedSerializer.ChecksumsMatch(checksum, restored.WorldChecksum), "Expected checksum match");
        }

        private static void TestSaveCodecStrictTagMismatch()
        {
            CivisWorldState world = BuildSampleWorld();
            string checksum = KeyedSerializer.WorldChecksum(world);

            byte[] driftedTagPayload = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.1.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 8192f);
                h.WriteString("map_grid_dim", "WRONG_TAG_NOT_INT32");
                h.WriteBool("map_is_extended", false);
                h.WriteString("saved_utc", "2026-12-13T00:00:00Z");
                h.WriteString("world_checksum", checksum);
            }, world);

            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(driftedTagPayload, CivisSaveLoadOptions.StrictTest()),
                "StrictTagMismatch should fail on drifted tag");

            CivisMetropolisSaveEnvelope prod = CivisMetropolisSaveCodec.Deserialize(driftedTagPayload, CivisSaveLoadOptions.Production());
            Assert(prod.MapGridDimension == 16, "Production mode should fall back to default 16 when drifted tag skipped");
        }

        private static void TestSaveCodecVersionMismatchDefect()
        {
            CivisWorldState world = BuildSampleWorld();
            byte[] badVersionPayload = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 99);
                h.WriteString("world_checksum", KeyedSerializer.WorldChecksum(world));
            }, world);

            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(badVersionPayload, CivisSaveLoadOptions.Production()),
                "Version mismatch must fail closed in production");
            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(badVersionPayload, CivisSaveLoadOptions.StrictTest()),
                "Version mismatch must fail closed in strict mode");
        }

        private static void TestSaveCodecCorruptionDefect()
        {
            byte[] valid = CivisMetropolisSaveCodec.Serialize(new CivisMetropolisSaveEnvelope { World = BuildSampleWorld() });

            byte[] badMagic = (byte[])valid.Clone();
            badMagic[0] ^= 0xFF;
            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(badMagic, CivisSaveLoadOptions.Production()),
                "Corrupted magic header must be rejected");

            byte[] truncated = new byte[valid.Length / 2];
            Buffer.BlockCopy(valid, 0, truncated, 0, truncated.Length);
            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(truncated, CivisSaveLoadOptions.Production()),
                "Truncated payload must be rejected");
        }

        private static void TestSaveCodecChecksumTamperDefect()
        {
            CivisWorldState world = BuildSampleWorld();
            byte[] tamperedChecksum = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.1.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 27648f);
                h.WriteInt32("map_grid_dim", 54);
                h.WriteBool("map_is_extended", true);
                h.WriteString("saved_utc", "2026-12-13T00:00:00Z");
                h.WriteString("world_checksum", "00000000000000000000000000000000");
            }, world);

            AssertThrows<InvalidDataException>(
                () => CivisMetropolisSaveCodec.Deserialize(tamperedChecksum, CivisSaveLoadOptions.Production()),
                "Tampered checksum must be rejected");
        }

        private static void TestDefaultPackLoads(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            Assert(pack.PackId == "modern-default", "Expected packId modern-default");
            Assert(pack.SchemaVersion == 1, "Expected schemaVersion 1");
            Assert(pack.WorkshopSafe, "Expected workshopSafe=true");
            Assert(!pack.OverrideApplied, "Expected OverrideApplied=false");
            Assert(pack.Units.Count >= 10, "Expected rich combined-arms starter roster");
            Assert(pack.PolityArchetypes.Count >= 3, "Expected neighboring polity archetypes");

            var categories = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnitArchetypeDefinition u in pack.Units)
            {
                categories.Add(u.Category);
            }

            foreach (string req in new[] { "armor", "ifv", "artillery", "sam_radar", "uav_air", "naval" })
            {
                Assert(categories.Contains(req), "Missing combined-arms category: " + req);
            }

            bool hasNeutral = false;
            foreach (PolityArchetypeDefinition p in pack.PolityArchetypes)
            {
                if (p.DefaultPosture == "neutral")
                {
                    hasNeutral = true;
                }
            }

            Assert(hasNeutral, "Expected neutral-by-default neighboring polity archetype");
        }

        private static void TestPackOverrideMerge(string repoRoot)
        {
            string baseJson = File.ReadAllText(Path.Combine(repoRoot, "data", "packs", "modern-default", "pack.json"));
            string overrideJson = @"{
              ""schemaVersion"": 1,
              ""overridePackId"": ""test-modern-override"",
              ""displayName"": ""Civis Custom Combined Arms"",
              ""disabledUnitIds"": [""mbt.bastion_m80""],
              ""units"": [
                {
                  ""id"": ""mbt.vanguard_mk4"",
                  ""name"": ""Vanguard Mk.IV-E Enhanced"",
                  ""category"": ""armor"",
                  ""domain"": ""land"",
                  ""eraTag"": ""modern"",
                  ""maxHealth"": 1150,
                  ""firepower"": 950,
                  ""rangeMeters"": 3100,
                  ""speedKph"": 68,
                  ""upkeepMinor"": 48000,
                  ""supplyConsumption"": 15
                },
                {
                  ""id"": ""ifv.recon_wolf"",
                  ""name"": ""Wolf Armored Recon Vehicle"",
                  ""category"": ""ifv"",
                  ""domain"": ""land"",
                  ""eraTag"": ""modern"",
                  ""maxHealth"": 440,
                  ""firepower"": 360,
                  ""rangeMeters"": 2100,
                  ""speedKph"": 105,
                  ""upkeepMinor"": 21000,
                  ""supplyConsumption"": 7
                }
              ]
            }";

            ModernDataPack merged = ModernPackLoader.LoadFromJson(baseJson, overrideJson);
            Assert(merged.OverrideApplied, "Expected OverrideApplied=true");
            Assert(merged.OverridePackId == "test-modern-override", "Expected OverridePackId");
            Assert(merged.DisplayName == "Civis Custom Combined Arms", "Expected overridden DisplayName");

            UnitArchetypeDefinition vanguard = null;
            UnitArchetypeDefinition wolf = null;
            UnitArchetypeDefinition bastion = null;
            foreach (UnitArchetypeDefinition u in merged.Units)
            {
                if (u.Id == "mbt.vanguard_mk4") vanguard = u;
                if (u.Id == "ifv.recon_wolf") wolf = u;
                if (u.Id == "mbt.bastion_m80") bastion = u;
            }

            Assert(vanguard != null && vanguard.MaxHealth == 1150, "Expected replaced unit stats");
            Assert(wolf != null && wolf.SpeedKph == 105, "Expected added unit");
            Assert(bastion == null, "Expected disabled unit removed");
        }

        private static void TestPackMissingFileDefect()
        {
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromFile(Path.Combine(Path.GetTempPath(), "does_not_exist_" + Guid.NewGuid().ToString("N") + ".json")),
                "Missing pack file must fail closed");
        }

        private static void TestPackMalformedJsonDefect()
        {
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson("{ broken json"),
                "Malformed JSON must fail closed");
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson("{\"packId\":\"a\",\"packId\":\"b\"}"),
                "Duplicate JSON key must fail closed");
        }

        private static void TestPackInvalidSchemaAndCategoryDefect()
        {
            string badVersion = @"{
              ""packId"": ""bad"", ""displayName"": ""Bad"", ""era"": ""modern"", ""schemaVersion"": 2, ""workshopSafe"": true,
              ""units"": [], ""polityArchetypes"": []
            }";
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson(badVersion),
                "Unsupported schemaVersion must fail closed");

            string badCategory = @"{
              ""packId"": ""bad"", ""displayName"": ""Bad"", ""era"": ""modern"", ""schemaVersion"": 1, ""workshopSafe"": true,
              ""units"": [{
                ""id"": ""u1"", ""name"": ""Orbital"", ""category"": ""orbital_laser"", ""domain"": ""air"",
                ""eraTag"": ""modern"", ""maxHealth"": 100, ""firepower"": 50, ""rangeMeters"": 500, ""speedKph"": 50,
                ""upkeepMinor"": 10, ""supplyConsumption"": 1
              }],
              ""polityArchetypes"": [{
                ""id"": ""p1"", ""name"": ""P1"", ""defaultPosture"": ""neutral"", ""aggressionBp"": 100, ""tradeBiasBp"": 100, ""colorHex"": ""#112233""
              }]
            }";
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson(badCategory),
                "Unknown unit category must fail closed");
        }

        private static void TestPackMissingRequiredCategoryDefect()
        {
            string missingNaval = @"{
              ""packId"": ""incomplete"", ""displayName"": ""Incomplete"", ""era"": ""modern"", ""schemaVersion"": 1, ""workshopSafe"": true,
              ""units"": [{
                ""id"": ""u1"", ""name"": ""Tank"", ""category"": ""armor"", ""domain"": ""land"",
                ""eraTag"": ""modern"", ""maxHealth"": 100, ""firepower"": 50, ""rangeMeters"": 500, ""speedKph"": 50,
                ""upkeepMinor"": 10, ""supplyConsumption"": 1
              }],
              ""polityArchetypes"": [{
                ""id"": ""p1"", ""name"": ""P1"", ""defaultPosture"": ""neutral"", ""aggressionBp"": 100, ""tradeBiasBp"": 100, ""colorHex"": ""#112233""
              }]
            }";
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson(missingNaval),
                "Base pack missing required combined-arms categories must fail closed");
        }

        private static void TestPackUnknownOverrideDisableDefect(string repoRoot)
        {
            string baseJson = File.ReadAllText(Path.Combine(repoRoot, "data", "packs", "modern-default", "pack.json"));
            string badOverride = @"{
              ""schemaVersion"": 1,
              ""overridePackId"": ""bad-override"",
              ""disabledUnitIds"": [""nonexistent.unit_id""]
            }";
            AssertThrows<PackValidationException>(
                () => ModernPackLoader.LoadFromJson(baseJson, badOverride),
                "Override referencing unknown disabledUnitIds must fail closed");
        }

        private static void TestCoreSelfCheck()
        {
            CoreSelfCheckReport report = CoreSelfCheck.RunAll();
            Assert(report.Passed, "CoreSelfCheck failed: " + report.SummaryLine);
            Assert(report.ChecksPassed == 5 && report.ChecksTotal == 5, "Expected 5/5 CoreSelfCheck items");
            Assert(!string.IsNullOrWhiteSpace(report.CoreAssemblyVersion), "Expected CoreAssemblyVersion");
        }
    }
}
