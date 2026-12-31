using System;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    [Flags]
    public enum DelegationMask
    {
        Manual = 0,
        MayorBot = 1 << 0,
        PresidentBot = 1 << 1,
        GeneralBot = 1 << 2
    }

    public enum AiDifficultyTier
    {
        Standard = 0,
        Tactical = 1,
        GrandCommander = 2
    }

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

        public DelegationMask Delegation { get; set; } = DelegationMask.Manual;

        public AiDifficultyTier DifficultyTier { get; set; } = AiDifficultyTier.Standard;

        /// <summary>
        /// Configurable AI expansion cadence in days (1..14, 0 = personality default).
        /// Pure integer knob persisted by settings.json; never gates on Unity state.
        /// </summary>
        public int AiExpansionCadenceDays
        {
            get { return _aiExpansionCadenceDays; }
            set { _aiExpansionCadenceDays = ContractMath.Clamp(value, 0, 14); }
        }

        private int _aiExpansionCadenceDays;

        public GodSandboxSettings Clone()
        {
            return new GodSandboxSettings
            {
                AiAutonomyEnabled = AiAutonomyEnabled,
                AggressionLevel = AggressionLevel,
                GodInfiniteSupply = GodInfiniteSupply,
                OverlayVisible = OverlayVisible,
                TerritoryEnforcement = TerritoryEnforcement,
                MapMode = MapMode,
                Delegation = Delegation,
                DifficultyTier = DifficultyTier,
                AiExpansionCadenceDays = AiExpansionCadenceDays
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
                && MapMode == other.MapMode
                && Delegation == other.Delegation
                && DifficultyTier == other.DifficultyTier
                && AiExpansionCadenceDays == other.AiExpansionCadenceDays;
        }
    }
}
