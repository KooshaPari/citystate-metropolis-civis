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
    /// Native 9-sliced SGModUIResources "Civis God & Diplomacy" panel.
    /// Provides active polity selection, WorldBox interactive map-click modes,
    /// instant divine interventions (Whisper of War, Force Peace, Trigger Rebellion),
    /// sandbox toggles/slider, and embedded bilateral diplomacy controls.
    /// </summary>
    public sealed class WorldBoxGodToolbarUI : IDisposable
    {
        private const float WindowWidth = 1480f;
        private const float WindowHeight = 1280f;

        private readonly CivisMetropolisMod _mod;
        private readonly List<uint> _polityOptionIds = new List<uint>();

        private RectTransform _window;
        private TextMeshProUGUI _statusLabel;
        private TextMeshProUGUI _aggressionLabel;
        private TMP_Dropdown _polityDropdown;
        private Toggle _overlayToggle;
        private Toggle _aiToggle;
        private Toggle _supplyToggle;
        private Slider _aggressionSlider;
        private DiplomacyWindowUI _diplomacyList;
        private bool _suppressCallbacks;
        private bool _disposed;

        public bool IsOpen => _window != null && _window.gameObject.activeSelf;

        public WorldBoxGodToolbarUI(CivisMetropolisMod mod)
        {
            _mod = mod;
        }

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
            }
            else
            {
                Open();
            }
        }

        public void Open()
        {
            if (_disposed)
            {
                return;
            }

            if (_window == null)
            {
                BuildWindow();
            }

            if (_window != null)
            {
                _window.gameObject.SetActive(true);
                Refresh();
            }
        }

        public void Close()
        {
            if (_window != null && _window.gameObject != null)
            {
                try
                {
                    SGModUIResources.CloseWindow(_window.gameObject, () => { _window = null; });
                }
                catch
                {
                    UnityEngine.Object.Destroy(_window.gameObject);
                    _window = null;
                }
            }
        }

        public void Refresh()
        {
            if (_disposed || _window == null || !_window.gameObject.activeInHierarchy)
            {
                return;
            }

            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized)
            {
                if (_statusLabel != null)
                {
                    _statusLabel.text = "No active city yet — load or start a city to activate Civis Living World.";
                }

                return;
            }

            _suppressCallbacks = true;
            try
            {
                if (_statusLabel != null)
                {
                    string modeText = SGModAPI.ActiveTool == _mod.GodTool && _mod.GodTool != null
                        ? _mod.GodTool.Mode.ToString()
                        : "Inactive";
                    _statusLabel.text = string.Format(
                        "Day {0}  |  Polities: {1}  |  Sites: {2}  |  Tool: {3}  |  Map: {4}",
                        ctrl.DayCount,
                        ctrl.World.Polities.Count,
                        ctrl.World.Sites.Count,
                        modeText,
                        ctrl.Bounds.FormatSummary());
                }

                RebuildPolityDropdown(ctrl);

                GodSandboxSettings s = ctrl.SandboxSettings;
                if (_overlayToggle != null) _overlayToggle.SetIsOnWithoutNotify(s.OverlayVisible);
                if (_aiToggle != null) _aiToggle.SetIsOnWithoutNotify(s.AiAutonomyEnabled);
                if (_supplyToggle != null) _supplyToggle.SetIsOnWithoutNotify(s.GodInfiniteSupply);
                if (_aggressionSlider != null) _aggressionSlider.SetValueWithoutNotify(s.AggressionLevel);
                if (_aggressionLabel != null) _aggressionLabel.text = "Aggression Level: " + s.AggressionLevel + " / 100";
            }
            finally
            {
                _suppressCallbacks = false;
            }

            _diplomacyList?.Rebuild(ctrl);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
            _statusLabel = null;
            _aggressionLabel = null;
            _polityDropdown = null;
            _overlayToggle = null;
            _aiToggle = null;
            _supplyToggle = null;
            _aggressionSlider = null;
            _diplomacyList = null;
        }

        private void BuildWindow()
        {
            SGModUIResources kit = SGModUIResources._;
            if (kit == null)
            {
                _mod.LogWarning("[CivisMetropolis] SGModUIResources._ is unavailable; cannot open God panel.");
                return;
            }

            _window = kit.CreateWindow(
                "Civis God & Diplomacy (M1 Living World)",
                WindowWidth,
                WindowHeight,
                out RectTransform content,
                onClose: () => { _window = null; });

            float innerWidth = WindowWidth - 64f;
            float y = 8f;

            // Status strip
            _statusLabel = kit.CreateLabel(content, "Initializing Living World...", 0f, y, innerWidth, 48f, fontSize: 24f);
            y += 56f;

            // Active Polity Selector
            kit.CreateLabel(content, "Active Polity (Paint / FOB / Intervention Target):", 0f, y, 640f, 56f, fontSize: 26f);
            _polityDropdown = kit.CreateDropdown(content, new[] { "Neutral (0 — Unclaim)" }, 0, 650f, y, innerWidth - 650f, OnPolitySelected);
            y += 72f;

            // Map-Click Modes row
            kit.CreateLabel(content, "Map-Click Tool Modes (Right-Click / Esc closes tool):", 0f, y, innerWidth, 40f, fontSize: 26f);
            y += 44f;

            float modeGap = 12f;
            float modeW = (innerWidth - (modeGap * 4f)) / 5f;
            float x = 0f;
            AddModeButton(kit, content, "Inspect", CivisMapToolMode.Inspect, x, y, modeW); x += modeW + modeGap;
            AddModeButton(kit, content, "Paint Tile", CivisMapToolMode.PaintTile, x, y, modeW); x += modeW + modeGap;
            AddModeButton(kit, content, "Spawn Polity HQ", CivisMapToolMode.SpawnPolityHQ, x, y, modeW); x += modeW + modeGap;
            AddModeButton(kit, content, "Spawn FOB", CivisMapToolMode.SpawnFOB, x, y, modeW); x += modeW + modeGap;
            AddModeButton(kit, content, "Spawn Raider Camp", CivisMapToolMode.SpawnRaiderCamp, x, y, modeW);
            y += 72f;

            // Instant WorldBox Interventions row
            kit.CreateLabel(content, "Instant WorldBox God Interventions (Player vs Active Polity):", 0f, y, innerWidth, 40f, fontSize: 26f);
            y += 44f;

            float actGap = 14f;
            float actW = (innerWidth - (actGap * 2f)) / 3f;
            x = 0f;
            kit.CreateButton(content, "Whisper of War", x, y, actW, 56f, OnWhisperOfWarClicked, fontSize: 26f); x += actW + actGap;
            kit.CreateButton(content, "Force Peace", x, y, actW, 56f, OnForcePeaceClicked, fontSize: 26f); x += actW + actGap;
            kit.CreateButton(content, "Trigger Rebellion", x, y, actW, 56f, OnTriggerRebellionClicked, fontSize: 26f);
            y += 72f;

            // Sandbox toggles row
            float togW = (innerWidth - 24f) / 3f;
            _overlayToggle = kit.CreateToggle(content, "Territory Overlay (F9)", true, 0f, y, togW, OnOverlayToggled);
            _aiToggle = kit.CreateToggle(content, "AI Autonomy", true, togW + 12f, y, togW, OnAiAutonomyToggled);
            _supplyToggle = kit.CreateToggle(content, "God Infinite Supply", false, (togW + 12f) * 2f, y, togW, OnInfiniteSupplyToggled);
            y += 68f;

            // Aggression Slider row
            _aggressionLabel = kit.CreateLabel(content, "Aggression Level: 25 / 100", 0f, y, 420f, 56f, fontSize: 26f);
            _aggressionSlider = kit.CreateSlider(content, 0f, 100f, 25f, 430f, y, innerWidth - 430f, OnAggressionChanged, wholeNumbers: true);
            y += 72f;

            // Bilateral Diplomacy Scroll List
            kit.CreateLabel(content, "Bilateral Diplomacy & Treaties (Player Metropolis):", 0f, y, innerWidth, 42f, fontSize: 28f);
            y += 48f;

            float listHeight = Math.Max(260f, WindowHeight - y - 130f);
            kit.CreateScrollList(content, 0f, y, innerWidth, listHeight, out RectTransform listContent, spacing: 8f);
            _diplomacyList = new DiplomacyWindowUI(listContent, innerWidth - 32f, msg => _mod.NotifyWorldMutated(msg));
        }

        private void AddModeButton(
            SGModUIResources kit,
            Transform parent,
            string label,
            CivisMapToolMode mode,
            float x,
            float y,
            float width)
        {
            Button btn = kit.CreateButton(parent, label, x, y, width, 56f, () =>
            {
                if (_mod.GodTool == null)
                {
                    return;
                }

                _mod.GodTool.Mode = mode;
                SGModAPI.OpenTool(_mod.GodTool);
                SGModAPI.Notify("Civis Tool: " + label + " (Left-click map, Right-click to stop)", 3.5f);
                Refresh();
            }, fontSize: 24f);
            SGModUIResources.SetTooltip(btn, "Activate map-click mode: " + label);
        }

        private void RebuildPolityDropdown(LivingWorldController ctrl)
        {
            if (_polityDropdown == null)
            {
                return;
            }

            uint currentSelected = _mod.GodTool != null ? _mod.GodTool.SelectedPolityId : LivingWorldController.PlayerPolityId;
            _polityOptionIds.Clear();
            var labels = new List<string>();

            _polityOptionIds.Add(LivingWorldController.NeutralOwnerId);
            labels.Add("0: Neutral / Unclaim Tile");

            int selectedIndex = 0;
            foreach (PolityState p in ctrl.World.Polities.Values)
            {
                _polityOptionIds.Add(p.PolityId);
                labels.Add(p.PolityId + ": " + p.Name + " (" + p.Type + ")");
                if (p.PolityId == currentSelected)
                {
                    selectedIndex = _polityOptionIds.Count - 1;
                }
            }

            _polityDropdown.ClearOptions();
            _polityDropdown.AddOptions(labels);
            _polityDropdown.SetValueWithoutNotify(selectedIndex);
        }

        private uint ResolveInterventionTarget(LivingWorldController ctrl)
        {
            uint selected = _mod.GodTool != null ? _mod.GodTool.SelectedPolityId : 0u;
            if (selected != LivingWorldController.NeutralOwnerId
                && selected != LivingWorldController.PlayerPolityId
                && ctrl.World.Polities.ContainsKey(selected))
            {
                return selected;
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

        private void OnPolitySelected(int index)
        {
            if (_suppressCallbacks || _mod.GodTool == null)
            {
                return;
            }

            if (index >= 0 && index < _polityOptionIds.Count)
            {
                _mod.GodTool.SelectedPolityId = _polityOptionIds[index];
            }
        }

        private void OnWhisperOfWarClicked()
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
            _mod.NotifyWorldMutated("Rebellion triggered! '" + rebel.Name + "' rose against " + targetPolity.Name);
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

            // Fallback: pick an adjacent in-bounds tile next to HQ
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

        private void OnOverlayToggled(bool enabled)
        {
            if (_suppressCallbacks || _mod.Controller == null) return;
            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.OverlayVisible = enabled;
            _mod.Controller.ApplySandboxSettings(updated);
            _mod.OverlayRenderer?.SyncVisibility(enabled);
            _mod.OverlayRenderer?.MarkDirty();
        }

        private void OnAiAutonomyToggled(bool enabled)
        {
            if (_suppressCallbacks || _mod.Controller == null) return;
            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.AiAutonomyEnabled = enabled;
            _mod.Controller.ApplySandboxSettings(updated);
            SGModAPI.Notify("AI Autonomy: " + (enabled ? "ON" : "OFF"), 2.5f);
        }

        private void OnInfiniteSupplyToggled(bool enabled)
        {
            if (_suppressCallbacks || _mod.Controller == null) return;
            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.GodInfiniteSupply = enabled;
            _mod.Controller.ApplySandboxSettings(updated);
            SGModAPI.Notify("God Infinite Supply: " + (enabled ? "ON" : "OFF"), 2.5f);
        }

        private void OnAggressionChanged(float value)
        {
            if (_suppressCallbacks || _mod.Controller == null) return;
            int level = Mathf.Clamp(Mathf.RoundToInt(value), 0, 100);
            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.AggressionLevel = level;
            _mod.Controller.ApplySandboxSettings(updated);
            if (_aggressionLabel != null)
            {
                _aggressionLabel.text = "Aggression Level: " + level + " / 100";
            }
        }
    }
}
