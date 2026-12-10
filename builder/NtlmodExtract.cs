// Neutraled.Builder.NtlmodExtract - transactional NTLMOD v2 extractor prototype (Task142 D2/D3, P3-R4).
//
// Status: Proposed - Not Approved - Not Frozen. This is a prototype reader-to-disk path used by
// tools/ntlmod-extract-test.ps1; it is not wired into the production installer and it freezes no
// contract. In particular it does not replace builder/Mods.cs UnpackIfNeeded.
//
// Transaction model (fail-closed):
//   1. NtlmodContainerReader.Open must succeed with Opened=true, ExitCode=0 and a v2 manifest that
//      is itself Ok. Any structural, path, flag, limit or manifest failure stops before staging.
//   2. Every entry is re-validated (normalized relative path, no symlink, no directory entry, no
//      data descriptor, no encryption, no ZIP64, method 0/8, per-entry/total limits).
//   3. A unique staging directory is created below the explicit staging parent. Nothing is ever
//      written directly to the target.
//   4. Each payload is read through NtlmodContainerReader.ReadEntryData, which inflates with a hard
//      byte limit and verifies the actual output length and CRC-32 (the central-directory claims are
//      not trusted). It is then written with FileMode.CreateNew through a parent chain whose existing
//      segments are checked for reparse points at every step.
//   5. The staging tree is rescanned: exact file set, no extra files, no reparse points, exact
//      lengths, optional SHA-256 baseline comparison.
//   6. The target directory must not exist and its parent must exist on the same volume. The staging
//      directory is published with Directory.Move (no overwrite, no delete-then-extract).
//   7. Any failure stops extraction, returns a structured diagnostic and removes the staging tree
//      without following reparse points. Existing outside content is never touched.
//
// Known limits of this prototype: TOCTOU between validation and move is not closed; a baseline is
// only compared when the caller explicitly supplies one AND sets VerifyBaseline=true.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Neutraled.Builder;

/// <summary>
/// Optional integrity snapshot: normalized container path -> lower-case SHA-256 hex.
/// Task140's detached integrity manifest is not merged yet, so this is a deliberately minimal
/// caller-supplied interface. It never invents results: no comparison happens unless the caller sets
/// <see cref="NtlmodExtractOptions.VerifyBaseline"/>.
/// </summary>
public sealed class NtlmodExtractBaseline
{
    public NtlmodExtractBaseline(IReadOnlyDictionary<string, string> sha256ByPath)
    {
        if (sha256ByPath is null) throw new ArgumentNullException(nameof(sha256ByPath));
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in sha256ByPath)
        {
            var key = pair.Key.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
            copy[key] = pair.Value.ToLowerInvariant();
        }
        Sha256ByPath = copy;
    }

    public IReadOnlyDictionary<string, string> Sha256ByPath { get; }

    /// <summary>Build a snapshot of an existing directory tree (helper for callers and tests).</summary>
    public static NtlmodExtractBaseline FromDirectory(string directory)
    {
        var root = NtlmodArchivePaths.NormalizeRoot(directory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("baseline directory does not exist: " + root);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("baseline directory contains a reparse point: " + file);
            map[NtlmodArchivePaths.RelativeEntryName(root, file)] = NtlmodArchivePaths.Sha256Hex(file);
        }
        return new NtlmodExtractBaseline(map);
    }
}

/// <summary>Options for one extract attempt (Proposed).</summary>
public sealed class NtlmodExtractOptions
{
    public NtlmodContainerLimits Limits { get; init; } = NtlmodContainerLimits.Default;

    /// <summary>Optional expected SHA-256 snapshot; only consulted when <see cref="VerifyBaseline"/> is true.</summary>
    public NtlmodExtractBaseline? Baseline { get; init; }

    /// <summary>Explicit opt-in for baseline comparison. Missing baseline plus true is an error.</summary>
    public bool VerifyBaseline { get; init; }

    /// <summary>
    /// Observability/fault-injection hook invoked after the staging directory exists and before any
    /// payload is written. Production callers must not mutate the staging tree from it; tests use it
    /// to plant a junction and prove the extractor refuses to follow it.
    /// </summary>
    public Action<string>? OnStagingCreated { get; init; }

