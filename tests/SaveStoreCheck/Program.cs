using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MissionSaveState;

// Checks names, kinds and deleting of saves on made-up saves in a temporary folder.
// Optional argument: a folder with copies of real saves. They are only read.
int failed = 0;
void Check(bool ok, string what) {
    if (ok) return;
    failed++;
    Console.WriteLine("FAILED " + what);
}
bool Throws(Action action) { try { action(); return false; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; } }

string root = Directory.CreateTempSubdirectory("SaveStoreCheck-").FullName;
DateTime start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
List<string> warnings = [];

PreparedSave Prepared(string folder, SaveInfo info, string extraFile = null) {
    Dictionary<string, string> files = new() {
        [folder + ".json"] = """{"aircraft":[{"type":"other"},{"type":"trainer","playerControlled":true}]}""",
        ["savestate.json"] = $$"""{"version":5,"missionName":"{{folder}}","savedAtUtc":"2020-01-01T00:00:00Z","objectives":{},"destroyedUnits":[],"destroyedBuildings":[],"spawnedStatics":[],"campaign":{"elapsedSeconds":73.7} }""",
    };
    if (info != null) files["save.json"] = SaveStore.Serialize(info);
    if (extraFile != null) files[extraFile] = "x";
    return new PreparedSave(info?.Name ?? folder, Path.Combine(root, folder), files, "", "", TimeSpan.Zero, TimeSpan.Zero);
}
SaveInfo Info(string name, string kind, int minute, string mission = "Escalation") =>
    new() { Name = name, Kind = kind, Mission = mission, SavedAtUtc = start.AddMinutes(minute) };
SaveInfo Make(string folder, SaveInfo info) { Prepared(folder, info).Write(); return SaveStore.Read(Path.Combine(root, folder)); }
void Prune(int limit, params string[] keep) => SaveStore.Prune(root, limit, keep, _ => { }, warnings.Add);
string[] Keys() => SaveStore.List(root).Select(s => s.Key).ToArray();
string Folder(string key) => Path.Combine(root, key);

