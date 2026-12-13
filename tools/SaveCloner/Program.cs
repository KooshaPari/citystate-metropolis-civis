using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using MemoryPack;

namespace Civis.Metropolis.SaveCloner
{
    /// <summary>
    /// Exact MemoryPack wire contract for global::SaveInfo in Citystate Metropolis's Assembly-CSharp.dll.
    /// Runtime metadata verification against Assembly-CSharp.dll fails closed if any field changes.
    /// </summary>
    [MemoryPackable]
    public partial class SaveInfoContract
    {
        public string cityName;
        public string saveName;
        public long saveUtcTicks;
        public int population;
        public bool isAutoSave;
        public double gdpPerCapita;
        public int saveVersion;
        public string[] mods;
        public int totalMonths;
    }

    internal static class Program
    {
        private const string DefaultManagedDir =
            @"C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis\Citystate Metropolis_Data\Managed";

        private static readonly (string Type, string Name)[] ExpectedSaveInfoSchema =
        {
            ("String", "cityName"),
            ("String", "saveName"),
            ("Int64", "saveUtcTicks"),
            ("Int32", "population"),
            ("Boolean", "isAutoSave"),
            ("Double", "gdpPerCapita"),
            ("Int32", "saveVersion"),
            ("String[]", "mods"),
            ("Int32", "totalMonths")
        };

        private static int Main(string[] args)
        {
            string sourceDir = null;
            string targetDir = null;
            string newCityName = null;
            string managedDir = DefaultManagedDir;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--source":
                        if (i + 1 < args.Length) sourceDir = args[++i];
                        break;
                    case "--target":
                        if (i + 1 < args.Length) targetDir = args[++i];
                        break;
                    case "--city-name":
                        if (i + 1 < args.Length) newCityName = args[++i];
                        break;
                    case "--managed-dir":
                        if (i + 1 < args.Length) managedDir = args[++i];
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(sourceDir)
                || string.IsNullOrWhiteSpace(targetDir)
                || string.IsNullOrWhiteSpace(newCityName))
            {
                Console.Error.WriteLine(
                    "Usage: SaveCloner --source <originalSaveDir> --target <clonedSaveDir> --city-name <newCityName> [--managed-dir <ManagedDir>]");
                return 2;
            }

            string fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTarget = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(fullSource, fullTarget, StringComparison.OrdinalIgnoreCase)
                || fullTarget.StartsWith(fullSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("SAFETY ABORT: --target cannot equal or be inside --source.");
                return 3;
            }

            if (!Directory.Exists(fullSource))
            {
                Console.Error.WriteLine("Source directory not found: " + fullSource);
                return 4;
            }

            if (!Directory.Exists(fullTarget))
            {
                Console.Error.WriteLine("Target cloned directory not found: " + fullTarget);
                return 5;
            }

            string assemblyCSharpPath = Path.Combine(managedDir, "Assembly-CSharp.dll");
            if (!File.Exists(assemblyCSharpPath))
            {
                Console.Error.WriteLine("Assembly-CSharp.dll not found at: " + assemblyCSharpPath);
                return 6;
            }

            try
            {
                VerifyAssemblyCSharpSaveInfoSchema(assemblyCSharpPath);
                return RunRewriteAndVerify(fullSource, fullTarget, newCityName);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR: " + ex);
                return 1;
            }
        }

        private static void VerifyAssemblyCSharpSaveInfoSchema(string assemblyPath)
        {
            var actual = new List<(string Type, string Name)>();
            using (var fs = File.OpenRead(assemblyPath))
            using (var pe = new PEReader(fs))
            {
                MetadataReader mr = pe.GetMetadataReader();
                foreach (TypeDefinitionHandle tdh in mr.TypeDefinitions)
                {
                    TypeDefinition td = mr.GetTypeDefinition(tdh);
                    if (mr.GetString(td.Name) != "SaveInfo" || !string.IsNullOrEmpty(mr.GetString(td.Namespace)))
                    {
                        continue;
                    }

                    var provider = new SimpleTypeNameProvider();
                    foreach (FieldDefinitionHandle fdh in td.GetFields())
                    {
                        FieldDefinition fd = mr.GetFieldDefinition(fdh);
                        if ((fd.Attributes & FieldAttributes.Static) != 0)
                        {
                            continue;
                        }

                        string typeName = fd.DecodeSignature(provider, null);
                        string fieldName = mr.GetString(fd.Name);
                        actual.Add((typeName, fieldName));
                    }

                    break;
                }
            }

            if (actual.Count != ExpectedSaveInfoSchema.Length)
            {
                throw new InvalidDataException(
                    "Assembly-CSharp.dll SaveInfo field count drift: expected "
                    + ExpectedSaveInfoSchema.Length + ", found " + actual.Count + ".");
            }

            for (int i = 0; i < ExpectedSaveInfoSchema.Length; i++)
            {
                if (actual[i].Type != ExpectedSaveInfoSchema[i].Type
                    || actual[i].Name != ExpectedSaveInfoSchema[i].Name)
                {
                    throw new InvalidDataException(
                        "Assembly-CSharp.dll SaveInfo field[" + i + "] drift: expected "
                        + ExpectedSaveInfoSchema[i].Type + " " + ExpectedSaveInfoSchema[i].Name
                        + ", found " + actual[i].Type + " " + actual[i].Name + ".");
                }
            }

            Console.WriteLine("Verified Assembly-CSharp.dll SaveInfo schema (" + actual.Count + " fields exact match).");
        }

