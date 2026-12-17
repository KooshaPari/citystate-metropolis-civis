using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Patrols;
using UnityEngine;
using UnityEngine.Rendering;

namespace Civis.Metropolis.Mod
{
    /// <summary>Groups zero-GC instance matrices by clean-room patrol mesh and polity ownership.</summary>
    internal sealed class PatrolRenderBuckets
    {
        private const int Limit = 256;
        private const int OwnerCount = 2;
        private readonly Dictionary<PatrolEntityKind, Matrix4x4[]> _matrices =
            new Dictionary<PatrolEntityKind, Matrix4x4[]>();
        private readonly Dictionary<PatrolEntityKind, Matrix4x4[]> _playerMatrices =
            new Dictionary<PatrolEntityKind, Matrix4x4[]>();
        private readonly int[] _counts = new int[9];
        private readonly int[] _playerCounts = new int[9];
        private readonly CivisAssetMeshRegistry _registry;

        internal PatrolRenderBuckets(CivisAssetMeshRegistry registry)
        {
            _registry = registry;
            foreach (PatrolEntityKind kind in Enum.GetValues(typeof(PatrolEntityKind)))
            {
                _matrices[kind] = new Matrix4x4[Limit];
                _playerMatrices[kind] = new Matrix4x4[Limit];
            }
        }

        internal void Clear()
        {
            Array.Clear(_counts, 0, _counts.Length);
            Array.Clear(_playerCounts, 0, _playerCounts.Length);
        }

        /// <summary>Legacy path used when only a kind is known. Treated as AI owned.</summary>
        internal void Add(PatrolEntityKind kind, Matrix4x4 matrix)
        {
            Add(kind, matrix, false);
        }

        /// <summary>Adds a patrol transform using its real polity owner for material tinting.</summary>
        internal void Add(in PatrolRenderTransform transform)
        {
            Vector3 pos = new Vector3(transform.X, transform.Y, transform.Z);
            Quaternion rot = Quaternion.Euler(0f, transform.YawRad * Mathf.Rad2Deg,
                transform.BankRad * Mathf.Rad2Deg);
            Add(transform.EntityKind, Matrix4x4.TRS(pos, rot, Vector3.one),
                transform.PolityId == LivingWorldController.PlayerPolityId);
        }

        /// <summary>Adds a patrol instance to the AI or player bucket for its entity kind.</summary>
        internal void Add(PatrolEntityKind kind, Matrix4x4 matrix, bool isPlayer)
        {
            int index = (int)kind;
            if (index < 0 || index >= _counts.Length)
            {
                return;
            }

            int[] counts = isPlayer ? _playerCounts : _counts;
            if (counts[index] >= Limit)
            {
                return;
            }

            Dictionary<PatrolEntityKind, Matrix4x4[]> buckets = isPlayer ? _playerMatrices : _matrices;
            Matrix4x4[] bucket;
            if (buckets.TryGetValue(kind, out bucket))
            {
                bucket[counts[index]++] = matrix;
            }
        }

        internal void Flush(RenderParams baseParams)
        {
            for (int owner = 0; owner < OwnerCount; owner++)
            {
                bool isPlayer = owner == 1;
                int[] counts = isPlayer ? _playerCounts : _counts;
                Dictionary<PatrolEntityKind, Matrix4x4[]> buckets = isPlayer ? _playerMatrices : _matrices;
                for (int i = 0; i < counts.Length; i++)
                {
                    if (counts[i] <= 0)
                    {
                        continue;
                    }

                    PatrolEntityKind kind = (PatrolEntityKind)i;
                    Matrix4x4[] bucket;
                    if (!buckets.TryGetValue(kind, out bucket))
                    {
                        continue;
                    }

                    Mesh mesh = _registry.GetPatrolMesh(kind);
                    Material material = _registry.GetPatrolMaterial(kind, isPlayer);
                    if (mesh == null || material == null)
                    {
                        continue;
                    }

                    RenderParams rp = baseParams;
                    rp.material = material;
                    Graphics.RenderMeshInstanced(in rp, mesh, 0, bucket, counts[i]);
                }
            }
        }
    }
}
