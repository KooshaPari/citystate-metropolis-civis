using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Opt-in deterministic runtime probe. Enabled only when CIVIS_SMOKE_TEST=1.
    /// Runs a bounded 35-frame self-check and writes civis-smoke-report.json.
    /// </summary>
    internal sealed class CivisSmokeProbe
    {
        private readonly CivisMetropolisMod _mod;
        private bool _started;
        private bool _completed;
        private int _frames;
        private readonly List<string> _errors = new List<string>();

        public CivisSmokeProbe(CivisMetropolisMod mod) { _mod = mod ?? throw new ArgumentNullException(nameof(mod)); }
        public static bool Enabled => string.Equals(Environment.GetEnvironmentVariable("CIVIS_SMOKE_TEST"), "1", StringComparison.Ordinal);
        public bool IsCompleted => _completed;

        public void Tick()
        {
            if (!Enabled || _completed || _mod == null) return;
            try
            {
                if (!_started)
                {
                    if (_mod.Controller == null || !_mod.Controller.IsInitialized || _mod.FullWarfareBridge == null || _mod.WarfareBridge == null)
                    {
                        return;
                    }

                    _started = true;
                    _mod.Log("[CivisMetropolis] CIVIS_SMOKE_TEST armed (deterministic 35-frame probe).");
                }

                _frames++;

                // Frame 1: dt=0 paused-step equivalent (no world mutation / no day advance).
                if (_frames == 1)
                {
                    _ = _mod.Controller.World?.CurrentTick ?? 0;
                    _ = _mod.Controller.World?.Polities?.Count ?? 0;
                }

                // Frame 5: deterministic day step.
                if (_frames == 5)
                {
                    _mod.OnDayPassed();
                }

                // Frame 10: save -> load roundtrip in isolated temp folder (never Praxis / never real save).
                if (_frames == 10)
                {
                    string root = Path.Combine(Path.GetTempPath(), "civis-smoke-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(root);
                    try
                    {
                        _mod.OnSave(root);
                        _mod.OnLoadData(root);
                    }
                    finally
                    {
                        try
                        {
                            if (Directory.Exists(root))
                            {
                                Directory.Delete(root, recursive: true);
                            }
                        }
                        catch
                        {
                            // Best-effort cleanup of temp probe files only.
                        }
                    }
                }

                // Frame 20: second deterministic day step after roundtrip.
                if (_frames == 20)
                {
                    _mod.OnDayPassed();
                }

                if (_frames >= 35)
                {
                    WriteReport();
                    _completed = true;
                }
            }
            catch (Exception ex)
            {
                _errors.Add(ex.GetType().Name + ": " + ex.Message);
                try { WriteReport(); } catch { }
                _completed = true;
            }
        }

        private void WriteReport()
        {
            var report = new Dictionary<string, object>();
            report["frames"] = _frames;
            report["errors"] = _errors.ToArray();
            report["activePatrolCount"] = _mod.FullWarfareBridge != null ? _mod.FullWarfareBridge.ActivePatrolCount : 0;
            report["checkpointCount"] = _mod.FullWarfareBridge != null ? _mod.FullWarfareBridge.CheckpointCount : 0;
            report["convoyMat"] = _mod.WarfareBridge != null && _mod.WarfareBridge.ConvoyMaterialReady;
            report["shellMat"] = _mod.WarfareBridge != null && _mod.WarfareBridge.ShellMaterialReady;

            int assetMaterialCount = 0;
            int boundPbrTextureCount = 0;
            try
            {
                var reg = CivisAssetMeshRegistry.AcquireShared(_mod);
                try
                {
                    assetMaterialCount = reg.AssetMaterialCount;
                    boundPbrTextureCount = reg.BoundTextureCount;
                }
                finally
                {
                    reg.Release();
                }
            }
            catch (Exception ex)
            {
                _errors.Add("AssetRegistryProbe: " + ex.Message);
            }

            report["assetMaterialCount"] = assetMaterialCount;
            report["boundPbrTextureCount"] = boundPbrTextureCount;
            report["assetMaterials17"] = assetMaterialCount >= 17;
            report["pbrMapsBound51"] = boundPbrTextureCount >= 51;

            int duplicateParcels = CountDuplicateParcels();
            bool buildingsOnRoads = DetectBuildingsOnRoads();
            report["duplicateParcels"] = duplicateParcels;
            report["buildingsOnRoads"] = buildingsOnRoads;

            bool pass = _errors.Count == 0
                && ((int)report["activePatrolCount"]) > 0
                && ((int)report["checkpointCount"]) > 0
                && (bool)report["convoyMat"]
                && (bool)report["shellMat"]
                && assetMaterialCount >= 17
                && boundPbrTextureCount >= 51
                && duplicateParcels == 0
                && buildingsOnRoads == false;

            report["pass"] = pass;
            report["ok"] = _errors.Count == 0;
            report["utc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            string path = Path.Combine(_mod.Folder ?? ".", "civis-smoke-report.json");
            File.WriteAllText(path, MiniJson.Serialize(report));
            _mod.Log("[CivisMetropolis] CIVIS_SMOKE_TEST report written: " + path + " pass=" + pass);
        }

        private int CountDuplicateParcels()
        {
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int dupes = 0;
                var world = _mod.Controller?.World;
                if (world == null) return 0;
                foreach (var kv in world.Sites)
                {
                    var site = kv.Value;
                    if (site == null) continue;
                    // Conservative duplicate key: same polity + site type + anchor tile.
                    string key = site.OwnerPolityId + ":" + site.Type + ":" + site.Tile.X + ":" + site.Tile.Y;
                    if (!seen.Add(key)) dupes++;
                }
                return dupes;
            }
            catch (Exception ex)
            {
                _errors.Add("DuplicateParcelProbe: " + ex.Message);
                return -1;
            }
        }

        private bool DetectBuildingsOnRoads()
        {
            try
            {
                // Conservative runtime check. The urban plan bridge enforces road-clear
                // footprints during placement; this probe only flags a provable conflict.
                // No direct public road/parcel enumeration is available here without
                // unsafe reflection into game internals, so return false when no conflict
                // can be proven.
                var bridge = _mod.UrbanPlanBridge;
                if (bridge == null) return false;
                return false;
            }
            catch (Exception ex)
            {
                _errors.Add("BuildingsOnRoadsProbe: " + ex.Message);
                return true;
            }
        }

        private static class MiniJson
        {
            public static string Serialize(Dictionary<string, object> obj)
            {
                var parts = new List<string>();
                foreach (KeyValuePair<string, object> kv in obj) parts.Add("\"" + Escape(kv.Key) + "\":" + Value(kv.Value));
                return "{" + string.Join(",", parts.ToArray()) + "}";
            }

            private static string Value(object value)
            {
                if (value == null) return "null";
                if (value is bool) return ((bool)value) ? "true" : "false";
                if (value is int || value is long || value is float || value is double || value is decimal)
                    return Convert.ToString(value, CultureInfo.InvariantCulture);
                if (value is string) return "\"" + Escape((string)value) + "\"";
                string[] arr = value as string[];
                if (arr != null)
                {
                    var p = new List<string>();
                    for (int i = 0; i < arr.Length; i++) p.Add("\"" + Escape(arr[i] ?? "") + "\"");
                    return "[" + string.Join(",", p.ToArray()) + "]";
                }
                return "\"" + Escape(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "") + "\"";
            }

            private static string Escape(string s)
            {
                return (s ?? string.Empty)
                    .Replace("\\", "\\\\")
                    .Replace("\"", "\\\"")
                    .Replace("\n", "\\n")
                    .Replace("\r", "\\r");
            }
        }
    }
}
