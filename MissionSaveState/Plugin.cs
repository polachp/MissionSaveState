using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

namespace MissionSaveState;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public sealed partial class Plugin : BaseUnityPlugin
{
    // Written into saves. The suffix tells this fork from an upstream release with the same number.
    internal const string SaveModVersion = MyPluginInfo.PLUGIN_VERSION + "-polachp";

    internal static Plugin Instance { get; private set; }
    private ManualLogSource log;
    private PluginHost host;
    private bool applicationQuitting;
    private bool hostLossLogged;
    private bool managerLossLogged;
    private ConfigEntry<KeyboardShortcut> saveShortcut;
    private ConfigEntry<bool> saveOnExit;
    private ConfigEntry<bool> playSaveSound;
    private ConfigEntry<int> maxSaves;
    private ConfigEntry<bool> showContinueButton;
    private ConfigEntry<bool> showLoadSaveButton;
    private ConfigEntry<bool> showPauseSaveButton;
    private ConfigEntry<bool> showPauseQuickLoadButton;
    private ConfigEntry<bool> restoreCameraView;
    private int mainMenuSettingsRevision;
    private int pauseMenuSettingsRevision;
    private SaveFeedback feedback;
    private Task<TimeSpan> pendingWrite;
    private Action<TimeSpan> pendingSucceeded;
    private Action<string> pendingDone;
    private Mission exitAttempt; // leaving it is decided, no more questions and saves
    private float exitAttemptAt;
    private Mission trackedMission;
    private float safeAt; // the last save of the tracked mission, or its start
    private bool savedSinceStart;
    private bool saving;
    private float nextSaveAt;

    private void Awake()
    {
        log = Logger;
        // Sections and keys stay as they are, so saved values stay too. F1 shows the names given to InF1.
        saveShortcut = Config.Bind("General", "SaveShortcut", new KeyboardShortcut(KeyCode.F10), InF1("Saving", "Quick save key",
            "Saves the running mission at once, without a window. The save is a quick save with an automatic name."));
        maxSaves = Config.Bind("General", "MaxSaves", 10, InF1("Saving", "Quick saves to keep",
            "The newest quick saves that stay. Older quick saves are deleted after the next quick save. "
            + "The newest save of every mission stays, even over this number. "
            + "Saves you named or renamed and saves from older versions are never deleted. 0 keeps all.",
            new AcceptableValueRange<int>(0, 999)));
        saveOnExit = Config.Bind("General", "SaveOnExit", false, InF1("Saving", "Quick save when leaving",
            "Makes a quick save when you leave or restart an ongoing mission or close the game. "
            + "Off: the game asks first if you have not saved in the last 30 seconds."));
        playSaveSound = Config.Bind("General", "PlaySaveSound", true, InF1("Saving", "Sound after saving",
            "Plays the game's rank-up chime when a save is written."));
        quickLoadShortcut = Config.Bind("General", "QuickLoadShortcut", new KeyboardShortcut(KeyCode.F9), InF1("Loading", "Quick load key",
            "Loads the newest save of the running mission, whatever its name is."));
        confirmQuickLoad = Config.Bind("General", "ConfirmQuickLoad", false, InF1("Loading", "Ask before quick load",
            "Quick load needs a second press within three seconds."));
        restoreCameraView = Config.Bind("General", "RestoreCameraView", true, InF1("Loading", "Restore the camera view",
            "Puts back your cockpit or outside view when your saved aircraft appears."));
        showContinueButton = Config.Bind("Main Menu", "ShowContinueButton", true, InF1("Buttons in the main menu", "Continue",
            "Shows the button that loads your newest save."));
        showLoadSaveButton = Config.Bind("Main Menu", "ShowLoadSaveButton", true, InF1("Buttons in the main menu", "Load Save",
            "Shows the button that opens the list of saves."));
        showPauseSaveButton = Config.Bind("Pause Menu", "ShowSaveButton", true, InF1("Buttons in the pause menu", "Save",
            "Shows the button that saves under a name of your choice. The quick save key works without it."));
        showPauseQuickLoadButton = Config.Bind("Pause Menu", "ShowQuickLoadButton", true, InF1("Buttons in the pause menu", "Quick Load",
            "Shows the button that loads the newest save of the running mission. The quick load key works without it."));
        showContinueButton.SettingChanged += MainMenuSettingChanged;
        showLoadSaveButton.SettingChanged += MainMenuSettingChanged;
        showPauseSaveButton.SettingChanged += PauseMenuSettingChanged;
        showPauseQuickLoadButton.SettingChanged += PauseMenuSettingChanged;
        Instance = this;
        RestorePatches.Log = log;
        EnsureHost();
        new Harmony(MyPluginInfo.PLUGIN_GUID).PatchAll();
        Application.wantsToQuit += BeforeApplicationQuit;
        Application.quitting += Shutdown;
        log.LogInfo($"NO_BetterMissionSaveState {MyPluginInfo.PLUGIN_VERSION} beta loaded.");
        log.LogInfo("Running from a persistent host object.");
    }

