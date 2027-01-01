# NO_BetterMissionSaveState: technical notes

NO_BetterMissionSaveState 0.14.0 targets Nuclear Option 0.35 (Unity 6000.3.28f1) and BepInEx 5. See the [README](../README.md) for player instructions.

## Persistent host

Frame updates, hotkeys, save completion, pending restore checks, confirmation expiry, feedback overlays, and paused feedback audio run on the hidden `MissionSaveState.Host` object with `DontDestroyOnLoad`. This keeps the mod running if a scene load destroys BepInEx's manager object. The plugin retains its managed state, logger, config subscriptions, and application quit handler until actual application shutdown. Only the host drives Update and OnGUI. The existing main-menu update patch recreates a lost host.

Startup logs `Running from a persistent host object.` If the BepInEx component is destroyed, the log records `BepInEx manager object was destroyed; NO_BetterMissionSaveState keeps running.`

## Save library

The first launch with the mod moves eligible saves from the old User library to `MissionSaves`.

The game's mission selection, for single player and for a new lobby, has no saves. `SavesGroup` is a `MissionGroup` only so that the game can load a save by its `MissionKey`. It is not registered in `MissionSelectGroups` or `MissionKeySaveable.TypeNameToGroup`, so it has no tab and `RecentGroup.AddRecent` refuses it. Versions up to 0.13.0 added loaded saves to Recent. `SavesGroup.RemoveFromRecent` removes them from the list in memory when the main menu opens, so a Recent with saves only counts as empty and the selection opens on All. The mod does not write `recent_missions.json`; the saves disappear from it when the game next writes its list. The lists of the mission editor are fixed by the game and never had saves.

Saves live in `%USERPROFILE%/AppData/LocalLow/Shockfront/NuclearOption/MissionSaves/`, one folder per save with the mission JSON and a `savestate.json` sidecar. A save also has a small `save.json` with what the list shows: `name`, `kind` (`named` or `quick`), `mission` (the mission's own title), `missionGroup` and `workshopId` (where the game has the original mission, since 0.14.0), `savedAtUtc`, `playedSeconds`, `aircraft` (the game's type key), and `coop`. The folder and the mission file keep the name `<mission title> - save <date and time>`, so older versions of the mod still find them. A rename rewrites only `save.json`.

A save without a readable `save.json`, or with a kind the plugin does not know, counts as named. Its title and time come from the folder name and the sidecar.

`MaxSaves` counts and deletes only saves with `kind` = `quick`. It runs in the worker right after a quick save is written. The save just written always stays, the save the running mission was loaded from stays while Restart Mission needs it, and so does the newest save of every mission, even over the limit. A folder is first renamed to `.pending-<id>` and then deleted, so a save with a file in use stays whole.

`SaveStore.Deletable` holds the rule about the newest save for both `MaxSaves` and **Clean up** in the window. For each mission (compared as in Quick Load) it goes from the newest save down to the first one that can be loaded and has a date that is not in the future. That save and everything above it stay, so a damaged newest save does not cost the player the last good one. If no save of a mission qualifies, all of them stay. "Can be loaded" means `LoadProblem` finds nothing and the mission JSON parses. These files are read only for missions with a save to delete. A save without a date in `save.json` or the sidecar is listed by the time of its file but never deleted by either.

**Clean up** also needs the save to be older than the chosen number of days, and to be quick unless named saves are included. `SaveStore.CleanUp` gets the folder names marked in the window, lists the saves again under the same lock as every other delete, and deletes only those that are marked and still qualify. A save that cannot be deleted is logged and counted in the window, and the others go on.

Overwriting writes the new save to a folder of its own. The old folder is deleted only after all new files are flushed to disk and the folder has its final name. If anything fails before that, the old save is untouched.

`SaveStore.cs` and `PreparedSave.cs` hold this logic without Unity. `dotnet run --project tests/SaveStoreCheck` checks it on made-up saves in a temporary folder. With a folder of real saves as an argument it also lists them, read only. It needs the installed game for `Newtonsoft.Json.dll`.

## Sidecar versions

The plugin reads sidecar versions 1 to 5 from both Saves and the legacy User group. A save without a sidecar uses the game's normal startup. A save whose sidecar has another version, is damaged, incomplete, or belongs to another save is not loaded from the window, Continue, or F9, and the reason is shown. The mission editor keeps its User library.

