# NO_BetterMissionSaveState

**Save a Nuclear Option mission and pick it up later, right where you left off.**

**[⬇ Download the latest release](https://github.com/polachp/NO_BetterMissionSaveState/releases/latest)** · Beta · BepInEx 5 mod

Long mission and need to stop? Press a key, quit, and come back tomorrow with the battle exactly as it was: your plane's damage (yes, even that missing wing), the airbases you captured, the objectives you finished, the convoys still on the road and the jets parked on the carrier.

> **Experimental beta, made for single-player.** Keep a copy of saves you care about. If something goes wrong, please [open an issue](https://github.com/polachp/NO_BetterMissionSaveState/issues). Co-op may come later.

## How it works

1. **Save:** press **F10** during a mission for a quick save, or open the pause menu and choose **Save** to save under a name of your choice. You'll see "Mission saved" and hear a chime.
2. **Quick Load:** press **F9** or choose **Quick Load** in the pause menu to load the newest save of the mission you're playing, whatever its name is. Handy for practising a manoeuvre.
3. **Continue:** on the main menu, **Continue** jumps straight into your newest save.
4. **Load Save** on the main menu and **Load** in the pause menu open the list of saves. Double-click a save to load it, or select it to load, rename or delete it. In the pause menu the list starts with the saves of the mission you're playing; **All missions** shows the rest. The list shows the size of each save, and **Clean up** deletes old ones (see [Your saves](#your-saves)).

The buttons this mod adds to the menus are blue.

**Missions** in the main menu shows missions only, no saves. A mission chosen there, and **Restart Mission**, always start from the beginning, also when you are playing from a save. If the mod does not find the original mission (it was deleted or renamed), or finds more missions of that name, **Restart Mission** loads the save again and the game says so.

If you leave or restart a mission and have not saved in the last 30 seconds, the game asks first: **Save and exit**, **Exit without saving** or **Cancel**. Alt+F4 asks too, and a second Alt+F4 always closes the game.

### Quick saves and named saves

A quick save (F10 or the setting *Quick save when leaving*) gets its name automatically. The mod keeps the 10 newest quick saves and deletes older ones. The newest save of every mission stays, even over that number. A save you named or renamed is never deleted automatically, and neither is one made with **Save and exit** or a save from an older version of the mod.

A save made with another version of the game is marked in the list and can still be loaded. A save that is damaged or made by a newer version of the mod with another save format is not loaded, and the game says why.

### Co-op

Only the host can save. Such a save is marked **Co-op**, and **Load** and **Continue** open the game's screen for a new lobby with the save selected. Quick Load does not load co-op saves.

## Install

NO_BetterMissionSaveState 0.14.0 supports Nuclear Option 0.35 (Unity 6).

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) for Nuclear Option if you don't have it yet.
2. Close the game and extract the release ZIP into your Nuclear Option folder.
3. Start the game. **Continue** and **Load Save** now appear on the main menu.

To update, extract the new ZIP over the old one. Coming from 0.12.0 or older, also delete the old folder `BepInEx/plugins/MissionSaveState`. Your saves and settings are kept.

## Settings

Change these with the F1 menu (if you have [ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager)) or in `BepInEx/config/com.personal.missionsavestate.cfg`.

| Setting | Default | What it does |
|---|---|---|
| Quick save key | F10 | Makes a quick save at once. |
| Quick saves to keep | 10 | Keeps the newest quick saves and deletes older ones after the next quick save. The newest save of every mission stays, even over this number. Named saves are never deleted. Set 0 to keep all. |
| Quick save when leaving | Off | Makes a quick save when you leave or restart a mission or close the game, unless the mission is already won or lost. The question about leaving then does not appear. |
| Sound after saving | On | Plays a chime when a save finishes. |
| Quick load key | F9 | Loads the newest save of the current mission. |
| Ask before quick load | Off | Press twice within three seconds to load. |
| Restore the camera view | On | Keeps your cockpit or third-person view when your saved aircraft spawns. |
| Main menu: Continue | On | Shows Continue on the main menu. |
| Main menu: Load Save | On | Shows Load Save on the main menu. |
| Pause menu: Save | On | Shows Save in the pause menu. F10 still works. |
| Pause menu: Quick Load | On | Shows Quick Load in the pause menu. F9 still works. |

In the cfg file the settings have their older names, for example `MaxSaves` for *Quick saves to keep*.

With both main menu buttons off, you can load a save only from the pause menu of a running mission.

## What's saved

- ✅ Units and their damage, including broken-off wings and parts
- ✅ Airbases, objectives, destroyed buildings
- ✅ Your faction, rank, funds and ammo
- ✅ Parked and carrier aircraft, hangars, convoys and ships on their routes
- ✅ Your camera view (cockpit or third person)
- ✅ Your cockpit settings: gear, throttle, radar, selected weapon, targets and more
- ✅ The enemies your side has scouted
- ✅ Weather, clouds and wind
- ✅ Supply containers, including ones dropped during the mission
- ✅ Reinforcement groups, whether they have arrived or are still on their way

**Known minor issues:** fires and smoke don't come back after loading, missiles in flight may disappear, and AI pilots restart what they were doing.

## Your saves

Saves are stored in `%USERPROFILE%\AppData\LocalLow\Shockfront\NuclearOption\MissionSaves\`, one folder per save. The folder has the mission's title and the time of the save. The name you gave is in the `save.json` inside. To back up a save, close the game and copy its folder.

The window with saves shows the size of each save, of all saves of its mission and of all saves together. **Clean up** marks saves older than 7, 30 or 90 days red in the list, for all missions. Nothing is deleted until you press the red button with their number and size, and that cannot be undone. Saves you named are left out unless you turn on **Also saves I named**; that also covers saves made with **Save and exit** and saves from older versions of the mod. The newest save of every mission always stays, and so does the save the running mission was loaded from, if **Restart Mission** needs it because the original mission was not found.

Mod version 0.10.0 and older can load the new saves too, but they do not know named saves: their `MaxSaves` counts and deletes all of them. Set it to 0 before you go back to an older version.

## Report a bug

[Open an issue](https://github.com/polachp/NO_BetterMissionSaveState/issues) and tell us what you did and what happened. Please attach these two files:

- `BepInEx/LogOutput.log` in your Nuclear Option folder
- `%USERPROFILE%\AppData\LocalLow\Shockfront\NuclearOption\Player.log`

If a save loads wrong, attaching that save's folder helps a lot.

## Thank you

A big thank you to **[RAGessler](https://github.com/RAGessler)**, who has reported bugs in detail and then sent the fixes too:

- [#3](https://github.com/deworadityapanji-ai/MissionSaveState/pull/3): cockpit settings and scouted enemies now come back after loading, and the HUD ammo counter is right.
- [#6](https://github.com/deworadityapanji-ai/MissionSaveState/pull/6): factories changed during a mission stay changed, and destroyed spotting targets no longer lose their objective's progress.

---

A fork of [Mission Save State](https://github.com/deworadityapanji-ai/MissionSaveState) by deworadityapanji-ai.

Modders and testers: see the [technical notes](https://github.com/polachp/NO_BetterMissionSaveState/blob/main/docs/TECHNICAL.md) for how saving works, what isn't restored yet, and how to build. Licensed under [MIT](https://github.com/polachp/NO_BetterMissionSaveState/blob/main/LICENSE).
