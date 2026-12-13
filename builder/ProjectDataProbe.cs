namespace Neutraled.Builder;

/// <summary>An explicit read-only probe. Neither project-check nor config loading calls discovery.</summary>
public sealed record ProjectDataProbe(bool Configured, string? GameRoot, string? DataWin,
    IReadOnlyDictionary<string, string> Chapters, IReadOnlyList<string> Diagnostics)
{
    public bool Available => DataWin != null && Diagnostics.Count == 0;

    public static ProjectDataProbe FromWorkspace(string workspace)
    {
        var config = NtlmodWorkspaceConfigService.Load(workspace);
        if (!config.Ok) return new(false, null, null, new Dictionary<string, string>(), ["DS-CONFIG-INVALID"]);
        var environment = config.Config?.Environment;
        return Inspect(environment?.GameRoot, environment?.DataWin);
    }

    public static ProjectDataProbe FromProject(ProjectContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ExitCode >= 3) return new(false, null, null, new Dictionary<string, string>(), ["DS-PROJECT-INVALID"]);
        string? Resolve(string? raw) => raw == null ? null : Path.GetFullPath(raw, context.ProjectRoot);
        return Inspect(Resolve(context.Data.GameRoot), Resolve(context.Data.DataWin));
    }

    public static ProjectDataProbe Inspect(string? gameRoot, string? explicitDataWin = null)
    {
        var chapters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var issues = new List<string>();
        bool configured = gameRoot != null || explicitDataWin != null;
        string? root = null, data = null;
        ProjectDataProbe Result() => new(configured, root, data, chapters, issues.ToArray());
        if (!configured) return Result();

        static string RequirePath(string path, ProjectPathRole role)
        {
            if (!ProjectPathValidation.TryNormalizeText(path, role, out var normalized, out _, out _)
                || !Path.IsPathFullyQualified(normalized) || normalized[Path.GetPathRoot(normalized)!.Length..].Contains(':'))
                throw new InvalidDataException();
            return Path.GetFullPath(normalized);
        }
        static bool Check(string path, bool directory)
        {
            if (!WorkspaceCoordination.SafeAncestors(path)) throw new InvalidDataException();
            if (!NtlmodArchivePaths.TryGetAttributes(path, out var attr, out var error))
            {
                if (error != null) throw new IOException();
                return false;
            }
            if (NtlmodArchivePaths.IsReparsePoint(attr) || NtlmodArchivePaths.IsDirectory(attr) != directory)
                throw new InvalidDataException();
            if (directory) return true;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return input.ReadByte() >= 0;
        }

        try
        {
            if (gameRoot != null)
            {
                root = RequirePath(gameRoot, ProjectPathRole.GameRoot);
                if (!Check(root, true)) { issues.Add("DS-ROOT-MISSING"); return Result(); }
                // Known on-disk chapter spelling only. No parent traversal or Steam enumeration.
                foreach (var suffix in new[] { "windows", "linux", "unix", "macos" })
                for (int n = 1; n <= 7; ++n)
                {
                    var name = $"chapter{n}_{suffix}";
                    var path = Path.Combine(root, name);
                    if (!Check(path, true)) continue;
                    var file = Path.Combine(path, "data.win");
                    if (Check(file, false)) chapters.Add(name, file);
                    else issues.Add("DS-CHAPTER-UNAVAILABLE:" + name);
                }
            }
            string target = explicitDataWin != null ? RequirePath(explicitDataWin, ProjectPathRole.DataWin)
                : Paths.RootDataWin(root!);
            if (!target.EndsWith(".win", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            if (Check(target, false)) data = target;
            else issues.Add("DS-DATA-UNAVAILABLE");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            issues.Add(e is IOException or UnauthorizedAccessException ? "DS-UNREADABLE" : "DS-PATH-INVALID");
        }
        return Result();
    }
}
