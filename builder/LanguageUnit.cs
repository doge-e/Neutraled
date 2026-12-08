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

        private static readonly string[] All =
        {
            UnitIdSha256, DomainKeyTextSha256,
        };

        /// <summary>True only for one of the explicitly enumerated formulas; null/unknown is never a default.</summary>
        public static bool IsKnown(string? formula) => formula != null && Array.IndexOf(All, formula) >= 0;

        public static IReadOnlyList<string> KnownFormulas => All;
    }

    /// <summary>
    /// Raised when a fingerprint is requested without an explicitly named known formula.
    /// A dedicated exception keeps the "two formulas, no silent default" decision machine-checkable;
    /// it derives from <see cref="ArgumentException"/> so existing catch blocks keep working.
    /// </summary>
    public sealed class LanguageUnitFormulaException : ArgumentException
    {
        public LanguageUnitFormulaException(string code, string message) : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class SourceFingerprint
    {
        public const string AlgorithmSha256 = "sha256";

        public SourceFingerprint(string algorithm, string value)
        {
            // Enforced here as well as in the reader so this value object can never exist in a
            // shape the reader would reject (uppercase hex, wrong length, unknown algorithm).
            if (algorithm != AlgorithmSha256)
                throw new ArgumentException("sourceFingerprint algorithm must be sha256", nameof(algorithm));
            if (!IsValidValue(value))
                throw new ArgumentException("sourceFingerprint value must be 64 lowercase hex characters", nameof(value));
            Algorithm = algorithm;
            Value = value;
        }

        public string Algorithm { get; }

        public string Value { get; }

        /// <summary>
        /// Computes a fingerprint with an explicitly named formula. There is deliberately no
        /// overload and no default value that picks a formula: callers must name one of
        /// <see cref="SourceFingerprintFormulas"/>; anything else raises
        /// <see cref="LanguageUnitFormulaException"/>.
        /// </summary>
        public static SourceFingerprint Compute(string domain, string key, string sourceText, string formula)
        {
            if (!SourceFingerprintFormulas.IsKnown(formula))
            {
                throw new LanguageUnitFormulaException(
                    LanguageUnitErrorCodes.FingerprintFormulaUnknown,
                    "unknown fingerprint formula: " + (formula ?? "<null>") + "; expected one of: " +
                    string.Join(", ", SourceFingerprintFormulas.KnownFormulas));
            }
            if (string.IsNullOrEmpty(domain))
                throw new ArgumentException("fingerprint domain must be non-empty", nameof(domain));
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("fingerprint key must be non-empty", nameof(key));
            if (sourceText == null)
                throw new ArgumentNullException(nameof(sourceText));

            string payload;
            if (formula == SourceFingerprintFormulas.UnitIdSha256)
                payload = domain + ":" + key;
            else
                payload = domain + key + sourceText;
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return new SourceFingerprint(AlgorithmSha256, Convert.ToHexString(bytes).ToLowerInvariant());
        }

        /// <summary>Non-throwing variant of <see cref="Compute"/>; the error code is a stable lu-* code.</summary>
        public static bool TryCompute(
            string? domain,
            string? key,
            string? sourceText,
            string? formula,
            out SourceFingerprint? fingerprint,
            out string? errorCode)
        {
            fingerprint = null;
            if (!SourceFingerprintFormulas.IsKnown(formula))
            {
                errorCode = LanguageUnitErrorCodes.FingerprintFormulaUnknown;
                return false;
            }
            if (string.IsNullOrEmpty(domain))
            {
                errorCode = LanguageUnitErrorCodes.DomainUnknown;
                return false;
            }
            if (string.IsNullOrEmpty(key))
            {
                errorCode = LanguageUnitErrorCodes.KeyInvalid;
                return false;
            }
            if (sourceText == null)
            {
                errorCode = LanguageUnitErrorCodes.SourceTextInvalid;
                return false;
            }
            fingerprint = Compute(domain!, key!, sourceText, formula!);
            errorCode = null;
            return true;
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
        /// <summary>Non-fatal diagnostic: the JSON object had a repeated key; values follow last-one-wins.</summary>
        public const string JsonDuplicateKey = "lu-json-duplicate-key";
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
        /// <summary>Compute-time: formula was null or not one of the enumerated formulas.</summary>
        public const string FingerprintFormulaUnknown = "lu-fingerprint-formula-unknown";
        public const string TargetsNotObject = "lu-targets-not-object";
        public const string TargetInvalid = "lu-target-invalid";
        /// <summary>Fatal: two target locales collapse to the same key after lowercasing (e.g. "en" and "EN").</summary>
        public const string TargetLocaleDuplicate = "lu-target-locale-duplicate";
        /// <summary>Fatal: a provenance sub-field is present but is not a JSON string (null/array/number/bool).</summary>
        public const string ProvenanceFieldInvalid = "lu-provenance-field-invalid";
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

        /// <summary>Duplicate object-key paths reported by <see cref="JsonText"/> (RFC 6901 pointers); empty for clean input.</summary>
        public IReadOnlyList<string> DuplicateKeyPaths { get; init; } = Array.Empty<string>();
    }

    public static class LanguageUnitJson
    {
        public static LanguageUnitReadResult Read(string? text)
        {
            // Collected before parsing so that non-fatal diagnostics (duplicate keys) survive a
            // later fatal error instead of being dropped with the rest of the partial result.
            var issues = new List<LanguageUnitIssue>();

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
                    DuplicateKeyPaths = parsed.DuplicateKeyPaths,
                };
            }

            // Duplicate keys are reported, not rejected: JsonText already applied last-one-wins, and
            // this reader keeps that value while surfacing every folded path as a stable diagnostic.
            foreach (string duplicatePath in parsed.DuplicateKeyPaths)
                issues.Add(new LanguageUnitIssue(LanguageUnitErrorCodes.JsonDuplicateKey, "duplicate JSON object key (last value wins): " + duplicatePath));

            if (!TryGetString(root, "schemaVersion", out string schemaVersion))
            {
                return Fail(issues, LanguageUnitErrorCodes.SchemaVersionMissing, "schemaVersion is required on every language-unit record");
            }
            if (schemaVersion != LanguageUnit.CurrentSchemaVersion)
            {
                return Fail(issues, LanguageUnitErrorCodes.SchemaVersionUnsupported, "unsupported language-unit schemaVersion: " + schemaVersion);
            }

            if (!TryGetString(root, "unitId", out string unitIdText))
                return Fail(issues, LanguageUnitErrorCodes.UnitIdMissing, "unitId is required");
            if (!LanguageUnitId.TryParse(unitIdText, out LanguageUnitId id))
                return Fail(issues, LanguageUnitErrorCodes.UnitIdInvalid, "unitId does not match domain:key syntax: " + unitIdText);
            if (!LanguageUnitDomains.IsKnown(id.Domain))
                return Fail(issues, LanguageUnitErrorCodes.DomainUnknown, "unknown language-unit domain: " + id.Domain);

            if (!TryGetString(root, "key", out string key) || key.Length == 0)
                return Fail(issues, LanguageUnitErrorCodes.KeyInvalid, "key is required and must be non-empty");
            if (!string.Equals(key, id.Key, StringComparison.Ordinal))
                return Fail(issues, LanguageUnitErrorCodes.KeyMismatch, "key must equal the unitId key part");

            if (!TryGetString(root, "sourceLocale", out string sourceLocaleRaw))
                return Fail(issues, LanguageUnitErrorCodes.SourceLocaleInvalid, "sourceLocale is required");
            // Decision (Task118): locales are case-normalized instead of requiring pre-lowercased
            // input, because data.win and external tools emit "zh-CN"/"EN". Serialization always
            // writes the normalized lowercase form, so read->serialize stays deterministic.
            string sourceLocale = sourceLocaleRaw.ToLowerInvariant();
            if (!IsValidLocale(sourceLocale))
                return Fail(issues, LanguageUnitErrorCodes.SourceLocaleInvalid, "sourceLocale must match [a-z0-9_-]{1,35} after lowercasing: " + sourceLocaleRaw);
            if (!TryGetString(root, "sourceText", out string sourceText))
                return Fail(issues, LanguageUnitErrorCodes.SourceTextInvalid, "sourceText is required");

            SourceFingerprint? fingerprint = null;
            if (root["sourceFingerprint"] is JsonObject fingerprintNode)
            {
                if (!TryGetString(fingerprintNode, "algorithm", out string algorithm)
                    || algorithm != SourceFingerprint.AlgorithmSha256
                    || !TryGetString(fingerprintNode, "value", out string value)
                    || !SourceFingerprint.IsValidValue(value))
                {
                    return Fail(issues, LanguageUnitErrorCodes.FingerprintInvalid, "sourceFingerprint must be {algorithm: sha256, value: 64 lowercase hex}");
                }
                fingerprint = new SourceFingerprint(algorithm, value);
            }
            else if (root["sourceFingerprint"] != null)
            {
                return Fail(issues, LanguageUnitErrorCodes.FingerprintInvalid, "sourceFingerprint must be an object");
            }

            var targets = new Dictionary<string, LanguageUnitTarget>(StringComparer.Ordinal);
            if (root["targets"] != null)
            {
                if (root["targets"] is not JsonObject targetsNode)
                    return Fail(issues, LanguageUnitErrorCodes.TargetsNotObject, "targets must be an object keyed by locale");
                var localeOrigins = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, JsonNode?> entry in targetsNode)
                {
                    string locale = entry.Key.ToLowerInvariant();
                    if (!IsValidLocale(locale))
                        return Fail(issues, LanguageUnitErrorCodes.TargetInvalid, "invalid target locale: " + entry.Key);
                    // Decision (Task118): two spellings of the same locale are a hard error rather
                    // than a silent last-one-wins overwrite; the diagnostic names both keys.
                    if (localeOrigins.TryGetValue(locale, out string? firstLocaleKey))
                    {
                        return Fail(issues, LanguageUnitErrorCodes.TargetLocaleDuplicate,
                            "duplicate target locale after case normalization: \"" + firstLocaleKey + "\" and \"" + entry.Key + "\" both map to \"" + locale + "\"");
                    }
                    localeOrigins[locale] = entry.Key;
                    if (entry.Value is not JsonObject targetNode)
                        return Fail(issues, LanguageUnitErrorCodes.TargetInvalid, "target record must be an object: " + locale);
                    if (!TryGetString(targetNode, "text", out string targetText))
                        return Fail(issues, LanguageUnitErrorCodes.TargetInvalid, "target text is required: " + locale);
                    if (!TryGetString(targetNode, "state", out string state))
                        return Fail(issues, LanguageUnitErrorCodes.StateInvalid, "target state is required: " + locale);
                    if (!LanguageUnitStates.IsKnown(state))
                        return Fail(issues, LanguageUnitErrorCodes.StateInvalid, "unknown target state: " + state + " (" + locale + ")");
                    int revision = 0;
                    if (targetNode["revision"] != null)
                    {
                        if (targetNode["revision"] is not JsonValue revisionValue
                            || !revisionValue.TryGetValue<int>(out revision)
                            || revision < 0)
                        {
                            return Fail(issues, LanguageUnitErrorCodes.RevisionInvalid, "target revision must be a non-negative integer: " + locale);
                        }
                    }
                    LanguageUnitProvenance? provenance = null;
                    // Explicit JSON null is NOT treated as "absent": the reader is strict about the
                    // shape of present fields (a null provenance object hides whether the author
                    // forgot the fields or the exporter emitted a placeholder).
                    if (targetNode.TryGetPropertyValue("provenance", out JsonNode? provenanceRaw))
                    {
                        if (provenanceRaw is not JsonObject provenanceNode)
                            return Fail(issues, LanguageUnitErrorCodes.TargetInvalid, "target provenance must be an object: " + locale);
                        if (!TryGetOptionalStrictString(provenanceNode, "origin", out string? origin))
                            return Fail(issues, LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance.origin must be a string (targets." + locale + ")");
                        if (!TryGetOptionalStrictString(provenanceNode, "author", out string? author))
                            return Fail(issues, LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance.author must be a string (targets." + locale + ")");
                        if (!TryGetOptionalStrictString(provenanceNode, "date", out string? date))
                            return Fail(issues, LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance.date must be a string (targets." + locale + ")");
                        if (!TryGetOptionalStrictString(provenanceNode, "tool", out string? tool))
                            return Fail(issues, LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance.tool must be a string (targets." + locale + ")");
                        if (!TryGetOptionalStrictString(provenanceNode, "sourcePack", out string? sourcePack))
                            return Fail(issues, LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance.sourcePack must be a string (targets." + locale + ")");
                        provenance = new LanguageUnitProvenance
                        {
                            Origin = origin,
                            Author = author,
                            Date = date,
                            Tool = tool,
                            SourcePack = sourcePack,
                            UnknownFields = CollectUnknownFields(provenanceNode, KnownTargetProvenanceKeys, "targets." + locale + ".provenance", issues),
                        };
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
                    return Fail(issues, LanguageUnitErrorCodes.ContextInvalid, "context.file is required");
                if (contextFile.StartsWith("/", StringComparison.Ordinal)
                    || contextFile.StartsWith("\\", StringComparison.Ordinal)
                    || (contextFile.Length >= 2 && contextFile[1] == ':'))
                {
                    return Fail(issues, LanguageUnitErrorCodes.ContextInvalid, "context.file must be a project-relative path");
                }
                string pointer = OptionalString(contextNode, "pointer") ?? "/";
                if (!pointer.StartsWith("/", StringComparison.Ordinal))
                    return Fail(issues, LanguageUnitErrorCodes.ContextInvalid, "context.pointer must be an RFC 6901 JSON Pointer");
                context = new LanguageUnitContext { File = contextFile, Pointer = pointer };
            }
            else if (root["context"] != null)
            {
                return Fail(issues, LanguageUnitErrorCodes.ContextInvalid, "context must be an object");
            }

            string? notes = null;
            if (root["notes"] is JsonValue notesValue)
            {
                if (!notesValue.TryGetValue<string>(out string? noteText))
                    return Fail(issues, LanguageUnitErrorCodes.NotesInvalid, "notes must be a string or null");
                notes = noteText;
            }
            else if (root["notes"] != null)
            {
                return Fail(issues, LanguageUnitErrorCodes.NotesInvalid, "notes must be a string or null");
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
            return new LanguageUnitReadResult
            {
                Ok = true,
                Unit = unit,
                Issues = issues,
                DuplicateKeyPaths = parsed.DuplicateKeyPaths,
            };
        }

        private static LanguageUnitReadResult Fail(List<LanguageUnitIssue> issues, string code, string message)
        {
            return new LanguageUnitReadResult
            {
                Ok = false,
                ErrorCode = code,
                ErrorMessage = message,
                Issues = issues,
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

        /// <summary>
        /// Strict optional string: returns true with value=null when the field is absent, but false
        /// when it is present as anything other than a JSON string (number/array/object/bool) or as
        /// JSON null. Used for provenance sub-fields, where a wrong type must not silently vanish.
        /// </summary>
        private static bool TryGetOptionalStrictString(JsonObject obj, string name, out string? value)
        {
            value = null;
            if (!obj.TryGetPropertyValue(name, out JsonNode? raw)) return true;
            if (raw is JsonValue node && node.TryGetValue<string>(out string? text) && text != null)
            {
                value = text;
                return true;
            }
            return false;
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

        /// <summary>
        /// Deterministic JSON text: fixed key order (schemaVersion, unitId, domain, key, sourceLocale,
        /// sourceText, sourceFingerprint, targets, context, notes, then unknown fields), targets in
        /// <see cref="LanguageUnit.Targets"/> enumeration order, two-space indentation, LF line
        /// endings, explicit JSON null for notes, and one trailing newline. No BOM is emitted because
        /// this returns a string; use <see cref="SerializeUtf8"/> when writing bytes.
        /// </summary>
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

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>
        /// UTF-8 bytes of <see cref="Serialize"/> with no BOM (the exact bytes a writer should emit).
        /// Invalid UTF-16 input throws instead of being replaced with U+FFFD.
        /// </summary>
        public static byte[] SerializeUtf8(LanguageUnit unit) => Utf8NoBom.GetBytes(Serialize(unit));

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
