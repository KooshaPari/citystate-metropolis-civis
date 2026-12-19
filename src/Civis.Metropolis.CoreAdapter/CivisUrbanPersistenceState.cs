using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Host-neutral persisted record of one built UrbanBasePlanner road segment.
    /// Integer/string fields only; zero Unity references.
    /// </summary>
    public sealed class PersistedUrbanJunction
    {
        public int JunctionId { get; set; }
        public int XMm { get; set; }
        public int ZMm { get; set; }
        public int ElevationMm { get; set; }
    }

    public sealed class PersistedUrbanRoad
    {
        public int SegmentId { get; set; }
        public int JunctionA { get; set; }
        public int JunctionB { get; set; }
        public int Class { get; set; }
        public int WidthMm { get; set; }
        public int MaxGradeBp { get; set; }
        public int Phase { get; set; }
    }

    /// <summary>
    /// Host-neutral persisted record of one built UrbanBasePlanner parcel.
    /// </summary>
    public sealed class PersistedUrbanParcel
    {
        public int ParcelId { get; set; }
        public int PolityId { get; set; }
        public int ZoneKind { get; set; }
        public int FacilityRole { get; set; }
        public int CenterXMm { get; set; }
        public int CenterZMm { get; set; }
        public int WidthMm { get; set; }
        public int DepthMm { get; set; }
        public int YawMilliDeg { get; set; }
        public int Stories { get; set; }
        public int StyleSeed { get; set; }
        public bool NeedsPerimeterFence { get; set; }
        public int FrontingSegmentId { get; set; }
        public int Phase { get; set; }
    }

    /// <summary>
    /// Host-neutral persisted structural HP for one urban lot (UrbanDamageTracker).
    /// </summary>
    public sealed class PersistedUrbanLotDamage
    {
        public int LotId { get; set; }
        public uint OwnerPolityId { get; set; }
        public int TileX { get; set; }
        public int TileY { get; set; }
        public int BaseOutputCapacity { get; set; }
        public int BaseHousingCapacity { get; set; }
        public int BaseSteelPartsCost { get; set; }
        public int BaseLaborUnits { get; set; }
        public int StructuralHpBp { get; set; }
    }

    /// <summary>
    /// Host-neutral persisted border checkpoint (FullWarfareBridge / BorderCheckpointTollEngine).
    /// </summary>
    public sealed class PersistedBorderCheckpoint
    {
        public string CheckpointId { get; set; } = string.Empty;
        public uint OwnerPolityId { get; set; }
        public int RoadSlotId { get; set; }
        public int TileX { get; set; }
        public int TileY { get; set; }
        public int GateMode { get; set; }
        public long TollRateMinorPerVehicle { get; set; }
        public bool HasGuardTowerSupport { get; set; }
        public bool HasAntiTankObstacles { get; set; }
        public int IntegrityBp { get; set; }
        public int GuardTowerCount { get; set; }
        public int PerimeterWallSegments { get; set; }
        public int BunkerCount { get; set; }
        public int DragonsTeethCount { get; set; }
        public long CumulativeTollRevenueMinor { get; set; }
        public long CumulativeVehiclesPassed { get; set; }
        public long CumulativeVehiclesBlocked { get; set; }
    }

    /// <summary>
    /// Per-polity urban plan phase and built IDs. Restoring these suppresses Phase 0
    /// road/building regeneration on save reload (P1-9).
    /// </summary>
    public sealed class PersistedUrbanPlan
    {
        public uint PolityId { get; set; }
        public int Personality { get; set; }
        public int CurrentPhase { get; set; }
        public int AnchorXMm { get; set; }
        public int AnchorZMm { get; set; }
        public int AxisYawMilliDeg { get; set; }
        public List<PersistedUrbanJunction> Junctions { get; set; } = new List<PersistedUrbanJunction>();
        public List<PersistedUrbanRoad> Roads { get; set; } = new List<PersistedUrbanRoad>();
        public List<PersistedUrbanParcel> Parcels { get; set; } = new List<PersistedUrbanParcel>();
    }

    /// <summary>
    /// Optional keyed persistence block for urban build plans and full-warfare damage state.
    /// Stored in civis-state.dat for M0/M1 backward compatibility (P1-9 / P2-14).
    /// </summary>
    public sealed class CivisUrbanPersistenceState
    {
        public List<PersistedUrbanPlan> Plans { get; set; } = new List<PersistedUrbanPlan>();
        public Dictionary<uint, int> PolityDamageBp { get; set; } = new Dictionary<uint, int>();
        public List<PersistedUrbanLotDamage> DamagedLots { get; set; } = new List<PersistedUrbanLotDamage>();
        public List<PersistedBorderCheckpoint> Checkpoints { get; set; } = new List<PersistedBorderCheckpoint>();
    }
}
