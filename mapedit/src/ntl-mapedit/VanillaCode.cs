using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Reflection;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Tri-state boolean: runtime state appearing in conditions (plot flags / save variables / input) is always Unknown.</summary>
public enum TriTruth { False = 0, Unknown = 1, True = 2 }

/// <summary>A dialogue assignment parsed out of a vanilla object event (global.msg[n] = ...).</summary>
public sealed class VanillaDialogueLine
{
    public int MsgIndex = -1;
    public string Key = "";
    /// <summary>Readable text resolved from the lang file; empty when it cannot be resolved (only the Key is shown).</summary>
    public string Text = "";
    public string Condition = "";
    public TriTruth Truth = TriTruth.Unknown;
    public string EventName = "";
    public string EventFriendly = "";
    /// <summary>The text has % placeholders (scr_84_get_subst_string); the parameters are substituted when it is actually displayed.</summary>
    public bool RequiresArgs;
    /// <summary>The msc number (≥0) when expanded from legacy scr_text; used to show [msc N] in the UI.</summary>
    public int MscNo = -1;
    /// <summary>true = this line is only control codes/runtime text (neither the lang nor the literal yields readable body text); the UI lists it separately and it does not count towards readable lines.</summary>
    public bool RuntimeText;

    /// <summary>The line number of this line in the decompiled event code (0-based, -1 = unknown).
    /// Several lines of dialogue of the same cutscene/battle are **consecutive assignments** in the code; sorting by it reveals "the order of this passage",
    /// and during translation it is used to judge context (what precedes, what follows).</summary>
    public int CodeLine = -1;

    public string DisplayText
    {
        get
        {
            if (!string.IsNullOrEmpty(Text)) return Text;
            if (RuntimeText) return "(runtime text / control codes)";
            return Key.Length > 0 ? "(no text)" : "(runtime text)";
        }
    }

    public string BestKey => Key;

    /// <summary>Player view: control codes removed, &amp; and / turned back into line breaks as the vanilla typewriter does (see <see cref="VanillaText"/>).</summary>
    public string PlayerText => VanillaText.Render(Text);

    /// <summary>The name of the object this line belongs to (= who says it; the translation team locates the entity by it).</summary>
    public string Owner = "";
    /// <summary>Coordinates of the owning instance; entities created dynamically at runtime are NaN (no static position).</summary>
    public float X = float.NaN;
    public float Y = float.NaN;

    /// <summary>true = this text looks untranslated (it has English and no CJK characters).</summary>
    public bool Untranslated => VanillaText.LooksUntranslated(Text);

    /// <summary>Position text: coordinates for a static instance, empty for dynamic entities (the caller fills in the creator).</summary>
    public string SpotText => float.IsNaN(X) || float.IsNaN(Y)
        ? ""
        : "(" + X.ToString("0") + ", " + Y.ToString("0") + ")";
}

/// <summary>The parse result of one vanilla object event (Create_0 / Other_10 / ...).</summary>
public sealed class VanillaEventInfo
{
    public string Name = "";
    public string Friendly = "";
    public string CodeName = "";
    public UndertaleCode? Code;
    public bool IsInteraction;
    /// <summary>Event type / subtype numbers (0=Create, 3=Step, 8=Draw, 10=Other...; used by the "vanilla code reference" step).</summary>
    public int EventType = -1;
    public int EventSub = -1;
    /// <summary>The object where the event is actually defined (the parent object's name when inherited).</summary>
    public string OwnerObject = "";
    /// <summary>true = this object does not define the event, so the parent object's event runs (GameMaker event inheritance).</summary>
    public bool Inherited;
    public int Chars;
    public int MsgAssignCount;
    public int DynamicCount;
    public bool Truncated;
    public string Note = "";
    public List<VanillaDialogueLine> Lines = new();
    public List<string> OtherKeys = new();
    public bool HasDialogue => Lines.Count > 0;
}

/// <summary>Dialogue/interaction summary of one vanilla game object (read-only; conditions estimated from the current room + coordinates).</summary>
public sealed class VanillaObjectInfo
{
    public string ObjectName = "";
    public string Note = "";
    public List<string> AllEventNames = new();
    /// <summary>Parent object chain (immediate parent → further up). Events inherit per GameMaker rules: an event the child does not define uses the parent's.</summary>
    public List<string> ParentChain = new();
    /// <summary>How many dialogue lines come from inherited events.</summary>
    public int InheritedDialogueLineCount;
    public List<VanillaEventInfo> Events = new();
    public VanillaEventInfo? InteractionEvent;
    public int DialogueLineCount;
    /// <summary>Number of readable body lines (= DialogueLineCount - RuntimeTextLineCount).</summary>
    public int DisplayableLineCount;
    /// <summary>Number of lines with only control codes/runtime text and no readable body.</summary>
    public int RuntimeTextLineCount;
    public int DialogueEventCount;
    public int TotalChars;
    public bool AllEventsParsed;
}

