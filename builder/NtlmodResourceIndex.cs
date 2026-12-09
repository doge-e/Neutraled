// Neutraled.Builder.NtlmodResourceIndex - rebuildable resource index for a validated NTLMOD container
// (Task139, P3-R2). All behaviour is Proposed - Not Approved - Not Frozen.
//
// Design rules (see contract I-139):
//   * the index is derived only from the container bytes and the parsed manifest, never from a file-system
//     cache, and never written back into the container;
//   * entry order in the archive is irrelevant: records are sorted by normalized path;
//   * an entry whose content has not been read is never marked as a verified resource;
//   * the same container input produces the same index text.
//
// CRC-32 is a transport check, not a cryptographic integrity proof (Task140 owns signatures/digests).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Neutraled.Builder;

public static class NtlmodIndexCodes
{
    public const string DeclaredMissing = "CONT-INDEX-DECLARED-MISSING";
    public const string Undeclared = "CONT-INDEX-UNDECLARED";
    public const string DeclaredCase = "CONT-INDEX-DECLARED-CASE";
    public const string ManifestNotIndexed = "CONT-INDEX-MANIFEST-ENTRY";
}

public enum NtlmodResourceStatus
{
    Ok = 0,
    Warning = 1,
    Rejected = 2,
    Unverified = 3,
}

/// <summary>One resource record. Content is only verified when the reader actually read and CRC-checked it.</summary>
public sealed class NtlmodResourceRecord
{
    public required string RawPath { get; init; }
    public required string NormalizedPath { get; init; }
    public required NtlmodContainerEntryKind Kind { get; init; }
    public long CompressedLength { get; init; }
    public long UncompressedLength { get; init; }
    public uint Crc32 { get; init; }
    public int CompressionMethod { get; init; }
    public bool IsManifest { get; init; }
    public bool DeclaredByManifest { get; init; }
    public string? DeclaredPath { get; init; }
    public string? DeclaredKind { get; init; }
    public bool ContentVerified { get; init; }
    public NtlmodResourceStatus Status { get; init; }
    public IReadOnlyList<string> DiagnosticCodes { get; init; } = Array.Empty<string>();
}

/// <summary>A rebuildable, deterministic view over a container plus its manifest declarations.</summary>
public sealed class NtlmodResourceIndex
{
    public string? SourcePath { get; init; }
    public string? SourceLabel { get; init; }
    public int ContainerExitCode { get; init; }
    public bool ContainerOpened { get; init; }
    public IReadOnlyList<NtlmodResourceRecord> Records { get; init; } = Array.Empty<NtlmodResourceRecord>();
    public IReadOnlyList<NtlmodContainerDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodContainerDiagnostic>();
    public bool IsUsable => ContainerOpened && ContainerExitCode == 0;

    public int Count => Records.Count;
    public int FileCount => Records.Count(r => r.Kind == NtlmodContainerEntryKind.File);
    public int DirectoryCount => Records.Count(r => r.Kind == NtlmodContainerEntryKind.Directory);
    public int DeclaredCount => Records.Count(r => r.DeclaredByManifest);
    public int RejectedCount => Records.Count(r => r.Status == NtlmodResourceStatus.Rejected);

