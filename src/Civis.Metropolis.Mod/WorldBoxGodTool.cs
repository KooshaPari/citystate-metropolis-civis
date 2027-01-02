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
        private CivisMapToolMode _mode = CivisMapToolMode.ClaimTile;

        public CivisMapToolMode Mode
        {
            get { return _mode; }
            set
            {
                // The Forces-tab Rally button assigns CommandTroops on every click.
                // Arm a one-shot click so the next map click records the rally tile.
                _rallyClickPending = value == CivisMapToolMode.CommandTroops;
                _mode = value;
            }
        }
        public uint SelectedPolityId { get; set; } = LivingWorldController.PlayerPolityId;
        public string SelectedFacilityId { get; set; } = "SupplyDepot";

        /// <summary>Rally tile for newly trained units (Forces tab Rally control).</summary>
        public TileCoord? RallyPoint { get; set; }

        private readonly List<uint> _selectedUnitIds = new List<uint>();
        private bool _rallyClickPending;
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

                if (ReadSecondaryClick())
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
                else if (ReadPrimaryActionDown())
                {
                    ExecuteMapClick(mod, tile, hitPoint);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] WorldBoxGodTool error: " + ex.Message);
            }
        }

        private static bool TryGetSgInput(out SGInput input)
        {
            input = null;
            try
            {
                input = SGInput._;
            }
            catch
            {
                // Native input bridge unavailable: use UnityEngine.Input instead.
            }
            return input != null;
        }

        private static bool ReadPrimaryActionUp()
        {
            return Input.GetMouseButtonUp(0);
        }

        private static bool ReadKey(KeyCode key)
        {
            return Input.GetKey(key);
        }

        private static bool ReadKeyDown(KeyCode key)
        {
            return Input.GetKeyDown(key);
        }

        private static bool ReadSecondaryClick()
        {
            SGInput input;
            if (TryGetSgInput(out input))
            {
                try
                {
                    if (input.GetSecondaryClick())
                    {
                        return true;
                    }
                }
                catch
                {
                    // Fall through to UnityEngine.Input.
                }
            }
            return Input.GetMouseButtonDown(1);
        }

        private static bool ReadPrimaryActionDown()
        {
            SGInput input;
            if (TryGetSgInput(out input))
            {
                try
                {
                    if (input.GetActionDown(PlayerInputAction.PrimaryAction))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Fall through to UnityEngine.Input.
                }
            }
            return Input.GetMouseButtonDown(0);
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
                    ServiceType slot = HarmonyShims.NativeToolbarAndParcelShim.IsCivisServiceSlot(_armedParcelSlot)
                        ? _armedParcelSlot
                        : ResolveMilitaryServiceSlot(SelectedFacilityId);
                    ArmNativeMilitaryParcel(slot);
                    break;
                }

                case CivisMapToolMode.CommandTroops:
                {
                    if (_rallyClickPending)
                    {
                        SetRallyPoint(tile);
                        break;
                    }
                    SelectUnitsAtTile(mod, tile);
                    break;
                }
            }
        }

        public void ArmParcelSlot(ServiceType slot)
        {
            _armedParcelSlot = HarmonyShims.NativeToolbarAndParcelShim.IsCivisServiceSlot(slot)
                ? slot
                : ServiceType.None;
            HarmonyShims.NativeToolbarAndParcelShim.SetActiveMilitaryParcelSlot(_armedParcelSlot);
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

            if (ToolManager._ != null)
            {
                try
                {
                    ToolManager._.SwitchTool("Lot");
                    // CloseTools_Postfix runs inside SwitchTool and clears the active slot; re-arm it.
                    HarmonyShims.NativeToolbarAndParcelShim.SetActiveMilitaryParcelSlot(slot);
                    SGModAPI.Notify(
                        "Native parcel armed: " + slot + " (native zoning active; Civis upkeep and Census tracking enabled).",
                        4f);
                    return;
                }
                catch
                {
                    // Fall through to notification below.
                }
            }

            SGModAPI.Notify(
                "Native parcel armed: " + slot + ". Use native zoning to place; Civis upkeep and Census tracking are active.",
                4f);
        }

        private static ServiceType ResolveMilitaryServiceSlot(string structureId)
        {
            switch ((structureId ?? string.Empty).Trim())
            {
                case "CommandHq":
                case "command_hq": return ServiceType.None40;
                case "SupplyDepot":
                case "supply_depot": return ServiceType.None41;
                case "Barracks":
                case "barracks": return ServiceType.None42;
                case "MotorPool":
                case "motor_pool": return ServiceType.None43;
                case "RadarStation":
                case "radar_station": return ServiceType.None44;
                case "SamBattery":
                case "sam_battery": return ServiceType.None45;
                case "ArtilleryFirebase":
                case "artillery_firebase": return ServiceType.None46;
                case "Airfield":
                case "airfield": return ServiceType.None47;
                case "NavalPier":
                case "naval_pier": return ServiceType.None48;
                case "FrontierFob":
                case "frontier_fob": return ServiceType.None49;
                default: return ServiceType.None;
            }
        }

        private void UpdateTroopCommandInput(CivisMetropolisMod mod, TileCoord tile, Vector3 hitPoint)
        {
            if (ReadPrimaryActionDown())
            {
                if (_rallyClickPending)
                {
                    SetRallyPoint(tile);
                    return;
                }

                _boxSelecting = true;
                _boxStartTile = tile;
                _selectedUnitIds.Clear();
                SelectUnitsAtTile(mod, tile);
                return;
            }

            if (_boxSelecting && ReadPrimaryActionUp())
            {
                BoxSelectUnits(mod, _boxStartTile, tile);
                _boxSelecting = false;
                SGModAPI.Notify("Selected " + _selectedUnitIds.Count + " units.", 2f);
                return;
            }

            if (ReadSecondaryClick())
            {
                if (_selectedUnitIds.Count == 0)
                {
                    SGModAPI.Notify("Select units with left-click or drag before issuing an order.", 3f);
                    return;
                }

                bool attackMove = ReadKey(KeyCode.A) || ReadKey(KeyCode.LeftShift);
                int issued = HarmonyShims.NativeToolbarAndParcelShim.IssueBattalionOrders(
                    _selectedUnitIds, hitPoint.x, hitPoint.z, attackMove);
                SGModAPI.Notify(
                    (attackMove ? "Attack-move" : "Move") + " order sent to " + issued + " units at " + tile + ".",
                    3f);
                return;
            }

            if (ReadKeyDown(KeyCode.Escape))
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

            // Select real live UnitIds from World.Units, never PolityIds from World.Polities.
            int added = 0;
            foreach (UnitGroupState unit in mod.Controller.World.Units.Values)
            {
                if (unit.HealthBp <= 0 || unit.PolityId != LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                if (unit.Tile.X == tile.X && unit.Tile.Y == tile.Y
                    && !_selectedUnitIds.Contains(unit.UnitId))
                {
                    _selectedUnitIds.Add(unit.UnitId);
                    added++;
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

            // Box selection uses real UnitIds from World.Units, never PolityIds.
            _selectedUnitIds.Clear();
            foreach (UnitGroupState unit in mod.Controller.World.Units.Values)
            {
                if (unit.HealthBp <= 0 || unit.PolityId != LivingWorldController.PlayerPolityId)
                {
                    continue;
                }

                TileCoord unitTile = unit.Tile;
                if (unitTile.X >= minX && unitTile.X <= maxX
                    && unitTile.Y >= minY && unitTile.Y <= maxY
                    && !_selectedUnitIds.Contains(unit.UnitId))
                {
                    _selectedUnitIds.Add(unit.UnitId);
                }
            }
        }

        /// <summary>Forces-tab Rally hook: records the rally tile and queues the quick-spam set.</summary>
        public void SetRallyPoint(TileCoord tile)
        {
            RallyPoint = tile;
            _rallyClickPending = false;

            CivisMetropolisMod mod = CivisMetropolisMod.Instance;
            if (mod == null)
            {
                return;
            }

            try
            {
                // Issue a real move order to the current player-unit selection when one exists.
                // Newly queued production uses EnqueueQuickSpam(); the rally tile is retained on
                // this tool for the Forces-tab Rally control and follow-up orders.
                int issued = 0;
                if (_selectedUnitIds.Count > 0 && mod.Controller != null && mod.Controller.IsInitialized)
                {
                    Vec3 center = mod.Controller.Grid.TileToWorldCenter(tile);
                    issued = OrderSelectedUnits(new Vector3(center.X, center.Y, center.Z), false);
                }

                int queued = mod.FullWarfareBridge == null ? 0 : mod.FullWarfareBridge.EnqueueQuickSpam();
                SGModAPI.Notify(
                    "Rally point set to " + tile + ". Ordered " + issued + " units; queued " + queued + " unit batches.",
                    3f);
            }
            catch (Exception ex)
            {
                mod.LogWarning("[CivisMetropolis] SetRallyPoint warning: " + ex.Message);
            }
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
                    if (mod.NativeBottomToolbar != null && mod.NativeBottomToolbar.IsInstalled)
                    {
                        mod.NativeBottomToolbar.ToggleCivisNativeBar();
                    }
                    else
                    {
                        mod.ToggleCivisTool();
                    }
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

                // 5. Opt-in smoke probe (CIVIS_SMOKE_TEST=1 only).
                mod.TickSmokeProbe();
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
