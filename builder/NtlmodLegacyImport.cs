// Convert an already inspected legacy archive to a fresh v2 package. The original is never
// extracted with ZipFile, changed in place, or implicitly installed into a game or workspace.
using System.Security.Cryptography;

namespace Neutraled.Builder;

internal sealed record NtlmodLegacyImportResult(
    bool Published, bool CleanupComplete, string? Sha256, IReadOnlyList<NtlmodArchiveDiagnostic> Diagnostics);

internal static class NtlmodLegacyImport
{
    private sealed record Owned(string Path, bool Directory, string Identity, string? Digest);

    internal static NtlmodLegacyImportResult Convert(FileStream source, NtlmodMigrationPlan plan, string output)
    {
        var diagnostics = new List<NtlmodArchiveDiagnostic>();
        void Error(string code, string message) => diagnostics.Add(new() { Code = code, Message = message });
        if (!OperatingSystem.IsWindows())
            Error("MIG-PLATFORM", "conversion requires Windows exclusive directory creation and handle protection");
        if (!plan.IsAppliable || !plan.SourceContainerUnchanged || plan.CandidateValidation?.Ok != true ||
            plan.CandidateBytes is null || plan.UnmappedFields.Count != 0 || plan.WarningCount > 0 ||
            plan.HasCode(NtlmodMigrationCodes.AuthorPrecedence))
            Error("MIG-REVIEW-REQUIRED", "inspect migration warnings and unmapped behavior before constructing a new Mod");
        if (WorkspaceCoordination.IsProtectedOutput(output) ||
            NtlmodArchivePaths.TryGetAttributes(output, out _, out var probeError) || probeError != null)
            Error("MIG-OUTPUT-UNSAFE", "conversion requires a new file outside protected workspace paths");
        if (diagnostics.Count > 0) return new(false, true, null, diagnostics);

        var parent = Path.GetDirectoryName(output)!;
        using var parentPin = new InstallerPaths();
        parentPin.Pin(parent);
        var stage = Path.Combine(parent, ".ntl-convert-" + Guid.NewGuid().ToString("N"));
        var owned = new Stack<Owned>();
        bool published = false;
        bool cleanupComplete = true;
        string? digest = null;
        try
        {
            source.Position = 0;
            if (!StringComparer.OrdinalIgnoreCase.Equals(System.Convert.ToHexString(SHA256.HashData(source)),
                    plan.SourceContainerSha256After))
                throw new InvalidDataException("legacy source changed after inspection");
            var legacy = NtlmodContainerReader.Open(source, source.Name);
            if (!legacy.Ok || !legacy.ManifestIsLegacy)
                throw new InvalidDataException("expected a valid legacy input");
            using var pins = new InstallerPaths();
            var directories = new HashSet<string>(StringComparer.Ordinal);
            void AddDirectory(string path)
            {
                if (!directories.Add(path)) return;
                if (!NtlmodWorkspace.TryCreateDirectoryExclusive(path, out _))
                    throw new IOException("stage path unavailable");
                owned.Push(new(path, true, InstallerPaths.Identity(path, true), null));
                pins.Pin(path);
            }

            AddDirectory(stage);
            var root = Path.Combine(stage, "source");
            AddDirectory(root);
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            var manifest = Path.Combine(root, NtlmodManifestFormat.FileName);
            var candidate = NtlmodLegacyManifestMigrator.WriteCandidate(plan, manifest);
            if (!candidate.Ok) throw new IOException("could not publish a fresh manifest candidate");
            var manifestDigest = System.Convert.ToHexString(SHA256.HashData(plan.CandidateBytes!));
            owned.Push(new(manifest, false, InstallerPaths.Identity(manifest, false), manifestDigest));
            expected.Add(NtlmodManifestFormat.FileName, manifestDigest);
            var files = legacy.Entries.Where(e => e.Kind == NtlmodContainerEntryKind.File)
                .ToDictionary(e => e.RawName, StringComparer.Ordinal);

            // Each resource must come from an exact, bounded and CRC-verified file entry.
            foreach (var path in plan.ResourcePaths)
            {
                if (!NtlmodArchivePaths.TryNormalizeEntryPath(path, out var canonical, out _) || canonical != path ||
                    !files.TryGetValue(path, out var entry) || NtlmodPackRules.IsExcluded(path, out _))
                    throw new InvalidDataException("legacy payload cannot be represented at the declared path");
                var bytes = NtlmodContainerReader.ReadEntryData(source, entry,
                    NtlmodContainerLimits.Default.MaxEntryUncompressedBytes, out var readError);
                if (bytes is null || readError != null) throw new InvalidDataException("legacy payload failed verification");
                var destination = root;
                var segments = path.Split('/');
                foreach (var segment in segments[..^1])
                {
                    destination = Path.Combine(destination, segment);
                    AddDirectory(destination);
                }
                destination = Path.Combine(destination, segments[^1]);
                using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                var hash = System.Convert.ToHexString(SHA256.HashData(bytes));
                owned.Push(new(destination, false, InstallerPaths.Identity(destination, false), hash));
                expected.Add(path, hash);
            }

            if (expected.Count != files.Count)
                throw new InvalidDataException("conversion would omit one or more legacy files");
            var target = Path.Combine(stage, "packed.ntlmod");
            var pack = NtlmodPack.Pack(root, manifest, target);
            diagnostics.AddRange(pack.Diagnostics);
            if (pack.OutputCreated && pack.Sha256 is not null)
            {
                var packed = new Owned(target, false, InstallerPaths.Identity(target, false), pack.Sha256);
                owned.Push(packed);
                using (var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var verified = NtlmodContainerReader.Open(stream, target);
                    var actual = NtlmodIntegrity.BuildFromStream(stream, verified);
                    if (!pack.Ok || !verified.Ok || verified.Manifest?.Ok != true || !actual.Ok ||
                        actual.Entries.Count != expected.Count || actual.Entries.Any(e =>
                            !expected.TryGetValue(e.Path, out var hash) ||
                            !StringComparer.OrdinalIgnoreCase.Equals(hash, e.Sha256)))
                        throw new InvalidDataException("packed bytes differ from the source or validated candidate");
                }
                if (WorkspaceCoordination.IsProtectedOutput(output))
                    throw new InvalidDataException("output became protected while packing");
                InstallerPaths.Rename(target, output, false, sourceId: packed.Identity, contentHash: pack.Sha256);
                published = true;
                digest = pack.Sha256;
                owned.Pop();
            }
        }
        catch (InvalidDataException ex) { Error("MIG-VERIFY", ex.Message); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error("MIG-IO", "conversion stopped (" + ex.GetType().Name + ")");
        }
        finally
        {
            // Never recursively remove a directory. Leave replacements or unrecognized children
            // in place and report the retained stage, including after a successful publication.
            while (owned.TryPop(out var item))
            {
                try
                {
                    using var pin = new InstallerPaths();
                    pin.Pin(Path.GetDirectoryName(item.Path)!);
                    InstallerPaths.Remove(item.Path, item.Directory, sourceId: item.Identity, contentHash: item.Digest);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { cleanupComplete = false; }
            }
            if (!cleanupComplete)
                Error("MIG-CLEANUP", "could not safely remove all staging items under " + Path.GetFileName(stage));
        }
        return new(published, cleanupComplete, digest, diagnostics);
    }
}
