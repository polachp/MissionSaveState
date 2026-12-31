using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NuclearOption.MissionEditorScripts;
using NuclearOption.Networking;
using NuclearOption.UI;
using Rewired;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MissionSaveState;

// The window with saves (pause menu, main menu) and the warning before leaving a mission.
// It is built from code on a canvas of its own. The menus below stay visible but cannot be used meanwhile.
internal static class SavesWindow
{
    private enum Ask { Nothing, Rename, Delete, Overwrite, Load, CleanUp }

    // The colors of the game's pause menu buttons: a grey sprite with a tint.
    private static readonly Color Plain = Color.white;
    private static readonly Color Green = new Color(0.25f, 1f, 0.69f);
    private static readonly Color Red = new Color(1f, 0.25f, 0.25f);
    private static readonly Color Panel = new Color(0.08f, 0.095f, 0.105f, 0.98f);
    private static readonly Color Dark = new Color(0.05f, 0.063f, 0.07f, 1f);
    private static readonly Color Grey = new Color(0.62f, 0.67f, 0.69f);
    private static readonly Color Yellow = new Color(0.89f, 0.76f, 0.47f);

    private const float Width = 1160f, Height = 720f, Pad = 28f, ListWidth = 640f, RowHeight = 58f;
    private const float PaneX = Pad + ListWidth + Pad, PaneWidth = Width - PaneX - Pad;

    // The window
    private static GameObject root;
    private static RectTransform panel;
    private static RectTransform pane; // details of the selected save, or a question
    private static RectTransform list;
    private static RectTransform rows;
    private static TMP_Text status;
    private static TMP_Text total;
    private static readonly List<GameObject> notInCleanUp = new List<GameObject>(); // the filters and the Clean up button
    private static TMP_InputField nameField;
    private static readonly List<(SaveInfo Save, Button Button)> rowButtons = new List<(SaveInfo, Button)>();
    private static TMP_FontAsset font;
    private static Sprite sprite;

    // What it shows
    private static bool saving;
    private static bool allMissions;
    private static bool inMission;
    private static bool overPauseMenu;
    private static string mission; // title of the running one
    private static List<SaveInfo> saves = new List<SaveInfo>();
    private static string selected; // folder name, the names can repeat
    private static Ask ask;
    private static Task details;
    private static List<SaveInfo> marked = new List<SaveInfo>(); // what the clean-up deletes, red in the list

    // Input
    private static bool blocked;
    private static int closedFrame;
    private static int backFrame;
    private static bool keyboardWasOn;
    private static GameObject selectedBefore;
    private static readonly List<(CanvasGroup Group, bool Added)> disabledMenus = new List<(CanvasGroup, bool)>();
    private static TMP_InputField focusField;
    private static GameObject focusButton;
    private static int focusFrame;
    private static Action later;
    private static int laterFrame;
    private static GameObject lastSelected;

    // Also until the key that closed the window is released: the game reads the same press.
    internal static bool BlocksGame => blocked;
    internal static bool WarningOpen { get; private set; }

    private static SaveInfo Selected => saves.FirstOrDefault(save => save.Key == selected);

    internal static void Open(bool save, string message = null, string select = null)
    {
        try
        {
            if (root != null)
                return;
            saving = save;
            inMission = GameManager.gameState != GameState.Menu;
            allMissions = !inMission;
            mission = inMission ? SavesGroup.TitleOf(MissionManager.CurrentMission) : null;
            selected = select;
            ask = Ask.Nothing;
            CreateRoot(Width, Height);

            Label(panel, save ? "Save mission" : "Load save", Pad, 22f, 400f, 36f, 26f, Color.white);
            float top = 76f;
            if (save)
            {
                nameField = Field(panel, "", Pad, top, Width - 2f * Pad - 160f, 42f, SaveNew);
                PushButton(panel, "Save", Width - Pad - 148f, top, 148f, 42f, Green, SaveNew);
                top += 58f;
            }
            list = Box(panel, "List", Pad, top, ListWidth, Height - top - 80f, Dark);
            pane = Box(panel, "Details", PaneX, top, PaneWidth, Height - top - 80f, null);
            const float backWidth = 220f, statusX = Pad + backWidth + 20f, cleanUpX = Width - Pad - 148f;
            status = Label(panel, message ?? "", statusX, Height - 65f, cleanUpX - 20f - statusX, 50f, 17f, Green);
            status.textWrappingMode = TextWrappingModes.Normal;
            if (message != null)
                status.color = Yellow;
            float totalEnd = Width - Pad - (inMission ? 332f : 0f);
            total = Label(panel, "", totalEnd - 300f, 22f, 300f, 36f, 17f, Grey, TextAlignmentOptions.MidlineRight);
            Filters();
            // Text, size and tint of the Back button in the game's own menus.
            PushButton(panel, "< BACK", Pad, Height - 65f, backWidth, 50f, Red, Back, 24f);
            notInCleanUp.Add(PushButton(panel, "Clean up", cleanUpX, Height - 65f, 148f, 50f, Plain, () => Question(Ask.CleanUp)).gameObject);
            Reload();
            if (save)
            {
                nameField.text = NextName();
                Focus(nameField);
            }
            else
            {
                FocusList();
            }
        }
        catch (Exception ex)
        {
            Broken(ex);
        }
    }

