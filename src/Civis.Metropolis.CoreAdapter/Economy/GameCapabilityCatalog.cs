using System;
using System.Collections.Generic;
using System.IO;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Economy
{
    /// <summary>
    /// Five canonical physical material goods tracked as integer FIFO lots in CivisStore.
    /// Zero floating-point representation anywhere in the economy pipeline.
    /// </summary>
    public enum MaterialGood : byte
    {
        Food = 0,
        Fuel = 1,
        SteelParts = 2,
        Munitions = 3,
        PowerReserve = 4
    }

    public sealed class MaterialGoodSpec
    {
        public MaterialGood Good { get; }
        public string Name { get; }
        public string CoreResourceId { get; }
        public int MassKg { get; }
        public string StorageClass { get; }
        public long BasePriceMinor { get; }

        public MaterialGoodSpec(
            MaterialGood good,
            string name,
            string coreResourceId,
            int massKg,
            string storageClass,
            long basePriceMinor)
        {
            Good = good;
            Name = name;
            CoreResourceId = coreResourceId;
            MassKg = massKg;
            StorageClass = storageClass;
            BasePriceMinor = basePriceMinor;
        }
    }

    /// <summary>
    /// Bidirectional registry mapping the 5 material goods to Wsii.Civis.Core's
    /// canonical CivisGoodsCatalog resource IDs so CivisStore, CivisLedger, and
    /// ConvoyService operate on identical physical FIFO lots.
    /// </summary>
    public static class MaterialGoodRegistry
    {
        private static readonly MaterialGood[] OrderedGoods =
        {
            MaterialGood.Food,
            MaterialGood.Fuel,
            MaterialGood.SteelParts,
            MaterialGood.Munitions,
            MaterialGood.PowerReserve
        };

        private static readonly Dictionary<MaterialGood, MaterialGoodSpec> ByGood;
        private static readonly Dictionary<string, MaterialGood> ByName;
        private static readonly Dictionary<string, MaterialGood> ByCoreId;

        static MaterialGoodRegistry()
        {
            var catalog = CivisGoodsCatalog.CreateDefault();
            ByGood = new Dictionary<MaterialGood, MaterialGoodSpec>();
            ByName = new Dictionary<string, MaterialGood>(StringComparer.Ordinal);
            ByCoreId = new Dictionary<string, MaterialGood>(StringComparer.Ordinal);

            Register(catalog, MaterialGood.Food, "Food", "food");
            Register(catalog, MaterialGood.Fuel, "Fuel", "fuel");
            Register(catalog, MaterialGood.SteelParts, "SteelParts", "construction_materials");
            Register(catalog, MaterialGood.Munitions, "Munitions", "small_arms_ammo");
            Register(catalog, MaterialGood.PowerReserve, "PowerReserve", "electrical_parts");
        }

        private static void Register(
            CivisGoodsCatalog catalog,
            MaterialGood good,
            string name,
            string coreId)
        {
            GoodDefinition def = catalog.Get(coreId);
            var spec = new MaterialGoodSpec(good, name, coreId, def.MassKg, def.StorageClass, def.BasePriceMinor);
            ByGood[good] = spec;
            ByName[name] = good;
            ByCoreId[coreId] = good;
        }

        public static IReadOnlyList<MaterialGood> AllGoods => OrderedGoods;

        public static MaterialGoodSpec GetSpec(MaterialGood good)
        {
            if (!ByGood.TryGetValue(good, out MaterialGoodSpec spec))
            {
                throw new ArgumentOutOfRangeException(nameof(good), "Unknown MaterialGood: " + good);
            }

            return spec;
        }

        public static string ToCoreResourceId(MaterialGood good)
        {
            return GetSpec(good).CoreResourceId;
        }

        public static string ToName(MaterialGood good)
        {
            return GetSpec(good).Name;
        }

        public static bool TryParseName(string name, out MaterialGood good)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                good = MaterialGood.Food;
                return false;
            }

            return ByName.TryGetValue(name, out good);
        }

        public static bool TryFromCoreResourceId(string coreResourceId, out MaterialGood good)
        {
            if (string.IsNullOrWhiteSpace(coreResourceId))
            {
                good = MaterialGood.Food;
                return false;
            }

            return ByCoreId.TryGetValue(coreResourceId, out good);
        }
    }

    public enum InfrastructureRole : byte
    {
        CivicAdmin = 0,
        Housing = 1,
        Industry = 2,
        Logistics = 3,
        InfantryTraining = 4,
        ArmorManufacturing = 5,
        AirDetection = 6,
        AirDefense = 7,
        ArtillerySupport = 8,
        AirOperations = 9,
        NavalOperations = 10,
        ForwardBase = 11
    }

    /// <summary>
    /// Data-driven functional civic or military structure definition usable identically
    /// by both Player and Opposing AI polities.
    /// </summary>
    public sealed class InfrastructureDefinition
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public InfrastructureRole Role { get; set; }
        public int TechTier { get; set; }
        public long BuildCostMinor { get; set; }
        public int BuildDays { get; set; }
        public long UpkeepMinorPerDay { get; set; }
        public int ManpowerRequired { get; set; }
        public bool RequiresCoast { get; set; }
        public int FootprintMeters { get; set; }
        public string PreferredStructureStyle { get; set; } = string.Empty;
        public IReadOnlyList<string> UnlockedUnitRoles { get; set; } = Array.Empty<string>();
        public IReadOnlyDictionary<MaterialGood, int> InputsPerDay { get; set; } =
            new Dictionary<MaterialGood, int>();
        public IReadOnlyDictionary<MaterialGood, int> OutputsPerDay { get; set; } =
            new Dictionary<MaterialGood, int>();
        public int DetectionRadiusMeters { get; set; }
        public int DefenseRadiusMeters { get; set; }
        public int RadarRadiusMeters => DetectionRadiusMeters;
        public int HousingCapacity { get; set; }
        public long StorageCapacityKg { get; set; }
        public long TaxBaseMinorPerDay { get; set; }
    }

    /// <summary>
    /// Runtime-discovered host asset capabilities (available road widths, building prefabs,
    /// coastal tile count, map size) merged against the static infrastructure catalog.
    /// Pure integer/string contract with zero Unity references.
    /// </summary>
    public sealed class HostCapabilityProfile
    {
        public int MapSizeMeters { get; }
        public int CoastalTileCount { get; }
        public int MaxBuildingFootprintMeters { get; }
        public bool MaritimeRoutesSupported { get; }
        public IReadOnlyList<int> AvailableRoadWidthsMeters { get; }
        public IReadOnlyList<string> AvailableBuildingPrefabs { get; }

        public HostCapabilityProfile(
            int mapSizeMeters,
            int coastalTileCount,
            IEnumerable<int> availableRoadWidthsMeters,
            IEnumerable<string> availableBuildingPrefabs,
            int maxBuildingFootprintMeters = 256,
            bool maritimeRoutesSupported = true)
        {
            if (mapSizeMeters <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(mapSizeMeters), "MapSizeMeters must be positive.");
            }

            if (coastalTileCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(coastalTileCount), "CoastalTileCount must be non-negative.");
            }

            if (maxBuildingFootprintMeters <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxBuildingFootprintMeters), "MaxBuildingFootprintMeters must be positive.");
            }

            MapSizeMeters = mapSizeMeters;
            CoastalTileCount = coastalTileCount;
            MaxBuildingFootprintMeters = maxBuildingFootprintMeters;
            MaritimeRoutesSupported = maritimeRoutesSupported;

            var widths = new List<int>();
            if (availableRoadWidthsMeters != null)
            {
                foreach (int w in availableRoadWidthsMeters)
                {
                    if (w > 0 && !widths.Contains(w))
                    {
                        widths.Add(w);
                    }
                }
            }

            if (widths.Count == 0)
            {
                widths.Add(12);
            }

            widths.Sort();
            AvailableRoadWidthsMeters = widths.AsReadOnly();

            var prefabs = new List<string>();
            var seenPrefabs = new HashSet<string>(StringComparer.Ordinal);
            if (availableBuildingPrefabs != null)
            {
                foreach (string prefab in availableBuildingPrefabs)
                {
                    if (!string.IsNullOrWhiteSpace(prefab) && seenPrefabs.Add(prefab))
                    {
                        prefabs.Add(prefab);
                    }
                }
            }

            prefabs.Sort(StringComparer.Ordinal);
            AvailableBuildingPrefabs = prefabs.AsReadOnly();
        }

        public static HostCapabilityProfile CreateDefault(int mapSizeMeters = 14336, int coastalTileCount = 16)
        {
            return new HostCapabilityProfile(
                mapSizeMeters,
                coastalTileCount,
                new[] { 8, 12, 16, 24 },
                new[]
                {
                    "civic_hq",
                    "residential_block",
                    "industrial_plant",
                    "warehouse_yard",
                    "barracks_compound",
                    "vehicle_factory",
                    "radar_dome",
                    "sam_site",
                    "artillery_pit",
                    "airstrip_hangar",
                    "maritime_pier",
                    "fob_compound"
                },
                maxBuildingFootprintMeters: 256,
                maritimeRoutesSupported: coastalTileCount > 0);
        }
    }

    public sealed class ResolvedInfrastructureCapability
    {
        public InfrastructureDefinition Definition { get; }
        public bool IsBuildableOnHost { get; }
        public string UnavailableReason { get; }
        public string ResolvedBuildingPrefab { get; }
        public bool UsedFallbackPrefab { get; }
        public int RecommendedRoadWidthMeters { get; }

        public ResolvedInfrastructureCapability(
            InfrastructureDefinition definition,
            bool isBuildableOnHost,
            string unavailableReason,
            string resolvedBuildingPrefab,
            bool usedFallbackPrefab,
            int recommendedRoadWidthMeters)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            IsBuildableOnHost = isBuildableOnHost;
            UnavailableReason = unavailableReason ?? string.Empty;
            ResolvedBuildingPrefab = resolvedBuildingPrefab ?? string.Empty;
            UsedFallbackPrefab = usedFallbackPrefab;
            RecommendedRoadWidthMeters = recommendedRoadWidthMeters;
        }
    }

    /// <summary>
    /// Immutable catalog of functional infrastructure definitions with optional merged
    /// host runtime capability resolution.
    /// </summary>
    public sealed class GameCapabilityCatalog
    {
        private readonly Dictionary<string, InfrastructureDefinition> _byId;
        private readonly Dictionary<string, ResolvedInfrastructureCapability> _resolved;

        public string PackId { get; }
        public int SchemaVersion { get; }
        public IReadOnlyList<InfrastructureDefinition> Structures { get; }
        public IReadOnlyDictionary<string, InfrastructureDefinition> ById => _byId;
        public HostCapabilityProfile HostProfile { get; }
        public IReadOnlyDictionary<string, ResolvedInfrastructureCapability> ResolvedCapabilities => _resolved;

        public GameCapabilityCatalog(
            string packId,
            int schemaVersion,
            IReadOnlyList<InfrastructureDefinition> structures,
            HostCapabilityProfile hostProfile = null)
        {
            PackId = packId ?? string.Empty;
            SchemaVersion = schemaVersion;
            Structures = structures ?? throw new ArgumentNullException(nameof(structures));
            HostProfile = hostProfile;

            _byId = new Dictionary<string, InfrastructureDefinition>(StringComparer.Ordinal);
            for (int i = 0; i < Structures.Count; i++)
            {
                InfrastructureDefinition def = Structures[i];
                _byId[def.Id] = def;
            }

            _resolved = new Dictionary<string, ResolvedInfrastructureCapability>(StringComparer.Ordinal);
            if (hostProfile != null)
            {
                for (int i = 0; i < Structures.Count; i++)
                {
                    InfrastructureDefinition def = Structures[i];
                    _resolved[def.Id] = ResolveAgainstHost(def, hostProfile);
                }
            }
        }

        public InfrastructureDefinition GetRequired(string structureId)
        {
            if (string.IsNullOrWhiteSpace(structureId) || !_byId.TryGetValue(structureId, out InfrastructureDefinition def))
            {
                throw new ArgumentException("Unknown infrastructure structure id: " + (structureId ?? "<null>"), nameof(structureId));
            }

            return def;
        }

        public bool TryGet(string structureId, out InfrastructureDefinition definition)
        {
            if (string.IsNullOrWhiteSpace(structureId))
            {
                definition = null;
                return false;
            }

            return _byId.TryGetValue(structureId, out definition);
        }

        public IReadOnlyList<InfrastructureDefinition> GetByRole(InfrastructureRole role)
        {
            var result = new List<InfrastructureDefinition>();
            for (int i = 0; i < Structures.Count; i++)
            {
                if (Structures[i].Role == role)
                {
                    result.Add(Structures[i]);
                }
            }

            return result;
        }

        public IReadOnlyList<InfrastructureDefinition> GetUnlockedByTier(int maxTechTier)
        {
            var result = new List<InfrastructureDefinition>();
            for (int i = 0; i < Structures.Count; i++)
            {
                if (Structures[i].TechTier <= maxTechTier)
                {
                    result.Add(Structures[i]);
                }
            }

            return result;
        }

        public bool IsBuildable(string structureId, bool tileIsCoastal, out string reason)
        {
            if (!TryGet(structureId, out InfrastructureDefinition def))
            {
                reason = "unknown_structure:" + (structureId ?? "<null>");
                return false;
            }

            if (def.RequiresCoast && !tileIsCoastal)
            {
                reason = "requires_coastal_tile";
                return false;
            }

            if (_resolved.TryGetValue(def.Id, out ResolvedInfrastructureCapability cap) && !cap.IsBuildableOnHost)
            {
                reason = cap.UnavailableReason;
                return false;
            }

            reason = string.Empty;
            return true;
        }

        public GameCapabilityCatalog MergeHostCapabilities(HostCapabilityProfile hostProfile)
        {
            if (hostProfile == null)
            {
                throw new ArgumentNullException(nameof(hostProfile));
            }

            return new GameCapabilityCatalog(PackId, SchemaVersion, Structures, hostProfile);
        }

        private static ResolvedInfrastructureCapability ResolveAgainstHost(
            InfrastructureDefinition def,
            HostCapabilityProfile host)
        {
            bool buildable = true;
            string reason = string.Empty;

            if (def.RequiresCoast && (host.CoastalTileCount <= 0 || !host.MaritimeRoutesSupported))
            {
                buildable = false;
                reason = "host_has_no_coastal_maritime_support";
            }
            else if (def.FootprintMeters > host.MaxBuildingFootprintMeters || def.FootprintMeters > host.MapSizeMeters)
            {
                buildable = false;
                reason = "footprint_exceeds_host_limit";
            }

            string resolvedPrefab = def.PreferredStructureStyle;
            bool usedFallback = false;
            if (host.AvailableBuildingPrefabs.Count > 0)
            {
                bool exact = false;
                for (int i = 0; i < host.AvailableBuildingPrefabs.Count; i++)
                {
                    if (string.Equals(host.AvailableBuildingPrefabs[i], def.PreferredStructureStyle, StringComparison.Ordinal))
                    {
                        exact = true;
                        break;
                    }
                }

                if (!exact)
                {
                    resolvedPrefab = host.AvailableBuildingPrefabs[0];
                    usedFallback = true;
                }
            }

            int targetRoadWidth = def.FootprintMeters >= 64 ? 16 : 12;
            int selectedRoadWidth = host.AvailableRoadWidthsMeters[host.AvailableRoadWidthsMeters.Count - 1];
            for (int i = 0; i < host.AvailableRoadWidthsMeters.Count; i++)
            {
                int w = host.AvailableRoadWidthsMeters[i];
                if (w >= targetRoadWidth)
                {
                    selectedRoadWidth = w;
                    break;
                }
            }

            return new ResolvedInfrastructureCapability(
                def,
                buildable,
                reason,
                resolvedPrefab,
                usedFallback,
                selectedRoadWidth);
        }
    }

    /// <summary>
    /// Fail-closed JSON loader for data/packs/modern-default/infrastructure.json using
    /// existing MiniJsonParser (zero Unity or third-party JSON dependencies).
    /// </summary>
    public static class GameCapabilityCatalogLoader
    {
        public const int SupportedSchemaVersion = 1;
        public const string DefaultRelativeInfrastructurePath = "data/packs/modern-default/infrastructure.json";

        public static readonly string[] RequiredStructureIds =
        {
            "CommandHq",
            "CivilianDistrict",
            "PowerIndustrialYard",
            "SupplyDepot",
            "Barracks",
            "MotorPool",
            "RadarStation",
            "SamBattery",
            "ArtilleryFirebase",
            "Airfield",
            "NavalPier",
            "FrontierFob"
        };

        private static readonly HashSet<string> ValidUnitRoles = new HashSet<string>(StringComparer.Ordinal)
        {
            "infantry",
            "garrison",
            "armor",
            "ifv",
            "artillery",
            "sam_radar",
            "uav_air",
            "naval",
            "logistics",
            "maritime_convoy"
        };

        public static GameCapabilityCatalog LoadFromModRoot(
            string modRootFolder,
            HostCapabilityProfile hostProfile = null)
        {
            if (string.IsNullOrWhiteSpace(modRootFolder))
            {
                throw new PackValidationException("Mod root folder is empty.");
            }

            string path = Path.Combine(modRootFolder, "data", "packs", "modern-default", "infrastructure.json");
            return LoadFromFile(path, hostProfile);
        }

        public static GameCapabilityCatalog LoadFromFile(
            string infrastructureJsonPath,
            HostCapabilityProfile hostProfile = null)
        {
            if (string.IsNullOrWhiteSpace(infrastructureJsonPath) || !File.Exists(infrastructureJsonPath))
            {
                throw new PackValidationException(
                    "Infrastructure catalog file not found: " + (infrastructureJsonPath ?? "<null>"));
            }

            string json = File.ReadAllText(infrastructureJsonPath);
            return LoadFromJson(json, hostProfile);
        }

        public static GameCapabilityCatalog LoadFromJson(
            string json,
            HostCapabilityProfile hostProfile = null)
        {
            Dictionary<string, object> root = ParseRootObject(json, "infrastructure");

            string packId = RequireNonEmptyString(root, "packId", "infrastructure");
            int schemaVersion = RequireInt(root, "schemaVersion", "infrastructure");
            if (schemaVersion != SupportedSchemaVersion)
            {
                throw new PackValidationException(
                    "Unsupported infrastructure schemaVersion " + schemaVersion
                    + " (expected " + SupportedSchemaVersion + ").");
            }

            List<object> rawStructures = RequireArray(root, "structures", "infrastructure");
            if (rawStructures.Count == 0)
            {
                throw new PackValidationException("Infrastructure catalog must define at least one structure.");
            }

            var structures = new List<InfrastructureDefinition>(rawStructures.Count);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < rawStructures.Count; i++)
            {
                string ctx = "infrastructure.structures[" + i + "]";
                Dictionary<string, object> obj = AsObject(rawStructures[i], ctx);
                InfrastructureDefinition def = ParseStructure(obj, ctx);
                if (!seenIds.Add(def.Id))
                {
                    throw new PackValidationException("Duplicate infrastructure structure id '" + def.Id + "'.");
                }

                structures.Add(def);
            }

            for (int i = 0; i < RequiredStructureIds.Length; i++)
            {
                string requiredId = RequiredStructureIds[i];
                if (!seenIds.Contains(requiredId))
                {
                    throw new PackValidationException(
                        "Infrastructure catalog is missing required structure '" + requiredId + "'.");
                }
            }

            return new GameCapabilityCatalog(packId, schemaVersion, structures.AsReadOnly(), hostProfile);
        }

        private static InfrastructureDefinition ParseStructure(Dictionary<string, object> obj, string ctx)
        {
            string id = RequireNonEmptyString(obj, "id", ctx);
            string displayName = RequireNonEmptyString(obj, "displayName", ctx);
            string roleName = RequireNonEmptyString(obj, "role", ctx);
            if (!Enum.TryParse(roleName, false, out InfrastructureRole role))
            {
                throw new PackValidationException("Invalid infrastructure role '" + roleName + "' in " + ctx + ".");
            }

            int techTier = RequireInt(obj, "techTier", ctx);
            if (techTier < 1 || techTier > 4)
            {
                throw new PackValidationException("techTier must be 1..4 in " + ctx + " (got " + techTier + ").");
            }

            long buildCostMinor = RequireLong(obj, "buildCostMinor", ctx);
            if (buildCostMinor < 0L)
            {
                throw new PackValidationException("buildCostMinor must be non-negative in " + ctx + ".");
            }

            int buildDays = RequireInt(obj, "buildDays", ctx);
            if (buildDays <= 0)
            {
                throw new PackValidationException("buildDays must be positive in " + ctx + ".");
            }

            long upkeepMinorPerDay = RequireLong(obj, "upkeepMinorPerDay", ctx);
            if (upkeepMinorPerDay < 0L)
            {
                throw new PackValidationException("upkeepMinorPerDay must be non-negative in " + ctx + ".");
            }

            int manpowerRequired = RequireInt(obj, "manpowerRequired", ctx);
            if (manpowerRequired < 0)
            {
                throw new PackValidationException("manpowerRequired must be non-negative in " + ctx + ".");
            }

            bool requiresCoast = RequireBool(obj, "requiresCoast", ctx);

            int footprintMeters = RequireInt(obj, "footprintMeters", ctx);
            if (footprintMeters <= 0)
            {
                throw new PackValidationException("footprintMeters must be positive in " + ctx + ".");
            }

            string preferredStyle = RequireNonEmptyString(obj, "preferredStructureStyle", ctx);
            List<string> unlockedUnitRoles = ParseUnitRoles(RequireArray(obj, "unlockedUnitRoles", ctx), ctx + ".unlockedUnitRoles");
            Dictionary<MaterialGood, int> inputs = ParseGoodMap(RequireObject(obj, "inputsPerDay", ctx), ctx + ".inputsPerDay");
            Dictionary<MaterialGood, int> outputs = ParseGoodMap(RequireObject(obj, "outputsPerDay", ctx), ctx + ".outputsPerDay");

            int detectionRadiusMeters = RequireInt(obj, "detectionRadiusMeters", ctx);
            if (detectionRadiusMeters < 0)
            {
                throw new PackValidationException("detectionRadiusMeters must be non-negative in " + ctx + ".");
            }

            int defenseRadiusMeters = RequireInt(obj, "defenseRadiusMeters", ctx);
            if (defenseRadiusMeters < 0)
            {
                throw new PackValidationException("defenseRadiusMeters must be non-negative in " + ctx + ".");
            }

            int housingCapacity = OptionalNonNegativeInt(obj, "housingCapacity", ctx);
            long storageCapacityKg = OptionalNonNegativeLong(obj, "storageCapacityKg", ctx);
            long taxBaseMinorPerDay = OptionalNonNegativeLong(obj, "taxBaseMinorPerDay", ctx);

            return new InfrastructureDefinition
            {
                Id = id,
                DisplayName = displayName,
                Role = role,
                TechTier = techTier,
                BuildCostMinor = buildCostMinor,
                BuildDays = buildDays,
                UpkeepMinorPerDay = upkeepMinorPerDay,
                ManpowerRequired = manpowerRequired,
                RequiresCoast = requiresCoast,
                FootprintMeters = footprintMeters,
                PreferredStructureStyle = preferredStyle,
                UnlockedUnitRoles = unlockedUnitRoles.AsReadOnly(),
                InputsPerDay = inputs,
                OutputsPerDay = outputs,
                DetectionRadiusMeters = detectionRadiusMeters,
                DefenseRadiusMeters = defenseRadiusMeters,
                HousingCapacity = housingCapacity,
                StorageCapacityKg = storageCapacityKg,
                TaxBaseMinorPerDay = taxBaseMinorPerDay
            };
        }

        private static List<string> ParseUnitRoles(List<object> raw, string ctx)
        {
            var result = new List<string>(raw.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < raw.Count; i++)
            {
                if (!(raw[i] is string role) || string.IsNullOrWhiteSpace(role))
                {
                    throw new PackValidationException("Expected non-empty unit role string in " + ctx + "[" + i + "].");
                }

                if (!ValidUnitRoles.Contains(role))
                {
                    throw new PackValidationException("Unknown unit role '" + role + "' in " + ctx + "[" + i + "].");
                }

                if (!seen.Add(role))
                {
                    throw new PackValidationException("Duplicate unit role '" + role + "' in " + ctx + ".");
                }

                result.Add(role);
            }

            return result;
        }

        private static Dictionary<MaterialGood, int> ParseGoodMap(Dictionary<string, object> map, string ctx)
        {
            var result = new Dictionary<MaterialGood, int>();
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (!MaterialGoodRegistry.TryParseName(kv.Key, out MaterialGood good))
                {
                    throw new PackValidationException("Unknown material good '" + kv.Key + "' in " + ctx + ".");
                }

                if (!(kv.Value is long qty) || qty <= 0L || qty > int.MaxValue)
                {
                    throw new PackValidationException(
                        "Good quantity for '" + kv.Key + "' in " + ctx + " must be a positive Int32 integer.");
                }

                result[good] = (int)qty;
            }

            return result;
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

        private static Dictionary<string, object> RequireObject(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                throw new PackValidationException("Missing required object '" + key + "' in " + ctx + ".");
            }

            return AsObject(val, ctx + "." + key);
        }

        private static List<object> RequireArray(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val) || !(val is List<object> list))
            {
                throw new PackValidationException("Missing or invalid array '" + key + "' in " + ctx + ".");
            }

            return list;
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

        private static int OptionalNonNegativeInt(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                return 0;
            }

            if (!(val is long l) || l < 0L || l > int.MaxValue)
            {
                throw new PackValidationException("Optional integer '" + key + "' must be non-negative Int32 in " + ctx + ".");
            }

            return (int)l;
        }

        private static long OptionalNonNegativeLong(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object val))
            {
                return 0L;
            }

            if (!(val is long l) || l < 0L)
            {
                throw new PackValidationException("Optional integer '" + key + "' must be non-negative Int64 in " + ctx + ".");
            }

            return l;
        }
    }
}
