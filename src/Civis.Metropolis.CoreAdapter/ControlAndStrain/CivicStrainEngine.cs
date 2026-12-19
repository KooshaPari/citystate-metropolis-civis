using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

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
        private readonly ReadOnlyDictionary<uint, PowerDistrictState> _districtsView;
        private readonly List<uint> _rotationOrder = new List<uint>();
        private int _rotationCursor;

        public PowerGridState()
        {
            _districtsView = new ReadOnlyDictionary<uint, PowerDistrictState>(_districts);
        }

        public int CapacityMw { get; private set; }
        public long TotalDemandMw { get; private set; }
        public long TotalAllocatedMw { get; private set; }
        public long DeficitMw { get { return TotalDemandMw > CapacityMw ? TotalDemandMw - CapacityMw : 0L; } }
        public int BlackedOutDistrictCount { get; private set; }
        public int RotationCursor { get { return _rotationCursor; } }
        public IReadOnlyDictionary<uint, PowerDistrictState> Districts { get { return _districtsView; } }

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
                // Capture the district the cursor currently points at by ID before insertion.
                // Sorting the appended ID can shift that district to a later index; keep the
                // cursor on the same district so the previously-next district stays next.
                uint currentNextId = 0u;
                bool hadRotation = _rotationOrder.Count > 0;
                if (hadRotation)
                {
                    currentNextId = _rotationOrder[_rotationCursor % _rotationOrder.Count];
                }

                district = new PowerDistrictState(districtId, demandMw);
                _districts[districtId] = district;
                _rotationOrder.Add(districtId);
                _rotationOrder.Sort();

                if (hadRotation)
                {
                    int nextIndex = _rotationOrder.IndexOf(currentNextId);
                    if (nextIndex >= 0)
                    {
                        _rotationCursor = nextIndex;
                    }
                }
            }
            else
            {
                district.SetDemand(demandMw);
            }
        }

        public bool RemoveDistrict(uint districtId)
        {
            // Capture the next district by ID before removal so a stale index cannot skip it.
            uint nextDistrictId = 0u;
            bool hadNext = _rotationOrder.Count > 0;
            if (hadNext)
            {
                int index = _rotationCursor % _rotationOrder.Count;
                nextDistrictId = _rotationOrder[index];
            }

            bool removed = _districts.Remove(districtId);
            if (removed)
            {
                _rotationOrder.Remove(districtId);
                if (_rotationOrder.Count == 0)
                {
                    _rotationCursor = 0;
                }
                else
                {
                    if (hadNext)
                    {
                        int nextIndex = _rotationOrder.IndexOf(nextDistrictId);
                        if (nextIndex >= 0)
                        {
                            _rotationCursor = nextIndex;
                        }
                        else if (districtId == nextDistrictId)
                        {
                            // The next district was removed; advance to its successor in ID order.
                            _rotationCursor = 0;
                            for (int i = 0; i < _rotationOrder.Count; i++)
                            {
                                if (_rotationOrder[i] > districtId)
                                {
                                    _rotationCursor = i;
                                    break;
                                }
                            }
                        }
                        else
                        {
                            _rotationCursor = _rotationCursor % _rotationOrder.Count;
                        }
                    }
                    else
                    {
                        _rotationCursor = 0;
                    }
                }
            }

            return removed;
        }

        /// <summary>
        /// Rebalances allocations. When deficit exists, sheds whole districts in rolling order
        /// until remaining demand fits capacity. The rotation cursor advances past every
        /// district considered (including skipped zero-demand districts) so blackouts roll
        /// across ticks.
        /// </summary>
        public void Rebalance()
        {
            TotalDemandMw = 0L;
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

            long deficit = TotalDemandMw - CapacityMw;
            if (deficit <= 0L)
            {
                _rotationCursor = _rotationCursor % _rotationOrder.Count;
                return;
            }

            long shedMw = 0L;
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
            if (TotalAllocatedMw < 0L)
            {
                TotalAllocatedMw = 0L;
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

        /// <summary>
        /// Computes (value * factor) / divisor with truncation without overflowing the
        /// intermediate product. All values are non-negative and divisor is positive.
        /// </summary>
        internal static long QuotientAndRemainderProduct(long value, long factor, long divisor)
        {
            long quotient = value / divisor;
            long remainder = value % divisor;
            long part1 = checked(quotient * factor);
            long part2 = (remainder * factor) / divisor;
            return checked(part1 + part2);
        }

        internal long AccrueInterestPreview()
        {
            if (OutstandingPrincipalMinor <= 0L || RateBpPerPeriod <= 0)
            {
                return 0L;
            }

            return QuotientAndRemainderProduct(OutstandingPrincipalMinor, RateBpPerPeriod, 10000L);
        }

        internal void ServicePreview(long budgetMinor, long previewedInterest, out long interestPaid, out long principalPaid)
        {
            interestPaid = 0L;
            principalPaid = 0L;
            if (budgetMinor <= 0L)
            {
                return;
            }

            long remaining = budgetMinor;
            long payInterest = checked(AccruedInterestMinor + previewedInterest);
            if (payInterest > remaining)
            {
                payInterest = remaining;
            }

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

            principalPaid = duePrincipal;
        }

        internal void CommitService(long interestAccrued, long interestPaid, long principalPaid)
        {
            AccruedInterestMinor = checked(AccruedInterestMinor + interestAccrued - interestPaid);
            OutstandingPrincipalMinor -= principalPaid;
            if (principalPaid > 0L && PeriodsRemaining > 0)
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
            uint bondId = _nextBondId;
            var bond = new EmergencyBond(bondId, principalMinor, rateBpPerPeriod, maturityPeriods);
            long newIssued = checked(IssuedPrincipalMinor + principalMinor);
            long newOutstanding = checked(OutstandingPrincipalMinor + principalMinor);

            _bonds.Add(bondId, bond);
            _nextBondId = checked(bondId + 1u);
            IssuedPrincipalMinor = newIssued;
            OutstandingPrincipalMinor = newOutstanding;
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

            // Stage every per-bond change; commit only after all totals validate.
            var staged = new List<Action>();
            foreach (KeyValuePair<uint, EmergencyBond> pair in _bonds)
            {
                EmergencyBond bond = pair.Value;
                if (bond.IsRetired)
                {
                    continue;
                }

                long bondInterest = bond.AccrueInterestPreview();
                long stagedAccrued = checked(interestAccrued + bondInterest);
                long localBudget = budget;
                bond.ServicePreview(localBudget, bondInterest, out long iPaid, out long pPaid);
                long stagedPaid = checked(interestPaid + iPaid);
                long stagedPrincipal = checked(principalPaid + pPaid);
                long stagedBudget = localBudget - (iPaid + pPaid);
                if (stagedBudget < 0L)
                {
                    stagedBudget = 0L;
                }

                interestAccrued = stagedAccrued;
                interestPaid = stagedPaid;
                principalPaid = stagedPrincipal;
                budget = stagedBudget;
                serviced++;
                staged.Add(() => bond.CommitService(bondInterest, iPaid, pPaid));
            }

            long newInterestAccrued = checked(InterestAccruedMinor + interestAccrued);
            long newInterestPaid = checked(InterestPaidMinor + interestPaid);
            long newRedeemed = checked(RedeemedPrincipalMinor + principalPaid);
            long newOutstanding = checked(OutstandingPrincipalMinor - principalPaid);
            if (newOutstanding < 0L)
            {
                throw new InvalidOperationException("Bond ledger conservation violated: outstanding principal went negative.");
            }

            for (int i = 0; i < staged.Count; i++)
            {
                staged[i]();
            }

            InterestAccruedMinor = newInterestAccrued;
            InterestPaidMinor = newInterestPaid;
            RedeemedPrincipalMinor = newRedeemed;
            OutstandingPrincipalMinor = newOutstanding;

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
        public long TotalHousingCapacity
        {
            get
            {
                long sum = 0L;
                foreach (KeyValuePair<uint, SafeHousingSite> pair in _housing)
                {
                    sum += pair.Value.Capacity;
                }

                return sum;
            }
        }

        public long TotalHousingOccupied
        {
            get
            {
                long sum = 0L;
                foreach (KeyValuePair<uint, SafeHousingSite> pair in _housing)
                {
                    sum += pair.Value.Occupied;
                }

                return sum;
            }
        }

        private readonly ReadOnlyCollection<RefugeeDisplacementRecord> _recordsView;

        public RefugeeInflowTracker()
        {
            _recordsView = new ReadOnlyCollection<RefugeeDisplacementRecord>(_records);
        }

        public IReadOnlyList<RefugeeDisplacementRecord> Records { get { return _recordsView; } }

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

            long newDisplaced = (long)TotalDisplaced + population;
            long newPending = (long)Pending + population;
            if (newDisplaced > int.MaxValue || newPending > int.MaxValue)
            {
                throw new OverflowException("Refugee displacement total would exceed int range.");
            }

            var record = new RefugeeDisplacementRecord(sourceTileId, cause, population);

            _records.Add(record);
            TotalDisplaced = (int)newDisplaced;
            Pending = (int)newPending;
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
        /// Applies strain inputs (each 0..10000 bp). The weighted incoming strain determines the
        /// fraction of remaining exhaustion headroom added (integer truncation). Weights:
        /// casualty 40%, blackout 30%, tax 30%. Out-of-range inputs are rejected before any
        /// stored state changes.
        /// </summary>
        public int ApplyStrain(int casualtyBp, int blackoutBp, int taxStrainBp)
        {
            int casualty = ClampBp(casualtyBp, nameof(casualtyBp));
            int blackout = ClampBp(blackoutBp, nameof(blackoutBp));
            int tax = ClampBp(taxStrainBp, nameof(taxStrainBp));

            int incoming = (casualty * 4000 + blackout * 3000 + tax * 3000) / 10000;
            int next = ExhaustionBp + ((incoming * (MaxBp - ExhaustionBp)) / MaxBp);
            if (next < ExhaustionBp && incoming > 0)
            {
                next = ExhaustionBp + 1;
            }

            CasualtyStrainBp = casualty;
            BlackoutStrainBp = blackout;
            TaxStrainBp = tax;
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
            if (PowerGrid.TotalDemandMw <= 0L)
            {
                return 0;
            }

            long unserved = PowerGrid.TotalDemandMw - PowerGrid.TotalAllocatedMw;
            if (unserved <= 0L)
            {
                return 0;
            }

            // unserved >= demand implies a 100% blackout ratio. Return the cap before the
            // multiplication to avoid long overflow; unserved never exceeds demand in practice,
            // but callers/reflection could make the ratio large enough to overflow * 10000L.
            if (unserved >= PowerGrid.TotalDemandMw)
            {
                return WarExhaustionState.MaxBp;
            }

            // Quotient-and-remainder arithmetic preserves truncation of
            // (unserved * 10000) / demand without overflowing the intermediate product.
            return (int)EmergencyBond.QuotientAndRemainderProduct(unserved, WarExhaustionState.MaxBp, PowerGrid.TotalDemandMw);
        }

        public void AssertConservation()
        {
            Bonds.AssertConservation();
            Refugees.AssertConservation();
        }
    }
}
