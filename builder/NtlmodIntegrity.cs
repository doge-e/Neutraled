// Neutraled.Builder.NtlmodIntegrity - SHA-256 content integrity prototype for NTLMOD containers
// (Task140, P3-R4). All behaviour is Proposed - Experimental - Not Approved - Not Frozen.
// See docs/contracts/NTLMOD_INTEGRITY.md.
//
// Scope of this slice:
//   * build a deterministic SHA-256 content snapshot over every file entry of a container that already
//     opened cleanly through NtlmodContainerReader;
//   * re-validate each entry's local file header against the central directory before reading (the
//     container reader checks the same fields during Open; this layer never trusts that result);
//   * read payloads through NtlmodContainerReader.ReadEntryData with an explicit byte cap, so the
//     decompression, size and CRC checks stay in one place;
//   * serialize the snapshot as canonical LF JSON (fixed field order, no timestamps, no absolute paths);
//   * parse a snapshot strictly (unknown/missing fields, duplicate keys, bad digests, bad paths,
//     limit violations are rejected);
//   * compare a current snapshot with a baseline snapshot and report missing / extra / size / digest.
//
// The snapshot is a content digest, NOT a signature: it proves "these bytes hash to this value", not
// who produced the container or whether the baseline itself is trustworthy. See the contract's trust
// tiers and do not describe this as authenticating a publisher.
//
// BCL-only so tools/ntlmod-integrity-test.ps1 can compile this file standalone.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Stable diagnostic codes of the integrity layer (Proposed).</summary>
public static class NtlmodIntegrityCodes
{
    // Build: container / entry level.
    public const string ContainerUnusable = "INT-CONTAINER-UNUSABLE";
    public const string NoSource = "INT-NO-SOURCE";
    public const string EntryRead = "INT-ENTRY-READ";
    public const string EntryEncrypted = "INT-ENTRY-ENCRYPTED";
    public const string EntryDataDescriptor = "INT-ENTRY-DATA-DESCRIPTOR";
    public const string UnsupportedMethod = "INT-UNSUPPORTED-METHOD";
    public const string LocalTruncated = "INT-LOCAL-TRUNCATED";
    public const string LocalSignature = "INT-LOCAL-SIGNATURE";
    public const string LocalMismatch = "INT-LOCAL-MISMATCH";
    public const string EntryTooLarge = "INT-ENTRY-TOO-LARGE";
    public const string TotalTooLarge = "INT-TOTAL-TOO-LARGE";
    public const string FileCount = "INT-FILE-COUNT";
    public const string DuplicatePath = "INT-DUPLICATE-PATH";
    public const string SizeMismatch = "INT-SIZE-MISMATCH";
    public const string CrcMismatch = "INT-CRC-MISMATCH";

    // Snapshot text level.
    public const string SnapshotText = "INT-SNAPSHOT-TEXT";
    public const string SnapshotLimit = "INT-SNAPSHOT-LIMIT";
    public const string SnapshotMissingField = "INT-SNAPSHOT-FIELD-MISSING";
    public const string SnapshotUnknownField = "INT-SNAPSHOT-FIELD-UNKNOWN";
    public const string SnapshotFieldType = "INT-SNAPSHOT-FIELD-TYPE";
    public const string SnapshotDuplicateKey = "INT-SNAPSHOT-DUPLICATE-KEY";
    public const string SnapshotSchemaVersion = "INT-SNAPSHOT-SCHEMA-VERSION";
    public const string SnapshotAlgorithm = "INT-SNAPSHOT-ALGORITHM";
    public const string SnapshotDigest = "INT-SNAPSHOT-DIGEST";
    public const string SnapshotPath = "INT-SNAPSHOT-PATH";
    public const string SnapshotLength = "INT-SNAPSHOT-LENGTH";
    public const string SnapshotOrder = "INT-SNAPSHOT-ORDER";
    public const string SnapshotDuplicatePath = "INT-SNAPSHOT-DUPLICATE-PATH";
}

/// <summary>
/// Caps applied by the integrity layer. Independent of <see cref="NtlmodContainerLimits"/>: the
/// container caps gate opening, these gate hashing. Use <see cref="FromContainer"/> to derive defaults.
/// </summary>
public sealed class NtlmodIntegrityLimits
{
    /// <summary>Maximum number of file entries hashed in one snapshot.</summary>
    public int MaxFiles { get; init; } = 4096;

    /// <summary>Maximum declared/actual uncompressed bytes of one entry.</summary>
    public long MaxEntryUncompressedBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Maximum compressed bytes buffered for one entry.</summary>
    public long MaxCompressedBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Maximum sum of actual uncompressed bytes across all hashed entries.</summary>
    public long MaxTotalUncompressedBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Maximum accepted snapshot text size in UTF-8 bytes (parse side).</summary>
    public long MaxSnapshotBytes { get; init; } = 8L * 1024 * 1024;

    /// <summary>Maximum snapshot path length in characters.</summary>
    public int MaxPathLength { get; init; } = 240;

    public static NtlmodIntegrityLimits Default { get; } = new();

    /// <summary>Derive integrity caps from container caps (smaller or equal values, never larger).</summary>
    public static NtlmodIntegrityLimits FromContainer(NtlmodContainerLimits? limits = null)
    {
        limits ??= NtlmodContainerLimits.Default;
        return new NtlmodIntegrityLimits
        {
            MaxFiles = limits.MaxEntries,
            MaxEntryUncompressedBytes = limits.MaxEntryUncompressedBytes,
            MaxCompressedBytes = limits.MaxEntryUncompressedBytes,
            MaxTotalUncompressedBytes = limits.MaxTotalUncompressedBytes,
            MaxPathLength = limits.MaxEntryPathLength,
        };
    }
}

