using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>一条「某段代码引用了某个房间」的记录（room_goto(房间常量)、doorRoom = room_x 之类）。</summary>
public sealed class RoomReferenceSite
{
    public string CodeName = "";
    public string TargetRoomName = "";
    public UndertaleRoom? Target;

    /// <summary>引用形式：空 = 按名（room_xxx）；否则是数字索引的写法（doorRoom / targetRoom / room_goto …）。</summary>
    public string Form = "";

    /// <summary>true 表示这是「数字房间索引」引用（doorRoom = 219 之类），不是按名常量。</summary>
    public bool IsIndexed => Form.Length > 0;

    public override string ToString() => CodeName + " → " + TargetRoomName;
}

/// <summary>一处相对跳转（room_next / room_previous / room_goto_next / room_goto_previous）。
/// DELTARUNE 的门大多靠这种「相对当前房间的前进/后退」写法，删除或重排房间时它会整体错位，但具体跳到哪
/// 取决于运行期当前房间，静态算不准 —— 所以只做「存在性提醒」，不假装能推算跨度。</summary>
public sealed class RelativeJumpSite
{
    public string CodeName = "";
    public string Function = "";
    public int Count;

    public override string ToString() => CodeName + " · " + Function + " ×" + Count;
}

/// <summary>按名引用但 data.Rooms 里不存在的名字（原版数据里的死引用，游戏里会读成未定义变量）。</summary>
public sealed class DeadNamedReference
{
    public string Name = "";
    public int Count;
    /// <summary>来源样本（最多 3 条，够用户在确认框里定位）。</summary>
    public List<string> Sources = new();

    public override string ToString() => Name + " ×" + Count;
}

/// <summary>一处数字房间索引引用（doorRoom = 219 / room_goto(219) 之类）。</summary>
public sealed class DoorIndexHit
{
    public string Form = "";
    public int Index;
    public bool Valid;

    public override string ToString() => Form + " = " + Index + (Valid ? "" : "（越界）");
}

/// <summary>一次引用扫描的完整结果（按名引用 + 数字索引引用 + 死引用 + 相对跳转 + 规模统计）。</summary>
public sealed class RoomReferenceScan
{
    public List<RoomReferenceSite> Sites = new();
    public List<RelativeJumpSite> RelativeJumps = new();
    public int RelativeJumpTotal;
    public int CodesScanned;
    /// <summary>其中来自「房间 PreCreate / gml_RoomCC_*」独立代码条目的段数（覆盖面证据）。</summary>
    public int PreCreateCodesScanned;
    public int CodesFailed;
    public bool BudgetExhausted;

    /// <summary>数字房间索引引用（doorRoom = 219 / room_goto(219)）的有效处数。</summary>
    public int DoorIndexReferences;
    /// <summary>数字房间索引越界（不在 [0, Rooms.Count)）的处数。</summary>
    public int DoorIndexInvalid;
    /// <summary>数字索引引用的目标房间分布（按处数降序，最多 12 条）。</summary>
    public List<(string RoomName, int Count)> DoorIndexByRoom = new();
    /// <summary>按名引用但 data.Rooms 里不存在的名字（原版死引用，按名字合并）。</summary>
    public List<DeadNamedReference> DeadNamedReferences = new();
    /// <summary>死引用的总处数（同一名字出现多次算多出处）。</summary>
    public int DeadNamedTotal;

    /// <summary>按名（room_xxx 常量）引用的处数；数字索引引用不算在这里。</summary>
    public int NamedReferenceCount => Sites.Count(s => !s.IsIndexed);

    public string Summary =>
        "扫了 " + CodesScanned + " 段代码（其中房间 PreCreate " + PreCreateCodesScanned + " 段），按名引用 " + NamedReferenceCount + " 处" +
        (DoorIndexReferences > 0 ? "、数字索引门 " + DoorIndexReferences + " 处"
         + (DoorIndexInvalid > 0 ? "（越界 " + DoorIndexInvalid + " 处）" : "") : "") +
        (DeadNamedReferences.Count > 0 ? "、死引用 " + DeadNamedReferences.Count + " 个名字 / " + DeadNamedTotal + " 处" : "") +
        (CodesFailed > 0 ? "（" + CodesFailed + " 段反编译失败）" : "") +
        "，相对跳转 " + RelativeJumpTotal + " 处" +
        (BudgetExhausted ? "（已达扫描上限）" : "");

