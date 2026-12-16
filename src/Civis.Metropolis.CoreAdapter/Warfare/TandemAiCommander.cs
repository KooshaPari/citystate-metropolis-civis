using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Planning;

namespace Civis.Metropolis.CoreAdapter.Warfare
{
    /// <summary>EAW:FoC-inspired base-pad and military infrastructure roles (T1..T4).</summary>
    public enum AiStructureRole : byte
    {
        CommandHq = 0,
        SupplyDepot = 1,
        PowerIndustrialYard = 2,
        CivilianDistrict = 3,
        Barracks = 4,
        MotorPool = 5,
        RadarStation = 6,
        SamBattery = 7,
        FrontierFob = 8,
        ArtilleryFirebase = 9,
        Airfield = 10,
        NavalPier = 11
    }

    /// <summary>Combined-arms unit roles produced under strict Player/AI rule symmetry.</summary>
    public enum CombinedArmsUnitRole : byte
    {
        IFV = 0,
        MBT = 1,
        Artillery = 2,
        ReconUav = 3,
        StrikeUav = 4,
        SamUnit = 5,
        PatrolBoat = 6
    }

    /// <summary>Operational bilateral posture derived from DiplomacyEngine / WorldBox triggers.</summary>
    public enum AiThreatPosture : byte
    {
        Peaceful = 0,
        Tense = 1,
        BorderSkirmish = 2,
        ActiveConflict = 3,
        WhisperOfWar = 4
    }

    /// <summary>Deterministic action kinds emitted by TandemAiCommander.</summary>
    public enum AiActionKind : byte
    {
        BuildStructure = 0,
        UpgradeTechTier = 1,
        ProduceUnit = 2,
        ClaimFrontierTile = 3,
        DispatchTradeConvoy = 4,
        GarrisonBorder = 5,
        EvaluateBilateralPact = 6,
        RallyAtFrontierFob = 7,
        AdvanceAlongCorridor = 8,
        LaunchReconSortie = 9,
        LaunchStrikeSortie = 10,
        FireArtillerySupport = 11,
        DefendHqFallback = 12,
        ProposeCeasefire = 13
    }

    /// <summary>Immutable integer cost and tech requirement for one structure role.</summary>
    public readonly struct StructureBuildSpec
    {
        public readonly AiStructureRole Role;
        public readonly int MinTechTier;
        public readonly long TreasuryCostMinor;
        public readonly long SteelPartsCost;
        public readonly long FuelCost;
        public readonly bool RequiresCoastal;
        public readonly bool IsDefensiveBorderStructure;

        public StructureBuildSpec(
            AiStructureRole role,
            int minTechTier,
            long treasuryCostMinor,
            long steelPartsCost,
            long fuelCost,
            bool requiresCoastal,
            bool isDefensiveBorderStructure)
        {
            Role = role;
            MinTechTier = minTechTier;
            TreasuryCostMinor = treasuryCostMinor;
            SteelPartsCost = steelPartsCost;
            FuelCost = fuelCost;
            RequiresCoastal = requiresCoastal;
            IsDefensiveBorderStructure = isDefensiveBorderStructure;
        }
    }

    /// <summary>Immutable integer cost, prerequisite structure, and core UnitClass mapping.</summary>
    public readonly struct UnitProductionSpec
    {
        public readonly CombinedArmsUnitRole Role;
        public readonly AiStructureRole RequiredStructure;
        public readonly int MinTechTier;
        public readonly long TreasuryCostMinor;
        public readonly long SteelPartsCost;
        public readonly long FuelCost;
        public readonly long MunitionsCost;
        public readonly bool RequiresCoastal;
        public readonly Domain Domain;
        public readonly UnitClass CoreUnitClass;

        public UnitProductionSpec(
            CombinedArmsUnitRole role,
            AiStructureRole requiredStructure,
            int minTechTier,
            long treasuryCostMinor,
            long steelPartsCost,
            long fuelCost,
            long munitionsCost,
            bool requiresCoastal,
            Domain domain,
            UnitClass coreUnitClass)
        {
            Role = role;
            RequiredStructure = requiredStructure;
            MinTechTier = minTechTier;
            TreasuryCostMinor = treasuryCostMinor;
            SteelPartsCost = steelPartsCost;
            FuelCost = fuelCost;
            MunitionsCost = munitionsCost;
            RequiresCoastal = requiresCoastal;
            Domain = domain;
            CoreUnitClass = coreUnitClass;
        }
    }

    /// <summary>Result of strict Player/AI symmetric unit-production validation.</summary>
    public readonly struct UnitProductionValidation
    {
        public readonly bool Allowed;
        public readonly string Reason;
        public readonly UnitProductionSpec Spec;

        public UnitProductionValidation(bool allowed, string reason, UnitProductionSpec spec)
        {
            Allowed = allowed;
            Reason = reason ?? string.Empty;
            Spec = spec;
        }
    }

    /// <summary>Bilateral frontier vector and diplomatic stance toward one rival polity.</summary>
    public sealed class RivalBorderVector
    {
        public uint RivalPolityId { get; set; }
        public TileCoord ClosestOwnedTile { get; set; }
        public TileCoord RivalFrontierTile { get; set; }
        public int DistanceTiles { get; set; }
        public int FrictionMilli { get; set; }
        public int Standing { get; set; }
        public DiplomaticState DiplomaticState { get; set; } = DiplomaticState.Cooperative;
        public AiThreatPosture Posture { get; set; } = AiThreatPosture.Peaceful;
        public bool HasTradePact { get; set; }
        public bool HasNonAggressionPact { get; set; }
        public bool WhisperOfWarActive { get; set; }

        public bool IsHostilePosture
        {
            get
            {
                return Posture == AiThreatPosture.BorderSkirmish
                    || Posture == AiThreatPosture.ActiveConflict
                    || Posture == AiThreatPosture.WhisperOfWar
                    || WhisperOfWarActive
                    || DiplomaticState == DiplomaticState.ActiveConflict
                    || DiplomaticState == DiplomaticState.Escalating;
            }
        }
    }

    /// <summary>Detected hostile unit contact used for tactical defense and fire support.</summary>
    public sealed class ActiveThreatContact
    {
        public uint ContactUnitId { get; set; }
        public uint HostilePolityId { get; set; }
        public TileCoord Tile { get; set; }
        public Domain Domain { get; set; } = Domain.Land;
        public int EstimatedStrengthBp { get; set; } = 1000;
        public bool ThreatensHq { get; set; }
    }

    /// <summary>
    /// Host-neutral operational snapshot of one polity evaluated by TandemAiCommander.
    /// All economic, diplomatic, stock, and combat quantities are integers / basis points.
    /// </summary>
    public sealed class AiPolitySituation
    {
        public uint PolityId { get; set; }
        public long Tick { get; set; }
        public PolityPersonality Personality { get; set; } = PolityPersonality.Expansionist;
        public int TechTier { get; set; } = 1;
        public bool IsPlayerPolity { get; set; }

        public long TreasuryMinor { get; set; }
        public long FuelStock { get; set; }
        public long SteelPartsStock { get; set; }
        public long MunitionsStock { get; set; }

        public int SupplyLevelBp { get; set; } = CivisConstants.BasisPointsMax;
        public int WarExhaustionBp { get; set; }
        public int FriendlyCombatStrengthBp { get; set; }
        public int HostileCombatStrengthBp { get; set; }

        public TileCoord HqTile { get; set; }
        public bool HasCoastalAccess { get; set; }
        public TileCoord? CoastalTile { get; set; }

        public List<TileCoord> OwnedTiles { get; } = new List<TileCoord>();
        public List<TileCoord> ClaimableFrontierTiles { get; } = new List<TileCoord>();
        public List<TileCoord> RoadCorridorTiles { get; } = new List<TileCoord>();
        public Dictionary<AiStructureRole, int> StructureCounts { get; } = new Dictionary<AiStructureRole, int>();
        public Dictionary<CombinedArmsUnitRole, int> UnitCounts { get; } = new Dictionary<CombinedArmsUnitRole, int>();
        public List<RivalBorderVector> RivalBorders { get; } = new List<RivalBorderVector>();
        public List<ActiveThreatContact> ThreatContacts { get; } = new List<ActiveThreatContact>();

        public int GetStructureCount(AiStructureRole role)
        {
            return StructureCounts.TryGetValue(role, out int count) ? Math.Max(0, count) : 0;
        }

