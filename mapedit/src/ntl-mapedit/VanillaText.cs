using System.Text;

namespace NtlMapEdit;

/// <summary>
/// Renders a vanilla message string (the one in global.msg) into the layout the player actually sees in the dialogue box.
///
/// The rules are not guessed; they come from the vanilla typewriter obj_writer (dump: objects\obj_writer.gml):
///   :496-514  char-by-char scan; &amp; newline (wy += vspace), | horizontal gap (wx += hspace), ^ skips the next character (pause frames)
///   :520-528  / sets halt=1 (wait for a key, then scr_nextmsg, i.e. the next line of the same message)
///   :529-544  % sets halt=2 or scr_nextmsg; when followed by % it runs instance_destroy (message ends)
///   :545-611  \E0~\E.. emotion codes and \F0~\Fr font codes, all 3 characters and never drawn on screen
///   :1070-1105 halt==1: Z advances to the next line; halt==2: Z ends the whole message
/// So the / inside a line and the trailing /% are both invisible to the player: the former means "press Z to continue", the latter "press Z to end".
/// No automatic word wrap here (per-line width depends on font and context); this only restores the newlines and pauses the author wrote.
/// </summary>
public static class VanillaText
{
    /// <summary>Renders to the player view. All control codes are removed, &amp; and / become newlines, /% and %/ are treated as an end and truncate.</summary>
    public static string Render(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\\')
            {
                // \E0 / \F0 / \M.. are always 3-character codes "backslash + type + value" and are never drawn.
                i += 2;
                continue;
            }
            if (c == '^')
            {
                // ^5 = pause for 5 frames; the character after the caret is the parameter, not text.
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
                if (i + 1 < raw.Length && raw[i + 1] == '%') { i++; break; }   // /% ends the message
                sb.Append('\n');                                                // / waits for a key, then continues with the next line
                continue;
            }
            if (c == '%')
            {
                if (i > 0 && raw[i - 1] == '/') break;                          // already consumed by /, defensive check
                if (i + 1 < raw.Length && raw[i + 1] == '%') break;             // %% ends immediately
                if (i > 0 && raw[i - 1] == '%') { i++; break; }                 // %/ ends the message
                sb.Append('\n');                                                // plain % advances to the next line
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim('\n', ' ', '\r');
    }

    /// <summary>Single-line preview: collapses rendered newlines into ⏎, for table cells.</summary>
    public static string OneLine(string? raw)
        => Render(raw).Replace("\r", "").Replace("\n", " ⏎ ");

    /// <summary>true = this string renders to no text at all (control codes only, or empty).</summary>
    public static bool IsControlOnly(string? raw) => Render(raw).Trim().Length == 0;

    /// <summary>true = the text contains CJK characters (treated as translated in a localized build).</summary>
    public static bool HasCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
            if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF)) return true;
        return false;
    }

    /// <summary>
    /// true = looks untranslated: it has Latin letters and no CJK characters at all.
    /// The localization pack's lang_en.json replaces translated lines with Chinese and keeps untranslated lines in English, so this test is exactly "still untranslated".
    /// Pure control codes / empty strings / digits and symbols only do not count as untranslated (such lines have no text to translate).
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
