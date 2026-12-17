using System;
using System.Reflection;
using HarmonyLib;

namespace Civis.Metropolis.Mod.HarmonyShims
{
    /// <summary>
    /// Fail-soft Harmony patches for:
    /// 1. Native bottom toolbar integration (ToolManager.SwitchTool, DisableAllButtonGroups, CloseTools).
    /// 2. Custom military/logistics ServiceType.None40..None49 BuildingSets mapping (Assets.GetBuildingSets).
    /// </summary>
    public static class NativeToolbarAndParcelShim
    {
        public const int FirstCivisServiceSlot = (int)ServiceType.None40;
        public const int LastCivisServiceSlot = (int)ServiceType.None49;
        public const string CivisToolButtonId = "Civis";

        private const string HarmonyId = "kooshapari.civismetropolis.nativetoolbar";

        private static Harmony _harmony;
        private static bool _installed;
        private static CivisMetropolisMod _mod;

        public static string StatusSummary { get; private set; } = "UNINITIALIZED";

        public static bool IsCivisServiceSlot(ServiceType service)
        {
            int v = (int)service;
            return v >= FirstCivisServiceSlot && v <= LastCivisServiceSlot;
        }

        public static void Install(CivisMetropolisMod mod)
        {
            _mod = mod;
            if (_installed)
            {
                return;
            }

            _installed = true;
            int patched = 0;
            int failed = 0;

            try
            {
                _harmony = new Harmony(HarmonyId);

                if (PatchMethod(
                    typeof(ToolManager),
                    "SwitchTool",
                    new[] { typeof(string) },
                    prefix: nameof(SwitchTool_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                if (PatchMethod(
                    typeof(ToolManager),
                    "DisableAllButtonGroups",
                    Type.EmptyTypes,
                    prefix: null,
                    postfix: nameof(DisableAllButtonGroups_Postfix)))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                if (PatchMethod(
                    typeof(ToolManager),
                    "CloseTools",
                    Type.EmptyTypes,
                    prefix: null,
                    postfix: nameof(CloseTools_Postfix)))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                if (PatchMethod(
                    typeof(Assets),
                    "GetBuildingSets",
                    new[] { typeof(LotUnit) },
                    prefix: nameof(GetBuildingSets_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                StatusSummary = failed == 0
                    ? ("HEALTHY (" + patched + "/4 patches)")
                    : ("DEGRADED (" + patched + "/4 patches)");
                _mod?.Log("[CivisMetropolis] NativeToolbarAndParcelShim: " + StatusSummary);
            }
            catch (Exception ex)
            {
                StatusSummary = "FAILED (" + ex.Message + ")";
                _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim install warning: " + ex.Message);
            }
        }

        private static bool PatchMethod(
            Type targetType,
            string methodName,
            Type[] paramTypes,
            string prefix,
            string postfix)
        {
            try
            {
                MethodInfo target = AccessTools.Method(targetType, methodName, paramTypes);
                if (target == null)
                {
                    return false;
                }

                HarmonyMethod pre = !string.IsNullOrEmpty(prefix)
                    ? new HarmonyMethod(typeof(NativeToolbarAndParcelShim), prefix)
                    : null;
                HarmonyMethod post = !string.IsNullOrEmpty(postfix)
                    ? new HarmonyMethod(typeof(NativeToolbarAndParcelShim), postfix)
                    : null;

                _harmony.Patch(target, prefix: pre, postfix: post);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool SwitchTool_Prefix(ToolManager __instance, string buttonClicked)
        {
            if (!string.Equals(buttonClicked, CivisToolButtonId, StringComparison.Ordinal))
            {
                return true;
            }

            NativeCivisBottomToolbar toolbar = _mod?.NativeBottomToolbar;
            if (toolbar == null || !toolbar.IsInstalled)
            {
                return true;
            }

            try
            {
                bool same = string.Equals(__instance.openMainTool, CivisToolButtonId, StringComparison.Ordinal);
                __instance.CloseTools();
                if (same)
                {
                    return false;
                }

                __instance.openMainTool = CivisToolButtonId;
                __instance.toolsSpriteGroup?.SelectButton(CivisToolButtonId);
                AccessTools.Method(typeof(ToolManager), "DisableAllButtonGroups")?.Invoke(__instance, null);
                toolbar.SetCivisSubBarActive(true);
                __instance.OpenBottomRight(true);
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static void DisableAllButtonGroups_Postfix()
        {
            try
            {
                _mod?.NativeBottomToolbar?.SetCivisSubBarActive(false);
            }
            catch
            {
                // Fail-soft
            }
        }

        private static void CloseTools_Postfix()
        {
            try
            {
                _mod?.NativeBottomToolbar?.OnNativeToolsClosed();
            }
            catch
            {
                // Fail-soft
            }
        }

        private static bool GetBuildingSets_Prefix(Assets __instance, LotUnit lu, ref BuildingSets __result)
        {
            if (lu == null || lu.data == null)
            {
                return true;
            }

            ServiceType svc = (ServiceType)lu.data.service;
            if (!IsCivisServiceSlot(svc))
            {
                return true;
            }

            try
            {
                // Map Civis military/logistics parcels to already-baked vanilla BuildingSets
                // so VPIGCatalog has 100% valid meshes, LOD1, glass, doors, and foundations.
                ServiceType proxyService = ServiceType.None;
                EstateType proxyEstate = EstateType.BI;

                switch (svc)
                {
                    case ServiceType.None40: // CommandHQ
                    case ServiceType.None42: // Barracks
                        proxyService = ServiceType.Police;
                        proxyEstate = EstateType.POL;
                        break;
                    case ServiceType.None41: // SupplyDepot
                    case ServiceType.None43: // MotorPool
                    case ServiceType.None47: // Airfield
                        proxyService = ServiceType.Depot;
                        proxyEstate = EstateType.BI;
                        break;
                    default: // Radar, SAM, ArtilleryFirebase, NavalPier, FrontierFob
                        proxyService = ServiceType.None;
                        proxyEstate = EstateType.BI;
                        break;
                }

                if (__instance.allBuildingSets != null)
                {
                    for (int i = 0; i < __instance.allBuildingSets.Length; i++)
                    {
                        BuildingSets bs = __instance.allBuildingSets[i];
                        if (bs == null || bs.lod0Sets == null || bs.lod0Sets.Length == 0)
                        {
                            continue;
                        }

                        if (proxyService != ServiceType.None && bs.service == proxyService)
                        {
                            __result = bs;
                            return false;
                        }

                        if (proxyService == ServiceType.None && bs.service == ServiceType.None && bs.estate == proxyEstate)
                        {
                            __result = bs;
                            return false;
                        }
                    }
                }
            }
            catch
            {
                // Fall back to vanilla GetBuildingSets
            }

            return true;
        }
    }
}
