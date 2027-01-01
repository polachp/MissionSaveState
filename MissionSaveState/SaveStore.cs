using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MissionSaveState;

// What the list of saves shows about one save. The fields with a JsonProperty are its save.json.
// The folder name says nothing about the name the player gave, so a rename never moves or rewrites the save itself.
internal sealed class SaveInfo
{
    internal const string Named = "named";
    internal const string Quick = "quick";

    [JsonIgnore] public string Folder;
    [JsonIgnore] public bool Described; // save.json was there and readable
    [JsonIgnore] public bool Dated; // SavedAtUtc comes from the save, not from the time of its file
    [JsonIgnore] public long Bytes;
    // From savestate.json, so a rename keeps them. Null in saves of older versions.
    [JsonIgnore] public string ModVersion;
    [JsonIgnore] public string GameVersion;
    [JsonProperty("name")] public string Name;
    [JsonProperty("kind")] public string Kind;
    [JsonProperty("mission")] public string Mission;
    // Where the game has the original mission. Missing in saves up to 0.13.0. Only a workshop mission has an id.
    [JsonProperty("missionGroup")] public string Group;
    [JsonProperty("workshopId")] public ulong? WorkshopId;
    [JsonProperty("savedAtUtc")] public DateTime? SavedAtUtc;
    [JsonProperty("playedSeconds")] public float? PlayedSeconds;
    [JsonProperty("aircraft")] public string Aircraft; // the game's type key
    [JsonProperty("coop")] public bool Coop;

    internal string Key => Path.GetFileName(Folder);
    // Only a save that says so is a Quick save. Everything unclear counts as Named and is never deleted automatically.
    internal bool IsQuick => Described && Kind == Quick;

    // Reads both big files, once.
    private bool? loads;
    internal bool Loads => loads ??= SaveStore.CanLoad(Folder);
}

// Names, kinds and files of the saves. No Unity here: tests/SaveStoreCheck runs it without the game.
internal static class SaveStore
{
    internal const string InfoFile = "save.json";
    internal const string SidecarFile = "savestate.json";
    internal const int FormatVersion = 5; // the newest savestate.json this version can read; it reads 1 and up
    internal static readonly Regex SaveNameSuffix = new Regex(
        @"(?: - save [0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{4}(?: \([0-9]+\))?)+\z");
    private static readonly Regex MigratedSuffix = new Regex(@" \(migrated [0-9]+\)\z");
    private const string HiddenPrefix = ".pending-";

    // Rename, overwrite and delete come from the window, pruning from the worker that writes a save.
    private static readonly object Gate = new object();

    internal static bool IsHidden(string folderName) => folderName.StartsWith(HiddenPrefix, StringComparison.OrdinalIgnoreCase);
    internal static string HiddenFolder(string root) => Path.Combine(root, HiddenPrefix + Guid.NewGuid().ToString("N"));

    internal static string FindMissionJson(string folder, string name)
    {
        string json = Path.Combine(folder, name + ".json");
        if (File.Exists(json))
            return json;

        // A migration collision renames only the folder and retains the original JSON filename.
        string originalName = MigratedSuffix.Replace(name, "");
        if (originalName == name)
            return null;
        json = Path.Combine(folder, originalName + ".json");
        return File.Exists(json) ? json : null;
    }

