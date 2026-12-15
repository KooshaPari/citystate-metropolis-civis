using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Economy
{
    /// <summary>
    /// Physical housing site supplying domestic commuting labor for a polity (Player or AI).
    /// Pure integer / basis-point fields.
    /// </summary>
    public sealed class HousingSite
    {
        public uint SiteId { get; set; }
        public uint PolityId { get; set; }
        public string Name { get; set; } = string.Empty;
        public TileCoord Tile { get; set; }
        public int Capacity { get; set; }
        public int FoodSuppliedBp { get; set; } = CivisConstants.BasisPointsMax;

        public int EffectiveAvailableWorkers
        {
            get
            {
                if (Capacity <= 0)
                {
                    return 0;
                }

                int foodBp = ContractMath.Clamp(FoodSuppliedBp, 2500, CivisConstants.BasisPointsMax);
                return (int)((Capacity * (long)foodBp) / CivisConstants.BasisPointsMax);
            }
        }
    }

    public readonly struct FacilityWorkDemand
    {
        public readonly uint FacilitySiteId;
        public readonly string FacilityName;
        public readonly int ManpowerRequired;
        public readonly int RoadDistanceMeters;
        public readonly int RoadCongestionBp;

        public FacilityWorkDemand(
            uint facilitySiteId,
            string facilityName,
            int manpowerRequired,
            int roadDistanceMeters,
            int roadCongestionBp)
        {
            FacilitySiteId = facilitySiteId;
            FacilityName = facilityName ?? string.Empty;
            ManpowerRequired = manpowerRequired < 0 ? 0 : manpowerRequired;
            RoadDistanceMeters = roadDistanceMeters < 0 ? 0 : roadDistanceMeters;
            RoadCongestionBp = ContractMath.Clamp(roadCongestionBp, 0, CivisConstants.BasisPointsMax);
        }
    }

    /// <summary>
    /// Explicit daily commuting trip linking a housing origin or foreign guest-worker
    /// treaty to a workplace facility, with integer road-distance &amp; congestion penalties.
    /// </summary>
    public sealed class WorkerTrip
    {
        public string TripId { get; set; } = string.Empty;
        public uint PolityId { get; set; }
        public uint OriginHousingSiteId { get; set; }
        public uint WorkFacilitySiteId { get; set; }
        public int AssignedWorkers { get; set; }
        public int RoadDistanceMeters { get; set; }
        public int CongestionBp { get; set; }
        public int CommutePenaltyBp { get; set; }
        public int EffectiveEfficiencyBp { get; set; }
        public bool IsForeignGuestWorker { get; set; }
        public uint SourcePolityId { get; set; }
    }

    /// <summary>
    /// Bilateral foreign guest-worker treaty allowing friendly/allied polities to export
    /// surplus labor in exchange for daily CivisLedger wage transfers. Automatically
    /// recalled if diplomacy degrades to Hostile/Escalating/Sanctioned/ActiveConflict.
    /// </summary>
    public sealed class ForeignGuestWorkerTreaty
    {
        public string TreatyId { get; set; } = string.Empty;
        public uint HostPolityId { get; set; }
        public uint SenderPolityId { get; set; }
        public int MaxWorkers { get; set; }
        public int ActiveWorkers { get; set; }
        public long DailyWageMinorPerWorker { get; set; }
        public bool Active { get; set; }
        public int SignedDay { get; set; }
        public int RecalledDay { get; set; } = -1;
        public string RecallReason { get; set; } = string.Empty;
    }

    public sealed class FacilityLaborAllocation
    {
        public uint FacilitySiteId { get; set; }
        public int RequiredWorkers { get; set; }
        public int AssignedDomesticWorkers { get; set; }
        public int AssignedGuestWorkers { get; set; }
        public int TotalAssignedWorkers => AssignedDomesticWorkers + AssignedGuestWorkers;
        public int ShortfallWorkers => RequiredWorkers > TotalAssignedWorkers ? RequiredWorkers - TotalAssignedWorkers : 0;
        public int AverageCommutePenaltyBp { get; set; }
        public int LaborEfficiencyBp { get; set; }
    }

    public sealed class PolityLaborSnapshot
    {
        public uint PolityId { get; set; }
        public int Day { get; set; }
        public int DomesticHousingCapacity { get; set; }
        public int DomesticAvailableWorkers { get; set; }
        public int ForeignGuestWorkersImported { get; set; }
        public int ForeignGuestWorkersExported { get; set; }
        public int TotalRequiredWorkers { get; set; }
        public int TotalAssignedWorkers { get; set; }
        public int AverageCommutePenaltyBp { get; set; }
        public int LaborEfficiencyBp { get; set; }
        public long DailyGuestWagePaidMinor { get; set; }
        public long DailyGuestWageReceivedMinor { get; set; }
        public int GuestWorkersRecalledCount { get; set; }
        public string LastRecallReason { get; set; } = string.Empty;
        public IReadOnlyList<WorkerTrip> Trips { get; set; } = Array.Empty<WorkerTrip>();
        public IReadOnlyDictionary<uint, FacilityLaborAllocation> FacilityAllocations { get; set; } =
            new Dictionary<uint, FacilityLaborAllocation>();
    }

    /// <summary>
    /// Manor Lords / Workers &amp; Resources commuting and bilateral foreign guest-worker
    /// labor service. Uses pure integer/basis-point math and double-entry CivisLedger
    /// postings for all guest-worker wage transfers.
    /// </summary>
    public sealed class CommutingAndLaborService
    {
        public const int MaxDistancePenaltyBp = 4500;
        public const int MaxCongestionPenaltyBp = 4500;
        public const int MaxTotalCommutePenaltyBp = 8500;
        public const int DistancePerThousandBpMeters = 5000;
        public const int GuestWorkerBorderCrossingMeters = 1200;

        private readonly SortedDictionary<uint, HousingSite> _housingSites =
            new SortedDictionary<uint, HousingSite>();
        private readonly SortedDictionary<string, ForeignGuestWorkerTreaty> _treaties =
            new SortedDictionary<string, ForeignGuestWorkerTreaty>(StringComparer.Ordinal);
        private readonly Dictionary<uint, PolityLaborSnapshot> _lastSnapshots =
            new Dictionary<uint, PolityLaborSnapshot>();
        private readonly Dictionary<uint, int> _recalledCountByHost =
            new Dictionary<uint, int>();
        private readonly Dictionary<uint, string> _lastRecallReasonByHost =
            new Dictionary<uint, string>();
        private readonly Dictionary<uint, long> _dailyWagesReceivedBySender =
            new Dictionary<uint, long>();
        private readonly Dictionary<uint, int> _dailyExportedBySender =
            new Dictionary<uint, int>();

        private long _treatySeq;

        public IReadOnlyDictionary<uint, HousingSite> HousingSites => _housingSites;
        public IReadOnlyDictionary<string, ForeignGuestWorkerTreaty> GuestWorkerTreaties => _treaties;

        public void RegisterHousingSite(HousingSite site)
        {
            if (site == null)
            {
                throw new ArgumentNullException(nameof(site));
            }

            if (site.SiteId == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(site), "HousingSite.SiteId must be non-zero.");
            }

            if (site.Capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(site), "HousingSite.Capacity must be non-negative.");
            }

            site.FoodSuppliedBp = ContractMath.Clamp(site.FoodSuppliedBp, 0, CivisConstants.BasisPointsMax);
            _housingSites[site.SiteId] = site;
        }

        public void UpdateHousingCapacity(uint siteId, int capacity, int foodSuppliedBp = CivisConstants.BasisPointsMax)
        {
            if (capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Housing capacity must be non-negative.");
            }

            if (!_housingSites.TryGetValue(siteId, out HousingSite site))
            {
                throw new ArgumentException("Unknown housing site id: " + siteId, nameof(siteId));
            }

            site.Capacity = capacity;
            site.FoodSuppliedBp = ContractMath.Clamp(foodSuppliedBp, 0, CivisConstants.BasisPointsMax);
        }

        public static bool IsDiplomacyEligibleForGuestWorkers(DiplomaticRelationState relation)
        {
            if (relation == null)
            {
                return false;
            }

            if (relation.Standing <= -200)
            {
                return false;
            }

            return relation.State == DiplomaticState.Cooperative
                || relation.State == DiplomaticState.Alliance
                || relation.State == DiplomaticState.Deescalating;
        }

        public static bool IsDiplomacyHostileForRecall(DiplomaticRelationState relation)
        {
            if (relation == null)
            {
                return true;
            }

            if (relation.Standing <= -200)
            {
                return true;
            }

            return relation.State == DiplomaticState.ActiveConflict
                || relation.State == DiplomaticState.Escalating
                || relation.State == DiplomaticState.Sanctioned
                || relation.State == DiplomaticState.ColdWar;
        }

        public ForeignGuestWorkerTreaty SignGuestWorkerTreaty(
            CivisWorldState world,
            uint hostPolityId,
            uint senderPolityId,
            int maxWorkers,
            long dailyWageMinorPerWorker,
            int currentDay)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (hostPolityId == senderPolityId)
            {
                throw new ArgumentException("Guest worker treaty requires two distinct polities.");
            }

            if (!world.Polities.ContainsKey(hostPolityId) || !world.Polities.ContainsKey(senderPolityId))
            {
                throw new ArgumentException("Unknown host or sender polity for guest worker treaty.");
            }

            if (maxWorkers <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxWorkers), "MaxWorkers must be positive.");
            }

            if (dailyWageMinorPerWorker <= 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(dailyWageMinorPerWorker), "DailyWageMinorPerWorker must be positive.");
            }

            DiplomaticRelationState rel = world.GetOrCreateRelation(hostPolityId, senderPolityId);
            if (!IsDiplomacyEligibleForGuestWorkers(rel))
            {
                throw new InvalidOperationException(
                    "Cannot sign guest worker treaty while diplomacy state is " + rel.State
                    + " (standing " + rel.Standing + ").");
            }

            _treatySeq = checked(_treatySeq + 1L);
            string id = "gwt/" + _treatySeq.ToString("D4", CultureInfo.InvariantCulture);
            var treaty = new ForeignGuestWorkerTreaty
            {
                TreatyId = id,
                HostPolityId = hostPolityId,
                SenderPolityId = senderPolityId,
                MaxWorkers = maxWorkers,
                ActiveWorkers = 0,
                DailyWageMinorPerWorker = dailyWageMinorPerWorker,
                Active = true,
                SignedDay = currentDay,
                RecalledDay = -1,
                RecallReason = string.Empty
            };

            _treaties[id] = treaty;
            return treaty;
        }

        /// <summary>
        /// Evaluates every active guest-worker treaty against current bilateral diplomacy.
        /// Automatically recalls all guest workers when diplomacy degrades to hostile/conflict.
        /// </summary>
        public int EvaluateGuestWorkerTreatiesAndRecalls(CivisWorldState world, int currentDay)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            int totalRecalledThisPass = 0;
            foreach (ForeignGuestWorkerTreaty treaty in _treaties.Values)
            {
                if (!treaty.Active)
                {
                    continue;
                }

                DiplomaticRelationState rel = world.GetOrCreateRelation(treaty.HostPolityId, treaty.SenderPolityId);
                if (IsDiplomacyHostileForRecall(rel))
                {
                    int recalled = treaty.ActiveWorkers > 0 ? treaty.ActiveWorkers : treaty.MaxWorkers;
                    treaty.Active = false;
                    treaty.ActiveWorkers = 0;
                    treaty.RecalledDay = currentDay;
                    treaty.RecallReason = "diplomacy_degraded:" + rel.State;

                    _recalledCountByHost[treaty.HostPolityId] =
                        (_recalledCountByHost.TryGetValue(treaty.HostPolityId, out int prior) ? prior : 0) + recalled;
                    _lastRecallReasonByHost[treaty.HostPolityId] = treaty.RecallReason;
                    totalRecalledThisPass = checked(totalRecalledThisPass + recalled);
                }
            }

            return totalRecalledThisPass;
        }

        /// <summary>
        /// Pure integer commuting penalty (0..8500 bp) combining road distance and live road
        /// congestion (0..10000 bp).
        /// </summary>
        public static int ComputeCommutePenaltyBp(int roadDistanceMeters, int congestionBp)
        {
            int clampedDist = roadDistanceMeters < 0 ? 0 : roadDistanceMeters;
            int clampedCong = ContractMath.Clamp(congestionBp, 0, CivisConstants.BasisPointsMax);

            int distancePenalty = (int)Math.Min(
                MaxDistancePenaltyBp,
                ((long)clampedDist * 1000L) / DistancePerThousandBpMeters);
            int congestionPenalty = (int)(((long)clampedCong * MaxCongestionPenaltyBp) / CivisConstants.BasisPointsMax);

            return ContractMath.Clamp(distancePenalty + congestionPenalty, 0, MaxTotalCommutePenaltyBp);
        }

        public void BeginDayCycle()
        {
            _dailyWagesReceivedBySender.Clear();
            _dailyExportedBySender.Clear();
        }

        public PolityLaborSnapshot AllocateAndSettleDailyLabor(
            CivisWorldState world,
            uint polityId,
            IReadOnlyList<FacilityWorkDemand> demands,
            int currentDay)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (!world.Polities.TryGetValue(polityId, out PolityState polity))
            {
                throw new ArgumentException("Unknown polityId: " + polityId, nameof(polityId));
            }

            var domesticSites = new List<HousingSite>();
            int totalDomesticCapacity = 0;
            int totalDomesticAvailable = 0;
            foreach (HousingSite hs in _housingSites.Values)
            {
                if (hs.PolityId == polityId)
                {
                    domesticSites.Add(hs);
                    totalDomesticCapacity = checked(totalDomesticCapacity + hs.Capacity);
                    totalDomesticAvailable = checked(totalDomesticAvailable + hs.EffectiveAvailableWorkers);
                }
            }

            // Track remaining available domestic workers per housing site.
            var siteRemaining = new int[domesticSites.Count];
            for (int i = 0; i < domesticSites.Count; i++)
            {
                siteRemaining[i] = domesticSites[i].EffectiveAvailableWorkers;
            }

            // Deduct workers already exported by this polity under active treaties where it is the sender.
            int alreadyExported = _dailyExportedBySender.TryGetValue(polityId, out int exp) ? exp : 0;
            int exportToDeduct = alreadyExported;
            for (int i = 0; i < siteRemaining.Length && exportToDeduct > 0; i++)
            {
                int take = Math.Min(siteRemaining[i], exportToDeduct);
                siteRemaining[i] -= take;
                exportToDeduct -= take;
            }

            // Collect active guest-worker import treaties for this host polity.
            var activeImportTreaties = new List<ForeignGuestWorkerTreaty>();
            foreach (ForeignGuestWorkerTreaty t in _treaties.Values)
            {
                if (t.Active && t.HostPolityId == polityId)
                {
                    t.ActiveWorkers = 0;
                    activeImportTreaties.Add(t);
                }
            }

            var treatyRemaining = new int[activeImportTreaties.Count];
            for (int i = 0; i < activeImportTreaties.Count; i++)
            {
                ForeignGuestWorkerTreaty t = activeImportTreaties[i];
                int senderAvailable = ComputeSenderSurplusWorkers(t.SenderPolityId);
                treatyRemaining[i] = Math.Min(t.MaxWorkers, senderAvailable);
            }

            string hostOwnerKey = "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
            long hostCashAvailable = world.Ledger.Balance(hostOwnerKey, "cash");

            var trips = new List<WorkerTrip>();
            var allocations = new Dictionary<uint, FacilityLaborAllocation>();
            int totalRequired = 0;
            int totalAssigned = 0;
            int totalImported = 0;
            long totalWeightedPenalty = 0L;
            long totalWeightedEff = 0L;
            long totalGuestWagesPaid = 0L;
            int tripIndex = 0;

            var sortedDemands = new List<FacilityWorkDemand>(demands ?? Array.Empty<FacilityWorkDemand>());
            sortedDemands.Sort((a, b) => a.FacilitySiteId.CompareTo(b.FacilitySiteId));

            for (int d = 0; d < sortedDemands.Count; d++)
            {
                FacilityWorkDemand demand = sortedDemands[d];
                totalRequired = checked(totalRequired + demand.ManpowerRequired);

                var alloc = new FacilityLaborAllocation
                {
                    FacilitySiteId = demand.FacilitySiteId,
                    RequiredWorkers = demand.ManpowerRequired
                };

                if (demand.ManpowerRequired == 0)
                {
                    alloc.AverageCommutePenaltyBp = 0;
                    alloc.LaborEfficiencyBp = CivisConstants.BasisPointsMax;
                    allocations[demand.FacilitySiteId] = alloc;
                    continue;
                }

                int stillNeeded = demand.ManpowerRequired;
                long facilityWeightedPenalty = 0L;
                long facilityWeightedEff = 0L;

                // 1. Allocate domestic housing commuters first.
                int domesticPenaltyBp = ComputeCommutePenaltyBp(demand.RoadDistanceMeters, demand.RoadCongestionBp);
                int domesticEffBp = CivisConstants.BasisPointsMax - domesticPenaltyBp;

                for (int s = 0; s < domesticSites.Count && stillNeeded > 0; s++)
                {
                    if (siteRemaining[s] <= 0)
                    {
                        continue;
                    }

                    int assign = Math.Min(siteRemaining[s], stillNeeded);
                    siteRemaining[s] -= assign;
                    stillNeeded -= assign;
                    alloc.AssignedDomesticWorkers += assign;
                    totalAssigned += assign;

                    facilityWeightedPenalty = checked(facilityWeightedPenalty + (long)assign * domesticPenaltyBp);
                    facilityWeightedEff = checked(facilityWeightedEff + (long)assign * domesticEffBp);
                    totalWeightedPenalty = checked(totalWeightedPenalty + (long)assign * domesticPenaltyBp);
                    totalWeightedEff = checked(totalWeightedEff + (long)assign * domesticEffBp);

                    tripIndex++;
                    trips.Add(new WorkerTrip
                    {
                        TripId = "trip/" + polityId + "/" + currentDay + "/" + tripIndex,
                        PolityId = polityId,
                        OriginHousingSiteId = domesticSites[s].SiteId,
                        WorkFacilitySiteId = demand.FacilitySiteId,
                        AssignedWorkers = assign,
                        RoadDistanceMeters = demand.RoadDistanceMeters,
                        CongestionBp = demand.RoadCongestionBp,
                        CommutePenaltyBp = domesticPenaltyBp,
                        EffectiveEfficiencyBp = domesticEffBp,
                        IsForeignGuestWorker = false,
                        SourcePolityId = polityId
                    });
                }

                // 2. Fill remaining workforce deficit using bilateral Foreign Guest Worker treaties.
                int guestDistance = checked(demand.RoadDistanceMeters + GuestWorkerBorderCrossingMeters);
                int guestPenaltyBp = ComputeCommutePenaltyBp(guestDistance, demand.RoadCongestionBp);
                int guestEffBp = CivisConstants.BasisPointsMax - guestPenaltyBp;

                for (int ti = 0; ti < activeImportTreaties.Count && stillNeeded > 0; ti++)
                {
                    if (treatyRemaining[ti] <= 0)
                    {
                        continue;
                    }

                    ForeignGuestWorkerTreaty treaty = activeImportTreaties[ti];
                    long maxAffordableWorkers = treaty.DailyWageMinorPerWorker > 0L
                        ? hostCashAvailable / treaty.DailyWageMinorPerWorker
                        : 0L;
                    if (maxAffordableWorkers <= 0L)
                    {
                        continue;
                    }

                    int assign = (int)Math.Min(Math.Min(treatyRemaining[ti], stillNeeded), maxAffordableWorkers);
                    if (assign <= 0)
                    {
                        continue;
                    }

                    long wageCost = checked((long)assign * treaty.DailyWageMinorPerWorker);
                    hostCashAvailable -= wageCost;
                    totalGuestWagesPaid = checked(totalGuestWagesPaid + wageCost);
                    treatyRemaining[ti] -= assign;
                    treaty.ActiveWorkers = checked(treaty.ActiveWorkers + assign);
                    stillNeeded -= assign;
                    alloc.AssignedGuestWorkers += assign;
                    totalImported = checked(totalImported + assign);
                    totalAssigned = checked(totalAssigned + assign);

                    // Double-entry wage settlement: host pays cash -> expense; sender receives cash <- revenue.
                    string senderOwnerKey = "polity:" + treaty.SenderPolityId.ToString(CultureInfo.InvariantCulture);
                    string memo = "guest_wages:" + treaty.TreatyId + ":day_" + currentDay.ToString(CultureInfo.InvariantCulture);
                    world.Ledger.Post(hostOwnerKey, "expense", "cash", wageCost, memo, world.CurrentTick);
                    world.Ledger.Post(senderOwnerKey, "cash", "revenue", wageCost, memo, world.CurrentTick);

                    polity.TreasuryMinor = world.Ledger.Balance(hostOwnerKey, "cash");
                    if (world.Polities.TryGetValue(treaty.SenderPolityId, out PolityState senderPolity))
                    {
                        senderPolity.TreasuryMinor = world.Ledger.Balance(senderOwnerKey, "cash");
                    }

                    _dailyWagesReceivedBySender[treaty.SenderPolityId] =
                        (_dailyWagesReceivedBySender.TryGetValue(treaty.SenderPolityId, out long prevWage) ? prevWage : 0L) + wageCost;
                    _dailyExportedBySender[treaty.SenderPolityId] =
                        (_dailyExportedBySender.TryGetValue(treaty.SenderPolityId, out int prevExp) ? prevExp : 0) + assign;

                    facilityWeightedPenalty = checked(facilityWeightedPenalty + (long)assign * guestPenaltyBp);
                    facilityWeightedEff = checked(facilityWeightedEff + (long)assign * guestEffBp);
                    totalWeightedPenalty = checked(totalWeightedPenalty + (long)assign * guestPenaltyBp);
                    totalWeightedEff = checked(totalWeightedEff + (long)assign * guestEffBp);

                    tripIndex++;
                    trips.Add(new WorkerTrip
                    {
                        TripId = "trip/" + polityId + "/" + currentDay + "/" + tripIndex,
                        PolityId = polityId,
                        OriginHousingSiteId = 0,
                        WorkFacilitySiteId = demand.FacilitySiteId,
                        AssignedWorkers = assign,
                        RoadDistanceMeters = guestDistance,
                        CongestionBp = demand.RoadCongestionBp,
                        CommutePenaltyBp = guestPenaltyBp,
                        EffectiveEfficiencyBp = guestEffBp,
                        IsForeignGuestWorker = true,
                        SourcePolityId = treaty.SenderPolityId
                    });
                }

                // Facility labor efficiency combines staffing fill-rate and commuting efficiency (pure integer).
                if (alloc.TotalAssignedWorkers > 0)
                {
                    alloc.AverageCommutePenaltyBp = (int)(facilityWeightedPenalty / alloc.TotalAssignedWorkers);
                    // Unstaffed slots contribute 0 efficiency.
                    alloc.LaborEfficiencyBp = ContractMath.Clamp(
                        (int)(facilityWeightedEff / demand.ManpowerRequired),
                        0,
                        CivisConstants.BasisPointsMax);
                }
                else
                {
                    alloc.AverageCommutePenaltyBp = domesticPenaltyBp;
                    alloc.LaborEfficiencyBp = 0;
                }

                allocations[demand.FacilitySiteId] = alloc;
            }

            int avgPenaltyBp = totalAssigned > 0 ? (int)(totalWeightedPenalty / totalAssigned) : 0;
            int polityEfficiencyBp = totalRequired > 0
                ? ContractMath.Clamp((int)(totalWeightedEff / totalRequired), 0, CivisConstants.BasisPointsMax)
                : CivisConstants.BasisPointsMax;

            int recalledCount = _recalledCountByHost.TryGetValue(polityId, out int rc) ? rc : 0;
            string recallReason = _lastRecallReasonByHost.TryGetValue(polityId, out string rr) ? rr : string.Empty;
            long wagesReceived = _dailyWagesReceivedBySender.TryGetValue(polityId, out long wr) ? wr : 0L;
            int exportedCount = _dailyExportedBySender.TryGetValue(polityId, out int ec) ? ec : 0;

            var snapshot = new PolityLaborSnapshot
            {
                PolityId = polityId,
                Day = currentDay,
                DomesticHousingCapacity = totalDomesticCapacity,
                DomesticAvailableWorkers = totalDomesticAvailable,
                ForeignGuestWorkersImported = totalImported,
                ForeignGuestWorkersExported = exportedCount,
                TotalRequiredWorkers = totalRequired,
                TotalAssignedWorkers = totalAssigned,
                AverageCommutePenaltyBp = avgPenaltyBp,
                LaborEfficiencyBp = polityEfficiencyBp,
                DailyGuestWagePaidMinor = totalGuestWagesPaid,
                DailyGuestWageReceivedMinor = wagesReceived,
                GuestWorkersRecalledCount = recalledCount,
                LastRecallReason = recallReason,
                Trips = trips.AsReadOnly(),
                FacilityAllocations = allocations
            };

            _lastSnapshots[polityId] = snapshot;
            return snapshot;
        }

        public bool TryGetLastSnapshot(uint polityId, out PolityLaborSnapshot snapshot)
        {
            return _lastSnapshots.TryGetValue(polityId, out snapshot);
        }

        private int ComputeSenderSurplusWorkers(uint senderPolityId)
        {
            int available = 0;
            foreach (HousingSite hs in _housingSites.Values)
            {
                if (hs.PolityId == senderPolityId)
                {
                    available = checked(available + hs.EffectiveAvailableWorkers);
                }
            }

            int alreadyExported = _dailyExportedBySender.TryGetValue(senderPolityId, out int exp) ? exp : 0;
            int remaining = available - alreadyExported;
            return remaining > 0 ? remaining : 0;
        }
    }
}
