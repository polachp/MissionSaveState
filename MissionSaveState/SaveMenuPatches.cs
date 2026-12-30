using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using NuclearOption.DedicatedServer;
using NuclearOption.Networking;
using NuclearOption.Networking.Lobbies;
using NuclearOption.SavedMission;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using NuclearOption.SceneLoading;

namespace MissionSaveState;

internal static class SaveMenuPatches
{
    // Tells the buttons of the mod from the game's grey, green, yellow and red ones.
    private static readonly Color ModTint = new Color(0.3f, 0.65f, 1f);

    private sealed class MenuState
    {
        internal MenuButtons Buttons;

        private int appliedRevision = -1;

        internal void Refresh()
        {
            if (Buttons == null)
                return;
            var plugin = Plugin.Instance;
            int revision = plugin?.MainMenuSettingsRevision ?? 0;
            if (appliedRevision == revision)
                return;
            appliedRevision = revision;
            Buttons.SetVisible((plugin?.ShowContinueButton ?? true) && SavesGroup.Newest() != null,
                plugin?.ShowLoadSaveButton ?? true);
        }
    }

    internal sealed class MenuButtons
    {
        private readonly Button anchor;
        private readonly Button[] buttons;
        private readonly Navigation original;
        private readonly bool horizontal;
        private readonly Selectable next;
        private readonly Navigation nextOriginal;
        private readonly bool hasBackLink;
        private bool[] visibility;

        internal MenuButtons(Button anchor, params Button[] buttons)
        {
            this.anchor = anchor;
            this.buttons = buttons;
            original = anchor.navigation;
            horizontal = anchor.transform.parent.GetComponent<HorizontalLayoutGroup>() != null
                || (original.selectOnDown == null && original.selectOnRight != null);
            next = horizontal ? original.selectOnRight : original.selectOnDown;
            if (original.mode == Navigation.Mode.Explicit && next != null && next != anchor)
            {
                nextOriginal = next.navigation;
                hasBackLink = nextOriginal.mode == Navigation.Mode.Explicit
                    && (horizontal ? nextOriginal.selectOnLeft : nextOriginal.selectOnUp) == anchor;
            }
        }

        internal void SetVisible(params bool[] show)
        {
            if (visibility != null && visibility.SequenceEqual(show))
                return;

            var eventSystem = EventSystem.current;
            var selected = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
            for (int i = 0; i < buttons.Length; i++)
                buttons[i].gameObject.SetActive(show[i]);
            var visible = buttons.Where((_, i) => show[i]).ToArray();

            if (original.mode == Navigation.Mode.Explicit)
            {
                for (int i = 0; i < visible.Length; i++)
                    SetLinks(visible[i], original, horizontal, i == 0 ? anchor : visible[i - 1],
                        i + 1 < visible.Length ? visible[i + 1] : next);

                var navigation = original;
                Selectable first = visible.Length > 0 ? visible[0] : next;
                if (horizontal)
                    navigation.selectOnRight = first;
                else
                    navigation.selectOnDown = first;
                anchor.navigation = navigation;
                if (hasBackLink && next != null)
                {
                    var back = nextOriginal;
                    Selectable last = visible.Length > 0 ? visible[visible.Length - 1] : anchor;
                    if (horizontal)
                        back.selectOnLeft = last;
                    else
                        back.selectOnUp = last;
                    next.navigation = back;
                }
            }

            if (buttons.Where((button, i) => !show[i] && selected == button.gameObject).Any())
                (visible.FirstOrDefault() ?? anchor).Select();
            visibility = show;
        }
    }

    private static readonly ConditionalWeakTable<MainMenu, MenuState> Menus =
        new ConditionalWeakTable<MainMenu, MenuState>();
    private static bool migrationAttempted;
    private static bool continuing;
    // A co-op save to host: first the main menu has to be ready, then the multiplayer menu takes it.
    private static MissionKey? hostWhenReady;
    private static (MissionKey Key, float At)? hosting;

