using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>A record of "some piece of code references some room" (room_goto(room constant), doorRoom = room_x, etc.).</summary>
public sealed class RoomReferenceSite
{
    public string CodeName = "";
    public string TargetRoomName = "";
    public UndertaleRoom? Target;

    /// <summary>Reference form: empty = by name (room_xxx); otherwise the numeric-index spelling (doorRoom / targetRoom / room_goto ...).</summary>
    public string Form = "";

    /// <summary>true means this is a "numeric room index" reference (doorRoom = 219 etc.), not a by-name constant.</summary>
    public bool IsIndexed => Form.Length > 0;

    public override string ToString() => CodeName + " → " + TargetRoomName;
}

/// <summary>A relative jump site (room_next / room_previous / room_goto_next / room_goto_previous).
/// Most DELTARUNE doors rely on this "advance/back from the current room" spelling; deleting or reordering rooms shifts it as a whole, but where it actually jumps
/// depends on the current room at run time and cannot be computed statically - so we only give an "existence reminder" and do not pretend to know the span.</summary>
public sealed class RelativeJumpSite
{
    public string CodeName = "";
    public string Function = "";
    public int Count;

    public override string ToString() => CodeName + " · " + Function + " ×" + Count;
}

/// <summary>Names referenced by name but missing from data.Rooms (dead references in the vanilla data; the game reads them as undefined variables).</summary>
public sealed class DeadNamedReference
{
    public string Name = "";
    public int Count;
    /// <summary>Source samples (at most 3, enough for the user to locate them in the confirmation box).</summary>
    public List<string> Sources = new();

    public override string ToString() => Name + " ×" + Count;
}

/// <summary>A numeric room index reference (doorRoom = 219 / room_goto(219) etc.).</summary>
public sealed class DoorIndexHit
{
    public string Form = "";
    public int Index;
    public bool Valid;

    public override string ToString() => Form + " = " + Index + (Valid ? "" : " (out of range)");
}

/// <summary>Complete result of one reference scan (by-name references + numeric index references + dead references + relative jumps + size statistics).</summary>
public sealed class RoomReferenceScan
{
    public List<RoomReferenceSite> Sites = new();
    public List<RelativeJumpSite> RelativeJumps = new();
    public int RelativeJumpTotal;
    public int CodesScanned;
    /// <summary>How many of the hits came from separate "room PreCreate / gml_RoomCC_*" code entries (coverage evidence).</summary>
    public int PreCreateCodesScanned;
    public int CodesFailed;
    public bool BudgetExhausted;

    /// <summary>Number of valid numeric room index references (doorRoom = 219 / room_goto(219)).</summary>
    public int DoorIndexReferences;
    /// <summary>Number of numeric room indexes out of range (not in [0, Rooms.Count)).</summary>
    public int DoorIndexInvalid;
    /// <summary>Distribution of target rooms of numeric index references (by hit count descending, at most 12).</summary>
    public List<(string RoomName, int Count)> DoorIndexByRoom = new();
    /// <summary>Names referenced by name but missing from data.Rooms (vanilla dead references, merged by name).</summary>
    public List<DeadNamedReference> DeadNamedReferences = new();
    /// <summary>Total hits of dead references (the same name appearing several times counts several times).</summary>
    public int DeadNamedTotal;

    /// <summary>Hits referenced by name (room_xxx constants); numeric index references are not counted here.</summary>
    public int NamedReferenceCount => Sites.Count(s => !s.IsIndexed);

    public string Summary =>
        "Scanned " + CodesScanned + " code segments (" + PreCreateCodesScanned + " of them room PreCreate), " + NamedReferenceCount + " references by name" +
        (DoorIndexReferences > 0 ? ", door-index references: " + DoorIndexReferences + " sites"
         + (DoorIndexInvalid > 0 ? " (" + DoorIndexInvalid + " out of range)" : "") : "") +
        (DeadNamedReferences.Count > 0 ? ", dead references: " + DeadNamedReferences.Count + " names / " + DeadNamedTotal + " sites" : "") +
        (CodesFailed > 0 ? " (" + CodesFailed + " segments failed to decompile)" : "") +
        ", relative jumps: " + RelativeJumpTotal + " total" +
        (BudgetExhausted ? " (scan budget exhausted)" : "");

