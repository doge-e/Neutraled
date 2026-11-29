using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Self-test for the "vanilla interaction/dialogue" scanner: proves it can decompile object events from a real data.win, extract global.msg lines,
/// apply the three-state decision rules, and parse lang text. Reads the source file only, with no disk-write side effects (optional outJson report).
/// </summary>
public static class VanillaScanSelfTest
{
    private static int _fails;
    private static readonly List<string> _lines = new();

    private static void Check(bool ok, string name)
    {
        if (!ok) _fails++;
        Console.WriteLine((ok ? "  [OK] " : "  [FAIL] ") + name);
    }

    private static void Info(string s) => Console.WriteLine("  " + s);

    public static int Run(string srcPath, string? outJson)
    {
        _fails = 0;
        _lines.Clear();
        Console.WriteLine("VANILLA-SCAN-TEST: " + srcPath);
        using var gd = new GameData(srcPath);
        var data = gd.Data;
        var vc = new VanillaCode(data, srcPath);

        Info("lang: " + vc.LangStatus + (vc.LangPath != null ? "  (" + vc.LangPath + ", " + vc.LangEntryCount + " entries)" : ""));

        var obj = data.GameObjects.FirstOrDefault(o => o.Name?.Content == "obj_readable_room1");
        Check(obj != null, "Found object obj_readable_room1");
        if (obj == null)
        {
            Console.WriteLine("VANILLA-SCAN-TEST FAIL (obj not found)");
            return 1;
        }

        var events = vc.EnumerateEvents(obj).ToList();
        Info("Events " + events.Count + ": " + string.Join(", ", events.Take(20).Select(e => e.Name)) + (events.Count > 20 ? " …" : ""));
        Check(events.Count > 0, "Object events can be enumerated");
        Check(events.Any(e => e.Name == "Other_10"), "Has interaction event Other_10");

        int roomIndex = vc.RoomIndex(data.Rooms.FirstOrDefault(r => r.Name?.Content == "room_krisroom"));
        Info("room_krisroom index in data.Rooms = " + roomIndex);
        Check(roomIndex >= 0, "Room index resolves");

        // Scans with the object's real instance coordinates in the room (clicking an instance in the GUI takes exactly this path; with no instance the coordinates are unknown = NaN)
        UndertaleRoom? scanRoom = data.Rooms.FirstOrDefault(r => r.Name?.Content == "room_krisroom");
        float instX = float.NaN, instY = float.NaN;
        if (scanRoom != null)
        {
            foreach (var layer in scanRoom.Layers)
            {
                if (layer.InstancesData?.Instances == null) continue;
                foreach (var inst in layer.InstancesData.Instances)
                {
                    if (!ReferenceEquals(inst.ObjectDefinition, obj)) continue;
                    instX = inst.X; instY = inst.Y;
                    break;
                }
                if (!float.IsNaN(instX)) break;
            }
        }
        Info("obj_readable_room1 instance coords in room_krisroom = " + (float.IsNaN(instX) ? "(no instance, coordinates unknown)" : $"{instX},{instY}"));
        var info = vc.ScanObject(obj, roomIndex, instX, instY);
        Info($"Scan result: events={info.Events.Count}, dialogue events={info.DialogueEventCount}, dialogue lines={info.DialogueLineCount}, total chars={info.TotalChars}, interaction event={(info.InteractionEvent?.Name ?? "(none)")}");
        Check(info.DialogueLineCount > 0, "Interaction object yields dialogue lines");

        int resolved = info.Events.SelectMany(e => e.Lines).Count(l => l.Truth != TriTruth.False);
        Info("Dialogue lines in non-False branches = " + resolved + " / " + info.DialogueLineCount);
        Check(resolved > 0, "Some dialogue lines stay reachable after conditions");

        var firstLines = info.Events.SelectMany(e => e.Lines).Where(l => l.Truth != TriTruth.False).Take(8).ToList();
        foreach (var l in firstLines)
        {
            Info($"  msg[{l.MsgIndex}] truth={l.Truth} key={l.Key} text={(l.Text.Length > 40 ? l.Text[..40] + "…" : l.Text)} cond={(l.Condition.Length > 60 ? l.Condition[..60] + "…" : l.Condition)}");
        }
        if (vc.LangEntryCount > 0)
            Check(firstLines.Any(l => !string.IsNullOrEmpty(l.Text)), "lang text parses (at least one non-empty line)");
        else
            Info("(no lang file, skipping the text-parse criterion; keys must still be shown)");
        Check(firstLines.Any(l => !string.IsNullOrEmpty(l.Key)), "Dialogue lines keep their lang key");

        // Other event keys (some dialogue is not in msg but hangs off other events)
        int otherKeys = info.Events.Sum(e => e.OtherKeys.Count);
        Info("Other lang keys in events (non-msg assignments) = " + otherKeys);

        // Whether instance-creation code / room-creation code is reachable (for read-only display)
        UndertaleRoom? krisroom = data.Rooms.FirstOrDefault(r => r.Name?.Content == "room_krisroom");
        int instCodes = 0, instPre = 0;
        if (krisroom != null)
        {
            foreach (var layer in krisroom.Layers)
                if (layer.InstancesData?.Instances != null)
                    foreach (var inst in layer.InstancesData.Instances)
                    {
                        if (inst.CreationCode != null) instCodes++;
                        if (inst.PreCreateCode != null) instPre++;
                    }
        }
        Info($"room_krisroom: instance creation code={instCodes}, pre-create code={instPre}, room creation code={(krisroom?.CreationCodeId != null ? "yes" : "no")}");
        bool roomCreationOk = true;
        if (krisroom?.CreationCodeId != null)
        {
            var code = vc.Decompile(krisroom.CreationCodeId);
            roomCreationOk = code != null;
            Info("Room creation code length = " + (code?.Length ?? -1));
        }
        Check(roomCreationOk, "Room creation code (if any) decompiles");

        // ── Round2 acceptance: line-count floor / truncation / msc / with arguments / with / chapter inference / non-interactive events ──
        var allLines = info.Events.SelectMany(e => e.Lines).ToList();
        int guessChapter = VanillaCode.GuessChapter(srcPath);
        Info("Chapter inference = " + guessChapter + " (" + srcPath + ")");
        Check(VanillaCode.GuessChapter("chapter2_windows/data.win") == 2
              && VanillaCode.GuessChapter("ch1-edit.win") == 1
              && VanillaCode.GuessChapter(@"C:\games\DELTARUNE\backup\chapter5_windows\data.win") == 5,
              "Chapter inference supports chapterN / chN / backup paths");
        Check(!info.Events.Any(e => e.Truncated), "Dialogue lines are not truncated (MaxLines=4000)");
        if (guessChapter == 1) Check(info.DialogueLineCount >= 400, "ch1 obj_readable_room1 dialogue lines ≥ 400 (actual " + info.DialogueLineCount + ")");
        else if (guessChapter == 2) Check(info.DialogueLineCount >= 700, "ch2 obj_readable_room1 dialogue lines ≥ 700 (actual " + info.DialogueLineCount + ")");
        Check(allLines.Any(l => l.MscNo > 0 && !string.IsNullOrWhiteSpace(l.Text)), "Legacy scr_text msc text parses (not a placeholder)");
        int mscWithCond = allLines.Count(l => l.MscNo > 0 && !string.IsNullOrEmpty(l.Condition));
        Check(mscWithCond > 0, "Expanded msc lines carry the call-site condition (actual " + mscWithCond + " lines)");
        Check(allLines.Count(l => l.Truth == TriTruth.Unknown) > 0, "Unknown conditions stay ? (not judged False)");
        Info("Displayable lines = " + info.DisplayableLineCount + "; runtime text / control-code lines = " + info.RuntimeTextLineCount);
        Check(info.DisplayableLineCount > 0, "Displayable lines > 0 (displayableLines)");
        Check(info.ToString() != null && info.DialogueLineCount == info.DisplayableLineCount + info.RuntimeTextLineCount,
              "Total preserved: dialogue lines = displayable + runtime text (" + info.DialogueLineCount + ")");
        // Control-code residue: when both the lang value and the literal contain only control codes like \C2/\M1, "C2" must not be treated as body text.
        int ctrlLeak = allLines.Count(l => l.Text.Length <= 3 && System.Text.RegularExpressions.Regex.IsMatch(l.Text, @"^[A-Za-z]\d$"));
        Check(ctrlLeak == 0, "No residue like C2/F0 after control-code cleanup (actual " + ctrlLeak + " lines)");
        // Two fixtures, with and without lang (static decision, not relying on opening a second data.win)
        string noLangDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outJson ?? srcPath)) ?? ".", "nolang-fixture");
        Directory.CreateDirectory(noLangDir);
        string noLangWin = Path.Combine(noLangDir, "unknownchapter.win");
        Check(VanillaCode.LangCandidatesFor(noLangWin).All(p => !File.Exists(p)), "No-lang case: none of the candidate paths exist");
        Check(VanillaCode.LangStatusFor(noLangWin).Contains("not found"), "No-lang case text reports lang not found");
        Check(VanillaCode.LangStatusFor(srcPath).Contains("Text source"), "With-lang case text mentions the text source");
        if (!float.IsNaN(instX))
        {
            int reach = allLines.Count(l => l.Truth != TriTruth.False);
            // Note: the reachable line count depends on coordinates — room 2 instance (196,99) has only 11 lines (the x>220 / other-room branches are unreachable); this is the correct value.
            Check(reach >= 5, "Reachable dialogue lines at the instance coords ≥ 5 (actual " + reach + ")");
            Check(allLines.Any(l => l.Truth == TriTruth.False), "Other branches in the same room judge False (else tri-state fix)");
        }
        if (guessChapter == 2) Check(allLines.Any(l => l.RequiresArgs), "ch2 dialogue lines with argument substitution are recognized");
        // Text inside with: scans a batch of objects with Other_10, confirming x/y become Unknown and the text is not lost
        bool sawWith = false, sawWithText = false;
        int scanned = 0;
        foreach (var o in data.GameObjects)
        {
            if (o == null || scanned >= 80) continue;
            var evs = vc.EnumerateEvents(o);
            if (!evs.Any(e => e.IsInteraction)) continue;
            scanned++;
            var wi = vc.ScanObject(o, roomIndex, float.NaN, float.NaN);
            foreach (var l in wi.Events.SelectMany(e => e.Lines))
            {
                if (l.Condition.Contains("within with", StringComparison.Ordinal)) { sawWith = true; if (!string.IsNullOrEmpty(l.Text)) sawWithText = true; }
            }
            if (sawWithText) break;
        }
        if (sawWith) Check(sawWithText, "Text inside with is kept (condition marked ?, text not lost)");
        else Info("Scanned " + scanned + " interaction objects: no in-with dialogue sample in this chapter (skipping the with criterion)");
        // Non-interactive Other_* annotation
        bool nonInterFriendly = false;
        foreach (var o in data.GameObjects)
        {
            if (o == null) continue;
            foreach (var e in vc.EnumerateEvents(o))
            {
                if (e.Name.StartsWith("Other_", StringComparison.Ordinal) && e.Name != "Other_10"
                    && e.Friendly.Contains("non-interaction event", StringComparison.Ordinal)) { nonInterFriendly = true; break; }
            }
            if (nonInterFriendly) break;
        }
        Check(nonInterFriendly, "Non-interaction Other_* events are labeled non-interaction event");

        // ── Event inheritance (GameMaker rule: an event not defined on the child object runs the parent's) ──
        // Without handling inheritance, "vanilla entity interaction has dialogue" would show as "no dialogue bound" (typical case: a readable object's Other_10 lives on the parent object).
        int inheritedObjects = 0;
        foreach (var o in data.GameObjects)
        {
            if (o == null) continue;
            if (vc.EnumerateEvents(o).Any(e => e.Inherited)) inheritedObjects++;
        }
        Info("Objects with inherited events = " + inheritedObjects + " / " + data.GameObjects.Count);
        Check(inheritedObjects > 0, "Event inheritance enumerates (a child object takes the parent's event)");

        bool dupOther = false;
        foreach (var o in data.GameObjects)
        {
            if (o == null) continue;
            if (vc.EnumerateEvents(o).Count(x => x.Name == "Other_10") > 1) { dupOther = true; break; }
        }
        Check(!dupOther, "A child overriding a parent event is not listed twice");

        var inhCand = data.GameObjects.FirstOrDefault(o => o != null && vc.EnumerateEvents(o).Any(e => e.Inherited));
        Check(inhCand != null, "An object with inherited events exists");
        if (inhCand != null)
        {
            var ci = vc.ScanObject(inhCand, roomIndex, float.NaN, float.NaN);
            Check(ci.AllEventNames.Any(n => n.Contains(" (inherited)")),
                  $"Scan result marks inherited events: {GameData.Name(inhCand.Name)}");
            Info($"  inherited dialogue lines = {ci.InheritedDialogueLineCount} / total {ci.DialogueLineCount}; parent chain = {string.Join(" → ", ci.ParentChain)}");
        }
        var childInh = data.GameObjects.FirstOrDefault(o => o != null && vc.EnumerateEvents(o).Any(e => e.Inherited && e.IsInteraction));
        if (childInh != null)
        {
            var ci = vc.ScanObject(childInh, roomIndex, float.NaN, float.NaN);
            var ie = ci.InteractionEvent;
            Check(ie != null && ie.Inherited && ie.OwnerObject.Length > 0,
                  $"Inherited interaction event recognized as interaction: {GameData.Name(childInh.Name)} ← {ie?.OwnerObject}");
            Info($"  inherited interaction event dialogue lines = {ci.InheritedDialogueLineCount} / total {ci.DialogueLineCount}");
        }
        else
        {
            Info("No inherited Other_10 sample in this chapter: skipping the interaction-inheritance criterion (enumeration/dedup already covered by the two criteria above)");
        }

        if (outJson != null)
        {
            var payload = new Dictionary<string, object?>
            {
                ["dataWin"] = srcPath,
                ["langPath"] = vc.LangPath,
                ["langEntries"] = vc.LangEntryCount,
                ["langStatus"] = vc.LangStatus,
                ["roomIndex"] = roomIndex,
                ["object"] = info.ObjectName,
                ["eventNames"] = info.AllEventNames,
                ["dialogueEvents"] = info.DialogueEventCount,
                ["dialogueLines"] = info.DialogueLineCount,
                ["displayableLines"] = info.DisplayableLineCount,
                ["runtimeTextLines"] = info.RuntimeTextLineCount,
                ["totalChars"] = info.TotalChars,
                ["interactionEvent"] = info.InteractionEvent?.Name,
                ["interactionInherited"] = info.InteractionEvent?.Inherited ?? false,
                ["interactionOwner"] = info.InteractionEvent?.OwnerObject,
                ["parentChain"] = info.ParentChain,
                ["inheritedDialogueLines"] = info.InheritedDialogueLineCount,
                ["inheritedObjects"] = inheritedObjects,
                ["events"] = info.Events.Select(e => new Dictionary<string, object?>
                {
                    ["name"] = e.Name,
                    ["friendly"] = e.Friendly,
                    ["codeLength"] = e.Chars,
                    ["msgAssigns"] = e.MsgAssignCount,
                    ["dynamic"] = e.DynamicCount,
                    ["truncated"] = e.Truncated,
                    ["lines"] = e.Lines.Select(l => new Dictionary<string, object?>
                    {
                        ["msg"] = l.MsgIndex,
                        ["msc"] = l.MscNo,
                        ["key"] = l.Key,
                        ["text"] = l.DisplayText,
                        ["runtimeText"] = l.RuntimeText,
                        ["condition"] = l.Condition,
                        ["truth"] = l.Truth.ToString(),
                        ["event"] = l.EventName,
                        ["friendly"] = l.EventFriendly,
                    }).ToList(),
                    ["otherKeys"] = e.OtherKeys,
                }).ToList(),
            };
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            var dir = Path.GetDirectoryName(Path.GetFullPath(outJson));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outJson, json + Environment.NewLine, new UTF8Encoding(false));
            Info("Report: " + Path.GetFullPath(outJson) + " (" + json.Length + " chars)");
        }

        Console.WriteLine(_fails == 0 ? "VANILLA-SCAN-TEST PASS" : $"VANILLA-SCAN-TEST FAIL ({_fails})");
        return _fails == 0 ? 0 : 1;
    }

    /// <summary>Exports one single-object scan as JSON (for the CLI vanilla-scan; fields match the self-test report so results can be reconciled with the baseline key by key).</summary>
    public static string BuildScanJson(VanillaCode vc, VanillaObjectInfo info, string srcPath, int roomIndex, float x, float y, string roomName)
    {
        var payload = new Dictionary<string, object?>
        {
            ["dataWin"] = Path.GetFullPath(srcPath),
            ["room"] = roomName,
            ["roomIndex"] = roomIndex,
            ["x"] = float.IsNaN(x) ? null : x,
            ["y"] = float.IsNaN(y) ? null : y,
            ["langPath"] = vc.LangPath,
            ["langEntries"] = vc.LangEntryCount,
            ["langStatus"] = vc.LangStatus,
            ["object"] = info.ObjectName,
            ["eventNames"] = info.AllEventNames,
            ["dialogueEvents"] = info.DialogueEventCount,
            ["dialogueLines"] = info.DialogueLineCount,
            ["displayableLines"] = info.DisplayableLineCount,
            ["runtimeTextLines"] = info.RuntimeTextLineCount,
            ["totalChars"] = info.TotalChars,
            ["interactionEvent"] = info.InteractionEvent?.Name,
            ["interactionInherited"] = info.InteractionEvent?.Inherited ?? false,
            ["interactionOwner"] = info.InteractionEvent?.OwnerObject,
            ["parentChain"] = info.ParentChain,
            ["inheritedDialogueLines"] = info.InheritedDialogueLineCount,
            ["events"] = info.Events.Select(e => new Dictionary<string, object?>
            {
                ["name"] = e.Name,
                ["friendly"] = e.Friendly,
                ["codeLength"] = e.Chars,
                ["msgAssigns"] = e.MsgAssignCount,
                ["dynamic"] = e.DynamicCount,
                ["truncated"] = e.Truncated,
                ["lines"] = e.Lines.Select(l => new Dictionary<string, object?>
                {
                    ["msg"] = l.MsgIndex,
                    ["msc"] = l.MscNo,
                    ["key"] = l.Key,
                    ["text"] = l.DisplayText,
                    ["runtimeText"] = l.RuntimeText,
                    ["rawText"] = l.Text,
                    ["condition"] = l.Condition,
                    ["truth"] = l.Truth.ToString(),
                    ["requiresArgs"] = l.RequiresArgs,
                    ["event"] = l.EventName,
                }).ToList(),
                ["otherKeys"] = e.OtherKeys,
            }).ToList(),
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }
}