using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.UI;
using UnityEngine;
using UnityEngine.UI;

namespace MissionSaveState;

internal static class PauseAndExitPatches
{
    private static readonly ConditionalWeakTable<LeaderboardMenu, PauseButtons> Buttons =
        new ConditionalWeakTable<LeaderboardMenu, PauseButtons>();

    [HarmonyPatch(typeof(LeaderboardMenu), nameof(LeaderboardMenu.Open))]
    private static class OpenPause
    {
        private static void Postfix(LeaderboardMenu __instance, MenuMode mode)
        {
            Button save = null;
            Button load = null;
            Button quickLoad = null;
            try
            {
                bool resumeMode = mode == MenuMode.Leaderboard;
                if (!Buttons.TryGetValue(__instance, out var binding) && resumeMode)
                {
                    var primary = (Button)AccessTools.DeclaredField(typeof(LeaderboardMenu), "primaryActionButton")
                        .GetValue(__instance);
                    int index = primary.transform.GetSiblingIndex() + 1;
                    save = SaveMenuPatches.Clone(primary, "Save Mission", index,
                        () => SavesWindow.Open(save: true));
                    load = SaveMenuPatches.Clone(primary, "Load Save", index + 1,
                        () => SavesWindow.Open(save: false));
                    quickLoad = SaveMenuPatches.Clone(primary, "Quick Load", index + 2,
                        () => Plugin.Instance?.RequestQuickLoad());
                    binding = new PauseButtons(primary, save, load, quickLoad);
                    Buttons.Add(__instance, binding);
                    save = load = quickLoad = null;
                }
                if (binding != null)
                {
                    binding.ResumeMode = resumeMode;
                    binding.Refresh();
                }
            }
            catch (Exception ex)
            {
                if (save != null)
                    UnityEngine.Object.Destroy(save.gameObject);
                if (load != null)
                    UnityEngine.Object.Destroy(load.gameObject);
                if (quickLoad != null)
                    UnityEngine.Object.Destroy(quickLoad.gameObject);
                RestorePatches.Log?.LogWarning($"Could not add save and quick-load buttons to the pause menu: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(LeaderboardMenu), "Update")]
    private static class RefreshPause
    {
        private static void Postfix(LeaderboardMenu __instance)
        {
            if (!Buttons.TryGetValue(__instance, out var binding) || !binding.ResumeMode)
                return;
            try
            {
                binding.Refresh();
            }
            catch (Exception ex)
            {
                binding.ResumeMode = false;
                RestorePatches.Log?.LogWarning($"Could not update save and quick-load buttons in the pause menu: {ex}");
                CampaignProgress.Try(RestorePatches.Log, "hide the unavailable pause buttons", binding.Refresh);
            }
        }
    }

    private sealed class PauseButtons
    {
        private readonly Button save;
        private readonly SaveMenuPatches.MenuButtons buttons;
        private int appliedRevision = -1;
        private bool showSave;
        private bool showQuickLoad;
        internal bool ResumeMode;

        internal PauseButtons(Button primary, Button save, Button load, Button quickLoad)
        {
            this.save = save;
            buttons = new SaveMenuPatches.MenuButtons(primary, save, load, quickLoad);
        }

        internal void Refresh()
        {
            var plugin = Plugin.Instance;
            int revision = plugin?.PauseMenuSettingsRevision ?? 0;
            if (appliedRevision != revision)
            {
                appliedRevision = revision;
                showSave = plugin?.ShowPauseSaveButton ?? true;
                showQuickLoad = plugin?.ShowPauseQuickLoadButton ?? true;
            }
            buttons.SetVisible(ResumeMode && showSave && plugin?.CanOfferSave() == true,
                ResumeMode && plugin?.CanOfferLoad() == true,
                ResumeMode && showQuickLoad && plugin?.CanOfferQuickLoad() == true);
            save.interactable = plugin?.SaveInProgress != true;
        }
    }

    // The game's own question about other players comes first, the warning after it.
    [HarmonyPatch(typeof(QuitMissionButton), "onClick")]
    private static class AskBeforeQuit
    {
        private static bool Prefix(QuitMissionButton __instance, bool ___quitting, bool ___confirmSafetyIfOtherPlayers,
            GameObject ___confirmLeavePanel) =>
            ___quitting
            || (___confirmSafetyIfOtherPlayers && NetworkManagerNuclearOption.HasOtherPlayers(out _) && !___confirmLeavePanel.activeSelf)
            || MayExit(__instance);
    }

    [HarmonyPatch(typeof(RestartMissionButton), "onClick")]
    private static class AskBeforeRestart
    {
        private static bool Prefix(RestartMissionButton __instance) => MayExit(__instance);
    }

    // When the player decides to leave, the button is pressed again and passes.
    private static bool MayExit(MonoBehaviour button) =>
        Plugin.Instance?.MayExit(() => AccessTools.DeclaredMethod(button.GetType(), "onClick").Invoke(button, null)) != false;

    // Esc and other keys belong to the window while it is open, also the press that closes it.
    [HarmonyPatch]
    private static class KeysBelongToWindow
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(GameplayUI), nameof(GameplayUI.Update));
            yield return AccessTools.DeclaredMethod(typeof(AircraftSelectionMenu), "Update");
            yield return AccessTools.DeclaredMethod(typeof(CameraControlUI), nameof(CameraControlUI.Update));
            yield return AccessTools.DeclaredMethod(typeof(CameraChaseState), nameof(CameraChaseState.CheckInput));
        }

        private static bool Prefix() => !SavesWindow.BlocksGame;
    }

    [HarmonyPatch]
    private static class BeforeExit
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(QuitMissionButton), "QuitGame");
            yield return AccessTools.DeclaredMethod(typeof(QuitMissionButton), "HostQuit");
            // RestartMission also comes through StopAsync, after validating the mission it will reload.
            yield return AccessTools.DeclaredMethod(typeof(NetworkManagerNuclearOption), nameof(NetworkManagerNuclearOption.StopAsync));
        }

        private static void Prefix() => Plugin.Instance?.SaveBeforeExit();
    }
}
