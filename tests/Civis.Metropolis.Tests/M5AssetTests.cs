using System;
using System.Collections.Generic;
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
            string buckets = File.ReadAllText(Path.Combine(repoRoot, "src", "Civis.Metropolis.Mod", "PatrolRenderBuckets.cs"));
            run("M5_CleanRoomAssetPack_AllMeshesTexturesAndHashes", () => VerifyAssets(repoRoot, evidence));
            run("M5_AssetRegistry_UsesSgModApiAndDisposesResources", () => VerifyRegistry(registry));
            run("M5_AssetMaterials_PerAssetPbrBinding", () => VerifyPerAssetMaterialBinding(repoRoot, registry));
            run("M5_PatrolRendering_UsesPolityOwnershipForTint", () => VerifyPatrolPolityTinting(buckets));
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

        /// <summary>
        /// Every one of the 17 assets must bind its OWN albedo/normal/mask textures through a
        /// distinct AI/player material pair. The public lookup APIs AssetMaterialCount,
        /// GetAssetMaterial(assetName), GetAssetMaterial(assetName, player) and
        /// GetPatrolMaterial(kind, player) must all exist, and no material may be hardcoded
        /// to civis_mbt textures.
        /// </summary>
        private static void VerifyPerAssetMaterialBinding(string repoRoot, string registry)
        {
            // Public material lookup surface, asserted by exact signature.
            Assert(registry.Contains("public int AssetMaterialCount => _assetMaterials.Count;"),
                "Registry must expose AssetMaterialCount for per-asset material pairs");
            Assert(registry.Contains("public Material GetAssetMaterial(string assetName)"),
                "Registry must expose GetAssetMaterial(assetName) for AI per-asset material");
            Assert(registry.Contains("public Material GetAssetMaterial(string assetName, bool player)"),
                "Registry must expose GetAssetMaterial(assetName, player) for owner tinting");
            Assert(registry.Contains("public Material GetPatrolMaterial(PatrolEntityKind kind, bool player)"),
                "Registry must expose GetPatrolMaterial(kind, player) for patrol owner tinting");
            Assert(registry.Contains("private readonly Dictionary<string, Material> _assetPlayerMaterials"),
                "Registry must keep player per-asset materials in a separate dictionary");

            // The material factory resolves all three maps through its own assetName.
            Assert(registry.Contains("string name, string assetName, Color tint"),
                "CreateMaterial must take an assetName so each asset binds its own maps");
            Assert(registry.Contains("Texture2D albedo = assetName == null ? null : GetTexture(assetName, \"albedo\");"),
                "Albedo must be resolved from the material's own assetName");
            Assert(registry.Contains("Texture2D normal = assetName == null ? null : GetTexture(assetName, \"normal\");"),
                "Normal must be resolved from the material's own assetName");
            Assert(registry.Contains("Texture2D mask = assetName == null ? null : GetTexture(assetName, \"mask\");"),
                "Mask must be resolved from the material's own assetName");
            Assert(!registry.Contains("GetTexture(\"civis_mbt\""),
                "Materials must not be hardcoded to civis_mbt textures");

            Assert(registry.Contains("SetTexture(mat, \"_BaseColorMap\", albedo)"),
                "Per-asset albedo must bind to _BaseColorMap");
            Assert(registry.Contains("SetTexture(mat, \"_NormalMap\", normal)"),
                "Per-asset normal must bind to _NormalMap");
            Assert(registry.Contains("SetTexture(mat, \"_MaskMap\", mask)"),
                "Per-asset mask must bind to _MaskMap");
            Assert(registry.Contains("SetKeyword(mat, \"_NORMALMAP\", normal != null)"),
                "Normal keyword must follow the asset's own normal texture");
            Assert(registry.Contains("SetKeyword(mat, \"_MASKMAP\", mask != null)"),
                "Mask keyword must follow the asset's own mask texture");

            // One AI plus one player material for every AssetNames entry, keyed by that name.
            Assert(registry.Contains("for (int i = 0; i < AssetNames.Length; i++)"),
                "CreateMaterials must create materials for every asset name");
            Assert(registry.Contains("string name = AssetNames[i];"),
                "Material loop must use the current asset name");
            Assert(registry.Contains("Material ai = CreateMaterial(template, \"CivisCleanRoom_\" + name + \"_AI\", name,"),
                "AI material must be built from and named for its own asset");
            Assert(registry.Contains("Material player = CreateMaterial(template, \"CivisCleanRoom_\" + name + \"_Player\", name,"),
                "Player material must be built from and named for its own asset");
            Assert(registry.Contains("_assetMaterials[name] = ai;"),
                "AI per-asset material must be stored under its own asset name");
            Assert(registry.Contains("_assetPlayerMaterials[name] = player;"),
                "Player per-asset material must be stored under its own asset name");
            Assert(registry.Contains("AssetMaterialCount + \" per-asset materials, fallbacks=\""),
                "Boot report must publish the per-asset material count");

            // Patrol material lookup forwards ownership to the per-asset material map and
            // resolves several distinct assets, not one hardcoded civis_mbt material.
            string patrolMaterialBody = ExtractMethodBody(registry,
                "public Material GetPatrolMaterial(PatrolEntityKind kind, bool player)");
            Assert(patrolMaterialBody.Contains("return GetAssetMaterial(assetName, player);"),
                "GetPatrolMaterial must resolve through the owner-aware per-asset material");
            Assert(patrolMaterialBody.Contains("return GetMaterial(player);"),
                "Unknown patrol kinds must fall back to owner-tinted generic materials");
            Assert(CountDistinctAssetAssignments(patrolMaterialBody) >= 8,
                "GetPatrolMaterial must map patrol kinds to at least 8 distinct per-asset materials");

            // 17 unique asset names times 3 channels gives 51 staged textures, each named
            // from its own asset, so no pair can silently share a civis_mbt map set.
            string[] names = ReadNames(Path.Combine(repoRoot, "src", "Civis.Metropolis.Mod", "CivisAssetMeshRegistry.cs"));
            Assert(names.Length == 17, "Expected exactly 17 assets for per-asset materials, got " + names.Length);
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                Assert(unique.Add(name), "Duplicate asset name breaks distinct material pairs: " + name);
                foreach (string channel in new[] { "albedo", "normal", "mask" })
                {
                    string png = Path.Combine(repoRoot, "assets", "civis-modern-props", "textures", name + "_" + channel + ".png");
                    Assert(File.Exists(png), "Missing per-asset texture: " + png);
                }
            }
            Assert(unique.Count == 17, "Expected 17 distinct asset names, got " + unique.Count);
        }

        /// <summary>
        /// Patrol tint must follow actual polity ownership, not entity kind. The bucket
        /// accepts a PatrolRenderTransform carrying PolityId, splits instances by owner,
        /// and Flush selects the material through GetPatrolMaterial(kind, isPlayer).
        /// </summary>
        private static void VerifyPatrolPolityTinting(string buckets)
        {
            Assert(buckets.Contains("internal void Add(in PatrolRenderTransform transform)"),
                "Bucket must accept a patrol transform carrying real PolityId");
            string transformAddBody = ExtractMethodBody(buckets, "internal void Add(in PatrolRenderTransform transform)");
            Assert(transformAddBody.Contains("new Vector3(transform.X, transform.Y, transform.Z)"),
                "Transform add must build its matrix from the patrol's own position");
            Assert(transformAddBody.Contains("transform.YawRad") && transformAddBody.Contains("transform.BankRad"),
                "Transform add must use the patrol's own orientation");
            Assert(transformAddBody.Contains("transform.EntityKind"),
                "Transform add must keep the patrol's own entity kind");
            Assert(transformAddBody.Contains("transform.PolityId == LivingWorldController.PlayerPolityId"),
                "Ownership must be derived from the patrol's PolityId");

            Assert(buckets.Contains("internal void Add(PatrolEntityKind kind, Matrix4x4 matrix, bool isPlayer)"),
                "Bucket must expose an explicit ownership overload");
            Assert(buckets.Contains("internal void Add(PatrolEntityKind kind, Matrix4x4 matrix)"),
                "Legacy two-argument Add must remain for compilation");
            string explicitAddBody = ExtractMethodBody(buckets,
                "internal void Add(PatrolEntityKind kind, Matrix4x4 matrix, bool isPlayer)");
            Assert(explicitAddBody.Contains("int[] counts = isPlayer ? _playerCounts : _counts;"),
                "Instance counts must split by player/AI ownership");
            Assert(explicitAddBody.Contains("Dictionary<PatrolEntityKind, Matrix4x4[]> buckets = isPlayer ? _playerMatrices : _matrices;"),
                "Instance matrices must split by player/AI ownership");
            Assert(buckets.Contains("_playerMatrices"), "Bucket must keep separate player matrices");
            Assert(buckets.Contains("_playerCounts"), "Bucket must keep separate player counts");

            string flushBody = ExtractMethodBody(buckets, "internal void Flush(RenderParams baseParams)");
            Assert(flushBody.Contains("bool isPlayer = owner == 1;"),
                "Flush must iterate both player and AI owner buckets");
            Assert(flushBody.Contains("_registry.GetPatrolMaterial(kind, isPlayer)"),
                "Flush must choose material by polity ownership, not entity kind");
            Assert(flushBody.Contains("rp.material = material;"),
                "Flush must bind the ownership-tinted material to render params");
            Assert(flushBody.Contains("Graphics.RenderMeshInstanced(in rp, mesh, 0, bucket, counts[i]);"),
                "Flush must render each ownership split with its own bucket");
            Assert(!buckets.Contains("kind == PatrolEntityKind.InfantryFireteam"),
                "Patrol tint must not be inferred from entity kind");
        }

        private static string ExtractMethodBody(string text, string signature)
        {
            int start = text.IndexOf(signature, StringComparison.Ordinal);
            Assert(start >= 0, "Missing method signature: " + signature);
            int open = text.IndexOf('{', start + signature.Length);
            Assert(open >= 0, "Missing body for method: " + signature);
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return text.Substring(open + 1, i - open - 1);
                    }
                }
            }
            throw new InvalidOperationException("Unbalanced body for method: " + signature);
        }

        private static int CountDistinctAssetAssignments(string body)
        {
            const string marker = "assetName = \"";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            while (index < body.Length)
            {
                int start = body.IndexOf(marker, index, StringComparison.Ordinal);
                if (start < 0)
                {
                    break;
                }
                start += marker.Length;
                int end = body.IndexOf('"', start);
                Assert(end > start, "Malformed assetName assignment in GetPatrolMaterial");
                names.Add(body.Substring(start, end - start));
                index = end + 1;
            }
            return names.Count;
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
