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
    /// Native Citystate Metropolis bottom toolbar integration (P4a):
    /// - Clones a native button inside ToolManager._.bottom_R at maxX + 104px.
    /// - Registers "Civis" into ToolManager._.toolsSpriteGroup.buttons.
    /// - Creates native civisParent sub-bar inside ToolManager._.bottomRight.
    /// - Reserves ServiceType.None40..None49 for 10 core military/logistics parcels.
    /// - Attaches a contextual Civis Facility Card beneath Census when inspecting a Civis parcel.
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

        private readonly CivisMetropolisMod _mod;
        private readonly ConditionalWeakTable<LotData, CivisParcelMeta> _parcelMetaTable = new ConditionalWeakTable<LotData, CivisParcelMeta>();
        private readonly Dictionary<int, CivisParcelMeta> _metaByLotIndex = new Dictionary<int, CivisParcelMeta>();
        private readonly HashSet<ServiceType> _reservedSlots = new HashSet<ServiceType>();

        private GameObject _bottomButtonGo;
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

                InstallBottomBarButton(iconSprite);
                InstallBottomRightSubBar();
                IsInstalled = _bottomButtonGo != null && _civisSubBarGo != null;

                if (IsInstalled)
                {
                    _mod.Log("[CivisMetropolis] NativeCivisBottomToolbar installed in ToolManager._.bottom_R ("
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
            }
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
                ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisToolButtonId);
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

            if (_bottomButtonGo != null)
            {
                try { UnityEngine.Object.Destroy(_bottomButtonGo); } catch { }
                _bottomButtonGo = null;
            }

            if (_civisSubBarGo != null)
            {
                try { UnityEngine.Object.Destroy(_civisSubBarGo); } catch { }
                _civisSubBarGo = null;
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

        private void InstallBottomBarButton(Sprite iconSprite)
        {
            RectTransform bottomR = ToolManager._.bottom_R != null ? ToolManager._.bottom_R.GetComponent<RectTransform>() : null;
            if (bottomR == null)
            {
                _mod.LogWarning("[CivisMetropolis] NativeCivisBottomToolbar: bottom_R missing; cannot install Civis button.");
                return;
            }

            Button templateBtn = null;
            float maxX = float.MinValue;
            float refY = -12f;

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

                // Remember a real native button as the prefab for the Civis sub-bar buttons.
                // Cloning it preserves native Image/Button transitions and the native TMP_FontAsset.
                if (_templateButtonGo == null && child.GetComponentInChildren<TextMeshProUGUI>(true) != null)
                {
                    _templateButtonGo = child.gameObject;
                }

                if (rt.anchoredPosition.x > maxX)
                {
                    maxX = rt.anchoredPosition.x;
                    refY = rt.anchoredPosition.y;
                }

                if (templateBtn == null)
                {
                    templateBtn = btn;
                }
            }

            if (templateBtn == null)
            {
                return;
            }

            _bottomButtonGo = UnityEngine.Object.Instantiate(templateBtn.gameObject, bottomR);
            _bottomButtonGo.name = NativeToolbarAndParcelShim.CivisToolButtonId;
            _bottomButtonGo.SetActive(true);

            RectTransform civisRt = _bottomButtonGo.GetComponent<RectTransform>();
            if (civisRt != null)
            {
                civisRt.anchoredPosition = new Vector2(maxX + BottomBarButtonStepPx, refY);
            }

            Button civisBtn = _bottomButtonGo.GetComponent<Button>();
            if (civisBtn != null)
            {
                civisBtn.onClick.RemoveAllListeners();
                civisBtn.onClick.AddListener(() => ToolManager._.SwitchTool(NativeToolbarAndParcelShim.CivisToolButtonId));

                if (iconSprite != null)
                {
                    Image img = civisBtn.GetComponent<Image>();
                    if (img != null)
                    {
                        img.sprite = iconSprite;
                    }
                }

                RegisterInToolsSpriteGroup(civisBtn, iconSprite);
            }
        }

        private static void RegisterInToolsSpriteGroup(Button civisBtn, Sprite iconSprite)
        {
            ButtonSpriteGroup group = ToolManager._.toolsSpriteGroup;
            if (group == null || group.buttons == null)
            {
                return;
            }

            for (int i = 0; i < group.buttons.Length; i++)
            {
                if (string.Equals(group.buttons[i].buttonID, NativeToolbarAndParcelShim.CivisToolButtonId, StringComparison.Ordinal))
                {
                    group.buttons[i].button = civisBtn;
                    return;
                }
            }

            var resized = new ButtonSpriteGroup.GroupButton[group.buttons.Length + 1];
            Array.Copy(group.buttons, resized, group.buttons.Length);
            resized[group.buttons.Length] = new ButtonSpriteGroup.GroupButton
            {
                buttonID = NativeToolbarAndParcelShim.CivisToolButtonId,
                button = civisBtn,
                activeSprite = iconSprite,
                inactiveSprite = iconSprite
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

            GameObject tabRow = AddLayoutRow(_civisSubBarGo.transform, "CivisTabs", 30f);
            _tabParcelsGo = AddClonedButton(tabRow.transform, "CivisTab_Parcels", "Parcels", 78f, () => SelectTab(0));
            _tabForcesGo = AddClonedButton(tabRow.transform, "CivisTab_Forces", "Forces", 72f, () => SelectTab(1));
            _tabGodGo = AddClonedButton(tabRow.transform, "CivisTab_God", "God/Map", 92f, () => SelectTab(2));

            // Parcels page: 10 military/logistics parcels in two compact rows inside one tab container.
            _parcelsPageGo = new GameObject("CivisPage_Parcels", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _parcelsPageGo.transform.SetParent(_civisSubBarGo.transform, false);
            RectTransform parcelsRt = _parcelsPageGo.GetComponent<RectTransform>();
            parcelsRt.sizeDelta = new Vector2(0f, 64f);
            VerticalLayoutGroup parcelsLayout = _parcelsPageGo.GetComponent<VerticalLayoutGroup>();
            parcelsLayout.spacing = 4f;
            parcelsLayout.childAlignment = TextAnchor.UpperLeft;
            parcelsLayout.childControlWidth = false;
            parcelsLayout.childControlHeight = false;
            parcelsLayout.childForceExpandWidth = false;
            parcelsLayout.childForceExpandHeight = false;

            GameObject parcelRow1 = AddLayoutRow(_parcelsPageGo.transform, "CivisPage_Parcels_Row1", 30f);
            GameObject parcelRow2 = AddLayoutRow(_parcelsPageGo.transform, "CivisPage_Parcels_Row2", 30f);
            for (int i = 0; i < MilitaryParcels.Length; i++)
            {
                MilitaryParcelDef def = MilitaryParcels[i];
                Transform parent = i < 5 ? parcelRow1.transform : parcelRow2.transform;
                AddClonedButton(parent, "CivisBtn_" + def.ShortLabel, def.ShortLabel, 66f, () => SelectMilitaryParcelTool(def));
            }

            // Forces page: production controls.
            _forcesPageGo = AddLayoutRow(_civisSubBarGo.transform, "CivisPage_Forces", 30f);
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_IFV", "IFV", 54f, () => QueueForcesUnit(CombinedArmsUnitRole.IFV));
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_Tank", "MBT", 62f, () => QueueForcesUnit(CombinedArmsUnitRole.MBT));
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_Arty", "Arty", 62f, () => QueueForcesUnit(CombinedArmsUnitRole.Artillery));
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_UAV", "UAV", 54f, () => QueueForcesUnit(CombinedArmsUnitRole.ReconUav));
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_Spam", "UnitSpam", 80f, QueueForcesSpam);
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_Rally", "Rally", 54f,
                () => { if (_mod.GodTool != null) { _mod.GodTool.Mode = CivisMapToolMode.CommandTroops; SGModAPI.OpenTool(_mod.GodTool); } });
            AddClonedButton(_forcesPageGo.transform, "CivisBtn_Order", "Order:Army", 78f,
                () => SGModAPI.Notify("Command mode: LMB/box select, RMB move, A+RMB attack-move.", 3f));

            // God/Map page: territory overlay and sandbox shortcuts.
            _godPageGo = AddLayoutRow(_civisSubBarGo.transform, "CivisPage_God", 30f);
            AddClonedButton(_godPageGo.transform, "CivisBtn_Overlay", "Overlay", 72f, () => _mod.ToggleTerritoryOverlay());
            AddClonedButton(_godPageGo.transform, "CivisBtn_Diplomacy", "Diplomacy", 86f, () => _mod.ToggleDiplomacyDrawer());
            AddClonedButton(_godPageGo.transform, "CivisBtn_Sandbox", "Sandbox", 76f, () => _mod.ToggleCivisTool());
            AddClonedButton(_godPageGo.transform, "CivisBtn_Inspect", "Inspect", 70f, () => SetGodToolMode(CivisMapToolMode.Inspect));
            AddClonedButton(_godPageGo.transform, "CivisBtn_Paint", "Paint", 64f, () => SetGodToolMode(CivisMapToolMode.PaintTile));
            AddClonedButton(_godPageGo.transform, "CivisBtn_ClaimTile", "Claim Tile ($)", 112f, () => SetGodToolMode(CivisMapToolMode.ClaimTile));
            AddClonedButton(_godPageGo.transform, "CivisBtn_MapPolitical", "Political", 76f, () => _mod.SetMapMode(CivisMapMode.Political));
            AddClonedButton(_godPageGo.transform, "CivisBtn_MapDiplomacy", "Diplomacy", 86f, () => _mod.SetMapMode(CivisMapMode.DiplomaticStance));
            AddClonedButton(_godPageGo.transform, "CivisBtn_MapClaims", "Claims", 66f, () => _mod.SetMapMode(CivisMapMode.BorderFrictionAndClaims));
            AddClonedButton(_godPageGo.transform, "CivisBtn_MapOff", "Off", 48f, () => _mod.SetMapMode(CivisMapMode.Off));
            AddClonedButton(_godPageGo.transform, "CivisBtn_PolityPicker", "Polity", 108f, CyclePolityPicker);
            AddClonedButton(_godPageGo.transform, "CivisBtn_WhisperWar", "Whisper War", 98f, WhisperWar);
            AddClonedButton(_godPageGo.transform, "CivisBtn_ForcePeace", "Force Peace", 98f, ForcePeace);
            AddClonedButton(_godPageGo.transform, "CivisBtn_Rebellion", "Rebellion", 86f, TriggerRebellion);
            AddClonedButton(_godPageGo.transform, "CivisBtn_Borders", "Borders", 70f, CycleBorders);
            AddClonedButton(_godPageGo.transform, "CivisBtn_AiAutonomy", "AI: ON", 66f, ToggleAiAutonomy);
            AddClonedButton(_godPageGo.transform, "CivisBtn_Wcon", "WCON: Free", 98f, CycleWcon);

            SelectTab(0);
            _civisSubBarGo.SetActive(false);
        }

        private static GameObject AddLayoutRow(Transform parent, string name, float height)
        {
            var row = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            RectTransform rt = row.GetComponent<RectTransform>();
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

        private GameObject AddClonedButton(Transform parent, string name, string label, float width, Action onClick)
        {
            GameObject go = _templateButtonGo != null
                ? UnityEngine.Object.Instantiate(_templateButtonGo, parent)
                : new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.name = name;
            go.SetActive(true);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, 28f);
            rt.anchoredPosition = Vector2.zero;

            Button btn = go.GetComponent<Button>();
            if (btn == null)
            {
                btn = go.AddComponent<Button>();
            }
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(() => onClick?.Invoke());

            TextMeshProUGUI tmp = go.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp == null)
            {
                var txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                txtGo.transform.SetParent(go.transform, false);
                RectTransform trt = txtGo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;
                tmp = txtGo.GetComponent<TextMeshProUGUI>();
            }
            tmp.text = label;
            tmp.fontSize = 12f;
            tmp.alignment = TextAlignmentOptions.Center;
            // Keep the native TMP_FontAsset inherited from the cloned button.
            return go;
        }

        private void SelectTab(int index)
        {
            if (_parcelsPageGo != null) _parcelsPageGo.SetActive(index == 0);
            if (_forcesPageGo != null) _forcesPageGo.SetActive(index == 1);
            if (_godPageGo != null) _godPageGo.SetActive(index == 2);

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

            _mod.FullWarfareBridge.EnqueueQuickSpam(CombinedArmsRoleToUnitId(role), repeat: true);
        }

        private void QueueForcesSpam()
        {
            if (_mod.FullWarfareBridge == null)
            {
                SGModAPI.Notify("Full Warfare production not ready.", 3f);
                return;
            }

            int count = _mod.FullWarfareBridge.EnqueueQuickSpam();
            SGModAPI.Notify("Queued " + count + " unit batches from CivisLedger stock.", 3f);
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
                if (ToolManager._ != null)
                {
                    ToolManager._.SwitchTool("LotTool");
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
            _censusCardBody.text = "Role: " + meta.StructureId
                + "  |  Slot: " + meta.ServiceSlot
                + "\nPolity #" + meta.PolityId + "  |  Status: OPERATIONAL";
            _censusCardGo.SetActive(true);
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
