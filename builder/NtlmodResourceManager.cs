// Neutraled.Builder.NtlmodResourceManager - Task144 workspace resource manager and rebuildable
// resource index (P3-R5).
//
// Status: Proposed - Not Approved - Not Frozen.
//
// What this layer owns:
//   * a deterministic, rebuildable index of every file and directory under <workspace>/mods/*, plus the
//     declaration view derived from each mod's ntlmod.json;
//   * a cache file at <workspace>/.ntl/cache/resource-index.json that is nothing but a cache: the disk and
//     the manifests are the source of truth, so a missing, corrupt, version-mismatched, foreign-root or
//     content-stale cache is rebuilt and the rebuild is reported;
//   * bounded writes that stay inside one mod directory and never follow a reparse point: lexical
//     containment, explicit existence semantics, a same-directory temporary file created with
//     FileMode.CreateNew, flushed to disk, length-checked and published without clobbering the target;
//   * the manifest is never edited here: deleting or moving a declared resource only raises
//     RES-MANIFEST-UPDATE-REQUIRED.
//
// Rules of the index file: fixed key order, LF line endings, no BOM, records sorted ordinal by path and
// diagnostics sorted by (path, code, mod id, message), atomic publish through a temporary file in the same
// directory. Two scans of the same tree therefore produce byte-identical text.
//
// The shared data model (diagnostic identity, layout names, mod/resource views, path helpers) lives in
// NtlmodWorkspaceModel.cs and is read-only for this task. The index type itself plus the operation and
// metadata result types are Task144-owned because the shared model does not declare them; this is reported
// in the task summary instead of extending the shared file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>
/// Deterministic, rebuildable view over a workspace tree plus the manifest declarations of every mod.
/// The index is a snapshot: queries answer from it, never from a second file-system walk.
/// </summary>
public sealed class NtlmodWorkspaceResourceIndex
{
    public string RootPath { get; init; } = "";

    public int SchemaVersion { get; init; } = NtlmodResourceManager.IndexSchemaVersion;

    /// <summary>Records sorted ordinal by <see cref="NtlmodWorkspaceResourceRecord.Path"/> (then kind).</summary>
    public IReadOnlyList<NtlmodWorkspaceResourceRecord> Records { get; init; } = Array.Empty<NtlmodWorkspaceResourceRecord>();

    /// <summary>Deterministic diagnostics of the scan that produced this index, plus load/rebuild notices.</summary>
    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceDiagnostic>();

    /// <summary>Last-write ticks captured for every record; the staleness check compares these values.</summary>
    public IReadOnlyDictionary<string, long> LastWriteUtcTicks { get; init; } = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the cache file disagreed with the tree and the index returned here was rebuilt.</summary>
    public bool CacheStale { get; init; }

    /// <summary>Number of records that differed between the cache file and the tree.</summary>
    public int StaleCount { get; init; }

    public int Count => Records.Count;

    public int FileCount
    {
        get
        {
            var count = 0;
            foreach (var record in Records) if (record.Kind == NtlmodResourceKind.File) count++;
            return count;
        }
    }

    public int DirectoryCount
    {
        get
        {
            var count = 0;
            foreach (var record in Records) if (record.Kind == NtlmodResourceKind.Directory) count++;
            return count;
        }
    }

    public int DeclaredCount
    {
        get
        {
            var count = 0;
            foreach (var record in Records) if (record.DeclaredByManifest) count++;
            return count;
        }
    }

    public int MissingCount
    {
        get
        {
            var count = 0;
            foreach (var record in Records) if (record.Kind == NtlmodResourceKind.Missing) count++;
            return count;
        }
    }

    public int ErrorCount => CountSeverity(NtlmodWorkspaceSeverity.Error);

    public int WarningCount => CountSeverity(NtlmodWorkspaceSeverity.Warning);

    private int CountSeverity(NtlmodWorkspaceSeverity severity)
    {
        var count = 0;
        foreach (var diagnostic in Diagnostics) if (diagnostic.Severity == severity) count++;
        return count;
    }

    /// <summary>Workspace-relative lookup with Windows case semantics; null when the path is not indexed.</summary>
    public NtlmodWorkspaceResourceRecord? Find(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return null;
        var normalized = relativePath!.Replace('\\', '/');
        foreach (var record in Records)
        {
            if (string.Equals(record.Path, normalized, StringComparison.OrdinalIgnoreCase)) return record;
        }
        return null;
    }

    public bool TryFind(string? relativePath, out NtlmodWorkspaceResourceRecord? record)
    {
        record = Find(relativePath);
        return record is not null;
    }

    /// <summary>
    /// Deterministic JSON text of this index: fixed key order, LF only, no BOM, records and diagnostics
    /// already sorted. Scanning the same tree twice yields the same text.
    /// </summary>
    public string ToJson()
    {
        var builder = new StringBuilder(4096 + Records.Count * 192);
        builder.Append("{\n");
        builder.Append("  \"schemaVersion\": ").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append(",\n");
        builder.Append("  \"root\": ").Append(Quote(RootPath)).Append(",\n");
        builder.Append("  \"cacheStale\": ").Append(CacheStale ? "true" : "false").Append(",\n");
        builder.Append("  \"staleCount\": ").Append(StaleCount.ToString(CultureInfo.InvariantCulture)).Append(",\n");

        builder.Append("  \"records\": [");
        if (Records.Count == 0)
        {
            builder.Append("],\n");
        }
        else
        {
            builder.Append('\n');
            for (var i = 0; i < Records.Count; i++)
            {
                var record = Records[i];
                LastWriteUtcTicks.TryGetValue(record.Path, out var ticks);
                builder.Append("    {\"path\": ").Append(Quote(record.Path))
                    .Append(", \"kind\": ").Append(Quote(KindName(record.Kind)))
                    .Append(", \"length\": ").Append(record.Length.ToString(CultureInfo.InvariantCulture))
                    .Append(", \"lastWriteUtcTicks\": ").Append(ticks.ToString(CultureInfo.InvariantCulture))
                    .Append(", \"declared\": ").Append(record.DeclaredByManifest ? "true" : "false")
                    .Append(", \"caseOnlyMatch\": ").Append(record.CaseOnlyMatch ? "true" : "false")
                    .Append(", \"cacheStale\": ").Append(record.CacheStale ? "true" : "false")
                    .Append(", \"sha256\": ").Append(record.Sha256 is null ? "null" : Quote(record.Sha256))
                    .Append('}')
                    .Append(i == Records.Count - 1 ? '\n' : ',');
                if (i != Records.Count - 1) builder.Append('\n');
            }
            builder.Append("  ],\n");
        }

        builder.Append("  \"diagnostics\": [");
        if (Diagnostics.Count == 0)
        {
            builder.Append("]\n");
        }
        else
        {
            builder.Append('\n');
            for (var i = 0; i < Diagnostics.Count; i++)
            {
                var diagnostic = Diagnostics[i];
                builder.Append("    {\"code\": ").Append(Quote(diagnostic.Code))
                    .Append(", \"severity\": ").Append(Quote(SeverityName(diagnostic.Severity)))
                    .Append(", \"path\": ").Append(diagnostic.Path is null ? "null" : Quote(diagnostic.Path))
                    .Append(", \"modId\": ").Append(diagnostic.ModId is null ? "null" : Quote(diagnostic.ModId))
                    .Append(", \"message\": ").Append(Quote(diagnostic.Message))
                    .Append(", \"fatal\": ").Append(diagnostic.Fatal ? "true" : "false")
                    .Append('}')
                    .Append(i == Diagnostics.Count - 1 ? '\n' : ',');
                if (i != Diagnostics.Count - 1) builder.Append('\n');
            }
            builder.Append("  ]\n");
        }

        builder.Append("}\n");
        return builder.ToString();
    }

