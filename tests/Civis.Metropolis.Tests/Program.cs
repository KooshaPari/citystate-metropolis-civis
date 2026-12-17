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

            // 6. Phase M1 Living World, Territory Overlay & Persistence tests
            Run("LivingWorld_NewWorldSeedsNeutralPolities_VanillaAndMeridian", () => TestLivingWorldSeedingVanillaAndMeridian(repoRoot));
            Run("LivingWorld_1000DayPeacefulCoexistence_ZeroSpontaneousWars", () => TestLivingWorld1000DayPeacefulCoexistence(repoRoot));
            Run("LivingWorld_WorldBoxGodControls_SpawnPaintWhisperPeaceRebellion", () => TestLivingWorldGodControls(repoRoot));
            Run("LivingWorld_TreatyLifecycle_TradeAndNonAggression", () => TestLivingWorldTreatyLifecycle(repoRoot));
            Run("TerritoryOverlayBuilder_EmitsOnlyOuterBorderSegments_AndCorrectMarkers", TestTerritoryOverlayBuilderOuterBordersAndMarkers);
            Run("SaveCodec_M1FullPolityAndGodSettingsRoundTrip_ExactChecksumMatch", () => TestSaveCodecM1RoundTrip(repoRoot));
            Run("SaveCodec_M0ToM1BackwardCompatibility_UnknownKeySkip", TestSaveCodecM0ToM1BackwardCompatibility);
            Run("DefectInjection_LivingWorld_InvalidPolityAndOutOfBoundsRejected", () => TestLivingWorldDefectInjection(repoRoot));

            // 7. Phase M1.5 Playtest Upgrade tests (Territory Gate, Auto-Claim, Map Modes, AI Development, Persistence)
            M15Tests.RegisterAll(Run, repoRoot);

            // 8. Phase M5 clean-room asset pack and registry checks
            M5AssetTests.RegisterAll(Run, repoRoot);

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

        // =========================================================================
        // Phase M1 Living World, Territory Overlay & Persistence Tests
        // =========================================================================

        private static void TestLivingWorldSeedingVanillaAndMeridian(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);

            MapBoundsSnapshot vanillaBounds = MapBoundsSnapshot.FromTerrainTiles(BuildSquareGridTiles(16, 512f), 16);
            MapBoundsSnapshot meridianBounds = MapBoundsSnapshot.FromTerrainTiles(BuildSquareGridTiles(54, 512f), 54);

            foreach (MapBoundsSnapshot bounds in new[] { vanillaBounds, meridianBounds })
            {
                var ctrl = new LivingWorldController();
                ctrl.InitializeNewWorld(bounds, pack, seed: 20261213UL, cityId: "seed-check");

                Assert(ctrl.IsInitialized, "Controller must be initialized");
                Assert(!ctrl.World.Polities.ContainsKey(0), "PolityId 0 must stay reserved for neutral/unclaimed");
                Assert(ctrl.World.Polities.ContainsKey(LivingWorldController.PlayerPolityId), "Player polity (id=1) must exist");
                Assert(ctrl.World.Polities.Count == 1 + pack.PolityArchetypes.Count,
                    "Expected Player + all pack polities, got " + ctrl.World.Polities.Count);

                PolityState player = ctrl.World.Polities[LivingWorldController.PlayerPolityId];
                Assert(player.Type == PolityType.Player, "Polity 1 must be Player");
                Assert(ctrl.World.Sites.TryGetValue(player.HqSiteId, out BaseSiteState playerHq), "Player HQ site must exist");
                Assert(playerHq.Type == SiteType.MainHQ, "Player HQ must be MainHQ");

                TileCoord expectedOrigin = ctrl.Grid.WorldToTile(new Vec3(0f, 0f, 0f));
                Assert(playerHq.Tile.Equals(expectedOrigin), "Player HQ must sit on origin tile " + expectedOrigin);
                Assert(player.OwnedTiles.Count >= 5, "Player must have initial cluster around origin");

                // Ensure zero tile overlaps and all neighbors sit on outer perimeter with neutral/cooperative relations
                var claimedTiles = new HashSet<TileCoord>();
                foreach (PolityState p in ctrl.World.Polities.Values)
                {
                    Assert(ctrl.World.Sites.TryGetValue(p.HqSiteId, out BaseSiteState hq), "Polity " + p.PolityId + " missing HQ");
                    Assert(hq.Type == SiteType.MainHQ, "Neutral neighbor HQ must be MainHQ");
                    Assert(ctrl.IsTileInBounds(hq.Tile), "HQ tile must be in bounds");

                    if (p.PolityId != LivingWorldController.PlayerPolityId)
                    {
                        int distFromOrigin = TileGrid.ChebyshevDistance(hq.Tile, expectedOrigin);
                        Assert(distFromOrigin >= ctrl.Grid.GridDimension / 3,
                            "Neighbor HQ " + hq.Tile + " must lie on outer perimeter (dist=" + distFromOrigin + ")");

                        DiplomaticRelationState rel = ctrl.World.GetOrCreateRelation(LivingWorldController.PlayerPolityId, p.PolityId);
                        Assert(rel.State == DiplomaticState.Cooperative, "Neighbor must start peaceful/neutral (Cooperative)");
                    }

                    foreach (TileCoord tile in p.OwnedTiles)
                    {
                        Assert(ctrl.IsTileInBounds(tile), "Owned tile out of bounds: " + tile);
                        Assert(claimedTiles.Add(tile), "Tile overlap detected at " + tile);
                    }
                }

                ctrl.World.AssertAllInvariants();
            }
        }

        private static void TestLivingWorld1000DayPeacefulCoexistence(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            MapBoundsSnapshot vanillaBounds = MapBoundsSnapshot.VanillaFallback();

            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(vanillaBounds, pack, seed: 424242UL, cityId: "peaceful-1000");

            for (int day = 0; day < 1000; day++)
            {
                DiplomacyTickSummary summary = ctrl.AdvanceDay();
                Assert(summary.EscalationsTriggered == 0, "Zero spontaneous escalations allowed on day " + (day + 1));
            }

            Assert(ctrl.DayCount == 1000, "Expected DayCount == 1000, got " + ctrl.DayCount);
            Assert(ctrl.World.CurrentTick == 1000L * CivisConstants.DiplomacyCadenceTicks, "Expected 240,000 ticks");

            foreach (DiplomaticRelationState rel in ctrl.World.Relations.Values)
            {
                Assert(rel.State == DiplomaticState.Cooperative,
                    "Expected peaceful Cooperative coexistence after 1000 days for pair " + rel.Pair + ", got " + rel.State);
                Assert(rel.BorderTensionMilli == 0, "Expected zero tension after 1000 peaceful days");
            }

            ctrl.World.AssertAllInvariants();
        }

        private static void TestLivingWorldGodControls(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 99UL, cityId: "god-controls");

            // 1. SpawnPolity (neutral + raider)
            PolityState spawned = ctrl.SpawnPolity("Citadel Republic", "polity.civic_league", new TileCoord(4, 4), isRaider: false);
            Assert(spawned.PolityId > 1 && spawned.Type == PolityType.Lord, "Expected neutral Lord polity");
            Assert(ctrl.GetTileOwner(new TileCoord(4, 4)) == spawned.PolityId, "Expected tile owned by spawned polity");

            PolityState raider = ctrl.SpawnPolity("Ash Marauders", null, new TileCoord(12, 12), isRaider: true);
            Assert(raider.Type == PolityType.Raider, "Expected Raider polity");
            Assert(ctrl.World.Sites[raider.HqSiteId].Type == SiteType.RaiderCamp, "Expected RaiderCamp HQ");

            // 2. SpawnSite
            BaseSiteState fob = ctrl.SpawnSite(LivingWorldController.PlayerPolityId, SiteType.FOB, new TileCoord(6, 8));
            Assert(fob.Type == SiteType.FOB && fob.OwnerPolityId == LivingWorldController.PlayerPolityId, "Expected Player FOB");
            Assert(ctrl.GetSiteAtTile(new TileCoord(6, 8))?.SiteId == fob.SiteId, "Expected site lookup match");

            // 3. PaintTile (claim + unclaim via 0)
            var paintTarget = new TileCoord(5, 5);
            ctrl.PaintTile(paintTarget, spawned.PolityId);
            Assert(ctrl.GetTileOwner(paintTarget) == spawned.PolityId, "Expected tile painted to spawned polity");
            ctrl.PaintTile(paintTarget, LivingWorldController.NeutralOwnerId);
            Assert(ctrl.GetTileOwner(paintTarget) == LivingWorldController.NeutralOwnerId, "Expected tile unclaimed to 0");

            // 4. WhisperOfWar -> ActiveConflict
            DiplomaticRelationState warRel = ctrl.WhisperOfWar(LivingWorldController.PlayerPolityId, spawned.PolityId);
            Assert(warRel.State == DiplomaticState.ActiveConflict, "WhisperOfWar must enter ActiveConflict");
            Assert(warRel.ActiveCasusBelli == CasusBelli.GodIntervention, "Expected GodIntervention CasusBelli");

            // 5. ForcePeace -> Cooperative + Peace treaty
            DiplomaticRelationState peaceRel = ctrl.ForcePeace(LivingWorldController.PlayerPolityId, spawned.PolityId);
            Assert(peaceRel.State == DiplomaticState.Cooperative, "ForcePeace must restore Cooperative");
            Assert(peaceRel.BorderTensionMilli == 0, "ForcePeace must clear tension");

            // 6. TriggerRebellion on non-HQ tile
            var rebelSeedTile = new TileCoord(4, 5);
            ctrl.PaintTile(rebelSeedTile, spawned.PolityId);
            PolityState rebel = ctrl.TriggerRebellion(spawned.PolityId, rebelSeedTile);
            Assert(rebel.Type == PolityType.LocalFaction, "Expected LocalFaction rebel polity");
            Assert(ctrl.GetTileOwner(rebelSeedTile) == rebel.PolityId, "Rebel must own seed tile");
            DiplomaticRelationState rebelWar = ctrl.World.GetOrCreateRelation(spawned.PolityId, rebel.PolityId);
            Assert(rebelWar.State == DiplomaticState.ActiveConflict, "Rebel must be at war with former overlord");

            // 7. ApplySandboxSettings
            ctrl.ApplySandboxSettings(new GodSandboxSettings
            {
                AiAutonomyEnabled = false,
                AggressionLevel = 80,
                GodInfiniteSupply = true,
                OverlayVisible = false
            });
            Assert((spawned.Flags & PolityFlags.AiEnabled) == 0, "AI autonomy disable must clear AiEnabled");
            Assert((spawned.Flags & PolityFlags.InfiniteSupply) != 0, "GodInfiniteSupply must set InfiniteSupply");
            Assert(spawned.AggressionBp == 8000, "AggressionLevel 80 must map cleanly to 8000 bp");
            Assert(!ctrl.SandboxSettings.OverlayVisible, "OverlayVisible must update");

            ctrl.World.AssertAllInvariants();
        }

        private static void TestLivingWorldTreatyLifecycle(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 777UL, cityId: "treaty-lifecycle");

            uint neighborId = 2;
            Assert(ctrl.World.Polities.ContainsKey(neighborId), "Expected neighbor polity id=2");

            TreatyRecord trade = ctrl.SignTreaty(LivingWorldController.PlayerPolityId, neighborId, TreatyType.Trade, durationDays: 5);
            TreatyRecord nap = ctrl.SignTreaty(LivingWorldController.PlayerPolityId, neighborId, TreatyType.NonAggression, durationDays: 15);
            Assert(trade != null && trade.Status == TreatyStatus.Active, "Trade treaty must be active");
            Assert(nap != null && nap.Status == TreatyStatus.Active, "NonAggression treaty must be active");

            // Advance 4 days -> Trade still active and boosts standing
            for (int d = 0; d < 4; d++)
            {
                ctrl.AdvanceDay();
            }

            DiplomaticRelationState rel = ctrl.World.GetOrCreateRelation(LivingWorldController.PlayerPolityId, neighborId);
            Assert(rel.Standing > 0, "Active Trade treaty must improve standing (got " + rel.Standing + ")");
            Assert(trade.Status == TreatyStatus.Active, "Trade treaty should still be active on day 4");

            // Advance day 5 -> Trade expires, NonAggression stays active
            ctrl.AdvanceDay();
            Assert(trade.Status == TreatyStatus.Expired, "Trade treaty must expire on day 5");
            Assert(nap.Status == TreatyStatus.Active, "NonAggression treaty must still be active on day 5");

            // Breaking active NonAggression via WhisperOfWar marks it Broken and imposes standing penalty
            int standingBefore = rel.Standing;
            ctrl.WhisperOfWar(LivingWorldController.PlayerPolityId, neighborId);
            Assert(nap.Status == TreatyStatus.Broken, "Declaring war must break active NonAggression treaty");
            Assert(rel.Standing < standingBefore, "Breaking NonAggression must penalize standing");
        }

        private static void TestTerritoryOverlayBuilderOuterBordersAndMarkers()
        {
            var grid = new TileGrid(8192f, 16);
            var world = new CivisWorldState
            {
                WorldSizeMeters = 8192f,
                GridDimension = 16
            };
            world.Polities.Clear();
            world.Sites.Clear();
            world.Relations.Clear();
            world.Ledger.Clear();

            // Player (id=1): 2x2 contiguous block at (8,8), (9,8), (8,9), (9,9) -> MUST emit exactly 8 outer segments (0 interior!)
            var player = new PolityState
            {
                PolityId = 1,
                Name = "Player Metropolis",
                Type = PolityType.Player,
                HqSiteId = 101,
                ColorHex = "#2563EB"
            };
            player.OwnedTiles.Add(new TileCoord(8, 8));
            player.OwnedTiles.Add(new TileCoord(9, 8));
            player.OwnedTiles.Add(new TileCoord(8, 9));
            player.OwnedTiles.Add(new TileCoord(9, 9));
            world.Polities[1] = player;

            // Neighbor (id=2): single tile at (2, 2) -> MUST emit exactly 4 outer segments
            var neighbor = new PolityState
            {
                PolityId = 2,
                Name = "Aurelia",
                Type = PolityType.Lord,
                HqSiteId = 102,
                ColorHex = "#2C7A7B"
            };
            neighbor.OwnedTiles.Add(new TileCoord(2, 2));
            world.Polities[2] = neighbor;

            world.Sites[101] = new BaseSiteState
            {
                SiteId = 101,
                Name = "Player HQ",
                Type = SiteType.MainHQ,
                OwnerPolityId = 1,
                Tile = new TileCoord(8, 8),
                WorldPosition = grid.TileToWorldCenter(new TileCoord(8, 8))
            };
            world.Sites[102] = new BaseSiteState
            {
                SiteId = 102,
                Name = "Aurelia HQ",
                Type = SiteType.MainHQ,
                OwnerPolityId = 2,
                Tile = new TileCoord(2, 2),
                WorldPosition = grid.TileToWorldCenter(new TileCoord(2, 2))
            };
            world.Sites[103] = new BaseSiteState
            {
                SiteId = 103,
                Name = "Forward FOB",
                Type = SiteType.FOB,
                OwnerPolityId = 1,
                Tile = new TileCoord(9, 9),
                WorldPosition = grid.TileToWorldCenter(new TileCoord(9, 9))
            };

            DiplomaticRelationState rel = world.GetOrCreateRelation(1, 2);
            rel.State = DiplomaticState.Strained;

            TerritoryOverlaySnapshot snap = TerritoryOverlayBuilder.Build(world, grid, playerPolityId: 1, borderInsetMeters: 0f);

            int playerBorders = 0;
            int neighborBorders = 0;
            foreach (BorderSegment seg in snap.BorderSegments)
            {
                if (seg.PolityId == 1) playerBorders++;
                if (seg.PolityId == 2) neighborBorders++;
            }

            Assert(playerBorders == 8, "2x2 block must emit exactly 8 outer border segments (zero interior), got " + playerBorders);
            Assert(neighborBorders == 4, "1x1 tile must emit exactly 4 outer border segments, got " + neighborBorders);
            Assert(snap.BorderSegments.Count == 12, "Total outer border segments expected 12, got " + snap.BorderSegments.Count);

            Assert(snap.SiteMarkers.Count == 3, "Expected 3 site markers");
            Assert(snap.SiteMarkers[0].SiteType == SiteType.MainHQ && snap.SiteMarkers[0].Label.Contains("[HQ]"), "Expected HQ marker");
            Assert(snap.SiteMarkers[2].SiteType == SiteType.FOB && snap.SiteMarkers[2].Label.Contains("[FOB]"), "Expected FOB marker");

            Assert(snap.PolityLabels.Count == 2, "Expected 2 polity labels");
            PolityLabel pLabel = snap.PolityLabels[0];
            PolityLabel nLabel = snap.PolityLabels[1];
            Assert(pLabel.IsPlayer && pLabel.TileCount == 4 && pLabel.SiteCount == 2, "Unexpected Player label stats");
            Assert(!nLabel.IsPlayer && nLabel.TileCount == 1 && nLabel.RelationToPlayer == DiplomaticState.Strained,
                "Expected neighbor label to report Strained relation");
        }

        private static void TestSaveCodecM1RoundTrip(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            MapBoundsSnapshot meridian = MapBoundsSnapshot.FromTerrainTiles(BuildSquareGridTiles(54, 512f), 54);

            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(meridian, pack, seed: 1337UL, cityId: "meridian-m1-roundtrip");

            PolityState spawned = ctrl.SpawnPolity("Meridian Freeholders", null, new TileCoord(10, 40), isRaider: false);
            ctrl.SpawnSite(LivingWorldController.PlayerPolityId, SiteType.Airfield, new TileCoord(26, 27));
            ctrl.PaintTile(new TileCoord(11, 40), spawned.PolityId);
            ctrl.SignTreaty(LivingWorldController.PlayerPolityId, 2, TreatyType.Trade, durationDays: 30);
            ctrl.WhisperOfWar(LivingWorldController.PlayerPolityId, spawned.PolityId);
            ctrl.AdvanceDay();
            ctrl.AdvanceDay();

            var customSandbox = new GodSandboxSettings
            {
                AiAutonomyEnabled = false,
                AggressionLevel = 73,
                GodInfiniteSupply = true,
                OverlayVisible = false
            };
            ctrl.ApplySandboxSettings(customSandbox);

            string expectedChecksum = KeyedSerializer.WorldChecksum(ctrl.World);
            var envelope = new CivisMetropolisSaveEnvelope
            {
                ModVersion = "0.2.0",
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = meridian.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = meridian.IsExtendedMap,
                MapBounds = meridian,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                World = ctrl.World
            };

            byte[] payload = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(payload, CivisSaveLoadOptions.StrictTest());

            Assert(KeyedSerializer.ChecksumsMatch(expectedChecksum, restored.WorldChecksum), "Exact M1 world checksum match required");
            Assert(restored.GodSandbox.ValueEquals(customSandbox), "GodSandboxSettings round-trip mismatch");
            Assert(restored.MapBounds != null && restored.MapBounds.IsExtendedMap && restored.MapBounds.TerrainsPerRow == 54,
                "Restored Meridian MapBoundsSnapshot mismatch");
            Assert(restored.World.Polities.Count == ctrl.World.Polities.Count, "Polity count mismatch after round-trip");
            Assert(restored.World.Sites.Count == ctrl.World.Sites.Count, "Site count mismatch after round-trip");

            var reattached = new LivingWorldController();
            reattached.AttachExistingWorld(restored.World, restored.MapBounds, pack, restored.GodSandbox);
            Assert(reattached.DayCount == 2, "Reattached DayCount mismatch");
            Assert(reattached.SandboxSettings.AggressionLevel == 73, "Reattached AggressionLevel mismatch");
            reattached.World.AssertAllInvariants();
        }

        private static void TestSaveCodecM0ToM1BackwardCompatibility()
        {
            CivisWorldState m0World = BuildSampleWorld();
            string expectedChecksum = KeyedSerializer.WorldChecksum(m0World);

            // 1. Legacy M0 payload omitting god_sandbox and map_bounds blocks entirely
            byte[] m0Payload = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.1.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 8192f);
                h.WriteInt32("map_grid_dim", 16);
                h.WriteBool("map_is_extended", false);
                h.WriteString("saved_utc", "2026-12-13T00:00:00Z");
                h.WriteString("world_checksum", expectedChecksum);
            }, m0World);

            CivisMetropolisSaveEnvelope loadedM0 = CivisMetropolisSaveCodec.Deserialize(m0Payload, CivisSaveLoadOptions.Production());
            Assert(KeyedSerializer.ChecksumsMatch(expectedChecksum, loadedM0.WorldChecksum), "M0 save checksum must match");
            Assert(loadedM0.GodSandbox != null && loadedM0.GodSandbox.AiAutonomyEnabled && loadedM0.GodSandbox.OverlayVisible,
                "M0 save must default GodSandboxSettings cleanly");
            Assert(loadedM0.MapBounds != null && loadedM0.MapBounds.TerrainsPerRow == 16,
                "M0 save must reconstruct MapBoundsSnapshot from header");

            // 2. Future M2 payload with extra unknown keys inside header AND inside god_sandbox block
            byte[] futurePayload = BuildCustomEnvelopeBytes(h =>
            {
                h.WriteInt32(CivisMetropolisSaveCodec.FormatVersionKey, 1);
                h.WriteString("mod_version", "0.9.0");
                h.WriteString("core_commit_sha", CoreSelfCheck.PinnedCoreCommitSha);
                h.WriteString("active_pack_id", "modern-default");
                h.WriteFloat32("map_world_size_m", 27648f);
                h.WriteInt32("map_grid_dim", 54);
                h.WriteBool("map_is_extended", true);
                h.WriteString("saved_utc", "2026-12-13T00:00:00Z");
                h.WriteString("world_checksum", expectedChecksum);
                h.WriteString("future_m2_logistics_tag", "skip-me");
                h.WriteBlock("god_sandbox", gs =>
                {
                    gs.WriteBool("ai_autonomy_enabled", false);
                    gs.WriteInt32("aggression_level", 60);
                    gs.WriteBool("god_infinite_supply", true);
                    gs.WriteBool("overlay_visible", false);
                    gs.WriteString("future_god_power_v2", "meteor_shower_disabled");
                });
            }, m0World);

            CivisMetropolisSaveEnvelope loadedFuture = CivisMetropolisSaveCodec.Deserialize(futurePayload, CivisSaveLoadOptions.Production());
            Assert(!loadedFuture.GodSandbox.AiAutonomyEnabled && loadedFuture.GodSandbox.AggressionLevel == 60
                && loadedFuture.GodSandbox.GodInfiniteSupply && !loadedFuture.GodSandbox.OverlayVisible,
                "Future payload with unknown keys must still restore known GodSandboxSettings");
        }

        private static void TestLivingWorldDefectInjection(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 555UL, cityId: "defects");

            // Out-of-bounds tiles rejected
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.SpawnPolity("OOB", null, new TileCoord(-1, 0)),
                "Negative X tile in SpawnPolity must be rejected");
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.SpawnPolity("OOB", null, new TileCoord(16, 0)),
                "X >= GridDimension in SpawnPolity must be rejected");
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.SpawnSite(LivingWorldController.PlayerPolityId, SiteType.FOB, new TileCoord(0, 16)),
                "Y >= GridDimension in SpawnSite must be rejected");
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.PaintTile(new TileCoord(0, -1), LivingWorldController.PlayerPolityId),
                "Negative Y in PaintTile must be rejected");
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.TriggerRebellion(LivingWorldController.PlayerPolityId, new TileCoord(99, 99)),
                "Out-of-bounds tile in TriggerRebellion must be rejected");

            // Invalid polity IDs rejected
            AssertThrows<ArgumentException>(
                () => ctrl.SpawnSite(9999, SiteType.FOB, new TileCoord(5, 5)),
                "Unknown polity in SpawnSite must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.SpawnSite(0, SiteType.FOB, new TileCoord(5, 5)),
                "Neutral id=0 in SpawnSite must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.PaintTile(new TileCoord(5, 5), 9999),
                "Unknown polity in PaintTile must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.WhisperOfWar(1, 9999),
                "Unknown target polity in WhisperOfWar must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.WhisperOfWar(1, 1),
                "Self-war in WhisperOfWar must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.ForcePeace(1, 1),
                "Self-peace in ForcePeace must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.SignTreaty(1, 9999, TreatyType.Trade),
                "Unknown polity in SignTreaty must be rejected");
            AssertThrows<ArgumentException>(
                () => ctrl.SignTreaty(1, 1, TreatyType.Trade),
                "Self-treaty in SignTreaty must be rejected");
            AssertThrows<ArgumentOutOfRangeException>(
                () => ctrl.SignTreaty(1, 2, TreatyType.Trade, durationDays: -5),
                "Negative duration in SignTreaty must be rejected");

            // Rebellion directly on MainHQ tile rejected
            PolityState player = ctrl.World.Polities[LivingWorldController.PlayerPolityId];
            TileCoord playerHqTile = ctrl.World.Sites[player.HqSiteId].Tile;
            AssertThrows<InvalidOperationException>(
                () => ctrl.TriggerRebellion(LivingWorldController.PlayerPolityId, playerHqTile),
                "Rebellion directly on MainHQ tile must be rejected");
        }
    }
}