/// <summary>
/// Vanilla event/dialogue scanner: lazily decompiles the code entries in data.win (Underanalyzer) and
/// extracts assignments like <c>global.msg[n] = scr_84_get_lang_string("key")</c> together with the enclosing if/else conditions,
/// then resolves the text with lang/lang_en.json from the same directory (Chinese in a translated build).
/// Design tradeoff: no full AST walk; the decompiled text is parsed instead — its output format is stable, and with brace depth +
/// an if/else condition stack it is enough to reconstruct "which dialogue appears under which conditions"; unknown globals in conditions (global.plot etc.) stay Unknown.
/// </summary>
public sealed class VanillaCode
{
    private static readonly Regex MsgAssign = new(
        // Note: choicemsg[ must be excluded — it is just msg[ with a prefix, and the old regex's optional ?:global\. would extract choicemsg as msg.
        @"(?<![A-Za-z0-9_.])(?:global\.)?msg\[\s*(\d+)\s*\]\s*(?:\+=|=)\s*(.+?);\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MscAssign = new(
        @"global\.msc\s*=\s*(\d+)\s*;",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LangKeyCall = new(
        @"scr_84_get_lang_string\(\s*""((?:[^""\\]|\\.)*)""\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LiteralOnly = new(
        @"^\s*""((?:[^""\\]|\\.)*)""\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>stringsetloc("English text", "lang key") — the localised version of stringset.</summary>
    private static readonly Regex StringSetLocCall = new(
        @"stringsetloc\(\s*""((?:[^""\\]|\\.)*)""\s*,\s*""((?:[^""\\]|\\.)*)""\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A function call line: name(args); (commas/brackets inside the arguments are split by TryCall itself).</summary>
    private static readonly Regex FuncCallRx = new(
        @"^([A-Za-z_][A-Za-z0-9_]*)\((.*)\)\s*;?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex CaseLabelRx = new(
        @"^case\s+(\d+)\s*:\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Room name identifier in a condition (like room_forest_starwalker); evaluation turns it into the data.Rooms index.</summary>
    private static readonly Regex RoomIdentRx = new(
        @"(?<![A-Za-z0-9_])room_[A-Za-z0-9_]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Shared with the task 58 GML sprite scanner so object event labels stay identical.</summary>
    internal static readonly string[] EventTypeNames =
    {
        "Create", "Destroy", "Alarm", "Step", "Collision", "Keyboard", "Mouse", "Other",
        "Draw", "KeyPress", "KeyRelease", "Trigger", "CleanUp", "Gesture", "PreCreate",
    };

    private readonly UndertaleData _data;
    private readonly string _dataWinPath;
    private readonly Dictionary<UndertaleCode, string?> _decompileCache = new();
    private readonly Dictionary<string, int> _roomIndex = new(StringComparer.Ordinal);

    private Dictionary<string, string>? _lang;
    private string? _langPath;
    private bool _langTried;
    private bool _decompileAvailable = true;
    private bool _decompileInitTried;
    /// <summary>Global decompile context: the same static reference path as builder's Injector.Decompile. Building it takes about 1–3 seconds, so it must be reused.</summary>
    private GlobalDecompileContext? _gctx;
    private string? _decompileError;
    /// <summary>Per-event dialogue line cap (the old version used 160 and silently truncated; now raised to 4000 and truncation is surfaced in the UI).</summary>
    public const int MaxLines = 4000;
    private Dictionary<int, List<VanillaDialogueLine>>? _mscCases;
    private bool _mscCasesTried;
    private bool _inMscParse;

    public VanillaCode(UndertaleData data, string dataWinPath)
    {
        _data = data;
        _dataWinPath = dataWinPath;
        try
        {
            for (int i = 0; i < data.Rooms.Count; i++)
            {
                var nm = data.Rooms[i]?.Name?.Content;
                if (!string.IsNullOrEmpty(nm) && !_roomIndex.ContainsKey(nm!)) _roomIndex[nm!] = i;
            }
        }
        catch { }
    }

    public string DataWinPath => _dataWinPath;

    /// <summary>The underlying data.win model: face table parsing, sprite texture access etc. need to read resources directly.</summary>
    public UndertaleData Data => _data;

    /// <summary>lang file path; null means neither the same directory nor the fallback directories have one.</summary>
    public string? LangPath { get { EnsureLang(); return _langPath; } }

    public int LangEntryCount { get { EnsureLang(); return _lang?.Count ?? 0; } }

    /// <summary>The lang table for the current data.win (key -> text in the current language); null = no lang file found.</summary>
    public IReadOnlyDictionary<string, string>? LangMap { get { EnsureLang(); return _lang; } }

    public string LangStatus
    {
        get
        {
            EnsureLang();
            if (_langPath != null) return $"Text source: {_langPath} ({_lang!.Count} entries)";
            return "lang/lang_en.json not found (showing lang keys only)";
        }
    }

    public string? DecompileError => _decompileError;

    public int RoomIndex(UndertaleRoom? room)
    {
        if (room == null) return -1;
        var nm = room.Name?.Content ?? "";
        return nm.Length > 0 && _roomIndex.TryGetValue(nm, out int idx) ? idx : -1;
    }

    /// <summary>
    /// Room resource index → room name (the index is the value behind the GML room variable / <c>room == N</c> comparison).
    /// When the translation team sees <c>room == 45</c> in a condition, this turns it into "room_schoollobby" so they know which scene they are in.
    /// </summary>
    public string? RoomNameOf(int index)
    {
        if (index < 0) return null;
        try
        {
            var rooms = _data.Rooms;
            if (index < rooms.Count)
            {
                var nm = rooms[index]?.Name?.Content;
                if (!string.IsNullOrEmpty(nm)) return nm;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Total room count of this chapter (valid index range 0..Count-1).</summary>
    public int RoomCount
    {
        get
        {
            try { return _data.Rooms.Count; }
            catch { return 0; }
        }
    }

    /// <summary>
    /// Initialises the decompiler.
    /// The old implementation used reflection: Assembly.LoadFrom(Path.GetDirectoryName(typeof(UndertaleData).Assembly.Location) + "Underanalyzer.dll").
    /// In a single-file publish Assembly.Location is an empty string ⇒ the bare file name "Underanalyzer.dll" is built (relative to the process cwd) ⇒ loading fails
    /// ⇒ _decompileAvailable=false ⇒ every event decompiles to empty, dialogue behaviour is 0, vanilla-scan FAIL(13).
    /// Now it uses exactly the same static reference path as builder's Injector.Decompile (the csproj already has <Reference Include="Underanalyzer">,
    /// which a single-file publish bundles, so there is no runtime dll probing at all):
    ///   new GlobalDecompileContext(data) + new Underanalyzer.Decompiler.DecompileContext(gctx, code, null).DecompileToString()
    /// Building the context takes about 1–3 seconds (it scans the whole asset table), so it is cached and reused instead of rebuilt per event.
    /// </summary>
    private void EnsureDecompiler()
    {
        if (_decompileInitTried) return;
        _decompileInitTried = true;
        try
        {
            _gctx = new GlobalDecompileContext(_data);
        }
        catch (Exception ex)
        {
            _decompileAvailable = false;
            _decompileError = "GlobalDecompileContext: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>Decompiles one code entry (cached). Returns null on failure (other entries are unaffected).</summary>
    public string? Decompile(UndertaleCode? code)
    {
        if (code == null) return "";
        if (_decompileCache.TryGetValue(code, out var cached)) return cached;
        string? text = null;
        EnsureDecompiler();
        if (_decompileAvailable && _gctx != null)
        {
            try
            {
                text = new global::Underanalyzer.Decompiler.DecompileContext(_gctx, code, null!).DecompileToString();
            }
            catch (Exception ex)
            {
                _decompileError = ex.GetType().Name + ": " + ex.Message;
                text = null;
            }
        }
        _decompileCache[code] = text;
        return text;
    }

    /// <summary>
    /// Lists all events of an object that contain code (without decompiling), and adds the parent object's events per the GameMaker event inheritance rule:
    /// an event with the same name defined by the child fully overrides the parent's (no merging); only undefined ones use the parent's.
    /// </summary>
    public List<VanillaEventInfo> EnumerateEvents(UndertaleGameObject? obj)
    {
        var list = new List<VanillaEventInfo>();
        if (obj == null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<UndertaleGameObject>();
        var cur = obj;
        int depth = 0;
        while (cur != null && depth < 12 && visited.Add(cur))
        {
            foreach (var ev in EnumerateOwnEvents(cur))
            {
                if (!seen.Add(ev.Name)) continue;
                ev.Inherited = depth > 0;
                ev.OwnerObject = cur.Name?.Content ?? "";
                list.Add(ev);
            }
            cur = cur.ParentId;
            depth++;
        }
        return list;
    }

    /// <summary>Lists only the events defined by the object itself (no inheritance).</summary>
    private List<VanillaEventInfo> EnumerateOwnEvents(UndertaleGameObject obj)
    {
        var list = new List<VanillaEventInfo>();
        if (obj.Events == null) return list;
        for (int i = 0; i < obj.Events.Count; i++)
        {
            var sub = obj.Events[i];
            if (sub == null) continue;
            for (int j = 0; j < sub.Count; j++)
            {
                var ev = sub[j];
                if (ev?.Actions == null) continue;
                UndertaleCode? code = null;
                for (int a = 0; a < ev.Actions.Count; a++)
                {
                    var act = ev.Actions[a];
                    if (act?.CodeId != null) { code = act.CodeId; break; }
                }
                if (code == null) continue;
                string type = i >= 0 && i < EventTypeNames.Length ? EventTypeNames[i] : "Event" + i;
                // The event number follows EventSubtype (the inner list position j is not the subtype, e.g. Other_10 may sit at list position 0).
                int subtype = (int)ev.EventSubtype;
                string name = type + "_" + subtype;
                list.Add(new VanillaEventInfo
                {
                    Name = name,
                    Friendly = FriendlyEventName(type, subtype),
                    CodeName = code.Name?.Content ?? name,
                    Code = code,
                    EventType = i,
                    EventSub = subtype,
                    IsInteraction = type == "Other" && subtype == 10,
                });
            }
        }
        return list;
    }

    /// <summary>
    /// Scans an object's dialogue events. With quick=true it parses only the event types most likely to hold dialogue (Create/Other/Alarm/KeyPress/...),
    /// skipping huge events like Step/Draw; pass quick=false when the viewer needs everything.
    /// </summary>
    public VanillaObjectInfo ScanObject(UndertaleGameObject? obj, int roomIndex, float x, float y, bool quick = true)
    {
        var info = new VanillaObjectInfo { ObjectName = obj?.Name?.Content ?? "" };
        if (obj == null) { info.Note = "(no object definition)"; return info; }
        var events = EnumerateEvents(obj);
        info.AllEventNames = events.Select(e => e.Inherited ? e.Friendly + " (inherited)" : e.Friendly).ToList();
        var chain = new List<string>();
        var p = obj.ParentId;
        int guard = 0;
        while (p != null && guard++ < 12)
        {
            chain.Add(GameData.Name(p.Name));
            p = p.ParentId;
        }
        info.ParentChain = chain;
        foreach (var ev in events)
        {
            bool quickCandidate = ev.IsInteraction || ev.Name.StartsWith("Create_", StringComparison.Ordinal)
                || ev.Name.StartsWith("Other_", StringComparison.Ordinal)
                || ev.Name.StartsWith("Alarm_", StringComparison.Ordinal)
                || ev.Name.StartsWith("KeyPress_", StringComparison.Ordinal)
                || ev.Name.StartsWith("Collision_", StringComparison.Ordinal)
                || ev.Name.StartsWith("PreCreate_", StringComparison.Ordinal);
            if (quick && !quickCandidate) continue;
            ParseEvent(ev, roomIndex, x, y);
            info.TotalChars += ev.Chars;
            if (ev.HasDialogue)
            {
                info.Events.Add(ev);
                info.DialogueLineCount += ev.Lines.Count;
                info.DialogueEventCount++;
                if (ev.IsInteraction) info.InteractionEvent = ev;
            }
            else if (ev.IsInteraction)
            {
                info.InteractionEvent = ev;
            }
            else if (!quick && ev.OtherKeys.Count > 0)
            {
                info.Events.Add(ev);
            }
        }
        if (!quick) info.AllEventsParsed = true;
        info.InheritedDialogueLineCount = info.Events.Where(e => e.Inherited).Sum(e => e.Lines.Count);
        info.RuntimeTextLineCount = info.Events.Sum(e => e.Lines.Count(l => l.RuntimeText));
        info.DisplayableLineCount = info.DialogueLineCount - info.RuntimeTextLineCount;
        if (info.InteractionEvent == null)
            info.InteractionEvent = events.FirstOrDefault(e => e.IsInteraction);
        if (info.DialogueLineCount == 0 && info.Events.Count == 0)
            info.Note = "(no global.msg assignment found in this object's events)";
        // Backfills "who says this line + where they say it": the translation team only knows "who / which room / which position",
        // so the object name and coordinates must be recovered from the dialogue line to locate the entity without knowing obj names.
        foreach (var ev in info.Events)
        {
            foreach (var ln in ev.Lines)
            {
                if (ln.Owner.Length == 0) ln.Owner = info.ObjectName;
                ln.X = x;
                ln.Y = y;
            }
        }
        return info;
    }

    /// <summary>Parses one event's dialogue assignments (may be called repeatedly; results are written back into ev.Lines).</summary>
    public void ParseEvent(VanillaEventInfo ev, int roomIndex, float x, float y)
    {
        if (ev.Lines.Count > 0 || ev.Note.Length > 0) return;
        string? text;
        try { text = Decompile(ev.Code); }
        catch (Exception ex) { ev.Note = "Decompile failed: " + ex.Message; return; }
        if (text == null)
        {
            ev.Note = "Decompiler unavailable: " + (_decompileError ?? "unknown reason");
            return;
        }
        if (text.Length == 0) { ev.Note = "(empty event)"; return; }
        ev.Chars = text.Length;
        try { ParseText(ev, text, roomIndex, x, y); }
        catch (Exception ex) { ev.Note = "Parse failed: " + ex.Message; }
    }

    // ───────────────────────── Text parsing ─────────────────────────

    private sealed class Frame
    {
        public string Kind = "if";              // if / else-if / else / with / loop / try
        public string CondText = "";
        public TriTruth Truth = TriTruth.Unknown;
        public TriTruth CondTruth = TriTruth.Unknown;
        public TriTruth ParentTruth = TriTruth.Unknown;
        public TriTruth ChainNot = TriTruth.Unknown; // "none of the previous branches matched" within this if/else chain
        public int CondDepth;
        public int BodyDepth = -1;
        public bool Pending;     // The condition line has no inline '{'; the decompiler puts '{' on the next line, so wait for the next line to decide block/single statement
        public bool HasBody => BodyDepth >= 0;
    }

    /// <summary>Writes one dialogue whose "text + lang key" has been resolved into ev.Lines: the language file first, then the English literal.</summary>
    private void EmitResolved(VanillaEventInfo ev, int msgIdx, string? literal, string? key,
        bool requiresArgs, string cond, TriTruth truth, int mscNo, int cap, int codeLine = -1)
    {
        if (ev.Lines.Count >= cap) { ev.Truncated = true; return; }
        ev.MsgAssignCount++;
        string text = !string.IsNullOrEmpty(key) ? ResolveKey(key!) : "";
        if (text.Length == 0 && literal != null) text = Clean(UnescapeGml(literal));
        // Pure control-code text (e.g. a lang value of only "\C2 ") is empty after cleaning: as long as the source really writes a string literal / has a lang key,
        // the line is kept and marked "runtime text/control codes", not mixed into the readable-body count (the independent audit requires separate reporting).
        if (text.Length == 0 && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(literal)) { ev.DynamicCount++; return; }
        bool runtimeOnly = text.Length == 0;
        ev.Lines.Add(new VanillaDialogueLine
        {
            RuntimeText = runtimeOnly,
            MsgIndex = msgIdx,
            Key = key ?? "",
            Text = text,
            Condition = cond,
            Truth = truth,
            EventName = ev.Name,
            EventFriendly = ev.Friendly,
            RequiresArgs = requiresArgs,
            MscNo = mscNo,
            CodeLine = codeLine,
        });
    }

    /// <summary>Splits a function call line name(a, b, c); (commas/brackets inside strings are not split).</summary>
    private static bool TryCall(string raw, out string name, out List<string> args)
    {
        name = "";
        args = new List<string>();
        var m = FuncCallRx.Match(raw.Trim());
        if (!m.Success) return false;
        name = m.Groups[1].Value;
        string inner = m.Groups[2].Value;
        var sb = new StringBuilder();
        int depth = 0;
        bool inStr = false;
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (inStr)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < inner.Length) sb.Append(inner[++i]);
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') { inStr = true; sb.Append(c); continue; }
            if (c == '(' || c == '[') { depth++; sb.Append(c); continue; }
            if (c == ')' || c == ']') { depth--; sb.Append(c); continue; }
            if (c == ',' && depth == 0) { args.Add(sb.ToString().Trim()); sb.Clear(); continue; }
            sb.Append(c);
        }
        string tail = sb.ToString().Trim();
        if (tail.Length > 0) args.Add(tail);
        return true;
    }

    /// <summary>Returns the decoded value when the argument is a pure string literal, otherwise null.</summary>
    private static string? StrLit(string arg)
    {
        var m = LiteralOnly.Match(arg);
        return m.Success ? UnescapeGml(m.Groups[1].Value) : null;
    }

    /// <summary>The msgsetsub format string: % becomes {0}/{1} placeholders, avoiding confusion with the display layer.</summary>
    private static string FormatPlaceholders(string fmt)
    {
        int n = 0;
        return Regex.Replace(fmt, "%", _ => "{" + (n++) + "}");
    }

    /// <summary>
    /// Parses the case texts of a legacy scr_text(global.msc): the text lives in data.win's scr_text script,
    /// each case of switch(arg0) is a run of global.msg[n] = ...; after splitting into cases the same ParseText is used,
    /// and the result is cached as a template, which call sites then assemble with their own conditions/tri-state.
    /// </summary>
    private Dictionary<int, List<VanillaDialogueLine>>? GetMscCases()
    {
        if (_mscCasesTried) return _mscCases;
        _mscCasesTried = true;
        var dict = new Dictionary<int, List<VanillaDialogueLine>>();
        try
        {
            UndertaleCode? code = null;
            if (_data.Code != null)
            {
                foreach (var c in _data.Code)
                {
                    var nm = c?.Name?.Content ?? "";
                    if (nm == "scr_text" || nm.EndsWith("_scr_text", StringComparison.Ordinal)) { code = c; break; }
                }
            }
            string? text = code != null ? Decompile(code) : null;
            if (string.IsNullOrEmpty(text)) { _mscCases = dict; return dict; }
            var lines = text!.Split('\n');
            int depth = 0;
            int curCase = -1;
            var bodies = new Dictionary<int, StringBuilder>();
            foreach (var raw in lines)
            {
                string t = StripStrings(raw).Trim();
                if (depth == 2)
                {
                    var cm = CaseLabelRx.Match(t);
                    if (cm.Success)
                    {
                        if (int.TryParse(cm.Groups[1].Value, out int cn)) { curCase = cn; bodies[cn] = new StringBuilder(); }
                        continue;
                    }
                    if (t == "break;") { curCase = -1; continue; }
                }
                if (curCase >= 0) bodies[curCase].AppendLine(raw);
                foreach (char ch in t)
                {
                    if (ch == '{') depth++;
                    else if (ch == '}') depth = Math.Max(0, depth - 1);
                }
            }
            foreach (var kv in bodies)
            {
                var temp = new VanillaEventInfo { Name = "scr_text", Friendly = "Legacy scr_text text" };
                _inMscParse = true;
                try { ParseText(temp, kv.Value.ToString(), -1, 0f, 0f); }
                catch { }
                finally { _inMscParse = false; }
                if (temp.Lines.Count > 0) dict[kv.Key] = temp.Lines;
            }
        }
        catch (Exception ex)
        {
            _decompileError ??= "scr_text parse failed: " + ex.Message;
        }
        _mscCases = dict;
        return dict;
    }

    private void ParseText(VanillaEventInfo ev, string text, int roomIndex, float px, float py)
    {
        var lines = text.Split('\n');
        // The code line number currently being parsed: local functions (AddLine / EmitResolved call sites) use it to record each dialogue's order,
        // so the UI can lay out a whole cutscene/battle dialogue flow in "assignment order in the code".
        int curLine = -1;
        var stack = new List<Frame>();
        Frame? lastClosed = null;
        int depth = 0;
        int cap = MaxLines;
        int msgNo = 0;          // Simulates global.msgno: msgsetloc sets the index, msgnextloc increments it
        var pendingMsc = new List<(int No, string Cond, TriTruth Truth)>(); // Legacy global.msc = N candidates (may come from different branches)

        string CondDisplay(List<Frame> st)
        {
            var parts = new List<string>();
            for (int i = 0; i < st.Count; i++)
            {
                var f = st[i];
                if (f.Kind == "with") parts.Add("within with(...)");
                else if (f.Kind == "loop" || f.Kind == "try") parts.Add(f.CondText);
                else if (f.CondText.Length > 0) parts.Add(f.CondText);
            }
            var s = string.Join(" && ", parts);
            return s.Length > 220 ? s[..217] + "..." : s;
        }

        // Decompiler style: condition lines and '{' are on separate lines. If a brace-less condition line is followed by another condition line
        // (nested single statement, e.g. if (a) if (b) { ... }), the pending frame is recorded as the inner block's BodyDepth,
        // so it pops together when the inner '}' closes, and the outer condition is not lost.
        void AdoptPending()
        {
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                var pf = stack[i];
                if (pf.Pending && !pf.HasBody) { pf.Pending = false; pf.BodyDepth = depth + 1; }
                else break;
            }
        }

        static string CombineConds(string a, string b)
        {
            if (a.Length == 0) return b;
            if (b.Length == 0 || b == a) return a;
            if (b.Contains(a, StringComparison.Ordinal)) return b;
            if (a.Contains(b, StringComparison.Ordinal)) return a;
            var s = a + " && " + b;
            return s.Length > 240 ? s[..237] + "..." : s;
        }

        void AddLine(int msgIdx, string rhs, string cond, TriTruth truth)
        {
            if (ev.Lines.Count >= cap) { ev.Truncated = true; return; }
            ev.MsgAssignCount++;
            var keys = new List<string>();
            foreach (Match km in LangKeyCall.Matches(rhs))
            {
                var k = UnescapeGml(km.Groups[1].Value);
                if (!keys.Contains(k)) keys.Add(k);
            }
            bool requiresArgs = rhs.Contains("scr_84_get_subst_string", StringComparison.Ordinal);
            if (keys.Count > 0)
            {
                foreach (var k in keys)
                {
                    string t = ResolveKey(k);
                    ev.Lines.Add(new VanillaDialogueLine
                    {
                        RuntimeText = t.Length == 0,
                        MsgIndex = msgIdx,
                        Key = k,
                        Text = t,
                        Condition = cond,
                        Truth = truth,
                        EventName = ev.Name,
                        EventFriendly = ev.Friendly,
                        RequiresArgs = requiresArgs,
                        CodeLine = curLine,
                    });
                }
                return;
            }
            var ss = StringSetLocCall.Match(rhs);
            if (ss.Success)
            {
                ev.MsgAssignCount--;
                EmitResolved(ev, msgIdx, UnescapeGml(ss.Groups[1].Value), UnescapeGml(ss.Groups[2].Value),
                    false, cond, truth, -1, cap, curLine);
                return;
            }
            var lm = LiteralOnly.Match(rhs);
            if (lm.Success)
            {
                string lit = Clean(UnescapeGml(lm.Groups[1].Value));
                ev.Lines.Add(new VanillaDialogueLine
                {
                    RuntimeText = lit.Length == 0,
                    MsgIndex = msgIdx,
                    Key = "",
                    Text = lit,
                    Condition = cond,
                    Truth = truth,
                    EventName = ev.Name,
                    EventFriendly = ev.Friendly,
                });
                return;
            }
            ev.DynamicCount++;
        }

        // ch2's localisation helper functions: msgsetloc/msgnextloc/msgsetsubloc/msgnextsubloc plus legacy scr_text expansion.
        bool HandleMsgCall(string fn, List<string> a, string cond, TriTruth truth)
        {
            string baseName = fn.StartsWith("c_", StringComparison.Ordinal) ? fn[2..] : fn;
            switch (baseName)
            {
                case "msgsetloc":
                case "msgset":
                {
                    if (a.Count < 2 || !int.TryParse(a[0], out int idx)) return false;
                    msgNo = idx;
                    pendingMsc.Clear();
                    string? key = a.Count >= 3 ? StrLit(a[^1]) : null;
                    string? lit = StrLit(a[1]);
                    EmitResolved(ev, idx, lit, key, false, cond, truth, -1, cap, curLine);
                    return true;
                }
                case "msgnextloc":
                case "msgnext":
                {
                    if (a.Count < 1) return false;
                    string? lit = StrLit(a[0]);
                    string? key = a.Count >= 2 ? StrLit(a[^1]) : null;
                    msgNo++;
                    EmitResolved(ev, msgNo, lit, key, false, cond, truth, -1, cap, curLine);
                    return true;
                }
                case "msgsetsubloc":
                {
                    if (a.Count < 3 || !int.TryParse(a[0], out int idx)) return false;
                    msgNo = idx;
                    pendingMsc.Clear();
                    string? fmt = StrLit(a[1]);
                    string? key = StrLit(a[^1]);
                    EmitResolved(ev, idx, fmt != null ? FormatPlaceholders(fmt) : null, key, true, cond, truth, -1, cap, curLine);
                    return true;
                }
                case "msgnextsubloc":
                {
                    if (a.Count < 1) return false;
                    string? fmt = StrLit(a[0]);
                    string? key = a.Count >= 2 ? StrLit(a[^1]) : null;
                    msgNo++;
                    EmitResolved(ev, msgNo, fmt != null ? FormatPlaceholders(fmt) : null, key, true, cond, truth, -1, cap, curLine);
                    return true;
                }
                case "scr_text":
                {
                    if (a.Count >= 1 && int.TryParse(a[0], out int litNo) && litNo > 0)
                    {
                        ExpandMsc(ev, litNo, cond, truth, cap);
                    }
                    else if (pendingMsc.Count > 0)
                    {
                        // global.msc is often assigned inside branches while scr_text is called once outside them:
                        // each candidate is expanded with "assignment-site condition + call-site condition", so no condition is lost.
                        foreach (var c in pendingMsc)
                        {
                            ExpandMsc(ev, c.No, CombineConds(c.Cond, cond), And(c.Truth, truth), cap);
                        }
                    }
                    pendingMsc.Clear();
                    return true;
                }
                default:
                    return false;
            }
        }

        void ExpandMsc(VanillaEventInfo target, int mscNo, string cond, TriTruth truth, int lineCap)
        {
            if (_inMscParse) return; // scr_text's own case bodies are not expanded recursively any further
            var cases = GetMscCases();
            if (cases == null || !cases.TryGetValue(mscNo, out var tmpl) || tmpl.Count == 0) return;
            foreach (var t in tmpl)
            {
                if (target.Lines.Count >= lineCap) { target.Truncated = true; break; }
                target.MsgAssignCount++;
                string c = string.IsNullOrEmpty(t.Condition) ? cond
                    : (string.IsNullOrEmpty(cond) ? t.Condition : cond + " && " + t.Condition);
                target.Lines.Add(new VanillaDialogueLine
                {
                    RuntimeText = t.RuntimeText || t.Text.Length == 0,
                    MsgIndex = t.MsgIndex,
                    Key = t.Key,
                    Text = t.Text,
                    Condition = c,
                    Truth = And(truth, t.Truth),
                    EventName = target.Name,
                    EventFriendly = target.Friendly,
                    RequiresArgs = t.RequiresArgs,
                    MscNo = mscNo,
                    CodeLine = t.CodeLine,
                });
            }
        }

        for (int idx = 0; idx < lines.Length; idx++)
        {
            curLine = idx;
            string raw = lines[idx].TrimEnd('\r');
            string t = StripStrings(raw).Trim();
            if (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal)) continue;
            // A '}' at line start (possibly several in a row) closes the corresponding condition frame
            while (t.Length > 0 && t[0] == '}')
            {
                depth = Math.Max(0, depth - 1);
                for (int i = stack.Count - 1; i >= 0; i--)
                {
                    var f = stack[i];
                    if (f.BodyDepth > depth)
                    {
                        lastClosed = f;
                        stack.RemoveAt(i);
                    }
                }
                int cut = raw.IndexOf('}');
                raw = cut >= 0 ? raw[(cut + 1)..].TrimStart() : "";
                t = StripStrings(raw).Trim();
            }
            if (t.Length == 0) continue;

            // A lone { → the previous condition frame's block starts
            if (t == "{")
            {
                depth++;
                for (int i = stack.Count - 1; i >= 0; i--)
                {
                    if (stack[i].BodyDepth < 0 && stack[i].Pending) { stack[i].Pending = false; stack[i].BodyDepth = depth; break; }
                }
                continue;
            }

            // Condition / structure line
            if (t.StartsWith("if (", StringComparison.Ordinal) || t.StartsWith("if(", StringComparison.Ordinal))
            {
                string cond = ExtractParen(t, t.IndexOf('('));
                AdoptPending();
                var parent = Effective(stack);
                var condTruth = Evaluate(cond, roomIndex, px, py, InWith(stack));
                var f = new Frame
                {
                    Kind = "if",
                    CondText = cond,
                    CondTruth = condTruth,
                    ParentTruth = parent,
                    Truth = And(parent, condTruth),
                    ChainNot = Not(condTruth),
                    CondDepth = depth,
                    Pending = !t.Contains('{'),
                };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; }
                continue;
            }
            if (t.StartsWith("else if (", StringComparison.Ordinal) || t.StartsWith("else if(", StringComparison.Ordinal))
            {
                string cond = ExtractParen(t, t.IndexOf('('));
                AdoptPending();
                var prev = LastIfFrame(stack, lastClosed, depth);
                var parent = prev?.ParentTruth ?? Effective(stack);
                var prevNot = prev?.ChainNot ?? TriTruth.Unknown;
                var condTruth = Evaluate(cond, roomIndex, px, py, InWith(stack));
                var f = new Frame
                {
                    Kind = "else-if",
                    CondText = cond,
                    CondTruth = condTruth,
                    ParentTruth = parent,
                    Truth = And(And(parent, prevNot), condTruth),
                    ChainNot = And(prevNot, Not(condTruth)),
                    CondDepth = depth,
                    Pending = !t.Contains('{'),
                };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; }
                lastClosed = null;
                continue;
            }
            if (t == "else" || t.StartsWith("else {", StringComparison.Ordinal) || t.StartsWith("else{", StringComparison.Ordinal))
            {
                AdoptPending();
                var prev = LastIfFrame(stack, lastClosed, depth);
                var parent = prev?.ParentTruth ?? Effective(stack);
                var prevNot = prev?.ChainNot ?? TriTruth.Unknown;
                var f = new Frame
                {
                    Kind = "else",
                    CondText = "else",
                    ParentTruth = parent,
                    Truth = And(parent, prevNot),
                    ChainNot = TriTruth.False,
                    CondDepth = depth,
                    Pending = !t.Contains('{'),
                };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; }
                lastClosed = null;
                continue;
            }
            if (t.StartsWith("with (", StringComparison.Ordinal) || t.StartsWith("with(", StringComparison.Ordinal))
            {
                string inner = ExtractParen(t, t.IndexOf('('));
                AdoptPending();
                var f = new Frame
                {
                    Kind = "with",
                    CondText = "with(" + inner + ")",
                    Truth = TriTruth.Unknown,
                    ParentTruth = Effective(stack),
                    CondDepth = depth,
                    Pending = !t.Contains('{'),
                };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; }
                continue;
            }
            if (t.StartsWith("for (", StringComparison.Ordinal) || t.StartsWith("while (", StringComparison.Ordinal)
                || t.StartsWith("repeat (", StringComparison.Ordinal) || t.StartsWith("switch (", StringComparison.Ordinal)
                || t == "try" || t.StartsWith("try {", StringComparison.Ordinal))
            {
                string label = t.StartsWith("try", StringComparison.Ordinal) ? "try" : t[..Math.Max(0, t.IndexOf('('))].Trim() + "(...)";
                AdoptPending();
                var f = new Frame
                {
                    Kind = t.StartsWith("try", StringComparison.Ordinal) ? "try" : "loop",
                    CondText = label,
                    Truth = TriTruth.Unknown,
                    ParentTruth = Effective(stack),
                    CondDepth = depth,
                    Pending = !t.Contains('{'),
                };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; }
                continue;
            }

            // Ordinary statement line: first try ch2's localisation functions (msgsetloc/msgnextloc/msgsetsub.../scr_text),
            // then extract global.msg[n] = ..., and finally record global.msc = N (expanded later when scr_text is called).
            string condText = CondDisplay(stack);
            var truth = Effective(stack);
            if (TryCall(raw.Trim(), out var fn, out var cargs) && HandleMsgCall(fn, cargs, condText, truth))
            {
                // Already handled by the localisation-function path
            }
            else
            {
                var mm = MsgAssign.Match(raw);
                if (mm.Success && int.TryParse(mm.Groups[1].Value, out int msgIdx))
                {
                    AddLine(msgIdx, mm.Groups[2].Value, condText, truth);
                }
                else
                {
                    var msc = MscAssign.Match(raw);
                    if (msc.Success && int.TryParse(msc.Groups[1].Value, out int mscNo))
                    {
                        if (mscNo > 0)
                        {
                            if (!pendingMsc.Any(p => p.No == mscNo && p.Cond == condText))
                                pendingMsc.Add((mscNo, condText, truth));
                        }
                        else pendingMsc.Clear(); // global.msc = 0 reset
                    }
                }
            }

            // Single-statement if body (rare in decompiler output): close the pending condition frame after this line runs
            while (stack.Count > 0)
            {
                var top = stack[^1];
                if (!top.Pending || top.HasBody) break;
                lastClosed = top;
                stack.RemoveAt(stack.Count - 1);
            }
        }

        foreach (Match km in LangKeyCall.Matches(text))
        {
            var k = UnescapeGml(km.Groups[1].Value);
            if (!ev.Lines.Any(l => l.Key == k) && !ev.OtherKeys.Contains(k)) ev.OtherKeys.Add(k);
        }
        if (ev.OtherKeys.Count > 40) ev.OtherKeys = ev.OtherKeys.Take(40).ToList();
    }

    private static Frame? LastIfFrame(List<Frame> stack, Frame? lastClosed, int depth)
    {
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            var f = stack[i];
            if (f.CondDepth == depth && (f.Kind == "if" || f.Kind == "else-if")) return f;
        }
        if (lastClosed != null && lastClosed.CondDepth == depth
            && (lastClosed.Kind == "if" || lastClosed.Kind == "else-if")) return lastClosed;
        return null;
    }

    private static bool InWith(List<Frame> stack) => stack.Any(f => f.Kind == "with" || f.Kind == "loop");

    private static TriTruth Effective(List<Frame> stack)
    {
        var r = TriTruth.True;
        foreach (var f in stack) r = And(r, f.Truth);
        return r;
    }

    private static TriTruth And(TriTruth a, TriTruth b)
    {
        if (a == TriTruth.False || b == TriTruth.False) return TriTruth.False;
        if (a == TriTruth.Unknown || b == TriTruth.Unknown) return TriTruth.Unknown;
        return TriTruth.True;
    }

    private static TriTruth Or(TriTruth a, TriTruth b)
    {
        if (a == TriTruth.True || b == TriTruth.True) return TriTruth.True;
        if (a == TriTruth.Unknown || b == TriTruth.Unknown) return TriTruth.Unknown;
        return TriTruth.False;
    }

    private static TriTruth Not(TriTruth a) => a == TriTruth.Unknown ? TriTruth.Unknown : (a == TriTruth.True ? TriTruth.False : TriTruth.True);

    // ───────────────────────── Expression evaluation (GML subset) ─────────────────────────

    private readonly record struct Val(int Kind, double Num, string Str, bool Bool, TriTruth Truth)
    {
        public static readonly Val Unknown = new(0, 0, "", false, TriTruth.Unknown);
        public static Val N(double n) => new(1, n, "", false, TriTruth.Unknown);
        public static Val S(string s) => new(2, 0, s, false, TriTruth.Unknown);
        public static Val B(bool b) => new(3, 0, "", b, b ? TriTruth.True : TriTruth.False);
        public static Val T(TriTruth t) => new(4, 0, "", false, t);
        public TriTruth AsTruth()
        {
            if (Kind == 4) return Truth;
            if (Kind == 3) return Bool ? TriTruth.True : TriTruth.False;
            if (Kind == 1) return Math.Abs(Num) > 0.0000001 ? TriTruth.True : TriTruth.False;
            if (Kind == 2) return Str.Length > 0 ? TriTruth.True : TriTruth.False;
            return TriTruth.Unknown;
        }
    }

    private TriTruth Evaluate(string expr, int roomIndex, float px, float py, bool inWith)
    {
        try
        {
            // Some ch2 conditions use a room name as an identifier (room_forest_starwalker); when the index is resolvable it is replaced with the number.
            if (expr.Contains("room_", StringComparison.Ordinal))
            {
                expr = RoomIdentRx.Replace(expr, m =>
                    _roomIndex.TryGetValue(m.Value, out int ri) ? ri.ToString(CultureInfo.InvariantCulture) : m.Value);
            }
            var p = new ExprParser(expr, roomIndex, px, py, inWith);
            var v = p.ParseTernary();
            if (!p.Ok) return TriTruth.Unknown;
            return v.AsTruth();
        }
        catch
        {
            return TriTruth.Unknown;
        }
    }

    private sealed class ExprParser
    {
        private readonly string _s;
        private readonly int _room;
        private readonly float _x, _y;
        private readonly bool _hasX, _hasY;   // NaN coordinates = unknown (when object-level viewing/self-tests have no instance coordinates, x/y should evaluate to Unknown rather than a concrete number)
        private readonly bool _inWith;
        private int _p;
        public bool Ok = true;

        public ExprParser(string s, int room, float x, float y, bool inWith)
        {
            _s = s; _room = room; _x = x; _y = y; _inWith = inWith;
            _hasX = !float.IsNaN(x); _hasY = !float.IsNaN(y);
        }

        private void Ws() { while (_p < _s.Length && char.IsWhiteSpace(_s[_p])) _p++; }
        private bool Take(string op)
        {
            Ws();
            if (string.CompareOrdinal(_s, _p, op, 0, op.Length) != 0) return false;
            _p += op.Length;
            return true;
        }
        private bool Peek(string op)
        {
            Ws();
            return string.CompareOrdinal(_s, _p, op, 0, op.Length) == 0;
        }

        public Val ParseTernary()
        {
            var c = ParseOr();
            Ws();
            if (_p < _s.Length && _s[_p] == '?')
            {
                _p++;
                var a = ParseTernary();
                if (!Take(":")) { Ok = false; return Val.Unknown; }
                var b = ParseTernary();
                var ct = c.AsTruth();
                if (ct == TriTruth.True) return a;
                if (ct == TriTruth.False) return b;
                return Val.Unknown;
            }
            return c;
        }

        private Val ParseOr()
        {
            var v = ParseAnd();
            while (true)
            {
                if (Take("||"))
                {
                    var r = ParseAnd();
                    v = Val.T(Or(v.AsTruth(), r.AsTruth()));
                }
                else break;
            }
            return v;
        }

        private Val ParseAnd()
        {
            var v = ParseCmp();
            while (true)
            {
                if (Take("&&"))
                {
                    var r = ParseCmp();
                    v = Val.T(And(v.AsTruth(), r.AsTruth()));
                }
                else break;
            }
            return v;
        }

        private Val ParseCmp()
        {
            var a = ParseAdd();
            while (true)
            {
                if (Take("==") || Take("="))
                {
                    var b = ParseAdd();
                    a = CompareEq(a, b, false);
                }
                else if (Take("!=") || Take("<>"))
                {
                    var b = ParseAdd();
                    a = CompareEq(a, b, true);
                }
                else if (Take("<=")) a = CompareNum(a, ParseAdd(), (x, y) => x <= y);
                else if (Take(">=")) a = CompareNum(a, ParseAdd(), (x, y) => x >= y);
                else if (Take("<")) a = CompareNum(a, ParseAdd(), (x, y) => x < y);
                else if (Take(">")) a = CompareNum(a, ParseAdd(), (x, y) => x > y);
                else break;
            }
            return a;
        }

        private static Val CompareEq(Val a, Val b, bool negate)
        {
            if (a.Kind == 0 || b.Kind == 0) return Val.Unknown;
            if (a.Kind == 4 || b.Kind == 4)
            {
                var ta = a.AsTruth();
                var tb = b.AsTruth();
                if (ta == TriTruth.Unknown || tb == TriTruth.Unknown) return Val.Unknown;
                bool eqb = ta == tb;
                return Val.B(negate ? !eqb : eqb);
            }
            bool eq;
            if (a.Kind == 2 || b.Kind == 2)
            {
                if (a.Kind != b.Kind) return Val.B(negate);
                eq = string.Equals(a.Str, b.Str, StringComparison.Ordinal);
            }
            else if (a.Kind == 3 || b.Kind == 3)
            {
                var ta = a.AsTruth();
                var tb = b.AsTruth();
                if (ta == TriTruth.Unknown || tb == TriTruth.Unknown) return Val.Unknown;
                eq = ta == tb;
            }
            else
            {
                eq = Math.Abs(a.Num - b.Num) < 0.0000001;
            }
            return Val.B(negate ? !eq : eq);
        }

        private static Val CompareNum(Val a, Val b, Func<double, double, bool> f)
        {
            if (a.Kind != 1 || b.Kind != 1) return Val.Unknown;
            return Val.B(f(a.Num, b.Num));
        }

        private Val ParseAdd()
        {
            var a = ParseMul();
            while (true)
            {
                if (Take("+"))
                {
                    var b = ParseMul();
                    if (a.Kind == 2 || b.Kind == 2)
                    {
                        if (a.Kind == 0 || b.Kind == 0) a = Val.Unknown;
                        else
                        {
                            string asr = a.Kind == 2 ? a.Str : a.Kind == 1 ? a.Num.ToString(CultureInfo.InvariantCulture) : "";
                            string bsr = b.Kind == 2 ? b.Str : b.Kind == 1 ? b.Num.ToString(CultureInfo.InvariantCulture) : "";
                            a = Val.S(asr + bsr);
                        }
                    }
                    else if (a.Kind == 1 && b.Kind == 1) a = Val.N(a.Num + b.Num);
                    else a = Val.Unknown;
                }
                else if (Take("-"))
                {
                    var b = ParseMul();
                    a = a.Kind == 1 && b.Kind == 1 ? Val.N(a.Num - b.Num) : Val.Unknown;
                }
                else break;
            }
            return a;
        }

        private Val ParseMul()
        {
            var a = ParseUnary();
            while (true)
            {
                if (Take("*"))
                {
                    var b = ParseUnary();
                    a = a.Kind == 1 && b.Kind == 1 ? Val.N(a.Num * b.Num) : Val.Unknown;
                }
                else if (Take("/"))
                {
                    var b = ParseUnary();
                    a = a.Kind == 1 && b.Kind == 1 && Math.Abs(b.Num) > 1e-9 ? Val.N(a.Num / b.Num) : Val.Unknown;
                }
                else if (Take("%") || Take(" mod "))
                {
                    var b = ParseUnary();
                    a = a.Kind == 1 && b.Kind == 1 && Math.Abs(b.Num) > 1e-9 ? Val.N(a.Num % b.Num) : Val.Unknown;
                }
                else break;
            }
            return a;
        }

        private Val ParseUnary()
        {
            if (Take("!")) return Val.T(Not(ParseUnary().AsTruth()));
            if (Take("-")) { var v = ParseUnary(); return v.Kind == 1 ? Val.N(-v.Num) : Val.Unknown; }
            if (Take("+")) return ParseUnary();
            return ParsePrimary();
        }

        private Val ParsePrimary()
        {
            Ws();
            if (_p >= _s.Length) { Ok = false; return Val.Unknown; }
            char c = _s[_p];
            if (c == '(')
            {
                _p++;
                var v = ParseTernary();
                if (!Take(")")) Ok = false;
                return v;
            }
            if (c == '"')
            {
                _p++;
                var sb = new StringBuilder();
                while (_p < _s.Length && _s[_p] != '"')
                {
                    if (_s[_p] == '\\' && _p + 1 < _s.Length)
                    {
                        _p++;
                        sb.Append(_s[_p] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', var ch => ch });
                        _p++;
                    }
                    else sb.Append(_s[_p++]);
                }
                if (_p < _s.Length) _p++;
                return Val.S(sb.ToString());
            }
            if (char.IsDigit(c) || (c == '.' && _p + 1 < _s.Length && char.IsDigit(_s[_p + 1])))
            {
                int start = _p;
                while (_p < _s.Length && (char.IsDigit(_s[_p]) || _s[_p] == '.')) _p++;
                var txt = _s[start.._p];
                return double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? Val.N(n) : Val.Unknown;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = _p;
                while (_p < _s.Length && (char.IsLetterOrDigit(_s[_p]) || _s[_p] == '_' || _s[_p] == '.')) _p++;
                string ident = _s[start.._p];
                Ws();
                if (_p < _s.Length && _s[_p] == '(')
                {
                    // Function call: skip the arguments, unknown
                    int bal = 0;
                    do
                    {
                        if (_s[_p] == '(') bal++;
                        else if (_s[_p] == ')') bal--;
                        _p++;
                    } while (_p < _s.Length && bal > 0);
                    return Val.Unknown;
                }
                if (_p < _s.Length && _s[_p] == '[')
                {
                    int bal = 0;
                    do
                    {
                        if (_s[_p] == '[') bal++;
                        else if (_s[_p] == ']') bal--;
                        _p++;
                    } while (_p < _s.Length && bal > 0);
                    return Val.Unknown;
                }
                switch (ident)
                {
                    case "true": return Val.B(true);
                    case "false": return Val.B(false);
                    case "room": return _room >= 0 ? Val.N(_room) : Val.Unknown;
                    case "x":
                    case "self.x": return (_inWith || !_hasX) ? Val.Unknown : Val.N(_x);
                    case "y":
                    case "self.y": return (_inWith || !_hasY) ? Val.Unknown : Val.N(_y);
                }
                return Val.Unknown;
            }
            Ok = false;
            return Val.Unknown;
        }
    }

    // ───────────────────────── lang file ─────────────────────────

    private void EnsureLang()
    {
        if (_langTried) return;
        _langTried = true;
        try
        {
            foreach (var candidate in LangCandidates())
            {
                if (!File.Exists(candidate)) continue;
                var doc = JsonDocument.Parse(File.ReadAllBytes(candidate), new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String) map[prop.Name] = prop.Value.GetString() ?? "";
                }
                if (map.Count == 0) continue;
                _lang = map;
                _langPath = candidate;
                return;
            }
        }
        catch (Exception ex)
        {
            _decompileError ??= "lang parse failed: " + ex.Message;
        }
    }

    /// <summary>
    /// lang file search order (copies work too):
    /// ① lang/lang_{zh,en,ja}.json next to data.win and in up to 4 ancestor directories;
    /// ② infer the chapter from the path/file name (chapterN / chN), falling back to the game root's chapterN_windows/lang;
    /// ③ when a backup/chapterN_windows baseline is open, fall back to the same chapter's live directory.
    /// </summary>
    private IEnumerable<string> LangCandidates() => LangCandidatesFor(_dataWinPath);

    /// <summary>
    /// Static version of the lang file search order (so self-tests/CLI can predict it before opening data.win; contents are not parsed):
    /// ① lang/lang_{zh,en,ja}.json next to data.win and in up to 4 ancestor directories;
    /// ② infer the chapter from the path/file name (chapterN / chN), falling back to the game root's chapterN_windows/lang;
    /// ③ when a backup/chapterN_windows baseline is open, fall back to the same chapter's live directory.
    /// </summary>
    public static List<string> LangCandidatesFor(string dataWinPath)
    {
        var list = new List<string>();
        foreach (var p in LangCandidatesCore(dataWinPath)) list.Add(p);
        return list;
    }

    /// <summary>Text reporting only "would a lang be found" (same rule as LangStatus; contents are not parsed), used by the with/without-lang fixture self-tests.</summary>
    public static string LangStatusFor(string dataWinPath)
    {
        foreach (var p in LangCandidatesFor(dataWinPath))
            if (File.Exists(p)) return "Text source: " + p;
        return "lang/lang_en.json not found (showing lang keys only)";
    }

    private static IEnumerable<string> LangCandidatesCore(string dataWinPath)
    {
        var full = Path.GetFullPath(dataWinPath);
        var dir = Path.GetDirectoryName(full) ?? "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
        {
            foreach (var name in new[] { "lang_zh.json", "lang_en.json", "lang_ja.json" })
            {
                var p = Path.Combine(d.FullName, "lang", name);
                if (seen.Add(p)) yield return p;
            }
            if (d.FullName.Length == 0 || d.Parent == null) break;
        }
        int chap = GuessChapter(full);
        string? root = null;
        try { root = FileRole.FindGameRoot(); } catch { }
        if (root != null && chap > 0)
        {
            var chapterDir = "chapter" + chap + "_windows";
            foreach (var name in new[] { "lang_zh.json", "lang_en.json", "lang_ja.json" })
            {
                var p = Path.Combine(root, chapterDir, "lang", name);
                if (seen.Add(p)) yield return p;
            }
            foreach (var name in new[] { "lang_zh.json", "lang_en.json", "lang_ja.json" })
            {
                var p = Path.Combine(root, "backup", chapterDir, "lang", name);
                if (seen.Add(p)) yield return p;
            }
        }
    }

    /// <summary>Infers the chapter number from the data.win path/file name (chapter2_windows, ch3-edit, backup/chapter5...); 0=unknown.</summary>
    public static int GuessChapter(string path)
    {
        var m = Regex.Match(path, @"chapter[ _-]?(\d)", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n >= 1 && n <= 9) return n;
        var name = Path.GetFileNameWithoutExtension(path);
        m = Regex.Match(name, @"(?:^|[^a-z])ch[ _-]?(\d)", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out n) && n >= 1 && n <= 9) return n;
        return 0;
    }

