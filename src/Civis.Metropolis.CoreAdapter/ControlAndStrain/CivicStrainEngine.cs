using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter.ControlAndStrain
{
    public sealed class PowerDistrictState
    {
        public uint DistrictId { get; }
        public int DemandMw { get; private set; }
        public int AllocatedMw { get; internal set; }
        public bool IsBlackedOut { get; internal set; }
        public int UnservedMw { get { return DemandMw - AllocatedMw; } }

        public PowerDistrictState(uint districtId, int demandMw)
        {
            if (districtId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(districtId), "DistrictId must be non-zero.");
            }

            if (demandMw < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(demandMw), "DemandMw must be non-negative.");
            }

            DistrictId = districtId;
            DemandMw = demandMw;
        }

        internal void SetDemand(int demandMw)
        {
            if (demandMw < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(demandMw), "DemandMw must be non-negative.");
            }

            DemandMw = demandMw;
        }
    }

    /// <summary>
    /// Integer power-grid state with deterministic rolling blackouts across districts.
    /// </summary>
    public sealed class PowerGridState
    {
        private readonly SortedDictionary<uint, PowerDistrictState> _districts =
            new SortedDictionary<uint, PowerDistrictState>();
        private readonly List<uint> _rotationOrder = new List<uint>();
        private int _rotationCursor;

        public int CapacityMw { get; private set; }
        public int TotalDemandMw { get; private set; }
        public int TotalAllocatedMw { get; private set; }
        public int DeficitMw { get { return TotalDemandMw > CapacityMw ? TotalDemandMw - CapacityMw : 0; } }
        public int BlackedOutDistrictCount { get; private set; }
        public int RotationCursor { get { return _rotationCursor; } }
        public IReadOnlyDictionary<uint, PowerDistrictState> Districts { get { return _districts; } }

        public void SetCapacityMw(int capacityMw)
        {
            if (capacityMw < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacityMw), "CapacityMw must be non-negative.");
            }

            CapacityMw = capacityMw;
        }

        public void RegisterOrUpdateDistrict(uint districtId, int demandMw)
        {
            PowerDistrictState district;
            if (!_districts.TryGetValue(districtId, out district))
            {
                district = new PowerDistrictState(districtId, demandMw);
                _districts[districtId] = district;
                _rotationOrder.Add(districtId);
                _rotationOrder.Sort();
            }
            else
            {
                district.SetDemand(demandMw);
            }
        }

        public bool RemoveDistrict(uint districtId)
        {
            bool removed = _districts.Remove(districtId);
            if (removed)
            {
                _rotationOrder.Remove(districtId);
                if (_rotationOrder.Count == 0)
                {
                    _rotationCursor = 0;
                }
                else if (_rotationCursor >= _rotationOrder.Count)
                {
                    _rotationCursor = _rotationCursor % _rotationOrder.Count;
                }
            }

            return removed;
        }

        /// <summary>
        /// Rebalances allocations. When deficit exists, sheds whole districts in rolling order
        /// until remaining demand fits capacity. The rotation cursor advances by the number of
        /// shed districts so blackouts roll across ticks.
        /// </summary>
        public void Rebalance()
        {
            TotalDemandMw = 0;
            foreach (KeyValuePair<uint, PowerDistrictState> pair in _districts)
            {
                TotalDemandMw += pair.Value.DemandMw;
                pair.Value.AllocatedMw = pair.Value.DemandMw;
                pair.Value.IsBlackedOut = false;
            }

            TotalAllocatedMw = TotalDemandMw;
            BlackedOutDistrictCount = 0;

            if (_rotationOrder.Count == 0)
            {
                _rotationCursor = 0;
                return;
            }

            int deficit = TotalDemandMw - CapacityMw;
            if (deficit <= 0)
            {
                _rotationCursor = _rotationCursor % _rotationOrder.Count;
                return;
            }

            int shedMw = 0;
            int visited = 0;
            int cursor = _rotationCursor % _rotationOrder.Count;

            while (shedMw < deficit && visited < _rotationOrder.Count)
            {
                uint districtId = _rotationOrder[cursor];
                PowerDistrictState district = _districts[districtId];
                if (!district.IsBlackedOut && district.DemandMw > 0)
                {
                    district.IsBlackedOut = true;
                    district.AllocatedMw = 0;
                    shedMw += district.DemandMw;
                    BlackedOutDistrictCount++;
                }

                cursor = (cursor + 1) % _rotationOrder.Count;
                visited++;
            }

            // Advance cursor past the districts considered this rebalance so the next tick rolls.
            _rotationCursor = cursor;
            TotalAllocatedMw = TotalDemandMw - shedMw;
            if (TotalAllocatedMw < 0)
            {
                TotalAllocatedMw = 0;
            }
        }
    }

    public sealed class EmergencyBond
    {
        public uint BondId { get; }
        public long PrincipalMinor { get; }
        public int RateBpPerPeriod { get; }
        public int PeriodsRemaining { get; private set; }
        public long OutstandingPrincipalMinor { get; private set; }
        public long AccruedInterestMinor { get; private set; }
        public bool IsRetired { get { return OutstandingPrincipalMinor == 0L && AccruedInterestMinor == 0L; } }

        public EmergencyBond(uint bondId, long principalMinor, int rateBpPerPeriod, int maturityPeriods)
        {
            if (bondId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(bondId), "BondId must be non-zero.");
            }

            if (principalMinor <= 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(principalMinor), "PrincipalMinor must be positive.");
            }

            if (rateBpPerPeriod < 0 || rateBpPerPeriod > 10000)
            {
                throw new ArgumentOutOfRangeException(nameof(rateBpPerPeriod), "RateBpPerPeriod must be in 0..10000.");
            }

            if (maturityPeriods <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maturityPeriods), "MaturityPeriods must be positive.");
            }

            BondId = bondId;
            PrincipalMinor = principalMinor;
            OutstandingPrincipalMinor = principalMinor;
            RateBpPerPeriod = rateBpPerPeriod;
            PeriodsRemaining = maturityPeriods;
        }

        internal long AccrueInterest()
        {
            if (OutstandingPrincipalMinor <= 0L || RateBpPerPeriod <= 0)
            {
                return 0L;
            }

            long interest = (OutstandingPrincipalMinor * RateBpPerPeriod) / 10000L;
            AccruedInterestMinor = checked(AccruedInterestMinor + interest);
            return interest;
        }

        internal void Service(long budgetMinor, out long interestPaid, out long principalPaid)
        {
            interestPaid = 0L;
            principalPaid = 0L;
            if (budgetMinor <= 0L)
            {
                return;
            }

            long remaining = budgetMinor;
            long payInterest = AccruedInterestMinor;
            if (payInterest > remaining)
            {
                payInterest = remaining;
            }

            AccruedInterestMinor -= payInterest;
            remaining -= payInterest;
            interestPaid = payInterest;

            if (remaining <= 0L)
            {
                return;
            }

            long duePrincipal = PeriodsRemaining <= 1 ? OutstandingPrincipalMinor : (OutstandingPrincipalMinor / PeriodsRemaining);
            if (duePrincipal <= 0L)
            {
                duePrincipal = OutstandingPrincipalMinor;
            }

            if (duePrincipal > OutstandingPrincipalMinor)
            {
                duePrincipal = OutstandingPrincipalMinor;
            }

            if (duePrincipal > remaining)
            {
                duePrincipal = remaining;
            }

            OutstandingPrincipalMinor -= duePrincipal;
            principalPaid = duePrincipal;

            if (PeriodsRemaining > 0)
            {
                PeriodsRemaining--;
            }
        }
    }

    /// <summary>
    /// Integer municipal war-bond ledger with deterministic debt service.
    /// Conservation invariant: IssuedPrincipalMinor == OutstandingPrincipalMinor + RedeemedPrincipalMinor.
    /// </summary>
    public sealed class EmergencyBondLedger
    {
        private readonly SortedDictionary<uint, EmergencyBond> _bonds = new SortedDictionary<uint, EmergencyBond>();
        private uint _nextBondId = 1u;

        public long IssuedPrincipalMinor { get; private set; }
        public long OutstandingPrincipalMinor { get; private set; }
        public long RedeemedPrincipalMinor { get; private set; }
        public long InterestAccruedMinor { get; private set; }
        public long InterestPaidMinor { get; private set; }
        public int ActiveBondCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<uint, EmergencyBond> pair in _bonds)
                {
                    if (!pair.Value.IsRetired)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        public EmergencyBond Issue(long principalMinor, int rateBpPerPeriod, int maturityPeriods)
        {
            uint bondId = _nextBondId++;
            var bond = new EmergencyBond(bondId, principalMinor, rateBpPerPeriod, maturityPeriods);
            _bonds[bondId] = bond;
            IssuedPrincipalMinor = checked(IssuedPrincipalMinor + principalMinor);
            OutstandingPrincipalMinor = checked(OutstandingPrincipalMinor + principalMinor);
            return bond;
        }

        public DebtServiceResult AccrueAndService(long availableBudgetMinor)
        {
            if (availableBudgetMinor < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(availableBudgetMinor), "AvailableBudgetMinor must be non-negative.");
            }

            long budget = availableBudgetMinor;
            long interestAccrued = 0L;
            long interestPaid = 0L;
            long principalPaid = 0L;
            int serviced = 0;

            foreach (KeyValuePair<uint, EmergencyBond> pair in _bonds)
            {
                EmergencyBond bond = pair.Value;
                if (bond.IsRetired)
                {
                    continue;
                }

                interestAccrued = checked(interestAccrued + bond.AccrueInterest());
                bond.Service(budget, out long iPaid, out long pPaid);
                interestPaid = checked(interestPaid + iPaid);
                principalPaid = checked(principalPaid + pPaid);
                budget -= (iPaid + pPaid);
                if (budget < 0L)
                {
                    budget = 0L;
                }

                serviced++;
            }

            InterestAccruedMinor = checked(InterestAccruedMinor + interestAccrued);
            InterestPaidMinor = checked(InterestPaidMinor + interestPaid);
            RedeemedPrincipalMinor = checked(RedeemedPrincipalMinor + principalPaid);
            OutstandingPrincipalMinor = checked(OutstandingPrincipalMinor - principalPaid);
            if (OutstandingPrincipalMinor < 0L)
            {
                throw new InvalidOperationException("Bond ledger conservation violated: outstanding principal went negative.");
            }

            return new DebtServiceResult(serviced, interestAccrued, interestPaid, principalPaid, budget);
        }

        public void AssertConservation()
        {
            long recomputedOutstanding = 0L;
            foreach (KeyValuePair<uint, EmergencyBond> pair in _bonds)
            {
                recomputedOutstanding = checked(recomputedOutstanding + pair.Value.OutstandingPrincipalMinor);
            }

            if (recomputedOutstanding != OutstandingPrincipalMinor)
            {
                throw new InvalidOperationException("Bond ledger conservation violated: outstanding mismatch.");
            }

            if (IssuedPrincipalMinor != OutstandingPrincipalMinor + RedeemedPrincipalMinor)
            {
                throw new InvalidOperationException("Bond ledger conservation violated: issued != outstanding + redeemed.");
            }
        }
    }

    public readonly struct DebtServiceResult
    {
        public int BondsServiced { get; }
        public long InterestAccruedMinor { get; }
        public long InterestPaidMinor { get; }
        public long PrincipalPaidMinor { get; }
        public long BudgetRemainingMinor { get; }

        public DebtServiceResult(int bondsServiced, long interestAccruedMinor, long interestPaidMinor, long principalPaidMinor, long budgetRemainingMinor)
        {
            BondsServiced = bondsServiced;
            InterestAccruedMinor = interestAccruedMinor;
            InterestPaidMinor = interestPaidMinor;
            PrincipalPaidMinor = principalPaidMinor;
            BudgetRemainingMinor = budgetRemainingMinor;
        }
    }

    public enum DisplacementCause : byte
    {
        ContestedBorderTile = 0,
        CollapsedBorderTile = 1
    }

    public sealed class SafeHousingSite
    {
        public uint HousingId { get; }
        public int Capacity { get; private set; }
        public int Occupied { get; internal set; }
        public int Available { get { return Capacity - Occupied; } }

        public SafeHousingSite(uint housingId, int capacity)
        {
            if (housingId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(housingId), "HousingId must be non-zero.");
            }

            if (capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be non-negative.");
            }

            HousingId = housingId;
            Capacity = capacity;
        }

        internal void SetCapacity(int capacity)
        {
            if (capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be non-negative.");
            }

            if (capacity < Occupied)
            {
                throw new InvalidOperationException("Cannot reduce housing capacity below current occupancy.");
            }

            Capacity = capacity;
        }
    }

    public readonly struct RefugeeDisplacementRecord
    {
        public uint SourceTileId { get; }
        public DisplacementCause Cause { get; }
        public int Population { get; }

        public RefugeeDisplacementRecord(uint sourceTileId, DisplacementCause cause, int population)
        {
            SourceTileId = sourceTileId;
            Cause = cause;
            Population = population;
        }
    }

    public readonly struct RefugeeDistributionResult
    {
        public int DisplacedThisTick { get; }
        public int HousedThisTick { get; }
        public int StrandedThisTick { get; }
        public int PendingTotal { get; }

        public RefugeeDistributionResult(int displacedThisTick, int housedThisTick, int strandedThisTick, int pendingTotal)
        {
            DisplacedThisTick = displacedThisTick;
            HousedThisTick = housedThisTick;
            StrandedThisTick = strandedThisTick;
            PendingTotal = pendingTotal;
        }
    }

    /// <summary>
    /// Tracks displaced population from contested/collapsed border tiles flowing into safe urban housing.
    /// Conservation invariant: TotalDisplaced == TotalHoused + TotalStranded + Pending.
    /// </summary>
    public sealed class RefugeeInflowTracker
    {
        private readonly SortedDictionary<uint, SafeHousingSite> _housing =
            new SortedDictionary<uint, SafeHousingSite>();
        private readonly List<RefugeeDisplacementRecord> _records = new List<RefugeeDisplacementRecord>();

        public int TotalDisplaced { get; private set; }
        public int TotalHoused { get; private set; }
        public int TotalStranded { get; private set; }
        public int Pending { get; private set; }
        public int TotalHousingCapacity
        {
            get
            {
                int sum = 0;
                foreach (KeyValuePair<uint, SafeHousingSite> pair in _housing)
                {
                    sum += pair.Value.Capacity;
                }

                return sum;
            }
        }

        public int TotalHousingOccupied
        {
            get
            {
                int sum = 0;
                foreach (KeyValuePair<uint, SafeHousingSite> pair in _housing)
                {
                    sum += pair.Value.Occupied;
                }

                return sum;
            }
        }

        public IReadOnlyList<RefugeeDisplacementRecord> Records { get { return _records; } }

        public void RegisterOrUpdateHousing(uint housingId, int capacity)
        {
            SafeHousingSite site;
            if (!_housing.TryGetValue(housingId, out site))
            {
                site = new SafeHousingSite(housingId, capacity);
                _housing[housingId] = site;
            }
            else
            {
                site.SetCapacity(capacity);
            }
        }

        public void RecordDisplacement(uint sourceTileId, int population, DisplacementCause cause)
        {
            if (sourceTileId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(sourceTileId), "SourceTileId must be non-zero.");
            }

            if (population < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(population), "Population must be non-negative.");
            }

            if (!Enum.IsDefined(typeof(DisplacementCause), cause))
            {
                throw new ArgumentOutOfRangeException(nameof(cause), "Unknown displacement cause.");
            }

            if (population == 0)
            {
                return;
            }

            _records.Add(new RefugeeDisplacementRecord(sourceTileId, cause, population));
            TotalDisplaced = checked(TotalDisplaced + population);
            Pending = checked(Pending + population);
        }

        /// <summary>
        /// Distributes pending displaced population into safe housing in deterministic housing-id order.
        /// Any population that cannot be housed becomes stranded.
        /// </summary>
        public RefugeeDistributionResult DistributePending()
        {
            int displacedThisTick = Pending;
            int housed = 0;
            int remaining = Pending;

            foreach (KeyValuePair<uint, SafeHousingSite> pair in _housing)
            {
                if (remaining <= 0)
                {
                    break;
                }

                SafeHousingSite site = pair.Value;
                int available = site.Available;
                if (available <= 0)
                {
                    continue;
                }

                int place = remaining < available ? remaining : available;
                site.Occupied += place;
                remaining -= place;
                housed += place;
            }

            int stranded = remaining;
            TotalHoused = checked(TotalHoused + housed);
            TotalStranded = checked(TotalStranded + stranded);
            Pending = 0;

            return new RefugeeDistributionResult(displacedThisTick, housed, stranded, Pending);
        }

        public void AssertConservation()
        {
            if (TotalDisplaced != TotalHoused + TotalStranded + Pending)
            {
                throw new InvalidOperationException("Refugee conservation violated: displaced != housed + stranded + pending.");
            }

            if (TotalHousingOccupied != TotalHoused)
            {
                throw new InvalidOperationException("Refugee conservation violated: housing occupancy != housed total.");
            }
        }
    }

    /// <summary>
    /// War exhaustion state in basis points (0..10000) linked to casualty/blackout/tax strain.
    /// </summary>
    public sealed class WarExhaustionState
    {
        public const int MaxBp = 10000;

        public int ExhaustionBp { get; private set; }
        public int CasualtyStrainBp { get; private set; }
        public int BlackoutStrainBp { get; private set; }
        public int TaxStrainBp { get; private set; }

        public WarExhaustionState(int initialExhaustionBp = 0)
        {
            ExhaustionBp = ClampBp(initialExhaustionBp, nameof(initialExhaustionBp));
        }

        /// <summary>
        /// Applies strain inputs (each 0..10000 bp). Exhaustion rises by a weighted integer average
        /// of incoming strain and existing exhaustion; result clamped to 0..10000.
        /// Weights: casualty 40%, blackout 30%, tax 30%.
        /// </summary>
        public int ApplyStrain(int casualtyBp, int blackoutBp, int taxStrainBp)
        {
            CasualtyStrainBp = ClampBp(casualtyBp, nameof(casualtyBp));
            BlackoutStrainBp = ClampBp(blackoutBp, nameof(blackoutBp));
            TaxStrainBp = ClampBp(taxStrainBp, nameof(taxStrainBp));

            int incoming = (CasualtyStrainBp * 4000 + BlackoutStrainBp * 3000 + TaxStrainBp * 3000) / 10000;
            int next = ExhaustionBp + ((incoming * (MaxBp - ExhaustionBp)) / MaxBp);
            if (next < ExhaustionBp && incoming > 0)
            {
                next = ExhaustionBp + 1;
            }

            ExhaustionBp = ClampBp(next, nameof(next));
            return ExhaustionBp;
        }

        public int ApplyRecovery(int recoveryBp)
        {
            int recovery = ClampBp(recoveryBp, nameof(recoveryBp));
            int delta = (recovery * ExhaustionBp) / MaxBp;
            if (delta <= 0 && recovery > 0 && ExhaustionBp > 0)
            {
                delta = 1;
            }

            int next = ExhaustionBp - delta;
            if (next < 0)
            {
                next = 0;
            }

            ExhaustionBp = next;
            return ExhaustionBp;
        }

        private static int ClampBp(int value, string name)
        {
            if (value < 0 || value > MaxBp)
            {
                throw new ArgumentOutOfRangeException(name, "Basis-point value must be in 0..10000.");
            }

            return value;
        }
    }

    /// <summary>
    /// strain.v1 CivicSurvival wartime lifelines aggregate.
    /// </summary>
    public sealed class CivicStrainEngine
    {
        public PowerGridState PowerGrid { get; } = new PowerGridState();
        public EmergencyBondLedger Bonds { get; } = new EmergencyBondLedger();
        public RefugeeInflowTracker Refugees { get; } = new RefugeeInflowTracker();
        public WarExhaustionState WarExhaustion { get; } = new WarExhaustionState();

        public int ComputeBlackoutStrainBp()
        {
            if (PowerGrid.TotalDemandMw <= 0)
            {
                return 0;
            }

            long unserved = PowerGrid.TotalDemandMw - PowerGrid.TotalAllocatedMw;
            if (unserved <= 0L)
            {
                return 0;
            }

            long bp = (unserved * 10000L) / PowerGrid.TotalDemandMw;
            if (bp > 10000L)
            {
                bp = 10000L;
            }

            return (int)bp;
        }

        public void AssertConservation()
        {
            Bonds.AssertConservation();
            Refugees.AssertConservation();
        }
    }
}
