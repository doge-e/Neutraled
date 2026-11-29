using System.IO.Compression;
using System.Text;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// **Appends** files into a "fused LÖVE exe" (LÖVE fused build: PE prefix + zip embedded at the tail).
///
/// Purpose: for a finished exe that has no project sources, such as "Icebound Veil", mods/ is **packed inside the exe**,
///       and the mods/ directory on disk is never scanned at all (tested: dropping mods/ntlprobe in had no effect)
///       → the only way to add anything to it is to modify the zip embedded inside it.
///
/// Approach (pure append; no existing entry is modified):
///   [PE prefix][old zip data][old central directory]  →  [PE prefix][old zip data][new entries][old central directory][new central directory][EOCD]
///   Local offsets of the old entries stay unchanged (the data region is untouched), so this is fully compatible; a central directory is allowed not to sit right next to the data in the first place.
///
/// ⚠ Repeated injection must use the "original exe" as input (this class automatically uses the .orig backup next to it),
///   otherwise entries with the same name appear twice in the zip and the behavior depends on the reader (PhysFS takes the first) → the update does not take effect.
/// </summary>
internal static class FuseZip
{
    public sealed record Entry(string Name, byte[] Data);

    private const uint SigLocal = 0x04034b50;
    private const uint SigCentral = 0x02014b50;
    private const uint SigEocd = 0x06054b50;