| `version` | What it added | Written by |
|---|---|---|
| 1 | Objectives, destroyed units and buildings, spawned static units | Before the public history |
| 2 | `campaign`: factions, factories, player, ammo, mission time | Before the public history |
| 3 | `continuity`: damage, parked aircraft, orders | Before the public history |
| 4 | `hangars` | Before the public history |
| 5 | Detached parts in `continuity` | 0.6.3 and all later versions |

The git history starts with 0.6.3, which already wrote version 5. The rows for 1 to 4 are read from the code that still loads them. Later versions added optional fields without a new number, because older versions of the mod ignore fields they do not know:

| Mod | Fields added to version 5 |
|---|---|
| 0.7.1 | `cameraView` |
| 0.9.0 | `cockpit`, `tracking` |
| 0.10.0 | `world`, `traits`, and `reserveVehicles` and `ignoreCargoSupply` in `campaign` |
| 0.11.0 (this fork) | `modVersion`, `gameVersion` |

`modVersion` and `gameVersion` say what made the save. This fork writes `modVersion` with the suffix `-polachp`, for example `0.11.0-polachp`, because an upstream release can have the same number with different content. Overwriting writes the current ones, and a rename keeps them because it does not touch the sidecar. Raise `version` only when the current plugin could not read the new sidecar otherwise.

### Existing saves

After the main menu finishes loading, a one-time migration scans the default `Missions` folder. A folder qualifies if it contains `savestate.json` or ends in ` - save yyyy-MM-dd HHmm`, optionally followed by ` (n)`. It must also contain a mission JSON named after the folder. The plugin moves each qualifying folder intact. A collision adds ` (migrated 2)`, or the next available number, to the destination folder. If a move fails, the original remains in User and the migration retries on a later game launch. The log records each move or failure.

### Menu and migration checks

The `Main Menu` config section controls the Continue and Load Save shortcuts. Load Save opens the window with saves. Changes are applied on the next main-menu update. Test all four visibility combinations with a controller or keyboard and check that focus moves to a visible button when its current button is hidden.

The `Pause Menu` section controls the Save and Quick Load buttons. Load is always there for the host. Setting changes apply on the next pause-menu update, or when the menu opens. The shared button layout removes hidden buttons from navigation. Test all four combinations and verify F10 and F9 still work when both buttons are hidden.

### Quick Load

Quick Load uses the newest save of the mission, by the time stored in the save. It compares the mission titles stored in the saves, for older saves the title from the folder name without save timestamps, collision numbers, and migration suffixes. It leaves out characters not allowed in file names and compares case-insensitively. Original missions and saves made from a reloaded save share the same base title. Missions with identical normalized titles share a save history.

F9 and the pause button share confirmation, availability checks, and the restart path. Quick Load uses the native restart eligibility rule, including hosted auto-start sessions. A win or loss still permits a reload. A pending save write or the save cooldown blocks it. The transition reads the chosen save before stopping the current mission and uses the same loading screen, shutdown sequence, and offline host startup as Restart Mission. The loaded Saves-group key is carried into normal sidecar restoration. SaveOnExit skips the transition.

- Create two saves for the current mission and a newer save for a different mission. Use **F9** and the pause button. Check that both select the newest save for the current mission. Repeat while playing from a migrated save and after victory or defeat.
- Enable `ConfirmQuickLoad` and rebind the shortcut. Verify the prompt shows the new shortcut, expires after three seconds, and can be confirmed with either the shortcut or the pause button.
- Press F9 during a save or its cooldown, with no matching save, and as a multiplayer client. Check the corresponding feedback. With an unreadable matching save, check that the active mission stays running.
- With `SaveOnExit` enabled, look for `Quick loading mission save '<name>'.` and `Found sidecar v5 for '<name>'.` on a v5 reload. Check that the transition does not create a new save.

### Restart Mission

The game restarts from `CurrentMission.LoadKey`, which points to the save when the mission runs from one. `RestartOriginal.cs` finds the original mission before `MissionManager.RestartMissionInner` and hands it to the `MissionSaveLoad.TryLoad` call in it. The rest is the game's own restart. The running mission and its `LoadKey` are never changed, so a failed restart leaves it as it was. The new mission has the `LoadKey` of the original, so no sidecar belongs to it. The button in the pause menu and after the end of the mission is the same `RestartMissionButton`.

