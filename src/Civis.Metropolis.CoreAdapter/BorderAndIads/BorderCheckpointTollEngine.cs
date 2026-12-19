using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.BorderAndIads
{
    public enum BorderGateMode : byte
    {
        OpenToll = 0,
        CustomsInspection = 1,
        EmbargoBlocked = 2,
        WartimeLockdown = 3
    }

    public sealed class BorderCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public uint OwnerPolityId { get; set; }
        public int RoadSlotId { get; set; }
        public TileCoord Tile { get; set; }
        public BorderGateMode GateMode { get; set; } = BorderGateMode.OpenToll;
        public long TollRateMinorPerVehicle { get; set; }
        public bool HasGuardTowerSupport { get; set; }
        public bool HasAntiTankObstacles { get; set; }
        public int IntegrityBp { get; set; } = CivisConstants.BasisPointsMax;

        public int GuardTowerCount { get; set; }
        public int PerimeterWallSegments { get; set; }
        public int BunkerCount { get; set; }
        public int DragonsTeethCount { get; set; }

        public long CumulativeTollRevenueMinor { get; set; }
        public long CumulativeVehiclesPassed { get; set; }
        public long CumulativeVehiclesBlocked { get; set; }
    }

    public sealed class BorderPassageRequest
    {
        public string CheckpointId { get; set; } = string.Empty;
        public uint SourcePolityId { get; set; }
        public bool IsUnalignedCivilianTraffic { get; set; }
        public int VehicleCount { get; set; }
        public bool IsContraband { get; set; }
        public bool IsHostileConvoy { get; set; }
        public bool IsFriendlyMilitary { get; set; }
        public bool HasTradePact { get; set; }
        public bool HasSanctions { get; set; }
        public int DiplomaticFrictionMilli { get; set; }
        public int TariffOverrideBp { get; set; }
    }

    public sealed class BorderPassageOutcome
    {
        public string CheckpointId { get; set; } = string.Empty;
        public bool Allowed { get; set; }
        public bool Blocked { get; set; }
        public string BlockReason { get; set; } = string.Empty;
        public int VehiclesPassed { get; set; }
        public int VehiclesBlocked { get; set; }
        public int CustomsDelayBp { get; set; }
        public long TollCollectedMinor { get; set; }
        public int EffectiveRoadblockStrengthBp { get; set; }
    }

    public sealed class RoadblockStrengthReport
    {
        public string CheckpointId { get; set; } = string.Empty;
        public BorderGateMode GateMode { get; set; }
        public int IntegrityBp { get; set; }
        public bool IsFortifiedRoadblock { get; set; }
        public int BaseCheckpointStrengthBp { get; set; }
        public int GuardTowerBonusBp { get; set; }
        public int PerimeterWallBonusBp { get; set; }
        public int BunkerBonusBp { get; set; }
        public int AntiTankObstacleBonusBp { get; set; }
        public int GateMultiplierBp { get; set; }
        public int TotalDefenseStrengthBp { get; set; }
        public int ArmorSlowBp { get; set; }
        public int DetectionRadiusMeters { get; set; }
    }

    /// <summary>
    /// Evaluates road-snapped cross-border vehicle/convoy passage, collects integer tolls
    /// directly into CivisLedger ("toll_revenue"), enforces customs/embargo/wartime lockdown
    /// delays, and computes fortified roadblock strength when paired with perimeter works.
    /// Pure integer/basis-point math; zero Unity references.
    /// </summary>
    public sealed class BorderCheckpointTollEngine
    {
        private readonly Dictionary<string, BorderCheckpoint> _checkpoints =
            new Dictionary<string, BorderCheckpoint>(StringComparer.Ordinal);

        private readonly Dictionary<string, HashSet<uint>> _embargoedPolities =
            new Dictionary<string, HashSet<uint>>(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, BorderCheckpoint> Checkpoints => _checkpoints;

        /// <summary>
        /// Removes all registered checkpoints and embargo state. Used when replacing live
        /// checkpoints with a persisted snapshot on save reload.
        /// </summary>
        public void Clear()
        {
            _checkpoints.Clear();
            _embargoedPolities.Clear();
        }

        public BorderCheckpoint RegisterCheckpoint(BorderCheckpoint checkpoint)
        {
            if (checkpoint == null)
            {
                throw new ArgumentNullException(nameof(checkpoint));
            }

            if (string.IsNullOrWhiteSpace(checkpoint.CheckpointId))
            {
                throw new ArgumentException("CheckpointId must be non-empty.", nameof(checkpoint));
            }

            if (_checkpoints.ContainsKey(checkpoint.CheckpointId))
            {
                throw new InvalidOperationException("Duplicate CheckpointId: " + checkpoint.CheckpointId);
            }

            if (checkpoint.RoadSlotId < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpoint), "RoadSlotId must be non-negative.");
            }

            if (checkpoint.TollRateMinorPerVehicle < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpoint), "TollRateMinorPerVehicle must be non-negative.");
            }

            if (checkpoint.IntegrityBp < 0 || checkpoint.IntegrityBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpoint), "IntegrityBp must be in 0..10000.");
            }

            if (checkpoint.GuardTowerCount > 0)
            {
                checkpoint.HasGuardTowerSupport = true;
            }

            if (checkpoint.DragonsTeethCount > 0)
            {
                checkpoint.HasAntiTankObstacles = true;
            }

            _checkpoints[checkpoint.CheckpointId] = checkpoint;
            return checkpoint;
        }

        public BorderCheckpoint GetCheckpoint(string checkpointId)
        {
            if (string.IsNullOrWhiteSpace(checkpointId) || !_checkpoints.TryGetValue(checkpointId, out BorderCheckpoint cp))
            {
                throw new KeyNotFoundException("Unknown CheckpointId: " + (checkpointId ?? "<null>"));
            }

            return cp;
        }

        public void SetGateMode(string checkpointId, BorderGateMode mode)
        {
            BorderCheckpoint cp = GetCheckpoint(checkpointId);
            cp.GateMode = mode;
        }

        public void SetTollRate(string checkpointId, long tollRateMinorPerVehicle)
        {
            if (tollRateMinorPerVehicle < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tollRateMinorPerVehicle), "Toll rate must be non-negative.");
            }

            BorderCheckpoint cp = GetCheckpoint(checkpointId);
            cp.TollRateMinorPerVehicle = tollRateMinorPerVehicle;
        }

        public void SetPolityEmbargo(string checkpointId, uint targetPolityId, bool embargoed)
        {
            BorderCheckpoint cp = GetCheckpoint(checkpointId);
            if (!_embargoedPolities.TryGetValue(cp.CheckpointId, out HashSet<uint> set))
            {
                set = new HashSet<uint>();
                _embargoedPolities[cp.CheckpointId] = set;
            }

            if (embargoed)
            {
                set.Add(targetPolityId);
            }
            else
            {
                set.Remove(targetPolityId);
            }
        }

        public bool IsPolityEmbargoed(string checkpointId, uint targetPolityId)
        {
            return _embargoedPolities.TryGetValue(checkpointId, out HashSet<uint> set)
                && set.Contains(targetPolityId);
        }

        public void PairFortifications(
            string checkpointId,
            int guardTowerCount,
            int perimeterWallSegments,
            int bunkerCount,
            int dragonsTeethCount)
        {
            if (guardTowerCount < 0 || perimeterWallSegments < 0 || bunkerCount < 0 || dragonsTeethCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(guardTowerCount), "Fortification counts must be non-negative.");
            }

            BorderCheckpoint cp = GetCheckpoint(checkpointId);
            cp.GuardTowerCount = guardTowerCount;
            cp.PerimeterWallSegments = perimeterWallSegments;
            cp.BunkerCount = bunkerCount;
            cp.DragonsTeethCount = dragonsTeethCount;
            cp.HasGuardTowerSupport = guardTowerCount > 0;
            cp.HasAntiTankObstacles = dragonsTeethCount > 0;
        }

        public RoadblockStrengthReport ComputeRoadblockStrength(string checkpointId)
        {
            return ComputeRoadblockStrength(GetCheckpoint(checkpointId));
        }

        public static RoadblockStrengthReport ComputeRoadblockStrength(BorderCheckpoint cp)
        {
            if (cp == null)
            {
                throw new ArgumentNullException(nameof(cp));
            }

            int integrity = Clamp(cp.IntegrityBp, 0, CivisConstants.BasisPointsMax);
            if (integrity == 0)
            {
                return new RoadblockStrengthReport
                {
                    CheckpointId = cp.CheckpointId,
                    GateMode = cp.GateMode,
                    IntegrityBp = 0,
                    IsFortifiedRoadblock = false,
                    GateMultiplierBp = GetGateMultiplierBp(cp.GateMode)
                };
            }

            int effectiveTowers = Math.Max(cp.GuardTowerCount, cp.HasGuardTowerSupport ? 1 : 0);
            int effectiveAt = Math.Max(cp.DragonsTeethCount, cp.HasAntiTankObstacles ? 1 : 0);
            int effectiveWalls = Math.Max(0, cp.PerimeterWallSegments);
            int effectiveBunkers = Math.Max(0, cp.BunkerCount);

            int baseStrength = (2800 * integrity) / CivisConstants.BasisPointsMax;
            int towerBonus = (Math.Min(effectiveTowers, 4) * 900 * integrity) / CivisConstants.BasisPointsMax;
            int wallBonus = (Math.Min(effectiveWalls, 8) * 350 * integrity) / CivisConstants.BasisPointsMax;
            int bunkerBonus = (Math.Min(effectiveBunkers, 3) * 1800 * integrity) / CivisConstants.BasisPointsMax;
            int atBonus = (Math.Min(effectiveAt, 4) * 800 * integrity) / CivisConstants.BasisPointsMax;

            int gateMult = GetGateMultiplierBp(cp.GateMode);
            long rawSum = (long)baseStrength + towerBonus + wallBonus + bunkerBonus + atBonus;
            int totalStrength = (int)((rawSum * gateMult) / CivisConstants.BasisPointsMax);

            bool hasPerimeterWorks = effectiveTowers > 0 || effectiveWalls > 0 || effectiveBunkers > 0 || effectiveAt > 0;
            bool isFortified = (cp.GateMode == BorderGateMode.WartimeLockdown || cp.GateMode == BorderGateMode.EmbargoBlocked)
                && hasPerimeterWorks;

            int armorSlowBp = effectiveAt > 0 ? 8000 : 0;
            int detectionMeters = 600 + (effectiveTowers > 0 ? 300 : 0) + (effectiveBunkers > 0 ? 150 : 0);

            return new RoadblockStrengthReport
            {
                CheckpointId = cp.CheckpointId,
                GateMode = cp.GateMode,
                IntegrityBp = integrity,
                IsFortifiedRoadblock = isFortified,
                BaseCheckpointStrengthBp = baseStrength,
                GuardTowerBonusBp = towerBonus,
                PerimeterWallBonusBp = wallBonus,
                BunkerBonusBp = bunkerBonus,
                AntiTankObstacleBonusBp = atBonus,
                GateMultiplierBp = gateMult,
                TotalDefenseStrengthBp = totalStrength,
                ArmorSlowBp = armorSlowBp,
                DetectionRadiusMeters = detectionMeters
            };
        }

        public BorderPassageOutcome EvaluatePassage(CivisWorldState world, BorderPassageRequest request)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (request.VehicleCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "VehicleCount must be non-negative.");
            }

            BorderCheckpoint cp = GetCheckpoint(request.CheckpointId);
            RoadblockStrengthReport roadblock = ComputeRoadblockStrength(cp);

            if (cp.IntegrityBp <= 0)
            {
                cp.CumulativeVehiclesPassed = checked(cp.CumulativeVehiclesPassed + request.VehicleCount);
                return new BorderPassageOutcome
                {
                    CheckpointId = cp.CheckpointId,
                    Allowed = true,
                    Blocked = false,
                    BlockReason = "checkpoint_destroyed",
                    VehiclesPassed = request.VehicleCount,
                    VehiclesBlocked = 0,
                    CustomsDelayBp = 0,
                    TollCollectedMinor = 0L,
                    EffectiveRoadblockStrengthBp = 0
                };
            }

            if (request.VehicleCount == 0)
            {
                return new BorderPassageOutcome
                {
                    CheckpointId = cp.CheckpointId,
                    Allowed = true,
                    Blocked = false,
                    BlockReason = string.Empty,
                    VehiclesPassed = 0,
                    VehiclesBlocked = 0,
                    CustomsDelayBp = 0,
                    TollCollectedMinor = 0L,
                    EffectiveRoadblockStrengthBp = roadblock.TotalDefenseStrengthBp
                };
            }

            if (request.IsHostileConvoy)
            {
                return BlockedOutcome(cp, request.VehicleCount, "hostile_convoy_blocked", roadblock.TotalDefenseStrengthBp);
            }

            if (cp.GateMode == BorderGateMode.WartimeLockdown)
            {
                if (!(request.IsFriendlyMilitary && request.SourcePolityId == cp.OwnerPolityId))
                {
                    return BlockedOutcome(cp, request.VehicleCount, "wartime_lockdown", roadblock.TotalDefenseStrengthBp);
                }

                cp.CumulativeVehiclesPassed = checked(cp.CumulativeVehiclesPassed + request.VehicleCount);
                return new BorderPassageOutcome
                {
                    CheckpointId = cp.CheckpointId,
                    Allowed = true,
                    Blocked = false,
                    BlockReason = string.Empty,
                    VehiclesPassed = request.VehicleCount,
                    VehiclesBlocked = 0,
                    CustomsDelayBp = 500,
                    TollCollectedMinor = 0L,
                    EffectiveRoadblockStrengthBp = roadblock.TotalDefenseStrengthBp
                };
            }

            if (cp.GateMode == BorderGateMode.EmbargoBlocked)
            {
                if (request.IsContraband)
                {
                    return BlockedOutcome(cp, request.VehicleCount, "contraband_interdicted", roadblock.TotalDefenseStrengthBp);
                }

                if (request.HasSanctions || (!request.IsUnalignedCivilianTraffic && IsPolityEmbargoed(cp.CheckpointId, request.SourcePolityId)))
                {
                    return BlockedOutcome(cp, request.VehicleCount, "embargo_sanctioned", roadblock.TotalDefenseStrengthBp);
                }
            }

            if (cp.GateMode == BorderGateMode.CustomsInspection && request.IsContraband)
            {
                return BlockedOutcome(cp, request.VehicleCount, "contraband_interdicted", roadblock.TotalDefenseStrengthBp);
            }

            if (cp.GateMode == BorderGateMode.OpenToll && request.IsContraband && cp.HasGuardTowerSupport)
            {
                return BlockedOutcome(cp, request.VehicleCount, "contraband_interdicted", roadblock.TotalDefenseStrengthBp);
            }

            int customsDelayBp = ComputeCustomsDelayBp(cp, request);
            long tollMinor = 0L;

            bool isCrossBorderTollable = request.IsUnalignedCivilianTraffic
                || (request.SourcePolityId != cp.OwnerPolityId && !request.IsFriendlyMilitary);

            if (isCrossBorderTollable && cp.TollRateMinorPerVehicle > 0L)
            {
                long tariffBp = request.TariffOverrideBp > 0
                    ? request.TariffOverrideBp
                    : (request.HasTradePact ? 8000L : (request.HasSanctions ? 15000L : 10000L));

                tollMinor = checked((long)request.VehicleCount * cp.TollRateMinorPerVehicle * tariffBp / CivisConstants.BasisPointsMax);
                if (tollMinor > 0L)
                {
                    string memo = "toll_revenue:" + cp.CheckpointId + ":tick_"
                        + world.CurrentTick.ToString(CultureInfo.InvariantCulture);

                    if (!request.IsUnalignedCivilianTraffic
                        && world.Polities.TryGetValue(request.SourcePolityId, out PolityState payerPolity))
                    {
                        string payerKey = "polity:" + request.SourcePolityId.ToString(CultureInfo.InvariantCulture);
                        long payerCash = world.Ledger.Balance(payerKey, "cash");
                        if (payerCash < tollMinor)
                        {
                            return BlockedOutcome(cp, request.VehicleCount, "insufficient_funds", roadblock.TotalDefenseStrengthBp);
                        }

                        world.Ledger.Post(payerKey, "expense", "cash", tollMinor, memo, world.CurrentTick);
                        payerPolity.TreasuryMinor = world.Ledger.Balance(payerKey, "cash");
                    }

                    string ownerKey = "polity:" + cp.OwnerPolityId.ToString(CultureInfo.InvariantCulture);
                    world.Ledger.Post(ownerKey, "cash", "revenue", tollMinor, memo, world.CurrentTick);
                    if (world.Polities.TryGetValue(cp.OwnerPolityId, out PolityState ownerPolity))
                    {
                        ownerPolity.TreasuryMinor = world.Ledger.Balance(ownerKey, "cash");
                    }

                    world.AssertAllInvariants();
                }
            }

            cp.CumulativeVehiclesPassed = checked(cp.CumulativeVehiclesPassed + request.VehicleCount);
            cp.CumulativeTollRevenueMinor = checked(cp.CumulativeTollRevenueMinor + tollMinor);

            return new BorderPassageOutcome
            {
                CheckpointId = cp.CheckpointId,
                Allowed = true,
                Blocked = false,
                BlockReason = string.Empty,
                VehiclesPassed = request.VehicleCount,
                VehiclesBlocked = 0,
                CustomsDelayBp = customsDelayBp,
                TollCollectedMinor = tollMinor,
                EffectiveRoadblockStrengthBp = roadblock.TotalDefenseStrengthBp
            };
        }

        private static BorderPassageOutcome BlockedOutcome(
            BorderCheckpoint cp,
            int vehicleCount,
            string reason,
            int roadblockStrengthBp)
        {
            cp.CumulativeVehiclesBlocked = checked(cp.CumulativeVehiclesBlocked + vehicleCount);
            return new BorderPassageOutcome
            {
                CheckpointId = cp.CheckpointId,
                Allowed = false,
                Blocked = true,
                BlockReason = reason,
                VehiclesPassed = 0,
                VehiclesBlocked = vehicleCount,
                CustomsDelayBp = CivisConstants.BasisPointsMax,
                TollCollectedMinor = 0L,
                EffectiveRoadblockStrengthBp = roadblockStrengthBp
            };
        }

        private static int ComputeCustomsDelayBp(BorderCheckpoint cp, BorderPassageRequest request)
        {
            int friction = Clamp(request.DiplomaticFrictionMilli, 0, 1000) * 3;
            int delay;
            switch (cp.GateMode)
            {
                case BorderGateMode.OpenToll:
                    delay = (request.HasTradePact ? 0 : 500) + (request.HasSanctions ? 1500 : 0);
                    break;
                case BorderGateMode.CustomsInspection:
                    delay = 2500 + friction + (request.HasSanctions ? 2500 : 0)
                        + (cp.HasGuardTowerSupport ? 500 : 0)
                        - (request.HasTradePact ? 1000 : 0);
                    break;
                case BorderGateMode.EmbargoBlocked:
                    delay = 4500 + friction - (request.HasTradePact ? 1000 : 0);
                    break;
                default:
                    delay = CivisConstants.BasisPointsMax;
                    break;
            }

            return Clamp(delay, 0, CivisConstants.BasisPointsMax);
        }

        private static int GetGateMultiplierBp(BorderGateMode mode)
        {
            switch (mode)
            {
                case BorderGateMode.WartimeLockdown:
                    return 15000;
                case BorderGateMode.EmbargoBlocked:
                    return 12500;
                case BorderGateMode.CustomsInspection:
                    return CivisConstants.BasisPointsMax;
                case BorderGateMode.OpenToll:
                default:
                    return 5000;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }

            if (value > max)
            {
                return max;
            }

            return value;
        }
    }
}
