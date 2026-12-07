using System;
using System.Collections.Generic;
using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Game.Areas;
using Game.Common;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;

namespace AutoMailBoxes
{
    /// <summary>
    /// Provides Coherent UI bindings and triggers connecting the React panel to <see cref="AutoMailBoxSystem"/> and <see cref="Setting"/>.
    /// </summary>
    public partial class AutoMailBoxesUISystem : UISystemBase
    {
        private const string kGroup = "autoMailBoxes";

        private AutoMailBoxSystem m_MailSystem;
        private EntityQuery m_DistrictQuery;

        private ValueBinding<bool> m_PanelVisible;
        private ValueBinding<string> m_DistrictsList;
        private ValueBinding<int> m_SelectedDistrict;

        private ValueBinding<bool> m_AutoPlaceEnabled;
        private ValueBinding<int> m_AutoIntervalMinutes;
        private ValueBinding<int> m_NextCheckSeconds;
        private ValueBinding<bool> m_IsSimPaused;
        private ValueBinding<bool> m_OnlyRoadsWithBuildings;
        private ValueBinding<bool> m_ShowOverlay;
        private ValueBinding<int> m_CoverageThreshold;
        private ValueBinding<int> m_CoverageRadius;
        private ValueBinding<int> m_MinSpacing;
        private ValueBinding<string> m_SelectedModel;
        private ValueBinding<string> m_ModelOptions;
        private ValueBinding<string> m_ReportJson;

        private int m_LastPrefabVersion = -1;
        private int m_LastCountdownSecond = -1;
        private bool m_LastPausedState;

        public bool IsPanelVisible => m_PanelVisible != null && m_PanelVisible.value;

