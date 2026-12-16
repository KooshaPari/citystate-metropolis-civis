using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Host-neutral persisted record of a functional M2+M3 facility instance.
    /// Zero Unity references; integer/string fields only.
    /// </summary>
    public sealed class TandemFacilityRecord
    {
        public uint SiteId { get; set; }
        public uint PolityId { get; set; }
        public string StructureId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int TileX { get; set; }
        public int TileY { get; set; }
        public bool IsCoastal { get; set; }
        public int ConstructionDaysRemaining { get; set; }
        public uint PrimarySupplyDepotSiteId { get; set; }
    }

    /// <summary>
    /// Host-neutral M2+M3 tandem persistence snapshot stored inside CivisMetropolisSaveEnvelope
    /// as an optional keyed block ("tandem_state") for full M0/M1/M1.5 backward compatibility.
    /// </summary>
    public sealed class TandemPersistenceState
    {
        public List<TandemFacilityRecord> Facilities { get; set; } = new List<TandemFacilityRecord>();
        public Dictionary<uint, int> PolityTechTiers { get; set; } = new Dictionary<uint, int>();
        public Dictionary<uint, int> PolityWcon { get; set; } = new Dictionary<uint, int>();

        public TandemPersistenceState Clone()
        {
            var copy = new TandemPersistenceState();
            if (Facilities != null)
            {
                for (int i = 0; i < Facilities.Count; i++)
                {
                    TandemFacilityRecord f = Facilities[i];
                    if (f == null) continue;
                    copy.Facilities.Add(new TandemFacilityRecord
                    {
                        SiteId = f.SiteId,
                        PolityId = f.PolityId,
                        StructureId = f.StructureId ?? string.Empty,
                        DisplayName = f.DisplayName ?? string.Empty,
                        TileX = f.TileX,
                        TileY = f.TileY,
                        IsCoastal = f.IsCoastal,
                        ConstructionDaysRemaining = f.ConstructionDaysRemaining,
                        PrimarySupplyDepotSiteId = f.PrimarySupplyDepotSiteId
                    });
                }
            }

            if (PolityTechTiers != null)
            {
                foreach (KeyValuePair<uint, int> kv in PolityTechTiers)
                {
                    copy.PolityTechTiers[kv.Key] = kv.Value;
                }
            }

            if (PolityWcon != null)
            {
                foreach (KeyValuePair<uint, int> kv in PolityWcon)
                {
                    copy.PolityWcon[kv.Key] = kv.Value;
                }
            }

            return copy;
        }
    }
}
