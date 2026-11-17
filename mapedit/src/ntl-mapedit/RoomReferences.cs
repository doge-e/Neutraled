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

    public override string ToString() => CodeName + " → " + TargetRoomName;
}

/// <summary>
/// P1-6：找「谁引用了这个房间」。删除房间时用来提醒哪些门/代码会打断。
///
/// ★ 为什么反编译而不是扫字节码：UTMT 这版的 <c>UndertaleInstruction</c> 把资源引用摊平成
///   <c>ValueInt</c> 之类的裸数字（没有 <c>Reference&lt;T&gt;</c> 可以直接比对的类型），
///   GMS2.3+ 的资源 id 还带类型位，按整数猜引用会误报一片。反编译出来的 GML 里房间常量就是
///   <c>room_xxx</c> 名字，直接按名字对照 data.Rooms 最稳。反编译带缓存（同一个 UndertaleCode
///   只解一次），所以反复开删除确认框不会重复付代价。
/// </summary>
public static class RoomReferences
{
    private static readonly Regex RoomToken = new(@"\broom_[A-Za-z0-9_]+", RegexOptions.Compiled);

    /// <summary>扫描房间创建代码 + 房间内实例的创建/预创建代码里的房间常量引用。
    /// <paramref name="maxCodes"/> 是反编译条目上限（防极端文件卡住 UI），超过就停并返回已收集的。</summary>
    public static List<RoomReferenceSite> Scan(UndertaleData? data, VanillaCode? vanilla = null, int maxCodes = 6000)
    {
        var sites = new List<RoomReferenceSite>();
        if (data?.Rooms == null) return sites;

        var byName = new Dictionary<string, UndertaleRoom>(StringComparer.Ordinal);
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            string name = GameData.Name(room.Name);
            if (name.Length > 0) byName[name] = room;
        }
        if (byName.Count == 0) return sites;

        vanilla ??= new VanillaCode(data, "");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int budget = maxCodes;

        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            string roomName = GameData.Name(room.Name);
            ScanCode("房间 " + roomName, room.CreationCodeId);
            if (budget <= 0) break;
            if (room.Layers == null) continue;
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
            {
                if (budget <= 0) break;
                string owner = "房间 " + roomName + " / " + GameData.Name(inst.ObjectDefinition?.Name) + " #" + inst.InstanceID;
                ScanCode(owner, inst.CreationCode);
                ScanCode(owner, inst.PreCreateCode);
            }
        }
        return sites;

        void ScanCode(string ownerLabel, UndertaleCode? code)
        {
            if (code == null || budget <= 0) return;
            budget--;
            string? text;
            try { text = vanilla.Decompile(code); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[roomref] decompile failed: " + ex.Message);
                return;
            }
            if (string.IsNullOrEmpty(text)) return;
            foreach (Match m in RoomToken.Matches(text))
            {
                if (!byName.TryGetValue(m.Value, out var target)) continue;   // room_xxx 不一定是房间名（变量/函数也可能）
                string key = ownerLabel + "\u0001" + m.Value;
                if (!seen.Add(key)) continue;
                sites.Add(new RoomReferenceSite { CodeName = ownerLabel, TargetRoomName = m.Value, Target = target });
            }
        }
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
