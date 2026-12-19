using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter.Warfare;

namespace Civis.Metropolis.CoreAdapter.ControlAndStrain
{
    /// <summary>
    /// 4-tier CtA/MoWAS direct-control authority ladder.
    /// Higher numeric value = higher human/direct authority.
    /// </summary>
    public enum ControlTier : byte
    {
        AiDoctrine = 0,
        PlayerRts = 1,
        PlayerDirect = 2,
        TurretOverride = 3
    }

    public enum ControlTargetKind : byte
    {
        Unit = 0,
        Turret = 1
    }

    /// <summary>
    /// A direct-control lease for one unit or turret. Leases are per-target only.
    /// </summary>
    public sealed class DirectControlLease
    {
        public uint TargetId { get; }
        public ControlTargetKind TargetKind { get; }
        public uint FormationId { get; }
        public ControlTier Tier { get; }
        public long IssuedTick { get; }
        public int TimeoutTicks { get; }
        public WeaponsControlOrder? WconOverride { get; }

        public DirectControlLease(
            uint targetId,
            ControlTargetKind targetKind,
            uint formationId,
            ControlTier tier,
            long issuedTick,
            int timeoutTicks,
            WeaponsControlOrder? wconOverride)
        {
            if (targetId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(targetId), "TargetId must be non-zero.");
            }

