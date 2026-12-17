using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Civis.Metropolis.CoreAdapter.Economy;

namespace Civis.Metropolis.CoreAdapter.BorderAndIads
{
    public sealed class StructureCatalogValidationException : InvalidOperationException
    {
        public StructureCatalogValidationException(string message) : base(message)
        {
        }

        public StructureCatalogValidationException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    public enum StructureFamily : byte
    {
        CommandIntelCivilDefense = 0,
        LayeredIadsAndEw = 1,
        OffenseAndFireSupport = 2,
        FortificationsAndBorder = 3,
        WarEconomyAndLogistics = 4,
        AirAndNaval = 5
    }

    public enum StructureEra : byte
    {
        EarlyColdWar = 1,
        LateColdWar = 2,
        ModernCombinedArms = 3,
        NextGenStrategic = 4
    }

    public enum StructureRenderPath : byte
    {
        ParcelBuilding = 0,
        VpigProp = 1
    }

    public enum StructurePlacementKind : byte
    {
        ParcelLot = 0,
        PointProp = 1,
        LinearSplineProp = 2,
        RoadSnappedProp = 3,
        CoastalParcel = 4,
        CoastalProp = 5
    }

    public sealed class CatalogStructureDefinition
    {
        public string Code { get; }
        public string Id { get; }
        public string DisplayName { get; }
        public StructureFamily Family { get; }
        public int TechTier { get; }
        public StructureEra Era { get; }
        public StructureRenderPath RenderPath { get; }
        public StructurePlacementKind PlacementKind { get; }
        public int? ServiceSlot { get; }
        public int FootprintWidthTiles { get; }
        public int FootprintDepthTiles { get; }
        public int FootprintWidthMeters { get; }
        public int FootprintDepthMeters { get; }
        public long BuildCostMinor { get; }
        public int BuildDays { get; }
        public long UpkeepMinorPerDay { get; }
        public int ManpowerRequired { get; }
        public bool RequiresCoast { get; }
        public bool RoadSnapped { get; }
        public int DetectionRadiusMeters { get; }
        public int EngagementRangeMeters { get; }
        public int DefenseStrengthBp { get; }
        public int MaxHealthBp { get; }
        public IReadOnlyDictionary<MaterialGood, int> InputsPerDay { get; }
        public IReadOnlyDictionary<MaterialGood, int> OutputsPerDay { get; }
        public string NativeVisualSpec { get; }
        public string RoleSummary { get; }

        public CatalogStructureDefinition(
            string code,
            string id,
            string displayName,
            StructureFamily family,
            int techTier,
            StructureEra era,
            StructureRenderPath renderPath,
            StructurePlacementKind placementKind,
            int? serviceSlot,
            int footprintWidthTiles,
            int footprintDepthTiles,
            int footprintWidthMeters,
            int footprintDepthMeters,
            long buildCostMinor,
            int buildDays,
            long upkeepMinorPerDay,
            int manpowerRequired,
            bool requiresCoast,
            bool roadSnapped,
            int detectionRadiusMeters,
            int engagementRangeMeters,
            int defenseStrengthBp,
            int maxHealthBp,
            IReadOnlyDictionary<MaterialGood, int> inputsPerDay,
            IReadOnlyDictionary<MaterialGood, int> outputsPerDay,
            string nativeVisualSpec,
            string roleSummary)
        {
            Code = code;
            Id = id;
            DisplayName = displayName;
            Family = family;
            TechTier = techTier;
            Era = era;
            RenderPath = renderPath;
            PlacementKind = placementKind;
            ServiceSlot = serviceSlot;
            FootprintWidthTiles = footprintWidthTiles;
            FootprintDepthTiles = footprintDepthTiles;
            FootprintWidthMeters = footprintWidthMeters;
            FootprintDepthMeters = footprintDepthMeters;
            BuildCostMinor = buildCostMinor;
            BuildDays = buildDays;
            UpkeepMinorPerDay = upkeepMinorPerDay;
            ManpowerRequired = manpowerRequired;
            RequiresCoast = requiresCoast;
            RoadSnapped = roadSnapped;
            DetectionRadiusMeters = detectionRadiusMeters;
            EngagementRangeMeters = engagementRangeMeters;
            DefenseStrengthBp = defenseStrengthBp;
            MaxHealthBp = maxHealthBp;
            InputsPerDay = inputsPerDay;
            OutputsPerDay = outputsPerDay;
            NativeVisualSpec = nativeVisualSpec;
            RoleSummary = roleSummary;
        }
    }

