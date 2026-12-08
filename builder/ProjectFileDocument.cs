// Neutraled.Builder.ProjectFileDocument - project.json loading slice (Task117-A / P2-R8).
//
// This file implements the read-only loading pipeline described by PROJECT_MODEL.md 5.2:
//   stage 0  bytes -> text (ProjectFileReader) -> JSON text (JsonText.Read)
//   stage 1  schemaVersion normalization (integer 1 / missing / 1.x strings)
//   stage 2  structural checks (root kind, required fields, value types) -- a deliberate SUBSET of the
//            JSON Schema document; this slice does not embed a JSON Schema validator
//   stage 3  a few semantic checks that the contract states in prose (id shape, displayName bounds,
//            dataSource kind enum / custom has at least one source)
//
// Deliberately NOT implemented here (see reports and contract 8.1/8.2 for ownership):
//   * path rules (6.1-6.3), dataSource probing (6.4-6.5), .ntl/, locks, write-back, atomic save;
//   * languageUnits element semantics (Task118), diagnostics envelope/sorting/exit-code arbitration (Task121);
//   * duplicate-key policy (C-08 is still Proposed): duplicate pointers are exposed as data and never
//     turned into a diagnostic here.
//
// BCL-only on purpose (JsonText + System.Text.Json), so tools/project-file-test.ps1 can link
// ProjectFileReader.cs + JsonText.cs + this file into a standalone test host.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace Neutraled.Builder;

/// <summary>One loader diagnostic. Codes are the nls-proj-* codes of PROJECT_MODEL.md 7.2.</summary>
public sealed class ProjectDiagnostic
{
    public required string Code { get; init; }
    public required string Severity { get; init; }
    public required string Message { get; init; }

    /// <summary>RFC 6901 JSON Pointer into project.json; empty string for the document root.</summary>
    public string Pointer { get; init; } = string.Empty;

    /// <summary>True when this diagnostic makes the file unloadable (exit code 3). Not part of the wire format.</summary>
    public bool Fatal { get; init; }
}

/// <summary>Result of the project.json loading slice (read-only; never writes and never probes the file system).</summary>
public sealed class ProjectFileLoadResult
{
    /// <summary>True when there are no diagnostics with severity "error" (exit code 0).</summary>
    public bool Ok { get; init; }

    /// <summary>True when the file can be shown/loaded (exit code 0 or 2; false means unloadable, exit code 3).</summary>
    public bool Loadable { get; init; }

    /// <summary>0 = clean, 2 = loadable with errors, 3 = unloadable.</summary>
    public int ExitCode { get; init; }

    /// <summary>Parsed node graph (unknown fields preserved as data); null when stage 0 failed.</summary>
    public JsonNode? Root { get; init; }

    /// <summary>Normalized version after stage 1 (e.g. "1.0"); null when stage 0 failed.</summary>
    public string? SchemaVersion { get; init; }

    public IReadOnlyList<ProjectDiagnostic> Diagnostics { get; init; } = Array.Empty<ProjectDiagnostic>();

    /// <summary>Duplicate object-key pointers reported by JsonText (data only; policy belongs to Task121 / C-08).</summary>
    public IReadOnlyList<string> DuplicateKeyPaths { get; init; } = Array.Empty<string>();

    /// <summary>Bytes read from disk; 0 for in-memory text input.</summary>
    public int ByteLength { get; init; }

    public bool WasEmptyFile { get; init; }
}