`SaveStore.IsOriginal` compares the save with the missions of all groups in `MissionGroup.AllGroups`:

- A save with `missionGroup` matches only in that group, a workshop mission by its `workshopId`. A save made while playing from a save takes both over from it.
- An older save, or one renamed by an older version of the mod, which drops both fields, matches by the title in any group. Titles are compared as in Quick Load.
- A folder in User without its mission JSON, or with a `savestate.json`, is not a mission.

If there is not exactly one match, or the mission cannot be read, the game restarts from the save and the mod says so after the loading screen. Several missions with one title are not told apart by their content: a mission can change after the save was made, so the one that fits the save better need not be the original.

Only then does Restart Mission need the save, and the window, **Clean up**, and `MaxSaves` keep it (`Plugin.NeededSave`, looked up once per mission). If the original is found, the save can be deleted while the mission runs. Hosted auto-start and a mission played from the editor restart as without the mod.

- Load a save of a built-in, a User and a workshop mission and choose **Restart Mission**, in the pause menu and after the end of the mission. Look for `Restart Mission starts the original mission [<group>,<name>].` and check that no `Found sidecar` line follows. Restart once more, then make a quick save and check its `mission` and `missionGroup`.
- Rename the folder and JSON of a User mission and restart from its save. Check the message on the screen, that the save loads, and that the window refuses to delete it.
- With an older save, copy a built-in mission to User under the same name. Check that the message names two missions and that the save loads.
- Open **Missions** and the mission selection of a new lobby. Check that there is no Saves tab and no save in Recent, also with only saves in `recent_missions.json`.

### The window with saves

`SavesWindow.cs` builds the window from code on its own canvas, with the font and the button sprite of the menu it opens from. While it is open:

- Root canvases below are not interactable (`CanvasGroup`), so neither a controller nor another mod's Esc reaches their buttons.
- The Rewired keyboard is off and `InputFieldChecker.InsideInputField` is on. `GameplayUI`, `AircraftSelectionMenu`, `CameraControlUI`, and the chase camera's number keys are skipped. The shortcuts of the mod do nothing.
- All of this ends only after the Esc or Pause press that closed the window is released, because the game and the mod can see one press in different frames.

A double-click on a row in load mode calls the same `Load` as the button. In save mode it only selects. `DoubleClick` measures the time from the end of the first click and compares the keys of the saves.

The red Back button copies the text, size and tint of the game's `MenuExit_Button` and does what Esc does: with a question open it goes back to the save, otherwise it closes the window. `SaveMenuPatches.Clone` gives all buttons the mod adds to the game's menus one blue tint. The game uses grey, green, yellow and red there.

**Clean up** is one more question of the window (`Ask.CleanUp`): Back and Esc return to the list. While it is open the list shows all missions, the rows only take the focus, and the filters are hidden. The size of a save is the sum of the files in its folder, read together with the list.

In a mission the window starts with **This mission**. Saves of other missions load from the pause menu too: the restart path stops the session, goes through the main menu scene, and starts the map of the save, as Continue does.

A co-op save opens the multiplayer menu, shows `CreateLobbyModal`, and passes the save to its `OnMissionConfirmed`. The lobby gets the mission's own title, not the name of the save. The same happens to a mission without the single-player tag loaded from the main menu.

### Leaving without saving

The click handlers of `QuitMissionButton` and `RestartMissionButton` ask `Plugin.MayExit` first. Alt+F4 goes through `Application.wantsToQuit`, which can refuse to close. A second try while the warning is open always closes the game. The warning appears if the last save, or the start of the mission, is more than 30 seconds old, and not after victory or defeat, for a client, during loading, or in a mission played from the editor. With `SaveOnExit` on it appears only if that save fails. `Save and exit` makes a named save with an automatic name, so `MaxSaves` never deletes it, and the exit goes on only if it is written.

### Camera view

The optional `cameraView` field records the vanilla cockpit, chase, or orbit view while following the player's own aircraft. It includes chase and orbit zoom and orbit pan and tilt. Continue and the window use the sidecar field. Quick Load uses the live view from the press that starts loading, including when confirmation is enabled. Older sidecars still load without a stored camera view.

The camera restore runs once, one frame after the saved local aircraft spawns and the game sets cockpit view. A camera change during that frame cancels the restore. Saves made with the map open or with an unsupported camera state omit the field. Third-party camera modes remain outside this feature. `General/RestoreCameraView` turns restoration off.

