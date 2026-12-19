using System;
using System.Collections.Generic;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Warfare
{
    /// <summary>
    /// Host-neutral structural state of one urban lot (integer 0..10_000 bp HP).
    /// Output and housing capacity degrade proportionally with StructuralHpBp;
    /// reconstruction steel and labor requirements scale cleanly with missing HP.
    /// </summary>
    public sealed class UrbanLotState
    {
        public const int MaxStructuralHpBp = CivisConstants.BasisPointsMax;

        public int LotId { get; }
        public uint OwnerPolityId { get; set; }
        public TileCoord Tile { get; set; }
        public int BaseOutputCapacity { get; }
        public int BaseHousingCapacity { get; }
        public int BaseSteelPartsCost { get; }
        public int BaseLaborUnits { get; }
        public int StructuralHpBp { get; internal set; }

        public bool IsCollapsed { get { return StructuralHpBp <= 0; } }
        public int MissingHpBp { get { return MaxStructuralHpBp - StructuralHpBp; } }

        public int EffectiveOutputCapacity
        {
            get
            {
                if (StructuralHpBp <= 0 || BaseOutputCapacity <= 0)
                {
                    return 0;
                }

                return (int)(((long)BaseOutputCapacity * StructuralHpBp) / MaxStructuralHpBp);
            }
        }

        public int EffectiveHousingCapacity
        {
            get
            {
                if (StructuralHpBp <= 0 || BaseHousingCapacity <= 0)
                {
                    return 0;
                }

                return (int)(((long)BaseHousingCapacity * StructuralHpBp) / MaxStructuralHpBp);
            }
        }

        public int RequiredSteelPartsForRepair
        {
            get { return ComputeProportionalRequirement(BaseSteelPartsCost, MissingHpBp); }
        }

        public int RequiredLaborForRepair
        {
            get { return ComputeProportionalRequirement(BaseLaborUnits, MissingHpBp); }
        }

        public UrbanLotState(
            int lotId,
            uint ownerPolityId,
            TileCoord tile,
            int baseOutputCapacity,
            int baseHousingCapacity,
            int baseSteelPartsCost,
            int baseLaborUnits,
            int initialHpBp = MaxStructuralHpBp)
        {
            if (lotId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(lotId), "LotId must be positive.");
            }

            if (baseOutputCapacity < 0 || baseHousingCapacity < 0
                || baseSteelPartsCost < 0 || baseLaborUnits < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(baseOutputCapacity),
                    "Lot capacities and reconstruction costs must be non-negative.");
            }

            LotId = lotId;
            OwnerPolityId = ownerPolityId;
            Tile = tile;
            BaseOutputCapacity = baseOutputCapacity;
            BaseHousingCapacity = baseHousingCapacity;
            BaseSteelPartsCost = baseSteelPartsCost;
            BaseLaborUnits = baseLaborUnits;
            StructuralHpBp = ContractMath.Clamp(initialHpBp, 0, MaxStructuralHpBp);
        }

        internal static int ComputeProportionalRequirement(int fullCost, int deltaHpBp)
        {
            if (fullCost <= 0 || deltaHpBp <= 0)
            {
                return 0;
            }

            long numerator = checked((long)fullCost * deltaHpBp + (MaxStructuralHpBp - 1));
            return (int)(numerator / MaxStructuralHpBp);
        }

        /// <summary>
        /// Restores a saved structural HP value without consuming repair resources or
        /// emitting collapse events. Used only by save/reload rehydration.
        /// </summary>
        public void RestoreStructuralHpBpForPersistence(int hpBp)
        {
            StructuralHpBp = ContractMath.Clamp(hpBp, 0, MaxStructuralHpBp);
        }
    }

    /// <summary>
    /// Emitted exactly once when an urban lot reaches 0 bp structural HP so the Unity layer
    /// can execute SGModEdit.TryRemoveLot and place persistent rubble.
    /// </summary>
    public readonly struct LotCollapseEvent
    {
        public readonly int LotId;
        public readonly uint OwnerPolityId;
        public readonly TileCoord Tile;
        public readonly long Tick;
        public readonly uint AttackerUnitId;
        public readonly int ReconstructionSteelParts;
        public readonly int ReconstructionLabor;

        public LotCollapseEvent(
            int lotId,
            uint ownerPolityId,
            TileCoord tile,
            long tick,
            uint attackerUnitId,
            int reconstructionSteelParts,
            int reconstructionLabor)
        {
            LotId = lotId;
            OwnerPolityId = ownerPolityId;
            Tile = tile;
            Tick = tick;
            AttackerUnitId = attackerUnitId;
            ReconstructionSteelParts = reconstructionSteelParts;
            ReconstructionLabor = reconstructionLabor;
        }
    }

    /// <summary>Immediate deterministic outcome of structural damage applied to a lot.</summary>
    public readonly struct LotDamageResult
    {
        public readonly int LotId;
        public readonly int PreviousHpBp;
        public readonly int RemainingHpBp;
        public readonly int EffectiveOutputCapacity;
        public readonly int EffectiveHousingCapacity;
        public readonly bool CollapsedNow;
        public readonly int RequiredSteelParts;
        public readonly int RequiredLabor;

        public LotDamageResult(
            int lotId,
            int previousHpBp,
            int remainingHpBp,
            int effectiveOutputCapacity,
            int effectiveHousingCapacity,
            bool collapsedNow,
            int requiredSteelParts,
            int requiredLabor)
        {
            LotId = lotId;
            PreviousHpBp = previousHpBp;
            RemainingHpBp = remainingHpBp;
            EffectiveOutputCapacity = effectiveOutputCapacity;
            EffectiveHousingCapacity = effectiveHousingCapacity;
            CollapsedNow = collapsedNow;
            RequiredSteelParts = requiredSteelParts;
            RequiredLabor = requiredLabor;
        }
    }

    /// <summary>Aggregate reconstruction bill across damaged/collapsed urban lots.</summary>
    public readonly struct ReconstructionSummary
    {
        public readonly long TotalSteelParts;
        public readonly long TotalLabor;
        public readonly int DamagedLots;
        public readonly int CollapsedLots;

        public ReconstructionSummary(long totalSteelParts, long totalLabor, int damagedLots, int collapsedLots)
        {
            TotalSteelParts = totalSteelParts;
            TotalLabor = totalLabor;
            DamagedLots = damagedLots;
            CollapsedLots = collapsedLots;
        }
    }

    /// <summary>
    /// Tracks integer structural HP (0..10_000 bp) per urban LotId, degrades output/housing
    /// proportionally, emits LotCollapseEvent at 0 bp, and enforces real SteelParts + labor
    /// reconstruction requirements. Zero Unity references.
    /// </summary>
    public sealed class UrbanDamageTracker
    {
        private readonly SortedDictionary<int, UrbanLotState> _lots =
            new SortedDictionary<int, UrbanLotState>();
        private readonly List<LotCollapseEvent> _pendingCollapseEvents =
            new List<LotCollapseEvent>();

        public IReadOnlyDictionary<int, UrbanLotState> Lots { get { return _lots; } }
        public IReadOnlyList<LotCollapseEvent> PendingCollapseEvents { get { return _pendingCollapseEvents; } }

        public UrbanLotState RegisterLot(
            int lotId,
            uint ownerPolityId,
            TileCoord tile,
            int baseOutputCapacity,
            int baseHousingCapacity,
            int baseSteelPartsCost = 40,
            int baseLaborUnits = 20)
        {
            if (_lots.ContainsKey(lotId))
            {
                throw new ArgumentException("LotId " + lotId + " is already registered.", nameof(lotId));
            }

            var lot = new UrbanLotState(
                lotId,
                ownerPolityId,
                tile,
                baseOutputCapacity,
                baseHousingCapacity,
                baseSteelPartsCost,
                baseLaborUnits);
            _lots[lotId] = lot;
            return lot;
        }

        public bool TryGetLot(int lotId, out UrbanLotState lot)
        {
            return _lots.TryGetValue(lotId, out lot);
        }

        /// <summary>
        /// Applies integer basis-point structural damage to a registered lot.
        /// Transitions from &gt;0 bp to 0 bp emit exactly one LotCollapseEvent.
        /// </summary>
        public LotDamageResult ApplyStructuralDamage(
            int lotId,
            int damageBp,
            long tick,
            uint attackerUnitId = 0u)
        {
            if (damageBp <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(damageBp), "DamageBp must be positive.");
            }

            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            if (!_lots.TryGetValue(lotId, out var lot))
            {
                throw new KeyNotFoundException("Unknown LotId: " + lotId);
            }

            int previousHp = lot.StructuralHpBp;
            int remainingHp = ContractMath.Clamp(previousHp - damageBp, 0, UrbanLotState.MaxStructuralHpBp);
            lot.StructuralHpBp = remainingHp;

            bool collapsedNow = previousHp > 0 && remainingHp == 0;
            if (collapsedNow)
            {
                _pendingCollapseEvents.Add(new LotCollapseEvent(
                    lot.LotId,
                    lot.OwnerPolityId,
                    lot.Tile,
                    tick,
                    attackerUnitId,
                    lot.RequiredSteelPartsForRepair,
                    lot.RequiredLaborForRepair));
            }

            return new LotDamageResult(
                lot.LotId,
                previousHp,
                remainingHp,
                lot.EffectiveOutputCapacity,
                lot.EffectiveHousingCapacity,
                collapsedNow,
                lot.RequiredSteelPartsForRepair,
                lot.RequiredLaborForRepair);
        }

        /// <summary>
        /// Repairs a damaged or collapsed lot using real SteelParts and labor.
        /// Returns false without mutating the lot when supplied materials are insufficient.
        /// </summary>
        public bool TryApplyRepair(
            int lotId,
            int restoreHpBp,
            int steelPartsSupplied,
            int laborSupplied,
            out int steelConsumed,
            out int laborConsumed)
        {
            steelConsumed = 0;
            laborConsumed = 0;

            if (restoreHpBp <= 0 || steelPartsSupplied < 0 || laborSupplied < 0)
            {
                return false;
            }

            if (!_lots.TryGetValue(lotId, out var lot) || lot.MissingHpBp <= 0)
            {
                return false;
            }

            int actualRestore = Math.Min(restoreHpBp, lot.MissingHpBp);
            int requiredSteel = UrbanLotState.ComputeProportionalRequirement(lot.BaseSteelPartsCost, actualRestore);
            int requiredLabor = UrbanLotState.ComputeProportionalRequirement(lot.BaseLaborUnits, actualRestore);

            if (steelPartsSupplied < requiredSteel || laborSupplied < requiredLabor)
            {
                return false;
            }

            lot.StructuralHpBp = ContractMath.Clamp(
                lot.StructuralHpBp + actualRestore,
                0,
                UrbanLotState.MaxStructuralHpBp);
            steelConsumed = requiredSteel;
            laborConsumed = requiredLabor;
            return true;
        }

        public List<LotCollapseEvent> DrainCollapseEvents()
        {
            var drained = new List<LotCollapseEvent>(_pendingCollapseEvents);
            _pendingCollapseEvents.Clear();
            return drained;
        }

        public ReconstructionSummary GetReconstructionSummary(uint? ownerPolityId = null)
        {
            long totalSteel = 0L;
            long totalLabor = 0L;
            int damaged = 0;
            int collapsed = 0;

            foreach (UrbanLotState lot in _lots.Values)
            {
                if (ownerPolityId.HasValue && lot.OwnerPolityId != ownerPolityId.Value)
                {
                    continue;
                }

                if (lot.MissingHpBp > 0)
                {
                    damaged++;
                    totalSteel = checked(totalSteel + lot.RequiredSteelPartsForRepair);
                    totalLabor = checked(totalLabor + lot.RequiredLaborForRepair);
                }

                if (lot.IsCollapsed)
                {
                    collapsed++;
                }
            }

            return new ReconstructionSummary(totalSteel, totalLabor, damaged, collapsed);
        }
    }
}
