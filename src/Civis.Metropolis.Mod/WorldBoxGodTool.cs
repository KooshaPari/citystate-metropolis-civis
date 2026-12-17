using System;
using Civis.Metropolis.CoreAdapter;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    public enum CivisMapToolMode
    {
        Inspect = 0,
        PaintTile = 1,
        SpawnPolityHQ = 2,
        SpawnFOB = 3,
        SpawnRaiderCamp = 4,
        ClaimTile = 5,
        BuildFacility = 6
    }

    /// <summary>
    /// Interactive WorldBox & Territory Claim map-click tool activated via SGModAPI.OpenTool().
    /// Automatically slides the native docked Civis bottom strip in on OnEnable() and out on OnDisable(),
    /// and cleanly yields on Escape, right-click, or switching to any vanilla city-builder tool.
    /// </summary>
    public sealed class WorldBoxGodTool : MonoBehaviour
    {
        public CivisMapToolMode Mode { get; set; } = CivisMapToolMode.ClaimTile;
        public uint SelectedPolityId { get; set; } = LivingWorldController.PlayerPolityId;
        public string SelectedFacilityId { get; set; } = "SupplyDepot";

        private void OnEnable()
        {
            try
            {
                CivisMetropolisMod.Instance?.OnCivisToolOpened();
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] WorldBoxGodTool.OnEnable error: " + ex.Message);
            }
        }

        private void OnDisable()
        {
            try
            {
                CivisMetropolisMod.Instance?.OverlayRenderer?.ClearCursorPreview();
                CivisMetropolisMod.Instance?.OnCivisToolClosed();
            }
            catch
            {
                // Ignore during teardown
            }
        }

        private void Update()
        {
            try
            {
                CivisMetropolisMod mod = CivisMetropolisMod.Instance;
                if (mod == null || mod.Controller == null || !mod.Controller.IsInitialized)
                {
                    return;
                }

                if (SGInput._ != null && SGInput._.GetSecondaryClick())
                {
                    SGModAPI.CloseTool();
                    return;
                }

                TerritoryOverlayRenderer renderer = mod.OverlayRenderer;
                if (Raycaster.overUI)
                {
                    renderer?.ClearCursorPreview();
                    return;
                }

                Vector3 hitPoint = Raycaster.hit.point;
                TileCoord tile = mod.Controller.Grid.WorldToTile(new Vec3(hitPoint.x, hitPoint.y, hitPoint.z));
                renderer?.DrawCursorTilePreview(mod.Controller.Grid, tile, FormatModeCaption(Mode), ResolveModeColor(Mode));

                if (SGInput._ != null && SGInput._.GetActionDown(PlayerInputAction.PrimaryAction))
                {
                    ExecuteMapClick(mod, tile, hitPoint);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] WorldBoxGodTool error: " + ex.Message);
            }
        }

        private void ExecuteMapClick(CivisMetropolisMod mod, TileCoord tile, Vector3 hitPoint)
        {
            LivingWorldController ctrl = mod.Controller;
            switch (Mode)
            {
                case CivisMapToolMode.ClaimTile:
                {
                    mod.TryPlayerClaimTile(tile, hitPoint);
                    break;
                }

                case CivisMapToolMode.Inspect:
                {
                    string desc = TerritoryOverlayBuilder.DescribeTileAt(
                        ctrl.World,
                        ctrl.Grid,
                        hitPoint.x,
                        hitPoint.z,
                        LivingWorldController.PlayerPolityId,
                        ctrl.SettlementStates);
                    SGModAPI.Notify(desc, 4f);
                    break;
                }

                case CivisMapToolMode.PaintTile:
                {
                    ctrl.PaintTile(tile, SelectedPolityId);
                    string targetName = SelectedPolityId == LivingWorldController.NeutralOwnerId
                        ? "Neutral (Unclaimed)"
                        : (ctrl.World.Polities.TryGetValue(SelectedPolityId, out PolityState p) ? p.Name : ("#" + SelectedPolityId));
                    mod.NotifyWorldMutated("Painted tile " + tile + " -> " + targetName);
                    break;
                }

                case CivisMapToolMode.SpawnPolityHQ:
                {
                    int num = ctrl.World.Polities.Count + 1;
                    PolityState created = ctrl.SpawnPolity("Free State " + num, null, tile, isRaider: false);
                    SelectedPolityId = created.PolityId;
                    mod.EnqueuePendingSettlementOrders();
                    mod.NotifyWorldMutated("Spawned polity '" + created.Name + "' (#" + created.PolityId + ") with starter camp at " + tile);
                    break;
                }

                case CivisMapToolMode.SpawnFOB:
                {
                    uint ownerId = SelectedPolityId != LivingWorldController.NeutralOwnerId
                        && ctrl.World.Polities.ContainsKey(SelectedPolityId)
                        ? SelectedPolityId
                        : LivingWorldController.PlayerPolityId;
                    BaseSiteState site = ctrl.SpawnSite(ownerId, SiteType.FOB, tile);
                    mod.EnqueuePendingSettlementOrders();
                    mod.NotifyWorldMutated("Built " + site.Name + " at " + tile);
                    break;
                }

                case CivisMapToolMode.SpawnRaiderCamp:
                {
                    int num = ctrl.World.Polities.Count + 1;
                    PolityState raider = ctrl.SpawnPolity("Raider Band " + num, null, tile, isRaider: true);
                    mod.EnqueuePendingSettlementOrders();
                    mod.NotifyWorldMutated("Spawned Raider Camp '" + raider.Name + "' at " + tile);
                    break;
                }

                case CivisMapToolMode.BuildFacility:
                {
                    mod.TryPlayerBuildFacility(SelectedFacilityId, tile, hitPoint);
                    break;
                }
            }
        }

        private string FormatModeCaption(CivisMapToolMode mode)
        {
            switch (mode)
            {
                case CivisMapToolMode.ClaimTile: return "CLAIM TILE ($25,000)";
                case CivisMapToolMode.PaintTile: return "PAINT TILE";
                case CivisMapToolMode.SpawnPolityHQ: return "SPAWN POLITY HQ";
                case CivisMapToolMode.SpawnFOB: return "SPAWN FOB";
                case CivisMapToolMode.SpawnRaiderCamp: return "SPAWN RAIDER CAMP";
                case CivisMapToolMode.BuildFacility: return "BUILD " + (SelectedFacilityId ?? "FACILITY").ToUpperInvariant();
                default: return "INSPECT";
            }
        }

        private static Color ResolveModeColor(CivisMapToolMode mode)
        {
            switch (mode)
            {
                case CivisMapToolMode.ClaimTile: return new Color(0.22f, 0.82f, 0.98f);
                case CivisMapToolMode.PaintTile: return new Color(0.25f, 0.78f, 1f);
                case CivisMapToolMode.SpawnPolityHQ: return new Color(0.25f, 0.92f, 0.45f);
                case CivisMapToolMode.SpawnFOB: return new Color(1f, 0.8f, 0.2f);
                case CivisMapToolMode.SpawnRaiderCamp: return new Color(0.95f, 0.25f, 0.25f);
                case CivisMapToolMode.BuildFacility: return new Color(0.30f, 0.92f, 0.72f);
                default: return Color.white;
            }
        }
    }

    /// <summary>
    /// Always-active scene controller that listens to rebindable SGModKey hotkeys
    /// (F9 Territory Overlay, F10 Civis Tool Strip), flushes dirty overlay redraws,
    /// updates the lightweight cursor territory hover badge, and gently drains AI
    /// physical settlement build orders (max 1 per frame, zero hitch).
    /// </summary>
    public sealed class CivisHotkeyController : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                CivisMetropolisMod mod = CivisMetropolisMod.Instance;
                if (mod == null)
                {
                    return;
                }

                if (mod.OverlayKey != null && mod.OverlayKey.Down)
                {
                    mod.ToggleTerritoryOverlay();
                }

                if (mod.PanelKey != null && mod.PanelKey.Down)
                {
                    mod.ToggleCivisTool();
                }

                if (mod.Controller == null || !mod.Controller.IsInitialized)
                {
                    return;
                }

                // 1. Flush dirty overlay geometry & active AI construction pulse rings
                mod.OverlayRenderer?.RenderIfDirty(mod.Controller);
                mod.OverlayRenderer?.UpdateConstructionPulses(Time.unscaledTime);

                // 2. Lightweight native cursor hover badge (world-space SGModDraw.Label, zero Notify spam)
                bool cityApproved = DataUI._ != null && DataUI._.cityApproved;
                bool overlayActive = mod.Controller.SandboxSettings.OverlayVisible
                    && mod.Controller.SandboxSettings.MapMode != CivisMapMode.Off;
                bool toolActive = SGModAPI.ActiveTool == mod.GodTool && mod.GodTool != null;

                if (cityApproved && !Raycaster.overUI && (overlayActive || toolActive))
                {
                    mod.OverlayRenderer?.UpdateCursorHoverBadge(mod.Controller, Raycaster.hit.point);
                }
                else
                {
                    mod.OverlayRenderer?.ClearHoverBadge();
                }

                // 3. Gently materialize queued physical AI settlements (up to 2 orders per frame when busy)
                mod.SettlementBuilder?.ProcessQueueBudget(maxOrders: 2);

                // 4. Staggered lot telemetry sweep, Census facility card & lazy WaterNavGrid baking (zero hitch)
                mod.NativeBottomToolbar?.TickCensusCard();
                mod.EconomyBridge?.PumpLotTelemetryBatch(256);
                mod.WarfareBridge?.PumpWaterNavGridBake();
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] CivisHotkeyController error: " + ex.Message);
            }
        }

        private void LateUpdate()
        {
            try
            {
                CivisMetropolisMod mod = CivisMetropolisMod.Instance;
                if (mod == null || mod.Controller == null || !mod.Controller.IsInitialized)
                {
                    return;
                }

                mod.WarfareBridge?.RenderFrame();
                mod.FullWarfareBridge?.RenderFrame();
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] CivisHotkeyController.LateUpdate error: " + ex.Message);
            }
        }
    }
}
