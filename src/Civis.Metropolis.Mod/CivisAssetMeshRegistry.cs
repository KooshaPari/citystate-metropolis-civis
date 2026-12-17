using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter.Patrols;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Owns the clean-room CC0 mesh/texture pack staged under
    /// &lt;ModFolder&gt;/assets/models and /assets/textures. Loads through SGModAPI
    /// (never Shader.Find), clones a game HDRP material, and reports a named
    /// fallback instead of pretending a missing asset is healthy.
    /// </summary>
    public sealed class CivisAssetMeshRegistry : IDisposable
    {
        public const string LogPrefix = "[CivisMetropolis] ";
        public const int RequiredCount = 17;

        public static readonly string[] AssetNames =
        {
            "civis_mbt", "civis_ifv", "civis_spg", "civis_himars", "civis_sam",
            "civis_mrap", "civis_infantry", "civis_fpv_drone", "civis_helo",
            "civis_jet", "civis_patrol_boat", "civis_guard_tower",
            "civis_perimeter_wall", "civis_border_checkpoint", "civis_radar_dish",
            "civis_bunker", "civis_dragons_teeth"
        };

        private static readonly Dictionary<string, string> FallbackMeshes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "civis_mbt", "Cube.fbx" }, { "civis_ifv", "Cube.fbx" },
                { "civis_spg", "Cube.fbx" }, { "civis_himars", "Cube.fbx" },
                { "civis_sam", "Cube.fbx" }, { "civis_mrap", "Cube.fbx" },
                { "civis_infantry", "Cube.fbx" }, { "civis_fpv_drone", "Cube.fbx" },
                { "civis_helo", "Cube.fbx" }, { "civis_jet", "Cube.fbx" },
                { "civis_patrol_boat", "Cube.fbx" }, { "civis_guard_tower", "Cube.fbx" },
                { "civis_perimeter_wall", "Cube.fbx" }, { "civis_border_checkpoint", "Cube.fbx" },
                { "civis_radar_dish", "Cube.fbx" }, { "civis_bunker", "Cube.fbx" },
                { "civis_dragons_teeth", "Cube.fbx" }
            };

        private readonly CivisMetropolisMod _mod;
        private readonly string _modFolder;
        private readonly Dictionary<string, Mesh> _meshes = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private readonly List<string> _fallbacks = new List<string>();
        private bool _disposed;

        public int LoadedMeshCount => _meshes.Count;
        public int LoadedTextureCount => _textures.Count;
        public int FallbackCount => _fallbacks.Count;
        public IReadOnlyList<string> Fallbacks => _fallbacks;
        public Material PlayerMaterial { get; private set; }
        public Material AiMaterial { get; private set; }

        public CivisAssetMeshRegistry(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
            _modFolder = mod.Folder ?? string.Empty;
        }

        /// <summary>
        /// Loads and disposes a temporary registry at mod boot so Player.log records the
        /// authoritative 17/17 mesh and 51/51 texture count without waiting for a city.
        /// </summary>
        public static bool VerifyAtBoot(CivisMetropolisMod mod)
        {
            var registry = new CivisAssetMeshRegistry(mod);
            bool ok = registry.LoadAll(createMaterials: false);
            registry.Dispose();
            return ok;
        }

        /// <summary>Loads all 17 packs; returns true only when every mesh and texture loaded.</summary>
        public bool LoadAll(bool createMaterials = true)
        {
            if (_disposed)
            {
                return false;
            }

            _fallbacks.Clear();
            for (int i = 0; i < AssetNames.Length; i++)
            {
                string name = AssetNames[i];
                Mesh mesh = TryLoadMesh(name);
                if (mesh == null)
                {
                    mesh = Resources.GetBuiltinResource<Mesh>(FallbackMeshes[name]);
                    if (mesh != null)
                    {
                        _fallbacks.Add(name);
                    }
                }

                if (mesh != null)
                {
                    _meshes[name] = mesh;
                }

                TryLoadTexture(name, "albedo");
                TryLoadTexture(name, "normal");
                TryLoadTexture(name, "mask");
            }

            if (createMaterials)
            {
                CreateMaterials();
            }
            string report = "Clean-room assets loaded: " + LoadedMeshCount + "/" + RequiredCount
                + " meshes, " + LoadedTextureCount + "/" + (RequiredCount * 3)
                + " textures, fallbacks=" + FallbackCount + ".";
            if (FallbackCount == 0)
            {
                _mod.Log(LogPrefix + report);
            }
            else
            {
                _mod.LogWarning(LogPrefix + report + " Names: " + string.Join(", ", _fallbacks));
            }

            return LoadedMeshCount == RequiredCount && FallbackCount == 0;
        }

        public Mesh GetMesh(string assetName)
        {
            Mesh mesh;
            return _meshes.TryGetValue(assetName, out mesh) ? mesh : null;
        }

        public Texture2D GetTexture(string assetName, string channel)
        {
            Texture2D texture;
            return _textures.TryGetValue(assetName + "_" + channel, out texture) ? texture : null;
        }

        /// <summary>Main Battle Tank mesh used by the existing unit bucket; null means keep its cube.</summary>
        public Mesh PrimaryUnitMesh => GetMesh("civis_mbt");

        /// <summary>Patrol mesh matching a patrol entity; null means keep the existing cube.</summary>
        public Mesh GetPatrolMesh(PatrolEntityKind kind)
        {
            switch (kind)
            {
                case PatrolEntityKind.InfantryFireteam: return GetMesh("civis_infantry");
                case PatrolEntityKind.Mrap: return GetMesh("civis_mrap");
                case PatrolEntityKind.Ifv: return GetMesh("civis_ifv");
                case PatrolEntityKind.Mbt: return GetMesh("civis_mbt");
                case PatrolEntityKind.SupplyTruck: return GetMesh("civis_mrap");
                case PatrolEntityKind.CapFighter: return GetMesh("civis_jet");
                case PatrolEntityKind.ReconUav: return GetMesh("civis_fpv_drone");
                case PatrolEntityKind.AttackHelicopter: return GetMesh("civis_helo");
                case PatrolEntityKind.PatrolBoat: return GetMesh("civis_patrol_boat");
                default: return null;
            }
        }

        public Mesh GetFortificationMesh(string structureId)
        {
            if (string.IsNullOrEmpty(structureId))
            {
                return null;
            }

            if (structureId.IndexOf("GuardTower", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_guard_tower");
            if (structureId.IndexOf("PerimeterWall", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_perimeter_wall");
            if (structureId.IndexOf("Checkpoint", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_border_checkpoint");
            if (structureId.IndexOf("Radar", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_radar_dish");
            if (structureId.IndexOf("Bunker", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_bunker");
            if (structureId.IndexOf("DragonsTeeth", StringComparison.OrdinalIgnoreCase) >= 0) return GetMesh("civis_dragons_teeth");
            return null;
        }

        public Material GetMaterial(bool player)
        {
            return player ? PlayerMaterial : AiMaterial;
        }

        private Mesh TryLoadMesh(string name)
        {
            string path = Path.Combine(_modFolder, "assets", "models", name + ".fbx");
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                Mesh mesh = SGModAPI.LoadMesh(path);
                if (mesh != null)
                {
                    mesh.name = "Civis_" + name;
                }

                return mesh;
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Clean-room mesh load failed for " + name + ": " + ex.Message);
                return null;
            }
        }

        private void TryLoadTexture(string name, string channel)
        {
            string path = Path.Combine(_modFolder, "assets", "textures", name + "_" + channel + ".png");
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                Texture2D texture = SGModAPI.LoadTexture(path) as Texture2D;
                if (texture != null)
                {
                    texture.name = "Civis_" + name + "_" + channel;
                    _textures[name + "_" + channel] = texture;
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning(LogPrefix + "Clean-room texture load failed for " + name + "_" + channel + ": " + ex.Message);
            }
        }

        private void CreateMaterials()
        {
            Material template = Assets._ != null ? Assets._.construction : null;
            if (template == null)
            {
                _mod.LogWarning(LogPrefix + "Clean-room material template unavailable; shader fallback active.");
                return;
            }

            PlayerMaterial = CreateMaterial(template, "CivisCleanRoom_Player", new Color(0.72f, 0.82f, 0.68f, 1f));
            AiMaterial = CreateMaterial(template, "CivisCleanRoom_AI", new Color(0.88f, 0.48f, 0.42f, 1f));
        }

        private Material CreateMaterial(Material template, string name, Color tint)
        {
            Material mat = new Material(template) { name = name, enableInstancing = true };

            // HDRP/Lit keywords and maps. Missing maps simply leave the keyword off.
            Texture2D albedo = GetTexture("civis_mbt", "albedo");
            Texture2D normal = GetTexture("civis_mbt", "normal");
            Texture2D mask = GetTexture("civis_mbt", "mask");
            SetTexture(mat, "_BaseColorMap", albedo);
            SetTexture(mat, "_NormalMap", normal);
            SetTexture(mat, "_MaskMap", mask);
            mat.SetColor("_BaseColor", tint);
            mat.SetFloat("_Metallic", 0.18f);
            mat.SetFloat("_Smoothness", 0.42f);
            SetKeyword(mat, "_NORMALMAP", normal != null);
            SetKeyword(mat, "_MASKMAP", mask != null);

            // Older cloned templates may expose the construction shader's _Tint property.
            if (mat.HasProperty("_Tint"))
            {
                mat.SetColor("_Tint", tint);
            }

            _ownedMaterials.Add(mat);
            return mat;
        }

        private static void SetTexture(Material mat, string property, Texture texture)
        {
            if (texture != null && mat.HasProperty(property))
            {
                mat.SetTexture(property, texture);
            }
        }

        private static void SetKeyword(Material mat, string keyword, bool enabled)
        {
            if (enabled)
            {
                mat.EnableKeyword(keyword);
            }
            else
            {
                mat.DisableKeyword(keyword);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                try { UnityEngine.Object.Destroy(_ownedMaterials[i]); } catch { }
            }

            _ownedMaterials.Clear();
            _meshes.Clear();
            _textures.Clear();
            PlayerMaterial = null;
            AiMaterial = null;
        }
    }
}
