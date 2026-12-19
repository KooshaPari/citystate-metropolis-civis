using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter.ControlAndStrain
{
    /// <summary>
    /// Deterministic SplitMix64 mixer for lineage/mutation seeds (integer-only).
    /// </summary>
    public static class SplitMix64
    {
        public static ulong Next(ref ulong state)
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>
        /// Returns a deterministic value in [0, 10000] basis points.
        /// </summary>
        public static int NextBasisPoints(ref ulong state)
        {
            ulong value = Next(ref state);
            return (int)(value % 10001UL);
        }

        /// <summary>
        /// Returns a deterministic signed delta in [-maxAbsBp, +maxAbsBp].
        /// </summary>
        public static int NextSignedDeltaBp(ref ulong state, int maxAbsBp)
        {
            if (maxAbsBp < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxAbsBp), "maxAbsBp must be non-negative.");
            }

            if (maxAbsBp == 0)
            {
                return 0;
            }

            ulong span = (ulong)maxAbsBp * 2UL + 1UL;
            int offset = (int)(Next(ref state) % span);
            return offset - maxAbsBp;
        }
    }

    public readonly struct TraitKey : IEquatable<TraitKey>
    {
        public uint PolityId { get; }
        public uint UnitId { get; }
        public int TraitSetVersion { get; }

        public TraitKey(uint polityId, uint unitId, int traitSetVersion)
        {
            if (polityId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(polityId), "PolityId must be non-zero.");
            }

            if (unitId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(unitId), "UnitId must be non-zero.");
            }

            if (traitSetVersion <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(traitSetVersion), "TraitSetVersion must be positive.");
            }

            PolityId = polityId;
            UnitId = unitId;
            TraitSetVersion = traitSetVersion;
        }

        public bool Equals(TraitKey other)
        {
            return PolityId == other.PolityId
                && UnitId == other.UnitId
                && TraitSetVersion == other.TraitSetVersion;
        }

        public override bool Equals(object obj)
        {
            return obj is TraitKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 31) + (int)PolityId;
                hash = (hash * 31) + (int)UnitId;
                hash = (hash * 31) + TraitSetVersion;
                return hash;
            }
        }

        public override string ToString()
        {
            return PolityId.ToString(CultureInfo.InvariantCulture)
                + ":" + UnitId.ToString(CultureInfo.InvariantCulture)
                + ":v" + TraitSetVersion.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Logistics/build efficiency traits (basis points).</summary>
    public sealed class SkillTraits
    {
        public int LogisticsBp { get; set; }
        public int BuildDiscountBp { get; set; }

        public SkillTraits()
        {
        }

        public SkillTraits(int logisticsBp, int buildDiscountBp)
        {
            LogisticsBp = ClampBp(logisticsBp, nameof(logisticsBp));
            BuildDiscountBp = ClampBp(buildDiscountBp, nameof(buildDiscountBp));
        }

        public SkillTraits Clone()
        {
            return new SkillTraits(LogisticsBp, BuildDiscountBp);
        }

        internal static int ClampBp(int value, string name)
        {
            if (value < 0 || value > 10000)
            {
                throw new ArgumentOutOfRangeException(name, "Basis-point value must be in 0..10000.");
            }

            return value;
        }
    }

    /// <summary>Combat equipment traits (basis points).</summary>
    public sealed class WeaponryTraits
    {
        public int BallisticBp { get; set; }
        public int ReloadBp { get; set; }
        public int ArmorBp { get; set; }

        public WeaponryTraits()
        {
        }

        public WeaponryTraits(int ballisticBp, int reloadBp, int armorBp)
        {
            BallisticBp = SkillTraits.ClampBp(ballisticBp, nameof(ballisticBp));
            ReloadBp = SkillTraits.ClampBp(reloadBp, nameof(reloadBp));
            ArmorBp = SkillTraits.ClampBp(armorBp, nameof(armorBp));
        }

        public WeaponryTraits Clone()
        {
            return new WeaponryTraits(BallisticBp, ReloadBp, ArmorBp);
        }
    }

    /// <summary>Behavior/doctrine bias traits (basis points; 5000 = neutral).</summary>
    public sealed class MindTraits
    {
        public int DoctrineBp { get; set; }
        public int AggressionBp { get; set; }
        public int DiplomaticBiasBp { get; set; }

        public MindTraits()
        {
        }

        public MindTraits(int doctrineBp, int aggressionBp, int diplomaticBiasBp)
        {
            DoctrineBp = SkillTraits.ClampBp(doctrineBp, nameof(doctrineBp));
            AggressionBp = SkillTraits.ClampBp(aggressionBp, nameof(aggressionBp));
            DiplomaticBiasBp = SkillTraits.ClampBp(diplomaticBiasBp, nameof(diplomaticBiasBp));
        }

        public MindTraits Clone()
        {
            return new MindTraits(DoctrineBp, AggressionBp, DiplomaticBiasBp);
        }
    }

    /// <summary>
    /// Deterministic lineage DNA. Mutations are derived from SplitMix64 only.
    /// </summary>
    public sealed class LineageDna
    {
        public ulong Seed { get; set; }
        public int Generation { get; set; }
        public int MutationSaltBp { get; set; }

        public LineageDna()
        {
        }

        public LineageDna(ulong seed, int generation, int mutationSaltBp)
        {
            if (generation < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(generation), "Generation must be non-negative.");
            }

            Seed = seed;
            Generation = generation;
            MutationSaltBp = SkillTraits.ClampBp(mutationSaltBp, nameof(mutationSaltBp));
        }

        public LineageDna Clone()
        {
            return new LineageDna(Seed, Generation, MutationSaltBp);
        }

        /// <summary>
        /// Produces a deterministic child lineage from this seed. No randomness source other than SplitMix64.
        /// </summary>
        public LineageDna DeriveMutation()
        {
            ulong state = Seed ^ ((ulong)(uint)Generation * 0xD1B54A32D192ED03UL);
            ulong nextSeed = SplitMix64.Next(ref state);
            int salt = SplitMix64.NextBasisPoints(ref state);
            return new LineageDna(nextSeed, Generation + 1, salt);
        }

        /// <summary>
        /// Applies a deterministic mutation to a basis-point trait value, clamped to 0..10000.
        /// </summary>
        public int MutateBasisPoints(int baseBp, int maxDeltaBp)
        {
            SkillTraits.ClampBp(baseBp, nameof(baseBp));
            ulong state = Seed ^ ((ulong)(uint)MutationSaltBp * 0xA24BAED4963EE407UL) ^ (ulong)(uint)baseBp;
            int delta = SplitMix64.NextSignedDeltaBp(ref state, maxDeltaBp);
            long mutated = (long)baseBp + delta;
            if (mutated < 0)
            {
                return 0;
            }

            if (mutated > 10000L)
            {
                return 10000;
            }

            return (int)mutated;
        }
    }

    public sealed class UnitTraitRecord
    {
        public TraitKey Key { get; set; }
        public SkillTraits Skills { get; set; } = new SkillTraits();
        public WeaponryTraits Weaponry { get; set; } = new WeaponryTraits();
        public MindTraits Mind { get; set; } = new MindTraits();
        public LineageDna Lineage { get; set; } = new LineageDna(1UL, 0, 0);

        public UnitTraitRecord Clone()
        {
            return new UnitTraitRecord
            {
                Key = Key,
                Skills = (Skills ?? new SkillTraits()).Clone(),
                Weaponry = (Weaponry ?? new WeaponryTraits()).Clone(),
                Mind = (Mind ?? new MindTraits()).Clone(),
                Lineage = (Lineage ?? new LineageDna(1UL, 0, 0)).Clone()
            };
        }
    }

    /// <summary>
    /// traits.v1 additive side-table keyed by (PolityId, UnitId, TraitSetVersion).
    /// Keeps trait growth out of core save structs.
    /// </summary>
    public sealed class WorldBoxTraitsOverlay
    {
        public const string FormatKey = "__civis_traits_overlay_format";
        public const int CurrentFormatVersion = 1;

        private readonly SortedDictionary<uint, SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>> _byPolity =
            new SortedDictionary<uint, SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>>();

        public int RecordCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<uint, SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>> polity in _byPolity)
                {
                    foreach (KeyValuePair<uint, SortedDictionary<int, UnitTraitRecord>> unit in polity.Value)
                    {
                        count += unit.Value.Count;
                    }
                }

                return count;
            }
        }

        public void Set(UnitTraitRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            ValidateRecord(record);
            TraitKey key = record.Key;

            SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>> byUnit;
            if (!_byPolity.TryGetValue(key.PolityId, out byUnit))
            {
                byUnit = new SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>();
                _byPolity[key.PolityId] = byUnit;
            }

            SortedDictionary<int, UnitTraitRecord> byVersion;
            if (!byUnit.TryGetValue(key.UnitId, out byVersion))
            {
                byVersion = new SortedDictionary<int, UnitTraitRecord>();
                byUnit[key.UnitId] = byVersion;
            }

            byVersion[key.TraitSetVersion] = record.Clone();
        }

        public bool TryGet(uint polityId, uint unitId, int traitSetVersion, out UnitTraitRecord record)
        {
            record = null;
            SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>> byUnit;
            if (!_byPolity.TryGetValue(polityId, out byUnit))
            {
                return false;
            }

            SortedDictionary<int, UnitTraitRecord> byVersion;
            if (!byUnit.TryGetValue(unitId, out byVersion))
            {
                return false;
            }

            UnitTraitRecord found;
            if (!byVersion.TryGetValue(traitSetVersion, out found))
            {
                return false;
            }

            record = found.Clone();
            return true;
        }

        public bool Remove(uint polityId, uint unitId, int traitSetVersion)
        {
            SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>> byUnit;
            if (!_byPolity.TryGetValue(polityId, out byUnit))
            {
                return false;
            }

            SortedDictionary<int, UnitTraitRecord> byVersion;
            if (!byUnit.TryGetValue(unitId, out byVersion))
            {
                return false;
            }

            bool removed = byVersion.Remove(traitSetVersion);
            if (byVersion.Count == 0)
            {
                byUnit.Remove(unitId);
            }

            if (byUnit.Count == 0)
            {
                _byPolity.Remove(polityId);
            }

            return removed;
        }

        public List<UnitTraitRecord> SnapshotOrdered()
        {
            var list = new List<UnitTraitRecord>(RecordCount);
            foreach (KeyValuePair<uint, SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>> polity in _byPolity)
            {
                foreach (KeyValuePair<uint, SortedDictionary<int, UnitTraitRecord>> unit in polity.Value)
                {
                    foreach (KeyValuePair<int, UnitTraitRecord> version in unit.Value)
                    {
                        list.Add(version.Value.Clone());
                    }
                }
            }

            return list;
        }

        public byte[] Serialize()
        {
            using (var stream = new MemoryKeyedStream())
            {
                var root = new KeyedBlockWriter();
                root.WriteInt32(FormatKey, CurrentFormatVersion);
                root.WriteInt32("record_count", RecordCount);

                int polityIndex = 0;
                foreach (KeyValuePair<uint, SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>>> polity in _byPolity)
                {
                    string polityKey = "p_" + polityIndex.ToString(CultureInfo.InvariantCulture);
                    SortedDictionary<uint, SortedDictionary<int, UnitTraitRecord>> byUnit = polity.Value;
                    root.WriteBlock(polityKey, pBlock =>
                    {
                        pBlock.WriteUInt32("polity_id", polity.Key);
                        pBlock.WriteInt32("unit_count", byUnit.Count);

                        int unitIndex = 0;
                        foreach (KeyValuePair<uint, SortedDictionary<int, UnitTraitRecord>> unit in byUnit)
                        {
                            string unitKey = "u_" + unitIndex.ToString(CultureInfo.InvariantCulture);
                            SortedDictionary<int, UnitTraitRecord> byVersion = unit.Value;
                            pBlock.WriteBlock(unitKey, uBlock =>
                            {
                                uBlock.WriteUInt32("unit_id", unit.Key);
                                uBlock.WriteInt32("version_count", byVersion.Count);

                                int versionIndex = 0;
                                foreach (KeyValuePair<int, UnitTraitRecord> version in byVersion)
                                {
                                    string versionKey = "v_" + versionIndex.ToString(CultureInfo.InvariantCulture);
                                    UnitTraitRecord record = version.Value;
                                    uBlock.WriteBlock(versionKey, vBlock =>
                                    {
                                        vBlock.WriteInt32("trait_set_version", record.Key.TraitSetVersion);
                                        WriteRecord(vBlock, record);
                                    });
                                    versionIndex++;
                                }
                            });
                            unitIndex++;
                        }
                    });
                    polityIndex++;
                }

                root.WriteInt32("polity_count", polityIndex);
                root.FlushTo(stream);
                return stream.ToArray();
            }
        }

        public static WorldBoxTraitsOverlay Deserialize(byte[] payload)
        {
            if (payload == null || payload.Length == 0)
            {
                throw new InvalidDataException("Traits overlay payload is null or empty.");
            }

            using (var ms = new MemoryStream(payload, writable: false))
            using (var reader = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                IKeyedReader keyedReader = new BinaryKeyedReaderAdapter(reader);
                KeyedBlockReader root = KeyedBlockReader.ReadFrom(keyedReader);

                if (KeyedCodec.StrictUnknownKeys)
                {
                    RejectUnknownRootKeys(root);
                }

                if (!root.TryGetInt32(FormatKey, out int formatVersion))
                {
                    throw new InvalidDataException("Missing traits overlay format key '" + FormatKey + "'.");
                }

                if (formatVersion != CurrentFormatVersion)
                {
                    throw new InvalidDataException(
                        "Unsupported traits overlay format version: " + formatVersion.ToString(CultureInfo.InvariantCulture)
                        + " (expected " + CurrentFormatVersion.ToString(CultureInfo.InvariantCulture) + ").");
                }

                var overlay = new WorldBoxTraitsOverlay();
                int polityCount = root.GetInt32("polity_count", 0);
                ValidateEncodedCount(polityCount, "polity_count");
                for (int p = 0; p < polityCount; p++)
                {
                    string polityKey = "p_" + p.ToString(CultureInfo.InvariantCulture);
                    if (!root.Contains(polityKey) || !root.TryGetBlock(polityKey, out KeyedBlockReader pBlock))
                    {
                        if (KeyedCodec.StrictUnknownKeys)
                        {
                            throw new InvalidDataException("Missing polity block '" + polityKey + "'.");
                        }

                        continue;
                    }

                    uint polityId = pBlock.GetUInt32("polity_id", 0u);
                    int unitCount = pBlock.GetInt32("unit_count", 0);
                    ValidateEncodedCount(unitCount, "unit_count");
                    for (int u = 0; u < unitCount; u++)
                    {
                        string unitKey = "u_" + u.ToString(CultureInfo.InvariantCulture);
                        if (!pBlock.Contains(unitKey) || !pBlock.TryGetBlock(unitKey, out KeyedBlockReader uBlock))
                        {
                            if (KeyedCodec.StrictUnknownKeys)
                            {
                                throw new InvalidDataException("Missing unit block '" + unitKey + "'.");
                            }

                            continue;
                        }

                        uint unitId = uBlock.GetUInt32("unit_id", 0u);
                        int versionCount = uBlock.GetInt32("version_count", 0);
                        ValidateEncodedCount(versionCount, "version_count");
                        for (int v = 0; v < versionCount; v++)
                        {
                            string versionKey = "v_" + v.ToString(CultureInfo.InvariantCulture);
                            if (!uBlock.Contains(versionKey) || !uBlock.TryGetBlock(versionKey, out KeyedBlockReader vBlock))
                            {
                                if (KeyedCodec.StrictUnknownKeys)
                                {
                                    throw new InvalidDataException("Missing version block '" + versionKey + "'.");
                                }

                                continue;
                            }

                            UnitTraitRecord record = ReadRecord(polityId, unitId, vBlock);
                            overlay.Set(record);
                        }
                    }
                }

                int expectedCount = root.Contains("record_count")
                    ? root.GetInt32("record_count", overlay.RecordCount)
                    : overlay.RecordCount;
                if (expectedCount != overlay.RecordCount)
                {
                    throw new InvalidDataException(
                        "Traits overlay record count mismatch: expected " + expectedCount.ToString(CultureInfo.InvariantCulture)
                        + " got " + overlay.RecordCount.ToString(CultureInfo.InvariantCulture) + ".");
                }

                return overlay;
            }
        }

        private static void ValidateEncodedCount(int count, string key)
        {
            if (count < 0 || count > CivisConstants.MaxFieldsPerBlock)
            {
                throw new InvalidDataException(
                    "Traits overlay " + key + " out of range: " + count.ToString(CultureInfo.InvariantCulture)
                    + " (expected 0.." + CivisConstants.MaxFieldsPerBlock.ToString(CultureInfo.InvariantCulture) + ").");
            }
        }

        private static void RejectUnknownRootKeys(KeyedBlockReader root)
        {
            var allowed = new HashSet<string>(StringComparer.Ordinal)
            {
                FormatKey,
                "record_count",
                "polity_count"
            };

            int polityCount = root.GetInt32("polity_count", 0);
            ValidateEncodedCount(polityCount, "polity_count");
            for (int p = 0; p < polityCount; p++)
            {
                allowed.Add("p_" + p.ToString(CultureInfo.InvariantCulture));
            }

            byte[] encoded = SerializeBlock(root);
            using (var ms = new MemoryStream(encoded, writable: false))
            using (var reader = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                var strictReader = new StrictKnownKeyBinaryReaderAdapter(reader, allowed);
                strictReader.ValidateRootKeys();
            }
        }

        private static byte[] SerializeBlock(KeyedBlockReader block)
        {
            using (var stream = new MemoryKeyedStream())
            {
                block.FlushTo(stream);
                return stream.ToArray();
            }
        }

        private sealed class StrictKnownKeyBinaryReaderAdapter : IKeyedReader
        {
            private readonly BinaryReader _reader;
            private readonly HashSet<string> _allowedKeys;

            public StrictKnownKeyBinaryReaderAdapter(BinaryReader reader, HashSet<string> allowedKeys)
            {
                _reader = reader ?? throw new ArgumentNullException(nameof(reader));
                _allowedKeys = allowedKeys ?? throw new ArgumentNullException(nameof(allowedKeys));
            }

            public void ValidateRootKeys()
            {
                int fieldCount = _reader.ReadInt32();
                for (int i = 0; i < fieldCount; i++)
                {
                    string key = _reader.ReadString();
                    if (!_allowedKeys.Contains(key))
                    {
                        throw new InvalidDataException("Unknown traits overlay root key '" + key + "'.");
                    }

                    KeyedCodec.SkipValue(this, (KeyedTypeTag)_reader.ReadByte());
                }
            }

            public void Read(out bool value) { value = _reader.ReadBoolean(); }
            public void Read(out byte value) { value = _reader.ReadByte(); }
            public void Read(out int value) { value = _reader.ReadInt32(); }
            public void Read(out uint value) { value = _reader.ReadUInt32(); }
            public void Read(out long value) { value = _reader.ReadInt64(); }
            public void Read(out float value) { value = _reader.ReadSingle(); }
            public void Read(out string value) { value = _reader.ReadString(); }
        }

        private static void ValidateRecord(UnitTraitRecord record)
        {
            if (record.Key.PolityId == 0u || record.Key.UnitId == 0u || record.Key.TraitSetVersion <= 0)
            {
                throw new ArgumentException("Trait record key is invalid.", nameof(record));
            }

            if (record.Skills == null || record.Weaponry == null || record.Mind == null || record.Lineage == null)
            {
                throw new ArgumentException("Trait record contains null trait sections.", nameof(record));
            }

            SkillTraits.ClampBp(record.Skills.LogisticsBp, "Skills.LogisticsBp");
            SkillTraits.ClampBp(record.Skills.BuildDiscountBp, "Skills.BuildDiscountBp");
            SkillTraits.ClampBp(record.Weaponry.BallisticBp, "Weaponry.BallisticBp");
            SkillTraits.ClampBp(record.Weaponry.ReloadBp, "Weaponry.ReloadBp");
            SkillTraits.ClampBp(record.Weaponry.ArmorBp, "Weaponry.ArmorBp");
            SkillTraits.ClampBp(record.Mind.DoctrineBp, "Mind.DoctrineBp");
            SkillTraits.ClampBp(record.Mind.AggressionBp, "Mind.AggressionBp");
            SkillTraits.ClampBp(record.Mind.DiplomaticBiasBp, "Mind.DiplomaticBiasBp");
            SkillTraits.ClampBp(record.Lineage.MutationSaltBp, "Lineage.MutationSaltBp");
            if (record.Lineage.Generation < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(record), "Lineage.Generation must be non-negative.");
            }
        }

        private static void WriteRecord(KeyedBlockWriter block, UnitTraitRecord record)
        {
            block.WriteBlock("skills", b =>
            {
                b.WriteInt32("logistics_bp", record.Skills.LogisticsBp);
                b.WriteInt32("build_discount_bp", record.Skills.BuildDiscountBp);
            });
            block.WriteBlock("weaponry", b =>
            {
                b.WriteInt32("ballistic_bp", record.Weaponry.BallisticBp);
                b.WriteInt32("reload_bp", record.Weaponry.ReloadBp);
                b.WriteInt32("armor_bp", record.Weaponry.ArmorBp);
            });
            block.WriteBlock("mind", b =>
            {
                b.WriteInt32("doctrine_bp", record.Mind.DoctrineBp);
                b.WriteInt32("aggression_bp", record.Mind.AggressionBp);
                b.WriteInt32("diplomatic_bias_bp", record.Mind.DiplomaticBiasBp);
            });
            block.WriteBlock("lineage", b =>
            {
                b.WriteUInt64Compat("seed", record.Lineage.Seed);
                b.WriteInt32("generation", record.Lineage.Generation);
                b.WriteInt32("mutation_salt_bp", record.Lineage.MutationSaltBp);
            });
        }

        private static UnitTraitRecord ReadRecord(uint polityId, uint unitId, KeyedBlockReader block)
        {
            int traitSetVersion = block.GetInt32("trait_set_version", 0);
            if (traitSetVersion <= 0)
            {
                throw new InvalidDataException(
                    "Missing or invalid trait_set_version in trait record (expected positive). Got "
                    + traitSetVersion.ToString(CultureInfo.InvariantCulture) + ".");
            }

            var record = new UnitTraitRecord
            {
                Key = new TraitKey(polityId, unitId, traitSetVersion)
            };

            if (block.Contains("skills") && block.TryGetBlock("skills", out KeyedBlockReader skills))
            {
                record.Skills = new SkillTraits(
                    skills.GetInt32("logistics_bp", 0),
                    skills.GetInt32("build_discount_bp", 0));
            }
            else if (KeyedCodec.StrictUnknownKeys)
            {
                throw new InvalidDataException("Missing skills block for trait record " + record.Key + ".");
            }

            if (block.Contains("weaponry") && block.TryGetBlock("weaponry", out KeyedBlockReader weaponry))
            {
                record.Weaponry = new WeaponryTraits(
                    weaponry.GetInt32("ballistic_bp", 0),
                    weaponry.GetInt32("reload_bp", 0),
                    weaponry.GetInt32("armor_bp", 0));
            }
            else if (KeyedCodec.StrictUnknownKeys)
            {
                throw new InvalidDataException("Missing weaponry block for trait record " + record.Key + ".");
            }

            if (block.Contains("mind") && block.TryGetBlock("mind", out KeyedBlockReader mind))
            {
                record.Mind = new MindTraits(
                    mind.GetInt32("doctrine_bp", 0),
                    mind.GetInt32("aggression_bp", 0),
                    mind.GetInt32("diplomatic_bias_bp", 0));
            }
            else if (KeyedCodec.StrictUnknownKeys)
            {
                throw new InvalidDataException("Missing mind block for trait record " + record.Key + ".");
            }

            if (block.Contains("lineage") && block.TryGetBlock("lineage", out KeyedBlockReader lineage))
            {
                ulong seed = lineage.GetUInt64Compat("seed", 0UL);
                int generation = lineage.GetInt32("generation", 0);
                int salt = lineage.GetInt32("mutation_salt_bp", 0);
                record.Lineage = new LineageDna(seed, generation, salt);
            }
            else if (KeyedCodec.StrictUnknownKeys)
            {
                throw new InvalidDataException("Missing lineage block for trait record " + record.Key + ".");
            }

            ValidateRecord(record);
            return record;
        }
    }

    /// <summary>
    /// Minimal adapter so overlay deserialization can read from a byte payload without depending
    /// on a ByteArrayKeyedReader type name.
    /// </summary>
    internal sealed class BinaryKeyedReaderAdapter : IKeyedReader
    {
        private readonly BinaryReader _reader;

        public BinaryKeyedReaderAdapter(BinaryReader reader)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        }

        public void Read(out bool value) { value = _reader.ReadBoolean(); }
        public void Read(out byte value) { value = _reader.ReadByte(); }
        public void Read(out int value) { value = _reader.ReadInt32(); }
        public void Read(out uint value) { value = _reader.ReadUInt32(); }
        public void Read(out long value) { value = _reader.ReadInt64(); }
        public void Read(out float value) { value = _reader.ReadSingle(); }
        public void Read(out string value) { value = _reader.ReadString(); }
    }

    internal static class KeyedBlockWriterCompat
    {
        public static void WriteUInt64Compat(this KeyedBlockWriter writer, string key, ulong value)
        {
            if (writer == null)
            {
                throw new ArgumentNullException(nameof(writer));
            }

            // Keyed codec stores signed int64; ulong is encoded as unchecked int64 bits.
            writer.WriteInt64(key, unchecked((long)value));
        }
    }

    internal static class KeyedBlockReaderCompat
    {
        public static ulong GetUInt64Compat(this KeyedBlockReader reader, string key, ulong fallback)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            if (!reader.TryGetInt64(key, out long raw))
            {
                return fallback;
            }

            return unchecked((ulong)raw);
        }
    }
}
