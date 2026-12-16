using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Patrols
{
    public enum IadsNodeKind : byte
    {
        EarlyWarningRadar = 0,
        ShoradCram = 1,
        MediumSam = 2,
        LongRangeAbm = 3,
        EwJammerTower = 4,
        CounterUas = 5
    }

    public enum AirThreatKind : byte
    {
        BallisticMissile = 0,
        CruiseMissile = 1,
        CapAircraft = 2,
        ReconUav = 3,
        StrikeUav = 4,
        LoiteringMunition = 5,
        ArtilleryRocket = 6,
        AttackHelicopter = 7
    }

    public enum IadsEngagementOutcome : byte
    {
        Intercepted = 0,
        LeakerPenetrated = 1,
        NoEligibleBattery = 2,
        BlockedByWcon = 3,
        OutOfAmmo = 4
    }

    public enum FireSupportKind : byte
    {
        SpgArtillery = 0,
        MlrsRocket = 1,
        TacticalMissilePad = 2,
        LoiteringMunitionComplex = 3
    }

    public enum FireSupportRejectReason : byte
    {
        None = 0,
        BlockedByWconHold = 1,
        BlockedByWconTightUnconfirmed = 2,
        BelowMinRange = 3,
        OutOfRange = 4,
        OnCooldown = 5,
        OutOfAmmo = 6,
        FriendlyFireRejected = 7
    }

    public sealed class IadsNode
    {
        public uint NodeId { get; set; }
        public uint PolityId { get; set; }
        public IadsNodeKind Kind { get; set; }
        public long XCm { get; set; }
        public long ZCm { get; set; }
        public long RadiusMeters { get; set; }
        public int BaseHitProbabilityBp { get; set; }
        public int Munitions { get; set; }
        public int MunitionsPerShot { get; set; } = 1;
        public int CooldownTicks { get; set; }
        public int CooldownRemainingTicks { get; set; }
        public int JammerPenaltyBp { get; set; }
        public bool Operational { get; set; } = true;
        public WeaponsControlOrder Wcon { get; set; } = WeaponsControlOrder.WeaponsFree;
        public HashSet<uint> LinkedRadarIds { get; } = new HashSet<uint>();
    }

    public readonly struct IncomingAirThreat
    {
        public readonly uint ThreatId;
        public readonly uint AttackerPolityId;
        public readonly AirThreatKind Kind;
        public readonly long TargetXCm;
        public readonly long TargetZCm;
        public readonly long AltitudeMeters;
        public readonly bool ConfirmedHostile;
        public readonly int BaseGuidanceAccuracyBp;

        public IncomingAirThreat(
            uint threatId,
            uint attackerPolityId,
            AirThreatKind kind,
            long targetXCm,
            long targetZCm,
            long altitudeMeters = 1500L,
            bool confirmedHostile = true,
            int baseGuidanceAccuracyBp = 8500)
        {
            if (threatId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(threatId), "ThreatId must be non-zero.");
            }

            if (attackerPolityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(attackerPolityId), "AttackerPolityId must be non-zero.");
            }

            if (baseGuidanceAccuracyBp < 0 || baseGuidanceAccuracyBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(nameof(baseGuidanceAccuracyBp), "BaseGuidanceAccuracyBp must be in 0..10000.");
            }

            ThreatId = threatId;
            AttackerPolityId = attackerPolityId;
            Kind = kind;
            TargetXCm = targetXCm;
            TargetZCm = targetZCm;
            AltitudeMeters = altitudeMeters;
            ConfirmedHostile = confirmedHostile;
            BaseGuidanceAccuracyBp = baseGuidanceAccuracyBp;
        }
    }

    public readonly struct EwGuidanceReport
    {
        public readonly bool IsJammed;
        public readonly int GuidancePenaltyBp;
        public readonly int EffectiveAccuracyBp;
        public readonly int JammingTowerCount;

        public EwGuidanceReport(
            bool isJammed,
            int guidancePenaltyBp,
            int effectiveAccuracyBp,
            int jammingTowerCount)
        {
            IsJammed = isJammed;
            GuidancePenaltyBp = guidancePenaltyBp;
            EffectiveAccuracyBp = effectiveAccuracyBp;
            JammingTowerCount = jammingTowerCount;
        }
    }

    public readonly struct EarlyWarningDetectionReport
    {
        public readonly bool Detected;
        public readonly uint DetectingRadarNodeId;
        public readonly long DistanceMeters;

        public EarlyWarningDetectionReport(bool detected, uint detectingRadarNodeId, long distanceMeters)
        {
            Detected = detected;
            DetectingRadarNodeId = detectingRadarNodeId;
            DistanceMeters = distanceMeters;
        }
    }

    public readonly struct IadsInterceptAttempt
    {
        public readonly uint BatteryId;
        public readonly IadsNodeKind BatteryKind;
        public readonly int LayerIndex;
        public readonly bool DataLinkCued;
        public readonly bool LocallyJammed;
        public readonly long EffectiveRangeMeters;
        public readonly int EffectiveHitProbabilityBp;
        public readonly int MunitionsConsumed;
        public readonly bool Hit;

        public IadsInterceptAttempt(
            uint batteryId,
            IadsNodeKind batteryKind,
            int layerIndex,
            bool dataLinkCued,
            bool locallyJammed,
            long effectiveRangeMeters,
            int effectiveHitProbabilityBp,
            int munitionsConsumed,
            bool hit)
        {
            BatteryId = batteryId;
            BatteryKind = batteryKind;
            LayerIndex = layerIndex;
            DataLinkCued = dataLinkCued;
            LocallyJammed = locallyJammed;
            EffectiveRangeMeters = effectiveRangeMeters;
            EffectiveHitProbabilityBp = effectiveHitProbabilityBp;
            MunitionsConsumed = munitionsConsumed;
            Hit = hit;
        }
    }

    public sealed class IadsInterceptResolution
    {
        public uint ThreatId { get; set; }
        public AirThreatKind ThreatKind { get; set; }
        public IadsEngagementOutcome Outcome { get; set; }
        public uint InterceptedByBatteryId { get; set; }
        public IadsNodeKind? InterceptedByKind { get; set; }
        public EarlyWarningDetectionReport EarlyWarning { get; set; }
        public EwGuidanceReport ThreatEwReport { get; set; }
        public int TotalMunitionsConsumed { get; set; }
        public List<IadsInterceptAttempt> Attempts { get; } = new List<IadsInterceptAttempt>();
    }

    /// <summary>
    /// Host-neutral Data-Linked Layered IADS &amp; Electronic Warfare engine.
    /// EarlyWarningRadar feeds target tracks over data-link to ShoradCram, MediumSam,
    /// LongRangeAbm, and CounterUas (+35% lock range, +1500 bp hit bonus, remote-track immunity
    /// to local battery radar jamming). EwJammerTower degrades enemy UAV/missile guidance inside
    /// its bubble. Layered resolution executes LongRangeAbm -> MediumSam -> CounterUas/ShoradCram
    /// consuming real integer munitions.
    /// </summary>
    public sealed class LayeredIadsEngine
    {
        public const int DataLinkRangeBonusBp = 3500;
        public const int DataLinkHitBonusBp = 1500;
        public const int DefaultJammerPenaltyBp = 5000;
        public const int MaxJammerPenaltyBp = 8500;

        private readonly Dictionary<uint, IadsNode> _nodes = new Dictionary<uint, IadsNode>();
        private readonly List<IadsNode> _orderedNodes = new List<IadsNode>();

        public bool AutoLinkSamePolityRadars { get; set; } = true;
        public int NodeCount { get { return _orderedNodes.Count; } }

        public IadsNode RegisterNode(
            uint nodeId,
            uint polityId,
            IadsNodeKind kind,
            long xCm,
            long zCm,
            long radiusMeters = -1L,
            int munitions = -1,
            int baseHitProbabilityBp = -1,
            int cooldownTicks = -1,
            int jammerPenaltyBp = -1,
            WeaponsControlOrder wcon = WeaponsControlOrder.WeaponsFree)
        {
            if (nodeId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(nodeId), "NodeId must be non-zero.");
            }

            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (_nodes.ContainsKey(nodeId))
            {
                throw new InvalidOperationException("Duplicate IadsNode NodeId " + nodeId + ".");
            }

            long resolvedRadius = radiusMeters >= 0L ? radiusMeters : GetDefaultRadiusMeters(kind);
            if (resolvedRadius <= 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(radiusMeters), "RadiusMeters must be positive.");
            }

            int resolvedMunitions = munitions >= 0 ? munitions : GetDefaultMunitions(kind);
            if (resolvedMunitions < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(munitions), "Munitions must be non-negative.");
            }

            int resolvedHitBp = baseHitProbabilityBp >= 0 ? baseHitProbabilityBp : GetDefaultHitProbabilityBp(kind);
            if (resolvedHitBp < 0 || resolvedHitBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(nameof(baseHitProbabilityBp), "BaseHitProbabilityBp must be in 0..10000.");
            }

            int resolvedCooldown = cooldownTicks >= 0 ? cooldownTicks : GetDefaultCooldownTicks(kind);
            if (resolvedCooldown < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cooldownTicks), "CooldownTicks must be non-negative.");
            }

            int resolvedJammer = jammerPenaltyBp >= 0 ? jammerPenaltyBp : (kind == IadsNodeKind.EwJammerTower ? DefaultJammerPenaltyBp : 0);
            if (resolvedJammer < 0 || resolvedJammer > MaxJammerPenaltyBp)
            {
                throw new ArgumentOutOfRangeException(nameof(jammerPenaltyBp), "JammerPenaltyBp must be in 0..8500.");
            }

            var node = new IadsNode
            {
                NodeId = nodeId,
                PolityId = polityId,
                Kind = kind,
                XCm = xCm,
                ZCm = zCm,
                RadiusMeters = resolvedRadius,
                BaseHitProbabilityBp = resolvedHitBp,
                Munitions = resolvedMunitions,
                MunitionsPerShot = 1,
                CooldownTicks = resolvedCooldown,
                CooldownRemainingTicks = 0,
                JammerPenaltyBp = resolvedJammer,
                Operational = true,
                Wcon = wcon
            };

            _nodes[nodeId] = node;
            _orderedNodes.Add(node);
            _orderedNodes.Sort((a, b) => a.NodeId.CompareTo(b.NodeId));
            return node;
        }

        public IadsNode GetNode(uint nodeId)
        {
            if (!_nodes.TryGetValue(nodeId, out IadsNode node))
            {
                throw new KeyNotFoundException("Unknown IadsNode " + nodeId + ".");
            }

            return node;
        }

        public void LinkRadarToBattery(uint radarNodeId, uint batteryNodeId)
        {
            IadsNode radar = GetNode(radarNodeId);
            IadsNode battery = GetNode(batteryNodeId);

            if (radar.Kind != IadsNodeKind.EarlyWarningRadar)
            {
                throw new InvalidOperationException("Source node " + radarNodeId + " is not an EarlyWarningRadar.");
            }

            if (!IsFiringBatteryKind(battery.Kind))
            {
                throw new InvalidOperationException("Target node " + batteryNodeId + " is not an air-defense battery.");
            }

            if (radar.PolityId != battery.PolityId)
            {
                throw new InvalidOperationException("Cannot data-link radar and battery across different polities.");
            }

            battery.LinkedRadarIds.Add(radarNodeId);
        }

        public void SetNodeOperational(uint nodeId, bool operational)
        {
            GetNode(nodeId).Operational = operational;
        }

        public void SetNodeWcon(uint nodeId, WeaponsControlOrder wcon)
        {
            GetNode(nodeId).Wcon = wcon;
        }

        public void ResupplyNode(uint nodeId, int munitions)
        {
            if (munitions < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(munitions), "Resupply munitions must be non-negative.");
            }

            GetNode(nodeId).Munitions += munitions;
        }

        public void StepTick()
        {
            for (int i = 0; i < _orderedNodes.Count; i++)
            {
                IadsNode n = _orderedNodes[i];
                if (n.CooldownRemainingTicks > 0)
                {
                    n.CooldownRemainingTicks--;
                }
            }
        }

        public EwGuidanceReport EvaluateGuidanceUnderEw(
            uint attackerPolityId,
            long xCm,
            long zCm,
            int baseAccuracyBp = 8500)
        {
            if (baseAccuracyBp < 0 || baseAccuracyBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(nameof(baseAccuracyBp), "BaseAccuracyBp must be in 0..10000.");
            }

            int maxPenaltyBp = 0;
            int secondaryBonusBp = 0;
            int jammerCount = 0;

            for (int i = 0; i < _orderedNodes.Count; i++)
            {
                IadsNode node = _orderedNodes[i];
                if (!node.Operational || node.Kind != IadsNodeKind.EwJammerTower || node.PolityId == attackerPolityId)
                {
                    continue;
                }

                long distM = ComputeDistanceMeters(node.XCm, node.ZCm, xCm, zCm);
                if (distM <= node.RadiusMeters)
                {
                    jammerCount++;
                    if (node.JammerPenaltyBp > maxPenaltyBp)
                    {
                        secondaryBonusBp += maxPenaltyBp / 2;
                        maxPenaltyBp = node.JammerPenaltyBp;
                    }
                    else
                    {
                        secondaryBonusBp += node.JammerPenaltyBp / 2;
                    }
                }
            }

            int totalPenaltyBp = maxPenaltyBp + secondaryBonusBp;
            if (totalPenaltyBp > MaxJammerPenaltyBp)
            {
                totalPenaltyBp = MaxJammerPenaltyBp;
            }

            int effectiveAccuracy = jammerCount == 0
                ? baseAccuracyBp
                : Math.Max(500, (baseAccuracyBp * (CivisConstants.BasisPointsMax - totalPenaltyBp)) / CivisConstants.BasisPointsMax);

            return new EwGuidanceReport(jammerCount > 0, totalPenaltyBp, effectiveAccuracy, jammerCount);
        }

        public EarlyWarningDetectionReport DetectThreatWithEarlyWarning(
            uint defenderPolityId,
            in IncomingAirThreat threat)
        {
            uint bestRadarId = 0u;
            long bestDistM = long.MaxValue;

            for (int i = 0; i < _orderedNodes.Count; i++)
            {
                IadsNode node = _orderedNodes[i];
                if (!node.Operational || node.Kind != IadsNodeKind.EarlyWarningRadar || node.PolityId != defenderPolityId)
                {
                    continue;
                }

                long distM = ComputeDistanceMeters(node.XCm, node.ZCm, threat.TargetXCm, threat.TargetZCm);
                if (distM <= node.RadiusMeters && distM < bestDistM)
                {
                    bestDistM = distM;
                    bestRadarId = node.NodeId;
                }
            }

            return bestRadarId != 0u
                ? new EarlyWarningDetectionReport(true, bestRadarId, bestDistM)
                : new EarlyWarningDetectionReport(false, 0u, 0L);
        }

        /// <summary>
        /// Resolves an incoming airborne/missile/UAS threat strictly across the layered IADS hierarchy:
        /// Layer 1: LongRangeAbm -> Layer 2: MediumSam -> Layer 3: CounterUas / ShoradCram.
        /// Consumes real integer munitions and halts engagement as soon as the threat is intercepted.
        /// </summary>
        public IadsInterceptResolution ResolveThreatEngagement(
            uint defenderPolityId,
            IncomingAirThreat threat,
            long tick)
        {
            if (defenderPolityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(defenderPolityId), "DefenderPolityId must be non-zero.");
            }

            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            var resolution = new IadsInterceptResolution
            {
                ThreatId = threat.ThreatId,
                ThreatKind = threat.Kind,
                EarlyWarning = DetectThreatWithEarlyWarning(defenderPolityId, in threat),
                ThreatEwReport = EvaluateGuidanceUnderEw(
                    threat.AttackerPolityId,
                    threat.TargetXCm,
                    threat.TargetZCm,
                    threat.BaseGuidanceAccuracyBp)
            };

            bool anyEligible = false;
            bool anyBlockedByWcon = false;
            bool anyOutOfAmmo = false;
            int attemptIndex = 0;

            // Layer 1 (ABM/Long-SAM) -> Layer 2 (Medium SAM) -> Layer 3 (C-UAS / SHORAD)
            for (int layer = 1; layer <= 3; layer++)
            {
                List<IadsNode> candidates = CollectLayerCandidates(defenderPolityId, threat.Kind, layer);
                for (int i = 0; i < candidates.Count; i++)
                {
                    IadsNode battery = candidates[i];
                    if (!CanEngageThreatKind(battery.Kind, threat.Kind))
                    {
                        continue;
                    }

                    bool dataLinkCued = IsBatteryDataLinkCued(battery, in threat);
                    long effectiveRangeM = dataLinkCued
                        ? (battery.RadiusMeters * (CivisConstants.BasisPointsMax + DataLinkRangeBonusBp)) / CivisConstants.BasisPointsMax
                        : battery.RadiusMeters;

                    long distM = ComputeDistanceMeters(battery.XCm, battery.ZCm, threat.TargetXCm, threat.TargetZCm);
                    if (distM > effectiveRangeM)
                    {
                        continue;
                    }

                    anyEligible = true;

                    if (battery.Wcon == WeaponsControlOrder.WeaponsHold ||
                        (battery.Wcon == WeaponsControlOrder.WeaponsTight && !threat.ConfirmedHostile))
                    {
                        anyBlockedByWcon = true;
                        continue;
                    }

                    if (battery.CooldownRemainingTicks > 0)
                    {
                        continue;
                    }

                    if (battery.Munitions < battery.MunitionsPerShot)
                    {
                        anyOutOfAmmo = true;
                        continue;
                    }

                    EwGuidanceReport batteryLocalEw = EvaluateGuidanceUnderEw(
                        defenderPolityId,
                        battery.XCm,
                        battery.ZCm,
                        CivisConstants.BasisPointsMax);
                    bool locallyJammed = batteryLocalEw.IsJammed && !dataLinkCued;

                    int effectiveHitBp = ComputeEffectiveBatteryHitBp(
                        battery.BaseHitProbabilityBp,
                        dataLinkCued,
                        locallyJammed ? batteryLocalEw.GuidancePenaltyBp : 0);

                    battery.Munitions -= battery.MunitionsPerShot;
                    battery.CooldownRemainingTicks = battery.CooldownTicks;
                    resolution.TotalMunitionsConsumed += battery.MunitionsPerShot;

                    int rollBp = DeterministicRollBp(tick, threat.ThreatId, battery.NodeId, attemptIndex++);
                    bool hit = effectiveHitBp >= CivisConstants.BasisPointsMax ||
                               (effectiveHitBp > 0 && rollBp < effectiveHitBp);

                    resolution.Attempts.Add(new IadsInterceptAttempt(
                        battery.NodeId,
                        battery.Kind,
                        layer,
                        dataLinkCued,
                        locallyJammed,
                        effectiveRangeM,
                        effectiveHitBp,
                        battery.MunitionsPerShot,
                        hit));

                    if (hit)
                    {
                        resolution.Outcome = IadsEngagementOutcome.Intercepted;
                        resolution.InterceptedByBatteryId = battery.NodeId;
                        resolution.InterceptedByKind = battery.Kind;
                        return resolution;
                    }
                }
            }

            if (resolution.Attempts.Count > 0)
            {
                resolution.Outcome = IadsEngagementOutcome.LeakerPenetrated;
            }
            else if (anyBlockedByWcon)
            {
                resolution.Outcome = IadsEngagementOutcome.BlockedByWcon;
            }
            else if (anyOutOfAmmo)
            {
                resolution.Outcome = IadsEngagementOutcome.OutOfAmmo;
            }
            else if (!anyEligible)
            {
                resolution.Outcome = IadsEngagementOutcome.NoEligibleBattery;
            }
            else
            {
                resolution.Outcome = IadsEngagementOutcome.LeakerPenetrated;
            }

            return resolution;
        }

        private List<IadsNode> CollectLayerCandidates(uint defenderPolityId, AirThreatKind threatKind, int layer)
        {
            var list = new List<IadsNode>();
            for (int i = 0; i < _orderedNodes.Count; i++)
            {
                IadsNode n = _orderedNodes[i];
                if (!n.Operational || n.PolityId != defenderPolityId || n.PolityId == 0u)
                {
                    continue;
                }

                if (GetLayerForNode(n.Kind) == layer)
                {
                    list.Add(n);
                }
            }

            // Within Layer 3, prefer CounterUas over ShoradCram for drone/loitering threats
            list.Sort((a, b) =>
            {
                if (layer == 3 && IsDroneThreat(threatKind) && a.Kind != b.Kind)
                {
                    return a.Kind == IadsNodeKind.CounterUas ? -1 : 1;
                }

                return a.NodeId.CompareTo(b.NodeId);
            });

            return list;
        }

        private bool IsBatteryDataLinkCued(IadsNode battery, in IncomingAirThreat threat)
        {
            if (battery.LinkedRadarIds.Count > 0)
            {
                foreach (uint radarId in battery.LinkedRadarIds)
                {
                    if (_nodes.TryGetValue(radarId, out IadsNode radar) &&
                        radar.Operational &&
                        radar.Kind == IadsNodeKind.EarlyWarningRadar &&
                        ComputeDistanceMeters(radar.XCm, radar.ZCm, threat.TargetXCm, threat.TargetZCm) <= radar.RadiusMeters)
                    {
                        return true;
                    }
                }

                return false;
            }

            if (!AutoLinkSamePolityRadars)
            {
                return false;
            }

            for (int i = 0; i < _orderedNodes.Count; i++)
            {
                IadsNode radar = _orderedNodes[i];
                if (radar.Operational &&
                    radar.Kind == IadsNodeKind.EarlyWarningRadar &&
                    radar.PolityId == battery.PolityId &&
                    ComputeDistanceMeters(radar.XCm, radar.ZCm, threat.TargetXCm, threat.TargetZCm) <= radar.RadiusMeters)
                {
                    return true;
                }
            }

            return false;
        }

        private static int ComputeEffectiveBatteryHitBp(
            int baseHitBp,
            bool dataLinkCued,
            int localJammerPenaltyBp)
        {
            if (baseHitBp <= 0)
            {
                return 0;
            }

            if (baseHitBp >= CivisConstants.BasisPointsMax)
            {
                return CivisConstants.BasisPointsMax;
            }

            int hitBp = baseHitBp;
            if (dataLinkCued)
            {
                hitBp += DataLinkHitBonusBp;
                if (hitBp > 9800)
                {
                    hitBp = 9800;
                }
            }
            else if (localJammerPenaltyBp > 0)
            {
                hitBp = (hitBp * (CivisConstants.BasisPointsMax - localJammerPenaltyBp)) / CivisConstants.BasisPointsMax;
                if (hitBp < 500)
                {
                    hitBp = 500;
                }
            }

            return hitBp;
        }

        private static int GetLayerForNode(IadsNodeKind kind)
        {
            switch (kind)
            {
                case IadsNodeKind.LongRangeAbm:
                    return 1;
                case IadsNodeKind.MediumSam:
                    return 2;
                case IadsNodeKind.ShoradCram:
                case IadsNodeKind.CounterUas:
                    return 3;
                default:
                    return 0;
            }
        }

        private static bool IsFiringBatteryKind(IadsNodeKind kind)
        {
            return kind == IadsNodeKind.LongRangeAbm ||
                   kind == IadsNodeKind.MediumSam ||
                   kind == IadsNodeKind.ShoradCram ||
                   kind == IadsNodeKind.CounterUas;
        }

        private static bool IsDroneThreat(AirThreatKind kind)
        {
            return kind == AirThreatKind.ReconUav ||
                   kind == AirThreatKind.StrikeUav ||
                   kind == AirThreatKind.LoiteringMunition;
        }

        public static bool CanEngageThreatKind(IadsNodeKind batteryKind, AirThreatKind threatKind)
        {
            switch (batteryKind)
            {
                case IadsNodeKind.LongRangeAbm:
                    return threatKind == AirThreatKind.BallisticMissile ||
                           threatKind == AirThreatKind.CruiseMissile ||
                           threatKind == AirThreatKind.CapAircraft ||
                           threatKind == AirThreatKind.StrikeUav;
                case IadsNodeKind.MediumSam:
                    return threatKind == AirThreatKind.CruiseMissile ||
                           threatKind == AirThreatKind.CapAircraft ||
                           threatKind == AirThreatKind.StrikeUav ||
                           threatKind == AirThreatKind.ReconUav ||
                           threatKind == AirThreatKind.AttackHelicopter;
                case IadsNodeKind.CounterUas:
                    return threatKind == AirThreatKind.ReconUav ||
                           threatKind == AirThreatKind.StrikeUav ||
                           threatKind == AirThreatKind.LoiteringMunition;
                case IadsNodeKind.ShoradCram:
                    return threatKind != AirThreatKind.BallisticMissile;
                default:
                    return false;
            }
        }

        internal static long ComputeDistanceMeters(long axCm, long azCm, long bxCm, long bzCm)
        {
            long dx = axCm - bxCm;
            long dz = azCm - bzCm;
            return FixedPatrolMath.SqrtLong(dx * dx + dz * dz) / 100L;
        }

        private static int DeterministicRollBp(long tick, uint threatId, uint batteryId, int attemptIndex)
        {
            unchecked
            {
                ulong h = (ulong)tick * 0x9E3779B97F4A7C15UL;
                h ^= (ulong)threatId * 0xBF58476D1CE4E5B9UL;
                h ^= (ulong)batteryId * 0x94D049BB133111EBUL;
                h ^= (ulong)(attemptIndex + 1) * 0xD6E8FEB86659FD93UL;
                h ^= h >> 30;
                h *= 0xBF58476D1CE4E5B9UL;
                h ^= h >> 27;
                h *= 0x94D049BB133111EBUL;
                h ^= h >> 31;
                return (int)(h % (ulong)CivisConstants.BasisPointsMax);
            }
        }

        private static long GetDefaultRadiusMeters(IadsNodeKind kind)
        {
            switch (kind)
            {
                case IadsNodeKind.EarlyWarningRadar:
                    return 4500L;
                case IadsNodeKind.ShoradCram:
                    return 900L;
                case IadsNodeKind.MediumSam:
                    return 2200L;
                case IadsNodeKind.LongRangeAbm:
                    return 4500L;
                case IadsNodeKind.EwJammerTower:
                    return 1400L;
                case IadsNodeKind.CounterUas:
                    return 1200L;
                default:
                    return 1000L;
            }
        }

        private static int GetDefaultMunitions(IadsNodeKind kind)
        {
            switch (kind)
            {
                case IadsNodeKind.ShoradCram:
                    return 24;
                case IadsNodeKind.MediumSam:
                    return 12;
                case IadsNodeKind.LongRangeAbm:
                    return 8;
                case IadsNodeKind.CounterUas:
                    return 16;
                default:
                    return 0;
            }
        }

        private static int GetDefaultHitProbabilityBp(IadsNodeKind kind)
        {
            switch (kind)
            {
                case IadsNodeKind.LongRangeAbm:
                    return 7500;
                case IadsNodeKind.MediumSam:
                    return 6800;
                case IadsNodeKind.ShoradCram:
                    return 6200;
                case IadsNodeKind.CounterUas:
                    return 7800;
                default:
                    return 0;
            }
        }

        private static int GetDefaultCooldownTicks(IadsNodeKind kind)
        {
            switch (kind)
            {
                case IadsNodeKind.ShoradCram:
                    return 1;
                case IadsNodeKind.MediumSam:
                    return 2;
                case IadsNodeKind.LongRangeAbm:
                    return 3;
                case IadsNodeKind.CounterUas:
                    return 1;
                default:
                    return 0;
            }
        }
    }

    public sealed class FireSupportBattery
    {
        public uint BatteryId { get; set; }
        public uint PolityId { get; set; }
        public FireSupportKind Kind { get; set; }
        public long XCm { get; set; }
        public long ZCm { get; set; }
        public long MinRangeMeters { get; set; }
        public long MaxRangeMeters { get; set; }
        public int Munitions { get; set; }
        public int MunitionsPerSalvo { get; set; }
        public int CooldownTicks { get; set; }
        public int CooldownRemainingTicks { get; set; }
        public int BaseAccuracyBp { get; set; }
        public int CounterBatterySignatureBp { get; set; }
        public int SignatureDurationTicks { get; set; }
        public long ExposedUntilTick { get; set; } = -1L;
        public WeaponsControlOrder Wcon { get; set; } = WeaponsControlOrder.WeaponsFree;
    }

    public readonly struct FireSupportRequest
    {
        public readonly uint BatteryId;
        public readonly uint TargetPolityId;
        public readonly long TargetXCm;
        public readonly long TargetZCm;
        public readonly bool TargetConfirmedHostile;

        public FireSupportRequest(
            uint batteryId,
            uint targetPolityId,
            long targetXCm,
            long targetZCm,
            bool targetConfirmedHostile = true)
        {
            BatteryId = batteryId;
            TargetPolityId = targetPolityId;
            TargetXCm = targetXCm;
            TargetZCm = targetZCm;
            TargetConfirmedHostile = targetConfirmedHostile;
        }
    }

    public readonly struct CounterBatteryTrack
    {
        public readonly uint FiringBatteryId;
        public readonly uint FiringPolityId;
        public readonly uint DetectingRadarNodeId;
        public readonly uint ObserverPolityId;
        public readonly long BatteryXCm;
        public readonly long BatteryZCm;
        public readonly int SignatureBp;
        public readonly long DetectedAtTick;
        public readonly long ExpiresAtTick;

        public CounterBatteryTrack(
            uint firingBatteryId,
            uint firingPolityId,
            uint detectingRadarNodeId,
            uint observerPolityId,
            long batteryXCm,
            long batteryZCm,
            int signatureBp,
            long detectedAtTick,
            long expiresAtTick)
        {
            FiringBatteryId = firingBatteryId;
            FiringPolityId = firingPolityId;
            DetectingRadarNodeId = detectingRadarNodeId;
            ObserverPolityId = observerPolityId;
            BatteryXCm = batteryXCm;
            BatteryZCm = batteryZCm;
            SignatureBp = signatureBp;
            DetectedAtTick = detectedAtTick;
            ExpiresAtTick = expiresAtTick;
        }
    }

    public readonly struct FireSupportResult
    {
        public readonly bool Fired;
        public readonly FireSupportRejectReason RejectReason;
        public readonly long DistanceMeters;
        public readonly int MunitionsConsumed;
        public readonly int RemainingMunitions;
        public readonly int CooldownSetTicks;
        public readonly int CounterBatterySignatureBp;
        public readonly long ExposedUntilTick;
        public readonly bool DetectedByCounterBatteryRadar;
        public readonly uint DetectingRadarNodeId;
        public readonly AirThreatKind EmittedThreatKind;
        public readonly int ProjectilesLaunched;

        public FireSupportResult(
            bool fired,
            FireSupportRejectReason rejectReason,
            long distanceMeters,
            int munitionsConsumed,
            int remainingMunitions,
            int cooldownSetTicks,
            int counterBatterySignatureBp,
            long exposedUntilTick,
            bool detectedByCounterBatteryRadar,
            uint detectingRadarNodeId,
            AirThreatKind emittedThreatKind,
            int projectilesLaunched)
        {
            Fired = fired;
            RejectReason = rejectReason;
            DistanceMeters = distanceMeters;
            MunitionsConsumed = munitionsConsumed;
            RemainingMunitions = remainingMunitions;
            CooldownSetTicks = cooldownSetTicks;
            CounterBatterySignatureBp = counterBatterySignatureBp;
            ExposedUntilTick = exposedUntilTick;
            DetectedByCounterBatteryRadar = detectedByCounterBatteryRadar;
            DetectingRadarNodeId = detectingRadarNodeId;
            EmittedThreatKind = emittedThreatKind;
            ProjectilesLaunched = projectilesLaunched;
        }
    }

    public sealed class FireSupportSalvoResolution
    {
        public FireSupportResult FireResult { get; set; }
        public int InterceptedCount { get; set; }
        public int LeakerImpactCount { get; set; }
        public List<IadsInterceptResolution> InterceptResolutions { get; } = new List<IadsInterceptResolution>();
    }

    /// <summary>
    /// Host-neutral Offensive Fire Support engine covering SpgArtillery (155mm),
    /// MlrsRocket (HIMARS/MLRS), TacticalMissilePad (cruise/ballistic), and
    /// LoiteringMunitionComplex with strict range/min-range, cooldown, ammo draw,
    /// WCON gating, and counter-battery radar signature exposure.
    /// </summary>
    public sealed class FireSupportEngine
    {
        private readonly Dictionary<uint, FireSupportBattery> _batteries = new Dictionary<uint, FireSupportBattery>();
        private readonly List<FireSupportBattery> _orderedBatteries = new List<FireSupportBattery>();
        private readonly List<CounterBatteryTrack> _counterBatteryTracks = new List<CounterBatteryTrack>();

        public int BatteryCount { get { return _orderedBatteries.Count; } }
        public IReadOnlyList<CounterBatteryTrack> ActiveCounterBatteryTracks { get { return _counterBatteryTracks; } }

        public FireSupportBattery RegisterBattery(
            uint batteryId,
            uint polityId,
            FireSupportKind kind,
            long xCm,
            long zCm,
            int munitions = -1,
            int munitionsPerSalvo = -1,
            int cooldownTicks = -1,
            long minRangeMeters = -1L,
            long maxRangeMeters = -1L,
            WeaponsControlOrder wcon = WeaponsControlOrder.WeaponsFree)
        {
            if (batteryId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(batteryId), "BatteryId must be non-zero.");
            }

            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (_batteries.ContainsKey(batteryId))
            {
                throw new InvalidOperationException("Duplicate FireSupportBattery BatteryId " + batteryId + ".");
            }

            long resolvedMin = minRangeMeters >= 0L ? minRangeMeters : GetDefaultMinRangeMeters(kind);
            long resolvedMax = maxRangeMeters >= 0L ? maxRangeMeters : GetDefaultMaxRangeMeters(kind);
            if (resolvedMin < 0L || resolvedMax <= resolvedMin)
            {
                throw new ArgumentOutOfRangeException(nameof(maxRangeMeters), "MaxRangeMeters must exceed MinRangeMeters >= 0.");
            }

            int resolvedSalvo = munitionsPerSalvo > 0 ? munitionsPerSalvo : GetDefaultSalvoSize(kind);
            int resolvedMunitions = munitions >= 0 ? munitions : resolvedSalvo * 4;
            int resolvedCooldown = cooldownTicks >= 0 ? cooldownTicks : GetDefaultCooldownTicks(kind);

            var battery = new FireSupportBattery
            {
                BatteryId = batteryId,
                PolityId = polityId,
                Kind = kind,
                XCm = xCm,
                ZCm = zCm,
                MinRangeMeters = resolvedMin,
                MaxRangeMeters = resolvedMax,
                Munitions = resolvedMunitions,
                MunitionsPerSalvo = resolvedSalvo,
                CooldownTicks = resolvedCooldown,
                CooldownRemainingTicks = 0,
                BaseAccuracyBp = GetDefaultAccuracyBp(kind),
                CounterBatterySignatureBp = GetDefaultSignatureBp(kind),
                SignatureDurationTicks = GetDefaultSignatureDurationTicks(kind),
                ExposedUntilTick = -1L,
                Wcon = wcon
            };

            _batteries[batteryId] = battery;
            _orderedBatteries.Add(battery);
            _orderedBatteries.Sort((a, b) => a.BatteryId.CompareTo(b.BatteryId));
            return battery;
        }

        public FireSupportBattery GetBattery(uint batteryId)
        {
            if (!_batteries.TryGetValue(batteryId, out FireSupportBattery battery))
            {
                throw new KeyNotFoundException("Unknown FireSupportBattery " + batteryId + ".");
            }

            return battery;
        }

        public void SetBatteryWcon(uint batteryId, WeaponsControlOrder wcon)
        {
            GetBattery(batteryId).Wcon = wcon;
        }

        public void ResupplyBattery(uint batteryId, int munitions)
        {
            if (munitions < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(munitions), "Resupply munitions must be non-negative.");
            }

            GetBattery(batteryId).Munitions += munitions;
        }

        public void StepTick(long currentTick)
        {
            if (currentTick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(currentTick), "CurrentTick must be non-negative.");
            }

            for (int i = 0; i < _orderedBatteries.Count; i++)
            {
                FireSupportBattery b = _orderedBatteries[i];
                if (b.CooldownRemainingTicks > 0)
                {
                    b.CooldownRemainingTicks--;
                }
            }

            for (int i = _counterBatteryTracks.Count - 1; i >= 0; i--)
            {
                if (_counterBatteryTracks[i].ExpiresAtTick <= currentTick)
                {
                    _counterBatteryTracks.RemoveAt(i);
                }
            }
        }

        public FireSupportResult TryFire(
            FireSupportRequest request,
            long currentTick,
            LayeredIadsEngine defenderIads = null)
        {
            if (currentTick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(currentTick), "CurrentTick must be non-negative.");
            }

            FireSupportBattery battery = GetBattery(request.BatteryId);
            long distM = LayeredIadsEngine.ComputeDistanceMeters(
                battery.XCm, battery.ZCm, request.TargetXCm, request.TargetZCm);
            AirThreatKind threatKind = MapToAirThreatKind(battery.Kind);

            if (request.TargetPolityId == 0u || request.TargetPolityId == battery.PolityId)
            {
                return Reject(FireSupportRejectReason.FriendlyFireRejected, distM, battery.Munitions, threatKind);
            }

            if (battery.Wcon == WeaponsControlOrder.WeaponsHold)
            {
                return Reject(FireSupportRejectReason.BlockedByWconHold, distM, battery.Munitions, threatKind);
            }

            if (battery.Wcon == WeaponsControlOrder.WeaponsTight && !request.TargetConfirmedHostile)
            {
                return Reject(FireSupportRejectReason.BlockedByWconTightUnconfirmed, distM, battery.Munitions, threatKind);
            }

            if (battery.CooldownRemainingTicks > 0)
            {
                return Reject(FireSupportRejectReason.OnCooldown, distM, battery.Munitions, threatKind);
            }

            if (battery.Munitions < battery.MunitionsPerSalvo)
            {
                return Reject(FireSupportRejectReason.OutOfAmmo, distM, battery.Munitions, threatKind);
            }

            if (distM < battery.MinRangeMeters)
            {
                return Reject(FireSupportRejectReason.BelowMinRange, distM, battery.Munitions, threatKind);
            }

            if (distM > battery.MaxRangeMeters)
            {
                return Reject(FireSupportRejectReason.OutOfRange, distM, battery.Munitions, threatKind);
            }

            battery.Munitions -= battery.MunitionsPerSalvo;
            battery.CooldownRemainingTicks = battery.CooldownTicks;
            long exposedUntil = currentTick + battery.SignatureDurationTicks;
            battery.ExposedUntilTick = exposedUntil;

            bool detectedByCb = false;
            uint detectingRadarId = 0u;
            if (defenderIads != null)
            {
                var signatureProbe = new IncomingAirThreat(
                    battery.BatteryId,
                    battery.PolityId,
                    threatKind,
                    battery.XCm,
                    battery.ZCm);
                EarlyWarningDetectionReport cbDetect = defenderIads.DetectThreatWithEarlyWarning(
                    request.TargetPolityId,
                    in signatureProbe);
                if (cbDetect.Detected)
                {
                    detectedByCb = true;
                    detectingRadarId = cbDetect.DetectingRadarNodeId;
                    _counterBatteryTracks.Add(new CounterBatteryTrack(
                        battery.BatteryId,
                        battery.PolityId,
                        detectingRadarId,
                        request.TargetPolityId,
                        battery.XCm,
                        battery.ZCm,
                        battery.CounterBatterySignatureBp,
                        currentTick,
                        exposedUntil));
                }
            }

            int projectiles = battery.MunitionsPerSalvo;
            return new FireSupportResult(
                true,
                FireSupportRejectReason.None,
                distM,
                battery.MunitionsPerSalvo,
                battery.Munitions,
                battery.CooldownTicks,
                battery.CounterBatterySignatureBp,
                exposedUntil,
                detectedByCb,
                detectingRadarId,
                threatKind,
                projectiles);
        }

        public FireSupportSalvoResolution ResolveFireSalvoAgainstIads(
            FireSupportRequest request,
            long currentTick,
            LayeredIadsEngine defenderIads,
            uint baseThreatId = 1000u)
        {
            if (defenderIads == null)
            {
                throw new ArgumentNullException(nameof(defenderIads));
            }

            if (baseThreatId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(baseThreatId), "BaseThreatId must be non-zero.");
            }

            FireSupportBattery battery = GetBattery(request.BatteryId);
            FireSupportResult fireResult = TryFire(request, currentTick, defenderIads);
            var summary = new FireSupportSalvoResolution
            {
                FireResult = fireResult
            };

            if (!fireResult.Fired)
            {
                return summary;
            }

            for (int i = 0; i < fireResult.ProjectilesLaunched; i++)
            {
                var threat = new IncomingAirThreat(
                    baseThreatId + (uint)i,
                    battery.PolityId,
                    fireResult.EmittedThreatKind,
                    request.TargetXCm,
                    request.TargetZCm,
                    GetNominalFlightAltitudeMeters(battery.Kind),
                    true,
                    battery.BaseAccuracyBp);

                IadsInterceptResolution iadsRes = defenderIads.ResolveThreatEngagement(
                    request.TargetPolityId,
                    threat,
                    currentTick);
                summary.InterceptResolutions.Add(iadsRes);

                if (iadsRes.Outcome == IadsEngagementOutcome.Intercepted)
                {
                    summary.InterceptedCount++;
                }
                else
                {
                    summary.LeakerImpactCount++;
                }
            }

            return summary;
        }

        private static FireSupportResult Reject(
            FireSupportRejectReason reason,
            long distM,
            int remainingMunitions,
            AirThreatKind threatKind)
        {
            return new FireSupportResult(
                false,
                reason,
                distM,
                0,
                remainingMunitions,
                0,
                0,
                -1L,
                false,
                0u,
                threatKind,
                0);
        }

        private static AirThreatKind MapToAirThreatKind(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                case FireSupportKind.MlrsRocket:
                    return AirThreatKind.ArtilleryRocket;
                case FireSupportKind.TacticalMissilePad:
                    return AirThreatKind.BallisticMissile;
                case FireSupportKind.LoiteringMunitionComplex:
                    return AirThreatKind.LoiteringMunition;
                default:
                    return AirThreatKind.ArtilleryRocket;
            }
        }

        private static long GetNominalFlightAltitudeMeters(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.TacticalMissilePad:
                    return 8000L;
                case FireSupportKind.MlrsRocket:
                    return 2500L;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 300L;
                default:
                    return 1200L;
            }
        }

        private static long GetDefaultMinRangeMeters(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 400L;
                case FireSupportKind.MlrsRocket:
                    return 800L;
                case FireSupportKind.TacticalMissilePad:
                    return 1500L;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 500L;
                default:
                    return 400L;
            }
        }

        private static long GetDefaultMaxRangeMeters(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 3200L;
                case FireSupportKind.MlrsRocket:
                    return 4500L;
                case FireSupportKind.TacticalMissilePad:
                    return 12000L;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 3500L;
                default:
                    return 3000L;
            }
        }

        private static int GetDefaultSalvoSize(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 4;
                case FireSupportKind.MlrsRocket:
                    return 6;
                case FireSupportKind.TacticalMissilePad:
                    return 1;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 2;
                default:
                    return 1;
            }
        }

        private static int GetDefaultCooldownTicks(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 3;
                case FireSupportKind.MlrsRocket:
                    return 5;
                case FireSupportKind.TacticalMissilePad:
                    return 8;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 4;
                default:
                    return 3;
            }
        }

        private static int GetDefaultAccuracyBp(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 7500;
                case FireSupportKind.MlrsRocket:
                    return 8000;
                case FireSupportKind.TacticalMissilePad:
                    return 9200;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 8800;
                default:
                    return 7500;
            }
        }

        private static int GetDefaultSignatureBp(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 7500;
                case FireSupportKind.MlrsRocket:
                    return 9000;
                case FireSupportKind.TacticalMissilePad:
                    return 9500;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 3500;
                default:
                    return 7000;
            }
        }

        private static int GetDefaultSignatureDurationTicks(FireSupportKind kind)
        {
            switch (kind)
            {
                case FireSupportKind.SpgArtillery:
                    return 4;
                case FireSupportKind.MlrsRocket:
                    return 5;
                case FireSupportKind.TacticalMissilePad:
                    return 6;
                case FireSupportKind.LoiteringMunitionComplex:
                    return 3;
                default:
                    return 4;
            }
        }
    }
}
