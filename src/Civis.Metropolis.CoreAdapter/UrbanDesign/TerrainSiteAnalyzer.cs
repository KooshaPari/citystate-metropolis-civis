using System;

namespace Civis.Metropolis.CoreAdapter.UrbanDesign
{
    public interface ITerrainSampleField
    {
        double SampleHeight(double xMeters, double zMeters);
        double SampleWaterDepth(double xMeters, double zMeters);
    }

    public sealed class FlatTerrainField : ITerrainSampleField
    {
        private readonly double _elevationMeters;

        public FlatTerrainField(double elevationMeters = 10.0)
        {
            _elevationMeters = elevationMeters;
        }

        public double SampleHeight(double xMeters, double zMeters) => _elevationMeters;
        public double SampleWaterDepth(double xMeters, double zMeters) => 0.0;
    }

    public sealed class CoastalSlopeTerrainField : ITerrainSampleField
    {
        private readonly double _coastlineX;
        private readonly double _slopeRisePerMeter;

        public CoastalSlopeTerrainField(double coastlineX = -120.0, double slopeRisePerMeter = 0.03)
        {
            _coastlineX = coastlineX;
            _slopeRisePerMeter = slopeRisePerMeter;
        }

        public double SampleHeight(double xMeters, double zMeters)
        {
            double dx = xMeters - _coastlineX;
            if (dx <= 0.0)
            {
                return dx * 0.04;
            }
            // Gentle coastal bench up to 220m inland, then rising ridge
            if (dx <= 220.0)
            {
                return dx * _slopeRisePerMeter;
            }
            return 220.0 * _slopeRisePerMeter + (dx - 220.0) * 0.09;
        }

        public double SampleWaterDepth(double xMeters, double zMeters)
        {
            double h = SampleHeight(xMeters, zMeters);
            return h < 0.0 ? -h : 0.0;
        }
    }

    public sealed class MountainRidgeTerrainField : ITerrainSampleField
    {
        public double SampleHeight(double xMeters, double zMeters)
        {
            // Steep mountain wall at z > 160m and z < -180m, buildable valley in the middle,
            // with a high-ground spur around (x=140, z=110) and a narrow chokepoint pass at x=-150.
            double valley = 15.0;
            double northCliff = zMeters > 150.0 ? (zMeters - 150.0) * 0.35 : 0.0;
            double southCliff = zMeters < -170.0 ? (-170.0 - zMeters) * 0.30 : 0.0;

            double dxSpur = xMeters - 140.0;
            double dzSpur = zMeters - 95.0;
            double spurDistSq = dxSpur * dxSpur + dzSpur * dzSpur;
            double spur = 18.0 * Math.Exp(-spurDistSq / (65.0 * 65.0));

            // Chokepoint flanks at x around -140, pinching z around 0
            double dxPass = xMeters + 140.0;
            double passFactor = Math.Exp(-(dxPass * dxPass) / (45.0 * 45.0));
            double passWalls = Math.Abs(zMeters) > 35.0 ? (Math.Abs(zMeters) - 35.0) * 0.25 * passFactor : 0.0;

            return valley + northCliff + southCliff + spur + passWalls;
        }

        public double SampleWaterDepth(double xMeters, double zMeters) => 0.0;
    }

    public static class TerrainTestFields
    {
        public static ITerrainSampleField Flat(double elevationMeters = 10.0) => new FlatTerrainField(elevationMeters);
        public static ITerrainSampleField CoastalSlope(double coastlineX = -120.0, double slopeRisePerMeter = 0.03) => new CoastalSlopeTerrainField(coastlineX, slopeRisePerMeter);
        public static ITerrainSampleField MountainRidge() => new MountainRidgeTerrainField();
    }

    public sealed class TerrainPointEvaluation
    {
        public int XMm { get; set; }
        public int ZMm { get; set; }
        public int ElevationMm { get; set; }
        public int WaterDepthMm { get; set; }
        public int GradeBp { get; set; }
        public int ContourTangentMilliDeg { get; set; }
        public bool IsBuildable { get; set; }
    }

    public sealed class TerrainSiteCandidate
    {
        public int CenterXMm { get; set; }
        public int CenterZMm { get; set; }
        public int ElevationMm { get; set; }
        public int MaxGradeBp { get; set; }
        public int WaterDepthMm { get; set; }
        public int ScoreBp { get; set; }
        public int AxisYawMilliDeg { get; set; }
        public bool IsValid { get; set; }

