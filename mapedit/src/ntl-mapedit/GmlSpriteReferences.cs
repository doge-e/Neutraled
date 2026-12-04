using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Which kind of code asset a hit came from. Only these three families are scanned (task 58).</summary>
internal enum GmlAssetKind
{
    Script,
    ObjectEvent,
    RoomCreation,
}

/// <summary>
/// How a sprite name was recognised. The first four are "sprite slots": a GML position where a bare
/// identifier is the sprite value. <see cref="NameOnly"/> means the identifier merely has the same name;
/// it is reported separately and must never be presented as a proven reference.
/// </summary>
internal enum GmlReferenceRule
{
    SpriteIndexAssignment,
    MaskIndexAssignment,
    DrawSpriteFirstArgument,
    SpriteFunctionFirstArgument,
    NameOnly,
}

internal enum GmlReferenceConfidence
{
    High,
    Low,
}

/// <summary>One sprite name occurrence found in a code asset (1-based line number inside that asset's decompiled text).</summary>
internal sealed record GmlSpriteReference(
    GmlAssetKind Kind,
    string Source,
    string SpriteName,
    int Line,
    GmlReferenceRule Rule,
    GmlReferenceConfidence Confidence,
    string Context);

/// <summary>Aggregate result of one GML scan pass. Cached per <see cref="UndertaleData"/> through <see cref="GmlSpriteReferenceIndex"/>.</summary>
internal sealed class GmlSpriteScanReport
{
    public List<GmlSpriteReference> References { get; } = new();

    /// <summary>Same-name identifiers whose context is not a sprite slot; capped so the UI has something to show.</summary>
    public List<GmlSpriteReference> NameOnlySamples { get; } = new();

    public Dictionary<string, int> NameOnlyCounts { get; } = new(StringComparer.Ordinal);

    public int AssetsScanned;
    public int AssetsSkipped;
    public int AssetsFailed;
    public int SpritesKnown;

    /// <summary>References that were spelled as a resource table index instead of a name (vanilla code).</summary>
    public int NumericReferences;
    public long ElapsedMs;
    public bool Capped;
}

/// <summary>
/// Static, text-level GML scanning for sprite resource names (task 58). Deliberately conservative:
///
/// * Comments (<c>//</c> and <c>/* */</c>) and string literals (including <c>@"..."</c>) are blanked out first,
///   keeping length and newlines so indices still map to the original line.
/// * A name only counts when the whole identifier matches a real sprite resource name (ordinal, GML is
///   case-sensitive); <c>xspr_x</c> and <c>spr_x_extra</c> are not hits.
/// * Only four syntactic positions are treated as references ("sprite slots"): <c>sprite_index =</c>,
///   <c>mask_index =</c>, the first argument of <c>draw_sprite*</c> and the first argument of
///   <c>sprite_*</c> query functions. Anything else is a name match with unclear context and is kept as
///   a low-confidence sample, never as a reference.
///
/// * The same four slots are also recognised when spelled as a resource table index (<c>sprite_index = 667;</c>),
///   which is how the game's own decompiled code writes them; see <see cref="ScanNumeric"/>. Out-of-range
///   indexes and empty sprite names are dropped rather than guessed.
///
/// A positive result is still a static observation, not a complete runtime reference analysis: code can
/// load sprites by name through <c>asset_get_index</c> strings, or from arrays / variables, and those are
/// outside this scan.
/// </summary>
internal static class GmlSpriteScanner
{
    public const int MaxNameOnlySamples = 40;

