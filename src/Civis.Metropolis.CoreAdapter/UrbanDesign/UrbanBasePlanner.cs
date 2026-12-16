using System;
using System.Collections.Generic;

namespace Civis.Metropolis.CoreAdapter.UrbanDesign
{
    public enum RoadClass
    {
        Arterial = 0,
        Collector = 1,
        Local = 2,
        BasePerimeter = 3
    }

    public sealed class RoadJunction
    {
        public int JunctionId { get; set; }
        public int XMm { get; set; }
        public int ZMm { get; set; }
        public int ElevationMm { get; set; }
    }

    public sealed class RoadSegment
    {
        public int SegmentId { get; set; }
        public int FromJunctionId { get; set; }
        public int ToJunctionId { get; set; }
        public RoadClass Class { get; set; }
        public int WidthMm { get; set; }
        public int MaxGradeBp { get; set; }
        public int Phase { get; set; }
    }

    public sealed class PlannedParcelLot
    {
        public int ParcelId { get; set; }
        public uint PolityId { get; set; }
        public UrbanZoneKind ZoneKind { get; set; }
        public FacilityRole? FacilityRole { get; set; }
        public int CenterXMm { get; set; }
        public int CenterZMm { get; set; }
        public int WidthMm { get; set; }
        public int DepthMm { get; set; }
        public int YawMilliDeg { get; set; }
        public int Stories { get; set; }
        public int StyleSeed { get; set; }
        public bool NeedsPerimeterFence { get; set; }
        public int FrontingSegmentId { get; set; }
        public int Phase { get; set; }
    }

    public readonly struct Obb2D
    {
        private const long TrigScale = 10000L;

        public int CenterXMm { get; }
        public int CenterZMm { get; }
        public int WidthMm { get; }
        public int DepthMm { get; }
        public int YawMilliDeg { get; }

        public Obb2D(int centerXMm, int centerZMm, int widthMm, int depthMm, int yawMilliDeg)
        {
            CenterXMm = centerXMm;
            CenterZMm = centerZMm;
            WidthMm = widthMm;
            DepthMm = depthMm;
            YawMilliDeg = TerrainSiteAnalyzer.NormalizeYawMilliDeg(yawMilliDeg);
        }

        public static void GetAxesScaled(int yawMilliDeg, out long ux, out long uz, out long vx, out long vz)
        {
            double rad = TerrainSiteAnalyzer.NormalizeYawMilliDeg(yawMilliDeg) * (Math.PI / 180000.0);
            ux = (long)Math.Round(Math.Cos(rad) * TrigScale);
            uz = (long)Math.Round(Math.Sin(rad) * TrigScale);
            vx = -uz;
            vz = ux;
        }

        public void GetCornersMm(out int[] xs, out int[] zs)
        {
            GetAxesScaled(YawMilliDeg, out long ux, out long uz, out long vx, out long vz);
            long hw = WidthMm / 2L;
            long hd = DepthMm / 2L;

            xs = new int[4];
            zs = new int[4];

            long[] sx = { -1, 1, 1, -1 };
            long[] sz = { -1, -1, 1, 1 };

            for (int i = 0; i < 4; i++)
            {
                long dx = (sx[i] * hw * ux + sz[i] * hd * vx) / TrigScale;
                long dz = (sx[i] * hw * uz + sz[i] * hd * vz) / TrigScale;
                xs[i] = (int)(CenterXMm + dx);
                zs[i] = (int)(CenterZMm + dz);
            }
        }

        public static bool Overlaps(Obb2D a, Obb2D b, int clearanceMm = 0)
        {
            GetAxesScaled(a.YawMilliDeg, out long aux, out long auz, out long avx, out long avz);
            GetAxesScaled(b.YawMilliDeg, out long bux, out long buz, out long bvx, out long bvz);

            long ahw = (a.WidthMm + clearanceMm) / 2L;
            long ahd = (a.DepthMm + clearanceMm) / 2L;
            long bhw = b.WidthMm / 2L;
            long bhd = b.DepthMm / 2L;

            long dx = (long)b.CenterXMm - a.CenterXMm;
            long dz = (long)b.CenterZMm - a.CenterZMm;

            if (IsSeparatedOnAxis(dx, dz, aux, auz, aux, auz, avx, avz, ahw, ahd, bux, buz, bvx, bvz, bhw, bhd)) return false;
            if (IsSeparatedOnAxis(dx, dz, avx, avz, aux, auz, avx, avz, ahw, ahd, bux, buz, bvx, bvz, bhw, bhd)) return false;
            if (IsSeparatedOnAxis(dx, dz, bux, buz, aux, auz, avx, avz, ahw, ahd, bux, buz, bvx, bvz, bhw, bhd)) return false;
            if (IsSeparatedOnAxis(dx, dz, bvx, bvz, aux, auz, avx, avz, ahw, ahd, bux, buz, bvx, bvz, bhw, bhd)) return false;

            return true;
        }

        private static bool IsSeparatedOnAxis(
            long dx, long dz,
            long ax, long az,
            long aux, long auz, long avx, long avz, long ahw, long ahd,
            long bux, long buz, long bvx, long bvz, long bhw, long bhd)
        {
            // All dot products are scaled by TrigScale^2 for exact integer comparison
            long distProj = Math.Abs(dx * ax + dz * az) * TrigScale;

            long projA = ahw * Math.Abs(aux * ax + auz * az) + ahd * Math.Abs(avx * ax + avz * az);
            long projB = bhw * Math.Abs(bux * ax + buz * az) + bhd * Math.Abs(bvx * ax + bvz * az);

            return distProj >= projA + projB;
        }
    }

