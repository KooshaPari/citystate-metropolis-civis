using System;
using System.Collections.Generic;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.BorderAndIads
{
    public enum DelegationHat : byte
    {
        Mayor = 0,
        President = 1,
        General = 2
    }

    public enum DifficultyTier : byte
    {
        Standard = 0,
        Tactical = 1,
        GrandCommander = 2
    }

    public enum MayorDirectiveKind : byte
    {
        RepairPostWarLots = 0,
        GrowCivilianDistrict = 1,
        BuildSupplyDepot = 2,
        BuildPowerIndustrialYard = 3,
        BuildFuelTankFarm = 4,
        BuildMunitionsFactory = 5,
        BuildFieldHospital = 6,
        BuildCivilDefenseBunker = 7
    }

    public enum PresidentDirectiveKind : byte
    {
        SetCheckpointGateMode = 0,
        AdjustTollRate = 1,
        ProposeTradePact = 2,
        ProposeNonAggressionPact = 3,
        ProposeGuestWorkerPact = 4,
        EnactEmbargo = 5,
        LiftEmbargo = 6
    }

    public enum GeneralDirectiveKind : byte
    {
        BuildLayeredIads = 0,
        BuildOffenseFireSupport = 1,
        BuildFortificationPerimeter = 2,
        BuildAirNavalAsset = 3,
        AllocateTaskForce = 4
    }

    public enum TaskForcePosture : byte
    {
        PerimeterGuard = 0,
        LayeredAirDefense = 1,
        CounterBatteryFire = 2,
        CombinedArmsAssault = 3,
        CoastalInterdiction = 4
    }

    public sealed class DelegationProfile
    {
        public bool DelegateMayor { get; set; }
        public bool DelegatePresident { get; set; }
        public bool DelegateGeneral { get; set; }
        public DifficultyTier Difficulty { get; set; } = DifficultyTier.Standard;

        public bool IsHatDelegated(DelegationHat hat)
        {
            switch (hat)
            {
                case DelegationHat.Mayor:
                    return DelegateMayor;
                case DelegationHat.President:
                    return DelegatePresident;
                case DelegationHat.General:
                    return DelegateGeneral;
                default:
                    return false;
            }
        }

        public static DelegationProfile PlayerManual()
        {
            return new DelegationProfile
            {
                DelegateMayor = false,
                DelegatePresident = false,
                DelegateGeneral = false,
                Difficulty = DifficultyTier.Standard
            };
        }

        public static DelegationProfile FullAi(DifficultyTier difficulty = DifficultyTier.Tactical)
        {
            return new DelegationProfile
            {
                DelegateMayor = true,
                DelegatePresident = true,
                DelegateGeneral = true,
                Difficulty = difficulty
            };
        }

        public static DelegationProfile Selective(
            bool delegateMayor,
            bool delegatePresident,
            bool delegateGeneral,
            DifficultyTier difficulty = DifficultyTier.Tactical)
        {
            return new DelegationProfile
            {
                DelegateMayor = delegateMayor,
                DelegatePresident = delegatePresident,
                DelegateGeneral = delegateGeneral,
                Difficulty = difficulty
            };
        }
    }

    public sealed class DelegatedRivalSnapshot
    {
        public uint RivalPolityId { get; set; }
        public DiplomaticState DiplomaticState { get; set; } = DiplomaticState.Cooperative;
        public int FrictionMilli { get; set; }
        public int Standing { get; set; }
        public bool HasTradePact { get; set; }
        public bool HasNonAggressionPact { get; set; }
        public bool HasGuestWorkerPact { get; set; }
        public bool IsEmbargoed { get; set; }
        public int HostileAirThreatBp { get; set; }
        public int HostileDroneThreatBp { get; set; }
        public int HostileArmorThreatBp { get; set; }
        public int HostileNavalThreatBp { get; set; }
    }

    public sealed class DelegatedPolitySnapshot
    {
        public uint PolityId { get; set; }
        public bool IsPlayerPolity { get; set; }
        public long Tick { get; set; }
        public int TechTier { get; set; } = 1;
        public long TreasuryMinor { get; set; }
        public long FoodStock { get; set; }
        public long FuelStock { get; set; }
        public long SteelPartsStock { get; set; }
        public long MunitionsStock { get; set; }
        public long PowerReserveStock { get; set; }
        public int Population { get; set; }
        public int CivilianDistrictCount { get; set; }
        public int DamagedLotCount { get; set; }
        public long PostWarRepairCostPerLotMinor { get; set; } = 15000L;
        public int AvailableManpower { get; set; }
        public bool HasCoastalAccess { get; set; }
        public TileCoord HqTile { get; set; }
        public TileCoord? CoastalTile { get; set; }

        public Dictionary<string, int> StructureCounts { get; } = new Dictionary<string, int>(StringComparer.Ordinal);
        public List<BorderCheckpoint> Checkpoints { get; } = new List<BorderCheckpoint>();
        public List<DelegatedRivalSnapshot> Rivals { get; } = new List<DelegatedRivalSnapshot>();

        public int GetCount(string structureId)
        {
            if (string.IsNullOrWhiteSpace(structureId))
            {
                return 0;
            }

            return StructureCounts.TryGetValue(structureId, out int count) ? Math.Max(0, count) : 0;
        }
    }

    public sealed class MayorDirective
    {
        public MayorDirectiveKind Kind { get; set; }
        public string StructureId { get; set; } = string.Empty;
        public int LotCount { get; set; }
        public long EstimatedCostMinor { get; set; }
        public long SteelPartsCost { get; set; }
        public string Rationale { get; set; } = string.Empty;
    }

    public sealed class PresidentDirective
    {
        public PresidentDirectiveKind Kind { get; set; }
        public string CheckpointId { get; set; } = string.Empty;
        public uint TargetPolityId { get; set; }
        public BorderGateMode TargetGateMode { get; set; }
        public long ProposedTollRateMinor { get; set; }
        public string Rationale { get; set; } = string.Empty;
    }

    public sealed class GeneralDirective
    {
        public GeneralDirectiveKind Kind { get; set; }
        public string StructureId { get; set; } = string.Empty;
        public TaskForcePosture TaskForcePosture { get; set; }
        public int TaskForceUnitsAssigned { get; set; }
        public uint TargetPolityId { get; set; }
        public long EstimatedCostMinor { get; set; }
        public long SteelPartsCost { get; set; }
        public long MunitionsCost { get; set; }
        public string Rationale { get; set; } = string.Empty;
    }

    public sealed class DelegatedCoordinationPlan
    {
        public uint PolityId { get; set; }
        public bool IsPlayerPolity { get; set; }
        public DifficultyTier Difficulty { get; set; }
        public IReadOnlyList<DelegationHat> ExecutedHats { get; set; } = Array.Empty<DelegationHat>();
        public IReadOnlyList<MayorDirective> MayorDirectives { get; set; } = Array.Empty<MayorDirective>();
        public IReadOnlyList<PresidentDirective> PresidentDirectives { get; set; } = Array.Empty<PresidentDirective>();
        public IReadOnlyList<GeneralDirective> GeneralDirectives { get; set; } = Array.Empty<GeneralDirective>();
        public long RemainingTreasuryMinor { get; set; }
        public long ReservedTreasuryMinor { get; set; }
        public long ReservedSteelParts { get; set; }
        public long ReservedMunitions { get; set; }
        public bool ZeroCheatBudgetVerified { get; set; }
    }

    /// <summary>
    /// Coordinates MayorBot, PresidentBot, and GeneralBot using strictly integer/basis-point
    /// state and real treasury/material budgets from the 29-structure catalog.
    /// Serves both selective Player hat delegation and full 3-hat AI polities identically
    /// with zero resource or unit cheating.
    /// </summary>
    public sealed class DelegatoryBotCoordinator
    {
        public const long CivilianDistrictCostMinor = 120000L;
        public const long CivilianDistrictSteelCost = 10L;

        private sealed class MutableBudget
        {
            public long TreasuryMinor;
            public long SteelParts;
            public long Fuel;
            public long Munitions;
            public long PowerReserve;
            public long ReservedTreasuryMinor;
            public long ReservedSteelParts;
            public long ReservedMunitions;
            public readonly Dictionary<string, int> PlannedCounts;

            public MutableBudget(DelegatedPolitySnapshot snap)
            {
                TreasuryMinor = Math.Max(0L, snap.TreasuryMinor);
                SteelParts = Math.Max(0L, snap.SteelPartsStock);
                Fuel = Math.Max(0L, snap.FuelStock);
                Munitions = Math.Max(0L, snap.MunitionsStock);
                PowerReserve = Math.Max(0L, snap.PowerReserveStock);
                PlannedCounts = new Dictionary<string, int>(snap.StructureCounts, StringComparer.Ordinal);
            }

            public int CountOf(string structureId)
            {
                return PlannedCounts.TryGetValue(structureId, out int c) ? Math.Max(0, c) : 0;
            }

            public void IncrementPlanned(string structureId)
            {
                PlannedCounts[structureId] = CountOf(structureId) + 1;
            }
        }

        private readonly FullStructureCatalog _catalog;

        public DelegatoryBotCoordinator(FullStructureCatalog catalog)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public static long ComputeStructureSteelCost(CatalogStructureDefinition def)
        {
            if (def == null)
            {
                throw new ArgumentNullException(nameof(def));
            }

            int tileArea = def.FootprintWidthTiles * def.FootprintDepthTiles;
            return Math.Max(4L, tileArea / 2);
        }

        public DelegatedCoordinationPlan Evaluate(DelegatedPolitySnapshot snapshot, DelegationProfile profile)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            var executedHats = new List<DelegationHat>(3);
            var mayorList = new List<MayorDirective>();
            var presidentList = new List<PresidentDirective>();
            var generalList = new List<GeneralDirective>();

            var budget = new MutableBudget(snapshot);

            bool anyWar = HasActiveConflict(snapshot);
            bool anyEscalation = HasHighTensionOrSkirmish(snapshot);

            if (profile.DelegatePresident)
            {
                executedHats.Add(DelegationHat.President);
                RunPresidentBot(snapshot, profile.Difficulty, anyWar, anyEscalation, presidentList);
            }

            if (profile.DelegateMayor)
            {
                executedHats.Add(DelegationHat.Mayor);
                RunMayorBot(snapshot, profile.Difficulty, anyWar, anyEscalation, budget, mayorList);
            }

            if (profile.DelegateGeneral)
            {
                executedHats.Add(DelegationHat.General);
                RunGeneralBot(snapshot, profile.Difficulty, anyWar, anyEscalation, budget, generalList);
            }

            bool zeroCheatOk = budget.ReservedTreasuryMinor <= Math.Max(0L, snapshot.TreasuryMinor)
                && budget.ReservedSteelParts <= Math.Max(0L, snapshot.SteelPartsStock)
                && budget.ReservedMunitions <= Math.Max(0L, snapshot.MunitionsStock)
                && budget.TreasuryMinor >= 0L;

            return new DelegatedCoordinationPlan
            {
                PolityId = snapshot.PolityId,
                IsPlayerPolity = snapshot.IsPlayerPolity,
                Difficulty = profile.Difficulty,
                ExecutedHats = executedHats,
                MayorDirectives = mayorList,
                PresidentDirectives = presidentList,
                GeneralDirectives = generalList,
                RemainingTreasuryMinor = budget.TreasuryMinor,
                ReservedTreasuryMinor = budget.ReservedTreasuryMinor,
                ReservedSteelParts = budget.ReservedSteelParts,
                ReservedMunitions = budget.ReservedMunitions,
                ZeroCheatBudgetVerified = zeroCheatOk
            };
        }

        private void RunMayorBot(
            DelegatedPolitySnapshot snap,
            DifficultyTier difficulty,
            bool anyWar,
            bool anyEscalation,
            MutableBudget budget,
            List<MayorDirective> output)
        {
            int maxDirectives = difficulty == DifficultyTier.GrandCommander
                ? 4
                : (difficulty == DifficultyTier.Tactical ? 2 : 1);

            if (snap.DamagedLotCount > 0 && snap.PostWarRepairCostPerLotMinor > 0L)
            {
                int affordableRepairs = (int)Math.Min(
                    snap.DamagedLotCount,
                    budget.TreasuryMinor / snap.PostWarRepairCostPerLotMinor);
                int repairSteelEach = 2;
                affordableRepairs = (int)Math.Min(affordableRepairs, budget.SteelParts / repairSteelEach);
                if (affordableRepairs > 0)
                {
                    long repairCost = checked((long)affordableRepairs * snap.PostWarRepairCostPerLotMinor);
                    long steelCost = checked((long)affordableRepairs * repairSteelEach);
                    ReserveFunds(budget, repairCost, steelCost, 0L);
                    output.Add(new MayorDirective
                    {
                        Kind = MayorDirectiveKind.RepairPostWarLots,
                        StructureId = string.Empty,
                        LotCount = affordableRepairs,
                        EstimatedCostMinor = repairCost,
                        SteelPartsCost = steelCost,
                        Rationale = "Post-war municipal and logistics lot repair."
                    });
                }
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (budget.CountOf("supply_depot_logistics") == 0)
            {
                TryQueueMayorStructure(snap, budget, output, "supply_depot_logistics",
                    MayorDirectiveKind.BuildSupplyDepot, "Establish core supply depot for convoy distribution.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (snap.TechTier >= 2 && (budget.CountOf("power_industrial_yard") == 0 || budget.PowerReserve < 20))
            {
                TryQueueMayorStructure(snap, budget, output, "power_industrial_yard",
                    MayorDirectiveKind.BuildPowerIndustrialYard, "Secure hardened backup power and steel output.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (snap.TechTier >= 2 && (budget.CountOf("fuel_tank_farm") == 0 || budget.Fuel < 20))
            {
                TryQueueMayorStructure(snap, budget, output, "fuel_tank_farm",
                    MayorDirectiveKind.BuildFuelTankFarm, "Expand POL fuel production for mechanized/air patrols.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (snap.TechTier >= 2 && (budget.CountOf("munitions_factory") == 0 || ((anyWar || anyEscalation) && budget.Munitions < 30)))
            {
                TryQueueMayorStructure(snap, budget, output, "munitions_factory",
                    MayorDirectiveKind.BuildMunitionsFactory, "Ensure domestic artillery/SAM munitions supply.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (snap.TechTier >= 2 && (anyWar || anyEscalation) && budget.CountOf("field_hospital") == 0)
            {
                TryQueueMayorStructure(snap, budget, output, "field_hospital",
                    MayorDirectiveKind.BuildFieldHospital, "Mitigate wartime garrison attrition and civilian unrest.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            if (snap.TechTier >= 4 && (anyWar || anyEscalation) && budget.CountOf("civil_defense_bunker") == 0)
            {
                TryQueueMayorStructure(snap, budget, output, "civil_defense_bunker",
                    MayorDirectiveKind.BuildCivilDefenseBunker, "Protect urban residential population from strategic strikes.");
            }

            if (output.Count >= maxDirectives)
            {
                return;
            }

            bool healthyPeaceGrowth = !anyWar
                && budget.TreasuryMinor >= CivilianDistrictCostMinor
                && budget.SteelParts >= CivilianDistrictSteelCost
                && snap.FoodStock >= 20;
            if (healthyPeaceGrowth && snap.CivilianDistrictCount < Math.Max(2, snap.Population / 400 + 1))
            {
                ReserveFunds(budget, CivilianDistrictCostMinor, CivilianDistrictSteelCost, 0L);
                output.Add(new MayorDirective
                {
                    Kind = MayorDirectiveKind.GrowCivilianDistrict,
                    StructureId = "civilian_district",
                    LotCount = 1,
                    EstimatedCostMinor = CivilianDistrictCostMinor,
                    SteelPartsCost = CivilianDistrictSteelCost,
                    Rationale = "Grow urban tax base and housing capacity."
                });
            }
        }

        private void RunPresidentBot(
            DelegatedPolitySnapshot snap,
            DifficultyTier difficulty,
            bool anyWar,
            bool anyEscalation,
            List<PresidentDirective> output)
        {
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                DelegatedRivalSnapshot rival = snap.Rivals[i];
                if (rival.DiplomaticState == DiplomaticState.ActiveConflict)
                {
                    if (!rival.IsEmbargoed)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.EnactEmbargo,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "Active conflict requires immediate trade embargo."
                        });
                    }
                }
                else if (rival.DiplomaticState == DiplomaticState.Escalating || rival.FrictionMilli >= 600)
                {
                    if (!rival.IsEmbargoed && difficulty >= DifficultyTier.Tactical)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.EnactEmbargo,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "High border friction warrants preventive sanctions."
                        });
                    }
                }
                else if (rival.DiplomaticState == DiplomaticState.Cooperative && rival.Standing >= 150)
                {
                    if (rival.IsEmbargoed)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.LiftEmbargo,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "Normalized relations allow lifting border embargo."
                        });
                    }

                    if (!rival.HasTradePact)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.ProposeTradePact,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "Mutual cooperative standing supports cross-border trade pact."
                        });
                    }

                    if (!rival.HasNonAggressionPact && difficulty >= DifficultyTier.Tactical)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.ProposeNonAggressionPact,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "Lock in frontier stability with non-aggression pact."
                        });
                    }

                    if (!rival.HasGuestWorkerPact && difficulty >= DifficultyTier.Tactical && snap.AvailableManpower < 120)
                    {
                        output.Add(new PresidentDirective
                        {
                            Kind = PresidentDirectiveKind.ProposeGuestWorkerPact,
                            TargetPolityId = rival.RivalPolityId,
                            Rationale = "Import cross-border labor via guest-worker treaty."
                        });
                    }
                }
            }

            BorderGateMode desiredGate;
            long desiredToll;
            if (anyWar)
            {
                desiredGate = BorderGateMode.WartimeLockdown;
                desiredToll = 500L;
            }
            else if (anyEscalation)
            {
                desiredGate = difficulty >= DifficultyTier.Tactical
                    ? BorderGateMode.EmbargoBlocked
                    : BorderGateMode.CustomsInspection;
                desiredToll = 400L;
            }
            else if (HasCooperativeTradePartner(snap))
            {
                desiredGate = BorderGateMode.OpenToll;
                desiredToll = 150L;
            }
            else
            {
                desiredGate = BorderGateMode.CustomsInspection;
                desiredToll = 250L;
            }

            for (int c = 0; c < snap.Checkpoints.Count; c++)
            {
                BorderCheckpoint cp = snap.Checkpoints[c];
                if (cp.GateMode != desiredGate)
                {
                    output.Add(new PresidentDirective
                    {
                        Kind = PresidentDirectiveKind.SetCheckpointGateMode,
                        CheckpointId = cp.CheckpointId,
                        TargetGateMode = desiredGate,
                        Rationale = "Align border gate posture with diplomatic threat state."
                    });
                }

                if (cp.TollRateMinorPerVehicle != desiredToll)
                {
                    output.Add(new PresidentDirective
                    {
                        Kind = PresidentDirectiveKind.AdjustTollRate,
                        CheckpointId = cp.CheckpointId,
                        ProposedTollRateMinor = desiredToll,
                        Rationale = "Tune cross-border toll rate for revenue vs trade flow."
                    });
                }
            }
        }

        private void RunGeneralBot(
            DelegatedPolitySnapshot snap,
            DifficultyTier difficulty,
            bool anyWar,
            bool anyEscalation,
            MutableBudget budget,
            List<GeneralDirective> output)
        {
            int maxBuildDirectives = difficulty == DifficultyTier.GrandCommander
                ? 5
                : (difficulty == DifficultyTier.Tactical ? 3 : 1);
            int buildsQueued = 0;

            int maxAirThreat = MaxThreatBp(snap, r => r.HostileAirThreatBp);
            int maxDroneThreat = MaxThreatBp(snap, r => r.HostileDroneThreatBp);
            int maxArmorThreat = MaxThreatBp(snap, r => r.HostileArmorThreatBp);
            int maxNavalThreat = MaxThreatBp(snap, r => r.HostileNavalThreatBp);

            // 1. Ensure Command HQ + Barracks baseline.
            if (budget.CountOf("command_hq") == 0 && buildsQueued < maxBuildDirectives)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "command_hq",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Establish theater Command HQ."))
                {
                    buildsQueued++;
                }
            }

            if (budget.CountOf("barracks_garrison") == 0 && buildsQueued < maxBuildDirectives)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "barracks_garrison",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Train garrison infantry and border patrols."))
                {
                    buildsQueued++;
                }
            }

            // 2. Layered IADS & EW hierarchy (Radar B1 -> SHORAD B2 -> SAM B3 -> EW B5 -> ABM B4 -> C-UAS B6).
            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 2 && budget.CountOf("early_warning_radar") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "early_warning_radar",
                    GeneralDirectiveKind.BuildLayeredIads, "Provide 4.5 km early-warning radar data-link for SAMs."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && (budget.CountOf("shorad_spaag") == 0 || (maxDroneThreat >= 2000 && budget.CountOf("shorad_spaag") < 2)))
            {
                if (TryQueueGeneralStructure(snap, budget, output, "shorad_spaag",
                    GeneralDirectiveKind.BuildLayeredIads, "Point air/drone defense via SHORAD/SPAAG."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 2 && (maxAirThreat >= 1500 || anyWar || anyEscalation || difficulty >= DifficultyTier.Tactical)
                && budget.CountOf("medium_sam_battery") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "medium_sam_battery",
                    GeneralDirectiveKind.BuildLayeredIads, "Deploy medium-range SAM umbrella linked to radar."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 3 && (maxDroneThreat >= 2000 || maxAirThreat >= 2500 || difficulty == DifficultyTier.GrandCommander)
                && budget.CountOf("ew_jammer_tower") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "ew_jammer_tower",
                    GeneralDirectiveKind.BuildLayeredIads, "Deploy 1.4 km EW jamming bubble against enemy UAVs/radars."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 3 && (maxAirThreat >= 4000 || anyWar)
                && budget.CountOf("long_range_abm_sam") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "long_range_abm_sam",
                    GeneralDirectiveKind.BuildLayeredIads, "Deploy theater long-range SAM/ABM defense."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 4 && maxDroneThreat >= 2500
                && budget.CountOf("counter_uas_pad") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "counter_uas_pad",
                    GeneralDirectiveKind.BuildLayeredIads, "Deploy Counter-UAS pad to intercept drone swarms."))
                {
                    buildsQueued++;
                }
            }

            // 3. Perimeter fortifications & checkpoints.
            if (buildsQueued < maxBuildDirectives && (snap.Checkpoints.Count > 0 || anyEscalation || anyWar))
            {
                if (budget.CountOf("guard_tower") < Math.Max(1, snap.Checkpoints.Count))
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "guard_tower",
                        GeneralDirectiveKind.BuildFortificationPerimeter, "Anchor border checkpoint watch arc with guard tower."))
                    {
                        buildsQueued++;
                    }
                }

                if (buildsQueued < maxBuildDirectives && (maxArmorThreat >= 1500 || anyWar) && budget.CountOf("anti_tank_dragons_teeth") < 2)
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "anti_tank_dragons_teeth",
                        GeneralDirectiveKind.BuildFortificationPerimeter, "Channel hostile armor with Dragon's Teeth."))
                    {
                        buildsQueued++;
                    }
                }

                if (buildsQueued < maxBuildDirectives && (anyWar || anyEscalation) && budget.CountOf("perimeter_wall_hesco") < 2)
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "perimeter_wall_hesco",
                        GeneralDirectiveKind.BuildFortificationPerimeter, "Close off perimeter flank with Hesco barrier."))
                    {
                        buildsQueued++;
                    }
                }

                if (buildsQueued < maxBuildDirectives && (anyWar || maxArmorThreat >= 3000) && budget.CountOf("fortified_bunker_pillbox") == 0)
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "fortified_bunker_pillbox",
                        GeneralDirectiveKind.BuildFortificationPerimeter, "Harden border defense strongpoint with pillbox bunker."))
                    {
                        buildsQueued++;
                    }
                }
            }

            // 4. Offense, Fire Support, Air & Naval.
            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 2 && budget.CountOf("armored_motor_pool") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "armored_motor_pool",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Produce IFV/MBT armored columns."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 2 && (anyWar || anyEscalation || difficulty >= DifficultyTier.Tactical)
                && budget.CountOf("spg_artillery_firebase") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "spg_artillery_firebase",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Establish indirect fire support artillery firebase."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 3 && (anyWar || difficulty == DifficultyTier.GrandCommander)
                && budget.CountOf("mlrs_rocket_battery") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "mlrs_rocket_battery",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Deploy MLRS saturation battery for counter-battery fire."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 4 && (anyWar || difficulty == DifficultyTier.GrandCommander)
                && budget.CountOf("strike_uav_complex") == 0)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "strike_uav_complex",
                    GeneralDirectiveKind.BuildOffenseFireSupport, "Deploy loitering-munition strike-UAV complex."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.TechTier >= 3 && budget.CountOf("airbase_cap_strip") == 0 && difficulty >= DifficultyTier.Tactical)
            {
                if (TryQueueGeneralStructure(snap, budget, output, "airbase_cap_strip",
                    GeneralDirectiveKind.BuildAirNavalAsset, "Establish CAP fighter airbase."))
                {
                    buildsQueued++;
                }
            }

            if (buildsQueued < maxBuildDirectives && snap.HasCoastalAccess && snap.CoastalTile.HasValue)
            {
                if (snap.TechTier >= 2 && budget.CountOf("naval_dockyard_pier") == 0)
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "naval_dockyard_pier",
                        GeneralDirectiveKind.BuildAirNavalAsset, "Secure maritime access via coastal naval pier."))
                    {
                        buildsQueued++;
                    }
                }

                if (buildsQueued < maxBuildDirectives && snap.TechTier >= 3 && maxNavalThreat >= 1500 && budget.CountOf("coastal_antiship_battery") == 0)
                {
                    if (TryQueueGeneralStructure(snap, budget, output, "coastal_antiship_battery",
                        GeneralDirectiveKind.BuildAirNavalAsset, "Counter hostile naval presence with anti-ship battery."))
                    {
                        buildsQueued++;
                    }
                }
            }

            // 5. Task-Force allocations (grounded in real existing facilities, zero phantom units).
            EmitTaskForceAllocations(snap, difficulty, anyWar, budget, output);
        }

        private static void EmitTaskForceAllocations(
            DelegatedPolitySnapshot snap,
            DifficultyTier difficulty,
            bool anyWar,
            MutableBudget budget,
            List<GeneralDirective> output)
        {
            uint primaryRival = 0u;
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                if (snap.Rivals[i].DiplomaticState == DiplomaticState.ActiveConflict
                    || snap.Rivals[i].DiplomaticState == DiplomaticState.Escalating)
                {
                    primaryRival = snap.Rivals[i].RivalPolityId;
                    break;
                }
            }

            int garrisonCap = budget.CountOf("barracks_garrison") * 2 + snap.Checkpoints.Count;
            if (garrisonCap > 0)
            {
                output.Add(new GeneralDirective
                {
                    Kind = GeneralDirectiveKind.AllocateTaskForce,
                    TaskForcePosture = TaskForcePosture.PerimeterGuard,
                    TaskForceUnitsAssigned = Math.Min(garrisonCap, difficulty == DifficultyTier.GrandCommander ? 6 : 3),
                    TargetPolityId = primaryRival,
                    Rationale = "Assign garrison squads to perimeter walls, guard towers, and border checkpoints."
                });
            }

            int iadsSites = budget.CountOf("early_warning_radar")
                + budget.CountOf("shorad_spaag")
                + budget.CountOf("medium_sam_battery")
                + budget.CountOf("long_range_abm_sam");
            if (iadsSites > 0)
            {
                output.Add(new GeneralDirective
                {
                    Kind = GeneralDirectiveKind.AllocateTaskForce,
                    TaskForcePosture = TaskForcePosture.LayeredAirDefense,
                    TaskForceUnitsAssigned = iadsSites,
                    TargetPolityId = primaryRival,
                    Rationale = "Link radar and SAM/SHORAD sites into unified IADS task force."
                });
            }

            if (anyWar && (budget.CountOf("armored_motor_pool") > 0 || budget.CountOf("spg_artillery_firebase") > 0))
            {
                output.Add(new GeneralDirective
                {
                    Kind = GeneralDirectiveKind.AllocateTaskForce,
                    TaskForcePosture = budget.CountOf("spg_artillery_firebase") > 0 || budget.CountOf("mlrs_rocket_battery") > 0
                        ? TaskForcePosture.CounterBatteryFire
                        : TaskForcePosture.CombinedArmsAssault,
                    TaskForceUnitsAssigned = Math.Max(1, budget.CountOf("armored_motor_pool") + budget.CountOf("spg_artillery_firebase")),
                    TargetPolityId = primaryRival,
                    Rationale = "Commit real armored/artillery task force against active conflict front."
                });
            }

            if (snap.HasCoastalAccess && budget.CountOf("naval_dockyard_pier") > 0)
            {
                output.Add(new GeneralDirective
                {
                    Kind = GeneralDirectiveKind.AllocateTaskForce,
                    TaskForcePosture = TaskForcePosture.CoastalInterdiction,
                    TaskForceUnitsAssigned = budget.CountOf("naval_dockyard_pier"),
                    TargetPolityId = primaryRival,
                    Rationale = "Patrol coastal shipping lanes and littoral approaches."
                });
            }
        }

        private bool TryQueueMayorStructure(
            DelegatedPolitySnapshot snap,
            MutableBudget budget,
            List<MayorDirective> output,
            string structureId,
            MayorDirectiveKind kind,
            string rationale)
        {
            if (!_catalog.TryGet(structureId, out CatalogStructureDefinition def))
            {
                return false;
            }

            if (!CanAffordStructure(snap, budget, def, out long steelCost))
            {
                return false;
            }

            ReserveFunds(budget, def.BuildCostMinor, steelCost, 0L);
            budget.IncrementPlanned(def.Id);
            output.Add(new MayorDirective
            {
                Kind = kind,
                StructureId = def.Id,
                LotCount = 1,
                EstimatedCostMinor = def.BuildCostMinor,
                SteelPartsCost = steelCost,
                Rationale = rationale
            });
            return true;
        }

        private bool TryQueueGeneralStructure(
            DelegatedPolitySnapshot snap,
            MutableBudget budget,
            List<GeneralDirective> output,
            string structureId,
            GeneralDirectiveKind kind,
            string rationale)
        {
            if (!_catalog.TryGet(structureId, out CatalogStructureDefinition def))
            {
                return false;
            }

            if (!CanAffordStructure(snap, budget, def, out long steelCost))
            {
                return false;
            }

            ReserveFunds(budget, def.BuildCostMinor, steelCost, 0L);
            budget.IncrementPlanned(def.Id);
            output.Add(new GeneralDirective
            {
                Kind = kind,
                StructureId = def.Id,
                EstimatedCostMinor = def.BuildCostMinor,
                SteelPartsCost = steelCost,
                MunitionsCost = 0L,
                Rationale = rationale
            });
            return true;
        }

        private static bool CanAffordStructure(
            DelegatedPolitySnapshot snap,
            MutableBudget budget,
            CatalogStructureDefinition def,
            out long steelCost)
        {
            steelCost = ComputeStructureSteelCost(def);
            if (snap.TechTier < def.TechTier)
            {
                return false;
            }

            if (def.RequiresCoast && (!snap.HasCoastalAccess || !snap.CoastalTile.HasValue))
            {
                return false;
            }

            if (budget.TreasuryMinor < def.BuildCostMinor)
            {
                return false;
            }

            if (budget.SteelParts < steelCost)
            {
                return false;
            }

            return true;
        }

        private static void ReserveFunds(MutableBudget budget, long treasuryCost, long steelCost, long munitionsCost)
        {
            budget.TreasuryMinor = checked(budget.TreasuryMinor - treasuryCost);
            budget.SteelParts = checked(budget.SteelParts - steelCost);
            budget.Munitions = checked(budget.Munitions - munitionsCost);
            budget.ReservedTreasuryMinor = checked(budget.ReservedTreasuryMinor + treasuryCost);
            budget.ReservedSteelParts = checked(budget.ReservedSteelParts + steelCost);
            budget.ReservedMunitions = checked(budget.ReservedMunitions + munitionsCost);
        }

        private static bool HasActiveConflict(DelegatedPolitySnapshot snap)
        {
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                if (snap.Rivals[i].DiplomaticState == DiplomaticState.ActiveConflict)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasHighTensionOrSkirmish(DelegatedPolitySnapshot snap)
        {
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                DelegatedRivalSnapshot r = snap.Rivals[i];
                if (r.DiplomaticState == DiplomaticState.Escalating || r.FrictionMilli >= 550)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasCooperativeTradePartner(DelegatedPolitySnapshot snap)
        {
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                DelegatedRivalSnapshot r = snap.Rivals[i];
                if (r.DiplomaticState == DiplomaticState.Cooperative && (r.HasTradePact || r.Standing >= 150))
                {
                    return true;
                }
            }

            return false;
        }

        private static int MaxThreatBp(DelegatedPolitySnapshot snap, Func<DelegatedRivalSnapshot, int> selector)
        {
            int max = 0;
            for (int i = 0; i < snap.Rivals.Count; i++)
            {
                int v = selector(snap.Rivals[i]);
                if (v > max)
                {
                    max = v;
                }
            }

            return max;
        }
    }
}