    /// <summary>
    /// Observability/fault-injection hook invoked after payload extraction and before the final
    /// staging scan and publish. Mutations it makes are validated by the rescan.
    /// </summary>
    public Action<string>? OnBeforePublish { get; init; }
}

/// <summary>One extracted regular file (relative "/"-separated path, byte length, SHA-256).</summary>
public sealed class NtlmodExtractFile
{
    public required string Path { get; init; }
    public long Length { get; init; }
    public string? Sha256 { get; init; }
}

/// <summary>Result of one transactional extract attempt (Proposed).</summary>
public sealed class NtlmodExtractResult
{
    public int ExitCode { get; init; }
    public bool Ok => ExitCode == 0;
    public string? ContainerPath { get; init; }
    public string? StagingParent { get; init; }
    public string? StagingPath { get; init; }
    public string? TargetPath { get; init; }
    public bool StagingCreated { get; init; }
    public bool Published { get; init; }
    public long TotalBytes { get; init; }
    public IReadOnlyList<NtlmodExtractFile> Files { get; init; } = Array.Empty<NtlmodExtractFile>();
    public IReadOnlyList<NtlmodArchiveDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodArchiveDiagnostic>();
    public NtlmodContainerResult? Container { get; init; }

    public override string ToString()
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(ExitCode).Append(" published=").Append(Published)
            .Append(" files=").Append(Files.Count);
        foreach (var diagnostic in Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }
}

/// <summary>
/// Transactional extractor prototype: validate -> staging -> per-entry bounded extraction ->
/// rescan -> atomic Directory.Move publish. Never throws; every failure is a structured result.
/// </summary>
public static class NtlmodExtract
{
    public const string StagingDirectoryPrefix = ".ntl-extract-";

    private sealed class ExpectedEntry
    {
        public required NtlmodContainerEntry Entry { get; init; }
        public required string Name { get; init; }
        public required long Length { get; init; }
    }

    public static NtlmodExtractResult Extract(
        string? containerPath,
        string? stagingParent,
        string? targetDirectory,
        NtlmodExtractOptions? options = null)
    {
        options ??= new NtlmodExtractOptions();
        var limits = options.Limits;
        var diagnostics = new List<NtlmodArchiveDiagnostic>();
        string? resolvedContainer = null;
        string? resolvedStagingParent = null;
        string? resolvedTarget = null;
        string? stagingPath = null;
        var stagingCreated = false;
        var published = false;
        NtlmodContainerResult? container = null;
        var extractedFiles = new List<NtlmodExtractFile>();
        long totalBytes = 0;

        NtlmodExtractResult Fail(string code, string message, string? entry = null)
        {
            diagnostics.Add(new NtlmodArchiveDiagnostic
            {
                Code = code,
                Severity = NtlmodArchiveSeverity.Error,
                Entry = entry,
                Message = message,
            });
            return new NtlmodExtractResult
            {
                ExitCode = 1,
                ContainerPath = resolvedContainer,
                StagingParent = resolvedStagingParent,
                StagingPath = stagingPath,
                TargetPath = resolvedTarget,
                StagingCreated = stagingCreated,
                Published = published,
                TotalBytes = totalBytes,
                Files = extractedFiles.ToArray(),
                Diagnostics = diagnostics.ToArray(),
                Container = container,
            };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(containerPath))
                return Fail(NtlmodArchiveCodes.ExtractArgument, "containerPath is required");
            if (string.IsNullOrWhiteSpace(stagingParent))
                return Fail(NtlmodArchiveCodes.ExtractArgument, "stagingParent is required");
            if (string.IsNullOrWhiteSpace(targetDirectory))
                return Fail(NtlmodArchiveCodes.ExtractArgument, "targetDirectory is required");

            try
            {
                resolvedContainer = Path.GetFullPath(containerPath);
                resolvedStagingParent = NtlmodArchivePaths.NormalizeRoot(stagingParent);
                resolvedTarget = NtlmodArchivePaths.NormalizeRoot(targetDirectory);
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.ExtractArgument, "a path argument is invalid: " + ex.Message);
            }

            if (!NtlmodArchivePaths.TryGetAttributes(resolvedContainer, out var containerAttributes, out var containerError))
                return Fail(NtlmodArchiveCodes.ExtractContainerMissing, containerError ?? "container file does not exist");
            if (NtlmodArchivePaths.IsDirectory(containerAttributes))
                return Fail(NtlmodArchiveCodes.ExtractContainerMissing, "containerPath is a directory");

