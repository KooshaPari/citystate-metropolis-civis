using System;
using System.Collections.Generic;
using System.Globalization;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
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
    public sealed class DockedDiplomacyDrawerUI : ICivisDrawerSurface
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
        private Button _tabPolitiesBtn;
        private Button _tabLogisticsBtn;
        private int _activeTab; // 0 = Polities & Diplomacy, 1 = Logistics & Forces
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

            if (_tabPolitiesBtn != null) kit.SetButtonColors(_tabPolitiesBtn, _activeTab == 0);
            if (_tabLogisticsBtn != null) kit.SetButtonColors(_tabLogisticsBtn, _activeTab == 1);

            if (_activeTab == 1)
            {
                RefreshLogisticsAndForcesTab(kit, ctrl);
                return;
            }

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

            float tabW = (DrawerWidth - 52f) * 0.5f;
            _tabPolitiesBtn = kit.CreateButton(root, "Polities & Diplomacy", 20f, 118f, tabW, 52f, () =>
            {
                _activeTab = 0;
                Refresh();
            }, fontSize: 22f);
            _tabLogisticsBtn = kit.CreateButton(root, "Logistics & Forces", 32f + tabW, 118f, tabW, 52f, () =>
            {
                _activeTab = 1;
                Refresh();
            }, fontSize: 22f);

            kit.CreateScrollList(root, 20f, 180f, DrawerWidth - 40f, DrawerHeight - 202f, out _listContent, spacing: 10f);

            if (!_escapeRegistered)
            {
                SGModAPI.EscapeHandlers.Add(_escapeHandler);
                _escapeRegistered = true;
            }
        }

        private void RefreshLogisticsAndForcesTab(SGModUIResources kit, LivingWorldController ctrl)
        {
            float rowW = DrawerWidth - 68f;
            uint playerId = LivingWorldController.PlayerPolityId;
            TandemEconomyTrafficBridge econ = _mod.EconomyBridge;
            TandemWarfareBridge warfare = _mod.WarfareBridge;

            // 1. 5-Good FIFO Stockpile & Military Summary Card
            RectTransform stockRow = SGModUIResources.AddRow(_listContent, 168f);
            kit.CreatePanel(stockRow, 0f, 0f, rowW, 162f, main: false);

            int food = econ?.Engine?.GetPolityGoodTotal(playerId, MaterialGood.Food) ?? 0;
            int fuel = econ?.Engine?.GetPolityGoodTotal(playerId, MaterialGood.Fuel) ?? 0;
            int steel = econ?.Engine?.GetPolityGoodTotal(playerId, MaterialGood.SteelParts) ?? 0;
            int munitions = econ?.Engine?.GetPolityGoodTotal(playerId, MaterialGood.Munitions) ?? 0;
            int power = econ?.Engine?.GetPolityGoodTotal(playerId, MaterialGood.PowerReserve) ?? 0;

            int playerUnits = 0;
            int aiUnits = 0;
            foreach (UnitGroupState u in ctrl.World.Units.Values)
            {
                if (u.HealthBp <= 0) continue;
                if (u.PolityId == playerId) playerUnits++;
                else aiUnits++;
            }

            string wconLabel = warfare != null ? warfare.GetPlayerWcon().ToString() : "WeaponsFree";
            int techTier = warfare != null ? warfare.GetPolityTechTier(playerId) : 1;

            kit.CreateLabel(stockRow, "<b>Player 5-Good FIFO Stocks &amp; Forces</b>", 14f, 8f, rowW - 28f, 38f, fontSize: 24f);
            kit.CreateLabel(stockRow,
                string.Format(CultureInfo.InvariantCulture, "Food: {0}  ·  Fuel: {1}  ·  SteelParts: {2}  ·  Munitions: {3}  ·  Power: {4}",
                    food, fuel, steel, munitions, power),
                14f, 48f, rowW - 28f, 38f, fontSize: 20f);
            kit.CreateLabel(stockRow,
                string.Format(CultureInfo.InvariantCulture, "Tech: T{0}  ·  WCON: {1}  ·  Player Units: {2}  ·  AI Units: {3}",
                    techTier, wconLabel, playerUnits, aiUnits),
                14f, 88f, rowW - 28f, 34f, fontSize: 20f);
            int avgCongPct = (econ?.LastObservedAvgCongestionBp ?? 0) / 100;
            kit.CreateLabel(stockRow,
                string.Format(CultureInfo.InvariantCulture, "Live Road Congestion: {0}%  ·  Convoy Edges: {1}  ·  WaterGrid: {2}",
                    avgCongPct, econ?.ActiveRouteEdgeCount ?? 0, (warfare != null && warfare.WaterGridBaked) ? "Ready" : "Baking"),
                14f, 122f, rowW - 28f, 32f, fontSize: 19f);

            // 2. Active Convoys & Road Congestion Delays
            if (econ != null && econ.Engine != null)
            {
                IReadOnlyList<ConvoyDelayStatus> convoys = econ.Engine.Convoys.GetConvoyStatuses(ctrl.World);
                RectTransform convHeader = SGModUIResources.AddRow(_listContent, 46f);
                kit.CreateLabel(convHeader, "<b>Active Convoys (" + convoys.Count + ")</b>", 8f, 4f, rowW - 16f, 38f, fontSize: 23f);

                if (convoys.Count == 0)
                {
                    RectTransform emptyRow = SGModUIResources.AddRow(_listContent, 56f);
                    kit.CreatePanel(emptyRow, 0f, 0f, rowW, 50f, main: false);
                    kit.CreateLabel(emptyRow, "No active convoys in transit.", 14f, 8f, rowW - 28f, 34f, fontSize: 20f);
                }
                else
                {
                    int limit = Math.Min(convoys.Count, 8);
                    for (int i = 0; i < limit; i++)
                    {
                        ConvoyDelayStatus c = convoys[i];
                        RectTransform cRow = SGModUIResources.AddRow(_listContent, 86f);
                        kit.CreatePanel(cRow, 0f, 0f, rowW, 80f, main: false);
                        string l1 = string.Format(CultureInfo.InvariantCulture,
                            "<b>Convoy #{0}</b> [{1}] {2} x{3}  (Site {4} -> {5})",
                            c.ConvoyId, c.Mode, c.Good, c.Quantity, c.OriginSiteId, c.DestSiteId);
                        string l2 = string.Format(CultureInfo.InvariantCulture,
                            "Status: {0}  ·  Road Congestion: {1}%  ·  Delay Ticks: {2}",
                            c.Status, c.CurrentCongestionBp / 100, c.CongestionDelayTicks);
                        kit.CreateLabel(cRow, l1, 14f, 6f, rowW - 28f, 34f, fontSize: 20f);
                        kit.CreateLabel(cRow, l2, 14f, 42f, rowW - 28f, 32f, fontSize: 19f);
                    }
                }

                // 3. Causal Shortage Tracer Readouts
                RectTransform traceHeader = SGModUIResources.AddRow(_listContent, 46f);
                kit.CreateLabel(traceHeader, "<b>Causal Shortage Diagnostics</b>", 8f, 4f, rowW - 16f, 38f, fontSize: 23f);

                int shortagesShown = 0;
                foreach (FacilityInstance fac in econ.Engine.Facilities.Values)
                {
                    if (fac.PolityId != playerId) continue;
                    CausalShortageTrace trace = econ.Engine.ShortageTracer.TraceSiteShortage(fac.SiteId);
                    if (trace != null && trace.HasShortage)
                    {
                        RectTransform tRow = SGModUIResources.AddRow(_listContent, 96f);
                        kit.CreatePanel(tRow, 0f, 0f, rowW, 90f, main: false);
                        kit.CreateLabel(tRow, "<b>" + fac.DisplayName + "</b> [SHORTAGE]", 14f, 6f, rowW - 28f, 32f, fontSize: 20f);
                        kit.CreateLabel(tRow, trace.SummaryLine, 14f, 38f, rowW - 28f, 48f, fontSize: 18f, wrap: true);
                        shortagesShown++;
                        if (shortagesShown >= 6) break;
                    }
                }

                if (shortagesShown == 0)
                {
                    RectTransform okRow = SGModUIResources.AddRow(_listContent, 56f);
                    kit.CreatePanel(okRow, 0f, 0f, rowW, 50f, main: false);
                    kit.CreateLabel(okRow, "All player facilities & supply chains healthy (0 shortages).", 14f, 8f, rowW - 28f, 34f, fontSize: 20f);
                }
            }

            // 4. Full Warfare (M4/M5) status, delegation hats, and quick unit spam.
            var fullWarfare = _mod.FullWarfareBridge;
            int structureCount = fullWarfare != null ? fullWarfare.StructureCount : 0;
            int arsenalUnitCount = fullWarfare != null ? fullWarfare.ArsenalUnitCount : 0;
            int activePatrolCount = fullWarfare != null ? fullWarfare.ActivePatrolCount : 0;
            int queuedOrderCount = fullWarfare != null ? fullWarfare.QueuedOrderCount : 0;
            long tollRevenueMinor = fullWarfare != null ? fullWarfare.TotalTollRevenueMinor : 0L;

            RectTransform fwHeader = SGModUIResources.AddRow(_listContent, 46f);
            kit.CreateLabel(fwHeader, "<b>Full Warfare (M4/M5)</b>", 8f, 4f, rowW - 16f, 38f, fontSize: 23f);

            RectTransform fwRow = SGModUIResources.AddRow(_listContent, 110f);
            kit.CreatePanel(fwRow, 0f, 0f, rowW, 104f, main: false);
            kit.CreateLabel(fwRow,
                string.Format(CultureInfo.InvariantCulture,
                    "Structures: {0}  ·  Arsenal Units: {1}  ·  Ambient Patrols: {2}",
                    structureCount, arsenalUnitCount, activePatrolCount),
                14f, 8f, rowW - 28f, 42f, fontSize: 20f, wrap: false);
            kit.CreateLabel(fwRow,
                string.Format(CultureInfo.InvariantCulture,
                    "Border Toll Revenue: {0:N0} minor  ·  Queued Orders: {1}",
                    tollRevenueMinor, queuedOrderCount),
                14f, 56f, rowW - 28f, 40f, fontSize: 20f, wrap: false);

            DelegationMask delegation = ResolveDelegationMask(_mod);
            // DelegationMask.Mayor / President / General (flags 1, 2, 4).
            const DelegationMask MayorHat = (DelegationMask)1;
            const DelegationMask PresidentHat = (DelegationMask)2;
            const DelegationMask GeneralHat = (DelegationMask)4;
            RectTransform hatRow = SGModUIResources.AddRow(_listContent, 82f);
            kit.CreatePanel(hatRow, 0f, 0f, rowW, 76f, main: false);
            kit.CreateLabel(hatRow, "<b>Delegation Hats</b>", 14f, 4f, rowW - 28f, 32f, fontSize: 20f, wrap: false);
            float hatGap = 8f;
            float hatBtnW = (rowW - 28f - (hatGap * 2f)) / 3f;
            Button mayorHatBtn = kit.CreateButton(hatRow, "MayorBot", 14f, 40f, hatBtnW, 32f, () =>
            {
                fullWarfare?.ToggleDelegationHat(MayorHat);
                Refresh();
            }, fontSize: 18f);
            Button presidentHatBtn = kit.CreateButton(hatRow, "PresidentBot", 14f + hatBtnW + hatGap, 40f, hatBtnW, 32f, () =>
            {
                fullWarfare?.ToggleDelegationHat(PresidentHat);
                Refresh();
            }, fontSize: 18f);
            Button generalHatBtn = kit.CreateButton(hatRow, "GeneralBot", 14f + ((hatBtnW + hatGap) * 2f), 40f, hatBtnW, 32f, () =>
            {
                fullWarfare?.ToggleDelegationHat(GeneralHat);
                Refresh();
            }, fontSize: 18f);
            kit.SetButtonColors(mayorHatBtn, (delegation & MayorHat) != 0);
            kit.SetButtonColors(presidentHatBtn, (delegation & PresidentHat) != 0);
            kit.SetButtonColors(generalHatBtn, (delegation & GeneralHat) != 0);

            RectTransform spamHeader = SGModUIResources.AddRow(_listContent, 46f);
            kit.CreateLabel(spamHeader, "<b>Quick Unit Spam</b>", 8f, 4f, rowW - 16f, 38f, fontSize: 23f);
            RectTransform spamRow1 = SGModUIResources.AddRow(_listContent, 82f);
            kit.CreatePanel(spamRow1, 0f, 0f, rowW, 76f, main: false);
            RectTransform spamRow2 = SGModUIResources.AddRow(_listContent, 82f);
            kit.CreatePanel(spamRow2, 0f, 0f, rowW, 76f, main: false);
            float spamGap = 8f;
            float spamBtnW = (rowW - 28f - (spamGap * 2f)) / 3f;
            kit.CreateButton(spamRow1, "FPV Drones x4", 14f, 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("micro_fpv_kamikaze_drone");
                Refresh();
            }, fontSize: 18f);
            kit.CreateButton(spamRow1, "Rifle Squad x2", 14f + spamBtnW + spamGap, 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("rifle_squad");
                Refresh();
            }, fontSize: 18f);
            kit.CreateButton(spamRow1, "81mm Mortar", 14f + ((spamBtnW + spamGap) * 2f), 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("mortar_squad_81mm");
                Refresh();
            }, fontSize: 18f);
            kit.CreateButton(spamRow2, "155mm SPG", 14f, 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("spg_howitzer_155mm");
                Refresh();
            }, fontSize: 18f);
            kit.CreateButton(spamRow2, "HIMARS", 14f + spamBtnW + spamGap, 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("precision_mlrs_himars");
                Refresh();
            }, fontSize: 18f);
            kit.CreateButton(spamRow2, "MBT", 14f + ((spamBtnW + spamGap) * 2f), 12f, spamBtnW, 52f, () =>
            {
                fullWarfare?.EnqueueQuickSpam("main_battle_tank");
                Refresh();
            }, fontSize: 18f);
        }

        private static DelegationMask ResolveDelegationMask(CivisMetropolisMod mod)
        {
            DelegationMask fallback = (DelegationMask)0;
            if (mod == null || mod.Controller == null || mod.Controller.SandboxSettings == null)
            {
                return fallback;
            }

            GodSandboxSettings sandbox = mod.Controller.SandboxSettings;
            System.Reflection.PropertyInfo prop = typeof(GodSandboxSettings).GetProperty("DefaultDelegationMask");
            if (prop == null)
            {
                prop = typeof(GodSandboxSettings).GetProperty("Delegation");
            }

            if (prop == null)
            {
                return fallback;
            }

            object value = prop.GetValue(sandbox, null);
            return value is DelegationMask ? (DelegationMask)value : fallback;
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