try {
    // A save of an older version: no save.json.
    SaveInfo old = Make("Escalation - save 2020-01-01 0100", null);
    Check(!old.IsQuick && old.Mission == "Escalation" && old.Name == old.Key, "old save: name, kind, mission");
    Check(old.SavedAtUtc == new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), "old save: time from the sidecar");
    SaveStore.AddDetails(old);
    Check(old.Aircraft == "trainer" && SaveStore.Played(old.PlayedSeconds) == "0:01:13", "old save: aircraft and played time");

    // MaxSaves: only Quick saves count and go, the oldest first.
    Make("named", Info("My save", SaveInfo.Named, 1));
    Make("unknown kind", Info("x", "something new", 2));
    Make("broken", Info("x", SaveInfo.Quick, 3));
    File.WriteAllText(Path.Combine(Folder("broken"), "save.json"), "{ \"kind\": \"quick\", ");
    Make("no kind", Info("x", null, 4));
    for (int i = 0; i < 5; i++) Make("quick" + i, Info("Escalation " + i, SaveInfo.Quick, 10 + i));
    Directory.CreateDirectory(Folder("not a save"));
    Prune(0);
    Check(Keys().Length == 10, "MaxSaves 0 deletes nothing");
    Prune(2);
    Check(Keys().Where(k => k.StartsWith("quick")).SequenceEqual(["quick4", "quick3"]), "the newest two quick saves stay");
    Check(new[] { old.Key, "named", "unknown kind", "broken", "no kind" }.All(Keys().Contains), "old, named and unclear saves stay");
    Check(Directory.Exists(Folder("not a save")), "a folder that is not a save stays");
    SaveStore.Rename(SaveStore.Read(Folder("quick3")), "  Před útokem: <1/2>?  ");
    SaveInfo renamed = SaveStore.Read(Folder("quick3"));
    Check(renamed.Name == "Před útokem: <1/2>?" && !renamed.IsQuick && renamed.SavedAtUtc == start.AddMinutes(13), "rename: any name, Named, same time");
    Make("quick5", Info("q", SaveInfo.Quick, 20));
    Prune(1);
    Check(Keys().Contains("quick3") && Keys().Contains("quick5") && !Keys().Contains("quick4"), "a renamed quick save stays");
    Make("quick past", Info("q", SaveInfo.Quick, -99)); // the clock was set back
    Prune(1, "quick past");
    Check(Keys().Contains("quick past") && !Keys().Contains("quick5"), "the save just written stays");
    Make("quick6", Info("q", SaveInfo.Quick, 30));
    Prune(1, "quick6", "quick past");
    Check(Keys().Contains("quick past"), "the save the mission runs from stays");
    Prune(1, "quick6");
    Check(!Keys().Contains("quick past"), "and goes later");

    // Renaming an old save keeps its details.
    SaveStore.Rename(old, "Named");
    SaveInfo oldRenamed = SaveStore.Read(old.Folder);
    Check(oldRenamed.Aircraft == "trainer" && oldRenamed.Mission == "Escalation" && oldRenamed.SavedAtUtc == old.SavedAtUtc, "a renamed old save keeps its details");
    Check(Throws(() => SaveStore.Rename(old, "  ")), "an empty name is refused");

    // Two saves with one name.
    Make("twin1", Info("Twin", SaveInfo.Named, 40));
    Make("twin2", Info("Twin", SaveInfo.Named, 41));
    Check(SaveStore.List(root).Count(s => s.Name == "Twin") == 2, "two saves of the same name");

    // The newest save of a mission, whatever its name and kind.
    Make("other", Info("Escalation 99", SaveInfo.Named, 60, "Cold Front"));
    SaveStore.Rename(SaveStore.Read(Folder("twin2")), "Something else");
    Check(SaveStore.Newest(root).Key == "other", "newest of all");
    Check(SaveStore.Newest(root, "escalation").Key == "twin2", "newest of a mission after a rename");
    Check(SaveStore.Newest(root, "Nothing") == null, "no save of the mission");
    Check(SaveStore.SameMission("What: now?", "What now - save 2026-01-01 1200 (2)"), "title with characters not allowed in file names");
    Check(SaveStore.Title("A - save 2026-01-01 1200 (migrated 2)") == "A" && SaveStore.Title("A (migrated 2)") == "A (migrated 2)", "title from the folder name");

    // Overwriting.
    SaveInfo target = SaveStore.Read(Folder("twin1"));
    string[] before = Keys();
    Check(Throws(() => SaveStore.Write(Prepared("new", Info("Twin", SaveInfo.Named, 70), "missing/folder"), target, warnings.Add)), "the write fails");
    Check(Keys().SequenceEqual(before) && File.Exists(Path.Combine(target.Folder, "savestate.json")), "a failed overwrite keeps the old save");
    Check(Throws(() => SaveStore.Write(Prepared("twin1", Info("Twin", SaveInfo.Named, 70)), target, warnings.Add)) && Keys().SequenceEqual(before), "never writes into an existing save");
    if (OperatingSystem.IsWindows()) {
        using (File.OpenRead(Path.Combine(target.Folder, "twin1.json")))
            SaveStore.Write(Prepared("new1", Info("Twin", SaveInfo.Named, 71)), target, warnings.Add);
        Check(Keys().Contains("new1") && Directory.GetFiles(target.Folder).Length == 3 && warnings.Count == 1, "an old save in use stays whole");
    }
    SaveStore.Write(Prepared("new2", Info("Twin", SaveInfo.Named, 72)), target, warnings.Add);
    Check(Keys().Contains("new2") && !Keys().Contains("twin1") && Keys().Contains("twin2"), "overwriting replaces only the old save");
    Check(Throws(() => SaveStore.Delete(root, new SaveInfo { Folder = Path.GetDirectoryName(root) + "/x" })), "nothing outside the folder is deleted");
    Check(Throws(() => SaveStore.Delete(root, new SaveInfo { Folder = root })), "the folder of all saves is not deleted");
    Check(!Directory.GetDirectories(root, ".pending-*").Any(), "nothing unfinished is left");

    // Versions in a save, and saves that must not be loaded.
    SaveInfo plain = Make("versions", Info("v", SaveInfo.Quick, 80));
    string sidecar = Path.Combine(plain.Folder, "savestate.json"), good = File.ReadAllText(sidecar);
    string Problem(string content) { File.WriteAllText(sidecar, content); return SaveStore.LoadProblem(plain.Folder); }
    Check(plain.ModVersion == null && plain.GameVersion == null && SaveStore.LoadProblem(plain.Folder) == null, "a save without versions loads");
    Check(Problem(good.Replace("\"version\":5,", "\"version\":5,\"modVersion\":\"0.11.0-polachp\",\"gameVersion\":\"0.35.4\",")) == null, "a save with versions loads");
    SaveStore.Rename(plain, "renamed");
    SaveInfo versions = SaveStore.Read(plain.Folder);
    Check(versions.Name == "renamed" && versions.ModVersion == "0.11.0-polachp" && versions.GameVersion == "0.35.4", "a rename keeps the versions");
    Check(Problem(good.Replace("\"version\":5", "\"version\":1")) == null, "format 1 loads");
    foreach (string version in new[] { "6", "0", "\"5\"", "null", "99999999999999999999999" })
        Check(Problem(good.Replace("\"version\":5", "\"version\":" + version))?.Contains("save format") == true, "format " + version + " is refused");
    Check(Problem(good.Replace("\"version\":5,", ""))?.Contains("save format") == true, "no format is refused");
    foreach (string damaged in new[] { "", "not json", "[]", good[..(good.Length / 2)] })
        Check(Problem(damaged)?.Contains("damaged") == true, "damaged: " + damaged);
    Check(SaveStore.Read(plain.Folder)?.Name == "renamed", "a damaged save is still listed");
    Check(Problem(good.Replace("\"objectives\":{},", ""))?.Contains("incomplete") == true, "an incomplete save is refused");
    Check(Problem(good.Replace("\"missionName\":\"versions\"", "\"missionName\":\"other\""))?.Contains("another save") == true, "the sidecar of another save is refused");
    File.Delete(sidecar);
    Check(SaveStore.LoadProblem(plain.Folder) == null, "a save that never had a savestate.json loads");
    Check(SaveStore.LoadProblem(Folder("gone")) != null, "a deleted save is refused");

    // Names and texts.
    Check(SaveStore.NextName("Escalation", []) == "Escalation 1", "first name");
    Check(SaveStore.NextName("Escalation", ["escalation 2", "Escalation 7", "Escalation 9x", "Escalation - save", "Other 12", "Escalation 99999999999"]) == "Escalation 8", "next name");
    DateTime now = new(2026, 12, 30, 19, 0, 0);
    Check(SaveStore.When(now, now) == "Today 19:00" && SaveStore.When(now.AddDays(-2), now) == "28 Dec 19:00" && SaveStore.When(now.AddYears(-1), now) == "30 Dec 2025 19:00", "dates");
    Check(SaveStore.Played(5050) == "1:24:10" && SaveStore.Played(null) == "-", "played time");
    Check(SaveStore.Ago(45) == "45 s ago" && SaveStore.Ago(750) == "12 min ago" && SaveStore.Ago(3900) == "1 h 5 min ago", "ago");
} finally {
    Directory.Delete(root, recursive: true);
}

if (args.Length > 0) {
    List<SaveInfo> real = SaveStore.List(args[0], Console.WriteLine);
    Check(real.Count > 0, "no save in " + args[0]);
    foreach (SaveInfo save in real) {
        SaveStore.AddDetails(save);
        Console.WriteLine($"{save.Name} | {save.Mission} | {save.SavedAtUtc:u} | {SaveStore.Played(save.PlayedSeconds)} | {save.Aircraft} | {(save.IsQuick ? "Quick" : "Named")}"
            + $" | mod {save.ModVersion ?? "Unknown"} | game {save.GameVersion ?? "Unknown"} | {SaveStore.LoadProblem(save.Folder) ?? "loads"}");
        Check(SaveStore.LoadProblem(save.Folder) == null, "a real save does not load");
    }
}
Console.WriteLine(failed == 0 ? "OK" : failed + " failed");
return failed == 0 ? 0 : 1;
