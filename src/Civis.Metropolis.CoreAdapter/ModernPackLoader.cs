using System;
using System.Collections.Generic;
using System.IO;

namespace Civis.Metropolis.CoreAdapter
{
    public sealed class PackValidationException : InvalidOperationException
    {
        public PackValidationException(string message) : base(message)
        {
        }

        public PackValidationException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    public sealed class UnitArchetypeDefinition
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string EraTag { get; set; } = string.Empty;
        public int MaxHealth { get; set; }
        public int Firepower { get; set; }
        public int RangeMeters { get; set; }
        public int SpeedKph { get; set; }
        public long UpkeepMinor { get; set; }
        public int SupplyConsumption { get; set; }
    }

    public sealed class PolityArchetypeDefinition
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string DefaultPosture { get; set; } = "neutral";
        public int AggressionBp { get; set; }
        public int TradeBiasBp { get; set; }
        public string ColorHex { get; set; } = "#2B6CB0";
    }

    public sealed class ModernDataPack
    {
        public string PackId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Era { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public bool WorkshopSafe { get; set; }
        public bool OverrideApplied { get; set; }
        public string OverridePackId { get; set; } = string.Empty;
        public string OverrideSearchRelativePath { get; set; } = "pack-override.json";
        public IReadOnlyList<UnitArchetypeDefinition> Units { get; set; } = Array.Empty<UnitArchetypeDefinition>();
        public IReadOnlyList<PolityArchetypeDefinition> PolityArchetypes { get; set; } = Array.Empty<PolityArchetypeDefinition>();
    }

    /// <summary>
    /// Fail-closed loader for data/packs/modern-default/pack.json and optional JSON override packs.
    /// Zero Unity and zero third-party JSON dependencies.
    /// </summary>
    public static class ModernPackLoader
    {
        public const int SupportedSchemaVersion = 1;
        public const string DefaultRelativePackPath = "data/packs/modern-default/pack.json";

        private static readonly HashSet<string> ValidCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "armor",
            "ifv",
            "artillery",
            "sam_radar",
            "uav_air",
            "naval",
            "infantry",
            "logistics"
        };

        private static readonly string[] RequiredBaseCategories =
        {
            "armor",
            "ifv",
            "artillery",
            "sam_radar",
            "uav_air",
            "naval"
        };

        private static readonly HashSet<string> ValidDomains = new HashSet<string>(StringComparer.Ordinal)
        {
            "land",
            "air",
            "naval"
        };

        private static readonly HashSet<string> ValidPostures = new HashSet<string>(StringComparer.Ordinal)
        {
            "neutral",
            "cooperative",
            "defensive",
            "raider"
        };

        public static ModernDataPack LoadFromModRoot(string modRootFolder, string explicitOverridePath = null)
        {
            if (string.IsNullOrWhiteSpace(modRootFolder))
            {
                throw new PackValidationException("Mod root folder is empty.");
            }

            string basePath = Path.Combine(modRootFolder, "data", "packs", "modern-default", "pack.json");
            return LoadFromFile(basePath, explicitOverridePath);
        }

        public static ModernDataPack LoadFromFile(string basePackPath, string overridePackPath = null)
        {
            if (string.IsNullOrWhiteSpace(basePackPath) || !File.Exists(basePackPath))
            {
                throw new PackValidationException("Base data pack file not found: " + (basePackPath ?? "<null>"));
            }

            string baseJson = File.ReadAllText(basePackPath);
            string overrideJson = null;

            if (!string.IsNullOrWhiteSpace(overridePackPath))
            {
                if (!File.Exists(overridePackPath))
                {
                    throw new PackValidationException("Explicit override pack file not found: " + overridePackPath);
                }

                overrideJson = File.ReadAllText(overridePackPath);
            }
            else
            {
                string baseDir = Path.GetDirectoryName(basePackPath);
                if (!string.IsNullOrEmpty(baseDir))
                {
                    string siblingOverride = Path.Combine(baseDir, "pack-override.json");
                    if (File.Exists(siblingOverride))
                    {
                        overrideJson = File.ReadAllText(siblingOverride);
                    }
                }
            }

            return LoadFromJson(baseJson, overrideJson);
        }

        public static ModernDataPack LoadFromJson(string baseJson, string overrideJson = null)
        {
            if (string.IsNullOrWhiteSpace(baseJson))
            {
                throw new PackValidationException("Base data pack JSON is empty.");
            }

            Dictionary<string, object> root = ParseRootObject(baseJson, "base pack");
            int schemaVersion = RequireInt(root, "schemaVersion", "base pack");
            if (schemaVersion != SupportedSchemaVersion)
            {
                throw new PackValidationException(
                    "Unsupported pack schemaVersion: " + schemaVersion + " (expected " + SupportedSchemaVersion + ").");
            }

            string packId = RequireNonEmptyString(root, "packId", "base pack");
            string displayName = RequireNonEmptyString(root, "displayName", "base pack");
            string era = RequireNonEmptyString(root, "era", "base pack");
            bool workshopSafe = RequireBool(root, "workshopSafe", "base pack");

            bool allowUnitOverrides = true;
            bool allowPolityOverrides = true;
            string overrideRelPath = "pack-override.json";
            if (root.TryGetValue("overrideSeam", out object seamObj) && seamObj != null)
            {
                Dictionary<string, object> seam = AsObject(seamObj, "base pack.overrideSeam");
                if (seam.ContainsKey("allowUnitOverrides"))
                {
                    allowUnitOverrides = RequireBool(seam, "allowUnitOverrides", "overrideSeam");
                }

                if (seam.ContainsKey("allowPolityOverrides"))
                {
                    allowPolityOverrides = RequireBool(seam, "allowPolityOverrides", "overrideSeam");
                }

                if (seam.ContainsKey("overrideSearchRelativePath"))
                {
                    overrideRelPath = RequireNonEmptyString(seam, "overrideSearchRelativePath", "overrideSeam");
                }
            }

            List<UnitArchetypeDefinition> units = ParseUnits(RequireArray(root, "units", "base pack"), "base pack");
            if (units.Count == 0)
            {
                throw new PackValidationException("Base pack must define at least one unit.");
            }

            ValidateUniqueUnitIds(units);
            ValidateRequiredCombinedArmsCategories(units);

            List<PolityArchetypeDefinition> polities = ParsePolities(
                RequireArray(root, "polityArchetypes", "base pack"),
                "base pack");
            if (polities.Count == 0)
            {
                throw new PackValidationException("Base pack must define at least one polity archetype.");
            }

            ValidateUniquePolityIds(polities);

            bool overrideApplied = false;
            string overridePackId = string.Empty;

            if (!string.IsNullOrWhiteSpace(overrideJson))
            {
                ApplyOverride(
                    overrideJson,
                    allowUnitOverrides,
                    allowPolityOverrides,
                    ref displayName,
                    units,
                    polities,
                    out overridePackId);
                overrideApplied = true;
            }

            return new ModernDataPack
            {
                PackId = packId,
                DisplayName = displayName,
                Era = era,
                SchemaVersion = schemaVersion,
                WorkshopSafe = workshopSafe,
                OverrideApplied = overrideApplied,
                OverridePackId = overridePackId,
                OverrideSearchRelativePath = overrideRelPath,
                Units = units.AsReadOnly(),
                PolityArchetypes = polities.AsReadOnly()
            };
        }

        private static void ApplyOverride(
            string overrideJson,
            bool allowUnitOverrides,
            bool allowPolityOverrides,
            ref string displayName,
            List<UnitArchetypeDefinition> units,
            List<PolityArchetypeDefinition> polities,
            out string overridePackId)
        {
            Dictionary<string, object> ov = ParseRootObject(overrideJson, "override pack");
            int schemaVersion = RequireInt(ov, "schemaVersion", "override pack");
            if (schemaVersion != SupportedSchemaVersion)
            {
                throw new PackValidationException(
                    "Unsupported override pack schemaVersion: " + schemaVersion + ".");
            }

            overridePackId = RequireNonEmptyString(ov, "overridePackId", "override pack");

            if (ov.ContainsKey("displayName"))
            {
                displayName = RequireNonEmptyString(ov, "displayName", "override pack");
            }

            if (ov.TryGetValue("disabledUnitIds", out object disabledObj) && disabledObj != null)
            {
                if (!allowUnitOverrides)
                {
                    throw new PackValidationException("Base pack disallows unit overrides.");
                }

                List<object> disabled = AsArray(disabledObj, "override pack.disabledUnitIds");
                for (int i = 0; i < disabled.Count; i++)
                {
                    if (!(disabled[i] is string id) || string.IsNullOrWhiteSpace(id))
                    {
                        throw new PackValidationException("override pack.disabledUnitIds[" + i + "] must be a non-empty string.");
                    }

                    int idx = units.FindIndex(u => string.Equals(u.Id, id, StringComparison.Ordinal));
                    if (idx < 0)
                    {
                        throw new PackValidationException("Override disabledUnitIds references unknown unit '" + id + "'.");
                    }

                    units.RemoveAt(idx);
                }
            }

            if (ov.TryGetValue("units", out object ovUnitsObj) && ovUnitsObj != null)
            {
                if (!allowUnitOverrides)
                {
                    throw new PackValidationException("Base pack disallows unit overrides.");
                }

                List<UnitArchetypeDefinition> ovUnits = ParseUnits(AsArray(ovUnitsObj, "override pack.units"), "override pack");
                ValidateUniqueUnitIds(ovUnits);
                foreach (UnitArchetypeDefinition item in ovUnits)
                {
                    int existing = units.FindIndex(u => string.Equals(u.Id, item.Id, StringComparison.Ordinal));
                    if (existing >= 0)
                    {
                        units[existing] = item;
                    }
                    else
                    {
                        units.Add(item);
                    }
                }
            }

            if (units.Count == 0)
            {
                throw new PackValidationException("Override resulted in zero active units.");
            }

            if (ov.TryGetValue("polityArchetypes", out object ovPolObj) && ovPolObj != null)
            {
                if (!allowPolityOverrides)
                {
                    throw new PackValidationException("Base pack disallows polity overrides.");
                }

                List<PolityArchetypeDefinition> ovPols = ParsePolities(
                    AsArray(ovPolObj, "override pack.polityArchetypes"),
                    "override pack");
                ValidateUniquePolityIds(ovPols);
                foreach (PolityArchetypeDefinition item in ovPols)
                {
                    int existing = polities.FindIndex(p => string.Equals(p.Id, item.Id, StringComparison.Ordinal));
                    if (existing >= 0)
                    {
                        polities[existing] = item;
                    }
                    else
                    {
                        polities.Add(item);
                    }
                }
            }
        }

        private static List<UnitArchetypeDefinition> ParseUnits(List<object> array, string ctx)
        {
            var result = new List<UnitArchetypeDefinition>(array.Count);
            for (int i = 0; i < array.Count; i++)
            {
                string itemCtx = ctx + ".units[" + i + "]";
                Dictionary<string, object> obj = AsObject(array[i], itemCtx);

                string category = RequireNonEmptyString(obj, "category", itemCtx);
                if (!ValidCategories.Contains(category))
                {
                    throw new PackValidationException(itemCtx + " has unsupported category '" + category + "'.");
                }

                string domain = RequireNonEmptyString(obj, "domain", itemCtx);
                if (!ValidDomains.Contains(domain))
                {
                    throw new PackValidationException(itemCtx + " has unsupported domain '" + domain + "'.");
                }

                int maxHealth = RequireInt(obj, "maxHealth", itemCtx);
                int firepower = RequireInt(obj, "firepower", itemCtx);
                int rangeMeters = RequireInt(obj, "rangeMeters", itemCtx);
                int speedKph = RequireInt(obj, "speedKph", itemCtx);
                long upkeepMinor = RequireLong(obj, "upkeepMinor", itemCtx);
                int supplyConsumption = RequireInt(obj, "supplyConsumption", itemCtx);

                if (maxHealth <= 0) throw new PackValidationException(itemCtx + ".maxHealth must be positive.");
                if (firepower < 0) throw new PackValidationException(itemCtx + ".firepower must be non-negative.");
                if (rangeMeters <= 0) throw new PackValidationException(itemCtx + ".rangeMeters must be positive.");
                if (speedKph <= 0) throw new PackValidationException(itemCtx + ".speedKph must be positive.");
                if (upkeepMinor < 0) throw new PackValidationException(itemCtx + ".upkeepMinor must be non-negative.");
                if (supplyConsumption < 0) throw new PackValidationException(itemCtx + ".supplyConsumption must be non-negative.");

                result.Add(new UnitArchetypeDefinition
                {
                    Id = RequireNonEmptyString(obj, "id", itemCtx),
                    Name = RequireNonEmptyString(obj, "name", itemCtx),
                    Category = category,
                    Domain = domain,
                    EraTag = RequireNonEmptyString(obj, "eraTag", itemCtx),
                    MaxHealth = maxHealth,
                    Firepower = firepower,
                    RangeMeters = rangeMeters,
                    SpeedKph = speedKph,
                    UpkeepMinor = upkeepMinor,
                    SupplyConsumption = supplyConsumption
                });
            }

            return result;
        }

        private static List<PolityArchetypeDefinition> ParsePolities(List<object> array, string ctx)
        {
            var result = new List<PolityArchetypeDefinition>(array.Count);
            for (int i = 0; i < array.Count; i++)
            {
                string itemCtx = ctx + ".polityArchetypes[" + i + "]";
                Dictionary<string, object> obj = AsObject(array[i], itemCtx);

                string posture = RequireNonEmptyString(obj, "defaultPosture", itemCtx);
                if (!ValidPostures.Contains(posture))
                {
                    throw new PackValidationException(itemCtx + " has unsupported defaultPosture '" + posture + "'.");
                }

                int aggressionBp = RequireInt(obj, "aggressionBp", itemCtx);
                int tradeBiasBp = RequireInt(obj, "tradeBiasBp", itemCtx);
                if (aggressionBp < 0 || aggressionBp > 10000)
                {
                    throw new PackValidationException(itemCtx + ".aggressionBp must be in [0, 10000].");
                }

                if (tradeBiasBp < 0 || tradeBiasBp > 10000)
                {
                    throw new PackValidationException(itemCtx + ".tradeBiasBp must be in [0, 10000].");
                }

                string colorHex = RequireNonEmptyString(obj, "colorHex", itemCtx);
                if (colorHex.Length != 7 || colorHex[0] != '#')
                {
                    throw new PackValidationException(itemCtx + ".colorHex must be #RRGGBB.");
                }

                result.Add(new PolityArchetypeDefinition
                {
                    Id = RequireNonEmptyString(obj, "id", itemCtx),
                    Name = RequireNonEmptyString(obj, "name", itemCtx),
                    DefaultPosture = posture,
                    AggressionBp = aggressionBp,
                    TradeBiasBp = tradeBiasBp,
                    ColorHex = colorHex
                });
            }

            return result;
        }

        private static void ValidateUniqueUnitIds(List<UnitArchetypeDefinition> units)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnitArchetypeDefinition u in units)
            {
                if (!seen.Add(u.Id))
                {
                    throw new PackValidationException("Duplicate unit id '" + u.Id + "'.");
                }
            }
        }

        private static void ValidateUniquePolityIds(List<PolityArchetypeDefinition> polities)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (PolityArchetypeDefinition p in polities)
            {
                if (!seen.Add(p.Id))
                {
                    throw new PackValidationException("Duplicate polity archetype id '" + p.Id + "'.");
                }
            }
        }

        private static void ValidateRequiredCombinedArmsCategories(List<UnitArchetypeDefinition> units)
        {
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnitArchetypeDefinition u in units)
            {
                present.Add(u.Category);
            }

            foreach (string required in RequiredBaseCategories)
            {
                if (!present.Contains(required))
                {
                    throw new PackValidationException(
                        "Base combined-arms pack is missing required category '" + required + "'.");
                }
            }
        }

        private static Dictionary<string, object> ParseRootObject(string json, string ctx)
        {
            try
            {
                object parsed = MiniJsonParser.Parse(json);
                return AsObject(parsed, ctx);
            }
            catch (JsonParseException ex)
            {
                throw new PackValidationException("Malformed JSON in " + ctx + ": " + ex.Message, ex);
            }
        }

        private static Dictionary<string, object> AsObject(object value, string ctx)
        {
            if (value is Dictionary<string, object> dict)
            {
                return dict;
            }

            throw new PackValidationException("Expected JSON object for " + ctx + ".");
        }

        private static List<object> AsArray(object value, string ctx)
        {
            if (value is List<object> list)
            {
                return list;
            }

            throw new PackValidationException("Expected JSON array for " + ctx + ".");
        }

        private static List<object> RequireArray(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                throw new PackValidationException("Missing required array '" + key + "' in " + ctx + ".");
            }

            return AsArray(val, ctx + "." + key);
        }

        private static string RequireNonEmptyString(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is string s) || string.IsNullOrWhiteSpace(s))
            {
                throw new PackValidationException("Missing or invalid non-empty string '" + key + "' in " + ctx + ".");
            }

            return s;
        }

        private static bool RequireBool(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is bool b))
            {
                throw new PackValidationException("Missing or invalid boolean '" + key + "' in " + ctx + ".");
            }

            return b;
        }

        private static int RequireInt(Dictionary<string, object> obj, string key, string ctx)
        {
            long v = RequireLong(obj, key, ctx);
            if (v < int.MinValue || v > int.MaxValue)
            {
                throw new PackValidationException("Integer out of Int32 range for '" + key + "' in " + ctx + ".");
            }

            return (int)v;
        }

        private static long RequireLong(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is long l))
            {
                throw new PackValidationException("Missing or invalid integer '" + key + "' in " + ctx + ".");
            }

            return l;
        }
    }
}