    public sealed class PlanValidationResult
    {
        public bool IsValid => Violations.Count == 0;
        public List<string> Violations { get; } = new List<string>();
    }

    public sealed class UrbanBuildPlan
    {
        public uint PolityId { get; set; }
        public PolityPersonality Personality { get; set; }
        public UrbanIdeologyProfile Ideology { get; set; }
        public TerrainSiteAnalysis SiteAnalysis { get; set; }
        public int AnchorXMm { get; set; }
        public int AnchorZMm { get; set; }
        public int AxisYawMilliDeg { get; set; }
        public int CurrentPhase { get; set; }

        public List<RoadJunction> Junctions { get; } = new List<RoadJunction>();
        public List<RoadSegment> Segments { get; } = new List<RoadSegment>();
        public List<PlannedParcelLot> Parcels { get; } = new List<PlannedParcelLot>();

        public PlanValidationResult Validate(ITerrainSampleField field)
        {
            var result = new PlanValidationResult();
            if (field == null)
            {
                result.Violations.Add("Terrain field is null.");
                return result;
            }

            if (Junctions.Count == 0 || Segments.Count == 0)
            {
                result.Violations.Add("Road graph is empty.");
                return result;
            }

            var junctionMap = new Dictionary<int, RoadJunction>();
            var adjacency = new Dictionary<int, List<int>>();
            foreach (var j in Junctions)
            {
                junctionMap[j.JunctionId] = j;
                adjacency[j.JunctionId] = new List<int>();
            }

            var roadObbs = new List<Obb2D>();

            foreach (var seg in Segments)
            {
                if (!junctionMap.TryGetValue(seg.FromJunctionId, out var a) ||
                    !junctionMap.TryGetValue(seg.ToJunctionId, out var b))
                {
                    result.Violations.Add($"Segment {seg.SegmentId} references missing junction.");
                    continue;
                }

                adjacency[seg.FromJunctionId].Add(seg.ToJunctionId);
                adjacency[seg.ToJunctionId].Add(seg.FromJunctionId);

                if (!IsValidRoadWidth(seg.Class, seg.WidthMm))
                {
                    result.Violations.Add($"Segment {seg.SegmentId} ({seg.Class}) has invalid width {seg.WidthMm}mm.");
                }

                if (!ValidateSegmentTerrain(field, a, b, out int maxGradeBp))
                {
                    result.Violations.Add($"Segment {seg.SegmentId} fails terrain validation (grade {maxGradeBp} bp or water).");
                }

                roadObbs.Add(CreateRoadObb(a, b, seg.WidthMm));
            }

            // 1. Connectivity check (BFS)
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            int startId = Junctions[0].JunctionId;
            visited.Add(startId);
            queue.Enqueue(startId);
            while (queue.Count > 0)
            {
                int curr = queue.Dequeue();
                foreach (int next in adjacency[curr])
                {
                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            if (visited.Count != Junctions.Count)
            {
                result.Violations.Add($"Road graph is disconnected: visited {visited.Count}/{Junctions.Count} junctions.");
            }

            // 2. Zero stubs check (every junction degree >= 2)
            foreach (var kvp in adjacency)
            {
                if (kvp.Value.Count < 2)
                {
                    result.Violations.Add($"Junction {kvp.Key} is a stub (degree {kvp.Value.Count}).");
                }
            }

            // 3. Parcel OBBs: parcel-parcel, parcel-road, parcel-water
            var parcelObbs = new List<Obb2D>(Parcels.Count);
            for (int i = 0; i < Parcels.Count; i++)
            {
                var p = Parcels[i];
                var obb = new Obb2D(p.CenterXMm, p.CenterZMm, p.WidthMm, p.DepthMm, p.YawMilliDeg);
                parcelObbs.Add(obb);

                if (!ValidateParcelTerrain(field, obb))
                {
                    result.Violations.Add($"Parcel {p.ParcelId} overlaps water or unbuildable slope.");
                }

                for (int r = 0; r < roadObbs.Count; r++)
                {
                    if (Obb2D.Overlaps(obb, roadObbs[r]))
                    {
                        result.Violations.Add($"Parcel {p.ParcelId} overlaps road segment index {r}.");
                        break;
                    }
                }
            }

            for (int i = 0; i < parcelObbs.Count; i++)
            {
                for (int j = i + 1; j < parcelObbs.Count; j++)
                {
                    if (Obb2D.Overlaps(parcelObbs[i], parcelObbs[j]))
                    {
                        result.Violations.Add($"Parcel {Parcels[i].ParcelId} overlaps parcel {Parcels[j].ParcelId}.");
                    }
                }
            }

            return result;
        }

        internal static bool IsValidRoadWidth(RoadClass roadClass, int widthMm)
        {
            switch (roadClass)
            {
                case RoadClass.Arterial: return widthMm >= 18000 && widthMm <= 24000;
                case RoadClass.Collector: return widthMm == 12000;
                case RoadClass.Local: return widthMm >= 6000 && widthMm <= 12000;
                case RoadClass.BasePerimeter: return widthMm == 6000;
                default: return false;
            }
        }

        internal static Obb2D CreateRoadObb(RoadJunction a, RoadJunction b, int widthMm)
        {
            long dx = (long)b.XMm - a.XMm;
            long dz = (long)b.ZMm - a.ZMm;
            int lengthMm = (int)Math.Round(Math.Sqrt((double)dx * dx + (double)dz * dz));
            int midX = (int)(((long)a.XMm + b.XMm) / 2L);
            int midZ = (int)(((long)a.ZMm + b.ZMm) / 2L);
            int yawMilliDeg = TerrainSiteAnalyzer.NormalizeYawMilliDeg((int)Math.Round(Math.Atan2(dz, dx) * (180000.0 / Math.PI)));
            return new Obb2D(midX, midZ, Math.Max(1000, lengthMm), widthMm, yawMilliDeg);
        }

        internal static bool ValidateSegmentTerrain(ITerrainSampleField field, RoadJunction a, RoadJunction b, out int maxGradeBp)
        {
            maxGradeBp = 0;
            const int samples = 6;
            for (int i = 0; i <= samples; i++)
            {
                int x = (int)(a.XMm + ((long)(b.XMm - a.XMm) * i) / samples);
                int z = (int)(a.ZMm + ((long)(b.ZMm - a.ZMm) * i) / samples);
                var eval = TerrainSiteAnalyzer.EvaluatePoint(field, x, z, 4000);
                if (eval.GradeBp > maxGradeBp) maxGradeBp = eval.GradeBp;
                if (!eval.IsBuildable) return false;
            }
            return true;
        }

        internal static bool ValidateParcelTerrain(ITerrainSampleField field, Obb2D obb)
        {
            var centerEval = TerrainSiteAnalyzer.EvaluatePoint(field, obb.CenterXMm, obb.CenterZMm, 4000);
            if (!centerEval.IsBuildable) return false;

            obb.GetCornersMm(out int[] xs, out int[] zs);
            for (int i = 0; i < 4; i++)
            {
                var cornerEval = TerrainSiteAnalyzer.EvaluatePoint(field, xs[i], zs[i], 4000);
                if (!cornerEval.IsBuildable) return false;
            }
            return true;
        }
    }

    public sealed class UrbanBasePlanner
    {
        private const int ParcelRoadSetbackMm = 3000;
        private const int ParcelClearanceMm = 2000;

        private readonly TerrainSiteAnalyzer _analyzer = new TerrainSiteAnalyzer();

        public UrbanBuildPlan CreateInitialPlan(
            uint polityId,
            PolityPersonality personality,
            ITerrainSampleField field,
            int minXMm,
            int maxXMm,
            int minZMm,
            int maxZMm)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));