        public int GetUnitCount(CombinedArmsUnitRole role)
        {
            return UnitCounts.TryGetValue(role, out int count) ? Math.Max(0, count) : 0;
        }

        public int TotalStructureCount()
        {
            int sum = 0;
            foreach (var kv in StructureCounts)
            {
                if (kv.Value > 0)
                {
                    sum += kv.Value;
                }
            }

            return sum;
        }

        public int TotalCombatUnitCount()
        {
            int sum = 0;
            foreach (var kv in UnitCounts)
            {
                if (kv.Value > 0)
                {
                    sum += kv.Value;
                }
            }

            return sum;
        }
    }

    /// <summary>Prioritized deterministic order emitted by TandemAiCommander.</summary>
    public sealed class AiActionOrder
    {
        public uint PolityId { get; set; }
        public long Tick { get; set; }
        public int Priority { get; set; }
        public AiActionKind Kind { get; set; }
        public AiStructureRole? StructureRole { get; set; }
        public CombinedArmsUnitRole? UnitRole { get; set; }
        public TileCoord TargetTile { get; set; }
        public bool HasTargetTile { get; set; }
        public int FacingHeadingIndex { get; set; }
        public int FacingDegrees { get; set; }
        public uint CounterpartyPolityId { get; set; }
        public TreatyType? ProposedTreaty { get; set; }
        public int TargetTechTier { get; set; }
        public long TreasuryCostMinor { get; set; }
        public long SteelPartsCost { get; set; }
        public long FuelCost { get; set; }
        public long MunitionsCost { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>Combined tick summary bridging Wsii.Civis.Core LordAiPlannerSystem + TandemAiCommander.</summary>
    public sealed class TandemWorldTickReport
    {
        public long Tick { get; set; }
        public PlannerTickResult CorePlannerResult { get; set; }
        public DiplomacyTickSummary DiplomacySummary { get; set; }
        public Dictionary<uint, List<AiActionOrder>> OrdersByPolity { get; } =
            new Dictionary<uint, List<AiActionOrder>>();
        public int AirSortieReadyCount { get; set; }
        public int NavalOperationalCount { get; set; }
    }

    /// <summary>
    /// EAW:FoC + Paradox + WorldBox + Manor Lords Autonomous Opposing AI Commander.
    /// Builds directly on top of Wsii.Civis.Core's LordAiPlannerSystem, DiplomacyEngine,
    /// LandCombatEngine, AirCombatEngine, and NavalEngine with strict Player/AI rule symmetry
    /// and deterministic integer/basis-point math. Zero Unity references.
    /// </summary>
    public sealed class TandemAiCommander
    {
        public const int MinTechTier = 1;
        public const int MaxTechTier = 4;
        public const int CeasefireWarExhaustionBp = 7500;
        public const int OutnumberedFallbackRatioBp = 6667; // Fallback to HQ when friendly < 66.67% of hostile
        public const long TileClaimCostMinor = 60000L;
        public const long ReconMunitionsReserve = 6L;
        public const long StrikeMunitionsReserve = 12L;
        public const long ArtilleryMunitionsReserve = 10L;
        public const long SortieFuelReserve = 8L;

        private static readonly Dictionary<AiStructureRole, StructureBuildSpec> StructureSpecs =
            new Dictionary<AiStructureRole, StructureBuildSpec>
            {
                [AiStructureRole.CommandHq] = new StructureBuildSpec(
                    AiStructureRole.CommandHq, 1, 100000L, 0L, 0L, false, false),
                [AiStructureRole.SupplyDepot] = new StructureBuildSpec(
                    AiStructureRole.SupplyDepot, 1, 80000L, 0L, 0L, false, false),
                [AiStructureRole.PowerIndustrialYard] = new StructureBuildSpec(
                    AiStructureRole.PowerIndustrialYard, 1, 120000L, 0L, 0L, false, false),
                [AiStructureRole.CivilianDistrict] = new StructureBuildSpec(
                    AiStructureRole.CivilianDistrict, 1, 100000L, 0L, 0L, false, false),
                [AiStructureRole.Barracks] = new StructureBuildSpec(
                    AiStructureRole.Barracks, 1, 150000L, 0L, 0L, false, false),
                [AiStructureRole.MotorPool] = new StructureBuildSpec(
                    AiStructureRole.MotorPool, 2, 240000L, 25L, 5L, false, false),
                [AiStructureRole.RadarStation] = new StructureBuildSpec(
                    AiStructureRole.RadarStation, 2, 180000L, 15L, 5L, false, true),
                [AiStructureRole.SamBattery] = new StructureBuildSpec(
                    AiStructureRole.SamBattery, 2, 220000L, 20L, 5L, false, true),
                [AiStructureRole.FrontierFob] = new StructureBuildSpec(
                    AiStructureRole.FrontierFob, 2, 200000L, 20L, 5L, false, true),
                [AiStructureRole.ArtilleryFirebase] = new StructureBuildSpec(
                    AiStructureRole.ArtilleryFirebase, 3, 300000L, 35L, 10L, false, true),
                [AiStructureRole.Airfield] = new StructureBuildSpec(
                    AiStructureRole.Airfield, 3, 450000L, 50L, 20L, false, false),
                [AiStructureRole.NavalPier] = new StructureBuildSpec(
                    AiStructureRole.NavalPier, 2, 260000L, 30L, 10L, true, false)
            };

        private static readonly Dictionary<CombinedArmsUnitRole, UnitProductionSpec> UnitSpecs =
            new Dictionary<CombinedArmsUnitRole, UnitProductionSpec>
            {
                [CombinedArmsUnitRole.IFV] = new UnitProductionSpec(
                    CombinedArmsUnitRole.IFV, AiStructureRole.Barracks, 1,
                    120000L, 12L, 6L, 8L, false, Domain.Land, UnitClass.Infantry),
                [CombinedArmsUnitRole.MBT] = new UnitProductionSpec(
                    CombinedArmsUnitRole.MBT, AiStructureRole.MotorPool, 2,
                    250000L, 30L, 14L, 16L, false, Domain.Land, UnitClass.Armor),
                [CombinedArmsUnitRole.SamUnit] = new UnitProductionSpec(
                    CombinedArmsUnitRole.SamUnit, AiStructureRole.SamBattery, 2,
                    220000L, 22L, 10L, 18L, false, Domain.Land, UnitClass.Armor),
                [CombinedArmsUnitRole.PatrolBoat] = new UnitProductionSpec(
                    CombinedArmsUnitRole.PatrolBoat, AiStructureRole.NavalPier, 2,
                    200000L, 24L, 16L, 12L, true, Domain.Sea, UnitClass.PatrolCraft),
                [CombinedArmsUnitRole.Artillery] = new UnitProductionSpec(
                    CombinedArmsUnitRole.Artillery, AiStructureRole.ArtilleryFirebase, 3,
                    280000L, 28L, 12L, 24L, false, Domain.Land, UnitClass.Artillery),
                [CombinedArmsUnitRole.ReconUav] = new UnitProductionSpec(
                    CombinedArmsUnitRole.ReconUav, AiStructureRole.Airfield, 3,
                    180000L, 15L, 12L, 4L, false, Domain.Air, UnitClass.Recon),
                [CombinedArmsUnitRole.StrikeUav] = new UnitProductionSpec(
                    CombinedArmsUnitRole.StrikeUav, AiStructureRole.Airfield, 4,
                    320000L, 26L, 18L, 22L, false, Domain.Air, UnitClass.CAS)
            };

        public static StructureBuildSpec GetStructureSpec(AiStructureRole role)
        {
            if (!StructureSpecs.TryGetValue(role, out var spec))
            {
                throw new ArgumentOutOfRangeException(nameof(role), "Unknown AiStructureRole: " + role);
            }

            return spec;
        }

        public static UnitProductionSpec GetUnitSpec(CombinedArmsUnitRole role)
        {
            if (!UnitSpecs.TryGetValue(role, out var spec))
            {
                throw new ArgumentOutOfRangeException(nameof(role), "Unknown CombinedArmsUnitRole: " + role);
            }

            return spec;
        }

        public static long GetTechUpgradeTreasuryCost(int targetTier)
        {
            switch (targetTier)
            {
                case 2: return 350000L;
                case 3: return 650000L;
                case 4: return 1100000L;
                default: throw new ArgumentOutOfRangeException(nameof(targetTier), "Target tech tier must be 2..4.");
            }
        }

        public static long GetTechUpgradeSteelCost(int targetTier)
        {
            switch (targetTier)
            {
                case 2: return 20L;
                case 3: return 45L;
                case 4: return 80L;
                default: throw new ArgumentOutOfRangeException(nameof(targetTier), "Target tech tier must be 2..4.");
            }
        }

        public static AiThreatPosture PostureFromDiplomaticState(DiplomaticState state, bool whisperOfWar = false)
        {
            if (whisperOfWar)
            {
                return AiThreatPosture.WhisperOfWar;
            }

            switch (state)
            {
                case DiplomaticState.ActiveConflict:
                    return AiThreatPosture.ActiveConflict;
                case DiplomaticState.Escalating:
                    return AiThreatPosture.BorderSkirmish;
                case DiplomaticState.Strained:
                case DiplomaticState.Sanctioned:
                case DiplomaticState.ColdWar:
                    return AiThreatPosture.Tense;
                default:
                    return AiThreatPosture.Peaceful;
            }
        }

        /// <summary>
        /// Computes integer heading index (0..23, 15 deg/step) and degrees (0..345) pointing
        /// from originTile directly toward targetTile using Wsii.Civis.Core.HullArmorState.BearingIndex.
        /// Zero floating point.
        /// </summary>
        public static void ComputeThreatBearing(
            TileCoord originTile,
            TileCoord targetTile,
            out int headingIndex,
            out int degrees)
        {
            if (originTile.Equals(targetTile))
            {
                headingIndex = 0;
                degrees = 0;
                return;
            }

            CombatPoint originPt = CombatPoint.FromTile(originTile);
            CombatPoint targetPt = CombatPoint.FromTile(targetTile);
            headingIndex = HullArmorState.BearingIndex(targetPt, originPt);
            degrees = headingIndex * CombatDirections.StepDegrees;
        }

        /// <summary>
        /// Strict Manor Lords / Paradox rule-symmetry validator used identically for Player and AI.
        /// Rejects unit production if prerequisite military structure, tech tier, coastal access,
        /// real treasury funds, or FIFO SteelParts/Fuel/Munitions are missing.
        /// </summary>
        public static UnitProductionValidation ValidateUnitProduction(
            AiPolitySituation situation,
            CombinedArmsUnitRole role)
        {
            if (situation == null)
            {
                throw new ArgumentNullException(nameof(situation));
            }

            ValidateSituationInputs(situation);
            UnitProductionSpec spec = GetUnitSpec(role);

            if (situation.TechTier < spec.MinTechTier)
            {
                return new UnitProductionValidation(false, "insufficient_tech_tier", spec);
            }

            if (situation.GetStructureCount(spec.RequiredStructure) <= 0)
            {
                return new UnitProductionValidation(false, "missing_required_structure:" + spec.RequiredStructure, spec);
            }

            if (spec.RequiresCoastal && !situation.HasCoastalAccess)
            {
                return new UnitProductionValidation(false, "coastal_required", spec);
            }

            if (situation.TreasuryMinor < spec.TreasuryCostMinor)
            {
                return new UnitProductionValidation(false, "insufficient_treasury", spec);
            }

            if (situation.SteelPartsStock < spec.SteelPartsCost)
            {
                return new UnitProductionValidation(false, "insufficient_steel_parts", spec);
            }

            if (situation.FuelStock < spec.FuelCost)
            {
                return new UnitProductionValidation(false, "insufficient_fuel", spec);
            }

            if (situation.MunitionsStock < spec.MunitionsCost)
            {
                return new UnitProductionValidation(false, "insufficient_munitions", spec);
            }

            return new UnitProductionValidation(true, "ok", spec);
        }

        /// <summary>
        /// Commits a symmetric unit production directly into CivisWorldState, deducting real cash
        /// via CivisLedger and real FIFO goods from CivisStore so neither Player nor AI can fabricate
        /// free units or free ammo.
        /// </summary>
        public static bool TryCommitUnitProduction(
            CivisWorldState world,
            uint polityId,
            uint homeSiteId,
            CombinedArmsUnitRole role,
            IReadOnlyDictionary<AiStructureRole, int> structureCounts,
            int techTier,
            bool hasCoastalAccess,
            long tick,
            out UnitGroupState spawnedUnit,
            out string reason)
        {
            spawnedUnit = null;
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (!world.Polities.TryGetValue(polityId, out var polity))
            {
                reason = "unknown_polity";
                return false;
            }

            if (!world.Sites.TryGetValue(homeSiteId, out var site) || site.OwnerPolityId != polityId)
            {
                reason = "unknown_or_foreign_site";
                return false;
            }

            if (world.Inventory == null)
            {
                reason = "missing_inventory";
                return false;
            }

            UnitProductionSpec spec = GetUnitSpec(role);
            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            string siteKey = "site:" + homeSiteId.ToString(CultureInfo.InvariantCulture);
            string munitionsResource = ResolveMunitionsResourceId(spec);

            long steelAvailable = world.Inventory.Available("construction_materials", ownerKey, siteKey);
            long fuelAvailable = world.Inventory.Available("fuel", ownerKey, siteKey);
            long munitionsAvailable = world.Inventory.Available(munitionsResource, ownerKey, siteKey);
            long ledgerCash = world.Ledger.Balance(ownerKey, "cash");

            var sit = new AiPolitySituation
            {
                PolityId = polityId,
                Tick = tick,
                TechTier = techTier,
                IsPlayerPolity = polity.Type == PolityType.Player,
                TreasuryMinor = Math.Min(polity.TreasuryMinor, ledgerCash),
                SteelPartsStock = steelAvailable,
                FuelStock = fuelAvailable,
                MunitionsStock = munitionsAvailable,
                HasCoastalAccess = hasCoastalAccess
            };

            if (structureCounts != null)
            {
                foreach (var kv in structureCounts)
                {
                    sit.StructureCounts[kv.Key] = kv.Value;
                }
            }

            UnitProductionValidation validation = ValidateUnitProduction(sit, role);
            if (!validation.Allowed)
            {
                reason = validation.Reason;
                return false;
            }

            // Deduct real FIFO stock and cash through the authoritative double-entry ledger.
            CivisConsumeResult consumedSteel = world.Inventory.Consume(
                "construction_materials", spec.SteelPartsCost, ownerKey, siteKey);
            CivisConsumeResult consumedFuel = world.Inventory.Consume(
                "fuel", spec.FuelCost, ownerKey, siteKey);
            CivisConsumeResult consumedMunitions = world.Inventory.Consume(
                munitionsResource, spec.MunitionsCost, ownerKey, siteKey);

            long totalMaterialBookCost = checked(
                consumedSteel.CostMinor + consumedFuel.CostMinor + consumedMunitions.CostMinor);
            if (totalMaterialBookCost > 0L)
            {
                world.Ledger.Post(ownerKey, "expense", "inventory", totalMaterialBookCost,
                    "unit_production_materials:" + role, tick);
            }

            world.Ledger.Post(ownerKey, "expense", "cash", spec.TreasuryCostMinor,
                "unit_production_cash:" + role, tick);
            polity.TreasuryMinor = world.Ledger.Balance(ownerKey, "cash");

            uint unitId = AllocateNextUnitId(world);
            spawnedUnit = new UnitGroupState
            {
                UnitId = unitId,
                PolityId = polityId,
                Domain = spec.Domain,
                Class = spec.CoreUnitClass,
                ArchetypeId = "civis.warfare." + role.ToString().ToLowerInvariant(),
                HomeSiteId = homeSiteId,
                Tile = site.Tile,
                WorldPosition = site.WorldPosition,
                HealthBp = CivisConstants.BasisPointsMax,
                MoraleBp = CivisConstants.BasisPointsMax,
                AmmoBp = CivisConstants.BasisPointsMax,
                SupplyBp = CivisConstants.BasisPointsMax,
                Order = UnitOrder.Hold,
                SubEntityCount = spec.Domain == Domain.Land ? (byte)8 : (byte)2,
                ActiveSubEntities = spec.Domain == Domain.Land ? (byte)8 : (byte)2
            };

            world.Units[unitId] = spawnedUnit;
            world.AssertAllInvariants();
            reason = "ok";
            return true;
        }

        /// <summary>
        /// Evaluates one polity snapshot and emits a deterministically ordered list of prioritized
        /// AiActionOrders covering EAW:FoC T1->T4 base progression, threat-vector defense orientation,
        /// rule-symmetric combined-arms production, and peaceful/wartime operational autonomy.
        /// </summary>
        public List<AiActionOrder> EvaluatePolity(AiPolitySituation situation)
        {
            if (situation == null)
            {
                throw new ArgumentNullException(nameof(situation));
            }

            ValidateSituationInputs(situation);

            var orders = new List<AiActionOrder>();
            long remTreasury = situation.TreasuryMinor;
            long remSteel = situation.SteelPartsStock;
            long remFuel = situation.FuelStock;
            long remMunitions = situation.MunitionsStock;

            RivalBorderVector primaryThreatRival = SelectHighestFrictionRival(situation.RivalBorders);
            RivalBorderVector activeWarRival = SelectMostUrgentHostileRival(situation.RivalBorders);
            bool atWarOrSkirmish = activeWarRival != null || HasActiveHostileContact(situation.ThreatContacts);

            // 1. EAW:FoC Tech & Base-Pad Progression (T1 -> T4)
            PlanBaseAndTechProgression(
                situation,
                primaryThreatRival,
                atWarOrSkirmish,
                ref remTreasury,
                ref remSteel,
                ref remFuel,
                orders);

            // 2. Manor Lords / Paradox Rule-Symmetry Combined-Arms Force Generation
            PlanUnitProduction(
                situation,
                atWarOrSkirmish,
                ref remTreasury,
                ref remSteel,
                ref remFuel,
                ref remMunitions,
                orders);

            // 3. WorldBox + Paradox Operational Autonomy (Peace vs Tension/War)
            if (atWarOrSkirmish)
            {
                PlanWartimeOperations(
                    situation,
                    activeWarRival ?? primaryThreatRival,
                    remFuel,
                    remMunitions,
                    orders);
            }
            else
            {
                PlanPeacetimeOperations(
                    situation,
                    primaryThreatRival,
                    ref remTreasury,
                    orders);
            }

            orders.Sort(CompareOrdersDeterministically);
            return orders;
        }

        /// <summary>
        /// Inspects CivisWorldState, LordAiPlannerSystem, DiplomacyEngine, LandCombatEngine,
        /// AirCombatEngine, and NavalEngine to build a live AiPolitySituation snapshot for any polity.
        /// </summary>
        public static AiPolitySituation BuildSituationFromWorld(
            CivisWorldState world,
            TileGrid grid,
            uint polityId,
            PolityPersonality personality,
            int techTier,
            IReadOnlyDictionary<AiStructureRole, int> structureCounts = null,
            bool hasCoastalAccess = false,
            TileCoord? coastalTile = null,
            int warExhaustionBp = 0,
            bool whisperOfWarActive = false,
            uint whisperTargetPolityId = 0u)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (!world.Polities.TryGetValue(polityId, out var polity))
            {
                throw new ArgumentException("Unknown polityId: " + polityId, nameof(polityId));
            }

            string ownerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            long ledgerCash = world.Ledger.Balance(ownerKey, "cash");
            long treasury = Math.Min(polity.TreasuryMinor, ledgerCash > 0L ? ledgerCash : polity.TreasuryMinor);

            long steel = 0L;
            long fuel = 0L;
            long munitions = 0L;
            int supplySum = 0;
            int siteCount = 0;

            var inferredStructures = new Dictionary<AiStructureRole, int>();
            TileCoord hqTile = new TileCoord(0, 0);

            foreach (BaseSiteState site in world.Sites.Values)
            {
                if (site.OwnerPolityId != polityId)
                {
                    continue;
                }

                siteCount++;
                supplySum += site.SupplyLevelBp;
                if (site.SiteId == polity.HqSiteId || site.Type == SiteType.MainHQ)
                {
                    hqTile = site.Tile;
                }

                AiStructureRole mapped = MapCoreSiteTypeToStructureRole(site.Type);
                inferredStructures[mapped] = inferredStructures.TryGetValue(mapped, out int c) ? c + 1 : 1;

                if (world.Inventory != null)
                {
                    string siteKey = "site:" + site.SiteId.ToString(CultureInfo.InvariantCulture);
                    steel = checked(steel + world.Inventory.Available("construction_materials", ownerKey, siteKey));
                    fuel = checked(fuel + world.Inventory.Available("fuel", ownerKey, siteKey));
                    munitions = checked(munitions
                        + world.Inventory.Available("small_arms_ammo", ownerKey, siteKey)
                        + world.Inventory.Available("heavy_ordnance", ownerKey, siteKey)
                        + world.Inventory.Available("air_munitions", ownerKey, siteKey));
                }
            }

            var situation = new AiPolitySituation
            {
                PolityId = polityId,
                Tick = world.CurrentTick,
                Personality = personality,
                TechTier = ContractMath.Clamp(techTier, MinTechTier, MaxTechTier),
                IsPlayerPolity = polity.Type == PolityType.Player,
                TreasuryMinor = Math.Max(0L, treasury),
                SteelPartsStock = steel,
                FuelStock = fuel,
                MunitionsStock = munitions,
                SupplyLevelBp = siteCount > 0 ? supplySum / siteCount : CivisConstants.BasisPointsMax,
                WarExhaustionBp = ContractMath.Clamp(warExhaustionBp, 0, CivisConstants.BasisPointsMax),
                HqTile = hqTile,
                HasCoastalAccess = hasCoastalAccess,
                CoastalTile = coastalTile
            };

            foreach (TileCoord t in polity.OwnedTiles)
            {
                situation.OwnedTiles.Add(t);
            }

            if (structureCounts != null)
            {
                foreach (var kv in structureCounts)
                {
                    situation.StructureCounts[kv.Key] = kv.Value;
                }
            }
            else
            {
                foreach (var kv in inferredStructures)
                {
                    situation.StructureCounts[kv.Key] = kv.Value;
                }
            }

            int friendlyStrength = 0;
            int hostileStrength = 0;

            foreach (UnitGroupState unit in world.Units.Values)
            {
                if (unit.HealthBp <= 0)
                {
                    continue;
                }

                if (unit.PolityId == polityId)
                {
                    CombinedArmsUnitRole uRole = MapCoreUnitClassToRole(unit.Class);
                    situation.UnitCounts[uRole] = situation.GetUnitCount(uRole) + 1;
                    friendlyStrength += unit.HealthBp;
                }
                else
                {
                    var rel = world.GetOrCreateRelation(polityId, unit.PolityId);
                    bool hostile = !DiplomaticStateRules.HoldsFire(rel.State)
                        || rel.State == DiplomaticState.ActiveConflict
                        || rel.State == DiplomaticState.Escalating
                        || (whisperOfWarActive && unit.PolityId == whisperTargetPolityId);
                    if (hostile)
                    {
                        hostileStrength += unit.HealthBp;
                        int distToHq = TileGrid.ChebyshevDistance(unit.Tile, hqTile);
                        situation.ThreatContacts.Add(new ActiveThreatContact
                        {
                            ContactUnitId = unit.UnitId,
                            HostilePolityId = unit.PolityId,
                            Tile = unit.Tile,
                            Domain = unit.Domain,
                            EstimatedStrengthBp = unit.HealthBp,
                            ThreatensHq = distToHq <= 2
                        });
                    }
                }
            }

            situation.FriendlyCombatStrengthBp = friendlyStrength;
            situation.HostileCombatStrengthBp = hostileStrength;

            foreach (PolityState rival in world.Polities.Values)
            {
                if (rival.PolityId == polityId)
                {
                    continue;
                }

                DiplomaticRelationState rel = world.GetOrCreateRelation(polityId, rival.PolityId);
                FindClosestTilePair(polity.OwnedTiles, rival.OwnedTiles, hqTile,
                    out TileCoord ownedClosest, out TileCoord rivalClosest, out int distTiles);

                bool hasTrade = HasActiveTreaty(rel, TreatyType.Trade);
                bool hasNap = HasActiveTreaty(rel, TreatyType.NonAggression);
                bool whisper = whisperOfWarActive && rival.PolityId == whisperTargetPolityId;

                situation.RivalBorders.Add(new RivalBorderVector
                {
                    RivalPolityId = rival.PolityId,
                    ClosestOwnedTile = ownedClosest,
                    RivalFrontierTile = rivalClosest,
                    DistanceTiles = distTiles,
                    FrictionMilli = rel.BorderTensionMilli,
                    Standing = rel.Standing,
                    DiplomaticState = rel.State,
                    Posture = PostureFromDiplomaticState(rel.State, whisper),
                    HasTradePact = hasTrade,
                    HasNonAggressionPact = hasNap,
                    WhisperOfWarActive = whisper
                });
            }

            return situation;
        }

        /// <summary>
        /// Runs a tandem tick directly atop Wsii.Civis.Core's LordAiPlannerSystem, DiplomacyEngine,
        /// AirCombatEngine, and NavalEngine, returning both core planner metrics and prioritized
        /// TandemAiCommander orders per AI polity.
        /// </summary>
        public TandemWorldTickReport AdvanceTandemWorldTick(
            CivisWorldState world,
            TileGrid grid,
            LordAiPlannerSystem lordPlanner,
            long tick,
            bool advanceDiplomacyDay = false,
            IReadOnlyDictionary<uint, PolityPersonality> personalities = null,
            IReadOnlyDictionary<uint, int> techTiers = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (grid == null) throw new ArgumentNullException(nameof(grid));

            var report = new TandemWorldTickReport { Tick = tick };
            world.CurrentTick = Math.Max(world.CurrentTick, tick);

            if (advanceDiplomacyDay)
            {
                report.DiplomacySummary = DiplomacyEngine.AdvanceDay(world, grid);
            }

            if (lordPlanner != null)
            {
                report.CorePlannerResult = lordPlanner.Tick(tick);
            }

            // Inspect air & naval readiness via core engines (zero duplication)
            foreach (UnitGroupState unit in world.Units.Values)
            {
                if (unit.Domain == Domain.Air && AirCombatEngine.CanLaunchSortie(world, unit.UnitId, out _))
                {
                    report.AirSortieReadyCount++;
                }
                else if (unit.Domain == Domain.Sea && unit.HealthBp > 0
                    && SliceWaterNavGrid.GetMinDraftMeters(unit.Class) < float.MaxValue)
                {
                    report.NavalOperationalCount++;
                }
            }

            foreach (PolityState polity in world.Polities.Values)
            {
                if (polity.Type == PolityType.Player || (polity.Flags & PolityFlags.AiEnabled) == 0)
                {
                    continue;
                }

                PolityPersonality personality = PolityPersonality.Expansionist;
                if (personalities != null && personalities.TryGetValue(polity.PolityId, out var p))
                {
                    personality = p;
                }

                int tier = 1;
                if (techTiers != null && techTiers.TryGetValue(polity.PolityId, out int t))
                {
                    tier = t;
                }

                AiPolitySituation sit = BuildSituationFromWorld(world, grid, polity.PolityId, personality, tier);
                report.OrdersByPolity[polity.PolityId] = EvaluatePolity(sit);
            }

            return report;
        }

        private void PlanBaseAndTechProgression(
            AiPolitySituation sit,
            RivalBorderVector highestFrictionRival,
            bool atWarOrSkirmish,
            ref long remTreasury,
            ref long remSteel,
            ref long remFuel,
            List<AiActionOrder> orders)
        {
            // Core T1 bootstrap chain — never sits idle with starter money and zero infra!
            bool hasHq = sit.GetStructureCount(AiStructureRole.CommandHq) > 0;
            if (!hasHq)
            {
                TryQueueStructure(sit, AiStructureRole.CommandHq, 1000, sit.HqTile, 0, 0,
                    "bootstrap_command_hq", ref remTreasury, ref remSteel, ref remFuel, orders);
                // Once HQ is queued, also allow queuing initial eco pads if starter budget covers them.
            }

            bool hasSupply = sit.GetStructureCount(AiStructureRole.SupplyDepot) > 0;
            bool hasPowerInd = sit.GetStructureCount(AiStructureRole.PowerIndustrialYard) > 0;
            bool hasCivDistrict = sit.GetStructureCount(AiStructureRole.CivilianDistrict) > 0;
            bool hasBarracks = sit.GetStructureCount(AiStructureRole.Barracks) > 0;

            int ecoBoost = sit.Personality == PolityPersonality.Mercantile ? 30 : 0;
            if (!hasSupply)
            {
                TryQueueStructure(sit, AiStructureRole.SupplyDepot, 940 + ecoBoost, sit.HqTile, 0, 0,
                    "bootstrap_supply_depot", ref remTreasury, ref remSteel, ref remFuel, orders);
            }

            if (!hasPowerInd)
            {
                TryQueueStructure(sit, AiStructureRole.PowerIndustrialYard, 920 + ecoBoost, sit.HqTile, 0, 0,
                    "bootstrap_power_industrial_yard", ref remTreasury, ref remSteel, ref remFuel, orders);
            }

            if (!hasCivDistrict)
            {
                TryQueueStructure(sit, AiStructureRole.CivilianDistrict, 900 + ecoBoost, sit.HqTile, 0, 0,
                    "bootstrap_civilian_district", ref remTreasury, ref remSteel, ref remFuel, orders);
            }

            if (!hasBarracks && (hasHq || orders.Count > 0))
            {
                int milBoost = (atWarOrSkirmish || sit.Personality == PolityPersonality.Raider) ? 45 : 0;
                TryQueueStructure(sit, AiStructureRole.Barracks, 860 + milBoost, sit.HqTile, 0, 0,
                    "t1_barracks", ref remTreasury, ref remSteel, ref remFuel, orders);
            }

            // Determine threat-facing frontier tile & bearing for defensive structures.
            TileCoord defenseTile = SelectDefenseTile(sit, highestFrictionRival);
            int defHeading = 0;
            int defDegrees = 0;
            if (highestFrictionRival != null)
            {
                ComputeThreatBearing(defenseTile, highestFrictionRival.RivalFrontierTile, out defHeading, out defDegrees);
            }

            // Tech tier progression (T1 -> T2 -> T3 -> T4)
            if (sit.TechTier == 1 && hasHq && hasSupply && hasPowerInd && hasCivDistrict && hasBarracks)
            {
                TryQueueTechUpgrade(sit, 2, 850, "advance_tech_t2", ref remTreasury, ref remSteel, orders);
            }

            if (sit.TechTier >= 2)
            {
                int fortBoost = sit.Personality == PolityPersonality.Fortifier ? 55 : 0;
                int warBoost = atWarOrSkirmish ? 40 : 0;

                if (sit.GetStructureCount(AiStructureRole.MotorPool) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.MotorPool, 830 + warBoost, sit.HqTile, 0, 0,
                        "t2_motor_pool", ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.GetStructureCount(AiStructureRole.RadarStation) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.RadarStation, 810 + fortBoost + warBoost,
                        defenseTile, defHeading, defDegrees, "t2_threat_vector_radar",
                        ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.GetStructureCount(AiStructureRole.SamBattery) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.SamBattery, 800 + fortBoost + warBoost,
                        defenseTile, defHeading, defDegrees, "t2_threat_vector_sam",
                        ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.GetStructureCount(AiStructureRole.FrontierFob) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.FrontierFob, 790 + fortBoost + warBoost,
                        defenseTile, defHeading, defDegrees, "t2_threat_vector_fob",
                        ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.HasCoastalAccess && sit.CoastalTile.HasValue
                    && sit.GetStructureCount(AiStructureRole.NavalPier) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.NavalPier, 760, sit.CoastalTile.Value, 0, 0,
                        "t2_coastal_naval_pier", ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.TechTier == 2
                    && sit.GetStructureCount(AiStructureRole.MotorPool) > 0
                    && (sit.GetStructureCount(AiStructureRole.RadarStation) > 0
                        || sit.GetStructureCount(AiStructureRole.FrontierFob) > 0))
                {
                    TryQueueTechUpgrade(sit, 3, 780, "advance_tech_t3", ref remTreasury, ref remSteel, orders);
                }
            }

            if (sit.TechTier >= 3)
            {
                int warBoost = atWarOrSkirmish ? 35 : 0;

                if (sit.GetStructureCount(AiStructureRole.ArtilleryFirebase) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.ArtilleryFirebase, 770 + warBoost,
                        defenseTile, defHeading, defDegrees, "t3_artillery_firebase",
                        ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.GetStructureCount(AiStructureRole.Airfield) == 0)
                {
                    TryQueueStructure(sit, AiStructureRole.Airfield, 755 + warBoost,
                        sit.HqTile, defHeading, defDegrees, "t3_airfield",
                        ref remTreasury, ref remSteel, ref remFuel, orders);
                }

                if (sit.TechTier == 3
                    && (sit.GetStructureCount(AiStructureRole.ArtilleryFirebase) > 0
                        || sit.GetStructureCount(AiStructureRole.Airfield) > 0))
                {
                    TryQueueTechUpgrade(sit, 4, 740, "advance_tech_t4", ref remTreasury, ref remSteel, orders);
                }
            }
        }

        private void PlanUnitProduction(
            AiPolitySituation sit,
            bool atWarOrSkirmish,
            ref long remTreasury,
            ref long remSteel,
            ref long remFuel,
            ref long remMunitions,
            List<AiActionOrder> orders)
        {
            // Target unit caps scale with posture & personality; never fabricate free units!
            int targetIfv = atWarOrSkirmish ? 4 : 2;
            int targetMbt = atWarOrSkirmish ? 3 : 1;
            int targetArtillery = atWarOrSkirmish ? 2 : 1;
            int targetSam = sit.Personality == PolityPersonality.Fortifier ? 2 : 1;
            int targetRecon = 1;
            int targetStrike = atWarOrSkirmish ? 2 : 1;
            int targetPatrol = sit.HasCoastalAccess ? (atWarOrSkirmish ? 2 : 1) : 0;

            var plan = new[]
            {
                (CombinedArmsUnitRole.MBT, targetMbt, atWarOrSkirmish ? 730 : 610),
                (CombinedArmsUnitRole.IFV, targetIfv, atWarOrSkirmish ? 720 : 600),
                (CombinedArmsUnitRole.SamUnit, targetSam, sit.Personality == PolityPersonality.Fortifier ? 715 : 590),
                (CombinedArmsUnitRole.Artillery, targetArtillery, atWarOrSkirmish ? 710 : 585),
                (CombinedArmsUnitRole.ReconUav, targetRecon, atWarOrSkirmish ? 705 : 580),
                (CombinedArmsUnitRole.StrikeUav, targetStrike, atWarOrSkirmish ? 700 : 570),
                (CombinedArmsUnitRole.PatrolBoat, targetPatrol, atWarOrSkirmish ? 680 : 565)
            };

            for (int i = 0; i < plan.Length; i++)
            {
                CombinedArmsUnitRole role = plan[i].Item1;
                int desiredCount = plan[i].Item2;
                int priority = plan[i].Item3;

                if (sit.GetUnitCount(role) >= desiredCount)
                {
                    continue;
                }

                // Evaluate strict rule symmetry against REMAINING unallocated budget.
                var budgetView = CreateBudgetView(sit, remTreasury, remSteel, remFuel, remMunitions);
                UnitProductionValidation validation = ValidateUnitProduction(budgetView, role);
                if (!validation.Allowed)
                {
                    continue;
                }

                UnitProductionSpec spec = validation.Spec;
                remTreasury -= spec.TreasuryCostMinor;
                remSteel -= spec.SteelPartsCost;
                remFuel -= spec.FuelCost;
                remMunitions -= spec.MunitionsCost;

                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = priority,
                    Kind = AiActionKind.ProduceUnit,
                    UnitRole = role,
                    StructureRole = spec.RequiredStructure,
                    TargetTile = spec.RequiresCoastal && sit.CoastalTile.HasValue ? sit.CoastalTile.Value : sit.HqTile,
                    HasTargetTile = true,
                    TreasuryCostMinor = spec.TreasuryCostMinor,
                    SteelPartsCost = spec.SteelPartsCost,
                    FuelCost = spec.FuelCost,
                    MunitionsCost = spec.MunitionsCost,
                    Reason = "symmetric_produce_" + role
                });
            }
        }

