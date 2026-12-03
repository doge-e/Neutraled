using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NtlMapEdit;

// ------------------------------------------------------------------ Model
// The editor / generator / runtime all share this one schema; at runtime the JSON is read by GML with json_parse into a struct.

public sealed class BattlesFile
{
    public int Version { get; set; } = 1;
    public BattleModInfo Mod { get; set; } = new();
    public List<BattleDef> Battles { get; set; } = new();
    /// <summary>Dialogue-only config (bound to a map entity; the generated mod plays it when the player walks up and presses Z).</summary>
    public List<DialogueDef> Dialogues { get; set; } = new();
    /// <summary>Simple cutscene: bound to a map entity, triggered by Z or by walking into the radius; drives the character through movement/turning/action changes/dialogue step by step.</summary>
    public List<CutsceneDef> Cutscenes { get; set; } = new();
    /// <summary>Mod setting: after generation it is registered in the in-game Neutraled "Mod settings" panel and can affect mod features live.</summary>
    public List<SettingDef> Settings { get; set; } = new();
    /// <summary>Vanilla dialogue text override: rewrites vanilla lines by lang key (data.win is untouched; it takes effect through ntl_set_lang_string once the mod is generated).</summary>
    public List<TextOverrideDef> TextOverrides { get; set; } = new();

    /// <summary>Vanilla code override: replaces whole code entries by name (changes the dialogue/battle/cutscene logic of vanilla entities; generates the codeOverrides section of mod.json).</summary>
    public List<CodeOverrideDef> CodeOverrides { get; set; } = new();

    /// <summary>Map/room diff: changes relative to the vanilla baseline (re-diffed on save; generates the roomPatches section of mod.json).</summary>
    public List<RoomPatch> RoomPatches { get; set; } = new();

    /// <summary>Rooms created in the editor (roomPatches cannot express "creation", so they go through the builder's rooms section; only empty rooms are supported).</summary>
    public List<NewRoomDef> NewRooms { get; set; } = new();

    /// <summary>
    /// After a room is renamed, every reference to the old name in the config (bound and trigger rooms of battles/dialogues/cutscenes, destination rooms of end effects,
    /// source rooms of text overrides) is renamed too. Without this step the baseline no longer has the old name in assets after the rename, and Validate reports
    /// "no room X in data.win" and blocks mod generation (hit in practice on a real device / QA full10).
    /// </summary>
    public int RenameRoomReferences(string oldName, string newName)
    {
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)) return 0;
        if (string.Equals(oldName, newName, StringComparison.Ordinal)) return 0;
        int n = 0;
        string Fix(string s)
        {
            if (!string.Equals(s, oldName, StringComparison.Ordinal)) return s;
            n++;
            return newName;
        }
        foreach (var t in TextOverrides) t.Room = Fix(t.Room);
        foreach (var b in Battles)
        {
            b.Room = Fix(b.Room);
            b.Trigger.Room = Fix(b.Trigger.Room);
            b.Victory.GotoRoom = Fix(b.Victory.GotoRoom);
            b.Defeat.GotoRoom = Fix(b.Defeat.GotoRoom);
        }
        foreach (var d in Dialogues)
        {
            d.Room = Fix(d.Room);
            d.Trigger.Room = Fix(d.Trigger.Room);
            d.End.GotoRoom = Fix(d.End.GotoRoom);
        }
        foreach (var c in Cutscenes)
        {
            c.Room = Fix(c.Room);
            c.Trigger.Room = Fix(c.Trigger.Room);
            c.End.GotoRoom = Fix(c.End.GotoRoom);
        }
        return n;
    }
}

