using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
using Civis.Metropolis.Mod.HarmonyShims;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// In-memory extension metadata attached to live LotData via ConditionalWeakTable
    /// (zero modification to vanilla LotData MemoryPack schema).
    /// </summary>
    public sealed class CivisParcelMeta
    {
        public uint PolityId;
        public uint SiteId;
        public string StructureId;
        public ServiceType ServiceSlot;
        public string DisplayName;
    }

    [Serializable]
    internal sealed class CivisParcelSidecarEntry
    {
        public int lotIndex;
        public float centerX;
        public float centerZ;
        public uint polityId;
        public uint siteId;
        public string structureId;
        public int serviceSlot;
        public string displayName;
    }

    [Serializable]
    internal sealed class CivisParcelSidecarFile
    {
        public List<CivisParcelSidecarEntry> entries = new List<CivisParcelSidecarEntry>();
    }

    /// <summary>
    /// Native Citystate Metropolis bottom toolbar integration (PR #15):
    /// - NEVER uses SGModAPI.AddToolButton; Civis buttons live only in ToolManager._.
    /// - Extends ToolManager._.zoningParent directly with 10 Civis military/logistics zone buttons.
    /// - Extends ToolManager._.bottom_R directly with CivisForces / CivisGod top-category buttons,
    ///   grown leftward or appended to the native layout group so they never clip or overlap.
    /// - Registers both top buttons in ToolManager._.toolsSpriteGroup.buttons.
    /// - Creates native civisParent sub-bar inside ToolManager._.bottomRight.
    /// - Attaches a contextual Civis Facility Card beneath Census when inspecting a Civis parcel.
    /// - Surfaces a compact toggleable HUD chip ([F10] Civis) when native surfaces are hidden.
    /// </summary>
    public sealed class NativeCivisBottomToolbar : IDisposable
    {
        public readonly struct MilitaryParcelDef
        {
            public readonly ServiceType Slot;
            public readonly string StructureId;
            public readonly string ShortLabel;
            public readonly string DisplayName;

            public MilitaryParcelDef(ServiceType slot, string structureId, string shortLabel, string displayName)
            {
                Slot = slot;
                StructureId = structureId;
                ShortLabel = shortLabel;
                DisplayName = displayName;
            }
        }

        public static readonly MilitaryParcelDef[] MilitaryParcels =
        {
            new MilitaryParcelDef(ServiceType.None40, "CommandHq", "HQ", "Command HQ"),
            new MilitaryParcelDef(ServiceType.None41, "SupplyDepot", "Depot", "Supply Depot"),
            new MilitaryParcelDef(ServiceType.None42, "Barracks", "Barracks", "Barracks"),
            new MilitaryParcelDef(ServiceType.None43, "MotorPool", "Motor", "Motor Pool"),
            new MilitaryParcelDef(ServiceType.None44, "RadarStation", "Radar", "Radar Station"),
            new MilitaryParcelDef(ServiceType.None45, "SamBattery", "SAM", "SAM Battery"),
            new MilitaryParcelDef(ServiceType.None46, "ArtilleryFirebase", "Arty", "Artillery Firebase"),
            new MilitaryParcelDef(ServiceType.None47, "Airfield", "Airfield", "Airfield"),
            new MilitaryParcelDef(ServiceType.None48, "NavalPier", "Pier", "Naval Pier"),
            new MilitaryParcelDef(ServiceType.None49, "FrontierFob", "FOB", "Frontier FOB")
        };

        private const string SidecarFileName = "civis-parcels.json";
        private const float BottomBarButtonStepPx = 104f;
        private const float CivisZoneButtonWidthPx = 58f;
        // Native SGModUIResources.RowHeight / TextSize (3840x2160 canvas units).
        private const float NativeRowHeightPx = 64f;
        private const float SubBarRowHeightPx = 48f;
        private const float SubBarButtonHeightPx = 44f;
        private const float ZoningStripButtonHeightPx = 48f;
        private const float NativeFontSizePx = 30f;
        private const float CloneFontSizePx = 20f;
        private const float TopButtonRowHeightPx = 64f;
        // Dark slate/navy plate for Civis buttons so off-white labels always read crisply
        // even when a vanilla/mod template button carries a light/white background sprite.
        private static readonly Color CivisPlateColor = new Color(0.14f, 0.19f, 0.27f, 0.94f);
        private static readonly Color CivisTextColor = new Color(0.96f, 0.95f, 0.90f, 1f);
        private static readonly Color CivisMutedPlateColor = new Color(0.11f, 0.15f, 0.22f, 0.92f);

        private readonly CivisMetropolisMod _mod;
        private readonly ConditionalWeakTable<LotData, CivisParcelMeta> _parcelMetaTable = new ConditionalWeakTable<LotData, CivisParcelMeta>();
        private readonly Dictionary<int, CivisParcelMeta> _metaByLotIndex = new Dictionary<int, CivisParcelMeta>();
        private readonly HashSet<ServiceType> _reservedSlots = new HashSet<ServiceType>();

        private readonly List<GameObject> _nativeTopButtons = new List<GameObject>();
        private GameObject _zoningCivisStripGo;
        private GameObject _hudChipGo;
        private GameObject _civisSubBarGo;
        private GameObject _tabParcelsGo;
        private GameObject _tabForcesGo;
        private GameObject _tabGodGo;
        private GameObject _parcelsPageGo;
        private GameObject _forcesPageGo;
        private GameObject _godPageGo;
        private Button _selectedTabButton;
        private GameObject _templateButtonGo;
        private GameObject _censusCardGo;
        private TextMeshProUGUI _censusCardTitle;
        private TextMeshProUGUI _censusCardBody;
        private LotUnit _lastInspectedLot;
        private ServiceType _activeParcelSlot = ServiceType.None;
        private bool _lotEventsSubscribed;
        private bool _disposed;

        public bool IsInstalled { get; private set; }
        public int ReservedSlotCount => _reservedSlots.Count;

        public NativeCivisBottomToolbar(CivisMetropolisMod mod)
        {
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));
        }

        public bool TryInstall(Sprite iconSprite)
        {
            if (_disposed || IsInstalled)
            {
                return IsInstalled;
            }

            RegisterReservedServiceSlots();
            SubscribeLotEvents();

            try
            {
                if (ToolManager._ == null || ToolManager._.bottom_R == null || ToolManager._.bottomRight == null)
                {
                    return false;
                }

                // Zero duplicate toolbars: the native bottom toolbar fully owns the Civis surface.
                if (_mod.DockedToolbar != null)
                {
                    _mod.DockedToolbar.Dispose();
                    _mod.SetToolbarSurface(null);
                    _mod.Log("[CivisMetropolis] DockedCivisToolbarUI retired; native bottom toolbar owns the Civis surface.");
                }

                InstallBottomBarButtons(iconSprite);
                InstallZoningParentButtons();
                InstallBottomRightSubBar();
                IsInstalled = _nativeTopButtons.Count >= 2 && _civisSubBarGo != null;

                if (IsInstalled)
                {
                    _mod.Log("[CivisMetropolis] NativeCivisBottomToolbar installed in ToolManager._.bottom_R + "
                        + "ToolManager._.zoningParent (" + _nativeTopButtons.Count + " top buttons, "
                        + _reservedSlots.Count + " ServiceType slots reserved).");
                }

                return IsInstalled;
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar install deferred: " + ex.Message);
                return false;
            }
        }

        public void SetCivisSubBarActive(bool active)
        {
            if (_civisSubBarGo != null)
            {
                _civisSubBarGo.SetActive(active);
                if (active)
                {
                    // The panel is animated by Utils.SlidePanelY; force the layout to settle
                    // synchronously on the main thread so clicks land on the rebuilt buttons.
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_civisSubBarGo.GetComponent<RectTransform>());
                }
            }
        }

        public void SetCivisZonesStripActive(bool active)
        {
            if (_zoningCivisStripGo != null)
            {
                _zoningCivisStripGo.SetActive(active);
                if (active)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_zoningCivisStripGo.GetComponent<RectTransform>());
                }
            }
        }

        public void SelectCivisTab(int index)
        {
            if (IsInstalled) SelectTab(index);
        }

        public void OnNativeToolsClosed()
        {
            _activeParcelSlot = ServiceType.None;
            NativeToolbarAndParcelShim.ClearActiveMilitaryParcelSlot();
        }

        public void ToggleCivisNativeBar()
        {
            if (IsInstalled && ToolManager._ != null)
            {
                ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisGodToolButtonId);
            }
            else
            {
                _mod.ToggleCivisTool();
            }
        }

        /// <summary>
        /// Polled lightly from CivisHotkeyController.Update() to show/hide the contextual
        /// Civis Facility Card beneath Census when the player clicks a military parcel.
        /// </summary>
        public void TickCensusCard()
        {
            if (_disposed || Census._ == null)
            {
                return;
            }

            LotUnit current = null;
            try
            {
                current = Census._.GetCurrentCensusLot();
            }
            catch
            {
                return;
            }

            if (ReferenceEquals(current, _lastInspectedLot))
            {
                return;
            }

            _lastInspectedLot = current;
            if (current == null || current.data == null)
            {
                if (_censusCardGo != null)
                {
                    _censusCardGo.SetActive(false);
                }
                return;
            }

            CivisParcelMeta meta = GetParcelMeta(current.data);
            if (meta == null && NativeToolbarAndParcelShim.IsCivisServiceSlot((ServiceType)current.data.service))
            {
                MilitaryParcelDef def = FindParcelDef((ServiceType)current.data.service);
                meta = new CivisParcelMeta
                {
                    PolityId = LivingWorldController.PlayerPolityId,
                    SiteId = 0u,
                    StructureId = def.StructureId,
                    ServiceSlot = def.Slot,
                    DisplayName = def.DisplayName
                };
                AttachParcelMeta(current.data, meta);
            }

            if (meta == null)
            {
                if (_censusCardGo != null)
                {
                    _censusCardGo.SetActive(false);
                }
                return;
            }

            ShowCensusFacilityCard(meta);
        }

        public void SaveSidecar(string saveFolder)
        {
            if (string.IsNullOrWhiteSpace(saveFolder))
            {
                return;
            }

            try
            {
                string path = Path.Combine(saveFolder, SidecarFileName);
                if (_metaByLotIndex.Count == 0)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                    return;
                }

                var file = new CivisParcelSidecarFile();
                foreach (KeyValuePair<int, CivisParcelMeta> kv in _metaByLotIndex)
                {
                    float cx = 0f;
                    float cz = 0f;
                    if (LotManager._ != null && LotManager.lots != null && kv.Key >= 0 && kv.Key < LotManager.lots.Length)
                    {
                        LotUnit lu = LotManager.lots[kv.Key];
                        if (lu != null && lu.data != null)
                        {
                            cx = lu.data.center.x;
                            cz = lu.data.center.z;
                        }
                    }

                    file.entries.Add(new CivisParcelSidecarEntry
                    {
                        lotIndex = kv.Key,
                        centerX = cx,
                        centerZ = cz,
                        polityId = kv.Value.PolityId,
                        siteId = kv.Value.SiteId,
                        structureId = kv.Value.StructureId ?? string.Empty,
                        serviceSlot = (int)kv.Value.ServiceSlot,
                        displayName = kv.Value.DisplayName ?? string.Empty
                    });
                }

                File.WriteAllText(path, JsonUtility.ToJson(file, true));
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] Failed to save civis-parcels.json: " + ex.Message);
            }
        }

        public void LoadSidecar(string saveFolder)
        {
            if (string.IsNullOrWhiteSpace(saveFolder))
            {
                return;
            }

            try
            {
                string path = Path.Combine(saveFolder, SidecarFileName);
                if (!File.Exists(path))
                {
                    return;
                }

                string json = File.ReadAllText(path);
                CivisParcelSidecarFile file = JsonUtility.FromJson<CivisParcelSidecarFile>(json);
                if (file == null || file.entries == null || LotManager.lots == null)
                {
                    return;
                }

                for (int i = 0; i < file.entries.Count; i++)
                {
                    CivisParcelSidecarEntry e = file.entries[i];
                    if (e == null || e.lotIndex < 0 || e.lotIndex >= LotManager.lots.Length)
                    {
                        continue;
                    }

                    LotUnit lu = LotManager.lots[e.lotIndex];
                    if (lu == null || lu.data == null)
                    {
                        continue;
                    }

                    float dx = lu.data.center.x - e.centerX;
                    float dz = lu.data.center.z - e.centerZ;
                    if (dx * dx + dz * dz > 0.25f)
                    {
                        continue;
                    }

                    AttachParcelMeta(lu.data, new CivisParcelMeta
                    {
                        PolityId = e.polityId,
                        SiteId = e.siteId,
                        StructureId = e.structureId,
                        ServiceSlot = (ServiceType)e.serviceSlot,
                        DisplayName = e.displayName
                    });
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] Failed to load civis-parcels.json: " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            IsInstalled = false;
            UnsubscribeLotEvents();

            for (int i = 0; i < _nativeTopButtons.Count; i++)
            {
                if (_nativeTopButtons[i] != null)
                {
                    try { UnityEngine.Object.Destroy(_nativeTopButtons[i]); } catch { }
                }
            }
            _nativeTopButtons.Clear();

            if (_zoningCivisStripGo != null)
            {
                try { UnityEngine.Object.Destroy(_zoningCivisStripGo); } catch { }
                _zoningCivisStripGo = null;
            }

            if (_civisSubBarGo != null)
            {
                try { UnityEngine.Object.Destroy(_civisSubBarGo); } catch { }
                _civisSubBarGo = null;
            }

            if (_hudChipGo != null)
            {
                try { UnityEngine.Object.Destroy(_hudChipGo); } catch { }
                _hudChipGo = null;
            }

            if (_censusCardGo != null)
            {
                try { UnityEngine.Object.Destroy(_censusCardGo); } catch { }
                _censusCardGo = null;
            }

            _metaByLotIndex.Clear();
            _reservedSlots.Clear();
            _lastInspectedLot = null;
        }

        private void RegisterReservedServiceSlots()
        {
            _reservedSlots.Clear();
            try
            {
                ServiceTypeData[] table = EstateUtils.serviceTypeData;
                if (table == null)
                {
                    return;
                }

                for (int i = 0; i < MilitaryParcels.Length; i++)
                {
                    MilitaryParcelDef def = MilitaryParcels[i];
                    int idx = (int)def.Slot;
                    if (idx < 0 || idx >= table.Length)
                    {
                        continue;
                    }

                    // Collision check: only claim slot if unassigned (LEI with empty locKey or already ours)
                    ServiceTypeData existing = table[idx];
                    if (existing.estateType == EstateType.LEI && string.IsNullOrEmpty(existing.locKey))
                    {
                        _reservedSlots.Add(def.Slot);
                    }
                }
            }
            catch
            {
                // Fail-soft if EstateUtils not ready
            }
        }

        private void InstallBottomBarButtons(Sprite iconSprite)
        {
            RectTransform bottomR = ToolManager._.bottom_R != null ? ToolManager._.bottom_R.GetComponent<RectTransform>() : null;
            if (bottomR == null)
            {
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar: bottom_R missing; cannot install Civis top buttons.");
                return;
            }

            Button templateBtn = null;
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float refY = -12f;
            HorizontalLayoutGroup layoutGroup = bottomR.GetComponent<HorizontalLayoutGroup>();
            bool rightAnchored = false;

            for (int i = 0; i < bottomR.childCount; i++)
            {
                Transform child = bottomR.GetChild(i);
                if (child == null || !child.gameObject.activeSelf)
                {
                    continue;
                }

                Button btn = child.GetComponent<Button>();
                RectTransform rt = child as RectTransform;
                if (btn == null || rt == null)
                {
                    continue;
                }

                if (_templateButtonGo == null && child.GetComponentInChildren<TextMeshProUGUI>(true) != null)
                {
                    _templateButtonGo = child.gameObject;
                }

                if (rt.anchoredPosition.x > maxX)
                {
                    maxX = rt.anchoredPosition.x;
                    refY = rt.anchoredPosition.y;
                }
                if (rt.anchoredPosition.x < minX)
                {
                    minX = rt.anchoredPosition.x;
                }
                if (rt.anchorMin.x > 0.5f || rt.anchorMax.x > 0.5f)
                {
                    rightAnchored = true;
                }

                if (templateBtn == null)
                {
                    templateBtn = btn;
                }
            }

            if (templateBtn == null)
            {
                // No cloneable native button: fall back to the F10 HUD chip only.
                InstallHudChipFallback(iconSprite);
                return;
            }

            bool useLayout = layoutGroup != null;
            bool iconVisible = HasVisiblePixels(iconSprite);

            InstallOneTopButton(templateBtn, bottomR, useLayout, rightAnchored, minX, maxX, refY,
                iconSprite, iconVisible, NativeToolbarAndParcelShim.CivisForcesToolButtonId,
                "Forces", "Civis Forces & Arsenal", 0, SelectForcesTopCategory);
            InstallOneTopButton(templateBtn, bottomR, useLayout, rightAnchored, minX, maxX, refY,
                iconSprite, iconVisible, NativeToolbarAndParcelShim.CivisGodToolButtonId,
                "Civis", "Civis Diplomacy, Map & God Tools", 1, SelectGodTopCategory);

            _mod.Log("[CivisMetropolis] Native dock top buttons placed " +
                (useLayout ? "in bottom_R layout group" : rightAnchored ? "leftward of bottom_R dock" : "at bottom_R edge") +
                " (Forces, Civis; iconVisible=" + iconVisible + ").");
        }

        private void InstallOneTopButton(
            Button templateBtn, RectTransform bottomR, bool useLayout, bool rightAnchored,
            float minX, float maxX, float refY, Sprite iconSprite, bool iconVisible,
            string toolId, string label, string tooltip, int slot, Action onClick)
        {
            // Native UI clones must keep the destination canvas's local transform. The two-arg
            // Instantiate overload leaves worldPositionStays=true, which puts the clone at the
            // template's world z/scale instead of bottom_R's canvas geometry (SGModUIResources
            // creates every control with worldPositionStays:false).
            GameObject go = UnityEngine.Object.Instantiate(templateBtn.gameObject, bottomR, false);
            go.name = toolId;
            go.SetActive(true);
            _nativeTopButtons.Add(go);

            RectTransform rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                // Preserve the cloned native button's exact pivot, anchors and size 1:1.
                rt.localScale = Vector3.one;
            }
            if (useLayout)
            {
                go.transform.SetAsLastSibling();
                // Preserve the cloned native RectTransform size/anchors/pivot 1:1.
                LayoutElement templateLayout = templateBtn.GetComponent<LayoutElement>();
                LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
                if (templateLayout != null)
                {
                    le.preferredWidth = templateLayout.preferredWidth;
                    le.preferredHeight = templateLayout.preferredHeight;
                    le.minWidth = templateLayout.minWidth;
                    le.minHeight = templateLayout.minHeight;
                }
            }
            else if (rt != null)
            {
                // No layout group: place both new buttons growing LEFTWARD from the leftmost
                // native button so they never overlap native buttons or clip off the right edge.
                float stride = minX != float.MaxValue && maxX > minX && maxX != float.MaxValue
                    ? Mathf.Max(BottomBarButtonStepPx, (maxX - minX) / 4f)
                    : BottomBarButtonStepPx;
                float x = rightAnchored || minX == float.MaxValue
                    ? minX - (slot + 1) * stride
                    : maxX + (slot + 1) * stride;
                rt.anchoredPosition = new Vector2(x, refY);

                // Widen bottom_R if needed so the leftward buttons are inside its bounds.
                if (rt.anchoredPosition.x + rt.sizeDelta.x < bottomR.rect.xMin)
                {
                    float expand = bottomR.rect.xMin - (rt.anchoredPosition.x + rt.sizeDelta.x) + 8f;
                    bottomR.sizeDelta = new Vector2(bottomR.sizeDelta.x + expand, bottomR.sizeDelta.y);
                    bottomR.anchoredPosition = new Vector2(bottomR.anchoredPosition.x - expand * 0.5f, bottomR.anchoredPosition.y);
                }
            }

            Button btn = go.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(() => onClick?.Invoke());
            }

            // Clear cloned child Image decorations (TouristOffice pattern) so no bright
            // leftover native badge paints a white rect behind our label.
            ClearClonedChildImages(go);
            Image topImg = btn != null ? btn.GetComponent<Image>() : go.GetComponent<Image>();
            if (topImg != null)
            {
                // Keep the native 9-slice panel sprite for a cohesive edge, tinted dark slate.
                topImg.color = CivisPlateColor;
                topImg.raycastTarget = true;
            }
            if (btn != null)
            {
                btn.transition = Selectable.Transition.ColorTint;
                ColorBlock colors = btn.colors;
                colors.normalColor = CivisPlateColor;
                colors.highlightedColor = new Color(0.22f, 0.29f, 0.40f, 0.98f);
                colors.pressedColor = new Color(0.10f, 0.14f, 0.20f, 1f);
                colors.selectedColor = new Color(0.24f, 0.34f, 0.48f, 1f);
                colors.disabledColor = new Color(0.12f, 0.14f, 0.18f, 0.6f);
                btn.colors = colors;
            }

            ApplyButtonLabel(go, label);
            ApplyButtonTooltip(go, tooltip);
            RegisterInToolsSpriteGroup(btn, btn != null ? btn.GetComponent<Image>() : null, toolId);
            if (useLayout)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(bottomR);
            }
        }

        private static void ClearClonedChildImages(GameObject buttonGo)
        {
            if (buttonGo == null)
            {
                return;
            }

            Image[] childImages = buttonGo.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < childImages.Length; i++)
            {
                Image childImg = childImages[i];
                if (childImg == null || childImg.gameObject == buttonGo)
                {
                    continue;
                }

                childImg.sprite = null;
                childImg.color = Color.clear;
                childImg.raycastTarget = false;
                childImg.gameObject.SetActive(false);
            }
        }

        private static void ApplyButtonTooltip(GameObject buttonGo, string tooltip)
        {
            if (buttonGo == null || string.IsNullOrEmpty(tooltip)) return;
            try
            {
                ToolTipTrigger trigger = buttonGo.GetComponent<ToolTipTrigger>();
                if (trigger == null)
                {
                    trigger = buttonGo.AddComponent<ToolTipTrigger>();
                }
                trigger.tooltipID = -2;
                trigger.detail = () => tooltip;
                return;
            }
            catch
            {
                // Fail-soft: fall back to reflective tooltip assignment below.
            }

            try
            {
                Component[] components = buttonGo.GetComponents<Component>();
                for (int i = 0; i < components.Length; i++)
                {
                    Component c = components[i];
                    if (c == null || c.GetType() == null || c.GetType().Name == null) continue;
                    string typeName = c.GetType().Name;
                    if (typeName.IndexOf("Tooltip", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    System.Reflection.FieldInfo[] fields = c.GetType().GetFields(
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    for (int f = 0; f < fields.Length; f++)
                    {
                        if (fields[f].FieldType == typeof(string)
                            && fields[f].Name.IndexOf("oltip", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            fields[f].SetValue(c, tooltip);
                            return;
                        }
                    }
                }
            }
            catch
            {
                // Fail-soft: a tooltip skin difference must never block button installation.
            }
        }

        private void SelectForcesTopCategory()
        {
            if (ToolManager._ == null) return;
            ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisForcesToolButtonId);
        }

        private void SelectGodTopCategory()
        {
            if (ToolManager._ == null) return;
            ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisGodToolButtonId);
        }

        /// <summary>
        /// PR #15: extend the native Zoning / Parcels sub-group directly. Clicking the native
        /// Zoning/Lot top button reveals native zones PLUS these 10 Civis military zone buttons.
        /// </summary>
        private void InstallZoningParentButtons()
        {
            Transform zoningParent = ToolManager._.zoningParent != null
                ? ToolManager._.zoningParent.transform
                : null;
            if (zoningParent == null)
            {
                _mod.LogWarning("[CivisMetropolis] ToolManager._.zoningParent missing; Civis zone strip skipped.");
                return;
            }

            _zoningCivisStripGo = AddLayoutRow(zoningParent, "CivisZones", NativeRowHeightPx);
            HorizontalLayoutGroup layout = _zoningCivisStripGo.GetComponent<HorizontalLayoutGroup>();
            layout.childAlignment = TextAnchor.MiddleLeft;
            Image stripBg = _zoningCivisStripGo.AddComponent<Image>();
            stripBg.color = CivisMutedPlateColor;
            stripBg.raycastTarget = false;
            for (int i = 0; i < MilitaryParcels.Length; i++)
            {
                MilitaryParcelDef def = MilitaryParcels[i];
                AddClonedButton(_zoningCivisStripGo.transform,
                    "CivisZone_" + def.ShortLabel, def.ShortLabel,
                    CivisZoneButtonWidthPx, () => SelectMilitaryParcelTool(def), ZoningStripButtonHeightPx);
            }
            _zoningCivisStripGo.SetActive(false);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_zoningCivisStripGo.GetComponent<RectTransform>());
            _mod.Log("[CivisMetropolis] Civis zone strip installed directly inside native zoningParent ("
                + MilitaryParcels.Length + " buttons; revealed with native Zoning/Lot tool).");
        }

        /// <summary>
        /// A texture is only a usable icon if it has pixels and is not fully transparent.
        /// SGModAPI.LoadSprite can return a 1x1 clear sprite when an asset is missing.
        /// </summary>
        private static bool HasVisiblePixels(Sprite sprite)
        {
            if (sprite == null)
            {
                return false;
            }

            try
            {
                Texture2D tex = sprite.texture;
                if (tex == null || tex.width < 2 || tex.height < 2)
                {
                    return false;
                }

                Color[] pixels = tex.GetPixels();
                for (int i = 0; i < pixels.Length; i++)
                {
                    if (pixels[i].a > 0.05f)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        private void OpenCivisSubBar()
        {
            if (ToolManager._ == null)
            {
                _mod.ToggleCivisTool();
                return;
            }

            ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisGodToolButtonId);
            if (IsInstalled)
            {
                SetCivisSubBarActive(true);
            }
            ToolManager._.OpenBottomRight(true);
        }

        private void ApplyButtonLabel(GameObject buttonGo, string label)
        {
            if (buttonGo == null)
            {
                return;
            }

            TextMeshProUGUI tmp = buttonGo.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp == null)
            {
                GameObject txtGo = new GameObject("Label", typeof(RectTransform));
                txtGo.transform.SetParent(buttonGo.transform, false);
                RectTransform trt = txtGo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;
                tmp = txtGo.AddComponent<TextMeshProUGUI>();
            }
            else
            {
                tmp.gameObject.SetActive(true);
                Image existingPlate = tmp.GetComponent<Image>();
                if (existingPlate != null)
                {
                    existingPlate.color = CivisPlateColor;
                    existingPlate.raycastTarget = false;
                    GameObject separatedLabel = new GameObject("Label", typeof(RectTransform));
                    separatedLabel.transform.SetParent(tmp.transform.parent, false);
                    RectTransform separatedRect = separatedLabel.GetComponent<RectTransform>();
                    separatedRect.anchorMin = Vector2.zero;
                    separatedRect.anchorMax = Vector2.one;
                    separatedRect.offsetMin = Vector2.zero;
                    separatedRect.offsetMax = Vector2.zero;
                    tmp.transform.SetParent(separatedLabel.transform, false);
                }
            }
            tmp.font = ResolveCrispLabelFont(tmp.font);
            tmp.text = label;
            tmp.fontSize = NativeFontSizePx;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = CivisTextColor;
            tmp.enableAutoSizing = false;
            tmp.raycastTarget = false;
            tmp.enabled = true;
        }

        private static TMP_FontAsset ResolveCrispLabelFont(TMP_FontAsset fallback)
        {
            try
            {
                if (LotDesigner._ != null && LotDesigner._.maxFloorText != null
                    && LotDesigner._.maxFloorText.font != null)
                {
                    return LotDesigner._.maxFloorText.font;
                }
            }
            catch
            {
                // Fail-soft: keep the inherited native font.
            }
            return fallback;
        }

        /// <summary>
        /// Compact, non-intrusive status chip shown when bottom_R is hidden (e.g. ModDock
        /// collapsed or a modal UI). Toggled by F10 through ToggleCivisNativeBar.
        /// </summary>
        private void InstallHudChipFallback(Sprite iconSprite)
        {
            if (_hudChipGo != null)
            {
                return;
            }

            _hudChipGo = new GameObject("CivisHudChip", typeof(RectTransform), typeof(Image));
            _hudChipGo.transform.SetParent(ToolManager._.transform, false);
            RectTransform chipRt = _hudChipGo.GetComponent<RectTransform>();
            chipRt.anchorMin = new Vector2(0f, 1f);
            chipRt.anchorMax = new Vector2(0f, 1f);
            chipRt.pivot = new Vector2(0f, 1f);
            chipRt.anchoredPosition = new Vector2(8f, -8f);
            chipRt.sizeDelta = new Vector2(230f, 26f);
            Image chipImg = _hudChipGo.GetComponent<Image>();
            chipImg.color = new Color(0.05f, 0.08f, 0.12f, 0.72f);
            chipImg.raycastTarget = true;

            ApplyButtonLabel(_hudChipGo, "[F10] Civis | [F9] Overlay");
            UpdateCivisStrainChip();
            Button chipBtn = _hudChipGo.AddComponent<Button>();
            chipBtn.onClick.AddListener(OpenCivisSubBar);
            _hudChipGo.SetActive(false);
            _mod.Log("[CivisMetropolis] HUD status chip armed (toggle with F10; bottom_R unavailable).");
        }

        public void ToggleHudChip()
        {
            if (_hudChipGo != null)
            {
                _hudChipGo.SetActive(!_hudChipGo.activeSelf);
            }
        }

        private static void RegisterInToolsSpriteGroup(Button civisBtn, Image buttonImage, string buttonId)
        {
            ButtonSpriteGroup group = ToolManager._.toolsSpriteGroup;
            if (group == null || group.buttons == null)
            {
                return;
            }

            // Never register null sprites: ButtonSpriteGroup.SelectButton/DeselectAll assigns
            // them straight onto the button Image, which blanks the button to white.
            Sprite plateSprite = buttonImage != null ? buttonImage.sprite : null;
            if (plateSprite == null)
            {
                return;
            }

            for (int i = 0; i < group.buttons.Length; i++)
            {
                if (string.Equals(group.buttons[i].buttonID, buttonId, StringComparison.Ordinal))
                {
                    group.buttons[i].button = civisBtn;
                    group.buttons[i].activeSprite = plateSprite;
                    group.buttons[i].inactiveSprite = plateSprite;
                    return;
                }
            }

            var resized = new ButtonSpriteGroup.GroupButton[group.buttons.Length + 1];
            Array.Copy(group.buttons, resized, group.buttons.Length);
            resized[group.buttons.Length] = new ButtonSpriteGroup.GroupButton
            {
                buttonID = buttonId,
                button = civisBtn,
                activeSprite = plateSprite,
                inactiveSprite = plateSprite
            };
            group.buttons = resized;
        }

        private void InstallBottomRightSubBar()
        {
            RectTransform bottomRight = ToolManager._.bottomRight;
            _civisSubBarGo = new GameObject("civisParent", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _civisSubBarGo.transform.SetParent(bottomRight, false);

            RectTransform rt = _civisSubBarGo.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.offsetMin = new Vector2(12f, 8f);
            rt.offsetMax = new Vector2(-12f, -8f);

            VerticalLayoutGroup layout = _civisSubBarGo.GetComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            GameObject tabRow = AddLayoutRow(_civisSubBarGo.transform, "CivisTabs", SubBarRowHeightPx);
            _tabParcelsGo = AddClonedButton(tabRow.transform, "CivisTab_Parcels", "Parcels", 96f, () => SelectTab(0));
            _tabForcesGo = AddClonedButton(tabRow.transform, "CivisTab_Forces", "Forces", 92f, () => SelectTab(1));
            _tabGodGo = AddClonedButton(tabRow.transform, "CivisTab_God", "God/Map", 112f, () => SelectTab(2));

            // Parcels page: 10 military/logistics parcels in two compact rows inside one tab container.
            _parcelsPageGo = new GameObject("CivisPage_Parcels", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _parcelsPageGo.transform.SetParent(_civisSubBarGo.transform, false);
            RectTransform parcelsRt = _parcelsPageGo.GetComponent<RectTransform>();
            parcelsRt.sizeDelta = new Vector2(0f, SubBarRowHeightPx * 2f + 4f);
            VerticalLayoutGroup parcelsLayout = _parcelsPageGo.GetComponent<VerticalLayoutGroup>();
            parcelsLayout.spacing = 4f;
            parcelsLayout.childAlignment = TextAnchor.UpperLeft;
            parcelsLayout.childControlWidth = false;
            parcelsLayout.childControlHeight = false;
            parcelsLayout.childForceExpandWidth = false;
            parcelsLayout.childForceExpandHeight = false;

            GameObject parcelRow1 = AddLayoutRow(_parcelsPageGo.transform, "CivisPage_Parcels_Row1", SubBarRowHeightPx);
            GameObject parcelRow2 = AddLayoutRow(_parcelsPageGo.transform, "CivisPage_Parcels_Row2", SubBarRowHeightPx);
            for (int i = 0; i < MilitaryParcels.Length; i++)
            {
                MilitaryParcelDef def = MilitaryParcels[i];
                Transform parent = i < 5 ? parcelRow1.transform : parcelRow2.transform;
                AddClonedButton(parent, "CivisBtn_" + def.ShortLabel, def.ShortLabel, 84f, () => SelectMilitaryParcelTool(def));
            }

            // Forces page: full combined-arms queue + command + delegation controls. Each
            // production button routes through the full-warfare bridge with CivisLedger billing.
            _forcesPageGo = new GameObject("CivisPage_Forces", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _forcesPageGo.transform.SetParent(_civisSubBarGo.transform, false);
            RectTransform forcesRt = _forcesPageGo.GetComponent<RectTransform>();
            forcesRt.sizeDelta = new Vector2(0f, SubBarRowHeightPx * 3f + 8f);
            VerticalLayoutGroup forcesLayout = _forcesPageGo.GetComponent<VerticalLayoutGroup>();
            forcesLayout.spacing = 4f;
            forcesLayout.childAlignment = TextAnchor.UpperLeft;
            forcesLayout.childControlWidth = false;
            forcesLayout.childControlHeight = false;
            forcesLayout.childForceExpandWidth = false;
            forcesLayout.childForceExpandHeight = false;

            GameObject forcesRow1 = AddLayoutRow(_forcesPageGo.transform, "CivisPage_Forces_Row1", SubBarRowHeightPx);
            AddClonedButton(forcesRow1.transform, "CivisBtn_Inf", "Inf", 68f, () => QueueSpamUnitId("rifle_squad"));
            AddClonedButton(forcesRow1.transform, "CivisBtn_IFV", "IFV", 68f, () => QueueForcesUnit(CombinedArmsUnitRole.IFV));
            AddClonedButton(forcesRow1.transform, "CivisBtn_MBT", "MBT", 68f, () => QueueForcesUnit(CombinedArmsUnitRole.MBT));
            AddClonedButton(forcesRow1.transform, "CivisBtn_Arty", "Arty", 72f, () => QueueForcesUnit(CombinedArmsUnitRole.Artillery));
            AddClonedButton(forcesRow1.transform, "CivisBtn_Mortar", "Mortar", 84f, () => QueueSpamUnitId("mortar_squad_81mm"));
            AddClonedButton(forcesRow1.transform, "CivisBtn_MLRS", "MLRS", 76f, () => QueueSpamUnitId("precision_mlrs_himars"));

            GameObject forcesRow2 = AddLayoutRow(_forcesPageGo.transform, "CivisPage_Forces_Row2", SubBarRowHeightPx);
            AddClonedButton(forcesRow2.transform, "CivisBtn_SAM", "SAM", 68f, () => QueueSpamUnitId("sam_site"));
            AddClonedButton(forcesRow2.transform, "CivisBtn_FPV", "FPV", 68f, () => QueueSpamUnitId("micro_fpv_kamikaze_drone"));
            AddClonedButton(forcesRow2.transform, "CivisBtn_Recon", "Recon", 76f, () => QueueForcesUnit(CombinedArmsUnitRole.ReconUav));
            AddClonedButton(forcesRow2.transform, "CivisBtn_Helo", "Helo", 72f, () => QueueSpamUnitId("attack_helicopter"));
            AddClonedButton(forcesRow2.transform, "CivisBtn_Jet", "Jet", 64f, () => QueueSpamUnitId("jet"));
            AddClonedButton(forcesRow2.transform, "CivisBtn_Naval", "Naval", 76f, () => QueueSpamUnitId("patrol_boat"));

            DelegationMask initialDeleg = ResolveCurrentDelegation();
            AiDifficultyTier initialDiff = ResolveCurrentDifficulty();
            GameObject forcesRow3 = AddLayoutRow(_forcesPageGo.transform, "CivisPage_Forces_Row3", SubBarRowHeightPx);
            AddClonedButton(forcesRow3.transform, "CivisBtn_Spam", "UnitSpam", 104f, QueueForcesSpam);
            AddClonedButton(forcesRow3.transform, "CivisBtn_Rally", "Rally", 76f,
                () => { if (_mod.GodTool != null) { _mod.GodTool.Mode = CivisMapToolMode.CommandTroops; SGModAPI.OpenTool(_mod.GodTool); } });
            AddClonedButton(forcesRow3.transform, "CivisBtn_Order", "Order:Army", 112f,
                () => SGModAPI.Notify("Command mode: LMB/box select, RMB move, A+RMB attack-move.", 3f));
            AddClonedButton(forcesRow3.transform, "CivisBtn_Deleg", "Deleg:" + initialDeleg, 168f, CycleDelegationMask);
            AddClonedButton(forcesRow3.transform, "CivisBtn_Diff", "AI:" + initialDiff, 172f, CycleDifficultyTier);

            // God/Map page: territory overlay, map modes, and sandbox interventions split into 3 rows.
            _godPageGo = new GameObject("CivisPage_God", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _godPageGo.transform.SetParent(_civisSubBarGo.transform, false);
            RectTransform godRt = _godPageGo.GetComponent<RectTransform>();
            godRt.sizeDelta = new Vector2(0f, SubBarRowHeightPx * 3f + 8f);
            VerticalLayoutGroup godLayout = _godPageGo.GetComponent<VerticalLayoutGroup>();
            godLayout.spacing = 4f;
            godLayout.childAlignment = TextAnchor.UpperLeft;
            godLayout.childControlWidth = false;
            godLayout.childControlHeight = false;
            godLayout.childForceExpandWidth = false;
            godLayout.childForceExpandHeight = false;

            GameObject godRow1 = AddLayoutRow(_godPageGo.transform, "CivisPage_God_Row1", SubBarRowHeightPx);
            AddClonedButton(godRow1.transform, "CivisBtn_Overlay", "Overlay", 96f, () => _mod.ToggleTerritoryOverlay());
            AddClonedButton(godRow1.transform, "CivisBtn_Diplomacy", "Diplo Panel", 124f, () => _mod.ToggleDiplomacyDrawer());
            AddClonedButton(godRow1.transform, "CivisBtn_Sandbox", "Sandbox", 104f, () => _mod.ToggleCivisTool());
            AddClonedButton(godRow1.transform, "CivisBtn_Inspect", "Inspect", 96f, () => SetGodToolMode(CivisMapToolMode.Inspect));
            AddClonedButton(godRow1.transform, "CivisBtn_Paint", "Paint", 84f, () => SetGodToolMode(CivisMapToolMode.PaintTile));
            AddClonedButton(godRow1.transform, "CivisBtn_ClaimTile", "Claim Tile ($)", 148f, () => SetGodToolMode(CivisMapToolMode.ClaimTile));

            GameObject godRow2 = AddLayoutRow(_godPageGo.transform, "CivisPage_God_Row2", SubBarRowHeightPx);
            AddClonedButton(godRow2.transform, "CivisBtn_MapPolitical", "Political", 104f, () => _mod.SetMapMode(CivisMapMode.Political));
            AddClonedButton(godRow2.transform, "CivisBtn_MapDiplomacy", "Diplo Map", 116f, () => _mod.SetMapMode(CivisMapMode.DiplomaticStance));
            AddClonedButton(godRow2.transform, "CivisBtn_MapClaims", "Claims", 92f, () => _mod.SetMapMode(CivisMapMode.BorderFrictionAndClaims));
            AddClonedButton(godRow2.transform, "CivisBtn_MapOff", "Off", 64f, () => _mod.SetMapMode(CivisMapMode.Off));
            AddClonedButton(godRow2.transform, "CivisBtn_PolityPicker", "Polity", 124f, CyclePolityPicker);

            GameObject godRow3 = AddLayoutRow(_godPageGo.transform, "CivisPage_God_Row3", SubBarRowHeightPx);
            AddClonedButton(godRow3.transform, "CivisBtn_WhisperWar", "Whisper War", 132f, WhisperWar);
            AddClonedButton(godRow3.transform, "CivisBtn_ForcePeace", "Force Peace", 128f, ForcePeace);
            AddClonedButton(godRow3.transform, "CivisBtn_Rebellion", "Rebellion", 112f, TriggerRebellion);
            AddClonedButton(godRow3.transform, "CivisBtn_Borders", "Borders:Strict", 148f, CycleBorders);
            AddClonedButton(godRow3.transform, "CivisBtn_AiAutonomy", "AI: ON", 92f, ToggleAiAutonomy);
            AddClonedButton(godRow3.transform, "CivisBtn_Wcon", "WCON: Free", 124f, CycleWcon);

            RefreshDynamicLabels();
            SelectTab(0);
            _civisSubBarGo.SetActive(false);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_civisSubBarGo.GetComponent<RectTransform>());
        }

        private static GameObject AddLayoutRow(Transform parent, string name, float height)
        {
            var row = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            RectTransform rt = row.GetComponent<RectTransform>();
            rt.localScale = Vector3.one;
            rt.sizeDelta = new Vector2(0f, height);
            HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 4f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            return row;
        }

        private GameObject AddClonedButton(Transform parent, string name, string label, float width, Action onClick, float height = SubBarButtonHeightPx)
        {
            GameObject go = _templateButtonGo != null
                ? UnityEngine.Object.Instantiate(_templateButtonGo, parent, false)
                : new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.name = name;
            go.SetActive(true);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.pivot = new Vector2(0f, 1f);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.localScale = Vector3.one;
            rt.sizeDelta = new Vector2(width, height);
            rt.anchoredPosition = Vector2.zero;

            Button btn = go.GetComponent<Button>();
            if (btn == null)
            {
                btn = go.AddComponent<Button>();
            }
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(() => onClick?.Invoke());

            ClearClonedChildImages(go);
            Image plate = go.GetComponent<Image>();
            if (plate == null)
            {
                plate = go.AddComponent<Image>();
            }
            plate.color = CivisPlateColor;
            plate.raycastTarget = true;
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = btn.colors;
            colors.normalColor = CivisPlateColor;
            colors.highlightedColor = new Color(0.22f, 0.29f, 0.40f, 0.98f);
            colors.pressedColor = new Color(0.10f, 0.14f, 0.20f, 1f);
            colors.selectedColor = new Color(0.24f, 0.34f, 0.48f, 1f);
            colors.disabledColor = new Color(0.12f, 0.14f, 0.18f, 0.6f);
            btn.colors = colors;

            TextMeshProUGUI tmp = go.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp == null)
            {
                var txtGo = new GameObject("Label", typeof(RectTransform));
                txtGo.transform.SetParent(go.transform, false);
                RectTransform trt = txtGo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;
                tmp = txtGo.AddComponent<TextMeshProUGUI>();
            }
            else
            {
                tmp.gameObject.SetActive(true);
                Image existingPlate = tmp.GetComponent<Image>();
                if (existingPlate != null)
                {
                    existingPlate.color = CivisPlateColor;
                    existingPlate.raycastTarget = false;
                    GameObject separatedLabel = new GameObject("Label", typeof(RectTransform));
                    separatedLabel.transform.SetParent(tmp.transform.parent, false);
                    RectTransform separatedRect = separatedLabel.GetComponent<RectTransform>();
                    separatedRect.anchorMin = Vector2.zero;
                    separatedRect.anchorMax = Vector2.one;
                    separatedRect.offsetMin = Vector2.zero;
                    separatedRect.offsetMax = Vector2.zero;
                    tmp.transform.SetParent(separatedLabel.transform, false);
                }
            }
            tmp.font = ResolveCrispLabelFont(tmp.font);
            tmp.text = label;
            tmp.fontSize = CloneFontSizePx;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = CivisTextColor;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 11f;
            tmp.fontSizeMax = 20f;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return go;
        }

        private void SelectTab(int index)
        {
            if (_parcelsPageGo != null) _parcelsPageGo.SetActive(index == 0);
            if (_forcesPageGo != null) _forcesPageGo.SetActive(index == 1);
            if (_godPageGo != null) _godPageGo.SetActive(index == 2);
            RefreshDynamicLabels();

            Button selected = index == 0 ? _tabParcelsGo?.GetComponent<Button>()
                : index == 1 ? _tabForcesGo?.GetComponent<Button>()
                : _tabGodGo?.GetComponent<Button>();
            if (_selectedTabButton != null && SGModUIResources._ != null)
            {
                SGModUIResources._.SetButtonColors(_selectedTabButton, false);
            }
            _selectedTabButton = selected;
            if (selected != null && SGModUIResources._ != null)
            {
                SGModUIResources._.SetButtonColors(selected, true);
            }
        }

        private void QueueForcesUnit(CombinedArmsUnitRole role)
        {
            if (_mod.FullWarfareBridge == null)
            {
                SGModAPI.Notify("Full Warfare production not ready.", 3f);
                return;
            }

            bool queued = _mod.FullWarfareBridge.EnqueueQuickSpam(CombinedArmsRoleToUnitId(role), repeat: true);
            if (!queued) SGModAPI.Notify("Unable to queue " + role + ": production unavailable.", 3f);
        }

        private void QueueForcesSpam()
        {
            if (_mod.FullWarfareBridge == null)
            {
                SGModAPI.Notify("Full Warfare production not ready.", 3f);
                return;
            }

            int count = _mod.FullWarfareBridge.EnqueueQuickSpam();
            if (count > 0) SGModAPI.Notify("Queued " + count + " unit batches from CivisLedger stock.", 3f);
        }

        private void QueueSpamUnitId(string unitId)
        {
            if (_mod.FullWarfareBridge == null)
            {
                SGModAPI.Notify("Full Warfare production not ready.", 3f);
                return;
            }

            bool queued = _mod.FullWarfareBridge.EnqueueQuickSpam(unitId, repeat: true);
            if (queued) SGModAPI.Notify("Queued " + unitId + " production (CivisLedger stock, repeat).", 2.5f);
        }

        private void CycleDelegationMask()
        {
            GodSandboxSettings settings = _mod.Controller != null ? _mod.Controller.SandboxSettings : null;
            if (settings == null)
            {
                SGModAPI.Notify("Sandbox settings not ready.", 2.5f);
                return;
            }

            DelegationMask next;
            switch (settings.Delegation)
            {
                case DelegationMask.Manual: next = DelegationMask.MayorBot; break;
                case DelegationMask.MayorBot: next = DelegationMask.PresidentBot; break;
                case DelegationMask.PresidentBot: next = DelegationMask.GeneralBot; break;
                default: next = DelegationMask.Manual; break;
            }
            settings.Delegation = next;
            RefreshDynamicLabels();
            SGModAPI.Notify("Delegation: " + next, 2.5f);
        }

        private void CycleDifficultyTier()
        {
            GodSandboxSettings settings = _mod.Controller != null ? _mod.Controller.SandboxSettings : null;
            if (settings == null)
            {
                SGModAPI.Notify("Sandbox settings not ready.", 2.5f);
                return;
            }

            AiDifficultyTier next = settings.DifficultyTier == AiDifficultyTier.Standard
                ? AiDifficultyTier.Tactical
                : settings.DifficultyTier == AiDifficultyTier.Tactical
                    ? AiDifficultyTier.GrandCommander
                    : AiDifficultyTier.Standard;
            settings.DifficultyTier = next;
            RefreshDynamicLabels();
            SGModAPI.Notify("AI difficulty: " + next, 2.5f);
        }

        private DelegationMask ResolveCurrentDelegation()
        {
            return _mod.Controller != null && _mod.Controller.SandboxSettings != null
                ? _mod.Controller.SandboxSettings.Delegation
                : DelegationMask.Manual;
        }

        private AiDifficultyTier ResolveCurrentDifficulty()
        {
            if (_mod.Controller != null && _mod.Controller.SandboxSettings != null)
            {
                return _mod.Controller.SandboxSettings.DifficultyTier;
            }
            if (_mod.Settings != null && Enum.IsDefined(typeof(AiDifficultyTier), _mod.Settings.aiDifficultyTier))
            {
                return (AiDifficultyTier)_mod.Settings.aiDifficultyTier;
            }
            return AiDifficultyTier.Tactical;
        }

        private static string FormatEnforcementShort(TerritoryEnforcementMode mode)
        {
            switch (mode)
            {
                case TerritoryEnforcementMode.WarnAndFriction: return "Warn";
                case TerritoryEnforcementMode.GodBypass: return "Bypass";
                default: return "Strict";
            }
        }

        private void RefreshDynamicLabels()
        {
            SetButtonLabel("CivisBtn_Deleg", "Deleg:" + ResolveCurrentDelegation());
            SetButtonLabel("CivisBtn_Diff", "AI:" + ResolveCurrentDifficulty());

            if (_mod.Controller != null && _mod.Controller.IsInitialized && _mod.Controller.SandboxSettings != null)
            {
                GodSandboxSettings sandbox = _mod.Controller.SandboxSettings;
                SetButtonLabel("CivisBtn_Borders", "Borders:" + FormatEnforcementShort(sandbox.TerritoryEnforcement));
                SetButtonLabel("CivisBtn_AiAutonomy", "AI: " + (sandbox.AiAutonomyEnabled ? "ON" : "OFF"));
            }
            else if (_mod.Settings != null)
            {
                TerritoryEnforcementMode defEnf = Enum.IsDefined(typeof(TerritoryEnforcementMode), _mod.Settings.defaultTerritoryEnforcement)
                    ? (TerritoryEnforcementMode)_mod.Settings.defaultTerritoryEnforcement
                    : TerritoryEnforcementMode.StrictBlock;
                SetButtonLabel("CivisBtn_Borders", "Borders:" + FormatEnforcementShort(defEnf));
                SetButtonLabel("CivisBtn_AiAutonomy", "AI: " + (_mod.Settings.aiAutonomyEnabled ? "ON" : "OFF"));
            }

            if (_mod.WarfareBridge != null)
            {
                SetButtonLabel("CivisBtn_Wcon", "WCON: " + FormatWconLabel(_mod.WarfareBridge.GetPlayerWcon()));
            }

            if (_mod.GodTool != null)
            {
                uint pid = _mod.GodTool.SelectedPolityId;
                string label = pid == LivingWorldController.NeutralOwnerId
                    ? "Polity:Neut"
                    : ("Polity:#" + pid.ToString(CultureInfo.InvariantCulture));
                SetButtonLabel("CivisBtn_PolityPicker", label);
            }
        }

        private void SetButtonLabel(string buttonName, string label)
        {
            Transform found = FindButtonInPage(_forcesPageGo, buttonName)
                ?? FindButtonInPage(_godPageGo, buttonName);
            if (found != null)
            {
                TextMeshProUGUI tmp = found.GetComponentInChildren<TextMeshProUGUI>(true);
                if (tmp != null)
                {
                    tmp.text = label;
                }
            }
        }

        private static Transform FindButtonInPage(GameObject pageGo, string buttonName)
        {
            if (pageGo == null)
            {
                return null;
            }

            Transform found = pageGo.transform.Find(buttonName);
            if (found != null)
            {
                return found;
            }

            for (int i = 0; i < pageGo.transform.childCount; i++)
            {
                found = pageGo.transform.GetChild(i).Find(buttonName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private readonly List<uint> _polityOptionIds = new List<uint>();

        private void CyclePolityPicker()
        {
            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized || _mod.GodTool == null || ctrl.World.Polities.Count == 0)
            {
                return;
            }

            _polityOptionIds.Clear();
            foreach (uint id in ctrl.World.Polities.Keys)
            {
                _polityOptionIds.Add(id);
            }
            _polityOptionIds.Add(LivingWorldController.NeutralOwnerId);

            int current = _polityOptionIds.IndexOf(_mod.GodTool.SelectedPolityId);
            _mod.GodTool.SelectedPolityId = _polityOptionIds[(current + 1) % _polityOptionIds.Count];
            RefreshDynamicLabels();
            SGModAPI.Notify("Paint Polity: " + _mod.GodTool.SelectedPolityId, 2f);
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

        private void WhisperWar()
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

        private void ForcePeace()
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

        private void TriggerRebellion()
        {
            LivingWorldController ctrl = _mod.Controller;
            if (ctrl == null || !ctrl.IsInitialized) return;
            uint target = ResolveInterventionTarget(ctrl);
            if (target == 0u)
            {
                SGModAPI.Notify("Select or spawn a neighbor polity first.", 3f);
                return;
            }
            if (!ctrl.World.Polities.TryGetValue(target, out PolityState targetPolity))
            {
                return;
            }

            TileCoord? seedTile = null;
            ctrl.World.Sites.TryGetValue(targetPolity.HqSiteId, out BaseSiteState hq);
            foreach (TileCoord t in targetPolity.OwnedTiles)
            {
                if (hq == null || !t.Equals(hq.Tile))
                {
                    seedTile = t;
                    break;
                }
            }
            if (!seedTile.HasValue)
            {
                SGModAPI.Notify("No non-HQ tile available for rebellion in " + targetPolity.Name, 3f);
                return;
            }

            PolityState rebel = ctrl.TriggerRebellion(target, seedTile.Value);
            _mod.EnqueuePendingSettlementOrders();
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

        private static string FormatWconLabel(WeaponsControlOrder order)
        {
            switch (order)
            {
                case WeaponsControlOrder.WeaponsTight: return "Tight";
                case WeaponsControlOrder.WeaponsHold: return "Hold";
                default: return "Free";
            }
        }

        private void CycleWcon()
        {
            if (_mod.WarfareBridge == null)
            {
                return;
            }
            WeaponsControlOrder next = _mod.WarfareBridge.CyclePlayerWcon();
            RefreshDynamicLabels();
            SGModAPI.Notify("Civis WCON: " + FormatWconLabel(next), 2.5f);
        }

        private void CycleBorders()
        {
            if (_mod.Controller == null || !_mod.Controller.IsInitialized)
            {
                return;
            }
            TerritoryEnforcementMode cur = _mod.Controller.SandboxSettings.TerritoryEnforcement;
            TerritoryEnforcementMode next = cur == TerritoryEnforcementMode.StrictBlock
                ? TerritoryEnforcementMode.WarnAndFriction
                : cur == TerritoryEnforcementMode.WarnAndFriction
                    ? TerritoryEnforcementMode.GodBypass
                    : TerritoryEnforcementMode.StrictBlock;
            _mod.SetTerritoryEnforcement(next);
            RefreshDynamicLabels();
        }

        private void ToggleAiAutonomy()
        {
            if (_mod.Controller == null || !_mod.Controller.IsInitialized)
            {
                return;
            }
            GodSandboxSettings updated = _mod.Controller.SandboxSettings.Clone();
            updated.AiAutonomyEnabled = !updated.AiAutonomyEnabled;
            _mod.Controller.ApplySandboxSettings(updated);
            RefreshDynamicLabels();
            SGModAPI.Notify("Civis AI Autonomy: " + (updated.AiAutonomyEnabled ? "ON" : "OFF"), 2.5f);
        }

        private void SetGodToolMode(CivisMapToolMode mode)
        {
            if (_mod.GodTool == null)
            {
                return;
            }

            _mod.GodTool.Mode = mode;
            SGModAPI.OpenTool(_mod.GodTool);
        }

        private static string CombinedArmsRoleToUnitId(CombinedArmsUnitRole role)
        {
            switch (role)
            {
                case CombinedArmsUnitRole.IFV: return "ifv";
                case CombinedArmsUnitRole.ReconUav: return "recon_uav";
                case CombinedArmsUnitRole.MBT: return "main_battle_tank";
                case CombinedArmsUnitRole.Artillery: return "spg_howitzer_155mm";
                default: return "rifle_squad";
            }
        }

        private void SelectMilitaryParcelTool(MilitaryParcelDef def)
        {
            _activeParcelSlot = def.Slot;
            NativeToolbarAndParcelShim.SetActiveMilitaryParcelSlot(def.Slot);

            try
            {
                // Arm native LotTool so players zone a real road-snapped parcel.
                // The shim stamps the active Civis slot onto the live lot preview/build.
                // "Lot" is the valid native token; decompiled ToolManager.SwitchTool has no LotTool case.
                if (ToolManager._ != null)
                {
                    ToolManager._.SwitchTool("Lot");
                    // CloseTools_Postfix runs inside SwitchTool and clears _activeParcelSlot; restore it.
                    _activeParcelSlot = def.Slot;
                    NativeToolbarAndParcelShim.SetActiveMilitaryParcelSlot(def.Slot);
                    SGModAPI.Notify("Civis Parcel Ready: " + def.DisplayName + " (native zoning armed)", 3f);
                    return;
                }
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] Native parcel arm failed, falling back to Civis tool: " + ex.Message);
            }

            if (_mod.GodTool != null)
            {
                _mod.GodTool.SelectedFacilityId = def.StructureId;
                _mod.GodTool.ArmParcelSlot(def.Slot);
                _mod.GodTool.Mode = CivisMapToolMode.BuildNativeParcel;
                SGModAPI.OpenTool(_mod.GodTool);
                SGModAPI.Notify("Civis Parcel Ready: " + def.DisplayName + " (fallback Civis tool)", 3f);
            }
        }

        private void SubscribeLotEvents()
        {
            if (_lotEventsSubscribed)
            {
                return;
            }

            try
            {
                SGModAPI.LotBuilt += OnLotBuilt;
                SGModAPI.LotRemoved += OnLotRemoved;
                _lotEventsSubscribed = true;
            }
            catch (Exception ex)
            {
                _lotEventsSubscribed = false;
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar lot-event registration failed (non-fatal): " + ex.Message);
            }
        }

        private void UnsubscribeLotEvents()
        {
            if (!_lotEventsSubscribed)
            {
                return;
            }

            try
            {
                SGModAPI.LotBuilt -= OnLotBuilt;
                SGModAPI.LotRemoved -= OnLotRemoved;
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar lot-event unregistration failed: " + ex.Message);
            }
            finally
            {
                _lotEventsSubscribed = false;
            }
        }

        private void OnLotBuilt(LotUnit lot)
        {
            try
            {
                if (_disposed || lot == null || lot.data == null)
                {
                    return;
                }

                ServiceType svc = (ServiceType)lot.data.service;
                if (!NativeToolbarAndParcelShim.IsCivisServiceSlot(svc))
                {
                    return;
                }

                if (_mod.Controller == null || !_mod.Controller.IsInitialized || _mod.EconomyBridge?.Engine == null)
                {
                    return;
                }

                MilitaryParcelDef def = FindParcelDef(svc);
                TileCoord tile = _mod.Controller.Grid.WorldToTile(new Vec3(lot.data.center.x, lot.data.center.y, lot.data.center.z));
                uint playerId = LivingWorldController.PlayerPolityId;
                uint siteId = AllocateSiteId(lot.data.lotIndex);
                uint primaryDepot = _mod.EconomyBridge.FindPolitySupplyDepotOrHq(playerId);

                FacilityInstance inst = _mod.EconomyBridge.Engine.RegisterFacility(
                    polityId: playerId,
                    siteId: siteId,
                    structureId: def.StructureId,
                    displayName: def.DisplayName + " #" + siteId.ToString(CultureInfo.InvariantCulture),
                    tile: tile,
                    isCoastal: _mod.FacilityBridge != null && _mod.FacilityBridge.IsTileCoastal(_mod.Controller.Grid, tile),
                    roadDistanceToHousingMeters: 250,
                    accessRoadEdgeId: string.Empty,
                    primarySupplyDepotSiteId: primaryDepot,
                    alreadyConstructed: true);

                _mod.EconomyBridge.ConnectFacilityToRoadGraph(inst);

                AttachParcelMeta(lot.data, new CivisParcelMeta
                {
                    PolityId = playerId,
                    SiteId = siteId,
                    StructureId = def.StructureId,
                    ServiceSlot = svc,
                    DisplayName = def.DisplayName
                });
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar.OnLotBuilt failed (non-fatal): " + ex.Message);
            }
        }

        private void OnLotRemoved(LotUnit lot)
        {
            if (_disposed || lot == null || lot.data == null)
            {
                return;
            }

            _metaByLotIndex.Remove(lot.data.lotIndex);
        }

        private void AttachParcelMeta(LotData data, CivisParcelMeta meta)
        {
            if (data == null || meta == null)
            {
                return;
            }

            _parcelMetaTable.Remove(data);
            _parcelMetaTable.Add(data, meta);
            if (data.lotIndex >= 0)
            {
                _metaByLotIndex[data.lotIndex] = meta;
            }
        }

        private CivisParcelMeta GetParcelMeta(LotData data)
        {
            if (data == null)
            {
                return null;
            }

            if (_parcelMetaTable.TryGetValue(data, out CivisParcelMeta meta))
            {
                return meta;
            }

            if (data.lotIndex >= 0 && _metaByLotIndex.TryGetValue(data.lotIndex, out CivisParcelMeta byIndex))
            {
                _parcelMetaTable.Add(data, byIndex);
                return byIndex;
            }

            return null;
        }

        private void ShowCensusFacilityCard(CivisParcelMeta meta)
        {
            if (_censusCardGo == null)
            {
                Transform parent = Census._ != null ? Census._.transform : SGModUIResources._?.parent;
                if (parent == null)
                {
                    return;
                }

                TMP_FontAsset nativeFont = null;
                if (Census._ != null)
                {
                    TextMeshProUGUI nativeLabel = Census._.GetComponentInChildren<TextMeshProUGUI>(true);
                    if (nativeLabel != null)
                    {
                        nativeFont = nativeLabel.font;
                    }
                }

                _censusCardGo = new GameObject("CivisFacilityCensusCard", typeof(RectTransform), typeof(Image));
                _censusCardGo.transform.SetParent(parent, false);

                RectTransform rt = _censusCardGo.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0f);
                rt.anchorMax = new Vector2(0.5f, 0f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.anchoredPosition = new Vector2(0f, -8f);
                rt.sizeDelta = new Vector2(300f, 84f);

                Image bg = _censusCardGo.GetComponent<Image>();
                bg.color = new Color(0.09f, 0.13f, 0.19f, 0.94f);

                var titleGo = new GameObject("Title", typeof(RectTransform), typeof(TextMeshProUGUI));
                titleGo.transform.SetParent(_censusCardGo.transform, false);
                RectTransform trt = titleGo.GetComponent<RectTransform>();
                trt.anchorMin = new Vector2(0f, 0.58f);
                trt.anchorMax = new Vector2(1f, 1f);
                trt.offsetMin = new Vector2(10f, 0f);
                trt.offsetMax = new Vector2(-10f, -4f);
                _censusCardTitle = titleGo.GetComponent<TextMeshProUGUI>();
                if (nativeFont != null)
                {
                    _censusCardTitle.font = nativeFont;
                }
                _censusCardTitle.fontSize = 14f;
                _censusCardTitle.fontStyle = FontStyles.Bold;
                _censusCardTitle.color = new Color(0.95f, 0.85f, 0.45f, 1f);

                var bodyGo = new GameObject("Body", typeof(RectTransform), typeof(TextMeshProUGUI));
                bodyGo.transform.SetParent(_censusCardGo.transform, false);
                RectTransform brt = bodyGo.GetComponent<RectTransform>();
                brt.anchorMin = new Vector2(0f, 0f);
                brt.anchorMax = new Vector2(1f, 0.58f);
                brt.offsetMin = new Vector2(10f, 6f);
                brt.offsetMax = new Vector2(-10f, 0f);
                _censusCardBody = bodyGo.GetComponent<TextMeshProUGUI>();
                if (nativeFont != null)
                {
                    _censusCardBody.font = nativeFont;
                }
                _censusCardBody.fontSize = 12f;
                _censusCardBody.color = Color.white;
            }

            _censusCardTitle.text = "CIVIS FACILITY: " + (meta.DisplayName ?? meta.StructureId);
            string strainLine = _mod.FullWarfareBridge == null
                ? string.Empty
                : "\n" + _mod.FullWarfareBridge.StrainSummary;
            _censusCardBody.text = "Role: " + meta.StructureId
                + "  |  Slot: " + meta.ServiceSlot
                + "\nPolity #" + meta.PolityId + "  |  Status: OPERATIONAL"
                + strainLine;
            _censusCardGo.SetActive(true);
        }

        /// <summary>Refreshes the compact F10 HUD chip with the live M6 civic strain summary.</summary>
        public void UpdateCivisStrainChip()
        {
            if (_disposed || _hudChipGo == null || _mod == null || _mod.FullWarfareBridge == null)
            {
                return;
            }

            try
            {
                ApplyButtonLabel(_hudChipGo, "[F10] Civis | " + _mod.FullWarfareBridge.StrainSummary);
            }
            catch (Exception ex)
            {
                _mod.LogWarning("[CivisMetropolis] UpdateCivisStrainChip warning: " + ex.Message);
            }
        }

        private uint AllocateSiteId(int lotIndex)
        {
            uint maxId = 2000u;
            if (_mod.Controller != null && _mod.Controller.IsInitialized && _mod.Controller.World != null && _mod.Controller.World.Sites != null)
            {
                foreach (uint id in _mod.Controller.World.Sites.Keys)
                {
                    if (id > maxId)
                    {
                        maxId = id;
                    }
                }
            }

            foreach (CivisParcelMeta meta in _metaByLotIndex.Values)
            {
                if (meta != null && meta.SiteId > maxId)
                {
                    maxId = meta.SiteId;
                }
            }

            uint candidate = maxId + 1u;
            uint fallback = 2000u + (uint)Mathf.Max(0, lotIndex);
            if (candidate < fallback)
            {
                candidate = fallback;
            }
            while (_mod.Controller != null && _mod.Controller.IsInitialized && _mod.Controller.World != null && _mod.Controller.World.Sites.ContainsKey(candidate))
            {
                candidate++;
            }
            return candidate;
        }

        private static MilitaryParcelDef FindParcelDef(ServiceType slot)
        {
            for (int i = 0; i < MilitaryParcels.Length; i++)
            {
                if (MilitaryParcels[i].Slot == slot)
                {
                    return MilitaryParcels[i];
                }
            }

            return MilitaryParcels[0];
        }
    }
}