    private static readonly Regex SpriteIdentifier = new(
        @"\bspr_[A-Za-z0-9_]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpriteIndexPrefix = new(
        @"(?<![A-Za-z0-9_])sprite_index\s*(?<![=!<>+\-*/%&|^])=(?!=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MaskIndexPrefix = new(
        @"(?<![A-Za-z0-9_])mask_index\s*(?<![=!<>+\-*/%&|^])=(?!=)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DrawSpritePrefix = new(
        @"(?<![A-Za-z0-9_])draw_sprite(?:_ext|_part|_general|_stretched|_tiled|_pos)?\s*\(\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpriteFunctionPrefix = new(
        @"(?<![A-Za-z0-9_])sprite_(?:get_width|get_height|get_xoffset|get_yoffset|get_bbox_left|get_bbox_right|get_bbox_top|get_bbox_bottom|get_number|get_texture|get_uvs|get_info|exists)\s*\(\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Numeric form (task 58 fix). Vanilla decompilation prints the resource table index instead of the
    // name — `sprite_index = 667;` — so a name-only scan finds nothing at all in the game's own code.
    // The four rules below see the same four slot contexts and resolve the index through the sprite
    // table, which gives the very name the export shows (`sprite 667 = spr_berdly_haliberd`). A missing
    // index, an empty name or a negative number is ignored: no name is better than a wrong one.
    private static readonly Regex SpriteIndexNumber = new(
        @"(?<![A-Za-z0-9_])sprite_index\s*(?<![=!<>+\-*/%&|^])=(?!=)\s*(?<n>-?\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MaskIndexNumber = new(
        @"(?<![A-Za-z0-9_])mask_index\s*(?<![=!<>+\-*/%&|^])=(?!=)\s*(?<n>-?\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DrawSpriteNumber = new(
        @"(?<![A-Za-z0-9_])draw_sprite(?:_ext|_part|_general|_stretched|_tiled|_pos)?\s*\(\s*(?<n>-?\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpriteFunctionNumber = new(
        @"(?<![A-Za-z0-9_])sprite_(?:get_width|get_height|get_xoffset|get_yoffset|get_bbox_left|get_bbox_right|get_bbox_top|get_bbox_bottom|get_number|get_texture|get_uvs|get_info|exists)\s*\(\s*(?<n>-?\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Blanks comments and string literals to spaces, keeping newlines and the exact length so an index
    /// into the result still points at the same character (and line) of the source text.
    /// <c>@"..."</c> / <c>@'...'</c> are handled as verbatim strings (no backslash escapes, doubled quote).
    /// </summary>
    public static string StripCommentsAndStrings(string? gml)
    {
        if (string.IsNullOrEmpty(gml)) return "";
        var sb = new StringBuilder(gml!.Length);
        int i = 0;
        while (i < gml.Length)
        {
            char c = gml[i];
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
            bool verbatim = c == '@' && i + 1 < gml.Length && (gml[i + 1] == '"' || gml[i + 1] == '\'');
            if (verbatim)
            {
                char q = gml[i + 1];
                sb.Append(' '); sb.Append(' '); i += 2;
                while (i < gml.Length)
                {
                    if (gml[i] == q)
                    {
                        if (i + 1 < gml.Length && gml[i + 1] == q) { sb.Append(' '); sb.Append(' '); i += 2; continue; }
                        sb.Append(' '); i++;
                        break;
                    }
                    sb.Append(gml[i] == '\n' ? '\n' : ' ');
                    i++;
                }
                continue;
            }
            if (c == '"' || c == '\'')
            {
                char q = c;
                sb.Append(' '); i++;
                while (i < gml.Length)
                {
                    if (gml[i] == '\\' && i + 1 < gml.Length) { sb.Append(' '); sb.Append(' '); i += 2; continue; }
                    if (gml[i] == q) { sb.Append(' '); i++; break; }
                    sb.Append(gml[i] == '\n' ? '\n' : ' ');
                    i++;
                }
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Scans one decompiled asset and appends its hits to <paramref name="report"/>.</summary>
    /// <param name="spritesByIndex">Sprites ordered by resource-table index; when given, numeric spellings of
    /// the four slots are resolved as well, because vanilla decompiled code uses indexes instead of names.</param>
    public static void ScanText(
        string? gml,
        ISet<string> spriteNames,
        GmlAssetKind kind,
        string source,
        GmlSpriteScanReport report,
        IReadOnlyList<string>? spritesByIndex = null)
    {
        if (string.IsNullOrEmpty(gml) || spriteNames == null || spriteNames.Count == 0) return;
        string clean = StripCommentsAndStrings(gml);
        if (clean.Length == 0) return;
        int[] lineStarts = BuildLineStarts(clean);
        foreach (Match m in SpriteIdentifier.Matches(clean))
        {
            string name = m.Value;
            if (!spriteNames.Contains(name)) continue;
            GmlReferenceRule rule = Classify(PrefixBefore(clean, m.Index));
            var confidence = rule == GmlReferenceRule.NameOnly ? GmlReferenceConfidence.Low : GmlReferenceConfidence.High;
            var hit = new GmlSpriteReference(
                kind, source, name, LineOf(lineStarts, m.Index), rule, confidence,
                ContextOf(gml, clean, m.Index, m.Length));
            if (confidence == GmlReferenceConfidence.High)
            {
                report.References.Add(hit);
                continue;
            }
            report.NameOnlyCounts[name] = report.NameOnlyCounts.TryGetValue(name, out int seen) ? seen + 1 : 1;
            if (report.NameOnlySamples.Count < MaxNameOnlySamples) report.NameOnlySamples.Add(hit);
        }
        if (spritesByIndex != null && spritesByIndex.Count > 0)
            ScanNumeric(gml, clean, lineStarts, spritesByIndex, kind, source, report);
    }

    /// <summary>
    /// Second pass for the numeric spelling of the same four slots (task 58 fix): the game's own
    /// decompiled code says `sprite_index = 667;`, so without this pass a real data.win reports zero
    /// references. Out-of-range indexes, negative values and empty names are dropped rather than guessed.
    /// </summary>
    private static void ScanNumeric(
        string original,
        string clean,
        int[] lineStarts,
        IReadOnlyList<string> spritesByIndex,
        GmlAssetKind kind,
        string source,
        GmlSpriteScanReport report)
    {
        AddNumbers(SpriteIndexNumber, GmlReferenceRule.SpriteIndexAssignment);
        AddNumbers(MaskIndexNumber, GmlReferenceRule.MaskIndexAssignment);
        AddNumbers(DrawSpriteNumber, GmlReferenceRule.DrawSpriteFirstArgument);
        AddNumbers(SpriteFunctionNumber, GmlReferenceRule.SpriteFunctionFirstArgument);

        void AddNumbers(Regex rule, GmlReferenceRule ruleKind)
        {
            foreach (Match m in rule.Matches(clean))
            {
                if (!int.TryParse(m.Groups["n"].Value, out int index)) continue;
                if (index < 0 || index >= spritesByIndex.Count) continue;
                string name = spritesByIndex[index];
                if (name.Length == 0) continue;
                report.References.Add(new GmlSpriteReference(
                    kind, source, name, LineOf(lineStarts, m.Index), ruleKind, GmlReferenceConfidence.High,
                    ContextOf(original, clean, m.Index, m.Length)));
                report.NumericReferences++;
            }
        }
    }

    /// <summary>
    /// Enumerates the code assets this scan covers: scripts, object events the object itself defines,
    /// and room creation code. The same <see cref="UndertaleCode"/> (shared parent entries) is scanned once.
    /// Instance creation code, orphan <c>data.Code</c> entries and global init are NOT covered.
    /// </summary>
    public static List<(GmlAssetKind Kind, string Source, UndertaleCode Code)> CollectAssets(UndertaleData? data)
    {
        var assets = new List<(GmlAssetKind, string, UndertaleCode)>();
        if (data == null) return assets;
        var seen = new HashSet<UndertaleCode>();

        void Add(GmlAssetKind kind, string source, UndertaleCode? code)
        {
            if (code == null) return;
            UndertaleCode root;
            try { root = RootOf(code); } catch { return; }
            if (!seen.Add(root)) return;
            assets.Add((kind, source, root));
        }

        if (data.Scripts != null)
        {
            foreach (var script in data.Scripts)
            {
                if (script == null) continue;
                Add(GmlAssetKind.Script, "script " + GameData.Name(script.Name), script.Code);
            }
        }

        if (data.GameObjects != null)
        {
            foreach (var obj in data.GameObjects)
            {
                if (obj?.Events == null) continue;
                string objName = GameData.Name(obj.Name);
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
                            if (ev.Actions[a]?.CodeId != null) { code = ev.Actions[a].CodeId; break; }
                        }
                        if (code == null) continue;
                        string type = i >= 0 && i < VanillaCode.EventTypeNames.Length
                            ? VanillaCode.EventTypeNames[i]
                            : "Event" + i;
                        string eventName = type + "_" + (int)ev.EventSubtype;
                        Add(GmlAssetKind.ObjectEvent, "object " + objName + "." + eventName, code);
                    }
                }
            }
        }

        if (data.Rooms != null)
        {
            foreach (var room in data.Rooms)
            {
                if (room == null) continue;
                Add(GmlAssetKind.RoomCreation, "room " + GameData.Name(room.Name) + " creation code", room.CreationCodeId);
            }
        }

        return assets;
    }

    private static UndertaleCode RootOf(UndertaleCode code)
    {
        int guard = 0;
        while (code.ParentEntry != null && guard++ < 64) code = code.ParentEntry;
        return code;
    }

    private static GmlReferenceRule Classify(string prefix)
    {
        if (prefix.Length == 0) return GmlReferenceRule.NameOnly;
        if (SpriteIndexPrefix.IsMatch(prefix)) return GmlReferenceRule.SpriteIndexAssignment;
        if (MaskIndexPrefix.IsMatch(prefix)) return GmlReferenceRule.MaskIndexAssignment;
        if (DrawSpritePrefix.IsMatch(prefix)) return GmlReferenceRule.DrawSpriteFirstArgument;
        if (SpriteFunctionPrefix.IsMatch(prefix)) return GmlReferenceRule.SpriteFunctionFirstArgument;
        return GmlReferenceRule.NameOnly;
    }

    /// <summary>
    /// The text between the previous statement boundary (<c>;</c>, <c>{</c>, <c>}</c>) and the identifier,
    /// whitespace-collapsed so a call split across lines still matches. Capped at 300 characters.
    /// </summary>
    private static string PrefixBefore(string clean, int index)
    {
        int start = Math.Max(0, index - 300);
        for (int i = index - 1; i >= start; i--)
        {
            char c = clean[i];
            if (c == ';' || c == '{' || c == '}')
            {
                start = i + 1;
                break;
            }
        }
        var sb = new StringBuilder(index - start);
        bool lastSpace = false;
        for (int i = start; i < index; i++)
        {
            char c = clean[i];
            if (char.IsWhiteSpace(c))
            {
                if (!lastSpace) { sb.Append(' '); lastSpace = true; }
                continue;
            }
            sb.Append(c);
            lastSpace = false;
        }
        return sb.ToString().TrimEnd();
    }

    private static int[] BuildLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int LineOf(int[] lineStarts, int index)
    {
        int lo = 0, hi = lineStarts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (lineStarts[mid] <= index) lo = mid; else hi = mid - 1;
        }
        return lo + 1;
    }

    private static string ContextOf(string original, string clean, int index, int length)
    {
        int start = index;
        while (start > 0 && clean[start - 1] != '\n') start--;
        int end = index + length;
        while (end < clean.Length && clean[end] != '\n') end++;
        string line = original.Substring(start, end - start).Trim();
        return line.Length <= 200 ? line : line.Substring(0, 200) + "…";
    }
}

/// <summary>
/// Per-<see cref="UndertaleData"/> cache for the GML sprite scan (task 58, T58-D). Created lazily by
/// <see cref="GameData.GmlReferences"/> so it lives exactly as long as the loaded data, never across
/// sessions, and never holds a control or a WinForms object. <see cref="Scan"/> is meant to run on a
/// background thread; callers must not block the UI thread on it.
/// </summary>
internal sealed class GmlSpriteReferenceIndex
{
    private readonly UndertaleData _data;
    private readonly object _gate = new();
    private volatile GmlSpriteScanReport? _report;
    private Dictionary<string, List<GmlSpriteReference>>? _bySprite;
    private bool _scanning;