/// <summary>One hashed file entry. <see cref="Verified"/> is true only when this process read the bytes
/// and matched size + CRC-32 + SHA-256 in the same run.</summary>
public sealed class NtlmodIntegrityEntry
{
    /// <summary>Display path: the container-central-directory name as written (relative, '/'-separated).</summary>
    public required string Path { get; init; }

    /// <summary>Comparison key: ASCII-lowercased <see cref="Path"/> (same rule as container normalization).</summary>
    public required string NormalizedPath { get; init; }

    /// <summary>Actual uncompressed byte length (verified equal to the declared length).</summary>
    public long UncompressedLength { get; init; }

    /// <summary>SHA-256 of the uncompressed content, 64 lower-case hex characters.</summary>
    public required string Sha256 { get; init; }

    /// <summary>True when the container resolved this entry as the root v2 manifest (legacy mod.json is not flagged).</summary>
    public bool IsManifest { get; init; }

    /// <summary>True only when the bytes were read and all checks passed during a snapshot build.</summary>
    public bool Verified { get; init; }

    /// <summary>CRC-32 computed from the actual content (equal to the entry's declared CRC when verified).</summary>
    public uint Crc32 { get; init; }

    /// <summary>ZIP compression method of the entry (0 store, 8 deflate).</summary>
    public int CompressionMethod { get; init; }
}

/// <summary>One rejection from a snapshot build or parse. Never silently repaired.</summary>
public sealed class NtlmodIntegrityFailure
{
    public required string Code { get; init; }
    public string? Path { get; init; }
    public required string Message { get; init; }

    public override string ToString()
        => Code + (Path is null ? "" : " (" + Path + ")") + ": " + Message;
}

/// <summary>
/// Deterministic content snapshot: every file entry (including the root manifest) with its actual
/// length and SHA-256. Ordering is normalized-path ordinal, never archive order.
/// </summary>
public sealed class NtlmodIntegritySnapshot
{
    public const string SchemaVersionValue = "ntlmod-integrity/0.1-proposed";
    public const string AlgorithmValue = "sha256";
    public const int DigestHexLength = 64;

    public string SchemaVersion { get; init; } = SchemaVersionValue;
    public string Algorithm { get; init; } = AlgorithmValue;
    public IReadOnlyList<NtlmodIntegrityEntry> Files { get; init; } = Array.Empty<NtlmodIntegrityEntry>();

    /// <summary>True only for a snapshot built by reading content in this process; false for parsed text.</summary>
    public bool Verified { get; init; }

    public int FileCount => Files.Count;

    public long TotalBytes
    {
        get
        {
            long total = 0;
            foreach (var file in Files) total = NtlmodIntegrityMath.CapAdd(total, file.UncompressedLength);
            return total;
        }
    }