        public double CenterXMeters => CenterXMm / 1000.0;
        public double CenterZMeters => CenterZMm / 1000.0;

        public static TerrainSiteCandidate Invalid() => new TerrainSiteCandidate { IsValid = false, ScoreBp = 0 };
    }

    public sealed class TerrainSiteAnalysis
    {
        public TerrainSiteCandidate PrimaryBasin { get; set; } = TerrainSiteCandidate.Invalid();
        public int DominantStreetAxisMilliDeg { get; set; }
        public TerrainSiteCandidate HighGroundSite { get; set; } = TerrainSiteCandidate.Invalid();
        public TerrainSiteCandidate FlatPlateauSite { get; set; } = TerrainSiteCandidate.Invalid();
        public TerrainSiteCandidate CoastalSite { get; set; } = TerrainSiteCandidate.Invalid();
        public TerrainSiteCandidate ChokepointFrontierSite { get; set; } = TerrainSiteCandidate.Invalid();
        public int BuildableCellCount { get; set; }
        public int RejectedWaterCellCount { get; set; }
        public int RejectedSteepCellCount { get; set; }
    }

    public sealed class TerrainSiteAnalyzer
    {
        public const int MaxBuildableGradeBp = 1400; // 14.00%
        public const int MaxAirfieldGradeBp = 500;   // 5.00%

        public static TerrainPointEvaluation EvaluatePoint(ITerrainSampleField field, int xMm, int zMm, int probeRadiusMm = 5000)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (probeRadiusMm <= 0) probeRadiusMm = 5000;

            double x = xMm / 1000.0;
            double z = zMm / 1000.0;
            double r = probeRadiusMm / 1000.0;

            int hCenter = ToMm(field.SampleHeight(x, z));
            int waterDepth = Math.Max(0, ToMm(field.SampleWaterDepth(x, z)));

            int hPosX = ToMm(field.SampleHeight(x + r, z));
            int hNegX = ToMm(field.SampleHeight(x - r, z));
            int hPosZ = ToMm(field.SampleHeight(x, z + r));
            int hNegZ = ToMm(field.SampleHeight(x, z - r));

            long spanMm = (long)probeRadiusMm * 2L;
            long dhX = (long)hPosX - hNegX;
            long dhZ = (long)hPosZ - hNegZ;

            // Gradient magnitude in basis points (10000 bp = 100% slope)
            double gradX = (double)dhX / spanMm;
            double gradZ = (double)dhZ / spanMm;
            double gradMag = Math.Sqrt(gradX * gradX + gradZ * gradZ);
            int gradeBp = (int)Math.Round(gradMag * 10000.0);

            int tangentMilliDeg = 0;
            if (gradeBp >= 10)
            {
                // Contour tangent is perpendicular to steepest ascent (gradX, gradZ) -> (-gradZ, gradX)
                double rad = Math.Atan2(gradX, -gradZ);
                tangentMilliDeg = NormalizeAxisHalfTurnMilliDeg((int)Math.Round(rad * (180000.0 / Math.PI)));
            }

            bool isBuildable = waterDepth <= 0 && gradeBp <= MaxBuildableGradeBp;

            return new TerrainPointEvaluation
            {
                XMm = xMm,
                ZMm = zMm,
                ElevationMm = hCenter,
                WaterDepthMm = waterDepth,
                GradeBp = gradeBp,
                ContourTangentMilliDeg = tangentMilliDeg,
                IsBuildable = isBuildable
            };
        }

        public TerrainSiteAnalysis Analyze(
            ITerrainSampleField field,
            int minXMm,
            int maxXMm,
            int minZMm,
            int maxZMm,
            int sampleStepMm = 20000)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (sampleStepMm < 5000) sampleStepMm = 5000;
            if (maxXMm <= minXMm) throw new ArgumentException("maxXMm must be greater than minXMm");
            if (maxZMm <= minZMm) throw new ArgumentException("maxZMm must be greater than minZMm");

            int nx = (maxXMm - minXMm) / sampleStepMm + 1;
            int nz = (maxZMm - minZMm) / sampleStepMm + 1;
            var grid = new TerrainPointEvaluation[nx, nz];