            if (!NtlmodArchivePaths.TryGetAttributes(resolvedStagingParent, out var stagingParentAttributes, out var stagingParentError))
                return Fail(NtlmodArchiveCodes.ExtractStageParent, stagingParentError ?? "stagingParent does not exist");
            if (!NtlmodArchivePaths.IsDirectory(stagingParentAttributes))
                return Fail(NtlmodArchiveCodes.ExtractStageParent, "stagingParent is not a directory");
            if (NtlmodArchivePaths.IsReparsePoint(stagingParentAttributes))
                return Fail(NtlmodArchiveCodes.ExtractStageParent, "stagingParent is a reparse point");

            if (NtlmodArchivePaths.TryGetAttributes(resolvedTarget, out _, out _) || Directory.Exists(resolvedTarget))
                return Fail(NtlmodArchiveCodes.ExtractPublishTargetExists,
                    "targetDirectory already exists; the extractor never overwrites");

            if (string.Equals(resolvedStagingParent, resolvedTarget, NtlmodArchivePaths.Comparison)
                || NtlmodArchivePaths.IsWithinRoot(resolvedTarget, resolvedStagingParent))
                return Fail(NtlmodArchiveCodes.ExtractArgument,
                    "targetDirectory must not contain the staging parent");

            var stagingVolume = Path.GetPathRoot(resolvedStagingParent);
            var targetVolume = Path.GetPathRoot(resolvedTarget);
            if (stagingVolume is null || targetVolume is null
                || !string.Equals(stagingVolume, targetVolume, StringComparison.OrdinalIgnoreCase))
                return Fail(NtlmodArchiveCodes.ExtractPublishCrossVolume,
                    "stagingParent and targetDirectory must be on the same volume for an atomic move");

            // ---- open + full pre-validation (before any staging exists) ----------------------
            container = NtlmodContainerReader.Open(resolvedContainer, limits);
            if (!container.Opened)
                return Fail(NtlmodArchiveCodes.ExtractContainerNotOpened,
                    "container could not be opened: " + FirstContainerDiagnostic(container));
            if (container.ExitCode != 0)
                return Fail(NtlmodArchiveCodes.ExtractContainerRejected,
                    "container rejected by NtlmodContainerReader (exit=" + container.ExitCode + "): "
                    + FirstContainerDiagnostic(container));
            if (container.Manifest is null || !container.Manifest.Ok || container.ManifestIsLegacy)
                return Fail(NtlmodArchiveCodes.ExtractManifestRejected,
                    "container has no valid v2 manifest: " + FirstManifestDiagnostic(container));

            var expected = new List<ExpectedEntry>();
            var expectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long declaredTotal = 0;
            foreach (var entry in container.Entries)
            {
                if (entry.Kind != NtlmodContainerEntryKind.File)
                    return Fail(NtlmodArchiveCodes.ExtractEntryDirectory,
                        "directory entries are not supported by this extractor", entry.RawName);
                if (entry.IsSymlink)
                    return Fail(NtlmodArchiveCodes.ExtractEntrySymlink,
                        "symbolic-link entries are not extracted", entry.RawName);
                if (entry.Encrypted)
                    return Fail(NtlmodArchiveCodes.ExtractEntryFlags,
                        "encrypted entries are not supported", entry.RawName);
                if (entry.UsesDataDescriptor)
                    return Fail(NtlmodArchiveCodes.ExtractEntryFlags,
                        "data-descriptor entries are not supported", entry.RawName);
                if (entry.UsesZip64)
                    return Fail(NtlmodArchiveCodes.ExtractEntryFlags,
                        "ZIP64 entries are not supported", entry.RawName);
                if (entry.CompressionMethod != 0 && entry.CompressionMethod != 8)
                    return Fail(NtlmodArchiveCodes.ExtractEntryMethod,
                        "unsupported compression method " + entry.CompressionMethod, entry.RawName);
                if (!NtlmodArchivePaths.TryNormalizeEntryPath(entry.NormalizedName, out var normalized, out var pathError))
                    return Fail(NtlmodArchiveCodes.ExtractEntryPath,
                        pathError ?? "entry path is invalid", entry.RawName);
                if (!expectedNames.Add(normalized))
                    return Fail(NtlmodArchiveCodes.ExtractEntryDuplicate,
                        "two entries resolve to the same normalized path", entry.RawName);
                if (entry.UncompressedLength < 0)
                    return Fail(NtlmodArchiveCodes.ExtractEntrySize,
                        "entry declares a negative uncompressed size", entry.RawName);
                if (entry.UncompressedLength > limits.MaxEntryUncompressedBytes)
                    return Fail(NtlmodArchiveCodes.ExtractEntryLimit,
                        "entry declares " + entry.UncompressedLength + " bytes, over the "
                        + limits.MaxEntryUncompressedBytes + " byte per-entry limit", entry.RawName);
                declaredTotal += entry.UncompressedLength;
                if (declaredTotal > limits.MaxTotalUncompressedBytes)
                    return Fail(NtlmodArchiveCodes.ExtractEntryLimit,
                        "entries declare " + declaredTotal + " bytes, over the "
                        + limits.MaxTotalUncompressedBytes + " byte total limit", entry.RawName);

                expected.Add(new ExpectedEntry
                {
                    Entry = entry,
                    Name = normalized,
                    Length = entry.UncompressedLength,
                });
            }

