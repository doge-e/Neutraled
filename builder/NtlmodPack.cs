// Neutraled.Builder.NtlmodPack - deterministic NTLMOD v2 packer prototype (Task142 D1, P3-R4).
//
// Status: Proposed - Not Approved - Not Frozen. This is a prototype writer used by
// tools/ntlmod-pack-test.ps1; it is not wired into the production CLI and it freezes no contract.
//
// Rules implemented here (all fail-closed):
//   * the caller supplies inputRoot, manifestPath and outputPath explicitly; no current-directory or
//     filesystem-enumeration order is used as an input;
//   * the manifest is read from disk and validated by the real NtlmodManifestReader five-layer
//     pipeline (version -> embedded schema -> semantics); a failed manifest never writes an output;
//   * the manifest is authoritative: only the declared resources are packed, plus the root
//     ntlmod.json itself. Undeclared files in inputRoot are ignored, not silently swept in;
//   * every declared resource path is re-validated lexically, must resolve below inputRoot, must be
//     an ordinary file, and every directory/file component is checked for reparse points so a
//     junction or symlink cannot smuggle an outside file into the archive;
//   * explicit exclusion rules reject ".ntl" and "reports" directory segments and "*.tmp" files;
//   * entry names are lower-case, sorted with StringComparer.Ordinal, written with a fixed
//     1980-01-01T00:00:00Z timestamp, CompressionLevel.Optimal and no directory entries;
//   * the packed file is reopened with NtlmodContainerReader and must be Ok (including the root
//     manifest) before it is published with File.Move (no overwrite);
//   * all writing goes to a unique FileMode.CreateNew temporary file in the output directory. A
//     failure deletes the temporary file and never leaves a half-written output.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Neutraled.Builder;

/// <summary>Result of one deterministic pack attempt (Proposed).</summary>
public sealed class NtlmodPackResult
{
    public int ExitCode { get; init; }
    public bool Ok => ExitCode == 0;
    public string? InputRoot { get; init; }
    public string? ManifestPath { get; init; }
    public string? OutputPath { get; init; }
    public bool OutputCreated { get; init; }
    public long BytesWritten { get; init; }
    public string? Sha256 { get; init; }
    public IReadOnlyList<string> EntryNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<NtlmodArchiveDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodArchiveDiagnostic>();
    public NtlmodContainerResult? Verification { get; init; }

    public override string ToString()
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(ExitCode).Append(" entries=").Append(EntryNames.Count);
        foreach (var diagnostic in Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }
}

/// <summary>Explicit pack exclusion rules (Proposed). Nothing is excluded implicitly.</summary>
public static class NtlmodPackRules
{
    /// <summary>Directory segments that are never packed even if the manifest declares them.</summary>
    public static readonly IReadOnlyList<string> ExcludedDirectorySegments = new[] { ".ntl", "reports" };

    /// <summary>File suffixes that are never packed even if the manifest declares them.</summary>
    public static readonly IReadOnlyList<string> ExcludedFileSuffixes = new[] { ".tmp" };

