// Neutraled.Builder.ProjectPathValidation - project path rules (Task121 slice, P2-R9; P2-R10 A1-A4).
//
// Contract: docs/contracts/PROJECT_MODEL.md 6.1 (allowed shapes), 6.2 (lexical / final / real path),
// 6.3 (text-level .. rejection), 6.4/6.6 (fatal classification and exit codes). This file is the real
// implementation of those rules for the loader slice; it does NOT implement dataSource probing, locks or
// write-back.
//
// Two layers, kept separate on purpose:
//   * TEXT rules: format-only checks on the raw string (UNC/device prefix, drive-relative, ".." segment,
//     role-specific absolute/relative policy). No file system access; never used as a security decision;
//   * REAL rules: resolve the path on the file system (per-segment reparse-point resolution), then require
//     relative paths and mods[].path to stay inside the project root. Access failures are UNREADABLE, never
//     "safe". The lexical normalization key of contract 6.2.1 is a candidate de-duplication key only and is
//     NOT used here as a replacement for the real-path containment check.
//
// P2-R10 changes (all still Proposed, no contract is frozen):
//   * A1: a missing leaf no longer bypasses containment. The resolver reports the deepest existing prefix
//     (already reparse-resolved) and mods[].path must prove that prefix is inside the project root. A parent
//     junction that escapes the root is nls-proj-path-escape even when the final leaf does not exist.
//   * A2: gameRoot must be an existing, accessible directory; dataWin must be an existing, readable regular
//     file. Existence is never inferred from the suffix, File.Exists or Directory.Exists alone.
//   * A3: every path error that contract 6.4 classifies as "cannot load" carries Fatal=true, so the merged
//     ProjectContext exit code is 3. Exit code 2 stays for loadable documents with non-fatal errors
//     (nls-proj-schema-violation).
//   * A4: containment compares paths with the host file-system semantics. On Windows the default Win32
//     comparison is case-insensitive; a directory that opted into per-directory case sensitivity
//     (FILE_CS_FLAG_CASE_SENSITIVE_DIR via GetFileInformationByHandleEx(FileCaseSensitiveInfo)) is
//     compared with Ordinal. The volume-level FILE_CASE_SENSITIVE_SEARCH flag is NOT used: NTFS reports it
//     even though Win32 path comparison stays case-insensitive. When the directory attribute cannot be read
//     the Windows default (OrdinalIgnoreCase) applies and that limit is recorded in the contract. Non-Windows
//     uses Ordinal (Linux semantics). Per-file case sensitivity and non-Windows case-fold tables are NOT
//     modelled.
//
// Deliberately not decided here: symlink/junction policy beyond the contract rules (absolute gameRoot/dataWin
// may be a reparse point and only get nls-proj-path-reparse info), cross-volume behavior, dataSource probing,
// locks, write-back. Those stay Proposed in PROJECT_MODEL_DECISIONS.md.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Role of a path inside project.json; the rules differ per role.</summary>
public enum ProjectPathRole
{
    /// <summary>dataSource.gameRoot: absolute paths may live outside the project root.</summary>
    GameRoot,
    /// <summary>dataSource.dataWin: like GameRoot, but the target must be an existing readable file.</summary>
    DataWin,
    /// <summary>mods[].path: must be a relative path inside the project root.</summary>
    ModPath,
}

/// <summary>String comparison used for path containment; chosen from the host file system, not guessed per call.</summary>
public enum ProjectPathComparison
{
    /// <summary>Case-sensitive comparison (POSIX file systems, or a Windows volume with case-sensitive names).</summary>
    Ordinal,
    /// <summary>Case-insensitive comparison (the Windows default).</summary>
    OrdinalIgnoreCase,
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

    /// <summary>Real (reparse-resolved) absolute path, when real rules ran; for a missing target this is the deepest resolved prefix.</summary>
    public string? Resolved { get; init; }

