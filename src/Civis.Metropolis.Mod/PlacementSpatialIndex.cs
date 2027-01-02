using System.Collections.Generic;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Fixed-cell spatial hash of occupied world positions used by AI placement.
    /// Queries are O(1) average: only the 3x3 cells around a probe are inspected,
    /// so a 10k-lot city never causes a full scan per footprint probe.
    /// Host-rebuilt entries (native lots + roads) are stored separately from
    /// persistent detached AI lots so RebuildFromHost() never wipes detached buildings.
    /// </summary>
    internal sealed class PlacementSpatialIndex
    {
        private const float CellMeters = 24f;

        private readonly Dictionary<long, List<Vector2>> _hostCells = new Dictionary<long, List<Vector2>>();
        private readonly Dictionary<long, List<Vector2>> _detachedCells = new Dictionary<long, List<Vector2>>();

        private static long Key(int cx, int cz)
        {
            return ((long)cx << 32) ^ (uint)cz;
        }

        private static void CellOf(Vector3 p, out int cx, out int cz)
        {
            cx = Mathf.FloorToInt(p.x / CellMeters);
            cz = Mathf.FloorToInt(p.z / CellMeters);
        }

        private static void AddTo(Dictionary<long, List<Vector2>> cells, Vector3 p)
        {
            CellOf(p, out int cx, out int cz);
            long key = Key(cx, cz);
            if (!cells.TryGetValue(key, out List<Vector2> bucket))
            {
                bucket = new List<Vector2>(4);
                cells[key] = bucket;
            }

            bucket.Add(new Vector2(p.x, p.z));
        }

        private static bool AnyWithinIn(Dictionary<long, List<Vector2>> cells, Vector3 probe, float radiusMeters)
        {
            float r2 = radiusMeters * radiusMeters;
            CellOf(probe, out int cx, out int cz);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!cells.TryGetValue(Key(cx + dx, cz + dz), out List<Vector2> bucket))
                    {
                        continue;
                    }

                    for (int i = 0; i < bucket.Count; i++)
                    {
                        Vector2 d = bucket[i] - new Vector2(probe.x, probe.z);
                        if (d.sqrMagnitude <= r2)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        public void Clear()
        {
            _hostCells.Clear();
            _detachedCells.Clear();
        }

        public void ClearHost()
        {
            _hostCells.Clear();
        }

        public void ClearDetached()
        {
            _detachedCells.Clear();
        }

        public void Add(Vector3 p)
        {
            AddTo(_hostCells, p);
        }

        public void RegisterDetachedLot(LotUnit lot)
        {
            if (lot == null || lot.transform == null)
            {
                return;
            }

            AddTo(_detachedCells, lot.transform.position);
        }

        public void RegisterDetachedFootprint(Vector3 origin, Quaternion rot, int cols, int rows, float cellSizeMeters)
        {
            Vector3 moveX = rot * Vector3.right * cellSizeMeters;
            Vector3 moveZ = rot * Vector3.forward * cellSizeMeters;
            for (int ix = 0; ix < cols; ix++)
            {
                for (int iz = 0; iz < rows; iz++)
                {
                    AddTo(_detachedCells, origin + moveX * ix + moveZ * iz);
                }
            }
        }

        public void AddLot(LotUnit lot)
        {
            if (lot == null || lot.transform == null)
            {
                return;
            }

            AddTo(_hostCells, lot.transform.position);
        }

        public void AddRoad(SGModEdit.Road road)
        {
            Vector3 a = road.start;
            Vector3 b = road.end;
            float length = Vector3.Distance(a, b);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / CellMeters), 1, 64);
            for (int i = 0; i <= steps; i++)
            {
                AddTo(_hostCells, Vector3.Lerp(a, b, (float)i / steps));
            }
        }

        public bool AnyWithin(Vector3 probe, float radiusMeters)
        {
            return AnyWithinIn(_hostCells, probe, radiusMeters)
                || AnyWithinIn(_detachedCells, probe, radiusMeters);
        }

        public static void RebuildFromHost(PlacementSpatialIndex index)
        {
            index.ClearHost();

            LotUnit[] lots = LotManager.lots;
            if (lots != null)
            {
                for (int i = 0; i < lots.Length; i++)
                {
                    index.AddLot(lots[i]);
                }
            }

            for (int i = 0; i < SGModEdit.RoadSlots; i++)
            {
                if (SGModEdit.TryGetRoad(i, out SGModEdit.Road road))
                {
                    index.AddRoad(road);
                }
            }
        }
    }
}
