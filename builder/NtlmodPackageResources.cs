namespace Neutraled.Builder;

// Physical ZIP validation and manifest validity are distinct. Only exact, regular file entries
// can satisfy a declaration. "kind" is descriptive, not a license to traverse a directory.
internal static class NtlmodPackageResources
{
    internal static bool Validate(NtlmodContainerResult container, out string? error)
    {
        error = null;
        if (container.Manifest?.Manifest is not { } manifest)
        {
            error = "no usable manifest";
            return false;
        }
        var files = new HashSet<string>(StringComparer.Ordinal);
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in container.Entries)
        {
            var name = entry.NormalizedName;
            if (entry.Kind == NtlmodContainerEntryKind.File) files.Add(name);
            else dirs.Add(name);
            for (int slash = name.LastIndexOf('/'); slash > 0; slash = name.LastIndexOf('/', slash - 1))
                dirs.Add(name[..slash]);
        }
        foreach (var resource in manifest.Resources)
        {
            if (!NtlmodManifestPathRules.TryNormalize(resource.Path, out var path, out error)) return false;
            if (files.Contains(path)) continue;
            var folded = path.ToLowerInvariant();
            if (resource.Optional && !files.Contains(folded) && !dirs.Contains(folded)) continue;
            error = "declared resource needs an exact file entry: " + path;
            return false;
        }
        return true;
    }
}