        protected override void OnCreate()
        {
            base.OnCreate();

            m_MailSystem = World.GetOrCreateSystemManaged<AutoMailBoxSystem>();
            if (m_MailSystem != null)
                m_MailSystem.OnReportUpdated += SyncFromMailSystem;

            m_DistrictQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<District>(),
                    ComponentType.ReadOnly<Area>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            var s = Mod.setting;
            AddBinding(m_PanelVisible = new ValueBinding<bool>(kGroup, "panelVisible", false));
            AddBinding(m_DistrictsList = new ValueBinding<string>(kGroup, "districtsList", "[]"));
            AddBinding(m_SelectedDistrict = new ValueBinding<int>(kGroup, "selectedDistrict", 0));

            AddBinding(m_AutoPlaceEnabled = new ValueBinding<bool>(kGroup, "autoPlaceEnabled", s?.AutoPlaceEnabled ?? true));
            AddBinding(m_AutoIntervalMinutes = new ValueBinding<int>(kGroup, "autoIntervalMinutes", s?.AutoCheckIntervalMinutes ?? 30));
            AddBinding(m_NextCheckSeconds = new ValueBinding<int>(kGroup, "nextCheckSeconds", (s?.AutoCheckIntervalMinutes ?? 30) * 60));
            AddBinding(m_IsSimPaused = new ValueBinding<bool>(kGroup, "isSimPaused", false));
            AddBinding(m_OnlyRoadsWithBuildings = new ValueBinding<bool>(kGroup, "onlyRoadsWithBuildings", s?.OnlyRoadsWithBuildings ?? false));
            AddBinding(m_ShowOverlay = new ValueBinding<bool>(kGroup, "showOverlay", s?.ShowOverlay ?? true));
            AddBinding(m_CoverageThreshold = new ValueBinding<int>(kGroup, "coverageThreshold", s?.CoverageThresholdPercent ?? 50));
            AddBinding(m_CoverageRadius = new ValueBinding<int>(kGroup, "coverageRadius", s?.EffectiveCoverageRadius ?? 500));
            AddBinding(m_MinSpacing = new ValueBinding<int>(kGroup, "minSpacing", s?.MinMailboxSpacing ?? 300));
            AddBinding(m_SelectedModel = new ValueBinding<string>(kGroup, "selectedModel", s?.SelectedMailboxPrefab ?? string.Empty));
            AddBinding(m_ModelOptions = new ValueBinding<string>(kGroup, "modelOptions", "[]"));
            AddBinding(m_ReportJson = new ValueBinding<string>(kGroup, "reportJson", "{}"));

            AddBinding(new TriggerBinding(kGroup, "togglePanel", OnTogglePanel));
            AddBinding(new TriggerBinding(kGroup, "closePanel", OnClosePanel));
            AddBinding(new TriggerBinding(kGroup, "refreshDistricts", UpdateDistrictsList));
            AddBinding(new TriggerBinding<int>(kGroup, "setSelectedDistrict", OnSetSelectedDistrict));

            AddBinding(new TriggerBinding(kGroup, "scanPreview", OnScanPreview));
            AddBinding(new TriggerBinding(kGroup, "placeNow", OnPlaceNow));
            AddBinding(new TriggerBinding(kGroup, "pruneRedundant", OnPruneRedundant));
            AddBinding(new TriggerBinding(kGroup, "clearScope", OnClearScope));

            AddBinding(new TriggerBinding<bool>(kGroup, "setAutoPlaceEnabled", v => UpdateSetting(st => st.AutoPlaceEnabled = v, m_AutoPlaceEnabled, v)));
            AddBinding(new TriggerBinding<int>(kGroup, "setAutoIntervalMinutes", v =>
            {
                int clamped = Math.Max(5, Math.Min(120, v));
                UpdateSetting(st => st.AutoCheckIntervalMinutes = clamped, m_AutoIntervalMinutes, clamped);
                SyncTimerBindings();
            }));
            AddBinding(new TriggerBinding<bool>(kGroup, "setOnlyRoadsWithBuildings", v => UpdateSetting(st => st.OnlyRoadsWithBuildings = v, m_OnlyRoadsWithBuildings, v, rescan: true)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setShowOverlay", v => UpdateSetting(st => st.ShowOverlay = v, m_ShowOverlay, v)));
            AddBinding(new TriggerBinding<int>(kGroup, "setCoverageThreshold", v => UpdateSetting(st => st.CoverageThresholdPercent = Math.Max(0, Math.Min(100, v)), m_CoverageThreshold, Math.Max(0, Math.Min(100, v)), rescan: true)));
            AddBinding(new TriggerBinding<int>(kGroup, "setCoverageRadius", v => UpdateSetting(st => st.EffectiveCoverageRadius = Math.Max(100, Math.Min(900, v)), m_CoverageRadius, Math.Max(100, Math.Min(900, v)), rescan: true)));
            AddBinding(new TriggerBinding<int>(kGroup, "setMinSpacing", v => UpdateSetting(st => st.MinMailboxSpacing = Math.Max(100, Math.Min(500, v)), m_MinSpacing, Math.Max(100, Math.Min(500, v)), rescan: true)));
            AddBinding(new TriggerBinding<string>(kGroup, "setSelectedModel", OnSetSelectedModel));

            SyncSettingsBindings();
            UpdateDistrictsList();
            UpdateModelOptions();
            SyncReportBinding();
        }

        protected override void OnDestroy()
        {
            if (m_MailSystem != null)
                m_MailSystem.OnReportUpdated -= SyncFromMailSystem;
            base.OnDestroy();
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            m_SelectedDistrict.Update(0);
            SyncSettingsBindings();
            UpdateDistrictsList();
            m_MailSystem?.RefreshPrefabCatalog();
            UpdateModelOptions();
            SyncReportBinding();
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();
            SyncTimerBindings();
            if (m_LastPrefabVersion != Setting.DiscoveredPrefabVersion)
                UpdateModelOptions();
        }

        private void OnTogglePanel()
        {
            bool next = !m_PanelVisible.value;
            if (next)
            {
                SyncSettingsBindings();
                UpdateDistrictsList();
                m_MailSystem?.RefreshPrefabCatalog();
                UpdateModelOptions();
                m_MailSystem?.ScanPreview(m_SelectedDistrict.value);
            }
            m_PanelVisible.Update(next);
        }

        private void OnClosePanel()
        {
            m_PanelVisible.Update(false);
        }

        private void OnSetSelectedDistrict(int districtId)
        {
            m_SelectedDistrict.Update(districtId);
            m_MailSystem?.ScanPreview(districtId);
        }

        private void OnScanPreview()
        {
            UpdateDistrictsList();
            m_MailSystem?.RefreshPrefabCatalog();
            UpdateModelOptions();
            m_MailSystem?.ScanPreview(m_SelectedDistrict.value);
        }

        private void OnPlaceNow()
        {
            m_MailSystem?.RequestPlaceMailBoxes(m_SelectedDistrict.value);
        }

        private void OnPruneRedundant()
        {
            m_MailSystem?.RequestPruneRedundantMailBoxes(m_SelectedDistrict.value);
        }

        private void OnClearScope()
        {
            m_MailSystem?.RequestClearRoadsideMailBoxes(m_SelectedDistrict.value);
        }

        private void OnSetSelectedModel(string modelName)
        {
            string normalized = modelName ?? string.Empty;
            UpdateSetting(st => st.SelectedMailboxPrefab = normalized, m_SelectedModel, normalized, rescan: true);
        }

        private void UpdateSetting<T>(Action<Setting> mutate, ValueBinding<T> binding, T value, bool rescan = false)
        {
            var s = Mod.setting;
            if (s != null)
            {
                mutate(s);
                s.ApplyAndSave();
            }
            binding?.Update(value);

            if (rescan)
                m_MailSystem?.ScanPreview(m_SelectedDistrict.value);
        }

        private void SyncSettingsBindings()
        {
            var s = Mod.setting;
            if (s == null) return;

            m_AutoPlaceEnabled?.Update(s.AutoPlaceEnabled);
            m_AutoIntervalMinutes?.Update(Math.Max(5, Math.Min(120, s.AutoCheckIntervalMinutes)));
            m_OnlyRoadsWithBuildings?.Update(s.OnlyRoadsWithBuildings);
            m_ShowOverlay?.Update(s.ShowOverlay);
            m_CoverageThreshold?.Update(s.CoverageThresholdPercent);
            m_CoverageRadius?.Update(s.EffectiveCoverageRadius);
            m_MinSpacing?.Update(s.MinMailboxSpacing);
            m_SelectedModel?.Update(s.SelectedMailboxPrefab ?? string.Empty);
            SyncTimerBindings();
        }

        private void SyncTimerBindings()
        {
            if (m_MailSystem == null) return;

            int remaining = m_MailSystem.RemainingCheckSeconds;
            bool paused = m_MailSystem.IsSimulationPaused;

            if (remaining != m_LastCountdownSecond)
            {
                m_LastCountdownSecond = remaining;
                m_NextCheckSeconds?.Update(remaining);
            }
            if (paused != m_LastPausedState)
            {
                m_LastPausedState = paused;
                m_IsSimPaused?.Update(paused);
            }
        }

        private void SyncFromMailSystem()
        {
            if (m_LastPrefabVersion != Setting.DiscoveredPrefabVersion)
                UpdateModelOptions();
            SyncReportBinding();
        }

        private void SyncReportBinding()
        {
            if (m_MailSystem == null)
                return;

            var r = m_MailSystem.LastReport;
            var payload = new
            {
                eligibleCount = r.EligibleRoadCount,
                coveredCount = r.CoveredRoadCount,
                uncoveredCount = r.UncoveredRoadCount,
                buildingDemandRoadsCount = r.BuildingDemandRoadsCount,
                existingMailboxCount = r.ExistingMailboxCount,
                plannedCount = r.PlannedSpots?.Count ?? 0,
                coveragePercent = r.CoveragePercent,
                districtName = r.DistrictName ?? ModLocalization.Translate("AutoMailBoxes.District.AllCity", "All City"),
                statusText = r.StatusText ?? string.Empty,
                modVersion = Mod.setting?.ModVersion ?? "1.0.1"
            };
            m_ReportJson?.Update(JsonConvert.SerializeObject(payload));
        }

        private void UpdateDistrictsList()
        {
            var list = new List<object>
            {
                new { id = 0, name = ModLocalization.Translate("AutoMailBoxes.District.AllCity", "All City") }
            };

            var districts = new List<(int id, string name)>();
            bool selectedExists = m_SelectedDistrict == null || m_SelectedDistrict.value == 0;

            if (!m_DistrictQuery.IsEmptyIgnoreFilter)
            {
                using var entities = m_DistrictQuery.ToEntityArray(Allocator.Temp);
                var nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity e = entities[i];
                    string name = nameSystem?.GetRenderedLabelName(e);
                    if (string.IsNullOrWhiteSpace(name))
                        name = $"District {e.Index}";

                    districts.Add((e.Index, name));
                    if (m_SelectedDistrict != null && e.Index == m_SelectedDistrict.value)
                        selectedExists = true;
                }
            }

            districts.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.CurrentCultureIgnoreCase));
            for (int i = 0; i < districts.Count; i++)
                list.Add(new { id = districts[i].id, name = districts[i].name });

            if (!selectedExists)
                m_SelectedDistrict?.Update(0);

            m_DistrictsList?.Update(JsonConvert.SerializeObject(list));
        }

        private void UpdateModelOptions()
        {
            m_LastPrefabVersion = Setting.DiscoveredPrefabVersion;
            var options = new List<object>();

            for (int i = 0; i < Setting.DiscoveredPrefabs.Count; i++)
            {
                var p = Setting.DiscoveredPrefabs[i];
                options.Add(new
                {
                    name = p.Name,
                    title = p.Title,
                    icon = p.Icon,
                    range = (int)Math.Round(p.Range),
                    mailCapacity = p.MailCapacity
                });
            }

            m_ModelOptions?.Update(JsonConvert.SerializeObject(options));
        }
    }
}
