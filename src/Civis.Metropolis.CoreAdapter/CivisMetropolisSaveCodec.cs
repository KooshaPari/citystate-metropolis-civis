using System;
using System.IO;
using System.Text;
using Wsii.Civis.Core;

namespace Civis.Metropolis.CoreAdapter
{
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
        public string ModVersion { get; set; } = "0.1.0";
        public string CoreCommitSha { get; set; } = CoreSelfCheck.PinnedCoreCommitSha;
        public string ActivePackId { get; set; } = "modern-default";
        public float MapWorldSizeMeters { get; set; } = MapBoundsSnapshot.VanillaWorldSizeMeters;
        public int MapGridDimension { get; set; } = 16;
        public bool MapIsExtended { get; set; }
        public string SavedUtc { get; set; } = string.Empty;
        public string WorldChecksum { get; set; } = string.Empty;
        public CivisWorldState World { get; set; }
    }

    /// <summary>
    /// Versioned keyed persistence codec for Civis Metropolis.
    /// Wraps Wsii.Civis.Core.KeyedSerializer with a versioned outer keyed block
    /// (__civis_metropolis_save_format_version = 1), checksum verification,
    /// StrictTagMismatch test mode, unknown-key skip in production, and atomic temp+replace writes.
    /// </summary>
    public static class CivisMetropolisSaveCodec
    {
        public const string FormatVersionKey = "__civis_metropolis_save_format_version";
        public const int CurrentFormatVersion = 1;
        public const string DefaultFileName = "civis-state.dat";
        private const uint MagicHeader = 0x4D535643u; // "CVSM" little-endian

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

            string checksum = KeyedSerializer.WorldChecksum(envelope.World);
            string savedUtc = string.IsNullOrWhiteSpace(envelope.SavedUtc)
                ? DateTime.UtcNow.ToString("O")
                : envelope.SavedUtc;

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