    /// <summary>Short summary of numeric index doors (at most max target rooms, for the confirmation box).</summary>
    public string DoorIndexSummary(int max = 3)
    {
        if (DoorIndexReferences == 0 && DoorIndexInvalid == 0) return "";
        var parts = new List<string>();
        foreach (var pair in DoorIndexByRoom)
        {
            if (parts.Count >= max) break;
            parts.Add(pair.RoomName + " ×" + pair.Count);
        }
        string roomPart = parts.Count > 0 ? ", concentrated in " + string.Join(", ", parts) : "";
        return "door-index references: " + DoorIndexReferences + " sites"
             + (DoorIndexInvalid > 0 ? " (" + DoorIndexInvalid + " more out-of-range indexes)" : "")
             + roomPart;
    }

    /// <summary>Short summary of dead references (the first max names by hit count descending).</summary>
    public string DeadNamedSummary(int max = 4)
    {
        if (DeadNamedReferences.Count == 0) return "";
        var names = new List<string>();
        foreach (var dead in DeadNamedReferences.OrderByDescending(d => d.Count).ThenBy(d => d.Name, StringComparer.Ordinal))
        {
            if (names.Count >= max) break;
            names.Add(dead.Name + " ×" + dead.Count);
        }
        return "Dead references: " + DeadNamedReferences.Count + " names / " + DeadNamedTotal + " sites (this is how the vanilla data is): "
             + string.Join(", ", names) + (DeadNamedReferences.Count > names.Count ? " etc." : "");
    }

    /// <summary>Short summary of relative jump sources (at most max lines, for the confirmation box / status bar).</summary>
    public string RelativeJumpSummary(int max = 4)
    {
        if (RelativeJumps.Count == 0) return "";
        var names = new List<string>();
        foreach (var site in RelativeJumps)
        {
            if (names.Count >= max) break;
            if (names.Contains(site.CodeName)) continue;
            names.Add(site.CodeName);
        }
        string tail = RelativeJumps.Count > names.Count ? " etc." : "";
        return string.Join("、", names) + tail;
    }
}

/// <summary>
/// P1-6: find "who references this room". Used when deleting / reordering rooms to warn which doors and code are affected.
///
/// * Why decompile instead of scanning bytecode: this version of UTMT flattens resource references in <c>UndertaleInstruction</c>
///   into bare numbers such as <c>ValueInt</c> (there is no <c>Reference&lt;T&gt;</c> type that could be compared directly),
///   and GMS2.3+ resource ids also carry type bits, so guessing references from integers reports a lot of false positives. In decompiled GML a room constant is just
///   the <c>room_xxx</c> name, so comparing names against data.Rooms directly is the most reliable. Decompilation is cached (the same UndertaleCode
///   is only decoded once), so reopening the delete confirmation box repeatedly does not pay the cost again.
///
/// * Scan coverage (completed in P1-6): room creation code + CreationCode/PreCreateCode of the instances in the room +
///   room PreCreate entries such as <c>gml_RoomCC_*</c> + all object events (including inherited) + all scripts +
///   the remaining orphan code entries in data.Code. Only root entries are decompiled (child entry content lives in the root).
///
/// * Numeric room indexes (second batch of P1-6): 96% of ch4's doors are written as <c>doorRoom = 219</c> (a numeric index) rather than
///   <c>room_xxx</c>, so scanning names alone would miss all of them. The narrow criterion only accepts: ① assignments to the room-semantic
///   variables listed in <see cref="DoorIndexVariableNames"/> (doorRoom / targetRoom / nextRoom ...); ② the <c>room_goto(number)</c> calls of
///   <see cref="FindDoorIndexReferencesInClean"/>. A number only counts as valid in [0, Rooms.Count); out of range is counted in <see cref="RoomReferenceScan.DoorIndexInvalid"/>;
///   numbers inside comments and strings are blanked by <see cref="StripCommentsAndStrings"/> first, so they cannot cause false positives.
///
/// * Dead references: names written as <c>room_xxx</c> but absent from data.Rooms (ch4 has 4 of them, that is how the vanilla data is) go into
///   <see cref="RoomReferenceScan.DeadNamedReferences"/> separately; they are not mixed into normal references and not treated as errors.
///
/// * Relative jumps: <c>room_next / room_previous / room_goto_next / room_goto_previous</c> are the
///   mainstream spelling of DELTARUNE doors (ch1's obj_doorC..F). They reference "the neighbour in the flow order", not a specific room,
///   so they are listed separately as <see cref="RelativeJumpSite"/> and only get an existence reminder on delete / reorder.
/// </summary>
public static class RoomReferences
{
    private static readonly Regex RoomToken = new(@"\broom_[A-Za-z0-9_]+", RegexOptions.Compiled);

