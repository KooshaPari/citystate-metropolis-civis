using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter.Patrols;
using UnityEngine;
using UnityEngine.Rendering;

namespace Civis.Metropolis.Mod
{
    /// <summary>Groups zero-GC instance matrices by clean-room patrol mesh.</summary>
    internal sealed class PatrolRenderBuckets
    {
        private const int Limit = 256;
        private readonly Dictionary<PatrolEntityKind, Matrix4x4[]> _matrices =
            new Dictionary<PatrolEntityKind, Matrix4x4[]>();
        private readonly int[] _counts = new int[9];
        private readonly CivisAssetMeshRegistry _registry;

        internal PatrolRenderBuckets(CivisAssetMeshRegistry registry)
        {
            _registry = registry;
            foreach (PatrolEntityKind kind in Enum.GetValues(typeof(PatrolEntityKind)))
            {
                _matrices[kind] = new Matrix4x4[Limit];
            }
        }

        internal void Clear()
        {
            Array.Clear(_counts, 0, _counts.Length);
        }

        internal void Add(PatrolEntityKind kind, Matrix4x4 matrix)
        {
            int index = (int)kind;
            if (index < 0 || index >= _counts.Length || _counts[index] >= Limit)
            {
                return;
            }

            Matrix4x4[] bucket;
            if (_matrices.TryGetValue(kind, out bucket))
            {
                bucket[_counts[index]++] = matrix;
            }
        }

        internal void Flush(RenderParams baseParams)
        {
            for (int i = 0; i < _counts.Length; i++)
            {
                if (_counts[i] <= 0)
                {
                    continue;
                }

                PatrolEntityKind kind = (PatrolEntityKind)i;
                Matrix4x4[] bucket;
                if (!_matrices.TryGetValue(kind, out bucket))
                {
                    continue;
                }

                Mesh mesh = _registry.GetPatrolMesh(kind);
                Material material = _registry.GetMaterial(kind == PatrolEntityKind.InfantryFireteam
                    || kind == PatrolEntityKind.ReconUav
                    || kind == PatrolEntityKind.CapFighter
                    || kind == PatrolEntityKind.PatrolBoat);
                if (mesh == null || material == null)
                {
                    continue;
                }

                RenderParams rp = baseParams;
                rp.material = material;
                Graphics.RenderMeshInstanced(in rp, mesh, 0, bucket, _counts[i]);
            }
        }
    }
}