    /// <summary>Canonical JSON text (LF, fixed field order, UTF-8 without BOM when encoded).</summary>
    public string ToJson()
    {
        var builder = new StringBuilder(128 + Files.Count * 96);
        builder.Append("{\n");
        builder.Append("  \"schemaVersion\": \"").Append(SchemaVersionValue).Append("\",\n");
        builder.Append("  \"algorithm\": \"").Append(AlgorithmValue).Append("\",\n");
        if (Files.Count == 0)
        {
            builder.Append("  \"files\": []\n");
        }
        else
        {
            builder.Append("  \"files\": [\n");
            for (var i = 0; i < Files.Count; i++)
            {
                var file = Files[i];
                builder.Append("    {\n");
                builder.Append("      \"path\": ");
                AppendJsonString(builder, file.Path);
                builder.Append(",\n");
                builder.Append("      \"uncompressedLength\": ")
                    .Append(file.UncompressedLength.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                builder.Append("      \"sha256\": \"").Append(file.Sha256).Append("\",\n");
                builder.Append("      \"isManifest\": ").Append(file.IsManifest ? "true" : "false").Append('\n');
                builder.Append("    }").Append(i + 1 < Files.Count ? ",\n" : "\n");
            }
            builder.Append("  ]\n");
        }
        builder.Append("}\n");
        return builder.ToString();
    }

    /// <summary>Canonical UTF-8 bytes (no BOM, LF only). Two calls on the same instance are identical.</summary>
    public byte[] ToUtf8Bytes() => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(ToJson());

    /// <summary>
    /// Strict parse. Accepts only the canonical field set with valid values and canonical file ordering;
    /// whitespace and indentation are not significant, but unknown fields are rejected instead of ignored.
    /// A successful parse does NOT verify any on-disk content: parsed entries keep <c>Verified=false</c>.
    /// </summary>
    public static bool TryParse(
        string? text,
        out NtlmodIntegritySnapshot? snapshot,
        out IReadOnlyList<NtlmodIntegrityFailure> failures,
        NtlmodIntegrityLimits? limits = null)
    {
        limits ??= NtlmodIntegrityLimits.Default;
        snapshot = null;
        var problems = new List<NtlmodIntegrityFailure>();

        if (text is null)
        {
            failures = One(NtlmodIntegrityCodes.SnapshotText, null, "snapshot text is null");
            return false;
        }
        var byteCount = Encoding.UTF8.GetByteCount(text);
        if (byteCount > limits.MaxSnapshotBytes)
        {
            failures = One(NtlmodIntegrityCodes.SnapshotLimit, null,
                "snapshot text is " + byteCount + " UTF-8 bytes, over the " + limits.MaxSnapshotBytes + " byte limit");
            return false;
        }

        var read = JsonText.Read(text);
        if (!read.Ok)
        {
            failures = One(NtlmodIntegrityCodes.SnapshotText, null,
                "snapshot is not valid JSON: " + read.ErrorCode + " at line " + read.ErrorLine + " column " + read.ErrorColumn);
            return false;
        }
        if (read.DuplicateKeyPaths.Count > 0)
        {
            failures = One(NtlmodIntegrityCodes.SnapshotDuplicateKey, null,
                "snapshot has duplicate object keys: " + string.Join(", ", read.DuplicateKeyPaths));
            return false;
        }
        if (read.Root is not JsonObject root || read.RootKind != JsonTextRootKind.Object)
        {
            failures = One(NtlmodIntegrityCodes.SnapshotText, null, "snapshot root must be a JSON object");
            return false;
        }

        RequireExactFields(root, "root", RootFields, problems);
        if (root["schemaVersion"] is not JsonValue versionNode || !versionNode.TryGetValue<string>(out var versionText))
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, null, "schemaVersion must be a string"));
        else if (!string.Equals(versionText, SchemaVersionValue, StringComparison.Ordinal))
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotSchemaVersion, null,
                "unsupported schemaVersion '" + versionText + "' (expected '" + SchemaVersionValue + "')"));

        if (root["algorithm"] is not JsonValue algorithmNode || !algorithmNode.TryGetValue<string>(out var algorithm))
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, null, "algorithm must be a string"));
        else if (!string.Equals(algorithm, AlgorithmValue, StringComparison.Ordinal))
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotAlgorithm, null,
                "unsupported algorithm '" + algorithm + "' (only '" + AlgorithmValue + "' is implemented)"));

        var entries = new List<NtlmodIntegrityEntry>();
        if (root["files"] is not JsonArray filesArray)
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, null, "files must be an array"));
        }
        else if (filesArray.Count > limits.MaxFiles)
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotLimit, null,
                "snapshot lists " + filesArray.Count + " files, over the " + limits.MaxFiles + " file limit"));
        }
        else
        {
            long total = 0;
            string? previousKey = null;
            for (var i = 0; i < filesArray.Count; i++)
            {
                var pointer = "/files/" + i.ToString(CultureInfo.InvariantCulture);
                if (filesArray[i] is not JsonObject item)
                {
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, pointer, "each files item must be an object"));
                    continue;
                }
                RequireExactFields(item, pointer, FileFields, problems);

                string? rawPath = null;
                if (item["path"] is not JsonValue pathNode || !pathNode.TryGetValue<string>(out rawPath))
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, pointer + "/path", "path must be a string"));
                else if (!TryNormalizeSnapshotPath(rawPath, limits, pointer, out var normalized, problems))
                    rawPath = null;

                long length = -1;
                if (item["uncompressedLength"] is not JsonValue lengthNode || !lengthNode.TryGetValue<long>(out length))
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, pointer + "/uncompressedLength",
                        "uncompressedLength must be an integer"));
                else if (length < 0)
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotLength, pointer + "/uncompressedLength",
                        "uncompressedLength must not be negative"));
                else if (length > limits.MaxEntryUncompressedBytes)
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotLimit, pointer + "/uncompressedLength",
                        "uncompressedLength " + length + " is over the " + limits.MaxEntryUncompressedBytes + " byte entry limit"));

                string? digest = null;
                if (item["sha256"] is not JsonValue digestNode || !digestNode.TryGetValue<string>(out digest))
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, pointer + "/sha256", "sha256 must be a string"));
                else if (!IsLowerHexSha256(digest))
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotDigest, pointer + "/sha256",
                        "sha256 must be 64 lower-case hexadecimal characters"));

                var isManifest = false;
                if (item["isManifest"] is not JsonValue manifestNode || !manifestNode.TryGetValue<bool>(out isManifest))
                    problems.Add(Failure(NtlmodIntegrityCodes.SnapshotFieldType, pointer + "/isManifest", "isManifest must be a boolean"));

                if (rawPath is null || length < 0 || digest is null) continue;
                var key = rawPath.ToLowerInvariant();
                if (previousKey is not null)
                {
                    var order = string.CompareOrdinal(previousKey, key);
                    if (order == 0)
                        problems.Add(Failure(NtlmodIntegrityCodes.SnapshotDuplicatePath, rawPath,
                            "duplicate normalized snapshot path '" + key + "'"));
                    else if (order > 0)
                        problems.Add(Failure(NtlmodIntegrityCodes.SnapshotOrder, rawPath,
                            "files are not sorted by normalized path: '" + key + "' follows '" + previousKey + "'"));
                }
                previousKey = key;
                total = NtlmodIntegrityMath.CapAdd(total, length);
                entries.Add(new NtlmodIntegrityEntry
                {
                    Path = rawPath,
                    NormalizedPath = key,
                    UncompressedLength = length,
                    Sha256 = digest,
                    IsManifest = isManifest,
                    Verified = false,
                });
            }

            if (total > limits.MaxTotalUncompressedBytes)
                problems.Add(Failure(NtlmodIntegrityCodes.SnapshotLimit, null,
                    "snapshot declares " + total + " bytes, over the " + limits.MaxTotalUncompressedBytes + " byte total limit"));
        }

        if (problems.Count > 0)
        {
            failures = problems;
            return false;
        }

        snapshot = new NtlmodIntegritySnapshot
        {
            SchemaVersion = SchemaVersionValue,
            Algorithm = AlgorithmValue,
            Files = entries,
            Verified = false,
        };
        failures = Array.Empty<NtlmodIntegrityFailure>();
        return true;
    }

    /// <summary>Parse helper: convenience overload returning a failure list instead of the out parameters.</summary>
    public static NtlmodIntegrityParseResult Parse(string? text, NtlmodIntegrityLimits? limits = null)
    {
        var ok = TryParse(text, out var snapshot, out var failures, limits);
        return new NtlmodIntegrityParseResult { Ok = ok, Snapshot = ok ? snapshot : null, Failures = failures };
    }

    private static readonly string[] RootFields = { "schemaVersion", "algorithm", "files" };
    private static readonly string[] FileFields = { "path", "uncompressedLength", "sha256", "isManifest" };

    private static void RequireExactFields(JsonObject node, string label, string[] allowed, List<NtlmodIntegrityFailure> problems)
    {
        foreach (var field in allowed)
        {
            if (!node.ContainsKey(field))
                problems.Add(Failure(NtlmodIntegrityCodes.SnapshotMissingField, label, "missing required field '" + field + "'"));
        }
        foreach (var pair in node)
        {
            if (Array.IndexOf(allowed, pair.Key) < 0)
                problems.Add(Failure(NtlmodIntegrityCodes.SnapshotUnknownField, label, "unknown field '" + pair.Key + "'"));
        }
    }

    private static bool TryNormalizeSnapshotPath(
        string? raw, NtlmodIntegrityLimits limits, string pointer, out string normalized, List<NtlmodIntegrityFailure> problems)
    {
        normalized = "";
        if (string.IsNullOrEmpty(raw))
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotPath, pointer + "/path", "path is empty"));
            return false;
        }
        if (raw.Length > limits.MaxPathLength)
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotLimit, pointer + "/path",
                "path is longer than " + limits.MaxPathLength + " characters"));
            return false;
        }
        if (raw.Contains('\\'))
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotPath, pointer + "/path",
                "path must use '/' as the only separator (backslash is not canonical)"));
            return false;
        }
        if (!NtlmodManifestPathRules.TryNormalize(raw, out normalized, out var error))
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotPath, pointer + "/path", "path is invalid: " + error));
            return false;
        }
        if (!string.Equals(normalized, raw, StringComparison.Ordinal))
        {
            problems.Add(Failure(NtlmodIntegrityCodes.SnapshotPath, pointer + "/path",
                "path is not in canonical form ('" + normalized + "')"));
            return false;
        }
        return true;
    }

    internal static bool IsLowerHexSha256(string? digest)
    {
        if (digest is null || digest.Length != DigestHexLength) return false;
        foreach (var c in digest)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        return true;
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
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
                    if (c < 0x20)
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(c);
                    break;
            }
        }
        builder.Append('"');
    }

    private static NtlmodIntegrityFailure Failure(string code, string? path, string message) => new()
    {
        Code = code,
        Path = path,
        Message = message,
    };

    private static IReadOnlyList<NtlmodIntegrityFailure> One(string code, string? path, string message)
        => new[] { Failure(code, path, message) };
}

