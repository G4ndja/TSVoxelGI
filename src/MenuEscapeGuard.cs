using System;
using BepInEx.Logging;
using HarmonyLib;

namespace TSVoxelGI
{
    /// <summary>Esc closes the window of the mod. Without this it also opens the game menu.</summary>
    internal sealed class MenuEscapeGuard : IDisposable
    {
        private static Func<bool> _windowIsOpen;
        private readonly Harmony _harmony = new Harmony(GiPlugin.PluginGuid + ".escape");

        public MenuEscapeGuard(Func<bool> windowIsOpen, ManualLogSource log)
        {
            _windowIsOpen = windowIsOpen;
            try
            {
                var handler = AccessTools.Method(typeof(BoardToolManager), "ControllerManager_OnEscapePress")
                    ?? throw new MissingMethodException("BoardToolManager.ControllerManager_OnEscapePress");
                _harmony.Patch(handler, new HarmonyMethod(typeof(MenuEscapeGuard), nameof(LetGameSeeEscape)));
            }
            catch (Exception ex) { log.LogWarning($"Esc will also open the game menu. {ex.Message}"); }
        }

        private static bool LetGameSeeEscape() => _windowIsOpen?.Invoke() != true || GUIManager.MainMenuIsOpen || GameSettings.IsOpen;

        public void Dispose()
        {
            _windowIsOpen = null;
            _harmony.UnpatchSelf();
        }
    }
}