    public GmlSpriteReferenceIndex(UndertaleData data) => _data = data;

    public GmlSpriteScanReport? Report => _report;
    public bool Scanned => _report != null;

    /// <summary>
    /// Raised once the scan result is published (task 62). <see cref="GameData"/> listens so that any cached
    /// reference graph is dropped and the next reader sees the code edges without the caller remembering to
    /// invalidate by hand.
    /// </summary>
    public event Action? Completed;

    /// <summary>
    /// Scans once and caches the result. Returns the cached report on later calls. <paramref name="maxAssets"/>
    /// exists for tests; production passes the whole list. Returns null when another thread is already scanning.
    /// </summary>
    public GmlSpriteScanReport? Scan(int maxAssets = int.MaxValue, Action<int, int>? progress = null)
    {
        lock (_gate)
        {
            if (_report != null) return _report;
            if (_scanning) return null;
            _scanning = true;
        }

        var report = new GmlSpriteScanReport();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var spritesByIndex = new List<string>();
            if (_data.Sprites != null)
            {
                foreach (var spr in _data.Sprites)
                {
                    string name = GameData.Name(spr?.Name);
                    spritesByIndex.Add(name);
                    if (name.Length > 0) names.Add(name);
                }
            }
            report.SpritesKnown = names.Count;

            var assets = GmlSpriteScanner.CollectAssets(_data);
            int total = Math.Min(assets.Count, Math.Max(0, maxAssets));
            report.Capped = assets.Count > total;
            var vanilla = new VanillaCode(_data, "");
            for (int i = 0; i < total; i++)
            {
                var (kind, source, code) = assets[i];
                try
                {
                    string? text = vanilla.Decompile(code);
                    if (text == null) report.AssetsFailed++;
                    else if (text.Length == 0) report.AssetsSkipped++;
                    else
                    {
                        GmlSpriteScanner.ScanText(text, names, kind, source, report, spritesByIndex);
                        report.AssetsScanned++;
                    }
                }
                catch
                {
                    report.AssetsFailed++;
                }
                progress?.Invoke(i + 1, total);
            }
        }
        finally
        {
            watch.Stop();
            report.ElapsedMs = watch.ElapsedMilliseconds;
            var bySprite = new Dictionary<string, List<GmlSpriteReference>>(StringComparer.Ordinal);
            foreach (var hit in report.References)
            {
                if (!bySprite.TryGetValue(hit.SpriteName, out var list))
                {
                    list = new List<GmlSpriteReference>();
                    bySprite[hit.SpriteName] = list;
                }
                list.Add(hit);
            }
            _bySprite = bySprite;
            lock (_gate)
            {
                _report = report;
                _scanning = false;
            }
            Completed?.Invoke();
        }
        return report;
    }

    /// <summary>High-confidence references to this sprite, model-scan order. Empty until <see cref="Scan"/> has finished.</summary>
    public IReadOnlyList<GmlSpriteReference> ReferencesFor(string? spriteName)
    {
        if (string.IsNullOrEmpty(spriteName) || _bySprite == null) return Array.Empty<GmlSpriteReference>();
        return _bySprite.TryGetValue(spriteName!, out var list) ? list : Array.Empty<GmlSpriteReference>();
    }

    /// <summary>Count of same-name identifiers whose context is not a sprite slot (low confidence).</summary>
    public int NameOnlyCount(string? spriteName)
    {
        var report = _report;
        if (report == null || string.IsNullOrEmpty(spriteName)) return 0;
        return report.NameOnlyCounts.TryGetValue(spriteName!, out int n) ? n : 0;
    }
}