    private static int inF1Order;

    private static ConfigDescription InF1(string category, string name, string tooltip, AcceptableValueBase values = null) =>
        new ConfigDescription(tooltip, values,
            new ConfigurationManagerAttributes { Category = category, DispName = name, Order = --inF1Order });

    internal void HostUpdate()
    {
        if (applicationQuitting)
            return;
        // Leaving can still fail, for example when the mission to restart cannot be read.
        if (exitAttempt != null && (!ReferenceEquals(exitAttempt, MissionManager.CurrentMission)
            || Time.realtimeSinceStartup > exitAttemptAt + 10f))
            exitAttempt = null;
        TrackMission();
        if (quickLoadConfirmation is { } confirmation && (Time.realtimeSinceStartup >= confirmation.ExpiresAt
            || !ReferenceEquals(confirmation.Source, MissionManager.CurrentMission)))
            quickLoadConfirmation = null;
        CampaignRestorePatches.WarnPendingAmmo();
        UnitContinuityPatches.WarnPending();
        if (pendingWrite?.IsCompleted == true)
            CompleteWrite();
        SavesWindow.Tick();
        if (SavesWindow.BlocksGame)
            return;
        if (saveShortcut.Value.IsDown())
            RequestSave();
        if (quickLoadShortcut.Value.IsDown())
            RequestQuickLoad();
    }

    internal void HostOnGUI()
    {
        if (!applicationQuitting)
            feedback?.Draw();
    }

    private void OnDestroy()
    {
        if (!applicationQuitting && !managerLossLogged)
        {
            managerLossLogged = true;
            log?.LogInfo("BepInEx manager object was destroyed; NO_BetterMissionSaveState keeps running.");
        }
    }

    internal void EnsureHost()
    {
        if (applicationQuitting || host != null)
            return;
        var hostObject = new GameObject("MissionSaveState.Host");
        try
        {
            UnityEngine.Object.DontDestroyOnLoad(hostObject);
            hostObject.hideFlags = HideFlags.HideAndDontSave;
            var createdHost = hostObject.AddComponent<PluginHost>();
            createdHost.Initialize(this);
            feedback = new SaveFeedback(hostObject, log);
            host = createdHost;
        }
        catch
        {
            UnityEngine.Object.Destroy(hostObject);
            throw;
        }
    }

    internal void HostDestroyed(PluginHost destroyedHost)
    {
        if (!ReferenceEquals(host, destroyedHost))
            return;
        host = null;
        if (!applicationQuitting && !hostLossLogged)
        {
            hostLossLogged = true;
            log.LogWarning("The persistent NO_BetterMissionSaveState host was destroyed. It will be recreated on the main menu.");
        }
    }

