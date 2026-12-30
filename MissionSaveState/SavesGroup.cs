using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

    private readonly Dictionary<string, Sprite> previews = new Dictionary<string, Sprite>();

    private SavesGroup() : base("Saves") { }

    internal static string Root => Path.Combine(Application.persistentDataPath, "MissionSaves");

    internal static void Register()
    {
        MissionGroup.Init();
        var tabs = MissionGroup.MissionSelectGroups;
        var groups = MissionKeySaveable.TypeNameToGroup;
        if (tabs.Any(group => group.Name == Instance.Name && group != Instance)
            || (groups.TryGetValue(Instance.Name, out var registered) && registered != Instance))
            throw new InvalidOperationException("The Saves mission group name is already registered.");

        if (!tabs.Contains(Instance))
        {
            // AllGroups is a different array. Leave it alone so All keeps its existing contents.
            var holder = AccessTools.Field(typeof(MissionGroup), "i").GetValue(null);
            AccessTools.Field(holder.GetType(), "_missionSelectGroups")
                .SetValue(holder, tabs.Concat(new MissionGroup[] { Instance }).ToArray());
        }
        groups[Instance.Name] = Instance;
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

    // The mission's own title, also when it runs from a save.
    internal static string TitleOf(Mission mission)
    {
        string title = mission.Name;
        if (mission.LoadKey is MissionKey key && key.Group == Instance)
        {
            title = key.Key;
            try
            {
                title = SaveStore.Read(GetFolder(key.Key))?.Mission ?? title;
            }
            catch (Exception ex)
            {
                Warn($"Could not read the mission title of save '{key.Key}': {ex.Message}");
            }
        }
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

    public override UniTask<Sprite> GetPreview(string key, CancellationToken token)
    {
        Texture2D texture = null;
        try
        {
            if (token.IsCancellationRequested || !TryGetFilePath(new MissionKey(key, this), out var json))
                return UniTask.FromResult<Sprite>(null);
            string folder = Path.GetDirectoryName(json);
            foreach (string file in new[] { "preview.png", "preview.jpg" })
            {
                string path = Path.Combine(folder, file);
                if (!File.Exists(path))
                    continue;
                SaveStore.RejectReparsePoint(path);
                if (previews.TryGetValue(path, out var cached))
                    return UniTask.FromResult(cached);
                texture = new Texture2D(2, 2);
                if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(path), markNonReadable: true))
                    throw new IOException("Preview is not a readable image.");
                var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                previews[path] = sprite;
                return UniTask.FromResult(sprite);
            }
        }
        catch (Exception ex)
        {
            if (texture != null)
                UnityEngine.Object.Destroy(texture);
            RestorePatches.Log?.LogWarning($"Could not read preview for '{key}': {ex.Message}");
        }
        return UniTask.FromResult<Sprite>(null);
    }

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
