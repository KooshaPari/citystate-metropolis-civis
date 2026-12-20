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

        // One registry per scene/mod folder. Bridges acquire it and call Release() in
        // Dispose so the final owner destroys every loaded mesh, texture and material.
        private static CivisAssetMeshRegistry _shared;
        private static string _sharedFolder;
        private static int _sharedRefs;

        private readonly CivisMetropolisMod _mod;
        private readonly string _modFolder;
        private readonly Dictionary<string, Mesh> _meshes = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Material> _assetMaterials =
            new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Material> _assetPlayerMaterials =
            new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private readonly List<string> _fallbacks = new List<string>();
        private readonly HashSet<string> _loggedTemplateColorBindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;
        private int _refs;

        public int LoadedMeshCount => _meshes.Count;
        public int LoadedTextureCount => _textures.Count;
        public int FallbackCount => _fallbacks.Count;
        public IReadOnlyList<string> Fallbacks => _fallbacks;
        public int AssetMaterialCount => _assetMaterials.Count;
        /// <summary>Texture-map bindings across the 17 per-asset AI materials (17 x 3 = 51 when healthy).</summary>
        public int BoundTextureCount => CountDistinctBoundTextures();
        public Material PlayerMaterial { get; private set; }
        public Material AiMaterial { get; private set; }

        public CivisAssetMeshRegistry(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
            _modFolder = mod.Folder ?? string.Empty;
        }

        /// <summary>
        /// Returns the one registry shared by all bridges in the current scene. The first
        /// caller loads all 17 packs; each caller must pair its acquire with Release().
        /// </summary>
        public static CivisAssetMeshRegistry AcquireShared(CivisMetropolisMod mod)
        {
            if (mod == null)
            {
                throw new ArgumentNullException(nameof(mod));
            }

            string folder = mod.Folder ?? string.Empty;
            if (_shared != null && !string.Equals(_sharedFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                // A different save/mod folder means a different scene. Drop the old scene's
                // resources before loading the new scene's pack.
                _shared.Dispose();
                _shared = null;
                _sharedRefs = 0;
            }

            if (_shared == null || _shared._disposed)
            {
                _shared = new CivisAssetMeshRegistry(mod);
                _sharedFolder = folder;
                _sharedRefs = 0;
                _shared.LoadAll();
            }

            _shared._refs++;
            _sharedRefs++;
            return _shared;
        }

        /// <summary>Releases one shared reference. The last release destroys all assets.</summary>
        public void Release()
        {
            if (_disposed)
            {
                return;
            }

            if (_refs > 0)
            {
                _refs--;
            }
            if (_sharedRefs > 0)
            {
                _sharedRefs--;
            }
            if (!ReferenceEquals(this, _shared) || _refs > 0)
            {
                return;
            }

            _shared = null;
            _sharedFolder = null;
            _sharedRefs = 0;
            Dispose();
        }

        /// <summary>
        /// Loads and disposes a temporary registry at mod boot so Player.log records the
        /// authoritative 17/17 mesh and 51/51 texture count without waiting for a city.
        /// </summary>
        public static bool VerifyAtBoot(CivisMetropolisMod mod)
        {
            var registry = new CivisAssetMeshRegistry(mod);
            bool ok = registry.LoadAll(createMaterials: true);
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
                + " textures, " + AssetMaterialCount + " per-asset materials, fallbacks=" + FallbackCount + ".";
            if (createMaterials)
            {
                int bound = BoundTextureCount;
                report += " Bound PBR textures: " + bound + "/" + (RequiredCount * 3)
                    + " across " + _assetMaterials.Count + " per-asset materials.";
                if (bound != RequiredCount * 3)
                {
                    report += " PBR_BINDING_FAULT: expected " + (RequiredCount * 3) + " bound texture maps.";
                }
            }
            if (FallbackCount == 0)
            {
                _mod.Log(LogPrefix + report);
            }
            else
            {
                _mod.LogWarning(LogPrefix + report + " Names: " + string.Join(", ", _fallbacks));
            }

            bool pbrOk = !createMaterials || BoundTextureCount == RequiredCount * 3;
            return LoadedMeshCount == RequiredCount && FallbackCount == 0 && pbrOk;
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

        /// <summary>AI-tinted material bound to one asset's own albedo/normal/mask maps.</summary>
        public Material GetAssetMaterial(string assetName)
        {
            Material mat;
            return _assetMaterials.TryGetValue(assetName, out mat) ? mat : AiMaterial;
        }

        /// <summary>Player-tinted material bound to one asset's own albedo/normal/mask maps.</summary>
        public Material GetAssetMaterial(string assetName, bool player)
        {
            if (!player)
            {
                return GetAssetMaterial(assetName);
            }

            Material mat;
            return _assetPlayerMaterials.TryGetValue(assetName, out mat) ? mat : PlayerMaterial;
        }

        /// <summary>Material matching a patrol entity's mesh, tinted by actual polity ownership.</summary>
        public Material GetPatrolMaterial(PatrolEntityKind kind, bool player)
        {
            string assetName;
            switch (kind)
            {
                case PatrolEntityKind.InfantryFireteam: assetName = "civis_infantry"; break;
                case PatrolEntityKind.Mrap:
                case PatrolEntityKind.SupplyTruck: assetName = "civis_mrap"; break;
                case PatrolEntityKind.Ifv: assetName = "civis_ifv"; break;
                case PatrolEntityKind.Mbt: assetName = "civis_mbt"; break;
                case PatrolEntityKind.CapFighter: assetName = "civis_jet"; break;
                case PatrolEntityKind.ReconUav: assetName = "civis_fpv_drone"; break;
                case PatrolEntityKind.AttackHelicopter: assetName = "civis_helo"; break;
                case PatrolEntityKind.PatrolBoat: assetName = "civis_patrol_boat"; break;
                default: return GetMaterial(player);
            }

            return GetAssetMaterial(assetName, player);
        }

        private Mesh TryLoadMesh(string name)
        {
            string path = ResolveAssetPath("models", name + ".fbx");
            try
            {
                if (path == null)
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
            string path = ResolveAssetPath("textures", name + "_" + channel + ".png");
            try
            {
                if (path == null)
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

        /// <summary>
        /// Resolves the staged clean-room pack in either layout: the source tree keeps
        /// assets/civis-modern-props/{models,textures}, while deploy-mod.ps1 stages a flat
        /// assets/{models,textures}. The modern-props layout wins when both are present.
        /// </summary>
        private string ResolveAssetPath(string channel, string fileName)
        {
            string modern = Path.Combine(_modFolder, "assets", "civis-modern-props", channel, fileName);
            if (File.Exists(modern))
            {
                return modern;
            }

            string staged = Path.Combine(_modFolder, "assets", channel, fileName);
            return File.Exists(staged) ? staged : null;
        }

        private void CreateMaterials()
        {
            // construction uses the legacy _Tint shader and has no _BaseColorMap /
            // _NormalMap / _MaskMap properties, so its clones silently drop all 51 maps.
            // Props0 is the real HDRP/Lit material; Shader.Find is the last resort.
            Material template = Assets._ != null ? Assets._.Props0 : null;
            string templateName = "CivisCleanRoom_HdrpLitTemplate";
            if (template == null)
            {
                Shader litShader = Shader.Find("HDRP/Lit");
                if (litShader != null)
                {
                    template = new Material(litShader) { name = templateName };
                    _ownedMaterials.Add(template);
                }
            }

            if (template == null)
            {
                _mod.LogWarning(LogPrefix + "Clean-room HDRP/Lit material template unavailable; per-asset PBR materials skipped.");
                return;
            }

            LogTemplateColorBindingOnce(template, "Assets._.Props0/HDRP/Lit");

            PlayerMaterial = CreateMaterial(template, "CivisCleanRoom_Player", null, new Color(0.72f, 0.82f, 0.68f, 1f));
            AiMaterial = CreateMaterial(template, "CivisCleanRoom_AI", null, new Color(0.88f, 0.48f, 0.42f, 1f));

            // Every asset gets its own PBR material pair, bound to that asset's own three
            // textures. Nothing is hardcoded to civis_mbt any more.
            for (int i = 0; i < AssetNames.Length; i++)
            {
                string name = AssetNames[i];
                Material ai = CreateMaterial(template, "CivisCleanRoom_" + name + "_AI", name,
                    new Color(0.88f, 0.48f, 0.42f, 1f));
                Material player = CreateMaterial(template, "CivisCleanRoom_" + name + "_Player", name,
                    new Color(0.72f, 0.82f, 0.68f, 1f));
                _assetMaterials[name] = ai;
                _assetPlayerMaterials[name] = player;
            }
        }

        private int CountDistinctBoundTextures()
        {
            int count = 0;
            for (int i = 0; i < AssetNames.Length; i++)
            {
                Material mat = _assetMaterials.TryGetValue(AssetNames[i], out Material bound) ? bound : null;
                if (mat == null)
                {
                    continue;
                }

                // Guard HasProperty before GetTexture: Better Lit/Lit has no _BaseColorMap and
                // Unity logs a warning for every unconditional read (34x in Player.log).
                Texture albedo = null;
                if (mat.HasProperty("_BaseColorMap")) albedo = mat.GetTexture("_BaseColorMap");
                if (albedo == null && mat.HasProperty("_AlbedoMap")) albedo = mat.GetTexture("_AlbedoMap");
                if (albedo != null) count++;
                if (mat.GetTexture("_NormalMap") != null) count++;
                if (mat.GetTexture("_MaskMap") != null) count++;
            }

            return count;
        }

        private Material CreateMaterial(Material template, string name, string assetName, Color tint)
        {
            Material mat = new Material(template) { name = name, enableInstancing = true };

            // construction uses legacy _Tint; Props0/HDRP uses _BaseColor; legacy shaders fall
            // back to _Color. Binding diagnostics are emitted once per distinct template only.
            LogTemplateColorBindingOnce(mat, "cloned:" + template.name);

            // Game templates may be Better Lit/Lit, whose albedo property is _AlbedoMap.
            // HDRP/Lit uses _BaseColorMap; support both so 51/51 is real, not a counter trick.
            Texture2D albedo = assetName == null ? null : GetTexture(assetName, "albedo");
            Texture2D normal = assetName == null ? null : GetTexture(assetName, "normal");
            Texture2D mask = assetName == null ? null : GetTexture(assetName, "mask");
            if (!SetTexture(mat, "_BaseColorMap", albedo))
            {
                SetTexture(mat, "_AlbedoMap", albedo);
            }
            SetTexture(mat, "_NormalMap", normal);
            SetTexture(mat, "_MaskMap", mask);
            SetColor(mat, "_BaseColor", tint);
            mat.SetFloat("_Metallic", 0.18f);
            mat.SetFloat("_Smoothness", 0.42f);
            SetKeyword(mat, "_NORMALMAP", normal != null);
            SetKeyword(mat, "_MASKMAP", mask != null);

            // Older cloned templates may expose the construction shader's _Tint property.
            SetColor(mat, "_Tint", tint);
            SetColor(mat, "_Color", tint);

            _ownedMaterials.Add(mat);
            return mat;
        }

        private static bool SetTexture(Material mat, string property, Texture texture)
        {
            if (texture != null && mat.HasProperty(property))
            {
                mat.SetTexture(property, texture);
                return true;
            }
            return false;
        }

        private static void SetColor(Material mat, string property, Color color)
        {
            if (mat.HasProperty(property))
            {
                mat.SetColor(property, color);
            }
        }

        private void LogTemplateColorBindingOnce(Material template, string label)
        {
            if (template == null || string.IsNullOrEmpty(label))
            {
                return;
            }

            if (!_loggedTemplateColorBindings.Add(template.name ?? label))
            {
                return;
            }

            var bound = new List<string>();
            if (template.HasProperty("_BaseColor")) bound.Add("_BaseColor");
            if (template.HasProperty("_Tint")) bound.Add("_Tint");
            if (template.HasProperty("_Color")) bound.Add("_Color");
            _mod.Log(LogPrefix + "Shader tint binding template '" + template.name + "' (" + label + "): "
                + (bound.Count > 0 ? string.Join(", ", bound) : "none of _BaseColor/_Tint/_Color"));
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

            // Loaded meshes and textures are our GPU allocations too. Built-in fallback
            // meshes are engine-owned; Destroy on them is a harmless no-op in practice but
            // is avoided explicitly by destroying only names we loaded through SGModAPI.
            foreach (KeyValuePair<string, Mesh> entry in _meshes)
            {
                if (entry.Value != null && !IsBuiltinFallback(entry.Key, entry.Value))
                {
                    try { UnityEngine.Object.Destroy(entry.Value); } catch { }
                }
            }
            foreach (KeyValuePair<string, Texture2D> entry in _textures)
            {
                if (entry.Value != null)
                {
                    try { UnityEngine.Object.Destroy(entry.Value); } catch { }
                }
            }

            _ownedMaterials.Clear();
            _assetMaterials.Clear();
            _assetPlayerMaterials.Clear();
            _meshes.Clear();
            _textures.Clear();
            PlayerMaterial = null;
            AiMaterial = null;
        }

        private static bool IsBuiltinFallback(string assetName, Mesh mesh)
        {
            string fallback;
            if (!FallbackMeshes.TryGetValue(assetName, out fallback))
            {
                return false;
            }
            string builtinName = "Civis_" + assetName;
            return !string.Equals(mesh.name, builtinName, StringComparison.Ordinal);
        }
    }
}
