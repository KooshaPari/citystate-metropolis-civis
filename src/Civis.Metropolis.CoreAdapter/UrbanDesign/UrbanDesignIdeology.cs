using System;

namespace Civis.Metropolis.CoreAdapter.UrbanDesign
{
    public enum UrbanDoctrineKind
    {
        PlannedAvenueMetropolis = 0,
        WaterfrontCrossroadsHub = 1,
        CompactCitadelRing = 2,
        FencedForwardCompound = 3
    }

    public enum UrbanZoneKind
    {
        CivicCore = 0,
        Commercial = 1,
        Residential = 2,
        Industrial = 3,
        Logistics = 4,
        MilitaryBase = 5,
        Waterfront = 6
    }

    public enum FacilityRole
    {
        CommandHq = 0,
        SupplyDepot = 1,
        Barracks = 2,
        MotorPool = 3,
        RadarStation = 4,
        SamBattery = 5,
        ArtilleryFirebase = 6,
        Airfield = 7,
        NavalPier = 8,
        FrontierFob = 9
    }

    public sealed class UrbanIdeologyProfile
    {
        public PolityPersonality Personality { get; set; }
        public UrbanDoctrineKind Doctrine { get; set; }
        public int StyleId { get; set; }

        // Road hierarchy widths in millimeters
        public int ArterialWidthMm { get; set; }      // 18000..24000
        public int CollectorWidthMm { get; set; }     // 12000
        public int LocalWidthMm { get; set; }         // 6000..12000
        public int BasePerimeterWidthMm { get; set; } // 6000

        // Spatial layout parameters (mm)
        public int CoreBlockSpanMm { get; set; }
        public int OuterBlockSpanMm { get; set; }
        public bool HasPerimeterRingRoad { get; set; }
        public bool PrefersWaterfrontAnchor { get; set; }
        public bool DefaultMilitaryFence { get; set; }
        public bool FenceAllCompounds { get; set; }

        // Height gradient parameters (stories)
        public int CoreMaxStories { get; set; }
        public int CoreMinStories { get; set; }
        public int RimMaxStories { get; set; }
        public int RimMinStories { get; set; }
        public int YardMaxStories { get; set; }

        public int ComputeStories(UrbanZoneKind zone, FacilityRole? facility, int distanceFromCoreBp, int parcelSalt)
        {
            if (facility.HasValue)
            {
                switch (facility.Value)
                {
                    case FacilityRole.SupplyDepot:
                    case FacilityRole.MotorPool:
                    case FacilityRole.Airfield:
                    case FacilityRole.NavalPier:
                        return 1;
                    case FacilityRole.RadarStation:
                    case FacilityRole.SamBattery:
                    case FacilityRole.ArtilleryFirebase:
                    case FacilityRole.FrontierFob:
                        return 1 + (Math.Abs(parcelSalt) % 2 == 0 ? 0 : 1);
                    case FacilityRole.Barracks:
                        return Math.Max(2, Math.Min(3, RimMaxStories));
                    case FacilityRole.CommandHq:
                        return Math.Max(CoreMinStories, CoreMaxStories - 1);
                }
            }

            // Wide low-slung warehouses/hangars in yards
            if (zone == UrbanZoneKind.Industrial || zone == UrbanZoneKind.Logistics || zone == UrbanZoneKind.Waterfront)
            {
                int span = Math.Max(1, YardMaxStories);
                return 1 + (Math.Abs(parcelSalt) % span);
            }

            int clampedDistBp = Math.Max(0, Math.Min(10000, distanceFromCoreBp));

            if (zone == UrbanZoneKind.CivicCore || zone == UrbanZoneKind.Commercial)
            {
                int high = CoreMaxStories;
                int low = Math.Max(RimMaxStories, CoreMinStories);
                int range = Math.Max(0, high - low);
                // Taller closer to core (distanceFromCoreBp == 0)
                int target = high - (range * clampedDistBp) / 10000;
                int jitter = range > 0 ? (Math.Abs(parcelSalt) % 2) : 0;
                return Math.Max(low, Math.Min(high, target - jitter));
            }

            // Residential / outer rim
            {
                int high = RimMaxStories;
                int low = RimMinStories;
                int range = Math.Max(0, high - low);
                int target = high - (range * clampedDistBp) / 10000;
                return Math.Max(low, Math.Min(high, target));
            }
        }
    }