/// <summary>
/// One vanilla text override. The key is a vanilla lang key (e.g. obj_dialoguer_... or the second argument of stringsetloc);
/// when generating the mod it becomes ntl_set_lang_string(key, text), which changes global.lang_map directly at runtime.
/// </summary>
public sealed class TextOverrideDef
{
    public string Key { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Source room (convenient for filtering by room in the editor; not used at generation).</summary>
    public string Room { get; set; } = "";
    /// <summary>Source object/event (record only).</summary>
    public string ObjectName { get; set; } = "";
    public string EventName { get; set; } = "";
    /// <summary>Vanilla text before editing (record only, convenient for restoring/comparing).</summary>
    public string Original { get; set; } = "";
}

/// <summary>
/// Vanilla code entry override: replaces a whole code entry by name (e.g. gml_Object_obj_readable_room1_Other_10) with the user-edited GML.
/// When generating the mod it is written as objects/code/&lt;entry name&gt;.gml and declared in the codeOverrides section of mod.json;
/// the deployer (builder/Injector.cs) finds the existing entry in data.win by name and recompiles it in place — so the object itself
/// and its event bindings stay untouched and only code changes, which is exactly the minimal surface "edit vanilla entities like your own code" needs.
/// </summary>
public sealed class CodeOverrideDef
{
    /// <summary>Code entry name (the Name in data.Code, e.g. gml_Object_obj_x_Other_10 / gml_RoomCC_&lt;room&gt;_&lt;n&gt;_Create).</summary>
    public string CodeName { get; set; } = "";
    /// <summary>The complete overriding GML source.</summary>
    public string Text { get; set; } = "";
    /// <summary>Source object/event (record only, so it can be recognised in the editor).</summary>
    public string ObjectName { get; set; } = "";
    public string EventName { get; set; } = "";
    public string Room { get; set; } = "";
}

public sealed class BattleModInfo
{
    public string Id { get; set; } = "battle.demo";
    public string Name { get; set; } = "Neutraled Battle";
    public string Author { get; set; } = "doge-e";
    public string Version { get; set; } = "1.0.0";
    /// <summary>Which output leaf it is deployed into: chapter1..5 / root.</summary>
    public string Leaf { get; set; } = "chapter1";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class BattleDef
{
    /// <summary>Bound map room name (filled in automatically when the entity is selected in the map editor).</summary>
    public string Room { get; set; } = "";
    /// <summary>Bound map instance ID (GameObject.InstanceID, unique across the whole data).</summary>
    public uint InstanceId { get; set; }
    /// <summary>Object name of the bound instance (used to locate/display it when switching back to the map).</summary>
    public string ObjectName { get; set; } = "";
    /// <summary>Map coordinates of the bound instance (used to generate trigger conditions).</summary>
    public double InstanceX { get; set; } = -1;
    public double InstanceY { get; set; } = -1;
    public string Id { get; set; } = "battle1";
    public string Name { get; set; } = "Battle 1";
    /// <summary>encounter = enter the battle screen; overworld = fight a barrage on the map.</summary>
    public string Kind { get; set; } = "encounter";
    /// <summary>auto = start as soon as the room/radius is entered; interact = start only when the player faces the bound entity and presses Z/Enter.</summary>
    public string TriggerMode { get; set; } = "auto";
    public bool Enabled { get; set; } = true;
    public string StartMessage { get; set; } = "";
    public int PreTurnDelay { get; set; } = 24;
    public int RoundLimit { get; set; }
    public bool LoopLastTurn { get; set; } = true;
    public int StartingTension { get; set; }
    public List<EnemyDef> Enemies { get; set; } = new();
    public List<TurnDef> Turns { get; set; } = new();
    public TriggerDef Trigger { get; set; } = new();
    public EffectDef Victory { get; set; } = new();
    public EffectDef Defeat { get; set; } = new();
    public OverworldDef Overworld { get; set; } = new();
}

public sealed class TriggerDef
{
    public string Room { get; set; } = "";
    public int RequiredFlag { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Radius { get; set; }
    public bool Once { get; set; } = true;
    /// <summary>Trigger only once even across restarts (persisted with ntl_mod_data; once ticked it will not trigger again after restarting the game).</summary>
    public bool PersistOnce { get; set; }
}

public sealed class EnemyDef
{
    public string Object { get; set; } = "obj_bloxer_enemy";
    public string Name { get; set; } = "Enemy";
    public string Sprite { get; set; } = "";
    public double Hp { get; set; } = 60;
    public double At { get; set; } = 6;
    public double Df { get; set; } = 0;
    public double Exp { get; set; } = 0;
    public double Gold { get; set; } = 0;
    public double SparePoint { get; set; } = 0;
    public double MercyMod { get; set; } = 0;
    public double MercyMax { get; set; } = 100;
    public double Status { get; set; } = 0;
    public string Comment { get; set; } = "";
    public string ActMessage { get; set; } = "";
    public List<string> Acts { get; set; } = new() { "Check", "Talk" };
    /// <summary>Spawn position; -1 = automatic (540 on the right, stacked vertically by slot).</summary>
    public double X { get; set; } = -1;
    public double Y { get; set; } = -1;
}

public sealed class TurnDef
{
    public string Message { get; set; } = "";
    public int Duration { get; set; } = 240;
    public List<BarrageDef> Barrages { get; set; } = new();
}

public sealed class BarrageDef
{
    /// <summary>obj_dbulletcontroller's type index (determines the barrage shape).</summary>
    public int Type { get; set; }
    /// <summary>How many controllers to create in the same turn (stacked to produce more bullets).</summary>
    public int Count { get; set; } = 1;
    /// <summary>Damage; 0 = use the enemy's AT×5.</summary>
    public double Damage { get; set; }
    public double Ratio { get; set; } = 1.0;
    public int TimerMax { get; set; } = 12;
    public int Joker { get; set; }
    public int Side { get; set; } = 1;
    public double GrazePoints { get; set; } = 1;
    public double TimePoints { get; set; } = 1;
    /// <summary>Random candidate types (when non-empty, one is picked at random each turn, giving "random barrage").</summary>
    public List<int> RandomTypes { get; set; } = new();
    /// <summary>Random ratio jitter (±this value).</summary>
    public double RandomRatio { get; set; }
    public int Delay { get; set; }
}

public sealed class EffectDef
{
    public List<int> SetFlags { get; set; } = new();
    public List<int> ClearFlags { get; set; } = new();
    public int HealPercent { get; set; }
    public string GotoRoom { get; set; } = "";
    public string StartBattle { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class OverworldDef
{
    /// <summary>danmaku = dodge bullets in place; encounter = touching it enters the battle screen.</summary>
    public string Mode { get; set; } = "danmaku";
    public int Duration { get; set; } = 300;
    public int ContactDamage { get; set; } = 4;
    public int EnemyRadius { get; set; } = 20;
    public string Sprite { get; set; } = "";
    public List<PatternDef> Patterns { get; set; } = new();
}

public sealed class PatternDef
{
    /// <summary>rain (falls from above) / ring (circular) / aim (towards the player) / wall (horizontal wall).</summary>
    public string Kind { get; set; } = "rain";
    public int Interval { get; set; } = 20;
    public int Count { get; set; } = 3;
    public double Speed { get; set; } = 3.0;
    public double Spread { get; set; } = 24;
    public double Damage { get; set; } = 4;
    public int Life { get; set; } = 180;
    public double Angle { get; set; } = 90;
    public double RandomAngle { get; set; }
    public int RandomCount { get; set; }
    public double RandomSpeed { get; set; }
}

/// <summary>Dialogue-only entity: bound to a map instance; the generated mod plays several lines when the player walks up and presses Z (the vanilla interact key).</summary>
public sealed class DialogueDef
{
    public string Room { get; set; } = "";
    public uint InstanceId { get; set; }
    public string ObjectName { get; set; } = "";
    public double InstanceX { get; set; } = -1;
    public double InstanceY { get; set; } = -1;
    public string Id { get; set; } = "dialogue1";
    public string Name { get; set; } = "Dialogue 1";
    public bool Enabled { get; set; } = true;
    /// <summary>interact = trigger by pressing Z/Enter when close; area = play automatically when walking into the trigger radius.</summary>
    public string Mode { get; set; } = "interact";
    /// <summary>Speaker (empty = no name shown, pure narration). Config record only; vanilla plain-text dialogue draws no name.</summary>
    public string Speaker { get; set; } = "";
    /// <summary>Text lines shown in order; "%"/ is appended at runtime to the line ends that vanilla obj_writer needs.</summary>
    public List<string> Lines { get; set; } = new();
    public TriggerDef Trigger { get; set; } = new();
    public EffectDef End { get; set; } = new();
}

/// <summary>Simple cutscene: after entering the given area (area) or interacting with the given entity (interact), plays a sequence of steps and runs effects when finished.</summary>
public sealed class CutsceneDef
{
    public string Room { get; set; } = "";
    public uint InstanceId { get; set; }
    public string ObjectName { get; set; } = "";
    public double InstanceX { get; set; } = -1;
    public double InstanceY { get; set; } = -1;
    public string Id { get; set; } = "cutscene1";
    public string Name { get; set; } = "Cutscene 1";
    public bool Enabled { get; set; } = true;
    /// <summary>interact = trigger by pressing Z/Enter when close; area = trigger automatically when walking into the trigger radius.</summary>
    public string Mode { get; set; } = "interact";
    public TriggerDef Trigger { get; set; } = new();
    public List<CutsceneStep> Steps { get; set; } = new();
    public EffectDef End { get; set; } = new();
}

/// <summary>
/// Cutscene steps. actor currently supports player (the player) and trigger (the map entity this cutscene is bound to).
/// kind semantics: wait waits N frames; move moves from the current position to (x,y) over N frames; face turns immediately; action switches sprite/frame and then holds for N frames;
/// dialogue plays several text lines (continues afterwards); flag sets/clears a flag immediately; message only writes a log line and holds for N frames.
/// </summary>
public sealed class CutsceneStep
{
    public string Kind { get; set; } = "wait";
    public string Actor { get; set; } = "player";
    public int Frames { get; set; } = 30;
    public double X { get; set; }
    public double Y { get; set; }
    public string Direction { get; set; } = "right";
    public string Sprite { get; set; } = "";
    public int ImageIndex { get; set; }
    /// <summary>-1 = do not change image_speed.</summary>
    public double ImageSpeed { get; set; } = -1;
    public List<string> Lines { get; set; } = new();
    public List<int> SetFlags { get; set; } = new();
    public List<int> ClearFlags { get; set; } = new();
    public string Message { get; set; } = "";
    /// <summary>sound step: resource name of the sound to play (asset_get_index works; a snd_play wrapper is accepted too).</summary>
    public string Sound { get; set; } = "";
    /// <summary>Volume/gain of the sound step (0-1, default 1). shake steps reuse Frames = duration in frames and X = strength.</summary>
    public double Gain { get; set; } = 1;

    // ---------------- Vanilla code references (kind = event / script)
    /// <summary>event step: on which object's instance to execute (object name; empty = execute at the trigger point / on the player).</summary>
    public string EvObject { get; set; } = "";
    /// <summary>Vanilla script name (e.g. gml_Object_obj_x_Step_0); at runtime asset_get_index + script_execute.</summary>
    public string Script { get; set; } = "";
    /// <summary>Event type / subtype (record and picker echo only; execution relies on the Script name).</summary>
    public int EvType { get; set; } = -1;
    public int EvSub { get; set; } = -1;
    /// <summary>Description shown to the user (e.g. "obj_x's Step").</summary>
    public string Note { get; set; } = "";
}

/// <summary>In-game mod setting (registered in the Neutraled "Mod settings" panel; toggles affect the generated mod's features live).</summary>
public sealed class SettingDef
{
    public string Id { get; set; } = "setting1";
    public string Label { get; set; } = "Settings 1";
    /// <summary>bool | choice | int。</summary>
    public string Type { get; set; } = "bool";
    /// <summary>Default value: 1/0 for bool; the option's value for choice; a numeric string for int.</summary>
    public string Value { get; set; } = "1";
    public List<SettingOption> Options { get; set; } = new();
    public string Description { get; set; } = "";
    /// <summary>Live feature binding: none / battlesEnabled / overworldEnabled / dialoguesEnabled / cutscenesEnabled / barrageDamagePercent.</summary>
    public string Feature { get; set; } = "none";
    public int Min { get; set; }
    public int Max { get; set; } = 100;
    public int Step { get; set; } = 10;
}

public sealed class SettingOption
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
}

// ------------------------------------------------------------------ Read / write / validate

public sealed class ValidationIssue
{
    public bool IsError;
    public string Message = "";
    public override string ToString() => (IsError ? "[ERROR] " : "[WARN] ") + Message;
}

public static class BattleJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value, bool compact = false) =>
        JsonSerializer.Serialize(value, compact ? Compact : Options);