    /// <summary>
    /// Strict parser for the cache file. Duplicate keys, a BOM, unknown shapes or wrong value types are
    /// reported as an error (the caller treats that as RES-INDEX-CORRUPT and rebuilds). Unknown *extra*
    /// object members are ignored so a newer writer stays readable.
    /// </summary>
    internal static NtlmodWorkspaceResourceIndex? Parse(string? json, out string? error)
    {
        error = null;
        var read = JsonText.Read(json);
        if (!read.Ok)
        {
            error = "resource index is not valid JSON (" + (read.ErrorCode ?? "unknown") +
                    (read.ErrorLine > 0 ? " at line " + read.ErrorLine.ToString(CultureInfo.InvariantCulture) +
                                          ", column " + read.ErrorColumn.ToString(CultureInfo.InvariantCulture) : "") + "): " +
                    (read.ErrorMessage ?? "syntax error");
            return null;
        }
        if (read.DuplicateKeyPaths.Count > 0)
        {
            error = "resource index contains duplicate object keys";
            return null;
        }
        if (read.Root is not JsonObject root)
        {
            error = "resource index root must be a JSON object";
            return null;
        }
        if (!TryInt(root, "schemaVersion", out var schemaVersion))
        {
            error = "resource index schemaVersion is missing or not an integer";
            return null;
        }
        if (!TryString(root, "root", out var rootPath) || rootPath.Length == 0)
        {
            error = "resource index root marker is missing or not a usable string";
            return null;
        }
        if (root["records"] is not JsonArray recordArray)
        {
            error = "resource index records must be an array";
            return null;
        }

        var records = new List<NtlmodWorkspaceResourceRecord>(recordArray.Count);
        var ticks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in recordArray)
        {
            if (node is not JsonObject recordObject)
            {
                error = "resource index records must contain objects";
                return null;
            }
            if (!TryString(recordObject, "path", out var path) || path.Length == 0)
            {
                error = "resource index record path is missing or empty";
                return null;
            }
            if (!TryString(recordObject, "kind", out var kindName) || !TryKind(kindName, out var kind))
            {
                error = "resource index record kind is missing or unknown for '" + path + "'";
                return null;
            }
            if (!TryLong(recordObject, "length", out var length) || length < 0)
            {
                error = "resource index record length is missing or negative for '" + path + "'";
                return null;
            }
            if (!TryLong(recordObject, "lastWriteUtcTicks", out var recordTicks) || recordTicks < 0)
            {
                error = "resource index record lastWriteUtcTicks is missing or negative for '" + path + "'";
                return null;
            }
            if (!TryBool(recordObject, "declared", out var declared) ||
                !TryBool(recordObject, "caseOnlyMatch", out var caseOnlyMatch) ||
                !TryBool(recordObject, "cacheStale", out var cacheStale))
            {
                error = "resource index record flags are missing for '" + path + "'";
                return null;
            }
            string? sha256 = null;
            if (recordObject["sha256"] is JsonValue shaValue && shaValue.GetValueKind() == JsonValueKind.String)
                sha256 = shaValue.GetValue<string>();
            if (!seen.Add(path))
            {
                error = "resource index declares the path '" + path + "' more than once";
                return null;
            }
            records.Add(new NtlmodWorkspaceResourceRecord
            {
                Path = path,
                Kind = kind,
                Length = length,
                DeclaredByManifest = declared,
                CaseOnlyMatch = caseOnlyMatch,
                CacheStale = cacheStale,
                Sha256 = sha256,
            });
            ticks[path] = recordTicks;
        }

        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        if (root["diagnostics"] is JsonArray diagnosticArray)
        {
            foreach (var node in diagnosticArray)
            {
                if (node is not JsonObject diagnosticObject)
                {
                    error = "resource index diagnostics must contain objects";
                    return null;
                }
                if (!TryString(diagnosticObject, "code", out var code) || code.Length == 0)
                {
                    error = "resource index diagnostic code is missing";
                    return null;
                }
                if (!TryString(diagnosticObject, "severity", out var severityName) ||
                    !TrySeverity(severityName, out var severity))
                {
                    error = "resource index diagnostic severity is missing or unknown";
                    return null;
                }
                if (!TryString(diagnosticObject, "message", out var message))
                {
                    error = "resource index diagnostic message is missing";
                    return null;
                }
                string? path = null;
                if (diagnosticObject["path"] is JsonValue pathValue && pathValue.GetValueKind() == JsonValueKind.String)
                    path = pathValue.GetValue<string>();
                string? modId = null;
                if (diagnosticObject["modId"] is JsonValue modValue && modValue.GetValueKind() == JsonValueKind.String)
                    modId = modValue.GetValue<string>();
                var fatal = false;
                if (diagnosticObject["fatal"] is JsonValue fatalValue &&
                    fatalValue.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                    fatal = fatalValue.GetValue<bool>();
                diagnostics.Add(new NtlmodWorkspaceDiagnostic
                {
                    Code = code,
                    Severity = severity,
                    Message = message,
                    Path = path,
                    ModId = modId,
                    Fatal = fatal,
                });
            }
        }
        else if (root["diagnostics"] is not null)
        {
            error = "resource index diagnostics must be an array";
            return null;
        }

        return new NtlmodWorkspaceResourceIndex
        {
            RootPath = rootPath,
            SchemaVersion = schemaVersion,
            Records = records,
            Diagnostics = diagnostics,
            LastWriteUtcTicks = ticks,
        };
    }

    internal static string KindName(NtlmodResourceKind kind) => kind switch
    {
        NtlmodResourceKind.File => "file",
        NtlmodResourceKind.Directory => "directory",
        NtlmodResourceKind.Missing => "missing",
        NtlmodResourceKind.ReparsePoint => "reparse-point",
        NtlmodResourceKind.Conflict => "conflict",
        _ => "unknown",
    };

    internal static bool TryKind(string? text, out NtlmodResourceKind kind)
    {
        kind = NtlmodResourceKind.Missing;
        switch (text)
        {
            case "file": kind = NtlmodResourceKind.File; return true;
            case "directory": kind = NtlmodResourceKind.Directory; return true;
            case "missing": kind = NtlmodResourceKind.Missing; return true;
            case "reparse-point": kind = NtlmodResourceKind.ReparsePoint; return true;
            case "conflict": kind = NtlmodResourceKind.Conflict; return true;
            default: return false;
        }
    }

    internal static string SeverityName(NtlmodWorkspaceSeverity severity) => severity switch
    {
        NtlmodWorkspaceSeverity.Info => "info",
        NtlmodWorkspaceSeverity.Warning => "warning",
        NtlmodWorkspaceSeverity.Error => "error",
        NtlmodWorkspaceSeverity.Fatal => "fatal",
        _ => "error",
    };

    internal static bool TrySeverity(string? text, out NtlmodWorkspaceSeverity severity)
    {
        severity = NtlmodWorkspaceSeverity.Error;
        switch (text)
        {
            case "info": severity = NtlmodWorkspaceSeverity.Info; return true;
            case "warning": severity = NtlmodWorkspaceSeverity.Warning; return true;
            case "error": severity = NtlmodWorkspaceSeverity.Error; return true;
            case "fatal": severity = NtlmodWorkspaceSeverity.Fatal; return true;
            default: return false;
        }
    }