    [HarmonyPatch(typeof(MainMenu), "Update")]
    private static class MainMenuUpdate
    {
        private static void Postfix(MainMenu __instance)
        {
            try
            {
                Plugin.Instance?.EnsureHost();
            }
            catch (Exception ex)
            {
                RestorePatches.Log?.LogWarning($"Could not recreate the NO_BetterMissionSaveState host: {ex}");
            }
            if (MainMenu.State != MainMenu.LoadingState.Loaded || GameManager.gameState != GameState.Menu
                || DedicatedServerManager.AutoRun)
                return;

            if (Menus.TryGetValue(__instance, out var existing))
            {
                try
                {
                    existing.Refresh();
                }
                catch (Exception ex)
                {
                    RestorePatches.Log?.LogWarning($"Could not update main-menu save buttons: {ex}");
                }
                if (hostWhenReady is { } key && !NetworkManagerNuclearOption.IsLoadingScene)
                {
                    hostWhenReady = null;
                    Host(__instance, key);
                }
                return;
            }

            var state = new MenuState();
            Menus.Add(__instance, state);
            Button load = null;
            Button resume = null;
            try
            {
                SavesGroup.Register();
                if (!migrationAttempted)
                {
                    migrationAttempted = true;
                    try
                    {
                        SavesGroup.MigrateLegacy();
                    }
                    catch (Exception ex)
                    {
                        RestorePatches.Log?.LogWarning($"Legacy mission save migration could not finish: {ex}");
                    }
                }

                var missions = ReadField<Button>(__instance, "missionsButton");
                int index = missions.transform.GetSiblingIndex();
                resume = Clone(missions, "Continue", index + 1, () => ContinueLatest(__instance));
                load = Clone(missions, "Load Save", index + 2, () =>
                {
                    if (!continuing)
                        SavesWindow.Open(save: false);
                });
                state.Buttons = new MenuButtons(missions, resume, load);
                state.Refresh();
            }
            catch (Exception ex)
            {
                state.Buttons = null;
                if (resume != null)
                    UnityEngine.Object.Destroy(resume.gameObject);
                if (load != null)
                    UnityEngine.Object.Destroy(load.gameObject);
                RestorePatches.Log?.LogWarning($"Could not add save buttons to the main menu: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(MissionPicker), "ConfirmPressed")]
    private static class ConfirmExistingSave
    {
        private static bool Prefix(MissionPicker __instance)
        {
            var key = __instance.Mission?.LoadKey;
            if (!key.HasValue || key.Value.Group != SavesGroup.Instance)
                return true;
            if (SavesGroup.Instance.TryGetFilePath(key.Value, out var path))
            {
                string problem = SaveStore.LoadProblem(Path.GetDirectoryName(path));
                if (problem != null)
                    Plugin.Instance?.Notify(problem);
                return problem == null;
            }
            try
            {
                __instance.SetMissionWithoutNotify(null);
                __instance.SelectMission(default);
                var panel = ReadField<MissionSelectPanel>(__instance, "missionSelect");
                AccessTools.PropertySetter(typeof(MissionSelectPanel), nameof(MissionSelectPanel.SelectedMission))
                    .Invoke(panel, new object[] { default(MissionKey) });
                var activeGroup = ReadField<MissionGroup>(panel, "activeGroup");
                if (activeGroup != null)
                    panel.SetActiveGroup(activeGroup);
            }
            catch (Exception ex)
            {
                RestorePatches.Log?.LogWarning($"Could not refresh the picker after save '{key.Value.Name}' disappeared: {ex}");
            }
            Plugin.Instance?.NotifySaveMissing();
            return false;
        }
    }

    // A double-click in the Saves tab presses the picker's confirm button. The mission editor has no MissionPicker.
    [HarmonyPatch(typeof(MissionSelectListItem), "Awake")]
    private static class DoubleClickInPicker
    {
        private static void Postfix(MissionSelectListItem __instance) =>
            DoubleClick.Add(__instance.Button, () => InSavesTab(__instance) ? __instance.Value.Key.Key : null, () =>
            {
                var picker = __instance.GetComponentInParent<MissionPicker>();
                var confirm = picker != null ? ReadField<Button>(picker, "confirmButton") : null;
                if (confirm != null && confirm.IsInteractable())
                    confirm.onClick.Invoke();
            });

        private static bool InSavesTab(MissionSelectListItem item) =>
            ReadField<MissionGroup>(item.Value.Menu, "activeGroup") == SavesGroup.Instance;
    }

    internal static Button Clone(Button original, string title, int index, UnityEngine.Events.UnityAction action)
    {
        var button = UnityEngine.Object.Instantiate(original, original.transform.parent, false);
        try
        {
            button.name = title;
            button.transform.SetSiblingIndex(index);
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
                label.text = title;
            else
                button.GetComponentInChildren<Text>(true).text = title;

            if (button.image != null)
                button.image.color = ModTint;

            // A fresh event removes the cloned prefab's persistent Missions listener too.
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(action);
            return button;
        }
        catch
        {
            UnityEngine.Object.Destroy(button.gameObject);
            throw;
        }
    }

    internal static void SetLinks(Button button, Navigation navigation, bool horizontal,
        Selectable previous, Selectable next)
    {
        if (horizontal)
        {
            navigation.selectOnLeft = previous;
            navigation.selectOnRight = next;
        }
        else
        {
            navigation.selectOnUp = previous;
            navigation.selectOnDown = next;
        }
        button.navigation = navigation;
    }

    private static void ContinueLatest(MainMenu menu)
    {
        var save = SavesGroup.Newest();
        if (save == null)
            Plugin.Instance?.Notify("No mission saves were found.");
        else if (LoadFromMenu(menu, save) is { } reason)
            SavesWindow.Open(save: false, message: reason, select: save.Key);
    }

    // Returns why it cannot start, or null. A later failure opens the window again with the reason.
    internal static string LoadFromMenu(MainMenu menu, SaveInfo save)
    {
        if (continuing)
            return "The game is already loading a save.";
        string problem = SaveStore.LoadProblem(save.Folder);
        if (problem == null)
            LoadFromMenuAsync(menu, save).Forget();
        return problem;
    }

    private static async UniTask LoadFromMenuAsync(MainMenu menu, SaveInfo save)
    {
        continuing = true;
        var key = SavesGroup.KeyOf(save);
        NetworkManagerNuclearOption network = null;
        bool attemptedHost = false;
        bool started = false;
        string reason = "The game could not start the save. See LogOutput.log.";
        try
        {
            if (!key.TryLoad(out var mission, out var error))
            {
                RestorePatches.Log?.LogWarning($"Could not read save '{key.Name}': {error}");
                reason = ShortReason(error, "The save could not be read.");
            }
            else
            {
                network = NetworkManagerNuclearOption.i;

                MissionTag.AddAutoTags(mission);
                if (network.Server.Active || network.Client.Active)
                {
                    reason = "The game is already starting or running a session.";
                }
                else if (save.Coop || !mission.missionSettings.Tags.Contains(MissionTag.SinglePlayer))
                {
                    started = true;
                    Host(menu, key);
                    return;
                }
                else
                {
                    PlayerSettings.LoadPrefs();
                    RecentGroup.AddRecent(key);
                    MissionManager.SetMission(mission, checkIfSame: false);
                    RestorePatches.Log?.LogInfo($"Continuing mission save '{key.Name}'.");
                    attemptedHost = true;
                    // Let native startup resolve default maps and validate the resolved key before falling back.
                    await network.StartHostAsync(new HostOptions(SocketType.Offline, GameState.SinglePlayer, mission.MapKey));
                    if (network.Server.Active)
                    {
                        started = true;
                        return;
                    }
                }
                RestorePatches.Log?.LogWarning($"Could not continue mission save '{key.Name}': {reason}");
            }
        }
        catch (Exception ex)
        {
            RestorePatches.Log?.LogWarning($"Could not continue mission save '{key.Name}': {ex}");
            reason = ShortReason(ex.GetBaseException().Message, "The game could not start the save.");
        }
        finally
        {
            // Keep the launch locked through the native transition and any fallback.
            try
            {
                if (!started)
                    await OpenAfterFailure(key, attemptedHost ? network : null, reason);
            }
            finally
            {
                continuing = false;
            }
        }
    }

    internal static void HostFromMainMenu(MissionKey key) => hostWhenReady = key;

    // Opens the multiplayer menu. Without Steam the game shows its own message and stays here.
    private static void Host(MainMenu menu, MissionKey key)
    {
        hosting = (key, Time.realtimeSinceStartup);
        menu.SelectMultiplayer();
    }

    [HarmonyPatch(typeof(LobbyList), "Start")]
    private static class OpenCreateLobby
    {
        private static void Postfix(LobbyList __instance)
        {
            var request = hosting;
            hosting = null;
            if (!(request is { } wanted) || Time.realtimeSinceStartup > wanted.At + 30f)
                return;
            try
            {
                if (!wanted.Key.TryLoad(out var mission, out var error))
                    throw new InvalidOperationException(ShortReason(error, "The save could not be read."));
                // The lobby shows this name to other players.
                mission.Name = SavesGroup.TitleOf(mission);
                MissionTag.AddAutoTags(mission);
                var modal = ReadField<CreateLobbyModal>(__instance, "createLobbyModal");
                modal.Show(__instance);
                AccessTools.DeclaredMethod(typeof(CreateLobbyModal), "OnMissionConfirmed").Invoke(modal, new object[] { mission });
                RecentGroup.AddRecent(wanted.Key);
                RestorePatches.Log?.LogInfo($"Selected save '{wanted.Key.Name}' for a new lobby.");
            }
            catch (Exception ex)
            {
                RestorePatches.Log?.LogWarning($"Could not select save '{wanted.Key.Name}' for a new lobby: {ex}");
                Plugin.Instance?.Notify("Choose Create Lobby and pick the save in the Saves tab.");
            }
        }
    }

    internal static string ShortReason(string detail, string fallback)
    {
        var line = detail?.Split('\r', '\n').FirstOrDefault()?.Trim();
        return string.IsNullOrEmpty(line) || line.Length > 140 ? fallback + " See LogOutput.log." : line;
    }

    private static async UniTask OpenAfterFailure(MissionKey key, NetworkManagerNuclearOption network, string reason)
    {
        try
        {
            if (network != null)
            {
                if (network.Server.Active || network.Client.Active)
                    await network.StopAsync(setDisconnectReason: false);
                // A native map-load failure stops the server and begins a main-menu transition.
                float deadline = Time.realtimeSinceStartup + 10f;
                while ((GameManager.gameState != GameState.Menu || NetworkManagerNuclearOption.IsLoadingScene
                        || SceneManager.GetActiveScene().path != MapLoader.i.MainMenu)
                    && Time.realtimeSinceStartup < deadline)
                    await UniTask.NextFrame();
            }
            if (GameManager.gameState == GameState.Menu && !NetworkManagerNuclearOption.IsLoadingScene
                && UnityEngine.Object.FindFirstObjectByType<MainMenu>() != null)
                SavesWindow.Open(save: false, message: reason, select: key.Key);
            else
                Plugin.Instance?.Notify($"Could not load the save: {reason}");
        }
        catch (Exception ex)
        {
            RestorePatches.Log?.LogWarning($"Could not return to the list of saves: {ex}");
            Plugin.Instance?.Notify($"Could not load the save: {reason}");
        }
    }

    [HarmonyPatch(typeof(MissionSaveLoad), nameof(MissionSaveLoad.TryGetObjectiveGraphLayoutPath))]
    private static class SaveGraphPath
    {
        private static bool Prefix(ref MissionKey key, ref string path, ref bool __result)
        {
            if (key.Group != SavesGroup.Instance)
                return true;
            try
            {
                if (SavesGroup.Instance.TryGetFilePath(key, out var json))
                {
                    path = Path.Combine(Path.GetDirectoryName(json), "objective-graph.layout.json");
                    __result = true;
                    return false;
                }
            }
            catch (Exception ex)
            {
                RestorePatches.Log?.LogWarning($"Could not locate the saved objective graph for '{key.Key}': {ex}");
            }
            return true;
        }
    }

    internal static T ReadField<T>(object instance, string name) =>
        (T)AccessTools.Field(instance.GetType(), name).GetValue(instance);
}
