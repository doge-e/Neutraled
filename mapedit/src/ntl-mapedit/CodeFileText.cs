using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NtlMapEdit;

/// <summary>
/// Task 29: fidelity layer at the editor/disk boundary for script files (encoding / BOM / line endings / disk identity).
///
/// Why it exists: the editor is a RichTextBox, and its CRLF round trip depends on when the window handle is created
/// (measured: the same string reads back as CRLF before the handle exists and as LF after it does), so "put the file
/// into the editor and write the editor back out" is not lossless. On top of that, a fixed
/// <c>File.ReadAllText(path, Encoding.UTF8)</c> + <c>new UTF8Encoding(false)</c> pair mangles files:
/// an ANSI (GBK) script opens as mojibake and is then saved as UTF-8 (the original bytes are gone for good),
/// a UTF-8 BOM file loses its BOM, and a CRLF file can come back as LF.
///
/// Contract: the editor always holds "\n" only; this class decodes on open and normalizes to "\n",
/// and on save it converts back to the original line ending and writes with the original encoding.
/// It also records size + mtime + SHA-256 so a save can notice that the file changed on disk after it was opened.
/// </summary>
internal sealed class CodeFileText
{
    /// <summary>Line ending used inside the editor (everything is normalized to this).</summary>
    public const string Lf = "\n";
    public const string CrLf = "\r\n";
    public const string Cr = "\r";

    private long _length;
    private long _mtimeUtcTicks;

    private CodeFileText(string path, string text, Encoding encoding, string newLine, string sha256, string label,
        long length, long mtimeUtcTicks)
    {
        Path = path;
        Text = text;
        Encoding = encoding;
        NewLine = newLine;
        Sha256 = sha256;
        EncodingLabel = label;
        _length = length;
        _mtimeUtcTicks = mtimeUtcTicks;
    }

    /// <summary>Path the snapshot was read from.</summary>
    public string Path { get; }

    /// <summary>Decoded text with every newline normalized to <see cref="Lf"/> (the editor's internal form).</summary>
    public string Text { get; }

    /// <summary>Encoding to write back with: a UTF-8 BOM file keeps its BOM, an ANSI file keeps its code page.</summary>
    public Encoding Encoding { get; }

    /// <summary>Line ending the file used (<see cref="CrLf"/>, <see cref="Lf"/> or <see cref="Cr"/>); no newline at all reports <see cref="Lf"/>.</summary>
    public string NewLine { get; }

    /// <summary>SHA-256 of the raw bytes at read time (the identity used by the external-change check).</summary>
    public string Sha256 { get; private set; }

    /// <summary>Readable encoding name for the status bar ("UTF-8 BOM", "ANSI cp936", ...).</summary>
    public string EncodingLabel { get; }

    /// <summary>Whether the encoding carries a BOM (so save must write one again).</summary>
    public bool HasBom => Encoding.GetPreamble().Length > 0;

    /// <summary>File size in bytes at read time.</summary>
    public long Length => _length;

    /// <summary>Last-write time (UTC ticks) at read time.</summary>
    public long MtimeUtcTicks => _mtimeUtcTicks;

    /// <summary>Editor text -> file text: newlines normalized to <see cref="Lf"/> first (a paste can carry CRLF), then restored to the file's own ending.</summary>
    public string ToDiskText(string editorText) => NormalizeEditorText(editorText).Replace(Lf, NewLine);

    /// <summary>Reads and decodes a file, recording encoding, line ending and disk identity. Throws like <see cref="File.ReadAllBytes(string)"/> on I/O errors.</summary>
    public static CodeFileText Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var style = DetectEncoding(bytes);
        var raw = style.Encoding.GetString(bytes, style.Skip, bytes.Length - style.Skip);
        var (text, newLine) = Normalize(raw);
        var fi = new FileInfo(path);
        return new CodeFileText(path, text, style.Encoding, newLine, Sha256Hex(bytes), style.Label, fi.Length, fi.LastWriteTimeUtc.Ticks);
    }

    /// <summary>
    /// Writes the editor text back with the recorded encoding and line ending, then refreshes the disk identity
    /// so the next save compares against what this write produced (not the pre-edit bytes).
    /// </summary>
    public void Write(string path, string editorText)
    {
        File.WriteAllText(path, ToDiskText(editorText), Encoding);
        CaptureIdentity(path);
    }

    /// <summary>
    /// True when the file on disk no longer matches the bytes this snapshot was read from (or was deleted).
    /// Size/time are the cheap gate; the hash decides when they differ, so a mere timestamp touch is not reported as a change.
    /// </summary>
    public bool IsModifiedOnDisk(out string reason)
    {
        reason = "";
        try
        {
            var fi = new FileInfo(Path);
            if (!fi.Exists)
            {
                reason = "the file was deleted on disk";
                return true;
            }
            if (fi.Length == _length && fi.LastWriteTimeUtc.Ticks == _mtimeUtcTicks) return false;
            if (string.Equals(Sha256Hex(File.ReadAllBytes(Path)), Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // Same bytes, different size/time bookkeeping: refresh the identity instead of asking the user.
                _length = fi.Length;
                _mtimeUtcTicks = fi.LastWriteTimeUtc.Ticks;
                return false;
            }
            reason = "disk " + fi.Length + " B / " + fi.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss") + "Z, opened "
                     + _length + " B / " + new DateTime(_mtimeUtcTicks, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss") + "Z";
            return true;
        }
        catch
        {
            // Cannot inspect -> do not claim "modified": the write itself will report a real I/O error.
            reason = "";
            return false;
        }
    }

    /// <summary>Normalizes editor text to <see cref="Lf"/> only (used when the file has no style of its own, e.g. a brand-new script).</summary>
    public static string NormalizeEditorText(string text) => text.Replace(CrLf, Lf).Replace(Cr, Lf);

    private void CaptureIdentity(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var fi = new FileInfo(path);
        _length = fi.Length;
        _mtimeUtcTicks = fi.LastWriteTimeUtc.Ticks;
        Sha256 = Sha256Hex(bytes);
    }

    /// <summary>Detects the encoding: BOM first, then a strict UTF-8 decode (the repository's scripts are UTF-8 without BOM), then the system ANSI code page (GBK on a Chinese Windows), then Latin-1 as a byte-preserving last resort.</summary>
    private static (Encoding Encoding, int Skip, string Label) DetectEncoding(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(true), 3, "UTF-8 BOM");
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (new UnicodeEncoding(false, true), 2, "UTF-16 LE BOM");
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (new UnicodeEncoding(true, true), 2, "UTF-16 BE BOM");
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return (new UTF8Encoding(false), 0, "UTF-8");
        }
        catch (DecoderFallbackException)
        {
        }
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var cp = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            return (Encoding.GetEncoding(cp), 0, "ANSI cp" + cp);
        }
        catch
        {
            return (Encoding.Latin1, 0, "Latin-1");
        }
    }

    /// <summary>Counts CRLF/LF/CR, picks the dominant ending and collapses every newline to <see cref="Lf"/>.</summary>
    private static (string Text, string NewLine) Normalize(string raw)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (c == '\n') lf++;
        }
        string newLine = crlf == 0 && lf == 0 && cr == 0 ? Lf
            : crlf >= lf && crlf >= cr ? CrLf
            : lf >= cr ? Lf : Cr;
        string text = crlf == 0 && cr == 0 ? raw : raw.Replace(CrLf, Lf).Replace(Cr, Lf);
        return (text, newLine);
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
