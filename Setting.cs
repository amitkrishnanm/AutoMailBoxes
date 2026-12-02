using System;
using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;
using Game.UI;

namespace AutoMailBoxes
{
    [FileLocation(nameof(AutoMailBoxes))]
    [SettingsUIGroupOrder(kAutomationGroup, kCoverageGroup, kInfoGroup)]
    [SettingsUIShowGroupName(kAutomationGroup, kCoverageGroup, kInfoGroup)]
    public class Setting : ModSetting
    {
        public const string kSection = "Main";
        public const string kAutomationGroup = "Automation";
        public const string kCoverageGroup = "Coverage";
        public const string kInfoGroup = "Info";

        public Setting(IMod mod) : base(mod)
        {
        }

        [SettingsUISection(kSection, kAutomationGroup)]
        public bool AutoPlaceEnabled { get; set; } = true;

        [SettingsUISection(kSection, kAutomationGroup)]
        [SettingsUISlider(min = 5, max = 120, step = 5, scalarMultiplier = 1, unit = Unit.kInteger)]
        public int AutoCheckIntervalMinutes { get; set; } = 30;

        [SettingsUISection(kSection, kAutomationGroup)]
        [SettingsUIButton]
        public bool PlaceNowButton
        {
            set => AutoMailBoxSystem.RequestImmediatePlaceFromOptions();
        }

        [SettingsUISection(kSection, kAutomationGroup)]
        public bool OnlyRoadsWithBuildings { get; set; } = false;

        [SettingsUISection(kSection, kCoverageGroup)]
        [SettingsUISlider(min = 0, max = 100, step = 5, scalarMultiplier = 1, unit = Unit.kPercentage)]
        public int CoverageThresholdPercent { get; set; } = 50;

        [SettingsUISection(kSection, kCoverageGroup)]
        [SettingsUISlider(min = 100, max = 900, step = 10, scalarMultiplier = 1, unit = Unit.kLength)]
        public int EffectiveCoverageRadius { get; set; } = 500;

        [SettingsUISection(kSection, kCoverageGroup)]
        [SettingsUISlider(min = 100, max = 500, step = 10, scalarMultiplier = 1, unit = Unit.kLength)]
        public int MinMailboxSpacing { get; set; } = 300;

        [SettingsUISection(kSection, kInfoGroup)]
        [SettingsUIMultilineText]
        public string HowToUse => string.Empty;

        [SettingsUISection(kSection, kInfoGroup)]
        public string ModVersion => "1.0.0";

        [SettingsUIHidden]
        public string SelectedMailboxPrefab { get; set; } = string.Empty;

        [SettingsUIHidden]
        public bool ShowOverlay { get; set; } = true;

        public struct MailboxPrefabOption
        {
            public string Name;
            public string Title;
            public string Icon;
            public float Range;
            public float Capacity;
            public int MailCapacity;
        }

        public static readonly List<MailboxPrefabOption> DiscoveredPrefabs = new List<MailboxPrefabOption>();
        public static int DiscoveredPrefabVersion = 1;

        public override void SetDefaults()
        {
            AutoPlaceEnabled = true;
            AutoCheckIntervalMinutes = 30;
            OnlyRoadsWithBuildings = false;
            CoverageThresholdPercent = 50;
            EffectiveCoverageRadius = 500;
            MinMailboxSpacing = 300;
            SelectedMailboxPrefab = string.Empty;
            ShowOverlay = true;
        }
    }
}
