using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;

namespace AutoMailBoxes
{
    /// <summary>
    /// Entry point for the Auto Mail Boxes mod. Registers settings, localization, and ECS systems.
    /// </summary>
    public class Mod : IMod
    {
        public static readonly ILog log = LogManager.GetLogger($"{nameof(AutoMailBoxes)}.{nameof(Mod)}").SetShowsErrorsInUI(false);
        public static Setting setting { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info(nameof(OnLoad));

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                log.Info($"Current mod asset at {asset.path}");

            setting = new Setting(this);
            setting.RegisterInOptionsUI();
            ModLocalization.RegisterAll(setting);
            AssetDatabase.global.LoadSettings(nameof(AutoMailBoxes), setting, new Setting(this));

            updateSystem.UpdateBefore<AutoMailBoxSystem, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateAt<AutoMailBoxesUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<MailPreviewOverlaySystem>(SystemUpdatePhase.Rendering);

            log.Info("AutoMailBoxes loaded.");
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));
            if (setting != null)
            {
                setting.UnregisterInOptionsUI();
                setting = null;
            }
        }
    }
}