    // saveAndExit returns why it did not save. Both exits leave the mission themselves.
    internal static void OpenWarning(string text, string problem, Func<string> saveAndExit, Action exit)
    {
        if (root != null)
            Close();
        // Alt+F4 in flight: pause first, as Esc does. Menus with their own Esc stay as they are.
        var gameplay = SceneSingleton<GameplayUI>.i;
        if (gameplay != null)
        {
            if (GameplayUI.UIHidden)
                gameplay.SetUIHidden(false);
            if (!GameplayUI.GameIsPaused && !LeaderboardMenu.IsOpen() && GameplayUI.AllowPauseKeybind)
                gameplay.PauseGame();
        }
        try
        {
            const float width = 700f, height = 230f, button = 204f;
            ask = Ask.Nothing;
            CreateRoot(width, height);
            WarningOpen = true;
            Label(panel, text, Pad, 26f, width - 2f * Pad, 58f, 21f, Color.white).textWrappingMode = TextWrappingModes.Normal;
            status = Label(panel, problem ?? "", Pad, 90f, width - 2f * Pad, 52f, 17f, Yellow);
            status.textWrappingMode = TextWrappingModes.Normal;
            var first = PushButton(panel, "Save and exit", Pad, height - 70f, button, 42f, Green, () =>
            {
                string reason = saveAndExit();
                if (reason == null)
                    Close();
                else
                    status.text = reason;
            });
            PushButton(panel, "Exit without saving", Pad + button + 16f, height - 70f, button, 42f, Red, () =>
            {
                Close();
                exit();
            });
            PushButton(panel, "Cancel", Pad + 2f * (button + 16f), height - 70f, button, 42f, Plain, Close);
            Focus(first);
        }
        catch
        {
            Close();
            Release();
            throw;
        }
    }

    // Every frame, before the shortcuts of the mod.
    internal static void Tick()
    {
        if (!blocked)
            return;
        try
        {
            if (root == null)
            {
                // Gone with its scene: nothing of it may stay for the next window.
                if (root is not null)
                    Close();
                if (Time.frameCount > closedFrame + 1 && !BackHeld())
                    Release();
                return;
            }
            if (overPauseMenu && !GameplayUI.GameIsPaused)
            {
                Close();
                return;
            }
            InputFieldChecker.InsideInputField = true;
            if (Input.GetKeyDown(KeyCode.Escape) || (ReInput.isReady && GameManager.playerInput?.GetButtonDown("Pause") == true))
            {
                Back();
                if (root == null)
                    return;
            }
            // The press that opened the window or a question must not act on what is focused in it.
            if (focusFrame != 0 && Time.frameCount >= focusFrame)
            {
                focusFrame = 0;
                if (focusField != null)
                {
                    focusField.Select();
                    focusField.ActivateInputField();
                }
                else if (focusButton != null)
                {
                    EventSystem.current?.SetSelectedGameObject(focusButton);
                }
            }
            if (later != null && Time.frameCount >= laterFrame)
            {
                var action = later;
                later = null;
                action();
                if (root == null)
                    return;
            }
            if (details?.IsCompleted == true)
            {
                details = null;
                if (list != null)
                    BuildList();
                if (list != null && ask == Ask.Nothing)
                    BuildPane();
            }
            ShowFocusedRow();
        }
        catch (Exception ex)
        {
            Broken(ex);
        }
    }

    // One step back: from a question to the save, then out of the window. One press can come here in several ways.
    internal static void Back()
    {
        if (root == null || Time.frameCount - backFrame < 3)
            return;
        backFrame = Time.frameCount;
        if (ask == Ask.Nothing)
            Close();
        else
            Question(Ask.Nothing);
    }

    private static bool BackHeld() => Input.GetKey(KeyCode.Escape)
        || (ReInput.isReady && GameManager.playerInput?.GetButton("Pause") == true);

    private static void Close()
    {
        if (root != null)
            UnityEngine.Object.Destroy(root);
        root = null;
        list = rows = pane = panel = null;
        nameField = focusField = null;
        focusButton = null;
        status = total = null;
        notInCleanUp.Clear();
        marked.Clear();
        later = null;
        details = null;
        rowButtons.Clear();
        WarningOpen = false;
        closedFrame = Time.frameCount;
    }