            // ---- unique staging directory ----------------------------------------------------
            var stagingName = StagingDirectoryPrefix + Guid.NewGuid().ToString("N");
            stagingPath = Path.Combine(resolvedStagingParent, stagingName);
            if (NtlmodArchivePaths.TryGetAttributes(stagingPath, out _, out _))
                return Fail(NtlmodArchiveCodes.ExtractStageCreate,
                    "a unique staging directory could not be allocated");
            try
            {
                Directory.CreateDirectory(stagingPath);
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.ExtractStageCreate,
                    "staging directory could not be created: " + ex.Message);
            }
            stagingCreated = true;
            if (!NtlmodArchivePaths.TryGetAttributes(stagingPath, out var stagingAttributes, out _)
                || NtlmodArchivePaths.IsReparsePoint(stagingAttributes))
                return Fail(NtlmodArchiveCodes.ExtractStageReparse,
                    "the new staging directory is missing or a reparse point");

            if (!RunHook(options.OnStagingCreated, stagingPath, out var hookError))
                return Fail(NtlmodArchiveCodes.ExtractHook,
                    "OnStagingCreated hook failed: " + hookError);

            // ---- bounded per-entry extraction ------------------------------------------------
            try
            {
                using var stream = new FileStream(resolvedContainer, FileMode.Open, FileAccess.Read, FileShare.Read);
                foreach (var item in expected.OrderBy(entry => entry.Name, StringComparer.Ordinal))
                {
                    var fullPath = Path.GetFullPath(Path.Combine(
                        stagingPath,
                        item.Name.Replace('/', Path.DirectorySeparatorChar)));
                    if (!NtlmodArchivePaths.IsWithinRoot(stagingPath, fullPath)
                        || string.Equals(stagingPath, fullPath, NtlmodArchivePaths.Comparison))
                        return Fail(NtlmodArchiveCodes.ExtractPathEscape,
                            "normalized entry path escapes the staging root", item.Name);

                    if (!TryEnsureParentDirectories(stagingPath, item.Name, out var parentCode, out var parentMessage, out var parentEntry))
                        return Fail(parentCode, parentMessage, parentEntry);

                    if (NtlmodArchivePaths.TryGetAttributes(fullPath, out _, out _))
                        return Fail(NtlmodArchiveCodes.ExtractPathConflict,
                            "the destination already exists in staging", item.Name);

                    var data = NtlmodContainerReader.ReadEntryData(
                        stream, item.Entry, limits.MaxEntryUncompressedBytes, out var readError);
                    if (data is null)
                        return Fail(MapReadError(readError ?? "entry could not be read"),
                            readError ?? "entry could not be read", item.Name);

                    if (data.LongLength != item.Length)
                        return Fail(NtlmodArchiveCodes.ExtractEntrySize,
                            "actual output length " + data.LongLength + " does not match the declared "
                            + item.Length, item.Name);

                    totalBytes += data.LongLength;
                    if (totalBytes > limits.MaxTotalUncompressedBytes)
                        return Fail(NtlmodArchiveCodes.ExtractEntryLimit,
                            "actual output exceeds the " + limits.MaxTotalUncompressedBytes + " byte total limit",
                            item.Name);

                    try
                    {
                        using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            output.Write(data, 0, data.Length);
                    }
                    catch (Exception ex)
                    {
                        return Fail(NtlmodArchiveCodes.ExtractPathCreate,
                            "payload could not be written with CreateNew: " + ex.Message, item.Name);
                    }

                    if (!NtlmodArchivePaths.TryGetAttributes(fullPath, out var fileAttributes, out _)
                        || NtlmodArchivePaths.IsReparsePoint(fileAttributes)
                        || NtlmodArchivePaths.IsDirectory(fileAttributes))
                        return Fail(NtlmodArchiveCodes.ExtractPathReparse,
                            "the written payload is missing, a directory, or a reparse point", item.Name);
                    var actualLength = new FileInfo(fullPath).Length;
                    if (actualLength != data.LongLength)
                        return Fail(NtlmodArchiveCodes.ExtractEntrySize,
                            "written file length " + actualLength + " does not match " + data.LongLength,
                            item.Name);
                }
            }
            catch (Exception ex)
            {
                return Fail(NtlmodArchiveCodes.ExtractIo,
                    "extraction failed while reading the container: " + ex.GetType().Name + ": " + ex.Message);
            }

            // The hook runs before the final scan on purpose: a test (or a future observer) that
            // mutates the staging tree must be caught by validation, not silently published.
            if (!RunHook(options.OnBeforePublish, stagingPath, out var beforePublishError))
                return Fail(NtlmodArchiveCodes.ExtractHook,
                    "OnBeforePublish hook failed: " + beforePublishError);

            // ---- staging rescan and optional integrity baseline ------------------------------
            if (!TryScanStaging(stagingPath, expected, extractedFiles, out var scanCode, out var scanMessage))
                return Fail(scanCode, scanMessage);

            if (options.VerifyBaseline)
            {
                if (options.Baseline is null)
                    return Fail(NtlmodArchiveCodes.ExtractBaselineMissing,
                        "VerifyBaseline was requested but no baseline was supplied");
                if (!TryVerifyBaseline(extractedFiles, options.Baseline, out var baselineCode, out var baselineMessage))
                    return Fail(baselineCode, baselineMessage);
            }

            // ---- transactional publish -------------------------------------------------------
            if (NtlmodArchivePaths.TryGetAttributes(resolvedTarget, out _, out _) || Directory.Exists(resolvedTarget))
                return Fail(NtlmodArchiveCodes.ExtractPublishTargetExists,
                    "targetDirectory appeared before publish; refusing to overwrite");
            var targetParent = Path.GetDirectoryName(resolvedTarget);
            if (string.IsNullOrEmpty(targetParent) || !Directory.Exists(targetParent))
                return Fail(NtlmodArchiveCodes.ExtractPublishParent,
                    "the target parent directory does not exist: " + (targetParent ?? "(none)"));
            if (!NtlmodArchivePaths.TryGetAttributes(stagingPath, out var publishStagingAttributes, out _)
                || NtlmodArchivePaths.IsReparsePoint(publishStagingAttributes))
                return Fail(NtlmodArchiveCodes.ExtractStageReparse,
                    "the staging directory disappeared or became a reparse point before publish");

            try
            {
                Directory.Move(stagingPath, resolvedTarget);
            }
            catch (Exception ex)
            {
                var code = (NtlmodArchivePaths.TryGetAttributes(resolvedTarget, out _, out _) || Directory.Exists(resolvedTarget))
                    ? NtlmodArchiveCodes.ExtractPublishTargetExists
                    : NtlmodArchiveCodes.ExtractPublishMove;
                return Fail(code, "the staging directory could not be published: " + ex.Message);
            }

            published = true;
            stagingPath = null;
            return new NtlmodExtractResult
            {
                ExitCode = 0,
                ContainerPath = resolvedContainer,
                StagingParent = resolvedStagingParent,
                StagingPath = null,
                TargetPath = resolvedTarget,
                StagingCreated = stagingCreated,
                Published = true,
                TotalBytes = totalBytes,
                Files = extractedFiles.ToArray(),
                Diagnostics = diagnostics.ToArray(),
                Container = container,
            };
        }
        catch (Exception ex)
        {
            return Fail(NtlmodArchiveCodes.ExtractInternal,
                "unexpected extract failure: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (!published && stagingPath is not null)
                NtlmodArchivePaths.TryDeleteTree(stagingPath, out _);
        }
    }

    private static bool TryEnsureParentDirectories(
        string stagingRoot,
        string relativeEntryPath,
        out string code,
        out string message,
        out string? entry)
    {
        code = "";
        message = "";
        entry = null;
        var segments = relativeEntryPath.Split('/');
        var current = stagingRoot;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (!NtlmodArchivePaths.TryGetAttributes(current, out var attributes, out var attributeError))
            {
                if (attributeError is not null)
                {
                    code = NtlmodArchiveCodes.ExtractPathCreate;
                    message = "parent directory could not be inspected: " + attributeError;
                    entry = relativeEntryPath;
                    return false;
                }
                try
                {
                    Directory.CreateDirectory(current);
                }
                catch (Exception ex)
                {
                    code = NtlmodArchiveCodes.ExtractPathCreate;
                    message = "parent directory could not be created: " + ex.Message;
                    entry = relativeEntryPath;
                    return false;
                }
                if (!NtlmodArchivePaths.TryGetAttributes(current, out attributes, out attributeError)
                    || NtlmodArchivePaths.IsReparsePoint(attributes)
                    || !NtlmodArchivePaths.IsDirectory(attributes))
                {
                    code = NtlmodArchiveCodes.ExtractPathReparse;
                    message = "a created parent directory is a reparse point or not a directory";
                    entry = relativeEntryPath;
                    return false;
                }
                continue;
            }

            if (NtlmodArchivePaths.IsReparsePoint(attributes))
            {
                code = NtlmodArchiveCodes.ExtractPathReparse;
                message = "parent path segment '" + segments[i] + "' is a reparse point";
                entry = relativeEntryPath;
                return false;
            }
            if (!NtlmodArchivePaths.IsDirectory(attributes))
            {
                code = NtlmodArchiveCodes.ExtractPathConflict;
                message = "parent path segment '" + segments[i] + "' is a file, not a directory";
                entry = relativeEntryPath;
                return false;
            }
        }
        return true;
    }

    private static bool TryScanStaging(
        string stagingRoot,
        IReadOnlyList<ExpectedEntry> expected,
        List<NtlmodExtractFile> files,
        out string code,
        out string message)
    {
        code = "";
        message = "";
        var expectedByName = new Dictionary<string, ExpectedEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in expected)
            expectedByName[item.Name] = item;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!ScanDirectory(stagingRoot, stagingRoot, expectedByName, seen, files, ref code, ref message))
            return false;
        if (seen.Count != expectedByName.Count)
        {
            var missing = expectedByName.Keys.FirstOrDefault(key => !seen.Contains(key)) ?? "(unknown)";
            code = NtlmodArchiveCodes.ExtractStageContent;
            message = "the staging tree is missing the expected file '" + missing + "'";
            return false;
        }
        return true;
    }

    private static bool ScanDirectory(
        string stagingRoot,
        string currentDirectory,
        Dictionary<string, ExpectedEntry> expectedByName,
        HashSet<string> seen,
        List<NtlmodExtractFile> files,
        ref string code,
        ref string message)
    {
        foreach (var info in new DirectoryInfo(currentDirectory).EnumerateFileSystemInfos(
                     "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = false,
                         AttributesToSkip = 0,
                         IgnoreInaccessible = false,
                         ReturnSpecialDirectories = false,
                     }))
        {
            var attributes = info.Attributes;
            if (NtlmodArchivePaths.IsReparsePoint(attributes))
            {
                code = NtlmodArchiveCodes.ExtractStageReparseFound;
                message = "the staging tree contains a reparse point: "
                    + NtlmodArchivePaths.RelativeEntryName(stagingRoot, info.FullName);
                return false;
            }
            if (NtlmodArchivePaths.IsDirectory(attributes))
            {
                if (!ScanDirectory(stagingRoot, info.FullName, expectedByName, seen, files, ref code, ref message))
                    return false;
                continue;
            }

            var relative = NtlmodArchivePaths.RelativeEntryName(stagingRoot, info.FullName);
            if (!expectedByName.TryGetValue(relative, out var expectedEntry))
            {
                code = NtlmodArchiveCodes.ExtractStageContent;
                message = "the staging tree contains an unexpected file '" + relative + "'";
                return false;
            }
            if (!seen.Add(relative))
            {
                code = NtlmodArchiveCodes.ExtractStageContent;
                message = "the staging tree contains the file '" + relative + "' more than once";
                return false;
            }
            var length = new FileInfo(info.FullName).Length;
            if (length != expectedEntry.Length)
            {
                code = NtlmodArchiveCodes.ExtractStageContent;
                message = "the staging file '" + relative + "' is " + length + " bytes, expected "
                    + expectedEntry.Length;
                return false;
            }
            files.Add(new NtlmodExtractFile
            {
                Path = relative,
                Length = length,
                Sha256 = NtlmodArchivePaths.TrySha256Hex(info.FullName),
            });
        }
        return true;
    }

    private static bool TryVerifyBaseline(
        IReadOnlyList<NtlmodExtractFile> files,
        NtlmodExtractBaseline baseline,
        out string code,
        out string message)
    {
        code = "";
        message = "";
        var byPath = new Dictionary<string, NtlmodExtractFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            byPath[file.Path] = file;

        foreach (var pair in baseline.Sha256ByPath)
        {
            if (!byPath.TryGetValue(pair.Key, out var file))
            {
                code = NtlmodArchiveCodes.ExtractBaselineMismatch;
                message = "baseline expected the file '" + pair.Key + "' but staging does not contain it";
                return false;
            }
            if (file.Sha256 is null)
            {
                code = NtlmodArchiveCodes.ExtractBaselineMismatch;
                message = "the SHA-256 of '" + pair.Key + "' could not be computed";
                return false;
            }
            if (!string.Equals(file.Sha256, pair.Value, StringComparison.OrdinalIgnoreCase))
            {
                code = NtlmodArchiveCodes.ExtractBaselineMismatch;
                message = "SHA-256 mismatch for '" + pair.Key + "': expected " + pair.Value
                    + ", actual " + file.Sha256;
                return false;
            }
        }

        foreach (var file in files)
        {
            if (!baseline.Sha256ByPath.ContainsKey(file.Path))
            {
                code = NtlmodArchiveCodes.ExtractBaselineExtra;
                message = "staging contains '" + file.Path + "', which is absent from the baseline";
                return false;
            }
        }
        return true;
    }

    private static bool RunHook(Action<string>? hook, string stagingRoot, out string error)
    {
        error = "";
        if (hook is null) return true;
        try
        {
            hook(stagingRoot);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    private static string MapReadError(string error)
    {
        if (error.Contains("CRC", StringComparison.Ordinal))
            return NtlmodArchiveCodes.ExtractEntryCrc;
        if (error.Contains("limit", StringComparison.OrdinalIgnoreCase))
            return NtlmodArchiveCodes.ExtractEntryLimit;
        if (error.Contains("declared uncompressed size", StringComparison.Ordinal))
            return NtlmodArchiveCodes.ExtractEntrySize;
        if (error.StartsWith("unsupported compression method", StringComparison.Ordinal))
            return NtlmodArchiveCodes.ExtractEntryMethod;
        if (error.Contains("data descriptor", StringComparison.Ordinal))
            return NtlmodArchiveCodes.ExtractEntryFlags;
        return NtlmodArchiveCodes.ExtractEntryRead;
    }

    private static string FirstContainerDiagnostic(NtlmodContainerResult result)
    {
        var first = result.Diagnostics.FirstOrDefault();
        return first is null ? "no diagnostic" : first.ToString();
    }

    private static string FirstManifestDiagnostic(NtlmodContainerResult result)
    {
        var manifestFirst = result.Manifest?.Diagnostics.FirstOrDefault();
        if (manifestFirst is not null) return manifestFirst.ToString();
        var containerFirst = result.Diagnostics.FirstOrDefault();
        return containerFirst is null ? "no diagnostic" : containerFirst.ToString();
    }
}