    /// <summary>Apply the explicit exclusion list to a normalized "/"-separated entry path.</summary>
    public static bool IsExcluded(string normalizedPath, out string? reason)
    {
        reason = null;
        var segments = normalizedPath.Split('/');
        foreach (var segment in segments)
        {
            foreach (var excluded in ExcludedDirectorySegments)
            {
                if (string.Equals(segment, excluded, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "path segment '" + segment + "' is on the explicit pack exclusion list";
                    return true;
                }
            }
        }

        var fileName = segments[segments.Length - 1];
        foreach (var suffix in ExcludedFileSuffixes)
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "file suffix '" + suffix + "' is on the explicit pack exclusion list";
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Deterministic packer prototype. See the file header for the exact rules; every failure returns a
/// structured result and leaves the output path absent (or, when it already existed, byte-identical).
/// </summary>
public static class NtlmodPack
{
    public const string ManifestEntryName = "ntlmod.json";
    internal static Action<string>? OnBeforePublish { get; set; }

    /// <summary>Fixed DOS-compatible timestamp used for every entry (1980-01-01T00:00:00Z).</summary>
    public static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class PlannedEntry
    {
        public required string EntryName { get; init; }
        public required string FullPath { get; init; }
        public required long Length { get; init; }
        public required bool IsManifest { get; init; }
    }

    /// <summary>
    /// Pack <paramref name="inputRoot"/> + <paramref name="manifestPath"/> into a deterministic
    /// container at <paramref name="outputPath"/>. The output must not exist and must not be inside
    /// the input root. Returns a structured result; never throws.
    /// </summary>
    public static NtlmodPackResult Pack(
        string? inputRoot,
        string? manifestPath,
        string? outputPath,
        NtlmodContainerLimits? limits = null)
    {
        limits ??= NtlmodContainerLimits.Default;
        var diagnostics = new List<NtlmodArchiveDiagnostic>();
        string? resolvedRoot = null;
        string? resolvedManifest = null;
        string? resolvedOutput = null;
        string? temporaryPath = null;
        string? temporaryId = null;
        string? writtenDigest = null;
        using var outputPins = new InstallerPaths();
        var entryNames = new List<string>();
        NtlmodContainerResult? verification = null;

        NtlmodPackResult Fail(string code, string message, string? entry = null)
        {
            diagnostics.Add(new NtlmodArchiveDiagnostic
            {
                Code = code,
                Severity = NtlmodArchiveSeverity.Error,
                Entry = entry,
                Message = message,
            });
            return new NtlmodPackResult
            {
                ExitCode = 1,
                InputRoot = resolvedRoot,
                ManifestPath = resolvedManifest,
                OutputPath = resolvedOutput,
                EntryNames = entryNames.ToArray(),
                Diagnostics = diagnostics.ToArray(),
                Verification = verification,
            };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(inputRoot))
                return Fail(NtlmodArchiveCodes.PackArgument, "inputRoot is required");
            if (string.IsNullOrWhiteSpace(manifestPath))
                return Fail(NtlmodArchiveCodes.PackArgument, "manifestPath is required");
            if (string.IsNullOrWhiteSpace(outputPath))
                return Fail(NtlmodArchiveCodes.PackArgument, "outputPath is required");

            try
            {
                resolvedRoot = NtlmodArchivePaths.NormalizeRoot(inputRoot);
                resolvedManifest = Path.GetFullPath(manifestPath);
                resolvedOutput = Path.GetFullPath(outputPath);
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.PackArgument, "a path argument is invalid: " + ex.Message);
            }

            if (!NtlmodArchivePaths.TryGetAttributes(resolvedRoot, out var rootAttributes, out var rootError))
                return Fail(NtlmodArchiveCodes.PackInputRootMissing, rootError ?? "inputRoot does not exist");
            if (!NtlmodArchivePaths.IsDirectory(rootAttributes))
                return Fail(NtlmodArchiveCodes.PackInputRootMissing, "inputRoot is not a directory");
            if (NtlmodArchivePaths.IsReparsePoint(rootAttributes))
                return Fail(NtlmodArchiveCodes.PackInputRootReparse, "inputRoot itself is a reparse point");

            // ---- manifest path containment ---------------------------------------------------
            if (string.Equals(resolvedRoot, resolvedManifest, NtlmodArchivePaths.Comparison))
                return Fail(NtlmodArchiveCodes.PackManifestOutside, "manifestPath must be a file below inputRoot");
            if (!NtlmodArchivePaths.IsWithinRoot(resolvedRoot, resolvedManifest))
                return Fail(NtlmodArchiveCodes.PackManifestOutside, "manifestPath is outside inputRoot");
            var relativeManifest = NtlmodArchivePaths.RelativeEntryName(resolvedRoot, resolvedManifest);
            if (!string.Equals(relativeManifest, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
                return Fail(NtlmodArchiveCodes.PackManifestName,
                    "manifestPath must be the root " + ManifestEntryName + " (found '" + relativeManifest + "')");
            if (!NtlmodArchivePaths.TryGetAttributes(resolvedManifest, out var manifestAttributes, out var manifestError))
                return Fail(NtlmodArchiveCodes.PackManifestMissing, manifestError ?? "manifest file does not exist");
            if (NtlmodArchivePaths.IsDirectory(manifestAttributes))
                return Fail(NtlmodArchiveCodes.PackManifestMissing, "manifestPath is a directory");
            if (NtlmodArchivePaths.IsReparsePoint(manifestAttributes))
                return Fail(NtlmodArchiveCodes.PackManifestReparse, "manifest file is a reparse point");

            // ---- output path -----------------------------------------------------------------
            if (!WorkspaceCoordination.SafeAncestors(resolvedRoot))
                return Fail(NtlmodArchiveCodes.PackInputRootReparse, "unsafe input parent");
            if (WorkspaceCoordination.IsProtectedOutput(resolvedOutput))
                return Fail(NtlmodArchiveCodes.PackOutputDirectory, "unsafe or workspace-controlled output");
            if (NtlmodArchivePaths.IsWithinRoot(resolvedRoot, resolvedOutput))
                return Fail(NtlmodArchiveCodes.PackOutputInside, "outputPath must not be inside inputRoot");
            var outputFileName = Path.GetFileName(resolvedOutput);
            if (string.IsNullOrEmpty(outputFileName))
                return Fail(NtlmodArchiveCodes.PackArgument, "outputPath must name a file");
            if (NtlmodArchivePaths.TryGetAttributes(resolvedOutput, out _, out _))
                return Fail(NtlmodArchiveCodes.PackOutputExists, "outputPath already exists; the packer never overwrites");
            var outputDirectory = Path.GetDirectoryName(resolvedOutput);
            if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
                return Fail(NtlmodArchiveCodes.PackOutputDirectory,
                    "the output directory does not exist: " + (outputDirectory ?? "(none)"));

            // ---- manifest validation (real reader + embedded schema + semantics) -------------
            byte[] manifestBytes;
            try
            {
                using var input = new FileStream(resolvedManifest, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length > limits.MaxManifestBytes || input.Length > int.MaxValue)
                    return Fail(NtlmodArchiveCodes.PackManifestLimit, "manifest exceeds configured byte limit", ManifestEntryName);
                manifestBytes = new byte[(int)input.Length];
                input.ReadExactly(manifestBytes);
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.PackManifestRead, "manifest could not be read: " + ex.Message, ManifestEntryName);
            }

            if (manifestBytes.LongLength > limits.MaxManifestBytes)
                return Fail(NtlmodArchiveCodes.PackManifestLimit,
                    "manifest is " + manifestBytes.LongLength + " bytes, over the " + limits.MaxManifestBytes + " byte limit",
                    ManifestEntryName);

            var manifestRead = NtlmodManifestReader.FromBytes(manifestBytes, resolvedManifest);
            if (manifestRead.ExitCode != 0 || manifestRead.Manifest is null)
            {
                var first = manifestRead.Diagnostics.FirstOrDefault();
                return Fail(NtlmodArchiveCodes.PackManifestInvalid,
                    "manifest rejected by NtlmodManifestReader (exit=" + manifestRead.ExitCode + "): "
                    + (first is null ? "no diagnostic" : first.ToString()),
                    ManifestEntryName);
            }

            var manifest = manifestRead.Manifest;
            if (manifest.ManifestVersion != NtlmodManifestFormat.CurrentVersion)
                return Fail(NtlmodArchiveCodes.PackManifestVersion,
                    "only manifestVersion " + NtlmodManifestFormat.CurrentVersion + " can be packed (found "
                    + manifest.ManifestVersion + ")", ManifestEntryName);

            // ---- manifest-declared resources -------------------------------------------------
            var planned = new List<PlannedEntry>
            {
                new()
                {
                    EntryName = ManifestEntryName,
                    FullPath = resolvedManifest,
                    Length = manifestBytes.LongLength,
                    IsManifest = true,
                },
            };
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [ManifestEntryName] = ManifestEntryName,
            };
            var totalBytes = manifestBytes.LongLength;

            foreach (var resource in manifest.Resources)
            {
                var declaredPath = resource.Path;
                if (!NtlmodArchivePaths.TryNormalizeEntryPath(declaredPath, out var normalized, out var pathError))
                    return Fail(NtlmodArchiveCodes.PackResourcePath, pathError ?? "resource path is invalid", declaredPath);

                if (NtlmodPackRules.IsExcluded(normalized, out var exclusionReason))
                    return Fail(NtlmodArchiveCodes.PackResourceExcluded, exclusionReason!, declaredPath);

                // The container contract writes lower-case paths (D-04 recommendation) and the reader
                // folds case for collision checks; doing the same here keeps writer/reader semantics
                // identical on case-insensitive and case-sensitive file systems.
                var entryName = normalized.ToLowerInvariant();
                if (seen.TryGetValue(entryName, out var firstPath))
                    return Fail(NtlmodArchiveCodes.PackResourceDuplicate,
                        "resource path '" + normalized + "' collides with '" + firstPath + "'", declaredPath);
                if (entryName.Length > limits.MaxEntryPathLength)
                    return Fail(NtlmodArchiveCodes.PackResourceLimit,
                        "resource path is longer than the " + limits.MaxEntryPathLength + " character limit", declaredPath);
                if (entryName.Split('/').Length > limits.MaxPathSegments)
                    return Fail(NtlmodArchiveCodes.PackResourceLimit,
                        "resource path has more than the " + limits.MaxPathSegments + " segment limit", declaredPath);

                switch (NtlmodArchivePaths.ProbeExistingPath(
                            resolvedRoot, normalized, out var resourceFullPath, out var resourceAttributes, out var probeDetail))
                {
                    case NtlmodPathProbeStatus.Ok:
                        break;
                    case NtlmodPathProbeStatus.ReparsePoint:
                        return Fail(NtlmodArchiveCodes.PackResourceReparse,
                            "resource path crosses a reparse point: " + probeDetail, declaredPath);
                    case NtlmodPathProbeStatus.NotDirectory:
                        return Fail(NtlmodArchiveCodes.PackResourceNotFile,
                            "resource path has a file where a directory is required: " + probeDetail, declaredPath);
                    case NtlmodPathProbeStatus.Missing:
                        return Fail(NtlmodArchiveCodes.PackResourceMissing,
                            "resource file does not exist inside inputRoot: " + probeDetail, declaredPath);
                    default:
                        return Fail(NtlmodArchiveCodes.PackResourceRead,
                            "resource path could not be inspected: " + probeDetail, declaredPath);
                }

                if (NtlmodArchivePaths.IsDirectory(resourceAttributes))
                    return Fail(NtlmodArchiveCodes.PackResourceNotFile,
                        "resource path is a directory; only regular files can be packed", declaredPath);

                long resourceLength;
                try
                {
                    resourceLength = new FileInfo(resourceFullPath).Length;
                }
                catch (Exception ex)
                {
                    return Fail(NtlmodArchiveCodes.PackResourceRead,
                        "resource length could not be read: " + ex.Message, declaredPath);
                }

                if (resourceLength > limits.MaxEntryUncompressedBytes)
                    return Fail(NtlmodArchiveCodes.PackResourceLimit,
                        "resource is " + resourceLength + " bytes, over the " + limits.MaxEntryUncompressedBytes
                        + " byte per-entry limit", declaredPath);

                totalBytes += resourceLength;
                if (totalBytes > limits.MaxTotalUncompressedBytes)
                    return Fail(NtlmodArchiveCodes.PackLimitTotal,
                        "declared resources total " + totalBytes + " bytes, over the "
                        + limits.MaxTotalUncompressedBytes + " byte total limit", declaredPath);

                planned.Add(new PlannedEntry
                {
                    EntryName = entryName,
                    FullPath = resourceFullPath,
                    Length = resourceLength,
                    IsManifest = false,
                });
                seen[entryName] = normalized;
            }

            if (planned.Count > limits.MaxEntries)
                return Fail(NtlmodArchiveCodes.PackLimitEntries,
                    "the archive would contain " + planned.Count + " entries, over the " + limits.MaxEntries + " entry limit");

            planned.Sort((left, right) => string.CompareOrdinal(left.EntryName, right.EntryName));
            entryNames.AddRange(planned.Select(entry => entry.EntryName));

            // ---- deterministic write to a unique temporary file ------------------------------
            var temporaryName = "." + outputFileName + ".tmp-" + Guid.NewGuid().ToString("N");
            var candidate = Path.Combine(outputDirectory, temporaryName);
            if (NtlmodArchivePaths.TryGetAttributes(candidate, out _, out _))
                return Fail(NtlmodArchiveCodes.PackInternal, "a unique temporary path could not be allocated");

            try
            {
                if (OperatingSystem.IsWindows()) outputPins.Pin(outputDirectory);
                using (var file = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    if (OperatingSystem.IsWindows()) temporaryId = InstallerPaths.Identity(file.SafeFileHandle);
                    temporaryPath = candidate;
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true,
                        entryNameEncoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                    {
                        foreach (var item in planned)
                        {
                            var zipEntry = archive.CreateEntry(item.EntryName, CompressionLevel.Optimal);
                            zipEntry.LastWriteTime = FixedTimestamp;
                            zipEntry.ExternalAttributes = 0;
                            using var destination = zipEntry.Open();
                            if (item.IsManifest)
                            {
                                destination.Write(manifestBytes, 0, manifestBytes.Length);
                            }
                            else
                            {
                                if (!WorkspaceCoordination.SafeAncestors(item.FullPath)
                                    || NtlmodArchivePaths.IsReparsePoint(File.GetAttributes(item.FullPath)))
                                    throw new IOException("resource path changed before packing");
                                using var source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                                if (source.Length != item.Length) throw new IOException("resource length changed before packing");
                                var remaining = item.Length;
                                var buffer = new byte[(int)Math.Min(remaining, 81920)];
                                while (remaining > 0)
                                {
                                    int count = (int)Math.Min(remaining, buffer.Length);
                                    source.ReadExactly(buffer, 0, count);
                                    destination.Write(buffer, 0, count);
                                    remaining -= count;
                                }
                            }
                        }
                    }
                    file.Flush(true);
                    file.Position = 0;
                    writtenDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file));
                }
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.PackIo, "the container could not be written: " + ex.Message);
            }

