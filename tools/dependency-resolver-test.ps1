<#
.SYNOPSIS
    Task145 tests: NTLMOD dependency resolver and graph queries (in-memory only).

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodArchiveIo,
    NtlmodWorkspaceModel, NtlmodDependencyResolver), embeds the repository manifest schema, and
    exercises NtlmodDependencyResolver.Resolve and NtlmodDependencyGraph against real mods built
    with NtlmodManifestReader.ReadText plus hand-built NtlmodWorkspaceMod models for conditions the
    manifest reader refuses to project (invalid constraint text, duplicate manifest ids).

    The resolver itself never touches the disk; this script only writes inside its own temporary
    directory and never modifies the repository.

    Exit codes: 0 = all checks passed, 1 = check failures, 2 = environment/build failure.

.PARAMETER RepoRoot
    Worktree root. Defaults to the parent of this script's directory.

.PARAMETER Keep
    Keep the temporary build directory (its path is printed).
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [switch] $Keep
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if (-not $RepoRoot) {
    $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}
if (-not (Test-Path (Join-Path $RepoRoot 'builder/NtlmodDependencyResolver.cs'))) {
    Write-Output "ERROR: builder/NtlmodDependencyResolver.cs not found under $RepoRoot"
    exit 2
}

function Find-DotNet {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $local = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
    if (Test-Path $local) { return $local }
    $machine = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
    if (Test-Path $machine) { return $machine }
    return $null
}

$dotnetPath = Find-DotNet
if (-not $dotnetPath) {
    Write-Output 'ERROR: dotnet not found (install the .NET SDK 9)'
    exit 2
}
Write-Output "dotnet: $dotnetPath"

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-dependency-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
Write-Output "work: $tempRoot"

