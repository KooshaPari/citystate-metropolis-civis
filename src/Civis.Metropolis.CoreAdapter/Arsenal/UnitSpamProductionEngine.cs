using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter.Arsenal
{
    public enum ArsenalDomain
    {
        Land = 1,
        SmallDrone = 2,
        Air = 3,
        Naval = 4,
        StationaryDefense = 5
    }

    public static class ArsenalDomainMapper
    {
        public static ArsenalDomain GetDomain(ArsenalUnitDefinition unit)
        {
            if (unit == null)
            {
                throw new ArgumentNullException(nameof(unit));
            }

            switch (unit.Mobility)
            {
                case UnitMobility.Stationary:
                    return ArsenalDomain.StationaryDefense;
                case UnitMobility.SmallDrone:
                    return ArsenalDomain.SmallDrone;
                case UnitMobility.RotaryAir:
                case UnitMobility.FixedWingAir:
                    return ArsenalDomain.Air;
                case UnitMobility.Naval:
                    return ArsenalDomain.Naval;
                default:
                    return ArsenalDomain.Land;
            }
        }
    }

    public sealed class PolityResourceStock
    {
        public long MoneyMinor { get; set; }
        public int SteelParts { get; set; }
        public int Fuel { get; set; }
        public int Munitions { get; set; }

        public PolityResourceStock(long moneyMinor, int steelParts, int fuel, int munitions)
        {
            MoneyMinor = moneyMinor;
            SteelParts = steelParts;
            Fuel = fuel;
            Munitions = munitions;
        }

        public bool CanAfford(ArsenalUnitDefinition unit)
        {
            if (unit == null)
            {
                return false;
            }

            return MoneyMinor >= unit.MoneyCostMinor
                && SteelParts >= unit.SteelCost
                && Fuel >= unit.FuelCost
                && Munitions >= unit.MunitionsCost;
        }

        public bool TryDebit(ArsenalUnitDefinition unit)
        {
            if (!CanAfford(unit))
            {
                return false;
            }

            MoneyMinor -= unit.MoneyCostMinor;
            SteelParts -= unit.SteelCost;
            Fuel -= unit.FuelCost;
            Munitions -= unit.MunitionsCost;
            return true;
        }
    }

    public sealed class DomainUnitCaps
    {
        private readonly Dictionary<ArsenalDomain, int> _caps;

        public DomainUnitCaps(
            int landCap = 200,
            int smallDroneCap = 160,
            int airCap = 48,
            int navalCap = 32,
            int stationaryDefenseCap = 80)
        {
            if (landCap < 0 || smallDroneCap < 0 || airCap < 0 || navalCap < 0 || stationaryDefenseCap < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(landCap), "Domain caps must be >= 0.");
            }

            _caps = new Dictionary<ArsenalDomain, int>
            {
                [ArsenalDomain.Land] = landCap,
                [ArsenalDomain.SmallDrone] = smallDroneCap,
                [ArsenalDomain.Air] = airCap,
                [ArsenalDomain.Naval] = navalCap,
                [ArsenalDomain.StationaryDefense] = stationaryDefenseCap
            };
        }

        public int GetCap(ArsenalDomain domain)
        {
            return _caps.TryGetValue(domain, out int cap) ? cap : 0;
        }

        public void SetCap(ArsenalDomain domain, int cap)
        {
            if (cap < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cap), "Domain cap must be >= 0.");
            }

            _caps[domain] = cap;
        }
    }

    public enum ProductionOrderState
    {
        Queued = 1,
        InProgress = 2,
        PausedInsufficientResources = 3,
        PausedUnitCapReached = 4,
        Completed = 5,
        Cancelled = 6
    }

    public sealed class ProductionOrder
    {
        public int OrderId { get; }
        public string PolityId { get; }
        public string UnitId { get; }
        public int RallyPointX { get; set; }
        public int RallyPointY { get; set; }
        public bool RepeatProduction { get; set; }
        public ProductionOrderState State { get; internal set; }
        public int DaysRemaining { get; internal set; }
        public int CompletedBatches { get; internal set; }
        public int CompletedUnits { get; internal set; }
        public bool PaidForCurrentBatch { get; internal set; }

        public ProductionOrder(
            int orderId,
            string polityId,
            string unitId,
            int rallyPointX,
            int rallyPointY,
            bool repeatProduction)
        {
            OrderId = orderId;
            PolityId = polityId;
            UnitId = unitId;
            RallyPointX = rallyPointX;
            RallyPointY = rallyPointY;
            RepeatProduction = repeatProduction;
            State = ProductionOrderState.Queued;
            DaysRemaining = 0;
            CompletedBatches = 0;
            CompletedUnits = 0;
            PaidForCurrentBatch = false;
        }
    }

    public sealed class ProducedBatchEvent
    {
        public int OrderId { get; }
        public string PolityId { get; }
        public string UnitId { get; }
        public ArsenalDomain Domain { get; }
        public int QuantityProduced { get; }
        public int RallyPointX { get; }
        public int RallyPointY { get; }
        public int Day { get; }

        public ProducedBatchEvent(
            int orderId,
            string polityId,
            string unitId,
            ArsenalDomain domain,
            int quantityProduced,
            int rallyPointX,
            int rallyPointY,
            int day)
        {
            OrderId = orderId;
            PolityId = polityId;
            UnitId = unitId;
            Domain = domain;
            QuantityProduced = quantityProduced;
            RallyPointX = rallyPointX;
            RallyPointY = rallyPointY;
            Day = day;
        }
    }

    public sealed class UnitSpamProductionEngine
    {
        // Passive resupply per industrial or supply site per day (integer bp math, Unity-free).
        public const int DailySteelPerIndustrialSite = 6;
        public const int DailyFuelPerIndustrialSite = 5;
        public const int DailyMunitionsPerIndustrialSite = 8;
        public const int DailyMunitionsPerSupplySite = 12;
        public const int DailySteelPerSupplySite = 3;
        public const int DailyFuelPerSupplySite = 4;
        public const int ReplenishmentCapPerResource = 4000;

        private readonly ArsenalCatalog _catalog;
        private readonly DomainUnitCaps _caps;
        private readonly Dictionary<string, PolityResourceStock> _stocks;
        private readonly Dictionary<string, Dictionary<ArsenalDomain, int>> _activeCounts;
        private readonly Dictionary<string, List<ProductionOrder>> _queues;
        private int _nextOrderId;

        public UnitSpamProductionEngine(ArsenalCatalog catalog, DomainUnitCaps caps = null)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _caps = caps ?? new DomainUnitCaps();
            _stocks = new Dictionary<string, PolityResourceStock>(StringComparer.OrdinalIgnoreCase);
            _activeCounts = new Dictionary<string, Dictionary<ArsenalDomain, int>>(StringComparer.OrdinalIgnoreCase);
            _queues = new Dictionary<string, List<ProductionOrder>>(StringComparer.OrdinalIgnoreCase);
            _nextOrderId = 1;
        }

        public void RegisterPolity(string polityId, PolityResourceStock stock)
        {
            if (string.IsNullOrWhiteSpace(polityId))
            {
                throw new ArgumentException("Polity id must not be empty.", nameof(polityId));
            }

            _stocks[polityId] = stock ?? throw new ArgumentNullException(nameof(stock));
            if (!_activeCounts.ContainsKey(polityId))
            {
                _activeCounts[polityId] = new Dictionary<ArsenalDomain, int>();
            }

            if (!_queues.ContainsKey(polityId))
            {
                _queues[polityId] = new List<ProductionOrder>();
            }
        }

        public PolityResourceStock GetStock(string polityId)
        {
            if (!_stocks.TryGetValue(polityId, out PolityResourceStock stock))
            {
                throw new KeyNotFoundException("Polity not registered: " + polityId);
            }

            return stock;
        }

        /// <summary>
        /// Host-neutral passive replenishment of steel, fuel and munitions from owned
        /// industrial and supply sites. This is the anti-stall path: a polity that owns
        /// production infrastructure always regains consumables even when a recipe in the
        /// material economy is temporarily starved. Money is deliberately untouched here
        /// because it is authoritative in CivisLedger and mirrored by the bridge.
        /// </summary>
        public void ReplenishDaily(string polityId, int industrialSites, int supplySites)
        {
            PolityResourceStock stock = GetStock(polityId);
            industrialSites = Math.Max(0, industrialSites);
            supplySites = Math.Max(0, supplySites);

            int steel = checked(industrialSites * DailySteelPerIndustrialSite
                + supplySites * DailySteelPerSupplySite);
            int fuel = checked(industrialSites * DailyFuelPerIndustrialSite
                + supplySites * DailyFuelPerSupplySite);
            int munitions = checked(industrialSites * DailyMunitionsPerIndustrialSite
                + supplySites * DailyMunitionsPerSupplySite);

            stock.SteelParts = Math.Min(ReplenishmentCapPerResource, checked(stock.SteelParts + steel));
            stock.Fuel = Math.Min(ReplenishmentCapPerResource, checked(stock.Fuel + fuel));
            stock.Munitions = Math.Min(ReplenishmentCapPerResource, checked(stock.Munitions + munitions));
        }

        /// <summary>
        /// PR #15: credits exact backed amounts only. Host bridges use this when reconciling
        /// with authoritative CivisLedger/inventory snapshots so replenishment can never mint
        /// unbacked production stock. Negative values are ignored; caps still apply.
        /// </summary>
        public void ReplenishExact(string polityId, int steel, int fuel, int munitions)
        {
            PolityResourceStock stock = GetStock(polityId);
            if (steel > 0)
            {
                stock.SteelParts = Math.Min(ReplenishmentCapPerResource, checked(stock.SteelParts + steel));
            }
            if (fuel > 0)
            {
                stock.Fuel = Math.Min(ReplenishmentCapPerResource, checked(stock.Fuel + fuel));
            }
            if (munitions > 0)
            {
                stock.Munitions = Math.Min(ReplenishmentCapPerResource, checked(stock.Munitions + munitions));
            }
        }

        public int GetActiveUnitCount(string polityId, ArsenalDomain domain)
        {
            if (_activeCounts.TryGetValue(polityId, out Dictionary<ArsenalDomain, int> map)
                && map.TryGetValue(domain, out int count))
            {
                return count;
            }

            return 0;
        }

        public void SetActiveUnitCount(string polityId, ArsenalDomain domain, int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count), "Active unit count must be >= 0.");
            }

            if (!_activeCounts.TryGetValue(polityId, out Dictionary<ArsenalDomain, int> map))
            {
                map = new Dictionary<ArsenalDomain, int>();
                _activeCounts[polityId] = map;
            }

            map[domain] = count;
        }

        public IReadOnlyList<ProductionOrder> GetQueue(string polityId)
        {
            if (!_queues.TryGetValue(polityId, out List<ProductionOrder> queue))
            {
                return Array.Empty<ProductionOrder>();
            }

            return queue;
        }

        public ProductionOrder EnqueueOrder(
            string polityId,
            string unitId,
            int rallyPointX,
            int rallyPointY,
            bool repeatProduction)
        {
            if (!_stocks.ContainsKey(polityId))
            {
                throw new KeyNotFoundException("Polity not registered: " + polityId);
            }

            // Fail closed if unit id does not exist in catalog.
            _catalog.GetById(unitId);

            ProductionOrder order = new ProductionOrder(
                _nextOrderId++,
                polityId,
                unitId,
                rallyPointX,
                rallyPointY,
                repeatProduction);

            _queues[polityId].Add(order);
            return order;
        }

        public bool SetRepeatProduction(string polityId, int orderId, bool repeatProduction)
        {
            ProductionOrder order = FindOrder(polityId, orderId);
            if (order == null || order.State == ProductionOrderState.Cancelled || order.State == ProductionOrderState.Completed)
            {
                return false;
            }

            order.RepeatProduction = repeatProduction;
            return true;
        }

        public bool CancelOrder(string polityId, int orderId)
        {
            ProductionOrder order = FindOrder(polityId, orderId);
            if (order == null || order.State == ProductionOrderState.Completed || order.State == ProductionOrderState.Cancelled)
            {
                return false;
            }

            order.State = ProductionOrderState.Cancelled;
            return true;
        }

        public IReadOnlyList<ProducedBatchEvent> AdvanceDay(string polityId, int currentDay)
        {
            PolityResourceStock stock = GetStock(polityId);
            List<ProductionOrder> queue = _queues[polityId];
            Dictionary<ArsenalDomain, int> counts = _activeCounts[polityId];
            List<ProducedBatchEvent> produced = new List<ProducedBatchEvent>();

            for (int i = 0; i < queue.Count; i++)
            {
                ProductionOrder order = queue[i];
                if (order.State == ProductionOrderState.Completed || order.State == ProductionOrderState.Cancelled)
                {
                    continue;
                }

                ArsenalUnitDefinition unit = _catalog.GetById(order.UnitId);
                ArsenalDomain domain = ArsenalDomainMapper.GetDomain(unit);

                if (!order.PaidForCurrentBatch)
                {
                    int currentCount = counts.TryGetValue(domain, out int existing) ? existing : 0;
                    int domainCap = _caps.GetCap(domain);
                    if (currentCount + unit.BatchSize > domainCap)
                    {
                        order.State = ProductionOrderState.PausedUnitCapReached;
                        continue;
                    }

                    if (!stock.TryDebit(unit))
                    {
                        order.State = ProductionOrderState.PausedInsufficientResources;
                        continue;
                    }

                    order.PaidForCurrentBatch = true;
                    order.DaysRemaining = unit.BuildDays;
                    order.State = ProductionOrderState.InProgress;
                }

                order.DaysRemaining--;
                if (order.DaysRemaining <= 0)
                {
                    int currentCount = counts.TryGetValue(domain, out int existing) ? existing : 0;
                    counts[domain] = currentCount + unit.BatchSize;

                    order.CompletedBatches++;
                    order.CompletedUnits += unit.BatchSize;
                    order.PaidForCurrentBatch = false;

                    produced.Add(new ProducedBatchEvent(
                        order.OrderId,
                        polityId,
                        unit.Id,
                        domain,
                        unit.BatchSize,
                        order.RallyPointX,
                        order.RallyPointY,
                        currentDay));

                    order.State = order.RepeatProduction
                        ? ProductionOrderState.Queued
                        : ProductionOrderState.Completed;
                }
            }

            return produced;
        }

        private ProductionOrder FindOrder(string polityId, int orderId)
        {
            if (!_queues.TryGetValue(polityId, out List<ProductionOrder> queue))
            {
                return null;
            }

            for (int i = 0; i < queue.Count; i++)
            {
                if (queue[i].OrderId == orderId)
                {
                    return queue[i];
                }
            }

            return null;
        }
    }

    public enum BallisticArcType
    {
        DirectLineOfSight = 1,
        HighArcMortar = 2,
        MidArcHowitzer = 3,
        LongRangeRocketOrMissile = 4,
        FpvDroneDive = 5
    }

    public sealed class RangedSalvoProfile
    {
        public string UnitId { get; }
        public BallisticArcType ArcType { get; }
        public bool IndirectFire { get; }
        public int MinRangeMeters { get; }
        public int MaxRangeMeters { get; }
        public int SalvoSize { get; }
        public int AmmoPerSalvo { get; }
        public int CooldownTicks { get; }
        public int NominalApexMeters { get; }

        public RangedSalvoProfile(
            string unitId,
            BallisticArcType arcType,
            bool indirectFire,
            int minRangeMeters,
            int maxRangeMeters,
            int salvoSize,
            int ammoPerSalvo,
            int cooldownTicks,
            int nominalApexMeters)
        {
            UnitId = unitId;
            ArcType = arcType;
            IndirectFire = indirectFire;
            MinRangeMeters = minRangeMeters;
            MaxRangeMeters = maxRangeMeters;
            SalvoSize = salvoSize;
            AmmoPerSalvo = ammoPerSalvo;
            CooldownTicks = cooldownTicks;
            NominalApexMeters = nominalApexMeters;
        }
    }

    public static class RangedSalvoCoordinator
    {
        public static RangedSalvoProfile ClassifyProfile(ArsenalUnitDefinition unit)
        {
            if (unit == null)
            {
                throw new ArgumentNullException(nameof(unit));
            }

            BallisticArcType arc;
            int apexMeters;

            if (unit.Mobility == UnitMobility.SmallDrone)
            {
                arc = BallisticArcType.FpvDroneDive;
                apexMeters = 120;
            }
            else if (!unit.IndirectFire)
            {
                arc = BallisticArcType.DirectLineOfSight;
                apexMeters = 15;
            }
            else if (unit.MaxRangeMeters <= 10000)
            {
                arc = BallisticArcType.HighArcMortar;
                apexMeters = 1800;
            }
            else if (unit.MaxRangeMeters <= 50000)
            {
                arc = BallisticArcType.MidArcHowitzer;
                apexMeters = 6500;
            }
            else
            {
                arc = BallisticArcType.LongRangeRocketOrMissile;
                apexMeters = 28000;
            }

            return new RangedSalvoProfile(
                unit.Id,
                arc,
                unit.IndirectFire,
                unit.MinRangeMeters,
                unit.MaxRangeMeters,
                unit.SalvoSize,
                unit.AmmoPerSalvo,
                unit.CooldownTicks,
                apexMeters);
        }

        public static bool CanEngage(
            ArsenalUnitDefinition unit,
            int distanceMeters,
            int availableAmmo,
            int ticksSinceLastFire,
            out string rejectReason)
        {
            if (unit == null)
            {
                rejectReason = "unit_null";
                return false;
            }

            if (distanceMeters < unit.MinRangeMeters)
            {
                rejectReason = "below_min_range";
                return false;
            }

            if (distanceMeters > unit.MaxRangeMeters)
            {
                rejectReason = "above_max_range";
                return false;
            }

            if (availableAmmo < unit.AmmoPerSalvo)
            {
                rejectReason = "insufficient_ammo";
                return false;
            }

            if (ticksSinceLastFire < unit.CooldownTicks)
            {
                rejectReason = "cooldown_active";
                return false;
            }

            rejectReason = string.Empty;
            return true;
        }

        public static int ComputeSalvoFlightTicks(ArsenalUnitDefinition unit, int distanceMeters)
        {
            if (unit == null)
            {
                throw new ArgumentNullException(nameof(unit));
            }

            if (distanceMeters <= 0)
            {
                return 1;
            }

            RangedSalvoProfile profile = ClassifyProfile(unit);
            int projectileMetersPerTick;
            switch (profile.ArcType)
            {
                case BallisticArcType.FpvDroneDive:
                    projectileMetersPerTick = unit.SpeedMetersPerTick > 0 ? unit.SpeedMetersPerTick : 30;
                    break;
                case BallisticArcType.HighArcMortar:
                    projectileMetersPerTick = 220;
                    break;
                case BallisticArcType.MidArcHowitzer:
                    projectileMetersPerTick = 600;
                    break;
                case BallisticArcType.LongRangeRocketOrMissile:
                    projectileMetersPerTick = 1200;
                    break;
                default:
                    projectileMetersPerTick = 900;
                    break;
            }

            int ticks = (distanceMeters + projectileMetersPerTick - 1) / projectileMetersPerTick;
            return ticks < 1 ? 1 : ticks;
        }
    }
}