/// <summary>Result of <see cref="NtlmodIntegritySnapshot.Parse"/>.</summary>
public sealed class NtlmodIntegrityParseResult
{
    public required bool Ok { get; init; }
    public NtlmodIntegritySnapshot? Snapshot { get; init; }
    public IReadOnlyList<NtlmodIntegrityFailure> Failures { get; init; } = Array.Empty<NtlmodIntegrityFailure>();
}

/// <summary>Result of a snapshot build.</summary>
public sealed class NtlmodIntegrityResult
{
    /// <summary>True only when every file entry was read and verified and a snapshot was produced.</summary>
    public bool Ok { get; init; }

    public string? SourcePath { get; init; }

    /// <summary>Snapshot; null unless <see cref="Ok"/> is true (a partial result is never publishable).</summary>
    public NtlmodIntegritySnapshot? Snapshot { get; init; }

    /// <summary>Entries verified in this run. Entries that failed produce a failure, not an entry.</summary>
    public IReadOnlyList<NtlmodIntegrityEntry> Entries { get; init; } = Array.Empty<NtlmodIntegrityEntry>();

    public IReadOnlyList<NtlmodIntegrityFailure> Failures { get; init; } = Array.Empty<NtlmodIntegrityFailure>();

    public bool SnapshotProduced => Ok && Snapshot is not null;
    public int FileCount => Entries.Count;

    /// <summary>Canonical snapshot JSON; null when the build did not succeed.</summary>
    public string? ToJson() => Ok ? Snapshot?.ToJson() : null;

    /// <summary>Deterministic text listing of the failures (diagnostics only; LF).</summary>
    public string FailuresToText()
    {
        var builder = new StringBuilder();
        foreach (var failure in Failures)
            builder.Append(failure.Code).Append('\t').Append(failure.Path ?? "-").Append('\t').Append(failure.Message).Append('\n');
        return builder.ToString();
    }
}

public enum NtlmodIntegrityChangeKind
{
    Missing = 0,
    Extra = 1,
    SizeMismatch = 2,
    DigestMismatch = 3,
}

/// <summary>One difference between a current snapshot and a baseline snapshot.</summary>
public sealed class NtlmodIntegrityChange
{
    public required NtlmodIntegrityChangeKind Kind { get; init; }

    /// <summary>Display path: the current path for existing files, the baseline path for missing files.</summary>
    public required string Path { get; init; }

    public string? BaselinePath { get; init; }
    public string? CurrentPath { get; init; }
    public long? BaselineLength { get; init; }
    public long? CurrentLength { get; init; }
    public string? BaselineSha256 { get; init; }
    public string? CurrentSha256 { get; init; }

    /// <summary>True when the same normalized path is written with a different letter case in the two snapshots.</summary>
    public bool CaseDiffers { get; init; }
}