    internal void Shutdown()
    {
        if (applicationQuitting)
            return;
        applicationQuitting = true;
        Application.wantsToQuit -= BeforeApplicationQuit;
        Application.quitting -= Shutdown;
        if (showContinueButton != null)
            showContinueButton.SettingChanged -= MainMenuSettingChanged;
        if (showLoadSaveButton != null)
            showLoadSaveButton.SettingChanged -= MainMenuSettingChanged;
        if (showPauseSaveButton != null)
            showPauseSaveButton.SettingChanged -= PauseMenuSettingChanged;
        if (showPauseQuickLoadButton != null)
            showPauseQuickLoadButton.SettingChanged -= PauseMenuSettingChanged;
        if (ReferenceEquals(Instance, this))
            Instance = null;
    }

    internal bool ShowContinueButton => showContinueButton.Value;
    internal bool ShowLoadSaveButton => showLoadSaveButton.Value;
    internal int MainMenuSettingsRevision => Volatile.Read(ref mainMenuSettingsRevision);
    internal bool ShowPauseSaveButton => showPauseSaveButton.Value;
    internal bool ShowPauseQuickLoadButton => showPauseQuickLoadButton.Value;
    internal int PauseMenuSettingsRevision => Volatile.Read(ref pauseMenuSettingsRevision);
    internal bool RestoreCameraView => restoreCameraView.Value;

    private void MainMenuSettingChanged(object sender, EventArgs args) =>
        Interlocked.Increment(ref mainMenuSettingsRevision);

    private void PauseMenuSettingChanged(object sender, EventArgs args) =>
        Interlocked.Increment(ref pauseMenuSettingsRevision);

    private static string UnavailableReason()
    {
        if (NetworkManagerNuclearOption.IsLoadingScene)
            return "Wait until the mission finishes loading.";
        var mode = GameManager.gameState;
        if (mode != GameState.SinglePlayer && mode != GameState.Multiplayer)
            return "No mission is running.";
        if (mode == GameState.Multiplayer && NetworkManagerNuclearOption.IsLoaded
            && !NetworkManagerNuclearOption.i.Server.Active)
            return "Only the multiplayer host can save.";
        if (GameManager.gameResolution != GameResolution.Ongoing)
            return "The mission has ended.";
        if (MissionManager.CurrentMission == null || !MissionManager.IsRunning || MissionManager.Runner == null)
            return "No mission is running.";
        var manager = NetworkSceneSingleton<MissionManager>.i;
        if (GameManager.IsHeadless || manager == null || !manager.IsServer || !manager.IsHost
            || !NetworkManagerNuclearOption.IsLoaded || !NetworkManagerNuclearOption.i.Server.Active)
            return "Saving requires single-player or the multiplayer host.";
        return null;
    }

    internal bool CanOfferSave() => !quickLoadInProgress && !ReferenceEquals(exitAttempt, MissionManager.CurrentMission)
        && UnavailableReason() == null;
    internal bool SaveInProgress => saving;

    internal void Notify(string text) => feedback.Show(text, overlay: true);
    internal void SavesChanged() => Interlocked.Increment(ref mainMenuSettingsRevision);

    private void TrackMission()
    {
        var mission = MissionManager.CurrentMission;
        if (ReferenceEquals(mission, trackedMission) && MissionManager.IsRunning && !NetworkManagerNuclearOption.IsLoadingScene)
            return;
        trackedMission = mission;
        safeAt = Time.realtimeSinceStartup;
        savedSinceStart = false;
    }

    // The save key: a quick save.
    internal void RequestSave()
    {
        if (saving || Time.realtimeSinceStartup < nextSaveAt)
            return;
        nextSaveAt = Time.realtimeSinceStartup + 2f;
        string reason = Save(SaveInfo.Quick);
        if (reason != null)
            feedback.Show(reason);
    }

