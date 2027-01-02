using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod.HarmonyShims
{
    /// <summary>
    /// Fail-soft Harmony patches for:
    /// 1. Native bottom toolbar integration (ToolManager.SwitchTool, DisableAllButtonGroups, CloseTools).
    /// 2. Custom military/logistics ServiceType.None40..None49 BuildingSets mapping (Assets.GetBuildingSets).
    /// 3. Civis-controlled military upkeep (LotData.GetServiceCost) and native parcel placement stamping
    ///    (LotTool.BuildLot / BuildDefinitive), plus a reflection facade for battalion orders.
    /// </summary>
    public static class NativeToolbarAndParcelShim
    {
        public const int FirstCivisServiceSlot = (int)ServiceType.None40;
        public const int LastCivisServiceSlot = (int)ServiceType.None49;
        public const string CivisToolButtonId = "Civis";
        public const string CivisForcesToolButtonId = "CivisForces";
        public const string CivisGodToolButtonId = "CivisGod";

        /// <summary>Service slot currently armed for native military parcel placement.</summary>
        private static ServiceType _activeParcelSlot = ServiceType.None;

        public static ServiceType ActiveMilitaryParcelSlot
        {
            get { return _activeParcelSlot; }
            set { _activeParcelSlot = IsCivisServiceSlot(value) ? value : ServiceType.None; }
        }

        public static bool HasActiveMilitaryParcel
        {
            get { return IsCivisServiceSlot(_activeParcelSlot); }
        }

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

                // P0-4: Civis owns military upkeep; native cost is suppressed for reserved slots.
                if (PatchMethodByName(
                    typeof(LotData),
                    "GetServiceCost",
                    prefix: nameof(GetServiceCost_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                // P0-4: stamp the armed service onto the live LotTool preview before native commit
                // so OnLotBuilt / GetBuildingSets_Prefix / civis-parcels.json / Census all observe it.
                if (PatchMethodByName(
                    typeof(LotTool),
                    "BuildLot",
                    prefix: nameof(BuildLot_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                if (PatchMethodByName(
                    typeof(LotTool),
                    "BuildDefinitive",
                    prefix: nameof(BuildDefinitive_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                // Detached Civis parcels have no native selection LineRenderer. Prefix the
                // private Raycaster.HoverLot so null renderers never reach vanilla code.
                if (PatchMethodByName(
                    typeof(Raycaster),
                    "HoverLot",
                    prefix: nameof(HoverLot_Prefix),
                    postfix: null))
                {
                    patched++;
                }
                else
                {
                    failed++;
                }

                StatusSummary = failed == 0
                    ? ("HEALTHY (" + patched + "/" + (patched + failed) + " patches)")
                    : ("DEGRADED (" + patched + "/" + (patched + failed) + " patches)");
                _mod?.Log("[CivisMetropolis] NativeToolbarAndParcelShim: " + StatusSummary);
            }
            catch (Exception ex)
            {
                StatusSummary = "FAILED (" + ex.Message + ")";
                _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim install warning: " + ex.Message);
            }
        }

        public static void Uninstall()
        {
            if (!_installed || _harmony == null)
            {
                return;
            }

            try
            {
                _harmony.UnpatchAll(HarmonyId);
            }
            catch
            {
                // Ignore during shutdown
            }

            _harmony = null;
            _installed = false;
            _activeParcelSlot = ServiceType.None;
            _mod = null;
            StatusSummary = "Uninstalled";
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
                    _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim: patch target not found: " + targetType.FullName + "." + methodName + "(" + DescribeParams(paramTypes) + ")");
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
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim: patch failed: " + targetType.FullName + "." + methodName + "(" + DescribeParams(paramTypes) + "): " + ex.Message);
                return false;
            }
        }

        private static string DescribeParams(Type[] paramTypes)
        {
            if (paramTypes == null || paramTypes.Length == 0)
            {
                return string.Empty;
            }

            string[] names = new string[paramTypes.Length];
            for (int i = 0; i < paramTypes.Length; i++)
            {
                names[i] = paramTypes[i] != null ? paramTypes[i].Name : "null";
            }

            return string.Join(", ", names);
        }

        /// <summary>Fails soft when the native overload signature differs between game versions.</summary>
        private static bool PatchMethodByName(Type targetType, string methodName, string prefix, string postfix)
        {
            try
            {
                MethodInfo[] methods = targetType.GetMethods(
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo target = null;
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo candidate = methods[i];
                    if (!string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (IsSupportedParcelPatchSignature(targetType, candidate))
                    {
                        target = candidate;
                        break;
                    }
                }

                if (target == null)
                {
                    _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim: patch target not found by name/signature: " + targetType.FullName + "." + methodName);
                    return false;
                }

                HarmonyMethod pre = !string.IsNullOrEmpty(prefix)
                    ? new HarmonyMethod(typeof(NativeToolbarAndParcelShim), prefix)
                    : null;
                HarmonyMethod post = !string.IsNullOrEmpty(postfix)
                    ? new HarmonyMethod(typeof(NativeToolbarAndParcelShim), postfix)
                    : null;

                _harmony.Patch(target, prefix: pre, postfix: post);
                _mod?.Log("[CivisMetropolis] NativeToolbarAndParcelShim: patched " + targetType.FullName + "." + target.Name + "(" + DescribeMethodParams(target) + ")");
                return true;
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] NativeToolbarAndParcelShim: patch by name failed: " + targetType.FullName + "." + methodName + ": " + ex.Message);
                return false;
            }
        }

        private static bool IsSupportedParcelPatchSignature(Type targetType, MethodInfo candidate)
        {
            if (candidate == null)
            {
                return false;
            }

            ParameterInfo[] ps = candidate.GetParameters();
            if (targetType == typeof(LotData) && string.Equals(candidate.Name, "GetServiceCost", StringComparison.Ordinal))
            {
                // Vanilla: float GetServiceCost(int level). Keep tolerant for minor signature drift.
                return candidate.ReturnType == typeof(float) && ps.Length <= 2;
            }

            if (targetType == typeof(LotTool) && string.Equals(candidate.Name, "BuildLot", StringComparison.Ordinal))
            {
                // Vanilla observed: void BuildLot(SplineComputer, Boolean). Prefix does not consume args.
                return candidate.ReturnType == typeof(void) && ps.Length <= 4;
            }

            if (targetType == typeof(LotTool) && string.Equals(candidate.Name, "BuildDefinitive", StringComparison.Ordinal))
            {
                // Vanilla observed: void BuildDefinitive().
                return candidate.ReturnType == typeof(void) && ps.Length <= 2;
            }

            if (targetType == typeof(Raycaster) && string.Equals(candidate.Name, "HoverLot", StringComparison.Ordinal))
            {
                // Vanilla observed: void HoverLot(LotUnit, Parks.Park = null). Prefix consumes lot.
                return candidate.ReturnType == typeof(void) && ps.Length >= 1 && ps.Length <= 2 && ps[0].ParameterType == typeof(LotUnit);
            }

            return false;
        }

        private static bool HoverLot_Prefix(Raycaster __instance, LotUnit lot, Parks.Park park = null)
        {
            // Detached lots are not in LotManager.lots and never received CreateOutline.
            // Installing an inert renderer here keeps the vanilla hover toggle safe without
            // drawing a selection outline around a GPU-instanced parcel.
            try
            {
                if (lot != null && lot.lineRenderer == null)
                {
                    LineRenderer line = lot.gameObject.AddComponent<LineRenderer>();
                    line.enabled = false;
                    line.positionCount = 0;
                    lot.lineRenderer = line;
                }
            }
            catch
            {
                // Fail-soft: a broken hover outline must never stop the game update loop.
            }

            return true;
        }

        private static string DescribeMethodParams(MethodInfo method)
        {
            if (method == null)
            {
                return string.Empty;
            }

            ParameterInfo[] ps = method.GetParameters();
            if (ps.Length == 0)
            {
                return string.Empty;
            }

            string[] names = new string[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                names[i] = ps[i].ParameterType != null ? ps[i].ParameterType.Name : "null";
            }

            return string.Join(", ", names);
        }

        private static bool SwitchTool_Prefix(ToolManager __instance, string buttonClicked)
        {
            bool isCivisTop = string.Equals(buttonClicked, CivisToolButtonId, StringComparison.Ordinal);
            bool isForces = string.Equals(buttonClicked, CivisForcesToolButtonId, StringComparison.Ordinal);
            bool isGod = string.Equals(buttonClicked, CivisGodToolButtonId, StringComparison.Ordinal);

            // Native Zoning/Lot tool must reveal the Civis zone strip inside zoningParent.
            // This runs for EVERY native tool switch so the strip hides again when zoning closes.
            NativeCivisBottomToolbar zonedToolbar = _mod?.NativeBottomToolbar;
            if (zonedToolbar != null)
            {
                bool zoningSelected = string.Equals(buttonClicked, "Lot", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(buttonClicked, "Zoning", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(buttonClicked, "Zones", StringComparison.OrdinalIgnoreCase);
                if (zoningSelected)
                {
                    zonedToolbar.SetCivisZonesStripActive(true);
                }
                else if (!isCivisTop && !isForces && !isGod)
                {
                    zonedToolbar.SetCivisZonesStripActive(false);
                }
            }

            if (!isCivisTop && !isForces && !isGod)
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
                bool same = string.Equals(__instance.openMainTool, buttonClicked, StringComparison.Ordinal);
                if (same)
                {
                    __instance.CloseTools();
                    toolbar.SetCivisSubBarActive(false);
                    return false;
                }

                __instance.CloseTools();
                __instance.openMainTool = buttonClicked;
                __instance.toolsSpriteGroup?.SelectButton(buttonClicked);
                AccessTools.Method(typeof(ToolManager), "DisableAllButtonGroups")?.Invoke(__instance, null);
                toolbar.SetCivisSubBarActive(true);
                if (isForces) toolbar.SelectCivisTab(1);
                else if (isGod) toolbar.SelectCivisTab(2);
                __instance.OpenBottomRight(true);
                // DisableAllButtonGroups_Postfix runs after this prefix and would hide the
                // sub-bar; re-assert activation after OpenBottomRight and rebuild layout
                // synchronously so the buttons are raycastable on the very next click.
                toolbar.SetCivisSubBarActive(true);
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
                string openTool = ToolManager._ != null ? ToolManager._.openMainTool : null;
                if (!string.Equals(openTool, CivisForcesToolButtonId, StringComparison.Ordinal)
                    && !string.Equals(openTool, CivisGodToolButtonId, StringComparison.Ordinal))
                {
                    _mod?.NativeBottomToolbar?.SetCivisSubBarActive(false);
                }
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
                ClearActiveMilitaryParcelSlot();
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

        /// <summary>
        /// Civis military parcels (None40..None49) report zero native service cost. Upkeep is
        /// charged deterministically by MaterialEconomyEngine / CivisLedger instead.
        /// </summary>
        private static bool GetServiceCost_Prefix(LotData __instance, ref float __result)
        {
            if (__instance == null)
            {
                return true;
            }

            try
            {
                if (IsCivisServiceSlot((ServiceType)__instance.service))
                {
                    __result = 0f;
                    return false;
                }
            }
            catch
            {
                // Fail-soft: defer to the native cost calculation.
            }

            return true;
        }

        private static void BuildLot_Prefix(LotTool __instance)
        {
            StampActiveParcelService(FindLotTool(__instance));
        }

        private static void BuildDefinitive_Prefix(LotTool __instance)
        {
            StampActiveParcelService(FindLotTool(__instance));
        }

        private static LotTool FindLotTool(LotTool fallback)
        {
            if (fallback != null)
            {
                return fallback;
            }

            try
            {
                if (ToolManager._ != null)
                {
                    foreach (FieldInfo f in typeof(ToolManager).GetFields(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (f.FieldType == typeof(LotTool))
                        {
                            return f.GetValue(ToolManager._) as LotTool;
                        }
                    }
                }
            }
            catch
            {
                // Fail-soft
            }

            return null;
        }

        private static void StampActiveParcelService(LotTool tool)
        {
            if (!HasActiveMilitaryParcel || tool == null)
            {
                return;
            }

            string[] candidateNames = { "lotUnitPreview", "_lotUnitPreview", "lotPreview", "_lotPreview", "previewLot" };
            foreach (string name in candidateNames)
            {
                try
                {
                    FieldInfo field = AccessTools.Field(typeof(LotTool), name);
                    if (field == null)
                    {
                        continue;
                    }

                    LotUnit preview = field.GetValue(tool) as LotUnit;
                    if (preview != null && preview.data != null)
                    {
                        preview.data.service = (byte)_activeParcelSlot;
                        return;
                    }
                }
                catch
                {
                    // Try the next candidate field name.
                }
            }
        }

        public static void ArmMilitaryParcel(ServiceType slot)
        {
            SetActiveMilitaryParcelSlot(slot);
        }

        /// <summary>
        /// Arms a reserved service slot for native placement and immediately stamps any live
        /// LotTool preview. Call from the Civis parcel selector before entering native zoning.
        /// </summary>
        public static void SetActiveMilitaryParcelSlot(ServiceType slot)
        {
            ActiveMilitaryParcelSlot = slot;
            StampActiveParcelService(FindLotTool(null));
        }

        public static void ClearActiveMilitaryParcelSlot()
        {
            ActiveMilitaryParcelSlot = ServiceType.None;
        }

        /// <summary>
        /// Issues move/attack-move orders directly to the host-neutral CombinedArmsBattlefield.
        /// P0-4 fix: constructs real BattalionOrderRequest objects and invokes TickCombinedArms.
        /// </summary>
        public static int IssueBattalionOrders(IList<uint> unitIds, float destinationX, float destinationZ, bool attackMove)
        {
            if (unitIds == null || unitIds.Count == 0)
            {
                return 0;
            }

            try
            {
                TandemWarfareBridge warfare = _mod?.WarfareBridge;
                Civis.Metropolis.CoreAdapter.Warfare.CombinedArmsBattlefield battlefield = warfare != null ? warfare.Battlefield : null;
                if (battlefield == null || warfare == null)
                {
                    return 0;
                }

                int tx = Mathf.RoundToInt(destinationX * CombatConstants.TileSizeCm);
                int ty = Mathf.RoundToInt(destinationZ * CombatConstants.TileSizeCm);
                var orders = new List<Civis.Metropolis.CoreAdapter.Warfare.BattalionOrderRequest>(unitIds.Count);
                for (int i = 0; i < unitIds.Count; i++)
                {
                    uint unitId = unitIds[i];
                    if (unitId == 0u)
                    {
                        continue;
                    }

                    orders.Add(new Civis.Metropolis.CoreAdapter.Warfare.BattalionOrderRequest
                    {
                        UnitId = unitId,
                        Domain = Domain.Land,
                        IssuerTier = Civis.Metropolis.CoreAdapter.Warfare.InputAuthorityTier.PlayerDirect,
                        TargetConfirmedHostile = attackMove,
                        LandCommand = new CombatCommand
                        {
                            UnitId = unitId,
                            MoveDestination = new CombatPoint(tx, ty),
                            HasMoveDestination = true,
                            Fire = false,
                            Bombard = false,
                            TargetUnitId = 0u,
                            TargetSiteId = 0u
                        }
                    });
                }

                if (orders.Count == 0)
                {
                    return 0;
                }

                long tick = _mod.Controller != null && _mod.Controller.World != null ? _mod.Controller.World.CurrentTick : 0L;
                Civis.Metropolis.CoreAdapter.Warfare.CombinedArmsTickSummary summary = battlefield.TickCombinedArms(tick, orders, null, null);
                return summary != null ? summary.OrdersExecuted : orders.Count;
            }
            catch (Exception ex)
            {
                _mod?.LogWarning("[CivisMetropolis] IssueBattalionOrders: " + ex.Message);
                return 0;
            }
        }

        private static object GetProperty(object target, string name)
        {
            if (target == null)
            {
                return null;
            }

            try
            {
                PropertyInfo property = target.GetType().GetProperty(
                    name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
                return property == null ? null : property.GetValue(target, null);
            }
            catch
            {
                return null;
            }
        }

        private static bool SetProperty(object target, string name, object value)
        {
            if (target == null)
            {
                return false;
            }

            try
            {
                PropertyInfo property = target.GetType().GetProperty(
                    name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
                if (property == null || !property.CanWrite)
                {
                    return false;
                }

                property.SetValue(target, Convert.ChangeType(value, property.PropertyType), null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static object ParseEnumMember(Assembly assembly, string enumName, string memberName)
        {
            try
            {
                foreach (Type type in assembly.GetTypes())
                {
                    if (string.Equals(type.Name, enumName, StringComparison.Ordinal) && type.IsEnum)
                    {
                        return Enum.Parse(type, memberName, true);
                    }
                }
            }
            catch
            {
                // Fail-soft
            }

            return null;
        }
    }
}