        private void PlanPeacetimeOperations(
            AiPolitySituation sit,
            RivalBorderVector primaryBorder,
            ref long remTreasury,
            List<AiActionOrder> orders)
        {
            // 1. Claim strategic frontier tile
            if (sit.ClaimableFrontierTiles.Count > 0 && remTreasury >= TileClaimCostMinor)
            {
                TileCoord chosen = SelectBestClaimTile(sit.ClaimableFrontierTiles, sit.HqTile);
                remTreasury -= TileClaimCostMinor;
                int expBoost = sit.Personality == PolityPersonality.Expansionist ? 60 : 0;
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 540 + expBoost,
                    Kind = AiActionKind.ClaimFrontierTile,
                    TargetTile = chosen,
                    HasTargetTile = true,
                    TreasuryCostMinor = TileClaimCostMinor,
                    Reason = "peace_claim_frontier"
                });
            }

            // 2. Bilateral pacts & trade convoys with neutral/friendly Player AND other AIs
            int tradeBoost = sit.Personality == PolityPersonality.Mercantile ? 70 : 0;
            for (int i = 0; i < sit.RivalBorders.Count; i++)
            {
                RivalBorderVector rival = sit.RivalBorders[i];
                if (rival.IsHostilePosture)
                {
                    continue;
                }

                if (!rival.HasTradePact && rival.Standing >= -100 && remTreasury >= PlannerConstants.TradePactCostMinor)
                {
                    remTreasury -= PlannerConstants.TradePactCostMinor;
                    orders.Add(new AiActionOrder
                    {
                        PolityId = sit.PolityId,
                        Tick = sit.Tick,
                        Priority = 520 + tradeBoost,
                        Kind = AiActionKind.EvaluateBilateralPact,
                        CounterpartyPolityId = rival.RivalPolityId,
                        ProposedTreaty = TreatyType.Trade,
                        TreasuryCostMinor = PlannerConstants.TradePactCostMinor,
                        Reason = "peace_propose_trade_pact"
                    });
                }
                else if (!rival.HasNonAggressionPact && rival.Standing >= -150)
                {
                    orders.Add(new AiActionOrder
                    {
                        PolityId = sit.PolityId,
                        Tick = sit.Tick,
                        Priority = 500 + tradeBoost,
                        Kind = AiActionKind.EvaluateBilateralPact,
                        CounterpartyPolityId = rival.RivalPolityId,
                        ProposedTreaty = TreatyType.NonAggression,
                        Reason = "peace_propose_nap"
                    });
                }

                if ((rival.HasTradePact || rival.Standing >= 0) && remTreasury >= PlannerConstants.ConvoyCostMinor)
                {
                    remTreasury -= PlannerConstants.ConvoyCostMinor;
                    orders.Add(new AiActionOrder
                    {
                        PolityId = sit.PolityId,
                        Tick = sit.Tick,
                        Priority = 510 + tradeBoost,
                        Kind = AiActionKind.DispatchTradeConvoy,
                        CounterpartyPolityId = rival.RivalPolityId,
                        TargetTile = rival.RivalFrontierTile,
                        HasTargetTile = true,
                        TreasuryCostMinor = PlannerConstants.ConvoyCostMinor,
                        Reason = "peace_trade_convoy"
                    });
                }
            }

            // 3. Peaceful defensive border garrison (never crosses border, never attacks)
            if (primaryBorder != null && sit.TotalCombatUnitCount() > 0)
            {
                ComputeThreatBearing(primaryBorder.ClosestOwnedTile, primaryBorder.RivalFrontierTile,
                    out int heading, out int deg);
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 480,
                    Kind = AiActionKind.GarrisonBorder,
                    CounterpartyPolityId = primaryBorder.RivalPolityId,
                    TargetTile = primaryBorder.ClosestOwnedTile,
                    HasTargetTile = true,
                    FacingHeadingIndex = heading,
                    FacingDegrees = deg,
                    Reason = "peace_defensive_garrison"
                });
            }
        }

        private void PlanWartimeOperations(
            AiPolitySituation sit,
            RivalBorderVector warRival,
            long remFuel,
            long remMunitions,
            List<AiActionOrder> orders)
        {
            uint enemyId = warRival != null
                ? warRival.RivalPolityId
                : (sit.ThreatContacts.Count > 0 ? sit.ThreatContacts[0].HostilePolityId : 0u);

            // 1. Ceasefire proposal if war exhaustion or supply collapse hits threshold
            bool supplyCollapsed = sit.SupplyLevelBp <= PlannerConstants.SupplyCollapseBp;
            bool exhausted = sit.WarExhaustionBp >= CeasefireWarExhaustionBp;
            if (supplyCollapsed || exhausted)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 980,
                    Kind = AiActionKind.ProposeCeasefire,
                    CounterpartyPolityId = enemyId,
                    ProposedTreaty = TreatyType.Peace,
                    Reason = supplyCollapsed ? "supply_collapse_ceasefire" : "war_exhaustion_ceasefire"
                });
            }

            // 2. Pull back & defend HQ if directly threatened or decisively outnumbered
            bool hqThreatened = false;
            for (int i = 0; i < sit.ThreatContacts.Count; i++)
            {
                if (sit.ThreatContacts[i].ThreatensHq)
                {
                    hqThreatened = true;
                    break;
                }
            }

            bool outnumbered = sit.HostileCombatStrengthBp > 0
                && (long)sit.FriendlyCombatStrengthBp * CivisConstants.BasisPointsMax
                    < (long)sit.HostileCombatStrengthBp * OutnumberedFallbackRatioBp;

            if (hqThreatened || outnumbered)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 960,
                    Kind = AiActionKind.DefendHqFallback,
                    CounterpartyPolityId = enemyId,
                    TargetTile = sit.HqTile,
                    HasTargetTile = true,
                    Reason = hqThreatened ? "hq_under_direct_threat" : "outnumbered_hq_defense"
                });
                return;
            }

            // 3. Rally battalions at Frontier FOB / border staging tile
            TileCoord rallyTile = SelectDefenseTile(sit, warRival);
            TileCoord objectiveTile = SelectAdvanceObjectiveTile(sit, warRival);
            ComputeThreatBearing(rallyTile, objectiveTile, out int heading, out int degrees);

            if (sit.TotalCombatUnitCount() > 0)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 870,
                    Kind = AiActionKind.RallyAtFrontierFob,
                    CounterpartyPolityId = enemyId,
                    TargetTile = rallyTile,
                    HasTargetTile = true,
                    FacingHeadingIndex = heading,
                    FacingDegrees = degrees,
                    Reason = "war_rally_frontier_fob"
                });
            }

            // 4. Advance along road corridor toward contested tiles/depots (only when supplied)
            bool hasGroundAssaultUnits = sit.GetUnitCount(CombinedArmsUnitRole.MBT) > 0
                || sit.GetUnitCount(CombinedArmsUnitRole.IFV) > 0;
            if (!supplyCollapsed && hasGroundAssaultUnits)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 850,
                    Kind = AiActionKind.AdvanceAlongCorridor,
                    CounterpartyPolityId = enemyId,
                    TargetTile = objectiveTile,
                    HasTargetTile = true,
                    FacingHeadingIndex = heading,
                    FacingDegrees = degrees,
                    Reason = "war_advance_corridor"
                });
            }

            // 5. Recon UAV sortie when fuel + munitions above reserve
            if (sit.GetUnitCount(CombinedArmsUnitRole.ReconUav) > 0
                && remFuel > SortieFuelReserve
                && remMunitions > ReconMunitionsReserve)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 840,
                    Kind = AiActionKind.LaunchReconSortie,
                    UnitRole = CombinedArmsUnitRole.ReconUav,
                    CounterpartyPolityId = enemyId,
                    TargetTile = objectiveTile,
                    HasTargetTile = true,
                    Reason = "war_recon_uav_sortie"
                });
            }

            // 6. Strike UAV sortie when fuel + munitions above strike reserve
            if (sit.GetUnitCount(CombinedArmsUnitRole.StrikeUav) > 0
                && remFuel > SortieFuelReserve
                && remMunitions > StrikeMunitionsReserve)
            {
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 835,
                    Kind = AiActionKind.LaunchStrikeSortie,
                    UnitRole = CombinedArmsUnitRole.StrikeUav,
                    CounterpartyPolityId = enemyId,
                    TargetTile = objectiveTile,
                    HasTargetTile = true,
                    Reason = "war_strike_uav_sortie"
                });
            }

            // 7. Artillery support when munitions above artillery reserve
            if (sit.GetUnitCount(CombinedArmsUnitRole.Artillery) > 0
                && remMunitions > ArtilleryMunitionsReserve)
            {
                TileCoord fireTarget = sit.ThreatContacts.Count > 0 ? sit.ThreatContacts[0].Tile : objectiveTile;
                orders.Add(new AiActionOrder
                {
                    PolityId = sit.PolityId,
                    Tick = sit.Tick,
                    Priority = 830,
                    Kind = AiActionKind.FireArtillerySupport,
                    UnitRole = CombinedArmsUnitRole.Artillery,
                    CounterpartyPolityId = enemyId,
                    TargetTile = fireTarget,
                    HasTargetTile = true,
                    Reason = "war_artillery_fire_support"
                });
            }
        }

        private static bool TryQueueStructure(
            AiPolitySituation sit,
            AiStructureRole role,
            int priority,
            TileCoord targetTile,
            int headingIndex,
            int degrees,
            string reason,
            ref long remTreasury,
            ref long remSteel,
            ref long remFuel,
            List<AiActionOrder> orders)
        {
            StructureBuildSpec spec = GetStructureSpec(role);
            if (sit.TechTier < spec.MinTechTier)
            {
                return false;
            }

            if (spec.RequiresCoastal && !sit.HasCoastalAccess)
            {
                return false;
            }

            if (remTreasury < spec.TreasuryCostMinor
                || remSteel < spec.SteelPartsCost
                || remFuel < spec.FuelCost)
            {
                return false;
            }

            remTreasury -= spec.TreasuryCostMinor;
            remSteel -= spec.SteelPartsCost;
            remFuel -= spec.FuelCost;

            orders.Add(new AiActionOrder
            {
                PolityId = sit.PolityId,
                Tick = sit.Tick,
                Priority = priority,
                Kind = AiActionKind.BuildStructure,
                StructureRole = role,
                TargetTile = targetTile,
                HasTargetTile = true,
                FacingHeadingIndex = headingIndex,
                FacingDegrees = degrees,
                TreasuryCostMinor = spec.TreasuryCostMinor,
                SteelPartsCost = spec.SteelPartsCost,
                FuelCost = spec.FuelCost,
                Reason = reason
            });
            return true;
        }

        private static bool TryQueueTechUpgrade(
            AiPolitySituation sit,
            int targetTier,
            int priority,
            string reason,
            ref long remTreasury,
            ref long remSteel,
            List<AiActionOrder> orders)
        {
            long treasuryCost = GetTechUpgradeTreasuryCost(targetTier);
            long steelCost = GetTechUpgradeSteelCost(targetTier);
            if (remTreasury < treasuryCost || remSteel < steelCost)
            {
                return false;
            }

            remTreasury -= treasuryCost;
            remSteel -= steelCost;
            orders.Add(new AiActionOrder
            {
                PolityId = sit.PolityId,
                Tick = sit.Tick,
                Priority = priority,
                Kind = AiActionKind.UpgradeTechTier,
                TargetTechTier = targetTier,
                TargetTile = sit.HqTile,
                HasTargetTile = true,
                TreasuryCostMinor = treasuryCost,
                SteelPartsCost = steelCost,
                Reason = reason
            });
            return true;
        }

        private static void ValidateSituationInputs(AiPolitySituation sit)
        {
            if (sit.TechTier < MinTechTier || sit.TechTier > MaxTechTier)
            {
                throw new ArgumentOutOfRangeException(nameof(sit),
                    "TechTier must be in 1..4 (got " + sit.TechTier + ").");
            }

            if (sit.Tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(sit), "Tick must be non-negative.");
            }

            if (sit.TreasuryMinor < 0L || sit.FuelStock < 0L
                || sit.SteelPartsStock < 0L || sit.MunitionsStock < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(sit),
                    "Treasury and FIFO resource stocks must be non-negative.");
            }
        }

        private static AiPolitySituation CreateBudgetView(
            AiPolitySituation source,
            long remTreasury,
            long remSteel,
            long remFuel,
            long remMunitions)
        {
            var view = new AiPolitySituation
            {
                PolityId = source.PolityId,
                Tick = source.Tick,
                Personality = source.Personality,
                TechTier = source.TechTier,
                IsPlayerPolity = source.IsPlayerPolity,
                TreasuryMinor = remTreasury,
                SteelPartsStock = remSteel,
                FuelStock = remFuel,
                MunitionsStock = remMunitions,
                HasCoastalAccess = source.HasCoastalAccess,
                CoastalTile = source.CoastalTile,
                HqTile = source.HqTile
            };

            foreach (var kv in source.StructureCounts)
            {
                view.StructureCounts[kv.Key] = kv.Value;
            }

            return view;
        }

        private static RivalBorderVector SelectHighestFrictionRival(List<RivalBorderVector> rivals)
        {
            RivalBorderVector best = null;
            for (int i = 0; i < rivals.Count; i++)
            {
                RivalBorderVector cand = rivals[i];
                if (best == null || CompareRivalFriction(cand, best) < 0)
                {
                    best = cand;
                }
            }

            return best;
        }

        private static RivalBorderVector SelectMostUrgentHostileRival(List<RivalBorderVector> rivals)
        {
            RivalBorderVector best = null;
            for (int i = 0; i < rivals.Count; i++)
            {
                RivalBorderVector cand = rivals[i];
                if (!cand.IsHostilePosture)
                {
                    continue;
                }

                if (best == null || CompareRivalFriction(cand, best) < 0)
                {
                    best = cand;
                }
            }

            return best;
        }

        private static int CompareRivalFriction(RivalBorderVector a, RivalBorderVector b)
        {
            int cmp = b.FrictionMilli.CompareTo(a.FrictionMilli);
            if (cmp != 0) return cmp;

            cmp = ((int)b.Posture).CompareTo((int)a.Posture);
            if (cmp != 0) return cmp;

            cmp = a.DistanceTiles.CompareTo(b.DistanceTiles);
            if (cmp != 0) return cmp;

            return a.RivalPolityId.CompareTo(b.RivalPolityId);
        }

        private static bool HasActiveHostileContact(List<ActiveThreatContact> contacts)
        {
            for (int i = 0; i < contacts.Count; i++)
            {
                if (contacts[i].EstimatedStrengthBp > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static TileCoord SelectDefenseTile(AiPolitySituation sit, RivalBorderVector rival)
        {
            if (rival == null)
            {
                return sit.HqTile;
            }

            if (sit.OwnedTiles.Count == 0)
            {
                return rival.ClosestOwnedTile;
            }

            TileCoord best = sit.OwnedTiles[0];
            int bestDist = TileGrid.ChebyshevDistance(best, rival.RivalFrontierTile);
            for (int i = 1; i < sit.OwnedTiles.Count; i++)
            {
                TileCoord cand = sit.OwnedTiles[i];
                int d = TileGrid.ChebyshevDistance(cand, rival.RivalFrontierTile);
                if (d < bestDist || (d == bestDist && cand.CompareTo(best) < 0))
                {
                    best = cand;
                    bestDist = d;
                }
            }

            return best;
        }

        private static TileCoord SelectAdvanceObjectiveTile(AiPolitySituation sit, RivalBorderVector warRival)
        {
            if (sit.RoadCorridorTiles.Count > 0)
            {
                if (warRival == null)
                {
                    return sit.RoadCorridorTiles[sit.RoadCorridorTiles.Count - 1];
                }

                TileCoord best = sit.RoadCorridorTiles[0];
                int bestDist = TileGrid.ChebyshevDistance(best, warRival.RivalFrontierTile);
                for (int i = 1; i < sit.RoadCorridorTiles.Count; i++)
                {
                    TileCoord cand = sit.RoadCorridorTiles[i];
                    int d = TileGrid.ChebyshevDistance(cand, warRival.RivalFrontierTile);
                    if (d < bestDist || (d == bestDist && cand.CompareTo(best) < 0))
                    {
                        best = cand;
                        bestDist = d;
                    }
                }

                return best;
            }

            if (warRival != null)
            {
                return warRival.RivalFrontierTile;
            }

            if (sit.ThreatContacts.Count > 0)
            {
                return sit.ThreatContacts[0].Tile;
            }

            return sit.HqTile;
        }

        private static TileCoord SelectBestClaimTile(List<TileCoord> claimable, TileCoord hqTile)
        {
            TileCoord best = claimable[0];
            int bestDist = TileGrid.ChebyshevDistance(best, hqTile);
            for (int i = 1; i < claimable.Count; i++)
            {
                TileCoord cand = claimable[i];
                int d = TileGrid.ChebyshevDistance(cand, hqTile);
                if (d < bestDist || (d == bestDist && cand.CompareTo(best) < 0))
                {
                    best = cand;
                    bestDist = d;
                }
            }

            return best;
        }

        private static int CompareOrdersDeterministically(AiActionOrder a, AiActionOrder b)
        {
            int cmp = b.Priority.CompareTo(a.Priority);
            if (cmp != 0) return cmp;

            cmp = ((int)a.Kind).CompareTo((int)b.Kind);
            if (cmp != 0) return cmp;

            int aRole = a.StructureRole.HasValue ? (int)a.StructureRole.Value : -1;
            int bRole = b.StructureRole.HasValue ? (int)b.StructureRole.Value : -1;
            cmp = aRole.CompareTo(bRole);
            if (cmp != 0) return cmp;

            int aUnit = a.UnitRole.HasValue ? (int)a.UnitRole.Value : -1;
            int bUnit = b.UnitRole.HasValue ? (int)b.UnitRole.Value : -1;
            cmp = aUnit.CompareTo(bUnit);
            if (cmp != 0) return cmp;

            cmp = a.CounterpartyPolityId.CompareTo(b.CounterpartyPolityId);
            if (cmp != 0) return cmp;

            return a.TargetTile.CompareTo(b.TargetTile);
        }

        private static string ResolveMunitionsResourceId(UnitProductionSpec spec)
        {
            if (spec.Domain == Domain.Air)
            {
                return "air_munitions";
            }

            if (spec.CoreUnitClass == UnitClass.Artillery || spec.Role == CombinedArmsUnitRole.MBT)
            {
                return "heavy_ordnance";
            }

            return "small_arms_ammo";
        }

        private static uint AllocateNextUnitId(CivisWorldState world)
        {
            uint candidate = world.NextUnitId;
            while (world.Units.ContainsKey(candidate))
            {
                candidate++;
            }

            return candidate;
        }

        private static AiStructureRole MapCoreSiteTypeToStructureRole(SiteType type)
        {
            switch (type)
            {
                case SiteType.MainHQ: return AiStructureRole.CommandHq;
                case SiteType.SupplyDepot: return AiStructureRole.SupplyDepot;
                case SiteType.AuxBase: return AiStructureRole.Barracks;
                case SiteType.FOB: return AiStructureRole.FrontierFob;
                case SiteType.Fort: return AiStructureRole.SamBattery;
                case SiteType.Airfield: return AiStructureRole.Airfield;
                case SiteType.Port:
                case SiteType.NavalBase: return AiStructureRole.NavalPier;
                default: return AiStructureRole.FrontierFob;
            }
        }

        private static CombinedArmsUnitRole MapCoreUnitClassToRole(UnitClass unitClass)
        {
            switch (unitClass)
            {
                case UnitClass.Armor: return CombinedArmsUnitRole.MBT;
                case UnitClass.Artillery: return CombinedArmsUnitRole.Artillery;
                case UnitClass.Recon: return CombinedArmsUnitRole.ReconUav;
                case UnitClass.CAS:
                case UnitClass.Bomber:
                case UnitClass.SEAD:
                case UnitClass.Fighter: return CombinedArmsUnitRole.StrikeUav;
                case UnitClass.PatrolCraft:
                case UnitClass.Frigate:
                case UnitClass.Carrier:
                case UnitClass.LandingCraft: return CombinedArmsUnitRole.PatrolBoat;
                default: return CombinedArmsUnitRole.IFV;
            }
        }

        private static void FindClosestTilePair(
            SortedSet<TileCoord> owned,
            SortedSet<TileCoord> rival,
            TileCoord fallbackOwned,
            out TileCoord bestOwned,
            out TileCoord bestRival,
            out int bestDist)
        {
            bestOwned = fallbackOwned;
            bestRival = fallbackOwned;
            bestDist = int.MaxValue;

            if (owned.Count == 0 || rival.Count == 0)
            {
                bestDist = 0;
                return;
            }

            foreach (TileCoord o in owned)
            {
                foreach (TileCoord r in rival)
                {
                    int d = TileGrid.ChebyshevDistance(o, r);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestOwned = o;
                        bestRival = r;
                    }
                }
            }
        }

        private static bool HasActiveTreaty(DiplomaticRelationState rel, TreatyType type)
        {
            for (int i = 0; i < rel.Treaties.Count; i++)
            {
                if (rel.Treaties[i].Status == TreatyStatus.Active && rel.Treaties[i].Type == type)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
