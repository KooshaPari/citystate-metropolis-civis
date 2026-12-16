using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.UrbanDesign;

namespace Civis.Metropolis.UrbanDesignTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("ZeroUnityReflection", TestZeroUnityReflection);
            Run("TerrainAnalyzer_Flat", TestTerrainAnalyzerFlat);
            Run("TerrainAnalyzer_CoastalSlope", TestTerrainAnalyzerCoastalSlope);
            Run("TerrainAnalyzer_MountainRidge", TestTerrainAnalyzerMountainRidge);
            Run("RoadGraph_ConnectedHierarchyZeroStubs", TestRoadGraphConnectedHierarchyZeroStubs);
            Run("Parcels_ZeroOverlapsAllPhases", TestParcelsZeroOverlapsAllPhases);
            Run("ZoningSeparation", TestZoningSeparation);
            Run("HeightGradient", TestHeightGradient);
            Run("FourIdeologies_DistinctValidDeterministic", TestFourIdeologiesDistinctValidDeterministic);
            Run("DefectInjection_CatchesAllViolations", TestDefectInjection);

            Console.WriteLine($"UrbanDesignTests Summary: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void TestZeroUnityReflection()
        {
            Assembly asm = typeof(UrbanBasePlanner).Assembly;
            foreach (AssemblyName refAsm in asm.GetReferencedAssemblies())
            {
                Assert(!refAsm.Name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    $"Unexpected Unity assembly reference: {refAsm.Name}");
            }

            var urbanTypes = asm.GetTypes()
                .Where(t => t.Namespace != null && t.Namespace.StartsWith("Civis.Metropolis.CoreAdapter.UrbanDesign", StringComparison.Ordinal))
                .ToList();

            Assert(urbanTypes.Count >= 6, $"Expected >= 6 UrbanDesign types, found {urbanTypes.Count}.");
            foreach (var t in urbanTypes)
            {
                foreach (var prop in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    Assert(prop.PropertyType.Namespace == null || !prop.PropertyType.Namespace.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                        $"Type {t.Name} property {prop.Name} references Unity type {prop.PropertyType.FullName}");
                }
            }
        }

        private static void TestTerrainAnalyzerFlat()
        {
            var analyzer = new TerrainSiteAnalyzer();
            var field = TerrainTestFields.Flat(12.0);
            var analysis = analyzer.Analyze(field, -200000, 200000, -200000, 200000, 20000);

            Assert(analysis.PrimaryBasin.IsValid, "Flat terrain must have a valid primary basin.");
            Assert(analysis.PrimaryBasin.ScoreBp >= 8500, $"Expected high basin score on flat terrain, got {analysis.PrimaryBasin.ScoreBp}.");
            Assert(analysis.FlatPlateauSite.IsValid, "Flat terrain must have a valid flat plateau for airfield.");
            Assert(analysis.FlatPlateauSite.MaxGradeBp <= TerrainSiteAnalyzer.MaxAirfieldGradeBp, "Plateau must be <= 500 bp slope.");
            Assert(!analysis.CoastalSite.IsValid, "Flat dry terrain must not report a coastal site.");
            Assert(analysis.RejectedWaterCellCount == 0, "Flat dry terrain should reject 0 water cells.");
            Assert(analysis.RejectedSteepCellCount == 0, "Flat terrain should reject 0 steep cells.");
        }

        private static void TestTerrainAnalyzerCoastalSlope()
        {
            var analyzer = new TerrainSiteAnalyzer();
            var field = TerrainTestFields.CoastalSlope(-120.0, 0.03);
            var analysis = analyzer.Analyze(field, -220000, 220000, -200000, 200000, 20000);

            Assert(analysis.RejectedWaterCellCount > 0, "CoastalSlope must reject water cells.");
            Assert(analysis.PrimaryBasin.IsValid, "CoastalSlope must find a valid dry buildable basin.");
            Assert(analysis.PrimaryBasin.WaterDepthMm == 0, "Primary basin must not be in water.");
            Assert(analysis.CoastalSite.IsValid, "CoastalSlope must find a valid coastal site for naval pier.");
            Assert(analysis.FlatPlateauSite.IsValid, "CoastalSlope bench (3% slope) must yield a valid airfield plateau (<5%).");
            // Coastline runs along Z (constant X = -120), so contour tangent should be ~90 deg (90000 milli-deg)
            Assert(Math.Abs(analysis.DominantStreetAxisMilliDeg - 90000) <= 5000,
                $"Expected dominant axis aligned to coastline (~90000 mdeg), got {analysis.DominantStreetAxisMilliDeg}.");
        }

        private static void TestTerrainAnalyzerMountainRidge()
        {
            var analyzer = new TerrainSiteAnalyzer();
            var field = TerrainTestFields.MountainRidge();
            var analysis = analyzer.Analyze(field, -220000, 220000, -220000, 220000, 20000);

            Assert(analysis.RejectedSteepCellCount > 0, "MountainRidge must reject steep cliff cells (> 1400 bp).");
            Assert(analysis.PrimaryBasin.IsValid, "MountainRidge must find a buildable valley basin.");
            Assert(analysis.PrimaryBasin.MaxGradeBp <= TerrainSiteAnalyzer.MaxBuildableGradeBp, "Primary basin must stay <= 1400 bp.");
            Assert(analysis.HighGroundSite.IsValid, "MountainRidge must find a high-ground site.");
            Assert(analysis.HighGroundSite.ElevationMm > analysis.PrimaryBasin.ElevationMm,
                $"HighGround ({analysis.HighGroundSite.ElevationMm}mm) should be higher than PrimaryBasin ({analysis.PrimaryBasin.ElevationMm}mm).");
            Assert(analysis.ChokepointFrontierSite.IsValid, "MountainRidge must find a chokepoint frontier site.");
        }

        private static void TestRoadGraphConnectedHierarchyZeroStubs()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.Flat(10.0);
            var plan = planner.CreateInitialPlan(1u, PolityPersonality.Expansionist, field, -250000, 250000, -250000, 250000);
            planner.PlanNextDevelopmentPhase(plan, field, 4);

            var validation = plan.Validate(field);
            Assert(validation.IsValid, "Plan validation failed: " + string.Join("; ", validation.Violations));

            Assert(plan.Segments.Any(s => s.Class == RoadClass.Arterial && s.WidthMm >= 18000 && s.WidthMm <= 24000), "Missing Arterial 18-24m.");
            Assert(plan.Segments.Any(s => s.Class == RoadClass.Collector && s.WidthMm == 12000), "Missing Collector 12m.");
            Assert(plan.Segments.Any(s => s.Class == RoadClass.Local && s.WidthMm >= 6000 && s.WidthMm <= 12000), "Missing Local 6-12m.");
            Assert(plan.Segments.Any(s => s.Class == RoadClass.BasePerimeter && s.WidthMm == 6000), "Missing BasePerimeter 6m.");
        }

        private static void TestParcelsZeroOverlapsAllPhases()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.CoastalSlope(-180.0, 0.025);
            var plan = planner.CreateInitialPlan(7u, PolityPersonality.Mercantile, field, -260000, 260000, -260000, 260000);

            for (int phase = 0; phase <= 4; phase++)
            {
                planner.PlanNextDevelopmentPhase(plan, field, phase);
                var validation = plan.Validate(field);
                Assert(validation.IsValid, $"Phase {phase} validation failed: " + string.Join("; ", validation.Violations));
            }

            Assert(plan.Parcels.Count >= 10, $"Expected >= 10 parcels by phase 4, got {plan.Parcels.Count}.");
            Assert(plan.Parcels.Any(p => p.FacilityRole == FacilityRole.CommandHq), "Missing CommandHq.");
            Assert(plan.Parcels.Any(p => p.FacilityRole == FacilityRole.SupplyDepot), "Missing SupplyDepot.");
        }

        private static void TestZoningSeparation()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.Flat(10.0);
            var plan = planner.CreateInitialPlan(2u, PolityPersonality.Expansionist, field, -250000, 250000, -250000, 250000);
            planner.PlanNextDevelopmentPhase(plan, field, 4);

            var residential = plan.Parcels.Where(p => p.ZoneKind == UrbanZoneKind.Residential).ToList();
            var industrialOrMil = plan.Parcels.Where(p => p.ZoneKind == UrbanZoneKind.Industrial || p.ZoneKind == UrbanZoneKind.MilitaryBase).ToList();

            Assert(residential.Count > 0, "Expected Residential parcels.");
            Assert(industrialOrMil.Count > 0, "Expected Industrial/MilitaryBase parcels.");

            foreach (var r in residential)
            {
                foreach (var m in industrialOrMil)
                {
                    double distMm = Math.Sqrt(
                        Math.Pow(r.CenterXMm - m.CenterXMm, 2) +
                        Math.Pow(r.CenterZMm - m.CenterZMm, 2));
                    Assert(distMm >= 30000.0, $"Residential parcel {r.ParcelId} too close ({distMm:F0}mm) to {m.ZoneKind} parcel {m.ParcelId}.");
                }
            }
        }

        private static void TestHeightGradient()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.Flat(10.0);
            var plan = planner.CreateInitialPlan(3u, PolityPersonality.Expansionist, field, -250000, 250000, -250000, 250000);
            planner.PlanNextDevelopmentPhase(plan, field, 4);

            var core = plan.Parcels.Where(p => p.ZoneKind == UrbanZoneKind.CivicCore || p.ZoneKind == UrbanZoneKind.Commercial).ToList();
            var rim = plan.Parcels.Where(p => p.ZoneKind == UrbanZoneKind.Residential).ToList();
            var yards = plan.Parcels.Where(p => p.ZoneKind == UrbanZoneKind.Industrial || p.ZoneKind == UrbanZoneKind.Logistics).ToList();

            Assert(core.Count > 0 && rim.Count > 0 && yards.Count > 0, "Need core, rim, and yard parcels for height gradient test.");

            double avgCore = core.Average(p => p.Stories);
            double avgRim = rim.Average(p => p.Stories);
            int maxYard = yards.Max(p => p.Stories);

            Assert(avgCore > avgRim, $"Expected core avg stories ({avgCore:F2}) > rim avg stories ({avgRim:F2}).");
            Assert(maxYard <= 2, $"Expected low-slung yard warehouses <= 2 stories, got {maxYard}.");
        }

        private static void TestFourIdeologiesDistinctValidDeterministic()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.Flat(10.0);
            var personalities = new[]
            {
                PolityPersonality.Expansionist,
                PolityPersonality.Mercantile,
                PolityPersonality.Fortifier,
                PolityPersonality.Raider
            };

            var signatures = new HashSet<string>();

            foreach (var p in personalities)
            {
                var planA = planner.CreateInitialPlan(42u, p, field, -260000, 260000, -260000, 260000);
                planner.PlanNextDevelopmentPhase(planA, field, 4);

                var planB = planner.CreateInitialPlan(42u, p, field, -260000, 260000, -260000, 260000);
                planner.PlanNextDevelopmentPhase(planB, field, 4);

                var val = planA.Validate(field);
                Assert(val.IsValid, $"Ideology {p} plan invalid: " + string.Join("; ", val.Violations));

                // Determinism check
                Assert(planA.Parcels.Count == planB.Parcels.Count, $"Determinism parcel count mismatch for {p}.");
                for (int i = 0; i < planA.Parcels.Count; i++)
                {
                    Assert(planA.Parcels[i].CenterXMm == planB.Parcels[i].CenterXMm &&
                           planA.Parcels[i].CenterZMm == planB.Parcels[i].CenterZMm &&
                           planA.Parcels[i].Stories == planB.Parcels[i].Stories &&
                           planA.Parcels[i].StyleSeed == planB.Parcels[i].StyleSeed,
                        $"Determinism mismatch at parcel {i} for {p}.");
                }

                int fencedCount = planA.Parcels.Count(x => x.NeedsPerimeterFence);
                int maxStories = planA.Parcels.Max(x => x.Stories);
                string sig = $"{planA.Ideology.Doctrine}|{planA.Ideology.ArterialWidthMm}|{planA.Ideology.CoreBlockSpanMm}|{fencedCount}|{maxStories}";
                Assert(signatures.Add(sig), $"Ideology {p} did not produce a distinct plan signature: {sig}");
            }
        }

        private static void TestDefectInjection()
        {
            var planner = new UrbanBasePlanner();
            var field = TerrainTestFields.CoastalSlope(-180.0, 0.025);

            // 1. Overlapping parcels
            {
                var plan = planner.CreateInitialPlan(9u, PolityPersonality.Fortifier, field, -260000, 260000, -260000, 260000);
                var p0 = plan.Parcels[0];
                plan.Parcels.Add(new PlannedParcelLot
                {
                    ParcelId = 999,
                    PolityId = 9u,
                    ZoneKind = UrbanZoneKind.Commercial,
                    CenterXMm = p0.CenterXMm + 1000,
                    CenterZMm = p0.CenterZMm,
                    WidthMm = p0.WidthMm,
                    DepthMm = p0.DepthMm,
                    YawMilliDeg = p0.YawMilliDeg,
                    Stories = 2
                });
                var val = plan.Validate(field);
                Assert(!val.IsValid && val.Violations.Any(v => v.Contains("overlaps parcel")), "Failed to catch injected parcel-parcel overlap.");
            }

            // 2. Parcel overlapping road
            {
                var plan = planner.CreateInitialPlan(9u, PolityPersonality.Fortifier, field, -260000, 260000, -260000, 260000);
                var seg = plan.Segments[0];
                var a = plan.Junctions[seg.FromJunctionId];
                var b = plan.Junctions[seg.ToJunctionId];
                plan.Parcels.Add(new PlannedParcelLot
                {
                    ParcelId = 998,
                    PolityId = 9u,
                    ZoneKind = UrbanZoneKind.Commercial,
                    CenterXMm = (a.XMm + b.XMm) / 2,
                    CenterZMm = (a.ZMm + b.ZMm) / 2,
                    WidthMm = 14000,
                    DepthMm = 14000,
                    YawMilliDeg = 0,
                    Stories = 2
                });
                var val = plan.Validate(field);
                Assert(!val.IsValid && val.Violations.Any(v => v.Contains("overlaps road")), "Failed to catch injected parcel-road overlap.");
            }

            // 3. Parcel placed in water
            {
                var plan = planner.CreateInitialPlan(9u, PolityPersonality.Fortifier, field, -260000, 260000, -260000, 260000);
                plan.Parcels.Add(new PlannedParcelLot
                {
                    ParcelId = 997,
                    PolityId = 9u,
                    ZoneKind = UrbanZoneKind.Waterfront,
                    CenterXMm = -230000, // deep in water (< -180m)
                    CenterZMm = 0,
                    WidthMm = 12000,
                    DepthMm = 12000,
                    YawMilliDeg = 0,
                    Stories = 1
                });
                var val = plan.Validate(field);
                Assert(!val.IsValid && val.Violations.Any(v => v.Contains("water or unbuildable")), "Failed to catch injected parcel-water overlap.");
            }

            // 4. Disconnected road stub
            {
                var plan = planner.CreateInitialPlan(9u, PolityPersonality.Fortifier, field, -260000, 260000, -260000, 260000);
                int jNew = plan.Junctions.Count;
                plan.Junctions.Add(new RoadJunction { JunctionId = jNew, XMm = plan.AnchorXMm + 120000, ZMm = plan.AnchorZMm + 120000, ElevationMm = 5000 });
                plan.Segments.Add(new RoadSegment
                {
                    SegmentId = plan.Segments.Count,
                    FromJunctionId = 0,
                    ToJunctionId = jNew,
                    Class = RoadClass.Local,
                    WidthMm = 8000
                });
                var val = plan.Validate(field);
                Assert(!val.IsValid && val.Violations.Any(v => v.Contains("stub")), "Failed to catch injected road stub.");
            }
        }
    }
}