    // Null when the folder holds no save.
    internal static SaveInfo Read(string folder)
    {
        string folderName = Path.GetFileName(folder);
        if (IsHidden(folderName) || !Directory.Exists(folder) || IsLink(folder))
            return null;
        string json = FindMissionJson(folder, folderName);
        if (json == null || IsLink(json))
            return null;

        SaveInfo info = null;
        string path = Path.Combine(folder, InfoFile);
        try
        {
            if (IsRegularFile(path))
                info = JsonConvert.DeserializeObject<SaveInfo>(File.ReadAllText(path),
                    new JsonSerializerSettings { DateTimeZoneHandling = DateTimeZoneHandling.Utc });
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
        {
            // Without a readable save.json it is listed like a save of an older version.
        }
        bool described = info != null;
        info ??= new SaveInfo();
        info.Described = described;
        info.Folder = folder;
        if (string.IsNullOrWhiteSpace(info.Name))
            info.Name = folderName;
        if (string.IsNullOrWhiteSpace(info.Mission))
            info.Mission = Title(Path.GetFileNameWithoutExtension(json));
        ReadHeader(info);
        info.Dated = info.SavedAtUtc != null;
        info.SavedAtUtc ??= File.GetLastWriteTimeUtc(json);
        try
        {
            info.Bytes = new DirectoryInfo(folder).EnumerateFiles().Sum(file => file.Length);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // A save without a size is still a save.
        }
        return info;
    }

    // Newest first.
    internal static List<SaveInfo> List(string root, Action<string> warn = null)
    {
        var saves = new List<SaveInfo>();
        if (!Directory.Exists(root))
            return saves;
        RejectReparsePoint(root);
        foreach (string folder in Directory.GetDirectories(root))
        {
            try
            {
                if (Read(folder) is { } info)
                    saves.Add(info);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                warn?.Invoke($"Could not read save '{Path.GetFileName(folder)}': {ex.Message}");
            }
        }
        return saves.OrderByDescending(save => save.SavedAtUtc).ThenByDescending(save => save.Key, StringComparer.Ordinal).ToList();
    }

    internal static SaveInfo Newest(string root, string mission = null, Action<string> warn = null) =>
        List(root, warn).FirstOrDefault(save => mission == null || SameMission(save.Mission, mission));

    // Older versions did not store the played time and the aircraft. Reads both big files, so not on the main thread.
    internal static void AddDetails(SaveInfo save)
    {
        if (save.Described)
            return;
        try
        {
            string sidecar = Path.Combine(save.Folder, SidecarFile);
            if (IsRegularFile(sidecar))
                save.PlayedSeconds = (float?)(JObject.Parse(File.ReadAllText(sidecar))["campaign"] as JObject)?["elapsedSeconds"];
            string mission = FindMissionJson(save.Folder, save.Key);
            if (mission != null)
                save.Aircraft = (string)(JObject.Parse(File.ReadAllText(mission))["aircraft"] as JArray)?
                    .FirstOrDefault(unit => (bool?)unit["playerControlled"] == true)?["type"];
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException
            || ex is FormatException || ex is ArgumentException || ex is InvalidCastException)
        {
            // The window shows a dash for what is missing.
        }
    }

    // The mission's own title from the folder name of a save.
    internal static string Title(string saveName)
    {
        string withoutMigration = MigratedSuffix.Replace(saveName, "");
        string stem = SaveNameSuffix.Replace(withoutMigration, "");
        return stem == withoutMigration ? saveName : stem;
    }

    internal static bool SameMission(string first, string second) =>
        string.Equals(FileSafe(Title(first)), FileSafe(Title(second)), StringComparison.OrdinalIgnoreCase);

    // Is this mission of the game the original one? The name of a mission is compared whole: one named like a save is a save.
    internal static bool IsOriginal(SaveInfo save, string group, string name, ulong? workshopId) =>
        (save.Group == null || save.Group == group)
        && (save.WorkshopId != null ? save.WorkshopId == workshopId
            : string.Equals(FileSafe(Title(save.Mission)), FileSafe(name), StringComparison.OrdinalIgnoreCase));

    // The same comparison as SameMission. Keeps the order inside each mission.
    private static IEnumerable<IGrouping<string, SaveInfo>> ByMission(IEnumerable<SaveInfo> saves) =>
        saves.GroupBy(save => FileSafe(Title(save.Mission)), StringComparer.OrdinalIgnoreCase);

    // saves: newest first.
    internal static HashSet<SaveInfo> NewestOfEach(IEnumerable<SaveInfo> saves) =>
        new HashSet<SaveInfo>(ByMission(saves).Select(group => group.First()));

    // Older saves know the title only from the folder name, which went through the game's file name rules.
    private static string FileSafe(string title) =>
        string.Concat(title.Split(Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\' }).ToArray())).Trim('.', ' ');

    internal static string NextName(string mission, IEnumerable<string> names)
    {
        int last = 0;
        string prefix = mission + " ";
        foreach (string name in names)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number < int.MaxValue)
                last = Math.Max(last, number);
        }
        return prefix + (last + 1).ToString(CultureInfo.InvariantCulture);
    }

    internal static string Serialize(SaveInfo save) => JsonConvert.SerializeObject(save, Formatting.Indented,
        new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

    // Makes the save Named. Only save.json changes.
    internal static void Rename(SaveInfo save, string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("The name is empty.");
        lock (Gate)
        {
            var current = Read(save.Folder) ?? throw new FileNotFoundException("The save is no longer on disk.");
            AddDetails(current);
            current.Name = name;
            current.Kind = SaveInfo.Named;
            if (!current.Dated)
                current.SavedAtUtc = null; // the time of a file must not become the date of the save
            string path = Path.Combine(save.Folder, InfoFile);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, Serialize(current));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
    }

    // The new save gets a folder of its own and is complete on disk before the old one is touched.
    internal static TimeSpan Write(PreparedSave save, SaveInfo overwrite, Action<string> warn)
    {
        var elapsed = save.Write();
        if (overwrite != null)
        {
            try
            {
                Delete(Path.GetDirectoryName(save.Folder), overwrite);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                warn($"The new save is written, but the old '{overwrite.Name}' could not be deleted: {ex.Message}");
            }
        }
        return elapsed;
    }

    internal static void Delete(string root, SaveInfo save)
    {
        lock (Gate)
            Remove(root, save.Folder);
    }

    // What may go of the wanted saves, for the clean-up and for the limit of Quick saves. saves: all of them, newest first.
    // Each mission keeps its newest save that can be loaded and has a believable date, and everything above it.
    // keep: folder names that stay in any case.
    private static List<SaveInfo> Deletable(List<SaveInfo> saves, Func<SaveInfo, bool> wanted, ICollection<string> keep, DateTime nowUtc) =>
        ByMission(saves).Where(group => group.Any(wanted)).SelectMany(group => group
            .SkipWhile(save => !save.Dated || save.SavedAtUtc > nowUtc || !save.Loads).Skip(1)
            .Where(save => wanted(save) && save.Dated && !keep.Contains(save.Key, StringComparer.OrdinalIgnoreCase))).ToList();

    // What the clean-up deletes. loaded: folder name of the save the mission runs from, or null.
    internal static List<SaveInfo> Old(List<SaveInfo> saves, int days, bool named, string loaded, DateTime nowUtc) =>
        Deletable(saves, save => (named || save.IsQuick) && save.SavedAtUtc < nowUtc.AddDays(-days), new[] { loaded }, nowUtc);

    // marked: folder names the player saw marked. Of those only what is still old on the disk now goes.
    internal static (int Deleted, long Bytes, int Failed) CleanUp(string root, ICollection<string> marked, int days, bool named,
        string loaded, Action<string> info, Action<string> warn)
    {
        lock (Gate)
        {
            var old = Old(List(root, warn), days, named, loaded, DateTime.UtcNow)
                .Where(save => marked.Contains(save.Key, StringComparer.OrdinalIgnoreCase)).ToList();
            var deleted = RemoveAll(root, old, "old save", $"clean-up, {days} days", info, warn);
            return (deleted.Count, deleted.Sum(save => save.Bytes), old.Count - deleted.Count);
        }
    }

    // Deletes the oldest Quick saves over the limit. keep: folder names that stay in any case.
    internal static void Prune(string root, int limit, ICollection<string> keep, Action<string> info, Action<string> warn)
    {
        if (limit <= 0)
            return;
        lock (Gate)
        {
            // Those to keep come first, so a clock set back cannot make the save just written the oldest one.
            var saves = List(root, warn);
            var expired = new HashSet<SaveInfo>(saves.Where(save => save.IsQuick)
                .OrderByDescending(save => keep.Contains(save.Key, StringComparer.OrdinalIgnoreCase)).Skip(limit));
            RemoveAll(root, Deletable(saves, expired.Contains, keep, DateTime.UtcNow), "old quick save", $"MaxSaves = {limit}", info, warn);
        }
    }

    // One that cannot be deleted does not stop the others. Returns those that are gone.
    private static List<SaveInfo> RemoveAll(string root, List<SaveInfo> saves, string what, string why, Action<string> info, Action<string> warn)
    {
        var deleted = new List<SaveInfo>();
        foreach (var save in saves)
        {
            try
            {
                Remove(root, save.Folder);
                deleted.Add(save);
                info($"Deleted {what} '{save.Name}' ({why})");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                warn($"Could not delete {what} '{save.Name}': {ex.Message}");
            }
        }
        return deleted;
    }

    private static void Remove(string root, string folder)
    {
        root = Path.GetFullPath(root);
        folder = Path.GetFullPath(folder);
        if (!string.Equals(Path.GetDirectoryName(folder), root, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The save is outside MissionSaves.");
        for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
            RejectReparsePoint(directory.FullName);
        if (!Directory.Exists(folder))
            return;
        CheckTree(new DirectoryInfo(folder));
        // Fails as a whole when a file is in use, so no save is left half deleted.
        string hidden = HiddenFolder(root);
        Directory.Move(folder, hidden);
        Directory.Delete(hidden, recursive: true);
    }

    // The plain values at the start of savestate.json, without reading the rest of the big file.
    private static void ReadHeader(SaveInfo save)
    {
        try
        {
            string sidecar = Path.Combine(save.Folder, SidecarFile);
            if (!IsRegularFile(sidecar))
                return;
            using var stream = File.OpenText(sidecar);
            using var json = new JsonTextReader(stream) { DateParseHandling = DateParseHandling.None };
            if (!json.Read() || json.TokenType != JsonToken.StartObject)
                return;
            while (json.Read() && json.TokenType == JsonToken.PropertyName)
            {
                string field = (string)json.Value;
                if (!json.Read() || json.TokenType == JsonToken.StartObject || json.TokenType == JsonToken.StartArray)
                    return;
                if (json.TokenType != JsonToken.String)
                    continue;
                string value = (string)json.Value;
                if (field == "modVersion")
                    save.ModVersion = value;
                else if (field == "gameVersion")
                    save.GameVersion = value;
                else if (field == "savedAtUtc" && save.SavedAtUtc == null && DateTimeOffset.TryParse(value,
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var saved))
                    save.SavedAtUtc = saved.UtcDateTime;
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
        {
            // The list shows the save without them. ReadSidecar says what is wrong when it is loaded.
        }
    }

    // The whole savestate.json. Throws InvalidDataException with a text for the player when it cannot be used.
    internal static JObject ReadSidecar(string path, string missionFileName)
    {
        JObject json;
        try
        {
            json = JObject.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
        {
            throw new InvalidDataException("Its savestate.json is damaged or cannot be read.", ex);
        }
        var version = json["version"];
        if (version?.Type != JTokenType.Integer || !int.TryParse(version.ToString(Formatting.None), out int number)
            || number < 1 || number > FormatVersion)
            throw new InvalidDataException($"It has save format {version?.ToString(Formatting.None) ?? "unknown"}, "
                + $"this version of the mod reads 1 to {FormatVersion}.");
        if (json["missionName"]?.Type != JTokenType.String || (string)json["missionName"] != missionFileName)
            throw new InvalidDataException("Its savestate.json belongs to another save.");
        if (!(json["objectives"] is JObject) || !(json["destroyedUnits"] is JArray)
            || !(json["destroyedBuildings"] is JArray) || !(json["spawnedStatics"] is JArray))
            throw new InvalidDataException("Its savestate.json is incomplete.");
        return json;
    }

    // Why the save must not be loaded, or null. The game would start the mission without the saved progress.
    internal static string LoadProblem(string folder)
    {
        try
        {
            string mission = FindMissionJson(folder, Path.GetFileName(folder));
            if (mission == null)
                return "This save is no longer on disk.";
            string sidecar = Path.Combine(folder, SidecarFile);
            if (File.Exists(sidecar)) // a save that never had one loads as a plain mission
                ReadSidecar(sidecar, Path.GetFileNameWithoutExtension(mission));
            return null;
        }
        catch (InvalidDataException ex)
        {
            return "This save cannot be loaded. " + ex.Message;
        }
    }

    // Stricter than LoadProblem: also reads the mission file, which otherwise only the game does.
    internal static bool CanLoad(string folder)
    {
        try
        {
            if (LoadProblem(folder) != null)
                return false;
            JObject.Parse(File.ReadAllText(FindMissionJson(folder, Path.GetFileName(folder))));
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException)
        {
            return false;
        }
    }

    internal static void RejectReparsePoint(string path)
    {
        if (IsLink(path))
            throw new IOException($"Linked path is outside the save workflow: {path}");
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsRegularFile(string path) => File.Exists(path) && !IsLink(path);

    private static void CheckTree(DirectoryInfo folder)
    {
        RejectReparsePoint(folder.FullName);
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            RejectReparsePoint(entry.FullName);
            if (entry is DirectoryInfo child)
                CheckTree(child);
        }
    }

    internal static string When(DateTime local, DateTime now) => local.ToString(
        local.Date == now.Date ? "'Today' HH:mm" : local.Year == now.Year ? "d MMM HH:mm" : "d MMM yyyy HH:mm",
        CultureInfo.InvariantCulture);

    internal static string Size(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    internal static string Count(int saves) => saves == 1 ? "1 save" : saves.ToString(CultureInfo.InvariantCulture) + " saves";

    internal static string Total(ICollection<SaveInfo> saves) => $"{Count(saves.Count)}, {Size(saves.Sum(save => save.Bytes))}";

    internal static string Played(float? seconds) => seconds is { } value && value >= 0 && value < 1e7f
        ? $"{(int)value / 3600}:{(int)value / 60 % 60:00}:{(int)value % 60:00}" : "-";

    internal static string Ago(float seconds)
    {
        int minutes = (int)(seconds / 60f);
        return minutes < 1 ? $"{(int)seconds} s ago" : minutes < 60 ? $"{minutes} min ago" : $"{minutes / 60} h {minutes % 60} min ago";
    }
}
