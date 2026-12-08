// Neutraled.Builder.ProjectFileReader - project.json byte-to-text layer (Task117-A / P2-R9).
//
// Scope of this slice:
//   * read the file bytes once without trusting the reported file length (no pre-allocation from
//     stream.Length, which could try to allocate close to Int32.MaxValue bytes);
//   * strip at most ONE leading UTF-8 BOM (EF BB BF);
//   * decode as strict UTF-8: invalid sequences fail with an explicit byte offset, never U+FFFD;
//   * keep empty input, BOM-only input and invalid byte input distinguishable;
//   * turn common path/IO exceptions (invalid path, missing file, access denied, sharing violation)
//     into stable diagnostics instead of letting them escape the CLI.
//
// NOT in this slice (owned elsewhere, not decided here):
//   * JSON parsing (JsonText.Read owns it), schema validation, field semantics;
//   * paths, dataSource probing, .ntl/, locks, write-back, atomic save;
//   * the UTF-16 BOM policy (rejected here with a dedicated message; the contract decision is still open).
//
// BCL-only on purpose (no Lang / Paths / UTMT dependency), so tools/project-file-test.ps1 can link
// this file together with JsonText.cs and ProjectFileDocument.cs into a standalone test host.

using System.Security;
using System.Text;

namespace Neutraled.Builder;

/// <summary>Stable error codes of the project byte-to-text layer.</summary>
public static class ProjectFileErrorCodes
{
    /// <summary>Invalid UTF-8 bytes (a UTF-16 BOM is reported under this code with an explicit message).</summary>
    public const string Encoding = "nls-proj-file-encoding";

    /// <summary>The file consists of a single UTF-8 BOM and nothing else (distinct from a truly empty file).</summary>
    public const string BomOnly = "nls-proj-file-bom-only";

    /// <summary>The path is empty or invalid, the file is missing, or it cannot be opened for reading.</summary>
    public const string IoRead = "nls-proj-io-read";

    /// <summary>The file is locked / access is denied (sharing violation, permissions).</summary>
    public const string IoLocked = "nls-proj-io-locked";
}

/// <summary>Result of the byte-to-text layer. <see cref="Ok"/> only when <see cref="Text"/> is safe to hand to JsonText.Read.</summary>
public sealed class ProjectTextReadResult
{
    public bool Ok { get; init; }

    /// <summary>Decoded text (empty string for a truly empty file; null on failure).</summary>
    public string? Text { get; init; }

    /// <summary>True when the file had zero bytes (not a BOM-only file).</summary>
    public bool WasEmptyFile { get; init; }

    /// <summary>Number of bytes read from the file (0 for in-memory decode input).</summary>
    public int ByteLength { get; init; }

    /// <summary>Stable code on failure, one of <see cref="ProjectFileErrorCodes"/>.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Human message on failure (English; callers must not assert on the exact text).</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>0-based offset of the first invalid byte; -1 when unknown or not applicable.</summary>
    public int ErrorByteOffset { get; init; } = -1;
}