    // Returns why it cannot start, or null. done gets the reason of a later failure, or null.
    internal string Save(string kind, string name = null, SaveInfo overwrite = null, Action<string> done = null)
    {
        try
        {
            string reason = saving ? "Wait for the current save to finish." : UnavailableReason();
            if (reason == null && (quickLoadInProgress || ReferenceEquals(exitAttempt, MissionManager.CurrentMission)))
                reason = "The mission is closing.";
            if (reason != null)
            {
                log.LogInfo($"Mission save unavailable: {reason}");
                return reason;
            }

            saving = true;
            float started = Time.realtimeSinceStartup;
            var timer = Stopwatch.StartNew();
            var mission = MissionManager.CurrentMission;
            var save = new Snapshot(log, mission).Prepare(timer, kind, name);
            int limit = maxSaves.Value;
            string needed = NeededSave(mission);
            pendingWrite = Task.Run(() => WriteSave(save, kind, overwrite, limit, needed));
            pendingSucceeded = disk => Succeeded(mission, save, overwrite, started, timer, disk, autosave: false);
            pendingDone = done;
            return null;
        }
        catch (Exception ex)
        {
            saving = false;
            return Failed(ex, "Save");
        }
    }

    // Folder of the save the mission runs from.
    internal static string LoadedSave(Mission mission) =>
        mission?.LoadKey is MissionKey key && key.Group == SavesGroup.Instance ? key.Key : null;

    // The same, but only while Restart Mission would load it, because the original mission is not found.
    internal static string NeededSave(Mission mission) =>
        LoadedSave(mission) is { } save && RestartMissionButton.RestartAllowed() && !RestartOriginal.IsFound(mission) ? save : null;

    // Runs outside the main thread too.
    private TimeSpan WriteSave(PreparedSave save, string kind, SaveInfo overwrite, int limit, string needed)
    {
        var elapsed = SaveStore.Write(save, overwrite, log.LogWarning);
        if (kind == SaveInfo.Quick)
        {
            try
            {
                SaveStore.Prune(Path.GetDirectoryName(save.Folder), limit, new[] { Path.GetFileName(save.Folder), needed },
                    log.LogInfo, log.LogWarning);
            }
            catch (Exception ex)
            {
                log.LogWarning($"Could not prune old quick saves: {ex.Message}");
            }
        }
        return elapsed;
    }

    // The worker only touches disk. Waiting here cannot depend on Unity's player loop.
    private string SaveNow(string action, string kind)
    {
        saving = true;
        try
        {
            float started = Time.realtimeSinceStartup;
            var timer = Stopwatch.StartNew();
            var mission = MissionManager.CurrentMission;
            var save = new Snapshot(log, mission).Prepare(timer, kind);
            var disk = WriteSave(save, kind, null, maxSaves.Value, NeededSave(mission));
            Succeeded(mission, save, null, started, timer, disk, autosave: true);
            return null;
        }
        catch (Exception ex)
        {
            return Failed(ex, action, overlay: true);
        }
        finally
        {
            saving = false;
        }
    }

    private void Leave(Mission mission)
    {
        exitAttempt = mission;
        exitAttemptAt = Time.realtimeSinceStartup;
    }

    internal void SaveBeforeExit()
    {
        // Quit buttons, network shutdown and application exit all come through this method.
        if (quickLoadInProgress)
            return;
        try
        {
            if (pendingWrite != null)
                CompleteWrite();
            if (!saveOnExit.Value || saving || UnavailableReason() != null)
                return;

            var mission = MissionManager.CurrentMission;
            if (ReferenceEquals(exitAttempt, mission))
                return;
            Leave(mission);
            SaveNow("Save on exit", SaveInfo.Quick);
        }
        catch (Exception ex)
        {
            Failed(ex, "Save on exit", overlay: true);
        }
    }

