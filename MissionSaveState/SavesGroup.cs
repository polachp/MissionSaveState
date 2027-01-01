using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.DedicatedServer;
using NuclearOption.SavedMission;
using UnityEngine;

namespace MissionSaveState;

internal sealed class SavesGroup : MissionGroup
{
    internal static readonly SavesGroup Instance = new SavesGroup();
    private const string MigrationMarker = ".legacy-migration-v1";

    private static readonly ConditionalWeakTable<Mission, SaveInfo> Origins = new ConditionalWeakTable<Mission, SaveInfo>();

    private SavesGroup() : base("Saves") { }

    internal static string Root => Path.Combine(Application.persistentDataPath, "MissionSaves");

    // Older versions of the mod put saves in the game's list of recent missions. Only the list in memory changes here.
    internal static void RemoveFromRecent()
    {
        MissionGroup.Init();
        var recent = (List<MissionKeySaveable>)AccessTools.DeclaredField(typeof(RecentGroup), "entries").GetValue(null);
        recent.RemoveAll(entry => string.Equals(entry.Group, Instance.Name, StringComparison.OrdinalIgnoreCase));
    }

    internal static string GetFolder(string name)
    {
        if (string.IsNullOrEmpty(name) || name == "." || name == ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.IsPathRooted(name))
            throw new ArgumentException("Invalid save folder name.", nameof(name));

        string folder = Path.GetFullPath(Path.Combine(Root, name));
        if (!string.Equals(Path.GetDirectoryName(folder), Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Save folder is outside MissionSaves.");
        return folder;
    }

    // name: the folder and mission file. info holds the name for the player.
    internal PreparedSave Prepare(string name, SaveInfo info, Mission mission, SaveState state, string summary,
        Stopwatch timer, TimeSpan capture, ManualLogSource log)
    {
        mission.Name = name;
        mission.LoadKey = new MissionKey(name, this);
        var files = new Dictionary<string, string>
        {
            [name + ".json"] = NewtonsoftHelper.ToJson(mission, prettyPrint: true),
            [SaveState.FileName] = state.Serialize(),
            [SaveStore.InfoFile] = SaveStore.Serialize(info)
        };
        try
        {
            // Native metadata and layout use Unity's serializer, so prepare both on the main thread.
            files["meta.json"] = JsonUtility.ToJson(new MissionMetaData { FileName = name });
            if (mission.ObjectiveGraphLayout != null)
            {
                mission.ObjectiveGraphLayout.SyncLayout?.Invoke();
                files["objective-graph.layout.json"] = JsonUtility.ToJson(mission.ObjectiveGraphLayout, prettyPrint: true);
            }
        }
        catch (Exception ex)
        {
            log.LogWarning($"Save '{name}' will omit optional metadata or objective layout: {ex.Message}");
        }
        return new PreparedSave(info.Name, GetFolder(name), files, state.WriteSummary(), summary, capture, timer.Elapsed - capture);
    }

    public override IEnumerable<MissionKey> GetMissions()
    {
        try
        {
            return SaveStore.List(Root, Warn).Select(KeyOf).ToList();
        }
        catch (Exception ex)
        {
            Warn($"Could not list mission saves: {ex.Message}");
            return new List<MissionKey>();
        }
    }

    // The key is the folder. The name is the one the player gave.
    internal static MissionKey KeyOf(SaveInfo save) => new MissionKey(save.Key, save.Name, null, Instance);

    internal static SaveInfo Newest(string missionTitle = null)
    {
        try
        {
            return SaveStore.Newest(Root, missionTitle, Warn);
        }
        catch (Exception ex)
        {
            Warn($"Could not look for the newest save: {ex.Message}");
            return null;
        }
    }

    // The original of the running mission: title, group and workshop id, also when it runs from a save.
    internal static SaveInfo OriginOf(Mission mission)
    {
        if (mission.LoadKey is MissionKey key)
        {
            // Read once. The save can be deleted while the mission runs.
            if (key.Group == Instance)
                return Origins.GetValue(mission, _ => ReadOrigin(key.Key));
            // A mission with restored progress is a save of an old version in the User group.
            if (MissionGroup.AllGroups.Contains(key.Group) && RestorePatches.StateFor(mission) == null)
                return new SaveInfo { Mission = mission.Name, Group = key.Group.Name, WorkshopId = key.WorkshopId?.m_PublishedFileId };
        }
        return new SaveInfo { Mission = mission.Name };
    }

    private static SaveInfo ReadOrigin(string folder)
    {
        try
        {
            if (SaveStore.Read(GetFolder(folder)) is { } save)
                return save;
        }
        catch (Exception ex)
        {
            Warn($"Could not read the mission title of save '{folder}': {ex.Message}");
        }
        return new SaveInfo { Mission = folder };
    }

    // The mission's own title, also when it runs from a save.
    internal static string TitleOf(Mission mission)
    {
        string title = OriginOf(mission).Mission;
        title = title == null ? null : SaveStore.Title(title);
        return string.IsNullOrWhiteSpace(title) ? MissionSaveLoad.UNTITLED_NAME : title;
    }

    internal static void Warn(string message) => RestorePatches.Log?.LogWarning(message);

    public override bool TryGetFilePath(MissionKey key, out string path)
    {
        path = null;
        try
        {
            if (key.Group != this || string.IsNullOrEmpty(key.Key) || SaveStore.IsHidden(key.Key))
                return false;
            string folder = GetFolder(key.Key);
            if (!Directory.Exists(folder))
                return false;
            SaveStore.RejectReparsePoint(Root);
            SaveStore.RejectReparsePoint(folder);
            string json = SaveStore.FindMissionJson(folder, key.Key);
            if (json == null)
                return false;
            SaveStore.RejectReparsePoint(json);
            path = json;
            return true;
        }
        catch (Exception ex)
        {
            RestorePatches.Log?.LogWarning($"Could not locate save '{key.Key}': {ex.Message}");
            return false;
        }
    }

    public override bool TryGetJson(MissionKey key, out string json)
    {
        json = null;
        try
        {
            if (!TryGetFilePath(key, out var path))
                return false;
            json = File.ReadAllText(path);
            return true;
        }
        catch (Exception ex)
        {
            RestorePatches.Log?.LogWarning($"Could not read save '{key.Key}': {ex.Message}");
            return false;
        }
    }

    // Only the game's mission selection shows previews, and it has no saves.
    public override UniTask<Sprite> GetPreview(string key, CancellationToken token) => UniTask.FromResult<Sprite>(null);

    internal static void MigrateLegacy()
    {
        string source = MissionGroup.UserGroup.UserMissionDirectory;
        string expected = Path.Combine(Application.persistentDataPath, "Missions");
        if (string.IsNullOrEmpty(source) || !string.Equals(Path.GetFullPath(source), Path.GetFullPath(expected),
                StringComparison.OrdinalIgnoreCase))
            return;
        if (!Directory.Exists(source))
            return;

        SaveStore.RejectReparsePoint(source);
        Directory.CreateDirectory(Root);
        SaveStore.RejectReparsePoint(Root);
        string marker = Path.Combine(Root, MigrationMarker);
        if (File.Exists(marker))
            return;

        bool failed = false;
        foreach (string folder in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(folder);
            try
            {
                if (!SaveStore.SaveNameSuffix.IsMatch(name) && !File.Exists(Path.Combine(folder, SaveState.FileName)))
                    continue;
                SaveStore.RejectReparsePoint(folder);
                string json = Path.Combine(folder, name + ".json");
                if (!File.Exists(json))
                    throw new IOException("The matching mission JSON is missing.");
                SaveStore.RejectReparsePoint(json);

                string destination = GetFolder(name);
                for (int suffix = 2; Directory.Exists(destination) || File.Exists(destination); suffix++)
                    destination = GetFolder($"{name} (migrated {suffix})");

                // Both paths are direct children of sibling folders. A single move preserves every file.
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)), Path.GetFullPath(source),
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Legacy save is outside the User mission folder.");
                Directory.Move(folder, destination);
                RestorePatches.Log?.LogInfo($"Migrated mission save '{name}' to '{destination}'.");
            }
            catch (Exception ex)
            {
                failed = true;
                RestorePatches.Log?.LogWarning($"Could not migrate mission save '{name}': {ex.Message}");
            }
        }

        if (!failed)
        {
            using (File.Open(marker, FileMode.CreateNew)) { }
        }
    }
}
