using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Neutraled.Builder
{
    /// <summary>Raised when an NLS IR JSON document cannot be read.</summary>
    public sealed class NlsIrFormatException : Exception
    {
        public NlsIrFormatException(string message)
            : base(message)
        {
        }

        public NlsIrFormatException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// Deterministic JSON serializer for NLS IR documents. The writer fixes key order, indentation
    /// (two spaces), newlines (\n) and attribute ordering (ordinal), so two runs over the same
    /// document produce byte-identical output. The reader accepts its own output and ignores
    /// unknown fields for forward compatibility with Task129-134 passes.
    /// <para>
    /// Compatibility policy (C4 / Task134 fidelity boundary): the file format version stays 1 because
    /// <c>irVersion</c> and <c>sourceText</c> are additive fields - a pre-snapshot reader ignores them,
    /// and a post-snapshot reader accepts documents that lack them (downgrading to
    /// <see cref="NlsIrDocument.LegacyIrVersion"/> and a null snapshot). <c>irVersion</c> describes the
    /// content model (1 = no snapshot, 2 = optional snapshot); values above
    /// <see cref="NlsIrDocument.CurrentIrVersion"/> are rejected because newer content is not understood.
    /// </para>
    /// </summary>
    public static class NlsIrSerializer
    {
        public const string FormatName = "ntl-nls-ir";
        public const int FormatVersion = 1;

        public static string Serialize(NlsIrDocument? document)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"format\": ");
            AppendQuoted(sb, FormatName);
            sb.Append(",\n  \"version\": ");
            sb.Append(FormatVersion.ToString());
            sb.Append(",\n  \"irVersion\": ");
            sb.Append(document.IrVersion.ToString());
            sb.Append(",\n  \"language\": ");
            AppendQuoted(sb, NlsLanguages.ToId(document.Language));
            sb.Append(",\n  \"sourceFile\": ");
            AppendQuoted(sb, document.SourceFile);
            sb.Append(",\n  \"sourceText\": ");
            AppendQuoted(sb, document.SourceText);
            sb.Append(",\n");

            if (document.Diagnostics.Count == 0)
            {
                sb.Append("  \"diagnostics\": [],\n");
            }
            else
            {
                sb.Append("  \"diagnostics\": [\n");
                for (var i = 0; i < document.Diagnostics.Count; i++)
                {
                    AppendDiagnostic(sb, document.Diagnostics[i], i == document.Diagnostics.Count - 1);
                }

                sb.Append("  ],\n");
            }

            if (document.Units.Count == 0)
            {
                sb.Append("  \"units\": []\n");
            }
            else
            {
                sb.Append("  \"units\": [\n");
                for (var i = 0; i < document.Units.Count; i++)
                {
                    AppendUnit(sb, document.Units[i], 2, i == document.Units.Count - 1);
                }

                sb.Append("  ]\n");
            }

            sb.Append("}\n");
            return sb.ToString();
        }

        public static NlsIrDocument Deserialize(string? json)
        {
            if (json == null)
            {
                throw new ArgumentNullException(nameof(json));
            }

            JsonDocument parsed;
            try
            {
                parsed = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new NlsIrFormatException("NLS IR JSON is malformed: " + ex.Message, ex);
            }

            using (parsed)
            {
                var root = parsed.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new NlsIrFormatException("NLS IR document must be a JSON object");
                }

                if (!root.TryGetProperty("format", out var format) ||
                    format.ValueKind != JsonValueKind.String ||
                    !string.Equals(format.GetString(), FormatName, StringComparison.Ordinal))
                {
                    throw new NlsIrFormatException("NLS IR 'format' must be '" + FormatName + "'");
                }

                if (!root.TryGetProperty("version", out var version) ||
                    version.ValueKind != JsonValueKind.Number ||
                    !version.TryGetInt32(out var versionNumber) ||
                    versionNumber != FormatVersion)
                {
                    throw new NlsIrFormatException("unsupported NLS IR version, expected " + FormatVersion.ToString());
                }

                var irVersion = NlsIrDocument.LegacyIrVersion;
                if (root.TryGetProperty("irVersion", out var irVersionElement))
                {
                    if (irVersionElement.ValueKind != JsonValueKind.Number ||
                        !irVersionElement.TryGetInt32(out irVersion) ||
                        irVersion < NlsIrDocument.LegacyIrVersion ||
                        irVersion > NlsIrDocument.CurrentIrVersion)
                    {
                        throw new NlsIrFormatException(
                            "unsupported NLS IR content version, expected " +
                            NlsIrDocument.LegacyIrVersion.ToString() + ".." +
                            NlsIrDocument.CurrentIrVersion.ToString());
                    }
                }

                var language = NlsLanguage.Gml;
                if (root.TryGetProperty("language", out var languageElement) && languageElement.ValueKind == JsonValueKind.String)
                {
                    if (!NlsLanguages.TryParse(languageElement.GetString(), out language))
                    {
                        throw new NlsIrFormatException("unknown NLS IR language id");
                    }
                }

                var document = new NlsIrDocument { Language = language, IrVersion = irVersion };
                if (root.TryGetProperty("sourceFile", out var sourceFile) && sourceFile.ValueKind == JsonValueKind.String)
                {
                    document.SourceFile = sourceFile.GetString() ?? string.Empty;
                }

                if (root.TryGetProperty("sourceText", out var sourceText))
                {
                    if (sourceText.ValueKind == JsonValueKind.String)
                    {
                        document.SourceText = sourceText.GetString();
                    }
                    else if (sourceText.ValueKind != JsonValueKind.Null)
                    {
                        throw new NlsIrFormatException("NLS IR 'sourceText' must be a string or null");
                    }
                }

                if (root.TryGetProperty("diagnostics", out var diagnostics) && diagnostics.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in diagnostics.EnumerateArray())
                    {
                        document.Diagnostics.Add(ReadDiagnostic(element));
                    }
                }

                if (root.TryGetProperty("units", out var units) && units.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in units.EnumerateArray())
                    {
                        document.Units.Add(ReadUnit(element, language));
                    }
                }

                return document;
            }
        }

        private static void AppendDiagnostic(StringBuilder sb, NlsParseDiagnostic diagnostic, bool isLast)
        {
            sb.Append("    { \"code\": ");
            AppendQuoted(sb, diagnostic.Code);
            sb.Append(", \"severity\": ");
            AppendQuoted(sb, SeverityId(diagnostic.Severity));
            sb.Append(", \"message\": ");
            AppendQuoted(sb, diagnostic.Message);
            sb.Append(", \"span\": ");
            AppendSpan(sb, diagnostic.Span);
            sb.Append(" }");
            if (!isLast)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        private static void AppendUnit(StringBuilder sb, NlsIrUnit unit, int indent, bool isLast)
        {
            var pad = new string(' ', indent * 2);
            var innerPad = new string(' ', (indent + 1) * 2);
            sb.Append(pad).Append("{\n");
            sb.Append(innerPad).Append("\"kind\": ");
            AppendQuoted(sb, NlsIrKinds.ToId(unit.Kind));
            sb.Append(",\n");
            sb.Append(innerPad).Append("\"span\": ");
            AppendSpan(sb, unit.Span);
            sb.Append(",\n");
            sb.Append(innerPad).Append("\"sourceLanguage\": ");
            AppendQuoted(sb, NlsLanguages.ToId(unit.SourceLanguage));
            sb.Append(",\n");
            sb.Append(innerPad).Append("\"name\": ");
            AppendQuoted(sb, unit.Name);
            sb.Append(",\n");
            sb.Append(innerPad).Append("\"value\": ");
            AppendQuoted(sb, unit.Value);
            sb.Append(",\n");

            if (unit.Attributes.Count == 0)
            {
                sb.Append(innerPad).Append("\"attributes\": {},\n");
            }
            else
            {
                sb.Append(innerPad).Append("\"attributes\": {\n");
                var keys = new List<string>(unit.Attributes.Keys);
                keys.Sort(StringComparer.Ordinal);
                for (var i = 0; i < keys.Count; i++)
                {
                    sb.Append(innerPad).Append("  ");
                    AppendQuoted(sb, keys[i]);
                    sb.Append(": ");
                    AppendQuoted(sb, unit.Attributes[keys[i]]);
                    if (i < keys.Count - 1)
                    {
                        sb.Append(',');
                    }

                    sb.Append('\n');
                }

                sb.Append(innerPad).Append("},\n");
            }

            if (unit.Children.Count == 0)
            {
                sb.Append(innerPad).Append("\"children\": []\n");
            }
            else
            {
                sb.Append(innerPad).Append("\"children\": [\n");
                for (var i = 0; i < unit.Children.Count; i++)
                {
                    AppendUnit(sb, unit.Children[i], indent + 2, i == unit.Children.Count - 1);
                }

                sb.Append(innerPad).Append("]\n");
            }

            sb.Append(pad).Append('}');
            if (!isLast)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        private static void AppendSpan(StringBuilder sb, NlsSpan span)
        {
            sb.Append("{ \"startLine\": ").Append(span.StartLine.ToString());
            sb.Append(", \"startColumn\": ").Append(span.StartColumn.ToString());
            sb.Append(", \"endLine\": ").Append(span.EndLine.ToString());
            sb.Append(", \"endColumn\": ").Append(span.EndColumn.ToString());
            sb.Append(", \"startOffset\": ").Append(span.StartOffset.ToString());
            sb.Append(", \"length\": ").Append(span.Length.ToString());
            sb.Append(" }");
        }

        private static void AppendQuoted(StringBuilder sb, string? value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\b':
                        sb.Append("\\b");
                        break;
                    case '\f':
                        sb.Append("\\f");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            sb.Append('"');
        }

        private static NlsParseDiagnostic ReadDiagnostic(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new NlsIrFormatException("NLS IR diagnostic must be a JSON object");
            }

            var code = ReadString(element, "code") ?? string.Empty;
            var message = ReadString(element, "message") ?? string.Empty;
            var severity = ParseSeverity(ReadString(element, "severity"));
            var span = element.TryGetProperty("span", out var spanElement) ? ReadSpan(spanElement) : default;
            return new NlsParseDiagnostic(code, severity, message, span);
        }

        private static NlsIrUnit ReadUnit(JsonElement element, NlsLanguage fallbackLanguage)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new NlsIrFormatException("NLS IR unit must be a JSON object");
            }

            var kindId = ReadString(element, "kind");
            if (!NlsIrKinds.TryParse(kindId, out var kind))
            {
                throw new NlsIrFormatException("unknown NLS IR unit kind '" + (kindId ?? "<null>") + "'");
            }

            var language = fallbackLanguage;
            var languageId = ReadString(element, "sourceLanguage");
            if (languageId != null && NlsLanguages.TryParse(languageId, out var parsedLanguage))
            {
                language = parsedLanguage;
            }

            var unit = new NlsIrUnit(kind, element.TryGetProperty("span", out var spanElement) ? ReadSpan(spanElement) : default, language)
            {
                Name = ReadString(element, "name"),
                Value = ReadString(element, "value"),
            };

            if (element.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in attributes.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        throw new NlsIrFormatException("NLS IR attribute '" + property.Name + "' must be a string");
                    }

                    unit.Attributes[property.Name] = property.Value.GetString() ?? string.Empty;
                }
            }

            if (element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    unit.Children.Add(ReadUnit(child, language));
                }
            }

            return unit;
        }

        private static NlsSpan ReadSpan(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            return new NlsSpan(
                ReadInt(element, "startLine"),
                ReadInt(element, "startColumn"),
                ReadInt(element, "endLine"),
                ReadInt(element, "endColumn"),
                ReadInt(element, "startOffset", -1),
                ReadInt(element, "length", -1));
        }

        private static int ReadInt(JsonElement element, string name, int fallback = 0)
        {
            if (element.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var number))
            {
                return number;
            }

            return fallback;
        }

        private static string? ReadString(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                throw new NlsIrFormatException("NLS IR field '" + name + "' must be a string or null");
            }

            return value.GetString();
        }

        private static string SeverityId(NlsSeverity severity)
        {
            switch (severity)
            {
                case NlsSeverity.Error: return "error";
                case NlsSeverity.Warning: return "warning";
                default: return "info";
            }
        }

        private static NlsSeverity ParseSeverity(string? id)
        {
            switch (id)
            {
                case "error": return NlsSeverity.Error;
                case "warning": return NlsSeverity.Warning;
                case "info": return NlsSeverity.Info;
                default:
                    throw new NlsIrFormatException("unknown NLS IR severity '" + (id ?? "<null>") + "'");
            }
        }
    }
}
