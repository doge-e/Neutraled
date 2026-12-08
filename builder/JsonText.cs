// Neutraled.Builder.JsonText - read-only JSON text reader (Task117-A first implementation slice).
//
// Scope of this slice (deliberately narrow):
//   * parse JSON text and expose the rebuilt node graph (unknown fields are preserved as data);
//   * fail deterministically on invalid JSON (stable error code plus 1-based line/column);
//   * report duplicate object keys as JSON Pointer paths; the value follows last-one-wins and this
//     slice makes no policy decision (reject / warn / self-heal is up to the caller).
//
// NOT in this slice (owned elsewhere, not decided here):
//   * project.json field semantics, schemaVersion normalization, the diagnostics envelope and exit codes;
//   * paths, dataSource probing, .ntl/, locks, write-back, atomic save;
//   * tolerance for comments or trailing commas (strict RFC 8259 JSON only; that decision is still open).
//
// BCL-only on purpose: the file compiles standalone (tools/json-text-test.ps1 links this single file),
// so a future Task117 library can move it without dragging Paths/Lang/UTMT along. No file IO is performed.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Root kind of a successfully parsed JSON text (project.json requires Object; that check belongs to the loader).</summary>
public enum JsonTextRootKind
{
    None = 0,
    Object,
    Array,
    String,
    Number,
    Boolean,
    Null,
}

/// <summary>Stable result of <see cref="JsonText.Read(string?)"/>. Empty (<c>Ok=true</c>) input never occurs.</summary>
public sealed class JsonTextReadResult
{
    /// <summary>True when the text parsed; <see cref="Root"/>/<see cref="RootKind"/> are then meaningful.</summary>
    public bool Ok { get; init; }

    /// <summary>Rebuilt node graph; unknown object members are preserved verbatim as data. Null only for JSON null.</summary>
    public JsonNode? Root { get; init; }

    public JsonTextRootKind RootKind { get; init; }

    /// <summary>Stable machine code on failure: json-null-text | json-empty-text | json-syntax.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Human message on failure (do not assert on its exact text; the code/position are the contract).</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>1-based line of the syntax error; 0 when unknown.</summary>
    public int ErrorLine { get; init; }

    /// <summary>1-based column (UTF-8 byte offset within the line, as reported by System.Text.Json); 0 when unknown.</summary>
    public int ErrorColumn { get; init; }

    /// <summary>Object member paths that appeared more than once, as RFC 6901 JSON Pointers (e.g. "/settings/a").</summary>
    public IReadOnlyList<string> DuplicateKeyPaths { get; init; } = Array.Empty<string>();
}

/// <summary>Stable error codes of <see cref="JsonText"/>.</summary>
public static class JsonTextErrors
{
    public const string NullText = "json-null-text";
    public const string EmptyText = "json-empty-text";
    public const string Syntax = "json-syntax";
}

/// <summary>Read-only JSON text reader. Stateless and thread-safe; never touches the file system.</summary>
public static class JsonText
{
    /// <summary>Parse JSON text. Strict RFC 8259 syntax: comments and trailing commas are rejected.
    /// System.Text.Json's default depth limit (64) applies; exceeding it is reported as json-syntax.</summary>
    public static JsonTextReadResult Read(string? text)
    {
        if (text is null) return Fail(JsonTextErrors.NullText, "text is null", 0, 0);
        if (text.AsSpan().Trim().IsEmpty) return Fail(JsonTextErrors.EmptyText, "text is empty or whitespace", 0, 0);

        try
        {
            using var doc = JsonDocument.Parse(text);
            var duplicates = new List<string>();
            var root = Rebuild(doc.RootElement, string.Empty, duplicates);
            return new JsonTextReadResult
            {
                Ok = true,
                Root = root,
                RootKind = KindOf(doc.RootElement.ValueKind),
                DuplicateKeyPaths = duplicates,
            };
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber.HasValue ? (int)ex.LineNumber.Value + 1 : 0;
            var column = ex.BytePositionInLine.HasValue ? (int)ex.BytePositionInLine.Value + 1 : 0;
            return Fail(JsonTextErrors.Syntax, ex.Message, line, column);
        }
    }

    private static JsonTextReadResult Fail(string code, string message, int line, int column) => new()
    {
        Ok = false,
        Root = null,
        RootKind = JsonTextRootKind.None,
        ErrorCode = code,
        ErrorMessage = message,
        ErrorLine = line,
        ErrorColumn = column,
        DuplicateKeyPaths = Array.Empty<string>(),
    };

    private static JsonNode? Rebuild(JsonElement element, string pointer, List<string> duplicates)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var obj = new JsonObject();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    var child = pointer + "/" + EscapePointer(prop.Name);
                    if (!seen.Add(prop.Name)) duplicates.Add(child);
                    obj[prop.Name] = Rebuild(prop.Value, child, duplicates);
                }
                return obj;
            }
            case JsonValueKind.Array:
            {
                var arr = new JsonArray();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    arr.Add(Rebuild(item, pointer + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), duplicates));
                    index++;
                }
                return arr;
            }
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            default:
                // Keep numbers exactly as written (JsonNode.Parse on the raw token preserves the payload).
                return JsonNode.Parse(element.GetRawText());
        }
    }

    private static JsonTextRootKind KindOf(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => JsonTextRootKind.Object,
        JsonValueKind.Array => JsonTextRootKind.Array,
        JsonValueKind.String => JsonTextRootKind.String,
        JsonValueKind.Number => JsonTextRootKind.Number,
        JsonValueKind.True or JsonValueKind.False => JsonTextRootKind.Boolean,
        JsonValueKind.Null => JsonTextRootKind.Null,
        _ => JsonTextRootKind.None,
    };

    private static string EscapePointer(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
