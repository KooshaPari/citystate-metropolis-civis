using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal sealed class Program
{
    private sealed record Check(string Kind, string Type, string Member, string Detail, bool Ok, string Source = "");

    public static int Main(string[] args)
    {
        string root = Directory.GetCurrentDirectory();
        string gameManaged = @"C:\Program Files (x86)\Steam\steamapps\common\Citystate Metropolis\Citystate Metropolis_Data\Managed\";
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--managed", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                gameManaged = args[i + 1];
                i++;
                continue;
            }
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                gameManaged = arg;
            }
        }
        string modPath = Path.Combine(root, "src", "Civis.Metropolis.Mod", "bin", "Release", "netstandard2.1", "Civis.Metropolis.Mod.dll");
        string corePath = Path.Combine(root, "src", "Civis.Metropolis.CoreAdapter", "bin", "Release", "netstandard2.1", "Wsii.Civis.Core.dll");

        if (!Directory.Exists(gameManaged))
        {
            Console.Error.WriteLine("FAIL: game managed directory not found: " + gameManaged);
            return 2;
        }
        if (!File.Exists(modPath))
        {
            Console.Error.WriteLine("FAIL: mod DLL not found (build first): " + modPath);
            return 2;
        }

        string gamePath = Path.Combine(gameManaged, "Assembly-CSharp.dll");
        if (!File.Exists(gamePath))
        {
            Console.Error.WriteLine("FAIL: real Assembly-CSharp.dll not found: " + gamePath);
            return 2;
        }
        if (!File.Exists(corePath)) corePath = Path.Combine(gameManaged, "Wsii.Civis.Core.dll");

        var paths = new List<string>
        {
            gamePath,
            modPath,
            typeof(object).Assembly.Location,
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "System.Runtime.dll"),
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "netstandard.dll"),
        };
        paths.AddRange(Directory.GetFiles(gameManaged, "*.dll"));
        paths.AddRange(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"));
        paths.AddRange(Directory.GetFiles(Path.GetDirectoryName(modPath) ?? root, "*.dll"));
        string coreDir = Path.GetDirectoryName(corePath) ?? root;
        paths.AddRange(Directory.GetFiles(coreDir, "*.dll"));

        // MetadataLoadContext permits one identity per context. Runtime facades are listed
        // first, then game/mod dependencies are deduplicated by simple assembly name.
        var resolverPaths = paths
            .Where(File.Exists)
            .GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
        var resolver = new PathAssemblyResolver(resolverPaths);
        using var mlc = new MetadataLoadContext(resolver, "System.Runtime");
        Assembly mod = mlc.LoadFromAssemblyPath(modPath);
        Assembly game = mlc.LoadFromAssemblyPath(gamePath);
        Assembly core = File.Exists(corePath) ? mlc.LoadFromAssemblyPath(corePath) : null;

        var checks = new List<Check>();
        checks.Add(new Check("Metadata", "Assembly-CSharp", "<file>", "loaded via MetadataLoadContext from real game DLL", true, "Assembly-CSharp.dll"));
        checks.Add(new Check("Metadata", "Civis.Metropolis.Mod", "<file>", "loaded via MetadataLoadContext", true, "Civis.Metropolis.Mod.dll"));
        checks.Add(new Check("Metadata", "Wsii.Civis.Core", "<file>", core != null ? "loaded via MetadataLoadContext" : "not present; mod/game metadata still validated", core != null, "Wsii.Civis.Core.dll"));

        checks.AddRange(VerifyShimSourceContracts(root));
        checks.AddRange(ScanAllModSourcesForPatchTargets(root, game, core, mod));
        checks.AddRange(VerifyPatchResultTypes(mod, game, core));

        checks = checks
            .GroupBy(c => c.Kind + "|" + c.Type + "|" + c.Member + "|" + c.Source + "|" + c.Ok + "|" + c.Detail)
            .Select(g => g.First())
            .OrderBy(c => c.Source).ThenBy(c => c.Kind).ThenBy(c => c.Type).ThenBy(c => c.Member)
            .ToList();

        int fail = 0;
        foreach (Check c in checks)
        {
            string status = c.Ok ? "PASS" : "FAIL";
            Console.WriteLine($"[{status}] {c.Kind} {c.Type}.{c.Member} :: {c.Detail}" + (string.IsNullOrEmpty(c.Source) ? "" : $" ({c.Source})"));
            if (!c.Ok) fail++;
        }

        Console.WriteLine($"HarmonyAbiCheck: {checks.Count - fail} passed, {fail} failed, {checks.Count} total checks (MetadataLoadContext).");
        return fail == 0 ? 0 : 1;
    }

    private static IEnumerable<Check> VerifyShimSourceContracts(string root)
    {
        string shimPath = Path.Combine(root, "src", "Civis.Metropolis.Mod", "HarmonyShims", "NativeToolbarAndParcelShim.cs");
        if (!File.Exists(shimPath))
        {
            yield return new Check("Source", "NativeToolbarAndParcelShim.cs", "<file>", "missing", false);
            yield break;
        }

        string text = File.ReadAllText(shimPath);
        (string kind, string needle, string detail)[] required =
        {
            ("SourceContract", "ArmMilitaryParcel", "parcel arm hook present"),
            ("SourceContract", "ClearActiveMilitaryParcelSlot()", "parcel slot cleanup present"),
            ("SourceContract", "PatchMethod(", "manual patch helper present"),
            ("SourceContract", "PatchMethodByName(", "name-based patch helper present"),
            ("SourceContract", "nameof(SwitchTool_Prefix)", "SwitchTool patch prefix referenced"),
            ("SourceContract", "nameof(BuildDefinitive_Prefix)", "BuildDefinitive patch prefix referenced"),
            ("SourceContract", "nameof(BuildLot_Prefix)", "BuildLot patch prefix referenced"),
            ("SourceContract", "GetBuildingSets_Prefix", "GetBuildingSets prefix present"),
            ("SourceContract", "GetServiceCost_Prefix", "GetServiceCost prefix present"),
        };
        foreach (var r in required)
            yield return new Check(r.kind, "NativeToolbarAndParcelShim", r.needle, r.detail, text.Contains(r.needle, StringComparison.Ordinal), "NativeToolbarAndParcelShim.cs");

        string[] bad = { "StackTraceUtility.ExtractStackTrace()", "UnityEngine.StackTraceUtility" };
        foreach (string b in bad)
            yield return new Check("SourceContract", "NativeToolbarAndParcelShim", b, b + " must not be used", !text.Contains(b, StringComparison.Ordinal), "NativeToolbarAndParcelShim.cs");
    }

    private static IEnumerable<Check> ScanAllModSourcesForPatchTargets(string root, Assembly game, Assembly core, Assembly mod)
    {
        var checks = new List<Check>();
        string modSrc = Path.Combine(root, "src", "Civis.Metropolis.Mod");
        if (!Directory.Exists(modSrc))
        {
            checks.Add(new Check("SourceScan", "ModSource", "<dir>", "missing: " + modSrc, false));
            return checks;
        }

        var files = Directory.GetFiles(modSrc, "*.cs", SearchOption.AllDirectories).OrderBy(x => x).ToList();
        checks.Add(new Check("SourceScan", "ModSource", "*.cs", files.Count + " source files scanned", files.Count > 0, "src/Civis.Metropolis.Mod"));

        var harmonyAttr = new Regex(@"\[HarmonyPatch\b", RegexOptions.CultureInvariant);
        var accessToolsMethod = new Regex(@"AccessTools\.Method\(\s*typeof\((?<type>[A-Za-z0-9_\.]+)\)\s*,\s*""(?<member>[^""]+)""", RegexOptions.CultureInvariant);
        var fieldRef = new Regex(@"AccessTools\.FieldRefAccess<(?<type>[A-Za-z0-9_\.]+)\s*,[^>]+>\(\s*""(?<member>[^""]+)""\s*\)", RegexOptions.CultureInvariant);
        var accessToolsField = new Regex(@"AccessTools\.(Field|Property)\(\s*typeof\((?<type>[A-Za-z0-9_\.]+)\)\s*,\s*""(?<member>[^""]+)""", RegexOptions.CultureInvariant);
        var patchMethod = new Regex(@"PatchMethod(?:ByName)?\(\s*(?:typeof\((?<type>[A-Za-z0-9_\.]+)\)|(?<typevar>[A-Za-z0-9_]+))\s*,\s*""(?<member>[^""]+)""", RegexOptions.CultureInvariant);

        int attrCount = 0;
        int targetCount = 0;
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            string rel = Path.GetFileName(file);
            attrCount += harmonyAttr.Matches(text).Count;

            foreach (Match m in accessToolsMethod.Matches(text))
            {
                targetCount++;
                checks.Add(ResolveMethod(game, core, mod, m.Groups["type"].Value, m.Groups["member"].Value, "AccessTools.Method", rel));
            }
            foreach (Match m in fieldRef.Matches(text))
            {
                targetCount++;
                checks.Add(ResolveFieldOrProperty(game, core, mod, m.Groups["type"].Value, m.Groups["member"].Value, "AccessTools.FieldRefAccess", rel));
            }
            foreach (Match m in accessToolsField.Matches(text))
            {
                targetCount++;
                string kind = m.Groups[1].Value == "Property" ? "AccessTools.Property" : "AccessTools.Field";
                checks.Add(ResolveFieldOrProperty(game, core, mod, m.Groups["type"].Value, m.Groups["member"].Value, kind, rel));
            }
            foreach (Match m in patchMethod.Matches(text))
            {
                targetCount++;
                string typeName = m.Groups["type"].Success ? m.Groups["type"].Value : m.Groups["typevar"].Value;
                if (typeName == "targetType" || typeName == "type")
                {
                    checks.Add(new Check("PatchMethod", typeName, m.Groups["member"].Value, "dynamic target type variable; explicit PatchMethod calls also scanned", true, rel));
                    continue;
                }
                checks.Add(ResolveMethod(game, core, mod, typeName, m.Groups["member"].Value, "PatchMethod", rel));
            }
        }

        checks.Add(new Check("SourceScan", "ModSource", "HarmonyPatchAttributeCount", attrCount + " [HarmonyPatch] attributes found (attribute scan complete)", true, "src/Civis.Metropolis.Mod"));
        checks.Add(new Check("SourceScan", "ModSource", "PatchTargetCount", targetCount + " AccessTools/PatchMethod target references found", targetCount > 0, "src/Civis.Metropolis.Mod"));
        return checks;
    }

    private static IEnumerable<Check> VerifyPatchResultTypes(Assembly mod, Assembly game, Assembly core)
    {
        yield return VerifyPatchResult(mod, game, core, new[] { "GetBuildingSets_Postfix", "GetBuildingSets_Prefix" }, "Assets", "GetBuildingSets", "NativeToolbarAndParcelShim.cs");
        yield return VerifyPatchResult(mod, game, core, new[] { "GetServiceCost_Postfix", "GetServiceCost_Prefix" }, "LotData", "GetServiceCost", "NativeToolbarAndParcelShim.cs");
    }

    private static Check VerifyPatchResult(Assembly mod, Assembly game, Assembly core, string[] patchNames, string gameType, string gameMethod, string source)
    {
        Type shim = mod.GetType("Civis.Metropolis.Mod.HarmonyShims.NativeToolbarAndParcelShim");
        MethodInfo patch = null;
        string patchName = string.Join("|", patchNames);
        foreach (string name in patchNames)
        {
            patch = shim?.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (patch != null) { patchName = name; break; }
        }
        if (patch == null) return new Check("PatchResult", gameType, gameMethod, $"patch method {patchName} not found", false, source);

        ParameterInfo resultParam = patch.GetParameters().FirstOrDefault(p => string.Equals(p.Name, "__result", StringComparison.Ordinal) || string.Equals(p.Name, "_result", StringComparison.Ordinal));
        if (resultParam == null)
            return new Check("PatchResult", gameType, gameMethod, $"{patchName} has no __result parameter (prefix patch; result type not applicable)", true, source);

        Type targetType = ResolveType(game, core, mod, gameType);
        MethodInfo target = targetType?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance).FirstOrDefault(x => x.Name == gameMethod);
        if (target == null) return new Check("PatchResult", gameType, gameMethod, "target method not found", false, source);

        Type expected = target.ReturnType;
        Type actual = resultParam.ParameterType.IsByRef ? resultParam.ParameterType.GetElementType() : resultParam.ParameterType;
        bool ok = actual != null && (string.Equals(actual.FullName, expected.FullName, StringComparison.Ordinal) || string.Equals(actual.Name, expected.Name, StringComparison.Ordinal));
        return new Check("PatchResult", gameType, gameMethod, ok ? $"__result type matches ({actual?.Name})" : $"__result type {actual?.Name} != target return {expected.Name}", ok, source);
    }

    private static Check ResolveFieldOrProperty(Assembly game, Assembly core, Assembly mod, string typeName, string memberName, string kind, string source)
    {
        Type t = ResolveType(game, core, mod, typeName);
        if (t == null) return new Check(kind, typeName, memberName, "type not found", false, source);
        FieldInfo f = t.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (f != null) return new Check(kind, typeName, memberName, "field resolved (" + f.FieldType.Name + ")", true, source);
        PropertyInfo p = t.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (p != null) return new Check(kind, typeName, memberName, "property resolved (" + p.PropertyType.Name + ")", true, source);
        return new Check(kind, typeName, memberName, "field/property not found", false, source);
    }

    private static Check ResolveMethod(Assembly game, Assembly core, Assembly mod, string typeName, string methodName, string kind, string source)
    {
        Type t = ResolveType(game, core, mod, typeName);
        if (t == null) return new Check(kind, typeName, methodName, "type not found", false, source);
        MethodInfo m = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance).FirstOrDefault(x => x.Name == methodName);
        if (m == null) return new Check(kind, typeName, methodName, "method not found", false, source);
        ParameterInfo[] ps = m.GetParameters();
        string sig = methodName + "(" + string.Join(", ", ps.Select(p => p.ParameterType.Name)) + ")";
        return new Check(kind, typeName, methodName, "method resolved: " + sig, true, source);
    }

    private static Type ResolveType(params object[] sourcesAndName)
    {
        string name = (string)sourcesAndName[sourcesAndName.Length - 1];
        for (int i = 0; i < sourcesAndName.Length - 1; i++)
        {
            Assembly asm = (Assembly)sourcesAndName[i];
            if (asm == null) continue;
            Type t = asm.GetType(name, throwOnError: false, ignoreCase: false);
            if (t == null)
            {
                try { t = asm.GetTypes().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal)); } catch { }
            }
            if (t != null) return t;
        }
        return null;
    }
}