- Save in chase or orbit, switch views, then start the save via **Continue** and **Load Save**. Check for `Restored camera view '<state>'.` and verify the external view's zoom. For orbit, also verify pan and tilt.
- Quick-load the same save from a different view. Check that the live view wins. Repeat with no player aircraft in the save and with the camera setting off.

### Cockpit settings

The optional `cockpit` field records gear, throttle, the custom axis (nozzles), radar, flight assist, auto hover, linked guns, selected weapon and countermeasure, and the target list of the local player's aircraft, in the air and on the ground. It is applied once, a few frames after the saved player aircraft has its player pilot, because the game sets its own defaults until then. Weapons and countermeasures are selected by stepping, and targets through the HUD, so the displays follow.

- Save in flight with gear down, radar off, a missile selected, and two targets, then quick-load. Check that each comes back, and look for `Restored cockpit settings.`

### Known enemy units

The optional `tracking` field records, for each faction, the units it knows, with their last known position and the age of the sighting. Missiles are left out. After mission startup the host reports each unit to its faction through the game's own call, then puts back the saved position and age. Units a sensor has already found again keep the newer sighting.

- Scout a unit outside sensor range, save, and quick-load. Check that it is still on the map, and look for `Restored <count> units known to the factions.`

### World state and unit settings

The optional `world` field records weather, cloud height, wind, their targets and the timers of the game's random changes. It also holds the control value of contested airbases, unit group formations, and the time left on an End Game outcome that is counting down. The game captures airbases 100 times faster in the first ten seconds of a scene. The plugin turns that off when it loads a save with this field.

The optional `traits` field records, per unit, skill, bravery, extra capture strength and defense, unit group, and the faction of map buildings outside airbases. Both fields are applied once after mission startup.

- Save during bad weather with an airbase half captured, then quick-load. Check that both continue, and look for `Restored weather, <count> contested airbases and <count> pending mission ends.` and `Restored settings of <count> units.`

### State audit

`tests/StateAudit` is a separate test plugin that is never shipped. **F7** changes everything a mission outcome can change, and **F6** writes the simple fields of the level, factions, airbases, groups, and units to `BepInEx/audit_<n>.json`. To look for state that the save misses:

1. Press F7, wait for units to settle, press F6 twice, save, and quick-load.
2. Press F6 twice more and run `python tests/StateAudit/compare.py audit_1.json audit_2.json audit_3.json audit_4.json`.
3. Go through each reported field. Steady values that differ after the load are either rebuilt by the game or missing from the save.

Run it after each game update and whenever a new outcome type appears in `NuclearOption.SavedMission.Outcomes`.

### General save and resume checks

- Launch the game with a legacy save and a regular User mission. Look for `Migrated mission save '<name>' to '<path>'.` or `Could not migrate mission save '<name>':`. Check that the legacy save appears in Saves, and the regular mission is still in User and All.
- Save with **F10** and look for `Saved '<name>' to '<path>'.` with the path under `MissionSaves`. Return to the main menu. Use keyboard or controller navigation to reach **Load Save** and **Continue**.
- Choose **Load Save** and check that the window opens. Choose **Continue** with two saves, including a vanilla Domination save as the newest. Check that it starts directly on the default map and logs `Continuing mission save '<name>'.` followed by the sidecar load lines below. With an unreadable newest save, check that the window opens with the reason. With a co-op newest save, check that the create-lobby screen opens with it selected.
- Save in flight, on the map, and from **Save** while paused. Check the confirmation and sound, the two-second repeat guard, and that pause navigation and selection remain usable. The `Saved '<name>' to '<path>'.` line breaks out capture, serialization, and disk time. A client should lack the pause button and receive a host-only message on F10.
- With `SaveOnExit` on, check Quit to Menu, Restart, hosted End Game, and normal application close. Look for one `Save before exit took` line per exit. Repeat after victory or defeat and check that no exit autosave is created. Check a write failure for `Save on exit failed:` and verify that the warning appears with the reason and that **Exit without saving** leaves.
- With a backed-up save library, set `MaxSaves = 2` and make quick saves. Look for `Deleted old quick save '<name>' (MaxSaves = 2)`. Check that the new save, named saves, saves of older versions, and the newest save of every other mission remain.
- With a backed-up save library, open **Clean up** in the main menu and in a mission, with a mouse, a keyboard and a controller. Check that the red rows match the number on the button, that **Newest, stays** and **In use, stays** are never red, that Back and Esc return to the list, and that Continue disappears or changes when its save is deleted.