    private static string Quote(string? value)
    {
        if (value is null) return "null";
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20 || c == 0x7F)
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(c);
                    break;
            }
        }
        builder.Append('"');
        return builder.ToString();
    }

    private static bool TryString(JsonObject node, string name, out string value)
    {
        value = "";
        if (node[name] is JsonValue jsonValue && jsonValue.GetValueKind() == JsonValueKind.String)
        {
            value = jsonValue.GetValue<string>();
            return true;
        }
        return false;
    }

    private static bool TryInt(JsonObject node, string name, out int value)
    {
        value = 0;
        return node[name] is JsonValue jsonValue && jsonValue.GetValueKind() == JsonValueKind.Number &&
               int.TryParse(jsonValue.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryLong(JsonObject node, string name, out long value)
    {
        value = 0;
        return node[name] is JsonValue jsonValue && jsonValue.GetValueKind() == JsonValueKind.Number &&
               long.TryParse(jsonValue.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryBool(JsonObject node, string name, out bool value)
    {
        value = false;
        if (node[name] is JsonValue jsonValue &&
            jsonValue.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            value = jsonValue.GetValue<bool>();
            return true;
        }
        return false;
    }
}

/// <summary>
/// Length, last-write time and — only when the caller asks for it — the SHA-256 of one indexed resource.
/// The digest is computed on first property access so listing metadata never reads file contents.
/// </summary>
public sealed class NtlmodResourceMetadata
{
    public string Path { get; init; } = "";
    public NtlmodResourceKind Kind { get; init; } = NtlmodResourceKind.Missing;
    public long Length { get; init; }
    public DateTime? LastWriteTimeUtc { get; init; }
    public bool DeclaredByManifest { get; init; }
    public bool CacheStale { get; init; }

    /// <summary>Digest provider; null for directories, missing paths and paths that left the index.</summary>
    internal Func<string?>? Sha256Provider { get; init; }

    private string? _sha256;
    private bool _sha256Computed;

    /// <summary>Lower-case SHA-256 hex of the file content, computed on first access (null when unreadable).</summary>
    public string? Sha256
    {
        get
        {
            if (!_sha256Computed)
            {
                _sha256Computed = true;
                _sha256 = Sha256Provider?.Invoke();
            }
            return _sha256;
        }
    }
}

/// <summary>Outcome of one bounded workspace change (add, replace, delete, move).</summary>
public sealed class NtlmodResourceOperationResult
{
    public bool Ok { get; init; }

    /// <summary>Workspace-relative path of the target after the operation ("/" separators).</summary>
    public string? Path { get; init; }

    /// <summary>Workspace-relative source path of a move; null for the other operations.</summary>
    public string? SourcePath { get; init; }

    public long Length { get; init; }

    /// <summary>SHA-256 of the content that was written; null for delete and move.</summary>
    public string? Sha256 { get; init; }

    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceDiagnostic>();

    public bool HasCode(string code)
    {
        foreach (var diagnostic in Diagnostics)
            if (string.Equals(diagnostic.Code, code, StringComparison.Ordinal)) return true;
        return false;
    }

    public bool HasError
    {
        get
        {
            foreach (var diagnostic in Diagnostics)
                if (diagnostic.Severity >= NtlmodWorkspaceSeverity.Error) return true;
            return false;
        }
    }
}

/// <summary>
/// Task144 workspace resource manager. The manager is bound to one workspace root; every query is answered
/// from <see cref="Index"/> and every change is bounded to one mod directory.
/// </summary>
public sealed class NtlmodResourceManager
{
    /// <summary>Version of the cache file layout written by this class.</summary>
    public const int IndexSchemaVersion = 1;

    private const int MaxEntriesPerMod = 100000;
    private const int MaxTreeDepth = 32;
    private const long MaxIndexBytes = 64L * 1024L * 1024L;

    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    // P3-R6 A3: internal fault-injection hooks for the publish/cleanup window. Always null in production.
    internal static Action<string>? OnBeforePublish { get; set; }
    internal static Action<string>? OnBeforeCleanup { get; set; }

    private readonly string _rootPath;
    private readonly NtlmodWorkspaceOpenResult? _workspace;

    private bool _rootOk;
    private List<NtlmodWorkspaceDiagnostic> _rootDiagnostics = new();
    private List<NtlmodWorkspaceDiagnostic> _workspaceDiagnostics = new();
    private List<NtlmodWorkspaceDiagnostic> _declarationDiagnostics = new();
    private List<ModEntry> _mods = new();
    private List<NtlmodWorkspaceResourceRecord> _looseRecords = new();
    private Dictionary<string, long> _looseTicks = new(PathComparer);
    private readonly Dictionary<string, ModEntry> _modLookup = new(PathComparer);

    private NtlmodWorkspaceResourceIndex? _index;
    private IReadOnlyList<NtlmodWorkspaceDiagnostic> _diagnostics = Array.Empty<NtlmodWorkspaceDiagnostic>();

    /// <summary>Bind a manager to a workspace root. The root does not have to exist yet; the index reports why not.</summary>
    /// <param name="rootPath">Workspace root (absolute path).</param>
    /// <param name="workspace">
    /// Optional Task143 open result. Its <c>RootPath</c> is cross-checked against <paramref name="rootPath"/>
    /// because the shared model is the only cross-workflow contract; only its shape is consumed.
    /// </param>
    public NtlmodResourceManager(string rootPath, NtlmodWorkspaceOpenResult? workspace = null)
    {
        var normalized = NtlmodWorkspacePaths.NormalizeRoot(rootPath);
        if (normalized is null)
            throw new ArgumentException("workspace root is not a usable absolute path", nameof(rootPath));
        _rootPath = normalized;
        _workspace = workspace;
    }

    /// <summary>Normalized workspace root this manager is bound to.</summary>
    public string RootPath => _rootPath;

    /// <summary>Workspace-relative path of the cache file (".ntl/cache/resource-index.json").</summary>
    public string IndexRelativePath => NtlmodWorkspaceLayout.ResourceIndexRelativePath;

    /// <summary>Absolute path of the cache file.</summary>
    public string IndexFilePath => Path.Combine(_rootPath,
        NtlmodWorkspaceLayout.ResourceIndexRelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Current index. Building on first access is deliberate: the index is a pure function of the tree and
    /// the manifests, so a caller never has to remember to build it first.
    /// </summary>
    public NtlmodWorkspaceResourceIndex Index
    {
        get
        {
            return _index ?? BuildIndex();
        }
    }

    /// <summary>Diagnostics of the last build or load (index-level, not per-operation).</summary>
    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics => _diagnostics;

    /// <summary>True when the root is an existing, non-reparse directory that contains a "mods" directory.</summary>
    public bool IsUsable => ProbeRoot().Usable;

    // ------------------------------------------------------------------ build

    /// <summary>Scan the tree and the manifests and publish a fresh index. Never writes the cache file.</summary>
    public NtlmodWorkspaceResourceIndex Refresh() => BuildIndex();

    private NtlmodWorkspaceResourceIndex Unavailable() => new()
    {
        RootPath = _rootPath,
        Diagnostics = new[] { Diag("RES-WORKSPACE-UNAVAILABLE", NtlmodWorkspaceSeverity.Error,
            "workspace busy or unsafe ancestor", null) }
    };

    public NtlmodWorkspaceResourceIndex BuildIndex()
    {
        using var lease = WorkspaceCoordination.TryEnter(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath)) return Unavailable();
        ScanForIndex();
        return Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: null));
    }

    private void ScanForIndex()
    {
        var probe = ProbeRoot();
        _rootOk = probe.Usable;
        _rootDiagnostics = probe.Diagnostics;
        _workspaceDiagnostics = new List<NtlmodWorkspaceDiagnostic>();
        _declarationDiagnostics = new List<NtlmodWorkspaceDiagnostic>();
        _mods = new List<ModEntry>();
        _looseRecords = new List<NtlmodWorkspaceResourceRecord>();
        _looseTicks = new Dictionary<string, long>(PathComparer);
        _modLookup.Clear();

        if (!_rootOk) return;

        if (_workspace?.RootPath is { Length: > 0 } declaredRoot)
        {
            var normalized = NtlmodWorkspacePaths.NormalizeRoot(declaredRoot);
            if (normalized is not null && !string.Equals(normalized, _rootPath, StringComparison.OrdinalIgnoreCase))
            {
                _workspaceDiagnostics.Add(Diag(NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Warning,
                    "workspace open result describes a different root: " + normalized));
            }
        }

        var modsDirectory = Path.Combine(_rootPath, NtlmodWorkspaceLayout.ModsDirectoryName);
        FileSystemInfo[] entries;
        try
        {
            entries = new DirectoryInfo(modsDirectory).GetFileSystemInfos("*", EnumerationOptions());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _workspaceDiagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "mods directory could not be enumerated: " + Describe(ex), NtlmodWorkspaceLayout.ModsDirectoryName));
            return;
        }

        foreach (var info in entries)
        {
            var name = info.Name;
            var workspacePath = NtlmodWorkspaceLayout.ModsDirectoryName + "/" + name;
            FileAttributes attributes;
            try
            {
                attributes = info.Attributes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _workspaceDiagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                    "mod entry could not be inspected: " + Describe(ex), workspacePath));
                continue;
            }

            if (NtlmodArchivePaths.IsReparsePoint(attributes))
            {
                _workspaceDiagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                    "mod entry is a reparse point; it is not indexed and its target is not followed", workspacePath));
                continue;
            }

            if (!NtlmodArchivePaths.IsDirectory(attributes))
            {
                // A file directly inside mods/ is not part of any mod, but it is still a workspace file.
                var fileRecord = FileRecord(workspacePath, SafeLength(info), SafeTicks(info));
                _looseRecords.Add(fileRecord);
                _looseTicks[workspacePath] = SafeTicks(info);
                _workspaceDiagnostics.Add(Diag(NtlmodResourceCodes.Undeclared, NtlmodWorkspaceSeverity.Info,
                    "file is not inside a mod directory", workspacePath));
                continue;
            }

            var mod = new ModEntry
            {
                DirName = name,
                Id = name,
                RootFullPath = Path.GetFullPath(info.FullName),
            };
            BuildModEntry(mod);
            _mods.Add(mod);
        }

        _mods.Sort((left, right) => string.CompareOrdinal(left.DirName, right.DirName));
        BuildDeclarationChecks();
        RebuildModLookup();
    }

    private void BuildModEntry(ModEntry mod)
    {
        mod.Records = new List<NtlmodWorkspaceResourceRecord>();
        mod.Ticks = new Dictionary<string, long>(PathComparer);
        mod.Diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        mod.Declarations = new Dictionary<string, DeclaredResource>(PathComparer);
        mod.Manifest = null;
        mod.Id = mod.DirName;

        var prefix = ModPrefix(mod);
        var manifestRelative = prefix + NtlmodWorkspaceLayout.ModManifestFileName;
        var manifestFullPath = Path.Combine(mod.RootFullPath, NtlmodWorkspaceLayout.ModManifestFileName);

        if (!NtlmodArchivePaths.TryGetAttributes(manifestFullPath, out var manifestAttributes, out var manifestError))
        {
            mod.Diagnostics.Add(manifestError is null
                ? Diag(NtlmodWorkspaceCodes.ModManifestMissing, NtlmodWorkspaceSeverity.Error,
                    "mod directory has no " + NtlmodWorkspaceLayout.ModManifestFileName, manifestRelative, mod.Id)
                : Diag(NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                    "mod manifest could not be inspected: " + manifestError, manifestRelative, mod.Id));
        }
        else if (NtlmodArchivePaths.IsReparsePoint(manifestAttributes))
        {
            mod.Diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "mod manifest is a reparse point; it is not read and its target is not followed", manifestRelative, mod.Id));
        }
        else if (NtlmodArchivePaths.IsDirectory(manifestAttributes))
        {
            mod.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                "mod manifest path is a directory, not a file", manifestRelative, mod.Id));
        }
        else
        {
            var read = NtlmodManifestReader.ReadFile(manifestFullPath);
            if (read.Manifest is null)
            {
                mod.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                    "mod manifest could not be loaded" + DescribeManifestFailure(read), manifestRelative, mod.Id));
            }
            else
            {
                mod.Manifest = read.Manifest;
                mod.Id = string.IsNullOrEmpty(read.Manifest.Id) ? mod.DirName : read.Manifest.Id;
                if (!read.Ok)
                {
                    mod.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                        "mod manifest has " + read.ErrorCount.ToString(CultureInfo.InvariantCulture) +
                        " error(s); its declarations are still indexed so inconsistencies stay visible",
                        manifestRelative, mod.Id));
                }
                ParseDeclarations(mod, read.Manifest);
            }
        }

        var modDirectoryTicks = SafeTicks(new DirectoryInfo(mod.RootFullPath));
        mod.Records.Add(new NtlmodWorkspaceResourceRecord
        {
            Path = NtlmodWorkspaceLayout.ModsDirectoryName + "/" + mod.DirName,
            Kind = NtlmodResourceKind.Directory,
        });
        mod.Ticks[NtlmodWorkspaceLayout.ModsDirectoryName + "/" + mod.DirName] = modDirectoryTicks;

        var entries = EnumerateModTree(mod);
        var matchedDeclarations = new HashSet<string>(PathComparer);
        var directoryPaths = new HashSet<string>(PathComparer);
        foreach (var entry in entries)
        {
            var workspacePath = prefix + entry.RelativePath;
            if (entry.Kind == NtlmodResourceKind.Directory)
            {
                directoryPaths.Add(workspacePath);
                mod.Records.Add(new NtlmodWorkspaceResourceRecord
                {
                    Path = workspacePath,
                    Kind = NtlmodResourceKind.Directory,
                });
                mod.Ticks[workspacePath] = entry.Ticks;
                continue;
            }

            var declared = false;
            var caseOnlyMatch = false;
            if (mod.Declarations.TryGetValue(entry.RelativePath, out var declaration))
            {
                declared = true;
                matchedDeclarations.Add(entry.RelativePath);
                caseOnlyMatch = !string.Equals(declaration.Path, entry.RelativePath, StringComparison.Ordinal);
                if (caseOnlyMatch)
                {
                    mod.Diagnostics.Add(Diag(NtlmodResourceCodes.DeclaredCase, NtlmodWorkspaceSeverity.Warning,
                        "declared path '" + declaration.Path + "' matches the file '" + entry.RelativePath +
                        "' only when case is ignored", workspacePath, mod.Id));
                }
            }
            else if (!IsManifestRelative(entry.RelativePath))
            {
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.Undeclared, NtlmodWorkspaceSeverity.Info,
                    "file is not declared by this mod's manifest", workspacePath, mod.Id));
            }

            mod.Records.Add(new NtlmodWorkspaceResourceRecord
            {
                Path = workspacePath,
                Kind = NtlmodResourceKind.File,
                Length = entry.Length,
                DeclaredByManifest = declared,
                CaseOnlyMatch = caseOnlyMatch,
            });
            mod.Ticks[workspacePath] = entry.Ticks;
        }

        // Declarations that no file satisfied. A directory that happens to own the path is its own failure
        // ("declared resource is a directory"), never a case-only match and never a successful file match.
        foreach (var declaration in mod.Declarations.Values)
        {
            if (matchedDeclarations.Contains(declaration.Path)) continue;
            if (directoryPaths.Contains(declaration.WorkspacePath))
            {
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.DeclaredDirectory, NtlmodWorkspaceSeverity.Error,
                    "declared resource path is a directory; it is not treated as a declared file and not as a case mismatch",
                    declaration.WorkspacePath, mod.Id));
                continue;
            }
            mod.Diagnostics.Add(Diag(NtlmodResourceCodes.DeclaredMissing, NtlmodWorkspaceSeverity.Error,
                "declared resource is missing from the mod directory", declaration.WorkspacePath, mod.Id));
            mod.Records.Add(new NtlmodWorkspaceResourceRecord
            {
                Path = declaration.WorkspacePath,
                Kind = NtlmodResourceKind.Missing,
                DeclaredByManifest = true,
            });
            mod.Ticks[declaration.WorkspacePath] = 0;
        }

        AddCaseCollisions(mod);
        mod.Records.Sort(RecordOrder);
    }

    private void ParseDeclarations(ModEntry mod, NtlmodManifest manifest)
    {
        foreach (var resource in manifest.Resources)
        {
            var raw = resource.Path;
            if (!NtlmodManifestPathRules.TryNormalize(raw, out var normalized, out var error))
            {
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                    "declared resource path is not usable: " + (error ?? "invalid path") + " (raw: '" + raw + "')",
                    ModPrefix(mod) + raw, mod.Id));
                continue;
            }

            if (mod.Declarations.TryGetValue(normalized, out var existing))
            {
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.DuplicateDeclared, NtlmodWorkspaceSeverity.Error,
                    "resource is declared more than once by the same mod (previous declaration: '" + existing.Path + "')",
                    ModPrefix(mod) + normalized, mod.Id));
                continue;
            }

            mod.Declarations[normalized] = new DeclaredResource(normalized, ModPrefix(mod) + normalized);
        }
    }

    private List<RawEntry> EnumerateModTree(ModEntry mod)
    {
        var results = new List<RawEntry>();
        var stack = new Stack<Frame>();
        stack.Push(new Frame(mod.RootFullPath, "", 0));
        var inspected = 0;

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            FileSystemInfo[] infos;
            try
            {
                infos = new DirectoryInfo(frame.FullPath).GetFileSystemInfos("*", EnumerationOptions());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                var directoryPath = frame.RelativePath.Length == 0
                    ? NtlmodWorkspaceLayout.ModsDirectoryName + "/" + mod.DirName
                    : ModPrefix(mod) + frame.RelativePath;
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                    "directory could not be enumerated: " + Describe(ex), directoryPath, mod.Id));
                continue;
            }

            foreach (var info in infos)
            {
                if (++inspected > MaxEntriesPerMod)
                {
                    mod.Diagnostics.Add(Diag(NtlmodResourceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                        "mod contains more than " + MaxEntriesPerMod.ToString(CultureInfo.InvariantCulture) +
                        " entries; the rest is not indexed", ModPrefix(mod), mod.Id));
                    return results;
                }

                FileAttributes attributes;
                try
                {
                    attributes = info.Attributes;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    mod.Diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                        "entry could not be inspected: " + Describe(ex),
                        ModPrefix(mod) + CombineRelative(frame.RelativePath, info.Name), mod.Id));
                    continue;
                }

                var relativePath = CombineRelative(frame.RelativePath, info.Name);
                var workspacePath = ModPrefix(mod) + relativePath;

                if (NtlmodArchivePaths.IsReparsePoint(attributes))
                {
                    mod.Diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                        "resource path is a reparse point; it is not indexed and its target is not followed",
                        workspacePath, mod.Id));
                    continue;
                }

                if (NtlmodArchivePaths.IsDirectory(attributes))
                {
                    results.Add(new RawEntry(relativePath, NtlmodResourceKind.Directory, 0, SafeTicks(info)));
                    if (frame.Depth + 1 > MaxTreeDepth)
                    {
                        mod.Diagnostics.Add(Diag(NtlmodResourceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                            "directory tree is deeper than " + MaxTreeDepth.ToString(CultureInfo.InvariantCulture) +
                            " levels; the rest is not indexed", workspacePath, mod.Id));
                        continue;
                    }
                    stack.Push(new Frame(info.FullName, relativePath, frame.Depth + 1));
                }
                else
                {
                    results.Add(new RawEntry(relativePath, NtlmodResourceKind.File, SafeLength(info), SafeTicks(info)));
                }
            }
        }

        return results;
    }

    private void AddCaseCollisions(ModEntry mod)
    {
        var groups = new Dictionary<string, List<NtlmodWorkspaceResourceRecord>>(PathComparer);
        foreach (var record in mod.Records)
        {
            if (!groups.TryGetValue(record.Path, out var list))
                groups[record.Path] = list = new List<NtlmodWorkspaceResourceRecord>();
            list.Add(record);
        }

        foreach (var group in groups)
        {
            if (group.Value.Count < 2) continue;
            var variants = new List<string>(group.Value.Count);
            foreach (var record in group.Value) variants.Add(record.Path);
            variants.Sort(StringComparer.Ordinal);
            var joined = string.Join(", ", variants);
            foreach (var record in group.Value)
            {
                mod.Diagnostics.Add(Diag(NtlmodResourceCodes.CaseCollision, NtlmodWorkspaceSeverity.Error,
                    "workspace paths differ only by case: " + joined, record.Path, mod.Id));
            }
        }
    }

    private void BuildDeclarationChecks()
    {
        _declarationDiagnostics = new List<NtlmodWorkspaceDiagnostic>();
        var groups = new Dictionary<string, List<(ModEntry Mod, DeclaredResource Declaration)>>(PathComparer);
        foreach (var mod in _mods)
        {
            foreach (var declaration in mod.Declarations.Values)
            {
                if (!groups.TryGetValue(declaration.Path, out var list))
                    groups[declaration.Path] = list = new List<(ModEntry, DeclaredResource)>();
                list.Add((mod, declaration));
            }
        }

        foreach (var group in groups)
        {
            if (group.Value.Count < 2) continue;
            var ordinalCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in group.Value)
            {
                ordinalCounts.TryGetValue(item.Declaration.Path, out var count);
                ordinalCounts[item.Declaration.Path] = count + 1;
            }

            var modIds = new List<string>();
            foreach (var item in group.Value)
                if (!modIds.Contains(item.Mod.Id, StringComparer.Ordinal)) modIds.Add(item.Mod.Id);
            modIds.Sort(StringComparer.Ordinal);
            var joinedModules = string.Join(", ", modIds);

            var variants = new List<string>(ordinalCounts.Keys);
            variants.Sort(StringComparer.Ordinal);
            var joinedVariants = string.Join(", ", variants);

            foreach (var item in group.Value)
            {
                if (ordinalCounts[item.Declaration.Path] > 1)
                {
                    _declarationDiagnostics.Add(Diag(NtlmodResourceCodes.DuplicateDeclared, NtlmodWorkspaceSeverity.Error,
                        "the same resource path is declared by more than one mod (" + joinedModules + ")",
                        item.Declaration.WorkspacePath, item.Mod.Id));
                }
                if (ordinalCounts.Count > 1)
                {
                    _declarationDiagnostics.Add(Diag(NtlmodResourceCodes.CaseCollision, NtlmodWorkspaceSeverity.Error,
                        "resource path is declared with different case (" + joinedVariants + ")", 
                        item.Declaration.WorkspacePath, item.Mod.Id));
                }
            }
        }
    }

    private void RebuildModLookup()
    {
        _modLookup.Clear();
        foreach (var mod in _mods)
        {
            if (!_modLookup.ContainsKey(mod.DirName)) _modLookup[mod.DirName] = mod;
        }
        foreach (var mod in _mods)
        {
            if (mod.Id.Length > 0 && !_modLookup.ContainsKey(mod.Id)) _modLookup[mod.Id] = mod;
        }
    }

    // ------------------------------------------------------------------ cache

    /// <summary>
    /// Load the cache file when it is valid and matches the tree, otherwise rebuild it and write it back.
    /// A corrupt or foreign cache is reported (RES-INDEX-CORRUPT / RES-INDEX-UNREADABLE), a rebuild is
    /// reported (RES-INDEX-REBUILT) and stale content is reported (RES-INDEX-STALE) before the rebuild.
    /// </summary>
    public NtlmodWorkspaceResourceIndex LoadOrRebuild()
    {
        using var lease = WorkspaceCoordination.TryEnterWrite(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath)) return Unavailable();
        ScanForIndex();
        var fresh = AssembleIndex(cacheStale: false, stalePaths: null, extras: null);
        if (!_rootOk) return Commit(fresh);

        var extras = new List<NtlmodWorkspaceDiagnostic>();
        var indexPath = IndexFilePath;

        if (!WorkspaceCoordination.SafeAncestors(indexPath)
            || NtlmodArchivePaths.TryGetAttributes(indexPath, out var existing, out _)
                && NtlmodArchivePaths.IsReparsePoint(existing))
        {
            extras.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "unsafe resource cache path; returning the disk scan without reading or publishing a cache", IndexRelativePath));
            return Commit(AssembleIndex(cacheStale: true, stalePaths: null, extras: extras));
        }
        if (!File.Exists(indexPath))
        {
            extras.Add(Diag(NtlmodResourceCodes.IndexRebuilt, NtlmodWorkspaceSeverity.Info,
                "resource index is missing; rebuilt from the workspace tree", IndexRelativePath));
            TryWriteIndex(fresh, extras);
            return Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: extras));
        }

        if (!TryReadIndexFile(indexPath, out var cached, out var readCode, out var readMessage))
        {
            var severity = string.Equals(readCode, NtlmodResourceCodes.IndexCorrupt, StringComparison.Ordinal)
                ? NtlmodWorkspaceSeverity.Error
                : NtlmodWorkspaceSeverity.Warning;
            extras.Add(Diag(readCode, severity, readMessage, IndexRelativePath));
            extras.Add(Diag(NtlmodResourceCodes.IndexRebuilt, NtlmodWorkspaceSeverity.Info,
                "resource index was not usable; rebuilt from the workspace tree", IndexRelativePath));
            TryWriteIndex(fresh, extras);
            return Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: extras));
        }

        if (cached is not null && cached.SchemaVersion != IndexSchemaVersion)
        {
            extras.Add(Diag(NtlmodResourceCodes.IndexRebuilt, NtlmodWorkspaceSeverity.Info,
                "resource index schemaVersion " + cached.SchemaVersion.ToString(CultureInfo.InvariantCulture) +
                " is not supported (expected " + IndexSchemaVersion.ToString(CultureInfo.InvariantCulture) +
                "); rebuilt from the workspace tree", IndexRelativePath));
            TryWriteIndex(fresh, extras);
            return Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: extras));
        }

        if (cached is not null && !string.Equals(cached.RootPath, _rootPath, StringComparison.Ordinal))
        {
            extras.Add(Diag(NtlmodResourceCodes.IndexRebuilt, NtlmodWorkspaceSeverity.Info,
                "resource index belongs to a different workspace root; rebuilt from the workspace tree", IndexRelativePath));
            TryWriteIndex(fresh, extras);
            return Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: extras));
        }

        var stalePaths = CompareIndexes(cached!, fresh);
        if (stalePaths.Count == 0)
        {
            // Cache is coherent: return the fresh (identical) index without rewriting the file.
            return Commit(fresh);
        }

        extras.Add(Diag(NtlmodResourceCodes.IndexStale, NtlmodWorkspaceSeverity.Warning,
            "cached resource index does not match the workspace tree (" +
            stalePaths.Count.ToString(CultureInfo.InvariantCulture) + " changed entr" +
            (stalePaths.Count == 1 ? "y" : "ies") + "); rebuilt from the workspace tree", IndexRelativePath));
        TryWriteIndex(fresh, extras);
        return Commit(AssembleIndex(cacheStale: true, stalePaths: stalePaths, extras: extras));
    }

    private bool TryReadIndexFile(string path, out NtlmodWorkspaceResourceIndex? index, out string code, out string message)
    {
        index = null;
        code = NtlmodResourceCodes.IndexCorrupt;
        message = "resource index is not usable";

        byte[] bytes;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > MaxIndexBytes)
            {
                message = "resource index is larger than " + MaxIndexBytes.ToString(CultureInfo.InvariantCulture) + " bytes";
                return false;
            }
            bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            code = NtlmodResourceCodes.IndexUnreadable;
            message = "resource index could not be read: " + Describe(ex);
            return false;
        }

        if (bytes.Length == 0)
        {
            message = "resource index file is empty";
            return false;
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            message = "resource index must not start with a UTF-8 byte order mark";
            return false;
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            message = "resource index is not valid UTF-8: " + ex.Message;
            return false;
        }

        var parsed = NtlmodWorkspaceResourceIndex.Parse(text, out var parseError);
        if (parsed is null)
        {
            message = parseError ?? "resource index could not be parsed";
            return false;
        }

        index = parsed;
        return true;
    }

    private bool TryWriteIndex(NtlmodWorkspaceResourceIndex index, List<NtlmodWorkspaceDiagnostic> sink)
    {
        if (!TryEnsureCacheDirectory(sink)) return false;

        var fullPath = IndexFilePath;
        var directory = Path.GetDirectoryName(fullPath)!;
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(index.ToJson());
        using var publication = new WorkspaceCandidate();
        string? temporary = null;
        try
        {
            var candidate = Path.Combine(directory, NtlmodWorkspaceLayout.TemporaryFilePrefix + Guid.NewGuid().ToString("N"));
            publication.Write(candidate, bytes);
            temporary = candidate;
            if (new FileInfo(temporary).Length != bytes.Length)
                throw new IOException("resource index length verification failed after writing");
            publication.Publish(fullPath, replace: true);
            temporary = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            CleanupTemporary(temporary, sink, publication);
            sink.Add(Diag(NtlmodResourceCodes.IndexWriteFailed, NtlmodWorkspaceSeverity.Error,
                "resource index could not be written: " + Describe(ex), IndexRelativePath));
            return false;
        }
    }

    private bool TryEnsureCacheDirectory(List<NtlmodWorkspaceDiagnostic> sink)
    {
        var current = _rootPath;
        foreach (var segment in NtlmodWorkspaceLayout.CacheRelativePath.Split('/'))
        {
            current = Path.Combine(current, segment);
            if (NtlmodArchivePaths.TryGetAttributes(current, out var attributes, out var error))
            {
                if (NtlmodArchivePaths.IsReparsePoint(attributes))
                {
                    sink.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                        "cache directory path is a reparse point; the index is not written through it",
                        NtlmodWorkspaceLayout.CacheRelativePath));
                    return false;
                }
                if (!NtlmodArchivePaths.IsDirectory(attributes))
                {
                    sink.Add(Diag(NtlmodResourceCodes.IndexWriteFailed, NtlmodWorkspaceSeverity.Error,
                        "cache directory path exists but is not a directory: " + current,
                        NtlmodWorkspaceLayout.CacheRelativePath));
                    return false;
                }
                continue;
            }
            if (error is not null)
            {
                sink.Add(Diag(NtlmodResourceCodes.IndexWriteFailed, NtlmodWorkspaceSeverity.Error,
                    "cache directory could not be inspected: " + error, NtlmodWorkspaceLayout.CacheRelativePath));
                return false;
            }
            try
            {
                Directory.CreateDirectory(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                sink.Add(Diag(NtlmodResourceCodes.IndexWriteFailed, NtlmodWorkspaceSeverity.Error,
                    "cache directory could not be created: " + Describe(ex), NtlmodWorkspaceLayout.CacheRelativePath));
                return false;
            }
        }
        return true;
    }

    private NtlmodWorkspaceResourceIndex AssembleIndex(bool cacheStale, ISet<string>? stalePaths,
        IReadOnlyList<NtlmodWorkspaceDiagnostic>? extras)
    {
        var records = new List<NtlmodWorkspaceResourceRecord>();
        var ticks = new Dictionary<string, long>(PathComparer);
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();

        if (_rootOk)
        {
            foreach (var mod in _mods)
            {
                records.AddRange(mod.Records);
                foreach (var pair in mod.Ticks) ticks[pair.Key] = pair.Value;
                diagnostics.AddRange(mod.Diagnostics);
            }
            records.AddRange(_looseRecords);
            foreach (var pair in _looseTicks) ticks[pair.Key] = pair.Value;
            diagnostics.AddRange(_workspaceDiagnostics);
            diagnostics.AddRange(_declarationDiagnostics);
        }
        else
        {
            diagnostics.AddRange(_rootDiagnostics);
        }

        if (extras is not null) diagnostics.AddRange(extras);

        var staleCount = 0;
        if (stalePaths is { Count: > 0 })
        {
            var marked = new List<NtlmodWorkspaceResourceRecord>(records.Count);
            foreach (var record in records)
            {
                if (!stalePaths.Contains(record.Path))
                {
                    marked.Add(record);
                    continue;
                }
                staleCount++;
                marked.Add(new NtlmodWorkspaceResourceRecord
                {
                    Path = record.Path,
                    Kind = record.Kind,
                    Length = record.Length,
                    DeclaredByManifest = record.DeclaredByManifest,
                    CaseOnlyMatch = record.CaseOnlyMatch,
                    CacheStale = true,
                    Sha256 = record.Sha256,
                });
            }
            records = marked;
        }

        records.Sort(RecordOrder);
        diagnostics.Sort(DiagnosticOrder);

        return new NtlmodWorkspaceResourceIndex
        {
            RootPath = _rootPath,
            SchemaVersion = IndexSchemaVersion,
            Records = records,
            Diagnostics = diagnostics,
            LastWriteUtcTicks = ticks,
            CacheStale = cacheStale,
            StaleCount = staleCount,
        };
    }

    private NtlmodWorkspaceResourceIndex Commit(NtlmodWorkspaceResourceIndex index)
    {
        _index = index;
        _diagnostics = index.Diagnostics;
        return index;
    }

    private static HashSet<string> CompareIndexes(NtlmodWorkspaceResourceIndex cached, NtlmodWorkspaceResourceIndex fresh)
    {
        var stale = new HashSet<string>(PathComparer);
        var cachedByPath = new Dictionary<string, NtlmodWorkspaceResourceRecord>(PathComparer);
        foreach (var record in cached.Records) cachedByPath[record.Path] = record;

        var freshByPath = new Dictionary<string, NtlmodWorkspaceResourceRecord>(PathComparer);
        foreach (var record in fresh.Records) freshByPath[record.Path] = record;

        foreach (var record in fresh.Records)
        {
            if (!cachedByPath.TryGetValue(record.Path, out var before))
            {
                stale.Add(record.Path);
                continue;
            }
            if (!string.Equals(before.Path, record.Path, StringComparison.Ordinal) ||
                before.Kind != record.Kind ||
                before.Length != record.Length ||
                before.DeclaredByManifest != record.DeclaredByManifest ||
                before.CaseOnlyMatch != record.CaseOnlyMatch)
            {
                stale.Add(record.Path);
                continue;
            }
            cached.LastWriteUtcTicks.TryGetValue(record.Path, out var beforeTicks);
            fresh.LastWriteUtcTicks.TryGetValue(record.Path, out var afterTicks);
            if (beforeTicks != afterTicks) stale.Add(record.Path);
        }

        foreach (var record in cached.Records)
        {
            if (!freshByPath.ContainsKey(record.Path)) stale.Add(record.Path);
        }

        return stale;
    }

    // ------------------------------------------------------------------ queries

    /// <summary>Look up a workspace-relative path. Missing-but-declared resources are indexed as <c>Missing</c>.</summary>
    public bool TryGet(string? relativePath, out NtlmodWorkspaceResourceRecord? record)
    {
        record = null;
        if (!TryNormalizeRequestedPath(relativePath, out var normalized, out _, out _)) return false;
        record = Index.Find(normalized);
        return record is not null;
    }

    public IEnumerable<NtlmodWorkspaceResourceRecord> Enumerate() => Index.Records;

    public IEnumerable<NtlmodWorkspaceResourceRecord> EnumerateFiles()
    {
        foreach (var record in Index.Records)
            if (record.Kind == NtlmodResourceKind.File) yield return record;
    }

    /// <summary>True when the index holds a file record for the path. Missing-but-declared paths answer false.</summary>
    public bool Exists(string? relativePath)
    {
        if (!TryNormalizeRequestedPath(relativePath, out var normalized, out _, out _)) return false;
        return Index.Find(normalized) is { Kind: NtlmodResourceKind.File };
    }

    /// <summary>
    /// Metadata of one indexed resource (length, last-write time, lazy SHA-256). Returns null when the
    /// path is not a usable workspace-relative path; a well-formed but absent path returns a
    /// <see cref="NtlmodResourceKind.Missing"/> metadata object.
    /// </summary>
    public NtlmodResourceMetadata? GetMetadata(string? relativePath)
    {
        if (!TryNormalizeRequestedPath(relativePath, out var normalized, out _, out _)) return null;
        var index = Index;
        var record = index.Find(normalized);
        if (record is null)
        {
            return new NtlmodResourceMetadata { Path = normalized, Kind = NtlmodResourceKind.Missing };
        }

        DateTime? lastWrite = null;
        if (index.LastWriteUtcTicks.TryGetValue(normalized, out var ticks) && ticks > 0)
            lastWrite = new DateTime(ticks, DateTimeKind.Utc);

        var fullPath = Path.Combine(_rootPath, normalized.Replace('/', Path.DirectorySeparatorChar));
        return new NtlmodResourceMetadata
        {
            Path = normalized,
            Kind = record.Kind,
            Length = record.Length,
            LastWriteTimeUtc = lastWrite,
            DeclaredByManifest = record.DeclaredByManifest,
            CacheStale = record.CacheStale,
            Sha256Provider = record.Kind == NtlmodResourceKind.File
                ? () => NtlmodArchivePaths.TrySha256Hex(fullPath)
                : null,
        };
    }

    // ------------------------------------------------------------------ bounded changes

    /// <summary>
    /// Create a file inside one mod directory. The target must not exist; the parent directories are
    /// created when missing; the content is written to a same-directory temporary file and published
    /// without clobbering the target.
    /// </summary>
    public NtlmodResourceOperationResult AddFile(string modId, string relativePath, byte[]? content)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        using var lease = WorkspaceCoordination.TryEnterWrite(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath))
        {
            diagnostics.Add(Diag("RES-WORKSPACE-UNAVAILABLE", NtlmodWorkspaceSeverity.Error,
                "workspace busy or unsafe ancestor", relativePath, modId));
            return Failure(relativePath, diagnostics);
        }
        var mod = ResolveMod(modId, relativePath, diagnostics);
        if (mod is null) return Failure(relativePath, diagnostics);
        if (content is null)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "content is null", relativePath, mod.Id));
            return Failure(relativePath, diagnostics);
        }
        if (!TryResolveBoundedPath(mod, relativePath, diagnostics, out var target)) return Failure(relativePath, diagnostics);

        if (NtlmodArchivePaths.TryGetAttributes(target.FullPath, out var attributes, out var attributeError))
        {
            diagnostics.Add(Diag(NtlmodArchivePaths.IsDirectory(attributes)
                    ? NtlmodResourceCodes.FileDirectoryConflict
                    : NtlmodResourceCodes.TargetExists,
                NtlmodWorkspaceSeverity.Error,
                NtlmodArchivePaths.IsDirectory(attributes)
                    ? "target exists and is a directory"
                    : "target already exists; add never overwrites",
                target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }
        if (attributeError is not null)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "target could not be inspected: " + attributeError, target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }

        if (!EnsureParentDirectory(mod, target, diagnostics)) return Failure(target.WorkspacePath, diagnostics);
        return PublishContent(mod, target, content, replace: false, diagnostics);
    }

    /// <summary>Replace an existing file inside one mod directory. The target must exist.</summary>
    public NtlmodResourceOperationResult ReplaceFile(string modId, string relativePath, byte[]? content)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        using var lease = WorkspaceCoordination.TryEnterWrite(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath))
        {
            diagnostics.Add(Diag("RES-WORKSPACE-UNAVAILABLE", NtlmodWorkspaceSeverity.Error,
                "workspace busy or unsafe ancestor", relativePath, modId));
            return Failure(relativePath, diagnostics);
        }
        var mod = ResolveMod(modId, relativePath, diagnostics);
        if (mod is null) return Failure(relativePath, diagnostics);
        if (content is null)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "content is null", relativePath, mod.Id));
            return Failure(relativePath, diagnostics);
        }
        if (!TryResolveBoundedPath(mod, relativePath, diagnostics, out var target)) return Failure(relativePath, diagnostics);

        if (!NtlmodArchivePaths.TryGetAttributes(target.FullPath, out var attributes, out var attributeError))
        {
            diagnostics.Add(Diag(attributeError is null
                    ? NtlmodResourceCodes.TargetMissing
                    : NtlmodResourceCodes.ReadFailed,
                NtlmodWorkspaceSeverity.Error,
                attributeError is null ? "target does not exist; replace never creates" : "target could not be inspected: " + attributeError,
                target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsDirectory(attributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                "target exists but is a directory", target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "target is a reparse point; replace never writes over or through a link", target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }

        return PublishContent(mod, target, content, replace: true, diagnostics);
    }

    /// <summary>
    /// Delete one file inside a mod directory. A manifest declaration is never edited: when the file is
    /// declared, the deletion succeeds and reports RES-MANIFEST-UPDATE-REQUIRED.
    /// </summary>
    public NtlmodResourceOperationResult DeleteFile(string modId, string relativePath)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        using var lease = WorkspaceCoordination.TryEnterWrite(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath))
        {
            diagnostics.Add(Diag("RES-WORKSPACE-UNAVAILABLE", NtlmodWorkspaceSeverity.Error,
                "workspace busy or unsafe ancestor", relativePath, modId));
            return Failure(relativePath, diagnostics);
        }
        var mod = ResolveMod(modId, relativePath, diagnostics);
        if (mod is null) return Failure(relativePath, diagnostics);
        if (!TryResolveBoundedPath(mod, relativePath, diagnostics, out var target)) return Failure(relativePath, diagnostics);

        if (!NtlmodArchivePaths.TryGetAttributes(target.FullPath, out var attributes, out var attributeError))
        {
            diagnostics.Add(Diag(attributeError is null ? NtlmodResourceCodes.TargetMissing : NtlmodResourceCodes.ReadFailed,
                NtlmodWorkspaceSeverity.Error,
                attributeError is null ? "target does not exist" : "target could not be inspected: " + attributeError,
                target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsDirectory(attributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                "target is a directory; bounded delete removes files only", target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "target is a reparse point; delete never removes a link", target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }

        if (mod.Declarations.ContainsKey(target.RelativeInMod))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ManifestUpdateRequired, NtlmodWorkspaceSeverity.Warning,
                "the deleted resource is still declared by ntlmod.json; the manifest was not modified",
                target.WorkspacePath, mod.Id));
        }

        long length;
        try
        {
            length = new FileInfo(target.FullPath).Length;
        }
        catch
        {
            length = 0;
        }

        try
        {
            File.Delete(target.FullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.WriteFailed, NtlmodWorkspaceSeverity.Error,
                "target could not be deleted: " + Describe(ex), target.WorkspacePath, mod.Id));
            return Failure(target.WorkspacePath, diagnostics);
        }

        RefreshMod(mod);
        return new NtlmodResourceOperationResult
        {
            Ok = true,
            Path = target.WorkspacePath,
            Length = length,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>
    /// Move one file inside the same mod directory. The source must exist and the destination must not.
    /// A move never overwrites; a declared source reports RES-MANIFEST-UPDATE-REQUIRED.
    /// </summary>
    public NtlmodResourceOperationResult MoveFile(string modId, string sourceRelativePath, string destinationRelativePath)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        using var lease = WorkspaceCoordination.TryEnterWrite(_rootPath);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(_rootPath))
        {
            diagnostics.Add(Diag("RES-WORKSPACE-UNAVAILABLE", NtlmodWorkspaceSeverity.Error,
                "workspace busy or unsafe ancestor", sourceRelativePath, modId));
            return Failure(sourceRelativePath, diagnostics);
        }
        var mod = ResolveMod(modId, sourceRelativePath, diagnostics);
        if (mod is null) return Failure(sourceRelativePath, diagnostics);
        if (!TryResolveBoundedPath(mod, sourceRelativePath, diagnostics, out var source)) return Failure(sourceRelativePath, diagnostics);
        if (!TryResolveBoundedPath(mod, destinationRelativePath, diagnostics, out var destination)) return Failure(source.RelativeInMod, diagnostics);

        if (string.Equals(source.WorkspacePath, destination.WorkspacePath, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "source and destination are the same path", source.WorkspacePath, mod.Id));
            return Failure(source.WorkspacePath, diagnostics);
        }

        if (!NtlmodArchivePaths.TryGetAttributes(source.FullPath, out var sourceAttributes, out var sourceError))
        {
            diagnostics.Add(Diag(sourceError is null ? NtlmodResourceCodes.TargetMissing : NtlmodResourceCodes.ReadFailed,
                NtlmodWorkspaceSeverity.Error,
                sourceError is null ? "source does not exist" : "source could not be inspected: " + sourceError,
                source.WorkspacePath, mod.Id));
            return Failure(source.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsDirectory(sourceAttributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                "source is a directory; bounded move moves files only", source.WorkspacePath, mod.Id));
            return Failure(source.WorkspacePath, diagnostics);
        }
        if (NtlmodArchivePaths.IsReparsePoint(sourceAttributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "source is a reparse point; move never moves or reinterprets a link", source.WorkspacePath, mod.Id));
            return Failure(source.WorkspacePath, diagnostics);
        }

        if (NtlmodArchivePaths.TryGetAttributes(destination.FullPath, out var destinationAttributes, out var destinationError))
        {
            diagnostics.Add(Diag(NtlmodArchivePaths.IsDirectory(destinationAttributes)
                    ? NtlmodResourceCodes.FileDirectoryConflict
                    : NtlmodResourceCodes.TargetExists,
                NtlmodWorkspaceSeverity.Error,
                "destination already exists; move never overwrites", destination.WorkspacePath, mod.Id));
            return Failure(destination.WorkspacePath, diagnostics);
        }
        if (destinationError is not null)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "destination could not be inspected: " + destinationError, destination.WorkspacePath, mod.Id));
            return Failure(destination.WorkspacePath, diagnostics);
        }

        if (mod.Declarations.ContainsKey(source.RelativeInMod))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ManifestUpdateRequired, NtlmodWorkspaceSeverity.Warning,
                "the moved resource is still declared by ntlmod.json at its old path; the manifest was not modified",
                source.WorkspacePath, mod.Id));
        }

        long length;
        try
        {
            length = new FileInfo(source.FullPath).Length;
        }
        catch
        {
            length = 0;
        }

        if (!EnsureParentDirectory(mod, destination, diagnostics)) return Failure(destination.WorkspacePath, diagnostics);

        try
        {
            File.Move(source.FullPath, destination.FullPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.WriteFailed, NtlmodWorkspaceSeverity.Error,
                "source could not be moved: " + Describe(ex), destination.WorkspacePath, mod.Id));
            return Failure(destination.WorkspacePath, diagnostics);
        }

        RefreshMod(mod);
        return new NtlmodResourceOperationResult
        {
            Ok = true,
            Path = destination.WorkspacePath,
            SourcePath = source.WorkspacePath,
            Length = length,
            Diagnostics = diagnostics,
        };
    }

    private NtlmodResourceOperationResult PublishContent(ModEntry mod, TargetPath target, byte[] content,
        bool replace, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        var directory = Path.GetDirectoryName(target.FullPath)!;
        using var publication = new WorkspaceCandidate();
        string? temporary = null;
        try
        {
            var candidate = Path.Combine(directory, NtlmodWorkspaceLayout.TemporaryFilePrefix + Guid.NewGuid().ToString("N"));
            publication.Write(candidate, content);
            temporary = candidate;

            if (new FileInfo(temporary).Length != content.Length)
            {
                diagnostics.Add(Diag(NtlmodResourceCodes.WriteFailed, NtlmodWorkspaceSeverity.Error,
                    "length verification failed after writing the temporary file", target.WorkspacePath, mod.Id));
                CleanupTemporary(temporary, diagnostics, publication);
                return Failure(target.WorkspacePath, diagnostics);
            }

            OnBeforePublish?.Invoke(target.FullPath);
            if (!WorkspaceCoordination.SafeAncestors(target.FullPath)
                || NtlmodArchivePaths.IsReparsePoint(File.GetAttributes(temporary))
                || replace && NtlmodArchivePaths.IsReparsePoint(File.GetAttributes(target.FullPath)))
                throw new IOException("resource path changed during publication");

            if (replace)
            {
                publication.Publish(target.FullPath, replace: true);
                temporary = null;
            }
            else
            {
                try
                {
                    publication.Publish(target.FullPath, replace: false);
                    temporary = null;
                }
                catch (IOException) when (File.Exists(target.FullPath) || Directory.Exists(target.FullPath))
                {
                    diagnostics.Add(Diag(NtlmodResourceCodes.TargetExists, NtlmodWorkspaceSeverity.Error,
                        "target appeared while publishing; nothing was overwritten", target.WorkspacePath, mod.Id));
                    CleanupTemporary(temporary, diagnostics, publication);
                    return Failure(target.WorkspacePath, diagnostics);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.WriteFailed, NtlmodWorkspaceSeverity.Error,
                "file could not be written: " + Describe(ex), target.WorkspacePath, mod.Id));
            CleanupTemporary(temporary, diagnostics, publication);
            return Failure(target.WorkspacePath, diagnostics);
        }

        RefreshMod(mod);
        return new NtlmodResourceOperationResult
        {
            Ok = true,
            Path = target.WorkspacePath,
            Length = content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
            Diagnostics = diagnostics,
        };
    }

    private void CleanupTemporary(string? temporary, List<NtlmodWorkspaceDiagnostic> diagnostics,
        WorkspaceCandidate publication)
    {
        if (temporary is null) return;
        try
        {
            OnBeforeCleanup?.Invoke(temporary);
            if (!WorkspaceCoordination.SafeAncestors(temporary)) throw new IOException("unsafe temporary parent");
            publication.Discard();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.CleanupFailed, NtlmodWorkspaceSeverity.Error,
                "temporary file could not be removed: " + Describe(ex), NtlmodWorkspaceLayout.TempRelativePath));
        }
    }

    private bool EnsureParentDirectory(ModEntry mod, TargetPath target, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        var segments = target.RelativeInMod.Split('/');
        if (segments.Length <= 1) return true;

        var current = mod.RootFullPath;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (NtlmodArchivePaths.TryGetAttributes(current, out var attributes, out var error))
            {
                if (NtlmodArchivePaths.IsReparsePoint(attributes))
                {
                    diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                        "target parent chain contains a reparse point; the change is refused",
                        target.WorkspacePath, mod.Id));
                    return false;
                }
                if (!NtlmodArchivePaths.IsDirectory(attributes))
                {
                    diagnostics.Add(Diag(NtlmodResourceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                        "target parent chain contains a file, not a directory", target.WorkspacePath, mod.Id));
                    return false;
                }
                continue;
            }
            if (error is not null)
            {
                diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                    "target parent could not be inspected: " + error, target.WorkspacePath, mod.Id));
                return false;
            }
            try
            {
                Directory.CreateDirectory(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(Diag(NtlmodResourceCodes.WriteFailed, NtlmodWorkspaceSeverity.Error,
                    "target parent directory could not be created: " + Describe(ex), target.WorkspacePath, mod.Id));
                return false;
            }
        }
        return true;
    }

    private ModEntry? ResolveMod(string? modId, string? requestPath, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(modId))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "mod id is required", requestPath, null));
            return null;
        }

        // A snapshot can outlive an install or rollback. Never authorize a write from it.
        Refresh();
        if (_modLookup.TryGetValue(modId!, out var mod))
        {
            try
            {
                if (WorkspaceCoordination.Pending(_rootPath)) throw new IOException("pending installer work");
                var receipt = Path.Combine(_rootPath, ".ntl", "installer", "receipts", mod.DirName + ".json");
                if (!NtlmodArchivePaths.TryGetAttributes(receipt, out _, out var error) && error == null)
                    return mod;
                if (error != null) throw new IOException(error);
                diagnostics.Add(Diag("RES-INSTALLER-MANAGED", NtlmodWorkspaceSeverity.Error,
                    "installed Mods are managed by the installer; edit a separate authoring copy", requestPath, modId));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                diagnostics.Add(Diag("RES-OWNERSHIP-UNKNOWN", NtlmodWorkspaceSeverity.Error,
                    "installation ownership unavailable; check pending recovery first", requestPath, modId));
            }
            return null;
        }

        diagnostics.Add(Diag(NtlmodResourceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
            "mod '" + modId + "' is not present in this workspace", requestPath, modId));
        return null;
    }

    private bool TryResolveBoundedPath(ModEntry mod, string? rawPath, List<NtlmodWorkspaceDiagnostic> diagnostics,
        out TargetPath target)
    {
        target = new TargetPath();
        if (!TryNormalizeRequestedPath(rawPath, out var normalized, out var code, out var message))
        {
            diagnostics.Add(Diag(code, NtlmodWorkspaceSeverity.Error,
                message + " (raw: '" + (rawPath ?? "<null>") + "')", rawPath, mod.Id));
            return false;
        }

        string workspacePath;
        if (normalized.StartsWith(NtlmodWorkspaceLayout.ModsDirectoryName + "/", StringComparison.OrdinalIgnoreCase))
            workspacePath = normalized;
        else
            workspacePath = ModPrefix(mod) + normalized;

        var modDirectoryPath = NtlmodWorkspaceLayout.ModsDirectoryName + "/" + mod.DirName;
        if (string.Equals(workspacePath, modDirectoryPath, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                "target path is the mod directory itself, not a file inside it", workspacePath, mod.Id));
            return false;
        }

        var prefix = ModPrefix(mod);
        if (!workspacePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || workspacePath.Length <= prefix.Length)
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.PathEscape, NtlmodWorkspaceSeverity.Error,
                "target path is outside the mod directory '" + mod.DirName + "'", workspacePath, mod.Id));
            return false;
        }

        var relativeInMod = workspacePath.Substring(prefix.Length);
        if (relativeInMod.Length == 0 || relativeInMod.EndsWith("/", StringComparison.Ordinal) ||
            relativeInMod.Contains("//", StringComparison.Ordinal))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                "target path is not a file path", workspacePath, mod.Id));
            return false;
        }

        var canonical = prefix + relativeInMod;
        var fullPath = Path.Combine(mod.RootFullPath, relativeInMod.Replace('/', Path.DirectorySeparatorChar));
        if (!NtlmodWorkspacePaths.IsWithinRoot(mod.RootFullPath, fullPath) ||
            !NtlmodWorkspacePaths.IsWithinRoot(_rootPath, fullPath))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.PathEscape, NtlmodWorkspaceSeverity.Error,
                "resolved target path escapes the workspace root", canonical, mod.Id));
            return false;
        }

        if (!VerifyNoReparseChain(mod, relativeInMod, diagnostics, canonical)) return false;

        target = new TargetPath
        {
            WorkspacePath = canonical,
            RelativeInMod = relativeInMod,
            FullPath = fullPath,
        };
        return true;
    }

    private bool VerifyNoReparseChain(ModEntry mod, string relativeInMod, List<NtlmodWorkspaceDiagnostic> diagnostics,
        string workspacePath)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(mod.RootFullPath, out var rootAttributes, out var rootError))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.TargetMissing, NtlmodWorkspaceSeverity.Error,
                rootError is null ? "mod directory no longer exists" : "mod directory could not be inspected: " + rootError,
                workspacePath, mod.Id));
            return false;
        }
        if (NtlmodArchivePaths.IsReparsePoint(rootAttributes))
        {
            diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                "mod directory is a reparse point; the change is refused", workspacePath, mod.Id));
            return false;
        }

        var segments = relativeInMod.Split('/');
        var current = mod.RootFullPath;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (!NtlmodArchivePaths.TryGetAttributes(current, out var attributes, out var error))
            {
                if (error is not null)
                {
                    diagnostics.Add(Diag(NtlmodResourceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                        "path segment could not be inspected: " + error, workspacePath, mod.Id));
                    return false;
                }
                break; // Missing segment: nothing below it can exist.
            }
            if (NtlmodArchivePaths.IsReparsePoint(attributes))
            {
                diagnostics.Add(Diag(NtlmodResourceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                    "target parent chain contains a reparse point; the change is refused", workspacePath, mod.Id));
                return false;
            }
            var last = i == segments.Length - 1;
            if (!last && !NtlmodArchivePaths.IsDirectory(attributes))
            {
                diagnostics.Add(Diag(NtlmodResourceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                    "target parent chain contains a file, not a directory", workspacePath, mod.Id));
                return false;
            }
        }
        return true;
    }

    private void RefreshMod(ModEntry mod)
    {
        BuildModEntry(mod);
        BuildDeclarationChecks();
        RebuildModLookup();
        Commit(AssembleIndex(cacheStale: false, stalePaths: null, extras: null));
    }

    private static NtlmodResourceOperationResult Failure(string? path, List<NtlmodWorkspaceDiagnostic> diagnostics,
        string? sourcePath = null) => new()
    {
        Ok = false,
        Path = path,
        SourcePath = sourcePath,
        Diagnostics = diagnostics,
    };

    // ------------------------------------------------------------------ helpers

    private sealed class RootProbe
    {
        public bool Usable;
        public List<NtlmodWorkspaceDiagnostic> Diagnostics = new();
    }

    private RootProbe ProbeRoot()
    {
        var probe = new RootProbe();
        if (!NtlmodArchivePaths.TryGetAttributes(_rootPath, out var attributes, out var error))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.RootMissing, NtlmodWorkspaceSeverity.Error,
                error is null
                    ? "workspace root does not exist: " + _rootPath
                    : "workspace root could not be inspected: " + error, null, null, fatal: true));
            return probe;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.RootReparse, NtlmodWorkspaceSeverity.Error,
                "workspace root is a reparse point; it is not followed", null, null, fatal: true));
            return probe;
        }
        if (!NtlmodArchivePaths.IsDirectory(attributes))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.RootNotDirectory, NtlmodWorkspaceSeverity.Error,
                "workspace root is not a directory: " + _rootPath, null, null, fatal: true));
            return probe;
        }
        probe.Usable = true;

        var modsDirectory = Path.Combine(_rootPath, NtlmodWorkspaceLayout.ModsDirectoryName);
        if (!NtlmodArchivePaths.TryGetAttributes(modsDirectory, out var modsAttributes, out var modsError))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModsDirectoryMissing, NtlmodWorkspaceSeverity.Error,
                modsError is null
                    ? "workspace has no " + NtlmodWorkspaceLayout.ModsDirectoryName + " directory"
                    : "workspace mods directory could not be inspected: " + modsError,
                NtlmodWorkspaceLayout.ModsDirectoryName, null, fatal: true));
            probe.Usable = false;
            return probe;
        }
        if (NtlmodArchivePaths.IsReparsePoint(modsAttributes))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModsDirectoryReparse, NtlmodWorkspaceSeverity.Error,
                "workspace mods directory is a reparse point; it is not followed",
                NtlmodWorkspaceLayout.ModsDirectoryName, null, fatal: true));
            probe.Usable = false;
            return probe;
        }
        if (!NtlmodArchivePaths.IsDirectory(modsAttributes))
        {
            probe.Diagnostics.Add(Diag(NtlmodWorkspaceCodes.ModsDirectoryMissing, NtlmodWorkspaceSeverity.Error,
                "workspace mods entry is not a directory", NtlmodWorkspaceLayout.ModsDirectoryName, null, fatal: true));
            probe.Usable = false;
        }
        return probe;
    }

    private static bool TryNormalizeRequestedPath(string? raw, out string normalized, out string code, out string message)
    {
        normalized = "";
        code = NtlmodResourceCodes.InvalidPath;
        message = "path is not usable";
        if (string.IsNullOrWhiteSpace(raw))
        {
            message = "path is empty";
            return false;
        }

        var text = raw!.Replace('\\', '/');
        if (text.Length == 0)
        {
            message = "path is empty";
            return false;
        }
        if (text[0] == '/' || raw.StartsWith("\\\\", StringComparison.Ordinal) ||
            (text.Length >= 2 && IsAsciiLetter(text[0]) && text[1] == ':'))
        {
            code = NtlmodResourceCodes.PathEscape;
            message = "path must be relative to the workspace, not rooted, UNC or drive-qualified";
            return false;
        }
        foreach (var segment in text.Split('/'))
        {
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                code = NtlmodResourceCodes.PathEscape;
                message = "path must not contain a parent-directory segment";
                return false;
            }
        }
        if (!NtlmodWorkspacePaths.TryNormalizeRelative(text, out normalized, out var error))
        {
            message = error ?? "path is not a normalized relative path";
            return false;
        }
        return true;
    }

    private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static bool IsManifestRelative(string relativePath) =>
        string.Equals(relativePath, NtlmodWorkspaceLayout.ModManifestFileName, StringComparison.OrdinalIgnoreCase);

    private static string ModPrefix(ModEntry mod) => NtlmodWorkspaceLayout.ModsDirectoryName + "/" + mod.DirName + "/";

    private static string CombineRelative(string parent, string name) =>
        parent.Length == 0 ? name : parent + "/" + name;

    private static EnumerationOptions EnumerationOptions() => new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    private static NtlmodWorkspaceResourceRecord FileRecord(string workspacePath, long length, long ticks) => new()
    {
        Path = workspacePath,
        Kind = NtlmodResourceKind.File,
        Length = length,
    };

    private static long SafeLength(FileSystemInfo info)
    {
        try
        {
            return info is FileInfo file ? file.Length : new FileInfo(info.FullName).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static long SafeTicks(FileSystemInfo info)
    {
        try
        {
            return info.LastWriteTimeUtc.Ticks;
        }
        catch
        {
            return 0;
        }
    }

    private static string Describe(Exception exception) =>
        exception.GetType().Name + ": " + exception.Message;

    private static string DescribeManifestFailure(NtlmodManifestReadResult read)
    {
        var fatal = new List<string>();
        foreach (var diagnostic in read.Diagnostics)
        {
            if (diagnostic.Fatal && !fatal.Contains(diagnostic.Code, StringComparer.Ordinal))
                fatal.Add(diagnostic.Code);
        }
        return fatal.Count == 0
            ? " (exit " + read.ExitCode.ToString(CultureInfo.InvariantCulture) + ")"
            : " (" + string.Join(", ", fatal) + ")";
    }

    private static int RecordOrder(NtlmodWorkspaceResourceRecord left, NtlmodWorkspaceResourceRecord right)
    {
        var compared = string.CompareOrdinal(left.Path, right.Path);
        if (compared != 0) return compared;
        return left.Kind.CompareTo(right.Kind);
    }

    private static int DiagnosticOrder(NtlmodWorkspaceDiagnostic left, NtlmodWorkspaceDiagnostic right)
    {
        var compared = string.CompareOrdinal(left.Path ?? "", right.Path ?? "");
        if (compared != 0) return compared;
        compared = string.CompareOrdinal(left.Code, right.Code);
        if (compared != 0) return compared;
        compared = string.CompareOrdinal(left.ModId ?? "", right.ModId ?? "");
        if (compared != 0) return compared;
        compared = string.CompareOrdinal(left.Message, right.Message);
        if (compared != 0) return compared;
        return left.Severity.CompareTo(right.Severity);
    }

    private static NtlmodWorkspaceDiagnostic Diag(string code, NtlmodWorkspaceSeverity severity, string message,
        string? path = null, string? modId = null, bool fatal = false) => new()
    {
        Code = code,
        Severity = severity,
        Message = message,
        Path = path,
        ModId = modId,
        Fatal = fatal,
    };

    private sealed class ModEntry
    {
        public string DirName = "";
        public string Id = "";
        public string RootFullPath = "";
        public NtlmodManifest? Manifest;
        public List<NtlmodWorkspaceResourceRecord> Records = new();
        public Dictionary<string, long> Ticks = new(PathComparer);
        public List<NtlmodWorkspaceDiagnostic> Diagnostics = new();
        public Dictionary<string, DeclaredResource> Declarations = new(PathComparer);
    }

    private sealed class DeclaredResource
    {
        public DeclaredResource(string path, string workspacePath)
        {
            Path = path;
            WorkspacePath = workspacePath;
        }

        public string Path { get; }
        public string WorkspacePath { get; }
    }

    private sealed class RawEntry
    {
        public RawEntry(string relativePath, NtlmodResourceKind kind, long length, long ticks)
        {
            RelativePath = relativePath;
            Kind = kind;
            Length = length;
            Ticks = ticks;
        }

        public string RelativePath { get; }
        public NtlmodResourceKind Kind { get; }
        public long Length { get; }
        public long Ticks { get; }
    }

    private sealed class Frame
    {
        public Frame(string fullPath, string relativePath, int depth)
        {
            FullPath = fullPath;
            RelativePath = relativePath;
            Depth = depth;
        }

        public string FullPath { get; }
        public string RelativePath { get; }
        public int Depth { get; }
    }

    private sealed class TargetPath
    {
        public string WorkspacePath = "";
        public string RelativeInMod = "";
        public string FullPath = "";
    }
}
