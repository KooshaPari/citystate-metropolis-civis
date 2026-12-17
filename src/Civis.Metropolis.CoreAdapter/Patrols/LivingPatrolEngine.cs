using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter.Economy;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Naval;

namespace Civis.Metropolis.CoreAdapter.Patrols
{
    public enum PatrolDomain : byte
    {
        Infantry = 0,
        Vehicle = 1,
        Air = 2,
        Naval = 3
    }

    public enum PatrolEntityKind : byte
    {
        InfantryFireteam = 0,
        Mrap = 1,
        Ifv = 2,
        Mbt = 3,
        SupplyTruck = 4,
        CapFighter = 5,
        ReconUav = 6,
        AttackHelicopter = 7,
        PatrolBoat = 8
    }

    public enum PatrolOperationalMode : byte
    {
        Peace = 0,
        War = 1
    }

    public enum PatrolAnchorKind : byte
    {
        Barracks = 0,
        GuardTower = 1,
        PerimeterWall = 2,
        BorderCheckpoint = 3,
        CommandHq = 4,
        SupplyDepot = 5,
        MotorPool = 6,
        Fob = 7,
        Airbase = 8,
        Helipad = 9,
        RadarSite = 10,
        ContestedBorder = 11,
        NavalPier = 12
    }

    public enum AirOrbitShape : byte
    {
        Racetrack = 0,
        Figure8 = 1
    }

    public enum PatrolAllocationStatus : byte
    {
        Allocated = 0,
        AllocatedViaEviction = 1,
        RejectedPoolFull = 2,
        RejectedInvalidRoute = 3,
        RejectedNonNavigableWater = 4
    }

    /// <summary>
    /// Deterministic integer/fixed-point waypoint defining a ground or naval patrol leg.
    /// Positions are in centimeters (X, Y=elevation/AGL, Z).
    /// </summary>
    public readonly struct PatrolWaypoint
    {
        public readonly long XCm;
        public readonly long YCm;
        public readonly long ZCm;
        public readonly PatrolAnchorKind AnchorKind;
        public readonly int PauseMs;
        public readonly string RoadEdgeId;

        public PatrolWaypoint(
            long xCm,
            long yCm,
            long zCm,
            PatrolAnchorKind anchorKind = PatrolAnchorKind.PerimeterWall,
            int pauseMs = 0,
            string roadEdgeId = null)
        {
            if (pauseMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pauseMs), "PauseMs must be non-negative.");
            }