    public sealed class FullStructureCatalog
    {
        public const int ExpectedTotalStructures = 29;
        public const int ExpectedParcelStructures = 20;
        public const int ExpectedVpigPropStructures = 9;
        public const int ParcelServiceSlotMin = 40;
        public const int ParcelServiceSlotMax = 59;

        private readonly List<CatalogStructureDefinition> _structures;
        private readonly Dictionary<string, CatalogStructureDefinition> _byId;
        private readonly Dictionary<string, CatalogStructureDefinition> _byCode;
        private readonly Dictionary<int, CatalogStructureDefinition> _byServiceSlot;

        public int SchemaVersion { get; }
        public string PackId { get; }
        public string DisplayName { get; }
        public string EraRange { get; }
        public IReadOnlyList<CatalogStructureDefinition> Structures => _structures;

        public FullStructureCatalog(
            int schemaVersion,
            string packId,
            string displayName,
            string eraRange,
            IReadOnlyList<CatalogStructureDefinition> structures)
        {
            if (structures == null)
            {
                throw new ArgumentNullException(nameof(structures));
            }

            SchemaVersion = schemaVersion;
            PackId = packId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            EraRange = eraRange ?? string.Empty;

            _structures = new List<CatalogStructureDefinition>(structures.Count);
            _byId = new Dictionary<string, CatalogStructureDefinition>(StringComparer.Ordinal);
            _byCode = new Dictionary<string, CatalogStructureDefinition>(StringComparer.Ordinal);
            _byServiceSlot = new Dictionary<int, CatalogStructureDefinition>();

            for (int i = 0; i < structures.Count; i++)
            {
                CatalogStructureDefinition s = structures[i];
                _structures.Add(s);
                _byId[s.Id] = s;
                _byCode[s.Code] = s;
                if (s.ServiceSlot.HasValue)
                {
                    _byServiceSlot[s.ServiceSlot.Value] = s;
                }
            }
        }

        public bool TryGet(string id, out CatalogStructureDefinition def)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                def = null;
                return false;
            }

            return _byId.TryGetValue(id, out def);
        }

        public CatalogStructureDefinition GetRequired(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !_byId.TryGetValue(id, out CatalogStructureDefinition def))
            {
                throw new StructureCatalogValidationException("Unknown 29-structure catalog id: '" + (id ?? "<null>") + "'.");
            }