    private static void Broken(Exception ex)
    {
        SavesGroup.Warn($"The window with saves failed: {ex}");
        Close();
        Release();
        Plugin.Instance?.Notify("The window with saves failed. See LogOutput.log.");
    }

    private static void Block()
    {
        if (blocked)
            return;
        blocked = true;
        var events = EventSystem.current;
        selectedBefore = events != null ? events.currentSelectedGameObject : null;
        // The menus get the keyboard from the Input System, so only the game's actions stop.
        keyboardWasOn = ReInput.isReady && ReInput.controllers.Keyboard?.enabled == true;
        if (keyboardWasOn)
            ReInput.controllers.Keyboard.enabled = false;
        // Without this a controller could walk to the buttons below, and other mods could press them on Esc.
        foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
        {
            if (!canvas.isRootCanvas || canvas.GetComponentInChildren<Selectable>(true) == null)
                continue;
            bool added = !canvas.TryGetComponent<CanvasGroup>(out var group);
            if (added)
                group = canvas.gameObject.AddComponent<CanvasGroup>();
            if (!added && !group.interactable)
                continue;
            group.interactable = false;
            disabledMenus.Add((group, added));
        }
    }

    private static void Release()
    {
        if (!blocked)
            return;
        blocked = false;
        InputFieldChecker.InsideInputField = false;
        if (keyboardWasOn && ReInput.isReady && ReInput.controllers.Keyboard != null)
            ReInput.controllers.Keyboard.enabled = true;
        foreach (var (group, added) in disabledMenus)
        {
            if (group == null)
                continue;
            group.interactable = true;
            if (added)
                UnityEngine.Object.Destroy(group);
        }
        disabledMenus.Clear();
        if (selectedBefore != null && selectedBefore.activeInHierarchy)
            EventSystem.current?.SetSelectedGameObject(selectedBefore);
        selectedBefore = null;
    }

    // --- Saves

    private static void Reload()
    {
        saves = SaveStore.List(SavesGroup.Root, SavesGroup.Warn);
        total.text = (inMission ? "All: " : "") + SaveStore.Total(saves);
        BuildList();
        BuildPane();
        var old = saves.Where(save => !save.Described).ToList();
        details = old.Count == 0 ? null : Task.Run(() => old.ForEach(SaveStore.AddDetails));
    }

    private static string NextName() => SaveStore.NextName(mission, saves.Select(save => save.Name));

    private static void SaveNew()
    {
        string name = nameField.text.Trim();
        StartSave(name.Length > 0 ? name : NextName(), null);
    }

    private static void StartSave(string name, SaveInfo overwrite)
    {
        var window = root;
        Question(Ask.Nothing);
        Say("Saving...");
        string reason = Plugin.Instance?.Save(SaveInfo.Named, name, overwrite, problem =>
        {
            if (root == null || root != window)
                return;
            selected = null;
            ask = Ask.Nothing;
            Reload();
            FocusList();
            nameField.text = NextName();
            if (problem == null)
                Say($"Saved as \"{name}\".");
            else
                Say(problem, bad: true);
        });
        if (reason != null)
            Say(reason, bad: true);
    }

    private static void Load(SaveInfo save)
    {
        if (inMission && ask != Ask.Load && NetworkManagerNuclearOption.HasOtherPlayers(out _))
        {
            Question(Ask.Load);
            return;
        }
        string reason = inMission ? Plugin.Instance?.LoadFromPause(save)
            : SaveMenuPatches.LoadFromMenu(UnityEngine.Object.FindFirstObjectByType<MainMenu>(), save);
        if (reason == null)
            Close();
        else
            Say(reason, bad: true);
    }

