using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder
{
    // Task118 (P2-R8) candidate implementation slice for the LanguageUnit record.
    // Scope: the uncontroversial parts of docs/contracts/NLS_LANGUAGE_UNIT.md (0.1.0-proposed).
    // Deliberately NOT implemented here: Project/Session/GameData ownership (B-10), the project
    // schemaVersion normalizer (C-01/B-02), the diagnostic envelope/sorting/exit codes
    // (B-11/P-03/P-04/P-10), locale aliasing (P-11), write-back, and any persistence path.
    // This file is BCL-only and must stay copyable into a future Task117 library.

    public static class LanguageUnitDomains
    {
        public const string BuilderSource = "builder.source";
        public const string GameSymbol = "game.symbol";
        public const string VanillaText = "vanilla.text";

        public static bool IsKnown(string? domain) =>
            domain == BuilderSource || domain == GameSymbol || domain == VanillaText;
    }

    public static class LanguageUnitStates
    {
        public const string Translated = "translated";
        public const string SourceFallback = "source-fallback";
        public const string Missing = "missing";
        public const string SameAsSource = "same-as-source";
        public const string Stale = "stale";
        public const string Rejected = "rejected";

        private static readonly string[] All =
        {
            Translated, SourceFallback, Missing, SameAsSource, Stale, Rejected,
        };

        public static bool IsKnown(string? state) => state != null && Array.IndexOf(All, state) >= 0;

        public static IReadOnlyList<string> KnownStates => All;
    }

    /// <summary>
    /// unitId = domain + ":" + key, without a locale. Parsing splits on the FIRST colon only,
    /// so keys may contain additional colons, spaces and braces. The key field remains
    /// authoritative; no code may re-derive the key by parsing unitId.
    /// </summary>
    public readonly struct LanguageUnitId : IEquatable<LanguageUnitId>
    {
        public LanguageUnitId(string domain, string key)
        {
            // Syntax-only construction: whether the domain is one of the three contracted values
            // is a semantic check performed by the reader (LanguageUnitErrorCodes.DomainUnknown).
            if (string.IsNullOrEmpty(domain))
                throw new ArgumentException("language-unit domain must be non-empty", nameof(domain));
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("language-unit key must be non-empty", nameof(key));
            Domain = domain;
            Key = key;
        }

        public string Domain { get; }

        public string Key { get; }

        public string Full => Domain + ":" + Key;

        public static bool TryParse(string? text, out LanguageUnitId id)
        {
            id = default;
            if (string.IsNullOrEmpty(text)) return false;
            int colon = text.IndexOf(':');
            if (colon <= 0 || colon == text.Length - 1) return false;
            string domain = text.Substring(0, colon);
            if (!IsValidDomain(domain)) return false;
            id = new LanguageUnitId(domain, text.Substring(colon + 1));
            return true;
        }

        internal static bool IsValidDomain(string s)
        {
            if (s.Length == 0 || s.Length > 64) return false;
            if (s[0] < 'a' || s[0] > 'z') return false;
            for (int i = 1; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        public override string ToString() => Full;

        public bool Equals(LanguageUnitId other) => Domain == other.Domain && Key == other.Key;

        public override bool Equals(object? obj) => obj is LanguageUnitId other && Equals(other);

        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Full);

        public static bool operator ==(LanguageUnitId left, LanguageUnitId right) => left.Equals(right);

        public static bool operator !=(LanguageUnitId left, LanguageUnitId right) => !left.Equals(right);
    }

    public static class SourceFingerprintFormulas
    {
        // The contract text (NLU:291) says domain+key+sourceText without defining separators
        // or encoding; the checked-in example equals sha256(unitId). Both are exposed as
        // explicit formulas so that no caller can silently pick one.
        public const string UnitIdSha256 = "unitId-sha256";

        public const string DomainKeyTextSha256 = "domain+key+sourceText-sha256-provisional";
    }

    public sealed class SourceFingerprint
    {
        public const string AlgorithmSha256 = "sha256";

        public SourceFingerprint(string algorithm, string value)
        {
            Algorithm = algorithm;
            Value = value;
        }

        public string Algorithm { get; }

        public string Value { get; }

        public static SourceFingerprint Compute(string domain, string key, string sourceText, string formula)
        {
            string payload;
            if (formula == SourceFingerprintFormulas.UnitIdSha256)
                payload = domain + ":" + key;
            else if (formula == SourceFingerprintFormulas.DomainKeyTextSha256)
                payload = domain + key + sourceText;
            else
                throw new ArgumentException("unknown fingerprint formula", nameof(formula));
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return new SourceFingerprint(AlgorithmSha256, Convert.ToHexString(bytes).ToLowerInvariant());
        }

        public static bool IsValidValue(string? value)
        {
            if (value == null || value.Length != 64) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!ok) return false;
            }
            return true;
        }
    }

    public sealed class LanguageUnitProvenance
    {
        public string? Origin { get; init; }

        public string? Author { get; init; }

        public string? Date { get; init; }

        public string? Tool { get; init; }

        public string? SourcePack { get; init; }

        internal JsonObject? UnknownFields { get; init; }
    }

    public sealed class LanguageUnitTarget
    {
        public string Text { get; init; } = string.Empty;

        public string State { get; init; } = LanguageUnitStates.Missing;

        public int Revision { get; init; }

        public LanguageUnitProvenance? Provenance { get; init; }

        internal JsonObject? UnknownFields { get; init; }
    }

    public sealed class LanguageUnitContext
    {
        public string File { get; init; } = string.Empty;

        public string Pointer { get; init; } = "/";
    }

    public sealed class LanguageUnit
    {
        public const string CurrentSchemaVersion = "nls-language-unit/0.1.0-proposed";

        public string SchemaVersion { get; init; } = CurrentSchemaVersion;

        public LanguageUnitId Id { get; init; }

        public string SourceLocale { get; init; } = "zh";

        public string SourceText { get; init; } = string.Empty;

        public SourceFingerprint? Fingerprint { get; init; }

        public IReadOnlyDictionary<string, LanguageUnitTarget> Targets { get; init; } =
            new Dictionary<string, LanguageUnitTarget>(StringComparer.Ordinal);

        public LanguageUnitContext? Context { get; init; }

        public string? Notes { get; init; }

        internal JsonObject? UnknownFields { get; init; }
    }

    public static class LanguageUnitErrorCodes
    {
        public const string JsonSyntax = "lu-json-syntax";
        public const string RootNotObject = "lu-root-not-object";
        public const string SchemaVersionMissing = "lu-schema-version-missing";
        public const string SchemaVersionUnsupported = "lu-schema-version-unsupported";
        public const string UnitIdMissing = "lu-unitid-missing";
        public const string UnitIdInvalid = "lu-unitid-invalid";
        public const string DomainUnknown = "lu-domain-unknown";
        public const string KeyInvalid = "lu-key-invalid";
        public const string KeyMismatch = "lu-key-mismatch";
        public const string SourceLocaleInvalid = "lu-source-locale-invalid";
        public const string SourceTextInvalid = "lu-source-text-invalid";
        public const string FingerprintInvalid = "lu-fingerprint-invalid";
        public const string TargetsNotObject = "lu-targets-not-object";
        public const string TargetInvalid = "lu-target-invalid";
        public const string StateInvalid = "lu-state-invalid";
        public const string RevisionInvalid = "lu-revision-invalid";
        public const string ContextInvalid = "lu-context-invalid";
        public const string NotesInvalid = "lu-notes-invalid";
        public const string UnknownField = "lu-unknown-field";
    }

    public sealed class LanguageUnitIssue
    {
        public LanguageUnitIssue(string code, string message, int line = 0, int column = 0)
        {
            Code = code;
            Message = message;
            Line = line;
            Column = column;
        }

        public string Code { get; }

        public string Message { get; }

        public int Line { get; }

        public int Column { get; }
    }

    public sealed class LanguageUnitReadResult
    {
        public bool Ok { get; init; }

        public LanguageUnit? Unit { get; init; }

        public string? ErrorCode { get; init; }

        public string? ErrorMessage { get; init; }

        public int ErrorLine { get; init; }

        public int ErrorColumn { get; init; }

        public IReadOnlyList<LanguageUnitIssue> Issues { get; init; } = Array.Empty<LanguageUnitIssue>();
    }

    public static class LanguageUnitJson
    {
        public static LanguageUnitReadResult Read(string? text)
        {
            JsonTextReadResult parsed = JsonText.Read(text);
            if (!parsed.Ok)
            {
                return new LanguageUnitReadResult
                {
                    Ok = false,
                    ErrorCode = LanguageUnitErrorCodes.JsonSyntax,
                    ErrorMessage = parsed.ErrorMessage,
                    ErrorLine = parsed.ErrorLine,
                    ErrorColumn = parsed.ErrorColumn,
                };
            }

            if (parsed.Root is not JsonObject root)
            {
                return new LanguageUnitReadResult
                {
                    Ok = false,
                    ErrorCode = LanguageUnitErrorCodes.RootNotObject,
                    ErrorMessage = "language-unit root must be a JSON object",
                };
            }

            var issues = new List<LanguageUnitIssue>();

            if (!TryGetString(root, "schemaVersion", out string schemaVersion))
            {
                return Fail(LanguageUnitErrorCodes.SchemaVersionMissing, "schemaVersion is required on every language-unit record");
            }
            if (schemaVersion != LanguageUnit.CurrentSchemaVersion)
            {
                return Fail(LanguageUnitErrorCodes.SchemaVersionUnsupported, "unsupported language-unit schemaVersion: " + schemaVersion);
            }

            if (!TryGetString(root, "unitId", out string unitIdText))
                return Fail(LanguageUnitErrorCodes.UnitIdMissing, "unitId is required");
            if (!LanguageUnitId.TryParse(unitIdText, out LanguageUnitId id))
                return Fail(LanguageUnitErrorCodes.UnitIdInvalid, "unitId does not match domain:key syntax: " + unitIdText);
            if (!LanguageUnitDomains.IsKnown(id.Domain))
                return Fail(LanguageUnitErrorCodes.DomainUnknown, "unknown language-unit domain: " + id.Domain);

            if (!TryGetString(root, "key", out string key) || key.Length == 0)
                return Fail(LanguageUnitErrorCodes.KeyInvalid, "key is required and must be non-empty");
            if (!string.Equals(key, id.Key, StringComparison.Ordinal))
                return Fail(LanguageUnitErrorCodes.KeyMismatch, "key must equal the unitId key part");

            if (!TryGetString(root, "sourceLocale", out string sourceLocale) || !IsValidLocale(sourceLocale))
                return Fail(LanguageUnitErrorCodes.SourceLocaleInvalid, "sourceLocale is required and must be a lowercase locale code");
            if (!TryGetString(root, "sourceText", out string sourceText))
                return Fail(LanguageUnitErrorCodes.SourceTextInvalid, "sourceText is required");

            SourceFingerprint? fingerprint = null;
            if (root["sourceFingerprint"] is JsonObject fingerprintNode)
            {
                if (!TryGetString(fingerprintNode, "algorithm", out string algorithm)
                    || algorithm != SourceFingerprint.AlgorithmSha256
                    || !TryGetString(fingerprintNode, "value", out string value)
                    || !SourceFingerprint.IsValidValue(value))
                {
                    return Fail(LanguageUnitErrorCodes.FingerprintInvalid, "sourceFingerprint must be {algorithm: sha256, value: 64 lowercase hex}");
                }
                fingerprint = new SourceFingerprint(algorithm, value);
            }
            else if (root["sourceFingerprint"] != null)
            {
                return Fail(LanguageUnitErrorCodes.FingerprintInvalid, "sourceFingerprint must be an object");
            }

            var targets = new Dictionary<string, LanguageUnitTarget>(StringComparer.Ordinal);
            if (root["targets"] != null)
            {
                if (root["targets"] is not JsonObject targetsNode)
                    return Fail(LanguageUnitErrorCodes.TargetsNotObject, "targets must be an object keyed by locale");
                foreach (KeyValuePair<string, JsonNode?> entry in targetsNode)
                {
                    string locale = entry.Key.ToLowerInvariant();
                    if (!IsValidLocale(locale))
                        return Fail(LanguageUnitErrorCodes.TargetInvalid, "invalid target locale: " + entry.Key);
                    if (entry.Value is not JsonObject targetNode)
                        return Fail(LanguageUnitErrorCodes.TargetInvalid, "target record must be an object: " + locale);
                    if (!TryGetString(targetNode, "text", out string targetText))
                        return Fail(LanguageUnitErrorCodes.TargetInvalid, "target text is required: " + locale);
                    if (!TryGetString(targetNode, "state", out string state))
                        return Fail(LanguageUnitErrorCodes.StateInvalid, "target state is required: " + locale);
                    if (!LanguageUnitStates.IsKnown(state))
                        return Fail(LanguageUnitErrorCodes.StateInvalid, "unknown target state: " + state + " (" + locale + ")");
                    int revision = 0;
                    if (targetNode["revision"] != null)
                    {
                        if (targetNode["revision"] is not JsonValue revisionValue
                            || !revisionValue.TryGetValue<int>(out revision)
                            || revision < 0)
                        {
                            return Fail(LanguageUnitErrorCodes.RevisionInvalid, "target revision must be a non-negative integer: " + locale);
                        }
                    }
                    LanguageUnitProvenance? provenance = null;
                    if (targetNode["provenance"] is JsonObject provenanceNode)
                    {
                        provenance = new LanguageUnitProvenance
                        {
                            Origin = OptionalString(provenanceNode, "origin"),
                            Author = OptionalString(provenanceNode, "author"),
                            Date = OptionalString(provenanceNode, "date"),
                            Tool = OptionalString(provenanceNode, "tool"),
                            SourcePack = OptionalString(provenanceNode, "sourcePack"),
                            UnknownFields = CollectUnknownFields(provenanceNode, KnownTargetProvenanceKeys, "targets." + locale + ".provenance", issues),
                        };
                    }
                    else if (targetNode["provenance"] != null)
                    {
                        return Fail(LanguageUnitErrorCodes.TargetInvalid, "target provenance must be an object: " + locale);
                    }
                    targets[locale] = new LanguageUnitTarget
                    {
                        Text = targetText,
                        State = state,
                        Revision = revision,
                        Provenance = provenance,
                        UnknownFields = CollectUnknownFields(targetNode, KnownTargetKeys, "targets." + locale, issues),
                    };
                }
            }

            LanguageUnitContext? context = null;
            if (root["context"] is JsonObject contextNode)
            {
                if (!TryGetString(contextNode, "file", out string contextFile) || contextFile.Length == 0)
                    return Fail(LanguageUnitErrorCodes.ContextInvalid, "context.file is required");
                if (contextFile.StartsWith("/", StringComparison.Ordinal)
                    || contextFile.StartsWith("\\", StringComparison.Ordinal)
                    || (contextFile.Length >= 2 && contextFile[1] == ':'))
                {
                    return Fail(LanguageUnitErrorCodes.ContextInvalid, "context.file must be a project-relative path");
                }
                string pointer = OptionalString(contextNode, "pointer") ?? "/";
                if (!pointer.StartsWith("/", StringComparison.Ordinal))
                    return Fail(LanguageUnitErrorCodes.ContextInvalid, "context.pointer must be an RFC 6901 JSON Pointer");
                context = new LanguageUnitContext { File = contextFile, Pointer = pointer };
            }
            else if (root["context"] != null)
            {
                return Fail(LanguageUnitErrorCodes.ContextInvalid, "context must be an object");
            }

            string? notes = null;
            if (root["notes"] is JsonValue notesValue)
            {
                if (!notesValue.TryGetValue<string>(out string? noteText))
                    return Fail(LanguageUnitErrorCodes.NotesInvalid, "notes must be a string or null");
                notes = noteText;
            }
            else if (root["notes"] != null)
            {
                return Fail(LanguageUnitErrorCodes.NotesInvalid, "notes must be a string or null");
            }

            JsonObject? unknownFields = CollectUnknownFields(root, KnownUnitKeys, string.Empty, issues);

            var unit = new LanguageUnit
            {
                SchemaVersion = schemaVersion,
                Id = id,
                SourceLocale = sourceLocale,
                SourceText = sourceText,
                Fingerprint = fingerprint,
                Targets = targets,
                Context = context,
                Notes = notes,
                UnknownFields = unknownFields,
            };
            return new LanguageUnitReadResult { Ok = true, Unit = unit, Issues = issues };
        }

        private static LanguageUnitReadResult Fail(string code, string message)
        {
            return new LanguageUnitReadResult
            {
                Ok = false,
                ErrorCode = code,
                ErrorMessage = message,
            };
        }

        private static readonly string[] KnownUnitKeys =
        {
            "schemaVersion", "unitId", "domain", "key", "sourceLocale", "sourceText",
            "sourceFingerprint", "targets", "context", "notes",
        };

        private static readonly string[] KnownTargetKeys = { "text", "state", "revision", "provenance" };

        private static readonly string[] KnownTargetProvenanceKeys = { "origin", "author", "date", "tool", "sourcePack" };

        private static bool TryGetString(JsonObject obj, string name, out string value)
        {
            value = string.Empty;
            if (obj[name] is JsonValue node && node.TryGetValue<string>(out string? s) && s != null)
            {
                value = s;
                return true;
            }
            return false;
        }

        private static string? OptionalString(JsonObject obj, string name)
        {
            if (obj[name] is JsonValue node && node.TryGetValue<string>(out string? s) && s != null)
                return s;
            return null;
        }

        private static bool IsValidLocale(string? locale)
        {
            if (string.IsNullOrEmpty(locale) || locale.Length > 35) return false;
            for (int i = 0; i < locale.Length; i++)
            {
                char c = locale[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        private static JsonObject? CollectUnknownFields(JsonObject obj, string[] known, string prefix, List<LanguageUnitIssue> issues)
        {
            JsonObject? unknown = null;
            foreach (KeyValuePair<string, JsonNode?> entry in obj)
            {
                if (Array.IndexOf(known, entry.Key) >= 0) continue;
                unknown ??= new JsonObject();
                unknown[entry.Key] = entry.Value?.DeepClone();
                string path = prefix.Length == 0 ? "/" + entry.Key : "/" + prefix + "/" + entry.Key;
                issues.Add(new LanguageUnitIssue(LanguageUnitErrorCodes.UnknownField, "unknown field preserved: " + path));
            }
            return unknown;
        }

        public static string Serialize(LanguageUnit unit)
        {
            if (unit == null) throw new ArgumentNullException(nameof(unit));
            var root = new JsonObject
            {
                ["schemaVersion"] = unit.SchemaVersion,
                ["unitId"] = unit.Id.Full,
                ["domain"] = unit.Id.Domain,
                ["key"] = unit.Id.Key,
                ["sourceLocale"] = unit.SourceLocale,
                ["sourceText"] = unit.SourceText,
            };
            if (unit.Fingerprint != null)
            {
                root["sourceFingerprint"] = new JsonObject
                {
                    ["algorithm"] = unit.Fingerprint.Algorithm,
                    ["value"] = unit.Fingerprint.Value,
                };
            }
            var targets = new JsonObject();
            foreach (KeyValuePair<string, LanguageUnitTarget> entry in unit.Targets)
            {
                var target = new JsonObject
                {
                    ["text"] = entry.Value.Text,
                    ["state"] = entry.Value.State,
                    ["revision"] = entry.Value.Revision,
                };
                if (entry.Value.Provenance != null)
                {
                    var provenance = new JsonObject();
                    if (entry.Value.Provenance.Origin != null) provenance["origin"] = entry.Value.Provenance.Origin;
                    if (entry.Value.Provenance.Author != null) provenance["author"] = entry.Value.Provenance.Author;
                    if (entry.Value.Provenance.Date != null) provenance["date"] = entry.Value.Provenance.Date;
                    if (entry.Value.Provenance.Tool != null) provenance["tool"] = entry.Value.Provenance.Tool;
                    if (entry.Value.Provenance.SourcePack != null) provenance["sourcePack"] = entry.Value.Provenance.SourcePack;
                    AppendUnknown(provenance, entry.Value.Provenance.UnknownFields);
                    target["provenance"] = provenance;
                }
                AppendUnknown(target, entry.Value.UnknownFields);
                targets[entry.Key] = target;
            }
            root["targets"] = targets;
            if (unit.Context != null)
            {
                root["context"] = new JsonObject
                {
                    ["file"] = unit.Context.File,
                    ["pointer"] = unit.Context.Pointer,
                };
            }
            root["notes"] = unit.Notes == null ? null : JsonValue.Create(unit.Notes);
            AppendUnknown(root, unit.UnknownFields);

            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = root.ToJsonString(options);
            return json + "\n";
        }

        private static void AppendUnknown(JsonObject target, JsonObject? unknown)
        {
            if (unknown == null) return;
            foreach (KeyValuePair<string, JsonNode?> entry in unknown)
                target[entry.Key] = entry.Value?.DeepClone();
        }
    }

    /// <summary>
    /// LU001-LU010 to nls-lu-* code mapping. Only LU002 and LU004 have an explicit
    /// nls-lu-* name in the contract/diagnostic example; all other entries are provisional
    /// and deliberately unpopulated rather than guessed.
    /// </summary>
    public static class LanguageUnitCodes
    {
        public const string LuPlaceholderMismatch = "nls-lu-placeholder-mismatch";
        public const string LuSameAsSource = "nls-lu-same-as-source";

        public static string? NlsCodeOrNull(string luCode) => luCode switch
        {
            "LU002" => LuPlaceholderMismatch,
            "LU004" => LuSameAsSource,
            _ => null,
        };

        public static bool IsMapped(string luCode) => NlsCodeOrNull(luCode) != null;
    }
}
