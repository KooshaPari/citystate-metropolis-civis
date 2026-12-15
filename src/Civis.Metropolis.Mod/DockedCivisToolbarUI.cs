using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Native docked bottom-center Civis tool strip instantiated directly from SGModUIResources._.panel
    /// under SGModUIResources._.parent with its own Canvas + GraphicRaycaster (zero CreateWindow popouts).
    /// Slides in/out smoothly via Utils.SlidePanelY when WorldBoxGodTool enables/disables,
    /// deriving vertical clearance dynamically from SGModUIResources._.modToolBar (Modern UI safe).
    /// </summary>
    public sealed class DockedCivisToolbarUI : IDisposable
    {
        private const float StripWidth = 1860f;
        private const float StripHeight = 168f;
        private const float HiddenY = -240f;

        private readonly CivisMetropolisMod _mod;
        private readonly List<uint> _polityOptionIds = new List<uint>();

        private RectTransform _strip;
        private Canvas _canvas;
        private bool _isOpen;
        private bool _suppressCallbacks;
        private bool _disposed;

        // Row 1 buttons
        private Button _btnMapPolitical;
        private Button _btnMapDiplomacy;
        private Button _btnMapClaims;
        private Button _btnMapOff;
        private Button _btnClaimTile;
        private Button _btnInspect;
        private Button _btnPaint;
        private Button _btnSpawnHq;
        private Button _btnSpawnFob;
        private Button _btnSpawnRaider;

        // Row 2 controls
        private TMP_Dropdown _polityDropdown;
        private Button _btnEnforcement;
        private TextMeshProUGUI _enforcementLabel;
        private Button _btnAiAutonomy;
        private TextMeshProUGUI _aiAutonomyLabel;
        private Button _btnDiplomacyDrawer;
        private TextMeshProUGUI _diplomacyDrawerLabel;

        public bool IsOpen => _isOpen;

        public DockedCivisToolbarUI(CivisMetropolisMod mod)
        {
            _mod = mod;
        }

        public void SetOpen(bool open)
        {
            if (_disposed)
            {
                return;
            }

            if (open && _strip == null)
            {
                BuildStrip();
            }

            if (_strip == null)
            {
                return;
            }

            _isOpen = open;
            if (open)
            {
                Refresh();
                float openY = ComputeOpenY();
                Utils.SlidePanelY(_strip, openY, 0.2f, open: true);
            }
            else
            {
                Utils.SlidePanelY(_strip, HiddenY, 0.15f, open: false);
            }
        }

        public void Refresh()
        {
            if (_disposed || _strip == null)
            {
                return;
            }

            SGModUIResources kit = SGModUIResources._;
            LivingWorldController ctrl = _mod.Controller;
            if (kit == null || ctrl == null || !ctrl.IsInitialized)
            {
                return;
            }

            _suppressCallbacks = true;
            try
            {
                CivisMapMode mapMode = ctrl.SandboxSettings.OverlayVisible
                    ? ctrl.SandboxSettings.MapMode
                    : CivisMapMode.Off;

                SetSelected(kit, _btnMapPolitical, mapMode == CivisMapMode.Political);
                SetSelected(kit, _btnMapDiplomacy, mapMode == CivisMapMode.DiplomaticStance);
                SetSelected(kit, _btnMapClaims, mapMode == CivisMapMode.BorderFrictionAndClaims);
                SetSelected(kit, _btnMapOff, mapMode == CivisMapMode.Off);

                CivisMapToolMode toolMode = _mod.GodTool != null ? _mod.GodTool.Mode : CivisMapToolMode.Inspect;
                SetSelected(kit, _btnClaimTile, toolMode == CivisMapToolMode.ClaimTile);
                SetSelected(kit, _btnInspect, toolMode == CivisMapToolMode.Inspect);
                SetSelected(kit, _btnPaint, toolMode == CivisMapToolMode.PaintTile);
                SetSelected(kit, _btnSpawnHq, toolMode == CivisMapToolMode.SpawnPolityHQ);
                SetSelected(kit, _btnSpawnFob, toolMode == CivisMapToolMode.SpawnFOB);
                SetSelected(kit, _btnSpawnRaider, toolMode == CivisMapToolMode.SpawnRaiderCamp);

                RebuildPolityDropdown(ctrl);

                TerritoryEnforcementMode enf = ctrl.SandboxSettings.TerritoryEnforcement;
                if (_enforcementLabel != null)
                {
                    _enforcementLabel.text = FormatEnforcementLabel(enf);
                }

                SetSelected(kit, _btnEnforcement, enf == TerritoryEnforcementMode.StrictBlock);

                bool aiOn = ctrl.SandboxSettings.AiAutonomyEnabled;
                if (_aiAutonomyLabel != null)
                {
                    _aiAutonomyLabel.text = aiOn ? "AI: ON" : "AI: OFF";
                }

                SetSelected(kit, _btnAiAutonomy, aiOn);

                bool drawerOpen = _mod.DiplomacyDrawer != null && _mod.DiplomacyDrawer.IsOpen;
                if (_diplomacyDrawerLabel != null)
                {
                    _diplomacyDrawerLabel.text = drawerOpen ? "Diplomacy <<" : "Diplomacy >>";
                }

                SetSelected(kit, _btnDiplomacyDrawer, drawerOpen);
            }
            finally
            {
                _suppressCallbacks = false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isOpen = false;
            if (_strip != null)
            {
                try { UnityEngine.Object.Destroy(_strip.gameObject); } catch { }
                _strip = null;
                _canvas = null;
            }
        }

        private void BuildStrip()
        {
            SGModUIResources kit = SGModUIResources._;
            if (kit == null || kit.panel == null || kit.parent == null)
            {
                return;
            }

            RectTransform root = UnityEngine.Object.Instantiate(kit.panel, kit.parent, false);
            root.name = "CivisDockedToolbar";
            root.anchorMin = new Vector2(0.5f, 0f);
            root.anchorMax = new Vector2(0.5f, 0f);
            root.pivot = new Vector2(0.5f, 0f);
            root.sizeDelta = new Vector2(StripWidth, StripHeight);
            root.anchoredPosition = new Vector2(0f, HiddenY);

            Image bg = root.GetComponent<Image>();
            if (bg != null)
            {
                bg.color = Color.white;
            }

            _canvas = root.GetComponent<Canvas>();
            if (_canvas == null)
            {
                _canvas = root.gameObject.AddComponent<Canvas>();
            }

            _canvas.enabled = false;
            if (root.GetComponent<GraphicRaycaster>() == null)
            {
                root.gameObject.AddComponent<GraphicRaycaster>();
            }

            _strip = root;

            // =================================================================
            // Row 1 (y = 14): Map Modes | Claim Tile | WorldBox God Tools
            // =================================================================
            float x = 20f;
            float y1 = 14f;
            float h = 64f;
            float gap = 8f;

            _btnMapPolitical = AddToolBtn(kit, root, "Political", x, y1, 152f, h,
                () => _mod.SetMapMode(CivisMapMode.Political), "Political borders map mode");
            x += 152f + gap;

            _btnMapDiplomacy = AddToolBtn(kit, root, "Diplomacy", x, y1, 164f, h,
                () => _mod.SetMapMode(CivisMapMode.DiplomaticStance), "Diplomatic stance color map mode");
            x += 164f + gap;

            _btnMapClaims = AddToolBtn(kit, root, "Claims", x, y1, 134f, h,
                () => _mod.SetMapMode(CivisMapMode.BorderFrictionAndClaims), "Border friction & claimable frontier map mode");
            x += 134f + gap;

            _btnMapOff = AddToolBtn(kit, root, "Off", x, y1, 96f, h,
                () => _mod.SetMapMode(CivisMapMode.Off), "Hide territory map overlay");
            x += 96f + 26f;

            _btnClaimTile = AddToolBtn(kit, root, "Claim Tile $25k", x, y1, 260f, h,
                () => SetToolMode(CivisMapToolMode.ClaimTile), "Click an adjacent dry frontier tile to claim for $25,000");
            x += 260f + 26f;

            _btnInspect = AddToolBtn(kit, root, "Inspect", x, y1, 148f, h,
                () => SetToolMode(CivisMapToolMode.Inspect), "Inspect any map tile's owner, stage, and site");
            x += 148f + gap;

            _btnPaint = AddToolBtn(kit, root, "Paint", x, y1, 128f, h,
                () => SetToolMode(CivisMapToolMode.PaintTile), "WorldBox God Tool: paint tile to selected polity");
            x += 128f + gap;

            _btnSpawnHq = AddToolBtn(kit, root, "Spawn HQ", x, y1, 174f, h,
                () => SetToolMode(CivisMapToolMode.SpawnPolityHQ), "Spawn a new autonomous polity with physical starter camp");
            x += 174f + gap;

            _btnSpawnFob = AddToolBtn(kit, root, "Spawn FOB", x, y1, 184f, h,
                () => SetToolMode(CivisMapToolMode.SpawnFOB), "Build a forward operating base for selected polity");
            x += 184f + gap;

            _btnSpawnRaider = AddToolBtn(kit, root, "Raider", x, y1, 144f, h,
                () => SetToolMode(CivisMapToolMode.SpawnRaiderCamp), "Spawn a hostile Raider Camp with physical outpost");

            // =================================================================
            // Row 2 (y = 90): Polity Picker | Triggers | Enforcement | AI | Diplomacy Drawer
            // =================================================================
            float x2 = 20f;
            float y2 = 90f;

            _polityDropdown = kit.CreateDropdown(root, new List<string> { "1: Player Metropolis" }, 0, x2, y2, 410f, OnPolitySelected);
            SGModUIResources.SetTooltip(_polityDropdown, "Active polity target for Paint, Spawn FOB, and God triggers");
            x2 += 410f + 18f;

            AddToolBtn(kit, root, "Whisper War", x2, y2, 200f, h, OnWhisperWarClicked,
                "WorldBox God Trigger: ignite war between Player and selected polity");
            x2 += 200f + gap;

            AddToolBtn(kit, root, "Force Peace", x2, y2, 190f, h, OnForcePeaceClicked,
                "WorldBox God Trigger: force immediate peace with selected polity");
            x2 += 190f + gap;

            AddToolBtn(kit, root, "Rebellion", x2, y2, 168f, h, OnTriggerRebellionClicked,
                "WorldBox God Trigger: spark a local faction rebellion inside selected polity");
            x2 += 168f + 18f;

            _btnEnforcement = AddToolBtn(kit, root, "Strict Borders", x2, y2, 286f, h, OnCycleEnforcementClicked,
                "Cycle territory build gating: Strict Borders / Warn+Friction / God Bypass");
            _enforcementLabel = _btnEnforcement.GetComponentInChildren<TextMeshProUGUI>(true);
            x2 += 286f + gap;

            _btnAiAutonomy = AddToolBtn(kit, root, "AI: ON", x2, y2, 152f, h, OnToggleAiAutonomyClicked,
                "Toggle autonomous AI polity growth, expansion, and diplomacy");
            _aiAutonomyLabel = _btnAiAutonomy.GetComponentInChildren<TextMeshProUGUI>(true);
            x2 += 152f + 18f;

            _btnDiplomacyDrawer = AddToolBtn(kit, root, "Diplomacy >>", x2, y2, 240f, h, () => _mod.ToggleDiplomacyDrawer(),
                "Slide open the Right-Edge Polities & Diplomacy drawer");
            _diplomacyDrawerLabel = _btnDiplomacyDrawer.GetComponentInChildren<TextMeshProUGUI>(true);
        }

        private static Button AddToolBtn(
            SGModUIResources kit,
            Transform parent,
            string text,
            float x,
            float y,
            float width,
            float height,
            UnityEngine.Events.UnityAction onClick,
            string tooltip)
        {
            Button btn = kit.CreateButton(parent, text, x, y, width, height, onClick, fontSize: 24f);
            if (!string.IsNullOrEmpty(tooltip))
            {
                SGModUIResources.SetTooltip(btn, tooltip);
            }

            return btn;
        }

        private static void SetSelected(SGModUIResources kit, Button btn, bool selected)
        {
            if (kit != null && btn != null)
            {
                kit.SetButtonColors(btn, selected);
            }
        }

        private static float ComputeOpenY()
        {
            SGModUIResources kit = SGModUIResources._;
            if (kit != null && kit.modToolBar != null)
            {
                return kit.modToolBar.anchoredPosition.y + 128f;
            }

            return 408f;
        }

        private void SetToolMode(CivisMapToolMode mode)
        {
            if (_mod.GodTool == null)
            {
                return;
            }

            _mod.GodTool.Mode = mode;
            if (SGModAPI.ActiveTool != _mod.GodTool)
            {
                SGModAPI.OpenTool(_mod.GodTool);
            }

            Refresh();
        }

        private void RebuildPolityDropdown(LivingWorldController ctrl)
        {
            if (_polityDropdown == null)
            {
                return;
            }

            uint currentSelected = _mod.GodTool != null
                ? _mod.GodTool.SelectedPolityId
                : LivingWorldController.PlayerPolityId;

            _polityOptionIds.Clear();
            var labels = new List<string>();
            int selectedIndex = 0;

            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                if (p.PolityId == currentSelected)
                {
                    selectedIndex = _polityOptionIds.Count;
                }

                _polityOptionIds.Add(p.PolityId);
                labels.Add(p.PolityId + ": " + p.Name);
            }

            if (currentSelected == LivingWorldController.NeutralOwnerId)
            {
                selectedIndex = _polityOptionIds.Count;
            }

            _polityOptionIds.Add(LivingWorldController.NeutralOwnerId);
            labels.Add("0: Unclaimed Frontier");

            _polityDropdown.ClearOptions();
            _polityDropdown.AddOptions(labels);
            _polityDropdown.SetValueWithoutNotify(Mathf.Clamp(selectedIndex, 0, Math.Max(0, labels.Count - 1)));
            _polityDropdown.RefreshShownValue();
        }

        private void OnPolitySelected(int index)
        {
            if (_suppressCallbacks || _mod.GodTool == null || index < 0 || index >= _polityOptionIds.Count)
            {
                return;
            }

            _mod.GodTool.SelectedPolityId = _polityOptionIds[index];
        }

        private uint ResolveInterventionTarget(LivingWorldController ctrl)
        {
            if (_mod.GodTool != null
                && _mod.GodTool.SelectedPolityId != LivingWorldController.PlayerPolityId
                && _mod.GodTool.SelectedPolityId != LivingWorldController.NeutralOwnerId
                && ctrl.World.Polities.ContainsKey(_mod.GodTool.SelectedPolityId))
            {
                return _mod.GodTool.SelectedPolityId;
            }

            foreach (uint pid in ctrl.World.Polities.Keys)
            {
                if (pid != LivingWorldController.PlayerPolityId)
                {
                    return pid;
                }
            }

            return 0u;
        }

        private void OnWhisperWarClicked()
        {
            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized) return;

            uint target = ResolveInterventionTarget(ctrl);
            if (target == 0u)
            {
                SGModAPI.Notify("Select or spawn a neighbor polity first.", 3f);
                return;
            }

            ctrl.WhisperOfWar(LivingWorldController.PlayerPolityId, target);
            _mod.NotifyWorldMutated("Whisper of War: conflict ignited with " + ctrl.World.Polities[target].Name);
        }

        private void OnForcePeaceClicked()
        {
            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized) return;

            uint target = ResolveInterventionTarget(ctrl);
            if (target == 0u)
            {
                SGModAPI.Notify("Select or spawn a neighbor polity first.", 3f);
                return;
            }

            ctrl.ForcePeace(LivingWorldController.PlayerPolityId, target);
            _mod.NotifyWorldMutated("Force Peace: peace imposed with " + ctrl.World.Polities[target].Name);
        }

        private void OnTriggerRebellionClicked()
        {
            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized) return;

            uint target = ResolveInterventionTarget(ctrl);
            if (target == 0u)
            {
                SGModAPI.Notify("Select or spawn a neighbor polity first.", 3f);
                return;
            }

            PolityState targetPolity = ctrl.World.Polities[target];
            TileCoord? seedTile = FindRebellionSeedTile(ctrl, targetPolity);
            if (!seedTile.HasValue)
            {
                SGModAPI.Notify("No non-HQ tile available for rebellion in " + targetPolity.Name, 3f);
                return;
            }

            PolityState rebel = ctrl.TriggerRebellion(target, seedTile.Value);
            _mod.EnqueuePendingSettlementOrders();
            _mod.NotifyWorldMutated("Rebellion triggered! '" + rebel.Name + "' rose against " + targetPolity.Name);
        }

        private void OnCycleEnforcementClicked()
        {
            if (_suppressCallbacks || _mod.Controller == null || !_mod.Controller.IsInitialized)
            {
                return;
            }

            TerritoryEnforcementMode cur = _mod.Controller.SandboxSettings.TerritoryEnforcement;
            TerritoryEnforcementMode next;
            switch (cur)
            {
                case TerritoryEnforcementMode.StrictBlock:
                    next = TerritoryEnforcementMode.WarnAndFriction;
                    break;
                case TerritoryEnforcementMode.WarnAndFriction:
                    next = TerritoryEnforcementMode.GodBypass;
                    break;
                default:
                    next = TerritoryEnforcementMode.StrictBlock;
                    break;
            }

            _mod.SetTerritoryEnforcement(next);
        }

        private void OnToggleAiAutonomyClicked()
        {
            if (_suppressCallbacks || _mod.Controller == null || !_mod.Controller.IsInitialized)
            {
                return;
            }

            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.AiAutonomyEnabled = !updated.AiAutonomyEnabled;
            _mod.Controller.ApplySandboxSettings(updated);
            Refresh();
            SGModAPI.Notify("Civis AI Autonomy: " + (updated.AiAutonomyEnabled ? "ON" : "OFF"), 2.5f);
        }

        private static string FormatEnforcementLabel(TerritoryEnforcementMode mode)
        {
            switch (mode)
            {
                case TerritoryEnforcementMode.WarnAndFriction: return "Warn + Friction";
                case TerritoryEnforcementMode.GodBypass: return "God Bypass";
                default: return "Strict Borders";
            }
        }

        private static TileCoord? FindRebellionSeedTile(LivingWorldController ctrl, PolityState target)
        {
            TileCoord hqTile = default(TileCoord);
            bool hasHq = ctrl.World.Sites.TryGetValue(target.HqSiteId, out BaseSiteState hq);
            if (hasHq)
            {
                hqTile = hq.Tile;
            }

            foreach (TileCoord t in target.OwnedTiles)
            {
                if (!hasHq || !t.Equals(hqTile))
                {
                    return t;
                }
            }

            if (hasHq)
            {
                var offsets = new[] { new TileCoord(1, 0), new TileCoord(-1, 0), new TileCoord(0, 1), new TileCoord(0, -1) };
                for (int i = 0; i < offsets.Length; i++)
                {
                    var candidate = new TileCoord(hqTile.X + offsets[i].X, hqTile.Y + offsets[i].Y);
                    if (ctrl.IsTileInBounds(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }
    }
}
