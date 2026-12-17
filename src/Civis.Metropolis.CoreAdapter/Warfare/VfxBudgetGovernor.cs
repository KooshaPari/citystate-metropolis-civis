using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter.Warfare
{
    /// <summary>
    /// Visual effect priority tier. Higher integer value strictly outranks lower tiers
    /// during hard-cap budget eviction (CriticalImpact &gt; AaIntercept &gt; Tracer &gt; AmbientSmoke).
    /// </summary>
    public enum VfxCategory : byte
    {
        AmbientSmoke = 0,
        Tracer = 1,
        AaIntercept = 2,
        CriticalImpact = 3
    }

    /// <summary>
    /// Deterministic VFX spawn request evaluated by VfxBudgetGovernor.
    /// Distances and coordinates use integer metres/centimetres only.
    /// </summary>
    public readonly struct VfxSpawnRequest
    {
        public readonly VfxCategory Category;
        public readonly long DistanceMeters;
        public readonly int DurationTicks;
        public readonly uint SourceUnitId;
        public readonly long XCm;
        public readonly long YCm;

        public VfxSpawnRequest(
            VfxCategory category,
            long distanceMeters,
            int durationTicks,
            uint sourceUnitId = 0u,
            long xCm = 0L,
            long yCm = 0L)
        {
            Category = category;
            DistanceMeters = distanceMeters;
            DurationTicks = durationTicks;
            SourceUnitId = sourceUnitId;
            XCm = xCm;
            YCm = yCm;
        }
    }

    /// <summary>One currently active VFX entry tracked within the hard pool cap.</summary>
    public readonly struct ActiveVfxInstance
    {
        public readonly int InstanceId;
        public readonly VfxCategory Category;
        public readonly long DistanceMeters;
        public readonly long ExpiresAtTick;
        public readonly uint SourceUnitId;
        public readonly long XCm;
        public readonly long YCm;

        public ActiveVfxInstance(
            int instanceId,
            VfxCategory category,
            long distanceMeters,
            long expiresAtTick,
            uint sourceUnitId,
            long xCm,
            long yCm)
        {
            InstanceId = instanceId;
            Category = category;
            DistanceMeters = distanceMeters;
            ExpiresAtTick = expiresAtTick;
            SourceUnitId = sourceUnitId;
            XCm = xCm;
            YCm = yCm;
        }
    }

    /// <summary>Outcome of a deterministic VFX budget admission check.</summary>
    public readonly struct VfxBudgetDecision
    {
        public readonly bool Accepted;
        public readonly int AssignedInstanceId;
        public readonly int EvictedInstanceId;
        public readonly string Reason;

        public VfxBudgetDecision(bool accepted, int assignedInstanceId, int evictedInstanceId, string reason)
        {
            Accepted = accepted;
            AssignedInstanceId = assignedInstanceId;
            EvictedInstanceId = evictedInstanceId;
            Reason = reason ?? string.Empty;
        }
    }

    /// <summary>
    /// Deterministic active-VFX &amp; projectile pool budget governor with distance LOD culling
    /// and strict priority eviction (CriticalImpact &gt; AaIntercept &gt; Tracer &gt; AmbientSmoke).
    /// Guarantees ActiveCount never exceeds MaxActiveVfx even under massive artillery/AA barrages.
    /// Zero Unity references; integer-only math.
    /// </summary>
    public sealed class VfxBudgetGovernor
    {
        public const int DefaultMaxActiveVfx = 128;
        public const long DefaultAmbientSmokeMaxDistMeters = 800L;
        public const long DefaultTracerMaxDistMeters = 1800L;
        public const long DefaultAaInterceptMaxDistMeters = 4500L;
        public const long DefaultCriticalImpactMaxDistMeters = 12000L;

        private readonly List<ActiveVfxInstance> _active = new List<ActiveVfxInstance>();
        private readonly long[] _maxDistanceByCategory = new long[4];
        private int _nextInstanceId = 1;

        public int MaxActiveVfx { get; }
        public int ActiveCount { get { return _active.Count; } }
        public IReadOnlyList<ActiveVfxInstance> ActiveInstances { get { return _active; } }

        public long TotalAccepted { get; private set; }
        public long TotalCulledByLod { get; private set; }
        public long TotalCulledByBudget { get; private set; }
        public long TotalEvicted { get; private set; }
        public long TotalExpired { get; private set; }

        public VfxBudgetGovernor(
            int maxActiveVfx = DefaultMaxActiveVfx,
            long ambientSmokeMaxDistMeters = DefaultAmbientSmokeMaxDistMeters,
            long tracerMaxDistMeters = DefaultTracerMaxDistMeters,
            long aaInterceptMaxDistMeters = DefaultAaInterceptMaxDistMeters,
            long criticalImpactMaxDistMeters = DefaultCriticalImpactMaxDistMeters)
        {
            if (maxActiveVfx <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxActiveVfx), "MaxActiveVfx must be positive.");
            }

            if (ambientSmokeMaxDistMeters < 0L || tracerMaxDistMeters < 0L
                || aaInterceptMaxDistMeters < 0L || criticalImpactMaxDistMeters < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(ambientSmokeMaxDistMeters),
                    "LOD cull distances must be non-negative.");
            }

            MaxActiveVfx = maxActiveVfx;
            _maxDistanceByCategory[(int)VfxCategory.AmbientSmoke] = ambientSmokeMaxDistMeters;
            _maxDistanceByCategory[(int)VfxCategory.Tracer] = tracerMaxDistMeters;
            _maxDistanceByCategory[(int)VfxCategory.AaIntercept] = aaInterceptMaxDistMeters;
            _maxDistanceByCategory[(int)VfxCategory.CriticalImpact] = criticalImpactMaxDistMeters;
        }

        public long GetMaxDistanceMeters(VfxCategory category)
        {
            int idx = (int)category;
            if (idx < 0 || idx >= _maxDistanceByCategory.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(category), "Unknown VfxCategory.");
            }

            return _maxDistanceByCategory[idx];
        }

        /// <summary>Expires all active instances whose lifetime has elapsed at currentTick.</summary>
        public int Tick(long currentTick)
        {
            if (currentTick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(currentTick), "Tick must be non-negative.");
            }

            int expired = 0;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                if (currentTick >= _active[i].ExpiresAtTick)
                {
                    _active.RemoveAt(i);
                    expired++;
                }
            }

            TotalExpired += expired;
            return expired;
        }

        /// <summary>
        /// Evaluates a spawn request against distance LOD and the hard active pool cap.
        /// Higher-priority categories (or strictly closer instances of the same category)
        /// deterministically evict the lowest-priority/farthest active instance when full.
        /// </summary>
        public VfxBudgetDecision TrySpawn(VfxSpawnRequest request, long currentTick)
        {
            if (currentTick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(currentTick), "Tick must be non-negative.");
            }

            int catIdx = (int)request.Category;
            if (catIdx < 0 || catIdx >= _maxDistanceByCategory.Length)
            {
                return new VfxBudgetDecision(false, 0, 0, "invalid_category");
            }

            if (request.DurationTicks <= 0 || request.DistanceMeters < 0L)
            {
                return new VfxBudgetDecision(false, 0, 0, "invalid_request");
            }

            if (request.DistanceMeters > _maxDistanceByCategory[catIdx])
            {
                TotalCulledByLod++;
                return new VfxBudgetDecision(false, 0, 0, "culled_distance_lod");
            }

            long expiresAt = checked(currentTick + request.DurationTicks);

            if (_active.Count < MaxActiveVfx)
            {
                int assignedId = _nextInstanceId++;
                _active.Add(new ActiveVfxInstance(
                    assignedId,
                    request.Category,
                    request.DistanceMeters,
                    expiresAt,
                    request.SourceUnitId,
                    request.XCm,
                    request.YCm));
                TotalAccepted++;
                return new VfxBudgetDecision(true, assignedId, 0, "accepted");
            }

            int victimIndex = FindEvictionVictimIndex(request.Category, request.DistanceMeters);
            if (victimIndex < 0)
            {
                TotalCulledByBudget++;
                return new VfxBudgetDecision(false, 0, 0, "culled_budget_full");
            }

            int evictedId = _active[victimIndex].InstanceId;
            int newId = _nextInstanceId++;
            _active[victimIndex] = new ActiveVfxInstance(
                newId,
                request.Category,
                request.DistanceMeters,
                expiresAt,
                request.SourceUnitId,
                request.XCm,
                request.YCm);

            TotalEvicted++;
            TotalAccepted++;
            return new VfxBudgetDecision(true, newId, evictedId, "accepted_via_eviction");
        }

        public int CountByCategory(VfxCategory category)
        {
            int count = 0;
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Category == category)
                {
                    count++;
                }
            }

            return count;
        }

        public void Clear()
        {
            _active.Clear();
        }

        private int FindEvictionVictimIndex(VfxCategory incomingCategory, long incomingDistanceMeters)
        {
            int bestIdx = -1;
            ActiveVfxInstance best = default;

            for (int i = 0; i < _active.Count; i++)
            {
                ActiveVfxInstance cand = _active[i];
                bool evictable = cand.Category < incomingCategory
                    || (cand.Category == incomingCategory && cand.DistanceMeters > incomingDistanceMeters);
                if (!evictable)
                {
                    continue;
                }

                if (bestIdx < 0 || IsWorseVictim(cand, best))
                {
                    bestIdx = i;
                    best = cand;
                }
            }

            return bestIdx;
        }

        /// <summary>
        /// Returns true if candidate is a strictly better eviction target than current best:
        /// 1. Lower VfxCategory priority
        /// 2. Farther distance from camera
        /// 3. Earlier expiry tick
        /// 4. Lower InstanceId (deterministic tie-break)
        /// </summary>
        private static bool IsWorseVictim(ActiveVfxInstance cand, ActiveVfxInstance currentBest)
        {
            if (cand.Category != currentBest.Category)
            {
                return cand.Category < currentBest.Category;
            }

            if (cand.DistanceMeters != currentBest.DistanceMeters)
            {
                return cand.DistanceMeters > currentBest.DistanceMeters;
            }

            if (cand.ExpiresAtTick != currentBest.ExpiresAtTick)
            {
                return cand.ExpiresAtTick < currentBest.ExpiresAtTick;
            }

            return cand.InstanceId < currentBest.InstanceId;
        }
    }
}
