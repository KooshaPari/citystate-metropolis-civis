using System;
using System.Collections.Generic;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Economy
{
    /// <summary>
    /// Pure integer city-to-war economic input snapshot. Updated identically from
    /// LotManager.lots (Player city) or built CivilianDistrict/PowerIndustrialYard
    /// facilities (Opposing AI polities).
    /// </summary>
    public readonly struct CityLotSummary
    {
        public readonly uint PolityId;
        public readonly int ResidentialLotCount;
        public readonly int CommercialLotCount;
        public readonly int IndustrialLotCount;
        public readonly int TotalHousingCapacity;
        public readonly int ActivePopulation;
        public readonly int IndustrialCapacityUnits;
        public readonly long DailyTaxRevenueMinor;
        public readonly int AverageRoadCongestionBp;

        public CityLotSummary(
            uint polityId,
            int residentialLotCount,
            int commercialLotCount,
            int industrialLotCount,
            int totalHousingCapacity,
            int activePopulation,
            int industrialCapacityUnits,
            long dailyTaxRevenueMinor,
            int averageRoadCongestionBp = 0)
        {
            if (residentialLotCount < 0 || commercialLotCount < 0 || industrialLotCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(residentialLotCount), "Lot counts must be non-negative.");
            }

            if (totalHousingCapacity < 0 || activePopulation < 0 || industrialCapacityUnits < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalHousingCapacity), "Capacities must be non-negative.");
            }

            if (dailyTaxRevenueMinor < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(dailyTaxRevenueMinor), "DailyTaxRevenueMinor must be non-negative.");
            }

            PolityId = polityId;
            ResidentialLotCount = residentialLotCount;
            CommercialLotCount = commercialLotCount;
            IndustrialLotCount = industrialLotCount;
            TotalHousingCapacity = totalHousingCapacity;
            ActivePopulation = activePopulation;
            IndustrialCapacityUnits = industrialCapacityUnits;
            DailyTaxRevenueMinor = dailyTaxRevenueMinor;
            AverageRoadCongestionBp = ContractMath.Clamp(averageRoadCongestionBp, 0, CivisConstants.BasisPointsMax);
        }
    }

    /// <summary>
    /// Concrete constructed (or under-construction) functional facility instance belonging
    /// to either the Player or an Opposing AI polity under identical rules.
    /// </summary>
    public sealed class FacilityInstance
    {
        public uint SiteId { get; set; }
        public uint PolityId { get; set; }
        public string StructureId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public TileCoord Tile { get; set; }
        public bool IsCoastal { get; set; }
        public int ConstructionDaysRemaining { get; set; }
        public int RoadDistanceToHousingMeters { get; set; }
        public string AccessRoadEdgeId { get; set; } = string.Empty;
        public uint PrimarySupplyDepotSiteId { get; set; }
        public int LastLaborEfficiencyBp { get; set; } = CivisConstants.BasisPointsMax;
        public int LastCommutePenaltyBp { get; set; }
        public bool IsStalled { get; set; }
        public MaterialGood? LastShortageGood { get; set; }
        public int LastDeficitPerDay { get; set; }
        public string StallReason { get; set; } = string.Empty;
        public bool IsOperational => ConstructionDaysRemaining <= 0;
    }

    public sealed class DailyEconomyReport
    {
        public int Day { get; set; }
        public long TotalTaxesCollectedMinor { get; set; }
        public long TotalUpkeepPaidMinor { get; set; }
        public long TotalProductionValueMinor { get; set; }
        public long TotalInputCogsMinor { get; set; }
        public int OperationalFacilities { get; set; }
        public int StalledFacilities { get; set; }
        public int GuestWorkersRecalled { get; set; }
        public Dictionary<uint, PolityLaborSnapshot> LaborSnapshots { get; } =
            new Dictionary<uint, PolityLaborSnapshot>();
    }

    /// <summary>
    /// Real material economy, commuting, and road-coupled logistics engine wrapping
    /// Wsii.Civis.Core's CivisLedger, CivisStore (FIFO inventory), and ConvoyService.
    /// Integer / basis-point math only; strict Player and AI rule symmetry.
    /// </summary>
    public sealed class MaterialEconomyEngine
    {
        private const uint CityLotSyntheticHousingOffset = 900000u;

        private readonly SortedDictionary<uint, FacilityInstance> _facilities =
            new SortedDictionary<uint, FacilityInstance>();
        private readonly Dictionary<uint, CityLotSummary> _cityLotSummaries =
            new Dictionary<uint, CityLotSummary>();
        private readonly Dictionary<uint, CivisLocationCapacity> _locationCapacities =
            new Dictionary<uint, CivisLocationCapacity>();

        public CivisWorldState World { get; }
        public GameCapabilityCatalog Catalog { get; }
        public CommutingAndLaborService Labor { get; }
        public RoadConvoyCoordinator Convoys { get; }
        public CausalShortageTracer ShortageTracer { get; }
        public int CurrentDay { get; private set; }

        public IReadOnlyDictionary<uint, FacilityInstance> Facilities => _facilities;
        public IReadOnlyDictionary<uint, CityLotSummary> CityLotSummaries => _cityLotSummaries;

        public MaterialEconomyEngine(
            CivisWorldState world,
            GameCapabilityCatalog catalog,
            CommutingAndLaborService labor = null,
            RoadConvoyCoordinator convoys = null)
        {
            World = world ?? throw new ArgumentNullException(nameof(world));
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            Labor = labor ?? new CommutingAndLaborService();
            Convoys = convoys ?? new RoadConvoyCoordinator();
            ShortageTracer = new CausalShortageTracer(this);
        }

        /// <summary>
        /// Ensures a polity has an initialized opening treasury in CivisLedger and
        /// zero-sum inventory accounting. Works identically for Player and AI polities.
        /// </summary>
        public void EnsurePolityAccounts(uint polityId, long openingCashMinor)
        {
            if (openingCashMinor < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(openingCashMinor), "Opening cash must be non-negative.");
            }

            if (!World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                throw new ArgumentException("Unknown polityId: " + polityId, nameof(polityId));
            }

            string ownerKey = OwnerKey(polityId);
            long existingCash = World.Ledger.Balance(ownerKey, "cash");
            if (existingCash == 0L && openingCashMinor > 0L)
            {
                World.Ledger.Post(ownerKey, "cash", "opening_equity", openingCashMinor, "economy_opening_cash", World.CurrentTick);
            }

            polity.TreasuryMinor = World.Ledger.Balance(ownerKey, "cash");
            World.AssertAllInvariants();
        }

        /// <summary>
        /// Seeds physical FIFO inventory stock at a site and posts the matching
        /// double-entry inventory/opening_equity ledger entry.
        /// </summary>
        public CivisLot SeedInitialStock(
            uint polityId,
            uint siteId,
            MaterialGood good,
            int quantity,
            long? overrideUnitCostMinor = null)
        {
            if (quantity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(quantity), "Seed quantity must be positive.");
            }

            if (!World.Polities.ContainsKey(polityId))
            {
                throw new ArgumentException("Unknown polityId: " + polityId, nameof(polityId));
            }

            if (!World.Sites.TryGetValue(siteId, out BaseSiteState site))
            {
                throw new ArgumentException("Unknown siteId: " + siteId, nameof(siteId));
            }

            MaterialGoodSpec spec = MaterialGoodRegistry.GetSpec(good);
            long unitCost = overrideUnitCostMinor ?? spec.BasePriceMinor;
            if (unitCost < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(overrideUnitCostMinor), "Unit cost must be non-negative.");
            }

            string ownerKey = OwnerKey(polityId);
            string custodian = "site:" + siteId.ToString(CultureInfo.InvariantCulture);
            CivisLot lot = World.Inventory.AddLot(
                ownerKey,
                custodian,
                siteId,
                spec.CoreResourceId,
                quantity,
                unitCost,
                World.CurrentTick);

            long totalValue = checked((long)quantity * unitCost);
            if (totalValue > 0L)
            {
                World.Ledger.Post(ownerKey, "inventory", "opening_equity", totalValue, "seed_stock:" + spec.Name, World.CurrentTick);
            }

            site.SupplyLevelBp = World.Inventory.ComputeSiteSupplyLevelBp(siteId);
            World.AssertAllInvariants();
            return lot;
        }

        /// <summary>
        /// Registers a functional civic or military facility from GameCapabilityCatalog.
        /// Enforces coastal and host capability constraints identically for Player and AI.
        /// </summary>
        public FacilityInstance RegisterFacility(
            uint polityId,
            uint siteId,
            string structureId,
            string displayName,
            TileCoord tile,
            bool isCoastal = false,
            int roadDistanceToHousingMeters = 500,
            string accessRoadEdgeId = "",
            uint primarySupplyDepotSiteId = 0,
            bool alreadyConstructed = true)
        {
            if (!World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                throw new ArgumentException("Unknown polityId: " + polityId, nameof(polityId));
            }

            if (!Catalog.IsBuildable(structureId, isCoastal, out string reason))
            {
                throw new InvalidOperationException(
                    "Structure '" + structureId + "' cannot be built at site " + siteId + ": " + reason);
            }

            if (_facilities.ContainsKey(siteId))
            {
                throw new InvalidOperationException("Facility already registered at siteId " + siteId + ".");
            }

            InfrastructureDefinition def = Catalog.GetRequired(structureId);

            if (!World.Sites.ContainsKey(siteId))
            {
                SiteType siteType = MapStructureToSiteType(def.Role);
                if (!PolityDevelopmentEngine.CanCreateNonHqWorldSite(World, siteType))
                {
                    throw new InvalidOperationException(
                        "Cannot register facility '" + structureId + "' at site " + siteId
                        + ": world site cap " + PolityDevelopmentEngine.MaxWorldSites + " reached.");
                }

                World.Sites[siteId] = new BaseSiteState
                {
                    SiteId = siteId,
                    Name = string.IsNullOrWhiteSpace(displayName) ? def.DisplayName : displayName,
                    Type = siteType,
                    OwnerPolityId = polityId,
                    Tile = tile,
                    SupplyLevelBp = 0
                };
            }

            if (!alreadyConstructed && def.BuildCostMinor > 0L)
            {
                string ownerKey = OwnerKey(polityId);
                long cash = World.Ledger.Balance(ownerKey, "cash");
                if (cash < def.BuildCostMinor)
                {
                    throw new LedgerException(
                        "Polity " + polityId + " lacks cash to build " + structureId
                        + " (need " + def.BuildCostMinor + ", have " + cash + ").");
                }

                World.Ledger.Post(
                    ownerKey,
                    "expense",
                    "cash",
                    def.BuildCostMinor,
                    "build_facility:" + structureId + ":" + siteId.ToString(CultureInfo.InvariantCulture),
                    World.CurrentTick);
                polity.TreasuryMinor = World.Ledger.Balance(ownerKey, "cash");
            }

            var instance = new FacilityInstance
            {
                SiteId = siteId,
                PolityId = polityId,
                StructureId = def.Id,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? def.DisplayName : displayName,
                Tile = tile,
                IsCoastal = isCoastal,
                ConstructionDaysRemaining = alreadyConstructed ? 0 : def.BuildDays,
                RoadDistanceToHousingMeters = roadDistanceToHousingMeters < 0 ? 0 : roadDistanceToHousingMeters,
                AccessRoadEdgeId = accessRoadEdgeId ?? string.Empty,
                PrimarySupplyDepotSiteId = primarySupplyDepotSiteId
            };

            _facilities[siteId] = instance;

            if (def.HousingCapacity > 0)
            {
                Labor.RegisterHousingSite(new HousingSite
                {
                    SiteId = siteId,
                    PolityId = polityId,
                    Name = instance.DisplayName,
                    Tile = tile,
                    Capacity = def.HousingCapacity,
                    FoodSuppliedBp = CivisConstants.BasisPointsMax
                });
            }

            if (def.StorageCapacityKg > 0L)
            {
                _locationCapacities[siteId] = new CivisLocationCapacity(def.StorageCapacityKg);
            }

            World.Sites[siteId].SupplyLevelBp = World.Inventory.ComputeSiteSupplyLevelBp(siteId);
            World.AssertAllInvariants();
            return instance;
        }

        /// <summary>
        /// Updates the city-to-war bridge input for a polity (Player LotManager.lots or
        /// derived AI settlement lots). Registers/updates city housing capacity for commuting.
        /// </summary>
        public void SubmitCityLotSummary(CityLotSummary summary)
        {
            if (!World.Polities.ContainsKey(summary.PolityId))
            {
                throw new ArgumentException("Unknown polityId: " + summary.PolityId, nameof(summary));
            }

            _cityLotSummaries[summary.PolityId] = summary;

            uint cityHousingSiteId = checked(CityLotSyntheticHousingOffset + summary.PolityId);
            Labor.RegisterHousingSite(new HousingSite
            {
                SiteId = cityHousingSiteId,
                PolityId = summary.PolityId,
                Name = "City Lots Polity #" + summary.PolityId.ToString(CultureInfo.InvariantCulture),
                Tile = new TileCoord(0, 0),
                Capacity = summary.TotalHousingCapacity,
                FoodSuppliedBp = CivisConstants.BasisPointsMax
            });
        }

        /// <summary>
        /// Derives a symmetric CityLotSummary from a polity's operational civic facilities
        /// (CommandHq, CivilianDistrict, PowerIndustrialYard, NavalPier) when no external
        /// LotManager summary has been submitted.
        /// </summary>
        public CityLotSummary DeriveCityLotSummaryFromFacilities(uint polityId)
        {
            int res = 0;
            int comm = 0;
            int ind = 0;
            int housing = 0;
            int indCap = 0;
            long tax = 0L;

            foreach (FacilityInstance f in _facilities.Values)
            {
                if (f.PolityId != polityId || !f.IsOperational)
                {
                    continue;
                }

                InfrastructureDefinition def = Catalog.GetRequired(f.StructureId);
                if (def.Role == InfrastructureRole.Housing)
                {
                    res++;
                }
                else if (def.Role == InfrastructureRole.CivicAdmin || def.Role == InfrastructureRole.NavalOperations)
                {
                    comm++;
                }
                else if (def.Role == InfrastructureRole.Industry)
                {
                    ind++;
                    indCap = checked(indCap + 10);
                }

                housing = checked(housing + def.HousingCapacity);
                tax = checked(tax + def.TaxBaseMinorPerDay);
            }

            return new CityLotSummary(
                polityId,
                res,
                comm,
                ind,
                housing,
                housing,
                indCap,
                tax,
                averageRoadCongestionBp: 0);
        }

        public int GetSiteGoodQuantity(uint siteId, MaterialGood good)
        {
            return World.Inventory.QuantityAtSite(siteId, MaterialGoodRegistry.ToCoreResourceId(good));
        }

        public int GetPolityGoodTotal(uint polityId, MaterialGood good)
        {
            string ownerKey = OwnerKey(polityId);
            string resourceId = MaterialGoodRegistry.ToCoreResourceId(good);
            long total = 0L;
            IReadOnlyList<CivisLot> lots = World.Inventory.Lots;
            for (int i = 0; i < lots.Count; i++)
            {
                CivisLot lot = lots[i];
                if (lot.Quantity > 0L
                    && string.Equals(lot.OwnerId, ownerKey, StringComparison.Ordinal)
                    && string.Equals(lot.ResourceId, resourceId, StringComparison.Ordinal))
                {
                    total = checked(total + lot.Quantity);
                }
            }

            return (int)total;
        }

        public void AdvanceConvoyTicks(int ticks)
        {
            if (ticks < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ticks), "ticks must be non-negative.");
            }

            for (int i = 0; i < ticks; i++)
            {
                World.CurrentTick = checked(World.CurrentTick + 1L);
                Convoys.AdvanceTick(World);
            }
        }

        /// <summary>
        /// Executes one deterministic economic day identically across all polities:
        /// construction progress, foreign guest-worker recall checks, civic tax collection,
        /// commuting &amp; labor allocation, upkeep settlement, 5-good atomic FIFO production
        /// &amp; consumption, site supply updates, and road-coupled convoy tick advancement.
        /// Verifies CivisWorldState.AssertAllInvariants() (zero-sum ledger + book-to-lot).
        /// </summary>
        public DailyEconomyReport StepDay(int convoyTicks = 1)
        {
            if (convoyTicks < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(convoyTicks), "convoyTicks must be non-negative.");
            }

            CurrentDay = checked(CurrentDay + 1);
            World.CurrentTick = checked(World.CurrentTick + 1L);
            var report = new DailyEconomyReport { Day = CurrentDay };

            // 1. Advance construction timers on all facilities.
            foreach (FacilityInstance f in _facilities.Values)
            {
                if (f.ConstructionDaysRemaining > 0)
                {
                    f.ConstructionDaysRemaining--;
                }
            }

            // 2. Evaluate bilateral guest-worker treaties & automatic wartime/hostile recalls.
            Labor.BeginDayCycle();
            report.GuestWorkersRecalled = Labor.EvaluateGuestWorkerTreatiesAndRecalls(World, CurrentDay);

            // 3. Process every polity in deterministic sorted PolityId order (strict Player/AI symmetry).
            foreach (KeyValuePair<uint, PolityState> kv in World.Polities)
            {
                uint polityId = kv.Key;
                PolityState polity = kv.Value;
                string ownerKey = OwnerKey(polityId);

                // 3a. Collect daily civic taxes from explicit CityLotSummary + built civic facilities.
                long dailyTax = ComputeDailyTaxMinor(polityId);
                if (dailyTax > 0L)
                {
                    World.Ledger.Post(
                        ownerKey,
                        "cash",
                        "revenue",
                        dailyTax,
                        "daily_tax:day_" + CurrentDay.ToString(CultureInfo.InvariantCulture),
                        World.CurrentTick);
                    polity.TreasuryMinor = World.Ledger.Balance(ownerKey, "cash");
                    report.TotalTaxesCollectedMinor = checked(report.TotalTaxesCollectedMinor + dailyTax);
                }

                // 3b. Gather operational facility labor demands with live road congestion.
                var polityFacilities = new List<FacilityInstance>();
                var demands = new List<FacilityWorkDemand>();
                int cityCongestionBp = _cityLotSummaries.TryGetValue(polityId, out CityLotSummary lotSummary)
                    ? lotSummary.AverageRoadCongestionBp
                    : 0;

                foreach (FacilityInstance f in _facilities.Values)
                {
                    if (f.PolityId != polityId)
                    {
                        continue;
                    }

                    if (!f.IsOperational)
                    {
                        f.IsStalled = true;
                        f.LastShortageGood = null;
                        f.LastDeficitPerDay = 0;
                        f.StallReason = "under_construction:" + f.ConstructionDaysRemaining + "d";
                        report.StalledFacilities++;
                        continue;
                    }

                    polityFacilities.Add(f);
                    InfrastructureDefinition def = Catalog.GetRequired(f.StructureId);
                    int edgeCongestion = !string.IsNullOrEmpty(f.AccessRoadEdgeId)
                        ? Convoys.GetEdgeCongestionBp(f.AccessRoadEdgeId)
                        : cityCongestionBp;

                    demands.Add(new FacilityWorkDemand(
                        f.SiteId,
                        f.DisplayName,
                        def.ManpowerRequired,
                        f.RoadDistanceToHousingMeters,
                        edgeCongestion));
                }

                // 3c. Allocate domestic commuters & bilateral foreign guest workers (settling ledger wages).
                PolityLaborSnapshot laborSnap = Labor.AllocateAndSettleDailyLabor(World, polityId, demands, CurrentDay);
                report.LaborSnapshots[polityId] = laborSnap;

                // 3d. Pay facility upkeep and run 5-good FIFO recipe production/consumption.
                for (int i = 0; i < polityFacilities.Count; i++)
                {
                    FacilityInstance f = polityFacilities[i];
                    InfrastructureDefinition def = Catalog.GetRequired(f.StructureId);
                    FacilityLaborAllocation alloc = laborSnap.FacilityAllocations.TryGetValue(f.SiteId, out FacilityLaborAllocation a)
                        ? a
                        : new FacilityLaborAllocation
                        {
                            FacilitySiteId = f.SiteId,
                            RequiredWorkers = def.ManpowerRequired,
                            LaborEfficiencyBp = CivisConstants.BasisPointsMax
                        };

                    f.LastLaborEfficiencyBp = alloc.LaborEfficiencyBp;
                    f.LastCommutePenaltyBp = alloc.AverageCommutePenaltyBp;

                    // Pay upkeep up to available cash (never violates non-negative asset account invariant).
                    int upkeepEffBp = CivisConstants.BasisPointsMax;
                    if (def.UpkeepMinorPerDay > 0L)
                    {
                        long cash = World.Ledger.Balance(ownerKey, "cash");
                        long paid = Math.Min(cash, def.UpkeepMinorPerDay);
                        if (paid > 0L)
                        {
                            World.Ledger.Post(
                                ownerKey,
                                "expense",
                                "cash",
                                paid,
                                "upkeep:" + def.Id + ":" + f.SiteId.ToString(CultureInfo.InvariantCulture),
                                World.CurrentTick);
                            polity.TreasuryMinor = World.Ledger.Balance(ownerKey, "cash");
                            report.TotalUpkeepPaidMinor = checked(report.TotalUpkeepPaidMinor + paid);
                        }

                        if (paid < def.UpkeepMinorPerDay)
                        {
                            upkeepEffBp = (int)((paid * CivisConstants.BasisPointsMax) / def.UpkeepMinorPerDay);
                        }
                    }

                    int combinedEffBp = (int)(((long)alloc.LaborEfficiencyBp * upkeepEffBp) / CivisConstants.BasisPointsMax);
                    f.LastLaborEfficiencyBp = combinedEffBp;

                    bool infiniteSupply = (polity.Flags & PolityFlags.InfiniteSupply) != 0;
                    if (combinedEffBp <= 0 && def.ManpowerRequired > 0)
                    {
                        f.IsStalled = true;
                        f.LastShortageGood = null;
                        f.LastDeficitPerDay = 0;
                        f.StallReason = "no_labor";
                        report.StalledFacilities++;
                        continue;
                    }

                    // Check atomic input availability at this facility site.
                    if (!infiniteSupply && !HasRequiredInputs(f.SiteId, def, out MaterialGood missingGood, out int missingDeficit))
                    {
                        f.IsStalled = true;
                        f.LastShortageGood = missingGood;
                        f.LastDeficitPerDay = missingDeficit;
                        f.StallReason = "missing_input:" + MaterialGoodRegistry.ToName(missingGood);
                        report.StalledFacilities++;
                        if (World.Sites.TryGetValue(f.SiteId, out BaseSiteState stalledSite))
                        {
                            stalledSite.SupplyLevelBp = World.Inventory.ComputeSiteSupplyLevelBp(f.SiteId);
                        }

                        continue;
                    }

                    // Consume FIFO inputs atomically & post COGS (expense <- inventory).
                    long totalInputCogs = 0L;
                    if (!infiniteSupply)
                    {
                        foreach (KeyValuePair<MaterialGood, int> input in def.InputsPerDay)
                        {
                            string resId = MaterialGoodRegistry.ToCoreResourceId(input.Key);
                            bool consumed = World.Inventory.ConsumeFifo(
                                ownerKey,
                                f.SiteId,
                                resId,
                                input.Value,
                                out _,
                                out long cogs);
                            if (!consumed)
                            {
                                throw new InvalidOperationException(
                                    "Unexpected FIFO shortfall after pre-check for " + resId + " at site " + f.SiteId);
                            }

                            if (cogs > 0L)
                            {
                                World.Ledger.Post(
                                    ownerKey,
                                    "expense",
                                    "inventory",
                                    cogs,
                                    "recipe_in:" + def.Id + ":" + resId,
                                    World.CurrentTick);
                                totalInputCogs = checked(totalInputCogs + cogs);
                                report.TotalInputCogsMinor = checked(report.TotalInputCogsMinor + cogs);
                            }
                        }
                    }

                    // Produce scaled outputs into FIFO inventory & post exact book valuation (inventory <- revenue).
                    long facilityProducedValue = ProduceScaledOutputs(
                        ownerKey,
                        f,
                        def,
                        combinedEffBp,
                        totalInputCogs);
                    report.TotalProductionValueMinor = checked(report.TotalProductionValueMinor + facilityProducedValue);

                    f.IsStalled = false;
                    f.LastShortageGood = null;
                    f.LastDeficitPerDay = 0;
                    f.StallReason = string.Empty;
                    report.OperationalFacilities++;

                    if (World.Sites.TryGetValue(f.SiteId, out BaseSiteState opSite))
                    {
                        opSite.SupplyLevelBp = World.Inventory.ComputeSiteSupplyLevelBp(f.SiteId);
                    }
                }
            }

            // 4. Advance physical road-coupled convoys.
            AdvanceConvoyTicks(convoyTicks);

            // 5. Refresh all site supply levels and enforce strict ledger + book-to-lot conservation.
            foreach (BaseSiteState site in World.Sites.Values)
            {
                site.SupplyLevelBp = World.Inventory.ComputeSiteSupplyLevelBp(site.SiteId);
            }

            World.AssertAllInvariants();
            return report;
        }

        private long ComputeDailyTaxMinor(uint polityId)
        {
            long tax = 0L;
            if (_cityLotSummaries.TryGetValue(polityId, out CityLotSummary lotSummary))
            {
                tax = checked(tax + lotSummary.DailyTaxRevenueMinor);
            }

            foreach (FacilityInstance f in _facilities.Values)
            {
                if (f.PolityId == polityId && f.IsOperational)
                {
                    InfrastructureDefinition def = Catalog.GetRequired(f.StructureId);
                    tax = checked(tax + def.TaxBaseMinorPerDay);
                }
            }

            return tax;
        }

        private bool HasRequiredInputs(
            uint siteId,
            InfrastructureDefinition def,
            out MaterialGood missingGood,
            out int missingDeficit)
        {
            // Deterministic check order by MaterialGood enum value.
            IReadOnlyList<MaterialGood> all = MaterialGoodRegistry.AllGoods;
            for (int i = 0; i < all.Count; i++)
            {
                MaterialGood good = all[i];
                if (!def.InputsPerDay.TryGetValue(good, out int needed) || needed <= 0)
                {
                    continue;
                }

                int available = GetSiteGoodQuantity(siteId, good);
                if (available < needed)
                {
                    missingGood = good;
                    missingDeficit = needed - available;
                    return false;
                }
            }

            missingGood = MaterialGood.Food;
            missingDeficit = 0;
            return true;
        }

        private long ProduceScaledOutputs(
            string ownerKey,
            FacilityInstance facility,
            InfrastructureDefinition def,
            int efficiencyBp,
            long inputCogsMinor)
        {
            if (def.OutputsPerDay.Count == 0)
            {
                return 0L;
            }

            var scaledOutputs = new List<KeyValuePair<MaterialGood, int>>();
            long totalBaseValue = 0L;

            IReadOnlyList<MaterialGood> all = MaterialGoodRegistry.AllGoods;
            for (int i = 0; i < all.Count; i++)
            {
                MaterialGood good = all[i];
                if (!def.OutputsPerDay.TryGetValue(good, out int baseQty) || baseQty <= 0)
                {
                    continue;
                }

                int producedQty = ScaleQuantityByEfficiency(baseQty, efficiencyBp);
                if (producedQty <= 0)
                {
                    continue;
                }

                // Respect declared site storage capacity when configured.
                MaterialGoodSpec spec = MaterialGoodRegistry.GetSpec(good);
                if (_locationCapacities.TryGetValue(facility.SiteId, out CivisLocationCapacity cap))
                {
                    string locId = "site:" + facility.SiteId.ToString(CultureInfo.InvariantCulture);
                    if (!World.Inventory.CanAccept(cap, locId, spec.CoreResourceId, producedQty, out _))
                    {
                        long usedKg = World.Inventory.MassUsedKg(locId);
                        long freeKg = cap.TotalKg - usedKg;
                        producedQty = spec.MassKg > 0 && freeKg > 0L
                            ? (int)Math.Min(producedQty, freeKg / spec.MassKg)
                            : 0;
                        if (producedQty <= 0)
                        {
                            continue;
                        }
                    }
                }

                scaledOutputs.Add(new KeyValuePair<MaterialGood, int>(good, producedQty));
                totalBaseValue = checked(totalBaseValue + (long)producedQty * spec.BasePriceMinor);
            }

            if (scaledOutputs.Count == 0)
            {
                return 0L;
            }

            long totalPostedValue = 0L;
            string custodian = "site:" + facility.SiteId.ToString(CultureInfo.InvariantCulture);

            for (int i = 0; i < scaledOutputs.Count; i++)
            {
                MaterialGood good = scaledOutputs[i].Key;
                int qty = scaledOutputs[i].Value;
                MaterialGoodSpec spec = MaterialGoodRegistry.GetSpec(good);

                // Integer unit valuation: at least base price, or proportional COGS share when inputs exceed base value.
                long unitCost = spec.BasePriceMinor;
                if (inputCogsMinor > totalBaseValue && totalBaseValue > 0L)
                {
                    long allocatedCogs = checked(inputCogsMinor * ((long)qty * spec.BasePriceMinor)) / totalBaseValue;
                    long cogsUnit = allocatedCogs / qty;
                    if (cogsUnit > unitCost)
                    {
                        unitCost = cogsUnit;
                    }
                }

                World.Inventory.AddLot(
                    ownerKey,
                    custodian,
                    facility.SiteId,
                    spec.CoreResourceId,
                    qty,
                    unitCost,
                    World.CurrentTick);

                long lotValue = checked((long)qty * unitCost);
                if (lotValue > 0L)
                {
                    World.Ledger.Post(
                        ownerKey,
                        "inventory",
                        "revenue",
                        lotValue,
                        "recipe_out:" + def.Id + ":" + spec.Name,
                        World.CurrentTick);
                    totalPostedValue = checked(totalPostedValue + lotValue);
                }
            }

            return totalPostedValue;
        }

        public static int ScaleQuantityByEfficiency(int baseQty, int efficiencyBp)
        {
            if (baseQty <= 0 || efficiencyBp <= 0)
            {
                return 0;
            }

            int clamped = ContractMath.Clamp(efficiencyBp, 0, CivisConstants.BasisPointsMax);
            int scaled = (int)(((long)baseQty * clamped) / CivisConstants.BasisPointsMax);
            if (scaled == 0 && clamped >= 1000)
            {
                return 1;
            }

            return scaled;
        }

        private static SiteType MapStructureToSiteType(InfrastructureRole role)
        {
            switch (role)
            {
                case InfrastructureRole.CivicAdmin: return SiteType.MainHQ;
                case InfrastructureRole.Logistics: return SiteType.SupplyDepot;
                case InfrastructureRole.AirOperations: return SiteType.Airfield;
                case InfrastructureRole.NavalOperations: return SiteType.NavalBase;
                case InfrastructureRole.ForwardBase: return SiteType.FOB;
                case InfrastructureRole.AirDefense:
                case InfrastructureRole.ArtillerySupport:
                case InfrastructureRole.AirDetection:
                    return SiteType.Fort;
                default:
                    return SiteType.AuxBase;
            }
        }

        private static string OwnerKey(uint polityId)
        {
            return "polity:" + polityId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
