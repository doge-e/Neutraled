// Neutraled.Builder.ProjectPathValidation - project path rules (Task121 slice, P2-R9).
//
// Contract: docs/contracts/PROJECT_MODEL.md 6.1 (allowed shapes), 6.2 (lexical / final / real path),
// 6.3 (text-level .. rejection). This file is the real implementation of those rules for the loader
// slice; it does NOT implement dataSource probing, locks or write-back.
//
// Two layers, kept separate on purpose:
//   * TEXT rules: format-only checks on the raw string (UNC/device prefix, drive-relative, ".." segment,
//     role-specific absolute/relative policy). No file system access; never used as a security decision;
//   * REAL rules: resolve the path on the file system (per-segment reparse-point resolution), then require
//     relative paths and mods[].path to stay inside the project root. Access failures are UNREADABLE, never
//     "safe". The lexical normalization key of contract 6.2.1 is a candidate de-duplication key only and is
//     NOT used here as a replacement for the real-path containment check.
//
// Deliberately not decided here: symlink/junction policy beyond the contract rules (absolute gameRoot/dataWin
// may be a reparse point and only get nls-proj-path-reparse info), cross-volume behavior, case-sensitive
// file systems, and dataSource probing. Those stay Proposed in PROJECT_MODEL_DECISIONS.md.

using System.Globalization;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Role of a path inside project.json; the rules differ per role.</summary>
public enum ProjectPathRole
{
    /// <summary>dataSource.gameRoot: absolute paths may live outside the project root.</summary>
    GameRoot,
    /// <summary>dataSource.dataWin: like GameRoot, but the target must be an existing file.</summary>
    DataWin,
    /// <summary>mods[].path: must be a relative path inside the project root.</summary>
    ModPath,
}

/// <summary>One path issue. Codes are the nls-proj-path-* codes of PROJECT_MODEL.md 7.2.</summary>
public sealed class ProjectPathIssue
{
    public required string Pointer { get; init; }
    public required string Code { get; init; }
    public required string Severity { get; init; }
    public required string Message { get; init; }

    /// <summary>Lexically normalized path (forward slashes), when text rules passed.</summary>
    public string? Normalized { get; init; }

    /// <summary>Real (reparse-resolved) absolute path, when real rules ran.</summary>
    public string? Resolved { get; init; }

    /// <summary>True when the issue makes the file unloadable (exit 3).</summary>
    public bool Fatal { get; init; }
}

/// <summary>Result of validating every path declared by a structurally valid project document.</summary>
public sealed class ProjectPathCheckResult
{
    /// <summary>True when no issue has severity "error".</summary>
    public bool Ok { get; init; }
    public IReadOnlyList<ProjectPathIssue> Issues { get; init; } = Array.Empty<ProjectPathIssue>();

    /// <summary>Number of declared paths that were checked (text and, when possible, real rules).</summary>
    public int Checked { get; init; }

    /// <summary>Number of declared paths skipped because the project root itself is unusable.</summary>
    public int Skipped { get; init; }
}

/// <summary>Real implementation of PROJECT_MODEL.md 6.1-6.3 for the loader slice.</summary>
public static class ProjectPathValidation
{
    private const int MaxReparseDepth = 40;

    /// <summary>Validate all paths of a project document. Never throws for malformed input.</summary>
    public static ProjectPathCheckResult Validate(JsonObject? root, string? projectRootPath)
    {
        var issues = new List<ProjectPathIssue>();
        if (root is null)
            return new ProjectPathCheckResult { Ok = true };

        var declared = CollectDeclaredPaths(root);
        if (declared.Count == 0)
            return new ProjectPathCheckResult { Ok = true };

        if (string.IsNullOrWhiteSpace(projectRootPath))
        {
            issues.Add(new ProjectPathIssue
            {
                Pointer = string.Empty,
                Code = "nls-proj-path-missing",
                Severity = "error",
                Message = "project root path is required to validate project paths",
                Fatal = true,
            });
            return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
        }

        string rootReal;
        try
        {
            var rootFull = Path.GetFullPath(projectRootPath);
            if (!Directory.Exists(rootFull))
            {
                issues.Add(new ProjectPathIssue
                {
                    Pointer = string.Empty,
                    Code = "nls-proj-path-missing",
                    Severity = "error",
                    Message = "project root directory does not exist",
                    Fatal = true,
                });
                return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
            }

            if (!TryResolveReal(rootFull, out rootReal, out var rootCode, out var rootMessage))
            {
                issues.Add(new ProjectPathIssue
                {
                    Pointer = string.Empty,
                    Code = rootCode,
                    Severity = "error",
                    Message = "project root cannot be resolved: " + rootMessage,
                    Fatal = true,
                });
                return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new ProjectPathIssue
            {
                Pointer = string.Empty,
                Code = "nls-proj-path-invalid",
                Severity = "error",
                Message = "project root path is invalid: " + ex.Message,
                Fatal = true,
            });
            return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
        }

        var checkedCount = 0;
        foreach (var entry in declared)
        {
            checkedCount++;
            ValidateOne(entry.Pointer, entry.Role, entry.Raw, rootReal, issues);
        }

        // One issue per (pointer, code): the real-path walk can report the same pointer twice when several
        // rules fail for the same declaration. Errors are kept ahead of informational notes.
        var deduped = new List<ProjectPathIssue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var issue in issues.OrderByDescending(i => i.Severity == "error"))
        {
            if (seen.Add(issue.Pointer + "\u0000" + issue.Code)) deduped.Add(issue);
        }