            long bytesWritten;
            try
            {
                bytesWritten = new FileInfo(temporaryPath).Length;
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.PackIo, "the written container could not be measured: " + ex.Message);
            }

            // ---- reopen with the real reader before publishing --------------------------------
            verification = NtlmodContainerReader.Open(temporaryPath, limits);
            if (!verification.Opened)
                return Fail(NtlmodArchiveCodes.PackVerify,
                    "the packed container could not be reopened: " + FirstContainerDiagnostic(verification));
            if (verification.ExitCode != 0 || verification.Manifest is null || !verification.Manifest.Ok)
                return Fail(NtlmodArchiveCodes.PackVerify,
                    "the packed container did not pass NtlmodContainerReader (exit=" + verification.ExitCode + "): "
                    + FirstContainerDiagnostic(verification));
            if (verification.Entries.Any(entry => entry.Kind != NtlmodContainerEntryKind.File))
                return Fail(NtlmodArchiveCodes.PackVerify, "the packed container contains a directory entry");

            if (!NtlmodPackageResources.Validate(verification, out var invalidResource))
                return Fail(NtlmodArchiveCodes.PackVerify, invalidResource!);

            var actualNames = verification.Entries.Select(entry => entry.RawName).ToList();
            if (actualNames.Count != planned.Count
                || !actualNames.SequenceEqual(planned.Select(entry => entry.EntryName), StringComparer.Ordinal))
            {
                return Fail(NtlmodArchiveCodes.PackVerify,
                    "the packed entry set does not match the manifest-declared set");
            }

            var sha256 = writtenDigest;
            OnBeforePublish?.Invoke(temporaryPath);
            if (sha256 is null || NtlmodArchivePaths.TrySha256Hex(temporaryPath) != sha256)
                return Fail(NtlmodArchiveCodes.PackVerify, "the written container changed before publication");

            // ---- publish atomically; File.Move never overwrites ------------------------------
            if (NtlmodArchivePaths.TryGetAttributes(resolvedOutput, out _, out _))
                return Fail(NtlmodArchiveCodes.PackOutputExists,
                    "outputPath appeared while packing; refusing to overwrite");
            try
            {
                if (OperatingSystem.IsWindows())
                    InstallerPaths.Rename(temporaryPath, resolvedOutput, false, sourceId: temporaryId, contentHash: sha256);
                else File.Move(temporaryPath, resolvedOutput);
            }
            catch (Exception ex)
            {
                var code = NtlmodArchivePaths.TryGetAttributes(resolvedOutput, out _, out _)
                    ? NtlmodArchiveCodes.PackOutputExists
                    : NtlmodArchiveCodes.PackIo;
                return Fail(code, "the packed container could not be published: " + ex.Message);
            }

            temporaryPath = null;
            return new NtlmodPackResult
            {
                ExitCode = 0,
                InputRoot = resolvedRoot,
                ManifestPath = resolvedManifest,
                OutputPath = resolvedOutput,
                OutputCreated = true,
                BytesWritten = bytesWritten,
                Sha256 = sha256,
                EntryNames = entryNames.ToArray(),
                Diagnostics = diagnostics.ToArray(),
                Verification = verification,
            };
        }
        catch (Exception ex)
        {
            return Fail(NtlmodArchiveCodes.PackInternal,
                "unexpected pack failure: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (temporaryPath is not null && WorkspaceCoordination.SafeAncestors(temporaryPath))
            {
                try
                {
                    if (OperatingSystem.IsWindows())
                        InstallerPaths.Remove(temporaryPath, false, sourceId: temporaryId, contentHash: writtenDigest);
                    else if (writtenDigest != null && writtenDigest == NtlmodArchivePaths.TrySha256Hex(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { /* Preserve the failed output if it cannot be removed. Never recursively delete a replacement. */ }
            }
        }
    }

    private static string FirstContainerDiagnostic(NtlmodContainerResult result)
    {
        var first = result.Diagnostics.FirstOrDefault();
        return first is null ? "no diagnostic" : first.ToString();
    }
}