            return def;
        }

        public CatalogStructureDefinition GetByCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || !_byCode.TryGetValue(code, out CatalogStructureDefinition def))
            {
                throw new StructureCatalogValidationException("Unknown 29-structure catalog code: '" + (code ?? "<null>") + "'.");
            }

            return def;
        }

        public CatalogStructureDefinition GetByServiceSlot(int serviceSlot)
        {
            if (!_byServiceSlot.TryGetValue(serviceSlot, out CatalogStructureDefinition def))
            {
                throw new StructureCatalogValidationException("No parcel structure registered at ServiceType slot " + serviceSlot + ".");
            }

            return def;
        }

        public IReadOnlyList<CatalogStructureDefinition> GetByFamily(StructureFamily family)
        {
            var result = new List<CatalogStructureDefinition>();
            for (int i = 0; i < _structures.Count; i++)
            {
                if (_structures[i].Family == family)
                {
                    result.Add(_structures[i]);
                }
            }

            return result;
        }

        public IReadOnlyList<CatalogStructureDefinition> GetByRenderPath(StructureRenderPath renderPath)
        {
            var result = new List<CatalogStructureDefinition>();
            for (int i = 0; i < _structures.Count; i++)
            {
                if (_structures[i].RenderPath == renderPath)
                {
                    result.Add(_structures[i]);
                }
            }

            return result;
        }

        public IReadOnlyList<CatalogStructureDefinition> GetUnlockedAtTier(int maxTechTier)
        {
            var result = new List<CatalogStructureDefinition>();
            for (int i = 0; i < _structures.Count; i++)
            {
                if (_structures[i].TechTier <= maxTechTier)
                {
                    result.Add(_structures[i]);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Fail-closed loader for data/packs/modern-default/structures-29.json using MiniJsonParser.
    /// Enforces zero duplicate IDs/codes, exact ServiceType.None40..None59 parcel allocation,
    /// zero floating-point numbers, valid economy I/O goods, and explicit ParcelBuilding vs VpigProp rendering paths.
    /// </summary>
    public static class FullStructureCatalogLoader
    {
        public const int SupportedSchemaVersion = 1;
        public const string DefaultRelativePath = "data/packs/modern-default/structures-29.json";

        private static readonly Dictionary<StructureFamily, int> ExpectedFamilyCounts =
            new Dictionary<StructureFamily, int>
            {
                { StructureFamily.CommandIntelCivilDefense, 4 },
                { StructureFamily.LayeredIadsAndEw, 6 },
                { StructureFamily.OffenseAndFireSupport, 6 },
                { StructureFamily.FortificationsAndBorder, 5 },
                { StructureFamily.WarEconomyAndLogistics, 4 },
                { StructureFamily.AirAndNaval, 4 }
            };

        public static FullStructureCatalog LoadFromModRoot(string modRootFolder)
        {
            if (string.IsNullOrWhiteSpace(modRootFolder))
            {
                throw new StructureCatalogValidationException("Mod root folder is empty.");
            }

            string path = Path.Combine(modRootFolder, "data", "packs", "modern-default", "structures-29.json");
            return LoadFromFile(path);
        }

        public static FullStructureCatalog LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                throw new StructureCatalogValidationException("29-structure catalog file not found: " + (path ?? "<null>"));
            }

            string json = File.ReadAllText(path);
            return LoadFromJson(json);
        }

        public static FullStructureCatalog LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new StructureCatalogValidationException("Catalog JSON input is empty.");
            }

            Dictionary<string, object> root = ParseRootObject(json);
            int schemaVersion = ReadInt32(root, "schemaVersion", SupportedSchemaVersion, SupportedSchemaVersion, "root");
            string packId = ReadRequiredString(root, "packId", "root");
            string displayName = ReadRequiredString(root, "displayName", "root");
            string eraRange = ReadRequiredString(root, "eraRange", "root");

            int slotMin = ReadInt32(root, "parcelServiceSlotMin", FullStructureCatalog.ParcelServiceSlotMin, FullStructureCatalog.ParcelServiceSlotMin, "root");
            int slotMax = ReadInt32(root, "parcelServiceSlotMax", FullStructureCatalog.ParcelServiceSlotMax, FullStructureCatalog.ParcelServiceSlotMax, "root");
            if (slotMax - slotMin + 1 != FullStructureCatalog.ExpectedParcelStructures)
            {
                throw new StructureCatalogValidationException("Invalid parcel service slot range.");
            }

            if (!root.TryGetValue("structures", out object structuresObj) || !(structuresObj is List<object> rawList))
            {
                throw new StructureCatalogValidationException("Missing 'structures' array.");
            }

            if (rawList.Count != FullStructureCatalog.ExpectedTotalStructures)
            {
                throw new StructureCatalogValidationException(
                    "Catalog must contain exactly " + FullStructureCatalog.ExpectedTotalStructures
                    + " structures, found " + rawList.Count + ".");
            }

            var parsed = new List<CatalogStructureDefinition>(rawList.Count);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenCodes = new HashSet<string>(StringComparer.Ordinal);
            var seenSlots = new HashSet<int>();
            var familyCounts = new Dictionary<StructureFamily, int>();
            int parcelCount = 0;
            int vpigPropCount = 0;

            for (int i = 0; i < rawList.Count; i++)
            {
                if (!(rawList[i] is Dictionary<string, object> item))
                {
                    throw new StructureCatalogValidationException("Structure entry at index " + i + " is not an object.");
                }

                CatalogStructureDefinition def = ParseStructure(item, i);

                if (!seenIds.Add(def.Id))
                {
                    throw new StructureCatalogValidationException("Duplicate structure id '" + def.Id + "'.");
                }

                if (!seenCodes.Add(def.Code))
                {
                    throw new StructureCatalogValidationException("Duplicate structure code '" + def.Code + "'.");
                }

                if (def.RenderPath == StructureRenderPath.ParcelBuilding)
                {
                    parcelCount++;
                    if (!def.ServiceSlot.HasValue)
                    {
                        throw new StructureCatalogValidationException(
                            "ParcelBuilding structure '" + def.Id + "' must declare serviceSlot in 40..59.");
                    }

                    int slot = def.ServiceSlot.Value;
                    if (slot < FullStructureCatalog.ParcelServiceSlotMin || slot > FullStructureCatalog.ParcelServiceSlotMax)
                    {
                        throw new StructureCatalogValidationException(
                            "ParcelBuilding structure '" + def.Id + "' has out-of-range serviceSlot " + slot + " (expected 40..59).");
                    }

                    if (!seenSlots.Add(slot))
                    {
                        throw new StructureCatalogValidationException(
                            "Duplicate serviceSlot " + slot + " on structure '" + def.Id + "'.");
                    }
                }
                else
                {
                    vpigPropCount++;
                    if (def.ServiceSlot.HasValue)
                    {
                        throw new StructureCatalogValidationException(
                            "VpigProp structure '" + def.Id + "' must have null serviceSlot to avoid LotManager pollution.");
                    }
                }

                familyCounts[def.Family] = (familyCounts.TryGetValue(def.Family, out int prev) ? prev : 0) + 1;
                parsed.Add(def);
            }

            if (parcelCount != FullStructureCatalog.ExpectedParcelStructures)
            {
                throw new StructureCatalogValidationException(
                    "Expected " + FullStructureCatalog.ExpectedParcelStructures + " ParcelBuilding structures, found " + parcelCount + ".");
            }

            if (vpigPropCount != FullStructureCatalog.ExpectedVpigPropStructures)
            {
                throw new StructureCatalogValidationException(
                    "Expected " + FullStructureCatalog.ExpectedVpigPropStructures + " VpigProp structures, found " + vpigPropCount + ".");
            }

            for (int slot = FullStructureCatalog.ParcelServiceSlotMin; slot <= FullStructureCatalog.ParcelServiceSlotMax; slot++)
            {
                if (!seenSlots.Contains(slot))
                {
                    throw new StructureCatalogValidationException("Missing ParcelBuilding allocation for ServiceType slot " + slot + ".");
                }
            }

            foreach (KeyValuePair<StructureFamily, int> expected in ExpectedFamilyCounts)
            {
                int actual = familyCounts.TryGetValue(expected.Key, out int c) ? c : 0;
                if (actual != expected.Value)
                {
                    throw new StructureCatalogValidationException(
                        "Family " + expected.Key + " expected " + expected.Value + " structures, found " + actual + ".");
                }
            }

            return new FullStructureCatalog(schemaVersion, packId, displayName, eraRange, parsed);
        }

        private static CatalogStructureDefinition ParseStructure(Dictionary<string, object> obj, int index)
        {
            string ctx = "structures[" + index + "]";
            string code = ReadRequiredString(obj, "code", ctx);
            string id = ReadRequiredString(obj, "id", ctx);
            ctx = "structure '" + id + "'";

            string displayName = ReadRequiredString(obj, "displayName", ctx);
            StructureFamily family = ReadEnum<StructureFamily>(obj, "family", ctx);
            int techTier = ReadInt32(obj, "techTier", 1, 4, ctx);
            StructureEra era = ReadEnum<StructureEra>(obj, "era", ctx);
            StructureRenderPath renderPath = ReadEnum<StructureRenderPath>(obj, "renderPath", ctx);
            StructurePlacementKind placementKind = ReadEnum<StructurePlacementKind>(obj, "placementKind", ctx);

            int? serviceSlot = ReadNullableInt32(obj, "serviceSlot", ctx);

            if (renderPath == StructureRenderPath.ParcelBuilding)
            {
                if (placementKind != StructurePlacementKind.ParcelLot && placementKind != StructurePlacementKind.CoastalParcel)
                {
                    throw new StructureCatalogValidationException(
                        ctx + " uses ParcelBuilding renderPath but incompatible placementKind " + placementKind + ".");
                }
            }
            else
            {
                if (placementKind == StructurePlacementKind.ParcelLot || placementKind == StructurePlacementKind.CoastalParcel)
                {
                    throw new StructureCatalogValidationException(
                        ctx + " uses VpigProp renderPath but incompatible placementKind " + placementKind + ".");
                }
            }

            int fpWidthTiles = ReadInt32(obj, "footprintWidthTiles", 1, 64, ctx);
            int fpDepthTiles = ReadInt32(obj, "footprintDepthTiles", 1, 64, ctx);
            int fpWidthMeters = ReadInt32(obj, "footprintWidthMeters", 1, 512, ctx);
            int fpDepthMeters = ReadInt32(obj, "footprintDepthMeters", 1, 512, ctx);

            long buildCostMinor = ReadInt64(obj, "buildCostMinor", 1L, long.MaxValue, ctx);
            int buildDays = ReadInt32(obj, "buildDays", 1, 365, ctx);
            long upkeepMinorPerDay = ReadInt64(obj, "upkeepMinorPerDay", 0L, long.MaxValue, ctx);
            int manpowerRequired = ReadInt32(obj, "manpowerRequired", 0, 100000, ctx);
            bool requiresCoast = ReadBool(obj, "requiresCoast", ctx);
            bool roadSnapped = ReadBool(obj, "roadSnapped", ctx);

            if (roadSnapped && placementKind != StructurePlacementKind.RoadSnappedProp)
            {
                throw new StructureCatalogValidationException(ctx + " sets roadSnapped=true without RoadSnappedProp placementKind.");
            }

            if (requiresCoast && placementKind != StructurePlacementKind.CoastalParcel && placementKind != StructurePlacementKind.CoastalProp)
            {
                throw new StructureCatalogValidationException(ctx + " sets requiresCoast=true without Coastal placementKind.");
            }

            int detectionRadiusMeters = ReadInt32(obj, "detectionRadiusMeters", 0, 100000, ctx);
            int engagementRangeMeters = ReadInt32(obj, "engagementRangeMeters", 0, 100000, ctx);
            int defenseStrengthBp = ReadInt32(obj, "defenseStrengthBp", 0, 100000, ctx);
            int maxHealthBp = ReadInt32(obj, "maxHealthBp", 100, 100000, ctx);

            IReadOnlyDictionary<MaterialGood, int> inputs = ReadGoodsMap(obj, "inputsPerDay", ctx);
            IReadOnlyDictionary<MaterialGood, int> outputs = ReadGoodsMap(obj, "outputsPerDay", ctx);

            string nativeVisualSpec = ReadRequiredString(obj, "nativeVisualSpec", ctx);
            string roleSummary = ReadRequiredString(obj, "roleSummary", ctx);

            return new CatalogStructureDefinition(
                code,
                id,
                displayName,
                family,
                techTier,
                era,
                renderPath,
                placementKind,
                serviceSlot,
                fpWidthTiles,
                fpDepthTiles,
                fpWidthMeters,
                fpDepthMeters,
                buildCostMinor,
                buildDays,
                upkeepMinorPerDay,
                manpowerRequired,
                requiresCoast,
                roadSnapped,
                detectionRadiusMeters,
                engagementRangeMeters,
                defenseStrengthBp,
                maxHealthBp,
                inputs,
                outputs,
                nativeVisualSpec,
                roleSummary);
        }

        private static Dictionary<string, object> ParseRootObject(string json)
        {
            object parsed;
            try
            {
                parsed = MiniJsonParser.Parse(json);
            }
            catch (JsonParseException ex)
            {
                throw new StructureCatalogValidationException("Malformed catalog JSON: " + ex.Message, ex);
            }

            if (!(parsed is Dictionary<string, object> dict))
            {
                throw new StructureCatalogValidationException("Catalog JSON root must be an object.");
            }

            return dict;
        }

        private static string ReadRequiredString(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is string str) || string.IsNullOrWhiteSpace(str))
            {
                throw new StructureCatalogValidationException("Missing or empty string '" + key + "' in " + ctx + ".");
            }

            return str;
        }

        private static bool ReadBool(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is bool b))
            {
                throw new StructureCatalogValidationException("Missing or non-boolean '" + key + "' in " + ctx + ".");
            }

            return b;
        }

        private static int ReadInt32(Dictionary<string, object> obj, string key, int min, int max, string ctx)
        {
            long val = ReadInt64(obj, key, min, max, ctx);
            return (int)val;
        }

        private static int? ReadNullableInt32(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                throw new StructureCatalogValidationException("Missing property '" + key + "' in " + ctx + ".");
            }

            if (val == null)
            {
                return null;
            }

            if (!(val is long l))
            {
                throw new StructureCatalogValidationException("Property '" + key + "' in " + ctx + " must be an integer or null.");
            }

            if (l < int.MinValue || l > int.MaxValue)
            {
                throw new StructureCatalogValidationException("Property '" + key + "' in " + ctx + " out of Int32 range.");
            }

            return (int)l;
        }

        private static long ReadInt64(Dictionary<string, object> obj, string key, long min, long max, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                throw new StructureCatalogValidationException("Missing integer property '" + key + "' in " + ctx + ".");
            }

            if (!(val is long l))
            {
                throw new StructureCatalogValidationException(
                    "Property '" + key + "' in " + ctx + " must be an exact integer (floating-point values forbidden).");
            }

            if (l < min || l > max)
            {
                throw new StructureCatalogValidationException(
                    "Property '" + key + "' in " + ctx + " value " + l + " outside [" + min + ", " + max + "].");
            }

            return l;
        }

        private static TEnum ReadEnum<TEnum>(Dictionary<string, object> obj, string key, string ctx) where TEnum : struct
        {
            string raw = ReadRequiredString(obj, key, ctx);
            if (!Enum.TryParse(raw, false, out TEnum parsed) || !Enum.IsDefined(typeof(TEnum), parsed))
            {
                throw new StructureCatalogValidationException(
                    "Invalid " + typeof(TEnum).Name + " value '" + raw + "' for '" + key + "' in " + ctx + ".");
            }

            return parsed;
        }

        private static IReadOnlyDictionary<MaterialGood, int> ReadGoodsMap(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is Dictionary<string, object> map))
            {
                throw new StructureCatalogValidationException("Missing object '" + key + "' in " + ctx + ".");
            }

            var result = new Dictionary<MaterialGood, int>();
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (!MaterialGoodRegistry.TryParseName(kv.Key, out MaterialGood good))
                {
                    throw new StructureCatalogValidationException(
                        "Unknown material good '" + kv.Key + "' in " + ctx + "." + key + ".");
                }

                if (!(kv.Value is long qty) || qty <= 0L || qty > 100000L)
                {
                    throw new StructureCatalogValidationException(
                        "Material good quantity for '" + kv.Key + "' in " + ctx + "." + key + " must be a positive integer.");
                }

                result[good] = (int)qty;
            }

            return new ReadOnlyDictionary<MaterialGood, int>(result);
        }
    }
}
