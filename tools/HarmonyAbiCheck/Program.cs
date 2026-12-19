using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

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

        var resolver = new GameResolver(gameManaged);
        AssemblyLoadContext alc = new AssemblyLoadContext("HarmonyAbiCheck", isCollectible: true);
        alc.Resolving += (_, name) =>
        {
            Assembly resolved = resolver.Resolve(alc, name);
            if (resolved != null) return resolved;
            string modBin = Path.GetDirectoryName(modPath) ?? root;
            string candidate = Path.Combine(modBin, name.Name + ".dll");
            if (File.Exists(candidate)) return alc.LoadFromAssemblyPath(Path.GetFullPath(candidate));
            string coreBin = Path.Combine(root, "src", "Civis.Metropolis.CoreAdapter", "bin", "Release", "netstandard2.1", name.Name + ".dll");
            if (File.Exists(coreBin)) return alc.LoadFromAssemblyPath(Path.GetFullPath(coreBin));
            return null;
        };

        Assembly mod = alc.LoadFromAssemblyPath(modPath);
        Assembly game = resolver.Resolve(alc, new AssemblyName("Assembly-CSharp")) ?? throw new InvalidOperationException("Could not load Assembly-CSharp");
        Assembly core = resolver.Resolve(alc, new AssemblyName("Wsii.Civis.Core"));
        if (core == null)
        {
            string[] candidates = new[]
            {
                Path.Combine(root, "src", "Civis.Metropolis.CoreAdapter", "bin", "Release", "netstandard2.1", "Wsii.Civis.Core.dll"),
                Path.Combine(root, "src", "Civis.Metropolis.Mod", "bin", "Release", "netstandard2.1", "Wsii.Civis.Core.dll"),
                Path.Combine(gameManaged, "Wsii.Civis.Core.dll"),
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c)) { core = alc.LoadFromAssemblyPath(Path.GetFullPath(c)); break; }
            }
        }
        if (core == null) throw new InvalidOperationException("Could not load Wsii.Civis.Core (searched game managed and build outputs)");

        List<Check> checks = new List<Check>();
        checks.AddRange(VerifyShimSourceContracts(root));
        checks.AddRange(VerifyGameContracts(game, core, mod));

        int fail = 0;
        foreach (Check c in checks)
        {
            string status = c.Ok ? "PASS" : "FAIL";
            Console.WriteLine($"[{status}] {c.Kind} {c.Type}.{c.Member} :: {c.Detail}" + (string.IsNullOrEmpty(c.Source) ? "" : $" ({c.Source})"));
            if (!c.Ok) fail++;
        }

        Console.WriteLine($"HarmonyAbiCheck: {checks.Count - fail} passed, {fail} failed.");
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
            ("SourceContract", "nameof(SwitchTool_Prefix)", "SwitchTool patch prefix referenced"),
            ("SourceContract", "nameof(BuildDefinitive_Prefix)", "BuildDefinitive patch prefix referenced"),
            ("SourceContract", "nameof(BuildLot_Prefix)", "BuildLot patch prefix referenced"),
            ("SourceContract", "GetBuildingSets_Prefix", "GetBuildingSets prefix present"),
            ("SourceContract", "GetServiceCost_Prefix", "GetServiceCost prefix present"),
        };
        foreach (var r in required)
            yield return new Check(r.kind, "NativeToolbarAndParcelShim", r.needle, r.detail, text.Contains(r.needle, StringComparison.Ordinal), "NativeToolbarAndParcelShim.cs");

        string[] bad =
        {
            "StackTraceUtility.ExtractStackTrace()",
            "UnityEngine.StackTraceUtility",
        };
        foreach (string b in bad)
            yield return new Check("SourceContract", "NativeToolbarAndParcelShim", b, b + " must not be used", !text.Contains(b, StringComparison.Ordinal), "NativeToolbarAndParcelShim.cs");
    }

    private static IEnumerable<Check> VerifyGameContracts(Assembly game, Assembly core, Assembly mod)
    {
        var checks = new List<Check>();

        foreach (var typeName in new[] { "ToolManager", "ButtonSpriteGroup", "Assets", "LotTool", "LotData" })
        {
            Type t = ResolveType(game, core, mod, typeName);
            checks.Add(new Check("RequiredGameType", typeName, "<type>", t != null ? "resolved" : "type not found", t != null, "NativeToolbarAndParcelShim.cs"));
        }
        foreach (var typeName in new[] { "GodUI", "BottomButtons" })
        {
            Type t = ResolveType(game, core, mod, typeName);
            if (t != null) checks.Add(new Check("OptionalGameType", typeName, "<type>", "resolved", true, "NativeToolbarAndParcelShim.cs"));
            else checks.Add(new Check("OptionalGameType", typeName, "<type>", "not present in this game build (ok if no patch targets it)", true, "NativeToolbarAndParcelShim.cs"));
        }

        // Actual targets used by NativeToolbarAndParcelShim (attribute patches + reflection calls/field access).
        checks.Add(ResolveMethod(game, core, mod, "ToolManager", "SwitchTool", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "ToolManager", "CloseTools", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "ToolManager", "DisableAllButtonGroups", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "ToolManager", "OpenBottomRight", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "ButtonSpriteGroup", "SelectButton", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "LotTool", "BuildDefinitive", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "LotTool", "BuildLot", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "Assets", "GetBuildingSets", "PatchTarget", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveMethod(game, core, mod, "LotData", "GetServiceCost", "PatchTarget", "NativeToolbarAndParcelShim.cs"));

        checks.Add(ResolveProperty(game, core, mod, "Assets", "allBuildingSets", "FieldAccess", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveProperty(game, core, mod, "LotTool", "lotUnitPreview", "FieldAccess", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveField(game, core, mod, "ToolManager", "openMainTool", "FieldAccess", "NativeToolbarAndParcelShim.cs"));
        checks.Add(ResolveField(game, core, mod, "ToolManager", "toolsSpriteGroup", "FieldAccess", "NativeToolbarAndParcelShim.cs"));

        checks.Add(VerifyPatchResult(mod, game, core, new[] { "GetBuildingSets_Postfix", "GetBuildingSets_Prefix" }, "Assets", "GetBuildingSets", "NativeToolbarAndParcelShim.cs"));
        checks.Add(VerifyPatchResult(mod, game, core, new[] { "GetServiceCost_Postfix", "GetServiceCost_Prefix" }, "LotData", "GetServiceCost", "NativeToolbarAndParcelShim.cs"));

        return checks;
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

    private static Check ResolveProperty(Assembly game, Assembly core, Assembly mod, string typeName, string propName, string kind, string source)
    {
        Type t = ResolveType(game, core, mod, typeName);
        if (t == null) return new Check(kind, typeName, propName, "type not found", false, source);
        PropertyInfo p = t.GetProperty(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (p != null) return new Check(kind, typeName, propName, "property resolved", true, source);
        FieldInfo f = t.GetField(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (f != null) return new Check(kind, typeName, propName, "field resolved (name matched as field)", true, source);
        return new Check(kind, typeName, propName, "property/field not found", false, source);
    }

    private static Check ResolveField(Assembly game, Assembly core, Assembly mod, string typeName, string fieldName, string kind, string source)
    {
        Type t = ResolveType(game, core, mod, typeName);
        if (t == null) return new Check(kind, typeName, fieldName, "type not found", false, source);
        FieldInfo f = t.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (f != null) return new Check(kind, typeName, fieldName, "field resolved", true, source);
        PropertyInfo p = t.GetProperty(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
        if (p != null) return new Check(kind, typeName, fieldName, "property resolved (name matched as property)", true, source);
        return new Check(kind, typeName, fieldName, "field/property not found", false, source);
    }

    private static Check ResolveMethod(Assembly game, Assembly core, Assembly mod, string typeName, string methodName, string kind, string source)
    {
        Type t = ResolveType(game, core, mod, typeName);
        if (t == null) return new Check(kind, typeName, methodName, "type not found", false, source);
        MethodInfo m = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance).FirstOrDefault(x => x.Name == methodName);
        return new Check(kind, typeName, methodName, m != null ? "method resolved" : "method not found", m != null, source);
    }

    private static Type ResolveType(params object[] sourcesAndName)
    {
        string name = (string)sourcesAndName[sourcesAndName.Length - 1];
        for (int i = 0; i < sourcesAndName.Length - 1; i++)
        {
            Assembly asm = (Assembly)sourcesAndName[i];
            Type t = asm.GetTypes().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal) || string.Equals(x.FullName, name, StringComparison.Ordinal));
            if (t != null) return t;
        }
        return null;
    }

    private sealed class GameResolver
    {
        private readonly Dictionary<string, string> _paths;
        public GameResolver(string managedDir)
        {
            _paths = Directory.GetFiles(managedDir, "*.dll").ToDictionary(Path.GetFileNameWithoutExtension, p => p, StringComparer.OrdinalIgnoreCase);
        }
        public Assembly Resolve(AssemblyLoadContext alc, AssemblyName name)
        {
            if (name.Name != null && _paths.TryGetValue(name.Name, out string path))
                return alc.LoadFromAssemblyPath(path);
            return null;
        }
    }
}
