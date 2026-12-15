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
        SpawnRaiderCamp = 4
    }

    /// <summary>
    /// Interactive WorldBox map-click tool activated via SGModAPI.OpenTool().
    /// Uses Raycaster.hit and SGInput._ to inspect tiles, paint polity territory,
    /// or drop HQs, FOBs, and Raider Camps directly on the live city map.
    /// </summary>
    public sealed class WorldBoxGodTool : MonoBehaviour
    {
        public CivisMapToolMode Mode { get; set; } = CivisMapToolMode.Inspect;
        public uint SelectedPolityId { get; set; } = LivingWorldController.PlayerPolityId;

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
                    ExecuteMapClick(mod, tile);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] WorldBoxGodTool error: " + ex.Message);
            }
        }

        private void OnDisable()
        {
            try
            {
                CivisMetropolisMod.Instance?.OverlayRenderer?.ClearCursorPreview();
            }
            catch
            {
                // Ignore during teardown
            }
        }

        private void ExecuteMapClick(CivisMetropolisMod mod, TileCoord tile)
        {
            LivingWorldController ctrl = mod.Controller;
            switch (Mode)
            {
                case CivisMapToolMode.Inspect:
                {
                    uint ownerId = ctrl.GetTileOwner(tile);
                    string ownerLabel = ownerId == LivingWorldController.NeutralOwnerId
                        ? "Neutral"
                        : (ctrl.World.Polities.TryGetValue(ownerId, out PolityState p) ? p.Name + " (#" + ownerId + ")" : "Polity #" + ownerId);
                    BaseSiteState site = ctrl.GetSiteAtTile(tile);
                    string siteLabel = site != null ? (" | Site: " + site.Name + " [" + site.Type + "]") : string.Empty;
                    SGModAPI.Notify("Tile " + tile + " — Owner: " + ownerLabel + siteLabel, 4f);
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
                    mod.NotifyWorldMutated("Spawned polity '" + created.Name + "' (#" + created.PolityId + ") at " + tile);
                    break;
                }

                case CivisMapToolMode.SpawnFOB:
                {
                    uint ownerId = SelectedPolityId != LivingWorldController.NeutralOwnerId
                        && ctrl.World.Polities.ContainsKey(SelectedPolityId)
                        ? SelectedPolityId
                        : LivingWorldController.PlayerPolityId;
                    BaseSiteState site = ctrl.SpawnSite(ownerId, SiteType.FOB, tile);
                    mod.NotifyWorldMutated("Built " + site.Name + " at " + tile);
                    break;
                }

                case CivisMapToolMode.SpawnRaiderCamp:
                {
                    int num = ctrl.World.Polities.Count + 1;
                    PolityState raider = ctrl.SpawnPolity("Raider Band " + num, null, tile, isRaider: true);
                    mod.NotifyWorldMutated("Spawned Raider Camp '" + raider.Name + "' at " + tile);
                    break;
                }
            }
        }

        private static string FormatModeCaption(CivisMapToolMode mode)
        {
            switch (mode)
            {
                case CivisMapToolMode.PaintTile: return "PAINT TILE";
                case CivisMapToolMode.SpawnPolityHQ: return "SPAWN POLITY HQ";
                case CivisMapToolMode.SpawnFOB: return "SPAWN FOB";
                case CivisMapToolMode.SpawnRaiderCamp: return "SPAWN RAIDER CAMP";
                default: return "INSPECT";
            }
        }

        private static Color ResolveModeColor(CivisMapToolMode mode)
        {
            switch (mode)
            {
                case CivisMapToolMode.PaintTile: return new Color(0.25f, 0.78f, 1f);
                case CivisMapToolMode.SpawnPolityHQ: return new Color(0.25f, 0.92f, 0.45f);
                case CivisMapToolMode.SpawnFOB: return new Color(1f, 0.8f, 0.2f);
                case CivisMapToolMode.SpawnRaiderCamp: return new Color(0.95f, 0.25f, 0.25f);
                default: return Color.white;
            }
        }
    }

    /// <summary>
    /// Always-active scene controller that listens to rebindable SGModKey hotkeys
    /// (F9 Territory Overlay, F10 God & Diplomacy Panel) and flushes dirty overlay redraws.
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
                    mod.ToggleGodPanel();
                }

                if (mod.Controller != null && mod.Controller.IsInitialized && mod.OverlayRenderer != null)
                {
                    mod.OverlayRenderer.RenderIfDirty(mod.Controller);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogError("[CivisMetropolis] CivisHotkeyController error: " + ex.Message);
            }
        }
    }
}
