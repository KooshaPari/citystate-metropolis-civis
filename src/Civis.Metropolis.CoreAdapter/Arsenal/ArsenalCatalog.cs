using System;
using System.Collections.Generic;
using System.IO;

namespace Civis.Metropolis.CoreAdapter.Arsenal
{
    public enum ArsenalCategory
    {
        RangedIndirectAndMissile = 1,
        InfantryAndSpecialist = 2,
        SmallDronesAndAerial = 3,
        ArmoredAndTacticalVehicles = 4,
        Naval = 5
    }

    public enum UnitMobility
    {
        Stationary = 1,
        Foot = 2,
        Wheeled = 3,
        Tracked = 4,
        RotaryAir = 5,
        SmallDrone = 6,
        FixedWingAir = 7,
        Naval = 8
    }

    public sealed class ArsenalCatalogException : InvalidOperationException
    {
        public ArsenalCatalogException(string message) : base(message)
        {
        }

        public ArsenalCatalogException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    public sealed class ArsenalUnitDefinition
    {
        public string Id { get; }
        public string DisplayName { get; }
        public ArsenalCategory Category { get; }
        public UnitMobility Mobility { get; }
        public int TechTier { get; }
        public string RequiredFacilityRole { get; }
        public long MoneyCostMinor { get; }
        public int SteelCost { get; }
        public int FuelCost { get; }
        public int MunitionsCost { get; }
        public int BuildDays { get; }
        public int BatchSize { get; }
        public int MinRangeMeters { get; }
        public int MaxRangeMeters { get; }
        public bool IndirectFire { get; }
        public int SalvoSize { get; }
        public int AmmoPerSalvo { get; }
        public int CooldownTicks { get; }
        public int AntiArmorBp { get; }
        public int AntiInfantryBp { get; }
        public int AntiAirBp { get; }
        public int AntiStructureBp { get; }
        public int ArmorBp { get; }
        public int SpeedMetersPerTick { get; }

        public bool IsStationary => Mobility == UnitMobility.Stationary;
        public bool IsStationaryRanged => IndirectFire && Mobility == UnitMobility.Stationary;
        public bool IsMobileRanged => IndirectFire && Mobility != UnitMobility.Stationary;
        public bool IsSpammable => BatchSize > 1;

        public ArsenalUnitDefinition(
            string id,
            string displayName,
            ArsenalCategory category,
            UnitMobility mobility,
            int techTier,
            string requiredFacilityRole,
            long moneyCostMinor,
            int steelCost,
            int fuelCost,
            int munitionsCost,
            int buildDays,
            int batchSize,
            int minRangeMeters,
            int maxRangeMeters,
            bool indirectFire,
            int salvoSize,
            int ammoPerSalvo,
            int cooldownTicks,
            int antiArmorBp,
            int antiInfantryBp,
            int antiAirBp,
            int antiStructureBp,
            int armorBp,
            int speedMetersPerTick)
        {
            Id = id;
            DisplayName = displayName;
            Category = category;
            Mobility = mobility;
            TechTier = techTier;
            RequiredFacilityRole = requiredFacilityRole;
            MoneyCostMinor = moneyCostMinor;
            SteelCost = steelCost;
            FuelCost = fuelCost;
            MunitionsCost = munitionsCost;
            BuildDays = buildDays;
            BatchSize = batchSize;
            MinRangeMeters = minRangeMeters;
            MaxRangeMeters = maxRangeMeters;
            IndirectFire = indirectFire;
            SalvoSize = salvoSize;
            AmmoPerSalvo = ammoPerSalvo;
            CooldownTicks = cooldownTicks;
            AntiArmorBp = antiArmorBp;
            AntiInfantryBp = antiInfantryBp;
            AntiAirBp = antiAirBp;
            AntiStructureBp = antiStructureBp;
            ArmorBp = armorBp;
            SpeedMetersPerTick = speedMetersPerTick;
        }
    }

    public sealed class ArsenalCatalog
    {
        private readonly Dictionary<string, ArsenalUnitDefinition> _byId;