            var analysis = _analyzer.Analyze(field, minXMm, maxXMm, minZMm, maxZMm);
            var ideology = UrbanDesignIdeology.Resolve(polityId, personality);

            int anchorX = analysis.PrimaryBasin.IsValid ? analysis.PrimaryBasin.CenterXMm : (minXMm + maxXMm) / 2;
            int anchorZ = analysis.PrimaryBasin.IsValid ? analysis.PrimaryBasin.CenterZMm : (minZMm + maxZMm) / 2;

            // Mercantile nudges anchor slightly toward coastline when coastal site is valid
            if (ideology.PrefersWaterfrontAnchor && analysis.CoastalSite.IsValid && analysis.PrimaryBasin.IsValid)
            {
                anchorX = (analysis.PrimaryBasin.CenterXMm * 2 + analysis.CoastalSite.CenterXMm) / 3;
                anchorZ = (analysis.PrimaryBasin.CenterZMm * 2 + analysis.CoastalSite.CenterZMm) / 3;
            }

            var plan = new UrbanBuildPlan
            {
                PolityId = polityId,
                Personality = personality,
                Ideology = ideology,
                SiteAnalysis = analysis,
                AnchorXMm = anchorX,
                AnchorZMm = anchorZ,
                AxisYawMilliDeg = analysis.DominantStreetAxisMilliDeg,
                CurrentPhase = -1
            };