    /// <summary>Build an index from an already-opened container result. Pure function; never writes.</summary>
    public static NtlmodResourceIndex Build(NtlmodContainerResult? result)
    {
        if (result is null)
        {
            return new NtlmodResourceIndex
            {
                ContainerOpened = false,
                Diagnostics = new[]
                {
                    new NtlmodContainerDiagnostic
                    {
                        Code = NtlmodContainerCodes.Unreadable,
                        Severity = NtlmodContainerSeverity.Error,
                        Message = "container result is null",
                        Fatal = true,
                    },
                },
            };
        }

        var diagnostics = new List<NtlmodContainerDiagnostic>();
        var manifest = result.Manifest?.Manifest;
        var declared = new Dictionary<string, NtlmodResourceEntry>(StringComparer.OrdinalIgnoreCase);
        if (manifest is not null)
        {
            foreach (var resource in manifest.Resources)
            {
                if (!NtlmodManifestPathRules.TryNormalize(resource.Path, out var normalized, out _)) continue;
                if (!declared.ContainsKey(normalized)) declared[normalized] = resource;
            }
        }

        var records = new List<NtlmodResourceRecord>(result.Entries.Count);
        foreach (var entry in result.Entries)
        {
            var key = entry.NormalizedName;
            declared.TryGetValue(key, out var declaredEntry);
            var diagnosisCodes = entry.Diagnostics.Select(d => d.Code).Distinct(StringComparer.Ordinal).ToList();
            // Entry-level failures (path, flags, local header, range/layout) surface as Rejected records.
            // A container that failed at all is not usable, so no record may advertise a clean Ok status:
            // entries whose own bytes were never proven good stay Unverified.
            var status = entry.Diagnostics.Any(d => d.Severity == NtlmodContainerSeverity.Error)
                ? NtlmodResourceStatus.Rejected
                : !result.Ok
                    ? NtlmodResourceStatus.Unverified
                    : entry.Diagnostics.Count > 0
                        ? NtlmodResourceStatus.Warning
                        : NtlmodResourceStatus.Ok;

            var isManifest = entry.IsManifest || string.Equals(entry.RawName, "mod.json", StringComparison.Ordinal);
            var contentVerified = entry.IsManifest && result.Manifest is not null && result.Manifest.Ok;

            if (isManifest) diagnosisCodes.Add(NtlmodIndexCodes.ManifestNotIndexed);
            if (declaredEntry is not null && !string.Equals(declaredEntry.Path, entry.RawName, StringComparison.Ordinal))
            {
                diagnosisCodes.Add(NtlmodIndexCodes.DeclaredCase);
                if (status == NtlmodResourceStatus.Ok) status = NtlmodResourceStatus.Warning;
            }
            if (declaredEntry is null && entry.Kind == NtlmodContainerEntryKind.File && !isManifest)
            {
                diagnosisCodes.Add(NtlmodIndexCodes.Undeclared);
            }
            if (declaredEntry is not null && entry.Kind == NtlmodContainerEntryKind.Directory)
            {
                // Directories are not resources; keep the relationship visible but do not treat it as a file match.
                diagnosisCodes.Add(NtlmodIndexCodes.DeclaredCase);
                if (status == NtlmodResourceStatus.Ok) status = NtlmodResourceStatus.Warning;
            }

            records.Add(new NtlmodResourceRecord
            {
                RawPath = entry.RawName,
                NormalizedPath = key,
                Kind = entry.Kind,
                CompressedLength = entry.CompressedLength,
                UncompressedLength = entry.UncompressedLength,
                Crc32 = entry.Crc32,
                CompressionMethod = entry.CompressionMethod,
                IsManifest = isManifest,
                DeclaredByManifest = declaredEntry is not null,
                DeclaredPath = declaredEntry?.Path,
                DeclaredKind = declaredEntry?.Kind,
                ContentVerified = contentVerified,
                Status = status,
                DiagnosticCodes = diagnosisCodes,
            });
        }

        // Container-level diagnostics stay visible through the index instead of being dropped. Diagnostics
        // already attached to an entry are not duplicated: the record carries those codes.
        var entryDiagnostics = new HashSet<NtlmodContainerDiagnostic>(result.Entries.SelectMany(e => e.Diagnostics));
        foreach (var diagnostic in result.Diagnostics)
        {
            if (entryDiagnostics.Contains(diagnostic)) continue;
            diagnostics.Add(diagnostic);
        }

        // Declarations that match no entry are a manifest/container inconsistency.
        var known = new HashSet<string>(result.Entries.Select(e => e.NormalizedName), StringComparer.OrdinalIgnoreCase);
        foreach (var pair in declared)
        {
            if (known.Contains(pair.Key)) continue;
            diagnostics.Add(new NtlmodContainerDiagnostic
            {
                Code = NtlmodIndexCodes.DeclaredMissing,
                Severity = NtlmodContainerSeverity.Warning,
                Entry = pair.Value.Path,
                Message = "manifest declares a resource that is absent from the container",
            });
        }

        return new NtlmodResourceIndex
        {
            SourcePath = result.SourcePath,
            SourceLabel = result.SourcePath is null ? null : Path.GetFileName(result.SourcePath),
            ContainerExitCode = result.ExitCode,
            ContainerOpened = result.Opened,
            Records = Sort(records),
            Diagnostics = diagnostics,
        };
    }

    /// <summary>Deterministic, newline-separated text form (LF). Same container input yields identical text.</summary>
    public string ToText()
    {
        var builder = new System.Text.StringBuilder();
        builder.Append("index-format: ntlmod-resource-index/0.1-proposed\n");
        builder.Append("container: ").Append(SourceLabel ?? "").Append('\n');
        builder.Append("container-exit: ").Append(ContainerExitCode).Append('\n');
        builder.Append("records: ").Append(Records.Count).Append('\n');
        foreach (var record in Records)
        {
            builder.Append(record.NormalizedPath)
                .Append('\t').Append(record.Kind == NtlmodContainerEntryKind.Directory ? "dir" : "file")
                .Append('\t').Append(record.CompressedLength)
                .Append('\t').Append(record.UncompressedLength)
                .Append('\t').Append(record.Crc32.ToString("X8"))
                .Append('\t').Append(record.CompressionMethod)
                .Append('\t').Append(record.IsManifest ? "manifest" : "-")
                .Append('\t').Append(record.DeclaredByManifest ? "declared" : "-")
                .Append('\t').Append(record.ContentVerified ? "verified" : "unverified")
                .Append('\t').Append(record.Status)
                .Append('\n');
        }
        foreach (var diagnostic in Diagnostics)
            builder.Append("diag\t").Append(diagnostic.Code).Append('\t').Append(diagnostic.Severity).Append('\t')
                .Append(diagnostic.Entry ?? "-").Append('\n');
        return builder.ToString();
    }

    private static IReadOnlyList<NtlmodResourceRecord> Sort(List<NtlmodResourceRecord> records)
        => records
            .OrderBy(r => r.NormalizedPath, StringComparer.Ordinal)
            .ThenBy(r => r.RawPath, StringComparer.Ordinal)
            .ToList();
}
