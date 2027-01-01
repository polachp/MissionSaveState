using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using NuclearOption.BuildScripts;
using NuclearOption.SavedMission;

namespace MissionSaveState;

// Restart Mission starts the original mission from the beginning, also when the mission runs from a save.
internal static class RestartOriginal
{
    private static readonly ConditionalWeakTable<Mission, StrongBox<bool>> Found = new ConditionalWeakTable<Mission, StrongBox<bool>>();

    // The mission for the restart that is starting now.
    private static Mission original;

    // Looked up once per mission, because it lists all missions of the game.
    internal static bool IsFound(Mission mission) =>
        Found.GetValue(mission, _ => new StrongBox<bool>(Applies(mission) && Find(mission, out string _).HasValue)).Value;

    // Hosted auto-start and a mission played from the editor restart as the game does it.
    private static bool Applies(Mission mission) => mission != null && GameManager.gameState == GameState.SinglePlayer
        && !GameManager.IsPlayingFromEditor && !CommandLineArgParser.IsAutoStart
        && (Plugin.LoadedSave(mission) != null || RestorePatches.StateFor(mission) != null);

    // Null with the reason for the player when there is not exactly one.
    private static MissionKey? Find(Mission mission, out string problem)
    {
        string title = SavesGroup.TitleOf(mission);
        problem = $"The original mission '{title}' was not found.";
        try
        {
            var origin = SavesGroup.OriginOf(mission);
            var keys = MissionGroup.AllGroups.SelectMany(group => group.GetMissions())
                .Where(key => SaveStore.IsOriginal(origin, key.Group.Name, key.Name, key.WorkshopId?.m_PublishedFileId) && IsMission(key))
                .ToList();
            if (keys.Count == 1)
                return keys[0];
            if (keys.Count > 1)
                problem = $"There are {keys.Count} missions named '{title}'.";
        }
        catch (Exception ex)
        {
            SavesGroup.Warn($"Could not look for the original mission '{title}': {ex}");
        }
        return null;
    }

    // The User group lists every folder, also an empty one and a save of an old version.
    private static bool IsMission(MissionKey key) => key.Group != MissionGroup.User
        || (File.Exists(MissionGroup.UserGroup.GetJsonPath(key.Key))
            && !File.Exists(Path.Combine(MissionGroup.UserGroup.GetFolder(key.Key), SaveState.FileName)));

    [HarmonyPatch(typeof(MissionManager), "RestartMissionInner")]
    private static class Restart
    {
        private static void Prefix(out string __state)
        {
            __state = null;
            original = null;
            var mission = MissionManager.CurrentMission;
            try
            {
                if (!Applies(mission))
                    return;
                if (Find(mission, out string problem) is { } key)
                {
                    if (key.TryLoad(out var loaded, out string error))
                    {
                        original = loaded;
                        RestorePatches.Log?.LogInfo($"Restart Mission starts the original mission {key}.");
                        return;
                    }
                    SavesGroup.Warn($"Could not read the original mission {key}: {error}");
                    problem = $"The original mission '{key.Name}' could not be read.";
                }
                bool saveIsGone = Plugin.LoadedSave(mission) != null && !SavesGroup.Instance.TryGetFilePath(mission.LoadKey.Value, out _);
                __state = problem + (saveIsGone ? " The save is gone too, so the mission cannot restart." : " Restarted from the save.");
                SavesGroup.Warn($"Restart Mission: {__state}");
            }
            catch (Exception ex)
            {
                SavesGroup.Warn($"Could not prepare the original mission for a restart: {ex}");
            }
        }

        private static void Postfix(ref UniTask __result, string __state)
        {
            if (__state != null)
                __result = ThenSay(__result, __state);
        }

        private static void Finalizer() => original = null;
    }

    // After the loading screen, so the player can read it.
    private static async UniTask ThenSay(UniTask restart, string text)
    {
        await restart;
        Plugin.Instance?.Notify(text);
    }

    // The restart reads its mission here before its first await. The running mission and its LoadKey stay untouched.
    [HarmonyPatch(typeof(MissionSaveLoad), nameof(MissionSaveLoad.TryLoad))]
    private static class LoadForRestart
    {
        private static bool Prefix(ref Mission mission, ref string error, ref bool __result)
        {
            if (original == null)
                return true;
            mission = original;
            original = null;
            error = null;
            __result = true;
            return false;
        }
    }
}