    private static void Rename(SaveInfo save, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            Say("Type a name first.", bad: true);
            return;
        }
        Change(() => SaveStore.Rename(save, name), "Renamed.");
    }

    private static void Delete(SaveInfo save)
    {
        if (string.Equals(LoadedKey, save.Key, StringComparison.OrdinalIgnoreCase))
        {
            Question(Ask.Nothing);
            Say("The mission runs from this save and Restart Mission needs it. Delete it in the main menu.", bad: true);
            return;
        }
        Change(() => SaveStore.Delete(SavesGroup.Root, save), "Deleted.");
        Plugin.Instance?.SavesChanged();
    }

    // Restart Mission needs this save.
    private static string LoadedKey => inMission ? Plugin.LoadedSave(MissionManager.CurrentMission) : null;

    private static void CleanUp(int days, bool named)
    {
        Change(() =>
        {
            var (deleted, bytes, failed) = SaveStore.CleanUp(SavesGroup.Root, marked.Select(save => save.Key).ToList(), days, named,
                LoadedKey, text => RestorePatches.Log?.LogInfo(text), SavesGroup.Warn);
            Say($"Deleted {SaveStore.Count(deleted)}, {SaveStore.Size(bytes)} freed."
                + (failed > 0 ? $" {SaveStore.Count(failed)} could not be deleted. See LogOutput.log." : ""), bad: failed > 0);
        });
        Plugin.Instance?.SavesChanged();
    }

    // Without done the action says itself how it went.
    private static void Change(Action action, string done = null)
    {
        try
        {
            action();
            if (done != null)
                Say(done);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            SavesGroup.Warn($"Could not change the save: {ex}");
            Say($"It did not work: {SaveMenuPatches.ShortReason(ex.Message, "The file could not be changed.")}", bad: true);
        }
        ask = Ask.Nothing;
        Reload();
        FocusList();
    }

    private static void Say(string text, bool bad = false)
    {
        if (status == null)
            return;
        status.text = text;
        status.color = bad ? Yellow : Green;
    }

    // --- Content

    private static void Filters()
    {
        if (!inMission)
            return;
        Button current = null, all = null;
        void Show(bool everything)
        {
            allMissions = everything;
            ask = Ask.Nothing;
            Paint(current, !allMissions);
            Paint(all, allMissions);
            BuildList();
            BuildPane();
        }
        current = RowButton(panel, Width - Pad - 316f, 22f, 154f, 36f, () => Show(false));
        all = RowButton(panel, Width - Pad - 154f, 22f, 154f, 36f, () => Show(true));
        Label(current.transform, "This mission", 0f, 0f, 154f, 36f, 17f, Color.white, TextAlignmentOptions.Center);
        Label(all.transform, "All missions", 0f, 0f, 154f, 36f, 17f, Color.white, TextAlignmentOptions.Center);
        Paint(current, !allMissions);
        Paint(all, allMissions);
        notInCleanUp.Add(current.gameObject);
        notInCleanUp.Add(all.gameObject);
    }

    private static void BuildList()
    {
        float scroll = rows != null ? rows.anchoredPosition.y : 0f;
        string focused = rowButtons.FirstOrDefault(row => row.Button != null
            && EventSystem.current?.currentSelectedGameObject == row.Button.gameObject).Save?.Key;
        Clear(list);
        rowButtons.Clear();
        rows = null;
        bool cleaning = ask == Ask.CleanUp, all = allMissions || cleaning;
        var shown = saves.Where(save => all || SaveStore.SameMission(save.Mission, mission)).ToList();
        if (shown.All(save => save.Key != selected))
            selected = saving ? null : shown.FirstOrDefault()?.Key;
        if (shown.Count == 0)
        {
            Label(list, all ? "No saves yet." : "No saves of this mission yet.", 14f, 12f, 400f, 28f, 17f, Grey);
            return;
        }

        float height = list.rect.height, bar = 10f, rowWidth = ListWidth - bar;
        var view = Box(list, "View", 0f, 0f, rowWidth, height, Dark);
        view.gameObject.AddComponent<RectMask2D>();
        rows = Box(view, "Rows", 0f, 0f, rowWidth, shown.Count * RowHeight, null);
        var scroller = list.TryGetComponent<ScrollRect>(out var existing) ? existing : list.gameObject.AddComponent<ScrollRect>();
        scroller.viewport = view;
        scroller.content = rows;
        scroller.horizontal = false;
        scroller.movementType = ScrollRect.MovementType.Clamped;
        scroller.scrollSensitivity = 40f;
        scroller.verticalScrollbar = Scrollbar(list, rowWidth, bar, height);

        var now = DateTime.Now;
        var newest = cleaning ? SaveStore.NewestOfEach(saves) : null;
        string loaded = LoadedKey;
        for (int i = 0; i < shown.Count; i++)
        {
            var save = shown[i];
            var row = RowButton(rows, 0f, i * RowHeight, rowWidth, RowHeight - 1f, () =>
            {
                if (cleaning)
                    return; // the rows only take the focus, to scroll
                selected = save.Key;
                foreach (var (other, button) in rowButtons)
                    Paint(button, other.Key == selected);
                Question(Ask.Nothing, focus: false);
            });
            if (!saving && !cleaning)
                DoubleClick.Add(row, () => save.Key, () => Guard(() => Load(save)));
            Paint(row, !cleaning && save.Key == selected);
            if (marked.Contains(save))
                row.colors = Colors(new Color(0.26f, 0.125f, 0.12f), new Color(0.38f, 0.18f, 0.17f), new Color(0.46f, 0.22f, 0.21f));
            rowButtons.Add((save, row));
            Label(row.transform, save.Name, 12f, 5f, rowWidth - 190f, 26f, 18f, Color.white);
            Label(row.transform, When(save, now), rowWidth - 172f, 5f, 160f, 26f, 15f, Color.white, TextAlignmentOptions.MidlineRight);
            var marks = new List<string>();
            if (cleaning && newest.Contains(save))
                marks.Add("Newest, stays");
            else if (cleaning && string.Equals(loaded, save.Key, StringComparison.OrdinalIgnoreCase))
                marks.Add("In use, stays");
            if (save.IsQuick)
                marks.Add("Quick");
            if (save.Coop)
                marks.Add("Co-op");
            if (OtherGame(save))
                marks.Add("Game " + save.GameVersion);
            SecondLine(row.transform, all ? save.Mission + "," : "", $"{Aircraft(save)}, {SaveStore.Played(save.PlayedSeconds)}",
                string.Join(", ", marks), SaveStore.Size(save.Bytes), rowWidth);
        }
        rows.anchoredPosition = new Vector2(0f, Mathf.Clamp(scroll, 0f, Mathf.Max(0f, rows.rect.height - height)));
        var again = rowButtons.FirstOrDefault(row => row.Save.Key == focused).Button;
        if (again != null)
            EventSystem.current?.SetSelectedGameObject(again.gameObject);
    }

    // Only the title of the mission is cut when there is no room for everything.
    private static void SecondLine(Transform row, string title, string about, string marks, string size, float rowWidth)
    {
        const float gap = 4f;
        float left = 12f, right = rowWidth - 12f;
        var (sizeLabel, sizeWidth) = Measured(size, Grey);
        right -= sizeWidth;
        Place(sizeLabel, right, sizeWidth);
        var (marksLabel, marksWidth) = Measured(marks, Yellow);
        right -= marksWidth + 2f * gap;
        Place(marksLabel, right, marksWidth);
        right -= 2f * gap;
        var (aboutLabel, aboutWidth) = Measured(about, Grey);
        if (title.Length > 0)
        {
            var (titleLabel, titleWidth) = Measured(title, Grey);
            titleWidth = Mathf.Max(0f, Mathf.Min(titleWidth, right - left - gap - aboutWidth));
            Place(titleLabel, left, titleWidth);
            left += titleWidth + gap;
        }
        Place(aboutLabel, left, Mathf.Min(aboutWidth, right - left));

        (RectTransform Box, float Width) Measured(string text, Color color)
        {
            var label = Label(row, text, 0f, 30f, 0f, 22f, 15f, color);
            return (label.rectTransform, label.preferredWidth + 2f);
        }

        void Place(RectTransform box, float x, float width)
        {
            box.anchoredPosition = new Vector2(x, box.anchoredPosition.y);
            box.sizeDelta = new Vector2(width, box.sizeDelta.y);
        }
    }

    private static void Question(Ask question, bool focus = true)
    {
        if (pane == null)
            return;
        bool wasAsking = ask != Ask.Nothing, wasCleaning = ask == Ask.CleanUp;
        ask = question;
        Say("");
        if (wasCleaning)
        {
            marked.Clear();
            BuildList();
        }
        BuildPane();
        if (focus && wasAsking && ask == Ask.Nothing)
            FocusList();
    }

    private static void BuildPane()
    {
        Clear(pane);
        foreach (var item in notInCleanUp)
            item.SetActive(ask != Ask.CleanUp);
        if (ask == Ask.CleanUp)
        {
            BuildCleanUp();
            return;
        }
        var save = Selected;
        if (save == null)
        {
            Label(pane, saving ? "Select a save to overwrite, rename or delete it." : "", 0f, 8f, PaneWidth, 60f, 17f, Grey)
                .textWrappingMode = TextWrappingModes.Normal;
            return;
        }
        switch (ask)
        {
            case Ask.Rename:
                Label(pane, "New name", 0f, 4f, PaneWidth, 26f, 17f, Grey);
                TMP_InputField field = null;
                field = Field(pane, save.Name, 0f, 36f, PaneWidth, 42f, () => Rename(save, field.text));
                Answers("Rename", Green, () => Rename(save, field.text), 92f, focus: false);
                Focus(field);
                return;
            case Ask.Delete:
                Text($"Delete \"{save.Name}\"?", "This cannot be undone.");
                Answers("Delete", Red, () => Delete(save), 210f);
                return;
            case Ask.Overwrite:
                Text($"Overwrite \"{save.Name}\"?", "The old save will be replaced. Its name stays.");
                Answers("Overwrite", Green, () => StartSave(save.Name, save), 210f);
                return;
            case Ask.Load:
                Text($"Load \"{save.Name}\"?", "This ends the game for the other players.");
                Answers("Load", Red, () => Load(save), 210f);
                return;
        }

        Text(save.Name, $"Mission: {save.Mission}\nSaved: {When(save, DateTime.Now)}\nPlayed: {SaveStore.Played(save.PlayedSeconds)}\n"
            + $"Size: {SaveStore.Size(save.Bytes)}\n"
            + $"This mission: {SaveStore.Total(saves.Where(other => SaveStore.SameMission(other.Mission, save.Mission)).ToList())}\n"
            + $"Aircraft: {Aircraft(save)}\nMod version: {save.ModVersion ?? "Unknown"}\nGame version: {save.GameVersion ?? "Unknown"}"
            + (OtherGame(save) ? $" (now {Application.version})" : "")
            + (save.Coop && !saving ? "\n\nA co-op save. Load opens the game's screen for a new lobby with this save selected." : ""));
        const float gap = 12f;
        float width = (PaneWidth - 2f * gap) / 3f, y = pane.rect.height - 42f;
        if (saving)
            PushButton(pane, "Overwrite", 0f, y, width, 42f, Plain, () => Question(Ask.Overwrite));
        else
            PushButton(pane, "Load", 0f, y, width, 42f, Green, () => Load(save));
        PushButton(pane, "Rename", width + gap, y, width, 42f, Plain, () => Question(Ask.Rename));
        PushButton(pane, "Delete", 2f * (width + gap), y, width, 42f, Red, () => Question(Ask.Delete));

        void Text(string title, string body)
        {
            Label(pane, title, 0f, 4f, PaneWidth, 84f, 21f, Color.white, TextAlignmentOptions.TopLeft)
                .textWrappingMode = TextWrappingModes.Normal;
            Label(pane, body, 0f, 96f, PaneWidth, pane.rect.height - 150f, 17f, Grey, TextAlignmentOptions.TopLeft)
                .textWrappingMode = TextWrappingModes.Normal;
        }

        void Answers(string yes, Color tint, Action action, float top, bool focus = true)
        {
            PushButton(pane, yes, 0f, top, 150f, 42f, tint, action);
            var cancel = PushButton(pane, "Cancel", 162f, top, 150f, 42f, Plain, () => Question(Ask.Nothing));
            if (focus)
                Focus(cancel);
        }
    }

    // Starts with the defaults each time. Every choice only marks saves in the list, the red button deletes them.
    private static void BuildCleanUp()
    {
        int days = 30;
        bool named = false;
        Image tick = null;
        Button delete = null;
        TMP_Text deleteLabel = null;
        Label(pane, "Clean up old saves", 0f, 4f, PaneWidth, 30f, 21f, Color.white);
        Label(pane, "Older than", 0f, 48f, PaneWidth, 26f, 17f, Grey);
        const float gap = 8f, width = 104f;
        var ages = new List<(int Days, Button Button)>();
        foreach (int age in new[] { 7, 30, 90 })
        {
            var button = RowButton(pane, ages.Count * (width + gap), 80f, width, 36f, () =>
            {
                days = age;
                Mark();
            });
            Label(button.transform, $"{age} days", 0f, 0f, width, 36f, 17f, Color.white, TextAlignmentOptions.Center);
            ages.Add((age, button));
        }
        var namedButton = RowButton(pane, 0f, 132f, PaneWidth, 36f, () =>
        {
            named = !named;
            Mark();
        });
        Paint(namedButton, false);
        tick = Box(Box(namedButton.transform, "Box", 10f, 9f, 18f, 18f, Grey), "Inside", 2f, 2f, 14f, 14f, Dark).GetComponent<Image>();
        Label(namedButton.transform, "Also saves I named", 40f, 0f, PaneWidth - 50f, 36f, 17f, Color.white);
        Label(pane, "The newest save of every mission always stays." + (LoadedKey != null ? " The save this mission runs from stays too." : ""),
            0f, 184f, PaneWidth, 50f, 17f, Grey, TextAlignmentOptions.TopLeft).textWrappingMode = TextWrappingModes.Normal;
        delete = PushButton(pane, "", 0f, 250f, PaneWidth, 42f, Red, () => CleanUp(days, named));
        deleteLabel = delete.GetComponentInChildren<TMP_Text>();
        Mark();
        Focus(ages.First(item => item.Days == days).Button);

        void Mark()
        {
            marked = SaveStore.Old(saves, days, named, LoadedKey, DateTime.UtcNow);
            foreach (var (age, button) in ages)
                Paint(button, age == days);
            tick.color = named ? Green : Dark;
            delete.interactable = marked.Count > 0;
            deleteLabel.text = marked.Count > 0 ? $"Delete {SaveStore.Total(marked)}" : "Nothing to delete";
            deleteLabel.color = marked.Count > 0 ? Color.white : Grey;
            BuildList();
        }
    }

    private static string When(SaveInfo save, DateTime now) => SaveStore.When(save.SavedAtUtc.GetValueOrDefault().ToLocalTime(), now);

    private static bool OtherGame(SaveInfo save) => save.GameVersion != null && save.GameVersion != Application.version;

    private static string Aircraft(SaveInfo save) =>
        string.IsNullOrEmpty(save.Aircraft) ? "no aircraft"
        : Encyclopedia.Lookup != null && Encyclopedia.Lookup.TryGetValue(save.Aircraft, out var definition) ? definition.unitName
        : save.Aircraft;

    // --- Focus

    private static void Focus(Component target)
    {
        focusField = target as TMP_InputField;
        focusButton = target.gameObject;
        focusFrame = Time.frameCount + 2;
    }

    private static void FocusList()
    {
        var row = rowButtons.FirstOrDefault(item => item.Save.Key == selected).Button;
        if (row == null)
            row = rowButtons.FirstOrDefault().Button;
        if (row == null)
            row = panel.GetComponentInChildren<Button>();
        if (row != null)
            Focus(row);
    }

    // Scrolls to the row a controller or the arrow keys moved to.
    private static void ShowFocusedRow()
    {
        var focused = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        if (focused == lastSelected)
            return;
        lastSelected = focused;
        int index = rowButtons.FindIndex(row => row.Button != null && row.Button.gameObject == focused);
        if (index < 0 || rows == null)
            return;
        float top = index * RowHeight;
        float y = Mathf.Clamp(rows.anchoredPosition.y, top + RowHeight - list.rect.height, top);
        rows.anchoredPosition = new Vector2(0f, Mathf.Max(0f, y));
    }

    // --- Building blocks. Places are from the top left corner of the parent.

    private static void CreateRoot(float width, float height)
    {
        ReadGameStyle();
        overPauseMenu = GameplayUI.GameIsPaused;
        Block();
        backFrame = Time.frameCount;
        root = new GameObject("MissionSaveState.Window", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        // Over the whole screen, so a click cannot reach what is below.
        var shade = Box(root.transform, "Shade", 0f, 0f, 0f, 0f, new Color(0f, 0f, 0f, 0.6f));
        Fill(shade);
        panel = Box(root.transform, "Panel", 0f, 0f, width, height, Panel);
        panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f);
        panel.anchoredPosition = Vector2.zero;
    }

    // Font and button shape of the menu the window opens from.
    private static void ReadGameStyle()
    {
        font = null;
        sprite = null;
        try
        {
            var pause = SceneSingleton<LeaderboardMenu>.i;
            var menu = pause == null ? UnityEngine.Object.FindFirstObjectByType<MainMenu>() : null;
            if (pause != null)
            {
                var button = SaveMenuPatches.ReadField<Button>(pause, "primaryActionButton");
                sprite = button.image != null ? button.image.sprite : null;
                font = button.GetComponentInChildren<TMP_Text>(true)?.font;
            }
            else if (menu != null)
            {
                var button = SaveMenuPatches.ReadField<Button>(menu, "missionsButton");
                sprite = button.image != null ? button.image.sprite : null;
                var label = button.GetComponentInChildren<TMP_Text>(true);
                font = (label != null ? label : SaveMenuPatches.ReadField<TMP_InputField>(menu, "inputPlayerName").textComponent).font;
            }
        }
        catch (Exception ex)
        {
            SavesGroup.Warn($"Could not take the look of the game's menu: {ex.Message}");
        }
        if (font == null)
            font = TMP_Settings.defaultFontAsset;
    }

    private static RectTransform Box(Transform parent, string name, float x, float y, float width, float height, Color? color)
    {
        var box = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        box.SetParent(parent, false);
        box.anchorMin = box.anchorMax = box.pivot = new Vector2(0f, 1f);
        box.anchoredPosition = new Vector2(x, -y);
        box.sizeDelta = new Vector2(width, height);
        if (color.HasValue)
            box.gameObject.AddComponent<Image>().color = color.Value;
        return box;
    }

    private static void Fill(RectTransform box, float margin = 0f)
    {
        box.anchorMin = Vector2.zero;
        box.anchorMax = Vector2.one;
        box.offsetMin = new Vector2(margin, 0f);
        box.offsetMax = new Vector2(-margin, 0f);
    }

    private static void Clear(RectTransform box)
    {
        foreach (Transform child in box)
        {
            child.gameObject.SetActive(false); // Destroy waits for the end of the frame
            UnityEngine.Object.Destroy(child.gameObject);
        }
    }

    private static TextMeshProUGUI Label(Transform parent, string text, float x, float y, float width, float height, float size,
        Color color, TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
    {
        var label = Box(parent, "Label", x, y, width, height, null).gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font;
        label.richText = false; // names are shown as typed
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.raycastTarget = false;
        label.text = text;
        return label;
    }

    private static Button AddButton(RectTransform box, Action action)
    {
        var button = box.gameObject.AddComponent<Button>();
        box.gameObject.AddComponent<CancelRelay>();
        button.targetGraphic = box.GetComponent<Image>();
        button.onClick.AddListener(() => Guard(action));
        return button;
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Broken(ex);
        }
    }

    private static Button PushButton(Transform parent, string text, float x, float y, float width, float height, Color tint, Action action,
        float textSize = 18f)
    {
        var box = Box(parent, text, x, y, width, height, tint);
        var image = box.GetComponent<Image>();
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        var button = AddButton(box, action);
        button.colors = Colors(new Color(0.396f, 0.412f, 0.431f), new Color(0.55f, 0.57f, 0.63f), new Color(0.706f, 0.733f, 0.784f));
        Label(box, text, 0f, 0f, width, height, textSize, Color.white, TextAlignmentOptions.Center);
        return button;
    }

    private static Button RowButton(Transform parent, float x, float y, float width, float height, Action action) =>
        AddButton(Box(parent, "Row", x, y, width, height, Color.white), action);

    private static void Paint(Button row, bool active) => row.colors = active
        ? Colors(new Color(0.17f, 0.29f, 0.21f), new Color(0.23f, 0.39f, 0.29f), new Color(0.29f, 0.47f, 0.36f))
        : Colors(new Color(0.075f, 0.09f, 0.1f), new Color(0.2f, 0.24f, 0.27f), new Color(0.29f, 0.34f, 0.38f));

    private static ColorBlock Colors(Color normal, Color highlighted, Color pressed)
    {
        var colors = ColorBlock.defaultColorBlock;
        colors.normalColor = normal;
        colors.highlightedColor = colors.selectedColor = highlighted;
        colors.pressedColor = pressed;
        colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.4f);
        colors.fadeDuration = 0f;
        return colors;
    }

    private static Scrollbar Scrollbar(RectTransform parent, float x, float width, float height)
    {
        var track = Box(parent, "Scrollbar", x, 0f, width, height, Panel);
        var handle = Box(track, "Handle", 0f, 0f, 0f, 0f, new Color(0.4f, 0.41f, 0.43f));
        var bar = track.gameObject.AddComponent<Scrollbar>();
        bar.handleRect = handle;
        bar.targetGraphic = handle.GetComponent<Image>();
        bar.direction = UnityEngine.UI.Scrollbar.Direction.BottomToTop;
        bar.navigation = new Navigation { mode = Navigation.Mode.None };
        handle.offsetMin = handle.offsetMax = Vector2.zero;
        return bar;
    }

    private static TMP_InputField Field(Transform parent, string text, float x, float y, float width, float height, Action submit)
    {
        var box = Box(parent, "Name", x, y, width, height, Dark);
        box.gameObject.SetActive(false); // the field looks for its parts when it is enabled
        var area = Box(box, "Text Area", 0f, 0f, 0f, 0f, null);
        Fill(area, 12f);
        area.gameObject.AddComponent<RectMask2D>();
        var label = Label(area, "", 0f, 0f, 0f, 0f, 19f, Color.white);
        label.overflowMode = TextOverflowModes.Overflow;
        Fill(label.rectTransform);
        var field = box.gameObject.AddComponent<TMP_InputField>();
        box.gameObject.AddComponent<CancelRelay>();
        field.targetGraphic = box.GetComponent<Image>();
        field.textViewport = area;
        field.textComponent = label;
        field.fontAsset = font;
        field.pointSize = 19f;
        field.richText = false;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.characterLimit = 100;
        field.onFocusSelectAll = true;
        field.customCaretColor = true;
        field.caretColor = Color.white;
        field.caretWidth = 2;
        field.selectionColor = new Color(0.25f, 0.55f, 0.4f, 0.8f);
        field.text = text;
        // Enter also presses the button that is focused next, so wait until the press is over.
        field.onSubmit.AddListener(_ =>
        {
            later = submit;
            laterFrame = Time.frameCount + 2;
        });
        box.gameObject.SetActive(true);
        return field;
    }
}

// The back button of a controller. The event comes only to the selected object.
internal sealed class CancelRelay : MonoBehaviour, ICancelHandler
{
    public void OnCancel(BaseEventData eventData) => SavesWindow.Back();
}

// Two clicks on the row of the same save. It runs after the row's own Button, which selects the save.
internal sealed class DoubleClick : MonoBehaviour, IPointerClickHandler
{
    private static string lastKey;
    private static float lastAt;

    private Func<string> key;
    private Action action;

    internal static void Add(Button row, Func<string> key, Action action)
    {
        var click = row.gameObject.AddComponent<DoubleClick>();
        click.key = key;
        click.action = action;
    }

    // Not eventData.clickCount: the first click in the game's picker reads the save, and that time must not count.
    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left)
            return;
        string clicked = key();
        bool twice = clicked != null && clicked == lastKey && Time.realtimeSinceStartup - lastAt < 0.5f;
        lastKey = twice ? null : clicked;
        lastAt = Time.realtimeSinceStartup;
        if (twice)
            action();
    }
}
