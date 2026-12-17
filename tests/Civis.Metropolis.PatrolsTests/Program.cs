using System;
using System.Collections.Generic;
using System.Reflection;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Patrols;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Naval;

namespace Civis.Metropolis.PatrolsTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            Console.WriteLine("Civis.Metropolis.PatrolsTests (net8.0)");

            Run("CoreAdapter_ZeroUnityOrGameReferences", TestZeroUnityReferences);
            Run("LivingPatrol_HardCap250_PriorityEviction_AndZeroAllocStep", TestHardCap250AndPriorityEviction);
            Run("LivingPatrol_InfantryWaypoints_PeacePauseWarSurge_AndCameraCull", TestInfantryPatrolsAndCameraCull);
            Run("LivingPatrol_VehicleRoadWaypoints_TrafficCongestionAndRoadClosure", TestVehicleCongestionSlowdown);
            Run("LivingPatrol_AircraftAltitudeSeparation_RacetrackAndFigure8Banking", TestAircraftAltitudeAndBanking);
            Run("LivingPatrol_CoastalPatrolBoat_WaterNavGridValidationAndWaveBob", TestCoastalPatrolBoats);
            Run("Iads_EarlyWarningDataLink_ExtendsRangeBoostsHitAndCountersLocalJam", TestEarlyWarningDataLink);
            Run("Iads_EwJammerTower_DegradesEnemyGuidanceAccuracy", TestEwJammerGuidanceDegradation);
            Run("Iads_LayeredAbmSamShoradCuas_LeakerCascadeAndAmmoDraw", TestLayeredInterceptAndLeakers);
            Run("FireSupport_RangeMinRangeWconCooldownAmmoAndCounterBattery", TestFireSupportConstraintsAndCounterBattery);
            Run("FireSupport_EndToEndSalvoVsLayeredIadsAndEw", TestFireSupportEndToEndVsIads);
            Run("DefectInjection_PatrolsAndIads_RejectInvalidInputs", TestDefectInjection);
            Run("PatrolFrameGuard_PausedAndSubMsFramesDoNotThrow", TestPausedAndSubMsFramesDoNotThrow);

            Console.WriteLine("SUMMARY: passed=" + _passed + ", failed=" + _failed + ", total=" + (_passed + _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.Error.WriteLine("  [FAIL] " + name + " -> " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private static void AssertThrows<TException>(Action action, string message) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                return;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    message + " (expected " + typeof(TException).Name + ", got " + ex.GetType().Name + ": " + ex.Message + ")");
            }

            throw new InvalidOperationException(message + " (expected " + typeof(TException).Name + " but none thrown)");
        }

        private static void TestZeroUnityReferences()
        {
            Assembly asm = typeof(LivingPatrolEngine).Assembly;
            AssemblyName[] refs = asm.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                string n = refs[i].Name ?? string.Empty;
                Assert(!n.StartsWith("Unity", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Unity assemblies: " + n);
                Assert(!n.StartsWith("Game", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Game assemblies: " + n);
                Assert(!n.StartsWith("Colossal", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Colossal assemblies: " + n);
                Assert(!n.StartsWith("0Harmony", StringComparison.OrdinalIgnoreCase),
                    "CoreAdapter must not reference Harmony: " + n);
            }

            Assert(typeof(LayeredIadsEngine).Assembly == asm,
                "LayeredIadsEngine must live in the same Unity-free CoreAdapter assembly.");
        }

        private static void TestHardCap250AndPriorityEviction()
        {
            var engine = new LivingPatrolEngine();
            Assert(LivingPatrolEngine.MaxAmbientPatrols == 250, "MaxAmbientPatrols must be 250.");

            int infRoute = engine.RegisterWaypointRoute(
                PatrolDomain.Infantry,
                1u,
                new[]
                {
                    new PatrolWaypoint(0L, 0L, 0L, PatrolAnchorKind.Barracks),
                    new PatrolWaypoint(10000L, 0L, 0L, PatrolAnchorKind.GuardTower)
                });

            int airRoute = engine.RegisterAirOrbitRoute(
                1u,
                PatrolAnchorKind.Airbase,
                AirOrbitShape.Racetrack,
                50000L,
                50000L,
                27000L,
                40000L,
                20000L);

            for (int i = 0; i < LivingPatrolEngine.MaxAmbientPatrols; i++)
            {
                PatrolAllocationResult res = engine.SpawnPatrol(
                    1u,
                    PatrolEntityKind.InfantryFireteam,
                    infRoute,
                    PatrolOperationalMode.Peace);
                Assert(res.Status == PatrolAllocationStatus.Allocated,
                    "Expected Allocated for slot " + i);
            }

            Assert(engine.ActiveCount == 250, "ActiveCount must equal MaxAmbientPatrols (250).");

            // Equal/lower priority Peace infantry must be rejected when full
            PatrolAllocationResult rejected = engine.SpawnPatrol(
                1u,
                PatrolEntityKind.InfantryFireteam,
                infRoute,
                PatrolOperationalMode.Peace);
            Assert(rejected.Status == PatrolAllocationStatus.RejectedPoolFull,
                "Low-priority patrol must be rejected when pool is at 250.");
            Assert(engine.ActiveCount == 250, "ActiveCount must never exceed 250.");

            // Higher-priority War CAP fighter must evict a Peace infantry slot in-place
            PatrolAllocationResult evicted = engine.SpawnPatrol(
                1u,
                PatrolEntityKind.CapFighter,
                airRoute,
                PatrolOperationalMode.War,
                activeAlert: true);
            Assert(evicted.Status == PatrolAllocationStatus.AllocatedViaEviction,
                "High-priority War CAP fighter must evict lowest-priority Peace infantry.");
            Assert(evicted.EvictedPatrolId > 0u, "EvictedPatrolId must be populated.");
            Assert(engine.ActiveCount == 250, "ActiveCount must remain strictly capped at 250 after eviction.");
            Assert(engine.CountByDomain(PatrolDomain.Air) == 1, "Air domain count must be 1.");
            Assert(engine.CountByDomain(PatrolDomain.Infantry) == 249, "Infantry domain count must drop to 249.");
            Assert(!engine.TryGetPatrolSnapshot(evicted.EvictedPatrolId, out _),
                "Evicted patrol must no longer be active.");

            // Verify zero-allocation Step and EmitRenderTransforms
            var renderBuf = new PatrolRenderTransform[LivingPatrolEngine.MaxAmbientPatrols];
            engine.Step(100);
            engine.EmitRenderTransforms(renderBuf);

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int s = 0; s < 10; s++)
            {
                engine.Step(100);
                int count = engine.EmitRenderTransforms(renderBuf);
                Assert(count == 250, "EmitRenderTransforms must write all 250 active transforms.");
            }

            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Assert(allocAfter == allocBefore,
                "Step + EmitRenderTransforms must allocate 0 bytes on heap (allocated " + (allocAfter - allocBefore) + ").");
        }

        private static void TestInfantryPatrolsAndCameraCull()
        {
            var engine = new LivingPatrolEngine();
            int nearRoute = engine.RegisterWaypointRoute(
                PatrolDomain.Infantry,
                1u,
                new[]
                {
                    new PatrolWaypoint(0L, 0L, 0L, PatrolAnchorKind.Barracks),
                    new PatrolWaypoint(1400L, 0L, 0L, PatrolAnchorKind.GuardTower, pauseMs: 5000),
                    new PatrolWaypoint(2800L, 0L, 0L, PatrolAnchorKind.PerimeterWall),
                    new PatrolWaypoint(4200L, 0L, 0L, PatrolAnchorKind.BorderCheckpoint, pauseMs: 3000)
                });

            int farRoute = engine.RegisterWaypointRoute(
                PatrolDomain.Infantry,
                1u,
                new[]
                {
                    new PatrolWaypoint(60000L, 0L, 0L, PatrolAnchorKind.PerimeterWall),
                    new PatrolWaypoint(70000L, 0L, 0L, PatrolAnchorKind.BorderCheckpoint)
                });

            uint nearId = engine.SpawnPatrol(1u, PatrolEntityKind.InfantryFireteam, nearRoute, PatrolOperationalMode.Peace).AssignedPatrolId;
            uint farId = engine.SpawnPatrol(1u, PatrolEntityKind.InfantryFireteam, farRoute, PatrolOperationalMode.Peace).AssignedPatrolId;

            // Peace pace: 140 cm/s -> in 10 seconds reaches GuardTower (1400cm) and enters 5000ms dwell pause
            engine.Step(10000);
            Assert(engine.TryGetPatrolSnapshot(nearId, out PatrolSnapshot snapPeace), "Near patrol snapshot missing.");
            Assert(snapPeace.XCm == 1400L, "Infantry should reach GuardTower at 1400cm after 10s at 1.4m/s.");
            Assert(snapPeace.PauseRemainingMs == 5000, "Infantry must dwell at GuardTower in Peace mode.");
            Assert(!snapPeace.ActiveAlert, "Peace patrol should not start alerted.");

            // Stepping 2000ms while paused keeps infantry stationary at GuardTower
            engine.Step(2000);
            engine.TryGetPatrolSnapshot(nearId, out snapPeace);
            Assert(snapPeace.XCm == 1400L && snapPeace.PauseRemainingMs == 3000,
                "Paused infantry must remain at GuardTower until pause expires.");

            // Escalate polity to War + ActiveAlert: clears pause and doubles speed to 280 cm/s
            engine.SetPolityMode(1u, PatrolOperationalMode.War, activeAlert: true);
            engine.Step(5000); // 5s * 280 cm/s = 1400 cm -> reaches PerimeterWall at 2800cm
            engine.TryGetPatrolSnapshot(nearId, out PatrolSnapshot snapWar);
            Assert(snapWar.XCm == 2800L, "War combat-jog infantry must cover 1400cm in 5s (2.8m/s).");
            Assert(snapWar.ActiveAlert, "War alert flag must propagate to PatrolSnapshot.");

            // Camera culling: camera at origin culls far infantry (600m > 450m) while far infantry still simulates!
            engine.TryGetPatrolSnapshot(farId, out PatrolSnapshot farSnap);
            Assert(farSnap.XCm > 60000L, "Culled infantry must still advance in simulation.");

            var transforms = new PatrolRenderTransform[8];
            int visibleCount = engine.EmitRenderTransforms(transforms, applyDistanceCull: true, cameraXCm: 0L, cameraYCm: 0L, cameraZCm: 0L);
            Assert(visibleCount == 1, "Only near infantry (<450m) should emit render transform when camera-culled.");
            Assert(transforms[0].ActiveAlert, "Emitted PatrolRenderTransform must carry ActiveAlert.");
        }

        private static void TestVehicleCongestionSlowdown()
        {
            var engine = new LivingPatrolEngine();
            int routeClear = engine.RegisterWaypointRoute(
                PatrolDomain.Vehicle,
                1u,
                new[]
                {
                    new PatrolWaypoint(0L, 0L, 0L, PatrolAnchorKind.CommandHq, roadEdgeId: "road-clear"),
                    new PatrolWaypoint(200000L, 0L, 0L, PatrolAnchorKind.SupplyDepot, roadEdgeId: "road-clear")
                });

            int routeJam = engine.RegisterWaypointRoute(
                PatrolDomain.Vehicle,
                1u,
                new[]
                {
                    new PatrolWaypoint(0L, 0L, 1000L, PatrolAnchorKind.CommandHq, roadEdgeId: "road-jam"),
                    new PatrolWaypoint(200000L, 0L, 1000L, PatrolAnchorKind.BorderCheckpoint, roadEdgeId: "road-jam")
                });

            int routeClosed = engine.RegisterWaypointRoute(
                PatrolDomain.Vehicle,
                1u,
                new[]
                {
                    new PatrolWaypoint(0L, 0L, 2000L, PatrolAnchorKind.MotorPool, roadEdgeId: "road-closed"),
                    new PatrolWaypoint(200000L, 0L, 2000L, PatrolAnchorKind.Fob, roadEdgeId: "road-closed")
                });

            engine.IngestTrafficUpdate(new TrafficEdgeSample("road-clear", 0, roadClosed: false));
            engine.IngestTrafficUpdate(new TrafficEdgeSample("road-jam", 10000, roadClosed: false));
            engine.IngestTrafficUpdate(new TrafficEdgeSample("road-closed", 5000, roadClosed: true));

            uint clearMrap = engine.SpawnPatrol(1u, PatrolEntityKind.Mrap, routeClear).AssignedPatrolId;
            uint jamMrap = engine.SpawnPatrol(1u, PatrolEntityKind.Mrap, routeJam).AssignedPatrolId;
            uint closedTruck = engine.SpawnPatrol(1u, PatrolEntityKind.SupplyTruck, routeClosed).AssignedPatrolId;

            engine.Step(10000); // 10 seconds

            engine.TryGetPatrolSnapshot(clearMrap, out PatrolSnapshot sClear);
            engine.TryGetPatrolSnapshot(jamMrap, out PatrolSnapshot sJam);
            engine.TryGetPatrolSnapshot(closedTruck, out PatrolSnapshot sClosed);

            // MRAP Peace base speed = 1400 cm/s -> 10s = 14000 cm clear; 20% min congested = 2800 cm jam
            Assert(sClear.XCm == 14000L, "Uncongested MRAP expected 14000 cm in 10s, got " + sClear.XCm);
            Assert(sJam.XCm == 2800L, "100% congested MRAP expected 2800 cm (20% speed) in 10s, got " + sJam.XCm);
            Assert(sClosed.XCm == 0L, "Closed road must halt vehicle convoy completely.");
        }

        private static void TestAircraftAltitudeAndBanking()
        {
            var engine = new LivingPatrolEngine();

            // Deliberately pass out-of-band altitudes to verify strict per-tier clamping
            int heloRoute = engine.RegisterAirOrbitRoute(
                1u, PatrolAnchorKind.Helipad, AirOrbitShape.Racetrack,
                0L, 0L, altitudeAglCm: 2000L, straightLengthCm: 30000L, turnRadiusCm: 15000L);
            int uavRoute = engine.RegisterAirOrbitRoute(
                1u, PatrolAnchorKind.RadarSite, AirOrbitShape.Figure8,
                0L, 0L, altitudeAglCm: 99000L, straightLengthCm: 0L, turnRadiusCm: 20000L);
            int capRoute = engine.RegisterAirOrbitRoute(
                1u, PatrolAnchorKind.Airbase, AirOrbitShape.Racetrack,
                0L, 0L, altitudeAglCm: 27000L, straightLengthCm: 60000L, turnRadiusCm: 30000L);

            uint heloId = engine.SpawnPatrol(1u, PatrolEntityKind.AttackHelicopter, heloRoute).AssignedPatrolId;
            uint uavId = engine.SpawnPatrol(1u, PatrolEntityKind.ReconUav, uavRoute).AssignedPatrolId;
            uint capId = engine.SpawnPatrol(1u, PatrolEntityKind.CapFighter, capRoute).AssignedPatrolId;

            engine.TryGetPatrolSnapshot(heloId, out PatrolSnapshot sHelo);
            engine.TryGetPatrolSnapshot(uavId, out PatrolSnapshot sUav);
            engine.TryGetPatrolSnapshot(capId, out PatrolSnapshot sCap);

            Assert(sHelo.YCm >= 4500L && sHelo.YCm <= 7500L, "Helo AGL must stay in 45-75m.");
            Assert(sUav.YCm >= 11000L && sUav.YCm <= 15000L, "Recon UAV AGL must stay in 110-150m.");
            Assert(sCap.YCm >= 22000L && sCap.YCm <= 32000L, "CAP Fighter AGL must stay in 220-320m.");
            Assert(sHelo.YCm < sUav.YCm && sUav.YCm < sCap.YCm, "Strict vertical altitude separation violated.");

            // CAP on straightaway -> 0 bank initially, then enters right turn -> positive bank
            var buf = new PatrolRenderTransform[8];
            engine.Step(100);
            engine.EmitRenderTransforms(buf);
            Assert(Math.Abs(buf[2].BankRad) < 0.001f, "CAP fighter on straightaway must fly wings-level.");

            // Advance CAP (110 m/s = 11000 cm/s) past 600m straightaway into semicircular turn
            engine.Step(7000);
            engine.EmitRenderTransforms(buf);
            Assert(buf[2].BankRad > 0.1f && buf[2].BankRad <= 0.786f,
                "CAP fighter in racetrack turn must bank smoothly within 45 deg, got " + buf[2].BankRad);

            // Figure-8 UAV alternates bank sign between upper lobe (-bank) and lower lobe (+bank)
            engine.TryGetPatrolSnapshot(uavId, out PatrolSnapshot uavLobe1);
            Assert(uavLobe1.BankRadE4 < 0, "Figure-8 UAV on upper lobe must bank left (negative).");

            // Advance UAV past first circle (2*pi*200m ~= 1256.6m at 32 m/s ~= 39.3s) into lower lobe
            engine.Step(45000);
            engine.TryGetPatrolSnapshot(uavId, out PatrolSnapshot uavLobe2);
            Assert(uavLobe2.BankRadE4 > 0, "Figure-8 UAV on lower lobe must bank right (positive).");
        }

        private static void TestCoastalPatrolBoats()
        {
            var waterField = new SampledWaterField(NavalConstants.CellSizeCm);
            var shore = new SampledShoreline(NavalConstants.CellSizeCm);
            // Make cells (0,0), (1,0), (1,1) navigable (>= 3m depth), leave (2,2) dry land (0m)
            waterField.Set(new NavalCellCoord(0, 0), 350);
            waterField.Set(new NavalCellCoord(1, 0), 500);
            waterField.Set(new NavalCellCoord(1, 1), 600);
            var waterGrid = new WaterNavGrid(4, 4, waterField, shore, NavalConstants.CellSizeCm);

            var engine = new LivingPatrolEngine();
            engine.AttachWaterNavGrid(waterGrid);

            long cell = NavalConstants.CellSizeCm;
            bool invalidOk = engine.TryRegisterNavalRoute(
                1u,
                new[]
                {
                    new PatrolWaypoint(cell / 2L, 0L, cell / 2L, PatrolAnchorKind.NavalPier),
                    new PatrolWaypoint(2L * cell + cell / 2L, 0L, 2L * cell + cell / 2L, PatrolAnchorKind.NavalPier)
                },
                out _);
            Assert(!invalidOk, "Naval route crossing dry/shallow cell must be rejected by WaterNavGrid.");

            bool validOk = engine.TryRegisterNavalRoute(
                1u,
                new[]
                {
                    new PatrolWaypoint(cell / 2L, 0L, cell / 2L, PatrolAnchorKind.NavalPier),
                    new PatrolWaypoint(cell + cell / 2L, 0L, cell / 2L, PatrolAnchorKind.NavalPier),
                    new PatrolWaypoint(cell + cell / 2L, 0L, cell + cell / 2L, PatrolAnchorKind.NavalPier)
                },
                out int navalRouteId);
            Assert(validOk, "Valid navigable coastal route must register cleanly.");

            PatrolAllocationResult boatAlloc = engine.SpawnPatrol(1u, PatrolEntityKind.PatrolBoat, navalRouteId);
            Assert(boatAlloc.Status == PatrolAllocationStatus.Allocated, "PatrolBoat spawn must succeed.");

            engine.Step(1000);
            Assert(engine.TryGetPatrolSnapshot(boatAlloc.AssignedPatrolId, out PatrolSnapshot boatSnap),
                "PatrolBoat snapshot missing.");
            Assert(boatSnap.XCm > cell / 2L, "PatrolBoat must advance along coastal route.");
            Assert(Math.Abs(boatSnap.YCm) <= 15L && boatSnap.YCm != 0L,
                "PatrolBoat must exhibit subtle deterministic waterline wave bob.");
        }

        private static void TestEarlyWarningDataLink()
        {
            // Compare MediumSam without EarlyWarningRadar vs with EarlyWarningRadar data-link
            var iadsNoLink = new LayeredIadsEngine();
            iadsNoLink.RegisterNode(10u, 1u, IadsNodeKind.MediumSam, 0L, 0L, radiusMeters: 2200L, munitions: 12, baseHitProbabilityBp: 6800);
            // Enemy EW jammer covering the SAM battery locally
            iadsNoLink.RegisterNode(99u, 2u, IadsNodeKind.EwJammerTower, 0L, 0L, radiusMeters: 1400L, jammerPenaltyBp: 5000);

            var threatAt2600m = new IncomingAirThreat(1u, 2u, AirThreatKind.CapAircraft, 260000L, 0L);
            IadsInterceptResolution outOfRangeRes = iadsNoLink.ResolveThreatEngagement(1u, threatAt2600m, tick: 1L);
            Assert(outOfRangeRes.Outcome == IadsEngagementOutcome.NoEligibleBattery,
                "Unlinked MediumSam (2200m) cannot reach threat at 2600m.");

            var threatAt1000m = new IncomingAirThreat(2u, 2u, AirThreatKind.CapAircraft, 100000L, 0L);
            IadsInterceptResolution jammedRes = iadsNoLink.ResolveThreatEngagement(1u, threatAt1000m, tick: 2L);
            Assert(jammedRes.Attempts.Count == 1 && jammedRes.Attempts[0].LocallyJammed,
                "Unlinked SAM inside enemy EW bubble must suffer local jamming.");
            Assert(jammedRes.Attempts[0].EffectiveHitProbabilityBp == 3400,
                "Expected 6800 * 50% = 3400 bp under 5000 bp local jam, got " + jammedRes.Attempts[0].EffectiveHitProbabilityBp);

            // Now add EarlyWarningRadar data-linked to MediumSam -> +35% range (2970m), +1500 bp hit, remote track immune to local jam!
            var iadsLinked = new LayeredIadsEngine { AutoLinkSamePolityRadars = false };
            iadsLinked.RegisterNode(1u, 1u, IadsNodeKind.EarlyWarningRadar, 0L, 0L, radiusMeters: 4500L);
            iadsLinked.RegisterNode(10u, 1u, IadsNodeKind.MediumSam, 0L, 0L, radiusMeters: 2200L, munitions: 12, baseHitProbabilityBp: 6800);
            iadsLinked.RegisterNode(99u, 2u, IadsNodeKind.EwJammerTower, 0L, 0L, radiusMeters: 1400L, jammerPenaltyBp: 5000);
            iadsLinked.LinkRadarToBattery(1u, 10u);

            IadsInterceptResolution cuedRes = iadsLinked.ResolveThreatEngagement(1u, threatAt2600m, tick: 1L);
            Assert(cuedRes.EarlyWarning.Detected && cuedRes.EarlyWarning.DetectingRadarNodeId == 1u,
                "EarlyWarningRadar must detect threat at 2600m.");
            Assert(cuedRes.Attempts.Count == 1 && cuedRes.Attempts[0].DataLinkCued && !cuedRes.Attempts[0].LocallyJammed,
                "Data-linked SAM must engage on remote track without local jam penalty.");
            Assert(cuedRes.Attempts[0].EffectiveRangeMeters == 2970L,
                "Data-link must extend SAM range +35% (2200m -> 2970m).");
            Assert(cuedRes.Attempts[0].EffectiveHitProbabilityBp == 8300,
                "Data-link must boost SAM hit probability (6800 + 1500 = 8300 bp).");
        }

        private static void TestEwJammerGuidanceDegradation()
        {
            var iads = new LayeredIadsEngine();
            iads.RegisterNode(20u, 1u, IadsNodeKind.EwJammerTower, 0L, 0L, radiusMeters: 1400L, jammerPenaltyBp: 5000);
            iads.RegisterNode(21u, 1u, IadsNodeKind.EwJammerTower, 200000L, 0L, radiusMeters: 1400L, jammerPenaltyBp: 5000);

            EwGuidanceReport clear = iads.EvaluateGuidanceUnderEw(2u, 500000L, 500000L, 8500);
            Assert(!clear.IsJammed && clear.GuidancePenaltyBp == 0 && clear.EffectiveAccuracyBp == 8500,
                "Target outside EW bubble must have zero guidance degradation.");

            EwGuidanceReport singleOverlap = iads.EvaluateGuidanceUnderEw(2u, 20000L, 0L, 8500);
            Assert(singleOverlap.IsJammed && singleOverlap.JammingTowerCount == 1,
                "Target inside single EW bubble must be jammed.");
            Assert(singleOverlap.GuidancePenaltyBp == 5000 && singleOverlap.EffectiveAccuracyBp == 4250,
                "Single 5000bp jammer must halve 8500bp guidance to 4250bp.");

            EwGuidanceReport dualOverlap = iads.EvaluateGuidanceUnderEw(2u, 100000L, 0L, 8500);
            Assert(dualOverlap.JammingTowerCount == 2 && dualOverlap.GuidancePenaltyBp == 7500,
                "Two overlapping 5000bp jammers must stack to 7500bp penalty.");
            Assert(dualOverlap.EffectiveAccuracyBp == 2125,
                "Expected 8500 * 25% = 2125bp under dual EW overlap.");
        }

        private static void TestLayeredInterceptAndLeakers()
        {
            var iads = new LayeredIadsEngine();
            iads.RegisterNode(1u, 1u, IadsNodeKind.EarlyWarningRadar, 0L, 0L, radiusMeters: 4500L);
            // Force Layer 1 ABM (0% hit) and Layer 2 Medium SAM (0% hit) to miss -> Layer 3 CounterUas (100% hit) catches leaker
            IadsNode abm = iads.RegisterNode(2u, 1u, IadsNodeKind.LongRangeAbm, 0L, 0L, radiusMeters: 4500L, munitions: 4, baseHitProbabilityBp: 0);
            IadsNode sam = iads.RegisterNode(3u, 1u, IadsNodeKind.MediumSam, 0L, 0L, radiusMeters: 2200L, munitions: 6, baseHitProbabilityBp: 0);
            IadsNode cuas = iads.RegisterNode(4u, 1u, IadsNodeKind.CounterUas, 0L, 0L, radiusMeters: 1200L, munitions: 5, baseHitProbabilityBp: 10000);
            IadsNode shorad = iads.RegisterNode(5u, 1u, IadsNodeKind.ShoradCram, 0L, 0L, radiusMeters: 900L, munitions: 10, baseHitProbabilityBp: 10000);

            var uav = new IncomingAirThreat(50u, 2u, AirThreatKind.StrikeUav, 50000L, 0L);
            IadsInterceptResolution res = iads.ResolveThreatEngagement(1u, uav, tick: 10L);

            Assert(res.Outcome == IadsEngagementOutcome.Intercepted, "Leaker must be intercepted by Layer 3.");
            Assert(res.InterceptedByKind == IadsNodeKind.CounterUas, "CounterUas must take priority over ShoradCram for StrikeUav.");
            Assert(res.Attempts.Count == 3, "Expected ABM -> MediumSam -> CounterUas sequence (3 attempts).");
            Assert(res.Attempts[0].BatteryKind == IadsNodeKind.LongRangeAbm && !res.Attempts[0].Hit, "Layer 1 ABM fires first.");
            Assert(res.Attempts[1].BatteryKind == IadsNodeKind.MediumSam && !res.Attempts[1].Hit, "Layer 2 MediumSam fires second.");
            Assert(res.Attempts[2].BatteryKind == IadsNodeKind.CounterUas && res.Attempts[2].Hit, "Layer 3 CounterUas intercepts leaker.");
            Assert(res.TotalMunitionsConsumed == 3, "Each firing battery must consume 1 munition.");
            Assert(abm.Munitions == 3 && sam.Munitions == 5 && cuas.Munitions == 4 && shorad.Munitions == 10,
                "Battery Munitions must decrement accurately and un-engaged ShoradCram must retain 10.");

            // Step cooldowns and test outer ABM intercept stopping inner layers from wasting ammo
            for (int t = 0; t < 3; t++)
            {
                iads.StepTick();
            }

            abm.BaseHitProbabilityBp = 10000;
            var cruise = new IncomingAirThreat(51u, 2u, AirThreatKind.CruiseMissile, 50000L, 0L);
            IadsInterceptResolution outerKill = iads.ResolveThreatEngagement(1u, cruise, tick: 14L);
            Assert(outerKill.Outcome == IadsEngagementOutcome.Intercepted, "ABM must intercept cruise missile.");
            Assert(outerKill.Attempts.Count == 1 && outerKill.InterceptedByKind == IadsNodeKind.LongRangeAbm,
                "Inner layers must not waste munitions once outer ABM intercepts.");
            Assert(abm.Munitions == 2 && sam.Munitions == 5 && cuas.Munitions == 4,
                "Only ABM munition should decrement on outer intercept.");

            // Test WCON Hold & OutOfAmmo
            for (int t = 0; t < 3; t++)
            {
                iads.StepTick();
            }

            abm.Wcon = WeaponsControlOrder.WeaponsHold;
            sam.Wcon = WeaponsControlOrder.WeaponsHold;
            cuas.Wcon = WeaponsControlOrder.WeaponsHold;
            shorad.Wcon = WeaponsControlOrder.WeaponsHold;
            IadsInterceptResolution holdRes = iads.ResolveThreatEngagement(1u, new IncomingAirThreat(52u, 2u, AirThreatKind.StrikeUav, 50000L, 0L), tick: 18L);
            Assert(holdRes.Outcome == IadsEngagementOutcome.BlockedByWcon, "WeaponsHold must block all IADS fire.");
        }

        private static void TestFireSupportConstraintsAndCounterBattery()
        {
            var fs = new FireSupportEngine();
            FireSupportBattery mlrs = fs.RegisterBattery(
                101u, 1u, FireSupportKind.MlrsRocket,
                xCm: 0L, zCm: 0L,
                munitions: 12, munitionsPerSalvo: 6, cooldownTicks: 5,
                minRangeMeters: 800L, maxRangeMeters: 4500L,
                wcon: WeaponsControlOrder.WeaponsTight);

            var enemyIads = new LayeredIadsEngine();
            enemyIads.RegisterNode(500u, 2u, IadsNodeKind.EarlyWarningRadar, 200000L, 0L, radiusMeters: 4500L);

            // 1. WCON Tight rejects unconfirmed target
            FireSupportResult tightFail = fs.TryFire(
                new FireSupportRequest(101u, 2u, 250000L, 0L, targetConfirmedHostile: false),
                currentTick: 1L,
                defenderIads: enemyIads);
            Assert(!tightFail.Fired && tightFail.RejectReason == FireSupportRejectReason.BlockedByWconTightUnconfirmed,
                "WeaponsTight must reject unconfirmed target.");

            // 2. Below minimum range rejected
            FireSupportResult minFail = fs.TryFire(
                new FireSupportRequest(101u, 2u, 50000L, 0L, targetConfirmedHostile: true),
                currentTick: 1L,
                defenderIads: enemyIads);
            Assert(!minFail.Fired && minFail.RejectReason == FireSupportRejectReason.BelowMinRange,
                "Target at 500m (<800m min range) must be rejected.");

            // 3. Beyond max range rejected
            FireSupportResult maxFail = fs.TryFire(
                new FireSupportRequest(101u, 2u, 600000L, 0L, targetConfirmedHostile: true),
                currentTick: 1L,
                defenderIads: enemyIads);
            Assert(!maxFail.Fired && maxFail.RejectReason == FireSupportRejectReason.OutOfRange,
                "Target at 6000m (>4500m max range) must be rejected.");

            // 4. Valid fire consumes 6 munitions, sets 5-tick cooldown, exposes counter-battery signature
            FireSupportResult fired = fs.TryFire(
                new FireSupportRequest(101u, 2u, 250000L, 0L, targetConfirmedHostile: true),
                currentTick: 1L,
                defenderIads: enemyIads);
            Assert(fired.Fired && fired.MunitionsConsumed == 6 && fired.RemainingMunitions == 6,
                "Valid MLRS salvo must fire and consume 6 munitions.");
            Assert(fired.DetectedByCounterBatteryRadar && fired.DetectingRadarNodeId == 500u,
                "Enemy EarlyWarningRadar within 4500m must detect MLRS counter-battery signature.");
            Assert(fired.CounterBatterySignatureBp >= 9000 && fired.ExposedUntilTick == 6L,
                "Counter-battery signature and expiry tick must be populated.");
            Assert(fs.ActiveCounterBatteryTracks.Count == 1, "Counter-battery track must be recorded.");

            // 5. Immediate re-fire blocked by cooldown
            FireSupportResult cdFail = fs.TryFire(
                new FireSupportRequest(101u, 2u, 250000L, 0L, targetConfirmedHostile: true),
                currentTick: 2L,
                defenderIads: enemyIads);
            Assert(!cdFail.Fired && cdFail.RejectReason == FireSupportRejectReason.OnCooldown,
                "Immediate re-fire must be rejected by reload cooldown.");

            // 6. Step 5 ticks -> cooldown clears, counter-battery track expires at tick 6
            for (long t = 2L; t <= 6L; t++)
            {
                fs.StepTick(t);
            }

            Assert(mlrs.CooldownRemainingTicks == 0, "Cooldown must reach 0 after 5 ticks.");
            Assert(fs.ActiveCounterBatteryTracks.Count == 0, "Counter-battery track must expire at tick 6.");

            // 7. Fire second salvo, then third fails OutOfAmmo
            FireSupportResult secondFire = fs.TryFire(
                new FireSupportRequest(101u, 2u, 250000L, 0L, targetConfirmedHostile: true),
                currentTick: 7L);
            Assert(secondFire.Fired && secondFire.RemainingMunitions == 0, "Second salvo must deplete remaining 6 munitions.");

            for (long t = 8L; t <= 12L; t++)
            {
                fs.StepTick(t);
            }

            FireSupportResult ammoFail = fs.TryFire(
                new FireSupportRequest(101u, 2u, 250000L, 0L, targetConfirmedHostile: true),
                currentTick: 13L);
            Assert(!ammoFail.Fired && ammoFail.RejectReason == FireSupportRejectReason.OutOfAmmo,
                "Battery with 0 munitions must fail OutOfAmmo.");
        }

        private static void TestFireSupportEndToEndVsIads()
        {
            var fs = new FireSupportEngine();
            fs.RegisterBattery(201u, 1u, FireSupportKind.SpgArtillery, 0L, 0L, munitions: 8, munitionsPerSalvo: 4);
            fs.RegisterBattery(202u, 1u, FireSupportKind.TacticalMissilePad, 0L, 0L, munitions: 2, munitionsPerSalvo: 1);
            fs.RegisterBattery(203u, 1u, FireSupportKind.LoiteringMunitionComplex, 0L, 0L, munitions: 4, munitionsPerSalvo: 2);

            var defenderIads = new LayeredIadsEngine();
            defenderIads.RegisterNode(301u, 2u, IadsNodeKind.EarlyWarningRadar, 200000L, 0L, radiusMeters: 4500L);
            defenderIads.RegisterNode(302u, 2u, IadsNodeKind.ShoradCram, 200000L, 0L, radiusMeters: 900L, munitions: 2, baseHitProbabilityBp: 10000, cooldownTicks: 0);
            defenderIads.RegisterNode(303u, 2u, IadsNodeKind.EwJammerTower, 200000L, 0L, radiusMeters: 1400L, jammerPenaltyBp: 5000);
            defenderIads.RegisterNode(304u, 2u, IadsNodeKind.LongRangeAbm, 200000L, 0L, radiusMeters: 4500L, munitions: 1, baseHitProbabilityBp: 10000);
            defenderIads.RegisterNode(305u, 2u, IadsNodeKind.CounterUas, 200000L, 0L, radiusMeters: 1200L, munitions: 1, baseHitProbabilityBp: 10000);

            // 4-round SPG volley vs C-RAM with only 2 munitions -> 2 intercepted, 2 leakers impact!
            FireSupportSalvoResolution spgSalvo = fs.ResolveFireSalvoAgainstIads(
                new FireSupportRequest(201u, 2u, 200000L, 0L, true),
                currentTick: 1L,
                defenderIads: defenderIads,
                baseThreatId: 900u);

            Assert(spgSalvo.FireResult.Fired, "SPG salvo must fire.");
            Assert(spgSalvo.InterceptedCount == 2 && spgSalvo.LeakerImpactCount == 2,
                "C-RAM with 2 munitions must intercept 2 rounds and let 2 leakers impact.");
            Assert(spgSalvo.InterceptResolutions[0].ThreatEwReport.IsJammed,
                "Defender EW jammer must degrade incoming guidance inside bubble.");

            // TacticalMissilePad fires ballistic missile -> LongRangeAbm intercepts it
            FireSupportSalvoResolution missileSalvo = fs.ResolveFireSalvoAgainstIads(
                new FireSupportRequest(202u, 2u, 200000L, 0L, true),
                currentTick: 2L,
                defenderIads: defenderIads,
                baseThreatId: 950u);
            Assert(missileSalvo.FireResult.Fired && missileSalvo.InterceptedCount == 1,
                "LongRangeAbm must intercept tactical ballistic missile.");
            Assert(missileSalvo.InterceptResolutions[0].InterceptedByKind == IadsNodeKind.LongRangeAbm,
                "Ballistic missile must be intercepted by LongRangeAbm.");

            // LoiteringMunitionComplex fires 2 drones -> CounterUas intercepts 1, remaining 1 leaks through (C-RAM empty!)
            FireSupportSalvoResolution droneSalvo = fs.ResolveFireSalvoAgainstIads(
                new FireSupportRequest(203u, 2u, 200000L, 0L, true),
                currentTick: 3L,
                defenderIads: defenderIads,
                baseThreatId: 960u);
            Assert(droneSalvo.FireResult.Fired && droneSalvo.InterceptedCount == 1 && droneSalvo.LeakerImpactCount == 1,
                "CounterUas with 1 munition must intercept 1 loitering munition and let 1 leak.");
        }

        private static void TestPausedAndSubMsFramesDoNotThrow()
        {
            var engine = new LivingPatrolEngine();

            // The engine contract is unchanged: a direct Step(0) must still reject the input.
            AssertThrows<ArgumentOutOfRangeException>(() => engine.Step(0), "Step(0) must still throw.");

            // The LateUpdate path clamps non-positive/sub-ms deltas to 0 before Step.
            int pausedMs = (int)0f;
            int subMs = (int)0.5f;
            Assert(!PatrolFrameGuard.TryStep(engine, pausedMs), "Paused 0ms frame must skip Step.");
            Assert(!PatrolFrameGuard.TryStep(engine, subMs), "Sub-ms frame truncating to 0 must skip Step.");
            Assert(!PatrolFrameGuard.TryStep(engine, -5), "Negative frame must skip Step.");
            Assert(engine.SimulationTimeMs == 0L, "Skipped frames must not advance simulation time.");

            Assert(PatrolFrameGuard.TryStep(engine, 100), "Positive 100ms frame must advance Step.");
            Assert(engine.SimulationTimeMs == 100L, "Positive frame must advance simulation time exactly.");
        }

        private static void TestDefectInjection()
        {
            var engine = new LivingPatrolEngine();
            AssertThrows<ArgumentOutOfRangeException>(() => engine.Step(0), "Step(0) must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.Step(-5), "Step(-5) must throw.");
            AssertThrows<ArgumentNullException>(() => engine.EmitRenderTransforms(null), "Null destination buffer must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => engine.IngestTrafficUpdate("r1", 10001), "Congestion > 10000 must throw.");
            AssertThrows<ArgumentException>(() => engine.RegisterWaypointRoute(PatrolDomain.Air, 1u, new[]
            {
                new PatrolWaypoint(0L, 0L, 0L),
                new PatrolWaypoint(100L, 0L, 0L)
            }), "Air domain on RegisterWaypointRoute must throw.");

            var iads = new LayeredIadsEngine();
            iads.RegisterNode(1u, 1u, IadsNodeKind.EarlyWarningRadar, 0L, 0L);
            iads.RegisterNode(2u, 2u, IadsNodeKind.MediumSam, 0L, 0L);
            AssertThrows<InvalidOperationException>(() => iads.RegisterNode(1u, 1u, IadsNodeKind.MediumSam, 0L, 0L),
                "Duplicate NodeId must throw.");
            AssertThrows<InvalidOperationException>(() => iads.LinkRadarToBattery(1u, 2u),
                "Cross-polity radar link must throw.");

            var fs = new FireSupportEngine();
            fs.RegisterBattery(1u, 1u, FireSupportKind.SpgArtillery, 0L, 0L);
            FireSupportResult ff = fs.TryFire(new FireSupportRequest(1u, 1u, 100000L, 0L), 1L);
            Assert(!ff.Fired && ff.RejectReason == FireSupportRejectReason.FriendlyFireRejected,
                "Firing on own polity must be rejected.");
        }
    }
}