/// <summary>Deterministic comparison result. Four kinds, plus a summary.</summary>
public sealed class NtlmodIntegrityComparison
{
    public IReadOnlyList<NtlmodIntegrityChange> Changes { get; init; } = Array.Empty<NtlmodIntegrityChange>();
    public IReadOnlyList<NtlmodIntegrityChange> Missing { get; init; } = Array.Empty<NtlmodIntegrityChange>();
    public IReadOnlyList<NtlmodIntegrityChange> Extra { get; init; } = Array.Empty<NtlmodIntegrityChange>();
    public IReadOnlyList<NtlmodIntegrityChange> SizeMismatch { get; init; } = Array.Empty<NtlmodIntegrityChange>();
    public IReadOnlyList<NtlmodIntegrityChange> DigestMismatch { get; init; } = Array.Empty<NtlmodIntegrityChange>();

    /// <summary>Normalized paths present in both snapshots that differ only by letter case.</summary>
    public IReadOnlyList<string> CaseOnlyPaths { get; init; } = Array.Empty<string>();

    public string? Error { get; init; }

    public bool IsValid => Error is null;
    public bool Identical => Error is null && Changes.Count == 0;
    public int TotalCount => Changes.Count;
    public int MissingCount => Missing.Count;
    public int ExtraCount => Extra.Count;
    public int SizeMismatchCount => SizeMismatch.Count;
    public int DigestMismatchCount => DigestMismatch.Count;

    /// <summary>
    /// Compare <paramref name="current"/> against <paramref name="baseline"/>:
    /// Missing = in baseline but absent from current; Extra = in current but absent from baseline;
    /// SizeMismatch = same normalized path, different actual length; DigestMismatch = same length,
    /// different SHA-256. Paths compare on the normalized (ASCII-lowercase) key, so a case-only rename is
    /// the same file: it emits no change entry and is reported through <see cref="CaseOnlyPaths"/>.
    /// </summary>
    public static NtlmodIntegrityComparison Compare(NtlmodIntegritySnapshot? current, NtlmodIntegritySnapshot? baseline)
    {
        if (current is null)
            return new NtlmodIntegrityComparison { Error = "current snapshot is null" };
        if (baseline is null)
            return new NtlmodIntegrityComparison { Error = "baseline snapshot is null" };

        var currentByKey = new Dictionary<string, NtlmodIntegrityEntry>(StringComparer.Ordinal);
        foreach (var file in current.Files)
            if (!currentByKey.ContainsKey(file.NormalizedPath)) currentByKey[file.NormalizedPath] = file;
        var baselineByKey = new Dictionary<string, NtlmodIntegrityEntry>(StringComparer.Ordinal);
        foreach (var file in baseline.Files)
            if (!baselineByKey.ContainsKey(file.NormalizedPath)) baselineByKey[file.NormalizedPath] = file;

        var changes = new List<NtlmodIntegrityChange>();
        var caseOnly = new List<string>();
        foreach (var file in baseline.Files)
        {
            if (!currentByKey.TryGetValue(file.NormalizedPath, out var match))
            {
                changes.Add(new NtlmodIntegrityChange
                {
                    Kind = NtlmodIntegrityChangeKind.Missing,
                    Path = file.Path,
                    BaselinePath = file.Path,
                    BaselineLength = file.UncompressedLength,
                    BaselineSha256 = file.Sha256,
                });
                continue;
            }

            var caseDiffers = !string.Equals(file.Path, match.Path, StringComparison.Ordinal);
            if (caseDiffers) caseOnly.Add(match.Path);
            if (file.UncompressedLength != match.UncompressedLength)
            {
                changes.Add(new NtlmodIntegrityChange
                {
                    Kind = NtlmodIntegrityChangeKind.SizeMismatch,
                    Path = match.Path,
                    BaselinePath = file.Path,
                    CurrentPath = match.Path,
                    BaselineLength = file.UncompressedLength,
                    CurrentLength = match.UncompressedLength,
                    BaselineSha256 = file.Sha256,
                    CurrentSha256 = match.Sha256,
                    CaseDiffers = caseDiffers,
                });
            }
            else if (!string.Equals(file.Sha256, match.Sha256, StringComparison.Ordinal))
            {
                changes.Add(new NtlmodIntegrityChange
                {
                    Kind = NtlmodIntegrityChangeKind.DigestMismatch,
                    Path = match.Path,
                    BaselinePath = file.Path,
                    CurrentPath = match.Path,
                    BaselineLength = file.UncompressedLength,
                    CurrentLength = match.UncompressedLength,
                    BaselineSha256 = file.Sha256,
                    CurrentSha256 = match.Sha256,
                    CaseDiffers = caseDiffers,
                });
            }
        }

        foreach (var file in current.Files)
        {
            if (baselineByKey.ContainsKey(file.NormalizedPath)) continue;
            changes.Add(new NtlmodIntegrityChange
            {
                Kind = NtlmodIntegrityChangeKind.Extra,
                Path = file.Path,
                CurrentPath = file.Path,
                CurrentLength = file.UncompressedLength,
                CurrentSha256 = file.Sha256,
            });
        }

        // Deterministic order: normalized path ordinal (case-folded), then kind, then display path.
        changes.Sort((left, right) =>
        {
            var order = string.CompareOrdinal(left.Path.ToLowerInvariant(), right.Path.ToLowerInvariant());
            if (order != 0) return order;
            order = left.Kind.CompareTo(right.Kind);
            if (order != 0) return order;
            return string.CompareOrdinal(left.Path, right.Path);
        });
        caseOnly.Sort(StringComparer.Ordinal);

        return new NtlmodIntegrityComparison
        {
            Changes = changes,
            Missing = changes.Where(c => c.Kind == NtlmodIntegrityChangeKind.Missing).ToList(),
            Extra = changes.Where(c => c.Kind == NtlmodIntegrityChangeKind.Extra).ToList(),
            SizeMismatch = changes.Where(c => c.Kind == NtlmodIntegrityChangeKind.SizeMismatch).ToList(),
            DigestMismatch = changes.Where(c => c.Kind == NtlmodIntegrityChangeKind.DigestMismatch).ToList(),
            CaseOnlyPaths = caseOnly,
        };
    }
}

