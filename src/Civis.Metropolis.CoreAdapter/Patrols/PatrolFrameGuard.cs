using System;

namespace Civis.Metropolis.CoreAdapter.Patrols
{
    /// <summary>
    /// Guards frame-driven patrol steps. Paused frames and sub-millisecond frames
    /// clamp to zero upstream; LivingPatrolEngine.Step intentionally rejects
    /// non-positive deltas, so callers must gate them here instead of throwing
    /// from a per-frame LateUpdate path.
    /// </summary>
    public static class PatrolFrameGuard
    {
        /// <summary>
        /// Advances the patrol engine by deltaTimeMs when it is strictly positive.
        /// Returns true only when Step was actually invoked.
        /// </summary>
        public static bool TryStep(LivingPatrolEngine engine, int deltaTimeMs)
        {
            if (engine == null || deltaTimeMs <= 0)
            {
                return false;
            }

            engine.Step(deltaTimeMs);
            return true;
        }
    }
}
