using System;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// WorldBox-style sandbox controls for Civis Metropolis.
    /// Uses integer math exclusively (AggressionLevel in [0, 100], mapped to basis points).
    /// </summary>
    public sealed class GodSandboxSettings
    {
        public const int MinAggressionLevel = 0;
        public const int MaxAggressionLevel = 100;
        public const int DefaultAggressionLevel = 25;

        private int _aggressionLevel = DefaultAggressionLevel;

        public bool AiAutonomyEnabled { get; set; } = true;

        public int AggressionLevel
        {
            get { return _aggressionLevel; }
            set { _aggressionLevel = ContractMath.Clamp(value, MinAggressionLevel, MaxAggressionLevel); }
        }

        public int AggressionBp => _aggressionLevel * 100;

        public bool GodInfiniteSupply { get; set; }

        public bool OverlayVisible { get; set; } = true;

        public TerritoryEnforcementMode TerritoryEnforcement { get; set; } = TerritoryEnforcementMode.StrictBlock;

        public CivisMapMode MapMode { get; set; } = CivisMapMode.Political;

        public GodSandboxSettings Clone()
        {
            return new GodSandboxSettings
            {
                AiAutonomyEnabled = AiAutonomyEnabled,
                AggressionLevel = AggressionLevel,
                GodInfiniteSupply = GodInfiniteSupply,
                OverlayVisible = OverlayVisible,
                TerritoryEnforcement = TerritoryEnforcement,
                MapMode = MapMode
            };
        }

        public bool ValueEquals(GodSandboxSettings other)
        {
            if (other == null)
            {
                return false;
            }

            return AiAutonomyEnabled == other.AiAutonomyEnabled
                && AggressionLevel == other.AggressionLevel
                && GodInfiniteSupply == other.GodInfiniteSupply
                && OverlayVisible == other.OverlayVisible
                && TerritoryEnforcement == other.TerritoryEnforcement
                && MapMode == other.MapMode;
        }
    }
}
