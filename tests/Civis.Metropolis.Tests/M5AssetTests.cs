using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Civis.Metropolis.Tests
{
    /// <summary>Headless clean-room asset pack and LICENSE-EVIDENCE verification.</summary>
    internal static class M5AssetTests
    {
        private static readonly string[] FortificationProps =
        {
            "CivisGuardTower", "CivisPerimeterWall", "CivisBorderCheckpoint",
            "CivisRadarDish", "CivisBunker", "CivisDragonsTeeth"
        };

        internal static void RegisterAll(Action<string, Action> run, string repoRoot)
        {
            string evidence = File.ReadAllText(Path.Combine(repoRoot, "LICENSE-EVIDENCE.md"));
            string registry = File.ReadAllText(Path.Combine(repoRoot, "src", "Civis.Metropolis.Mod", "CivisAssetMeshRegistry.cs"));
            run("M5_CleanRoomAssetPack_AllMeshesTexturesAndHashes", () => VerifyAssets(repoRoot, evidence));
            run("M5_AssetRegistry_UsesSgModApiAndDisposesResources", () => VerifyRegistry(registry));
            run("M5_FortificationPropJson_BuildInputsExist", () => VerifyProps(repoRoot));
        }

        private static void VerifyAssets(string repoRoot, string evidence)
        {
            string[] names = ReadNames(Path.Combine(repoRoot, "src", "Civis.Metropolis.Mod", "CivisAssetMeshRegistry.cs"));
            Assert(names.Length == 17, "Expected exactly 17 clean-room assets, got " + names.Length);
            Assert(evidence.Contains("CC0-1.0"), "LICENSE-EVIDENCE must declare CC0-1.0");
            Assert(evidence.Contains("Civis Metropolis Contributors"), "LICENSE-EVIDENCE must name the author");

            foreach (string name in names)
            {
                string fbx = Path.Combine(repoRoot, "assets", "civis-modern-props", "models", name + ".fbx");
                Assert(File.Exists(fbx), "Missing FBX: " + name);
                byte[] header = new byte[18];
                using (var stream = File.OpenRead(fbx))
                {
                    Assert(stream.Read(header, 0, header.Length) == header.Length, "FBX too short: " + name);
                }
                Assert(Encoding.ASCII.GetString(header).StartsWith("Kaydara FBX Binary"),
                    "FBX must be binary: " + name);
                AssertEvidence(evidence, repoRoot, "assets/civis-modern-props/models/" + name + ".fbx");

                foreach (string channel in new[] { "albedo", "normal", "mask" })
                {
                    string png = Path.Combine(repoRoot, "assets", "civis-modern-props", "textures", name + "_" + channel + ".png");
                    Assert(File.Exists(png), "Missing PNG: " + png);
                    byte[] pngHeader = new byte[8];
                    using (var stream = File.OpenRead(png))
                    {
                        Assert(stream.Read(pngHeader, 0, pngHeader.Length) == pngHeader.Length, "PNG too short: " + name);
                    }
                    Assert(pngHeader[0] == 137 && pngHeader[1] == 80 && pngHeader[2] == 78 && pngHeader[3] == 71,
                        "PNG signature invalid: " + name + "_" + channel);
                    AssertEvidence(evidence, repoRoot, "assets/civis-modern-props/textures/" + name + "_" + channel + ".png");
                }
            }
        }

        private static void AssertEvidence(string evidence, string repoRoot, string relativePath)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(Path.Combine(repoRoot, relativePath)))
            {
                string hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                Assert(evidence.Contains(relativePath), "LICENSE-EVIDENCE missing path: " + relativePath);
                Assert(evidence.Contains(hash), "LICENSE-EVIDENCE missing SHA-256 for: " + relativePath);
            }
        }

        private static void VerifyRegistry(string registry)
        {
            Assert(registry.Contains("SGModAPI.LoadMesh(path)"), "Registry must use SGModAPI.LoadMesh");
            Assert(registry.Contains("SGModAPI.LoadTexture(path)"), "Registry must use SGModAPI.LoadTexture");
            Assert(registry.Contains("_NORMALMAP"), "Registry must set _NORMALMAP keyword");
            Assert(registry.Contains("_MASKMAP"), "Registry must set _MASKMAP keyword");
            Assert(registry.Contains("Object.Destroy(_ownedMaterials[i])"), "Registry must destroy owned materials");
            Assert(registry.Contains("GetPatrolMesh(PatrolEntityKind kind)"), "Registry must integrate patrol kinds");
            Assert(registry.Contains("GetFortificationMesh(string structureId)"), "Registry must integrate fortifications");
        }

        private static void VerifyProps(string repoRoot)
        {
            foreach (string prop in FortificationProps)
            {
                string path = Path.Combine(repoRoot, "Source", prop + ".json");
                Assert(File.Exists(path), "Missing prop build input: " + path);
                string text = File.ReadAllText(path);
                Assert(text.Contains("\"category\": \"prop\""), "Prop category invalid: " + prop);
                Assert(text.Contains("\"key\": \"mesh\""), "Prop mesh key missing: " + prop);
            }
        }

        private static string[] ReadNames(string registryPath)
        {
            string text = File.ReadAllText(registryPath);
            int start = text.IndexOf("AssetNames =", StringComparison.Ordinal);
            Assert(start >= 0, "AssetNames not found in registry");
            int open = text.IndexOf('{', start);
            int close = text.IndexOf('}', open);
            var names = new System.Collections.Generic.List<string>();
            foreach (string piece in text.Substring(open + 1, close - open - 1).Split(','))
            {
                string token = piece.Trim().Trim('"');
                if (token.StartsWith("civis_", StringComparison.Ordinal)) names.Add(token);
            }
            return names.ToArray();
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
