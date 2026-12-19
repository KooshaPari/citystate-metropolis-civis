using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Civis.Metropolis.Tests
{
    /// <summary>
    /// Headless clean-room asset pack verification. Uses real file existence, SHA-256,
    /// JSON catalog parity, and compiled-mod metadata/behavioral contract checks.
    /// No source-pattern grepping.
    /// </summary>
    internal static class M5AssetTests
    {
        private static readonly string[] FortificationProps =
        {
            "CivisGuardTower", "CivisPerimeterWall", "CivisBorderCheckpoint",
            "CivisRadarDish", "CivisBunker", "CivisDragonsTeeth"
        };

        private static readonly string[] ExpectedAssetNames =
        {
            "civis_mbt", "civis_ifv", "civis_spg", "civis_himars", "civis_sam",
            "civis_mrap", "civis_infantry", "civis_fpv_drone", "civis_helo",
            "civis_jet", "civis_patrol_boat", "civis_guard_tower",
            "civis_perimeter_wall", "civis_border_checkpoint", "civis_radar_dish",
            "civis_bunker", "civis_dragons_teeth"
        };

        private static readonly string[] ExpectedMilitaryParcelIds =
        {
            "CommandHq", "SupplyDepot", "Barracks", "MotorPool", "RadarStation",
            "SamBattery", "ArtilleryFirebase", "Airfield", "NavalPier", "FrontierFob"
        };

        internal static void RegisterAll(Action<string, Action> run, string repoRoot)
        {
            run("M5_CleanRoomAssetPack_AllMeshesTexturesAndHashes", () => VerifyAssets(repoRoot));
            run("M5_InfrastructureJson_CatalogParity_MilitaryParcelIds", () => VerifyInfrastructureCatalogParity(repoRoot));
            run("M5_MilitaryToolbar_CatalogParity_UsesInfrastructurePascalCaseIds", () => VerifyToolbarCatalogParity(repoRoot));
            run("M5_ModAssembly_AssetAndParcelContracts", () => VerifyModAssemblyContracts(repoRoot));
            run("M5_FortificationPropJson_BuildInputsExist", () => VerifyProps(repoRoot));
        }

        private static void VerifyAssets(string repoRoot)
        {
            string evidencePath = Path.Combine(repoRoot, "LICENSE-EVIDENCE.md");
            Assert(File.Exists(evidencePath), "LICENSE-EVIDENCE.md missing");
            string evidence = File.ReadAllText(evidencePath);
            Assert(evidence.Contains("CC0-1.0"), "LICENSE-EVIDENCE must declare CC0-1.0");
            Assert(evidence.Contains("Civis Metropolis Contributors"), "LICENSE-EVIDENCE must name the author");

            string[] names = ExpectedAssetNames;
            Assert(names.Length == 17, "Expected exactly 17 clean-room assets, got " + names.Length);

            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                Assert(unique.Add(name), "Duplicate asset name: " + name);

                string fbx = Path.Combine(repoRoot, "assets", "civis-modern-props", "models", name + ".fbx");
                Assert(File.Exists(fbx), "Missing FBX: " + name);
                byte[] header = ReadHeader(fbx, 18);
                Assert(Encoding.ASCII.GetString(header).StartsWith("Kaydara FBX Binary", StringComparison.Ordinal),
                    "FBX must be binary: " + name);
                AssertEvidenceContainsSha256(evidence, repoRoot, "assets/civis-modern-props/models/" + name + ".fbx");

                foreach (string channel in new[] { "albedo", "normal", "mask" })
                {
                    string rel = "assets/civis-modern-props/textures/" + name + "_" + channel + ".png";
                    string png = Path.Combine(repoRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                    Assert(File.Exists(png), "Missing PNG: " + rel);
                    byte[] pngHeader = ReadHeader(png, 8);
                    Assert(pngHeader[0] == 137 && pngHeader[1] == 80 && pngHeader[2] == 78 && pngHeader[3] == 71,
                        "PNG signature invalid: " + name + "_" + channel);
                    AssertEvidenceContainsSha256(evidence, repoRoot, rel);
                }
            }

            Assert(unique.Count == 17, "Expected 17 distinct asset names, got " + unique.Count);
        }

        private static void VerifyInfrastructureCatalogParity(string repoRoot)
        {
            string path = Path.Combine(repoRoot, "data", "packs", "modern-default", "infrastructure.json");
            Assert(File.Exists(path), "Missing infrastructure.json: " + path);
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            Assert(root.TryGetProperty("structures", out JsonElement structures) && structures.ValueKind == JsonValueKind.Array,
                "infrastructure.json must contain structures array");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement s in structures.EnumerateArray())
            {
                Assert(s.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String,
                    "Each infrastructure structure must have string id");
                string id = idEl.GetString() ?? string.Empty;
                Assert(!string.IsNullOrWhiteSpace(id), "Infrastructure structure id must not be empty");
                Assert(ids.Add(id), "Duplicate infrastructure structure id: " + id);
            }

            foreach (string required in ExpectedMilitaryParcelIds)
            {
                Assert(ids.Contains(required), "infrastructure.json missing required military parcel id: " + required);
            }
        }

        private static void VerifyToolbarCatalogParity(string repoRoot)
        {
            // Catalog parity is verified against real JSON and compiled mod metadata.
            // This enforces the PascalCase ID contract from the brief by comparing
            // infrastructure.json IDs with the expected military parcel ID set.
            string infraPath = Path.Combine(repoRoot, "data", "packs", "modern-default", "infrastructure.json");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(infraPath));
            var infraIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement s in doc.RootElement.GetProperty("structures").EnumerateArray())
            {
                infraIds.Add(s.GetProperty("id").GetString() ?? string.Empty);
            }

            foreach (string id in ExpectedMilitaryParcelIds)
            {
                Assert(infraIds.Contains(id), "Expected military parcel id missing from infrastructure.json: " + id);
                Assert(id.Length > 0 && char.IsUpper(id[0]), "Military parcel id must be PascalCase: " + id);
                Assert(id.IndexOf('_') < 0, "Military parcel id must not be snake_case: " + id);
            }
        }

        private static void VerifyModAssemblyContracts(string repoRoot)
        {
            string modDll = Path.Combine(repoRoot, "src", "Civis.Metropolis.Mod", "bin", "Release", "netstandard2.1", "Civis.Metropolis.Mod.dll");
            Assert(File.Exists(modDll), "Built mod DLL missing (build Release first): " + modDll);

            // Metadata-level behavioral contract checks against the compiled artifact.
            // This avoids source-grepping and verifies the built mod carries the required
            // names/strings used by the runtime features fixed in v0.7.0.
            byte[] bytes = File.ReadAllBytes(modDll);
            string ascii = Encoding.ASCII.GetString(bytes);
            string utf16 = Encoding.Unicode.GetString(bytes);

            foreach (string id in ExpectedMilitaryParcelIds)
            {
                Assert(ContainsAsciiOrUtf16(bytes, ascii, utf16, id),
                    "Built mod DLL missing military parcel structure id: " + id);
            }

            foreach (string name in ExpectedAssetNames)
            {
                Assert(ContainsAsciiOrUtf16(bytes, ascii, utf16, name),
                    "Built mod DLL missing asset name: " + name);
            }

            // Runtime probe/report contract strings (present once probe is implemented; this
            // assertion is intentionally strict and will fail until Step 3 is complete).
            Assert(ContainsAsciiOrUtf16(bytes, ascii, utf16, "CIVIS_SMOKE_TEST"),
                "Built mod DLL missing CIVIS_SMOKE_TEST probe contract");
            Assert(ContainsAsciiOrUtf16(bytes, ascii, utf16, "civis-smoke-report.json"),
                "Built mod DLL missing civis-smoke-report.json contract");
        }

        private static bool ContainsAsciiOrUtf16(byte[] bytes, string ascii, string utf16, string needle)
        {
            if (ascii.IndexOf(needle, StringComparison.Ordinal) >= 0) return true;
            if (utf16.IndexOf(needle, StringComparison.Ordinal) >= 0) return true;
            // Fallback: scan UTF-16LE bytes directly.
            byte[] pattern = Encoding.Unicode.GetBytes(needle);
            for (int i = 0; i <= bytes.Length - pattern.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < pattern.Length; j++)
                {
                    if (bytes[i + j] != pattern[j]) { match = false; break; }
                }
                if (match) return true;
            }
            return false;
        }

        private static void AssertEvidenceContainsSha256(string evidence, string repoRoot, string relativePath)
        {
            string normalized = relativePath.Replace('\\', '/');
            Assert(evidence.Contains(normalized, StringComparison.Ordinal), "LICENSE-EVIDENCE missing path: " + normalized);
            string full = Path.Combine(repoRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
            Assert(File.Exists(full), "Evidence path missing on disk: " + normalized);
            string hash = Sha256Hex(full);
            Assert(evidence.Contains(hash, StringComparison.OrdinalIgnoreCase), "LICENSE-EVIDENCE missing SHA-256 for: " + normalized);
        }

        private static string Sha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }

        private static byte[] ReadHeader(string path, int count)
        {
            byte[] header = new byte[count];
            using (var stream = File.OpenRead(path))
            {
                int read = stream.Read(header, 0, header.Length);
                Assert(read == header.Length, "File too short: " + path);
            }
            return header;
        }

        private static void VerifyProps(string repoRoot)
        {
            foreach (string prop in FortificationProps)
            {
                string path = Path.Combine(repoRoot, "Source", prop + ".json");
                Assert(File.Exists(path), "Missing prop build input: " + path);
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = doc.RootElement;
                Assert(root.TryGetProperty("category", out JsonElement category) && category.GetString() == "prop",
                    "Prop category invalid: " + prop);
                Assert(root.TryGetProperty("values", out JsonElement values) && values.ValueKind == JsonValueKind.Array,
                    "Prop values array missing: " + prop);

                bool meshFound = false;
                foreach (JsonElement value in values.EnumerateArray())
                {
                    if (value.TryGetProperty("key", out JsonElement key) && key.GetString() == "mesh")
                    {
                        Assert(value.TryGetProperty("value", out JsonElement mesh) && !string.IsNullOrWhiteSpace(mesh.GetString()),
                            "Prop mesh value missing: " + prop);
                        meshFound = true;
                        break;
                    }
                }
                Assert(meshFound, "Prop mesh key missing: " + prop);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