/// <summary>Bounded SHA-256 snapshot builder over a container that already opened cleanly.</summary>
public static class NtlmodIntegrity
{
    private const uint LocalHeaderSignature = 0x04034b50;
    private const int LocalHeaderSize = 30;

    /// <summary>Open a container path and build a snapshot from it. Never writes.</summary>
    public static NtlmodIntegrityResult BuildFromPath(
        string? path, NtlmodContainerLimits? containerLimits = null, NtlmodIntegrityLimits? limits = null)
    {
        limits ??= NtlmodIntegrityLimits.FromContainer(containerLimits);
        if (string.IsNullOrWhiteSpace(path))
            return Fail(null, NtlmodIntegrityCodes.NoSource, null, "container path is empty");

        var container = NtlmodContainerReader.Open(path, containerLimits);
        if (!container.Opened || !container.Ok)
            return FromUnusableContainer(container);

        FileStream stream;
        try
        {
            stream = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex)
        {
            return Fail(container, NtlmodIntegrityCodes.EntryRead, null, "container could not be re-opened read-only: " + ex.Message);
        }

        using (stream)
            return BuildFromStream(stream, container, limits);
    }

    /// <summary>Build a snapshot from an already-opened container result, re-opening its source path read-only.</summary>
    public static NtlmodIntegrityResult Build(NtlmodContainerResult? container, NtlmodIntegrityLimits? limits = null)
    {
        if (container is null)
            return Fail(null, NtlmodIntegrityCodes.NoSource, null, "container result is null");
        if (!container.Opened || !container.Ok)
            return FromUnusableContainer(container);
        if (string.IsNullOrWhiteSpace(container.SourcePath) || !File.Exists(container.SourcePath))
            return Fail(container, NtlmodIntegrityCodes.NoSource, null,
                "container result has no readable source path; pass a stream through BuildFromStream");

        FileStream stream;
        try
        {
            stream = new FileStream(container.SourcePath!, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex)
        {
            return Fail(container, NtlmodIntegrityCodes.EntryRead, null, "container could not be re-opened read-only: " + ex.Message);
        }

        using (stream)
            return BuildFromStream(stream, container, limits);
    }

    /// <summary>
    /// Build a snapshot over a readable, seekable stream. The stream is never written and never disposed;
    /// it must expose the same container bytes the <paramref name="container"/> result was opened from.
    /// </summary>
    public static NtlmodIntegrityResult BuildFromStream(
        Stream? stream, NtlmodContainerResult? container, NtlmodIntegrityLimits? limits = null)
    {
        limits ??= NtlmodIntegrityLimits.Default;
        if (container is null)
            return Fail(null, NtlmodIntegrityCodes.NoSource, null, "container result is null");
        if (!container.Opened || !container.Ok)
            return FromUnusableContainer(container);
        if (stream is null || !stream.CanRead || !stream.CanSeek)
            return Fail(container, NtlmodIntegrityCodes.EntryRead, null, "container stream is null or not readable/seekable");

        var files = container.Entries
            .Where(entry => entry.Kind == NtlmodContainerEntryKind.File)
            .OrderBy(entry => entry.NormalizedName, StringComparer.Ordinal)
            .ThenBy(entry => entry.RawName, StringComparer.Ordinal)
            .ToList();

        if (files.Count > limits.MaxFiles)
            return Fail(container, NtlmodIntegrityCodes.FileCount, null,
                "container has " + files.Count + " file entries, over the " + limits.MaxFiles + " file limit");

        long declaredTotal = 0;
        foreach (var entry in files)
            declaredTotal = NtlmodIntegrityMath.CapAdd(declaredTotal, entry.UncompressedLength);
        if (declaredTotal > limits.MaxTotalUncompressedBytes)
            return Fail(container, NtlmodIntegrityCodes.TotalTooLarge, null,
                "container declares " + declaredTotal + " bytes, over the " + limits.MaxTotalUncompressedBytes + " byte total limit");

        var failures = new List<NtlmodIntegrityFailure>();
        var verified = new List<NtlmodIntegrityEntry>();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        long actualTotal = 0;
        foreach (var entry in files)
        {
            if (!seen.TryAdd(entry.NormalizedName, entry.RawName))
            {
                failures.Add(new NtlmodIntegrityFailure
                {
                    Code = NtlmodIntegrityCodes.DuplicatePath,
                    Path = entry.RawName,
                    Message = "normalized path '" + entry.NormalizedName + "' collides with '" + seen[entry.NormalizedName] + "'",
                });
                continue;
            }

            var read = VerifyEntry(stream, entry, limits, out var failure);
            if (read is null)
            {
                failures.Add(failure!);
                continue;
            }

            actualTotal = NtlmodIntegrityMath.CapAdd(actualTotal, read.UncompressedLength);
            if (actualTotal > limits.MaxTotalUncompressedBytes)
            {
                failures.Add(new NtlmodIntegrityFailure
                {
                    Code = NtlmodIntegrityCodes.TotalTooLarge,
                    Path = read.Path,
                    Message = "verified content exceeds the " + limits.MaxTotalUncompressedBytes + " byte total limit",
                });
                break;
            }
            verified.Add(read);
        }

        if (failures.Count > 0)
        {
            return new NtlmodIntegrityResult
            {
                Ok = false,
                SourcePath = container.SourcePath,
                Entries = verified,
                Failures = failures,
            };
        }

        var snapshot = new NtlmodIntegritySnapshot
        {
            SchemaVersion = NtlmodIntegritySnapshot.SchemaVersionValue,
            Algorithm = NtlmodIntegritySnapshot.AlgorithmValue,
            Files = verified,
            Verified = true,
        };
        return new NtlmodIntegrityResult
        {
            Ok = true,
            SourcePath = container.SourcePath,
            Snapshot = snapshot,
            Entries = verified,
            Failures = Array.Empty<NtlmodIntegrityFailure>(),
        };
    }

    private static NtlmodIntegrityEntry? VerifyEntry(
        Stream stream, NtlmodContainerEntry entry, NtlmodIntegrityLimits limits, out NtlmodIntegrityFailure? failure)
    {
        failure = null;

        if (entry.Encrypted)
            return FailEntry(entry, NtlmodIntegrityCodes.EntryEncrypted, "entry is encrypted", out failure);
        if (entry.UsesDataDescriptor)
            return FailEntry(entry, NtlmodIntegrityCodes.EntryDataDescriptor, "entry uses a data descriptor", out failure);
        if (entry.IsSymlink)
            return FailEntry(entry, NtlmodIntegrityCodes.LocalMismatch, "entry is a symbolic link, not regular content", out failure);
        if (entry.UsesZip64)
            return FailEntry(entry, NtlmodIntegrityCodes.UnsupportedMethod, "ZIP64 entries are not supported", out failure);
        if (entry.CompressionMethod != 0 && entry.CompressionMethod != 8)
            return FailEntry(entry, NtlmodIntegrityCodes.UnsupportedMethod,
                "unsupported compression method " + entry.CompressionMethod.ToString(CultureInfo.InvariantCulture), out failure);
        if (entry.UncompressedLength < 0 || entry.CompressedLength < 0)
            return FailEntry(entry, NtlmodIntegrityCodes.LocalMismatch, "entry declares a negative size", out failure);
        if (entry.UncompressedLength > limits.MaxEntryUncompressedBytes)
            return FailEntry(entry, NtlmodIntegrityCodes.EntryTooLarge,
                "entry declares " + entry.UncompressedLength + " bytes, over the " + limits.MaxEntryUncompressedBytes + " byte entry limit", out failure);
        if (entry.CompressedLength > limits.MaxCompressedBytes)
            return FailEntry(entry, NtlmodIntegrityCodes.EntryTooLarge,
                "entry declares " + entry.CompressedLength + " compressed bytes, over the " + limits.MaxCompressedBytes + " byte compressed limit", out failure);
        if (entry.UncompressedLength > uint.MaxValue || entry.CompressedLength > uint.MaxValue)
            return FailEntry(entry, NtlmodIntegrityCodes.LocalMismatch, "entry declares a size that does not fit a ZIP32 header", out failure);

        // Self-contained local-header validation: this layer must not rely on an earlier Open() having
        // proved the local header agrees with the central directory.
        var local = ReadLocalHeader(stream, entry, out failure);
        if (local is null) return null;

        var bytes = NtlmodContainerReader.ReadEntryData(stream, entry, limits.MaxEntryUncompressedBytes, out var readError);
        if (bytes is null)
        {
            failure = MapReadFailure(entry, readError);
            return null;
        }

        if (bytes.LongLength != entry.UncompressedLength)
            return FailEntry(entry, NtlmodIntegrityCodes.SizeMismatch,
                "actual length " + bytes.LongLength + " differs from the declared " + entry.UncompressedLength, out failure);
        if (bytes.LongLength > limits.MaxEntryUncompressedBytes)
            return FailEntry(entry, NtlmodIntegrityCodes.EntryTooLarge, "actual content exceeds the entry byte limit", out failure);

        var crc = Crc32.Compute(bytes);
        if (crc != entry.Crc32)
            return FailEntry(entry, NtlmodIntegrityCodes.CrcMismatch,
                "CRC mismatch: declared 0x" + entry.Crc32.ToString("X8", CultureInfo.InvariantCulture)
                + ", actual 0x" + crc.ToString("X8", CultureInfo.InvariantCulture), out failure);

        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new NtlmodIntegrityEntry
        {
            Path = entry.RawName,
            NormalizedPath = entry.NormalizedName,
            UncompressedLength = bytes.LongLength,
            Sha256 = digest,
            IsManifest = entry.IsManifest,
            Verified = true,
            Crc32 = crc,
            CompressionMethod = entry.CompressionMethod,
        };
    }

    private static bool? ReadLocalHeader(Stream stream, NtlmodContainerEntry entry, out NtlmodIntegrityFailure? failure)
    {
        failure = null;
        long fileLength;
        try
        {
            fileLength = stream.Length;
        }
        catch (Exception ex)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.EntryRead, "container length is not readable: " + ex.Message);
            return null;
        }