    /// <summary>数字索引门的中文摘要（最多 max 个目标房间，用于确认框）。</summary>
    public string DoorIndexSummary(int max = 3)
    {
        if (DoorIndexReferences == 0 && DoorIndexInvalid == 0) return "";
        var parts = new List<string>();
        foreach (var pair in DoorIndexByRoom)
        {
            if (parts.Count >= max) break;
            parts.Add(pair.RoomName + " ×" + pair.Count);
        }
        string roomPart = parts.Count > 0 ? "，集中在 " + string.Join("、", parts) : "";
        return "数字索引门 " + DoorIndexReferences + " 处"
             + (DoorIndexInvalid > 0 ? "（另有 " + DoorIndexInvalid + " 处索引越界）" : "")
             + roomPart;
    }

    /// <summary>死引用的中文摘要（按处数降序取前 max 个名字）。</summary>
    public string DeadNamedSummary(int max = 4)
    {
        if (DeadNamedReferences.Count == 0) return "";
        var names = new List<string>();
        foreach (var dead in DeadNamedReferences.OrderByDescending(d => d.Count).ThenBy(d => d.Name, StringComparer.Ordinal))
        {
            if (names.Count >= max) break;
            names.Add(dead.Name + " ×" + dead.Count);
        }
        return "死引用 " + DeadNamedReferences.Count + " 个名字 / " + DeadNamedTotal + " 处（原版数据如此）："
             + string.Join("、", names) + (DeadNamedReferences.Count > names.Count ? " 等" : "");
    }

    /// <summary>相对跳转来源的中文摘要（最多 max 条，用于确认框/状态栏）。</summary>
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
        string tail = RelativeJumps.Count > names.Count ? " 等" : "";
        return string.Join("、", names) + tail;
    }
}

/// <summary>
/// P1-6：找「谁引用了这个房间」。删除 / 重排房间时用来提醒哪些门、代码会受影响。
///
/// ★ 为什么反编译而不是扫字节码：UTMT 这版的 <c>UndertaleInstruction</c> 把资源引用摊平成
///   <c>ValueInt</c> 之类的裸数字（没有 <c>Reference&lt;T&gt;</c> 可以直接比对的类型），
///   GMS2.3+ 的资源 id 还带类型位，按整数猜引用会误报一片。反编译出来的 GML 里房间常量就是
///   <c>room_xxx</c> 名字，直接按名字对照 data.Rooms 最稳。反编译带缓存（同一个 UndertaleCode
///   只解一次），所以反复开删除确认框不会重复付代价。
///
/// ★ 扫描覆盖面（P1-6 补全）：房间创建代码 + 房间内实例 CreationCode/PreCreateCode +
///   <c>gml_RoomCC_*</c> 这类房间 PreCreate 条目 + 全部对象事件（含继承）+ 全部脚本 +
///   data.Code 里剩下的孤儿代码条目。只反编译 root 条目（子条目内容在 root 里）。
///
/// ★ 数字房间索引（P1-6 第二批）：ch4 的门 96% 写成 <c>doorRoom = 219</c>（数字下标）而不是
///   <c>room_xxx</c>，只扫名字会全漏。窄口径只认：①<see cref="DoorIndexVariableNames"/> 里列出的
///   房间语义变量赋值（doorRoom / targetRoom / nextRoom …）；②<see cref="FindDoorIndexReferencesInClean"/>
///   的 <c>room_goto(数字)</c>。数字落在 [0, Rooms.Count) 才算有效，越界记 <see cref="RoomReferenceScan.DoorIndexInvalid"/>；
///   注释与字符串里的数字先被 <see cref="StripCommentsAndStrings"/> 抹掉，不会误报。
///
/// ★ 死引用：按名 <c>room_xxx</c> 但 data.Rooms 里没有的名字（ch4 有 4 个，原版数据如此）单独记入
///   <see cref="RoomReferenceScan.DeadNamedReferences"/>，不混进正常引用，也不当错误。
///
/// ★ 相对跳转：<c>room_next / room_previous / room_goto_next / room_goto_previous</c> 才是
///   DELTARUNE 门的主流写法（ch1 的 obj_doorC..F）。它引用的是「流程顺序里的邻居」而不是具体房间，
///   所以单列成 <see cref="RelativeJumpSite"/>，只在删除 / 重排时给存在性提醒。
/// </summary>
public static class RoomReferences
{
    private static readonly Regex RoomToken = new(@"\broom_[A-Za-z0-9_]+", RegexOptions.Compiled);

