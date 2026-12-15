using System;
using System.Collections.Generic;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.Economy
{
    public enum ManagedConvoyMode : byte
    {
        SupplyConvoy = 0,
        TradeConvoy = 1,
        MaritimeConvoy = 2
    }

    /// <summary>
    /// Live road congestion sample (0..10000 bp) ingested from TrafficUpdated or
    /// headless traffic generators. Pure integer representation.
    /// </summary>
    public readonly struct TrafficEdgeSample
    {
        public readonly string EdgeId;
        public readonly int CongestionBp;
        public readonly bool RoadClosed;

        public TrafficEdgeSample(string edgeId, int congestionBp, bool roadClosed = false)
        {
            if (string.IsNullOrWhiteSpace(edgeId))
            {
                throw new ArgumentException("TrafficEdgeSample.EdgeId must be non-empty.", nameof(edgeId));
            }

            if (congestionBp < 0 || congestionBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(congestionBp),
                    "CongestionBp must be in 0..10000 (got " + congestionBp + ").");
            }

            EdgeId = edgeId;
            CongestionBp = congestionBp;
            RoadClosed = roadClosed;
        }
    }

    public sealed class ConvoyDelayStatus
    {
        public uint ConvoyId { get; set; }
        public ManagedConvoyMode Mode { get; set; }
        public MaterialGood Good { get; set; }
        public int Quantity { get; set; }
        public uint OriginSiteId { get; set; }
        public uint DestSiteId { get; set; }
        public ConvoyStatus Status { get; set; }
        public string CurrentEdgeId { get; set; } = string.Empty;
        public int CurrentCongestionBp { get; set; }
        public int CongestionDelayTicks { get; set; }
        public int HoldTicks { get; set; }
        public bool IsDelayedByCongestion => CongestionDelayTicks > 0 || CurrentCongestionBp >= 2500;
        public bool IsBlockedBySeverance => Status == ConvoyStatus.Held;
        public bool IsInterdicted => Status == ConvoyStatus.Interdicted;
    }

    /// <summary>
    /// Road-coupled physical convoy coordinator wrapping Wsii.Civis.Core.ConvoyService.
    /// Preserves non-teleporting FIFO custody, cash -> escrow reservation, maritime route
    /// enforcement, live TrafficUpdated road congestion slowdown (0..10000 bp), and
    /// road-severance / interdiction supply starvation.
    /// </summary>
    public sealed class RoadConvoyCoordinator
    {
        public const int MaxCongestionSlowdownBp = 8000;
        public const int MinCongestedSpeedBp = 2000;

        private readonly Dictionary<string, int> _edgeCongestionBp =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<uint, ManagedConvoyMode> _convoyModes =
            new Dictionary<uint, ManagedConvoyMode>();
        private readonly Dictionary<uint, int> _congestionProgressBp =
            new Dictionary<uint, int>();
        private readonly Dictionary<uint, int> _congestionDelayTicks =
            new Dictionary<uint, int>();

        public void RegisterRouteEdge(
            CivisWorldState world,
            string edgeId,
            uint fromSiteId,
            uint toSiteId,
            int baseTravelTicks,
            bool isWaterRoute = false,
            bool bidirectional = true)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            world.Routes.AddEdge(edgeId, fromSiteId, toSiteId, baseTravelTicks, isWaterRoute, bidirectional);
            if (!_edgeCongestionBp.ContainsKey(edgeId))
            {
                _edgeCongestionBp[edgeId] = 0;
            }
        }

        public void UpdateTrafficSamples(CivisWorldState world, IEnumerable<TrafficEdgeSample> samples)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (samples == null)
            {
                return;
            }

            foreach (TrafficEdgeSample sample in samples)
            {
                string canonical = NormalizeEdgeId(sample.EdgeId);
                _edgeCongestionBp[canonical] = sample.CongestionBp;
                if (world.Routes.Edges.ContainsKey(canonical) || world.Routes.Edges.ContainsKey(canonical + "#rev"))
                {
                    world.Routes.SetEdgeClosed(canonical, sample.RoadClosed);
                }
            }
        }

        public void SetEdgeCongestionBp(string edgeId, int congestionBp)
        {
            if (string.IsNullOrWhiteSpace(edgeId))
            {
                throw new ArgumentException("edgeId must be non-empty.", nameof(edgeId));
            }

            if (congestionBp < 0 || congestionBp > CivisConstants.BasisPointsMax)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(congestionBp),
                    "CongestionBp must be in 0..10000 (got " + congestionBp + ").");
            }

            _edgeCongestionBp[NormalizeEdgeId(edgeId)] = congestionBp;
        }

        public int GetEdgeCongestionBp(string edgeId)
        {
            if (string.IsNullOrWhiteSpace(edgeId))
            {
                return 0;
            }

            return _edgeCongestionBp.TryGetValue(NormalizeEdgeId(edgeId), out int bp) ? bp : 0;
        }

        public void SeverRoadEdge(CivisWorldState world, string edgeId)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            world.Routes.SetEdgeClosed(NormalizeEdgeId(edgeId), true);
        }

        public void RestoreRoadEdge(CivisWorldState world, string edgeId)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            world.Routes.SetEdgeClosed(NormalizeEdgeId(edgeId), false);
        }

        public static int ComputeEffectiveSpeedBp(int congestionBp)
        {
            int clamped = ContractMath.Clamp(congestionBp, 0, CivisConstants.BasisPointsMax);
            int slowdown = (int)(((long)clamped * MaxCongestionSlowdownBp) / CivisConstants.BasisPointsMax);
            return ContractMath.Clamp(CivisConstants.BasisPointsMax - slowdown, MinCongestedSpeedBp, CivisConstants.BasisPointsMax);
        }

        public SliceConvoyState DispatchSupplyConvoy(
            CivisWorldState world,
            uint polityId,
            uint originSiteId,
            uint destSiteId,
            MaterialGood good,
            int quantity,
            bool maritimeOnly = false)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            string coreGoodId = MaterialGoodRegistry.ToCoreResourceId(good);
            SliceConvoyState convoy = ExecuteWithDomainFilter(
                world,
                maritimeOnly,
                () => ConvoyService.DispatchSupplyConvoy(world, polityId, originSiteId, destSiteId, coreGoodId, quantity));

            bool isWater = IsAllWaterPath(world, convoy.RouteEdgeIds);
            _convoyModes[convoy.ConvoyId] = (maritimeOnly || isWater)
                ? ManagedConvoyMode.MaritimeConvoy
                : ManagedConvoyMode.SupplyConvoy;
            _congestionProgressBp[convoy.ConvoyId] = 0;
            _congestionDelayTicks[convoy.ConvoyId] = 0;
            return convoy;
        }

        public SliceConvoyState DispatchTradeConvoy(
            CivisWorldState world,
            uint sellerPolityId,
            uint buyerPolityId,
            uint originSiteId,
            uint destSiteId,
            MaterialGood good,
            int quantity,
            bool maritimeOnly = false)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            string coreGoodId = MaterialGoodRegistry.ToCoreResourceId(good);
            SliceConvoyState convoy = ExecuteWithDomainFilter(
                world,
                maritimeOnly,
                () => ConvoyService.DispatchTradeConvoy(
                    world, sellerPolityId, buyerPolityId, originSiteId, destSiteId, coreGoodId, quantity));

            bool isWater = IsAllWaterPath(world, convoy.RouteEdgeIds);
            _convoyModes[convoy.ConvoyId] = (maritimeOnly || isWater)
                ? ManagedConvoyMode.MaritimeConvoy
                : ManagedConvoyMode.TradeConvoy;
            _congestionProgressBp[convoy.ConvoyId] = 0;
            _congestionDelayTicks[convoy.ConvoyId] = 0;
            return convoy;
        }

        public bool InterdictConvoy(CivisWorldState world, uint convoyId, uint attackerPolityId)
        {
            return ConvoyService.InterdictConvoy(world, convoyId, attackerPolityId);
        }

        public bool RerouteConvoy(CivisWorldState world, uint convoyId)
        {
            return ConvoyService.RerouteConvoy(world, convoyId);
        }

        /// <summary>
        /// Advances all active convoys by one tick, applying integer road-congestion
        /// slowdown before delegating physical settlement and invariant checks to
        /// Wsii.Civis.Core.ConvoyService.AdvanceTick.
        /// </summary>
        public void AdvanceTick(CivisWorldState world)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            foreach (KeyValuePair<uint, SliceConvoyState> kv in world.Convoys)
            {
                SliceConvoyState convoy = kv.Value;
                if (convoy.Status != ConvoyStatus.InTransit && convoy.Status != ConvoyStatus.Held)
                {
                    continue;
                }

                if (convoy.RouteEdgeIds.Count == 0 || convoy.CurrentEdgeIndex >= convoy.RouteEdgeIds.Count)
                {
                    continue;
                }

                string edgeId = convoy.RouteEdgeIds[convoy.CurrentEdgeIndex];
                if (!world.Routes.Edges.TryGetValue(edgeId, out RouteEdge edge) || edge.IsClosed || edge.IsWaterRoute)
                {
                    continue;
                }

                int congestionBp = GetEdgeCongestionBp(edgeId);
                if (congestionBp <= 0)
                {
                    continue;
                }

                int speedBp = ComputeEffectiveSpeedBp(congestionBp);
                int acc = _congestionProgressBp.TryGetValue(convoy.ConvoyId, out int prior) ? prior : 0;
                acc = checked(acc + speedBp);

                if (acc >= CivisConstants.BasisPointsMax)
                {
                    _congestionProgressBp[convoy.ConvoyId] = acc - CivisConstants.BasisPointsMax;
                }
                else
                {
                    _congestionProgressBp[convoy.ConvoyId] = acc;
                    // Offset the single tick decrement that ConvoyService.AdvanceTick will apply,
                    // physically slowing this convoy on the congested road without skipping settlement invariants.
                    convoy.RemainingEdgeTicks = checked(convoy.RemainingEdgeTicks + 1);
                    _congestionDelayTicks[convoy.ConvoyId] =
                        (_congestionDelayTicks.TryGetValue(convoy.ConvoyId, out int d) ? d : 0) + 1;
                }
            }

            ConvoyService.AdvanceTick(world);
        }

        public IReadOnlyList<ConvoyDelayStatus> GetConvoyStatuses(CivisWorldState world, uint? destSiteId = null)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            var result = new List<ConvoyDelayStatus>();
            foreach (KeyValuePair<uint, SliceConvoyState> kv in world.Convoys)
            {
                SliceConvoyState c = kv.Value;
                if (destSiteId.HasValue && c.DestSiteId != destSiteId.Value)
                {
                    continue;
                }

                string edgeId = (c.RouteEdgeIds.Count > 0 && c.CurrentEdgeIndex < c.RouteEdgeIds.Count)
                    ? NormalizeEdgeId(c.RouteEdgeIds[c.CurrentEdgeIndex])
                    : string.Empty;
                int congestionBp = string.IsNullOrEmpty(edgeId) ? 0 : GetEdgeCongestionBp(edgeId);
                MaterialGood good = MaterialGoodRegistry.TryFromCoreResourceId(c.GoodId, out MaterialGood g)
                    ? g
                    : MaterialGood.Food;
                ManagedConvoyMode mode = _convoyModes.TryGetValue(c.ConvoyId, out ManagedConvoyMode m)
                    ? m
                    : (c.Kind == SliceConvoyKind.Trade ? ManagedConvoyMode.TradeConvoy : ManagedConvoyMode.SupplyConvoy);

                result.Add(new ConvoyDelayStatus
                {
                    ConvoyId = c.ConvoyId,
                    Mode = mode,
                    Good = good,
                    Quantity = c.Quantity,
                    OriginSiteId = c.OriginSiteId,
                    DestSiteId = c.DestSiteId,
                    Status = c.Status,
                    CurrentEdgeId = edgeId,
                    CurrentCongestionBp = congestionBp,
                    CongestionDelayTicks = _congestionDelayTicks.TryGetValue(c.ConvoyId, out int dt) ? dt : 0,
                    HoldTicks = c.HoldTicks
                });
            }

            return result;
        }

        private static SliceConvoyState ExecuteWithDomainFilter(
            CivisWorldState world,
            bool maritimeOnly,
            Func<SliceConvoyState> dispatchAction)
        {
            if (!maritimeOnly)
            {
                return dispatchAction();
            }

            var temporarilyClosed = new List<RouteEdge>();
            foreach (RouteEdge edge in world.Routes.Edges.Values)
            {
                if (!edge.IsWaterRoute && !edge.IsClosed)
                {
                    edge.IsClosed = true;
                    temporarilyClosed.Add(edge);
                }
            }

            try
            {
                return dispatchAction();
            }
            finally
            {
                for (int i = 0; i < temporarilyClosed.Count; i++)
                {
                    temporarilyClosed[i].IsClosed = false;
                }
            }
        }

        private static bool IsAllWaterPath(CivisWorldState world, List<string> edgeIds)
        {
            if (edgeIds == null || edgeIds.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < edgeIds.Count; i++)
            {
                if (!world.Routes.Edges.TryGetValue(edgeIds[i], out RouteEdge edge) || !edge.IsWaterRoute)
                {
                    return false;
                }
            }

            return true;
        }

        private static string NormalizeEdgeId(string edgeId)
        {
            if (string.IsNullOrEmpty(edgeId))
            {
                return string.Empty;
            }

            const string revSuffix = "#rev";
            return edgeId.EndsWith(revSuffix, StringComparison.Ordinal)
                ? edgeId.Substring(0, edgeId.Length - revSuffix.Length)
                : edgeId;
        }
    }
}