/// <summary>Read-only project.json loading slice. Stateless and thread-safe.</summary>
public static class ProjectFileLoader
{
    private static readonly System.Text.RegularExpressions.Regex VersionPattern = new(
        "^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex IdPattern = new(
        "^[a-z0-9][a-z0-9._-]*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Load a project.json from disk through the production byte-to-text layer.</summary>
    public static ProjectFileLoadResult Load(string? path)
    {
        var read = ProjectFileReader.ReadText(path);
        if (!read.Ok)
        {
            var diag = new ProjectDiagnostic
            {
                Code = read.ErrorCode ?? ProjectFileErrorCodes.IoRead,
                Severity = "error",
                Message = read.ErrorMessage ?? "project file could not be read",
                Pointer = string.Empty,
                Fatal = true,
            };
            return Unloadable(new[] { diag }, read.ByteLength, read.WasEmptyFile, Array.Empty<string>());
        }

        return LoadText(read.Text!, read.ByteLength, read.WasEmptyFile);
    }

    /// <summary>Load project JSON already decoded to text (the same checks as <see cref="Load"/> after stage 0).</summary>
    public static ProjectFileLoadResult LoadText(string? text, int byteLength = 0, bool wasEmptyFile = false)
    {
        var diagnostics = new List<ProjectDiagnostic>();

        // ---- stage 0: JSON text ----
        var parsed = JsonText.Read(text);
        if (!parsed.Ok)
        {
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = "nls-proj-json-malformed",
                Severity = "error",
                Message = "JSON text is not consumable (" + (parsed.ErrorCode ?? "json-syntax") + "): " + (parsed.ErrorMessage ?? "invalid JSON")
                          + (parsed.ErrorLine > 0 ? " at line " + parsed.ErrorLine.ToString(CultureInfo.InvariantCulture) + ", column " + parsed.ErrorColumn.ToString(CultureInfo.InvariantCulture) : string.Empty),
                Pointer = string.Empty,
                Fatal = true,
            });
            return Unloadable(diagnostics, byteLength, wasEmptyFile, Array.Empty<string>());
        }

