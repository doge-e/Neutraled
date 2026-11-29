using System.Text.Json;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Offline self-test for the battle editor (CLI: ntl-gui.exe mapedit battle-test [data.win] [outDir]).
/// Covers: config validation -> sidecar round-trip -> mod generation -> assertions on the generated structure.
/// It does not launch the game or touch the game root; it only generates into a temporary directory.
/// </summary>
public static class BattleSelfTest
{
    private static int _pass;
    private static int _fail;

    public static int Run(string? dataWin, string? outDir)
    {
        _pass = 0;
        _fail = 0;
        GameData? gd = null;
        try
        {
            if (dataWin != null && File.Exists(dataWin))
            {
                Console.WriteLine("[battle-test] loading " + dataWin);
                gd = new GameData(dataWin);
                Console.WriteLine($"[battle-test] rooms={gd.Rooms.Count()} objects={gd.GameObjects.Count()} sprites={gd.Sprites.Count()}");
            }
            else
            {
                Console.WriteLine("[battle-test] no valid data.win provided; skipping resource name checks (using obj_bloxer_enemy / room_krisroom as defaults)");
            }

            string dir = outDir ?? Path.Combine(Path.GetTempPath(), "ntl-battle-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            Console.WriteLine("[battle-test] output directory " + dir);

            var project = BuildProject(gd, out string expectedRoom);
            var issues = project.Validate(gd);
            Check(issues.All(i => !i.IsError), "validate: 0 errors" + DescribeIssues(issues));

            var bad = BuildProject(gd, out _);
            bad.File.Battles[0].Enemies[0].Object = "obj_definitely_not_in_data_win";
            Check(bad.Validate(gd).Any(i => i.IsError && i.Message.Contains("data.win has no object")),
                "validate: unknown enemy object reports an error");

            var badChoice = BuildProject(gd, out _);
            badChoice.File.Settings.Add(new SettingDef { Id = "bad.choice", Type = "choice", Options = new() });
            Check(badChoice.Validate(gd).Any(i => i.IsError && i.Message.Contains("a choice setting needs at least 2 options")),
                "validate: choice with missing options reports an error");

            // Regression (reported by the user on 2026-11-10: "default DataGridView error -> DataGridViewComboBoxCell value is not valid"):
            // when a combo-box column value is not in Items, WinForms throws and pops up an error dialog. GridSafety is responsible for (1) hooking DataError as a fallback
            // and (2) adding unknown values to Items when writing (not silently rewriting them). Both are exercised here on an STA thread.
            CheckGridSafety();

            // Regression (caught by QA full1): the "is there already a room with this name" check for a new room must compare against the diff baseline.
            // In the editor, assets = the edited data (new rooms are already in it), so using it as the comparison would mark every new room as "a room with that name already exists"
            // -> saving would then never generate a mod. This reproduces the real editing state: apply the new rooms to edited first, then use baseline as the comparison.
            if (gd != null && dataWin != null)
            {
                try
                {
                    var newRoomProj = BuildProject(gd, out _);
                    var edited = new GameData(dataWin);
                    var applyNew = RoomPatchApply.Apply(edited.Data, null, newRoomProj.File.NewRooms);
                    Check(applyNew.RoomsAdded == 1, "validate: new room applied to the edit data (simulating editor memory state)");
                    var editedIssues = newRoomProj.Validate(edited, gd);
                    Check(editedIssues.All(i => !i.IsError),
                        "validate: new room compared against the baseline reports 0 errors (real edit state)" + DescribeIssues(editedIssues));
                    var noBaseIssues = newRoomProj.Validate(edited, null);
                    Check(noBaseIssues.Any(i => i.IsError && i.Message.Contains("already has a room with this name")),
                        "validate: new room is misreported when no baseline is passed (regression guard: baseline must be passed)");
                }
                catch (Exception ex)
                {
                    Check(false, "validate: new-room baseline comparison self-test threw " + ex.Message);
                }
            }
            // Regression (caught by QA full10): after a room is renamed, the bound room and trigger room that point at the old name in battles/dialogues/cutscenes must be renamed too.
            // Otherwise, when editing the baseline, assets no longer contains the old name -> Validate reports "there is no room <old name> in data.win" -> saving succeeds but the mod is never generated.
            if (gd != null)
            {
                var renameProj = BuildProject(gd, out string oldRoomName);
                int refs = renameProj.File.RenameRoomReferences(oldRoomName, oldRoomName + "_renamed");
                Check(refs >= 6, "rename: room references in battles/dialogues/cutscenes renamed together (" + refs + " places)");
                Check(!renameProj.File.Battles.Any(b => b.Room == oldRoomName || b.Trigger.Room == oldRoomName)
                      && !renameProj.File.Dialogues.Any(d => d.Room == oldRoomName || d.Trigger.Room == oldRoomName)
                      && !renameProj.File.Cutscenes.Any(c => c.Room == oldRoomName || c.Trigger.Room == oldRoomName),
                    "rename: old room name no longer appears in the config");
                Check(renameProj.File.Battles.All(b => b.Room == oldRoomName + "_renamed"),
                    "rename: battle-bound room renamed to the new name");
            }
            Check(project.File.Dialogues.Count == 1 && project.File.Settings.Count == 4,
                "validate: self-test project has 1 dialogue + 4 settings");
            Check(project.File.Cutscenes.Count == 1 && project.File.Cutscenes[0].Steps.Count == 9,
                "validate: self-test project has 1 cutscene (9 steps incl. sound/shake/waitinput/vanilla code)");

            // 1) sidecar round-trip
            string winPath = Path.Combine(dir, "ch1-edit.win");
            var sidecar = BattleProject.SidecarFor(winPath);
            project.Save(sidecar);
            Check(File.Exists(sidecar), "sidecar: file written " + sidecar);
            var reloaded = BattleProject.Load(sidecar);
            Check(reloaded.File.Battles.Count == project.File.Battles.Count, "sidecar: battle count matches");
            Check(reloaded.ForInstance(expectedRoom, project.File.Battles[0].InstanceId) != null, "sidecar: battle found by room + instance");
            Check(reloaded.File.Battles[0].Turns[0].Barrages[0].RandomTypes.Count == 2, "sidecar: random barrage type list preserved");
            Check(reloaded.File.Dialogues.Count == 1, "sidecar: dialogue config persisted");
            Check(reloaded.File.Settings.Count == 4, "sidecar: settings persisted");
            Check(reloaded.File.Cutscenes.Count == 1 && reloaded.File.Cutscenes[0].Steps.Count == 9,
                "sidecar: cutscene steps persisted (9 steps incl. the vanilla code step)");
            Check(reloaded.File.Cutscenes[0].Steps.Any(s => s.Kind == "event" && s.Script == "gml_Script_scr_sideb_active"
                        && s.EvObject == "obj_readable" && s.EvType == 3 && s.EvSub == 0),
                "sidecar: cutscene event step keeps object/script/event number");
            Check(reloaded.File.TextOverrides.Count == 1
                  && reloaded.File.TextOverrides[0].Key == "obj_readable_Step_0_gml_5_0"
                  && reloaded.File.TextOverrides[0].Text == "self-test text rewrite",
                "sidecar: vanilla text override persisted");
            Check(reloaded.File.RoomPatches.Count == 1 && reloaded.File.RoomPatches[0].Name == expectedRoom
                  && reloaded.File.RoomPatches[0].InstancesAdd.Count == 1
                  && reloaded.File.RoomPatches[0].InstancesModify.Count == 1
                  && reloaded.File.RoomPatches[0].InstancesRemove.Count == 1
                  && reloaded.File.RoomPatches[0].TilesSet.Count == 1
                  && reloaded.File.RoomPatches[0].TilesSet[0].Cells.Count == 1,
                "sidecar: map diff patch persisted");
            Check(reloaded.File.NewRooms.Count == 1 && reloaded.File.NewRooms[0].Name == "room_ntl_selftest_new",
                "sidecar: new room persisted");
            Check(reloaded.File.Cutscenes[0].Steps.Any(s => s.Kind == "sound" && s.Sound == "snd_text" && Math.Abs(s.Gain - 0.5) < 0.001),
                "sidecar: cutscene sound step keeps sound/gain");
            Check(reloaded.File.Cutscenes[0].Steps.Any(s => s.Kind == "shake" && s.Frames == 20),
                "sidecar: cutscene shake step keeps frame count");
            Check(reloaded.File.Cutscenes[0].Steps.Any(s => s.Kind == "waitinput"),
                "sidecar: cutscene wait-for-input step preserved");
            Check(reloaded.File.Battles[0].TriggerMode == "interact" && reloaded.File.Battles[0].Trigger.PersistOnce,
                "sidecar: battle trigger mode preserved across restarts");
            Check(reloaded.File.Dialogues[0].Mode == "area" && reloaded.File.Dialogues[0].Trigger.PersistOnce,
                "sidecar: dialogue area trigger preserved across restarts");
            var reloadedChoice = reloaded.File.Settings.FirstOrDefault(s => s.Type == "choice");
            Check(reloadedChoice != null && reloadedChoice.Options.Count == 2, "sidecar: choice options preserved");

            // 2) mod generation
            string modsDir = Path.Combine(dir, "mods");
            var result = BattleGenerator.Generate(project, modsDir, gd);
            Check(result.ModDir.StartsWith(modsDir, StringComparison.OrdinalIgnoreCase), "generate: mod lands in the mods directory");
            Check(Directory.Exists(result.ModDir), "generate: mod directory exists");
            Check(result.GmlFiles >= 30, "generate: GML file count " + result.GmlFiles + " >= 30");
            Check(result.ObjectFiles == 13, "generate: 13 object event files (incl. the text object), actual " + result.ObjectFiles);
            Check(result.DataFiles >= 1, "generate: data files " + result.DataFiles);

            string gmlDir = Path.Combine(result.ModDir, "gml");
            Check(Directory.Exists(gmlDir), "generate: gml/ exists");
            var gmlFiles = Directory.GetFiles(gmlDir, "*.gml").Select(Path.GetFileName).ToList();
            Check(gmlFiles.Contains("main.gml"), "generate: main.gml");
            Check(gmlFiles.Contains("ntlb_data.gml"), "generate: ntlb_data.gml");
            Check(gmlFiles.Contains("ntlb_init.gml"), "generate: ntlb_init.gml");
            Check(gmlFiles.Contains("ntlb_frame.gml"), "generate: ntlb_frame.gml");
            Check(gmlFiles.Contains("ntlb_settings_init.gml"), "generate: ntlb_settings_init.gml");
            Check(gmlFiles.Contains("ntlb_cmd_setting.gml"), "generate: ntlb_cmd_setting.gml");
            Check(gmlFiles.Contains("ntlb_feature.gml"), "generate: ntlb_feature.gml");
            Check(gmlFiles.Contains("ntlb_dialogues_init.gml"), "generate: ntlb_dialogues_init.gml");
            Check(gmlFiles.Contains("ntlb_start_dialogue.gml"), "generate: ntlb_start_dialogue.gml");
            Check(gmlFiles.Contains("ntlb_cmd_dialogue.gml"), "generate: ntlb_cmd_dialogue.gml");
            Check(gmlFiles.Contains("ntlb_cutscenes_init.gml"), "generate: ntlb_cutscenes_init.gml");
            Check(gmlFiles.Contains("ntlb_start_cutscene.gml"), "generate: ntlb_start_cutscene.gml");
            Check(gmlFiles.Contains("ntlb_cutscene_tick.gml"), "generate: ntlb_cutscene_tick.gml");
            Check(gmlFiles.Contains("ntlb_cmd_cutscene.gml"), "generate: ntlb_cmd_cutscene.gml");
            Check(gmlFiles.Contains("ntlb_once.gml"), "generate: ntlb_once.gml (one-shot across restarts)");
            Check(gmlFiles.Contains("ntlb_in_interact_zone.gml"), "generate: ntlb_in_interact_zone.gml (vanilla interact rectangle)");
            Check(gmlFiles.Contains("ntlb_show_text.gml"), "generate: ntlb_show_text.gml (screen text)");
            Check(gmlFiles.Contains("ntlb_text_draw.gml"), "generate: ntlb_text_draw.gml (text drawing)");
            Check(gmlFiles.Contains("ntlb_apply_text_overrides.gml"), "generate: ntlb_apply_text_overrides.gml (vanilla text overrides)");
            string overridesGml = File.ReadAllText(Path.Combine(gmlDir, "ntlb_apply_text_overrides.gml"));
            Check(overridesGml.Contains("function ntlb_apply_text_overrides()")
                  && overridesGml.Contains("ntl_set_lang_string")
                  && overridesGml.Contains("obj_readable_Step_0_gml_5_0")
                  && overridesGml.Contains("self-test text rewrite"),
                "generate: text override script writes key/text and calls ntl_set_lang_string");
            string mainGml = File.ReadAllText(Path.Combine(gmlDir, "main.gml"));
            Check(mainGml.Contains("ntlb_apply_text_overrides()"),
                "generate: main.gml applies text overrides (saving the mod is enough)");
            Check(mainGml.Contains("ntlb_init(\""),
                "generate: main.gml embeds this mod's config into the entry point (with several mods coexisting the data travels with main)");
            string initGml = File.ReadAllText(Path.Combine(gmlDir, "ntlb_init.gml"));
            Check(initGml.Contains("function ntlb_init(_dataText)")
                  && initGml.Contains("_txt = _dataText")
                  && initGml.Contains("_txt = ntlb_data_json();"),
                "generate: ntlb_init accepts data passed from the entry point (a no-arg call falls back to ntlb_data_json, keeping old mods compatible)");
            Check(initGml.Contains("ntlb_mod_ids") && initGml.Contains("_first")
                  && initGml.Contains("ntlb_settings_init(1 - _first)")
                  && initGml.Contains("ntlb_dialogues_init(1 - _first)")
                  && initGml.Contains("ntlb_cutscenes_init(1 - _first)"),
                "generate: multiple mods coexist (init runs once; other mods append their own battles/cutscenes/settings)");
            Check(File.ReadAllText(Path.Combine(gmlDir, "ntlb_settings_init.gml")).Contains("ntlb_settings_init(_append)")
                  && File.ReadAllText(Path.Combine(gmlDir, "ntlb_dialogues_init.gml")).Contains("ntlb_dialogues_init(_append)")
                  && File.ReadAllText(Path.Combine(gmlDir, "ntlb_cutscenes_init.gml")).Contains("ntlb_cutscenes_init(_append)"),
                "generate: settings/dialogue/cutscene init supports appending (does not overwrite earlier mods' data)");
            var settingActions = gmlFiles.Where(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"_setting_\d+\.gml$")).ToList();
            Check(settingActions.Count == project.File.Settings.Count,
                "generate: one panel action script per setting (" + settingActions.Count + "/" + project.File.Settings.Count + ")");
            Check(File.ReadAllText(Path.Combine(gmlDir, settingActions[0])).Contains("ntlb_setting_cycle(0)"),
                "generate: panel action calls ntlb_setting_cycle(0)");
            Check(Directory.GetFiles(Path.Combine(result.ModDir, "objects"), "*.gml").Length == 13, "generate: 13 event files under objects/");
            string textObjFile = "gml_Object_" + BattleGenerator.EnemyObjectName("battle.selftest").Replace("_enemy", "") + "_text_Create_0.gml";
            Check(File.Exists(Path.Combine(result.ModDir, "objects", textObjFile)), "generate: text object Create event file exists " + textObjFile);

            string dataGml = File.ReadAllText(Path.Combine(gmlDir, "ntlb_data.gml"));
            Check(dataGml.Contains("function ntlb_data_json()"), "generate: embedded data function exists");
            var embedded = ExtractEmbedded(dataGml);
            var parsed = embedded != null ? BattleJson.Deserialize<BattlesFile>(embedded) : null;
            Check(parsed != null && parsed.Battles.Count == project.File.Battles.Count,
                "generate: embedded JSON parses back and the battle count matches");
            var mainEmbedded = ExtractMainEmbedded(mainGml);
            var mainParsed = mainEmbedded != null ? BattleJson.Deserialize<BattlesFile>(mainEmbedded) : null;
            Check(mainParsed != null
                  && mainParsed.Battles.Count == project.File.Battles.Count
                  && mainParsed.Cutscenes.Count == project.File.Cutscenes.Count,
                "generate: entry-embedded data parses back and matches the sidecar (each mod carries its own data)");
            Check(parsed != null && parsed.Battles.Any(b => b.Turns.Any(t => t.Barrages.Any(g => g.RandomTypes.Count > 0))),
                "generate: embedded JSON keeps random barrages");
            Check(parsed != null && parsed.Battles.Any(b => b.Kind == "overworld" && b.Overworld.Patterns.Count >= 3),
                "generate: all three overworld patterns preserved");
            Check(parsed != null && parsed.Dialogues.Count == 1 && parsed.Dialogues[0].Lines.Count == 3,
                "generate: embedded JSON keeps the dialogue and its 3 text lines");
            Check(parsed != null && parsed.Settings.Count == 4 &&
                  parsed.Settings.Any(s => string.Equals(s.Feature, "battlesEnabled", StringComparison.OrdinalIgnoreCase)),
                "generate: embedded JSON keeps settings and feature bindings");
            Check(parsed != null && parsed.Cutscenes.Count == 1 && parsed.Cutscenes[0].Steps.Count == 9,
                "generate: embedded JSON keeps all 9 cutscene steps");
            Check(parsed != null && parsed.Cutscenes[0].Steps.Any(s => s.Kind == "event" && s.Script == "gml_Script_scr_sideb_active"),
                "generate: embedded JSON keeps the vanilla code step");
            Check(parsed != null && parsed.TextOverrides.Count == 1 && parsed.TextOverrides[0].Text == "self-test text rewrite",
                "generate: embedded JSON keeps the vanilla text override");
            Check(parsed != null && parsed.Cutscenes[0].Steps.Any(s => s.Kind == "sound" && !string.IsNullOrEmpty(s.Sound)),
                "generate: embedded JSON keeps the sound step");
            Check(parsed != null && parsed.Battles.First(b => b.Kind == "encounter").TriggerMode == "interact",
                "generate: embedded JSON keeps the battle trigger mode");
            Check(parsed != null && parsed.Dialogues[0].Mode == "area", "generate: embedded JSON keeps the dialogue trigger mode");

            string modJsonPath = Path.Combine(result.ModDir, "mod.json");
            Check(File.Exists(modJsonPath), "generate: mod.json");
            using (var doc = JsonDocument.Parse(File.ReadAllText(modJsonPath)))
            {
                var root = doc.RootElement;
                Check(root.TryGetProperty("id", out var idEl) && idEl.GetString() == project.File.Mod.Id, "generate: mod.json id");
                Check(root.TryGetProperty("objects", out var objs) && objs.GetArrayLength() >= 4, "generate: mod.json objects >= 4 (incl. the text object)");
                Check(root.TryGetProperty("main", out var mainEl) && mainEl.GetString() == "main", "generate: mod.json main=main");
                var hasPatch = root.TryGetProperty("roomPatches", out var patches) && patches.ValueKind == JsonValueKind.Array;
                Check(hasPatch && patches.GetArrayLength() == 1, "generate: mod.json has a roomPatches section");
                if (hasPatch && patches.GetArrayLength() == 1)
                {
                    var p0 = patches[0];
                    Check(p0.TryGetProperty("name", out var pn) && pn.GetString() == expectedRoom, "generate: roomPatches target room");
                    Check(p0.TryGetProperty("instancesAdd", out var ia) && ia.ValueKind == JsonValueKind.Array && ia.GetArrayLength() == 1,
                        "generate: roomPatches added instances serialized");
                    Check(p0.TryGetProperty("tilesSet", out var ts) && ts.ValueKind == JsonValueKind.Array && ts.GetArrayLength() == 1,
                        "generate: roomPatches tile writes serialized");
                    Check(p0.TryGetProperty("width", out _) == false, "generate: roomPatches omits unchanged fields (width absent)");
                }
                Check(root.TryGetProperty("rooms", out var roomsEl) && roomsEl.ValueKind == JsonValueKind.Array
                      && roomsEl.GetArrayLength() == 1 && roomsEl[0].GetProperty("name").GetString() == "room_ntl_selftest_new",
                    "generate: mod.json has a rooms section (new rooms)");
            }

            string roomPatchCopy = Path.Combine(result.ModDir, "files", "Neutraled", "editor", "roomPatches.json");
            Check(File.Exists(roomPatchCopy), "generate: files/Neutraled/editor/roomPatches.json shipped with the package");

            string shipped = Path.Combine(result.ModDir, "files", "Neutraled", "ntl_battle", "battles.json");
            Check(File.Exists(shipped), "generate: files/ also ships a copy of battles.json");
            var shippedModel = BattleJson.Deserialize<BattlesFile>(File.ReadAllText(shipped));
            Check(shippedModel != null && shippedModel.Battles.Count == project.File.Battles.Count, "generate: shipped JSON battle count matches");

            string readme = Path.Combine(result.ModDir, "README.md");
            Check(File.Exists(readme) && new FileInfo(readme).Length > 100, "generate: README.md generated");
            Check(File.ReadAllText(readme).Contains("Mod settings") && File.ReadAllText(readme).Contains("Dialogue only")
                  && File.ReadAllText(readme).Contains("Cutscenes"),
                "generate: README documents dialogue/settings/cutscene usage");
            Check(File.ReadAllText(readme).Contains("Map/room changes") && File.ReadAllText(readme).Contains("roomPatches"),
                "generate: README documents the map change section");

            // 2b) two on-device regression fixes for the runtime templates (guards against a comeback; both bugs showed up as "the feature silently does nothing")
            string battleTick = File.ReadAllText(Path.Combine(gmlDir, "ntlb_battle_tick.gml"));
            int wipeIdx = battleTick.IndexOf("party wiped out", StringComparison.Ordinal);
            int ctrlIdx = battleTick.IndexOf("obj_battlecontroller", StringComparison.Ordinal);
            Check(wipeIdx >= 0 && ctrlIdx > wipeIdx,
                "generate: party wipe check precedes battlecontroller (defeat is still detected when the controller/hero are destroyed on the same frame as GAME OVER)");
            string frameGml = File.ReadAllText(Path.Combine(gmlDir, "ntlb_frame.gml"));
            int tickIdx = frameGml.IndexOf("ntlb_battle_tick()", StringComparison.Ordinal);
            int mcIdx = frameGml.IndexOf("var _mc = _mc0", StringComparison.Ordinal);
            Check(tickIdx >= 0 && mcIdx > tickIdx,
                "generate: battle supervision precedes the main character existence guard (otherwise tick never runs after a party wipe)");
            Check(frameGml.Contains("ntlb_cutscene_tick()") && frameGml.Contains("ntlb_dialogue_tick()"),
                "generate: cutscene/dialogue tick still comes after the main character guard");
            Check(File.ReadAllText(Path.Combine(gmlDir, "ntlb_show_text.gml")).Contains("[text]"),
                "generate: screen text logs before attempting to draw (evidence is captured even without a text object)");
            string cutTick = File.ReadAllText(Path.Combine(gmlDir, "ntlb_cutscene_tick.gml"));
            Check(cutTick.Contains("[cutscene] sound") && cutTick.Contains("[cutscene] shake") && cutTick.Contains("waiting for a key"),
                "generate: sound/shake/wait-for-key cutscene branches all present");
            Check(cutTick.Contains("_kind == \"event\" || _kind == \"script\"")
                && cutTick.Contains("script_execute(_si)")
                && cutTick.Contains("[cutscene] vanilla code executed")
                && cutTick.Contains("instance_find(_oi, 0)"),
                "generate: cutscene event/script steps run vanilla code (nearest instance → with script_execute)");
            Check(project.File.Mod.Leaf == "chapter1" && result.ModDir.Replace('\\','/').EndsWith("/chapter1", StringComparison.Ordinal),
                "generate: output directory = mods/<id>/<author>/<leaf> (leaf=" + project.File.Mod.Leaf + ")");

            // 3) trigger conditions are filled in automatically from the map entity
            var generated = parsed?.Battles.FirstOrDefault(b => b.Kind == "encounter");
            Check(generated != null && generated.Room == expectedRoom, "generate: battle-bound room filled automatically");
            Check(generated != null && generated.Trigger.Room == expectedRoom, "generate: trigger.room filled automatically");
            Check(generated != null && generated.InstanceId == project.File.Battles[0].InstanceId, "generate: instance ID preserved");
            var generatedDialogue = parsed?.Dialogues.FirstOrDefault();
            Check(generatedDialogue != null && generatedDialogue.Room == expectedRoom, "generate: dialogue-bound room filled automatically");
            Check(generatedDialogue != null && generatedDialogue.Trigger.Room == expectedRoom, "generate: dialogue trigger.room filled automatically");
            Check(generatedDialogue != null && generatedDialogue.InstanceId == project.File.Dialogues[0].InstanceId, "generate: dialogue instance ID preserved");

            // 3b) new room-diff capabilities: room rename / layer add and remove (with contents) / whole-layer replacement of legacy tiles /
            //     new rooms with initial layers / deleting a vanilla room = removing it from the room order (removeFromOrder)
            if (gd != null && dataWin != null)
            {
                GameData? editGd = null;
                GameData? orderGd = null;
                try
                {
                    editGd = new GameData(dataWin);
                    var editedData = editGd.Data;
                    var baseOrder = gd.Data.GeneralInfo?.RoomOrder;
                    var editedOrder = editedData.GeneralInfo?.RoomOrder;
                    Check(baseOrder != null && editedOrder != null && baseOrder.Count > 0, "roomdiff: data has a room order table");
                    if (baseOrder != null && editedOrder != null && baseOrder.Count > 0)
                    {
                        int baseOrderCount = baseOrder.Count;
                        int baseRoomCount = gd.Data.Rooms.Count;
                        var lastRoom = editedData.Rooms[editedData.Rooms.Count - 1];
                        string removedName = GameData.Name(lastRoom.Name);

                        // (a) the room is kept and only removed from edited's RoomOrder (= the reversible form of deleting a vanilla room in the editor)
                        for (int i = editedOrder.Count - 1; i >= 0; i--)
                            if (editedOrder[i] != null && ReferenceEquals(editedOrder[i].Resource, lastRoom))
                                editedOrder.RemoveAt(i);
                        var orderDiff = RoomDiff.Build(gd.Data, editedData);
                        Check(orderDiff.Patches.Any(p => p.Name == removedName && p.RemoveFromOrder == true),
                            "roomdiff: room kept, only removed from RoomOrder → removeFromOrder produced");
                        Check(orderDiff.NewRooms.Count == 0, "roomdiff: removing from the order produces no new rooms");

                        orderGd = new GameData(dataWin);
                        var orderApplied = RoomPatchApply.Apply(orderGd.Data, orderDiff.Patches, null);
                        int orderAfter = orderGd.Data.GeneralInfo?.RoomOrder?.Count ?? 0;
                        Check(orderApplied.RoomsRemovedFromOrder == 1 && orderAfter == baseOrderCount - 1,
                            "roompatch: applying removeFromOrder drops the room order by 1");
                        Check(orderGd.Data.Rooms.Count == baseRoomCount
                              && orderGd.Data.Rooms.Any(r => GameData.Name(r.Name) == removedName),
                            "roompatch: removeFromOrder keeps the room asset (data.Rooms count unchanged)");

                        var twice = RoomPatchApply.Apply(orderGd.Data, orderDiff.Patches, null);
                        int orderTwice = orderGd.Data.GeneralInfo?.RoomOrder?.Count ?? 0;
                        Check(twice.RoomsRemovedFromOrder == 0 && orderTwice == baseOrderCount - 1,
                            "roompatch: applying removeFromOrder twice does not remove twice (idempotent)");

                        // "save -> reopen (already removed) -> save again": the patch must still be produced against the vanilla baseline, and the room must not silently be put back into the order
                        var orderRediff = RoomDiff.Build(gd.Data, orderGd.Data);
                        Check(orderRediff.ChangeCount == 1
                              && orderRediff.Patches.Any(p => p.Name == removedName && p.RemoveFromOrder == true),
                            "roomdiff: diffing the applied data again still yields removeFromOrder (save → reopen → save loses nothing)");

                        // (b) rename + layer add/remove (with instances / native tiles / legacy tiles) + a new room with initial layers
                        UndertaleRoom? tr = null;
                        int trIdx = -1;
                        for (int i = 0; i < editedData.Rooms.Count - 1 && i < gd.Data.Rooms.Count - 1; i++)
                        {
                            var cand = editedData.Rooms[i];
                            if (cand?.Layers != null && cand.Layers.Count >= 2) { tr = cand; trIdx = i; break; }
                        }
                        Check(tr != null && trIdx >= 0, "roomdiff: found a multi-layer room to test (>=2 layers)");
                        if (tr != null && trIdx >= 0)
                        {
                            var btr = gd.Data.Rooms[trIdx];
                            string oldRoom = GameData.Name(tr.Name);
                            string newName = oldRoom + "_rp_rename";

                            // Add an empty assets layer symmetrically on both sides: a whole-layer legacy tile replacement needs "a layer of that name in the baseline"
                            var eAssets = RoomEdit.AddAssetsLayer(editedData, tr, "ntl_rp_assets", 200);
                            RoomEdit.AddAssetsLayer(gd.Data, btr, "ntl_rp_assets", 200);
                            var spr = editGd.Sprites.FirstOrDefault(s => s?.Textures != null && s.Textures.Count > 0);
                            Check(spr != null, "roomdiff: found a sprite usable for legacy tiles");
                            if (spr != null)
                            {
                                var tile = RoomEdit.AddTile(editedData, tr, eAssets, RoomEdit.MakeTileBrush(editedData, spr), 5, 7);
                                Check(tile != null, "roomdiff: legacy tile added to the edit data");
                            }

                            // Delete one non-assets layer (the room keeps at least one layer)
                            var delLayer = tr.Layers.FirstOrDefault(l => l != null
                                && l.LayerType != UndertaleRoom.LayerType.Assets && !ReferenceEquals(l, eAssets));
                            string delName = delLayer == null ? "" : GameData.Name(delLayer.LayerName);
                            Check(delLayer != null && RoomEdit.RemoveLayer(tr, delLayer), "roomdiff: removed one vanilla layer");

                            RoomEdit.RenameRoom(editedData, tr, newName);

                            var eInst = RoomEdit.AddInstanceLayer(editedData, tr, "ntl_rp_inst", 210);
                            var obj = editGd.GameObjects.FirstOrDefault(o => o != null
                                && !string.IsNullOrWhiteSpace(GameData.Name(o.Name)));
                            Check(obj != null && RoomEdit.AddInstance(editedData, tr, eInst, obj, 40, 60,
                                    RoomEdit.NextInstanceId(editedData)) != null,
                                "roomdiff: added an instance layer with 1 instance");

                            var eTiles = RoomEdit.AddTileLayer(editedData, tr, "ntl_rp_tiles", 211);
                            var rows = eTiles?.TilesData?.TileData;
                            Check(rows != null && rows.Length > 1 && rows[0].Length > 1, "roomdiff: added a native tile layer (writable cells)");
                            if (rows != null && rows.Length > 1 && rows[0].Length > 1)
                            {
                                rows[0][0] = 5;
                                rows[1][1] = 6;
                                eTiles!.TilesData!.TileDataUpdated();
                            }

                            // New rooms need initial contents too (instance layer + tile layer)
                            var newRoom = RoomEdit.CreateBlankRoom(editedData, editedData.Rooms[0], "room_ntl_rp_new");
                            var niLayer = RoomEdit.AddInstanceLayer(editedData, newRoom, "ntl_rp_new_inst", 300);
                            if (obj != null)
                                RoomEdit.AddInstance(editedData, newRoom, niLayer, obj, 80, 90, RoomEdit.NextInstanceId(editedData));
                            var ntLayer = RoomEdit.AddTileLayer(editedData, newRoom, "ntl_rp_new_tiles", 301);
                            var nRows = ntLayer?.TilesData?.TileData;
                            if (nRows != null && nRows.Length > 0 && nRows[0].Length > 0)
                            {
                                nRows[0][0] = 7;
                                ntLayer!.TilesData!.TileDataUpdated();
                            }

                            // Then remove the renamed room from the order as well: verifies removeFromOrder coexists with the other diff fields
                            for (int i = editedOrder.Count - 1; i >= 0; i--)
                                if (editedOrder[i] != null && ReferenceEquals(editedOrder[i].Resource, tr))
                                    editedOrder.RemoveAt(i);

                            var diff = RoomDiff.Build(gd.Data, editedData);
                            var renamed = diff.Patches.FirstOrDefault(p => p.Name == oldRoom);
                            Check(renamed != null && renamed.Rename == newName, "roomdiff: room rename recorded in the diff");
                            Check(renamed != null && renamed.LayersRemove.Contains(delName), "roomdiff: layer deletion recorded in the diff");
                            Check(renamed != null && renamed.RemoveFromOrder == true, "roomdiff: order removal coexists with rename/layer fields");
                            Check(renamed != null && renamed.LayersAdd.Any(l => l.Name == "ntl_rp_inst" && l.Instances.Count == 1),
                                "roomdiff: added instance layer has 1 instance");
                            Check(renamed != null && renamed.LayersAdd.Any(l => l.Name == "ntl_rp_tiles" && l.Tiles.Count >= 2),
                                "roomdiff: added tile layer has 2 cells");
                            Check(renamed != null && renamed.LegacyTilesSet.Any(lt => lt.Layer == "ntl_rp_assets" && lt.Tiles.Count == 1),
                                "roomdiff: whole-layer legacy tile replacement recorded in the diff");
                            var newDef = diff.NewRooms.FirstOrDefault(n => n.Name == "room_ntl_rp_new");
                            Check(newDef != null && newDef.Layers.Count > 0, "roomdiff: new room with initial layers recorded in the diff");
                            Check(diff.ChangeCount > 0, "roomdiff: change count > 0");

                            // Validate before generating the mod (gd is still the baseline here, nothing has been re-applied yet)
                            var rpProj = BuildProject(gd, out _);
                            rpProj.File.RoomPatches = diff.Patches;
                            rpProj.File.NewRooms = diff.NewRooms;
                            rpProj.Normalize();
                            var rpIssues = rpProj.Validate(gd);
                            Check(rpIssues.All(i => !i.IsError), "generate: new diff fields validate with 0 errors" + DescribeIssues(rpIssues));

                            string modsDir2 = Path.Combine(dir, "mods2");
                            var rpResult = BattleGenerator.Generate(rpProj, modsDir2, gd);
                            using (var rpDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(rpResult.ModDir, "mod.json"))))
                            {
                                var root = rpDoc.RootElement;
                                var p0 = root.GetProperty("roomPatches").EnumerateArray()
                                    .FirstOrDefault(x => x.GetProperty("name").GetString() == oldRoom);
                                Check(p0.ValueKind == JsonValueKind.Object
                                      && p0.TryGetProperty("rename", out var rn) && rn.GetString() == newName,
                                    "generate: mod.json has rename");
                                Check(p0.ValueKind == JsonValueKind.Object
                                      && p0.TryGetProperty("layersAdd", out var la) && la.ValueKind == JsonValueKind.Array && la.GetArrayLength() >= 2,
                                    "generate: mod.json has layersAdd");
                                Check(p0.ValueKind == JsonValueKind.Object
                                      && p0.TryGetProperty("layersRemove", out var lr) && lr.ValueKind == JsonValueKind.Array && lr.GetArrayLength() >= 1,
                                    "generate: mod.json has layersRemove");
                                Check(p0.ValueKind == JsonValueKind.Object
                                      && p0.TryGetProperty("legacyTilesSet", out var lts) && lts.ValueKind == JsonValueKind.Array && lts.GetArrayLength() >= 1,
                                    "generate: mod.json has legacyTilesSet");
                                Check(p0.ValueKind == JsonValueKind.Object && p0.TryGetProperty("removeFromOrder", out var rfo)
                                      && rfo.ValueKind == JsonValueKind.True,
                                    "generate: mod.json has removeFromOrder");
                                var nr0 = root.GetProperty("rooms").EnumerateArray()
                                    .FirstOrDefault(x => x.GetProperty("name").GetString() == "room_ntl_rp_new");
                                Check(nr0.ValueKind == JsonValueKind.Object
                                      && nr0.TryGetProperty("layers", out var nls) && nls.GetArrayLength() > 0,
                                    "generate: mod.json new rooms have layers");
                            }
                            string rpReadme = File.ReadAllText(Path.Combine(rpResult.ModDir, "README.md"));
                            Check(rpReadme.Contains("rename") && rpReadme.Contains("layer") && rpReadme.Contains("removed from room order"),
                                "generate: README documents rename/layer/removal");

                            // Re-apply: one pass of rename + layer add/remove + legacy tiles + new room + two order removals
                            var applied = RoomPatchApply.Apply(gd.Data, diff.Patches, diff.NewRooms);
                            Check(applied.RoomsPatched >= 1 && applied.RoomsRenamed == 1, "roompatch: rename applied back");
                            Check(applied.RoomsRemovedFromOrder == 2, "roompatch: order removal applied back (renamed room + removed room)");
                            Check(applied.LayersRemoved >= 1 && applied.LayersAdded >= 2, "roompatch: layer add/remove applied back");
                            Check(applied.LegacyTilesWritten >= 1, "roompatch: legacy tiles applied back");
                            Check(applied.RoomsAdded == 1, "roompatch: new room applied back");

                            var again = RoomDiff.Build(gd.Data, editedData);
                            Check(again.ChangeCount == 0 && again.NewRooms.Count == 0,
                                "roomdiff: diff after applying back is empty (removed order is not stacked twice)"
                                + (again.ChangeCount > 0 ? " (ChangeCount=" + again.ChangeCount + ")" : ""));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "roomdiff: rename/layer/legacy tile/order-removal self-test threw " + ex.Message);
                }
                finally
                {
                    orderGd?.Dispose();
                    editGd?.Dispose();
                }
            }

            // 4) cleanup
            try { Directory.Delete(dir, true); } catch { }
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("[battle-test] error: " + ex);
        }
        finally
        {
            gd?.Dispose();
        }