    public static T? Deserialize<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);
}

public sealed class BattleProject
{
    /// <summary>Sidecar file name: in the same directory as data.win, <win file name>.ntlbattle.json.</summary>
    public static string SidecarFor(string winPath) => winPath + ".ntlbattle.json";

    /// <summary>
    /// Sidecar path used for editing. Live data.win stays in the same directory; the vanilla baseline (backup/…) does not go into the save-backup directory,
    /// but is collected under &lt;gameRoot&gt;\Neutraled\editor\baseline_&lt;chapter&gt;.ntlbattle.json,
    /// so "open vanilla data and edit dialogue/battles/cutscenes directly" writes nothing into backup and loses nothing.
    /// </summary>
    public static string SidecarForEdit(string winPath, string? gameRoot)
    {
        if (FileRole.Classify(winPath, gameRoot) != FileKind.Baseline) return SidecarFor(winPath);
        var root = gameRoot ?? FileRole.FindGameRoot(winPath);
        if (string.IsNullOrWhiteSpace(root)) return SidecarFor(winPath);
        var leaf = ChapterLeaf(winPath);
        var dir = Path.Combine(root, "Neutraled", "editor");
        return Path.Combine(dir, "baseline_" + leaf + ".ntlbattle.json");
    }

    /// <summary>Infers the deploy leaf from the data.win path: …\chapter3_windows\data.win → chapter3; anything else → root.</summary>
    public static string ChapterLeaf(string winPath)
    {
        var m = System.Text.RegularExpressions.Regex.Match(winPath ?? "", @"chapter(\d+)_windows",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? "chapter" + m.Groups[1].Value : "root";
    }

    public TextOverrideDef? TextOverrideFor(string key) =>
        File.TextOverrides.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.Ordinal));

    /// <summary>The current override of that code entry (null when there is none).</summary>
    public CodeOverrideDef? CodeOverrideFor(string codeName) =>
        File.CodeOverrides.FirstOrDefault(c => string.Equals(c.CodeName, codeName, StringComparison.Ordinal));

    /// <summary>Writes/deletes one code override. When text is empty (or identical to vanilla) it is deleted; returns true when the list changed.</summary>
    public bool SetCodeOverride(string codeName, string? text, string? objectName = null, string? eventName = null, string? room = null)
    {
        codeName = (codeName ?? "").Trim();
        if (codeName.Length == 0) return false;
        var exist = CodeOverrideFor(codeName);
        bool empty = string.IsNullOrWhiteSpace(text);
        if (empty)
        {
            if (exist == null) return false;
            File.CodeOverrides.Remove(exist);
            return true;
        }
        if (exist == null)
        {
            exist = new CodeOverrideDef { CodeName = codeName };
            File.CodeOverrides.Add(exist);
        }
        var next = text!.Replace("\r\n", "\n");
        if (string.Equals(exist.Text, next, StringComparison.Ordinal)) return false;
        exist.Text = next;
        if (!string.IsNullOrWhiteSpace(objectName)) exist.ObjectName = objectName!.Trim();
        if (!string.IsNullOrWhiteSpace(eventName)) exist.EventName = eventName!.Trim();
        if (!string.IsNullOrWhiteSpace(room)) exist.Room = room!.Trim();
        return true;
    }

    public static BattleProject LoadOrNew(string sidecarPath)
    {
        if (System.IO.File.Exists(sidecarPath))
        {
            try { return Load(sidecarPath); }
            catch (Exception ex) { Console.Error.WriteLine("[battle] sidecar parse failed, ignoring: " + ex.Message); }
        }
        return new BattleProject { SourcePath = Path.GetFullPath(sidecarPath) };
    }

    public BattleDef? ForInstance(string room, uint instanceId) =>
        File.Battles.FirstOrDefault(b => string.Equals(b.Room, room, StringComparison.OrdinalIgnoreCase) && b.InstanceId == instanceId);

    public BattleDef GetOrCreateForInstance(string room, uint instanceId, string objectName)
    {
        var b = ForInstance(room, instanceId);
        if (b != null) return b;
        b = new BattleDef
        {
            Id = "battle_" + File.Battles.Count.ToString() + "_" + instanceId.ToString(),
            Name = objectName + " Battle",
            Room = room,
            InstanceId = instanceId,
            ObjectName = objectName,
        };
        b.Trigger.Room = room;
        File.Battles.Add(b);
        return b;
    }

    public bool RemoveBattle(string room, uint instanceId)
    {
        var b = ForInstance(room, instanceId);
        return b != null && File.Battles.Remove(b);
    }

    public DialogueDef? DialogueForInstance(string room, uint instanceId) =>
        File.Dialogues.FirstOrDefault(d => string.Equals(d.Room, room, StringComparison.OrdinalIgnoreCase) && d.InstanceId == instanceId);

    public DialogueDef? DialogueById(string id) =>
        File.Dialogues.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    public DialogueDef GetOrCreateDialogueForInstance(string room, uint instanceId, string objectName)
    {
        var d = DialogueForInstance(room, instanceId);
        if (d != null) return d;
        d = new DialogueDef
        {
            Id = "dialogue_" + File.Dialogues.Count.ToString() + "_" + instanceId.ToString(),
            Name = objectName + " Dialogue",
            Room = room,
            InstanceId = instanceId,
            ObjectName = objectName,
        };
        d.Trigger.Room = room;
        d.Trigger.Radius = 64;
        if (d.Lines.Count == 0) d.Lines.Add("");
        File.Dialogues.Add(d);
        return d;
    }

    public bool RemoveDialogue(string room, uint instanceId)
    {
        var d = DialogueForInstance(room, instanceId);
        return d != null && File.Dialogues.Remove(d);
    }

    // ---------------- Simple cutscene

    public CutsceneDef? CutsceneForInstance(string room, uint instanceId) =>
        File.Cutscenes.FirstOrDefault(c => string.Equals(c.Room, room, StringComparison.OrdinalIgnoreCase) && c.InstanceId == instanceId);

    public CutsceneDef? CutsceneById(string id) =>
        File.Cutscenes.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    public CutsceneDef GetOrCreateCutsceneForInstance(string room, uint instanceId, string objectName)
    {
        var c = CutsceneForInstance(room, instanceId);
        if (c != null) return c;
        c = new CutsceneDef
        {
            Id = "cutscene_" + File.Cutscenes.Count.ToString() + "_" + instanceId.ToString(),
            Name = objectName + " Cutscene",
            Room = room,
            InstanceId = instanceId,
            ObjectName = objectName,
            Mode = "interact",
        };
        c.Trigger.Room = room;
        c.Trigger.Radius = 64;
        c.Steps.Add(new CutsceneStep { Kind = "face", Actor = "player", Direction = "down" });
        // No longer start with an "empty-text dialogue" by default: in that case opening a new cutscene, changing nothing and hitting save was blocked by the required-field validation
        // (the red "a dialogue step needs at least one line of text"), and users thought the editor was broken. One editable wait step is more intuitive.
        c.Steps.Add(new CutsceneStep { Kind = "wait", Frames = 30, Note = "New cutscene: insert dialogue / action steps as needed" });
        File.Cutscenes.Add(c);
        return c;
    }