        if (entry.LocalHeaderOffset < 0 || entry.LocalHeaderOffset > fileLength - LocalHeaderSize)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalTruncated,
                "local header offset " + entry.LocalHeaderOffset + " does not leave room for a 30-byte header");
            return null;
        }

        var header = new byte[LocalHeaderSize];
        try
        {
            stream.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
            if (!ReadExactly(stream, header, 0, LocalHeaderSize))
            {
                failure = Failure(entry, NtlmodIntegrityCodes.LocalTruncated, "local header is truncated");
                return null;
            }
        }
        catch (Exception ex)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.EntryRead,
                "local header could not be read: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalSignature,
                "local header signature mismatch at offset " + entry.LocalHeaderOffset);
            return null;
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
        var method = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
        var crc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(14));
        var compressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18));
        var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22));
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));

        if ((flags & 0x0001) != 0 || (flags & 0x0040) != 0)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.EntryEncrypted, "local header marks the entry encrypted");
            return null;
        }
        if ((flags & 0x0008) != 0)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.EntryDataDescriptor, "local header marks a data descriptor");
            return null;
        }
        if ((flags & 0x2000) != 0)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch, "local header marks masked header values");
            return null;
        }
        if (method != entry.CompressionMethod)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch,
                "local header method " + method + " differs from the central directory " + entry.CompressionMethod);
            return null;
        }
        if (flags != entry.GeneralPurposeFlags)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch,
                "local header flags 0x" + flags.ToString("X4", CultureInfo.InvariantCulture)
                + " differ from the central directory 0x" + entry.GeneralPurposeFlags.ToString("X4", CultureInfo.InvariantCulture));
            return null;
        }
        if (crc != entry.Crc32)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch,
                "local header CRC 0x" + crc.ToString("X8", CultureInfo.InvariantCulture)
                + " differs from the central directory 0x" + entry.Crc32.ToString("X8", CultureInfo.InvariantCulture));
            return null;
        }
        if (compressed != entry.CompressedLength || uncompressed != entry.UncompressedLength)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch,
                "local header sizes " + compressed + "/" + uncompressed + " differ from the central directory "
                + entry.CompressedLength + "/" + entry.UncompressedLength);
            return null;
        }

        var dataOffset = entry.LocalHeaderOffset + LocalHeaderSize + nameLength + extraLength;
        if (dataOffset < entry.LocalHeaderOffset || dataOffset > fileLength
            || entry.CompressedLength > fileLength - dataOffset)
        {
            failure = Failure(entry, NtlmodIntegrityCodes.LocalTruncated,
                "entry data range " + dataOffset + "+" + entry.CompressedLength + " lies outside the file (" + fileLength + " bytes)");
            return null;
        }

        if (nameLength > 0)
        {
            var nameBytes = new byte[nameLength];
            try
            {
                stream.Seek(entry.LocalHeaderOffset + LocalHeaderSize, SeekOrigin.Begin);
                if (!ReadExactly(stream, nameBytes, 0, nameLength))
                {
                    failure = Failure(entry, NtlmodIntegrityCodes.LocalTruncated, "local header name is truncated");
                    return null;
                }
            }
            catch (Exception ex)
            {
                failure = Failure(entry, NtlmodIntegrityCodes.EntryRead,
                    "local header name could not be read: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }

            string localName;
            try
            {
                localName = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(nameBytes);
            }
            catch (DecoderFallbackException)
            {
                failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch, "local header name is not valid UTF-8");
                return null;
            }
            if (!string.Equals(localName, entry.RawName, StringComparison.Ordinal))
            {
                failure = Failure(entry, NtlmodIntegrityCodes.LocalMismatch,
                    "local header name '" + localName + "' differs from the central directory '" + entry.RawName + "'");
                return null;
            }
        }

        return true;
    }

    private static NtlmodIntegrityFailure MapReadFailure(NtlmodContainerEntry entry, string? error)
    {
        var text = error ?? "entry content could not be read";
        var code = NtlmodIntegrityCodes.EntryRead;
        if (text.Contains("CRC mismatch", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.CrcMismatch;
        else if (text.Contains("declared uncompressed size", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.SizeMismatch;
        else if (text.Contains("unsupported compression method", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.UnsupportedMethod;
        else if (text.Contains("read limit", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.EntryTooLarge;
        else if (text.Contains("truncated", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.LocalTruncated;
        else if (text.Contains("local header", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.LocalMismatch;
        else if (text.Contains("directory", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.LocalMismatch;
        else if (text.Contains("encrypted", StringComparison.Ordinal)) code = NtlmodIntegrityCodes.EntryEncrypted;
        return new NtlmodIntegrityFailure { Code = code, Path = entry.RawName, Message = text };
    }

    private static NtlmodIntegrityEntry? FailEntry(
        NtlmodContainerEntry entry, string code, string message, out NtlmodIntegrityFailure? failure)
    {
        failure = Failure(entry, code, message);
        return null;
    }

    private static NtlmodIntegrityFailure Failure(NtlmodContainerEntry entry, string code, string message) => new()
    {
        Code = code,
        Path = entry.RawName,
        Message = message,
    };

    private static NtlmodIntegrityResult Fail(NtlmodContainerResult? container, string code, string? path, string message) => new()
    {
        Ok = false,
        SourcePath = container?.SourcePath,
        Failures = new[]
        {
            new NtlmodIntegrityFailure { Code = code, Path = path, Message = message },
        },
    };

    private static NtlmodIntegrityResult FromUnusableContainer(NtlmodContainerResult? container)
    {
        var message = container is null
            ? "container result is null"
            : "container was not opened cleanly (opened=" + container.Opened + ", exit=" + container.ExitCode + ")";
        var first = container?.Diagnostics.FirstOrDefault(d => d.Fatal)
            ?? container?.Diagnostics.FirstOrDefault(d => d.Severity == NtlmodContainerSeverity.Error);
        if (first is not null)
            message += "; first failure " + first.Code + ": " + first.Message;
        return Fail(container, NtlmodIntegrityCodes.ContainerUnusable, first?.Entry, message);
    }

    private static bool ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0) return false;
            total += read;
        }
        return true;
    }

    /// <summary>Classic CRC-32 (IEEE 802.3) with its own table; kept local so this file compiles standalone.</summary>
    private static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var c = i;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        public static uint Compute(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }
    }
}

/// <summary>Overflow-safe accumulation used by byte totals.</summary>
internal static class NtlmodIntegrityMath
{
    public static long CapAdd(long left, long right)
    {
        if (left < 0) left = 0;
        if (right < 0) right = 0;
        if (left > long.MaxValue - right) return long.MaxValue;
        return left + right;
    }
}
