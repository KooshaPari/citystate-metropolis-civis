using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Economy
{
    public enum CausalNodeKind : byte
    {
        SiteInventoryShortage = 0,
        ConstructionIncomplete = 1,
        ConvoyDelayed = 2,
        ConvoyBlockedBySeverance = 3,
        ConvoyInterdicted = 4,
        NoActiveSupplyConvoy = 5,
        UpstreamDepotDeficit = 6,
        UpstreamFacilityStalled = 7,
        LaborEfficiencyDegraded = 8
    }

    public sealed class CausalChainNode
    {
        public CausalNodeKind Kind { get; }
        public uint SiteId { get; }
        public string SubjectName { get; }
        public string Detail { get; }

        public CausalChainNode(CausalNodeKind kind, uint siteId, string subjectName, string detail)
        {
            Kind = kind;
            SiteId = siteId;
            SubjectName = subjectName ?? string.Empty;
            Detail = detail ?? string.Empty;
        }
    }

    public sealed class CausalShortageTrace
    {
        public uint TargetSiteId { get; }
        public string TargetName { get; }
        public bool HasShortage { get; }
        public MaterialGood? ShortageGood { get; }
        public IReadOnlyList<CausalChainNode> Nodes { get; }
        public string SummaryLine { get; }

        public CausalShortageTrace(
            uint targetSiteId,
            string targetName,
            bool hasShortage,
            MaterialGood? shortageGood,
            IReadOnlyList<CausalChainNode> nodes,
            string summaryLine)
        {
            TargetSiteId = targetSiteId;
            TargetName = targetName ?? string.Empty;
            HasShortage = hasShortage;
            ShortageGood = shortageGood;
            Nodes = nodes ?? Array.Empty<CausalChainNode>();
            SummaryLine = summaryLine ?? string.Empty;
        }
    }

    /// <summary>
    /// Walks real runtime state across FacilityInstance, CivisStore FIFO inventory,
    /// RoadConvoyCoordinator traffic/severance/interdiction, upstream depots/factories,
    /// and CommutingAndLaborService to emit deterministic, human-readable causal chains.
    /// Zero floats; zero hardcoded fake explanations.
    /// </summary>
    public sealed class CausalShortageTracer
    {
        private readonly MaterialEconomyEngine _engine;

        public CausalShortageTracer(MaterialEconomyEngine engine)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        public CausalShortageTrace TraceSiteShortage(uint siteId)
        {
            CivisWorldState world = _engine.World;
            bool hasFacility = _engine.Facilities.TryGetValue(siteId, out FacilityInstance facility);
            bool hasSite = world.Sites.TryGetValue(siteId, out BaseSiteState site);

            if (!hasFacility && !hasSite)
            {
                throw new ArgumentException("Unknown siteId for causal shortage trace: " + siteId, nameof(siteId));
            }

            string targetName = hasFacility ? facility.DisplayName : site.Name;
            uint polityId = hasFacility ? facility.PolityId : site.OwnerPolityId;
            var nodes = new List<CausalChainNode>();
            var visitedSites = new HashSet<uint> { siteId };

            // 1. Check construction incomplete.
            if (hasFacility && !facility.IsOperational)
            {
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.ConstructionIncomplete,
                    siteId,
                    targetName,
                    targetName + ": under construction (" + facility.ConstructionDaysRemaining + "d remaining)"));
                return FinalizeTrace(siteId, targetName, true, null, nodes);
            }

            // 2. Identify concrete material shortage at target site.
            MaterialGood? shortageGood = DetermineShortageGood(siteId, facility, site);
            bool hasSupplyStarvation = hasSite && site.SupplyLevelBp == 0;
            bool isLaborStall = hasFacility && facility.IsStalled && string.Equals(facility.StallReason, "no_labor", StringComparison.Ordinal);

            if (!shortageGood.HasValue && !hasSupplyStarvation && !isLaborStall)
            {
                return FinalizeTrace(siteId, targetName, false, null, nodes);
            }

            if (shortageGood.HasValue)
            {
                int qty = _engine.GetSiteGoodQuantity(siteId, shortageGood.Value);
                string goodName = MaterialGoodRegistry.ToName(shortageGood.Value);
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.SiteInventoryShortage,
                    siteId,
                    targetName,
                    targetName + ": " + goodName + "=" + qty.ToString(CultureInfo.InvariantCulture)));
            }
            else if (isLaborStall)
            {
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.SiteInventoryShortage,
                    siteId,
                    targetName,
                    targetName + ": stalled (no labor)"));
                AppendLaborRootCause(polityId, siteId, nodes);
                return FinalizeTrace(siteId, targetName, true, null, nodes);
            }
            else
            {
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.SiteInventoryShortage,
                    siteId,
                    targetName,
                    targetName + ": SupplyLevel=0%"));
            }

            // 3. Walk inbound physical convoys targeting this site.
            uint upstreamSiteId = 0;
            IReadOnlyList<ConvoyDelayStatus> inboundConvoys = _engine.Convoys.GetConvoyStatuses(world, siteId);
            ConvoyDelayStatus relevantConvoy = PickMostRelevantConvoy(inboundConvoys, shortageGood);

            if (relevantConvoy != null)
            {
                upstreamSiteId = relevantConvoy.OriginSiteId;
                if (relevantConvoy.IsBlockedBySeverance)
                {
                    nodes.Add(new CausalChainNode(
                        CausalNodeKind.ConvoyBlockedBySeverance,
                        siteId,
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture),
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture)
                        + " blocked (road '" + relevantConvoy.CurrentEdgeId + "' severed)"));
                }
                else if (relevantConvoy.IsInterdicted)
                {
                    nodes.Add(new CausalChainNode(
                        CausalNodeKind.ConvoyInterdicted,
                        siteId,
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture),
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture)
                        + " interdicted on '" + relevantConvoy.CurrentEdgeId + "'"));
                }
                else if (relevantConvoy.IsDelayedByCongestion)
                {
                    int pct = relevantConvoy.CurrentCongestionBp / 100;
                    nodes.Add(new CausalChainNode(
                        CausalNodeKind.ConvoyDelayed,
                        siteId,
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture),
                        "Convoy #" + relevantConvoy.ConvoyId.ToString(CultureInfo.InvariantCulture)
                        + " delayed (congestion " + pct.ToString(CultureInfo.InvariantCulture) + "%)"));
                }
            }
            else if (hasFacility && facility.PrimarySupplyDepotSiteId != 0)
            {
                upstreamSiteId = facility.PrimarySupplyDepotSiteId;
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.NoActiveSupplyConvoy,
                    siteId,
                    targetName,
                    "No active convoy from site #" + upstreamSiteId.ToString(CultureInfo.InvariantCulture)));
            }

            // 4. Walk upstream depot / industrial supplier site.
            if (upstreamSiteId != 0 && visitedSites.Add(upstreamSiteId))
            {
                WalkUpstreamSupplier(polityId, upstreamSiteId, shortageGood, nodes, visitedSites);
            }
            else
            {
                // No explicit convoy/depot upstream: inspect polity's producing facilities for this good.
                if (shortageGood.HasValue)
                {
                    uint producerSite = FindProducerFacilitySite(polityId, shortageGood.Value, visitedSites);
                    if (producerSite != 0 && visitedSites.Add(producerSite))
                    {
                        WalkUpstreamSupplier(polityId, producerSite, shortageGood, nodes, visitedSites);
                    }
                }
            }

            // 5. Walk labor / commuting / guest-worker recall state for the polity.
            AppendLaborRootCause(polityId, upstreamSiteId != 0 ? upstreamSiteId : siteId, nodes);

            return FinalizeTrace(siteId, targetName, true, shortageGood, nodes);
        }

        private MaterialGood? DetermineShortageGood(uint siteId, FacilityInstance facility, BaseSiteState site)
        {
            if (facility != null && facility.LastShortageGood.HasValue)
            {
                return facility.LastShortageGood.Value;
            }

            if (facility != null && _engine.Catalog.TryGet(facility.StructureId, out InfrastructureDefinition def))
            {
                IReadOnlyList<MaterialGood> all = MaterialGoodRegistry.AllGoods;
                for (int i = 0; i < all.Count; i++)
                {
                    MaterialGood good = all[i];
                    if (def.InputsPerDay.TryGetValue(good, out int needed) && needed > 0)
                    {
                        if (_engine.GetSiteGoodQuantity(siteId, good) < needed)
                        {
                            return good;
                        }
                    }
                }
            }

            if (site != null && site.SupplyLevelBp == 0)
            {
                if (_engine.GetSiteGoodQuantity(siteId, MaterialGood.Munitions) == 0)
                {
                    return MaterialGood.Munitions;
                }

                if (_engine.GetSiteGoodQuantity(siteId, MaterialGood.Fuel) == 0)
                {
                    return MaterialGood.Fuel;
                }

                return MaterialGood.Food;
            }

            return null;
        }

        private static ConvoyDelayStatus PickMostRelevantConvoy(
            IReadOnlyList<ConvoyDelayStatus> convoys,
            MaterialGood? shortageGood)
        {
            ConvoyDelayStatus best = null;
            int bestPriority = -1;

            for (int i = 0; i < convoys.Count; i++)
            {
                ConvoyDelayStatus c = convoys[i];
                int priority = 0;
                if (shortageGood.HasValue && c.Good == shortageGood.Value)
                {
                    priority += 100;
                }

                if (c.IsBlockedBySeverance) priority += 50;
                else if (c.IsInterdicted) priority += 40;
                else if (c.IsDelayedByCongestion && c.Status == ConvoyStatus.InTransit) priority += 30;
                else if (c.Status == ConvoyStatus.InTransit) priority += 10;

                if (priority > bestPriority)
                {
                    bestPriority = priority;
                    best = c;
                }
            }

            return bestPriority > 0 ? best : null;
        }

        private void WalkUpstreamSupplier(
            uint polityId,
            uint upstreamSiteId,
            MaterialGood? requestedGood,
            List<CausalChainNode> nodes,
            HashSet<uint> visitedSites)
        {
            bool hasUpstreamFac = _engine.Facilities.TryGetValue(upstreamSiteId, out FacilityInstance upstreamFac);
            string upstreamName = hasUpstreamFac
                ? upstreamFac.DisplayName
                : (_engine.World.Sites.TryGetValue(upstreamSiteId, out BaseSiteState s) ? s.Name : "Site #" + upstreamSiteId);

            if (hasUpstreamFac && upstreamFac.IsStalled && upstreamFac.LastShortageGood.HasValue)
            {
                string deficitGoodName = MaterialGoodRegistry.ToName(upstreamFac.LastShortageGood.Value);
                nodes.Add(new CausalChainNode(
                    CausalNodeKind.UpstreamFacilityStalled,
                    upstreamSiteId,
                    upstreamName,
                    upstreamName + ": " + deficitGoodName + " deficit (-"
                    + upstreamFac.LastDeficitPerDay.ToString(CultureInfo.InvariantCulture) + "/day)"));

                uint nextProducer = FindProducerFacilitySite(polityId, upstreamFac.LastShortageGood.Value, visitedSites);
                if (nextProducer != 0 && visitedSites.Add(nextProducer))
                {
                    WalkUpstreamSupplier(polityId, nextProducer, upstreamFac.LastShortageGood, nodes, visitedSites);
                }

                return;
            }

            // Check if the depot itself has a deficit on the requested good or on an intermediate input (e.g. SteelParts).
            if (requestedGood.HasValue)
            {
                int upstreamStock = _engine.GetSiteGoodQuantity(upstreamSiteId, requestedGood.Value);
                int dailyDemand = ComputePolityDailyConsumption(polityId, requestedGood.Value);
                int dailyOutput = ComputePolityDailyActualOutput(polityId, requestedGood.Value);
                int netDeficit = dailyDemand - dailyOutput;

                if (upstreamStock == 0 || netDeficit > 0)
                {
                    int deficitDisplay = netDeficit > 0 ? netDeficit : Math.Max(1, dailyDemand);
                    string goodName = MaterialGoodRegistry.ToName(requestedGood.Value);
                    nodes.Add(new CausalChainNode(
                        CausalNodeKind.UpstreamDepotDeficit,
                        upstreamSiteId,
                        upstreamName,
                        upstreamName + ": " + goodName + " deficit (-"
                        + deficitDisplay.ToString(CultureInfo.InvariantCulture) + "/day)"));

                    // Also inspect whether any upstream producer of requestedGood is starved of SteelParts/PowerReserve/Fuel.
                    uint producerSite = FindProducerFacilitySite(polityId, requestedGood.Value, visitedSites);
                    if (producerSite != 0 && visitedSites.Add(producerSite))
                    {
                        FacilityInstance prodFac = _engine.Facilities[producerSite];
                        if (prodFac.IsStalled && prodFac.LastShortageGood.HasValue)
                        {
                            WalkUpstreamSupplier(polityId, producerSite, prodFac.LastShortageGood, nodes, visitedSites);
                        }
                    }
                }
            }
        }

        private void AppendLaborRootCause(uint polityId, uint focusSiteId, List<CausalChainNode> nodes)
        {
            if (!_engine.Labor.TryGetLastSnapshot(polityId, out PolityLaborSnapshot snap))
            {
                return;
            }

            int effBp = snap.LaborEfficiencyBp;
            int penaltyBp = snap.AverageCommutePenaltyBp;
            if (snap.FacilityAllocations != null
                && snap.FacilityAllocations.TryGetValue(focusSiteId, out FacilityLaborAllocation facAlloc)
                && facAlloc.RequiredWorkers > 0
                && facAlloc.LaborEfficiencyBp < effBp)
            {
                effBp = facAlloc.LaborEfficiencyBp;
                penaltyBp = facAlloc.AverageCommutePenaltyBp;
            }

            if (effBp >= CivisConstants.BasisPointsMax && snap.GuestWorkersRecalledCount <= 0)
            {
                return;
            }

            int effPct = effBp / 100;
            var reasons = new List<string>();
            if (snap.GuestWorkersRecalledCount > 0)
            {
                reasons.Add("guest workers recalled");
            }

            if (penaltyBp >= 1000)
            {
                reasons.Add("commute penalty " + (penaltyBp / 100).ToString(CultureInfo.InvariantCulture) + "%");
            }

            if (snap.TotalAssignedWorkers < snap.TotalRequiredWorkers && snap.GuestWorkersRecalledCount == 0)
            {
                reasons.Add("manpower shortfall "
                    + (snap.TotalRequiredWorkers - snap.TotalAssignedWorkers).ToString(CultureInfo.InvariantCulture));
            }

            string reasonSuffix = reasons.Count > 0 ? " (" + string.Join(", ", reasons) + ")" : string.Empty;
            nodes.Add(new CausalChainNode(
                CausalNodeKind.LaborEfficiencyDegraded,
                focusSiteId,
                "Polity #" + polityId.ToString(CultureInfo.InvariantCulture) + " Labor",
                "Labor efficiency " + effPct.ToString(CultureInfo.InvariantCulture) + "%" + reasonSuffix));
        }

        private uint FindProducerFacilitySite(uint polityId, MaterialGood good, HashSet<uint> visitedSites)
        {
            uint fallbackSite = 0;
            foreach (FacilityInstance f in _engine.Facilities.Values)
            {
                if (f.PolityId != polityId || visitedSites.Contains(f.SiteId))
                {
                    continue;
                }

                InfrastructureDefinition def = _engine.Catalog.GetRequired(f.StructureId);
                if (def.OutputsPerDay.ContainsKey(good))
                {
                    if (f.IsStalled)
                    {
                        return f.SiteId;
                    }

                    if (fallbackSite == 0)
                    {
                        fallbackSite = f.SiteId;
                    }
                }
            }

            return fallbackSite;
        }

        private int ComputePolityDailyConsumption(uint polityId, MaterialGood good)
        {
            int total = 0;
            foreach (FacilityInstance f in _engine.Facilities.Values)
            {
                if (f.PolityId != polityId || !f.IsOperational)
                {
                    continue;
                }

                InfrastructureDefinition def = _engine.Catalog.GetRequired(f.StructureId);
                if (def.InputsPerDay.TryGetValue(good, out int qty))
                {
                    total = checked(total + qty);
                }
            }

            return total;
        }

        private int ComputePolityDailyActualOutput(uint polityId, MaterialGood good)
        {
            int total = 0;
            foreach (FacilityInstance f in _engine.Facilities.Values)
            {
                if (f.PolityId != polityId || !f.IsOperational || f.IsStalled)
                {
                    continue;
                }

                InfrastructureDefinition def = _engine.Catalog.GetRequired(f.StructureId);
                if (def.OutputsPerDay.TryGetValue(good, out int baseQty))
                {
                    total = checked(total + MaterialEconomyEngine.ScaleQuantityByEfficiency(baseQty, f.LastLaborEfficiencyBp));
                }
            }

            return total;
        }

        private static CausalShortageTrace FinalizeTrace(
            uint siteId,
            string targetName,
            bool hasShortage,
            MaterialGood? shortageGood,
            List<CausalChainNode> nodes)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < nodes.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(" <- ");
                }

                sb.Append(nodes[i].Detail);
            }

            return new CausalShortageTrace(
                siteId,
                targetName,
                hasShortage,
                shortageGood,
                nodes.AsReadOnly(),
                sb.ToString());
        }
    }
}