    public bool RemoveCutscene(string room, uint instanceId)
    {
        var c = CutsceneForInstance(room, instanceId);
        return c != null && File.Cutscenes.Remove(c);
    }

    public SettingDef? SettingById(string id) =>
        File.Settings.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool RemoveSetting(string id)
    {
        var s = SettingById(id);
        return s != null && File.Settings.Remove(s);
    }

    /// <summary>
    /// After an entity is moved on the map, look up the bound instance's latest coordinates in the whole data.win by InstanceID
    /// and refresh InstanceX/InstanceY and Trigger.X/Y (opening an old sidecar and saving syncs them; values are kept when the instance is not found).
    /// Returns the number of entries that were updated.
    /// </summary>
    public int RefreshBoundCoordinates(GameData? data)
    {
        if (data == null) return 0;
        var positions = new Dictionary<uint, (string Room, string Object, double X, double Y)>();
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            var roomName = GameData.Name(room.Name);
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
            {
                if (inst.InstanceID == 0 || positions.ContainsKey(inst.InstanceID)) continue;
                positions[inst.InstanceID] = (roomName, GameData.Name(inst.ObjectDefinition?.Name), inst.X, inst.Y);
            }
        }
        int changed = 0;
        void Sync(uint id, string room, string obj, TriggerDef trigger, double currentX, double currentY, Action<double, double> apply)
        {
            if (string.IsNullOrWhiteSpace(trigger.Room)) trigger.Room = room;
            if (id == 0 || !positions.TryGetValue(id, out var pos)) return;
            if (string.Equals(trigger.Room, pos.Room, StringComparison.OrdinalIgnoreCase) && currentX == pos.X && currentY == pos.Y) return;
            apply(pos.X, pos.Y);
            if (!string.IsNullOrWhiteSpace(obj)) { trigger.X = pos.X; trigger.Y = pos.Y; }
            changed++;
        }
        foreach (var b in File.Battles)
            Sync(b.InstanceId, b.Room, b.ObjectName, b.Trigger, b.InstanceX, b.InstanceY, (x, y) => { b.InstanceX = x; b.InstanceY = y; });
        foreach (var d in File.Dialogues)
            Sync(d.InstanceId, d.Room, d.ObjectName, d.Trigger, d.InstanceX, d.InstanceY, (x, y) => { d.InstanceX = x; d.InstanceY = y; });
        foreach (var c in File.Cutscenes)
            Sync(c.InstanceId, c.Room, c.ObjectName, c.Trigger, c.InstanceX, c.InstanceY, (x, y) => { c.InstanceX = x; c.InstanceY = y; });
        return changed;
    }

    public BattlesFile File { get; set; } = new();
    public string SourcePath { get; set; } = "";

    public static BattleProject Load(string path)
    {
        var text = System.IO.File.ReadAllText(path);
        var f = BattleJson.Deserialize<BattlesFile>(text) ?? throw new InvalidDataException("Failed to parse battles.json");
        var p = new BattleProject { File = f, SourcePath = Path.GetFullPath(path) };
        // Old sidecars may carry broken references where "the room was renamed but the trigger still points at the old name" (saved before the sync logic was fixed) → fixed once when the file is opened.
        p.MigrateRenamedRoomReferences();
        return p;
    }

    /// <summary>
    /// Migrates old-name references of renamed rooms in roomPatches to the new names. Run once after loading, so historical configs can still generate mods;
    /// returns the number of references changed (0 = nothing to migrate).
    /// </summary>
    public int MigrateRenamedRoomReferences()
    {
        int n = 0;
        foreach (var p in File.RoomPatches)
        {
            if (string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Rename)) continue;
            if (string.Equals(p.Name, p.Rename, StringComparison.Ordinal)) continue;
            n += File.RenameRoomReferences(p.Name, p.Rename);
        }
        return n;
    }

    /// <summary>
    /// Writes the sidecar to disk. Same baseline gate as EditorDocument.Save: under the backup directory
    /// &lt;win&gt;.ntlbattle.json is neither created nor overwritten and no .bak is made; live files are written normally.
    /// </summary>
    public SaveResult Save(string? path = null, bool allowBaselineWrite = false, string? gameRoot = null)
    {
        path ??= SourcePath;
        if (string.IsNullOrWhiteSpace(path)) return SaveResult.Refused(path ?? "", "No save path");
        var kind = FileRole.Classify(path, gameRoot ?? FileRole.FindGameRoot(path));
        if (!allowBaselineWrite && kind == FileKind.Baseline)
            return SaveResult.Refused(path, FileRole.BaselineError(path));
        Normalize();
        var text = BattleJson.Serialize(File);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (System.IO.File.Exists(path)) System.IO.File.Copy(path, path + ".bak", true);
        System.IO.File.WriteAllText(path, text);
        SourcePath = Path.GetFullPath(path);
        return SaveResult.Success(path);
    }

    public void Normalize()
    {
        foreach (var b in File.Battles)
        {
            b.Kind = string.IsNullOrWhiteSpace(b.Kind) ? "encounter" : b.Kind.Trim().ToLowerInvariant();
            b.TriggerMode = string.IsNullOrWhiteSpace(b.TriggerMode) ? "auto" : b.TriggerMode.Trim().ToLowerInvariant();
            if (b.TriggerMode != "auto" && b.TriggerMode != "interact") b.TriggerMode = "auto";
            b.Trigger ??= new TriggerDef();
            b.Victory ??= new EffectDef();
            b.Defeat ??= new EffectDef();
            b.Overworld ??= new OverworldDef();
            if (b.Turns.Count == 0) b.Turns.Add(new TurnDef());
            foreach (var t in b.Turns)
            {
                if (t.Duration <= 0) t.Duration = 240;
                foreach (var g in t.Barrages)
                {
                    if (g.Count <= 0) g.Count = 1;
                    if (g.TimerMax <= 0) g.TimerMax = 12;
                    if (g.Ratio <= 0) g.Ratio = 1.0;
                    if (g.Damage < 0) g.Damage = 0;
                }
            }
            if (b.PreTurnDelay <= 0) b.PreTurnDelay = 24;
            if (b.Overworld.Duration <= 0) b.Overworld.Duration = 300;
        }

        for (int i = 0; i < File.Cutscenes.Count; i++)
        {
            var c = File.Cutscenes[i];
            if (string.IsNullOrWhiteSpace(c.Id)) c.Id = "cutscene_" + i.ToString();
            if (string.IsNullOrWhiteSpace(c.Name)) c.Name = c.Id;
            c.Mode = string.IsNullOrWhiteSpace(c.Mode) ? "interact" : c.Mode.Trim().ToLowerInvariant();
            if (c.Mode != "interact" && c.Mode != "area") c.Mode = "interact";
            c.Trigger ??= new TriggerDef();
            c.End ??= new EffectDef();
            c.Steps ??= new List<CutsceneStep>();
            if (string.IsNullOrWhiteSpace(c.Trigger.Room)) c.Trigger.Room = c.Room;
            if (c.Trigger.Radius <= 0) c.Trigger.Radius = 64;
            if (c.Trigger.X == 0 && c.Trigger.Y == 0 && c.InstanceX != 0 && c.InstanceY != 0)
            {
                c.Trigger.X = c.InstanceX;
                c.Trigger.Y = c.InstanceY;
            }
            foreach (var st in c.Steps)
            {
                st.Kind = string.IsNullOrWhiteSpace(st.Kind) ? "wait" : st.Kind.Trim().ToLowerInvariant();
                st.Actor = string.IsNullOrWhiteSpace(st.Actor) ? "player" : st.Actor.Trim().ToLowerInvariant();
                if (st.Actor != "player" && st.Actor != "trigger") st.Actor = "player";
                st.Direction = string.IsNullOrWhiteSpace(st.Direction) ? "right" : st.Direction.Trim().ToLowerInvariant();
                if (st.Direction != "left" && st.Direction != "right" && st.Direction != "up" && st.Direction != "down")
                    st.Direction = "right";
                if (st.Frames < 0) st.Frames = 0;
                if (st.Kind == "wait" || st.Kind == "move" || st.Kind == "action" || st.Kind == "message")
                {
                    if (st.Frames <= 0) st.Frames = 30;
                }
                st.Lines ??= new List<string>();
                if (st.Kind == "dialogue" && st.Lines.Count == 0) st.Lines.Add("");
                st.SetFlags ??= new List<int>();
                st.ClearFlags ??= new List<int>();
                st.Sprite ??= "";
                st.Message ??= "";
                st.EvObject = (st.EvObject ?? "").Trim();
                st.Script = (st.Script ?? "").Trim();
                st.Note = (st.Note ?? "").Trim();
                if (st.Kind == "script") st.EvObject = "";
                // Vanilla code reference steps: Frames is "extra frames to wait after executing", 0 = continue immediately.
                if (st.Kind == "event" || st.Kind == "script")
                {
                    if (st.Frames < 0) st.Frames = 0;
                }
            }
            if (c.Steps.Count == 0)
                c.Steps.Add(new CutsceneStep { Kind = "wait", Frames = 30, Note = "Empty cutscene: insert dialogue / action steps as needed" });
        }

        for (int i = 0; i < File.Dialogues.Count; i++)
        {
            var d = File.Dialogues[i];
            d.Trigger ??= new TriggerDef();
            d.End ??= new EffectDef();
            if (string.IsNullOrWhiteSpace(d.Id)) d.Id = "dialogue_" + i.ToString();
            if (string.IsNullOrWhiteSpace(d.Name)) d.Name = d.Id;
            d.Mode = string.IsNullOrWhiteSpace(d.Mode) ? "interact" : d.Mode.Trim().ToLowerInvariant();
            if (d.Mode != "interact" && d.Mode != "area") d.Mode = "interact";
            if (d.Lines == null) d.Lines = new List<string>();
            if (d.Lines.Count == 0) d.Lines.Add("");
            if (string.IsNullOrWhiteSpace(d.Trigger.Room)) d.Trigger.Room = d.Room;
            if (d.Trigger.Radius <= 0) d.Trigger.Radius = 64;
            if (d.Trigger.X == 0 && d.Trigger.Y == 0 && d.InstanceX != 0 && d.InstanceY != 0)
            {
                d.Trigger.X = d.InstanceX;
                d.Trigger.Y = d.InstanceY;
            }
        }

        foreach (var s in File.Settings)
        {
            if (string.IsNullOrWhiteSpace(s.Id)) s.Id = "setting" + File.Settings.IndexOf(s).ToString();
            if (string.IsNullOrWhiteSpace(s.Label)) s.Label = s.Id;
            s.Type = string.IsNullOrWhiteSpace(s.Type) ? "bool" : s.Type.Trim().ToLowerInvariant();
            if (s.Type != "bool" && s.Type != "choice" && s.Type != "int") s.Type = "bool";
            s.Feature = string.IsNullOrWhiteSpace(s.Feature) ? "none" : s.Feature.Trim().ToLowerInvariant();
            if (s.Options == null) s.Options = new List<SettingOption>();
            foreach (var o in s.Options)
            {
                if (string.IsNullOrWhiteSpace(o.Value)) o.Value = string.IsNullOrWhiteSpace(o.Label) ? "1" : o.Label;
                if (string.IsNullOrWhiteSpace(o.Label)) o.Label = o.Value;
            }
            if (s.Type == "bool") s.Value = (s.Value == "0" || s.Value == "false") ? "0" : "1";
            else if (s.Type == "choice")
            {
                if (s.Options.Count > 0 && !s.Options.Any(o => o.Value == s.Value)) s.Value = s.Options[0].Value;
            }
            else
            {
                if (!int.TryParse(s.Value, out var iv)) iv = s.Min;
                if (s.Max <= s.Min) s.Max = s.Min + 100;
                if (s.Step <= 0) s.Step = 10;
                s.Value = Math.Clamp(iv, s.Min, s.Max).ToString();
            }
            s.Description ??= "";
        }

        // Vanilla text overrides: drop empty keys/empty texts; only the last entry of a key is kept (the user's last edit wins).
        File.TextOverrides ??= new List<TextOverrideDef>();
        var seenTextKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = File.TextOverrides.Count - 1; i >= 0; i--)
        {
            var t = File.TextOverrides[i];
            t.Key = (t.Key ?? "").Trim();
            t.Text ??= "";
            t.Room = (t.Room ?? "").Trim();
            t.ObjectName = (t.ObjectName ?? "").Trim();
            t.EventName = (t.EventName ?? "").Trim();
            t.Original ??= "";
            if (t.Key.Length == 0 || t.Text.Length == 0 || !seenTextKeys.Add(t.Key))
                File.TextOverrides.RemoveAt(i);
        }

        // Vanilla code overrides: trim entry names, drop empty entries; only the last copy of an entry is kept (the user's last edit wins).
        File.CodeOverrides ??= new List<CodeOverrideDef>();
        var seenCodeNames = new HashSet<string>(StringComparer.Ordinal);
        for (int i = File.CodeOverrides.Count - 1; i >= 0; i--)
        {
            var c = File.CodeOverrides[i];
            if (c == null) { File.CodeOverrides.RemoveAt(i); continue; }
            c.CodeName = (c.CodeName ?? "").Trim();
            c.ObjectName = (c.ObjectName ?? "").Trim();
            c.EventName = (c.EventName ?? "").Trim();
            c.Room = (c.Room ?? "").Trim();
            if (c.CodeName.Length == 0 || string.IsNullOrWhiteSpace(c.Text) || !seenCodeNames.Add(c.CodeName))
                File.CodeOverrides.RemoveAt(i);
        }

        // Map/room diff: trim names, fill null lists with empty ones, drop empty patches (keep real changes only).
        File.RoomPatches ??= new List<RoomPatch>();
        for (int i = File.RoomPatches.Count - 1; i >= 0; i--)
        {
            var rp = File.RoomPatches[i];
            rp.Name = (rp.Name ?? "").Trim();
            rp.Rename = string.IsNullOrWhiteSpace(rp.Rename) ? null : rp.Rename.Trim();
            rp.InstancesAdd ??= new List<RoomInstancePatch>();
            rp.InstancesModify ??= new List<RoomInstancePatch>();
            rp.InstancesRemove ??= new List<RoomInstanceRef>();
            rp.TilesSet ??= new List<RoomTileSet>();
            rp.LayersAdd ??= new List<RoomLayer>();
            rp.LayersRemove ??= new List<string>();
            rp.LegacyTilesSet ??= new List<RoomLegacyTiles>();
            foreach (var ts in rp.TilesSet)
            {
                ts.Layer = string.IsNullOrWhiteSpace(ts.Layer) ? null : ts.Layer.Trim();
                ts.Cells ??= new List<RoomTileCell>();
            }
            rp.TilesSet.RemoveAll(ts => ts.Cells.Count == 0);
            foreach (var ip in rp.InstancesAdd.Concat(rp.InstancesModify))
            {
                ip.Object = string.IsNullOrWhiteSpace(ip.Object) ? null : ip.Object.Trim();
                ip.Layer = string.IsNullOrWhiteSpace(ip.Layer) ? null : ip.Layer.Trim();
            }
            for (int j = rp.LayersRemove.Count - 1; j >= 0; j--)
            {
                var ln = (rp.LayersRemove[j] ?? "").Trim();
                if (ln.Length == 0) rp.LayersRemove.RemoveAt(j);
                else rp.LayersRemove[j] = ln;
            }
            NormalizeLayers(rp.LayersAdd);
            for (int j = rp.LegacyTilesSet.Count - 1; j >= 0; j--)
            {
                var lt = rp.LegacyTilesSet[j];
                if (lt == null) { rp.LegacyTilesSet.RemoveAt(j); continue; }
                lt.Layer = string.IsNullOrWhiteSpace(lt.Layer) ? null : lt.Layer.Trim();
                lt.Tiles ??= new List<RoomTileDef>();
                NormalizeTileDefs(lt.Tiles);
            }
            if (rp.Name.Length == 0 || rp.IsEmpty) File.RoomPatches.RemoveAt(i);
        }
        File.NewRooms ??= new List<NewRoomDef>();
        for (int i = File.NewRooms.Count - 1; i >= 0; i--)
        {
            var nr = File.NewRooms[i];
            nr.Name = (nr.Name ?? "").Trim();
            if (nr.Width == 0) nr.Width = 640;
            if (nr.Height == 0) nr.Height = 480;
            // Speed is not defaulted: 0 is a legal room speed (GameMaker treats it as the default 30) and the builder keeps it as is;
            // filling in 30 would make "diff → write back → diff again" produce phantom differences on new rooms (30 after write-back vs 0 in edit state).
            nr.Layers ??= new List<RoomLayer>();
            NormalizeLayers(nr.Layers);
            if (nr.Name.Length == 0) File.NewRooms.RemoveAt(i);
        }
    }

    /// <summary>Layer spec normalisation: trim name/type/tile set, fill empty lists, drop tile definitions with an empty name or no tile source.</summary>
    private static void NormalizeLayers(List<RoomLayer>? layers)
    {
        if (layers == null) return;
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            RoomLayer? l = layers[i];
            if (l == null) { layers.RemoveAt(i); continue; }
            l.Name = (l.Name ?? "").Trim();
            l.Type = (l.Type ?? "").Trim();
            if (l.Type.Length == 0) l.Type = "instances";
            l.Tileset = string.IsNullOrWhiteSpace(l.Tileset) ? null : l.Tileset.Trim();
            l.Instances ??= new List<RoomInstancePatch>();
            l.Tiles ??= new List<RoomTileCell>();
            l.LegacyTiles ??= new List<RoomTileDef>();
            foreach (var ip in l.Instances)
            {
                ip.Object = string.IsNullOrWhiteSpace(ip.Object) ? null : ip.Object.Trim();
                ip.Layer = string.IsNullOrWhiteSpace(ip.Layer) ? null : ip.Layer.Trim();
            }
            NormalizeTileDefs(l.LegacyTiles);
            if (l.Name.Length == 0) layers.RemoveAt(i);
        }
    }

    /// <summary>Legacy tile definition normalisation (Width/Height default to 16; definitions without a sprite/background cannot be materialised and are dropped).</summary>
    private static void NormalizeTileDefs(List<RoomTileDef>? defs)
    {
        if (defs == null) return;
        for (int i = defs.Count - 1; i >= 0; i--)
        {
            RoomTileDef? d = defs[i];
            if (d == null) { defs.RemoveAt(i); continue; }
            d.Sprite = string.IsNullOrWhiteSpace(d.Sprite) ? null : d.Sprite.Trim();
            d.Background = string.IsNullOrWhiteSpace(d.Background) ? null : d.Background.Trim();
            if (d.Width == 0) d.Width = 16;
            if (d.Height == 0) d.Height = 16;
            if (d.Sprite == null && d.Background == null) defs.RemoveAt(i);
        }
    }

    /// <summary>
    /// Validates the edit config. assets = the currently opened game data (to check whether objects/rooms exist);
    /// baseline = the diff baseline (vanilla data.win, optional): whether the room patches' target rooms and the new rooms "already exist" has to be judged against it,
    /// otherwise new rooms — which always exist in memory — are misjudged as "a room with that name already exists" and the mod can never be generated.
    /// </summary>
    public List<ValidationIssue> Validate(GameData? assets = null, GameData? baseline = null)
    {
        var list = new List<ValidationIssue>();
        void Err(string m) => list.Add(new ValidationIssue { IsError = true, Message = m });
        void Warn(string m) => list.Add(new ValidationIssue { IsError = false, Message = m });

        if (File.Version != 1) Warn($"version={File.Version} (the current generator only writes 1)");
        var m = File.Mod;
        if (string.IsNullOrWhiteSpace(m.Id)) Err("mod.id must not be empty");
        else if (!System.Text.RegularExpressions.Regex.IsMatch(m.Id, "^[A-Za-z0-9_.-]{2,64}$"))
            Err("mod.id may only contain letters/digits/underscore/dot/hyphen (2..64)");
        if (string.IsNullOrWhiteSpace(m.Leaf)) Err("mod.leaf must not be empty");
        else if (!System.Text.RegularExpressions.Regex.IsMatch(m.Leaf, "^(root|chapter[1-7])$"))
            Err("mod.leaf must be root or chapter1..chapter7");
        if (string.IsNullOrWhiteSpace(m.Author)) Warn("mod.author is empty; output goes under mods/<id>/Neutraled/");

        if (File.Battles.Count == 0 && File.Dialogues.Count == 0 && File.Cutscenes.Count == 0
            && File.TextOverrides.Count == 0 && File.RoomPatches.Count == 0 && File.NewRooms.Count == 0
            && File.CodeOverrides.Count == 0)
            Err("At least one battle, dialogue, cutscene, vanilla text override, vanilla code override, or map/room change is required (otherwise the generated mod is empty)");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in File.Battles)
        {
            if (string.IsNullOrWhiteSpace(b.Id)) { Err("battle id must not be empty"); continue; }
            if (!ids.Add(b.Id)) Err($"duplicate battle id: {b.Id}");
            if (b.Kind != "encounter" && b.Kind != "overworld") Err($"{b.Id}: kind must be encounter or overworld");
            if (b.TriggerMode != "auto" && b.TriggerMode != "interact") Err($"{b.Id}: trigger mode must be auto (fires on entry) or interact (fires on Z)");
            if (string.IsNullOrWhiteSpace(b.Room)) Warn($"{b.Id}: no map entity bound (can only be triggered from the console)");
            if (b.InstanceId == 0 && string.IsNullOrWhiteSpace(b.Room)) Warn($"{b.Id}: no instance id bound");
            if (b.Enemies.Count == 0 && b.Kind == "encounter") Err($"{b.Id}: an encounter needs at least one enemy");
            if (b.Enemies.Count > 3) Err($"{b.Id}: at most 3 enemies (a vanilla battle has only 3 monster slots)");
            foreach (var e in b.Enemies)
            {
                if (string.IsNullOrWhiteSpace(e.Object)) Err($"{b.Id}: enemy object must not be empty");
                else if (!e.Object.StartsWith("ntlb_", StringComparison.OrdinalIgnoreCase) &&
                         assets != null && !assets.GameObjects.Any(o => string.Equals(GameData.Name(o.Name), e.Object, StringComparison.OrdinalIgnoreCase)))
                    Err($"{b.Id}: data.win has no object {e.Object}");
                // The ntlb_ prefix = custom enemy objects the generator creates with the mod (present in every chapter), not validated against data.win.
                if (e.Hp < 1) Err($"{b.Id}/{e.Name}: hp must be >= 1");
                if (e.Acts.Count > 6) Err($"{b.Id}/{e.Name}: at most 6 acts");
            }
            if (b.Kind == "encounter" && b.Turns.Count == 0) Warn($"{b.Id}: no turn config, so enemies never fire a barrage");
            foreach (var t in b.Turns)
            {
                foreach (var g in t.Barrages)
                {
                    if (g.Type < 0) Err($"{b.Id}: barrage type must not be negative");
                    if (g.RandomTypes.Count > 0 && g.RandomTypes.Any(x => x < 0)) Err($"{b.Id}: random type must not be negative");
                }
            }
            var trig = b.Trigger;
            if (string.IsNullOrWhiteSpace(trig.Room) && trig.RequiredFlag == 0 && trig.Radius <= 0)
                Warn($"{b.Id}: no trigger condition (room/flag/radius are all empty); can only be triggered from the console with battle start or battle ow");
            if (!string.IsNullOrWhiteSpace(trig.Room) && assets != null &&
                !assets.Rooms.Any(r => string.Equals(GameData.Name(r.Name), trig.Room, StringComparison.OrdinalIgnoreCase)))
                Err($"{b.Id}: data.win has no room {trig.Room}");
            if (b.Kind == "overworld" && b.Overworld.Patterns.Count == 0)
                Warn($"{b.Id}: overworld battles have no barrage mode, only contact/timer checks");
        }

        // ---------------- Dialogue only
        var dlgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in File.Dialogues)
        {
            if (string.IsNullOrWhiteSpace(d.Id)) { Err("dialogue id must not be empty"); continue; }
            if (!dlgIds.Add(d.Id)) Err($"duplicate dialogue id: {d.Id}");
            if (d.Mode != "interact" && d.Mode != "area") Err($"{d.Id}: trigger mode must be interact or area");
            if (string.IsNullOrWhiteSpace(d.Room))
                Warn($"{d.Id}: no map entity bound (can only be triggered from the console with dialogue start)");
            if (d.Lines == null || d.Lines.Count == 0) Warn($"{d.Id}: no text lines, so it displays nothing");
            else if (d.Lines.Any(l => l != null && l.Contains('%')))
                Warn($"{d.Id}: % in text is the vanilla dialogue page break and is removed at runtime");
            var dt = d.Trigger ?? new TriggerDef();
            if (!string.IsNullOrWhiteSpace(dt.Room) && assets != null &&
                !assets.Rooms.Any(r => string.Equals(GameData.Name(r.Name), dt.Room, StringComparison.OrdinalIgnoreCase)))
                Err($"{d.Id}: data.win has no room {dt.Room}");
            if (string.IsNullOrWhiteSpace(dt.Room) && dt.RequiredFlag == 0)
                Warn($"{d.Id}: no trigger condition (room/flag are both empty); can only be triggered from the console with dialogue start");
        }

        // ---------------- Simple cutscene
        var cutIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in File.Cutscenes)
        {
            if (string.IsNullOrWhiteSpace(c.Id)) { Err("cutscene id must not be empty"); continue; }
            if (!cutIds.Add(c.Id)) Err($"duplicate cutscene id: {c.Id}");
            if (!System.Text.RegularExpressions.Regex.IsMatch(c.Id, "^[A-Za-z0-9_.-]{1,64}$"))
                Err($"cutscene id may only contain letters/digits/underscore/dot/hyphen (1..64): {c.Id}");
            if (c.Mode != "interact" && c.Mode != "area") Err($"{c.Id}: trigger mode must be interact or area");
            if (string.IsNullOrWhiteSpace(c.Room))
                Warn($"{c.Id}: no map entity bound (can only be triggered from the console with cutscene start)");
            var ct = c.Trigger ?? new TriggerDef();
            if (!string.IsNullOrWhiteSpace(ct.Room) && assets != null &&
                !assets.Rooms.Any(r => string.Equals(GameData.Name(r.Name), ct.Room, StringComparison.OrdinalIgnoreCase)))
                Err($"{c.Id}: data.win has no room {ct.Room}");
            if (string.IsNullOrWhiteSpace(ct.Room) && ct.RequiredFlag == 0 && ct.Radius <= 0)
                Warn($"{c.Id}: no trigger condition (room/flag/radius are all empty); can only be triggered from the console with cutscene start");
            if (c.Steps == null || c.Steps.Count == 0) { Err($"{c.Id}: a cutscene needs at least 1 step"); continue; }
            for (int si = 0; si < c.Steps.Count; si++)
            {
                var st = c.Steps[si];
                var prefix = $"{c.Id} step {si + 1}";
                if (st.Kind != "wait" && st.Kind != "move" && st.Kind != "face" && st.Kind != "action"
                    && st.Kind != "dialogue" && st.Kind != "flag" && st.Kind != "message"
                    && st.Kind != "sound" && st.Kind != "shake" && st.Kind != "waitinput"
                    && st.Kind != "event" && st.Kind != "script")
                    Err($"{prefix}: unknown step kind {st.Kind} (wait/move/face/action/dialogue/flag/message/sound/shake/waitinput/event/script)");
                if ((st.Kind == "event" || st.Kind == "script") && string.IsNullOrWhiteSpace(st.Script))
                    Err($"{prefix}: a vanilla code step needs the script to run (event name, e.g. gml_Object_obj_x_Step_0)");
                if ((st.Kind == "event" || st.Kind == "script") && st.Frames > 3600)
                    Warn($"{prefix}: the vanilla code step waits {st.Frames} frames after running (>1 minute); make sure this is not a typo");
                if (st.Kind == "sound" && string.IsNullOrWhiteSpace(st.Sound))
                    Err($"{prefix}: a sound step needs a sound asset name");
                if (st.Kind == "sound" && (st.Gain < 0 || st.Gain > 4))
                    Warn($"{prefix}: sound gain {st.Gain} is outside 0..4 (the vanilla volume system clamps it)");
                if (st.Kind == "shake" && st.Frames <= 0)
                    Warn($"{prefix}: the shake step has no frame count (the generator falls back to 20 frames)");
                if (st.Kind == "dialogue" && (st.Lines == null || st.Lines.Count == 0 || st.Lines.All(string.IsNullOrWhiteSpace)))
                    Err($"{prefix}: a dialogue step needs at least one text line");
                if (st.Kind == "action" && !string.IsNullOrWhiteSpace(st.Sprite) && assets != null &&
                    !assets.Sprites.Any(s => string.Equals(GameData.Name(s.Name), st.Sprite, StringComparison.OrdinalIgnoreCase)))
                    Warn($"{prefix}: data.win has no sprite {st.Sprite}");
                if (st.Kind == "move" && st.Actor == "trigger" && string.IsNullOrWhiteSpace(c.ObjectName))
                    Warn($"{prefix}: moves the triggering entity, but the cutscene is not bound to an entity object name");
            }
        }

        // ---------------- Mod settings
        var setIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var featureUse = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in File.Settings)
        {
            if (string.IsNullOrWhiteSpace(s.Id)) { Err("setting id must not be empty"); continue; }
            if (!System.Text.RegularExpressions.Regex.IsMatch(s.Id, "^[A-Za-z0-9_.-]{1,48}$"))
                Err($"setting id may only contain letters/digits/underscore/dot/hyphen (1..48): {s.Id}");
            if (!setIds.Add(s.Id)) Err($"duplicate setting id: {s.Id}");
            var type = (s.Type ?? "").Trim().ToLowerInvariant();
            if (type != "bool" && type != "choice" && type != "int") Err($"{s.Id}: type must be bool/choice/int");
            if (type == "choice" && (s.Options == null || s.Options.Count < 2))
                Err($"{s.Id}: a choice setting needs at least 2 options");
            if (type == "int" && s.Max <= s.Min) Err($"{s.Id}: an int setting requires max > min");
            var feature = (s.Feature ?? "none").Trim().ToLowerInvariant();
            if (feature != "none" && feature != "battlesenabled" && feature != "overworldenabled"
                && feature != "dialoguesenabled" && feature != "cutscenesenabled" && feature != "barragedamagepercent")
                Err($"{s.Id}: feature must be none/battlesEnabled/overworldEnabled/dialoguesEnabled/cutscenesEnabled/barrageDamagePercent");
            else if (feature != "none")
            {
                if (featureUse.ContainsKey(feature)) Warn($"{s.Id}: feature binding {feature} is already taken by {featureUse[feature]} (the latter wins)");
                else featureUse[feature] = s.Id;
                if (feature == "barragedamagepercent" && type != "int")
                    Warn($"{s.Id}: barrageDamagePercent should use the int type (0..200)");
            }
            if (string.IsNullOrWhiteSpace(s.Description)) Warn($"{s.Id}: no description text (the second line on the panel stays blank)");
        }

        // ---------------- Vanilla text overrides
        var textKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in File.TextOverrides)
        {
            var key = (t.Key ?? "").Trim();
            if (key.Length == 0) { Err("Vanilla text override: lang key must not be empty"); continue; }
            if (!textKeys.Add(key)) Err($"Vanilla text override: duplicate key {key} (a key can have only one override)");
            if (string.IsNullOrEmpty(t.Text)) Err($"Vanilla text override {key}: override text is empty (delete this entry to restore the original)");
            else if (t.Text.Contains('%')) Warn($"Vanilla text override {key}: % in text is the vanilla dialogue page break and is removed at runtime");
            if (key.StartsWith("gml_", StringComparison.Ordinal) || key.Contains(' '))
                Warn($"Vanilla text override {key}: does not look like a lang key (vanilla keys usually look like obj_xxx_Draw_0_gml_12_0)");
        }

        // ---------------- Map/room diff
        var patchedRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rp in File.RoomPatches)
        {
            var name = (rp.Name ?? "").Trim();
            if (name.Length == 0) { Err("Map change: target room name must not be empty"); continue; }
            if (!patchedRooms.Add(name)) Err($"Map change: room {name} has several patches (merge them into one before saving)");
            if (rp.IsEmpty) Warn($"Map change {name}: no changes at all (dropped on save)");
            var patchLookup = baseline ?? assets;
            bool roomExists = patchLookup == null
                || patchLookup.Rooms.Any(x => string.Equals(GameData.Name(x.Name), name, StringComparison.OrdinalIgnoreCase));
            if (!roomExists && rp.RemoveFromOrder == true)
                Warn($"Map change {name}: data.win has no such room (room-order removal is skipped)");
            else if (!roomExists)
                Err($"Map change {name}: data.win has no such room (renamed or deleted rooms are not supported yet)");
            if (rp.Width != null && rp.Width == 0) Err($"Map change {name}: width must not be 0");
            if (rp.Height != null && rp.Height == 0) Err($"Map change {name}: height must not be 0");
            var addIds = new HashSet<uint>();
            foreach (var ai in rp.InstancesAdd)
            {
                if (string.IsNullOrWhiteSpace(ai.Object)) Err($"Map change {name}: added instance is missing the object name");
                else if (assets != null && !assets.GameObjects.Any(o => string.Equals(GameData.Name(o.Name), ai.Object, StringComparison.OrdinalIgnoreCase)))
                    Err($"Map change {name}: data.win has no object {ai.Object}");
                if (ai.InstanceId != 0 && !addIds.Add(ai.InstanceId))
                    Err($"Map change {name}: duplicate added instance id {ai.InstanceId}");
            }
            foreach (var mi in rp.InstancesModify)
            {
                if (mi.InstanceId == 0) { Err($"Map change {name}: a modified instance must carry InstanceId"); continue; }
                if (string.IsNullOrWhiteSpace(mi.Object) && mi.X == null && mi.Y == null && mi.Layer == null
                    && mi.ScaleX == null && mi.ScaleY == null && mi.Rotation == null && mi.Color == null
                    && mi.ImageIndex == null && mi.ImageSpeed == null && mi.Nonexistent == null)
                    Warn($"Map change {name}: instance {mi.InstanceId} sets no fields (produces no change)");
            }
            var removeIds = new HashSet<uint>();
            foreach (var ri in rp.InstancesRemove)
            {
                if (ri.InstanceId == 0) Err($"Map change {name}: a removed instance must carry InstanceId");
                else if (!removeIds.Add(ri.InstanceId)) Warn($"Map change {name}: duplicate removed instance {ri.InstanceId}");
            }
            foreach (var ts in rp.TilesSet)
            {
                if (ts.Cells.Count == 0) Warn($"Map change {name}: one tile-write group is empty");
            }
            foreach (var layerName in rp.LayersRemove)
                if (string.IsNullOrWhiteSpace(layerName))
                    Warn($"Map change {name}: one empty layer-removal entry (ignored)");
            var addLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var la in rp.LayersAdd)
            {
                var ln = (la.Name ?? "").Trim();
                if (ln.Length == 0) { Warn($"Map change {name}: an added layer has no name (ignored)"); continue; }
                if (!addLayerNames.Add(ln)) Warn($"Map change {name}: duplicate added layer name {ln}");
                var lt = (la.Type ?? "").Trim().ToLowerInvariant();
                if (lt != "instances" && lt != "tiles" && lt != "assets")
                    Warn($"Map change {name}: layer {ln} type {la.Type} is not supported (only instances/tiles/assets; skipped on deploy)");
                foreach (var ai in la.Instances)
                {
                    if (string.IsNullOrWhiteSpace(ai.Object)) Warn($"Map change {name}: an instance in layer {ln} is missing the object name");
                    else if (assets != null && !assets.GameObjects.Any(o => string.Equals(GameData.Name(o.Name), ai.Object, StringComparison.OrdinalIgnoreCase)))
                        Warn($"Map change {name}: in layer {ln} the instance object {ai.Object} does not exist in data.win");
                }
            }
            foreach (var lt in rp.LegacyTilesSet)
                if (lt.Tiles.Count == 0)
                    Warn($"Map change {name}: legacy tile replace {lt.Layer ?? "(first layer)"} is an empty list (this clears the layer)");
            if (!string.IsNullOrWhiteSpace(rp.Rename))
            {
                var renamed = rp.Rename.Trim();
                if (string.Equals(renamed, name, StringComparison.Ordinal))
                    Warn($"Map change {name}: rename equals name (no rename happens)");
                var renameLookup = baseline ?? assets;
                if (renameLookup != null && renameLookup.Rooms.Any(x => string.Equals(GameData.Name(x.Name), renamed, StringComparison.OrdinalIgnoreCase)))
                    Warn($"Map change {name}: rename target {renamed} already exists in data.win (rename skipped on deploy)");
                if (rp.RemoveFromOrder == true)
                    Warn($"Map change {name}: rename and room-order removal together (both apply; removal locates the old name)");
            }
        }
        var newRoomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nr in File.NewRooms)
        {
            var name = (nr.Name ?? "").Trim();
            if (name.Length == 0) { Err("New room: name must not be empty"); continue; }
            if (!newRoomNames.Add(name)) Err($"New room: duplicate name {name}");
            if (patchedRooms.Contains(name)) Err($"New room {name}: the same name also appears in a map change (a new room cannot be patched)");
            var roomLookup = baseline ?? assets;
            if (roomLookup != null && roomLookup.Rooms.Any(x => string.Equals(GameData.Name(x.Name), name, StringComparison.OrdinalIgnoreCase)))
                Err($"New room {name}: data.win already has a room with this name (rename it or use a map change)");
            if (nr.Width == 0 || nr.Height == 0) Err($"New room {name}: width and height must not be 0");
            var newLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var la in nr.Layers)
            {
                var ln = (la.Name ?? "").Trim();
                if (ln.Length == 0) { Warn($"New room {name}: a layer has no name (ignored)"); continue; }
                if (!newLayerNames.Add(ln)) Warn($"New room {name}: duplicate layer name {ln}");
                var lt = (la.Type ?? "").Trim().ToLowerInvariant();
                if (lt != "instances" && lt != "tiles" && lt != "assets")
                    Warn($"New room {name}: layer {ln} type {la.Type} is not supported (only instances/tiles/assets; skipped on deploy)");
                foreach (var ai in la.Instances)
                    if (string.IsNullOrWhiteSpace(ai.Object))
                        Warn($"New room {name}: an instance in layer {ln} is missing the object name");
            }
        }
        return list;
    }
}
