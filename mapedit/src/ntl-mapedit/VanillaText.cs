using System.Text;

namespace NtlMapEdit;

/// <summary>
/// 把原版消息串（global.msg 里的那条字符串）渲染成玩家在对话框里实际看到的排版。
///
/// 规则不是猜的，取自原版打字机 obj_writer 的实现（dump：objects\obj_writer.gml）：
///   :496-514  逐字符扫描，&amp; 换行（wy += vspace）、| 水平间距（wx += hspace）、^ 跳过下一个字符（停顿帧）
///   :520-528  / 置 halt=1（等按键后 scr_nextmsg，即同一段话的下一句）
///   :529-544  % 置 halt=2 或 scr_nextmsg；后接 % 时 instance_destroy（整段结束）
///   :545-611  \E0~\E.. 表情码、\F0~\Fr 字体码，都占 3 个字符且不出现在画面上
///   :1070-1105 halt==1 按 Z 走下一句；halt==2 按 Z 结束整段
/// 所以句中的 / 与文本末尾的 /% 玩家都看不见：前者是"按 Z 继续"，后者是"按 Z 结束"。
/// 这里不做自动折行（每行宽度取决于字体与场合），只还原作者自己写的换行与停顿。
/// </summary>
public static class VanillaText
{
    /// <summary>渲染成玩家视图。控制码全部去除，&amp; 与 / 变成换行，/% 与 %/ 视为结束并截断。</summary>
    public static string Render(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\\')
            {
                // \E0 / \F0 / \M.. 一律是"反斜杠 + 类型 + 值"三字符控制码，不上画面。
                i += 2;
                continue;
            }
            if (c == '^')
            {
                // ^5 = 停顿 5 帧，后面那个字符是参数，不是正文。
                i += 1;
                continue;
            }
            if (c == '&')
            {
                sb.Append('\n');
                continue;
            }
            if (c == '|')
            {
                sb.Append(' ');
                continue;
            }
            if (c == '/')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '%') { i++; break; }   // /% 结束
                sb.Append('\n');                                                // / 等按键后继续下一句
                continue;
            }
            if (c == '%')
            {
                if (i > 0 && raw[i - 1] == '/') break;                          // 已被 / 吃掉，防御
                if (i + 1 < raw.Length && raw[i + 1] == '%') break;             // %% 直接结束
                if (i > 0 && raw[i - 1] == '%') { i++; break; }                 // %/ 结束
                sb.Append('\n');                                                // 普通 % 推进下一句
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim('\n', ' ', '\r');
    }

    /// <summary>单行预览：把渲染后的换行压成 ⏎，用于表格单元格。</summary>
    public static string OneLine(string? raw)
        => Render(raw).Replace("\r", "").Replace("\n", " ⏎ ");

    /// <summary>true = 这条字符串渲染后没有任何正文（纯控制码/空串）。</summary>
    public static bool IsControlOnly(string? raw) => Render(raw).Trim().Length == 0;

    /// <summary>true = 文本里含中日韩字符（汉化后视为已翻译）。</summary>
    public static bool HasCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
            if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF)) return true;
        return false;
    }

    /// <summary>
    /// true = 看起来还没被翻译：有拉丁字母、且没有任何中日韩字符。
    /// 汉化包的 lang_en.json 是「已翻译的行换成中文、未翻译的行保留英文」，所以这条判据直接等于「待翻译」。
    /// 纯控制码 / 空串 / 只有数字符号的不算待翻译（那种行没有可翻译的正文）。
    /// </summary>
    public static bool LooksUntranslated(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        bool latin = false;
        foreach (char c in text)
        {
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) { latin = true; break; }
        }
        return latin && !HasCjk(text);
    }
}