            var result = new TerrainSiteAnalysis();
            int midX = minXMm + (maxXMm - minXMm) / 2;
            int midZ = minZMm + (maxZMm - minZMm) / 2;
            long maxDist = Math.Max(1L, ((long)(maxXMm - minXMm) + (maxZMm - minZMm)) / 2L);

            for (int ix = 0; ix < nx; ix++)
            {
                int xMm = minXMm + ix * sampleStepMm;
                for (int iz = 0; iz < nz; iz++)
                {
                    int zMm = minZMm + iz * sampleStepMm;
                    var eval = EvaluatePoint(field, xMm, zMm, Math.Min(sampleStepMm / 2, 10000));
                    grid[ix, iz] = eval;

                    if (eval.WaterDepthMm > 0)
                    {
                        result.RejectedWaterCellCount++;
                    }
                    else if (eval.GradeBp > MaxBuildableGradeBp)
                    {
                        result.RejectedSteepCellCount++;
                    }
                    else
                    {
                        result.BuildableCellCount++;
                    }
                }
            }

            TerrainSiteCandidate bestBasin = TerrainSiteCandidate.Invalid();
            TerrainSiteCandidate bestHighGround = TerrainSiteCandidate.Invalid();
            TerrainSiteCandidate bestPlateau = TerrainSiteCandidate.Invalid();
            TerrainSiteCandidate bestCoastal = TerrainSiteCandidate.Invalid();
            TerrainSiteCandidate bestChokepoint = TerrainSiteCandidate.Invalid();

            for (int ix = 0; ix < nx; ix++)
            {
                for (int iz = 0; iz < nz; iz++)
                {
                    var cell = grid[ix, iz];
                    if (!cell.IsBuildable)
                    {
                        continue;
                    }

                    int localBuildableNeighbors = 0;
                    int localWaterNeighbors = 0;
                    int localSteepNeighbors = 0;
                    int localMaxGrade = cell.GradeBp;
                    int totalNeighbors = 0;

                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int jx = ix + dx;
                            int jz = iz + dz;
                            if (jx < 0 || jx >= nx || jz < 0 || jz >= nz) continue;
                            totalNeighbors++;
                            var n = grid[jx, jz];
                            if (n.IsBuildable) localBuildableNeighbors++;
                            if (n.WaterDepthMm > 0) localWaterNeighbors++;
                            if (n.GradeBp > MaxBuildableGradeBp) localSteepNeighbors++;
                            if (n.GradeBp > localMaxGrade) localMaxGrade = n.GradeBp;
                        }
                    }

                    // 1. Primary buildable basin score (0..10000 bp)
                    int flatnessBp = Math.Max(0, 10000 - (cell.GradeBp * 10000) / Math.Max(1, MaxBuildableGradeBp));
                    int neighborBp = totalNeighbors > 0 ? (localBuildableNeighbors * 10000) / totalNeighbors : 0;
                    long distFromCenter = Math.Abs((long)cell.XMm - midX) + Math.Abs((long)cell.ZMm - midZ);
                    int centralityBp = (int)Math.Max(0, 10000L - (distFromCenter * 10000L) / maxDist);
                    int basinScore = (flatnessBp * 45 + neighborBp * 35 + centralityBp * 20) / 100;

                    if (!bestBasin.IsValid || basinScore > bestBasin.ScoreBp)
                    {
                        bestBasin = new TerrainSiteCandidate
                        {
                            CenterXMm = cell.XMm,
                            CenterZMm = cell.ZMm,
                            ElevationMm = cell.ElevationMm,
                            MaxGradeBp = localMaxGrade,
                            WaterDepthMm = 0,
                            ScoreBp = basinScore,
                            AxisYawMilliDeg = cell.ContourTangentMilliDeg,
                            IsValid = true
                        };
                    }

                    // 2. High-ground site (radar/artillery): favors elevation, still buildable
                    int highScore = cell.ElevationMm / 10 + (localBuildableNeighbors * 150) - (cell.GradeBp / 4);
                    if (!bestHighGround.IsValid || highScore > bestHighGround.ScoreBp)
                    {
                        bestHighGround = new TerrainSiteCandidate
                        {
                            CenterXMm = cell.XMm,
                            CenterZMm = cell.ZMm,
                            ElevationMm = cell.ElevationMm,
                            MaxGradeBp = cell.GradeBp,
                            WaterDepthMm = 0,
                            ScoreBp = highScore,
                            AxisYawMilliDeg = cell.ContourTangentMilliDeg,
                            IsValid = true
                        };
                    }