        if (parsed.RootKind != JsonTextRootKind.Object)
        {
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = "nls-proj-field-invalid",
                Severity = "error",
                Message = "project root must be a JSON object, got " + parsed.RootKind.ToString(),
                Pointer = string.Empty,
                Fatal = true,
            });
            return Unloadable(diagnostics, byteLength, wasEmptyFile, parsed.DuplicateKeyPaths);
        }

        var root = parsed.Root!.AsObject();
        var loadable = true;
        var version = NormalizeVersion(root, diagnostics, ref loadable);

        // ---- stage 2/3: structural subset of the schema plus the prose rules this slice owns ----
        CheckStructural(root, diagnostics, ref loadable);

        var fatal = diagnostics.Any(d => d.Fatal);
        var hasError = diagnostics.Any(d => d.Severity == "error");
        var exitCode = fatal ? 3 : hasError ? 2 : 0;

        return new ProjectFileLoadResult
        {
            Ok = exitCode == 0,
            Loadable = exitCode < 3,
            ExitCode = exitCode,
            Root = root,
            SchemaVersion = version,
            Diagnostics = diagnostics,
            DuplicateKeyPaths = parsed.DuplicateKeyPaths,
            ByteLength = byteLength,
            WasEmptyFile = wasEmptyFile,
        };
    }

    private static string? NormalizeVersion(JsonObject root, List<ProjectDiagnostic> diagnostics, ref bool loadable)
    {
        if (!root.TryGetPropertyValue("schemaVersion", out var node) || node is null)
        {
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = "nls-proj-version-missing",
                Severity = "warning",
                Message = "schemaVersion is missing; a missing version is read as 1.0 with a warning (contract 5.1/5.3)",
                Pointer = "/schemaVersion",
            });
            return "1.0";
        }

        var kind = node.GetValueKind();
        if (kind == JsonValueKind.String)
        {
            var s = node.GetValue<string>();
            if (s.Length > 16)
                return MalformedVersion(diagnostics, ref loadable, "schemaVersion is longer than 16 characters");

            var match = VersionPattern.Match(s);
            if (!match.Success)
                return MalformedVersion(diagnostics, ref loadable, "schemaVersion '" + s + "' is not major.minor");

            var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (major != 1)
            {
                diagnostics.Add(new ProjectDiagnostic
                {
                    Code = "nls-proj-version-unsupported",
                    Severity = "error",
                    Message = "schemaVersion major version " + major.ToString(CultureInfo.InvariantCulture) + " is not supported by this loader (major 1 only)",
                    Pointer = "/schemaVersion",
                    Fatal = true,
                });
                loadable = false;
                return s;
            }
            if (minor > 0)
            {
                diagnostics.Add(new ProjectDiagnostic
                {
                    Code = "nls-proj-version-minor-unknown",
                    Severity = "warning",
                    Message = "schemaVersion " + s + " has a newer minor version than this loader knows (1.0); reading with the 1.0 rules",
                    Pointer = "/schemaVersion",
                });
            }
            return s;
        }

        if (kind == JsonValueKind.Number)
        {
            var raw = node.ToJsonString();
            if (raw == "1")
            {
                diagnostics.Add(new ProjectDiagnostic
                {
                    Code = "nls-proj-version-legacy",
                    Severity = "info",
                    Message = "integer schemaVersion 1 is a legacy form; normalized to string 1.0 for reading",
                    Pointer = "/schemaVersion",
                });
                return "1.0";
            }
            return MalformedVersion(diagnostics, ref loadable,
                "numeric schemaVersion " + raw + " is not a legacy form this loader accepts (only integer 1)");
        }

        return MalformedVersion(diagnostics, ref loadable,
            "schemaVersion must be a major.minor string; got JSON " + kind.ToString());
    }

    private static string? MalformedVersion(List<ProjectDiagnostic> diagnostics, ref bool loadable, string message)
    {
        diagnostics.Add(new ProjectDiagnostic
        {
            Code = "nls-proj-version-malformed",
            Severity = "error",
            Message = message,
            Pointer = "/schemaVersion",
            Fatal = true,
        });
        loadable = false;
        return null;
    }

    private static void CheckStructural(JsonObject root, List<ProjectDiagnostic> diagnostics, ref bool loadable)
    {
        // id: required string, ^[a-z0-9][a-z0-9._-]*$, 1..64
        if (!root.TryGetPropertyValue("id", out var idNode) || idNode is null)
            AddRequired(diagnostics, "/id", "id", ref loadable);
        else if (!TryGetString(idNode, out var id))
            AddType(diagnostics, "/id", "id", "string", ref loadable);
        else if (id.Length < 1 || id.Length > 64 || !IdPattern.IsMatch(id))
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = "nls-proj-id-invalid",
                Severity = "error",
                Message = "id must be 1-64 characters matching ^[a-z0-9][a-z0-9._-]*$",
                Pointer = "/id",
            });

        // displayName: required string, 1..128, non-blank, no control characters
        if (!root.TryGetPropertyValue("displayName", out var nameNode) || nameNode is null)
            AddRequired(diagnostics, "/displayName", "displayName", ref loadable);
        else if (!TryGetString(nameNode, out var name))
            AddType(diagnostics, "/displayName", "displayName", "string", ref loadable);
        else if (name.Length < 1 || name.Length > 128 || name.Trim().Length == 0 || name.Any(char.IsControl))
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = "nls-proj-field-invalid",
                Severity = "error",
                Message = "displayName must be 1-128 non-blank characters without control characters",
                Pointer = "/displayName",
            });

        // dataSource: required object with kind enum steam|custom; custom needs gameRoot or dataWin
        if (!root.TryGetPropertyValue("dataSource", out var dsNode) || dsNode is null)
        {
            AddRequired(diagnostics, "/dataSource", "dataSource", ref loadable);
        }
        else if (dsNode is not JsonObject ds)
        {
            AddType(diagnostics, "/dataSource", "dataSource", "object", ref loadable);
        }
        else
        {
            if (!ds.TryGetPropertyValue("kind", out var kindNode) || kindNode is null)
                AddRequired(diagnostics, "/dataSource/kind", "dataSource.kind", ref loadable);
            else if (!TryGetString(kindNode, out var kind))
                AddType(diagnostics, "/dataSource/kind", "dataSource.kind", "string", ref loadable);
            else if (kind != "steam" && kind != "custom")
                diagnostics.Add(new ProjectDiagnostic
                {
                    Code = "nls-proj-field-invalid",
                    Severity = "error",
                    Message = "dataSource.kind must be steam or custom",
                    Pointer = "/dataSource/kind",
                });

            var hasGameRoot = ds.TryGetPropertyValue("gameRoot", out var grNode) && grNode is not null;
            if (hasGameRoot && !TryGetString(grNode!, out _))
                AddType(diagnostics, "/dataSource/gameRoot", "dataSource.gameRoot", "string", ref loadable);
            var hasDataWin = ds.TryGetPropertyValue("dataWin", out var dwNode) && dwNode is not null;
            if (hasDataWin && !TryGetString(dwNode!, out _))
                AddType(diagnostics, "/dataSource/dataWin", "dataSource.dataWin", "string", ref loadable);

            if (ds.TryGetPropertyValue("kind", out var k2) && TryGetString(k2, out var kindText)
                && kindText == "custom" && !hasGameRoot && !hasDataWin)
                diagnostics.Add(new ProjectDiagnostic
                {
                    Code = "nls-proj-field-invalid",
                    Severity = "error",
                    Message = "dataSource.kind=custom requires at least one of gameRoot or dataWin",
                    Pointer = "/dataSource",
                });
        }

        // Optional arrays/objects: wrong types are loadable errors (exit 2), not fatal.
        if (root.TryGetPropertyValue("languageUnits", out var luNode) && luNode is not null)
        {
            if (luNode is not JsonArray lu)
                AddOptionalType(diagnostics, "/languageUnits", "languageUnits", "array");
            else
                for (var i = 0; i < lu.Count; i++)
                    if (lu[i] is not JsonObject)
                        AddOptionalType(diagnostics, "/languageUnits/" + i.ToString(CultureInfo.InvariantCulture),
                            "languageUnits[" + i.ToString(CultureInfo.InvariantCulture) + "]", "object");
        }

        if (root.TryGetPropertyValue("mods", out var modsNode) && modsNode is not null)
        {
            if (modsNode is not JsonArray mods)
                AddOptionalType(diagnostics, "/mods", "mods", "array");
            else
                for (var i = 0; i < mods.Count; i++)
                {
                    var pointer = "/mods/" + i.ToString(CultureInfo.InvariantCulture);
                    if (mods[i] is not JsonObject mod)
                    {
                        AddOptionalType(diagnostics, pointer, "mods[" + i.ToString(CultureInfo.InvariantCulture) + "]", "object");
                        continue;
                    }
                    if (!mod.TryGetPropertyValue("path", out var pathNode) || pathNode is null)
                        diagnostics.Add(new ProjectDiagnostic
                        {
                            Code = "nls-proj-required-field-missing",
                            Severity = "error",
                            Message = "mods[].path is required",
                            Pointer = pointer + "/path",
                        });
                    else if (!TryGetString(pathNode, out _))
                        AddOptionalType(diagnostics, pointer + "/path", "mods[].path", "string");
                }
        }

        if (root.TryGetPropertyValue("settings", out var settingsNode) && settingsNode is not null)
        {
            if (settingsNode is not JsonObject settings)
            {
                AddOptionalType(diagnostics, "/settings", "settings", "object");
            }
            else if (settings.TryGetPropertyValue("autoDetectDataSource", out var autoNode) && autoNode is not null
                     && !TryGetBool(autoNode, out _))
            {
                AddOptionalType(diagnostics, "/settings/autoDetectDataSource", "settings.autoDetectDataSource", "boolean");
            }
        }
    }

    private static void AddRequired(List<ProjectDiagnostic> diagnostics, string pointer, string field, ref bool loadable)
    {
        diagnostics.Add(new ProjectDiagnostic
        {
            Code = "nls-proj-required-field-missing",
            Severity = "error",
            Message = "required field '" + field + "' is missing",
            Pointer = pointer,
            Fatal = true,
        });
        loadable = false;
    }

    private static void AddType(List<ProjectDiagnostic> diagnostics, string pointer, string field, string expected, ref bool loadable)
    {
        diagnostics.Add(new ProjectDiagnostic
        {
            Code = "nls-proj-field-type",
            Severity = "error",
            Message = "field '" + field + "' must be a JSON " + expected,
            Pointer = pointer,
            Fatal = true,
        });
        loadable = false;
    }

    private static void AddOptionalType(List<ProjectDiagnostic> diagnostics, string pointer, string field, string expected)
        => diagnostics.Add(new ProjectDiagnostic
        {
            Code = "nls-proj-field-type",
            Severity = "error",
            Message = "field '" + field + "' must be a JSON " + expected,
            Pointer = pointer,
        });

    private static bool TryGetString(JsonNode? node, out string value)
    {
        if (node is not null && node.GetValueKind() == JsonValueKind.String)
        {
            value = node.GetValue<string>();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryGetBool(JsonNode? node, out bool value)
    {
        if (node is not null && node.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            value = node.GetValue<bool>();
            return true;
        }
        value = false;
        return false;
    }

    private static ProjectFileLoadResult Unloadable(IReadOnlyList<ProjectDiagnostic> diagnostics, int byteLength, bool wasEmptyFile,
        IReadOnlyList<string> duplicates) => new()
    {
        Ok = false,
        Loadable = false,
        ExitCode = 3,
        Root = null,
        SchemaVersion = null,
        Diagnostics = diagnostics,
        DuplicateKeyPaths = duplicates,
        ByteLength = byteLength,
        WasEmptyFile = wasEmptyFile,
    };

}