    private static readonly Regex RelativeJumpToken = new(
        @"\broom_(?:goto_)?(?:next|previous)\s*\(", RegexOptions.Compiled);

    /// <summary>How many relative jump sources to keep at most (enough: the UI shows the first few and hints at the rest via the total).</summary>
    public const int MaxRelativeJumpSources = 20;

    /// <summary>Numeric index doors: assignments "room-semantic variable = number" (case-insensitive).</summary>
    private static readonly Regex RoomIndexAssign = new(
        @"\b([A-Za-z_][A-Za-z0-9_]*)\s*(?::=|=)\s*(-?[0-9]{1,9})\b", RegexOptions.Compiled);

    /// <summary>Numeric index doors: <c>room_goto(219)</c> (room_goto_next / room_goto_previous do not count).</summary>
    private static readonly Regex RoomGotoIndexCall = new(
        @"\broom_goto\s*\(\s*(-?[0-9]{1,9})\s*\)", RegexOptions.Compiled);

    /// <summary>Variable names recognised as "room index semantics" (narrow criterion: only these names, better to under-report).</summary>
    private static readonly HashSet<string> DoorIndexVariableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "doorRoom", "roomRoom", "roomTarget", "targetRoom", "nextRoom", "prevRoom", "gotoRoom",
    };

    /// <summary>GML's built-in room_* function/variable names: they look like room names but are not resource names, so they must not count as by-name references or dead references.</summary>
    private static readonly HashSet<string> BuiltinRoomNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "room_next", "room_previous", "room_goto", "room_goto_next", "room_goto_previous",
        "room_restart", "room_add", "room_duplicate", "room_instance_add", "room_instance_clear",
        "room_set_view", "room_set_view_enabled", "room_set_background", "room_get_name",
        "room_first", "room_last", "room_width", "room_height", "room_speed", "room_persistent",
        "room_caption", "room_current", "room_creation_order",
    };

    /// <summary>
    /// Common local variables that carry a room_ prefix but are not room resources (used heavily in DELTARUNE's objects).
    /// They are excluded when ranking dead references, otherwise the user would read room_id / room_index as "a room that does not exist".
    /// </summary>
    public static readonly HashSet<string> NonRoomVariableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "room_id", "room_index", "room_name", "room_exists", "room_offset", "room_center_x", "room_center_y",
        "room_x", "room_y", "room_w", "room_h", "room_dir", "room_count", "room_num", "room_start", "room_end",
        "room_data", "room_list", "room_prev", "room_target",
    };

    /// <summary>
    /// When an identifier is directly followed by an assignment operator (=, :=, +=, -= ...) it is an assignment target rather than a referenced value, e.g.
    /// room_offset in <c>room_offset = 4</c> does not count as a room reference; ==, !=, &gt;=, &lt;= are not assignments.
    /// </summary>
    private static bool IsAssignmentTarget(string text, int end)
    {
        int i = end;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i >= text.Length) return false;
        char c = text[i];
        if (c == '=') return i + 1 >= text.Length || text[i + 1] != '=';
        if (c == ':') return i + 1 < text.Length && text[i + 1] == '=';
        if (c is '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^')
            return i + 1 < text.Length && text[i + 1] == '=';
        return false;
    }

    /// <summary>Whether this is a GML built-in room_* function / variable (room_goto, room_next, room_width...), not a room resource name.</summary>
    public static bool IsBuiltinRoomName(string? name)
        => !string.IsNullOrEmpty(name) && BuiltinRoomNames.Contains(name!);

    /// <summary>
    /// Blank the contents of comments (// and /* */) and string literals to spaces (keeping newlines), so that
    /// <c>doorRoom = 5</c> inside a comment/string is not taken as a real reference. GML strings are wrapped in " or '; a backslash escape is skipped as 2 characters.
    /// </summary>
    public static string StripCommentsAndStrings(string? gml)
    {
        if (string.IsNullOrEmpty(gml)) return "";
        var sb = new StringBuilder(gml!.Length);
        int i = 0;
        bool inString = false;
        char quote = '\0';
        while (i < gml.Length)
        {
            char c = gml[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < gml.Length) { sb.Append(' '); sb.Append(' '); i += 2; continue; }
                if (c == quote) { inString = false; sb.Append(' '); i++; continue; }
                sb.Append(c == '\n' ? '\n' : ' ');
                i++;
                continue;
            }
            if (c == '/' && i + 1 < gml.Length && gml[i + 1] == '/')
            {
                while (i < gml.Length && gml[i] != '\n') { sb.Append(' '); i++; }
                continue;
            }
            if (c == '/' && i + 1 < gml.Length && gml[i + 1] == '*')
            {
                sb.Append(' '); sb.Append(' '); i += 2;
                while (i < gml.Length)
                {
                    if (gml[i] == '*' && i + 1 < gml.Length && gml[i + 1] == '/')
                    {
                        sb.Append(' '); sb.Append(' '); i += 2;
                        break;
                    }
                    sb.Append(gml[i] == '\n' ? '\n' : ' ');
                    i++;
                }
                continue;
            }
            if (c == '"' || c == '\'' )
            {
                inString = true;
                quote = c;
                sb.Append(' ');
                i++;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Finds numeric room index references in a piece of GML (comments/strings are blanked internally first).</summary>
    public static List<DoorIndexHit> FindDoorIndexReferences(string? gml, int roomCount)
        => FindDoorIndexReferencesInClean(StripCommentsAndStrings(gml), roomCount);

    /// <summary>Same as above, but takes text already passed through <see cref="StripCommentsAndStrings"/> (the scan path blanks only once to save cost).</summary>
    public static List<DoorIndexHit> FindDoorIndexReferencesInClean(string? cleanGml, int roomCount)
    {
        var hits = new List<DoorIndexHit>();
        if (string.IsNullOrEmpty(cleanGml)) return hits;
        foreach (Match m in RoomIndexAssign.Matches(cleanGml!))
        {
            if (!DoorIndexVariableNames.Contains(m.Groups[1].Value)) continue;
            if (!int.TryParse(m.Groups[2].Value, out int index)) continue;
            hits.Add(new DoorIndexHit { Form = m.Groups[1].Value, Index = index, Valid = index >= 0 && index < roomCount });
        }
        foreach (Match m in RoomGotoIndexCall.Matches(cleanGml))
        {
            if (!int.TryParse(m.Groups[1].Value, out int index)) continue;
            hits.Add(new DoorIndexHit { Form = "room_goto", Index = index, Valid = index >= 0 && index < roomCount });
        }
        return hits;
    }

    /// <summary>Only the "by-name references" list (for legacy callers; use <see cref="ScanDetailed"/> when relative jump info is needed).</summary>
    public static List<RoomReferenceSite> Scan(UndertaleData? data, VanillaCode? vanilla = null, int maxCodes = 6000)
        => ScanDetailed(data, vanilla, maxCodes).Sites;

    /// <summary>
    /// Full scan (by-name references + relative jumps + statistics). <paramref name="maxCodes"/> is the decompile entry limit,
    /// protecting the UI from huge files (ch4 is 137 MB); when exceeded, <see cref="RoomReferenceScan.BudgetExhausted"/> is true.
    /// </summary>
    public static RoomReferenceScan ScanDetailed(UndertaleData? data, VanillaCode? vanilla = null, int maxCodes = 20000)
    {
        var result = new RoomReferenceScan();
        if (data?.Rooms == null) return result;

        var byName = new Dictionary<string, UndertaleRoom>(StringComparer.Ordinal);
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            string name = GameData.Name(room.Name);
            if (name.Length > 0) byName[name] = room;
        }
        if (byName.Count == 0) return result;

        vanilla ??= new VanillaCode(data, "");
        var visited = new HashSet<UndertaleCode>();
        var jumpIndex = new Dictionary<string, RelativeJumpSite>(StringComparer.Ordinal);
        var deadIndex = new Dictionary<string, DeadNamedReference>(StringComparer.Ordinal);
        var doorRoomCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        int budget = maxCodes;

        void ScanCode(string ownerLabel, UndertaleCode? code, bool preCreate = false)
        {
            if (code == null) return;
            var root = RootOf(code);
            if (!visited.Add(root)) return;
            if (budget <= 0) { result.BudgetExhausted = true; return; }
            budget--;
            string? text;
            try { text = vanilla.Decompile(root); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[roomref] decompile failed: " + ex.Message);
                result.CodesFailed++;
                return;
            }
            if (text == null) { result.CodesFailed++; return; }
            result.CodesScanned++;
            if (preCreate) result.PreCreateCodesScanned++;
            if (text.Length == 0) return;

            // doorRoom = 5 / "room_xxx" in comments and strings do not count as references: blank them first, then match (narrow criterion, better to under-report).
            string clean = StripCommentsAndStrings(text);
            if (clean.Length == 0) return;

            foreach (Match m in RoomToken.Matches(clean))
            {
                string name = m.Value;
                if (byName.TryGetValue(name, out var target))
                {
                    result.Sites.Add(new RoomReferenceSite { CodeName = ownerLabel, TargetRoomName = name, Target = target });
                    continue;
                }
                if (IsBuiltinRoomName(name)) continue;                       // Functions and built-in variables such as room_goto / room_next / room_width
                if (NonRoomVariableNames.Contains(name)) continue;           // Local variables such as room_id / room_index, not room resource names
                if (IsAssignmentTarget(clean, m.Index + m.Length)) continue; // An assignment target (room_offset = 4) is not a referenced value
                // Referenced by name but missing from data.Rooms: a dead reference in the vanilla data (read as an undefined variable in game), listed separately for the user.
                if (!deadIndex.TryGetValue(name, out var dead))
                {
                    dead = new DeadNamedReference { Name = name };
                    deadIndex[name] = dead;
                    result.DeadNamedReferences.Add(dead);
                }
                dead.Count++;
                result.DeadNamedTotal++;
                if (dead.Sources.Count < 3) dead.Sources.Add(ownerLabel);
            }

            // Numeric room indexes (ch4's 366 doors: doorRoom = 219 / room_goto(219)), converted to target rooms and counted into the reference graph.
            foreach (var hit in FindDoorIndexReferencesInClean(clean, data.Rooms.Count))
            {
                if (!hit.Valid)
                {
                    result.DoorIndexInvalid++;
                    continue;
                }
                var target = data.Rooms[hit.Index];
                string targetName = GameData.Name(target.Name);
                string form = hit.Form == "room_goto" ? "room_goto(" + hit.Index + ")" : hit.Form + " = " + hit.Index;
                result.DoorIndexReferences++;
                if (doorRoomCounts.TryGetValue(targetName, out int seen)) doorRoomCounts[targetName] = seen + 1;
                else doorRoomCounts[targetName] = 1;
                result.Sites.Add(new RoomReferenceSite
                {
                    CodeName = ownerLabel + " / " + form + " → " + targetName,
                    TargetRoomName = targetName,
                    Target = target,
                    Form = hit.Form,
                });
            }

            foreach (Match m in RelativeJumpToken.Matches(clean))
            {
                string fn = m.Value.Trim().TrimEnd('(').Trim();
                result.RelativeJumpTotal++;
                string key = ownerLabel + "\u0001" + fn;
                if (!jumpIndex.TryGetValue(key, out var site))
                {
                    if (jumpIndex.Count >= MaxRelativeJumpSources) continue;
                    site = new RelativeJumpSite { CodeName = ownerLabel, Function = fn };
                    jumpIndex[key] = site;
                    result.RelativeJumps.Add(site);
                }
                site.Count++;
            }
        }

        // 1a. Scan the creation code of all rooms first (237 rooms means 237 snippets, the cheapest pass, and most doorRoom assignments live here).
        //     Keep it separate from instance creation code: ch4 rooms have many instances, so mixing them into one loop would burn the budget in the first few rooms,
        //     leaving "the target room's creation code never reached at all".
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            if (result.BudgetExhausted) break;
            ScanCode("Room " + GameData.Name(room.Name), room.CreationCodeId);
        }

        // 1b. Standalone room PreCreate code entries in data.Code (ch4's gml_RoomCC_*_PreCreate are such orphan code).
        //     Ordered before instance creation code: ch4 has over 4000 such entries, and if they came after the instances the instance code would eat the whole budget,
        //     leaving not a single PreCreate scanned. They are also "code that runs when the room is created", so by-name references are written here.
        if (!result.BudgetExhausted && data.Code != null)
        {
            foreach (var code in data.Code)
            {
                if (code == null || code.ParentEntry != null) continue;
                if (result.BudgetExhausted) break;
                string name = GameData.Name(code.Name);
                if (name.Length == 0) continue;
                if (name.IndexOf("_RoomCC_", StringComparison.Ordinal) < 0 &&
                    name.IndexOf("PreCreate", StringComparison.Ordinal) < 0) continue;
                ScanCode("Room PreCreate " + name, code, preCreate: true);
            }
        }

        // 1c. CreationCode / PreCreateCode of the instances in a room (large, so after room creation code and PreCreate).
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            if (result.BudgetExhausted) break;
            if (room.Layers == null) continue;
            string roomName = GameData.Name(room.Name);
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
            {
                if (result.BudgetExhausted) break;
                string owner = "Room " + roomName + " / " + GameData.Name(inst.ObjectDefinition?.Name) + " #" + inst.InstanceID;
                ScanCode(owner, inst.CreationCode);
                ScanCode(owner, inst.PreCreateCode);
            }
        }

        // 3. All object events (including inheritance from parent objects; EnumerateEvents already fills that in per GameMaker's rules).
        if (!result.BudgetExhausted && data.GameObjects != null)
        {
            foreach (var obj in data.GameObjects)
            {
                if (obj == null) continue;
                if (result.BudgetExhausted) break;
                string objName = GameData.Name(obj.Name);
                foreach (var ev in vanilla.EnumerateEvents(obj))
                {
                    if (result.BudgetExhausted) break;
                    if (ev.Code == null) continue;
                    string owner = "Object " + objName + "." + ev.Name + (ev.Inherited ? " (inherited from " + ev.OwnerObject + ")" : "");
                    ScanCode(owner, ev.Code);
                }
            }
        }

        // 4. All scripts.
        if (!result.BudgetExhausted && data.Scripts != null)
        {
            foreach (var script in data.Scripts)
            {
                if (script == null) continue;
                if (result.BudgetExhausted) break;
                ScanCode("Script " + GameData.Name(script.Name), script.Code);
            }
        }

        // 5. The remaining root entries in data.Code (orphan code nobody really references).
        if (!result.BudgetExhausted && data.Code != null)
        {
            foreach (var code in data.Code)
            {
                if (code == null || code.ParentEntry != null) continue;
                if (result.BudgetExhausted) break;
                ScanCode("Orphan code " + GameData.Name(code.Name), code);
            }
        }

        foreach (var pair in doorRoomCounts
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Take(12))
        {
            result.DoorIndexByRoom.Add((pair.Key, pair.Value));
        }

        Console.WriteLine("[roomref] " + result.Summary);
        return result;
    }

    private static UndertaleCode RootOf(UndertaleCode code)
    {
        int guard = 0;
        while (code.ParentEntry != null && guard++ < 64) code = code.ParentEntry;
        return code;
    }

    /// <summary>Code locations that reference this room (deduplicated, at most max).</summary>
    public static List<RoomReferenceSite> ReferrersOf(IEnumerable<RoomReferenceSite>? sites, UndertaleRoom? target, int max = 8)
    {
        var result = new List<RoomReferenceSite>();
        if (sites == null || target == null) return result;
        foreach (var site in sites)
        {
            if (site.Target == null || !ReferenceEquals(site.Target, target)) continue;
            result.Add(site);
            if (result.Count >= max) break;
        }
        return result;
    }

    public static int ReferrerCount(IEnumerable<RoomReferenceSite>? sites, UndertaleRoom? target)
    {
        if (sites == null || target == null) return 0;
        int n = 0;
        foreach (var site in sites)
            if (site.Target != null && ReferenceEquals(site.Target, target)) n++;
        return n;
    }

    /// <summary>Finds reference locations by name (for the self-test / tools).</summary>
    public static List<RoomReferenceSite> FindByName(IEnumerable<RoomReferenceSite>? sites, string? roomName)
    {
        var result = new List<RoomReferenceSite>();
        if (sites == null || string.IsNullOrEmpty(roomName)) return result;
        foreach (var site in sites)
            if (string.Equals(site.TargetRoomName, roomName, StringComparison.Ordinal)) result.Add(site);
        return result;
    }
}