## What the export captures

The export captures live aircraft, ground vehicles, ships, supply containers, grounded ejected pilots, and missiles in flight. It sets the local player's aircraft as player-controlled and captures aircraft fuel and weapon selections. It also captures current faction funds, warhead stockpiles, reserve settings, and the time of day.

The export updates the ownership of mission-listed airbases and creates overrides for built-in map airbases that lack a mission entry. Carrier and other attached airbases follow their unit's faction. The log counts updated entries and new overrides separately.

Captured units keep their existing unique names where available. Their names are removed from copied scripted spawn lists so the game starts them immediately. Previously spawned units that are now dead, destroyed, or otherwise omitted are removed from those lists too. Units still waiting for their original trigger keep their original entries and spawn instructions. This covers units listed one by one and units spawned as a group. Units already in play lose their list of alternative spawn points, because the game would pick a random one again on load. The game holds back every unit of a group that a spawn outcome names, so units of such a group that are already in play keep their membership in the sidecar only. Destroyed scenery is left out of the export. The export log reports the number of names removed across all scripted spawn lists.

## Objective and building restoration

The sidecar records objective status, running progress, confirmed destroyed unit names, and destroyed or disabled buildings. The host restores buildings and starting units before it resumes objective checks. Completed objectives keep their status without replaying their outcomes. Running objectives resume with their saved progress, and future triggers remain available.

Destroy-unit and spot-unit objectives keep confirmed destroyed targets in their original slots, including targets whose objects are gone. The original completion rules still apply: a destroyed target counts for a destroy-unit objective, while a spot-unit objective only counts targets that were spotted before the save. An in-order objective resumes at the saved slot and evaluates later slots in sequence. A target whose destruction was never recorded can still produce the game's missing-reference warning.

Progress includes the native completion lists for destroy-unit, spot-unit, capture-airbase, reach-waypoint, and complete-other-objective tasks, plus reach-unit progress, wait timers, crash counts, successful-sortie score, and dialogue acknowledgement. The empty objective type stores status only. Disabled repairable buildings use the game's repair system from a newly initialized repair state. Exact building repair progress is outside this snapshot.

## Campaign restoration

- Aircraft and vehicle stock use the native mission faction supplies. The host also restores faction score, escalation, pending bonus income, the excess-funds threshold, runtime economy and deployment parameters, the vehicle reserve, the cargo supply rule, and weapon, airframe, join, and donation restrictions.
- The host restores the local player's faction even when the save has no player aircraft. The saved faction stays locked for that session. The host restores rank, score, progress toward the next rank, and allocation after native startup and faction join. The join preserves the saved faction balance. Saves without a faction, or whose faction is missing from the mission, use the game's faction selection.
- Mission time resumes from the saved elapsed time. Objective wait timers still use their own clocks. Unit and warhead factories get back the product and production interval they had when saved, including changes made by mission outcomes and factories that were switched off, and resume from the saved scheduler deadline. The plugin also aligns the production display at load. The game does not update the warhead factory's display timestamp after each production.
- Named aircraft, vehicles, and ships resume supported weapon counts after each unit finishes initializing its weapons. This includes the host's aircraft if it spawns later. Guns restore loaded rounds, magazines, and the current reload countdown. Missile launchers restore ready rounds and the launch cell. Empty `MountedMissile` racks, including bombs using that component, are hidden and remain available for native rearming. Aircraft also restore flare and chaff counts and accrued sortie score.

## Unit restoration

- Surviving aircraft, ground vehicle, and ship parts restore HP through the game's part-damage callbacks. The plugin clamps HP above structural failure thresholds and suppresses fuel leaks, combat alerts, and AI hit reactions during application.
- Detached non-critical assemblies on surviving units restore after attached-part HP. Native detachment updates the affected systems and includes child parts. Debris is hidden and inert, and the restore skips combat reactions and new fuel leaks or ship flooding. Critical structures such as cockpits and critical ship compartments are omitted.
- Landed aircraft restore pose, velocity, gear, brakes, ignition, and throttle. Player and AI controls resume normally from there. Moving-deck aircraft spawn in the carrier's frame with the carrier's velocity at the contact point. The game's wheel physics then handles contact. If the carrier cannot be matched, the aircraft uses ordinary mission placement and the plugin warns.
- Ground vehicles and ships resume active destinations, remaining scripted waypoints, and hold or anchor state. The game rebuilds their routes. Known target-dependent destinations are dropped with a warning if the target is unavailable.
- An aircraft still clearing its original hangar keeps the bay reserved at its saved pose. Land hangar doors stay open until the aircraft clears the native departure radius. Carrier bays that normally close the elevator doors after launching resume that sequence. Active door cycles in empty bays finish without replaying a queued launch. If the owner or bay cannot be matched, the aircraft uses its ordinary saved placement.

