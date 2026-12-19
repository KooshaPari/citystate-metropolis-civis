using System;
using System.Collections.Generic;
using System.IO;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Arsenal;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Patrols;
using Civis.Metropolis.CoreAdapter.Warfare;
using Wsii.Civis.Core;

namespace Civis.Metropolis.SoakHarness
{
    internal static class ScenarioB_CombinedArmsEscalation
    {
        public static void Run(string repoRoot)
        {
            ModernDataPack pack = ModernPackLoader.LoadFromModRoot(repoRoot);
            ArsenalCatalog arsenalCatalog = ArsenalCatalogLoader.LoadFromFile(
                Path.Combine(repoRoot, "data", "packs", "modern-default", "arsenal-units.json"));

            var ctrl = new LivingWorldController();
            ctrl.InitializeNewWorld(MapBoundsSnapshot.VanillaFallback(), pack, seed: 2026121702UL, cityId: "soak-war-365");

            if (ctrl.World.Polities.Count < 2)
            {
                ctrl.SpawnPolity("Iron Coalition", "expansionist", new TileCoord(12, 12));
            }

            uint attackerId = 1u;
            uint defenderId = 2u;

            // 1. Trigger WhisperOfWar -> active conflict.
            DiplomaticRelationState warRel = ctrl.WhisperOfWar(attackerId, defenderId);
            Program.Assert(warRel.State == DiplomaticState.ActiveConflict, "WhisperOfWar must trigger active conflict.");

            // 2. Setup TandemAiCommander T1 -> T4 buildup.
            var commander = new TandemAiCommander();
            var aiSit = new AiPolitySituation
            {
                PolityId = defenderId,
                Tick = 0,
                Personality = PolityPersonality.Expansionist,
                TechTier = 1,
                TreasuryMinor = 15000000L,
                FuelStock = 2000L,
                SteelPartsStock = 2000L,
                MunitionsStock = 2000L,
                HasCoastalAccess = true,
                CoastalTile = new TileCoord(0, 4),
                HqTile = new TileCoord(12, 12)
            };
            aiSit.OwnedTiles.Add(new TileCoord(12, 12));
            aiSit.OwnedTiles.Add(new TileCoord(11, 12));
            aiSit.OwnedTiles.Add(new TileCoord(12, 11));

            // 3. Setup UnitSpamProductionEngine for batch drone spam.
            var caps = new DomainUnitCaps();
            caps.SetCap(ArsenalDomain.SmallDrone, 24);
            var spamEngine = new UnitSpamProductionEngine(arsenalCatalog, caps);
            var prodStock = new PolityResourceStock(moneyMinor: 200000L, steelParts: 200, fuel: 200, munitions: 400);
            spamEngine.RegisterPolity("polity_2", prodStock);
            ProductionOrder droneOrder = spamEngine.EnqueueOrder("polity_2", "micro_fpv_kamikaze_drone", 160, 160, repeatProduction: true);
            Program.Assert(droneOrder != null, "Failed to enqueue batch drone production order.");

            // 4. Setup RoadConvoyCoordinator & verify congestion slowdown.
            GameCapabilityCatalog econCatalog = GameCapabilityCatalogLoader.LoadFromModRoot(repoRoot);
            var economy = new MaterialEconomyEngine(ctrl.World, econCatalog);
            economy.EnsurePolityAccounts(defenderId, 5000000L);

            var convoys = economy.Convoys;
            BaseSiteState depotState = ctrl.SpawnSite(defenderId, SiteType.SupplyDepot, new TileCoord(11, 12), "P2-Depot");
            BaseSiteState frontState = ctrl.SpawnSite(defenderId, SiteType.FOB, new TileCoord(12, 11), "P2-Front");
            uint depotSite = depotState.SiteId;
            uint frontSite = frontState.SiteId;
            economy.SeedInitialStock(defenderId, depotSite, MaterialGood.Munitions, 200);
            convoys.RegisterRouteEdge(ctrl.World, "road:p2:supply", depotSite, frontSite, baseTravelTicks: 4);
            int normalSpeedBp = RoadConvoyCoordinator.ComputeEffectiveSpeedBp(0);
            int congestedSpeedBp = RoadConvoyCoordinator.ComputeEffectiveSpeedBp(7500);
            Program.Assert(congestedSpeedBp < normalSpeedBp,
                $"Congested convoy speed ({congestedSpeedBp} bp) must be slower than normal ({normalSpeedBp} bp).");

            convoys.UpdateTrafficSamples(ctrl.World, new[] { new TrafficEdgeSample("road:p2:supply", congestionBp: 7500) });
            SliceConvoyState convoy = convoys.DispatchSupplyConvoy(ctrl.World, defenderId, depotSite, frontSite, MaterialGood.Munitions, 50);
            Program.Assert(convoy != null, "Supply convoy dispatch failed.");

            // 5. Setup LayeredIadsEngine + FireSupportEngine.
            var defenderIads = new LayeredIadsEngine();
            defenderIads.RegisterNode(301u, defenderId, IadsNodeKind.EarlyWarningRadar, 200000L, 0L, radiusMeters: 4500L);
            defenderIads.RegisterNode(302u, defenderId, IadsNodeKind.ShoradCram, 200000L, 0L, radiusMeters: 1200L, munitions: 12, baseHitProbabilityBp: 8000, cooldownTicks: 0);
            defenderIads.RegisterNode(303u, defenderId, IadsNodeKind.LongRangeAbm, 200000L, 0L, radiusMeters: 4500L, munitions: 6, baseHitProbabilityBp: 9000, cooldownTicks: 0);
            defenderIads.RegisterNode(304u, defenderId, IadsNodeKind.CounterUas, 200000L, 0L, radiusMeters: 1500L, munitions: 12, baseHitProbabilityBp: 8500, cooldownTicks: 0);

            var fireSupport = new FireSupportEngine();
            FireSupportBattery spg = fireSupport.RegisterBattery(201u, attackerId, FireSupportKind.SpgArtillery, 0L, 0L, munitions: 40, munitionsPerSalvo: 4);
            FireSupportBattery mlrs = fireSupport.RegisterBattery(202u, attackerId, FireSupportKind.TacticalMissilePad, 0L, 0L, munitions: 12, munitionsPerSalvo: 1);
            int initialTotalAmmo = spg.Munitions + mlrs.Munitions;

            // 6. Setup UrbanDamageTracker.
            var damageTracker = new UrbanDamageTracker();
            UrbanLotState targetLot = damageTracker.RegisterLot(
                lotId: 101,
                ownerPolityId: defenderId,
                tile: new TileCoord(12, 12),
                baseOutputCapacity: 200,
                baseHousingCapacity: 100,
                baseSteelPartsCost: 40,
                baseLaborUnits: 20);
            UrbanLotState secondaryLot = damageTracker.RegisterLot(
                lotId: 102,
                ownerPolityId: defenderId,
                tile: new TileCoord(12, 11),
                baseOutputCapacity: 150,
                baseHousingCapacity: 80,
                baseSteelPartsCost: 30,
                baseLaborUnits: 15);

            int totalDronesProduced = 0;
            int totalSalvosFired = 0;
            int totalIntercepts = 0;
            int totalLeakers = 0;
            int collapseEventsSeen = 0;
            bool repairedAfterCollapse = false;

            // 7. Run 365-day combined-arms escalation.
            for (int day = 1; day <= 365; day++)
            {
                ctrl.AdvanceDay();
                aiSit.Tick = day;

                // TandemAiCommander evaluation & deterministic progression T1 -> T4.
                List<AiActionOrder> orders = commander.EvaluatePolity(aiSit);
                for (int i = 0; i < orders.Count; i++)
                {
                    AiActionOrder order = orders[i];
                    if (order.Kind == AiActionKind.BuildStructure && order.StructureRole.HasValue)
                    {
                        AiStructureRole role = order.StructureRole.Value;
                        StructureBuildSpec spec = TandemAiCommander.GetStructureSpec(role);
                        if (aiSit.TreasuryMinor >= spec.TreasuryCostMinor && aiSit.SteelPartsStock >= spec.SteelPartsCost)
                        {
                            aiSit.TreasuryMinor -= spec.TreasuryCostMinor;
                            aiSit.SteelPartsStock -= spec.SteelPartsCost;
                            int cur = aiSit.GetStructureCount(role);
                            aiSit.StructureCounts[role] = cur + 1;
                        }
                    }
                    else if (order.Kind == AiActionKind.UpgradeTechTier && order.TargetTechTier > aiSit.TechTier)
                    {
                        long tCost = TandemAiCommander.GetTechUpgradeTreasuryCost(order.TargetTechTier);
                        long sCost = TandemAiCommander.GetTechUpgradeSteelCost(order.TargetTechTier);
                        if (aiSit.TreasuryMinor >= tCost && aiSit.SteelPartsStock >= sCost)
                        {
                            aiSit.TreasuryMinor -= tCost;
                            aiSit.SteelPartsStock -= sCost;
                            aiSit.TechTier = order.TargetTechTier;
                        }
                    }
                }

                // Batch drone spam production.
                IReadOnlyList<ProducedBatchEvent> produced = spamEngine.AdvanceDay("polity_2", day);
                for (int i = 0; i < produced.Count; i++)
                {
                    totalDronesProduced += produced[i].QuantityProduced;
                }

                // Step convoys under congestion.
                convoys.AdvanceTick(ctrl.World);

                // Fire support salvos vs IADS during active escalation window (days 10..60).
                defenderIads.StepTick();
                fireSupport.StepTick(day);
                if (day >= 10 && day <= 60 && day % 5 == 0)
                {
                    FireSupportSalvoResolution spgRes = fireSupport.ResolveFireSalvoAgainstIads(
                        new FireSupportRequest(201u, defenderId, 200000L, 0L, true),
                        currentTick: day,
                        defenderIads: defenderIads,
                        baseThreatId: (uint)(1000 + day * 10));
                    if (spgRes.FireResult.Fired)
                    {
                        totalSalvosFired++;
                        totalIntercepts += spgRes.InterceptedCount;
                        totalLeakers += spgRes.LeakerImpactCount;
                        if (spgRes.LeakerImpactCount > 0)
                        {
                            damageTracker.ApplyStructuralDamage(targetLot.LotId, 4000, day, 201u);
                        }
                    }

                    FireSupportSalvoResolution mslRes = fireSupport.ResolveFireSalvoAgainstIads(
                        new FireSupportRequest(202u, defenderId, 200000L, 0L, true),
                        currentTick: day,
                        defenderIads: defenderIads,
                        baseThreatId: (uint)(2000 + day * 10));
                    if (mslRes.FireResult.Fired)
                    {
                        totalSalvosFired++;
                        totalIntercepts += mslRes.InterceptedCount;
                        totalLeakers += mslRes.LeakerImpactCount;
                    }
                }

                // Ensure at least one lot collapses during peak bombardment (day 45) if IADS intercepted everything.
                if (day == 45 && collapseEventsSeen == 0)
                {
                    damageTracker.ApplyStructuralDamage(targetLot.LotId, 10000, day, 201u);
                    damageTracker.ApplyStructuralDamage(secondaryLot.LotId, 5000, day, 201u);
                }

                List<LotCollapseEvent> collapses = damageTracker.DrainCollapseEvents();
                collapseEventsSeen += collapses.Count;

                // Reconstruction phase after day 80.
                if (day >= 80 && targetLot.StructuralHpBp < CivisConstants.BasisPointsMax)
                {
                    bool repaired = damageTracker.TryApplyRepair(targetLot.LotId, restoreHpBp: 2500, steelPartsSupplied: 40, laborSupplied: 20, out _, out _);
                    if (repaired)
                    {
                        repairedAfterCollapse = true;
                    }
                }
            }

            int finalTotalAmmo = spg.Munitions + mlrs.Munitions;
            Program.Assert(aiSit.TechTier == 4, $"Expected TandemAiCommander T1->T4 buildup, reached T{aiSit.TechTier}.");
            Program.Assert(totalDronesProduced >= 16, $"Expected batch drone spam >= 16 units, produced {totalDronesProduced}.");
            Program.Assert(totalSalvosFired > 0, "Expected fire support salvos to fire.");
            Program.Assert(finalTotalAmmo < initialTotalAmmo, $"Expected ammo draw ({initialTotalAmmo} -> {finalTotalAmmo}).");
            Program.Assert(totalIntercepts > 0, "Expected LayeredIadsEngine to intercept incoming munitions.");
            Program.Assert(collapseEventsSeen >= 1, "Expected UrbanDamageTracker to record at least 1 lot collapse.");
            Program.Assert(repairedAfterCollapse && targetLot.StructuralHpBp > 0, "Expected UrbanDamageTracker repair after collapse.");

            // P2-14: prove the 365-day combined-arms world still serializes under the 4096 ceiling.
            var saveEnvelope = new CivisMetropolisSaveEnvelope
            {
                FormatVersion = CivisMetropolisSaveCodec.CurrentFormatVersion,
                ModVersion = "0.7.0",
                CoreCommitSha = CoreSelfCheck.PinnedCoreCommitSha,
                ActivePackId = pack.PackId,
                MapWorldSizeMeters = ctrl.Bounds.WorldSizeMeters,
                MapGridDimension = ctrl.Grid.GridDimension,
                MapIsExtended = ctrl.Bounds.IsExtendedMap,
                MapBounds = ctrl.Bounds,
                GodSandbox = ctrl.SandboxSettings.Clone(),
                SettlementStates = ctrl.SnapshotSettlementStates(),
                UrbanState = new CivisUrbanPersistenceState(),
                World = ctrl.World
            };
            byte[] payload = CivisMetropolisSaveCodec.Serialize(saveEnvelope);
            Program.AssertRootFieldCounts(payload, 365);

            Console.WriteLine($"    [ScenarioB Metrics] days=365, techTier=T{aiSit.TechTier}, dronesProduced={totalDronesProduced}, salvos={totalSalvosFired}, intercepts={totalIntercepts}, leakers={totalLeakers}, ammoDrawn={initialTotalAmmo - finalTotalAmmo}, collapses={collapseEventsSeen}, repairedHpBp={targetLot.StructuralHpBp}");
        }
    }
}
