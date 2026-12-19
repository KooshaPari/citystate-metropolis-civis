using System.Collections.Generic;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Fixed-cell spatial hash of occupied world positions used by AI placement.
    /// Queries are O(1) average: only the 3x3 cells around a probe are inspected,
    /// so a 10k-lot city never causes a full scan per footprint probe.
    /// </summary>
    internal sealed class PlacementSpatialIndex
    {
        private const float CellMeters = 24f;

        private readonly Dictionary<long, List<Vector2>> _cells = new Dictionary<long, List<Vector2>>();

        private static long Key(int cx, int cz)
        {
            return ((long)cx << 32) ^ (uint)cz;
        }

        private static void CellOf(Vector3 p, out int cx, out int cz)
        {
            cx = Mathf.FloorToInt(p.x / CellMeters);
            cz = Mathf.FloorToInt(p.z / CellMeters);
        }

        public void Clear()
        {
            _cells.Clear();
        }

        public void Add(Vector3 p)
        {
            CellOf(p, out int cx, out int cz);
            long key = Key(cx, cz);
            if (!_cells.TryGetValue(key, out List<Vector2> bucket))
            {
                bucket = new List<Vector2>(4);
                _cells[key] = bucket;
            }

            bucket.Add(new Vector2(p.x, p.z));
        }

        public void AddLot(LotUnit lot)
        {
            if (lot == null || lot.transform == null)
            {
                return;
            }

            Add(lot.transform.position);
        }

        public void AddRoad(SGModEdit.Road road)
        {
            Vector3 a = road.start;
            Vector3 b = road.end;
            float length = Vector3.Distance(a, b);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / CellMeters), 1, 64);
            for (int i = 0; i <= steps; i++)
            {
                Add(Vector3.Lerp(a, b, (float)i / steps));
            }
        }

        public bool AnyWithin(Vector3 probe, float radiusMeters)
        {
            float r2 = radiusMeters * radiusMeters;
            CellOf(probe, out int cx, out int cz);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!_cells.TryGetValue(Key(cx + dx, cz + dz), out List<Vector2> bucket))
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

        public static void RebuildFromHost(PlacementSpatialIndex index)
        {
            index.Clear();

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
