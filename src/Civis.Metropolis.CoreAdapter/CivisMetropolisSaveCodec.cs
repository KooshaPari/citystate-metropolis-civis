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
        public CivisUrbanPersistenceState UrbanState { get; set; } = new CivisUrbanPersistenceState();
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
        /// <summary>
        /// Maximum entries per chunked urban_state collection sub-block. Every entry writes
        /// one field, with two scalar fields per entry for PolityDamageBp; 1536 entries leaves
        /// headroom below CivisConstants.MaxFieldsPerBlock (4096) for chunk metadata.
        /// </summary>
        public const int MaxUrbanStateEntriesPerChunk = 1536;
        /// <summary>
        /// Maximum entries per chunked settlement_state / urban plan collection sub-block.
        /// One entry writes one field, so 1536 entries leaves ample headroom below
        /// CivisConstants.MaxFieldsPerBlock (4096) for chunk metadata and sibling fields.
        /// </summary>
        public const int MaxSettlementEntriesPerChunk = 1536;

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
                            WriteIdempotentChunkedFields(
                                item,
                                "built_site_chunk_count",
                                "built_site_c_",
                                "built_site_",
                                siteCount,
                                (writer, key, idx) => writer.WriteUInt32(key, st.BuiltSiteIds[idx]));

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
                                    WriteChunkedBlocks(
                                        rgb,
                                        "edge_chunk_count",
                                        "e_c_",
                                        "e_",
                                        rg.EdgeCount,
                                        (writer, key, e) =>
                                        {
                                            RoadGridEdge edge = rg.Edges[e];
                                            writer.WriteBlock(key, eb =>
                                            {
                                                eb.WriteInt32("ax", edge.Ax);
                                                eb.WriteInt32("ay", edge.Ay);
                                                eb.WriteInt32("bx", edge.Bx);
                                                eb.WriteInt32("by", edge.By);
                                                eb.WriteInt32("w", edge.WidthMeters);
                                            });
                                        });
                                });
                            }

                            int buildingCount = st.BuiltBuildings != null ? st.BuiltBuildings.Count : 0;
                            if (buildingCount > 0)
                            {
                                item.WriteBlock("buildings", bb =>
                                {
                                    bb.WriteInt32("count", buildingCount);
                                    WriteChunkedBlocks(
                                        bb,
                                        "chunk_count",
                                        "b_c_",
                                        "b_",
                                        buildingCount,
                                        (writer, key, b) =>
                                        {
                                            PlannedBuildingPlacement bp = st.BuiltBuildings[b];
                                            writer.WriteBlock(key, bitem =>
                                            {
                                                bitem.WriteFloat32("x", bp.X);
                                                bitem.WriteFloat32("z", bp.Z);
                                                bitem.WriteFloat32("yaw", bp.YawDegrees);
                                                bitem.WriteInt32("cols", bp.FootprintCols);
                                                bitem.WriteInt32("rows", bp.FootprintRows);
                                                bitem.WriteInt32("floors", bp.Floors);
                                                bitem.WriteInt32("style", (int)bp.Style);
                                            });
                                        });
                                });
                            }
                        });
                    }
                });

                TandemPersistenceState tandem = envelope.TandemState;
                if (tandem != null
                    && ((tandem.Facilities != null && tandem.Facilities.Count > 0)
                        || (tandem.PolityTechTiers != null && tandem.PolityTechTiers.Count > 0)
                        || (tandem.PolityWcon != null && tandem.PolityWcon.Count > 0)
                        || sandbox.AiExpansionCadenceDays != 0))
                {
                    header.WriteBlock("tandem_state", ts =>
                    {
                        int fCount = tandem.Facilities != null ? tandem.Facilities.Count : 0;
                        ts.WriteInt32("facility_count", fCount);
                        WriteChunkedBlocks(
                            ts,
                            "facility_chunk_count",
                            "f_c_",
                            "f_",
                            fCount,
                            (writer, key, i) =>
                            {
                                TandemFacilityRecord f = tandem.Facilities[i];
                                if (f == null) return;
                                writer.WriteBlock(key, fb =>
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
                            });

                        var tierKeys = tandem.PolityTechTiers != null ? new List<uint>(tandem.PolityTechTiers.Keys) : new List<uint>();
                        tierKeys.Sort();
                        ts.WriteInt32("tier_count", tierKeys.Count);
                        WriteChunkedBlocks(
                            ts,
                            "tier_chunk_count",
                            "t_c_",
                            "t_",
                            tierKeys.Count,
                            (writer, key, i) =>
                            {
                                uint pid = tierKeys[i];
                                writer.WriteBlock(key, tb =>
                                {
                                    tb.WriteUInt32("pid", pid);
                                    tb.WriteInt32("tier", tandem.PolityTechTiers[pid]);
                                });
                            });

                        var wconKeys = tandem.PolityWcon != null ? new List<uint>(tandem.PolityWcon.Keys) : new List<uint>();
                        wconKeys.Sort();
                        ts.WriteInt32("wcon_count", wconKeys.Count);
                        WriteChunkedBlocks(
                            ts,
                            "wcon_chunk_count",
                            "w_c_",
                            "w_",
                            wconKeys.Count,
                            (writer, key, i) =>
                            {
                                uint pid = wconKeys[i];
                                writer.WriteBlock(key, wb =>
                                {
                                    wb.WriteUInt32("pid", pid);
                                    wb.WriteInt32("wcon", tandem.PolityWcon[pid]);
                                });
                            });

                        // v0.8.1: stored in tandem_state because god_sandbox is validated
                        // against the pinned Wsii.Civis.Core strict known-key set.
                        ts.WriteInt32("ai_expansion_cadence_days", sandbox.AiExpansionCadenceDays);
                    });
                }

                header.WriteBlock("urban_state", us =>
                {
                    List<PersistedUrbanPlan> plans = envelope.UrbanState != null && envelope.UrbanState.Plans != null
                        ? envelope.UrbanState.Plans
                        : new List<PersistedUrbanPlan>();
                    us.WriteInt32("plan_count", plans.Count);
                    us.WriteInt32("plan_chunk_count", (plans.Count + MaxUrbanStateEntriesPerChunk - 1) / MaxUrbanStateEntriesPerChunk);
                    for (int chunk = 0; chunk * MaxUrbanStateEntriesPerChunk < plans.Count; chunk++)
                    {
                        int start = chunk * MaxUrbanStateEntriesPerChunk;
                        int end = Math.Min(start + MaxUrbanStateEntriesPerChunk, plans.Count);
                        us.WriteBlock("plans_c_" + chunk.ToString(CultureInfo.InvariantCulture), cb =>
                        {
                            cb.WriteInt32("start", start);
                            cb.WriteInt32("count", end - start);
                            for (int i = start; i < end; i++)
                            {
                                PersistedUrbanPlan p = plans[i];
                                if (p == null) continue;
                                cb.WriteBlock("p_" + i.ToString(CultureInfo.InvariantCulture), pb =>
                                {
                                    pb.WriteUInt32("polity_id", p.PolityId);
                                    pb.WriteInt32("personality", p.Personality);
                                    pb.WriteInt32("phase", p.CurrentPhase);
                                    pb.WriteInt32("anchor_x", p.AnchorXMm);
                                    pb.WriteInt32("anchor_z", p.AnchorZMm);
                                    pb.WriteInt32("axis_yaw", p.AxisYawMilliDeg);

                                    List<PersistedUrbanJunction> junctions = p.Junctions ?? new List<PersistedUrbanJunction>();
                                    pb.WriteInt32("junction_count", junctions.Count);
                                    WriteChunkedBlocks(
                                        pb,
                                        "junction_chunk_count",
                                        "j_c_",
                                        "j_",
                                        junctions.Count,
                                        (writer, key, j) =>
                                        {
                                            PersistedUrbanJunction junction = junctions[j];
                                            if (junction == null) return;
                                            writer.WriteBlock(key, jb =>
                                            {
                                                jb.WriteInt32("id", junction.JunctionId);
                                                jb.WriteInt32("x", junction.XMm);
                                                jb.WriteInt32("z", junction.ZMm);
                                                jb.WriteInt32("y", junction.ElevationMm);
                                            });
                                        });

                                    List<PersistedUrbanRoad> roads = p.Roads ?? new List<PersistedUrbanRoad>();
                                    pb.WriteInt32("road_count", roads.Count);
                                    WriteChunkedBlocks(
                                        pb,
                                        "road_chunk_count",
                                        "r_c_",
                                        "r_",
                                        roads.Count,
                                        (writer, key, r) =>
                                        {
                                            PersistedUrbanRoad road = roads[r];
                                            if (road == null) return;
                                            writer.WriteBlock(key, rb =>
                                            {
                                                rb.WriteInt32("id", road.SegmentId);
                                                rb.WriteInt32("a", road.JunctionA);
                                                rb.WriteInt32("b", road.JunctionB);
                                                rb.WriteInt32("class", road.Class);
                                                rb.WriteInt32("width_mm", road.WidthMm);
                                                rb.WriteInt32("grade_bp", road.MaxGradeBp);
                                                rb.WriteInt32("phase", road.Phase);
                                            });
                                        });

                                    List<PersistedUrbanParcel> parcels = p.Parcels ?? new List<PersistedUrbanParcel>();
                                    pb.WriteInt32("parcel_count", parcels.Count);
                                    WriteChunkedBlocks(
                                        pb,
                                        "parcel_chunk_count",
                                        "q_c_",
                                        "q_",
                                        parcels.Count,
                                        (writer, key, q) =>
                                        {
                                            PersistedUrbanParcel parcel = parcels[q];
                                            if (parcel == null) return;
                                            writer.WriteBlock(key, qb =>
                                            {
                                                qb.WriteInt32("parcel_id", parcel.ParcelId);
                                                qb.WriteInt32("polity_id", parcel.PolityId);
                                                qb.WriteInt32("zone", parcel.ZoneKind);
                                                qb.WriteInt32("role", parcel.FacilityRole);
                                                qb.WriteInt32("cx", parcel.CenterXMm);
                                                qb.WriteInt32("cz", parcel.CenterZMm);
                                                qb.WriteInt32("w", parcel.WidthMm);
                                                qb.WriteInt32("d", parcel.DepthMm);
                                                qb.WriteInt32("yaw", parcel.YawMilliDeg);
                                                qb.WriteInt32("stories", parcel.Stories);
                                                qb.WriteInt32("style", parcel.StyleSeed);
                                                qb.WriteBool("fence", parcel.NeedsPerimeterFence);
                                                qb.WriteInt32("fronting", parcel.FrontingSegmentId);
                                                qb.WriteInt32("phase", parcel.Phase);
                                            });
                                        });
                                });
                            }
                        });
                    }

                    Dictionary<uint, int> damage = envelope.UrbanState != null && envelope.UrbanState.PolityDamageBp != null
                        ? envelope.UrbanState.PolityDamageBp
                        : new Dictionary<uint, int>();
                    var damageKeys = new List<uint>(damage.Keys);
                    damageKeys.Sort();
                    us.WriteInt32("damage_count", damageKeys.Count);
                    us.WriteInt32("damage_chunk_count", (damageKeys.Count + MaxUrbanStateEntriesPerChunk - 1) / MaxUrbanStateEntriesPerChunk);
                    for (int chunk = 0; chunk * MaxUrbanStateEntriesPerChunk < damageKeys.Count; chunk++)
                    {
                        int start = chunk * MaxUrbanStateEntriesPerChunk;
                        int end = Math.Min(start + MaxUrbanStateEntriesPerChunk, damageKeys.Count);
                        us.WriteBlock("damage_c_" + chunk.ToString(CultureInfo.InvariantCulture), cb =>
                        {
                            cb.WriteInt32("start", start);
                            cb.WriteInt32("count", end - start);
                            for (int i = start; i < end; i++)
                            {
                                uint pid = damageKeys[i];
                                cb.WriteUInt32("d_" + i.ToString(CultureInfo.InvariantCulture), pid);
                                cb.WriteInt32("v_" + i.ToString(CultureInfo.InvariantCulture), damage[pid]);
                            }
                        });
                    }

                    List<PersistedUrbanLotDamage> damagedLots = envelope.UrbanState != null && envelope.UrbanState.DamagedLots != null
                        ? envelope.UrbanState.DamagedLots
                        : new List<PersistedUrbanLotDamage>();
                    us.WriteInt32("lot_damage_count", damagedLots.Count);
                    us.WriteInt32("lot_damage_chunk_count", (damagedLots.Count + MaxUrbanStateEntriesPerChunk - 1) / MaxUrbanStateEntriesPerChunk);
                    for (int chunk = 0; chunk * MaxUrbanStateEntriesPerChunk < damagedLots.Count; chunk++)
                    {
                        int start = chunk * MaxUrbanStateEntriesPerChunk;
                        int end = Math.Min(start + MaxUrbanStateEntriesPerChunk, damagedLots.Count);
                        us.WriteBlock("lot_damage_c_" + chunk.ToString(CultureInfo.InvariantCulture), cb =>
                        {
                            cb.WriteInt32("start", start);
                            cb.WriteInt32("count", end - start);
                            for (int i = start; i < end; i++)
                            {
                                PersistedUrbanLotDamage lot = damagedLots[i];
                                if (lot == null) continue;
                                cb.WriteBlock("l_" + i.ToString(CultureInfo.InvariantCulture), lb =>
                                {
                                    lb.WriteInt32("lot_id", lot.LotId);
                                    lb.WriteUInt32("owner", lot.OwnerPolityId);
                                    lb.WriteInt32("tile_x", lot.TileX);
                                    lb.WriteInt32("tile_y", lot.TileY);
                                    lb.WriteInt32("out", lot.BaseOutputCapacity);
                                    lb.WriteInt32("house", lot.BaseHousingCapacity);
                                    lb.WriteInt32("steel", lot.BaseSteelPartsCost);
                                    lb.WriteInt32("labor", lot.BaseLaborUnits);
                                    lb.WriteInt32("hp_bp", lot.StructuralHpBp);
                                });
                            }
                        });
                    }

                    List<PersistedBorderCheckpoint> checkpoints = envelope.UrbanState != null && envelope.UrbanState.Checkpoints != null
                        ? envelope.UrbanState.Checkpoints
                        : new List<PersistedBorderCheckpoint>();
                    us.WriteInt32("checkpoint_count", checkpoints.Count);
                    us.WriteInt32("checkpoint_chunk_count", (checkpoints.Count + MaxUrbanStateEntriesPerChunk - 1) / MaxUrbanStateEntriesPerChunk);
                    for (int chunk = 0; chunk * MaxUrbanStateEntriesPerChunk < checkpoints.Count; chunk++)
                    {
                        int start = chunk * MaxUrbanStateEntriesPerChunk;
                        int end = Math.Min(start + MaxUrbanStateEntriesPerChunk, checkpoints.Count);
                        us.WriteBlock("checkpoint_c_" + chunk.ToString(CultureInfo.InvariantCulture), chunkBlock =>
                        {
                            chunkBlock.WriteInt32("start", start);
                            chunkBlock.WriteInt32("count", end - start);
                            for (int i = start; i < end; i++)
                            {
                                PersistedBorderCheckpoint cp = checkpoints[i];
                                if (cp == null) continue;
                                chunkBlock.WriteBlock("c_" + i.ToString(CultureInfo.InvariantCulture), cb =>
                                {
                                    cb.WriteString("id", cp.CheckpointId ?? string.Empty);
                                    cb.WriteUInt32("owner", cp.OwnerPolityId);
                                    cb.WriteInt32("road_slot", cp.RoadSlotId);
                                    cb.WriteInt32("tile_x", cp.TileX);
                                    cb.WriteInt32("tile_y", cp.TileY);
                                    cb.WriteInt32("gate", cp.GateMode);
                                    cb.WriteInt64("toll_rate", cp.TollRateMinorPerVehicle);
                                    cb.WriteBool("tower", cp.HasGuardTowerSupport);
                                    cb.WriteBool("at", cp.HasAntiTankObstacles);
                                    cb.WriteInt32("integrity_bp", cp.IntegrityBp);
                                    cb.WriteInt32("towers", cp.GuardTowerCount);
                                    cb.WriteInt32("walls", cp.PerimeterWallSegments);
                                    cb.WriteInt32("bunkers", cp.BunkerCount);
                                    cb.WriteInt32("dragons", cp.DragonsTeethCount);
                                    cb.WriteInt64("toll_total", cp.CumulativeTollRevenueMinor);
                                    cb.WriteInt64("passed", cp.CumulativeVehiclesPassed);
                                    cb.WriteInt64("blocked", cp.CumulativeVehiclesBlocked);
                                });
                            }
                        });
                    }
                });

                header.FlushTo(stream);

                KeyedSerializer.WriteWorld(envelope.World, stream);
                return stream.ToArray();
            }
        }

        /// <summary>
        /// Returns the field count of the Wsii world root keyed block inside a serialized
        /// civis-state.dat payload. Used by soak assertions to prove every root block stays
        /// below Wsii.Civis.Core.CivisConstants.MaxFieldsPerBlock (4096).
        /// </summary>
        public static int ReadWorldRootFieldCount(byte[] payload)
        {
            if (payload == null || payload.Length < 4)
            {
                throw new ArgumentException("Save payload is too short.", nameof(payload));
            }

            using (var reader = new ByteArrayKeyedReader(payload))
            {
                reader.Read(out uint magic);
                if (magic != MagicHeader)
                {
                    throw new InvalidDataException("Invalid Civis Metropolis save magic header.");
                }

                KeyedCodec.SkipBlock(reader);
                reader.Read(out int rootFieldCount);
                return rootFieldCount;
            }
        }

        /// <summary>
        /// Reports the field count of the world root block plus every nested root block and
        /// every root *_count field. Soak gates assert each value stays below 4096.
        /// </summary>
        public static Dictionary<string, int> ReadWorldFieldCounts(byte[] payload)
        {
            if (payload == null || payload.Length < 4)
            {
                throw new ArgumentException("Save payload is too short.", nameof(payload));
            }

            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using (var reader = new ByteArrayKeyedReader(payload))
            {
                reader.Read(out uint magic);
                if (magic != MagicHeader)
                {
                    throw new InvalidDataException("Invalid Civis Metropolis save magic header.");
                }

                KeyedCodec.SkipBlock(reader);
                reader.Read(out int rootFieldCount);
                counts["__root__"] = rootFieldCount;

                for (int i = 0; i < rootFieldCount; i++)
                {
                    reader.Read(out string key);
                    reader.Read(out byte rawTag);
                    var tag = (KeyedTypeTag)rawTag;
                    if (tag == KeyedTypeTag.Block)
                    {
                        reader.Read(out int nestedCount);
                        counts[key] = nestedCount;
                        for (int n = 0; n < nestedCount; n++)
                        {
                            reader.Read(out string _);
                            reader.Read(out byte nestedRawTag);
                            KeyedCodec.SkipValue(reader, (KeyedTypeTag)nestedRawTag);
                        }
                    }
                    else if (tag == KeyedTypeTag.Int32)
                    {
                        reader.Read(out int value);
                        if (key.EndsWith("_count", StringComparison.Ordinal))
                        {
                            counts[key] = value;
                        }
                    }
                    else
                    {
                        KeyedCodec.SkipValue(reader, tag);
                    }
                }
            }

            return counts;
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
                            int builtSiteChunkCount = item.GetInt32("built_site_chunk_count", 0);
                            if (builtSiteChunkCount > 0)
                            {
                                for (int chunk = 0; chunk < builtSiteChunkCount; chunk++)
                                {
                                    string ck = "built_site_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                    if (!item.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                    int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                    int chunkCountValue = chunkBlock.GetInt32("count", 0);
                                    int end = Math.Min(builtSiteCount, start + Math.Max(chunkCountValue, 0));
                                    for (int j = Math.Max(0, start); j < end; j++)
                                    {
                                        string sKey = "built_site_" + j.ToString(CultureInfo.InvariantCulture);
                                        if (chunkBlock.Contains(sKey))
                                        {
                                            st.MarkSiteBuilt(chunkBlock.GetUInt32(sKey, 0u));
                                        }
                                    }
                                }
                            }
                            else
                            {
                                for (int j = 0; j < builtSiteCount; j++)
                                {
                                    string sKey = "built_site_" + j.ToString(CultureInfo.InvariantCulture);
                                    if (item.Contains(sKey))
                                    {
                                        st.MarkSiteBuilt(item.GetUInt32(sKey, 0u));
                                    }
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
                                int edgeChunkCount = rgb.GetInt32("edge_chunk_count", 0);
                                if (edgeChunkCount > 0)
                                {
                                    for (int chunk = 0; chunk < edgeChunkCount; chunk++)
                                    {
                                        string ck = "e_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                        if (!rgb.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                        int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                        int chunkCountValue = chunkBlock.GetInt32("count", 0);
                                        int end = Math.Min(edgeCount, start + Math.Max(chunkCountValue, 0));
                                        for (int e = Math.Max(0, start); e < end; e++)
                                        {
                                            RestoreRoadGraphEdge(chunkBlock, e, st.RoadGraph);
                                        }
                                    }
                                }
                                else
                                {
                                    for (int e = 0; e < edgeCount; e++)
                                    {
                                        RestoreRoadGraphEdge(rgb, e, st.RoadGraph);
                                    }
                                }
                            }

                            if (item.Contains("buildings") && item.TryGetBlock("buildings", out KeyedBlockReader bb))
                            {
                                int bCount = bb.GetInt32("count", 0);
                                int bChunkCount = bb.GetInt32("chunk_count", 0);
                                if (bChunkCount > 0)
                                {
                                    for (int chunk = 0; chunk < bChunkCount; chunk++)
                                    {
                                        string ck = "b_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                        if (!bb.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                        int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                        int chunkCountValue = chunkBlock.GetInt32("count", 0);
                                        int end = Math.Min(bCount, start + Math.Max(chunkCountValue, 0));
                                        for (int b = Math.Max(0, start); b < end; b++)
                                        {
                                            RestoreBuilding(chunkBlock, b, st);
                                        }
                                    }
                                }
                                else
                                {
                                    for (int b = 0; b < bCount; b++)
                                    {
                                        RestoreBuilding(bb, b, st);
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
                        int fChunkCount = ts.GetInt32("facility_chunk_count", 0);
                        if (fChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < fChunkCount; chunk++)
                            {
                                string ck = "f_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!ts.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(fCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    RestoreTandemFacility(chunkBlock, i, restoredTandem);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < fCount; i++)
                            {
                                RestoreTandemFacility(ts, i, restoredTandem);
                            }
                        }

                        int tCount = ts.GetInt32("tier_count", 0);
                        int tChunkCount = ts.GetInt32("tier_chunk_count", 0);
                        if (tChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < tChunkCount; chunk++)
                            {
                                string ck = "t_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!ts.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(tCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    RestoreTandemTier(chunkBlock, i, restoredTandem);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < tCount; i++)
                            {
                                RestoreTandemTier(ts, i, restoredTandem);
                            }
                        }

                        int wCount = ts.GetInt32("wcon_count", 0);
                        int wChunkCount = ts.GetInt32("wcon_chunk_count", 0);
                        if (wChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < wChunkCount; chunk++)
                            {
                                string ck = "w_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!ts.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(wCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    RestoreTandemWcon(chunkBlock, i, restoredTandem);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < wCount; i++)
                            {
                                RestoreTandemWcon(ts, i, restoredTandem);
                            }
                        }

                        if (ts.Contains("ai_expansion_cadence_days"))
                        {
                            sandbox.AiExpansionCadenceDays = ts.GetInt32("ai_expansion_cadence_days", 0);
                        }
                    }

                    var restoredUrban = new CivisUrbanPersistenceState();
                    if (header.Contains("urban_state") && header.TryGetBlock("urban_state", out KeyedBlockReader us))
                    {
                        int planCount = us.GetInt32("plan_count", 0);
                        int planChunkCount = us.GetInt32("plan_chunk_count", 0);
                        if (planChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < planChunkCount; chunk++)
                            {
                                string chunkKey = "plans_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(chunkKey, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxUrbanStateEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(planCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    string pk = "p_" + i.ToString(CultureInfo.InvariantCulture);
                                    if (!chunkBlock.TryGetBlock(pk, out KeyedBlockReader pb)) continue;
                                    RestoreUrbanPlan(pb, restoredUrban);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < planCount; i++)
                            {
                                string pk = "p_" + i.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(pk, out KeyedBlockReader pb)) continue;
                                RestoreUrbanPlan(pb, restoredUrban);
                            }
                        }

                        int damageCount = us.GetInt32("damage_count", 0);
                        int damageChunkCount = us.GetInt32("damage_chunk_count", 0);
                        if (damageChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < damageChunkCount; chunk++)
                            {
                                string chunkKey = "damage_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(chunkKey, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxUrbanStateEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(damageCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    string dk = "d_" + i.ToString(CultureInfo.InvariantCulture);
                                    string vk = "v_" + i.ToString(CultureInfo.InvariantCulture);
                                    if (!chunkBlock.Contains(dk) || !chunkBlock.Contains(vk)) continue;
                                    restoredUrban.PolityDamageBp[chunkBlock.GetUInt32(dk, 0u)] = chunkBlock.GetInt32(vk, 0);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < damageCount; i++)
                            {
                                string dk = "d_" + i.ToString(CultureInfo.InvariantCulture);
                                string vk = "v_" + i.ToString(CultureInfo.InvariantCulture);
                                if (!us.Contains(dk) || !us.Contains(vk)) continue;
                                restoredUrban.PolityDamageBp[us.GetUInt32(dk, 0u)] = us.GetInt32(vk, 0);
                            }
                        }

                        int lotDamageCount = us.GetInt32("lot_damage_count", 0);
                        int lotDamageChunkCount = us.GetInt32("lot_damage_chunk_count", 0);
                        if (lotDamageChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < lotDamageChunkCount; chunk++)
                            {
                                string chunkKey = "lot_damage_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(chunkKey, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxUrbanStateEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(lotDamageCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    string lk = "l_" + i.ToString(CultureInfo.InvariantCulture);
                                    if (!chunkBlock.TryGetBlock(lk, out KeyedBlockReader lb)) continue;
                                    RestoreUrbanLotDamage(lb, restoredUrban);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < lotDamageCount; i++)
                            {
                                string lk = "l_" + i.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(lk, out KeyedBlockReader lb)) continue;
                                RestoreUrbanLotDamage(lb, restoredUrban);
                            }
                        }

                        int checkpointCount = us.GetInt32("checkpoint_count", 0);
                        int checkpointChunkCount = us.GetInt32("checkpoint_chunk_count", 0);
                        if (checkpointChunkCount > 0)
                        {
                            for (int chunk = 0; chunk < checkpointChunkCount; chunk++)
                            {
                                string chunkKey = "checkpoint_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(chunkKey, out KeyedBlockReader chunkBlock)) continue;
                                int start = chunkBlock.GetInt32("start", chunk * MaxUrbanStateEntriesPerChunk);
                                int count = chunkBlock.GetInt32("count", 0);
                                int end = Math.Min(checkpointCount, start + Math.Max(count, 0));
                                for (int i = Math.Max(0, start); i < end; i++)
                                {
                                    string ck = "c_" + i.ToString(CultureInfo.InvariantCulture);
                                    if (!chunkBlock.TryGetBlock(ck, out KeyedBlockReader cb)) continue;
                                    RestoreBorderCheckpoint(cb, restoredUrban);
                                }
                            }
                        }
                        else
                        {
                            for (int i = 0; i < checkpointCount; i++)
                            {
                                string ck = "c_" + i.ToString(CultureInfo.InvariantCulture);
                                if (!us.TryGetBlock(ck, out KeyedBlockReader cb)) continue;
                                RestoreBorderCheckpoint(cb, restoredUrban);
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
                        UrbanState = restoredUrban,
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

        private static void RestoreTandemFacility(KeyedBlockReader block, int index, TandemPersistenceState restoredTandem)
        {
            string fk = "f_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.Contains(fk) || !block.TryGetBlock(fk, out KeyedBlockReader fb)) return;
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

        private static void RestoreTandemTier(KeyedBlockReader block, int index, TandemPersistenceState restoredTandem)
        {
            string tk = "t_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.Contains(tk) || !block.TryGetBlock(tk, out KeyedBlockReader tb)) return;
            uint pid = tb.GetUInt32("pid", 0u);
            if (pid != 0u)
            {
                restoredTandem.PolityTechTiers[pid] = tb.GetInt32("tier", 1);
            }
        }

        private static void RestoreTandemWcon(KeyedBlockReader block, int index, TandemPersistenceState restoredTandem)
        {
            string wk = "w_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.Contains(wk) || !block.TryGetBlock(wk, out KeyedBlockReader wb)) return;
            uint pid = wb.GetUInt32("pid", 0u);
            if (pid != 0u)
            {
                restoredTandem.PolityWcon[pid] = wb.GetInt32("wcon", 0);
            }
        }

        private static void RestoreUrbanPlan(KeyedBlockReader pb, CivisUrbanPersistenceState restoredUrban)
        {
            uint polityId = pb.GetUInt32("polity_id", 0u);
            if (polityId == 0u) return;
            var plan = new PersistedUrbanPlan
            {
                PolityId = polityId,
                Personality = pb.GetInt32("personality", 0),
                CurrentPhase = pb.GetInt32("phase", 0),
                AnchorXMm = pb.GetInt32("anchor_x", 0),
                AnchorZMm = pb.GetInt32("anchor_z", 0),
                AxisYawMilliDeg = pb.GetInt32("axis_yaw", 0)
            };

            int junctionCount = pb.GetInt32("junction_count", 0);
            int junctionChunkCount = pb.GetInt32("junction_chunk_count", 0);
            if (junctionChunkCount > 0)
            {
                for (int chunk = 0; chunk < junctionChunkCount; chunk++)
                {
                    string ck = "j_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                    if (!pb.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                    int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                    int count = chunkBlock.GetInt32("count", 0);
                    int end = Math.Min(junctionCount, start + Math.Max(count, 0));
                    for (int j = Math.Max(0, start); j < end; j++)
                    {
                        RestoreUrbanJunction(chunkBlock, j, polityId, plan);
                    }
                }
            }
            else
            {
                for (int j = 0; j < junctionCount; j++)
                {
                    RestoreUrbanJunction(pb, j, polityId, plan);
                }
            }

            int roadCount = pb.GetInt32("road_count", 0);
            int roadChunkCount = pb.GetInt32("road_chunk_count", 0);
            if (roadChunkCount > 0)
            {
                for (int chunk = 0; chunk < roadChunkCount; chunk++)
                {
                    string ck = "r_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                    if (!pb.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                    int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                    int count = chunkBlock.GetInt32("count", 0);
                    int end = Math.Min(roadCount, start + Math.Max(count, 0));
                    for (int r = Math.Max(0, start); r < end; r++)
                    {
                        RestoreUrbanRoad(chunkBlock, r, plan);
                    }
                }
            }
            else
            {
                for (int r = 0; r < roadCount; r++)
                {
                    RestoreUrbanRoad(pb, r, plan);
                }
            }

            int parcelCount = pb.GetInt32("parcel_count", 0);
            int parcelChunkCount = pb.GetInt32("parcel_chunk_count", 0);
            if (parcelChunkCount > 0)
            {
                for (int chunk = 0; chunk < parcelChunkCount; chunk++)
                {
                    string ck = "q_c_" + chunk.ToString(CultureInfo.InvariantCulture);
                    if (!pb.TryGetBlock(ck, out KeyedBlockReader chunkBlock)) continue;
                    int start = chunkBlock.GetInt32("start", chunk * MaxSettlementEntriesPerChunk);
                    int count = chunkBlock.GetInt32("count", 0);
                    int end = Math.Min(parcelCount, start + Math.Max(count, 0));
                    for (int q = Math.Max(0, start); q < end; q++)
                    {
                        RestoreUrbanParcel(chunkBlock, q, polityId, plan);
                    }
                }
            }
            else
            {
                for (int q = 0; q < parcelCount; q++)
                {
                    RestoreUrbanParcel(pb, q, polityId, plan);
                }
            }

            restoredUrban.Plans.Add(plan);
        }

        private static void RestoreRoadGraphEdge(KeyedBlockReader block, int index, PolityRoadGraph graph)
        {
            string ek = "e_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.TryGetBlock(ek, out KeyedBlockReader eb)) return;
            graph.RestoreEdge(new RoadGridEdge(
                eb.GetInt32("ax", 0),
                eb.GetInt32("ay", 0),
                eb.GetInt32("bx", 0),
                eb.GetInt32("by", 0),
                eb.GetInt32("w", 12)));
        }

        private static void RestoreBuilding(KeyedBlockReader block, int index, PolitySettlementState state)
        {
            string bk = "b_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.TryGetBlock(bk, out KeyedBlockReader bitem)) return;
            int rawStyle = bitem.GetInt32("style", 1);
            BuildingStyleKind style = Enum.IsDefined(typeof(BuildingStyleKind), rawStyle)
                ? (BuildingStyleKind)rawStyle
                : BuildingStyleKind.Residential;
            state.BuiltBuildings.Add(new PlannedBuildingPlacement(
                bitem.GetFloat32("x", 0f),
                bitem.GetFloat32("z", 0f),
                bitem.GetFloat32("yaw", 0f),
                bitem.GetInt32("cols", 2),
                bitem.GetInt32("rows", 2),
                bitem.GetInt32("floors", 2),
                style));
        }

        private static void RestoreUrbanJunction(KeyedBlockReader block, int index, uint polityId, PersistedUrbanPlan plan)
        {
            string jk = "j_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.TryGetBlock(jk, out KeyedBlockReader jb)) return;
            plan.Junctions.Add(new PersistedUrbanJunction
            {
                JunctionId = jb.GetInt32("id", 0),
                XMm = jb.GetInt32("x", 0),
                ZMm = jb.GetInt32("z", 0),
                ElevationMm = jb.GetInt32("y", 0)
            });
        }

        private static void RestoreUrbanRoad(KeyedBlockReader block, int index, PersistedUrbanPlan plan)
        {
            string rk = "r_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.TryGetBlock(rk, out KeyedBlockReader rb)) return;
            plan.Roads.Add(new PersistedUrbanRoad
            {
                SegmentId = rb.GetInt32("id", 0),
                JunctionA = rb.GetInt32("a", 0),
                JunctionB = rb.GetInt32("b", 0),
                Class = rb.GetInt32("class", 0),
                WidthMm = rb.GetInt32("width_mm", 0),
                MaxGradeBp = rb.GetInt32("grade_bp", 0),
                Phase = rb.GetInt32("phase", 0)
            });
        }

        private static void RestoreUrbanParcel(KeyedBlockReader block, int index, uint polityId, PersistedUrbanPlan plan)
        {
            string qk = "q_" + index.ToString(CultureInfo.InvariantCulture);
            if (!block.TryGetBlock(qk, out KeyedBlockReader qb)) return;
            plan.Parcels.Add(new PersistedUrbanParcel
            {
                ParcelId = qb.GetInt32("parcel_id", 0),
                PolityId = qb.GetInt32("polity_id", (int)polityId),
                ZoneKind = qb.GetInt32("zone", 0),
                FacilityRole = qb.GetInt32("role", -1),
                CenterXMm = qb.GetInt32("cx", 0),
                CenterZMm = qb.GetInt32("cz", 0),
                WidthMm = qb.GetInt32("w", 0),
                DepthMm = qb.GetInt32("d", 0),
                YawMilliDeg = qb.GetInt32("yaw", 0),
                Stories = qb.GetInt32("stories", 1),
                StyleSeed = qb.GetInt32("style", 0),
                NeedsPerimeterFence = qb.GetBool("fence", false),
                FrontingSegmentId = qb.GetInt32("fronting", 0),
                Phase = qb.GetInt32("phase", 0)
            });
        }

        /// <summary>
        /// Writes one scalar field per collection index, chunked into bounded sub-blocks so no
        /// keyed block ever approaches CivisConstants.MaxFieldsPerBlock (4096). Chunk metadata
        /// (start, count) is written first. Existing fields are retained verbatim so legacy
        /// saves written before chunking remain readable.
        /// </summary>
        private static void WriteIdempotentChunkedFields(
            KeyedBlockWriter parent,
            string chunkCountKey,
            string chunkPrefix,
            string entryPrefix,
            int count,
            Action<KeyedBlockWriter, string, int> writeField)
        {
            parent.WriteInt32(chunkCountKey, (count + MaxSettlementEntriesPerChunk - 1) / MaxSettlementEntriesPerChunk);
            for (int chunk = 0; chunk * MaxSettlementEntriesPerChunk < count; chunk++)
            {
                int start = chunk * MaxSettlementEntriesPerChunk;
                int end = Math.Min(start + MaxSettlementEntriesPerChunk, count);
                parent.WriteBlock(chunkPrefix + chunk.ToString(CultureInfo.InvariantCulture), cb =>
                {
                    cb.WriteInt32("start", start);
                    cb.WriteInt32("count", end - start);
                    for (int i = start; i < end; i++)
                    {
                        writeField(cb, entryPrefix + i.ToString(CultureInfo.InvariantCulture), i);
                    }
                });
            }
        }

        /// <summary>
        /// Writes one nested block per collection index, chunked into bounded sub-blocks so no
        /// keyed block ever approaches CivisConstants.MaxFieldsPerBlock (4096). Chunk metadata
        /// (start, count) is written first. Uses global indices as keys so legacy saves written
        /// before chunking remain readable.
        /// </summary>
        private static void WriteChunkedBlocks(
            KeyedBlockWriter parent,
            string chunkCountKey,
            string chunkPrefix,
            string entryPrefix,
            int count,
            Action<KeyedBlockWriter, string, int> writeBlock)
        {
            parent.WriteInt32(chunkCountKey, (count + MaxSettlementEntriesPerChunk - 1) / MaxSettlementEntriesPerChunk);
            for (int chunk = 0; chunk * MaxSettlementEntriesPerChunk < count; chunk++)
            {
                int start = chunk * MaxSettlementEntriesPerChunk;
                int end = Math.Min(start + MaxSettlementEntriesPerChunk, count);
                parent.WriteBlock(chunkPrefix + chunk.ToString(CultureInfo.InvariantCulture), cb =>
                {
                    cb.WriteInt32("start", start);
                    cb.WriteInt32("count", end - start);
                    for (int i = start; i < end; i++)
                    {
                        writeBlock(cb, entryPrefix + i.ToString(CultureInfo.InvariantCulture), i);
                    }
                });
            }
        }

        private static void RestoreUrbanLotDamage(KeyedBlockReader lb, CivisUrbanPersistenceState restoredUrban)
        {
            int lotId = lb.GetInt32("lot_id", 0);
            if (lotId <= 0) return;
            restoredUrban.DamagedLots.Add(new PersistedUrbanLotDamage
            {
                LotId = lotId,
                OwnerPolityId = lb.GetUInt32("owner", 0u),
                TileX = lb.GetInt32("tile_x", 0),
                TileY = lb.GetInt32("tile_y", 0),
                BaseOutputCapacity = lb.GetInt32("out", 0),
                BaseHousingCapacity = lb.GetInt32("house", 0),
                BaseSteelPartsCost = lb.GetInt32("steel", 0),
                BaseLaborUnits = lb.GetInt32("labor", 0),
                StructuralHpBp = lb.GetInt32("hp_bp", 0)
            });
        }

        private static void RestoreBorderCheckpoint(KeyedBlockReader cb, CivisUrbanPersistenceState restoredUrban)
        {
            string checkpointId = cb.GetString("id", string.Empty);
            if (string.IsNullOrWhiteSpace(checkpointId)) return;
            restoredUrban.Checkpoints.Add(new PersistedBorderCheckpoint
            {
                CheckpointId = checkpointId,
                OwnerPolityId = cb.GetUInt32("owner", 0u),
                RoadSlotId = cb.GetInt32("road_slot", 0),
                TileX = cb.GetInt32("tile_x", 0),
                TileY = cb.GetInt32("tile_y", 0),
                GateMode = cb.GetInt32("gate", 0),
                TollRateMinorPerVehicle = cb.GetInt64("toll_rate", 0L),
                HasGuardTowerSupport = cb.GetBool("tower", false),
                HasAntiTankObstacles = cb.GetBool("at", false),
                IntegrityBp = cb.GetInt32("integrity_bp", 0),
                GuardTowerCount = cb.GetInt32("towers", 0),
                PerimeterWallSegments = cb.GetInt32("walls", 0),
                BunkerCount = cb.GetInt32("bunkers", 0),
                DragonsTeethCount = cb.GetInt32("dragons", 0),
                CumulativeTollRevenueMinor = cb.GetInt64("toll_total", 0L),
                CumulativeVehiclesPassed = cb.GetInt64("passed", 0L),
                CumulativeVehiclesBlocked = cb.GetInt64("blocked", 0L)
            });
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