    /// <summary>True when the issue makes the file unloadable (exit 3, contract 6.4/7.3).</summary>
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
        ProjectPathComparison comparison;
        try
        {
            var rootFull = Path.GetFullPath(projectRootPath);
            var rootResolution = ResolveReal(rootFull);
            if (rootResolution.Status != RealPathStatus.Resolved)
            {
                issues.Add(new ProjectPathIssue
                {
                    Pointer = string.Empty,
                    Code = rootResolution.Code,
                    Severity = "error",
                    Message = "project root cannot be resolved: " + rootResolution.Message,
                    Fatal = true,
                });
                return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
            }

            if (!IsDirectory(rootResolution.Attributes))
            {
                issues.Add(new ProjectPathIssue
                {
                    Pointer = string.Empty,
                    Code = "nls-proj-path-not-directory",
                    Severity = "error",
                    Message = "project root is not a directory: " + rootFull,
                    Fatal = true,
                });
                return new ProjectPathCheckResult { Ok = false, Issues = issues, Checked = 0, Skipped = declared.Count };
            }

            rootReal = rootResolution.RealPath;
            comparison = ComparisonForProjectRoot(rootReal);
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
            ValidateOne(entry.Pointer, entry.Role, entry.Raw, rootReal, comparison, issues);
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

    private static void ValidateOne(string pointer, ProjectPathRole role, string raw, string rootReal, ProjectPathComparison comparison, List<ProjectPathIssue> issues)
    {
        if (!TryNormalizeText(raw, role, out var normalized, out var textCode, out var textMessage))
        {
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = textCode, Severity = "error", Message = textMessage, Fatal = true });
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(IsAbsolute(normalized) ? normalized : Path.Combine(rootReal, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-invalid", Severity = "error", Message = "path cannot be resolved: " + ex.Message, Normalized = normalized, Fatal = true });
            return;
        }

        // mods[].path and every relative path must stay inside the project root, measured on the REAL path.
        var mustBeInside = role == ProjectPathRole.ModPath || !IsAbsolute(normalized);

        // Contract 6.6: a declared absolute path is allowed but reported as an informational portability risk.
        if (IsAbsolute(normalized))
        {
            issues.Add(new ProjectPathIssue
            {
                Pointer = pointer,
                Code = "nls-proj-path-absolute",
                Severity = "info",
                Message = "declared path is absolute (portabilityRisk); absolute gameRoot/dataWin are allowed outside the project root",
                Normalized = normalized,
            });
        }

        var resolution = ResolveReal(full);
        switch (resolution.Status)
        {
            case RealPathStatus.Resolved:
                ValidateResolved(pointer, role, normalized, full, resolution, rootReal, comparison, mustBeInside, issues);
                return;

            case RealPathStatus.Missing:
                // A1: the leaf does not exist. mods[].path does not require existence, but its deepest resolved
                // ancestor must still be inside the project root: a parent junction that escapes the root stays
                // nls-proj-path-escape, and "cannot verify" is never treated as "safe".
                if (role == ProjectPathRole.ModPath)
                {
                    if (mustBeInside && !IsWithin(resolution.RealPath, rootReal, comparison))
                    {
                        issues.Add(new ProjectPathIssue
                        {
                            Pointer = pointer,
                            Code = "nls-proj-path-escape",
                            Severity = "error",
                            Message = "the deepest resolved ancestor of the missing mod path escapes the project root: " + resolution.RealPath,
                            Normalized = normalized,
                            Resolved = resolution.RealPath,
                            Fatal = true,
                        });
                        return;
                    }

                    issues.Add(new ProjectPathIssue
                    {
                        Pointer = pointer,
                        Code = resolution.Code,
                        Severity = "info",
                        Message = "mods[].path does not exist on this machine; existence is not required by this slice, and its resolved ancestor is inside the project root",
                        Normalized = normalized,
                        Resolved = resolution.RealPath,
                    });
                    return;
                }

                // gameRoot/dataWin: a missing target is a load failure (contract 6.4).
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = resolution.Code, Severity = "error", Message = resolution.Message, Normalized = normalized, Resolved = resolution.RealPath, Fatal = true });
                return;

            case RealPathStatus.ParentNotDirectory:
                // P3-R1: the target walks through an existing regular file. That is not a "missing leaf" for any
                // role - the path can never resolve - so it is a fatal path error (contract 6.2.2 rule 6, 7.2).
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = resolution.Code, Severity = "error", Message = resolution.Message, Normalized = normalized, Resolved = resolution.RealPath, Fatal = true });
                return;

            case RealPathStatus.Unreadable:
            case RealPathStatus.Invalid:
            default:
                // Access failures and unresolvable reparse points are failures for every role, never "safe".
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = resolution.Code, Severity = "error", Message = resolution.Message, Normalized = normalized, Resolved = resolution.RealPath, Fatal = true });
                return;
        }
    }

    private static void ValidateResolved(
        string pointer,
        ProjectPathRole role,
        string normalized,
        string full,
        RealPathResolution resolution,
        string rootReal,
        ProjectPathComparison comparison,
        bool mustBeInside,
        List<ProjectPathIssue> issues)
    {
        var real = resolution.RealPath;

        if (mustBeInside && !IsWithin(real, rootReal, comparison))
        {
            issues.Add(new ProjectPathIssue
            {
                Pointer = pointer,
                Code = "nls-proj-path-escape",
                Severity = "error",
                Message = "resolved path escapes the project root",
                Normalized = normalized,
                Resolved = real,
                Fatal = true,
            });
            return;
        }

        if (role == ProjectPathRole.GameRoot)
        {
            if (!IsDirectory(resolution.Attributes))
            {
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-not-directory", Severity = "error", Message = "gameRoot must point to a directory, not a file", Normalized = normalized, Resolved = real, Fatal = true });
                return;
            }

            if (!TryEnumerateDirectory(real, out var dirMessage))
            {
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-unreadable", Severity = "error", Message = "gameRoot directory is not accessible: " + dirMessage, Normalized = normalized, Resolved = real, Fatal = true });
                return;
            }
        }
        else if (role == ProjectPathRole.DataWin)
        {
            if (IsDirectory(resolution.Attributes))
            {
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-not-file", Severity = "error", Message = "dataWin must point to a file, not a directory", Normalized = normalized, Resolved = real, Fatal = true });
                return;
            }

            if (!TryOpenFileReadOnly(real, out var fileMessage))
            {
                issues.Add(new ProjectPathIssue { Pointer = pointer, Code = "nls-proj-path-unreadable", Severity = "error", Message = "dataWin file is not readable: " + fileMessage, Normalized = normalized, Resolved = real, Fatal = true });
                return;
            }
        }

        // An existing mods[].path may be a directory or a .ntlmod container file; only containment applies here.

        if (!string.Equals(real, full, comparison == ProjectPathComparison.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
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

    /// <summary>
    /// Containment on the REAL path, using the comparison the host file system actually applies to the
    /// project root's volume (contract 6.2). Kept public so the rule is directly testable.
    /// </summary>
    public static bool IsWithin(string realPath, string rootReal)
        => IsWithin(realPath, rootReal, ComparisonForProjectRoot(rootReal));

    /// <summary>Containment with an explicit comparison; separator-boundary aware (a sibling "proj2" is not inside "proj").</summary>
    public static bool IsWithin(string realPath, string rootReal, ProjectPathComparison comparison)
    {
        var cmp = comparison == ProjectPathComparison.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var root = rootReal.TrimEnd('\\', '/');
        var candidate = realPath.TrimEnd('\\', '/');
        if (candidate.Equals(root, cmp)) return true;
        return candidate.StartsWith(root + Path.DirectorySeparatorChar, cmp)
               || candidate.StartsWith(root + Path.AltDirectorySeparatorChar, cmp);
    }

    /// <summary>
    /// Host comparison for a project root. Windows: OrdinalIgnoreCase (the Win32 default) unless the project
    /// root directory itself opted into per-directory case sensitivity, in which case Ordinal. Other platforms:
    /// Ordinal. If the directory attribute cannot be read, Windows falls back to OrdinalIgnoreCase; that limit
    /// is recorded in PROJECT_MODEL.md 6.2 and is not a claim of full cross-platform semantics.
    /// </summary>
    public static ProjectPathComparison ComparisonForProjectRoot(string rootReal)
    {
        if (!OperatingSystem.IsWindows())
            return ProjectPathComparison.Ordinal;

        try
        {
            var caseSensitive = WindowsPathCase.IsCaseSensitiveDirectory(rootReal);
            if (caseSensitive.HasValue)
                return caseSensitive.Value ? ProjectPathComparison.Ordinal : ProjectPathComparison.OrdinalIgnoreCase;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            // fall through to the Windows default
        }

        return ProjectPathComparison.OrdinalIgnoreCase;
    }

    private enum RealPathStatus
    {
        Resolved,
        Missing,
        // P3-R1: the deepest existing prefix is a regular file, so the path can never resolve.
        ParentNotDirectory,
        Unreadable,
        Invalid,
    }

    private sealed class RealPathResolution
    {
        public RealPathStatus Status { get; init; }

        /// <summary>For Resolved: the final real path. For Missing/ParentNotDirectory/Unreadable/Invalid: the deepest prefix that resolved (still reparse-resolved).</summary>
        public string RealPath { get; init; } = string.Empty;
        public FileAttributes Attributes { get; init; }
        public string Code { get; init; } = "nls-proj-path-missing";
        public string Message { get; init; } = string.Empty;
    }

    /// <summary>Resolve a path to its real (reparse-resolved) form by walking each segment; reports the deepest resolved prefix on failure.</summary>
    private static RealPathResolution ResolveReal(string fullPath)
    {
        var volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot))
        {
            return new RealPathResolution { Status = RealPathStatus.Invalid, RealPath = fullPath, Code = "nls-proj-path-invalid", Message = "path has no volume root" };
        }

        var current = volumeRoot;
        var rest = fullPath.Substring(volumeRoot.Length);
        var segments = rest.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        var depth = 0;

        foreach (var segment in segments)
        {
            // P3-R1 (contract 6.2.2 rule 6): a path that walks through an existing regular file can never
            // resolve. Report it as its own stable condition instead of accepting it as a missing leaf.
            if (IsRegularFile(current))
                return ParentNotDirectory(current);

            var next = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(next);
            }
            catch (FileNotFoundException)
            {
                return MissingBelow(current, "path does not exist: " + next);
            }
            catch (DirectoryNotFoundException)
            {
                return MissingBelow(current, "path does not exist: " + next);
            }
            catch (UnauthorizedAccessException)
            {
                return Unreadable(current, "path is not accessible: " + next);
            }
            catch (IOException ex)
            {
                // A path that walks through an existing regular file can surface as a generic IO error on some
                // hosts; it is still "parent is not a directory", never an access failure of the file.
                if (IsRegularFile(current))
                    return ParentNotDirectory(current);

                // "Device not ready" (e.g. a declared path on a drive letter that does not exist on this
                // machine) means the path cannot exist, not that an existing path is unreadable. Only call it
                // unreadable when the volume itself is available.
                var currentVolumeRoot = Path.GetPathRoot(next);
                var volumeAvailable = !string.IsNullOrEmpty(currentVolumeRoot) && Directory.Exists(currentVolumeRoot);
                return volumeAvailable
                    ? Unreadable(current, "path could not be inspected: " + ex.Message)
                    : Missing(current, "path does not exist (volume is not available): " + next);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                depth++;
                if (depth > MaxReparseDepth)
                {
                    return new RealPathResolution { Status = RealPathStatus.Invalid, RealPath = current, Code = "nls-proj-path-invalid", Message = "too many nested reparse points" };
                }

                FileSystemInfo? target;
                try
                {
                    target = File.ResolveLinkTarget(next, returnFinalTarget: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Unreadable(current, "reparse point could not be resolved: " + ex.Message);
                }

                if (target is null)
                {
                    return Unreadable(current, "reparse point has no resolvable target: " + next);
                }

                current = target.FullName;
            }
            else
            {
                current = next;
            }
        }

        FileAttributes finalAttributes;
        try
        {
            finalAttributes = File.GetAttributes(current);
        }
        catch (FileNotFoundException)
        {
            return Missing(current, "path does not exist: " + current);
        }
        catch (DirectoryNotFoundException)
        {
            return Missing(current, "path does not exist: " + current);
        }
        catch (UnauthorizedAccessException)
        {
            return Unreadable(current, "path is not accessible: " + current);
        }
        catch (IOException ex)
        {
            return Unreadable(current, "path could not be inspected: " + ex.Message);
        }

        return new RealPathResolution { Status = RealPathStatus.Resolved, RealPath = current, Attributes = finalAttributes };
    }

    private static RealPathResolution Missing(string prefix, string message)
        => new() { Status = RealPathStatus.Missing, RealPath = prefix, Code = "nls-proj-path-missing", Message = message };

    /// <summary>
    /// A leaf (or a segment) does not exist. Its deepest existing prefix must itself be a directory: a path that
    /// walks through a regular file is not a "missing leaf" - it can never resolve - so it is reported as its own
    /// condition (P3-R1, contract 6.2.2 rule 6). Inspection failures cannot establish absence.
    /// </summary>
    private static RealPathResolution MissingBelow(string prefix, string message)
    {
        try
        {
            return (File.GetAttributes(prefix) & FileAttributes.Directory) == 0
                ? ParentNotDirectory(prefix) : Missing(prefix, message);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            return Missing(prefix, message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Unreadable(prefix, "cannot verify the deepest parent: " + e.GetType().Name);
        }
    }

    private static RealPathResolution ParentNotDirectory(string prefix)
        => new()
        {
            Status = RealPathStatus.ParentNotDirectory,
            RealPath = prefix,
            Code = "nls-proj-path-parent-not-directory",
            Message = "the deepest existing ancestor is a regular file, not a directory: " + prefix,
        };

    private static bool IsRegularFile(string path)
        => !Directory.Exists(path) && File.Exists(path);

    private static RealPathResolution Unreadable(string prefix, string message)
        => new() { Status = RealPathStatus.Unreadable, RealPath = prefix, Code = "nls-proj-path-unreadable", Message = message };

    private static bool IsDirectory(FileAttributes attributes)
        => (attributes & FileAttributes.Directory) != 0;

    private static bool TryEnumerateDirectory(string path, out string message)
    {
        try
        {
            using var enumerator = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            _ = enumerator.MoveNext();
            message = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            message = ex.Message;
            return false;
        }
    }

    private static bool TryOpenFileReadOnly(string path, out string message)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            message = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            message = ex.Message;
            return false;
        }
    }

    /// <summary>Reads the per-directory case-sensitivity attribute; null when the platform or API cannot answer.</summary>
    private static class WindowsPathCase
    {
        private const uint FileShareAll = 0x00000007;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const int FileCaseSensitiveInfo = 23;
        private const uint FileCsFlagCaseSensitiveDir = 0x00000001;
        private const uint CaseSensitiveInfoSize = 4;
        private static readonly IntPtr InvalidHandleValue = new(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(
            IntPtr hFile,
            int fileInformationClass,
            out uint lpFileInformation,
            uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static bool? IsCaseSensitiveDirectory(string directoryPath)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var handle = IntPtr.Zero;
            try
            {
                // Desired access 0 = query attributes only; FILE_FLAG_BACKUP_SEMANTICS is required to open a directory.
                handle = CreateFileW(directoryPath, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
                if (handle == IntPtr.Zero || handle == InvalidHandleValue) return null;
                if (!GetFileInformationByHandleEx(handle, FileCaseSensitiveInfo, out var info, CaseSensitiveInfoSize)) return null;
                return (info & FileCsFlagCaseSensitiveDir) != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
            finally
            {
                if (handle != IntPtr.Zero && handle != InvalidHandleValue) CloseHandle(handle);
            }
        }
    }
}