            return PlanNextDevelopmentPhase(plan, field, 0);
        }

        public UrbanBuildPlan PlanNextDevelopmentPhase(UrbanBuildPlan plan, ITerrainSampleField field, int targetPhase)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (targetPhase < 0 || targetPhase > 4) throw new ArgumentOutOfRangeException(nameof(targetPhase), "Phase must be 0..4.");

            for (int phase = plan.CurrentPhase + 1; phase <= targetPhase; phase++)
            {
                BuildPhase(plan, field, phase);
                plan.CurrentPhase = phase;
            }

            return plan;
        }

        private void BuildPhase(UrbanBuildPlan plan, ITerrainSampleField field, int phase)
        {
            var ideo = plan.Ideology;
            int halfCore = ideo.CoreBlockSpanMm / 2;
            int outer = ideo.OuterBlockSpanMm;

            switch (phase)
            {
                case 0:
                    // Core arterial rectangle (4 junctions, 4 arterial segments, zero stubs)
                    if (TryAddLoop(plan, field, RoadClass.Arterial, ideo.ArterialWidthMm, phase, new[]
                    {
                        (-halfCore, -halfCore),
                        (halfCore, -halfCore),
                        (halfCore, halfCore),
                        (-halfCore, halfCore)
                    }))
                    {
                        // Core civic/commercial on north (+Z) side, CommandHq & SupplyDepot on south (-Z) military side
                        TryPlaceParcelAlongSegment(plan, field, 0, 1, 22000, 18000, -1, 0, UrbanZoneKind.MilitaryBase, FacilityRole.CommandHq, phase, true);
                        TryPlaceParcelAlongSegment(plan, field, 0, 1, 24000, 18000, -1, 1, UrbanZoneKind.Logistics, FacilityRole.SupplyDepot, phase, true);
                        TryPlaceParcelAlongSegment(plan, field, 2, 3, 20000, 16000, -1, 0, UrbanZoneKind.CivicCore, null, phase, false);
                        TryPlaceParcelAlongSegment(plan, field, 2, 3, 18000, 16000, -1, 1, UrbanZoneKind.Commercial, null, phase, false);
                        TryPlaceParcelAlongSegment(plan, field, 1, 2, 18000, 16000, -1, 0, UrbanZoneKind.Commercial, null, phase, false);
                    }
                    break;

                case 1:
                    // Collector expansion loops attached to arterial corners
                    TryAddAttachedLoop(plan, field, RoadClass.Collector, ideo.CollectorWidthMm, phase,
                        (halfCore, -halfCore), (halfCore + outer, -halfCore), (halfCore + outer, halfCore), (halfCore, halfCore));
                    TryAddAttachedLoop(plan, field, RoadClass.Collector, ideo.CollectorWidthMm, phase,
                        (-halfCore, halfCore), (-halfCore, halfCore + outer), (halfCore, halfCore + outer), (halfCore, halfCore));

                    // Military Barracks & MotorPool on east/south collector; Residential on north collector (zoning separation)
                    PlacePhase1Parcels(plan, field, phase);
                    break;

                case 2:
                    // Local street loop on west/south side for Industrial/Logistics + Radar/Artillery
                    TryAddAttachedLoop(plan, field, RoadClass.Local, ideo.LocalWidthMm, phase,
                        (-halfCore, -halfCore), (-halfCore - outer, -halfCore), (-halfCore - outer, halfCore), (-halfCore, halfCore));

                    PlacePhase2Parcels(plan, field, phase);
                    break;

                case 3:
                    // BasePerimeter (6m) loop on south military sector
                    TryAddAttachedLoop(plan, field, RoadClass.BasePerimeter, ideo.BasePerimeterWidthMm, phase,
                        (-halfCore, -halfCore), (-halfCore, -halfCore - outer), (halfCore, -halfCore - outer), (halfCore, -halfCore));

                    PlacePhase3Parcels(plan, field, phase);
                    break;

                case 4:
                    // Airfield + outer rim residential/logistics infill
                    PlacePhase4Parcels(plan, field, phase);
                    break;
            }
        }

        private void PlacePhase1Parcels(UrbanBuildPlan plan, ITerrainSampleField field, int phase)
        {
            var collectorSegs = FindSegmentsByPhase(plan, phase);
            int salt = 0;
            foreach (var seg in collectorSegs)
            {
                var a = GetJunction(plan, seg.FromJunctionId);
                var b = GetJunction(plan, seg.ToJunctionId);
                LocalPoint(plan, (a.XMm + b.XMm) / 2, (a.ZMm + b.ZMm) / 2, out int lx, out int lz);

                if (lz > 0)
                {
                    // North sector: Residential
                    TryPlaceParcelOnSegment(plan, field, seg, 16000, 14000, 1, 0, UrbanZoneKind.Residential, null, phase, plan.Ideology.FenceAllCompounds);
                    TryPlaceParcelOnSegment(plan, field, seg, 16000, 14000, 1, 1, UrbanZoneKind.Residential, null, phase, plan.Ideology.FenceAllCompounds);
                }
                else
                {
                    // East/South sector: Barracks & MotorPool
                    FacilityRole? role = (salt % 2 == 0) ? FacilityRole.Barracks : FacilityRole.MotorPool;
                    int w = role == FacilityRole.MotorPool ? 24000 : 18000;
                    TryPlaceParcelOnSegment(plan, field, seg, w, 16000, 1, 0, UrbanZoneKind.MilitaryBase, role, phase, plan.Ideology.DefaultMilitaryFence);
                }
                salt++;
            }
        }

        private void PlacePhase2Parcels(UrbanBuildPlan plan, ITerrainSampleField field, int phase)
        {
            var localSegs = FindSegmentsByPhase(plan, phase);
            int idx = 0;
            foreach (var seg in localSegs)
            {
                if (idx == 0)
                {
                    // Wide low-slung industrial warehouse
                    TryPlaceParcelOnSegment(plan, field, seg, 26000, 16000, 1, 0, UrbanZoneKind.Industrial, null, phase, plan.Ideology.FenceAllCompounds);
                }
                else if (idx == 1)
                {
                    TryPlaceParcelOnSegment(plan, field, seg, 16000, 14000, 1, 0, UrbanZoneKind.MilitaryBase, FacilityRole.RadarStation, phase, true);
                    TryPlaceParcelOnSegment(plan, field, seg, 16000, 14000, 1, 1, UrbanZoneKind.MilitaryBase, FacilityRole.ArtilleryFirebase, phase, true);
                }
                else
                {
                    TryPlaceParcelOnSegment(plan, field, seg, 24000, 16000, 1, 0, UrbanZoneKind.Logistics, null, phase, plan.Ideology.FenceAllCompounds);
                }
                idx++;
            }
        }

        private void PlacePhase3Parcels(UrbanBuildPlan plan, ITerrainSampleField field, int phase)
        {
            var perimSegs = FindSegmentsByPhase(plan, phase);
            int idx = 0;
            foreach (var seg in perimSegs)
            {
                if (idx == 0)
                {
                    TryPlaceParcelOnSegment(plan, field, seg, 16000, 14000, 1, 0, UrbanZoneKind.MilitaryBase, FacilityRole.SamBattery, phase, true);
                }
                else if (idx == 1)
                {
                    TryPlaceParcelOnSegment(plan, field, seg, 18000, 14000, 1, 0, UrbanZoneKind.MilitaryBase, FacilityRole.FrontierFob, phase, true);
                }
                else if (plan.SiteAnalysis.CoastalSite.IsValid)
                {
                    TryPlaceParcelOnSegment(plan, field, seg, 20000, 14000, 1, 0, UrbanZoneKind.Waterfront, FacilityRole.NavalPier, phase, false);
                }
                idx++;
            }
        }

        private void PlacePhase4Parcels(UrbanBuildPlan plan, ITerrainSampleField field, int phase)
        {
            // Place Airfield hangar/pad on a valid outer segment
            bool airfieldPlaced = false;
            foreach (var seg in plan.Segments)
            {
                if (!airfieldPlaced && (seg.Class == RoadClass.BasePerimeter || seg.Class == RoadClass.Local))
                {
                    if (TryPlaceParcelOnSegment(plan, field, seg, 28000, 16000, -1, 0, UrbanZoneKind.MilitaryBase, FacilityRole.Airfield, phase, true))
                    {
                        airfieldPlaced = true;
                    }
                }
                else if (seg.Class == RoadClass.Collector)
                {
                    var a = GetJunction(plan, seg.FromJunctionId);
                    var b = GetJunction(plan, seg.ToJunctionId);
                    LocalPoint(plan, (a.XMm + b.XMm) / 2, (a.ZMm + b.ZMm) / 2, out _, out int lz);
                    if (lz > 0)
                    {
                        TryPlaceParcelOnSegment(plan, field, seg, 14000, 12000, -1, 0, UrbanZoneKind.Residential, null, phase, plan.Ideology.FenceAllCompounds);
                    }
                }
            }
        }

        private bool TryAddLoop(UrbanBuildPlan plan, ITerrainSampleField field, RoadClass roadClass, int widthMm, int phase, (int lx, int lz)[] localCorners)
        {
            var worldPts = new (int x, int z)[localCorners.Length];
            for (int i = 0; i < localCorners.Length; i++)
            {
                WorldPoint(plan, localCorners[i].lx, localCorners[i].lz, out int wx, out int wz);
                worldPts[i] = (wx, wz);
            }

            // Validate all segments before committing
            for (int i = 0; i < worldPts.Length; i++)
            {
                var p1 = worldPts[i];
                var p2 = worldPts[(i + 1) % worldPts.Length];
                var j1 = new RoadJunction { XMm = p1.x, ZMm = p1.z };
                var j2 = new RoadJunction { XMm = p2.x, ZMm = p2.z };
                if (!UrbanBuildPlan.ValidateSegmentTerrain(field, j1, j2, out _))
                {
                    return false;
                }
            }

            var jIds = new int[worldPts.Length];
            for (int i = 0; i < worldPts.Length; i++)
            {
                jIds[i] = GetOrAddJunction(plan, field, worldPts[i].x, worldPts[i].z);
            }

            for (int i = 0; i < jIds.Length; i++)
            {
                AddSegmentIfMissing(plan, field, jIds[i], jIds[(i + 1) % jIds.Length], roadClass, widthMm, phase);
            }

            return true;
        }

        private bool TryAddAttachedLoop(
            UrbanBuildPlan plan,
            ITerrainSampleField field,
            RoadClass roadClass,
            int widthMm,
            int phase,
            (int lx, int lz) p0,
            (int lx, int lz) p1,
            (int lx, int lz) p2,
            (int lx, int lz) p3)
        {
            return TryAddLoop(plan, field, roadClass, widthMm, phase, new[] { p0, p1, p2, p3 });
        }

        private int GetOrAddJunction(UrbanBuildPlan plan, ITerrainSampleField field, int xMm, int zMm)
        {
            foreach (var j in plan.Junctions)
            {
                if (Math.Abs(j.XMm - xMm) <= 500 && Math.Abs(j.ZMm - zMm) <= 500)
                {
                    return j.JunctionId;
                }
            }

            var eval = TerrainSiteAnalyzer.EvaluatePoint(field, xMm, zMm, 4000);
            int id = plan.Junctions.Count;
            plan.Junctions.Add(new RoadJunction
            {
                JunctionId = id,
                XMm = xMm,
                ZMm = zMm,
                ElevationMm = eval.ElevationMm
            });
            return id;
        }

        private void AddSegmentIfMissing(UrbanBuildPlan plan, ITerrainSampleField field, int fromId, int toId, RoadClass roadClass, int widthMm, int phase)
        {
            if (fromId == toId) return;
            foreach (var s in plan.Segments)
            {
                if ((s.FromJunctionId == fromId && s.ToJunctionId == toId) ||
                    (s.FromJunctionId == toId && s.ToJunctionId == fromId))
                {
                    return;
                }
            }

            var a = GetJunction(plan, fromId);
            var b = GetJunction(plan, toId);
            UrbanBuildPlan.ValidateSegmentTerrain(field, a, b, out int maxGradeBp);

            plan.Segments.Add(new RoadSegment
            {
                SegmentId = plan.Segments.Count,
                FromJunctionId = fromId,
                ToJunctionId = toId,
                Class = roadClass,
                WidthMm = widthMm,
                MaxGradeBp = maxGradeBp,
                Phase = phase
            });
        }

        private bool TryPlaceParcelAlongSegment(
            UrbanBuildPlan plan,
            ITerrainSampleField field,
            int fromJId,
            int toJId,
            int widthMm,
            int depthMm,
            int sideSign,
            int slotIndex,
            UrbanZoneKind zone,
            FacilityRole? facility,
            int phase,
            bool needsFence)
        {
            foreach (var seg in plan.Segments)
            {
                if ((seg.FromJunctionId == fromJId && seg.ToJunctionId == toJId) ||
                    (seg.FromJunctionId == toJId && seg.ToJunctionId == fromJId))
                {
                    return TryPlaceParcelOnSegment(plan, field, seg, widthMm, depthMm, sideSign, slotIndex, zone, facility, phase, needsFence);
                }
            }
            return false;
        }

        private bool TryPlaceParcelOnSegment(
            UrbanBuildPlan plan,
            ITerrainSampleField field,
            RoadSegment seg,
            int widthMm,
            int depthMm,
            int sideSign,
            int slotIndex,
            UrbanZoneKind zone,
            FacilityRole? facility,
            int phase,
            bool needsFence)
        {
            var a = GetJunction(plan, seg.FromJunctionId);
            var b = GetJunction(plan, seg.ToJunctionId);

            double dx = b.XMm - a.XMm;
            double dz = b.ZMm - a.ZMm;
            double len = Math.Sqrt(dx * dx + dz * dz);
            if (len < widthMm + 8000) return false;

            double tx = dx / len;
            double tz = dz / len;
            // Normal perpendicular to street
            double nx = -tz * sideSign;
            double nz = tx * sideSign;

            // Place along segment at 30% or 70% depending on slotIndex
            double frac = slotIndex == 0 ? 0.32 : 0.68;
            double baseX = a.XMm + dx * frac;
            double baseZ = a.ZMm + dz * frac;

            double offset = seg.WidthMm / 2.0 + ParcelRoadSetbackMm + depthMm / 2.0;
            int cx = (int)Math.Round(baseX + nx * offset);
            int cz = (int)Math.Round(baseZ + nz * offset);

            // Yaw perpendicular to street (facing street)
            int segYaw = TerrainSiteAnalyzer.NormalizeYawMilliDeg((int)Math.Round(Math.Atan2(dz, dx) * (180000.0 / Math.PI)));
            int parcelYaw = TerrainSiteAnalyzer.NormalizeYawMilliDeg(segYaw + (sideSign >= 0 ? 90000 : 270000));

            // OBB uses WidthMm along local X (frontage parallel to street -> wait: if yaw is perpendicular to street,
            // then local X is along normal (DepthMm) and local Z is along street (WidthMm), so pass DepthMm, WidthMm to OBB).
            var candidateObb = new Obb2D(cx, cz, depthMm, widthMm, parcelYaw);

            if (!UrbanBuildPlan.ValidateParcelTerrain(field, candidateObb))
            {
                return false;
            }

            // Check against all existing roads
            foreach (var r in plan.Segments)
            {
                var ra = GetJunction(plan, r.FromJunctionId);
                var rb = GetJunction(plan, r.ToJunctionId);
                var roadObb = UrbanBuildPlan.CreateRoadObb(ra, rb, r.WidthMm);
                if (Obb2D.Overlaps(candidateObb, roadObb, ParcelRoadSetbackMm / 2))
                {
                    return false;
                }
            }

            // Check against all existing parcels
            foreach (var existing in plan.Parcels)
            {
                var existingObb = new Obb2D(existing.CenterXMm, existing.CenterZMm, existing.WidthMm, existing.DepthMm, existing.YawMilliDeg);
                if (Obb2D.Overlaps(candidateObb, existingObb, ParcelClearanceMm))
                {
                    return false;
                }
            }

            long distMm = (long)Math.Round(Math.Sqrt(
                (double)(cx - plan.AnchorXMm) * (cx - plan.AnchorXMm) +
                (double)(cz - plan.AnchorZMm) * (cz - plan.AnchorZMm)));
            int maxRadiusMm = Math.Max(1, plan.Ideology.CoreBlockSpanMm + plan.Ideology.OuterBlockSpanMm);
            int distBp = (int)Math.Min(10000L, (distMm * 10000L) / maxRadiusMm);

            int parcelId = plan.Parcels.Count;
            int styleSeed = ComputeStyleSeed(plan.Ideology.StyleId, parcelId, phase);
            int stories = plan.Ideology.ComputeStories(zone, facility, distBp, styleSeed);

            plan.Parcels.Add(new PlannedParcelLot
            {
                ParcelId = parcelId,
                PolityId = plan.PolityId,
                ZoneKind = zone,
                FacilityRole = facility,
                CenterXMm = cx,
                CenterZMm = cz,
                WidthMm = depthMm,
                DepthMm = widthMm,
                YawMilliDeg = parcelYaw,
                Stories = stories,
                StyleSeed = styleSeed,
                NeedsPerimeterFence = needsFence || plan.Ideology.FenceAllCompounds,
                FrontingSegmentId = seg.SegmentId,
                Phase = phase
            });

            return true;
        }

        private static List<RoadSegment> FindSegmentsByPhase(UrbanBuildPlan plan, int phase)
        {
            var list = new List<RoadSegment>();
            foreach (var s in plan.Segments)
            {
                if (s.Phase == phase) list.Add(s);
            }
            return list;
        }

        private static RoadJunction GetJunction(UrbanBuildPlan plan, int id)
        {
            return plan.Junctions[id];
        }

        private static void WorldPoint(UrbanBuildPlan plan, int lx, int lz, out int wx, out int wz)
        {
            Obb2D.GetAxesScaled(plan.AxisYawMilliDeg, out long ux, out long uz, out long vx, out long vz);
            wx = plan.AnchorXMm + (int)(((long)lx * ux + (long)lz * vx) / 10000L);
            wz = plan.AnchorZMm + (int)(((long)lx * uz + (long)lz * vz) / 10000L);
        }

        private static void LocalPoint(UrbanBuildPlan plan, int wx, int wz, out int lx, out int lz)
        {
            Obb2D.GetAxesScaled(plan.AxisYawMilliDeg, out long ux, out long uz, out long vx, out long vz);
            long dx = (long)wx - plan.AnchorXMm;
            long dz = (long)wz - plan.AnchorZMm;
            lx = (int)((dx * ux + dz * uz) / 10000L);
            lz = (int)((dx * vx + dz * vz) / 10000L);
        }

        private static int ComputeStyleSeed(int styleId, int parcelId, int phase)
        {
            unchecked
            {
                int h = styleId * 397 ^ parcelId * 7919 ^ phase * 104729;
                return Math.Abs(h);
            }
        }
    }
}