        var ok = !deduped.Any(i => i.Severity == "error");
        return new ProjectPathCheckResult { Ok = ok, Issues = deduped, Checked = checkedCount };
    }

    private static void ValidateOne(string pointer, ProjectPathRole role, string raw, string rootReal, List<ProjectPathIssue> issues)
    {
        if (!TryNormalizeText(raw, role, out var normalized, out var textCode, out var textMessage))
        {
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = textCode, Severity = "error", Message = textMessage });
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(IsAbsolute(normalized) ? normalized : Path.Combine(rootReal, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-invalid", Severity = "error", Message = "path cannot be resolved: " + ex.Message, Normalized = normalized });
            return;
        }

        // mods[].path and every relative path must stay inside the project root, measured on the REAL path.
        var mustBeInside = role == ProjectPathRole.ModPath || !IsAbsolute(normalized);

        if (!TryResolveReal(full, out var real, out var code, out var message))
        {
            if (role == ProjectPathRole.ModPath && code == "nls-proj-path-missing")
            {
                // A declared mod may be absent from this machine; that is not a path-safety failure. The
                // existence policy for mods[].path is still Proposed, so only report it as info. Text rules
                // already rejected absolute paths and ".." segments, so an absent mod cannot escape the root.
                issues.Add(new ProjectPathIssue
                {
                    Pointer = pointer,
                    Code = code,
                    Severity = "info",
                    Message = "mods[].path does not exist on this machine; existence is not required by this slice",
                    Normalized = normalized,
                    Resolved = full,
                });
                return;
            }

            // Missing/unreadable targets are failures, never "safe": a path that cannot be verified is not accepted.
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = code, Severity = "error", Message = message, Normalized = normalized, Resolved = full });
            return;
        }

        if (mustBeInside && !IsWithin(real, rootReal))
        {
            issues.Add(new ProjectPathIssue
            {
                Pointer = pointer,
                Code = "nls-proj-path-escape",
                Severity = "error",
                Message = "resolved path escapes the project root",
                Normalized = normalized,
                Resolved = real,
            });
            return;
        }

        if (role == ProjectPathRole.DataWin && Directory.Exists(real))
        {
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-not-file", Severity = "error", Message = "dataWin must point to a file, not a directory", Normalized = normalized, Resolved = real });
            return;
        }

        if (!string.Equals(real, full, StringComparison.OrdinalIgnoreCase))
        {
            // A reparse point was followed. Absolute gameRoot/dataWin are allowed to be one (info); relative
            // paths and mods are already covered by the containment check above.
            issues.Add(new ProjectPathIssue
            {
                Pointer = pointer,
                Code = "nls-proj-path-reparse",
                Severity = "info",
                Message = "path resolves through a reparse point (junction/symlink); containment was checked on the real path",
                Normalized = normalized,
                Resolved = real,
            });
        }
    }

    private static List<(string Pointer, ProjectPathRole Role, string Raw)> CollectDeclaredPaths(JsonObject root)
    {
        var list = new List<(string, ProjectPathRole, string)>();
        if (root["dataSource"] is JsonObject ds)
        {
            AddIfString(ds, "gameRoot", "/dataSource/gameRoot", ProjectPathRole.GameRoot, list);
            AddIfString(ds, "dataWin", "/dataSource/dataWin", ProjectPathRole.DataWin, list);
        }
        if (root["mods"] is JsonArray mods)
        {
            for (var i = 0; i < mods.Count; i++)
            {
                if (mods[i] is not JsonObject mod) continue;
                var raw = mod["path"] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String
                    ? v.GetValue<string>()
                    : null;
                if (raw is not null)
                    list.Add(("/mods/" + i.ToString(CultureInfo.InvariantCulture) + "/path", ProjectPathRole.ModPath, raw));
            }
        }
        return list;
    }

    private static void AddIfString(JsonObject parent, string name, string pointer, ProjectPathRole role, List<(string, ProjectPathRole, string)> list)
    {
        if (parent[name] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String)
            list.Add((pointer, role, v.GetValue<string>()));
    }

    /// <summary>Text-level rules (PROJECT_MODEL.md 6.1-6.3). No file system access.</summary>
    public static bool TryNormalizeText(string? raw, ProjectPathRole role, out string normalized, out string code, out string message)
    {
        normalized = string.Empty;
        code = "nls-proj-path-invalid";
        if (string.IsNullOrWhiteSpace(raw))
        {
            message = "path is empty";
            return false;
        }

        var text = raw.Trim();
        if (text.Any(char.IsControl))
        {
            message = "path contains a control character";
            return false;
        }

        // Contract 6.1: UNC prefixes (\\server\share) and device prefixes (\\?\, \\.\) are rejected for every role.
        if (text.StartsWith("\\\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            message = "UNC/device path prefixes are not allowed";
            return false;
        }

        var slash = text.Replace('\\', '/');
        var segments = slash.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment == "..")
            {
                message = "parent-directory ('..') segments are rejected at the text level";
                return false;
            }
        }

        // Drive-relative forms (C:foo without a separator) are never accepted, for any role. This is
        // checked before the mods absolute rule so that "C:foo" reports the specific drive-relative
        // code instead of the generic absolute one (contract 6.2 / 7.2).
        if (IsDrivePrefixed(slash) && slash.Length > 2 && slash[2] != '/')
        {
            message = "drive-relative paths (C:foo) are not allowed";
            code = "nls-proj-path-drive-relative";
            return false;
        }

        // Contract 6.1: mods[].path must be relative; a drive prefix (C:) is absolute.
        if (role == ProjectPathRole.ModPath && (IsDrivePrefixed(slash) || slash.StartsWith("/", StringComparison.Ordinal)))
        {
            message = "mods[].path must be relative to the project root";
            code = "nls-proj-mod-path-absolute";
            return false;
        }

        if (!TryNormalizeLexical(slash, out normalized))
        {
            message = "path could not be normalized";
            return false;
        }

        message = string.Empty;
        return true;
    }

    /// <summary>Lexical normalization key (contract 6.2.1): separators, duplicate separators, "." segments, trailing separator.</summary>
    public static bool TryNormalizeLexical(string path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var text = path.Replace('\\', '/');
        var drive = string.Empty;
        if (IsDrivePrefixed(text))
        {
            drive = text.Substring(0, 2).ToUpperInvariant() + "/";
            text = text.Substring(2);
        }

        var absolute = text.StartsWith("/", StringComparison.Ordinal);
        var parts = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            parts.Add(segment);
        }

        var body = string.Join("/", parts);
        if (drive.Length > 0)
            normalized = drive + body;
        else if (absolute)
            normalized = "/" + body;
        else
            normalized = body;

        return normalized.Length > 0;
    }

    private static bool IsDrivePrefixed(string text)
        => text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':';

    private static bool IsAbsolute(string normalized)
        => normalized.StartsWith("/", StringComparison.Ordinal) || IsDrivePrefixed(normalized);

    private static bool IsWithin(string realPath, string rootReal)
    {
        var root = rootReal.TrimEnd('\\', '/');
        var candidate = realPath.TrimEnd('\\', '/');
        if (candidate.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || candidate.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolve a path to its real (reparse-resolved) form by walking each segment.</summary>
    private static bool TryResolveReal(string fullPath, out string realPath, out string code, out string message)
    {
        realPath = fullPath;
        code = "nls-proj-path-missing";
        message = string.Empty;

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            message = "path has no volume root";
            code = "nls-proj-path-invalid";
            return false;
        }

        var current = root;
        var rest = fullPath.Substring(root.Length);
        var segments = rest.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        var depth = 0;

        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                message = "path does not exist: " + current;
                code = "nls-proj-path-missing";
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                message = "path does not exist: " + current;
                code = "nls-proj-path-missing";
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                message = "path is not accessible: " + current;
                code = "nls-proj-path-unreadable";
                return false;
            }
            catch (IOException ex)
            {
                // "Device not ready" (e.g. a declared path on a drive letter that does not exist on this
                // machine) means the path cannot exist, not that an existing path is unreadable. Only call it
                // unreadable when the volume itself is available.
                var volumeRoot = Path.GetPathRoot(current);
                var volumeAvailable = !string.IsNullOrEmpty(volumeRoot) && Directory.Exists(volumeRoot);
                message = volumeAvailable
                    ? "path could not be inspected: " + ex.Message
                    : "path does not exist (volume is not available): " + current;
                code = volumeAvailable ? "nls-proj-path-unreadable" : "nls-proj-path-missing";
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                depth++;
                if (depth > MaxReparseDepth)
                {
                    message = "too many nested reparse points";
                    code = "nls-proj-path-invalid";
                    return false;
                }

                FileSystemInfo? target;
                try
                {
                    target = File.ResolveLinkTarget(current, returnFinalTarget: true);
                }
                catch (IOException ex)
                {
                    message = "reparse point could not be resolved: " + ex.Message;
                    code = "nls-proj-path-unreadable";
                    return false;
                }

                if (target is null)
                {
                    message = "reparse point has no resolvable target: " + current;
                    code = "nls-proj-path-unreadable";
                    return false;
                }

                current = target.FullName;
            }
        }

        realPath = current;
        return true;
    }
}