    public static class UrbanDesignIdeology
    {
        public static int ComputeConsistentStyleId(uint polityId, PolityPersonality personality)
        {
            unchecked
            {
                uint h = 2166136261u;
                h = (h ^ polityId) * 16777619u;
                h = (h ^ (uint)personality) * 16777619u;
                return (int)(h % 10000u) + 1;
            }
        }

        public static UrbanIdeologyProfile Resolve(uint polityId, PolityPersonality personality)
        {
            int styleId = ComputeConsistentStyleId(polityId, personality);

            switch (personality)
            {
                case PolityPersonality.Expansionist:
                    return new UrbanIdeologyProfile
                    {
                        Personality = personality,
                        Doctrine = UrbanDoctrineKind.PlannedAvenueMetropolis,
                        StyleId = styleId,
                        ArterialWidthMm = 24000,
                        CollectorWidthMm = 12000,
                        LocalWidthMm = 10000,
                        BasePerimeterWidthMm = 6000,
                        CoreBlockSpanMm = 90000,
                        OuterBlockSpanMm = 80000,
                        HasPerimeterRingRoad = false,
                        PrefersWaterfrontAnchor = false,
                        DefaultMilitaryFence = true,
                        FenceAllCompounds = false,
                        CoreMaxStories = 12,
                        CoreMinStories = 6,
                        RimMaxStories = 4,
                        RimMinStories = 2,
                        YardMaxStories = 2
                    };

                case PolityPersonality.Mercantile:
                    return new UrbanIdeologyProfile
                    {
                        Personality = personality,
                        Doctrine = UrbanDoctrineKind.WaterfrontCrossroadsHub,
                        StyleId = styleId,
                        ArterialWidthMm = 20000,
                        CollectorWidthMm = 12000,
                        LocalWidthMm = 9000,
                        BasePerimeterWidthMm = 6000,
                        CoreBlockSpanMm = 80000,
                        OuterBlockSpanMm = 76000,
                        HasPerimeterRingRoad = false,
                        PrefersWaterfrontAnchor = true,
                        DefaultMilitaryFence = true,
                        FenceAllCompounds = false,
                        CoreMaxStories = 10,
                        CoreMinStories = 5,
                        RimMaxStories = 4,
                        RimMinStories = 2,
                        YardMaxStories = 2
                    };

                case PolityPersonality.Fortifier:
                    return new UrbanIdeologyProfile
                    {
                        Personality = personality,
                        Doctrine = UrbanDoctrineKind.CompactCitadelRing,
                        StyleId = styleId,
                        ArterialWidthMm = 18000,
                        CollectorWidthMm = 12000,
                        LocalWidthMm = 8000,
                        BasePerimeterWidthMm = 6000,
                        CoreBlockSpanMm = 72000,
                        OuterBlockSpanMm = 68000,
                        HasPerimeterRingRoad = true,
                        PrefersWaterfrontAnchor = false,
                        DefaultMilitaryFence = true,
                        FenceAllCompounds = false,
                        CoreMaxStories = 8,
                        CoreMinStories = 5,
                        RimMaxStories = 3,
                        RimMinStories = 2,
                        YardMaxStories = 2
                    };

                case PolityPersonality.Raider:
                default:
                    return new UrbanIdeologyProfile
                    {
                        Personality = PolityPersonality.Raider,
                        Doctrine = UrbanDoctrineKind.FencedForwardCompound,
                        StyleId = styleId,
                        ArterialWidthMm = 18000,
                        CollectorWidthMm = 12000,
                        LocalWidthMm = 6000,
                        BasePerimeterWidthMm = 6000,
                        CoreBlockSpanMm = 68000,
                        OuterBlockSpanMm = 64000,
                        HasPerimeterRingRoad = true,
                        PrefersWaterfrontAnchor = false,
                        DefaultMilitaryFence = true,
                        FenceAllCompounds = true,
                        CoreMaxStories = 6,
                        CoreMinStories = 4,
                        RimMaxStories = 2,
                        RimMinStories = 1,
                        YardMaxStories = 1
                    };
            }
        }
    }
}
