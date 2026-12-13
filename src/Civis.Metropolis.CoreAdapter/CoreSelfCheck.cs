using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    public sealed class CoreSelfCheckItem
    {
        public string Name { get; }
        public bool Passed { get; }
        public string Detail { get; }

        public CoreSelfCheckItem(string name, bool passed, string detail)
        {
            Name = name;
            Passed = passed;
            Detail = detail ?? string.Empty;
        }
    }

    public sealed class CoreSelfCheckReport
    {
        public bool Passed { get; }
        public int ChecksPassed { get; }
        public int ChecksTotal { get; }
        public long ElapsedMs { get; }
        public string CoreAssemblyVersion { get; }
        public IReadOnlyList<CoreSelfCheckItem> Items { get; }
        public string SummaryLine { get; }

        public CoreSelfCheckReport(
            bool passed,
            int checksPassed,
            int checksTotal,
            long elapsedMs,
            string coreAssemblyVersion,
            IReadOnlyList<CoreSelfCheckItem> items)
        {
            Passed = passed;
            ChecksPassed = checksPassed;
            ChecksTotal = checksTotal;
            ElapsedMs = elapsedMs;
            CoreAssemblyVersion = coreAssemblyVersion;
            Items = items;
            SummaryLine = string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}/{2} checks, {3} ms, Wsii.Civis.Core {4})",
                passed ? "PASS" : "FAIL",
                checksPassed,
                checksTotal,
                elapsedMs,
                coreAssemblyVersion);
        }
    }

    /// <summary>
    /// Deterministic in-process verification of Wsii.Civis.Core subsystems
    /// (TileGrid, DiplomacyEngine, CivisLedger conservation, CivisStore FIFO, KeyedSerializer roundtrip).
    /// Safe to invoke during OnLoad() (zero Unity dependencies) and display in OnSettingsUI().
    /// </summary>
    public static class CoreSelfCheck
    {
        public const string PinnedCoreCommitSha = "0735aad18fa72212e6a0f4093c4cbd48eb1c0d59";
        public const string PinnedCoreShortSha = "0735aad";

        public static CoreSelfCheckReport RunAll()
        {
            var sw = Stopwatch.StartNew();
            var items = new List<CoreSelfCheckItem>(5)
            {
                RunCheck("TileGrid", CheckTileGrid),
                RunCheck("DiplomacyEngine", CheckDiplomacyEngine),
                RunCheck("CivisLedger", CheckCivisLedger),
                RunCheck("CivisInventoryFifo", CheckCivisInventoryFifo),
                RunCheck("KeyedSerializer", CheckKeyedSerializerRoundTrip)
            };
            sw.Stop();

            int passedCount = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Passed)
                {
                    passedCount++;
                }
            }

            string coreVer = typeof(CivisWorldState).Assembly.GetName().Version?.ToString() ?? "unknown";
            return new CoreSelfCheckReport(
                passedCount == items.Count,
                passedCount,
                items.Count,
                sw.ElapsedMilliseconds,
                coreVer,
                items.AsReadOnly());
        }

        private static CoreSelfCheckItem RunCheck(string name, Func<string> body)
        {
            try
            {
                string detail = body();
                return new CoreSelfCheckItem(name, true, detail);
            }
            catch (Exception ex)
            {
                return new CoreSelfCheckItem(name, false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static string CheckTileGrid()
        {
            MapBoundsSnapshot vanilla = MapBoundsSnapshot.FromWorldSize(8192f, 4096f, 16);
            TileGrid vanillaGrid = vanilla.CreateTileGrid(512f);
            if (vanillaGrid.GridDimension != 16 || Math.Abs(vanillaGrid.TileSizeMeters - 512f) > 0.01f)
            {
                throw new InvalidOperationException("Vanilla 8.192 km TileGrid dimension mismatch.");
            }

            MapBoundsSnapshot meridian = MapBoundsSnapshot.FromWorldSize(27648f, 13824f, 54);
            TileGrid meridianGrid = meridian.CreateTileGrid(512f);
            if (meridianGrid.GridDimension != 54 || !meridian.IsExtendedMap)
            {
                throw new InvalidOperationException("Meridian 27.648 km TileGrid dimension mismatch.");
            }

            var target = new TileCoord(42, 19);
            Vec3 center = meridianGrid.TileToWorldCenter(target);
            TileCoord roundTrip = meridianGrid.WorldToTile(center);
            if (!roundTrip.Equals(target))
            {
                throw new InvalidOperationException("TileGrid world/tile roundtrip failed.");
            }

            if (!TileGrid.AreAdjacent(new TileCoord(10, 10), new TileCoord(10, 11)))
            {
                throw new InvalidOperationException("TileGrid adjacency check failed.");
            }

            return "vanilla=16x16, meridian=54x54 roundtrip ok";
        }

        private static string CheckDiplomacyEngine()
        {
            var world = new CivisWorldState();
            world.WorldSizeMeters = 8192f;
            world.GridDimension = 16;

            var neighbor = new PolityState
            {
                PolityId = 1,
                Name = "Freeport Civic League",
                Type = PolityType.Lord,
                HqSiteId = 101,
                TreasuryMinor = 50000000,
                AggressionBp = 1800,
                Flags = PolityFlags.AiEnabled | PolityFlags.TradeEnabled
            };
            neighbor.OwnedTiles.Add(new TileCoord(3, 3));
            world.Polities[1] = neighbor;
            world.Ledger.Post("polity:1", "cash", "opening_equity", neighbor.TreasuryMinor, "selfcheck_genesis", 0);

            world.CurrentTick = CivisConstants.DiplomacyCadenceTicks;
            DiplomacyTickSummary summary = DiplomacyEngine.AdvanceDay(world, world.GetTileGrid());
            DiplomaticRelationState rel = world.GetOrCreateRelation(0, 1);

            if (summary.RelationsEvaluated < 1)
            {
                throw new InvalidOperationException("DiplomacyEngine evaluated 0 relations.");
            }

            if (rel.State == DiplomaticState.ActiveConflict)
            {
                throw new InvalidOperationException("Neutral neighbor unexpectedly entered ActiveConflict.");
            }

            return "relations=" + summary.RelationsEvaluated + ", state=" + rel.State;
        }

        private static string CheckCivisLedger()
        {
            var ledger = new CivisLedger();
            ledger.Post("polity:0", "cash", "opening_equity", 1000000L, "seed", 0);
            ledger.Post("polity:0", "inventory", "cash", 250000L, "procure_fuel", 1);
            ledger.Post("polity:0", "expense", "cash", 50000L, "upkeep", 2);

            List<string> problems = ledger.CheckBalanced();
            if (problems.Count != 0)
            {
                throw new InvalidOperationException("Ledger unbalanced: " + string.Join("; ", problems));
            }

            ledger.AssertInvariants();
            if (ledger.Balance("polity:0", "cash") != 700000L)
            {
                throw new InvalidOperationException("Unexpected cash balance after double-entry postings.");
            }

            bool rejectedOverdraft = false;
            try
            {
                ledger.Post("polity:0", "expense", "cash", 9999999L, "overdraft", 3);
            }
            catch (LedgerException)
            {
                rejectedOverdraft = true;
            }

            if (!rejectedOverdraft)
            {
                throw new InvalidOperationException("Ledger failed to reject negative asset balance.");
            }

            return "zero-sum balanced, cash=700000, overdraft rejected";
        }

        private static string CheckCivisInventoryFifo()
        {
            var store = new CivisStore(CivisGoodsCatalog.CreateDefault());
            store.Add("polity:0", "site:100", "site:100", "fuel", 10, 400, receiptTick: 1);
            store.Add("polity:0", "site:100", "site:100", "fuel", 10, 600, receiptTick: 5);

            CivisConsumeResult consumed = store.Consume("fuel", 15, ownerId: "polity:0", locationId: "site:100");
            long expectedCost = 10L * 400L + 5L * 600L;
            if (consumed.CostMinor != expectedCost)
            {
                throw new InvalidOperationException(
                    "FIFO consume cost mismatch: expected=" + expectedCost + ", got=" + consumed.CostMinor);
            }

            long remaining = store.Available("fuel", ownerId: "polity:0", locationId: "site:100");
            if (remaining != 5L)
            {
                throw new InvalidOperationException("FIFO remaining quantity mismatch: expected=5, got=" + remaining);
            }

            return "fifo_cost=" + consumed.CostMinor + ", remaining=" + remaining;
        }

        private static string CheckKeyedSerializerRoundTrip()
        {
            var world = new CivisWorldState
            {
                CityId = "selfcheck-city",
                CurrentTick = 480,
                WorldSizeMeters = 27648f,
                GridDimension = 54
            };

            string before = KeyedSerializer.WorldChecksum(world);
            string afterStrict = KeyedSerializer.StrictRoundTripChecksum(world);
            if (!KeyedSerializer.ChecksumsMatch(before, afterStrict))
            {
                throw new InvalidOperationException("KeyedSerializer.StrictRoundTripChecksum mismatch.");
            }

            var envelope = new CivisMetropolisSaveEnvelope
            {
                ModVersion = "0.1.0",
                CoreCommitSha = PinnedCoreCommitSha,
                ActivePackId = "modern-default",
                MapWorldSizeMeters = 27648f,
                MapGridDimension = 54,
                MapIsExtended = true,
                World = world
            };

            byte[] payload = CivisMetropolisSaveCodec.Serialize(envelope);
            CivisMetropolisSaveEnvelope restored = CivisMetropolisSaveCodec.Deserialize(
                payload,
                CivisSaveLoadOptions.StrictTest());

            if (!KeyedSerializer.ChecksumsMatch(before, restored.WorldChecksum))
            {
                throw new InvalidOperationException("CivisMetropolisSaveCodec roundtrip checksum mismatch.");
            }

            return "checksum=" + before.Substring(0, Math.Min(12, before.Length)) + " (" + payload.Length + " B)";
        }
    }
}