        private static int RunRewriteAndVerify(string fullSource, string fullTarget, string newCityName)
        {
            Dictionary<string, string> sourceBefore = HashSaveInfos(fullSource);
            if (sourceBefore.Count == 0)
            {
                throw new InvalidOperationException("No saveInfo.csm files found under source: " + fullSource);
            }

            string[] targetFiles = Directory.GetFiles(fullTarget, "saveInfo.csm", SearchOption.AllDirectories);
            Array.Sort(targetFiles, StringComparer.OrdinalIgnoreCase);
            if (targetFiles.Length == 0)
            {
                throw new InvalidOperationException("No saveInfo.csm files found under target: " + fullTarget);
            }

            Console.WriteLine("Rewriting " + targetFiles.Length + " cloned saveInfo.csm file(s) -> cityName='" + newCityName + "'...");

            foreach (string file in targetFiles)
            {
                byte[] originalBytes = File.ReadAllBytes(file);
                SaveInfoContract info = MemoryPackSerializer.Deserialize<SaveInfoContract>(originalBytes);
                if (info == null)
                {
                    throw new InvalidDataException("Deserialized null SaveInfo from " + file);
                }

                string oldCity = info.cityName;
                string saveName = info.saveName;
                long utcTicks = info.saveUtcTicks;
                int pop = info.population;
                int saveVer = info.saveVersion;
                int modsCount = info.mods?.Length ?? 0;

                info.cityName = newCityName;

                byte[] updatedBytes = MemoryPackSerializer.Serialize(info);
                string tempPath = file + ".tmp." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(tempPath, updatedBytes);
                    File.Move(tempPath, file, overwrite: true);
                }
                catch
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                    throw;
                }

                SaveInfoContract verified = MemoryPackSerializer.Deserialize<SaveInfoContract>(File.ReadAllBytes(file));
                if (verified == null
                    || !string.Equals(verified.cityName, newCityName, StringComparison.Ordinal)
                    || !string.Equals(verified.saveName, saveName, StringComparison.Ordinal)
                    || verified.saveUtcTicks != utcTicks
                    || verified.population != pop
                    || verified.saveVersion != saveVer
                    || (verified.mods?.Length ?? 0) != modsCount)
                {
                    throw new InvalidOperationException("Read-back verification failed for " + file);
                }

                Console.WriteLine(
                    "  [REWRITTEN+VERIFIED] " + Path.GetRelativePath(fullTarget, file)
                    + " (saveName='" + saveName
                    + "', cityName: '" + oldCity + "' -> '" + verified.cityName
                    + "', pop=" + verified.population
                    + ", mods=" + modsCount
                    + ", bytes: " + originalBytes.Length + " -> " + updatedBytes.Length + ")");
            }

            Dictionary<string, string> sourceAfter = HashSaveInfos(fullSource);
            if (sourceBefore.Count != sourceAfter.Count)
            {
                throw new InvalidOperationException("Source saveInfo.csm file count changed!");
            }

            foreach (KeyValuePair<string, string> kv in sourceBefore)
            {
                if (!sourceAfter.TryGetValue(kv.Key, out string afterHash)
                    || !string.Equals(kv.Value, afterHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Source integrity violation on " + kv.Key);
                }

                Console.WriteLine("  [SOURCE UNTOUCHED] " + kv.Key + " SHA256=" + kv.Value);
            }

            Console.WriteLine("PASS: All cloned saveInfo.csm files rewritten to '" + newCityName + "' and source is 100% untouched.");
            return 0;
        }

        private static Dictionary<string, string> HashSaveInfos(string rootDir)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] files = Directory.GetFiles(rootDir, "saveInfo.csm", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            using (var sha = SHA256.Create())
            {
                foreach (string file in files)
                {
                    byte[] hash = sha.ComputeHash(File.ReadAllBytes(file));
                    string hex = BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
                    map[Path.GetRelativePath(rootDir, file)] = hex;
                }
            }

            return map;
        }

        private sealed class SimpleTypeNameProvider : ISignatureTypeProvider<string, object>
        {
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
                => reader.GetString(reader.GetTypeDefinition(handle).Name);
            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
                => reader.GetString(reader.GetTypeReference(handle).Name);
            public string GetSZArrayType(string elementType) => elementType + "[]";
            public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
                => genericType + "<" + string.Join(",", typeArguments) + ">";
            public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
            public string GetByReferenceType(string elementType) => elementType + "&";
            public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
            public string GetGenericMethodParameter(object genericContext, int index) => "M" + index;
            public string GetGenericTypeParameter(object genericContext, int index) => "T" + index;
            public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
            public string GetPinnedType(string elementType) => elementType;
            public string GetPointerType(string elementType) => elementType + "*";
            public string GetTypeFromSpecification(MetadataReader reader, object genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "spec";
        }
    }
}