            XCm = xCm;
            YCm = yCm;
            ZCm = zCm;
            AnchorKind = anchorKind;
            PauseMs = pauseMs;
            RoadEdgeId = roadEdgeId ?? string.Empty;
        }
    }

    /// <summary>
    /// Compact GPU-instancing transform struct ready for Graphics.RenderMeshInstanced
    /// without any per-frame heap allocations.
    /// </summary>
    public readonly struct PatrolRenderTransform
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;
        public readonly float YawRad;
        public readonly float BankRad;
        public readonly PatrolEntityKind EntityKind;
        public readonly uint PolityId;
        public readonly bool ActiveAlert;

        public PatrolRenderTransform(
            float x,
            float y,
            float z,
            float yawRad,
            float bankRad,
            PatrolEntityKind entityKind,
            uint polityId,
            bool activeAlert)
        {
            X = x;
            Y = y;
            Z = z;
            YawRad = yawRad;
            BankRad = bankRad;
            EntityKind = entityKind;
            PolityId = polityId;
            ActiveAlert = activeAlert;
        }
    }

    /// <summary>Outcome of attempting to allocate a patrol slot in the 250-entity fixed pool.</summary>
    public readonly struct PatrolAllocationResult
    {
        public readonly PatrolAllocationStatus Status;
        public readonly uint AssignedPatrolId;
        public readonly uint EvictedPatrolId;

        public PatrolAllocationResult(
            PatrolAllocationStatus status,
            uint assignedPatrolId,
            uint evictedPatrolId)
        {
            Status = status;
            AssignedPatrolId = assignedPatrolId;
            EvictedPatrolId = evictedPatrolId;
        }
    }

    /// <summary>Read-only deterministic telemetry snapshot of one active patrol.</summary>
    public readonly struct PatrolSnapshot
    {
        public readonly uint PatrolId;
        public readonly uint PolityId;
        public readonly PatrolDomain Domain;
        public readonly PatrolEntityKind EntityKind;
        public readonly int RouteId;
        public readonly int Priority;
        public readonly long XCm;
        public readonly long YCm;
        public readonly long ZCm;
        public readonly int YawRadE4;
        public readonly int BankRadE4;
        public readonly int EffectiveSpeedCmPerSec;
        public readonly int CurrentWaypointIndex;
        public readonly int PauseRemainingMs;
        public readonly bool ActiveAlert;
        public readonly PatrolOperationalMode Mode;

        public PatrolSnapshot(
            uint patrolId,
            uint polityId,
            PatrolDomain domain,
            PatrolEntityKind entityKind,
            int routeId,
            int priority,
            long xCm,
            long yCm,
            long zCm,
            int yawRadE4,
            int bankRadE4,
            int effectiveSpeedCmPerSec,
            int currentWaypointIndex,
            int pauseRemainingMs,
            bool activeAlert,
            PatrolOperationalMode mode)
        {
            PatrolId = patrolId;
            PolityId = polityId;
            Domain = domain;
            EntityKind = entityKind;
            RouteId = routeId;
            Priority = priority;
            XCm = xCm;
            YCm = yCm;
            ZCm = zCm;
            YawRadE4 = yawRadE4;
            BankRadE4 = bankRadE4;
            EffectiveSpeedCmPerSec = effectiveSpeedCmPerSec;
            CurrentWaypointIndex = currentWaypointIndex;
            PauseRemainingMs = pauseRemainingMs;
            ActiveAlert = activeAlert;
            Mode = mode;
        }
    }

    /// <summary>
    /// Deterministic integer/fixed-point trigonometry and square-root helpers.
    /// Angles are scaled by 1e4 (10000 = 1.0 radian, Pi = 31416).
    /// Zero System.Math floating-point drift across architectures.
    /// </summary>
    public static class FixedPatrolMath
    {
        public const int AngleScale = 10000;
        public const int PiE4 = 31416;
        public const int TwoPiE4 = 62832;
        public const int HalfPiE4 = 15708;
        public const int MaxBankRadE4 = 7854; // ~45 degrees

        public static long SqrtLong(long value)
        {
            if (value <= 0L)
            {
                return 0L;
            }

            if (value < 2L)
            {
                return value;
            }

            long x = value;
            long y = (x + 1L) >> 1;
            while (y < x)
            {
                x = y;
                y = (x + value / x) >> 1;
            }

            return x;
        }

        public static int NormalizeAngleRadE4(int angleRadE4)
        {
            int a = angleRadE4 % TwoPiE4;
            if (a > PiE4)
            {
                a -= TwoPiE4;
            }
            else if (a < -PiE4)
            {
                a += TwoPiE4;
            }

            return a;
        }

        /// <summary>
        /// Integer Bhaskara-I sine/cosine scaled by 10000 (-10000..10000).
        /// Exact at 0, pi/2, pi and within 0.0016 across the full circle.
        /// </summary>
        public static void SinCosE4(int angleRadE4, out int sinE4, out int cosE4)
        {
            sinE4 = SinOnlyE4(angleRadE4);
            cosE4 = SinOnlyE4(angleRadE4 + HalfPiE4);
        }

        /// <summary>
        /// Deterministic integer atan2(y, x) returning [-PiE4, +PiE4].
        /// </summary>
        public static int Atan2RadE4(long y, long x)
        {
            if (x == 0L && y == 0L)
            {
                return 0;
            }

            long ax = x < 0L ? -x : x;
            long ay = y < 0L ? -y : y;
            int baseAngle;

            if (ax >= ay)
            {
                long u = (ay * 10000L) / ax;
                baseAngle = AtanUnitE4(u);
            }
            else
            {
                long u = (ax * 10000L) / ay;
                baseAngle = HalfPiE4 - AtanUnitE4(u);
            }

            if (x >= 0L)
            {
                return y >= 0L ? baseAngle : -baseAngle;
            }

            return y >= 0L ? (PiE4 - baseAngle) : -(PiE4 - baseAngle);
        }

        private static int AtanUnitE4(long u)
        {
            // u in [0, 10000]: atan(u) ~= (pi/4)*u + 0.273*u*(1-u)
            long linear = (7854L * u) / 10000L;
            long quad = (2730L * u * (10000L - u)) / 100000000L;
            return (int)(linear + quad);
        }

        private static int SinOnlyE4(int angleRadE4)
        {
            int a = NormalizeAngleRadE4(angleRadE4);
            bool negate = false;
            if (a < 0)
            {
                a = -a;
                negate = true;
            }

            long p = (long)a * (PiE4 - a);
            long num = 16L * p * 10000L;
            long den = 5L * PiE4 * PiE4 - 4L * p;
            int val = den <= 0L ? 0 : (int)(num / den);
            return negate ? -val : val;
        }
    }

    /// <summary>
    /// Host-neutral, zero-GC-friendly living ambient military patrol simulation.
    /// Maintains a pre-allocated pool capped strictly at MaxAmbientPatrols = 250 across
    /// Infantry, Vehicle, Air, and Naval domains in both Peace and War, emitting compact
    /// PatrolRenderTransform structs ready for Graphics.RenderMeshInstanced.
    /// </summary>
    public sealed class LivingPatrolEngine
    {
        public const int MaxAmbientPatrols = 250;
        public const int MaxRoutes = 256;
        public const int MaxWaypointsPerRoute = 16;
        public const int MaxRoadEdges = 1024;
        public const int MinCongestedSpeedBp = 2000;
        public const int MaxCongestionSlowdownBp = 8000;

        public const long HeloMinAltitudeCm = 4500L;
        public const long HeloMaxAltitudeCm = 7500L;
        public const long HeloDefaultAltitudeCm = 6000L;

        public const long ReconUavMinAltitudeCm = 11000L;
        public const long ReconUavMaxAltitudeCm = 15000L;
        public const long ReconUavDefaultAltitudeCm = 13000L;

        public const long CapFighterMinAltitudeCm = 22000L;
        public const long CapFighterMaxAltitudeCm = 32000L;
        public const long CapFighterDefaultAltitudeCm = 27000L;

        public const long InfantryCullDistanceCm = 45000L;
        public const long VehicleBoatCullDistanceCm = 180000L;
        public const long AirCullDistanceCm = 450000L;

        private const long GravityCmPerSecSq = 981L;

        private struct RouteDefinition
        {
            public bool Active;
            public bool IsAirOrbit;
            public PatrolDomain Domain;
            public uint PolityId;
            public bool ClosedLoop;
            public int WaypointCount;

            // Air orbit parameters
            public PatrolAnchorKind AirAnchorKind;
            public AirOrbitShape OrbitShape;
            public long CenterXCm;
            public long CenterZCm;
            public long AltitudeAglCm;
            public long StraightLengthCm;
            public long TurnRadiusCm;
            public int OrientationYawRadE4;
            public long TotalPerimeterCm;
        }

        private struct RouteWaypointSlot
        {
            public long XCm;
            public long YCm;
            public long ZCm;
            public PatrolAnchorKind AnchorKind;
            public int PauseMs;
            public int RoadEdgeIndex;
        }

        private struct PatrolEntityState
        {
            public bool Active;
            public uint PatrolId;
            public uint PolityId;
            public PatrolDomain Domain;
            public PatrolEntityKind EntityKind;
            public int RouteId;
            public int BasePriority;
            public PatrolOperationalMode Mode;
            public bool ActiveAlert;

            public long XCm;
            public long YCm;
            public long ZCm;
            public int YawRadE4;
            public int BankRadE4;
            public int EffectiveSpeedCmPerSec;

            // Waypoint progression (Infantry / Vehicle / Naval)
            public int WaypointIndex;
            public int WaypointDirection; // +1 forward, -1 reverse on open routes
            public long SegmentTraveledCm;
            public int PauseRemainingMs;

            // Air orbit progression
            public long OrbitProgressCm;
            public long WavePhaseMs;
        }

        private readonly PatrolEntityState[] _pool = new PatrolEntityState[MaxAmbientPatrols];
        private readonly RouteDefinition[] _routes = new RouteDefinition[MaxRoutes];
        private readonly RouteWaypointSlot[] _routeWaypoints = new RouteWaypointSlot[MaxRoutes * MaxWaypointsPerRoute];

        private readonly Dictionary<string, int> _roadEdgeIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly int[] _roadCongestionBp = new int[MaxRoadEdges];
        private readonly bool[] _roadClosed = new bool[MaxRoadEdges];
        private int _nextRoadEdgeIndex;

        private WaterNavGrid _waterNavGrid;
        private uint _nextPatrolId = 1u;
        private int _activeCount;
        private int _routeCount;

        public int ActiveCount { get { return _activeCount; } }
        public int RouteCount { get { return _routeCount; } }
        public long SimulationTimeMs { get; private set; }
        public long TotalAllocated { get; private set; }
        public long TotalEvicted { get; private set; }
        public long TotalRejectedByCap { get; private set; }

        public void AttachWaterNavGrid(WaterNavGrid waterNavGrid)
        {
            _waterNavGrid = waterNavGrid;
        }

        public int RegisterRoadEdge(string edgeId)
        {
            if (string.IsNullOrWhiteSpace(edgeId))
            {
                throw new ArgumentException("Road edgeId must be non-empty.", nameof(edgeId));
            }

            if (_roadEdgeIndexById.TryGetValue(edgeId, out int existing))
            {
                return existing;
            }

            if (_nextRoadEdgeIndex >= MaxRoadEdges)
            {
                throw new InvalidOperationException("Exceeded MaxRoadEdges (" + MaxRoadEdges + ").");
            }

            int idx = _nextRoadEdgeIndex++;
            _roadEdgeIndexById[edgeId] = idx;
            _roadCongestionBp[idx] = 0;
            _roadClosed[idx] = false;
            return idx;
        }

        public void IngestTrafficUpdate(TrafficEdgeSample sample)
        {
            IngestTrafficUpdate(sample.EdgeId, sample.CongestionBp, sample.RoadClosed);
        }

        public void IngestTrafficUpdate(string edgeId, int congestionBp, bool roadClosed = false)
        {
            if (congestionBp < 0 || congestionBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(congestionBp),
                    "CongestionBp must be in 0..10000.");
            }

            int idx = RegisterRoadEdge(edgeId);
            _roadCongestionBp[idx] = congestionBp;
            _roadClosed[idx] = roadClosed;
        }

        public int GetRoadCongestionBp(string edgeId)
        {
            if (string.IsNullOrWhiteSpace(edgeId))
            {
                return 0;
            }

            return _roadEdgeIndexById.TryGetValue(edgeId, out int idx) ? _roadCongestionBp[idx] : 0;
        }

        /// <summary>
        /// Registers a deterministic ground (Infantry/Vehicle) or coastal (Naval) waypoint route.
        /// If a WaterNavGrid is attached, Naval routes validate every waypoint cell for PatrolCraft navigability.
        /// </summary>
        public int RegisterWaypointRoute(
            PatrolDomain domain,
            uint polityId,
            PatrolWaypoint[] waypoints,
            bool closedLoop = true)
        {
            if (domain == PatrolDomain.Air)
            {
                throw new ArgumentException("Use RegisterAirOrbitRoute for Air patrols.", nameof(domain));
            }

            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (waypoints == null || waypoints.Length < 2 || waypoints.Length > MaxWaypointsPerRoute)
            {
                throw new ArgumentException(
                    "Waypoints must contain 2.." + MaxWaypointsPerRoute + " points.",
                    nameof(waypoints));
            }

            if (_routeCount >= MaxRoutes)
            {
                throw new InvalidOperationException("Exceeded MaxRoutes (" + MaxRoutes + ").");
            }

            if (domain == PatrolDomain.Naval && _waterNavGrid != null)
            {
                for (int i = 0; i < waypoints.Length; i++)
                {
                    if (!IsWaterWaypointNavigable(waypoints[i].XCm, waypoints[i].ZCm))
                    {
                        throw new InvalidOperationException(
                            "Naval waypoint " + i + " is not navigable on attached WaterNavGrid.");
                    }
                }
            }

            int routeId = _routeCount++;
            _routes[routeId] = new RouteDefinition
            {
                Active = true,
                IsAirOrbit = false,
                Domain = domain,
                PolityId = polityId,
                ClosedLoop = closedLoop,
                WaypointCount = waypoints.Length
            };

            int baseOffset = routeId * MaxWaypointsPerRoute;
            for (int i = 0; i < waypoints.Length; i++)
            {
                PatrolWaypoint wp = waypoints[i];
                int edgeIdx = string.IsNullOrWhiteSpace(wp.RoadEdgeId) ? -1 : RegisterRoadEdge(wp.RoadEdgeId);
                _routeWaypoints[baseOffset + i] = new RouteWaypointSlot
                {
                    XCm = wp.XCm,
                    YCm = wp.YCm,
                    ZCm = wp.ZCm,
                    AnchorKind = wp.AnchorKind,
                    PauseMs = wp.PauseMs,
                    RoadEdgeIndex = edgeIdx
                };
            }

            return routeId;
        }

        public bool TryRegisterNavalRoute(
            uint polityId,
            PatrolWaypoint[] waypoints,
            out int routeId,
            bool closedLoop = true)
        {
            routeId = -1;
            if (waypoints == null || waypoints.Length < 2 || waypoints.Length > MaxWaypointsPerRoute || _routeCount >= MaxRoutes)
            {
                return false;
            }

            if (_waterNavGrid != null)
            {
                for (int i = 0; i < waypoints.Length; i++)
                {
                    if (!IsWaterWaypointNavigable(waypoints[i].XCm, waypoints[i].ZCm))
                    {
                        return false;
                    }
                }
            }

            routeId = RegisterWaypointRoute(PatrolDomain.Naval, polityId, waypoints, closedLoop);
            return true;
        }

        /// <summary>
        /// Registers a smooth banked racetrack or figure-8 air patrol orbit over an Airbase,
        /// Helipad, RadarSite, or ContestedBorder.
        /// </summary>
        public int RegisterAirOrbitRoute(
            uint polityId,
            PatrolAnchorKind anchorKind,
            AirOrbitShape orbitShape,
            long centerXCm,
            long centerZCm,
            long altitudeAglCm,
            long straightLengthCm,
            long turnRadiusCm,
            int orientationYawRadE4 = 0)
        {
            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (turnRadiusCm < 5000L)
            {
                throw new ArgumentOutOfRangeException(nameof(turnRadiusCm), "TurnRadiusCm must be >= 5000 cm (50m).");
            }

            if (straightLengthCm < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(straightLengthCm), "StraightLengthCm must be non-negative.");
            }

            if (altitudeAglCm <= 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(altitudeAglCm), "AltitudeAglCm must be positive.");
            }

            if (_routeCount >= MaxRoutes)
            {
                throw new InvalidOperationException("Exceeded MaxRoutes (" + MaxRoutes + ").");
            }

            // Perimeter in cm using fixed integer pi (31416 / 10000)
            long circleCircumferenceCm = (2L * FixedPatrolMath.PiE4 * turnRadiusCm) / FixedPatrolMath.AngleScale;
            long totalPerimeterCm = orbitShape == AirOrbitShape.Racetrack
                ? (2L * straightLengthCm + circleCircumferenceCm)
                : (2L * circleCircumferenceCm);

            if (totalPerimeterCm <= 0L)
            {
                totalPerimeterCm = circleCircumferenceCm;
            }

            int routeId = _routeCount++;
            _routes[routeId] = new RouteDefinition
            {
                Active = true,
                IsAirOrbit = true,
                Domain = PatrolDomain.Air,
                PolityId = polityId,
                AirAnchorKind = anchorKind,
                OrbitShape = orbitShape,
                CenterXCm = centerXCm,
                CenterZCm = centerZCm,
                AltitudeAglCm = altitudeAglCm,
                StraightLengthCm = straightLengthCm,
                TurnRadiusCm = turnRadiusCm,
                OrientationYawRadE4 = FixedPatrolMath.NormalizeAngleRadE4(orientationYawRadE4),
                TotalPerimeterCm = totalPerimeterCm
            };

            return routeId;
        }

        public PatrolAllocationResult SpawnPatrol(
            uint polityId,
            PatrolEntityKind entityKind,
            int routeId,
            PatrolOperationalMode mode = PatrolOperationalMode.Peace,
            bool activeAlert = false,
            int priorityOverride = -1)
        {
            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (routeId < 0 || routeId >= _routeCount || !_routes[routeId].Active)
            {
                return new PatrolAllocationResult(PatrolAllocationStatus.RejectedInvalidRoute, 0u, 0u);
            }

            RouteDefinition route = _routes[routeId];
            PatrolDomain expectedDomain = GetDomainForKind(entityKind);
            if (route.Domain != expectedDomain || route.PolityId != polityId)
            {
                return new PatrolAllocationResult(PatrolAllocationStatus.RejectedInvalidRoute, 0u, 0u);
            }

            if (expectedDomain == PatrolDomain.Naval && _waterNavGrid != null)
            {
                int baseOff = routeId * MaxWaypointsPerRoute;
                for (int i = 0; i < route.WaypointCount; i++)
                {
                    RouteWaypointSlot wp = _routeWaypoints[baseOff + i];
                    if (!IsWaterWaypointNavigable(wp.XCm, wp.ZCm))
                    {
                        return new PatrolAllocationResult(PatrolAllocationStatus.RejectedNonNavigableWater, 0u, 0u);
                    }
                }
            }

            int basePriority = priorityOverride >= 0 ? priorityOverride : GetDefaultBasePriority(entityKind);
            int incomingEffectivePriority = ComputeEffectivePriority(basePriority, mode, activeAlert);

            int slotIndex = FindFreeSlotIndex();
            uint evictedId = 0u;
            PatrolAllocationStatus status = PatrolAllocationStatus.Allocated;

            if (slotIndex < 0)
            {
                int victimIndex = FindLowestPriorityEvictionIndex(incomingEffectivePriority);
                if (victimIndex < 0)
                {
                    TotalRejectedByCap++;
                    return new PatrolAllocationResult(PatrolAllocationStatus.RejectedPoolFull, 0u, 0u);
                }

                evictedId = _pool[victimIndex].PatrolId;
                slotIndex = victimIndex;
                status = PatrolAllocationStatus.AllocatedViaEviction;
                TotalEvicted++;
            }
            else
            {
                _activeCount++;
            }

            uint assignedId = _nextPatrolId++;
            var state = new PatrolEntityState
            {
                Active = true,
                PatrolId = assignedId,
                PolityId = polityId,
                Domain = expectedDomain,
                EntityKind = entityKind,
                RouteId = routeId,
                BasePriority = basePriority,
                Mode = mode,
                ActiveAlert = activeAlert,
                WaypointIndex = 0,
                WaypointDirection = 1,
                SegmentTraveledCm = 0L,
                PauseRemainingMs = 0,
                OrbitProgressCm = 0L,
                WavePhaseMs = 0L
            };

            InitializePatrolKinematics(ref state, in route);
            _pool[slotIndex] = state;
            TotalAllocated++;

            return new PatrolAllocationResult(status, assignedId, evictedId);
        }

        public bool DespawnPatrol(uint patrolId)
        {
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (_pool[i].Active && _pool[i].PatrolId == patrolId)
                {
                    _pool[i] = default;
                    _activeCount--;
                    return true;
                }
            }

            return false;
        }

        public void SetPolityMode(uint polityId, PatrolOperationalMode mode, bool activeAlert)
        {
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (_pool[i].Active && _pool[i].PolityId == polityId)
                {
                    _pool[i].Mode = mode;
                    _pool[i].ActiveAlert = activeAlert;
                    if (mode == PatrolOperationalMode.War || activeAlert)
                    {
                        _pool[i].PauseRemainingMs = 0;
                    }
                }
            }
        }

        public bool SetPatrolAlert(uint patrolId, bool activeAlert)
        {
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (_pool[i].Active && _pool[i].PatrolId == patrolId)
                {
                    _pool[i].ActiveAlert = activeAlert;
                    if (activeAlert)
                    {
                        _pool[i].PauseRemainingMs = 0;
                    }

                    return true;
                }
            }

            return false;
        }

        public int CountByDomain(PatrolDomain domain)
        {
            int count = 0;
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (_pool[i].Active && _pool[i].Domain == domain)
                {
                    count++;
                }
            }

            return count;
        }

        public bool TryGetPatrolSnapshot(uint patrolId, out PatrolSnapshot snapshot)
        {
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (_pool[i].Active && _pool[i].PatrolId == patrolId)
                {
                    PatrolEntityState s = _pool[i];
                    snapshot = new PatrolSnapshot(
                        s.PatrolId,
                        s.PolityId,
                        s.Domain,
                        s.EntityKind,
                        s.RouteId,
                        ComputeEffectivePriority(s.BasePriority, s.Mode, s.ActiveAlert),
                        s.XCm,
                        s.YCm,
                        s.ZCm,
                        s.YawRadE4,
                        s.BankRadE4,
                        s.EffectiveSpeedCmPerSec,
                        s.WaypointIndex,
                        s.PauseRemainingMs,
                        s.ActiveAlert,
                        s.Mode);
                    return true;
                }
            }

            snapshot = default;
            return false;
        }

        /// <summary>
        /// Advances all active patrols deterministically by deltaTimeMs with zero heap allocations.
        /// </summary>
        public void Step(int deltaTimeMs)
        {
            if (deltaTimeMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(deltaTimeMs), "deltaTimeMs must be positive.");
            }

            SimulationTimeMs += deltaTimeMs;

            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (!_pool[i].Active)
                {
                    continue;
                }

                RouteDefinition route = _routes[_pool[i].RouteId];
                if (route.IsAirOrbit)
                {
                    StepAirPatrol(ref _pool[i], in route, deltaTimeMs);
                }
                else
                {
                    StepWaypointPatrol(ref _pool[i], in route, deltaTimeMs);
                }
            }
        }

        /// <summary>
        /// Writes compact PatrolRenderTransform structs into caller's pre-allocated array
        /// without any heap allocations.
        /// </summary>
        public int EmitRenderTransforms(
            PatrolRenderTransform[] destination,
            bool applyDistanceCull = false,
            long cameraXCm = 0L,
            long cameraYCm = 0L,
            long cameraZCm = 0L)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            int maxOut = destination.Length;
            int written = 0;

            for (int i = 0; i < MaxAmbientPatrols && written < maxOut; i++)
            {
                if (!_pool[i].Active)
                {
                    continue;
                }

                PatrolEntityState s = _pool[i];
                if (applyDistanceCull && IsCulledByCameraDistance(in s, cameraXCm, cameraYCm, cameraZCm))
                {
                    continue;
                }

                destination[written++] = new PatrolRenderTransform(
                    s.XCm * 0.01f,
                    s.YCm * 0.01f,
                    s.ZCm * 0.01f,
                    s.YawRadE4 * 0.0001f,
                    s.BankRadE4 * 0.0001f,
                    s.EntityKind,
                    s.PolityId,
                    s.ActiveAlert);
            }

            return written;
        }

        public static PatrolDomain GetDomainForKind(PatrolEntityKind kind)
        {
            switch (kind)
            {
                case PatrolEntityKind.InfantryFireteam:
                    return PatrolDomain.Infantry;
                case PatrolEntityKind.Mrap:
                case PatrolEntityKind.Ifv:
                case PatrolEntityKind.Mbt:
                case PatrolEntityKind.SupplyTruck:
                    return PatrolDomain.Vehicle;
                case PatrolEntityKind.CapFighter:
                case PatrolEntityKind.ReconUav:
                case PatrolEntityKind.AttackHelicopter:
                    return PatrolDomain.Air;
                case PatrolEntityKind.PatrolBoat:
                    return PatrolDomain.Naval;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), "Unknown PatrolEntityKind.");
            }
        }

        public static long ClampAltitudeForAirKind(PatrolEntityKind kind, long requestedAltitudeAglCm)
        {
            switch (kind)
            {
                case PatrolEntityKind.AttackHelicopter:
                    return ClampLong(requestedAltitudeAglCm, HeloMinAltitudeCm, HeloMaxAltitudeCm);
                case PatrolEntityKind.ReconUav:
                    return ClampLong(requestedAltitudeAglCm, ReconUavMinAltitudeCm, ReconUavMaxAltitudeCm);
                case PatrolEntityKind.CapFighter:
                    return ClampLong(requestedAltitudeAglCm, CapFighterMinAltitudeCm, CapFighterMaxAltitudeCm);
                default:
                    return requestedAltitudeAglCm;
            }
        }

        private void InitializePatrolKinematics(ref PatrolEntityState state, in RouteDefinition route)
        {
            if (route.IsAirOrbit)
            {
                state.YCm = ClampAltitudeForAirKind(state.EntityKind, route.AltitudeAglCm);
                int baseSpeed = GetBaseSpeedCmPerSec(state.EntityKind, state.Mode, state.ActiveAlert);
                EvaluateAirOrbitPose(ref state, in route, baseSpeed);
                state.EffectiveSpeedCmPerSec = baseSpeed;
                return;
            }

            int baseOff = state.RouteId * MaxWaypointsPerRoute;
            RouteWaypointSlot startWp = _routeWaypoints[baseOff];
            RouteWaypointSlot nextWp = _routeWaypoints[baseOff + 1];
            state.XCm = startWp.XCm;
            state.YCm = startWp.YCm;
            state.ZCm = startWp.ZCm;
            state.YawRadE4 = FixedPatrolMath.Atan2RadE4(nextWp.ZCm - startWp.ZCm, nextWp.XCm - startWp.XCm);
            state.BankRadE4 = 0;
            state.EffectiveSpeedCmPerSec = ComputeEffectiveGroundNavalSpeed(in state, in startWp);
        }

        private void StepWaypointPatrol(ref PatrolEntityState state, in RouteDefinition route, int deltaTimeMs)
        {
            if (state.PauseRemainingMs > 0)
            {
                if (deltaTimeMs < state.PauseRemainingMs)
                {
                    state.PauseRemainingMs -= deltaTimeMs;
                    state.EffectiveSpeedCmPerSec = 0;
                    return;
                }

                deltaTimeMs -= state.PauseRemainingMs;
                state.PauseRemainingMs = 0;
                if (deltaTimeMs <= 0)
                {
                    return;
                }
            }

            int baseOff = state.RouteId * MaxWaypointsPerRoute;
            int wpCount = route.WaypointCount;
            int currIdx = state.WaypointIndex;
            int nextIdx = GetNextWaypointIndex(currIdx, state.WaypointDirection, wpCount, route.ClosedLoop);

            RouteWaypointSlot fromWp = _routeWaypoints[baseOff + currIdx];
            RouteWaypointSlot toWp = _routeWaypoints[baseOff + nextIdx];

            int speedCmPerSec = ComputeEffectiveGroundNavalSpeed(in state, in fromWp);
            state.EffectiveSpeedCmPerSec = speedCmPerSec;

            long moveBudgetCm = ((long)speedCmPerSec * deltaTimeMs) / 1000L;
            if (moveBudgetCm <= 0L)
            {
                if (state.Domain == PatrolDomain.Naval)
                {
                    UpdateNavalWaveBob(ref state, deltaTimeMs);
                }

                return;
            }

            int guardLoops = 0;
            while (moveBudgetCm > 0L && guardLoops++ < 32)
            {
                currIdx = state.WaypointIndex;
                nextIdx = GetNextWaypointIndex(currIdx, state.WaypointDirection, wpCount, route.ClosedLoop);
                fromWp = _routeWaypoints[baseOff + currIdx];
                toWp = _routeWaypoints[baseOff + nextIdx];

                long dx = toWp.XCm - fromWp.XCm;
                long dy = toWp.YCm - fromWp.YCm;
                long dz = toWp.ZCm - fromWp.ZCm;
                long segLenCm = FixedPatrolMath.SqrtLong(dx * dx + dz * dz);

                if (segLenCm <= 0L)
                {
                    AdvanceWaypoint(ref state, in route, nextIdx);
                    continue;
                }

                speedCmPerSec = ComputeEffectiveGroundNavalSpeed(in state, in fromWp);
                state.EffectiveSpeedCmPerSec = speedCmPerSec;
                if (speedCmPerSec <= 0)
                {
                    break;
                }

                long remainingOnSegCm = segLenCm - state.SegmentTraveledCm;
                if (moveBudgetCm < remainingOnSegCm)
                {
                    state.SegmentTraveledCm += moveBudgetCm;
                    moveBudgetCm = 0L;

                    state.XCm = fromWp.XCm + (dx * state.SegmentTraveledCm) / segLenCm;
                    state.YCm = fromWp.YCm + (dy * state.SegmentTraveledCm) / segLenCm;
                    state.ZCm = fromWp.ZCm + (dz * state.SegmentTraveledCm) / segLenCm;
                    state.YawRadE4 = FixedPatrolMath.Atan2RadE4(dz, dx);
                    state.BankRadE4 = 0;
                }
                else
                {
                    moveBudgetCm -= remainingOnSegCm;
                    state.XCm = toWp.XCm;
                    state.YCm = toWp.YCm;
                    state.ZCm = toWp.ZCm;
                    state.YawRadE4 = FixedPatrolMath.Atan2RadE4(dz, dx);
                    state.BankRadE4 = 0;
                    AdvanceWaypoint(ref state, in route, nextIdx);

                    // Peace-time guard-tower / checkpoint dwell pause
                    if (state.Mode == PatrolOperationalMode.Peace && !state.ActiveAlert && toWp.PauseMs > 0)
                    {
                        state.PauseRemainingMs = toWp.PauseMs;
                        state.EffectiveSpeedCmPerSec = 0;
                        break;
                    }
                }
            }

            if (state.Domain == PatrolDomain.Naval)
            {
                UpdateNavalWaveBob(ref state, deltaTimeMs);
            }
        }

        private void AdvanceWaypoint(ref PatrolEntityState state, in RouteDefinition route, int arrivedIndex)
        {
            state.SegmentTraveledCm = 0L;
            state.WaypointIndex = arrivedIndex;

            if (!route.ClosedLoop)
            {
                if (arrivedIndex == route.WaypointCount - 1)
                {
                    state.WaypointDirection = -1;
                }
                else if (arrivedIndex == 0)
                {
                    state.WaypointDirection = 1;
                }
            }
        }

        private static int GetNextWaypointIndex(int currIdx, int direction, int count, bool closedLoop)
        {
            if (closedLoop)
            {
                return (currIdx + 1) % count;
            }

            int next = currIdx + direction;
            if (next >= count)
            {
                return count - 2;
            }

            if (next < 0)
            {
                return 1;
            }

            return next;
        }

        private void StepAirPatrol(ref PatrolEntityState state, in RouteDefinition route, int deltaTimeMs)
        {
            int speedCmPerSec = GetBaseSpeedCmPerSec(state.EntityKind, state.Mode, state.ActiveAlert);
            state.EffectiveSpeedCmPerSec = speedCmPerSec;
            state.YCm = ClampAltitudeForAirKind(state.EntityKind, route.AltitudeAglCm);

            long stepCm = ((long)speedCmPerSec * deltaTimeMs) / 1000L;
            long perimeter = route.TotalPerimeterCm;
            if (perimeter > 0L)
            {
                state.OrbitProgressCm = (state.OrbitProgressCm + stepCm) % perimeter;
            }

            EvaluateAirOrbitPose(ref state, in route, speedCmPerSec);
        }

        private static void EvaluateAirOrbitPose(
            ref PatrolEntityState state,
            in RouteDefinition route,
            long speedCmPerSec)
        {
            long r = route.TurnRadiusCm;
            long halfStraight = route.StraightLengthCm / 2L;
            long semiArcCm = (FixedPatrolMath.PiE4 * r) / FixedPatrolMath.AngleScale;
            long circleArcCm = 2L * semiArcCm;

            long localX = 0L;
            long localZ = 0L;
            int localYawE4 = 0;
            int bankSign = 0;

            if (route.OrbitShape == AirOrbitShape.Racetrack)
            {
                long p = state.OrbitProgressCm;
                long s1 = route.StraightLengthCm;
                long s2 = s1 + semiArcCm;
                long s3 = s2 + route.StraightLengthCm;

                if (p < s1)
                {
                    // Top straightaway (+Z) moving +X
                    localX = -halfStraight + p;
                    localZ = r;
                    localYawE4 = 0;
                    bankSign = 0;
                }
                else if (p < s2)
                {
                    // Right semicircular clockwise turn
                    long arcPos = p - s1;
                    int sweepE4 = semiArcCm > 0L ? (int)((arcPos * FixedPatrolMath.PiE4) / semiArcCm) : 0;
                    int thetaE4 = FixedPatrolMath.HalfPiE4 - sweepE4;
                    FixedPatrolMath.SinCosE4(thetaE4, out int sinT, out int cosT);
                    localX = halfStraight + (r * cosT) / FixedPatrolMath.AngleScale;
                    localZ = (r * sinT) / FixedPatrolMath.AngleScale;
                    localYawE4 = -sweepE4;
                    bankSign = 1;
                }
                else if (p < s3)
                {
                    // Bottom straightaway (-Z) moving -X
                    long legPos = p - s2;
                    localX = halfStraight - legPos;
                    localZ = -r;
                    localYawE4 = FixedPatrolMath.PiE4;
                    bankSign = 0;
                }
                else
                {
                    // Left semicircular clockwise turn
                    long arcPos = p - s3;
                    int sweepE4 = semiArcCm > 0L ? (int)((arcPos * FixedPatrolMath.PiE4) / semiArcCm) : 0;
                    int thetaE4 = -FixedPatrolMath.HalfPiE4 - sweepE4;
                    FixedPatrolMath.SinCosE4(thetaE4, out int sinT, out int cosT);
                    localX = -halfStraight + (r * cosT) / FixedPatrolMath.AngleScale;
                    localZ = (r * sinT) / FixedPatrolMath.AngleScale;
                    localYawE4 = FixedPatrolMath.PiE4 - sweepE4;
                    bankSign = 1;
                }
            }
            else
            {
                // C1-continuous Dual-Circle Figure-8 crossing cleanly at (0,0) with tangent +X
                long p = state.OrbitProgressCm;
                if (p < circleArcCm)
                {
                    // Upper lobe center (0, +r), CCW from theta = -pi/2
                    int sweepE4 = circleArcCm > 0L ? (int)((p * FixedPatrolMath.TwoPiE4) / circleArcCm) : 0;
                    int thetaE4 = -FixedPatrolMath.HalfPiE4 + sweepE4;
                    FixedPatrolMath.SinCosE4(thetaE4, out int sinT, out int cosT);
                    localX = (r * cosT) / FixedPatrolMath.AngleScale;
                    localZ = r + (r * sinT) / FixedPatrolMath.AngleScale;
                    localYawE4 = sweepE4;
                    bankSign = -1;
                }
                else
                {
                    // Lower lobe center (0, -r), CW from theta = +pi/2
                    long arcPos = p - circleArcCm;
                    int sweepE4 = circleArcCm > 0L ? (int)((arcPos * FixedPatrolMath.TwoPiE4) / circleArcCm) : 0;
                    int thetaE4 = FixedPatrolMath.HalfPiE4 - sweepE4;
                    FixedPatrolMath.SinCosE4(thetaE4, out int sinT, out int cosT);
                    localX = (r * cosT) / FixedPatrolMath.AngleScale;
                    localZ = -r + (r * sinT) / FixedPatrolMath.AngleScale;
                    localYawE4 = -sweepE4;
                    bankSign = 1;
                }
            }

            // Rotate local orbit coordinates into world frame
            FixedPatrolMath.SinCosE4(route.OrientationYawRadE4, out int sinRot, out int cosRot);
            long worldDx = (localX * cosRot - localZ * sinRot) / FixedPatrolMath.AngleScale;
            long worldDz = (localX * sinRot + localZ * cosRot) / FixedPatrolMath.AngleScale;

            state.XCm = route.CenterXCm + worldDx;
            state.ZCm = route.CenterZCm + worldDz;
            state.YawRadE4 = FixedPatrolMath.NormalizeAngleRadE4(route.OrientationYawRadE4 + localYawE4);

            if (bankSign == 0 || speedCmPerSec <= 0L)
            {
                state.BankRadE4 = 0;
            }
            else
            {
                // roll = clamp(atan(v^2 / (r * g)), -45 deg, +45 deg)
                int bankMag = FixedPatrolMath.Atan2RadE4(speedCmPerSec * speedCmPerSec, r * GravityCmPerSecSq);
                if (bankMag > FixedPatrolMath.MaxBankRadE4)
                {
                    bankMag = FixedPatrolMath.MaxBankRadE4;
                }

                state.BankRadE4 = bankSign * bankMag;
            }
        }

        private void UpdateNavalWaveBob(ref PatrolEntityState state, int deltaTimeMs)
        {
            state.WavePhaseMs = (state.WavePhaseMs + deltaTimeMs) % 4000L;
            int phaseRadE4 = (int)((state.WavePhaseMs * FixedPatrolMath.TwoPiE4) / 4000L);
            FixedPatrolMath.SinCosE4(phaseRadE4, out int sinW, out int cosW);
            state.YCm = (15L * sinW) / FixedPatrolMath.AngleScale; // +/- 15 cm waterline wave bob
            state.BankRadE4 = (350 * cosW) / FixedPatrolMath.AngleScale; // +/- 2 deg gentle roll
        }

        private int ComputeEffectiveGroundNavalSpeed(in PatrolEntityState state, in RouteWaypointSlot fromWp)
        {
            int baseSpeed = GetBaseSpeedCmPerSec(state.EntityKind, state.Mode, state.ActiveAlert);
            if (state.Domain != PatrolDomain.Vehicle || fromWp.RoadEdgeIndex < 0)
            {
                return baseSpeed;
            }

            int idx = fromWp.RoadEdgeIndex;
            if (_roadClosed[idx])
            {
                return 0;
            }

            int congestionBp = _roadCongestionBp[idx];
            int speedFactorBp = CivisConstants.BasisPointsMax - (congestionBp * MaxCongestionSlowdownBp) / CivisConstants.BasisPointsMax;
            if (speedFactorBp < MinCongestedSpeedBp)
            {
                speedFactorBp = MinCongestedSpeedBp;
            }

            return (int)(((long)baseSpeed * speedFactorBp) / CivisConstants.BasisPointsMax);
        }

        private static int GetBaseSpeedCmPerSec(
            PatrolEntityKind kind,
            PatrolOperationalMode mode,
            bool activeAlert)
        {
            bool highTempo = mode == PatrolOperationalMode.War || activeAlert;
            switch (kind)
            {
                case PatrolEntityKind.InfantryFireteam:
                    return highTempo ? 280 : 140;
                case PatrolEntityKind.Mrap:
                    return highTempo ? 1900 : 1400;
                case PatrolEntityKind.SupplyTruck:
                    return highTempo ? 1600 : 1200;
                case PatrolEntityKind.Ifv:
                    return highTempo ? 1500 : 1100;
                case PatrolEntityKind.Mbt:
                    return highTempo ? 1250 : 900;
                case PatrolEntityKind.AttackHelicopter:
                    return highTempo ? 5500 : 4000;
                case PatrolEntityKind.ReconUav:
                    return highTempo ? 4200 : 3200;
                case PatrolEntityKind.CapFighter:
                    return highTempo ? 16000 : 11000;
                case PatrolEntityKind.PatrolBoat:
                    return highTempo ? 1500 : 1100;
                default:
                    return 1000;
            }
        }

        private static int GetDefaultBasePriority(PatrolEntityKind kind)
        {
            switch (kind)
            {
                case PatrolEntityKind.CapFighter:
                    return 80;
                case PatrolEntityKind.AttackHelicopter:
                    return 75;
                case PatrolEntityKind.PatrolBoat:
                    return 70;
                case PatrolEntityKind.Mbt:
                    return 65;
                case PatrolEntityKind.Ifv:
                    return 60;
                case PatrolEntityKind.ReconUav:
                    return 55;
                case PatrolEntityKind.Mrap:
                    return 50;
                case PatrolEntityKind.SupplyTruck:
                    return 45;
                case PatrolEntityKind.InfantryFireteam:
                    return 30;
                default:
                    return 25;
            }
        }

        private static int ComputeEffectivePriority(int basePriority, PatrolOperationalMode mode, bool activeAlert)
        {
            int p = basePriority;
            if (mode == PatrolOperationalMode.War)
            {
                p += 100;
            }

            if (activeAlert)
            {
                p += 50;
            }

            return p;
        }

        private int FindFreeSlotIndex()
        {
            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (!_pool[i].Active)
                {
                    return i;
                }
            }

            return -1;
        }

        private int FindLowestPriorityEvictionIndex(int incomingPriority)
        {
            int victimIndex = -1;
            int worstPriority = incomingPriority;
            uint worstPatrolId = uint.MaxValue;

            for (int i = 0; i < MaxAmbientPatrols; i++)
            {
                if (!_pool[i].Active)
                {
                    continue;
                }

                int p = ComputeEffectivePriority(_pool[i].BasePriority, _pool[i].Mode, _pool[i].ActiveAlert);
                if (p >= incomingPriority)
                {
                    continue;
                }

                if (victimIndex < 0 || p < worstPriority || (p == worstPriority && _pool[i].PatrolId < worstPatrolId))
                {
                    victimIndex = i;
                    worstPriority = p;
                    worstPatrolId = _pool[i].PatrolId;
                }
            }

            return victimIndex;
        }

        private bool IsWaterWaypointNavigable(long xCm, long zCm)
        {
            if (_waterNavGrid == null)
            {
                return true;
            }

            int cellSizeCm = _waterNavGrid.CellSizeCm > 0 ? _waterNavGrid.CellSizeCm : NavalConstants.CellSizeCm;
            if (xCm < 0L || zCm < 0L)
            {
                return false;
            }

            int gx = (int)(xCm / cellSizeCm);
            int gz = (int)(zCm / cellSizeCm);
            if (gx >= _waterNavGrid.Width || gz >= _waterNavGrid.Height)
            {
                return false;
            }

            return _waterNavGrid.CanNavigate(new NavalCellCoord(gx, gz), UnitClass.PatrolCraft);
        }

        private static bool IsCulledByCameraDistance(
            in PatrolEntityState s,
            long cameraXCm,
            long cameraYCm,
            long cameraZCm)
        {
            long dx = s.XCm - cameraXCm;
            long dy = s.YCm - cameraYCm;
            long dz = s.ZCm - cameraZCm;
            long distSq = dx * dx + dy * dy + dz * dz;

            long maxDistCm;
            switch (s.Domain)
            {
                case PatrolDomain.Infantry:
                    maxDistCm = InfantryCullDistanceCm;
                    break;
                case PatrolDomain.Vehicle:
                case PatrolDomain.Naval:
                    maxDistCm = VehicleBoatCullDistanceCm;
                    break;
                case PatrolDomain.Air:
                    maxDistCm = AirCullDistanceCm;
                    break;
                default:
                    maxDistCm = VehicleBoatCullDistanceCm;
                    break;
            }

            return distSq > maxDistCm * maxDistCm;
        }

        private static long ClampLong(long value, long min, long max)
        {
            if (value < min)
            {
                return min;
            }

            return value > max ? max : value;
        }
    }
}