        /// <summary>
        /// PR #15: the single source of truth for Forces quick-spam button aliases.
        /// Every value MUST match a unit id in arsenal-units.json. The Unity mod bridge
        /// and the Unity-free ArsenalTests both validate against this table.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> QuickSpamAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "micro_fpv_kamikaze_drone", "micro_fpv_kamikaze_drone" },
                { "rifle_squad", "rifle_squad" },
                { "mortar_squad_81mm", "mortar_squad_81mm" },
                { "spg_howitzer_155mm", "spg_howitzer_155mm" },
                { "precision_mlrs_himars", "precision_mlrs_himars" },
                { "main_battle_tank", "main_battle_tank" },
                { "sam_site", "mobile_medium_sam_tel" },
                { "mobile_medium_sam_tel", "mobile_medium_sam_tel" },
                { "attack_helicopter", "attack_helicopter" },
                { "jet", "multirole_strike_jet" },
                { "multirole_strike_jet", "multirole_strike_jet" },
                { "patrol_boat", "fast_patrol_boat" },
                { "fast_patrol_boat", "fast_patrol_boat" },
                { "ifv", "tracked_ifv" },
                { "tracked_ifv", "tracked_ifv" },
                { "recon_uav", "male_strike_uav" },
                { "male_strike_uav", "male_strike_uav" }
            };

        public int SchemaVersion { get; }
        public string PackId { get; }
        public IReadOnlyList<ArsenalUnitDefinition> Units { get; }

        public ArsenalCatalog(int schemaVersion, string packId, IReadOnlyList<ArsenalUnitDefinition> units)
        {
            SchemaVersion = schemaVersion;
            PackId = packId;
            Units = units;
            _byId = new Dictionary<string, ArsenalUnitDefinition>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < units.Count; i++)
            {
                ArsenalUnitDefinition unit = units[i];
                _byId[unit.Id] = unit;
            }
        }

        public ArsenalUnitDefinition GetById(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !_byId.TryGetValue(id, out ArsenalUnitDefinition unit))
            {
                throw new KeyNotFoundException("Unknown arsenal unit id: " + (id ?? "<null>"));
            }