/// <summary>Project file byte-to-text reader. Stateless; performs no JSON parsing and no write-back.</summary>
public static class ProjectFileReader
{
    /// <summary>Read a project file from disk and decode it. Never parses JSON and never writes.</summary>
    public static ProjectTextReadResult ReadText(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Fail(ProjectFileErrorCodes.IoRead, "project file path is empty");

        // Reject embedded NUL early: FileStream would otherwise throw ArgumentException, which the CLI
        // must not surface as a crash.
        if (path.IndexOf('\0') >= 0)
            return Fail(ProjectFileErrorCodes.IoRead, "project file path contains a NUL character");

        byte[] bytes;
        try
        {
            // FileShare.ReadWrite: Project Model contract 6.4/9 requires a read path that does not block another reader.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Do not trust stream.Length for pre-allocation: a sparse or fabricated length close to
            // Int32.MaxValue would allocate gigabytes up front. Grow the buffer by CopyTo instead.
            if (stream.CanSeek && stream.Length > int.MaxValue)
                return Fail(ProjectFileErrorCodes.IoRead, "project file is larger than Int32.MaxValue bytes; this reader cannot represent its length");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (FileNotFoundException ex)
        {
            return Fail(ProjectFileErrorCodes.IoRead, "project file not found: " + ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return Fail(ProjectFileErrorCodes.IoRead, "project directory not found: " + ex.Message);
        }
        catch (PathTooLongException ex)
        {
            return Fail(ProjectFileErrorCodes.IoRead, "project file path is too long: " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Fail(ProjectFileErrorCodes.IoLocked, "project file access denied: " + ex.Message);
        }
        catch (SecurityException ex)
        {
            return Fail(ProjectFileErrorCodes.IoLocked, "project file access denied: " + ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Fail(ProjectFileErrorCodes.IoRead, "project file path is invalid: " + ex.Message);
        }
        catch (NotSupportedException ex)
        {
            return Fail(ProjectFileErrorCodes.IoRead, "project file path is not supported: " + ex.Message);
        }
        catch (IOException ex)
        {
            // Sharing violation / the file is held by a writer that did not allow sharing.
            return Fail(ProjectFileErrorCodes.IoLocked, "project file is locked or unreadable: " + ex.Message);
        }

        var decoded = Decode(bytes);
        return new ProjectTextReadResult
        {
            Ok = decoded.Ok,
            Text = decoded.Text,
            WasEmptyFile = decoded.WasEmptyFile,
            ByteLength = bytes.Length,
            ErrorCode = decoded.ErrorCode,
            ErrorMessage = decoded.ErrorMessage,
            ErrorByteOffset = decoded.ErrorByteOffset,
        };
    }

    /// <summary>Decode project file bytes. Pure function (useful for tests and for a future in-memory caller).</summary>
    public static ProjectTextReadResult Decode(byte[]? bytes)
    {
        if (bytes is null) return Fail(ProjectFileErrorCodes.IoRead, "byte input is null");

        // UTF-16 BOM must never be mistaken for a valid UTF-8 file. Report it explicitly so the caller
        // can tell "written by an editor in UTF-16" apart from arbitrary garbage.
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            var encodingName = bytes[0] == 0xFF ? "UTF-16 LE" : "UTF-16 BE";
            return Fail(ProjectFileErrorCodes.Encoding,
                encodingName + " byte order mark detected; project files must be UTF-8 without BOM", 0);
        }

        var offset = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            offset = 3;   // strip exactly one leading UTF-8 BOM

        if (bytes.Length == 0)
            return new ProjectTextReadResult { Ok = true, Text = string.Empty, WasEmptyFile = true, ByteLength = 0 };

        if (offset == 3 && bytes.Length == 3)
            return Fail(ProjectFileErrorCodes.BomOnly, "file contains only a UTF-8 BOM (no JSON text)", 0);

        var span = new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset);
        if (!TryValidateUtf8(span, out var badRelative, out var truncated))
        {
            var absolute = offset + badRelative;
            return Fail(ProjectFileErrorCodes.Encoding,
                (truncated ? "file ends inside a UTF-8 sequence" : "file is not valid UTF-8")
                + " (first invalid byte at offset " + absolute.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
                absolute);
        }

        return new ProjectTextReadResult
        {
            Ok = true,
            Text = Encoding.UTF8.GetString(span),
            WasEmptyFile = false,
            ByteLength = bytes.Length,
        };
    }

    /// <summary>Strict UTF-8 validation (rejects overlongs, surrogates and code points beyond U+10FFFF).</summary>
    public static bool TryValidateUtf8(ReadOnlySpan<byte> bytes, out int badOffset)
        => TryValidateUtf8(bytes, out badOffset, out _);

    /// <summary>Strict UTF-8 validation with a flag for a sequence truncated by the end of the input.</summary>
    /// <remarks>
    /// Offset contract: invalid lead byte and overlong/surrogate/out-of-range sequences report the lead byte;
    /// an invalid continuation byte reports that continuation byte itself; a truncated sequence reports the
    /// lead byte (the start of the incomplete sequence).
    /// </remarks>
    public static bool TryValidateUtf8(ReadOnlySpan<byte> bytes, out int badOffset, out bool truncated)
    {
        badOffset = -1;
        truncated = false;
        var i = 0;
        while (i < bytes.Length)
        {
            var b = bytes[i];
            if (b <= 0x7F) { i++; continue; }

            int need;
            int cp;
            if (b >= 0xC2 && b <= 0xDF) { need = 1; cp = b & 0x1F; }
            else if (b >= 0xE0 && b <= 0xEF) { need = 2; cp = b & 0x0F; }
            else if (b >= 0xF0 && b <= 0xF4) { need = 3; cp = b & 0x07; }
            else { badOffset = i; return false; }   // 0x80-0xC1 and 0xF5-0xFF are never valid lead bytes

            if (i + need >= bytes.Length) { badOffset = i; truncated = true; return false; }   // truncated sequence

            for (var k = 1; k <= need; k++)
            {
                var c = bytes[i + k];
                if ((c & 0xC0) != 0x80) { badOffset = i + k; return false; }   // report the offending continuation byte
                cp = (cp << 6) | (c & 0x3F);
            }

            if (need == 2 && (cp < 0x800 || (cp >= 0xD800 && cp <= 0xDFFF))) { badOffset = i; return false; }  // overlong / surrogate
            if (need == 3 && (cp < 0x10000 || cp > 0x10FFFF)) { badOffset = i; return false; }                  // overlong / out of range

            i += need + 1;
        }
        return true;
    }

    private static ProjectTextReadResult Fail(string code, string message, int byteOffset = -1) => new()
    {
        Ok = false,
        Text = null,
        ErrorCode = code,
        ErrorMessage = message,
        ErrorByteOffset = byteOffset,
    };
}