    public string ResolveKey(string key)
    {
        EnsureLang();
        if (_lang != null && _lang.TryGetValue(key, out var s)) return Clean(s);
        return "";
    }

    // ───────────────────────── Text utilities ─────────────────────────

    public static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s;
        t = Regex.Replace(t, @"\\[Mm]\d+", "");          // \M1 / \m2 style
        t = Regex.Replace(t, @"\\E\d+", "");             // \E4 expression/sound control
        t = Regex.Replace(t, @"\\e\d+", "");
        t = Regex.Replace(t, @"\\c[A-Za-z]", "");         // \cY colour
        t = Regex.Replace(t, @"~\d+", "");                 // ~1 colour/pause
        t = Regex.Replace(t, @"\\[A-Za-z]\d*", "");         // Other GML text control codes (\C2 / \F0 / \T1 ...)
        t = Regex.Replace(t, @"\^\d+", "");
        t = t.Replace("%%", "%");
        t = t.Replace("\r\n", "\n").Replace('\r', '\n');
        t = t.Replace("\n", " / ");
        t = Regex.Replace(t, "[ \t]+", " ");
        return t.Trim();
    }

    private static string UnescapeGml(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                i++;
                char esc = s[i];
                if (esc == 'n') sb.Append('\n');
                else if (esc == 'r') sb.Append('\r');
                else if (esc == 't') sb.Append('\t');
                else if (esc == '\\' || esc == '"') sb.Append(esc);
                // Unknown escape (typically the text control codes \C2 / \M1 / \E4): keep the backslash and let Clean() strip it uniformly,
                // otherwise the backslash is swallowed and only "C2" is left as body text (a leftover issue from the independent audit).
                else { sb.Append('\\'); sb.Append(esc); }
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static string FriendlyEventName(string type, int subtype)
    {
        string friendly = type switch
        {
            "Create" => "On create",
            "Destroy" => "On destroy",
            "Alarm" => "On alarm",
            "Step" => "On step",
            "Draw" => "On draw",
            "Other" => "User event",
            "KeyPress" => "On key press",
            "Collision" => "On collision",
            "PreCreate" => "Before create",
            _ => type,
        };
        string extra = type == "Other" ? (subtype == 10 ? " · interaction" : " · non-interaction event") : "";
        return type + "_" + subtype + " (" + friendly + extra + ")";
    }

    private static string ExtractParen(string s, int openIdx)
    {
        if (openIdx < 0) return "";
        int depth = 0;
        var sb = new StringBuilder();
        for (int i = openIdx; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') { depth++; if (depth == 1) continue; }
            else if (c == ')') { depth--; if (depth == 0) break; }
            if (depth >= 1) sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Replaces string literals with empty text to make bracket/brace counting and keyword detection easier.</summary>
    private static string StripStrings(string s)
    {
        if (!s.Contains('"')) return s;
        var sb = new StringBuilder(s.Length);
        bool inStr = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (inStr)
            {
                if (c == '\\' && i + 1 < s.Length) i++;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') { inStr = true; continue; }
            sb.Append(c);
        }
        return sb.ToString();
    }
}

internal static class ValExtensions
{
    public static T Let<T>(this T self, Func<T, T> f) => f(self);
}