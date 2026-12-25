using System;
using System.Collections.Generic;
using System.Reflection;
using Civis.Metropolis.CoreAdapter;
using Dreamteck.Splines;
using HarmonyLib;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod.HarmonyShims
{
    /// <summary>
    /// Fail-soft Harmony build gating shim enforcing sovereign player territory across
    /// RoadTool, LotTool (all zoning + services), PropTool, and FenceTool.
    /// Every patch is individually try/catch wrapped and guarded by BypassTerritoryGate
    /// so AI SGModEdit settlement construction never triggers player territory blocks.
    /// </summary>
    public static class TerritoryBuildGateShim
    {
        public const string HarmonyId = "sgiii.civis.metropolis";
        public const string RefusalLocKey = "civis_outside_territory";
        public const int ExpectedPatchCount = 8;

        private const float NotifyDebounceSeconds = 1.2f;

        /// <summary>
        /// Set true inside try/finally around AI SGModEdit calls so AI settlement construction
        /// bypasses player territory enforcement cleanly.
        /// </summary>
        public static bool BypassTerritoryGate;

        private static Harmony _harmony;
        private static float _lastNotifyUnscaledTime = -10f;

        // Cached private field/method accessors resolved safely via AccessTools
        private static AccessTools.FieldRef<RoadTool, RoadAnchor> _roadCursorAnchor;
        private static AccessTools.FieldRef<LotTool, LotUnit> _lotUnitPreview;
        private static AccessTools.FieldRef<LotTool, bool> _lotFeasible;
        private static AccessTools.FieldRef<LotTool, string> _lotRefusal;
        private static MethodInfo _lotDisplayUnfeasible;
        private static AccessTools.FieldRef<PropTool, List<Vector3>> _propPlannedProps;

        public static bool IsInstalled { get; private set; }
        public static int PatchedCount { get; private set; }
        public static int FailedCount { get; private set; }
        public static string StatusSummary { get; private set; } = "Not installed";

        public static void Install(CivisMetropolisMod mod)
        {
            if (IsInstalled)
            {
                return;
            }

            PatchedCount = 0;
            FailedCount = 0;
            var failures = new List<string>();

            try
            {
                _harmony = new Harmony(HarmonyId);

                ResolveAccessors(mod);

                // 1. RoadTool.NewRoadPoint (Prefix)
                TryPatch(
                    mod,
                    failures,
                    "RoadTool.NewRoadPoint",
                    AccessTools.Method(typeof(RoadTool), "NewRoadPoint", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(RoadTool_NewRoadPoint_Prefix)));

                // 2. RoadTool.PlacementRefusal (Postfix)
                TryPatch(
                    mod,
                    failures,
                    "RoadTool.PlacementRefusal",
                    AccessTools.Method(
                        typeof(RoadTool),
                        "PlacementRefusal",
                        new[]
                        {
                            typeof(SplineComputer),
                            typeof(RoadData),
                            typeof(RoadAnchor),
                            typeof(RoadAnchor),
                            typeof(float),
                            typeof(float),
                            typeof(string).MakeByRefType()
                        }),
                    postfix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(RoadTool_PlacementRefusal_Postfix)));

                // 3. LotTool.BuildDefinitive (Prefix)
                TryPatch(
                    mod,
                    failures,
                    "LotTool.BuildDefinitive",
                    AccessTools.Method(typeof(LotTool), "BuildDefinitive", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(LotTool_BuildDefinitive_Prefix)));

                // 4. LotTool.BuildLot (Postfix)
                TryPatch(
                    mod,
                    failures,
                    "LotTool.BuildLot",
                    AccessTools.Method(typeof(LotTool), "BuildLot", new[] { typeof(SplineComputer), typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(LotTool_BuildLot_Postfix)));

                // 5. PropTool.PropOverlapsBlocker (Postfix)
                TryPatch(
                    mod,
                    failures,
                    "PropTool.PropOverlapsBlocker",
                    AccessTools.Method(typeof(PropTool), "PropOverlapsBlocker", new[] { typeof(Transform), typeof(Bounds) }),
                    postfix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(PropTool_PropOverlapsBlocker_Postfix)));

                // 6. PropTool.PlaceProps (Prefix)
                TryPatch(
                    mod,
                    failures,
                    "PropTool.PlaceProps",
                    AccessTools.Method(typeof(PropTool), "PlaceProps", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(PropTool_PlaceProps_Prefix)));

                // 7. FenceTool.Blocked (Postfix)
                TryPatch(
                    mod,
                    failures,
                    "FenceTool.Blocked",
                    AccessTools.Method(typeof(FenceTool), "Blocked", new[] { typeof(Vector3), typeof(float) }),
                    postfix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(FenceTool_Blocked_Postfix)));

                // 8. FenceTool.BuildPiece (Prefix) - BuildSegment does not exist in this game
                // build; BuildPiece(int, List<Vector3>, int, float) is the segment commit.
                TryPatch(
                    mod,
                    failures,
                    "FenceTool.BuildSegment",
                    AccessTools.Method(typeof(FenceTool), "BuildPiece", new[] { typeof(int), typeof(List<Vector3>), typeof(int), typeof(float) }),
                    prefix: new HarmonyMethod(typeof(TerritoryBuildGateShim), nameof(FenceTool_BuildSegment_Prefix)));

                IsInstalled = true;
                StatusSummary = failures.Count == 0
                    ? ("HEALTHY (" + PatchedCount + "/" + ExpectedPatchCount + " targets active)")
                    : ("DEGRADED (" + PatchedCount + "/" + ExpectedPatchCount + " active; failed: " + string.Join(", ", failures) + ")");

                mod?.Log("[CivisMetropolis] TerritoryBuildGateShim: " + StatusSummary);
            }
            catch (Exception ex)
            {
                StatusSummary = "FAILED: " + ex.Message;
                mod?.LogError("[CivisMetropolis] TerritoryBuildGateShim install exception: " + ex);
            }
        }

        public static void Uninstall()
        {
            if (!IsInstalled || _harmony == null)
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
            IsInstalled = false;
            PatchedCount = 0;
            FailedCount = 0;
            StatusSummary = "Uninstalled";
        }

        private static void ResolveAccessors(CivisMetropolisMod mod)
        {
            try { _roadCursorAnchor = AccessTools.FieldRefAccess<RoadTool, RoadAnchor>("cursorAnchor"); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind RoadTool.cursorAnchor: " + ex.Message); }

            try { _lotUnitPreview = AccessTools.FieldRefAccess<LotTool, LotUnit>("lotUnitPreview"); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind LotTool.lotUnitPreview: " + ex.Message); }

            try { _lotFeasible = AccessTools.FieldRefAccess<LotTool, bool>("feasible"); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind LotTool.feasible: " + ex.Message); }

            try { _lotRefusal = AccessTools.FieldRefAccess<LotTool, string>("refusal"); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind LotTool.refusal: " + ex.Message); }

            try { _lotDisplayUnfeasible = AccessTools.Method(typeof(LotTool), "DisplayUnfeasible", Type.EmptyTypes); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind LotTool.DisplayUnfeasible: " + ex.Message); }

            try { _propPlannedProps = AccessTools.FieldRefAccess<PropTool, List<Vector3>>("plannedProps"); }
            catch (Exception ex) { mod?.LogWarning("[CivisMetropolis] Could not bind PropTool.plannedProps: " + ex.Message); }
        }

        private static void TryPatch(
            CivisMetropolisMod mod,
            List<string> failures,
            string label,
            MethodBase target,
            HarmonyMethod prefix = null,
            HarmonyMethod postfix = null)
        {
            try
            {
                if (target == null)
                {
                    FailedCount++;
                    failures.Add(label + " (missing)");
                    mod?.LogWarning("[CivisMetropolis] TerritoryBuildGateShim target not found: " + label);
                    return;
                }

                _harmony.Patch(target, prefix: prefix, postfix: postfix);
                PatchedCount++;
            }
            catch (Exception ex)
            {
                FailedCount++;
                failures.Add(label + " (" + ex.GetType().Name + ")");
                mod?.LogWarning("[CivisMetropolis] TerritoryBuildGateShim failed to patch " + label + ": " + ex.Message);
            }
        }

        // =====================================================================
        // Shared Policy Check + Rate-Limited Native Feedback
        // =====================================================================

        private static bool ShouldGate()
        {
            if (BypassTerritoryGate)
            {
                return false;
            }

            if (DataUI._ == null || !DataUI._.cityApproved)
            {
                return false;
            }

            CivisMetropolisMod mod = CivisMetropolisMod.Instance;
            if (mod == null || mod.Controller == null || !mod.Controller.IsInitialized)
            {
                return false;
            }

            return mod.Controller.SandboxSettings.TerritoryEnforcement != TerritoryEnforcementMode.GodBypass;
        }

        private static bool IsPointAllowed(Vector3 worldPos, bool onCommit, out BuildPermissionResult result)
        {
            result = default(BuildPermissionResult);
            if (!ShouldGate())
            {
                result = new BuildPermissionResult(true, "bypass", 0u, string.Empty, default(TileCoord), string.Empty);
                return true;
            }

            CivisMetropolisMod mod = CivisMetropolisMod.Instance;
            LivingWorldController ctrl = mod.Controller;
            result = ctrl.EvaluateBuildPermission(LivingWorldController.PlayerPolityId, worldPos.x, worldPos.z);

            if (result.Allowed && result.TriggersFriction && onCommit)
            {
                ApplyWarnFriction(ctrl, result);
            }

            return result.Allowed;
        }

        private static void ApplyWarnFriction(LivingWorldController ctrl, BuildPermissionResult result)
        {
            if (result.OwnerPolityId != LivingWorldController.NeutralOwnerId
                && result.OwnerPolityId != LivingWorldController.PlayerPolityId
                && ctrl.World.Polities.ContainsKey(result.OwnerPolityId))
            {
                DiplomaticRelationState rel = ctrl.World.GetOrCreateRelation(
                    LivingWorldController.PlayerPolityId,
                    result.OwnerPolityId);
                rel.BorderTensionMilli = ContractMath.Clamp(rel.BorderTensionMilli + 40, 0, CivisConstants.MilliMax);
                CivisMetropolisMod.Instance?.OverlayRenderer?.MarkDirty();
            }

            NotifyRateLimited(result.UserMessage, playWrongSfx: false);
        }

        private static void NotifyBlocked(BuildPermissionResult result)
        {
            string msg = !string.IsNullOrWhiteSpace(result.UserMessage)
                ? result.UserMessage
                : "Outside your territory!";
            NotifyRateLimited(msg, playWrongSfx: true);
        }

        private static void NotifyRateLimited(string message, bool playWrongSfx)
        {
            if (playWrongSfx)
            {
                try { SFX._?.PlayUI("wrong"); } catch { }
            }

            float now = Time.unscaledTime;
            if (now - _lastNotifyUnscaledTime < NotifyDebounceSeconds)
            {
                return;
            }

            _lastNotifyUnscaledTime = now;
            if (!string.IsNullOrWhiteSpace(message))
            {
                try { SGModAPI.Notify(message, 3f); } catch { }
            }
        }

        // =====================================================================
        // A. RoadTool Patches
        // =====================================================================

        private static bool RoadTool_NewRoadPoint_Prefix(RoadTool __instance)
        {
            try
            {
                if (!ShouldGate() || __instance == null)
                {
                    return true;
                }

                // Defer dry-ground rejection until the water mask is loaded. IsDryGround
                // cannot give a meaningful verdict while the mask is pending, so skip only
                // the new check; the existing territory gate below stays unchanged.
                bool checkDryGround = !DetachedVpigLotSpawner.WaterDataPending();

                if (_roadCursorAnchor != null)
                {
                    RoadAnchor cursor = _roadCursorAnchor(__instance);
                    if (cursor != null)
                    {
                        Vector3 cursorPos = cursor.splinePoint.position;
                        if (checkDryGround && !DetachedVpigLotSpawner.IsDryGround(cursorPos))
                        {
                            NotifyRateLimited("Cannot start/stop a road on water.", playWrongSfx: true);
                            return false;
                        }

                        if (!IsPointAllowed(cursorPos, onCommit: true, out BuildPermissionResult cursorRes))
                        {
                            NotifyBlocked(cursorRes);
                            return false;
                        }
                    }
                }

                if (__instance.pointToSet == 2)
                {
                    if (__instance.start != null)
                    {
                        Vector3 startPos = __instance.start.splinePoint.position;
                        if (checkDryGround && !DetachedVpigLotSpawner.IsDryGround(startPos))
                        {
                            NotifyRateLimited("Cannot start/stop a road on water.", playWrongSfx: true);
                            return false;
                        }

                        if (!IsPointAllowed(startPos, onCommit: true, out BuildPermissionResult startRes))
                        {
                            NotifyBlocked(startRes);
                            return false;
                        }
                    }

                    if (__instance.helperRoad != null)
                    {
                        double[] samples = { 0.25, 0.5, 0.75 };
                        for (int i = 0; i < samples.Length; i++)
                        {
                            Vector3 pt = __instance.helperRoad.EvaluatePosition(samples[i]);
                            if (checkDryGround && !DetachedVpigLotSpawner.IsDryGround(pt))
                            {
                                NotifyRateLimited("Cannot start/stop a road on water.", playWrongSfx: true);
                                return false;
                            }

                            if (!IsPointAllowed(pt, onCommit: true, out BuildPermissionResult midRes))
                            {
                                NotifyBlocked(midRes);
                                return false;
                            }
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] RoadTool.NewRoadPoint patch error: " + ex.Message);
                return true;
            }
        }

        private static void RoadTool_PlacementRefusal_Postfix(
            RoadTool __instance,
            SplineComputer road,
            RoadAnchor startAnchor,
            RoadAnchor endAnchor,
            ref string __result)
        {
            try
            {
                if (__result != null || !ShouldGate() || __instance == null || !__instance.isActiveAndEnabled)
                {
                    return;
                }

                if (startAnchor != null && !IsPointAllowed(startAnchor.splinePoint.position, onCommit: false, out _))
                {
                    __result = RefusalLocKey;
                    return;
                }

                if (endAnchor != null && !IsPointAllowed(endAnchor.splinePoint.position, onCommit: false, out _))
                {
                    __result = RefusalLocKey;
                    return;
                }

                if (road != null)
                {
                    if (!IsPointAllowed(road.EvaluatePosition(0.25), onCommit: false, out _)
                        || !IsPointAllowed(road.EvaluatePosition(0.5), onCommit: false, out _)
                        || !IsPointAllowed(road.EvaluatePosition(0.75), onCommit: false, out _))
                    {
                        __result = RefusalLocKey;
                    }
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] RoadTool.PlacementRefusal patch error: " + ex.Message);
            }
        }

        // =====================================================================
        // B. LotTool Patches (Zones + Lots + All Service/Utility Buildings)
        // =====================================================================

        private static bool LotTool_BuildDefinitive_Prefix(LotTool __instance)
        {
            try
            {
                if (!ShouldGate() || __instance == null || _lotUnitPreview == null)
                {
                    return true;
                }

                LotUnit preview = _lotUnitPreview(__instance);
                if (preview == null || preview.data == null)
                {
                    return true;
                }

                if (!IsPointAllowed(preview.data.center, onCommit: true, out BuildPermissionResult centerRes))
                {
                    NotifyBlocked(centerRes);
                    return false;
                }

                if (preview.data.bezierPoints != null)
                {
                    for (int i = 0; i < preview.data.bezierPoints.Length; i++)
                    {
                        if (!IsPointAllowed(preview.data.bezierPoints[i].position, onCommit: true, out BuildPermissionResult ptRes))
                        {
                            NotifyBlocked(ptRes);
                            return false;
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] LotTool.BuildDefinitive patch error: " + ex.Message);
                return true;
            }
        }

        private static void LotTool_BuildLot_Postfix(LotTool __instance)
        {
            try
            {
                if (!ShouldGate() || __instance == null || _lotFeasible == null || _lotUnitPreview == null)
                {
                    return;
                }

                if (!_lotFeasible(__instance))
                {
                    return;
                }

                LotUnit preview = _lotUnitPreview(__instance);
                if (preview == null || preview.data == null)
                {
                    return;
                }

                bool blocked = !IsPointAllowed(preview.data.center, onCommit: false, out _);
                if (!blocked && preview.data.bezierPoints != null)
                {
                    for (int i = 0; i < preview.data.bezierPoints.Length; i++)
                    {
                        if (!IsPointAllowed(preview.data.bezierPoints[i].position, onCommit: false, out _))
                        {
                            blocked = true;
                            break;
                        }
                    }
                }

                if (blocked)
                {
                    _lotFeasible(__instance) = false;
                    if (_lotRefusal != null)
                    {
                        _lotRefusal(__instance) = RefusalLocKey;
                    }

                    _lotDisplayUnfeasible?.Invoke(__instance, null);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] LotTool.BuildLot patch error: " + ex.Message);
            }
        }

        // =====================================================================
        // C. PropTool Patches
        // =====================================================================

        private static void PropTool_PropOverlapsBlocker_Postfix(Transform prop, Bounds placement, ref bool __result)
        {
            try
            {
                if (__result || !ShouldGate() || prop == null)
                {
                    return;
                }

                if (ToolManager._ == null || ToolManager._.propTool == null || !ToolManager._.propTool.isActiveAndEnabled)
                {
                    return;
                }

                Vector3 pos = prop.TransformPoint(placement.center);
                if (!IsPointAllowed(pos, onCommit: false, out _))
                {
                    __result = true;
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] PropTool.PropOverlapsBlocker patch error: " + ex.Message);
            }
        }

        private static bool PropTool_PlaceProps_Prefix(PropTool __instance)
        {
            try
            {
                if (!ShouldGate() || __instance == null || _propPlannedProps == null)
                {
                    return true;
                }

                List<Vector3> planned = _propPlannedProps(__instance);
                if (planned == null || planned.Count == 0)
                {
                    return true;
                }

                bool anyAllowed = false;
                BuildPermissionResult firstBlocked = default(BuildPermissionResult);
                for (int i = 0; i < planned.Count; i++)
                {
                    if (IsPointAllowed(planned[i], onCommit: true, out BuildPermissionResult res))
                    {
                        anyAllowed = true;
                    }
                    else if (string.IsNullOrEmpty(firstBlocked.ReasonCode))
                    {
                        firstBlocked = res;
                    }
                }

                if (!anyAllowed)
                {
                    NotifyBlocked(firstBlocked);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] PropTool.PlaceProps patch error: " + ex.Message);
                return true;
            }
        }

        // =====================================================================
        // D. FenceTool Patches
        // =====================================================================

        private static void FenceTool_Blocked_Postfix(Vector3 position, ref bool __result)
        {
            try
            {
                if (__result || !ShouldGate())
                {
                    return;
                }

                if (ToolManager._ == null || ToolManager._.fenceTool == null || !ToolManager._.fenceTool.isActiveAndEnabled)
                {
                    return;
                }

                if (!IsPointAllowed(position, onCommit: false, out _))
                {
                    __result = true;
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] FenceTool.Blocked patch error: " + ex.Message);
            }
        }

        private static bool FenceTool_BuildSegment_Prefix(int fenceIndex, List<Vector3> points, int paving, float width)
        {
            try
            {
                if (!ShouldGate() || points == null || points.Count == 0)
                {
                    return true;
                }

                for (int i = 0; i < points.Count; i++)
                {
                    if (!IsPointAllowed(points[i], onCommit: true, out BuildPermissionResult res))
                    {
                        NotifyBlocked(res);
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] FenceTool.BuildSegment patch error: " + ex.Message);
                return true;
            }
        }
    }
}