    private static void ReadFully(Stream s, byte[] buf)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = s.Read(buf, off, buf.Length - off);
            if (n <= 0) throw new EndOfStreamException();
            off += n;
        }
    }

    private static void CopyRange(Stream src, Stream dst, long count, byte[] buf)
    {
        long left = count;
        while (left > 0)
        {
            int want = (int)Math.Min(buf.Length, left);
            int n = src.Read(buf, 0, want);
            if (n <= 0) throw new EndOfStreamException();
            dst.Write(buf, 0, n);
            left -= n;
        }
    }

    private static uint Crc32(byte[] data)
    {
        uint[]? table = _crcTable;
        if (table == null)
        {
            table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = ((c & 1) != 0) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            _crcTable = table;
        }
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
    private static uint[]? _crcTable;

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(data, 0, data.Length);
        return ms.ToArray();
    }

        // ---------------------------------------------------------------- read

    private sealed record CdEntry(string Name, uint Crc, uint CSize, uint USize, uint LocalOff, ushort Method, ushort Flags, int RecStart, int RecLen);

        /// <summary>Locates the start offset of the zip inside the exe and returns the raw central directory bytes + the entry table.</summary>
    private static (long Base, uint CdOff, byte[] Cd, List<CdEntry> Entries, ushort CommentLen, byte[]? Comment) ReadIndex(Stream fs, long len)
    {
        int tailLen = (int)Math.Min(1 << 20, len);
        var tail = new byte[tailLen];
        fs.Position = len - tailLen;
        ReadFully(fs, tail);
        int eocd = -1;
        for (int i = tail.Length - 22; i >= 0; i--)
            if (BitConverter.ToUInt32(tail, i) == SigEocd) { eocd = i; break; }
        if (eocd < 0) throw new InvalidOperationException(L("没找到 zip 结束记录 —— 这不是融合版 LÖVE exe？"));
        uint cdSize = BitConverter.ToUInt32(tail, eocd + 12);
        uint cdOff = BitConverter.ToUInt32(tail, eocd + 16);
        ushort cmtLen = BitConverter.ToUInt16(tail, eocd + 20);
        long eocdAbs = (len - tailLen) + eocd;
        long baseOff = eocdAbs - cdSize - cdOff;
        if (baseOff < 0) throw new InvalidOperationException(L("zip 起始偏移异常"));

        var cd = new byte[cdSize];
        fs.Position = baseOff + cdOff;
        ReadFully(fs, cd);

        var list = new List<CdEntry>();
        int p = 0;
        while (p + 46 <= cd.Length && BitConverter.ToUInt32(cd, p) == SigCentral)
        {
            ushort flags = BitConverter.ToUInt16(cd, p + 8);
            ushort method = BitConverter.ToUInt16(cd, p + 10);
            uint crc = BitConverter.ToUInt32(cd, p + 16);
            uint csize = BitConverter.ToUInt32(cd, p + 20);
            uint usize = BitConverter.ToUInt32(cd, p + 24);
            ushort nameLen = BitConverter.ToUInt16(cd, p + 28);
            ushort extraLen = BitConverter.ToUInt16(cd, p + 30);
            ushort cmt = BitConverter.ToUInt16(cd, p + 32);
            uint lho = BitConverter.ToUInt32(cd, p + 42);
            string name = Encoding.UTF8.GetString(cd, p + 46, nameLen);
            if (csize == 0xFFFFFFFF || usize == 0xFFFFFFFF || lho == 0xFFFFFFFF)
                throw new InvalidOperationException(L("条目 {0} 用了 zip64，本工具不支持（避免写坏包）", name));
            list.Add(new CdEntry(name, crc, csize, usize, lho, method, flags, p, 46 + nameLen + extraLen + cmt));
            p += 46 + nameLen + extraLen + cmt;
        }
        byte[]? comment = null;
        if (cmtLen > 0 && eocdAbs + 22 + cmtLen <= len)
        {
            comment = new byte[cmtLen];
            fs.Position = eocdAbs + 22;
            ReadFully(fs, comment);
        }
        return (baseOff, cdOff, cd, list, cmtLen, comment);
    }

    public static List<string> ListNames(string exe)
    {
        using var fs = File.OpenRead(exe);
        var (_, _, _, entries, _, _) = ReadIndex(fs, fs.Length);
        return entries.Select(e => e.Name).ToList();
    }

    public static byte[]? ReadEntry(string exe, string name)
    {
        using var fs = File.OpenRead(exe);
        long len = fs.Length;
        var (baseOff, _, _, entries, _, _) = ReadIndex(fs, len);
        var e = entries.FirstOrDefault(x => x.Name == name);
        if (e == null) return null;
        fs.Position = baseOff + e.LocalOff;
        var lh = new byte[30];
        ReadFully(fs, lh);
        if (BitConverter.ToUInt32(lh, 0) != SigLocal) throw new InvalidOperationException(L("本地头损坏: ") + name);
        int nl = BitConverter.ToUInt16(lh, 26), el = BitConverter.ToUInt16(lh, 28);
        fs.Position = baseOff + e.LocalOff + 30 + nl + el;
        var raw = new byte[e.CSize];
        ReadFully(fs, raw);
        if (e.Method == 0) return raw;
        if (e.Method == 8)
        {
            using var ms = new MemoryStream();
            using (var ds = new DeflateStream(new MemoryStream(raw), CompressionMode.Decompress)) ds.CopyTo(ms);
            return ms.ToArray();
        }
        throw new InvalidOperationException(L("压缩方式不支持: ") + e.Method);
    }

        // ---------------------------------------------------------------- write

        /// <summary>Appends the given files to the zip embedded in the exe and writes the result to dst (src and dst may be the same file; it is read into a temporary buffer first).</summary>
    public static void AddEntries(string src, string dst, IReadOnlyList<Entry> adds, ISet<string>? replace = null)
    {
        string tmp = dst + ".ntlnew";
        using (var fs = File.OpenRead(src))
        {
            long len = fs.Length;
            var (baseOff, oldCdOff, oldCd, entries, cmtLen, comment) = ReadIndex(fs, len);
            long dataEnd = baseOff + oldCdOff;   // end of the old data region (old central directory offsets are relative to the zip start, so they can be reused directly)

            using var o = File.Create(tmp);
            var buf = new byte[4 << 20];
            fs.Position = 0;
            CopyRange(fs, o, dataEnd, buf);                  // PE prefix + old data region (as-is)

            long newLocalStart = oldCdOff;
            long newLocalSize = 0;
            var newCd = new MemoryStream();
            var stamp = new byte[4];
            BitConverter.GetBytes((ushort)0).CopyTo(stamp, 0);        // time
            BitConverter.GetBytes((ushort)0x2821).CopyTo(stamp, 2);   // date 2000-01-01
            foreach (var a in adds)
            {
                var compressed = Deflate(a.Data);
                var nameBytes = Encoding.UTF8.GetBytes(a.Name);
                uint crc = Crc32(a.Data);
                long lho = newLocalStart + newLocalSize;

                using (var lh = new MemoryStream())
                {
                    void W16(ushort v) => lh.Write(BitConverter.GetBytes(v));
                    void W32(uint v) => lh.Write(BitConverter.GetBytes(v));
                    W32(SigLocal); W16(20); W16(0x0800); W16(8);
                    lh.Write(stamp); W32(crc);
                    W32((uint)compressed.Length); W32((uint)a.Data.Length);
                    W16((ushort)nameBytes.Length); W16(0);
                    lh.Write(nameBytes);
                    var hb = lh.ToArray();
                    o.Write(hb, 0, hb.Length);
                }
                o.Write(compressed, 0, compressed.Length);

                using (var ce = new MemoryStream())
                {
                    void W16(ushort v) => ce.Write(BitConverter.GetBytes(v));
                    void W32(uint v) => ce.Write(BitConverter.GetBytes(v));
                    W32(SigCentral); W16(20); W16(20); W16(0x0800); W16(8);
                    ce.Write(stamp); W32(crc);
                    W32((uint)compressed.Length); W32((uint)a.Data.Length);
                    W16((ushort)nameBytes.Length); W16(0); W16(0); W16(0); W16(0);
                    W32(0); W32((uint)lho);
                    ce.Write(nameBytes);
                    newCd.Write(ce.GetBuffer(), 0, (int)ce.Length);   // ⚠ do not use ce.CopyTo: it copies from the "current position", which is already at the end → copies 0 bytes (bitten before)
                }
                newLocalSize += 30 + nameBytes.Length + compressed.Length;
            }

            // Old central directory: copied verbatim entry by entry, but **entries that were replaced are no longer listed** (there can only be one entry per name,
            // otherwise which one is taken depends on the reader implementation — PhysFS takes the one that appears first, so the update would not take effect).
            int kept = 0; long keptCdSize = 0;
            foreach (var en in entries)
            {
                if (replace != null && replace.Contains(en.Name)) continue;
                o.Write(oldCd, en.RecStart, en.RecLen);
                kept++; keptCdSize += en.RecLen;
            }
            newCd.Position = 0;
            newCd.CopyTo(o);                                 // new central directory

            int total = kept + adds.Count;
            using (var ec = new MemoryStream())
            {
                void W16(ushort v) => ec.Write(BitConverter.GetBytes(v));
                void W32(uint v) => ec.Write(BitConverter.GetBytes(v));
                W32(SigEocd); W16(0); W16(0);
                W16((ushort)total); W16((ushort)total);
                W32((uint)keptCdSize + (uint)newCd.Length);
                W32((uint)(oldCdOff + newLocalSize));
                W16(cmtLen);
                if (comment != null) ec.Write(comment, 0, comment.Length);
                var eb = ec.ToArray();
                o.Write(eb, 0, eb.Length);
            }
        }
        try
        {
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
        }
        finally
        {
            // ⚠ Throws when the target is in use; without cleanup it leaves a 105MB .ntlnew junk file behind (bitten in testing)
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

        // ---------------------------------------------------------------- console injection

        /// <summary>Injects the Neutraled console into a fused Kristal exe (pure append; automatically uses the original .orig as input).</summary>
    public static int InjectConsole(string exePath, string libDir, string? fontPath)
    {
        exePath = Path.GetFullPath(exePath);
        if (!File.Exists(exePath)) { Console.WriteLine(L("  [错误] 找不到 {0}", exePath)); return 1; }
        string orig = exePath + ".orig";
        string src = File.Exists(orig) ? orig : exePath;      // always start from the original exe → repeated injection is possible
        if (!File.Exists(orig))
        {
            Console.WriteLine(L("  备份原版 → {0}", Path.GetFileName(orig)));
            File.Copy(exePath, orig);
        }

        Console.WriteLine(L("===== 给融合版 Kristal 注入控制台 ====="));
        Console.WriteLine(L("  输入: {0}", src));
        List<string> names;
        try { names = ListNames(src); }
        catch (Exception ex) { Console.WriteLine(L("  [错误] ") + ex.Message); return 1; }

        var modJsonNames = names.Where(n => n.StartsWith("mods/") && n.EndsWith("/mod.json")).ToList();
        if (modJsonNames.Count == 0) { Console.WriteLine(L("  [错误] 这个 exe 里没有 mods/*/mod.json —— 不是 Kristal 融合包？")); return 1; }
        var modDir = modJsonNames.OrderBy(n => n.Length).First();      // shortest path = outermost mod
        modDir = modDir[..modDir.LastIndexOf('/')];
        Console.WriteLine(L("  激活 mod 目录: {0}", modDir));

        var adds = new List<Entry>();
        var replace = new HashSet<string>();
        string libLua = Path.Combine(libDir, "lib.lua");
        string libJson = Path.Combine(libDir, "lib.json");
        if (!File.Exists(libLua)) { Console.WriteLine(L("  [错误] 缺少 {0}", libLua)); return 1; }

        // ① console itself → src/ntlconsole.lua
        var luaBytes = ConsoleLuaBytes(libLua);
        adds.Add(new Entry("src/ntlconsole.lua", luaBytes));
        Console.WriteLine(L("  + src/ntlconsole.lua  ({0} 字节)", luaBytes.Length));

        // ② **load at startup**: append a require line at the end of main.lua.
        //    ⚠ Putting it into libraries/ alone is not enough: Kristal only executes lib.lua when "the player actually enters that mod",
        //      so pressing F2 in the main menu does nothing (tested). The hook must therefore be on the **startup path**, main.lua.
        var mainRaw = ReadEntry(src, "main.lua");
        if (mainRaw == null) { Console.WriteLine(L("  [错误] 包里没有 main.lua，无法挂启动钩子")); return 1; }
        string mainTxt = Encoding.UTF8.GetString(mainRaw);
        if (mainTxt.Contains("src.ntlconsole") || mainTxt.Contains("ntl-console.lua"))
            Console.WriteLine(L("  = main.lua 已挂过钩子（沿用）"));
        else
        {
            // The hook prefers to load **ntl-console.lua next to the exe**: that way future console changes only need to overwrite that file,
            // with no need to touch the exe again (the exe is locked while the game runs, so changing it once means the player must quit first — bitten in testing).
            var hook = string.Join("\n", new[]
            {
                "",
                "",
                "-- Neutraled console (injected): F2 toggles",
                "-- Prefer ntl-console.lua next to the exe (hot-updatable); fall back to the bundled copy.",
                "do",
                "    local __ntl_ok, __ntl_err = pcall(function()",
                "        local __ntl_src = love.filesystem.getSource()",
                "        local __ntl_dir = __ntl_src:match(\"^(.*)[/\\\\][^/\\\\]*$\") or \".\"",
                "        local __ntl_f = io.open(__ntl_dir .. \"/ntl-console.lua\", \"rb\")",
                "        if __ntl_f then",
                "            local __ntl_code = __ntl_f:read(\"*a\")",
                "            __ntl_f:close()",
                "            local __ntl_load = loadstring or load",
                "            local __ntl_chunk, __ntl_cerr = __ntl_load(__ntl_code, \"@ntl-console.lua\")",
                "            if not __ntl_chunk then error(\"external ntl-console.lua failed to compile: \" .. tostring(__ntl_cerr)) end",
                "            __ntl_chunk()",
                "        else",
                "            require(\"src.ntlconsole\")",
                "        end",
                "    end)",
                "    if not __ntl_ok then",
                "        local __ntl_p = (love.filesystem.getSaveDirectory() or \".\") .. \"/ntlconsole.log\"",
                "        local __ntl_g = io.open(__ntl_p, \"a\")",
                "        if __ntl_g then __ntl_g:write(\"[inject] console load failed: \" .. tostring(__ntl_err) .. \"\\n\") __ntl_g:close() end",
                "    end",
                "end",
                "",
            });
            mainTxt = mainTxt.TrimEnd() + "\n" + hook;
            adds.Add(new Entry("main.lua", Encoding.UTF8.GetBytes(mainTxt)));
            replace.Add("main.lua");
            Console.WriteLine(L("  ~ main.lua 末尾挂启动钩子（{0} → {1} 字节）", mainRaw.Length, Encoding.UTF8.GetByteCount(mainTxt)));
        }

        // ③ Also write the console source next to the exe (the hook reads it first → future console changes need no exe changes)
        try
        {
            var extPath = Path.Combine(Path.GetDirectoryName(exePath) ?? ".", "ntl-console.lua");
            File.WriteAllBytes(extPath, luaBytes);
            Console.WriteLine(L("  + {0}  （热更新入口：改它即可，不必再注入）", extPath));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 写外部 ntl-console.lua 失败: ") + ex.Message); }

        // ③ Redundant safety: also mount it as a mod library (skipped automatically if already mounted, see __NTL_CONSOLE_HOOKED)
        adds.Add(new Entry($"{modDir}/libraries/ntlconsole/lib.lua", luaBytes));
        adds.Add(new Entry($"{modDir}/libraries/ntlconsole/lib.json",
            File.Exists(libJson) ? File.ReadAllBytes(libJson) : Encoding.UTF8.GetBytes("{\n    \"id\": \"ntlconsole\"\n}\n")));
        Console.WriteLine(L("  + {0}/libraries/ntlconsole/lib.lua  ({1} 字节，冗余保险)", modDir, luaBytes.Length));

        if (fontPath != null && File.Exists(fontPath))
        {
            if (names.Contains("assets/fonts/ntl_cjk.ttf"))
                Console.WriteLine(L("  = assets/fonts/ntl_cjk.ttf 已存在（沿用）"));
            else
            {
                adds.Add(new Entry("assets/fonts/ntl_cjk.ttf", File.ReadAllBytes(fontPath)));
                Console.WriteLine(L("  + assets/fonts/ntl_cjk.ttf  ({0} 字节，中文字形)", new FileInfo(fontPath).Length));
            }
        }
        else Console.WriteLine(L("  [警告] 没找到中文字体源，控制台中文会缺字"));

        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            AddEntries(src, exePath, adds, replace);
            sw.Stop();
            var fi = new FileInfo(exePath);
            Console.WriteLine(L("  ✅ 写回 {0}（{1:F1} MB，{2} ms）", exePath, fi.Length / 1048576.0, sw.ElapsedMilliseconds));
            var after = ListNames(exePath);
            foreach (var a in adds)
                Console.WriteLine(L("     验证: {0} → {1}", a.Name, (after.Contains(a.Name) ? L("在包里 ✓") : L("缺失 ✗"))));
            Console.WriteLine(L("     条目数 {0} → {1}", names.Count, after.Count));
        }
        catch (Exception ex) { Console.WriteLine(L("  [错误] 注入失败: ") + ex.Message); return 1; }
        return 0;
    }

        /// <summary>Called **before launching the external engine**: ensures the fused Kristal exe carries the latest console.
        /// Why here: the exe is guaranteed not to be running at this moment → the file is not locked
        /// (the exe is locked while the game runs, and injection would fail — bitten in testing, hence "injection must happen before launch").
        /// Also refreshes ntl-console.lua next to the exe (the hot-update entry point; the hook prefers it, so future console changes need no exe changes).</summary>
    public static int EnsureConsole(string exe, string libDir, string? fontPath)
    {
        // builder-cli-014: return code 0 = already up to date / injection succeeded, 1 = not a fused package (no console to inject), 2 = console library missing.
        // Previously it was void + a silent return ⇒ --kristal-ensure also exited 0 for a non-fused exe, inconsistent with the explicit error of --kristal-console.
        try
        {
            if (!File.Exists(exe)) return 1;
            var libLua = Path.Combine(libDir, "lib.lua");
            if (!File.Exists(libLua)) return 2;
            var want = ConsoleLuaBytes(libLua);

            List<string> names;
            try { names = ListNames(exe); } catch { return 1; }              // not a fused package → let the caller report the error
            if (!names.Contains("main.lua")) return 1;
            if (!names.Any(n => n.StartsWith("mods/") && n.EndsWith("/mod.json"))) return 1;   // not a Kristal fused package

            var have = ReadEntry(exe, "src/ntlconsole.lua");
            var mainRaw = ReadEntry(exe, "main.lua");
            bool same = have != null && have.Length == want.Length && have.AsSpan().SequenceEqual(want);
            bool hooked = mainRaw != null && Encoding.UTF8.GetString(mainRaw).Contains("ntl-console.lua");

            if (same && hooked) Console.WriteLine(L("  [控制台] 已是最新（F2 打开）"));
            else
            {
                Console.WriteLine(L("  [控制台] 给外部引擎装配/更新 Neutraled 控制台 …"));
                var rc = InjectConsole(exe, libDir, fontPath);
                Console.WriteLine(rc == 0 ? L("  [控制台] ✅ 完成 —— 进游戏后按 F2") : L("  [控制台] ⚠ 注入失败，照常启动（不影响玩）"));
            }
            try
            {
                var dir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(dir)) File.WriteAllBytes(Path.Combine(dir, "ntl-console.lua"), want);
            }
            catch { }
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(L("  [控制台] 跳过: ") + ex.Message); return 1; }
    }

        /// <summary>Reads the console source lib.lua and replaces the text placeholder @@NTL_LANG@@ with the current language (zh / en).
        /// Why bake it into the script: the console runs in the in-game Lua environment and cannot reach the builder's Lang table,
        /// and injection happens at the moment when "the config.json language is known" (Lang.Init has already run at the very start of Main).
        /// If the source has no placeholder, it is returned as raw bytes (older scripts can still be injected).</summary>
    static byte[] ConsoleLuaBytes(string libLuaPath)
    {
        var bytes = File.ReadAllBytes(libLuaPath);
        const string mark = "@@NTL_LANG@@";
        string text = Encoding.UTF8.GetString(bytes);
        if (!text.Contains(mark)) return bytes;
        text = text.Replace(mark, Lang.Current);
        return new UTF8Encoding(false).GetBytes(text);
    }

        /// <summary>Restore from .orig (undo the injection).</summary>
    public static int Restore(string exePath)
    {
        exePath = Path.GetFullPath(exePath);
        string orig = exePath + ".orig";
        if (!File.Exists(orig)) { Console.WriteLine(L("  [提示] 没有备份 {0}，无需还原", orig)); return 0; }
        File.Copy(orig, exePath, true);
        Console.WriteLine(L("  ✅ 已从 {0} 还原 {1}", Path.GetFileName(orig), Path.GetFileName(exePath)));
        return 0;
    }
}