For a new v5 save and reload, look for these lines in `BepInEx/LogOutput.log`:

- `Wrote sidecar v5 for '<mission>':` includes counts for hangar links, empty hangar door cycles, and detached assemblies by root.
- `Found sidecar v5 for '<mission>'.`
- `Restored sidecar v5 for '<mission>':` reports the objective and building counts.
- `Restored sidecar v5 campaign for '<mission>':` reports the campaign counts.
- `Restored sidecar v5 unit state for '<mission>': <count> damaged units, <count> parked aircraft, <count> surface orders, <count> hangar links, <count> detached parts.` The detached count includes child parts restored by the game.
- `Restored sidecar v3 parked aircraft '<unit>'.` also appears for late aircraft and uses the existing v3 subsystem log label. Entries still waiting a minute after startup appear under `Sidecar v3 <section> still pending after 60 seconds:`.
- `Restored sidecar v5 ammo for '<unit>'.` appears once per unit. Pending ammo is listed under `Sidecar ammo still pending after 60 seconds`.
- To test faction restoration, save after losing your aircraft, reload, and look for `Restored sidecar v5 player faction '<faction>'`. Check that the map opens for that faction and allocation and faction funds match the save. If the ledger has to wait, look for `Sidecar player ledger awaiting the local player in saved faction`.
- To test hangars, save while your aircraft or an AI aircraft is inside or rolling out of a hangar. Reload and verify the aircraft keeps its position, the doors allow it to exit, and the bay refuses another spawn until the aircraft clears it and the door cycle finishes. Look for `Restored sidecar v5 hangar link for '<aircraft>' at '<bay>'.` Aircraft that arrive after startup are included in this per-aircraft log. A missing or disabled bay logs `Sidecar could not restore hangar '<bay>' for '<aircraft>':`.
- To test detachments, lose a wing or aileron while still able to fly, save, and reload. Check that the part stays missing, the aircraft handles like it did before the save, and startup shows no kill, crash, or ejection from restoration. Look for `Restored <count> detached parts on '<unit>'.` This line also covers aircraft that spawn after the startup summary.

## Not restored yet

- Critical detachments, stand-alone wheel breaks that leave the attached part intact, fuel leaks and fires, existing ship flooding, wrecks, destruction of scenery and containers built into the map, partial damage to buildings, and exact building repair progress.
- Player-owned airframe inventory, reserve requests, faction deployment and income scheduler phases, and warhead distribution among individual airbases.
- AI aircraft tasks, convoy membership, and specialized task state such as repair assignments, wreck recovery, landing-craft docking, or the remaining duration of a timed hold.
- Cargo and troop counts, sling loads, special flare and smoke mounts, pod and jammer state, launcher rearm queues, rotary rack phase, and gun heat or firing cooldowns.
- Queued hangar launches whose aircraft had yet to spawn, and AI taxi tasks. An unfinished empty bay door cycle resumes while the bay is reserved.
- Pilot ownership or AI state beyond parking. Airborne and waterborne ejected pilots are omitted.
- Missile guidance source, remaining propellant, and exact velocity direction. A missile target is recorded by name when the target is also exported or retained as a live mission-listed static unit. The game resolves that name once at spawn, so a missile can still lose its target if the target spawns later, including the player aircraft.
- Multiplayer clients cannot export or apply the sidecar. A hosted export records the host's aircraft as the player aircraft. Remote clients may still see missing-target warnings or different objective progress for destroyed targets that only the host can resolve.

## Build and install

Build from the project root.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1
```

Run `scripts/install.ps1` to install the Release build into the game's BepInEx plugins folder. The script refuses to install while Nuclear Option is running.

Run `scripts/package.ps1` to build Release and generate `dist/NO_BetterMissionSaveState-<version>.zip`.