                    // 3. Flat plateau (airfield, < 5% slope = 500 bp)
                    if (cell.GradeBp <= MaxAirfieldGradeBp && localMaxGrade <= MaxAirfieldGradeBp && localBuildableNeighbors >= 6)
                    {
                        int plateauScore = 10000 - (localMaxGrade * 10) + (localBuildableNeighbors * 200);
                        if (!bestPlateau.IsValid || plateauScore > bestPlateau.ScoreBp)
                        {
                            bestPlateau = new TerrainSiteCandidate
                            {
                                CenterXMm = cell.XMm,
                                CenterZMm = cell.ZMm,
                                ElevationMm = cell.ElevationMm,
                                MaxGradeBp = localMaxGrade,
                                WaterDepthMm = 0,
                                ScoreBp = plateauScore,
                                AxisYawMilliDeg = cell.ContourTangentMilliDeg,
                                IsValid = true
                            };
                        }
                    }

                    // 4. Coastal site (naval pier): dry buildable cell adjacent to water
                    if (localWaterNeighbors > 0 && localBuildableNeighbors >= 2)
                    {
                        int coastScore = 6000 + (localBuildableNeighbors * 400) - (cell.GradeBp * 2);
                        if (!bestCoastal.IsValid || coastScore > bestCoastal.ScoreBp)
                        {
                            bestCoastal = new TerrainSiteCandidate
                            {
                                CenterXMm = cell.XMm,
                                CenterZMm = cell.ZMm,
                                ElevationMm = cell.ElevationMm,
                                MaxGradeBp = cell.GradeBp,
                                WaterDepthMm = 0,
                                ScoreBp = coastScore,
                                AxisYawMilliDeg = cell.ContourTangentMilliDeg,
                                IsValid = true
                            };
                        }
                    }

                    // 5. Chokepoint frontier site (FOB/SAM): buildable cell pinched by steep terrain or water, or near frontier edge
                    int constriction = localSteepNeighbors + localWaterNeighbors;
                    int edgeBonus = (ix <= 1 || ix >= nx - 2 || iz <= 1 || iz >= nz - 2) ? 1500 : 0;
                    int chokeScore = constriction * 1200 + edgeBonus + (localBuildableNeighbors >= 2 ? 1000 : 0) - (cell.GradeBp / 2);
                    if (localBuildableNeighbors >= 2 && (!bestChokepoint.IsValid || chokeScore > bestChokepoint.ScoreBp))
                    {
                        bestChokepoint = new TerrainSiteCandidate
                        {
                            CenterXMm = cell.XMm,
                            CenterZMm = cell.ZMm,
                            ElevationMm = cell.ElevationMm,
                            MaxGradeBp = cell.GradeBp,
                            WaterDepthMm = 0,
                            ScoreBp = chokeScore,
                            AxisYawMilliDeg = cell.ContourTangentMilliDeg,
                            IsValid = true
                        };
                    }
                }
            }

            result.PrimaryBasin = bestBasin;
            result.DominantStreetAxisMilliDeg = bestCoastal.IsValid
                ? bestCoastal.AxisYawMilliDeg
                : (bestBasin.IsValid ? bestBasin.AxisYawMilliDeg : 0);
            result.HighGroundSite = bestHighGround;
            result.FlatPlateauSite = bestPlateau;
            result.CoastalSite = bestCoastal;
            result.ChokepointFrontierSite = bestChokepoint;

            return result;
        }

        public static int NormalizeAxisHalfTurnMilliDeg(int milliDeg)
        {
            int m = milliDeg % 180000;
            if (m < 0) m += 180000;
            return m;
        }

        public static int NormalizeYawMilliDeg(int milliDeg)
        {
            int m = milliDeg % 360000;
            if (m < 0) m += 360000;
            return m;
        }

        private static int ToMm(double meters)
        {
            if (double.IsNaN(meters) || double.IsInfinity(meters)) return 0;
            return (int)Math.Round(meters * 1000.0);
        }
    }
}