    // Asked when the player wants to leave the mission. False: the warning is open and calls exit when the player decides so.
    internal bool MayExit(Action exit)
    {
        try
        {
            if (quickLoadInProgress || GameManager.IsPlayingFromEditor)
                return true;
            if (pendingWrite != null)
                CompleteWrite();
            var mission = MissionManager.CurrentMission;
            if (ReferenceEquals(exitAttempt, mission) || saving || UnavailableReason() != null)
                return true;

            string problem = null;
            float age = Time.realtimeSinceStartup - safeAt;
            if (saveOnExit.Value)
            {
                problem = SaveNow("Save on exit", SaveInfo.Quick);
                if (problem == null)
                {
                    Leave(mission);
                    return true;
                }
            }
            else if (age <= 30f)
            {
                return true;
            }

            string last = savedSinceStart ? $"Last save: {SaveStore.Ago(age)}."
                : LoadedSave(mission) != null ? $"Not saved since it was loaded {SaveStore.Ago(age)}." : "Never saved.";
            SavesWindow.OpenWarning("Mission not saved. " + last, problem, () =>
            {
                string reason = UnavailableReason() ?? SaveNow("Save before exit", SaveInfo.Named);
                if (reason != null)
                    return reason;
                Leave(mission);
                exit();
                return null;
            }, () =>
            {
                Leave(mission);
                exit();
            });
            return false;
        }
        catch (Exception ex)
        {
            log.LogWarning($"Could not ask before leaving the mission: {ex}");
            return true;
        }
    }

    // Also Alt+F4 and the close button of the window. A second try always closes the game.
    private bool BeforeApplicationQuit()
    {
        if (!SavesWindow.WarningOpen && !MayExit(Application.Quit))
            return false;
        SaveBeforeExit();
        return true;
    }

    private void CompleteWrite()
    {
        string problem = null;
        var done = pendingDone;
        try
        {
            pendingSucceeded(pendingWrite.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            problem = Failed(ex, "Save");
        }
        finally
        {
            pendingWrite = null;
            pendingSucceeded = null;
            pendingDone = null;
            saving = false;
            nextSaveAt = Time.realtimeSinceStartup + 2f;
        }
        done?.Invoke(problem);
    }

    private void Succeeded(Mission mission, PreparedSave save, SaveInfo overwritten, float started, Stopwatch timer, TimeSpan disk, bool autosave)
    {
        if (ReferenceEquals(mission, trackedMission))
        {
            safeAt = started;
            savedSinceStart = true;
        }
        // Without the original mission, Restart Mission must find the save that replaced the one it started from.
        if (overwritten != null && string.Equals(LoadedSave(mission), overwritten.Key, StringComparison.OrdinalIgnoreCase))
            mission.LoadKey = new MissionKey(Path.GetFileName(save.Folder), save.Name, null, SavesGroup.Instance);
        log.LogInfo(save.SidecarSummary);
        log.LogInfo($"Saved '{save.Name}' to '{save.PathToMission}'. " +
            $"{(autosave ? "Save before exit" : "Manual save")} took {timer.Elapsed.TotalMilliseconds:F0} ms " +
            $"(capture {save.CaptureTime.TotalMilliseconds:F0} ms, serialization {save.SerializeTime.TotalMilliseconds:F0} ms, " +
            $"disk {disk.TotalMilliseconds:F0} ms). {save.CaptureSummary}");
        feedback.Show($"Mission saved: {save.Name}", overlay: autosave, sound: playSaveSound.Value);
    }

    private string Failed(Exception ex, string action, bool overlay = false)
    {
        log.LogWarning($"{action} failed: {ex}");
        string reason = ex is UnauthorizedAccessException ? "the save folder is not writable"
            : ex is IOException ? "could not write the save files"
            : "could not capture the mission";
        reason = $"Save failed: {reason}, see LogOutput.log.";
        feedback.Show(reason, overlay);
        return reason;
    }
}

// ConfigurationManager (F1) finds this class by its name.
internal sealed class ConfigurationManagerAttributes
{
    public string Category;
    public string DispName;
    public int? Order;
}
