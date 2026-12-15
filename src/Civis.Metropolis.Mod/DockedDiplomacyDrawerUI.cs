using System;
using System.Collections.Generic;
using System.Globalization;
using Civis.Metropolis.CoreAdapter;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Native right-edge docked Polities & Diplomacy drawer instantiated from SGModUIResources._.panel
    /// under SGModUIResources._.parent with its own Canvas + GraphicRaycaster (zero CreateWindow popouts).
    /// Slides smoothly via Utils.SlidePanelX matching native DataUI._.dataPanelRect and registers
    /// cleanly in SGModAPI.EscapeHandlers.
    /// </summary>
    public sealed class DockedDiplomacyDrawerUI : IDisposable
    {
        private const float DrawerWidth = 740f;
        private const float DrawerHeight = 1180f;
        private const float OpenX = -24f;
        private const float ClosedX = 780f;

        private readonly CivisMetropolisMod _mod;
        private readonly Func<bool> _escapeHandler;

        private RectTransform _drawer;
        private Canvas _canvas;
        private TextMeshProUGUI _subtitleLabel;
        private RectTransform _listContent;
        private bool _isOpen;
        private bool _escapeRegistered;
        private bool _disposed;

        public bool IsOpen => _isOpen;

        public DockedDiplomacyDrawerUI(CivisMetropolisMod mod)
        {
            _mod = mod;
            _escapeHandler = HandleEscape;
        }

        public void Toggle()
        {
            SetOpen(!_isOpen);
        }

        public void SetOpen(bool open)
        {
            if (_disposed)
            {
                return;
            }

            if (open && _drawer == null)
            {
                BuildDrawer();
            }

            if (_drawer == null)
            {
                return;
            }

            _isOpen = open;
            if (open)
            {
                Refresh();
                Utils.SlidePanelX(_drawer, OpenX, 0.22f, open: true);
            }
            else
            {
                Utils.SlidePanelX(_drawer, ClosedX, 0.18f, open: false);
            }

            _mod.DockedToolbar?.Refresh();
        }

        public void Refresh()
        {
            if (_disposed || _drawer == null || !_isOpen || _listContent == null)
            {
                return;
            }

            SGModUIResources kit = SGModUIResources._;
            LivingWorldController ctrl = _mod.Controller;
            if (kit == null || ctrl == null || !ctrl.IsInitialized)
            {
                return;
            }

            if (_subtitleLabel != null)
            {
                _subtitleLabel.text = string.Format(
                    CultureInfo.InvariantCulture,
                    "Day {0}  ·  {1} Polities  ·  {2} Sites  ·  {3}",
                    ctrl.DayCount,
                    ctrl.World.Polities.Count,
                    ctrl.World.Sites.Count,
                    ctrl.SandboxSettings.TerritoryEnforcement);
            }

            ClearChildren(_listContent);

            CivisWorldState world = ctrl.World;
            uint playerId = LivingWorldController.PlayerPolityId;
            float rowW = DrawerWidth - 68f;

            // Deterministic ordering: Player first, then neighbors sorted by PolityId
            var ids = new List<uint>(world.Polities.Keys);
            ids.Sort();

            for (int i = 0; i < ids.Count; i++)
            {
                uint pid = ids[i];
                PolityState polity = world.Polities[pid];
                bool isPlayer = pid == playerId;
                int siteCount = ctrl.CountSitesForPolity(pid);

                PolitySettlementState devState = null;
                ctrl.SettlementStates.TryGetValue(pid, out devState);
                int stage = devState != null ? devState.DevelopmentStage : 1;
                string personality = isPlayer
                    ? "Player"
                    : (devState != null ? devState.Personality.ToString() : "Lord");

                if (isPlayer)
                {
                    RectTransform row = SGModUIResources.AddRow(_listContent, 114f);
                    kit.CreatePanel(row, 0f, 0f, rowW, 108f, main: false);

                    string line1 = "<b>" + polity.Name + "</b> [You]  ·  Tiles: " + polity.OwnedTiles.Count
                        + "  ·  Sites: " + siteCount;
                    kit.CreateLabel(row, line1, 14f, 8f, rowW - 150f, 44f, fontSize: 25f, alignment: TextAlignmentOptions.MidlineLeft, wrap: false);

                    string line2 = "Borders: " + ctrl.SandboxSettings.TerritoryEnforcement
                        + "  ·  Map: " + ctrl.SandboxSettings.MapMode;
                    kit.CreateLabel(row, line2, 14f, 54f, rowW - 150f, 42f, fontSize: 22f, alignment: TextAlignmentOptions.MidlineLeft, wrap: false);

                    kit.CreateButton(row, "Focus", rowW - 134f, 24f, 120f, 58f, () => FocusPolity(ctrl, pid), fontSize: 22f);
                    continue;
                }

                DiplomaticRelationState rel = world.GetOrCreateRelation(playerId, pid);
                RectTransform nRow = SGModUIResources.AddRow(_listContent, 174f);
                kit.CreatePanel(nRow, 0f, 0f, rowW, 168f, main: false);

                string headerLine = string.Format(
                    CultureInfo.InvariantCulture,
                    "<b>{0}</b> [{1}] · {2} · Stage {3}/4",
                    polity.Name,
                    rel.State,
                    personality,
                    stage);
                kit.CreateLabel(nRow, headerLine, 14f, 6f, rowW - 28f, 42f, fontSize: 24f, alignment: TextAlignmentOptions.MidlineLeft, wrap: false);

                string statsLine = string.Format(
                    CultureInfo.InvariantCulture,
                    "Tiles: {0}  Sites: {1}  Treasury: ${2:N0}  Standing: {3}  Friction: {4}",
                    polity.OwnedTiles.Count,
                    siteCount,
                    polity.TreasuryMinor,
                    rel.Standing,
                    rel.BorderTensionMilli);
                kit.CreateLabel(nRow, statsLine, 14f, 50f, rowW - 28f, 38f, fontSize: 20f, alignment: TextAlignmentOptions.MidlineLeft, wrap: false);

                float btnY = 98f;
                float btnH = 54f;
                float gap = 8f;
                float btnW = (rowW - 28f - (gap * 4f)) / 5f;
                float bx = 14f;

                kit.CreateButton(nRow, "Trade", bx, btnY, btnW, btnH, () =>
                {
                    ctrl.SignTreaty(playerId, pid, TreatyType.Trade);
                    _mod.NotifyWorldMutated("Signed Trade Pact with " + polity.Name);
                }, fontSize: 20f);
                bx += btnW + gap;

                kit.CreateButton(nRow, "Non-Aggr", bx, btnY, btnW, btnH, () =>
                {
                    ctrl.SignTreaty(playerId, pid, TreatyType.NonAggression);
                    _mod.NotifyWorldMutated("Signed Non-Aggression Pact with " + polity.Name);
                }, fontSize: 20f);
                bx += btnW + gap;

                kit.CreateButton(nRow, "Peace", bx, btnY, btnW, btnH, () =>
                {
                    ctrl.ForcePeace(playerId, pid);
                    _mod.NotifyWorldMutated("Forced Peace with " + polity.Name);
                }, fontSize: 20f);
                bx += btnW + gap;

                kit.CreateButton(nRow, "War", bx, btnY, btnW, btnH, () =>
                {
                    ctrl.WhisperOfWar(playerId, pid);
                    _mod.NotifyWorldMutated("Declared War on " + polity.Name);
                }, fontSize: 20f);
                bx += btnW + gap;

                kit.CreateButton(nRow, "Focus", bx, btnY, btnW, btnH, () => FocusPolity(ctrl, pid), fontSize: 20f);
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

            if (_escapeRegistered)
            {
                SGModAPI.EscapeHandlers.Remove(_escapeHandler);
                _escapeRegistered = false;
            }

            if (_drawer != null)
            {
                try { UnityEngine.Object.Destroy(_drawer.gameObject); } catch { }
                _drawer = null;
                _canvas = null;
                _listContent = null;
                _subtitleLabel = null;
            }
        }

        private void BuildDrawer()
        {
            SGModUIResources kit = SGModUIResources._;
            if (kit == null || kit.panel == null || kit.parent == null)
            {
                return;
            }

            RectTransform root = UnityEngine.Object.Instantiate(kit.panel, kit.parent, false);
            root.name = "CivisDiplomacyDrawer";
            root.anchorMin = new Vector2(1f, 0.5f);
            root.anchorMax = new Vector2(1f, 0.5f);
            root.pivot = new Vector2(1f, 0.5f);
            root.sizeDelta = new Vector2(DrawerWidth, DrawerHeight);
            root.anchoredPosition = new Vector2(ClosedX, 0f);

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

            _drawer = root;

            kit.CreateLabel(root, "<b>Polities & Diplomacy</b>", 24f, 18f, DrawerWidth - 120f, 52f, fontSize: 32f);

            Button closeBtn = kit.CreateButton(root, "X", DrawerWidth - 84f, 16f, 60f, 56f, () => SetOpen(false), fontSize: 26f);
            SGModUIResources.SetTooltip(closeBtn, "Close Diplomacy Drawer (Esc)");

            _subtitleLabel = kit.CreateLabel(root, "Day 0", 24f, 72f, DrawerWidth - 48f, 40f, fontSize: 22f);

            kit.CreateScrollList(root, 20f, 122f, DrawerWidth - 40f, DrawerHeight - 144f, out _listContent, spacing: 10f);

            if (!_escapeRegistered)
            {
                SGModAPI.EscapeHandlers.Add(_escapeHandler);
                _escapeRegistered = true;
            }
        }

        private bool HandleEscape()
        {
            if (!_isOpen)
            {
                return false;
            }

            SetOpen(false);
            return true;
        }

        private static void FocusPolity(LivingWorldController ctrl, uint polityId)
        {
            if (ctrl == null || !ctrl.IsInitialized || !ctrl.World.Polities.TryGetValue(polityId, out PolityState polity))
            {
                return;
            }

            Vector3 target = Vector3.zero;
            if (ctrl.World.Sites.TryGetValue(polity.HqSiteId, out BaseSiteState hq))
            {
                Vec3 pos = (hq.WorldPosition.X != 0f || hq.WorldPosition.Z != 0f)
                    ? hq.WorldPosition
                    : ctrl.Grid.TileToWorldCenter(hq.Tile);
                target = new Vector3(pos.X, 0f, pos.Z);
            }
            else
            {
                foreach (TileCoord tile in polity.OwnedTiles)
                {
                    Vec3 pos = ctrl.Grid.TileToWorldCenter(tile);
                    target = new Vector3(pos.X, 0f, pos.Z);
                    break;
                }
            }

            try
            {
                target.y = SGModEdit.GroundHeight(target);
                if (Metropolis_Camera._ != null)
                {
                    Metropolis_Camera._.MoveCameraTo(target, keepZoom: false, distance: 420f);
                }
            }
            catch (Exception ex)
            {
                CivisMetropolisMod.Instance?.LogWarning("[CivisMetropolis] FocusCamera warning: " + ex.Message);
            }
        }

        private static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
            }
        }
    }
}