    private static readonly Regex RelativeJumpToken = new(
        @"\broom_(?:goto_)?(?:next|previous)\s*\(", RegexOptions.Compiled);

    /// <summary>相对跳转来源列表最多留多少条（够了：UI 只显示前几条，剩下的靠总数提示）。</summary>
    public const int MaxRelativeJumpSources = 20;

    /// <summary>数字索引门：「房间语义变量 = 数字」的赋值（不区分大小写）。</summary>
    private static readonly Regex RoomIndexAssign = new(
        @"\b([A-Za-z_][A-Za-z0-9_]*)\s*(?::=|=)\s*(-?[0-9]{1,9})\b", RegexOptions.Compiled);

    /// <summary>数字索引门：<c>room_goto(219)</c>（room_goto_next / room_goto_previous 不算）。</summary>
    private static readonly Regex RoomGotoIndexCall = new(
        @"\broom_goto\s*\(\s*(-?[0-9]{1,9})\s*\)", RegexOptions.Compiled);

    /// <summary>认定为「房间索引语义」的变量名（窄口径：只认这些名字，宁可少报）。</summary>
    private static readonly HashSet<string> DoorIndexVariableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "doorRoom", "roomRoom", "roomTarget", "targetRoom", "nextRoom", "prevRoom", "gotoRoom",
    };

    /// <summary>GML 内置的 room_* 函数/变量名：它们长得像房间名但不是资源名，不能算按名引用或死引用。</summary>
    private static readonly HashSet<string> BuiltinRoomNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "room_next", "room_previous", "room_goto", "room_goto_next", "room_goto_previous",
        "room_restart", "room_add", "room_duplicate", "room_instance_add", "room_instance_clear",
        "room_set_view", "room_set_view_enabled", "room_set_background", "room_get_name",
        "room_first", "room_last", "room_width", "room_height", "room_speed", "room_persistent",
        "room_caption", "room_current", "room_creation_order",
    };

    /// <summary>
    /// 常见「名字带 room_ 前缀但其实不是房间资源」的局部变量（DELTARUNE 的对象里大量使用）。
    /// 死引用分档时排除它们，否则用户会把 room_id / room_index 看成「不存在的房间」。
    /// </summary>
    public static readonly HashSet<string> NonRoomVariableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "room_id", "room_index", "room_name", "room_exists", "room_offset", "room_center_x", "room_center_y",
        "room_x", "room_y", "room_w", "room_h", "room_dir", "room_count", "room_num", "room_start", "room_end",
        "room_data", "room_list", "room_prev", "room_target",
    };

    /// <summary>
    /// 标识符后面紧跟赋值运算符（=、:=、+=、-= …）时它是赋值目标而不是引用值，例如
    /// <c>room_offset = 4</c> 里的 room_offset 不算房间引用；==、!=、&gt;=、&lt;= 不算赋值。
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

    /// <summary>是不是 GML 内置的 room_* 函数 / 变量（room_goto、room_next、room_width…），不是房间资源名。</summary>
    public static bool IsBuiltinRoomName(string? name)
        => !string.IsNullOrEmpty(name) && BuiltinRoomNames.Contains(name!);

    /// <summary>
    /// 把注释（// 与 /* */）和字符串字面量里的内容抹成空格（保留换行），避免把注释/字符串里的
    /// <c>doorRoom = 5</c> 当成真引用。GML 的字符串用 " 或 ' 包；反斜杠转义按 2 个字符跳过。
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

    /// <summary>找一段 GML 里的数字房间索引引用（内部先抹掉注释/字符串）。</summary>
    public static List<DoorIndexHit> FindDoorIndexReferences(string? gml, int roomCount)
        => FindDoorIndexReferencesInClean(StripCommentsAndStrings(gml), roomCount);

    /// <summary>同上，但传入已经 <see cref="StripCommentsAndStrings"/> 过的文本（扫描路径只抹一次，省开销）。</summary>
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

    /// <summary>只要「按名引用」列表（兼容旧调用方；需要相对跳转信息请用 <see cref="ScanDetailed"/>）。</summary>
    public static List<RoomReferenceSite> Scan(UndertaleData? data, VanillaCode? vanilla = null, int maxCodes = 6000)
        => ScanDetailed(data, vanilla, maxCodes).Sites;

    /// <summary>
    /// 完整扫描（按名引用 + 相对跳转 + 统计）。<paramref name="maxCodes"/> 是反编译条目上限，
    /// 防超大文件（ch4 137MB）把 UI 卡死；超限时 <see cref="RoomReferenceScan.BudgetExhausted"/> 为 true。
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

            // 注释与字符串里的 doorRoom = 5 / "room_xxx" 都不算引用：先抹掉它们再匹配（窄口径，宁可少报）。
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
                if (IsBuiltinRoomName(name)) continue;                       // room_goto / room_next / room_width 之类函数与内置变量
                if (NonRoomVariableNames.Contains(name)) continue;           // room_id / room_index 之类局部变量，不是房间资源名
                if (IsAssignmentTarget(clean, m.Index + m.Length)) continue; // 赋值目标（room_offset = 4）不是引用值
                // 按名引用但 data.Rooms 里没有：原版数据里的死引用（游戏里读成未定义变量），单独分档给用户看。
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

            // 数字房间索引（ch4 的 366 处门：doorRoom = 219 / room_goto(219)），换算成目标房间计入引用图。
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

        // 1a. 先扫全部房间的创建代码（237 个房间也就 237 段，最便宜且 doorRoom 赋值大多在这里）。
        //     与实例创建代码分开：ch4 的房间实例众多，混在一个循环里会让预算在头几个房间就烧光，
        //     结果「目标房间的创建代码根本没轮到」。
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            if (result.BudgetExhausted) break;
            ScanCode("房间 " + GameData.Name(room.Name), room.CreationCodeId);
        }

        // 1b. data.Code 里独立的房间 PreCreate 代码条目（ch4 的 gml_RoomCC_*_PreCreate 是这类孤儿代码）。
        //     排在实例创建代码之前：ch4 有 4000 多条这种条目，若排在实例之后，预算会被实例代码吃光，
        //     结果 PreCreate 一条都扫不到。它们同样是「房间创建时执行的代码」，按名引用就写在这里。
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
                ScanCode("房间 PreCreate " + name, code, preCreate: true);
            }
        }

        // 1c. 房间内实例的 CreationCode / PreCreateCode（数量大，排在房间创建代码与 PreCreate 之后）。
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            if (result.BudgetExhausted) break;
            if (room.Layers == null) continue;
            string roomName = GameData.Name(room.Name);
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
            {
                if (result.BudgetExhausted) break;
                string owner = "房间 " + roomName + " / " + GameData.Name(inst.ObjectDefinition?.Name) + " #" + inst.InstanceID;
                ScanCode(owner, inst.CreationCode);
                ScanCode(owner, inst.PreCreateCode);
            }
        }

        // 3. 全部对象事件（含父对象继承；EnumerateEvents 已按 GameMaker 规则补齐）。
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
                    string owner = "对象 " + objName + "." + ev.Name + (ev.Inherited ? "（继承自 " + ev.OwnerObject + "）" : "");
                    ScanCode(owner, ev.Code);
                }
            }
        }

        // 4. 全部脚本。
        if (!result.BudgetExhausted && data.Scripts != null)
        {
            foreach (var script in data.Scripts)
            {
                if (script == null) continue;
                if (result.BudgetExhausted) break;
                ScanCode("脚本 " + GameData.Name(script.Name), script.Code);
            }
        }

        // 5. data.Code 里剩下的 root 条目（真正没人引用的孤儿代码）。
        if (!result.BudgetExhausted && data.Code != null)
        {
            foreach (var code in data.Code)
            {
                if (code == null || code.ParentEntry != null) continue;
                if (result.BudgetExhausted) break;
                ScanCode("孤立代码 " + GameData.Name(code.Name), code);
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

    /// <summary>引用了这个房间的代码位置（去重，最多 max 条）。</summary>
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

    /// <summary>按名字找引用位置（自测/工具用）。</summary>
    public static List<RoomReferenceSite> FindByName(IEnumerable<RoomReferenceSite>? sites, string? roomName)
    {
        var result = new List<RoomReferenceSite>();
        if (sites == null || string.IsNullOrEmpty(roomName)) return result;
        foreach (var site in sites)
            if (string.Equals(site.TargetRoomName, roomName, StringComparison.Ordinal)) result.Add(site);
        return result;
    }
}