            if (timeoutTicks < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutTicks), "TimeoutTicks must be non-negative.");
            }

            if (wconOverride.HasValue && !Enum.IsDefined(typeof(WeaponsControlOrder), wconOverride.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(wconOverride), "WconOverride is not a defined WeaponsControlOrder.");
            }

            TargetId = targetId;
            TargetKind = targetKind;
            FormationId = formationId;
            Tier = tier;
            IssuedTick = issuedTick;
            TimeoutTicks = timeoutTicks;
            WconOverride = wconOverride;
        }

        public bool IsExpired(long tick)
        {
            if (TimeoutTicks == 0)
            {
                return false;
            }

            long elapsed = tick - IssuedTick;
            if (elapsed < 0L)
            {
                return false;
            }

            return elapsed >= TimeoutTicks;
        }
    }

    /// <summary>
    /// Tracks command authority per unit/turret with an Anti-X4 guarantee:
    /// acquiring PlayerDirect/TurretOverride on one target mutates only that target's
    /// lease; sibling units in the same formation keep their existing authority and
    /// continue executing AiDoctrine/PlayerRts orders uninterrupted.
    /// </summary>
    public sealed class DirectControlAuthority
    {
        private readonly Dictionary<uint, ControlTier> _baselineTierByTarget =
            new Dictionary<uint, ControlTier>();

        private readonly Dictionary<uint, uint> _formationByTarget =
            new Dictionary<uint, uint>();

        private readonly Dictionary<uint, ControlTargetKind> _kindByTarget =
            new Dictionary<uint, ControlTargetKind>();

        private readonly Dictionary<uint, DirectControlLease> _activeLeaseByTarget =
            new Dictionary<uint, DirectControlLease>();

        public int RegisteredTargetCount => _baselineTierByTarget.Count;
        public int ActiveLeaseCount => _activeLeaseByTarget.Count;

        /// <summary>
        /// Registers (or updates) a target's baseline metadata. The signature is intentionally
        /// unchanged: it carries no tick. Callers that may be re-registering a turret whose
        /// stored lease can have expired must call <see cref="ExpireLeases"/> with the current
        /// tick before invoking this method, so an expired lease cannot survive re-registration.
        /// </summary>
        public void RegisterTarget(uint targetId, ControlTargetKind kind, uint formationId, ControlTier baselineTier)
        {
            ValidateTargetId(targetId);
            ValidateTier(baselineTier);
            ValidateTierForKind(baselineTier, kind, nameof(baselineTier));

            // Reconcile any active lease with a requested kind change before touching state.
            if (_activeLeaseByTarget.TryGetValue(targetId, out DirectControlLease existing))
            {
                ValidateTierForKind(existing.Tier, kind, nameof(kind));
            }

            _baselineTierByTarget[targetId] = baselineTier;
            _formationByTarget[targetId] = formationId;
            _kindByTarget[targetId] = kind;
        }

        public void SetBaselineTier(uint targetId, ControlTier baselineTier)
        {
            EnsureRegistered(targetId);
            ValidateTier(baselineTier);
            ValidateTierForKind(baselineTier, _kindByTarget[targetId], nameof(baselineTier));
            _baselineTierByTarget[targetId] = baselineTier;
        }

        public ControlTier GetBaselineTier(uint targetId)
        {
            EnsureRegistered(targetId);
            return _baselineTierByTarget[targetId];
        }

        public uint GetFormationId(uint targetId)
        {
            EnsureRegistered(targetId);
            return _formationByTarget[targetId];
        }

        /// <summary>
        /// Acquires a direct-control lease for one target. Only this target is mutated.
        /// Sibling targets in the same formation remain untouched (Anti-X4 guarantee).
        /// </summary>
        public DirectControlLease AcquireLease(
            uint targetId,
            ControlTier tier,
            long issuedTick,
            int timeoutTicks,
            WeaponsControlOrder? wconOverride = null)
        {
            EnsureRegistered(targetId);
            ValidateTier(tier);

            if (tier == ControlTier.AiDoctrine)
            {
                throw new InvalidOperationException("AiDoctrine is not a direct-control lease; use ReleaseLease or SetBaselineTier.");
            }

            ControlTargetKind kind = _kindByTarget[targetId];
            if (tier == ControlTier.TurretOverride && kind != ControlTargetKind.Turret)
            {
                throw new InvalidOperationException("TurretOverride leases may only target turrets.");
            }

            uint formationId = _formationByTarget[targetId];

            // Re-acquiring an active lease replaces it by design; document intent explicitly.
            // Sibling targets are never touched (Anti-X4 guarantee).
            var lease = new DirectControlLease(targetId, kind, formationId, tier, issuedTick, timeoutTicks, wconOverride);
            _activeLeaseByTarget[targetId] = lease;
            return lease;
        }

        public bool ReleaseLease(uint targetId)
        {
            EnsureRegistered(targetId);
            return _activeLeaseByTarget.Remove(targetId);
        }

        public bool TryGetLease(uint targetId, long tick, out DirectControlLease lease)
        {
            EnsureRegistered(targetId);
            if (_activeLeaseByTarget.TryGetValue(targetId, out DirectControlLease existing))
            {
                // A lease issued in the future is not active yet. IsExpired() treats a negative
                // elapsed time as unexpired, so guard the lower bound explicitly and keep the
                // lease stored so it can activate when the clock reaches IssuedTick.
                if (tick < existing.IssuedTick)
                {
                    lease = null;
                    return false;
                }

                if (!existing.IsExpired(tick))
                {
                    lease = existing;
                    return true;
                }

                _activeLeaseByTarget.Remove(targetId);
            }

            lease = null;
            return false;
        }

        public ControlTier GetEffectiveTier(uint targetId, long tick)
        {
            EnsureRegistered(targetId);
            if (TryGetLease(targetId, tick, out DirectControlLease lease))
            {
                return lease.Tier;
            }

            return _baselineTierByTarget[targetId];
        }

        public WeaponsControlOrder ResolveWcon(uint targetId, long tick, WeaponsControlOrder doctrineWcon)
        {
            if (!Enum.IsDefined(typeof(WeaponsControlOrder), doctrineWcon))
            {
                throw new ArgumentOutOfRangeException(nameof(doctrineWcon), "Doctrine WCON is not defined.");
            }

            if (TryGetLease(targetId, tick, out DirectControlLease lease) && lease.WconOverride.HasValue)
            {
                return lease.WconOverride.Value;
            }

            return doctrineWcon;
        }

        public bool IsDirectControlled(uint targetId, long tick)
        {
            ControlTier tier = GetEffectiveTier(targetId, tick);
            return tier == ControlTier.PlayerDirect || tier == ControlTier.TurretOverride;
        }

        /// <summary>
        /// Returns the effective tiers for all registered targets in a formation.
        /// Used by tests/callers to prove Anti-X4 isolation.
        /// </summary>
        public List<uint> GetFormationTargets(uint formationId)
        {
            var result = new List<uint>();
            foreach (KeyValuePair<uint, uint> pair in _formationByTarget)
            {
                if (pair.Value == formationId)
                {
                    result.Add(pair.Key);
                }
            }

            result.Sort();
            return result;
        }

        public int CountDirectControlledInFormation(uint formationId, long tick)
        {
            int count = 0;
            foreach (KeyValuePair<uint, uint> pair in _formationByTarget)
            {
                if (pair.Value == formationId && IsDirectControlled(pair.Key, tick))
                {
                    count++;
                }
            }

            return count;
        }

        public void ExpireLeases(long tick)
        {
            if (_activeLeaseByTarget.Count == 0)
            {
                return;
            }

            var expired = new List<uint>();
            foreach (KeyValuePair<uint, DirectControlLease> pair in _activeLeaseByTarget)
            {
                if (pair.Value.IsExpired(tick))
                {
                    expired.Add(pair.Key);
                }
            }

            for (int i = 0; i < expired.Count; i++)
            {
                _activeLeaseByTarget.Remove(expired[i]);
            }
        }

        private void EnsureRegistered(uint targetId)
        {
            if (!_baselineTierByTarget.ContainsKey(targetId))
            {
                throw new KeyNotFoundException("Target is not registered: " + targetId.ToString());
            }
        }

        private static void ValidateTargetId(uint targetId)
        {
            if (targetId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(targetId), "TargetId must be non-zero.");
            }
        }

        private static void ValidateTier(ControlTier tier)
        {
            if (!Enum.IsDefined(typeof(ControlTier), tier))
            {
                throw new ArgumentOutOfRangeException(nameof(tier), "ControlTier is not defined.");
            }
        }

        private static void ValidateTierForKind(ControlTier tier, ControlTargetKind kind, string paramName)
        {
            if (tier == ControlTier.TurretOverride && kind != ControlTargetKind.Turret)
            {
                throw new ArgumentException(
                    "TurretOverride tier requires a turret target.", paramName);
            }
        }
    }
}