            return unit;
        }

        public bool TryGetById(string id, out ArsenalUnitDefinition unit)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                unit = null;
                return false;
            }

            return _byId.TryGetValue(id, out unit);
        }

        public IReadOnlyList<ArsenalUnitDefinition> GetByCategory(ArsenalCategory category)
        {
            List<ArsenalUnitDefinition> result = new List<ArsenalUnitDefinition>();
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].Category == category)
                {
                    result.Add(Units[i]);
                }
            }

            return result;
        }

        public IReadOnlyList<ArsenalUnitDefinition> GetByMobility(UnitMobility mobility)
        {
            List<ArsenalUnitDefinition> result = new List<ArsenalUnitDefinition>();
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].Mobility == mobility)
                {
                    result.Add(Units[i]);
                }
            }

            return result;
        }

        public IReadOnlyList<ArsenalUnitDefinition> GetRangedSystems(bool? stationaryOnly = null)
        {
            List<ArsenalUnitDefinition> result = new List<ArsenalUnitDefinition>();
            for (int i = 0; i < Units.Count; i++)
            {
                ArsenalUnitDefinition unit = Units[i];
                if (!unit.IndirectFire)
                {
                    continue;
                }

                if (stationaryOnly.HasValue && unit.IsStationary != stationaryOnly.Value)
                {
                    continue;
                }

                result.Add(unit);
            }

            return result;
        }
    }

    public static class ArsenalCatalogLoader
    {
        public static ArsenalCatalog LoadFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArsenalCatalogException("Arsenal catalog path is null or empty.");
            }

            if (!File.Exists(path))
            {
                throw new ArsenalCatalogException("Arsenal catalog file not found: " + path);
            }

            string json = File.ReadAllText(path);
            return LoadFromJson(json);
        }

        public static ArsenalCatalog LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new ArsenalCatalogException("Arsenal catalog JSON is null or empty.");
            }

            object parsed;
            try
            {
                parsed = MiniJsonParser.Parse(json);
            }
            catch (Exception ex)
            {
                throw new ArsenalCatalogException("Failed to parse arsenal catalog JSON: " + ex.Message, ex);
            }

            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null)
            {
                throw new ArsenalCatalogException("Arsenal catalog root must be a JSON object.");
            }

            int schemaVersion = RequireInt32(root, "schemaVersion", "root");
            if (schemaVersion != 1)
            {
                throw new ArsenalCatalogException("Unsupported arsenal catalog schemaVersion: " + schemaVersion);
            }

            string packId = RequireNonEmptyString(root, "packId", "root");

            if (!root.TryGetValue("units", out object unitsObj) || !(unitsObj is List<object> unitsList))
            {
                throw new ArsenalCatalogException("Arsenal catalog missing 'units' array.");
            }

            if (unitsList.Count == 0)
            {
                throw new ArsenalCatalogException("Arsenal catalog 'units' array must not be empty.");
            }

            List<ArsenalUnitDefinition> units = new List<ArsenalUnitDefinition>(unitsList.Count);
            HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < unitsList.Count; i++)
            {
                Dictionary<string, object> obj = unitsList[i] as Dictionary<string, object>;
                if (obj == null)
                {
                    throw new ArsenalCatalogException("Unit entry at index " + i + " must be a JSON object.");
                }

                string ctx = "units[" + i + "]";
                string id = RequireNonEmptyString(obj, "id", ctx);
                if (!seenIds.Add(id))
                {
                    throw new ArsenalCatalogException("Duplicate arsenal unit id: " + id);
                }

                ctx = "unit '" + id + "'";
                string displayName = RequireNonEmptyString(obj, "displayName", ctx);
                ArsenalCategory category = RequireEnum<ArsenalCategory>(obj, "category", ctx);
                UnitMobility mobility = RequireEnum<UnitMobility>(obj, "mobility", ctx);

                int techTier = RequireInt32(obj, "techTier", ctx);
                if (techTier < 1 || techTier > 4)
                {
                    throw new ArsenalCatalogException(ctx + ": techTier must be in 1..4.");
                }

                string requiredFacilityRole = RequireNonEmptyString(obj, "requiredFacilityRole", ctx);
                long moneyCostMinor = RequireInt64(obj, "moneyCostMinor", ctx);
                int steelCost = RequireInt32(obj, "steelCost", ctx);
                int fuelCost = RequireInt32(obj, "fuelCost", ctx);
                int munitionsCost = RequireInt32(obj, "munitionsCost", ctx);
                int buildDays = RequireInt32(obj, "buildDays", ctx);
                int batchSize = RequireInt32(obj, "batchSize", ctx);
                int minRangeMeters = RequireInt32(obj, "minRangeMeters", ctx);
                int maxRangeMeters = RequireInt32(obj, "maxRangeMeters", ctx);
                bool indirectFire = RequireBool(obj, "indirectFire", ctx);
                int salvoSize = RequireInt32(obj, "salvoSize", ctx);
                int ammoPerSalvo = RequireInt32(obj, "ammoPerSalvo", ctx);
                int cooldownTicks = RequireInt32(obj, "cooldownTicks", ctx);
                int antiArmorBp = RequireBp(obj, "antiArmorBp", ctx);
                int antiInfantryBp = RequireBp(obj, "antiInfantryBp", ctx);
                int antiAirBp = RequireBp(obj, "antiAirBp", ctx);
                int antiStructureBp = RequireBp(obj, "antiStructureBp", ctx);
                int armorBp = RequireBp(obj, "armorBp", ctx);
                int speedMetersPerTick = RequireInt32(obj, "speedMetersPerTick", ctx);

                if (moneyCostMinor <= 0)
                {
                    throw new ArsenalCatalogException(ctx + ": moneyCostMinor must be > 0.");
                }

                if (steelCost < 0 || fuelCost < 0 || munitionsCost < 0)
                {
                    throw new ArsenalCatalogException(ctx + ": resource costs must be >= 0.");
                }

                if (buildDays <= 0)
                {
                    throw new ArsenalCatalogException(ctx + ": buildDays must be > 0.");
                }

                if (batchSize <= 0)
                {
                    throw new ArsenalCatalogException(ctx + ": batchSize must be > 0.");
                }

                if (minRangeMeters < 0 || maxRangeMeters <= 0 || minRangeMeters > maxRangeMeters)
                {
                    throw new ArsenalCatalogException(ctx + ": invalid range [" + minRangeMeters + ", " + maxRangeMeters + "].");
                }

                if (salvoSize <= 0 || ammoPerSalvo <= 0 || cooldownTicks <= 0)
                {
                    throw new ArsenalCatalogException(ctx + ": salvoSize, ammoPerSalvo, and cooldownTicks must be > 0.");
                }

                if (mobility == UnitMobility.Stationary && speedMetersPerTick != 0)
                {
                    throw new ArsenalCatalogException(ctx + ": Stationary unit must have speedMetersPerTick == 0.");
                }

                if (mobility != UnitMobility.Stationary && speedMetersPerTick <= 0)
                {
                    throw new ArsenalCatalogException(ctx + ": Mobile unit must have speedMetersPerTick > 0.");
                }

                units.Add(new ArsenalUnitDefinition(
                    id,
                    displayName,
                    category,
                    mobility,
                    techTier,
                    requiredFacilityRole,
                    moneyCostMinor,
                    steelCost,
                    fuelCost,
                    munitionsCost,
                    buildDays,
                    batchSize,
                    minRangeMeters,
                    maxRangeMeters,
                    indirectFire,
                    salvoSize,
                    ammoPerSalvo,
                    cooldownTicks,
                    antiArmorBp,
                    antiInfantryBp,
                    antiAirBp,
                    antiStructureBp,
                    armorBp,
                    speedMetersPerTick));
            }

            return new ArsenalCatalog(schemaVersion, packId, units);
        }

        private static string RequireNonEmptyString(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object value) || !(value is string s) || string.IsNullOrWhiteSpace(s))
            {
                throw new ArsenalCatalogException(ctx + ": missing or empty string '" + key + "'.");
            }

            return s.Trim();
        }

        private static TEnum RequireEnum<TEnum>(Dictionary<string, object> obj, string key, string ctx) where TEnum : struct
        {
            string raw = RequireNonEmptyString(obj, key, ctx);
            if (!Enum.TryParse<TEnum>(raw, ignoreCase: false, out TEnum parsed) || !Enum.IsDefined(typeof(TEnum), parsed))
            {
                throw new ArsenalCatalogException(ctx + ": invalid " + typeof(TEnum).Name + " value '" + raw + "' for '" + key + "'.");
            }

            return parsed;
        }

        private static bool RequireBool(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object value) || !(value is bool b))
            {
                throw new ArsenalCatalogException(ctx + ": missing or non-boolean '" + key + "'.");
            }

            return b;
        }

        private static long RequireInt64(Dictionary<string, object> obj, string key, string ctx)
        {
            if (!obj.TryGetValue(key, out object value))
            {
                throw new ArsenalCatalogException(ctx + ": missing integer '" + key + "'.");
            }

            if (value is long l)
            {
                return l;
            }

            if (value is int i)
            {
                return i;
            }

            throw new ArsenalCatalogException(ctx + ": '" + key + "' must be an integer.");
        }

        private static int RequireInt32(Dictionary<string, object> obj, string key, string ctx)
        {
            long val = RequireInt64(obj, key, ctx);
            if (val < int.MinValue || val > int.MaxValue)
            {
                throw new ArsenalCatalogException(ctx + ": '" + key + "' out of Int32 range.");
            }

            return (int)val;
        }

        private static int RequireBp(Dictionary<string, object> obj, string key, string ctx)
        {
            int val = RequireInt32(obj, key, ctx);
            if (val < 0 || val > 10000)
            {
                throw new ArsenalCatalogException(ctx + ": '" + key + "' must be in basis points 0..10000.");
            }

            return val;
        }
    }
}
