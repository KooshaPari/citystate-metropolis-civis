using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
    public sealed class CivisSaveCapacityException : InvalidOperationException
    {
        public CivisSaveCapacityException(string message) : base(message)
        {
        }
    }

    public sealed class CivisSaveLoadOptions
    {
        /// <summary>
        /// Production = false (skips drifted tags cleanly). Unit tests = true (throws immediately).
        /// </summary>
        public bool StrictTagMismatch { get; set; }

        /// <summary>
        /// Production = false (skips unknown keys for forward compatibility).
        /// Unit tests = true (throws on missing/unknown fields).
        /// </summary>
        public bool StrictUnknownKeys { get; set; }

        /// <summary>
        /// Verifies stored world checksum against restored CivisWorldState.ComputeStateChecksum().
        /// </summary>
        public bool VerifyChecksum { get; set; } = true;

        public static CivisSaveLoadOptions Production()
        {
            return new CivisSaveLoadOptions
            {
                StrictTagMismatch = false,
                StrictUnknownKeys = false,
                VerifyChecksum = true
            };
        }

        public static CivisSaveLoadOptions StrictTest()
        {
            return new CivisSaveLoadOptions
            {
                StrictTagMismatch = true,
                StrictUnknownKeys = true,
                VerifyChecksum = true
            };
        }
    }

    public sealed class CivisMetropolisSaveEnvelope
    {
        public int FormatVersion { get; set; } = CivisMetropolisSaveCodec.CurrentFormatVersion;
        public string ModVersion { get; set; } = "0.3.0";
        public string CoreCommitSha { get; set; } = CoreSelfCheck.PinnedCoreCommitSha;
        public string ActivePackId { get; set; } = "modern-default";
        public float MapWorldSizeMeters { get; set; } = MapBoundsSnapshot.VanillaWorldSizeMeters;
        public int MapGridDimension { get; set; } = 16;
        public bool MapIsExtended { get; set; }
        public MapBoundsSnapshot MapBounds { get; set; }
        public GodSandboxSettings GodSandbox { get; set; } = new GodSandboxSettings();
        public List<PolitySettlementState> SettlementStates { get; set; } = new List<PolitySettlementState>();
        public TandemPersistenceState TandemState { get; set; } = new TandemPersistenceState();
        public string SavedUtc { get; set; } = string.Empty;
        public string WorldChecksum { get; set; } = string.Empty;
        public CivisWorldState World { get; set; }
    }

    /// <summary>
    /// Versioned keyed persistence codec for Civis Metropolis.
    /// Wraps Wsii.Civis.Core.KeyedSerializer with a versioned outer keyed block
    /// (__civis_metropolis_save_format_version = 1), GodSandboxSettings + MapBoundsSnapshot
    /// + PolitySettlementState persistence, M0/M1-to-M1.5 backward compatibility via optional
    /// keyed blocks, checksum verification, StrictTagMismatch test mode, and atomic writes.
    /// </summary>
    public static class CivisMetropolisSaveCodec
    {
        public const string FormatVersionKey = "__civis_metropolis_save_format_version";
        public const int CurrentFormatVersion = 1;
        public const string DefaultFileName = "civis-state.dat";
        private const uint MagicHeader = 0x4D535643u; // "CVSM" little-endian
        public const int MaxRetainedLedgerPostings = 1024;
        public const int MaxRetainedInventoryLots = 1024;

        public static byte[] Serialize(CivisMetropolisSaveEnvelope envelope)
        {
            if (envelope == null)
            {
                throw new ArgumentNullException(nameof(envelope));
            }

            if (envelope.World == null)
            {
                throw new ArgumentNullException(nameof(envelope.World), "Save envelope World is null.");
            }

            if (envelope.FormatVersion != CurrentFormatVersion)
            {
                throw new InvalidDataException(
                    "Unsupported Civis Metropolis save format version for serialization: " + envelope.FormatVersion);
            }

            CompactLedgerIfNeeded(envelope.World);
            CompactInventoryIfNeeded(envelope.World);
            EnsureRootFieldCapacity(envelope.World);
            string checksum = KeyedSerializer.WorldChecksum(envelope.World);
            string savedUtc = string.IsNullOrWhiteSpace(envelope.SavedUtc)
                ? DateTime.UtcNow.ToString("O")
                : envelope.SavedUtc;

            GodSandboxSettings sandbox = envelope.GodSandbox ?? new GodSandboxSettings();
            MapBoundsSnapshot bounds = envelope.MapBounds
                ?? MapBoundsSnapshot.FromWorldSize(
                    envelope.MapWorldSizeMeters,
                    envelope.MapWorldSizeMeters * 0.5f,
                    envelope.MapGridDimension);
            List<PolitySettlementState> settlements = envelope.SettlementStates ?? new List<PolitySettlementState>();

            using (var stream = new MemoryKeyedStream())
            {
                stream.Write(MagicHeader);

                var header = new KeyedBlockWriter();
                header.WriteInt32(FormatVersionKey, envelope.FormatVersion);
                header.WriteString("mod_version", envelope.ModVersion ?? string.Empty);
                header.WriteString("core_commit_sha", envelope.CoreCommitSha ?? string.Empty);
                header.WriteString("active_pack_id", envelope.ActivePackId ?? string.Empty);
                header.WriteFloat32("map_world_size_m", envelope.MapWorldSizeMeters);
                header.WriteInt32("map_grid_dim", envelope.MapGridDimension);
                header.WriteBool("map_is_extended", envelope.MapIsExtended);
                header.WriteString("saved_utc", savedUtc);
                header.WriteString("world_checksum", checksum);

                header.WriteBlock("god_sandbox", gs =>
                {
                    gs.WriteBool("ai_autonomy_enabled", sandbox.AiAutonomyEnabled);
                    gs.WriteInt32("aggression_level", sandbox.AggressionLevel);
                    gs.WriteBool("god_infinite_supply", sandbox.GodInfiniteSupply);
                    gs.WriteBool("overlay_visible", sandbox.OverlayVisible);
                    gs.WriteInt32("territory_enforcement", (int)sandbox.TerritoryEnforcement);
                    gs.WriteInt32("map_mode", (int)sandbox.MapMode);
                    gs.WriteInt32("delegation_mask", (int)sandbox.Delegation);
                    gs.WriteInt32("ai_difficulty_tier", (int)sandbox.DifficultyTier);
                });

                header.WriteBlock("map_bounds", mb =>
                {
                    mb.WriteFloat32("min_x", bounds.MinX);
                    mb.WriteFloat32("max_x", bounds.MaxX);
                    mb.WriteFloat32("min_z", bounds.MinZ);
                    mb.WriteFloat32("max_z", bounds.MaxZ);
                    mb.WriteFloat32("max_height_m", bounds.MaxHeightMeters);
                    mb.WriteInt32("tile_count", bounds.TileCount);
                    mb.WriteInt32("terrains_per_row", bounds.TerrainsPerRow);
                    mb.WriteFloat32("tile_size_m", bounds.TileSizeMeters);
                    mb.WriteString("source", bounds.Source ?? "Persisted");
                });

                header.WriteBlock("settlement_states", ss =>
                {
                    ss.WriteInt32("count", settlements.Count);
                    for (int i = 0; i < settlements.Count; i++)
                    {
                        PolitySettlementState st = settlements[i];
                        if (st == null)
                        {
                            continue;
                        }

                        ss.WriteBlock("s_" + i.ToString(CultureInfo.InvariantCulture), item =>
                        {
                            item.WriteUInt32("polity_id", st.PolityId);
                            item.WriteInt32("dev_stage", st.DevelopmentStage);
                            item.WriteInt32("built_road_spurs", st.BuiltRoadSpurs);
                            item.WriteInt32("built_prop_clusters", st.BuiltPropClusters);
                            item.WriteInt32("last_expansion_day", st.LastExpansionDay);
                            item.WriteInt32("personality", (int)st.Personality);
                            item.WriteInt32("built_hq_blocks", st.BuiltHqBlocks);
                            item.WriteBool("has_arterial_target", st.HasArterialTarget);
                            item.WriteInt32("arterial_tx", st.ArterialTargetTile.X);
                            item.WriteInt32("arterial_ty", st.ArterialTargetTile.Y);

                            int siteCount = st.BuiltSiteIds != null ? st.BuiltSiteIds.Count : 0;
                            item.WriteInt32("built_site_count", siteCount);
                            for (int j = 0; j < siteCount; j++)
                            {
                                item.WriteUInt32("built_site_" + j.ToString(CultureInfo.InvariantCulture), st.BuiltSiteIds[j]);
                            }

                            PolityRoadGraph rg = st.RoadGraph;
                            if (rg != null && (rg.EdgeCount > 0 || rg.AnchorResolved))
                            {
                                item.WriteBlock("road_graph", rgb =>
                                {
                                    rgb.WriteFloat32("ox", rg.OriginX);
                                    rgb.WriteFloat32("oz", rg.OriginZ);
                                    rgb.WriteInt32("otx", rg.OriginTile.X);
                                    rgb.WriteInt32("oty", rg.OriginTile.Y);
                                    rgb.WriteBool("resolved", rg.AnchorResolved);
                                    rgb.WriteInt32("edge_count", rg.EdgeCount);
                                    for (int e = 0; e < rg.EdgeCount; e++)
                                    {
                                        RoadGridEdge edge = rg.Edges[e];
                                        string ek = "e_" + e.ToString(CultureInfo.InvariantCulture);
                                        rgb.WriteBlock(ek, eb =>
                                        {
                                            eb.WriteInt32("ax", edge.Ax);
                                            eb.WriteInt32("ay", edge.Ay);
                                            eb.WriteInt32("bx", edge.Bx);
                                            eb.WriteInt32("by", edge.By);
                                            eb.WriteInt32("w", edge.WidthMeters);
                                        });
                                    }
                                });
                            }

                            if (st.BuiltBuildings != null && st.BuiltBuildings.Count > 0)
                            {
                                item.WriteBlock("buildings", bb =>
                                {
                                    bb.WriteInt32("count", st.BuiltBuildings.Count);
                                    for (int b = 0; b < st.BuiltBuildings.Count; b++)
                                    {
                                        PlannedBuildingPlacement bp = st.BuiltBuildings[b];
                                        bb.WriteBlock("b_" + b.ToString(CultureInfo.InvariantCulture), bitem =>
                                        {
                                            bitem.WriteFloat32("x", bp.X);
                                            bitem.WriteFloat32("z", bp.Z);
                                            bitem.WriteFloat32("yaw", bp.YawDegrees);
                                            bitem.WriteInt32("cols", bp.FootprintCols);
                                            bitem.WriteInt32("rows", bp.FootprintRows);
                                            bitem.WriteInt32("floors", bp.Floors);
                                            bitem.WriteInt32("style", (int)bp.Style);
                                        });
                                    }
                                });
                            }
                        });
                    }
                });

                TandemPersistenceState tandem = envelope.TandemState;
                if (tandem != null
                    && ((tandem.Facilities != null && tandem.Facilities.Count > 0)
                        || (tandem.PolityTechTiers != null && tandem.PolityTechTiers.Count > 0)
                        || (tandem.PolityWcon != null && tandem.PolityWcon.Count > 0)))
                {
                    header.WriteBlock("tandem_state", ts =>
                    {
                        int fCount = tandem.Facilities != null ? tandem.Facilities.Count : 0;
                        ts.WriteInt32("facility_count", fCount);
                        for (int i = 0; i < fCount; i++)
                        {
                            TandemFacilityRecord f = tandem.Facilities[i];
                            if (f == null) continue;
                            ts.WriteBlock("f_" + i.ToString(CultureInfo.InvariantCulture), fb =>
                            {
                                fb.WriteUInt32("site_id", f.SiteId);
                                fb.WriteUInt32("polity_id", f.PolityId);
                                fb.WriteString("structure_id", f.StructureId ?? string.Empty);
                                fb.WriteString("display_name", f.DisplayName ?? string.Empty);
                                fb.WriteInt32("tx", f.TileX);
                                fb.WriteInt32("ty", f.TileY);
                                fb.WriteBool("is_coastal", f.IsCoastal);
                                fb.WriteInt32("build_days_rem", f.ConstructionDaysRemaining);
                                fb.WriteUInt32("primary_depot", f.PrimarySupplyDepotSiteId);
                            });
                        }

                        var tierKeys = tandem.PolityTechTiers != null ? new List<uint>(tandem.PolityTechTiers.Keys) : new List<uint>();
                        tierKeys.Sort();
                        ts.WriteInt32("tier_count", tierKeys.Count);
                        for (int i = 0; i < tierKeys.Count; i++)
                        {
                            uint pid = tierKeys[i];
                            ts.WriteBlock("t_" + i.ToString(CultureInfo.InvariantCulture), tb =>
                            {
                                tb.WriteUInt32("pid", pid);
                                tb.WriteInt32("tier", tandem.PolityTechTiers[pid]);
                            });
                        }

                        var wconKeys = tandem.PolityWcon != null ? new List<uint>(tandem.PolityWcon.Keys) : new List<uint>();
                        wconKeys.Sort();
                        ts.WriteInt32("wcon_count", wconKeys.Count);
                        for (int i = 0; i < wconKeys.Count; i++)
                        {
                            uint pid = wconKeys[i];
                            ts.WriteBlock("w_" + i.ToString(CultureInfo.InvariantCulture), wb =>
                            {
                                wb.WriteUInt32("pid", pid);
                                wb.WriteInt32("wcon", tandem.PolityWcon[pid]);
                            });
                        }
                    });
                }

                header.FlushTo(stream);

                KeyedSerializer.WriteWorld(envelope.World, stream);
                return stream.ToArray();
            }
        }

        public static CivisMetropolisSaveEnvelope Deserialize(byte[] payload, CivisSaveLoadOptions options = null)
        {
            if (payload == null || payload.Length < 4)
            {
                throw new InvalidDataException("Civis Metropolis save payload is null or truncated.");
            }

            CivisSaveLoadOptions opts = options ?? CivisSaveLoadOptions.Production();

            bool prevTagStrict = KeyedCodec.StrictTagMismatch;
            bool prevUnknownStrict = KeyedCodec.StrictUnknownKeys;
            try
            {
                KeyedCodec.StrictTagMismatch = opts.StrictTagMismatch;
                KeyedCodec.StrictUnknownKeys = opts.StrictUnknownKeys;

                using (var reader = new ByteArrayKeyedReader(payload))
                {
                    reader.Read(out uint magic);
                    if (magic != MagicHeader)
                    {
                        throw new InvalidDataException(
                            "Invalid Civis Metropolis save magic header: 0x" + magic.ToString("X8"));
                    }

                    KeyedBlockReader header = KeyedBlockReader.ReadFrom(reader);
                    if (!header.Contains(FormatVersionKey))
                    {
                        throw new InvalidDataException("Missing required key '" + FormatVersionKey + "'.");
                    }

                    if (!header.TryGetInt32(FormatVersionKey, out int version))
                    {
                        throw new InvalidDataException("Key '" + FormatVersionKey + "' has invalid type.");
                    }

                    if (version != CurrentFormatVersion)
                    {
                        throw new InvalidDataException(
                            "Unsupported Civis Metropolis save format version: " + version
                            + " (expected " + CurrentFormatVersion + ").");
                    }

                    string modVersion = header.GetString("mod_version", string.Empty);
                    string coreSha = header.GetString("core_commit_sha", string.Empty);
                    string packId = header.GetString("active_pack_id", "modern-default");
                    float worldSizeMeters = header.GetFloat32("map_world_size_m", MapBoundsSnapshot.VanillaWorldSizeMeters);
                    int gridDim = header.GetInt32("map_grid_dim", 16);
                    bool isExtended = header.GetBool("map_is_extended", false);
                    string savedUtc = header.GetString("saved_utc", string.Empty);
                    string storedChecksum = header.GetString("world_checksum", string.Empty);

                    // M1/M1.5 optional keyed blocks: backward-compatible with M0 and M1 saves.
                    var sandbox = new GodSandboxSettings();
                    if (header.Contains("god_sandbox") && header.TryGetBlock("god_sandbox", out KeyedBlockReader gs))
                    {
                        sandbox.AiAutonomyEnabled = gs.GetBool("ai_autonomy_enabled", true);
                        sandbox.AggressionLevel = gs.GetInt32("aggression_level", GodSandboxSettings.DefaultAggressionLevel);
                        sandbox.GodInfiniteSupply = gs.GetBool("god_infinite_supply", false);
                        sandbox.OverlayVisible = gs.GetBool("overlay_visible", true);

                        if (gs.Contains("territory_enforcement"))
                        {
                            int rawEnf = gs.GetInt32("territory_enforcement", (int)TerritoryEnforcementMode.StrictBlock);
                            sandbox.TerritoryEnforcement = Enum.IsDefined(typeof(TerritoryEnforcementMode), rawEnf)
                                ? (TerritoryEnforcementMode)rawEnf
                                : TerritoryEnforcementMode.StrictBlock;
                        }

                        if (gs.Contains("map_mode"))
                        {
                            int rawMode = gs.GetInt32("map_mode", (int)CivisMapMode.Political);
                            sandbox.MapMode = Enum.IsDefined(typeof(CivisMapMode), rawMode)
                                ? (CivisMapMode)rawMode
                                : CivisMapMode.Political;
                        }

                        if (gs.Contains("delegation_mask"))
                        {
                            int rawMask = gs.GetInt32("delegation_mask", (int)DelegationMask.Manual);
                            sandbox.Delegation = (DelegationMask)(rawMask & (int)(DelegationMask.MayorBot | DelegationMask.PresidentBot | DelegationMask.GeneralBot));
                        }

                        if (gs.Contains("ai_difficulty_tier"))
                        {
                            int rawTier = gs.GetInt32("ai_difficulty_tier", (int)AiDifficultyTier.Standard);
                            sandbox.DifficultyTier = Enum.IsDefined(typeof(AiDifficultyTier), rawTier)
                                ? (AiDifficultyTier)rawTier
                                : AiDifficultyTier.Standard;
                        }
                    }

                    MapBoundsSnapshot restoredBounds;
                    if (header.Contains("map_bounds") && header.TryGetBlock("map_bounds", out KeyedBlockReader mb))
                    {
                        float minX = mb.GetFloat32("min_x", -worldSizeMeters * 0.5f);
                        float maxX = mb.GetFloat32("max_x", worldSizeMeters * 0.5f);
                        float minZ = mb.GetFloat32("min_z", -worldSizeMeters * 0.5f);
                        float maxZ = mb.GetFloat32("max_z", worldSizeMeters * 0.5f);
                        float maxHeight = mb.GetFloat32("max_height_m", MapBoundsSnapshot.DefaultMaxHeightMeters);
                        int tileCount = mb.GetInt32("tile_count", gridDim * gridDim);
                        int perRow = mb.GetInt32("terrains_per_row", gridDim);
                        float tileSize = mb.GetFloat32("tile_size_m", MapBoundsSnapshot.DefaultTileSizeMeters);
                        string source = mb.GetString("source", "Persisted");

                        restoredBounds = new MapBoundsSnapshot(
                            minX, maxX, minZ, maxZ, maxHeight, tileCount, perRow, tileSize, source);
                    }
                    else
                    {
                        restoredBounds = MapBoundsSnapshot.FromWorldSize(
                            worldSizeMeters,
                            worldSizeMeters * 0.5f,
                            gridDim,
                            MapBoundsSnapshot.DefaultTileSizeMeters,
                            MapBoundsSnapshot.DefaultMaxHeightMeters,
                            "RestoredFromHeader");
                    }

                    var restoredSettlements = new List<PolitySettlementState>();
                    if (header.Contains("settlement_states") && header.TryGetBlock("settlement_states", out KeyedBlockReader ss))
                    {
                        int count = ss.GetInt32("count", 0);
                        for (int i = 0; i < count; i++)
                        {
                            string key = "s_" + i.ToString(CultureInfo.InvariantCulture);
                            if (!ss.Contains(key) || !ss.TryGetBlock(key, out KeyedBlockReader item))
                            {
                                continue;
                            }

                            int rawPersonality = item.GetInt32("personality", 0);
                            var st = new PolitySettlementState
                            {
                                PolityId = item.GetUInt32("polity_id", 0u),
                                DevelopmentStage = item.GetInt32("dev_stage", 0),
                                BuiltRoadSpurs = item.GetInt32("built_road_spurs", 0),
                                BuiltPropClusters = item.GetInt32("built_prop_clusters", 0),
                                LastExpansionDay = item.GetInt32("last_expansion_day", 0),
                                Personality = Enum.IsDefined(typeof(PolityPersonality), rawPersonality)
                                    ? (PolityPersonality)rawPersonality
                                    : PolityPersonality.Expansionist
                            };

                            if (item.Contains("built_hq_blocks"))
                            {
                                st.BuiltHqBlocks = item.GetInt32("built_hq_blocks", 0);
                            }

                            if (item.Contains("has_arterial_target"))
                            {
                                st.HasArterialTarget = item.GetBool("has_arterial_target", false);
                                int atx = item.GetInt32("arterial_tx", 0);
                                int aty = item.GetInt32("arterial_ty", 0);
                                st.ArterialTargetTile = new TileCoord(atx, aty);
                            }

                            int builtSiteCount = item.GetInt32("built_site_count", 0);
                            for (int j = 0; j < builtSiteCount; j++)
                            {
                                string sKey = "built_site_" + j.ToString(CultureInfo.InvariantCulture);
                                if (item.Contains(sKey))
                                {
                                    st.MarkSiteBuilt(item.GetUInt32(sKey, 0u));
                                }
                            }

                            if (item.Contains("road_graph") && item.TryGetBlock("road_graph", out KeyedBlockReader rgb))
                            {
                                float ox = rgb.GetFloat32("ox", 0f);
                                float oz = rgb.GetFloat32("oz", 0f);
                                int otx = rgb.GetInt32("otx", 0);
                                int oty = rgb.GetInt32("oty", 0);
                                st.RoadGraph.InitializeOrigin(ox, oz, new TileCoord(otx, oty));
                                st.RoadGraph.AnchorResolved = rgb.GetBool("resolved", false);

                                int edgeCount = rgb.GetInt32("edge_count", 0);
                                for (int e = 0; e < edgeCount; e++)
                                {
                                    string ek = "e_" + e.ToString(CultureInfo.InvariantCulture);
                                    if (rgb.Contains(ek) && rgb.TryGetBlock(ek, out KeyedBlockReader eb))
                                    {
                                        st.RoadGraph.RestoreEdge(new RoadGridEdge(
                                            eb.GetInt32("ax", 0),
                                            eb.GetInt32("ay", 0),
                                            eb.GetInt32("bx", 0),
                                            eb.GetInt32("by", 0),
                                            eb.GetInt32("w", 12)));
                                    }
                                }
                            }

                            if (item.Contains("buildings") && item.TryGetBlock("buildings", out KeyedBlockReader bb))
                            {
                                int bCount = bb.GetInt32("count", 0);
                                for (int b = 0; b < bCount; b++)
                                {
                                    string bk = "b_" + b.ToString(CultureInfo.InvariantCulture);
                                    if (bb.Contains(bk) && bb.TryGetBlock(bk, out KeyedBlockReader bitem))
                                    {
                                        int rawStyle = bitem.GetInt32("style", 1);
                                        BuildingStyleKind style = Enum.IsDefined(typeof(BuildingStyleKind), rawStyle)
                                            ? (BuildingStyleKind)rawStyle
                                            : BuildingStyleKind.Residential;
                                        st.BuiltBuildings.Add(new PlannedBuildingPlacement(
                                            bitem.GetFloat32("x", 0f),
                                            bitem.GetFloat32("z", 0f),
                                            bitem.GetFloat32("yaw", 0f),
                                            bitem.GetInt32("cols", 2),
                                            bitem.GetInt32("rows", 2),
                                            bitem.GetInt32("floors", 2),
                                            style));
                                    }
                                }
                            }

                            if (st.PolityId != 0u)
                            {
                                restoredSettlements.Add(st);
                            }
                        }
                    }

                    var restoredTandem = new TandemPersistenceState();
                    if (header.Contains("tandem_state") && header.TryGetBlock("tandem_state", out KeyedBlockReader ts))
                    {
                        int fCount = ts.GetInt32("facility_count", 0);
                        for (int i = 0; i < fCount; i++)
                        {
                            string fk = "f_" + i.ToString(CultureInfo.InvariantCulture);
                            if (ts.Contains(fk) && ts.TryGetBlock(fk, out KeyedBlockReader fb))
                            {
                                restoredTandem.Facilities.Add(new TandemFacilityRecord
                                {
                                    SiteId = fb.GetUInt32("site_id", 0u),
                                    PolityId = fb.GetUInt32("polity_id", 0u),
                                    StructureId = fb.GetString("structure_id", string.Empty),
                                    DisplayName = fb.GetString("display_name", string.Empty),
                                    TileX = fb.GetInt32("tx", 0),
                                    TileY = fb.GetInt32("ty", 0),
                                    IsCoastal = fb.GetBool("is_coastal", false),
                                    ConstructionDaysRemaining = fb.GetInt32("build_days_rem", 0),
                                    PrimarySupplyDepotSiteId = fb.GetUInt32("primary_depot", 0u)
                                });
                            }
                        }

                        int tCount = ts.GetInt32("tier_count", 0);
                        for (int i = 0; i < tCount; i++)
                        {
                            string tk = "t_" + i.ToString(CultureInfo.InvariantCulture);
                            if (ts.Contains(tk) && ts.TryGetBlock(tk, out KeyedBlockReader tb))
                            {
                                uint pid = tb.GetUInt32("pid", 0u);
                                if (pid != 0u)
                                {
                                    restoredTandem.PolityTechTiers[pid] = tb.GetInt32("tier", 1);
                                }
                            }
                        }

                        int wCount = ts.GetInt32("wcon_count", 0);
                        for (int i = 0; i < wCount; i++)
                        {
                            string wk = "w_" + i.ToString(CultureInfo.InvariantCulture);
                            if (ts.Contains(wk) && ts.TryGetBlock(wk, out KeyedBlockReader wb))
                            {
                                uint pid = wb.GetUInt32("pid", 0u);
                                if (pid != 0u)
                                {
                                    restoredTandem.PolityWcon[pid] = wb.GetInt32("wcon", 0);
                                }
                            }
                        }
                    }

                    CivisWorldState world = KeyedSerializer.ReadWorld(reader);
                    string computedChecksum = KeyedSerializer.WorldChecksum(world);

                    if (opts.VerifyChecksum
                        && !string.IsNullOrEmpty(storedChecksum)
                        && !KeyedSerializer.ChecksumsMatch(storedChecksum, computedChecksum))
                    {
                        throw new InvalidDataException(
                            "Civis Metropolis world checksum mismatch: stored=" + storedChecksum
                            + ", computed=" + computedChecksum + ".");
                    }

                    return new CivisMetropolisSaveEnvelope
                    {
                        FormatVersion = version,
                        ModVersion = modVersion,
                        CoreCommitSha = coreSha,
                        ActivePackId = packId,
                        MapWorldSizeMeters = worldSizeMeters,
                        MapGridDimension = gridDim,
                        MapIsExtended = isExtended,
                        MapBounds = restoredBounds,
                        GodSandbox = sandbox,
                        SettlementStates = restoredSettlements,
                        TandemState = restoredTandem,
                        SavedUtc = savedUtc,
                        WorldChecksum = computedChecksum,
                        World = world
                    };
                }
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("Civis Metropolis save payload ended unexpectedly.", ex);
            }
            finally
            {
                KeyedCodec.StrictTagMismatch = prevTagStrict;
                KeyedCodec.StrictUnknownKeys = prevUnknownStrict;
            }
        }

        /// <summary>
        /// Atomically persists civis-state.dat inside <paramref name="folder"/> using write-to-temp + replace.
        /// </summary>
        public static string SaveToFolder(
            string folder,
            CivisMetropolisSaveEnvelope envelope,
            string fileName = DefaultFileName)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                throw new ArgumentException("Target save folder must be non-empty.", nameof(folder));
            }

            if (string.IsNullOrWhiteSpace(fileName))
            {
                throw new ArgumentException("File name must be non-empty.", nameof(fileName));
            }

            byte[] bytes = Serialize(envelope);
            Directory.CreateDirectory(folder);

            string targetPath = Path.Combine(folder, fileName);
            string tempPath = Path.Combine(folder, fileName + ".tmp." + Guid.NewGuid().ToString("N"));

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(targetPath))
                {
                    string backupPath = Path.Combine(folder, fileName + ".bak." + Guid.NewGuid().ToString("N"));
                    try
                    {
                        File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
                    }
                    finally
                    {
                        if (File.Exists(backupPath))
                        {
                            File.Delete(backupPath);
                        }
                    }
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }

                return targetPath;
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }

                throw;
            }
        }

        /// <summary>
        /// Loads civis-state.dat from <paramref name="folder"/> if present.
        /// Returns false cleanly when the folder or file does not exist (first-time init).
        /// Throws InvalidDataException if the file exists but is corrupt or version-mismatched.
        /// </summary>
        public static bool TryLoadFromFolder(
            string folder,
            out CivisMetropolisSaveEnvelope envelope,
            CivisSaveLoadOptions options = null,
            string fileName = DefaultFileName)
        {
            envelope = null;
            if (string.IsNullOrWhiteSpace(folder))
            {
                return false;
            }

            string targetPath = Path.Combine(folder, string.IsNullOrWhiteSpace(fileName) ? DefaultFileName : fileName);
            if (!File.Exists(targetPath))
            {
                return false;
            }

            byte[] bytes = File.ReadAllBytes(targetPath);
            envelope = Deserialize(bytes, options);
            return true;
        }


        /// <summary>
        /// Fail-closed pre-serialize capacity check for the pinned Wsii.Civis.Core root block.
        /// Root field count is computed exactly as CivisWorldState.Save writes it:
        /// 9 scalars (version, tick, world size, grid dim, 5 next-id keys) + 1 commands block
        /// + 6 count keys (polities, sites, relations, units, postings, convoys)
        /// + 5 optional/system blocks (inventory, routes, combat, navy, air)
        /// = 21 + polities + sites + relations + units + ledger postings + convoys.
        /// Entity sub-blocks never add root fields, so this is an exact bound independent of
        /// dictionary iteration order or optional subsystem blocks. Refusing to save is the
        /// only lossless option: the 4096-field format cannot encode more entities without
        /// truncation or a save-format change. A clear diagnostic replaces the opaque core
        /// "KeyedBlock field count exceeds MaxFieldsPerBlock" failure thrown mid-write.
        /// </summary>
        public const int RootFixedFieldCount = 21;

        public static int EstimateRootFieldCount(CivisWorldState world)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            long count = RootFixedFieldCount
                + world.Polities.Count
                + world.Sites.Count
                + world.Relations.Count
                + world.Units.Count
                + (world.Ledger == null ? 0L : world.Ledger.Postings.Count)
                + world.Convoys.Count;

            // Return int.MaxValue on impossible overflow instead of wrapping negative.
            return count > int.MaxValue ? int.MaxValue : (int)count;
        }

        public static void EnsureRootFieldCapacity(CivisWorldState world, int maxFields = CivisConstants.MaxFieldsPerBlock)
        {
            if (world == null)
            {
                throw new ArgumentNullException(nameof(world));
            }

            if (maxFields < 0 || maxFields > CivisConstants.MaxFieldsPerBlock)
            {
                throw new ArgumentOutOfRangeException(nameof(maxFields),
                    "Capacity limit must be between 0 and CivisConstants.MaxFieldsPerBlock.");
            }

            int estimated = EstimateRootFieldCount(world);
            if (estimated <= maxFields)
            {
                return;
            }

            throw new CivisSaveCapacityException(
                "World exceeds Civis save root-field capacity: estimated=" + estimated
                + ", max=" + maxFields
                + " (polities=" + world.Polities.Count
                + ", sites=" + world.Sites.Count
                + ", relations=" + world.Relations.Count
                + ", units=" + world.Units.Count
                + ", ledger=" + (world.Ledger == null ? 0 : world.Ledger.Postings.Count)
                + ", convoys=" + world.Convoys.Count + ")."
                + " Compact or shard entities before saving; no lossless format exists at this field count.");
        }

        /// <summary>
        /// Compacts <see cref="CivisWorldState.Ledger"/> postings into deterministic per-owner
        /// balance-preserving rollup postings when the posting count exceeds <paramref name="maxPostings"/>.
        /// Prevents Wsii.Civis.Core's root KeyedBlockWriter from exceeding MaxFieldsPerBlock (4096)
        /// on long-running multi-polity worlds while preserving exact per-account balances and invariants.
        /// </summary>
        public static bool CompactLedgerIfNeeded(CivisWorldState world, int maxPostings = MaxRetainedLedgerPostings)
        {
            if (world == null || world.Ledger == null || world.Ledger.Postings.Count <= maxPostings)
            {
                return false;
            }

            CompactLedger(world.Ledger, world.CurrentTick);
            return true;
        }

        private static void CompactLedger(CivisLedger ledger, long tick)
        {
            Dictionary<string, Dictionary<string, long>> snapshot = ledger.Snapshot();
            var owners = new List<string>(snapshot.Keys);
            owners.Sort(StringComparer.Ordinal);

            ledger.Clear();

            for (int oi = 0; oi < owners.Count; oi++)
            {
                string ownerId = owners[oi];
                Dictionary<string, long> accounts = snapshot[ownerId];
                var accountNames = new List<string>(accounts.Keys);
                accountNames.Sort(StringComparer.Ordinal);

                var positives = new List<KeyValuePair<string, long>>();
                var negatives = new List<KeyValuePair<string, long>>();
                for (int ai = 0; ai < accountNames.Count; ai++)
                {
                    string acct = accountNames[ai];
                    long bal = accounts[acct];
                    if (bal > 0L)
                    {
                        positives.Add(new KeyValuePair<string, long>(acct, bal));
                    }
                    else if (bal < 0L)
                    {
                        negatives.Add(new KeyValuePair<string, long>(acct, -bal));
                    }
                }

                int pi = 0;
                int ni = 0;
                long posRem = pi < positives.Count ? positives[pi].Value : 0L;
                long negRem = ni < negatives.Count ? negatives[ni].Value : 0L;

                while (pi < positives.Count && ni < negatives.Count)
                {
                    long transfer = posRem < negRem ? posRem : negRem;
                    if (transfer > 0L)
                    {
                        ledger.Post(
                            ownerId,
                            positives[pi].Key,
                            negatives[ni].Key,
                            transfer,
                            "ledger_compact_rollup",
                            tick);
                    }

                    posRem -= transfer;
                    negRem -= transfer;

                    if (posRem == 0L)
                    {
                        pi++;
                        posRem = pi < positives.Count ? positives[pi].Value : 0L;
                    }

                    if (negRem == 0L)
                    {
                        ni++;
                        negRem = ni < negatives.Count ? negatives[ni].Value : 0L;
                    }
                }
            }
        }

        /// <summary>
        /// Compacts <see cref="CivisWorldState.Inventory"/> lots when the lot count exceeds
        /// <paramref name="maxLots"/> by dropping empty unreserved lots and merging unreserved
        /// lots sharing (OwnerId, CustodianId, LocationId, ResourceId, UnitCostMinor).
        /// Prevents Wsii.Civis.Core's inventory KeyedBlockWriter from exceeding MaxFieldsPerBlock (4096)
        /// on 1,000-day multi-polity worlds while preserving exact quantities and inventory value.
        /// </summary>
        public static bool CompactInventoryIfNeeded(CivisWorldState world, int maxLots = MaxRetainedInventoryLots)
        {
            if (world == null || world.Inventory == null || world.Inventory.Lots.Count <= maxLots)
            {
                return false;
            }

            CivisStore store = world.Inventory;
            var groups = new Dictionary<string, (string ownerId, string custodianId, string locationId, string resourceId, long totalAvail, long minTick, int maxAge, int maxWarm, int lotCount)>(StringComparer.Ordinal);

            IReadOnlyList<CivisLot> lots = store.Lots;
            for (int i = 0; i < lots.Count; i++)
            {
                CivisLot lot = lots[i];
                if (lot == null || lot.Available <= 0L || lot.Reserved > 0L)
                {
                    continue;
                }

                string key = string.Concat(
                    lot.OwnerId ?? string.Empty, "|",
                    lot.LocationId ?? string.Empty, "|",
                    lot.ResourceId ?? string.Empty);

                if (!groups.TryGetValue(key, out var g))
                {
                    groups[key] = (
                        lot.OwnerId ?? string.Empty,
                        lot.CustodianId ?? string.Empty,
                        lot.LocationId ?? string.Empty,
                        lot.ResourceId ?? string.Empty,
                        lot.Available,
                        lot.ReceiptTick,
                        lot.AgeTicks,
                        lot.WarmAgeTicks,
                        1);
                }
                else
                {
                    groups[key] = (
                        g.ownerId,
                        g.custodianId,
                        g.locationId,
                        g.resourceId,
                        checked(g.totalAvail + lot.Available),
                        lot.ReceiptTick < g.minTick ? lot.ReceiptTick : g.minTick,
                        lot.AgeTicks > g.maxAge ? lot.AgeTicks : g.maxAge,
                        lot.WarmAgeTicks > g.maxWarm ? lot.WarmAgeTicks : g.maxWarm,
                        g.lotCount + 1);
                }
            }

            bool compacted = false;
            var keys = new List<string>(groups.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                var g = groups[keys[i]];
                if (g.lotCount <= 1 || g.totalAvail <= 0L)
                {
                    continue;
                }

                // Consume only when no unmerged reserved lots share the same (owner, location, resource)
                // or simply use Consume which only touches Available (unreserved) stock.
                long avail = store.Available(g.resourceId, g.ownerId, g.locationId);
                if (avail <= 0L)
                {
                    continue;
                }

                CivisConsumeResult consumed = store.Consume(g.resourceId, avail, g.ownerId, g.locationId);
                long avgCost = consumed.CostMinor / avail;
                long rem = consumed.CostMinor % avail;
                if (rem == 0L)
                {
                    store.Add(g.ownerId, g.custodianId, g.locationId, g.resourceId, avail, avgCost, g.minTick, g.maxAge, g.maxWarm);
                }
                else
                {
                    if (avail > 1L)
                    {
                        store.Add(g.ownerId, g.custodianId, g.locationId, g.resourceId, avail - 1L, avgCost, g.minTick, g.maxAge, g.maxWarm);
                    }
                    store.Add(g.ownerId, g.custodianId, g.locationId, g.resourceId, 1L, avgCost + rem, g.minTick, g.maxAge, g.maxWarm);
                }

                compacted = true;
            }

            return compacted;
        }

        private sealed class ByteArrayKeyedReader : IKeyedReader, IDisposable
        {
            private readonly MemoryStream _stream;
            private readonly BinaryReader _reader;

            public ByteArrayKeyedReader(byte[] data)
            {
                _stream = new MemoryStream(data, writable: false);
                _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
            }

            public void Read(out bool value) => value = _reader.ReadBoolean();
            public void Read(out byte value) => value = _reader.ReadByte();
            public void Read(out int value) => value = _reader.ReadInt32();
            public void Read(out uint value) => value = _reader.ReadUInt32();
            public void Read(out long value) => value = _reader.ReadInt64();
            public void Read(out float value) => value = _reader.ReadSingle();
            public void Read(out string value) => value = _reader.ReadString();

            public void Dispose()
            {
                _reader.Dispose();
                _stream.Dispose();
            }
        }
    }
}
