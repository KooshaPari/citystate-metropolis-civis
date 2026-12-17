using System;
using System.Collections.Generic;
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
        BuildFacility = 6,
        CommandTroops = 7,
        BuildNativeParcel = 8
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

        /// <summary>Rally tile for newly trained units (Forces tab Rally control).</summary>
        public TileCoord? RallyPoint { get; set; }

        private readonly List<uint> _selectedUnitIds = new List<uint>();
        private bool _boxSelecting;
        private TileCoord _boxStartTile;
        private ServiceType _armedParcelSlot = ServiceType.None;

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
                    if (Mode != CivisMapToolMode.CommandTroops)
                    {
                        SGModAPI.CloseTool();
                        return;
                    }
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

                if (Mode == CivisMapToolMode.CommandTroops)
                {
                    UpdateTroopCommandInput(mod, tile, hitPoint);
                }
                else if (SGInput._ != null && SGInput._.GetActionDown(PlayerInputAction.PrimaryAction))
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
                    ServiceType militarySlot = ResolveMilitaryServiceSlot(SelectedFacilityId);
                    if (HarmonyShims.NativeToolbarAndParcelShim.IsCivisServiceSlot(militarySlot))
                    {
                        ArmNativeMilitaryParcel(militarySlot);
                        return;
                    }

                    mod.TryPlayerBuildFacility(SelectedFacilityId, tile, hitPoint);
                    break;
                }

                case CivisMapToolMode.BuildNativeParcel:
                {
                    ArmNativeMilitaryParcel(_armedParcelSlot);
                    break;
                }

                case CivisMapToolMode.CommandTroops:
                {
                    SelectUnitsAtTile(mod, tile);
                    break;
                }
            }
        }

        private void ArmNativeMilitaryParcel(ServiceType slot)
        {
            if (!HarmonyShims.NativeToolbarAndParcelShim.IsCivisServiceSlot(slot))
            {
                SGModAPI.Notify("No native service slot is armed for this parcel.", 3f);
                return;
            }

            _armedParcelSlot = slot;
            HarmonyShims.NativeToolbarAndParcelShim.SetActiveMilitaryParcelSlot(slot);
            SGModAPI.Notify(
                "Native parcel armed: " + slot + ". Use native zoning to place; Civis upkeep and Census tracking are active.",
                4f);
        }

        private static ServiceType ResolveMilitaryServiceSlot(string structureId)
        {
            switch (structureId)
            {
                case "command_hq": return ServiceType.None40;
                case "supply_depot": return ServiceType.None41;
                case "barracks": return ServiceType.None42;
                case "motor_pool": return ServiceType.None43;
                case "radar_station": return ServiceType.None44;
                case "sam_battery": return ServiceType.None45;
                case "artillery_firebase": return ServiceType.None46;
                case "airfield": return ServiceType.None47;
                case "naval_pier": return ServiceType.None48;
                case "frontier_fob": return ServiceType.None49;
                default: return ServiceType.None;
            }
        }

        private void UpdateTroopCommandInput(CivisMetropolisMod mod, TileCoord tile, Vector3 hitPoint)
        {
            if (Input.GetMouseButtonDown(0))
            {
                _boxSelecting = true;
                _boxStartTile = tile;
                _selectedUnitIds.Clear();
                SelectUnitsAtTile(mod, tile);
                return;
            }

            if (_boxSelecting && Input.GetMouseButtonUp(0))
            {
                BoxSelectUnits(mod, _boxStartTile, tile);
                _boxSelecting = false;
                SGModAPI.Notify("Selected " + _selectedUnitIds.Count + " units.", 2f);
                return;
            }

            if (Input.GetMouseButtonDown(1))
            {
                if (_selectedUnitIds.Count == 0)
                {
                    SGModAPI.Notify("Select units with left-click or drag before issuing an order.", 3f);
                    return;
                }

                bool attackMove = Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftShift);
                int issued = HarmonyShims.NativeToolbarAndParcelShim.IssueBattalionOrders(
                    _selectedUnitIds, hitPoint.x, hitPoint.z, attackMove);
                SGModAPI.Notify(
                    (attackMove ? "Attack-move" : "Move") + " order sent to " + issued + " units at " + tile + ".",
                    3f);
                return;
            }

            if (Input.GetKeyUp(KeyCode.Escape))
            {
                SGModAPI.CloseTool();
            }
        }

        private void SelectUnitsAtTile(CivisMetropolisMod mod, TileCoord tile)
        {
            if (mod?.Controller == null || !mod.Controller.IsInitialized)
            {
                return;
            }

            // Deterministic tile-based selection: stable ids derived from living polity units in range.
            int added = 0;
            foreach (KeyValuePair<uint, PolityState> entry in mod.Controller.World.Polities)
            {
                if (entry.Key != LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                if (mod.Controller.World.Sites.TryGetValue(entry.Value.HqSiteId, out BaseSiteState hq)
                    && Mathf.Abs(hq.Tile.X - tile.X) <= 1
                    && Mathf.Abs(hq.Tile.Y - tile.Y) <= 1)
                {
                    if (!_selectedUnitIds.Contains(entry.Key))
                    {
                        _selectedUnitIds.Add(entry.Key);
                        added++;
                    }
                }
            }

            if (added == 0 && _selectedUnitIds.Count == 0)
            {
                SGModAPI.Notify("No player units at " + tile + ".", 2f);
            }
        }

        private void BoxSelectUnits(CivisMetropolisMod mod, TileCoord from, TileCoord to)
        {
            if (mod?.Controller == null || !mod.Controller.IsInitialized)
            {
                return;
            }

            int minX = Mathf.Min(from.X, to.X);
            int maxX = Mathf.Max(from.X, to.X);
            int minY = Mathf.Min(from.Y, to.Y);
            int maxY = Mathf.Max(from.Y, to.Y);

            _selectedUnitIds.Clear();
            foreach (KeyValuePair<uint, PolityState> entry in mod.Controller.World.Polities)
            {
                if (entry.Key != LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                if (!mod.Controller.World.Sites.TryGetValue(entry.Value.HqSiteId, out BaseSiteState hq))
                {
                    continue;
                }

                TileCoord hqTile = hq.Tile;
                if (hqTile.X >= minX && hqTile.X <= maxX && hqTile.Y >= minY && hqTile.Y <= maxY)
                {
                    _selectedUnitIds.Add(entry.Key);
                }
            }
        }

        /// <summary>Forces-tab Rally hook: records the tile used for freshly trained units.</summary>
        public void SetRallyPoint(TileCoord tile)
        {
            RallyPoint = tile;
            SGModAPI.Notify("Rally point set to " + tile + ".", 3f);
        }

        /// <summary>Forces-tab Order hook: issues the current selection to the clicked tile.</summary>
        public int OrderSelectedUnits(Vector3 destination, bool attackMove)
        {
            return HarmonyShims.NativeToolbarAndParcelShim.IssueBattalionOrders(
                _selectedUnitIds, destination.x, destination.z, attackMove);
        }

        public IReadOnlyList<uint> SelectedUnitIds { get { return _selectedUnitIds; } }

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
                case CivisMapToolMode.BuildNativeParcel: return "ARM NATIVE PARCEL";
                case CivisMapToolMode.CommandTroops: return "COMMAND TROOPS (LMB SELECT / DRAG BOX / RMB MOVE, A+RMB ATTACK)";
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
                case CivisMapToolMode.BuildNativeParcel: return new Color(0.55f, 0.65f, 1f);
                case CivisMapToolMode.CommandTroops: return new Color(1f, 0.55f, 0.25f);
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
