using System;
using System.Collections.Generic;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    public enum BuildingStyleKind
    {
        CivicHq = 0,
        Residential = 1,
        Commercial = 2,
        Industrial = 3,
        Fortification = 4
    }

    public readonly struct RoadGridNode : IEquatable<RoadGridNode>
    {
        public readonly int Gx;
        public readonly int Gy;

        public RoadGridNode(int gx, int gy)
        {
            Gx = gx;
            Gy = gy;
        }

        public bool Equals(RoadGridNode other) => Gx == other.Gx && Gy == other.Gy;
        public override bool Equals(object obj) => obj is RoadGridNode other && Equals(other);
        public override int GetHashCode() => unchecked((Gx * 397) ^ Gy);
        public override string ToString() => "(" + Gx + "," + Gy + ")";
    }

    public readonly struct RoadGridEdge : IEquatable<RoadGridEdge>
    {
        public readonly int Ax;
        public readonly int Ay;
        public readonly int Bx;
        public readonly int By;
        public readonly int WidthMeters;

        public RoadGridEdge(int ax, int ay, int bx, int by, int widthMeters = 12)
        {
            // Canonical ordering ensures undirected deduplication
            if (ax < bx || (ax == bx && ay <= by))
            {
                Ax = ax;
                Ay = ay;
                Bx = bx;
                By = by;
            }
            else
            {
                Ax = bx;
                Ay = by;
                Bx = ax;
                By = ay;
            }

            WidthMeters = widthMeters == 6 ? 6 : 12;
        }

        public RoadGridNode NodeA => new RoadGridNode(Ax, Ay);
        public RoadGridNode NodeB => new RoadGridNode(Bx, By);

        public bool Equals(RoadGridEdge other)
            => Ax == other.Ax && Ay == other.Ay && Bx == other.Bx && By == other.By;

        public override bool Equals(object obj) => obj is RoadGridEdge other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Ax;
                hash = (hash * 397) ^ Ay;
                hash = (hash * 397) ^ Bx;
                hash = (hash * 397) ^ By;
                return hash;
            }
        }
    }

    /// <summary>
    /// Host-neutral architectural structure placement fronting a polity street segment.
    /// Materialized by AiSettlementBuilder using genuine Citystate Metropolis modular building Sets.
    /// </summary>
    public readonly struct PlannedBuildingPlacement
    {
        public readonly float X;
        public readonly float Z;
        public readonly float YawDegrees;
        public readonly int FootprintCols;
        public readonly int FootprintRows;
        public readonly int Floors;
        public readonly BuildingStyleKind Style;

        public PlannedBuildingPlacement(
            float x,
            float z,
            float yawDegrees,
            int footprintCols,
            int footprintRows,
            int floors,
            BuildingStyleKind style)
        {
            X = x;
            Z = z;
            YawDegrees = yawDegrees;
            FootprintCols = footprintCols;
            FootprintRows = footprintRows;
            Floors = floors;
            Style = style;
        }

        public PlannedBuildingPlacement Shifted(float dx, float dz)
        {
            return new PlannedBuildingPlacement(X + dx, Z + dz, YawDegrees, FootprintCols, FootprintRows, Floors, Style);
        }
    }

    /// <summary>
    /// Per-polity connected street graph snapped to 64m blocks (8 exact blocks per 512m territory tile).
    /// Enforces strict connectivity: every road edge added after the seed edge MUST attach to an
    /// existing node on the graph, guaranteeing genuine 3-way/4-way intersections and zero floating stubs.
    /// Zero Unity references.
    /// </summary>
    public sealed class PolityRoadGraph
    {
        /// <summary>
        /// 64m block spacing divides 512m territory tiles into exactly 8x8 blocks so arterial
        /// corridors connect tile centers on exact grid coordinates with zero gaps.
        /// </summary>
        public const float BlockSpacingMeters = 64f;
        public const int BlocksPerTile = 8;

        private static readonly int[] DirX = { 1, 0, -1, 0 };
        private static readonly int[] DirY = { 0, 1, 0, -1 };

        private readonly HashSet<RoadGridNode> _nodes = new HashSet<RoadGridNode>();
        private readonly HashSet<RoadGridEdge> _edgeSet = new HashSet<RoadGridEdge>();
        private readonly List<RoadGridEdge> _edges = new List<RoadGridEdge>();

        public float OriginX { get; set; }
        public float OriginZ { get; set; }
        public TileCoord OriginTile { get; set; }
        public bool AnchorResolved { get; set; }

        public IReadOnlyCollection<RoadGridNode> Nodes => _nodes;
        public IReadOnlyList<RoadGridEdge> Edges => _edges;
        public int NodeCount => _nodes.Count;
        public int EdgeCount => _edges.Count;

        public void InitializeOrigin(float originX, float originZ, TileCoord originTile)
        {
            OriginX = originX;
            OriginZ = originZ;
            OriginTile = originTile;
            _nodes.Add(new RoadGridNode(0, 0));
        }

        public void ApplyAnchorOffset(float dx, float dz)
        {
            OriginX += dx;
            OriginZ += dz;
            AnchorResolved = true;
        }

        public PlannedPoint NodeToWorld(RoadGridNode node)
        {
            return new PlannedPoint(
                OriginX + node.Gx * BlockSpacingMeters,
                OriginZ + node.Gy * BlockSpacingMeters);
        }

        public PlannedPoint NodeToWorld(int gx, int gy)
        {
            return new PlannedPoint(
                OriginX + gx * BlockSpacingMeters,
                OriginZ + gy * BlockSpacingMeters);
        }

        public RoadGridNode TileCenterNode(TileCoord tile)
        {
            return new RoadGridNode(
                (tile.X - OriginTile.X) * BlocksPerTile,
                (tile.Y - OriginTile.Y) * BlocksPerTile);
        }

        public PlannedRoadSegment EdgeToRoadSegment(RoadGridEdge edge)
        {
            PlannedPoint a = NodeToWorld(edge.Ax, edge.Ay);
            PlannedPoint b = NodeToWorld(edge.Bx, edge.By);
            return new PlannedRoadSegment(a.X, a.Z, b.X, b.Z, edge.WidthMeters);
        }

        public bool ContainsNode(RoadGridNode node) => _nodes.Contains(node);
        public bool ContainsEdge(RoadGridEdge edge) => _edgeSet.Contains(edge);

        /// <summary>
        /// Adds an edge only if it is new and attaches to the existing graph (or seeds the first edge at (0,0)).
        /// Returns false if duplicate or disconnected.
        /// </summary>
        public bool TryAddConnectedEdge(RoadGridNode a, RoadGridNode b, int widthMeters, out RoadGridEdge added)
        {
            added = new RoadGridEdge(a.Gx, a.Gy, b.Gx, b.Gy, widthMeters);
            if (a.Equals(b))
            {
                return false;
            }

            if (_edgeSet.Contains(added))
            {
                return false;
            }

            if (_nodes.Count > 0 && !_nodes.Contains(a) && !_nodes.Contains(b))
            {
                return false;
            }

            _nodes.Add(a);
            _nodes.Add(b);
            _edgeSet.Add(added);
            _edges.Add(added);
            return true;
        }

        /// <summary>
        /// Restores persisted edges directly during save deserialization.
        /// </summary>
        public void RestoreEdge(RoadGridEdge edge)
        {
            if (_edgeSet.Add(edge))
            {
                _nodes.Add(edge.NodeA);
                _nodes.Add(edge.NodeB);
                _edges.Add(edge);
            }
        }

        /// <summary>
        /// Seeds an unmistakable Day-0 connected starter street grid around (0,0):
        /// - Regular polities: 2x2 full block grid (12 connected 64m edges = 4-way center + four 3-way T-junctions + 4 corners).
        /// - Raiders: rugged compact cross + NE/SW compound loop (8 connected 64m edges).
        /// </summary>
        public List<RoadGridEdge> PlanStarterTownGrid(bool compactRaider, int roadWidth)
        {
            var added = new List<RoadGridEdge>();
            _nodes.Add(new RoadGridNode(0, 0));

            // 1. Core 4-arm crossroad meeting cleanly at (0,0)
            AddIfNew(0, 0, 1, 0, roadWidth, added);
            AddIfNew(0, 0, -1, 0, roadWidth, added);
            AddIfNew(0, 0, 0, 1, roadWidth, added);
            AddIfNew(0, 0, 0, -1, roadWidth, added);

            if (compactRaider)
            {
                // Rugged 2-quadrant fortified loop attached directly to the core cross
                AddIfNew(1, 0, 1, 1, roadWidth, added);
                AddIfNew(0, 1, 1, 1, roadWidth, added);
                AddIfNew(-1, 0, -1, -1, roadWidth, added);
                AddIfNew(0, -1, -1, -1, roadWidth, added);
                return added;
            }

            // 2. Full 2x2 perimeter block ring closing all 4 quadrants into real 3-way & 4-way intersections
            AddIfNew(1, 0, 1, 1, roadWidth, added);
            AddIfNew(0, 1, 1, 1, roadWidth, added);
            AddIfNew(-1, 0, -1, 1, roadWidth, added);
            AddIfNew(0, 1, -1, 1, roadWidth, added);
            AddIfNew(1, 0, 1, -1, roadWidth, added);
            AddIfNew(0, -1, 1, -1, roadWidth, added);
            AddIfNew(-1, 0, -1, -1, roadWidth, added);
            AddIfNew(0, -1, -1, -1, roadWidth, added);

            return added;
        }

        /// <summary>
        /// Extends the town street grid by 1 outward connected block plus any cross-street closing links
        /// to neighboring existing nodes, forming genuine city blocks and 3-way/4-way intersections.
        /// </summary>
        public List<RoadGridEdge> ExtendConnectedTownBlock(
            int maxRadiusBlocks,
            int roadWidth,
            int preferredDirOffset,
            int maxNewEdges,
            Func<PlannedPoint, bool> isPointValid = null)
        {
            var added = new List<RoadGridEdge>();
            if (maxNewEdges <= 0 || _nodes.Count == 0)
            {
                return added;
            }

            // Deterministic ordering of existing nodes closest to HQ center first (grows compact town outward)
            var ordered = new List<RoadGridNode>(_nodes);
            ordered.Sort((u, v) =>
            {
                int du = Math.Abs(u.Gx) + Math.Abs(u.Gy);
                int dv = Math.Abs(v.Gx) + Math.Abs(v.Gy);
                if (du != dv) return du.CompareTo(dv);
                if (u.Gx != v.Gx) return u.Gx.CompareTo(v.Gx);
                return u.Gy.CompareTo(v.Gy);
            });

            // Pass 1: Close any missing internal cross-street link between two existing adjacent nodes first
            for (int i = 0; i < ordered.Count && added.Count < maxNewEdges; i++)
            {
                RoadGridNode u = ordered[i];
                if (Math.Abs(u.Gx) > maxRadiusBlocks || Math.Abs(u.Gy) > maxRadiusBlocks)
                {
                    continue;
                }

                for (int d = 0; d < 4 && added.Count < maxNewEdges; d++)
                {
                    int dir = (d + Math.Abs(preferredDirOffset)) % 4;
                    var v = new RoadGridNode(u.Gx + DirX[dir], u.Gy + DirY[dir]);
                    if (Math.Abs(v.Gx) > maxRadiusBlocks || Math.Abs(v.Gy) > maxRadiusBlocks)
                    {
                        continue;
                    }

                    if (_nodes.Contains(v) && !_edgeSet.Contains(new RoadGridEdge(u.Gx, u.Gy, v.Gx, v.Gy, roadWidth)))
                    {
                        if (isPointValid == null || isPointValid(NodeToWorld(v)))
                        {
                            AddIfNew(u.Gx, u.Gy, v.Gx, v.Gy, roadWidth, added);
                        }
                    }
                }
            }

            if (added.Count >= maxNewEdges)
            {
                return added;
            }

            // Pass 2: Extend 1 new node outward from an existing frontier node and close its perpendicular links
            for (int i = 0; i < ordered.Count && added.Count < maxNewEdges; i++)
            {
                RoadGridNode u = ordered[i];
                if (Math.Abs(u.Gx) > maxRadiusBlocks || Math.Abs(u.Gy) > maxRadiusBlocks)
                {
                    continue;
                }

                for (int d = 0; d < 4 && added.Count < maxNewEdges; d++)
                {
                    int dir = (d + Math.Abs(preferredDirOffset)) % 4;
                    var v = new RoadGridNode(u.Gx + DirX[dir], u.Gy + DirY[dir]);
                    if (Math.Abs(v.Gx) > maxRadiusBlocks || Math.Abs(v.Gy) > maxRadiusBlocks)
                    {
                        continue;
                    }

                    if (_nodes.Contains(v))
                    {
                        continue;
                    }

                    if (isPointValid != null && !isPointValid(NodeToWorld(v)))
                    {
                        continue;
                    }

                    if (AddIfNew(u.Gx, u.Gy, v.Gx, v.Gy, roadWidth, added))
                    {
                        // Immediately try to close cross-streets from v to any already-existing adjacent node
                        // so we build real blocks instead of lone tentacles!
                        for (int cd = 0; cd < 4 && added.Count < maxNewEdges; cd++)
                        {
                            var neighbor = new RoadGridNode(v.Gx + DirX[cd], v.Gy + DirY[cd]);
                            if (!neighbor.Equals(u) && _nodes.Contains(neighbor))
                            {
                                AddIfNew(v.Gx, v.Gy, neighbor.Gx, neighbor.Gy, roadWidth, added);
                            }
                        }

                        // If v had no parallel neighbor yet, add 1 perpendicular wing + close back to u's neighbor
                        // to form an immediate U/L block corner when budget permits!
                        if (added.Count == 1 && maxNewEdges >= 2)
                        {
                            int perpDir = (dir + 1) % 4;
                            var wing = new RoadGridNode(v.Gx + DirX[perpDir], v.Gy + DirY[perpDir]);
                            if (Math.Abs(wing.Gx) <= maxRadiusBlocks
                                && Math.Abs(wing.Gy) <= maxRadiusBlocks
                                && (isPointValid == null || isPointValid(NodeToWorld(wing))))
                            {
                                AddIfNew(v.Gx, v.Gy, wing.Gx, wing.Gy, roadWidth, added);
                                var uSide = new RoadGridNode(u.Gx + DirX[perpDir], u.Gy + DirY[perpDir]);
                                if (added.Count < maxNewEdges && _nodes.Contains(uSide))
                                {
                                    AddIfNew(wing.Gx, wing.Gy, uSide.Gx, uSide.Gy, roadWidth, added);
                                }
                            }
                        }

                        return added;
                    }
                }
            }

            return added;
        }

        /// <summary>
        /// Advances a connected arterial road from the closest existing node on the polity's road graph
        /// toward <paramref name="target"/> (e.g., a newly claimed adjacent tile center) by up to
        /// <paramref name="maxSteps"/> 64m connected segments.
        /// </summary>
        public List<RoadGridEdge> AdvanceArterialToward(
            RoadGridNode target,
            int maxSteps,
            int roadWidth,
            out bool reachedTarget,
            Func<PlannedPoint, bool> isPointValid = null)
        {
            var added = new List<RoadGridEdge>();
            reachedTarget = _nodes.Contains(target);
            if (reachedTarget || maxSteps <= 0 || _nodes.Count == 0)
            {
                return added;
            }

            RoadGridNode cur = FindClosestNode(target);
            for (int step = 0; step < maxSteps; step++)
            {
                if (cur.Equals(target))
                {
                    reachedTarget = true;
                    break;
                }

                int dx = target.Gx - cur.Gx;
                int dy = target.Gy - cur.Gy;

                // Try primary axis first, then secondary axis (clean Manhattan L-route, zero diagonals)
                RoadGridNode firstCand;
                RoadGridNode secondCand;
                if (Math.Abs(dx) >= Math.Abs(dy))
                {
                    firstCand = new RoadGridNode(cur.Gx + Math.Sign(dx), cur.Gy);
                    secondCand = dy != 0
                        ? new RoadGridNode(cur.Gx, cur.Gy + Math.Sign(dy))
                        : new RoadGridNode(cur.Gx, cur.Gy + 1);
                }
                else
                {
                    firstCand = new RoadGridNode(cur.Gx, cur.Gy + Math.Sign(dy));
                    secondCand = dx != 0
                        ? new RoadGridNode(cur.Gx + Math.Sign(dx), cur.Gy)
                        : new RoadGridNode(cur.Gx + 1, cur.Gy);
                }

                RoadGridNode next = firstCand;
                if (isPointValid != null && !isPointValid(NodeToWorld(firstCand)))
                {
                    if (isPointValid(NodeToWorld(secondCand)))
                    {
                        next = secondCand;
                    }
                    else
                    {
                        break;
                    }
                }

                if (!_edgeSet.Contains(new RoadGridEdge(cur.Gx, cur.Gy, next.Gx, next.Gy, roadWidth)))
                {
                    AddIfNew(cur.Gx, cur.Gy, next.Gx, next.Gy, roadWidth, added);
                }

                cur = next;
                if (cur.Equals(target))
                {
                    reachedTarget = true;
                    break;
                }
            }

            return added;
        }

        /// <summary>
        /// Blooms a connected local district/outpost cross + loop anchored directly at <paramref name="center"/>,
        /// which MUST already exist on the graph (e.g., reached by an arterial road).
        /// </summary>
        public List<RoadGridEdge> PlanConnectedDistrictCross(
            RoadGridNode center,
            int roadWidth,
            int maxNewEdges,
            Func<PlannedPoint, bool> isPointValid = null)
        {
            var added = new List<RoadGridEdge>();
            if (!_nodes.Contains(center) || maxNewEdges <= 0)
            {
                return added;
            }

            // Add 4 cardinal arms from center, then close 1 quadrant loop if budget allows
            for (int d = 0; d < 4 && added.Count < maxNewEdges; d++)
            {
                var n = new RoadGridNode(center.Gx + DirX[d], center.Gy + DirY[d]);
                if (isPointValid == null || isPointValid(NodeToWorld(n)))
                {
                    AddIfNew(center.Gx, center.Gy, n.Gx, n.Gy, roadWidth, added);
                }
            }

            if (added.Count < maxNewEdges)
            {
                var corner = new RoadGridNode(center.Gx + 1, center.Gy + 1);
                if (isPointValid == null || isPointValid(NodeToWorld(corner)))
                {
                    if (_nodes.Contains(new RoadGridNode(center.Gx + 1, center.Gy)))
                    {
                        AddIfNew(center.Gx + 1, center.Gy, corner.Gx, corner.Gy, roadWidth, added);
                    }

                    if (added.Count < maxNewEdges && _nodes.Contains(new RoadGridNode(center.Gx, center.Gy + 1)))
                    {
                        AddIfNew(center.Gx, center.Gy + 1, corner.Gx, corner.Gy, roadWidth, added);
                    }
                }
            }

            return added;
        }

        public RoadGridNode FindClosestNode(RoadGridNode target)
        {
            RoadGridNode best = new RoadGridNode(0, 0);
            int bestDist = int.MaxValue;
            foreach (RoadGridNode n in _nodes)
            {
                int dist = Math.Abs(n.Gx - target.Gx) + Math.Abs(n.Gy - target.Gy);
                if (dist < bestDist
                    || (dist == bestDist && (n.Gx < best.Gx || (n.Gx == best.Gx && n.Gy < best.Gy))))
                {
                    bestDist = dist;
                    best = n;
                }
            }

            return best;
        }

        /// <summary>
        /// Verifies via BFS from (0,0) that every node and edge in the polity road graph
        /// belongs to a single connected component (ZERO floating disconnected road stubs).
        /// </summary>
        public bool IsFullyConnected()
        {
            if (_edges.Count == 0)
            {
                return true;
            }

            var adj = new Dictionary<RoadGridNode, List<RoadGridNode>>(_nodes.Count);
            for (int i = 0; i < _edges.Count; i++)
            {
                RoadGridNode a = _edges[i].NodeA;
                RoadGridNode b = _edges[i].NodeB;
                if (!adj.TryGetValue(a, out List<RoadGridNode> la))
                {
                    la = new List<RoadGridNode>();
                    adj[a] = la;
                }

                if (!adj.TryGetValue(b, out List<RoadGridNode> lb))
                {
                    lb = new List<RoadGridNode>();
                    adj[b] = lb;
                }

                la.Add(b);
                lb.Add(a);
            }

            RoadGridNode start = _nodes.Contains(new RoadGridNode(0, 0)) ? new RoadGridNode(0, 0) : _edges[0].NodeA;
            var visited = new HashSet<RoadGridNode> { start };
            var queue = new Queue<RoadGridNode>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                RoadGridNode cur = queue.Dequeue();
                if (!adj.TryGetValue(cur, out List<RoadGridNode> neighbors))
                {
                    continue;
                }

                for (int i = 0; i < neighbors.Count; i++)
                {
                    if (visited.Add(neighbors[i]))
                    {
                        queue.Enqueue(neighbors[i]);
                    }
                }
            }

            return visited.Count == adj.Count;
        }

        public int CountMultiWayJunctions(int minDegree = 3)
        {
            var deg = new Dictionary<RoadGridNode, int>(_nodes.Count);
            for (int i = 0; i < _edges.Count; i++)
            {
                RoadGridNode a = _edges[i].NodeA;
                RoadGridNode b = _edges[i].NodeB;
                deg[a] = deg.TryGetValue(a, out int da) ? da + 1 : 1;
                deg[b] = deg.TryGetValue(b, out int db) ? db + 1 : 1;
            }

            int count = 0;
            foreach (int d in deg.Values)
            {
                if (d >= minDegree)
                {
                    count++;
                }
            }

            return count;
        }

        public PolityRoadGraph Clone()
        {
            var copy = new PolityRoadGraph
            {
                OriginX = OriginX,
                OriginZ = OriginZ,
                OriginTile = OriginTile,
                AnchorResolved = AnchorResolved
            };

            foreach (RoadGridNode n in _nodes)
            {
                copy._nodes.Add(n);
            }

            for (int i = 0; i < _edges.Count; i++)
            {
                copy.RestoreEdge(_edges[i]);
            }

            return copy;
        }

        private bool AddIfNew(int ax, int ay, int bx, int by, int width, List<RoadGridEdge> added)
        {
            if (TryAddConnectedEdge(new RoadGridNode(ax, ay), new RoadGridNode(bx, by), width, out RoadGridEdge edge))
            {
                added.Add(edge);
                return true;
            }

            return false;
        }
    }
}