        Console.WriteLine($"[battle-test] PASS={_pass} FAIL={_fail}");
        Console.WriteLine(_fail == 0 ? "BATTLE-TEST PASS" : "BATTLE-TEST FAIL");
        return _fail == 0 ? 0 : 1;
    }

    public static BattleProject BuildProject(GameData? gd, out string room)
    {
        var roomName = "room_krisroom";
        uint instanceId = 100001;
        if (gd != null)
        {
            var r = gd.Rooms.FirstOrDefault(x => GameData.Name(x.Name) == roomName) ?? gd.Rooms.First();
            roomName = GameData.Name(r.Name);
            var inst = RoomEdit.AllInstances(r).Select(t => t.Inst).FirstOrDefault();
            if (inst != null) instanceId = inst.InstanceID;
        }

        var project = new BattleProject();
        project.File.Mod = new BattleModInfo
        {
            Id = "battle.selftest",
            Name = "Battle Selftest",
            Author = "Neutraled",
            Version = "1.0.0",
            Leaf = "chapter1",
            Description = "For the generator self-test",
        };

        // Use the custom enemy object that the generator creates with the mod: it exists in every chapter's output and does not depend on the vanilla enemy object's
        // parent event (chapter 2's obj_monsterparent.Other_25 reads recruitable, and the old dummy had no such variable).
        string enemyObj = BattleGenerator.EnemyObjectName("battle.selftest");
        var encounter = new BattleDef
        {
            Id = "selftest_encounter",
            Name = "Self-test encounter",
            Kind = "encounter",
            Room = roomName,
            InstanceId = instanceId,
            ObjectName = "obj_bloxer_enemy",
            InstanceX = 160,
            InstanceY = 120,
            RoundLimit = 3,
            StartingTension = 0,
            Enemies =
            {
                new EnemyDef { Object = enemyObj, Name = "Bloxer", Sprite = "spr_heart", Hp = 80, At = 6, Df = 1, Acts = { "Check", "Talk" } },
                new EnemyDef { Object = enemyObj, Name = "Hathy", Sprite = "spr_heartsmall", Hp = 60 },
            },
            Turns =
            {
                new TurnDef
                {
                    Message = "Turn 1",
                    Duration = 240,
                    // A barrage type is the template index of obj_dbulletcontroller in the "target chapter", and means something different across chapters
                    // (26/27 in chapter 2 are Rouxls-only attacks that reference a missing obj_rouxls_enemy and crash).
                    // The self-test uses the generic templates 0 (ring) / 1 (top and bottom edges) that exist in every chapter, so ch1/ch2 both run.
                    Barrages = { new BarrageDef { Type = 0, Count = 2, Ratio = 1.0, RandomTypes = { 0, 1 } } },
                },
                new TurnDef
                {
                    Message = "Turn 2",
                    Duration = 200,
                    Barrages =
                    {
                        new BarrageDef { Type = 1, Count = 1, Ratio = 1.2 },
                        new BarrageDef { Type = 0, Count = 2, Damage = 8 },
                    },
                },
                new TurnDef { Message = "Turn 3 (random)", Duration = 180, Barrages = { new BarrageDef { Type = 0, Count = 1, RandomRatio = 0.2 } } },
            },
        };
        encounter.Trigger.Room = roomName;
        encounter.Trigger.Radius = 40;
        encounter.Trigger.PersistOnce = true;
        encounter.TriggerMode = "interact";
        encounter.Victory.SetFlags.Add(900);
        encounter.Victory.Message = "Self-test victory";
        project.File.Battles.Add(encounter);

        var overworld = new BattleDef
        {
            Id = "selftest_overworld",
            Name = "Self-test overworld barrage",
            Kind = "overworld",
            Room = roomName,
            InstanceId = instanceId + 1,
            ObjectName = "obj_testoverworldenemy",
            InstanceX = 320,
            InstanceY = 180,
            Overworld =
            {
                Mode = "danmaku",
                Duration = 420,
                ContactDamage = 4,
                EnemyRadius = 18,
                Patterns =
                {
                    new PatternDef { Kind = "rain", Interval = 20, Count = 3, Speed = 3.0, Spread = 24, Damage = 4, Life = 180 },
                    new PatternDef { Kind = "ring", Interval = 40, Count = 8, Speed = 2.0, Damage = 3, Life = 150, RandomCount = 2 },
                    new PatternDef { Kind = "aim", Interval = 30, Count = 1, Speed = 4.0, Damage = 5, Angle = 90, RandomAngle = 5 },
                },
            },
        };
        overworld.Trigger.Room = roomName;
        overworld.Trigger.Radius = 60;
        overworld.Victory.SetFlags.Add(901);
        overworld.Defeat.SetFlags.Add(902);
        project.File.Battles.Add(overworld);

        // Pure dialogue: bound to another instance in the same room; when the player comes close and presses Z, three lines are played and flag 903 is set at the end.
        var dialogue = new DialogueDef
        {
            Id = "selftest_dialogue",
            Name = "Self-test pure dialogue",
            Room = roomName,
            InstanceId = instanceId + 2,
            ObjectName = "obj_readable",
            InstanceX = 240,
            InstanceY = 140,
            Mode = "area",
            Speaker = "Demo character",
            Lines =
            {
                "This is the first line of the self-test dialogue.",
                "Second line: the dialogue editor writes these texts into the generated mod's config.",
                "Third line ends and sets story flag 903.",
            },
        };
        dialogue.Trigger.Room = roomName;
        dialogue.Trigger.Radius = 64;
        dialogue.Trigger.Once = true;
        dialogue.Trigger.PersistOnce = true;
        dialogue.End.SetFlags.Add(903);
        dialogue.End.Message = "Self-test dialogue end";
        project.File.Dialogues.Add(dialogue);

        // Simple cutscene: bound to an instance in the same room; after the player presses Z it walks, faces, changes action, plays two dialogue lines and finally sets flag 904.
        var cutscene = new CutsceneDef
        {
            Id = "selftest_cutscene",
            Name = "Self-test cutscene",
            Room = roomName,
            InstanceId = instanceId + 3,
            ObjectName = "obj_readable",
            InstanceX = 260,
            InstanceY = 150,
            Mode = "interact",
        };
        cutscene.Trigger.Room = roomName;
        cutscene.Trigger.Radius = 72;
        cutscene.Trigger.Once = true;
        cutscene.Trigger.PersistOnce = true;
        cutscene.Steps.Add(new CutsceneStep { Kind = "face", Actor = "player", Direction = "left" });
        cutscene.Steps.Add(new CutsceneStep { Kind = "move", Actor = "player", X = 200, Y = 150, Frames = 20 });
        cutscene.Steps.Add(new CutsceneStep { Kind = "action", Actor = "player", Sprite = "spr_heart", ImageIndex = 0, ImageSpeed = 0, Frames = 10 });
        cutscene.Steps.Add(new CutsceneStep
        {
            Kind = "dialogue",
            Lines = { "Self-test cutscene: movement and turning done.", "Sets story flag 904 after the second line." },
        });
        cutscene.Steps.Add(new CutsceneStep { Kind = "sound", Sound = "snd_text", Gain = 0.5 });
        cutscene.Steps.Add(new CutsceneStep { Kind = "shake", Frames = 20, X = 4 });
        cutscene.Steps.Add(new CutsceneStep { Kind = "waitinput", Frames = 30 });
        // Non-simple cutscene: references a vanilla event directly (an object Step event) and runs it on the nearest instance of that object.
        cutscene.Steps.Add(new CutsceneStep
        {
            Kind = "event",
            EvObject = "obj_readable",
            Script = "gml_Script_scr_sideb_active",
            EvType = 3,
            EvSub = 0,
            Frames = 0,
            Note = "Step 0",
        });
        cutscene.Steps.Add(new CutsceneStep { Kind = "flag", SetFlags = { 904 } });
        cutscene.End.Message = "Self-test cutscene end";
        project.File.Cutscenes.Add(cutscene);

        // Vanilla dialogue text override: overrides by lang key; applied by ntl_set_lang_string when the mod is generated.
        project.File.TextOverrides.Add(new TextOverrideDef
        {
            Key = "obj_readable_Step_0_gml_5_0",
            Text = "self-test text rewrite",
            Room = roomName,
            ObjectName = "obj_readable",
            EventName = "Step_0",
            Original = "Original (self-test)",
        });

        // Map/room diff: change room header fields + add/modify/delete instances + one tile cell, plus an empty room.
        // These only go into the roomPatches / rooms sections of mod.json and are injected into the output by the builder at deploy time.
        project.File.RoomPatches.Add(new RoomPatch
        {
            Name = roomName,
            Speed = 30,
            InstancesAdd =
            {
                new RoomInstancePatch { Object = "obj_readable", X = 64, Y = 96, Layer = "" },
            },
            InstancesModify =
            {
                new RoomInstancePatch { InstanceId = instanceId, X = 200, Y = 160 },
            },
            InstancesRemove = { new RoomInstanceRef { InstanceId = instanceId + 900 } },
            TilesSet =
            {
                new RoomTileSet { Layer = "", Cells = { new RoomTileCell { X = 1, Y = 1, Value = 0 } } },
            },
        });
        project.File.NewRooms.Add(new NewRoomDef { Name = "room_ntl_selftest_new", Width = 640, Height = 480 });

        // Mod settings: two bools (battle / dialogue switches), an int (barrage damage %), a choice (demo difficulty).
        project.File.Settings.Add(new SettingDef
        {
            Id = "battle.enabled",
            Label = "Battle system",
            Type = "bool",
            Value = "1",
            Feature = "battlesEnabled",
            Description = "When off, battles no longer trigger or start automatically",
        });
        project.File.Settings.Add(new SettingDef
        {
            Id = "dialog.enabled",
            Label = "Pure dialogue",
            Type = "bool",
            Value = "1",
            Feature = "dialoguesEnabled",
            Description = "When off, pure dialogue entities on the map no longer respond",
        });
        project.File.Settings.Add(new SettingDef
        {
            Id = "barrage.damage",
            Label = "Barrage damage",
            Type = "int",
            Value = "100",
            Min = 0,
            Max = 200,
            Step = 25,
            Feature = "barrageDamagePercent",
            Description = "Barrage damage percentage, applied live",
        });
        project.File.Settings.Add(new SettingDef
        {
            Id = "demo.mode",
            Label = "Demo difficulty",
            Type = "choice",
            Value = "normal",
            Feature = "none",
            Description = "Only demonstrates the choice type",
            Options =
            {
                new SettingOption { Label = "Normal", Value = "normal" },
                new SettingOption { Label = "Hard", Value = "hard" },
            },
        });

        project.Normalize();
        room = roomName;
        return project;
    }

    /// <summary>Extracts the embedded JSON from ntlb_init("...") in main.gml (the inverse of the escaping used when writing it).</summary>
    private static string? ExtractMainEmbedded(string mainGml)
    {
        int a = mainGml.IndexOf("ntlb_init(\"", StringComparison.Ordinal);
        if (a < 0) return null;
        a += "ntlb_init(\"".Length;
        int b = mainGml.IndexOf("\");", a, StringComparison.Ordinal);
        if (b <= a) return null;
        var raw = mainGml.Substring(a, b - a);
        return raw.Replace("\\\\", "\\").Replace("\\\"", "\"");
    }

    /// <summary>Extracts the JSON of the return "..." from ntlb_data.gml (the inverse of the escaping used when writing it).</summary>
    private static string? ExtractEmbedded(string dataGml)
    {
        int a = dataGml.IndexOf("return \"", StringComparison.Ordinal);
        if (a < 0) return null;
        a += "return \"".Length;
        int b = dataGml.LastIndexOf('"');
        if (b <= a) return null;
        var raw = dataGml.Substring(a, b - a);
        return raw.Replace("\\\\", "\\").Replace("\\\"", "\"");
    }

    private static string DescribeIssues(List<ValidationIssue> issues)
    {
        if (issues.Count == 0) return "";
        return " (" + string.Join(" / ", issues.Select(i => i.Message)) + ")";
    }

    /// <summary>DataGridView combo-box column regression: an unknown value must not throw "DataGridViewComboBoxCell value is not valid" and must really be written in.</summary>
    private static void CheckGridSafety()
    {
        Exception? err = null;
        bool ok = false;
        var t = new Thread(() =>
        {
            try
            {
                using var grid = new DataGridView();
                var col = new DataGridViewComboBoxColumn { HeaderText = "kind" };
                col.Items.AddRange("rain", "ring");
                grid.Columns.Add(col);
                grid.Rows.Add();
                GridSafety.Attach(grid);                                   // DataError fallback
                GridSafety.SetComboValue(grid.Rows[0], 0, "wall");         // the value is not in Items
                ok = col.Items.Contains("wall") && grid.Rows[0].Cells[0].Value?.ToString() == "wall";
            }
            catch (Exception ex) { err = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Check(ok && err == null,
            "grid: unknown values in a combo column are added to Items automatically (no more DataGridView error box)"
            + (err != null ? " —— " + err.GetType().Name + ": " + err.Message : ""));
    }

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine("  PASS  " + what); }
        else { _fail++; Console.WriteLine("  FAIL  " + what); }
    }
}