try {
    $schemaPath = Join-Path $RepoRoot 'docs/contracts/schemas/ntlmod-manifest.schema.json'
    if (-not (Test-Path $schemaPath)) {
        Write-Output "ERROR: manifest schema not found: $schemaPath"
        exit 2
    }

    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>ntl-dep-test</AssemblyName>
    <RootNamespace>NtlDepTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8604</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__REPO_ROOT__/builder/JsonText.cs" Link="builder/JsonText.cs" />
    <Compile Include="__REPO_ROOT__/builder/ProjectFileReader.cs" Link="builder/ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodVersion.cs" Link="builder/NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodManifest.cs" Link="builder/NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodManifestValidation.cs" Link="builder/NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodArchiveIo.cs" Link="builder/NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodWorkspaceModel.cs" Link="builder/NtlmodWorkspaceModel.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodDependencyResolver.cs" Link="builder/NtlmodDependencyResolver.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
  </ItemGroup>
  <ItemGroup>
    <EmbeddedResource Include="__SCHEMA__" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" Link="Schemas/ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@

    $program = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;

    private static int Main()
    {
        Run("single", SingleNoDependencies);
        Run("satisfied", SatisfiedRanges);
        Run("missing", MissingDependency);
        Run("optional", OptionalMissing);
        Run("mismatch", VersionMismatch);
        Run("invalid-constraint", InvalidConstraints);
        Run("duplicate", DuplicateDependencies);
        Run("self", SelfDependency);
        Run("duplicate-mod-id", DuplicateModIds);
        Run("chain", TransitiveChain);
        Run("diamond", DiamondQueries);
        Run("ring-cycle", RingCycle);
        Run("double-cycle", DoubleCycle);
        Run("back-edge-boundary", BackEdgeBoundary);
    Run("topo-determinism", TopologyDeterminism);
        Run("repeat-determinism", RepeatDeterminism);
        Run("invalid-input", InvalidInputs);

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAIL " + name + "/unexpected :: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok) Console.WriteLine("PASS " + label);
        else
        {
            _failures++;
            Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : ""));
        }
    }

    // ---------------------------------------------------------------- fixtures

    private static string Q(string value) => ((char)34).ToString() + value + ((char)34).ToString();

    private static string FirstDiagnostic(NtlmodManifestReadResult read)
        => read.Diagnostics.Count == 0 ? "(none)" : read.Diagnostics[0].Code + ": " + read.Diagnostics[0].Message;

    private static NtlmodWorkspaceMod ReadMod(string id, string version, params (string Id, string? Version, bool Optional)[] deps)
    {
        var json = new StringBuilder();
        json.Append('{');
        json.Append(Q("manifestVersion")).Append(":2,");
        json.Append(Q("id")).Append(':').Append(Q(id)).Append(',');
        json.Append(Q("name")).Append(':').Append(Q(id)).Append(',');
        json.Append(Q("version")).Append(':').Append(Q(version));
        if (deps.Length > 0)
        {
            json.Append(',').Append(Q("dependencies")).Append(":[");
            for (var i = 0; i < deps.Length; i++)
            {
                if (i > 0) json.Append(',');
                json.Append('{').Append(Q("id")).Append(':').Append(Q(deps[i].Id));
                if (deps[i].Version is not null) json.Append(',').Append(Q("version")).Append(':').Append(Q(deps[i].Version!));
                if (deps[i].Optional) json.Append(',').Append(Q("optional")).Append(":true");
                json.Append('}');
            }
            json.Append(']');
        }
        json.Append('}');

        var read = NtlmodManifestReader.ReadText(json.ToString(), "inline:" + id);
        Check(read.Manifest is not null, "readmod/" + id + "/manifest", "exit=" + read.ExitCode + " " + FirstDiagnostic(read));
        return new NtlmodWorkspaceMod
        {
            DirectoryName = "mods/" + id,
            RootPath = "C:/fixtures/mods/" + id,
            ManifestPath = "C:/fixtures/mods/" + id + "/ntlmod.json",
            Manifest = read.Manifest,
            ManifestResult = read,
            Ok = read.ExitCode == 0,
        };
    }

    private static NtlmodWorkspaceMod ManualMod(string id, string version, params NtlmodDependency[] deps)
    {
        var manifest = new NtlmodManifest { Id = id, Version = version };
        if (NtlmodSemVer.TryParse(version, out var parsed, out _)) manifest.ParsedVersion = parsed;
        foreach (var dep in deps) manifest.Dependencies.Add(dep);
        return new NtlmodWorkspaceMod
        {
            DirectoryName = "mods/" + id,
            RootPath = "C:/fixtures/mods/" + id,
            ManifestPath = "C:/fixtures/mods/" + id + "/ntlmod.json",
            Manifest = manifest,
            Ok = true,
        };
    }

    private static NtlmodDependency Dep(string id, string? version = null, bool optional = false)
    {
        var dep = new NtlmodDependency { Id = id, VersionText = version, Optional = optional };
        if (version is not null && NtlmodVersionRange.TryParse(version, out var range, out _)) dep.Range = range;
        return dep;
    }

    // Range stays null on purpose: the resolver has to re-parse VersionText with NtlmodVersionRange.
    private static NtlmodDependency RawDep(string id, string versionText, bool optional = false)
        => new NtlmodDependency { Id = id, VersionText = versionText, Optional = optional };

    // ---------------------------------------------------------------- assertions

    private static string Dump(NtlmodDependencyResolutionResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode);
        builder.Append(" resolved=").Append(result.ResolvedCount);
        builder.Append(" unresolved=").Append(result.UnresolvedCount);
        builder.Append(" graph=").Append(result.Graph is null ? -1 : result.Graph.Count);
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append('/').Append(diagnostic.Severity).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }

    private static bool HasCode(NtlmodDependencyResolutionResult result, string code)
        => result.Diagnostics.Any(diagnostic => diagnostic.Code == code);

    private static bool HasSeverity(NtlmodDependencyResolutionResult result, string code, NtlmodWorkspaceSeverity severity)
        => result.Diagnostics.Any(diagnostic => diagnostic.Code == code && diagnostic.Severity == severity);

    private static int CountCode(NtlmodDependencyResolutionResult result, string code)
        => result.Diagnostics.Count(diagnostic => diagnostic.Code == code);

    private static void Observe(string text) => Console.WriteLine("OBSERVE " + text);

    private static string Seq(IEnumerable<string>? values) => values is null ? "<null>" : string.Join(">", values);

    private static bool SeqEquals(IEnumerable<string>? actual, params string[] expected)
    {
        if (actual is null) return false;
        var list = actual as IReadOnlyList<string> ?? actual.ToList();
        if (list.Count != expected.Length) return false;
        for (var i = 0; i < expected.Length; i++)
            if (!string.Equals(list[i], expected[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool SeqEqual(IEnumerable<string>? left, IEnumerable<string>? right)
    {
        if (left is null || right is null) return left is null && right is null;
        var leftList = left as IReadOnlyList<string> ?? left.ToList();
        var rightList = right as IReadOnlyList<string> ?? right.ToList();
        if (leftList.Count != rightList.Count) return false;
        for (var i = 0; i < leftList.Count; i++)
            if (!string.Equals(leftList[i], rightList[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool CycleEquals(IReadOnlyList<IReadOnlyList<string>> cycles, params string[] expected)
    {
        foreach (var cycle in cycles) if (SeqEquals(cycle, expected)) return true;
        return false;
    }

    private static string Signature(NtlmodDependencyResolutionResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode);
        builder.Append(";resolved=").Append(result.ResolvedCount);
        builder.Append(";unresolved=").Append(result.UnresolvedCount);
        builder.Append(";nodes=");
        if (result.Graph is null) builder.Append("<none>");
        else foreach (var key in result.Graph.Nodes.Keys) builder.Append(key).Append(',');
        builder.Append(";edges=");
        if (result.Graph is not null)
            foreach (var edge in result.Graph.Edges)
                builder.Append(edge.From).Append('>').Append(edge.To).Append(':').Append(edge.Satisfied ? "1" : "0").Append(',');
        builder.Append(";diag=");
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(diagnostic.Code).Append('/').Append(diagnostic.Severity).Append(',');
        builder.Append(";topo=");
        var order = result.Graph?.TopologicalOrder();
        builder.Append(order is null ? "<null>" : string.Join(">", order));
        return builder.ToString();
    }

    // ---------------------------------------------------------------- cases

    private static void SingleNoDependencies()
    {
        var solo = ReadMod("solo", "1.2.3");
        var result = NtlmodDependencyResolver.Resolve(new[] { solo });

        Check(result.ExitCode == 0, "single/exit-0", Dump(result));
        Check(result.Ok, "single/ok");
        Check(result.Graph is not null, "single/graph-present");
        Check(result.Graph!.Count == 1, "single/node-count", "count=" + result.Graph!.Count);
        Check(result.Graph!.Contains("solo"), "single/contains-solo");
        Check(result.Graph!.Nodes["solo"].Version == "1.2.3", "single/node-version");
        Check(result.Graph!.Nodes["solo"].ParsedVersion is not null, "single/node-parsed-version");
        Check(result.Graph!.Nodes["solo"].DirectDependencyIds.Count == 0, "single/node-no-direct");
        Check(result.Graph!.Edges.Count == 0, "single/no-edges");
        Check(SeqEquals(result.Graph!.GetDirect("solo")) && SeqEquals(result.Graph!.GetTransitive("solo")) && SeqEquals(result.Graph!.GetReverse("solo")) && SeqEquals(result.Graph!.GetTransitiveReverse("solo")), "single/queries-empty");
        Check(SeqEquals(result.Graph!.TopologicalOrder(), "solo"), "single/topological-order", Seq(result.Graph!.TopologicalOrder()));
        Check(result.Graph!.FindCycles().Count == 0, "single/no-cycles");
        Check(result.ResolvedCount == 1 && result.UnresolvedCount == 0, "single/counts", Dump(result));
        Check(result.Diagnostics.Count == 0, "single/no-diagnostics", Dump(result));
        Check(result.Missing.Count == 0 && result.OptionalMissing.Count == 0 && result.Cycles.Count == 0 && result.VersionMismatches.Count == 0 && result.InvalidConstraints.Count == 0 && result.SelfDependencies.Count == 0 && result.DuplicateDependencies.Count == 0, "single/all-lists-empty");
        Check(result.ErrorCount == 0 && result.WarningCount == 0 && result.InfoCount == 0, "single/severity-counts");
    }

    private static void SatisfiedRanges()
    {
        SatisfiedCase("exact", "1.4.2", "1.4.2");
        SatisfiedCase("equals", "1.4.2", "=1.4.2");
        SatisfiedCase("caret", "1.4.2", "^1.2.0");
        SatisfiedCase("tilde", "1.4.2", "~1.4.0");
        SatisfiedCase("wildcard", "1.4.2", "*");
        SatisfiedCase("comparators", "1.4.2", ">=1.0.0 <2.0.0");
        SatisfiedCase("range-absent", "1.4.2", null);

        // Range is null but VersionText is parsable: the resolver must fall back to the shared range parser.
        var fallbackConsumer = ManualMod("fallback-consumer", "1.0.0", RawDep("fallback-lib", "^1.0.0"));
        var fallbackLib = ReadMod("fallback-lib", "1.9.0");
        var fallback = NtlmodDependencyResolver.Resolve(new[] { fallbackConsumer, fallbackLib });
        Check(fallback.ExitCode == 0, "satisfied/fallback-reparse/exit-0", Dump(fallback));
        Check(fallback.Graph!.Edges.Count == 1 && fallback.Graph!.Edges[0].HasTarget && fallback.Graph!.Edges[0].Satisfied, "satisfied/fallback-reparse/edge", Dump(fallback));
        Check(fallback.InvalidConstraints.Count == 0, "satisfied/fallback-reparse/no-invalid", Dump(fallback));
    }

    private static void SatisfiedCase(string label, string targetVersion, string? range)
    {
        var target = ReadMod("lib", targetVersion);
        var consumer = ReadMod("consumer", "1.0.0", ("lib", range, false));
        var result = NtlmodDependencyResolver.Resolve(new[] { consumer, target });

        Check(result.ExitCode == 0, "satisfied/" + label + "/exit-0", Dump(result));
        Check(result.Diagnostics.Count == 0, "satisfied/" + label + "/no-diagnostics", Dump(result));
        Check(result.Graph!.Edges.Count == 1, "satisfied/" + label + "/one-edge", Dump(result));
        Check(result.Graph!.Edges[0].HasTarget && result.Graph!.Edges[0].Satisfied && !result.Graph!.Edges[0].Optional, "satisfied/" + label + "/edge-satisfied", Dump(result));
        Check(result.Graph!.Nodes["consumer"].DirectDependencyIds.Count == 1, "satisfied/" + label + "/direct-list");
        Check(result.ResolvedCount == 2 && result.UnresolvedCount == 0, "satisfied/" + label + "/counts", Dump(result));
    }

    private static void MissingDependency()
    {
        var first = ReadMod("needs-ghost", "1.0.0", ("ghost", ">=1.0.0", false));
        var second = ReadMod("also-needs-ghost", "1.0.0", ("ghost", null, false));
        var isolated = ReadMod("standalone", "1.0.0");
        var result = NtlmodDependencyResolver.Resolve(new[] { second, first, isolated });

        Check(result.ExitCode == 3, "missing/exit-3", Dump(result));
        Check(!result.Ok, "missing/not-ok");
        Check(HasCode(result, NtlmodDependencyCodes.MissingDependency), "missing/code", Dump(result));
        Check(CountCode(result, NtlmodDependencyCodes.MissingDependency) == 2, "missing/two-diagnostics", Dump(result));
        Check(result.Missing.Count == 1 && result.Missing.ContainsKey("ghost"), "missing/one-entry", Dump(result));
        Check(SeqEquals(result.Missing["ghost"], "also-needs-ghost", "needs-ghost"), "missing/requesters-sorted", Seq(result.Missing["ghost"]));
        Check(result.Graph!.Count == 3, "missing/all-mods-in-graph", "count=" + result.Graph!.Count);
        Check(!result.Graph!.Contains("ghost"), "missing/absent-target-not-a-node");
        Check(result.Graph!.Edges.Count == 2, "missing/declared-edges-kept", "edges=" + result.Graph!.Edges.Count);
        Check(result.Graph!.Edges.All(edge => !edge.HasTarget && !edge.Satisfied), "missing/edges-unsatisfied");
        Check(result.Graph!.GetDirect("needs-ghost").Count == 0, "missing/no-present-direct");
        Check(result.ResolvedCount == 1 && result.UnresolvedCount == 2, "missing/counts", Dump(result));
        Check(result.Graph!.TopologicalOrder() is not null, "missing/topology-defined", Seq(result.Graph!.TopologicalOrder()));
    }

    private static void OptionalMissing()
    {
        var consumer = ReadMod("wants-optional", "1.0.0", ("aux", "~2.0.0", true));
        var result = NtlmodDependencyResolver.Resolve(new[] { consumer });

        Check(result.ExitCode == 2, "optional/exit-2", Dump(result));
        Check(!result.Ok, "optional/not-ok");
        Check(HasCode(result, NtlmodDependencyCodes.OptionalMissing), "optional/code", Dump(result));
        Check(HasSeverity(result, NtlmodDependencyCodes.OptionalMissing, NtlmodWorkspaceSeverity.Info), "optional/info-severity", Dump(result));
        Check(!HasCode(result, NtlmodDependencyCodes.MissingDependency), "optional/not-required-missing", Dump(result));
        Check(result.Missing.Count == 0, "optional/required-missing-empty");
        Check(result.OptionalMissing.Count == 1 && result.OptionalMissing.ContainsKey("aux"), "optional/entry", Dump(result));
        Check(SeqEquals(result.OptionalMissing["aux"], "wants-optional"), "optional/requesters");
        Check(result.ResolvedCount == 1 && result.UnresolvedCount == 0, "optional/counts", Dump(result));
        Check(result.Graph!.Edges.Count == 1 && !result.Graph!.Edges[0].HasTarget && result.Graph!.Edges[0].Optional, "optional/edge-optional-absent");
        Check(result.Graph!.TopologicalOrder() is not null, "optional/topology-defined");

        // ~2.0.0 means [2.0.0, 2.1.0), so the present target must stay below 2.1.0 (shared tilde semantics).
        var presentTarget = ReadMod("aux", "2.0.5");
        var presentConsumer = ReadMod("wants-optional", "1.0.0", ("aux", "~2.0.0", true));
        var present = NtlmodDependencyResolver.Resolve(new[] { presentConsumer, presentTarget });
        Check(present.ExitCode == 0, "optional/present-exit-0", Dump(present));
        Check(present.Graph!.Edges.Count == 1 && present.Graph!.Edges[0].HasTarget && present.Graph!.Edges[0].Satisfied && present.Graph!.Edges[0].Optional, "optional/present-satisfied");

        var mismatchTarget = ReadMod("aux", "3.0.0");
        var mismatchConsumer = ReadMod("wants-optional", "1.0.0", ("aux", "~2.0.0", true));
        var mismatch = NtlmodDependencyResolver.Resolve(new[] { mismatchConsumer, mismatchTarget });
        Check(mismatch.ExitCode == 3, "optional/present-mismatch-still-error", Dump(mismatch));
        Check(HasCode(mismatch, NtlmodDependencyCodes.VersionMismatch), "optional/present-mismatch-code", Dump(mismatch));
    }

    private static void VersionMismatch()
    {
        var lib = ReadMod("lib", "1.2.3");
        var consumer = ReadMod("needs-lib", "1.0.0", ("lib", "^2.0.0", false));
        var result = NtlmodDependencyResolver.Resolve(new[] { consumer, lib });

        Check(result.ExitCode == 3, "mismatch/exit-3", Dump(result));
        Check(HasCode(result, NtlmodDependencyCodes.VersionMismatch), "mismatch/code", Dump(result));
        Check(result.VersionMismatches.Count == 1, "mismatch/one-entry", Dump(result));
        var entry = result.VersionMismatches.Count == 1 ? result.VersionMismatches[0] : null;
        Check(entry is not null && entry.Requester == "needs-lib" && entry.DependencyId == "lib" && entry.ActualVersion == "1.2.3" && entry.ConstraintText == "^2.0.0", "mismatch/entry-fields", entry is null ? "<none>" : entry.Requester + "/" + entry.DependencyId + "/" + entry.ConstraintText + "/" + entry.ActualVersion);
        Check(result.Graph!.Edges.Count == 1 && result.Graph!.Edges[0].HasTarget && !result.Graph!.Edges[0].Satisfied, "mismatch/edge-presents-unsatisfied");
        Check(result.Missing.Count == 0, "mismatch/not-missing");
        Check(result.ResolvedCount == 1 && result.UnresolvedCount == 1, "mismatch/counts", Dump(result));
        Check(result.Graph!.TopologicalOrder() is not null, "mismatch/topology-defined");
    }

    private static void InvalidConstraints()
    {
        var broken = ManualMod("bad-constraint", "1.0.0", RawDep("other", "not-a-range"));
        var other = ReadMod("other", "1.0.0");
        var result = NtlmodDependencyResolver.Resolve(new[] { other, broken });

        Check(result.ExitCode == 3, "invalid/exit-3", Dump(result));
        Check(HasCode(result, NtlmodDependencyCodes.InvalidConstraint), "invalid/code", Dump(result));
        Check(result.InvalidConstraints.Count == 1, "invalid/one-entry", Dump(result));
        var entry = result.InvalidConstraints.Count == 1 ? result.InvalidConstraints[0] : null;
        Check(entry is not null && entry.Requester == "bad-constraint" && entry.DependencyId == "other" && entry.ConstraintText == "not-a-range" && entry.Error.Length > 0, "invalid/entry-fields", entry is null ? "<none>" : entry.Requester + "/" + entry.DependencyId + "/" + entry.ConstraintText + "/" + entry.Error);
        Check(result.Graph!.Edges.Count == 1 && result.Graph!.Edges[0].HasTarget && !result.Graph!.Edges[0].Satisfied, "invalid/edge-unsatisfied");
        Check(result.ResolvedCount == 1 && result.UnresolvedCount == 1, "invalid/counts", Dump(result));

        var orMod = ManualMod("or-constraint", "1.0.0", RawDep("or-lib", "1.0.0 || 2.0.0"));
        var orLib = ReadMod("or-lib", "1.0.0");
        var orResult = NtlmodDependencyResolver.Resolve(new[] { orMod, orLib });
        Check(orResult.ExitCode == 3, "invalid/or-exit-3", Dump(orResult));
        Check(HasCode(orResult, NtlmodDependencyCodes.InvalidConstraint), "invalid/or-code", Dump(orResult));
    }

    private static void DuplicateDependencies()
    {
        var duplicateMod = ReadMod("dup-mod", "1.0.0", ("lib", "^1.0.0", false), ("lib", ">=1.0.0", false));
        var lib = ReadMod("lib", "1.5.0");
        var result = NtlmodDependencyResolver.Resolve(new[] { duplicateMod, lib });

        Check(result.ExitCode == 2, "duplicate/exit-2", Dump(result));
        Check(!result.Ok, "duplicate/not-ok");
        Check(HasCode(result, NtlmodDependencyCodes.DuplicateDependency), "duplicate/code", Dump(result));
        Check(HasSeverity(result, NtlmodDependencyCodes.DuplicateDependency, NtlmodWorkspaceSeverity.Warning), "duplicate/warning-severity", Dump(result));
        Check(result.DuplicateDependencies.Count == 1, "duplicate/one-entry", Dump(result));
        var entry = result.DuplicateDependencies.Count == 1 ? result.DuplicateDependencies[0] : null;
        Check(entry is not null && entry.ModId == "dup-mod" && entry.DependencyId == "lib" && entry.Count == 2, "duplicate/entry-fields", entry is null ? "<none>" : entry.ModId + "/" + entry.DependencyId + "/" + entry.Count);
        Check(result.Graph!.Edges.Count == 1, "duplicate/edge-collapsed", "edges=" + result.Graph!.Edges.Count);
        Check(result.Graph!.Edges[0].ConstraintText == "^1.0.0", "duplicate/first-declaration-kept", result.Graph!.Edges[0].ConstraintText ?? "<null>");
        Check(result.ResolvedCount == 2 && result.UnresolvedCount == 0, "duplicate/counts", Dump(result));
        Check(result.Graph!.TopologicalOrder() is not null, "duplicate/topology-defined");
    }

    private static void SelfDependency()
    {
        var selfish = ManualMod("selfish", "1.0.0", Dep("selfish", "1.0.0"));
        var result = NtlmodDependencyResolver.Resolve(new[] { selfish });

        Check(result.ExitCode == 3, "self/exit-3", Dump(result));
        Check(HasCode(result, NtlmodDependencyCodes.SelfDependency), "self/code", Dump(result));
        Check(SeqEquals(result.SelfDependencies, "selfish"), "self/entry", Seq(result.SelfDependencies));
        Check(result.Graph!.Count == 1 && result.Graph!.Edges.Count == 0, "self/no-graph-edge", Dump(result));
        Check(result.Cycles.Count == 0, "self/not-reported-as-cycle");
        Check(SeqEquals(result.Graph!.TopologicalOrder(), "selfish"), "self/topology-defined", Seq(result.Graph!.TopologicalOrder()));
        Check(result.ResolvedCount == 0 && result.UnresolvedCount == 1, "self/counts", Dump(result));
    }

    private static void DuplicateModIds()
    {
        var older = ManualMod("twin", "1.0.0");
        var newer = ManualMod("twin", "2.0.0");
        var result = NtlmodDependencyResolver.Resolve(new[] { newer, older });

        Check(result.ExitCode == 3, "dup-id/exit-3", Dump(result));
        Check(HasCode(result, NtlmodDependencyCodes.DuplicateModId), "dup-id/code", Dump(result));
        Check(result.Graph!.Count == 1, "dup-id/one-node", "count=" + result.Graph!.Count);
        Check(result.Graph!.Nodes["twin"].Version == "1.0.0", "dup-id/lowest-version-kept", "version=" + result.Graph!.Nodes["twin"].Version);

        var swapped = NtlmodDependencyResolver.Resolve(new[] { older, newer });
        Check(swapped.ExitCode == 3 && swapped.Graph!.Nodes["twin"].Version == "1.0.0", "dup-id/independent-of-input-order", Dump(swapped));
    }

    private static void TransitiveChain()
    {
        var chainA = ReadMod("chain-a", "1.0.0", ("chain-b", "^1.0.0", false));
        var chainB = ReadMod("chain-b", "1.1.0", ("chain-c", "~1.2.0", false));
        var chainC = ReadMod("chain-c", "1.2.5");
        var result = NtlmodDependencyResolver.Resolve(new[] { chainC, chainA, chainB });

        Check(result.ExitCode == 0, "chain/exit-0", Dump(result));
        Check(result.Graph!.Count == 3 && result.Graph!.Edges.Count == 2, "chain/shape", "nodes=" + result.Graph!.Count + " edges=" + result.Graph!.Edges.Count);
        Check(SeqEquals(result.Graph!.GetDirect("chain-a"), "chain-b"), "chain/direct-a", Seq(result.Graph!.GetDirect("chain-a")));
        Check(SeqEquals(result.Graph!.GetDirect("chain-b"), "chain-c"), "chain/direct-b", Seq(result.Graph!.GetDirect("chain-b")));
        Check(SeqEquals(result.Graph!.GetTransitive("chain-a"), "chain-b", "chain-c"), "chain/transitive-a", Seq(result.Graph!.GetTransitive("chain-a")));
        Check(SeqEquals(result.Graph!.GetTransitive("chain-b"), "chain-c"), "chain/transitive-b", Seq(result.Graph!.GetTransitive("chain-b")));
        Check(SeqEquals(result.Graph!.GetTransitive("chain-c")), "chain/transitive-c-empty");
        Check(SeqEquals(result.Graph!.GetReverse("chain-c"), "chain-b"), "chain/reverse-c", Seq(result.Graph!.GetReverse("chain-c")));
        Check(SeqEquals(result.Graph!.GetReverse("chain-a")), "chain/reverse-a-empty");
        Check(SeqEquals(result.Graph!.GetTransitiveReverse("chain-c"), "chain-a", "chain-b"), "chain/transitive-reverse-c", Seq(result.Graph!.GetTransitiveReverse("chain-c")));
        Check(SeqEquals(result.Graph!.DependencyFirstOrder(), "chain-c", "chain-b", "chain-a"), "chain/activation-dependencies-first");
        Check(SeqEquals(result.Graph!.TopologicalOrder(), "chain-a", "chain-b", "chain-c"), "chain/topological-order", Seq(result.Graph!.TopologicalOrder()));
        Check(result.ResolvedCount == 3 && result.UnresolvedCount == 0, "chain/counts", Dump(result));
    }

    private static void DiamondQueries()
    {
        var a = ReadMod("diamond-a", "1.0.0", ("diamond-b", "^1.0.0", false), ("diamond-c", "^1.0.0", false));
        var b = ReadMod("diamond-b", "1.0.0", ("diamond-d", ">=1.0.0", false));
        var c = ReadMod("diamond-c", "1.0.0", ("diamond-d", ">=1.0.0", false));
        var d = ReadMod("diamond-d", "1.0.0");
        var result = NtlmodDependencyResolver.Resolve(new[] { d, c, b, a });

        Check(result.ExitCode == 0, "diamond/exit-0", Dump(result));
        Check(result.Graph!.Count == 4 && result.Graph!.Edges.Count == 4, "diamond/shape", "nodes=" + result.Graph!.Count + " edges=" + result.Graph!.Edges.Count);
        Check(SeqEquals(result.Graph!.GetDirect("diamond-a"), "diamond-b", "diamond-c"), "diamond/direct-a", Seq(result.Graph!.GetDirect("diamond-a")));
        Check(SeqEquals(result.Graph!.GetTransitive("diamond-a"), "diamond-b", "diamond-c", "diamond-d"), "diamond/transitive-a", Seq(result.Graph!.GetTransitive("diamond-a")));
        Check(SeqEquals(result.Graph!.GetReverse("diamond-d"), "diamond-b", "diamond-c"), "diamond/reverse-d", Seq(result.Graph!.GetReverse("diamond-d")));
        Check(SeqEquals(result.Graph!.GetTransitiveReverse("diamond-d"), "diamond-a", "diamond-b", "diamond-c"), "diamond/transitive-reverse-d", Seq(result.Graph!.GetTransitiveReverse("diamond-d")));
        Check(SeqEquals(result.Graph!.DependencyFirstOrder(), "diamond-d", "diamond-b", "diamond-c", "diamond-a"), "diamond/activation-ordinal-ties");
        Check(SeqEquals(result.Graph!.TopologicalOrder(), "diamond-a", "diamond-b", "diamond-c", "diamond-d"), "diamond/topological-order", Seq(result.Graph!.TopologicalOrder()));
        Check(result.Graph!.FindCycles().Count == 0, "diamond/no-cycles");
        Check(result.Graph!.GetDirect("missing-id").Count == 0, "diamond/unknown-id-empty");
        Check(result.ResolvedCount == 4 && result.UnresolvedCount == 0, "diamond/counts", Dump(result));
    }

    private static void RingCycle()
    {
        var ringA = ReadMod("ring-a", "1.0.0", ("ring-b", null, false));
        var ringB = ReadMod("ring-b", "1.0.0", ("ring-c", null, false));
        var ringC = ReadMod("ring-c", "1.0.0", ("ring-a", null, false));
        var result = NtlmodDependencyResolver.Resolve(new[] { ringC, ringA, ringB });

        Check(result.ExitCode == 3, "ring/exit-3", Dump(result));
        Check(HasCode(result, NtlmodDependencyCodes.Cycle), "ring/code", Dump(result));
        Check(result.Cycles.Count == 1, "ring/one-cycle", "cycles=" + result.Cycles.Count);
        Check(result.Cycles.Count == 1 && SeqEquals(result.Cycles[0], "ring-a", "ring-b", "ring-c", "ring-a"), "ring/complete-path", result.Cycles.Count == 1 ? Seq(result.Cycles[0]) : "<none>");
        Check(result.Graph!.FindCycles().Count == 1 && SeqEquals(result.Graph!.FindCycles()[0], "ring-a", "ring-b", "ring-c", "ring-a"), "ring/graph-find-cycles", result.Graph!.FindCycles().Count == 1 ? Seq(result.Graph!.FindCycles()[0]) : "<none>");
        Check(result.Graph!.DependencyFirstOrder() is null, "ring/no-activation-order");
        Check(result.Graph!.TopologicalOrder() is null, "ring/topological-order-null", Seq(result.Graph!.TopologicalOrder()));
        Check(result.ResolvedCount == 0 && result.UnresolvedCount == 3, "ring/counts", Dump(result));
        Check(SeqEquals(result.Graph!.GetDirect("ring-a"), "ring-b"), "ring/direct-a");
        Check(SeqEquals(result.Graph!.GetTransitive("ring-a"), "ring-b", "ring-c"), "ring/transitive-a", Seq(result.Graph!.GetTransitive("ring-a")));
        Check(SeqEquals(result.Graph!.GetReverse("ring-a"), "ring-c"), "ring/reverse-a", Seq(result.Graph!.GetReverse("ring-a")));
    }

    private static void DoubleCycle()
    {
        var a = ReadMod("dbl-a", "1.0.0", ("dbl-b", null, false));
        var b = ReadMod("dbl-b", "1.0.0", ("dbl-c", null, false), ("dbl-d", null, false));
        var c = ReadMod("dbl-c", "1.0.0", ("dbl-a", null, false));
        var d = ReadMod("dbl-d", "1.0.0", ("dbl-b", null, false));
        var result = NtlmodDependencyResolver.Resolve(new[] { b, d, a, c });
        var rendered = Seq(result.Cycles.Select(cycle => string.Join(">", cycle)));

        Check(result.ExitCode == 3, "double/exit-3", Dump(result));
        Check(result.Cycles.Count == 2, "double/two-cycles", "cycles=" + result.Cycles.Count + " " + rendered);
        Check(CycleEquals(result.Cycles, "dbl-a", "dbl-b", "dbl-c", "dbl-a"), "double/path-a-b-c", rendered);
        Check(CycleEquals(result.Cycles, "dbl-b", "dbl-d", "dbl-b"), "double/path-b-d", rendered);
        Check(result.Graph!.TopologicalOrder() is null, "double/topological-order-null");
        Check(result.Graph!.FindCycles().Count == 2, "double/graph-find-cycles", "cycles=" + result.Graph!.FindCycles().Count);
        Check(result.UnresolvedCount == 4 && result.ResolvedCount == 0, "double/all-unresolved", Dump(result));
    }

    private static void BackEdgeBoundary()
    {
        // A4: a->b, b->c, c->a, a->c contains the simple cycle a->c->a that no back edge closes.
        var a = ReadMod("be-a", "1.0.0", ("be-b", null, false), ("be-c", null, false));
        var b = ReadMod("be-b", "1.0.0", ("be-c", null, false));
        var c = ReadMod("be-c", "1.0.0", ("be-a", null, false));
        var result = NtlmodDependencyResolver.Resolve(new[] { b, a, c });
        var cycles = result.Graph!.FindCycles();
        var rendered = Seq(cycles.Select(cycle => string.Join(">", cycle)));

        Check(result.ExitCode == 3 && HasCode(result, NtlmodDependencyCodes.Cycle), "backedge/cycle-reported", Dump(result));
        Check(cycles.Count > 0, "backedge/find-cycles-non-empty", rendered);
        Check(result.Graph!.TopologicalOrder() is null, "backedge/topological-order-null");
        Check(CycleEquals(cycles, "be-a", "be-b", "be-c", "be-a"), "backedge/closed-by-a-back-edge", rendered);
        Check(cycles.All(IsClosedSimpleCycle), "backedge/every-path-is-a-closed-simple-cycle", rendered);
        Check(cycles.Count == cycles.Select(path => string.Join("\u0001", path)).Distinct(StringComparer.Ordinal).Count(),
            "backedge/paths-are-distinct", rendered);
        var again = result.Graph!.FindCycles();
        Check(SeqEqual(cycles.Select(path => string.Join(">", path)), again.Select(path => string.Join(">", path))),
            "backedge/repeat-call-stable", rendered);
        var names = cycles.Select(path => string.Join(">", path)).ToList();
        Check(!names.Contains("be-a>be-c>be-a"),
            "backedge/only-back-edge-cycles-are-enumerated", "a->c->a is a simple cycle but no back edge closes it: " + rendered);
        Observe("FindCycles reports back-edge cycles only; full simple-cycle enumeration is not claimed (cycles=" + cycles.Count + ")");
    }

    private static bool IsClosedSimpleCycle(IReadOnlyList<string> path)
    {
        if (path.Count < 3) return false;
        if (!string.Equals(path[0], path[^1], StringComparison.Ordinal)) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < path.Count - 1; i++)
            if (!seen.Add(path[i])) return false;
        return true;
    }

    private static void TopologyDeterminism()
    {
        var a = ReadMod("topo-a", "1.0.0", ("topo-b", null, false), ("topo-c", null, false));
        var b = ReadMod("topo-b", "1.0.0");
        var c = ReadMod("topo-c", "1.0.0");
        var isolated = ReadMod("topo-iso", "1.0.0");
        var first = NtlmodDependencyResolver.Resolve(new[] { a, b, c, isolated });
        var second = NtlmodDependencyResolver.Resolve(new[] { isolated, c, b, a });
        var expected = new[] { "topo-a", "topo-b", "topo-c", "topo-iso" };

        Check(SeqEquals(first.Graph!.TopologicalOrder(), expected), "topo/expected-order", Seq(first.Graph!.TopologicalOrder()));
        Check(SeqEquals(second.Graph!.TopologicalOrder(), expected), "topo/expected-order-reversed-input", Seq(second.Graph!.TopologicalOrder()));
        Check(SeqEqual(first.Graph!.TopologicalOrder(), second.Graph!.TopologicalOrder()), "topo/same-order-different-input", Seq(first.Graph!.TopologicalOrder()) + " vs " + Seq(second.Graph!.TopologicalOrder()));
        Check(SeqEqual(first.Graph!.TopologicalOrder(), first.Graph!.TopologicalOrder()), "topo/repeat-call-stable");
        Check(SeqEquals(first.Graph!.Nodes.Keys, "topo-a", "topo-b", "topo-c", "topo-iso"), "topo/node-order", Seq(first.Graph!.Nodes.Keys));
    }

    private static void RepeatDeterminism()
    {
        var repeatA = ReadMod("repeat-a", "1.0.0", ("repeat-b", "^1.0.0", false), ("repeat-missing", ">=1.0.0", false));
        var repeatB = ReadMod("repeat-b", "1.0.0");
        var repeatC = ReadMod("repeat-c", "1.0.0", ("repeat-optional", null, true));
        var repeatDup = ReadMod("repeat-dup", "1.0.0", ("repeat-b", "^1.0.0", false), ("repeat-b", null, false));
        var mods = new[] { repeatA, repeatB, repeatC, repeatDup };

        var first = NtlmodDependencyResolver.Resolve(mods);
        var second = NtlmodDependencyResolver.Resolve(mods);
        Check(Signature(first) == Signature(second), "repeat/same-input-signature", Signature(first) + " vs " + Signature(second));

        var reversed = new[] { repeatDup, repeatC, repeatB, repeatA };
        var third = NtlmodDependencyResolver.Resolve(reversed);
        Check(Signature(first) == Signature(third), "repeat/reversed-input-signature", Signature(first) + " vs " + Signature(third));
        Check(first.ExitCode == 3, "repeat/exit-3-from-missing", Dump(first));
        Check(HasCode(first, NtlmodDependencyCodes.MissingDependency) && HasCode(first, NtlmodDependencyCodes.DuplicateDependency) && HasCode(first, NtlmodDependencyCodes.OptionalMissing), "repeat/mixed-diagnostics", Dump(first));
    }

    private static void InvalidInputs()
    {
        var empty = NtlmodDependencyResolver.Resolve(Array.Empty<NtlmodWorkspaceMod>());
        Check(empty.ExitCode == 0, "input/empty-exit-0", Dump(empty));
        Check(empty.Graph is not null && empty.Graph!.Count == 0, "input/empty-graph");
        Check(empty.Graph!.TopologicalOrder() is not null && empty.Graph!.TopologicalOrder()!.Count == 0, "input/empty-topological-order");
        Check(empty.Diagnostics.Count == 0 && empty.ResolvedCount == 0 && empty.UnresolvedCount == 0, "input/empty-clean", Dump(empty));

        var nullResult = NtlmodDependencyResolver.Resolve(null);
        Check(nullResult.ExitCode == 3, "input/null-exit-3", Dump(nullResult));
        Check(HasCode(nullResult, NtlmodDependencyCodes.InvalidInput), "input/null-code", Dump(nullResult));
        Check(nullResult.Graph is not null && nullResult.Graph!.Count == 0, "input/null-graph-empty");

        var missingManifest = new NtlmodWorkspaceMod { DirectoryName = "mods/no-manifest" };
        var missingManifestResult = NtlmodDependencyResolver.Resolve(new[] { missingManifest });
        Check(missingManifestResult.ExitCode == 3, "input/missing-manifest-exit-3", Dump(missingManifestResult));
        Check(HasCode(missingManifestResult, NtlmodDependencyCodes.InvalidInput), "input/missing-manifest-code", Dump(missingManifestResult));
        Check(missingManifestResult.Graph!.Count == 0, "input/missing-manifest-skipped", Dump(missingManifestResult));
    }
}
'@

    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot.Replace('\', '/'))
    $csproj = $csproj.Replace('__SCHEMA__', $schemaPath.Replace('\', '/'))

    $projectPath = Join-Path $tempRoot 'ntl-dependency-test.csproj'
    Set-Content -LiteralPath $projectPath -Value $csproj -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'

    Push-Location $tempRoot
    try {
        & $dotnetPath build 'ntl-dependency-test.csproj' -c Release --nologo -v minimal
        if ($LASTEXITCODE -ne 0) {
            Write-Output "ERROR: build failed with exit code $LASTEXITCODE"
            exit 2
        }

        $dll = Join-Path $tempRoot 'bin/Release/net9.0/ntl-dep-test.dll'
        if (-not (Test-Path $dll)) {
            Write-Output "ERROR: test assembly not found: $dll"
            exit 2
        }

        $raw = & $dotnetPath $dll 2>&1
        $testExit = $LASTEXITCODE
        $runOutput = ($raw | Out-String)
        Write-Output $runOutput

        if ($runOutput -notmatch '(?m)^RESULT: ') {
            Write-Output 'ERROR: test program did not print a RESULT line'
            exit 2
        }
        if ($runOutput -notmatch '(?m)^RESULT: OK checks=[0-9]+ failures=0') {
            Write-Output 'ERROR: test program reported failures'
            exit 1
        }
        if ($testExit -ne 0) {
            Write-Output "ERROR: test program exit code $testExit"
            exit 1
        }
    }
    finally {
        Pop-Location
    }

    Write-Output 'PASS dependency resolver tests'
    exit 0
}
finally {
    if ($Keep) {
        Write-Output "kept: $tempRoot"
    }
    else {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
