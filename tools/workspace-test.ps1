<#
.SYNOPSIS
    Task143 P3-R5 Workstream B tests: mod workspace create/open/validate.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodArchiveIo,
    NtlmodWorkspaceModel, NtlmodWorkspace), embeds the repository manifest schema, and asserts the
    Task143 workspace behaviour with real filesystem fixtures:

      * Create publishes the documented layout (mods, .ntl/cache, .ntl/tmp, .ntl/diagnostics,
        reports) plus a UTF-8/no-BOM/LF workspace.json, atomically and never overwriting;
      * Open/Validate are read-only (verified with a recursive snapshot of path/length/SHA-256
        taken before and after every read-only call);
      * metadata failures map to WS-METADATA-* with exit 3 and a usable-metadata warning maps to
        exit 2;
      * mods failures map to WS-MOD-*; reparse points (junctions) are reported and never followed;
        duplicate manifest ids and case-only collisions are reported;
      * unknown top-level entries are reported as WS-UNKNOWN-ENTRY (info) and preserved verbatim;
      * a missing .ntl tree and a corrupt .ntl/cache/resource-index.json never block an open and the
        workspace never probes the game or creates a cache;
      * TryMigrateMetadata refuses every version except v1 and never writes.

    Everything is written below the script's own temporary directory; the repository is never
    modified. Failures are produced for real (missing paths, junctions created with mklink /J,
    broken JSON, directories where files are expected); nothing is reported as passing without
    being executed, and the one case that cannot be manufactured on a case-insensitive NTFS volume
    (two mod directories differing only by letter case) is reported as SKIP with the reason.

    Exit codes: 0 = all checks passed, 1 = check failures, 2 = environment/build failure.

.PARAMETER RepoRoot
    Worktree root. Defaults to the parent of this script's directory.

.PARAMETER Keep
    Keep the temporary build/fixture directory (path is printed).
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

$requiredSources = @(
    'builder\JsonText.cs',
    'builder\ProjectFileReader.cs',
    'builder\NtlmodVersion.cs',
    'builder\NtlmodManifest.cs',
    'builder\NtlmodManifestValidation.cs',
    'builder\NtlmodArchiveIo.cs',
    'builder\NtlmodWorkspaceModel.cs',
    'builder\NtlmodWorkspace.cs'
)
foreach ($source in $requiredSources) {
    if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $source))) {
        Write-Output "ERROR: $source not found under $RepoRoot"
        exit 2
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot 'docs\contracts\schemas\ntlmod-manifest.schema.json'))) {
    Write-Output "ERROR: docs\contracts\schemas\ntlmod-manifest.schema.json not found under $RepoRoot"
    exit 2
}

$dotnetPath = $null
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
if ($dotnet) { $dotnetPath = $dotnet.Source }
if (-not $dotnetPath) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    $candidate = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    Write-Output 'ERROR: dotnet not found'
    exit 2
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-workspace-test-' + [guid]::NewGuid().ToString('N'))
$fixturesRoot = Join-Path $tempRoot 'fixtures'
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>ntl-workspace-test</AssemblyName>
    <RootNamespace>NtlWorkspaceTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8604</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <Compile Include="__REPO_ROOT__\builder\JsonText.cs" />
    <Compile Include="__REPO_ROOT__\builder\ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCoordination.cs" />
    <Compile Include="__REPO_ROOT__/builder/InstallerPaths.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCandidate.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodWorkspaceModel.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodWorkspace.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-workspace-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Neutraled.Builder;

internal static class Program
{
    private const string ValidManifest = "{\"manifestVersion\":2,\"id\":\"alpha-mod\",\"name\":\"Mod alpha\",\"version\":\"1.2.3\"}";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    private static int _checks;
    private static int _failures;
    private static int _skips;
    private static string _root = "";

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine("PASS " + label);
        }
        else
        {
            _failures++;
            Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : ""));
        }
    }

    private static void Skip(string label, string detail)
    {
        _skips++;
        Console.WriteLine("SKIP " + label + " :: " + detail);
    }

    private static void Observe(string text) => Console.WriteLine("OBSERVE " + text);

    private static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-workspace-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        _root = root;
        Console.WriteLine("fixtures-root: " + root);
        try
        {
            RunCreateTests();
            RunConcurrentCreateTests();
            RunCreateFailureTests();
            RunMetadataTests();
            RunModsTests();
            RunUnknownEntryTests();
            RunReadOnlyTests();
            RunCacheAndMigrationTests();
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION " + ex);
            _failures++;
        }
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ create

    private static void RunCreateTests()
    {
        var metadata = new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-create-ok",
            DisplayName = "Create OK",
            CreatedBy = "workspace-test",
        };
        metadata.UnknownFields["futureNumber"] = "42";
        metadata.UnknownFields["futureText"] = "\"kept\"";

        var created = NtlmodWorkspace.Create(P("create/ok"), metadata);
        Check(created.Created, "create/ok created", Dump(created));
        Check(!created.AlreadyExisted, "create/ok not already existing", Dump(created));
        Check(created.Open.ExitCode == 0, "create/ok open exit 0", Dump(created));
        Check(created.Open.StructureValid && created.Open.MetadataPresent, "create/ok structure valid and metadata present", Dump(created));
        Check(created.Open.Diagnostics.Count == 0, "create/ok no diagnostics", Codes(created.Open));
        Check(!HasCode(created.Open, NtlmodWorkspaceCodes.UnknownEntry), "create/ok creates no unknown entry", Dump(created));

        var okRoot = P("create/ok");
        Check(Directory.Exists(P("create/ok/mods")), "create/ok mods directory exists");
        Check(Directory.Exists(P("create/ok/.ntl/cache")), "create/ok .ntl/cache exists");
        Check(Directory.Exists(P("create/ok/.ntl/tmp")), "create/ok .ntl/tmp exists");
        Check(Directory.Exists(P("create/ok/.ntl/diagnostics")), "create/ok .ntl/diagnostics exists");
        Check(Directory.Exists(P("create/ok/reports")), "create/ok reports exists");
        Check(File.Exists(P("create/ok/workspace.json")), "create/ok workspace.json exists");
        Check(TopLevel(okRoot).SequenceEqual(new[] { ".ntl", "mods", "reports", "workspace.json" }),
            "create/ok top-level entries are exactly the layout", string.Join(",", TopLevel(okRoot)));

        var workspaceBytes = File.ReadAllBytes(P("create/ok/workspace.json"));
        Check(workspaceBytes.Length > 0 && workspaceBytes[0] == (byte)'{', "create/ok workspace.json has no BOM");
        Check(Array.IndexOf(workspaceBytes, (byte)'\r') < 0, "create/ok workspace.json uses LF only");
        Check(workspaceBytes.Length > 0 && workspaceBytes[workspaceBytes.Length - 1] == (byte)'\n', "create/ok workspace.json ends with LF");
        Check(TemporaryFiles(okRoot).Length == 0, "create/ok leaves no temporary file", string.Join(",", TemporaryFiles(okRoot)));
        var text = File.ReadAllText(P("create/ok/workspace.json"));
        Check(text.Contains("futureNumber", StringComparison.Ordinal) && text.Contains("futureText", StringComparison.Ordinal),
            "create/ok writes unknown metadata fields", text);

        var reopened = NtlmodWorkspace.Open(okRoot);
        Check(reopened.ExitCode == 0 && reopened.MetadataPresent && reopened.StructureValid, "create/ok reopen ok", Dump(reopened));
        Check(reopened.Metadata?.WorkspaceId == "ws-create-ok", "create/ok workspaceId round-trip", reopened.Metadata?.WorkspaceId ?? "<null>");
        Check(reopened.Metadata?.DisplayName == "Create OK", "create/ok displayName round-trip", reopened.Metadata?.DisplayName ?? "<null>");
        Check(reopened.Metadata?.CreatedBy == "workspace-test", "create/ok createdBy round-trip", reopened.Metadata?.CreatedBy ?? "<null>");
        Check(reopened.Metadata?.SchemaVersion == 1, "create/ok schemaVersion round-trip", (reopened.Metadata?.SchemaVersion.ToString() ?? "<null>"));
        Check(reopened.Metadata is not null && reopened.Metadata.Game is null, "create/ok stores no game reference");
        var savedNumber = UnknownValue(reopened.Metadata, "futureNumber");
        var savedText = UnknownValue(reopened.Metadata, "futureText");
        Check(savedNumber == "42", "create/ok preserves an unknown number field", savedNumber ?? "<missing>");
        Check(savedText == "\"kept\"", "create/ok preserves an unknown string field", savedText ?? "<missing>");
        Check(reopened.UnknownTopLevelEntries.Count == 0, "create/ok no unknown top-level entries", string.Join(",", reopened.UnknownTopLevelEntries));
        Check(reopened.Mods.Count == 0, "create/ok empty mods", Dump(reopened));

        var validated = NtlmodWorkspace.Validate(okRoot);
        Check(validated.ExitCode == reopened.ExitCode && Codes(validated) == Codes(reopened), "create/ok validate matches open", Dump(validated));

        var trailing = NtlmodWorkspace.Open(okRoot + Path.DirectorySeparatorChar);
        Check(trailing.ExitCode == 0 && string.Equals(trailing.RootPath, okRoot, StringComparison.OrdinalIgnoreCase),
            "create/ok open accepts a trailing separator", trailing.RootPath ?? "<null>");

        // create into an existing empty directory keeps unrelated content
        var existingRoot = NewDir("create/existing-empty");
        WriteText(Path.Combine(existingRoot, "keep.txt"), "keep this\n");
        var existingCreate = NtlmodWorkspace.Create(existingRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-existing",
            DisplayName = "Existing empty",
        });
        Check(existingCreate.Created && existingCreate.Open.ExitCode == 2, "create/existing-empty creates over an empty directory", Dump(existingCreate));
        Check(HasCode(existingCreate.Open, NtlmodWorkspaceCodes.UnknownEntry), "create/existing-empty reports the kept file as unknown", Dump(existingCreate));
        Check(File.Exists(Path.Combine(existingRoot, "keep.txt")) && File.ReadAllText(Path.Combine(existingRoot, "keep.txt")) == "keep this\n",
            "create/existing-empty never deletes user files");

        // repeated create refuses and never overwrites
        var existsRoot = NewDir("create/exists");
        const string sentinel = "{ \"sentinel\": true }\n";
        WriteText(Path.Combine(existsRoot, "workspace.json"), sentinel);
        var sentinelSha = Sha(Path.Combine(existsRoot, "workspace.json"));
        var repeated = NtlmodWorkspace.Create(existsRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-exists",
            DisplayName = "Exists",
        });
        Check(!repeated.Created, "create/exists refuses to create again", Dump(repeated));
        Check(repeated.AlreadyExisted, "create/exists reports already-existed", Dump(repeated));
        Check(HasCode(repeated.Open, NtlmodWorkspaceCodes.CreateAlreadyExists), "create/exists reports WS-CREATE-EXISTS", Dump(repeated));
        Check(repeated.Open.ExitCode == 3, "create/exists exit 3", Dump(repeated));
        Check(Sha(Path.Combine(existsRoot, "workspace.json")) == sentinelSha, "create/exists keeps the existing workspace.json byte-identical");
        Check(!Directory.Exists(Path.Combine(existsRoot, "mods")), "create/exists creates no layout directory");

        // invalid metadata writes nothing
        var invalidRoot = P("create/invalid-meta");
        var invalidCreate = NtlmodWorkspace.Create(invalidRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "bad id",
            DisplayName = "Invalid",
        });
        Check(!invalidCreate.Created, "create/invalid-meta refuses to create", Dump(invalidCreate));
        Check(HasCode(invalidCreate.Open, NtlmodWorkspaceCodes.MetadataInvalid), "create/invalid-meta reports WS-METADATA-INVALID", Dump(invalidCreate));
        Check(invalidCreate.Open.ExitCode == 3, "create/invalid-meta exit 3", Dump(invalidCreate));
        Check(!Directory.Exists(invalidRoot), "create/invalid-meta writes nothing at all");

        // unsupported schemaVersion writes nothing
        var versionRoot = P("create/version-2");
        var versionCreate = NtlmodWorkspace.Create(versionRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 2,
            WorkspaceId = "ws-v2",
            DisplayName = "Version 2",
        });
        Check(HasCode(versionCreate.Open, NtlmodWorkspaceCodes.MetadataVersion), "create/version-2 reports WS-METADATA-VERSION", Dump(versionCreate));
        Check(!versionCreate.Created && !Directory.Exists(versionRoot), "create/version-2 writes nothing");

        // a relative game reference is rejected lexically
        var relativeGameRoot = P("create/relative-game");
        var relativeGame = NtlmodWorkspace.Create(relativeGameRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-relative-game",
            DisplayName = "Relative game",
            Game = new NtlmodWorkspaceGameReference { Kind = "custom", GameRoot = "DELTARUNE" },
        });
        Check(!relativeGame.Created && HasCode(relativeGame.Open, NtlmodWorkspaceCodes.InvalidPath),
            "create/game-relative rejects a relative gameRoot", Dump(relativeGame));
        Check(!Directory.Exists(relativeGameRoot), "create/game-relative writes nothing");

        // a missing game reference is stored, warned about and never probed
        var missingGameRoot = P("create/game-missing");
        var missingGameReference = P("no-such-game-directory");
        var missingGame = NtlmodWorkspace.Create(missingGameRoot, new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-game-missing",
            DisplayName = "Missing game",
            Game = new NtlmodWorkspaceGameReference { Kind = "steam", GameRoot = missingGameReference },
        });
        Check(missingGame.Created, "create/game-missing creates the workspace", Dump(missingGame));
        Check(HasCode(missingGame.Open, NtlmodWorkspaceCodes.GameReferenceUnverified), "create/game-missing reports WS-GAME-REFERENCE-UNVERIFIED", Dump(missingGame));
        Check(missingGame.Open.ExitCode == 2, "create/game-missing exit 2", Dump(missingGame));
        Check(missingGame.Open.Metadata?.Game?.Kind == "steam", "create/game-missing stores game.kind", missingGame.Open.Metadata?.Game?.Kind ?? "<null>");
        Check(missingGame.Open.Metadata?.Game?.GameRoot == missingGameReference, "create/game-missing stores gameRoot verbatim", missingGame.Open.Metadata?.Game?.GameRoot ?? "<null>");
        Check(!Directory.Exists(missingGameReference), "create/game-missing never creates the referenced path");

        // a file root is refused
        WriteText(P("create/root-file"), "not a directory");
        var rootFileCreate = NtlmodWorkspace.Create(P("create/root-file"), new NtlmodWorkspaceMetadata
        {
            SchemaVersion = 1,
            WorkspaceId = "ws-root-file",
            DisplayName = "Root file",
        });
        Check(!rootFileCreate.Created && HasCode(rootFileCreate.Open, NtlmodWorkspaceCodes.RootNotDirectory),
            "create/root-file rejects a file root", Dump(rootFileCreate));
        var rootFileOpen = NtlmodWorkspace.Open(P("create/root-file"));
        Check(rootFileOpen.ExitCode == 3 && HasCode(rootFileOpen, NtlmodWorkspaceCodes.RootNotDirectory),
            "open/root-file rejects a file root", Dump(rootFileOpen));

        // a junction root is refused and nothing is written through it
        var junctionTarget = NewDir("create/junction-target");
        var rootLink = P("create/root-link");
        if (TryJunction(rootLink, junctionTarget, out var junctionMessage))
        {
            var junctionCreate = NtlmodWorkspace.Create(rootLink, new NtlmodWorkspaceMetadata
            {
                SchemaVersion = 1,
                WorkspaceId = "ws-junction-root",
                DisplayName = "Junction root",
            });
            Check(!junctionCreate.Created && HasCode(junctionCreate.Open, NtlmodWorkspaceCodes.RootReparse),
                "create/root-junction refuses a junction root", Dump(junctionCreate));
            Check(!File.Exists(Path.Combine(junctionTarget, "workspace.json")), "create/root-junction writes nothing through the link");
            var junctionOpen = NtlmodWorkspace.Open(rootLink);
            Check(junctionOpen.ExitCode == 3 && HasCode(junctionOpen, NtlmodWorkspaceCodes.RootReparse),
                "open/root-junction reports WS-ROOT-REPARSE", Dump(junctionOpen));
        }
        else
        {
            Skip("create/root-junction", "mklink /J failed: " + junctionMessage);
        }
    }

    // ------------------------------------------------------------------ create failure recovery (P3-R6 A1)

    private static NtlmodWorkspaceMetadata CreateMetadata(string workspaceId)
        => new()
        {
            SchemaVersion = 1,
            WorkspaceId = workspaceId,
            DisplayName = workspaceId,
        };

    private static void RunConcurrentCreateTests()
    {
        const int workers = 8;
        var root = P("create/concurrent-workers");
        using var ready = new CountdownEvent(workers);
        using var start = new ManualResetEventSlim(false);
        var results = new (string Id, NtlmodWorkspaceCreateResult Result)[workers];
        var threads = new Thread[workers];
        for (var i = 0; i < workers; i++)
        {
            var workerIndex = i;
            var id = "ws-concurrent-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            threads[i] = new Thread(() =>
            {
                ready.Signal();
                start.Wait();
                results[workerIndex] = (id, NtlmodWorkspace.Create(root, CreateMetadata(id)));
            });
            threads[i].Start();
        }

        ready.Wait();
        start.Set();
        foreach (var thread in threads) thread.Join();

        var winners = results.Where(item => item.Result.Created).ToArray();
        Check(winners.Length == 1, "create/concurrent-one-winner", "workers=" + workers + " winners=" + winners.Length);
        Check(results.All(item => item.Result.Created || item.Result.Open.ExitCode >= 2),
            "create/concurrent-losers-report-contention",
            string.Join(";", results.Where(item => !item.Result.Created)
                .Select(item => item.Id + ":" + item.Result.Open.ExitCode + ":" + Codes(item.Result.Open))));

        var opened = NtlmodWorkspace.Open(root);
        Check(opened.ExitCode == 0 && opened.StructureValid && opened.MetadataPresent,
            "create/concurrent-final-workspace-valid", Dump(opened));
        Check(winners.Length == 1 && opened.Metadata?.WorkspaceId == winners[0].Id,
            "create/concurrent-published-metadata-belongs-to-winner", Dump(opened));
        Check(TopLevel(root).SequenceEqual(new[] { ".ntl", "mods", "reports", "workspace.json" }),
            "create/concurrent-no-partial-layout", string.Join(",", TopLevel(root)));
        Check(TemporaryFiles(root).Length == 0, "create/concurrent-no-temporary-files",
            string.Join(",", TemporaryFiles(root)));
    }

    private static void RunCreateFailureTests()
    {
        // 1. A failing layout step rolls back the root this call created.
        var failRoot = P("create-fail/directory");
        NtlmodWorkspace.OnDirectoryCreated = path =>
        {
            if (path.EndsWith("mods", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected directory failure");
        };
        try
        {
            var failed = NtlmodWorkspace.Create(failRoot, CreateMetadata("ws-fail-directory"));
            Check(!failed.Created, "create-fail/directory refuses to report success", Dump(failed));
            Check(HasCode(failed, NtlmodWorkspaceCodes.CreateFailed), "create-fail/directory reports WS-CREATE-FAILED", Dump(failed));
            Check(!Directory.Exists(failRoot), "create-fail/directory removes the empty root it created");
            Check(TemporaryFiles(failRoot).Length == 0, "create-fail/directory leaves no temporary file");
        }
        finally
        {
            NtlmodWorkspace.OnDirectoryCreated = null;
        }

        // 2. A pre-existing root and its unknown content are never touched.
        var keptRoot = NewDir("create-fail/preexisting");
        WriteText(Path.Combine(keptRoot, "keep.txt"), "user content");
        NtlmodWorkspace.OnDirectoryCreated = path =>
        {
            if (path.EndsWith("mods", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected directory failure");
        };
        try
        {
            var failed = NtlmodWorkspace.Create(keptRoot, CreateMetadata("ws-fail-preexisting"));
            Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.CreateFailed),
                "create-fail/preexisting reports WS-CREATE-FAILED", Dump(failed));
            Check(Directory.Exists(keptRoot), "create-fail/preexisting keeps the pre-existing root");
            Check(File.Exists(Path.Combine(keptRoot, "keep.txt")), "create-fail/preexisting keeps unknown user content");
            Check(!Directory.Exists(Path.Combine(keptRoot, "mods")), "create-fail/preexisting removes the empty mods directory it created");
            Check(!File.Exists(Path.Combine(keptRoot, "workspace.json")), "create-fail/preexisting never publishes metadata");
        }
        finally
        {
            NtlmodWorkspace.OnDirectoryCreated = null;
        }

        // 3. A metadata publish failure rolls back every directory this call created.
        var publishRoot = P("create-fail/publish");
        NtlmodWorkspace.OnBeforeMetadataPublish = _ => throw new IOException("injected publish failure");
        try
        {
            var failed = NtlmodWorkspace.Create(publishRoot, CreateMetadata("ws-fail-publish"));
            Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.CreateFailed),
                "create-fail/publish reports WS-CREATE-FAILED", Dump(failed));
            Check(!Directory.Exists(publishRoot), "create-fail/publish removes every directory it created");
            Check(!File.Exists(Path.Combine(publishRoot, "workspace.json")), "create-fail/publish writes no workspace.json");
        }
        finally
        {
            NtlmodWorkspace.OnBeforeMetadataPublish = null;
        }

        // 4. A workspace.json that appears during create is never overwritten.
        var concurrentRoot = P("create-fail/concurrent");
        NtlmodWorkspace.OnBeforeMetadataPublish = path => File.WriteAllText(path, "concurrent");
        try
        {
            var failed = NtlmodWorkspace.Create(concurrentRoot, CreateMetadata("ws-fail-concurrent"));
            Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.CreateAlreadyExists),
                "create-fail/concurrent reports WS-CREATE-EXISTS", Dump(failed));
            Check(File.ReadAllText(Path.Combine(concurrentRoot, "workspace.json")) == "concurrent",
                "create-fail/concurrent keeps the concurrently created metadata");
            Check(Directory.Exists(concurrentRoot), "create-fail/concurrent keeps the root holding unknown content");
            Check(!Directory.Exists(Path.Combine(concurrentRoot, "mods")),
                "create-fail/concurrent removes the empty directories it created");
        }
        finally
        {
            NtlmodWorkspace.OnBeforeMetadataPublish = null;
        }

        // 5. The root is replaced by a file during create: refused, replacement preserved and reported.
        var replacedRoot = P("create-fail/root-file");
        NtlmodWorkspace.OnDirectoryCreated = path =>
        {
            if (string.Equals(path, replacedRoot, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(path);
                File.WriteAllText(path, "replacement");
            }
        };
        try
        {
            var failed = NtlmodWorkspace.Create(replacedRoot, CreateMetadata("ws-fail-root-file"));
            Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.RootNotDirectory),
                "create-fail/root-file reports WS-ROOT-NOT-DIRECTORY", Dump(failed));
            Check(File.Exists(replacedRoot) && File.ReadAllText(replacedRoot) == "replacement",
                "create-fail/root-file never deletes the replacement file");
            Check(HasCode(failed, NtlmodWorkspaceCodes.CreateRollbackFailed),
                "create-fail/root-file reports WS-CREATE-ROLLBACK-FAILED", Dump(failed));
        }
        finally
        {
            NtlmodWorkspace.OnDirectoryCreated = null;
        }

        // 6. The root is replaced by a junction during create: refused, nothing written through the link.
        var junctionRoot = P("create-fail/root-junction");
        var junctionOutside = NewDir("create-fail/outside");
        var junctionCreated = false;
        NtlmodWorkspace.OnDirectoryCreated = path =>
        {
            if (!string.Equals(path, junctionRoot, StringComparison.OrdinalIgnoreCase)) return;
            Directory.Delete(path);
            junctionCreated = TryJunction(path, junctionOutside, out _);
            if (!junctionCreated) Directory.CreateDirectory(path);
        };
        try
        {
            var failed = NtlmodWorkspace.Create(junctionRoot, CreateMetadata("ws-fail-root-junction"));
            if (junctionCreated)
            {
                Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.RootReparse),
                    "create-fail/root-junction reports WS-ROOT-REPARSE", Dump(failed));
                Check(HasCode(failed, NtlmodWorkspaceCodes.CreateRollbackFailed),
                    "create-fail/root-junction reports WS-CREATE-ROLLBACK-FAILED", Dump(failed));
                Check(!File.Exists(Path.Combine(junctionOutside, "workspace.json")),
                    "create-fail/root-junction writes nothing through the link");
            }
            else
            {
                Skip("create-fail/root-junction", "mklink /J was refused on this machine");
            }
        }
        finally
        {
            NtlmodWorkspace.OnDirectoryCreated = null;
            TryRemoveLink(junctionRoot);
        }

        // 7. A failing rollback reports the original failure, the rollback failure and the residual paths.
        var rollbackRoot = P("create-fail/rollback");
        NtlmodWorkspace.OnDirectoryCreated = path =>
        {
            if (path.EndsWith("mods", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected directory failure");
        };
        NtlmodWorkspace.OnBeforeRollbackDirectory = _ => throw new IOException("injected rollback failure");
        try
        {
            var failed = NtlmodWorkspace.Create(rollbackRoot, CreateMetadata("ws-fail-rollback"));
            Check(!failed.Created && HasCode(failed, NtlmodWorkspaceCodes.CreateFailed),
                "create-fail/rollback keeps the original failure", Dump(failed));
            Check(HasCode(failed, NtlmodWorkspaceCodes.CreateRollbackFailed),
                "create-fail/rollback reports WS-CREATE-ROLLBACK-FAILED", Dump(failed));
            Check(HasMessage(failed.Open, NtlmodWorkspaceCodes.CreateRollbackFailed, "original failure"),
                "create-fail/rollback names the original failure", Messages(failed.Open, NtlmodWorkspaceCodes.CreateRollbackFailed));
            Check(HasMessage(failed.Open, NtlmodWorkspaceCodes.CreateRollbackFailed, "injected rollback failure"),
                "create-fail/rollback names the rollback problem", Messages(failed.Open, NtlmodWorkspaceCodes.CreateRollbackFailed));
            Check(Directory.Exists(rollbackRoot), "create-fail/rollback leaves the residual root in place");
        }
        finally
        {
            NtlmodWorkspace.OnDirectoryCreated = null;
            NtlmodWorkspace.OnBeforeRollbackDirectory = null;
            if (Directory.Exists(rollbackRoot))
            {
                try { Directory.Delete(rollbackRoot, recursive: true); } catch (IOException) { }
            }
        }
    }

    private static void TryRemoveLink(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: false);
        }
        catch (IOException) { }
    }

    // ------------------------------------------------------------------ metadata

    private static void RunMetadataTests()
    {
        var bare = NewDir("meta/bare");
        var bareOpen = NtlmodWorkspace.Open(bare);
        Check(bareOpen.ExitCode == 3, "meta/bare open exit 3", Dump(bareOpen));
        Check(HasCode(bareOpen, NtlmodWorkspaceCodes.MetadataMissing), "meta/bare reports WS-METADATA-MISSING", Dump(bareOpen));
        Check(!bareOpen.MetadataPresent && !bareOpen.StructureValid, "meta/bare has no metadata and no valid structure", Dump(bareOpen));
        Check(Snapshot(bare).Length == 0, "meta/bare open writes nothing", Snapshot(bare));

        var missingRoot = NtlmodWorkspace.Open(P("meta/does-not-exist"));
        Check(missingRoot.ExitCode == 3 && HasCode(missingRoot, NtlmodWorkspaceCodes.RootMissing),
            "meta/does-not-exist reports WS-ROOT-MISSING", Dump(missingRoot));
        Check(!Directory.Exists(P("meta/does-not-exist")), "meta/does-not-exist open creates nothing");

        var dirRoot = NewDir("meta/dir");
        NewDir("meta/dir/workspace.json");
        var dirMeta = NtlmodWorkspace.Open(dirRoot);
        Check(dirMeta.ExitCode == 3 && HasCode(dirMeta, NtlmodWorkspaceCodes.MetadataUnreadable),
            "meta/dir reports a workspace.json directory as unreadable", Dump(dirMeta));
        Check(dirMeta.MetadataPresent, "meta/dir keeps metadataPresent", Dump(dirMeta));

        NewDir("meta/utf16");
        File.WriteAllBytes(P("meta/utf16/workspace.json"), new byte[] { 0xFF, 0xFE, 0x7B, 0x00, 0x7D, 0x00 });
        var utf16 = NtlmodWorkspace.Open(P("meta/utf16"));
        Check(utf16.ExitCode == 3 && HasCode(utf16, NtlmodWorkspaceCodes.MetadataUnreadable),
            "meta/utf16 reports a UTF-16 workspace.json as unreadable", Dump(utf16));

        MakeWorkspace("meta/empty", "");
        var empty = NtlmodWorkspace.Open(P("meta/empty"));
        Check(empty.ExitCode == 3 && HasCode(empty, NtlmodWorkspaceCodes.MetadataJson),
            "meta/empty reports an empty workspace.json as WS-METADATA-JSON", Dump(empty));

        MakeWorkspace("meta/json-broken", "{ this is not json ");
        var broken = NtlmodWorkspace.Open(P("meta/json-broken"));
        Check(broken.ExitCode == 3 && HasCode(broken, NtlmodWorkspaceCodes.MetadataJson),
            "meta/json-broken reports WS-METADATA-JSON", Dump(broken));

        CheckInvalidMetadata("meta/schema-2",
            "{\"schemaVersion\":2,\"workspaceId\":\"ws-schema-2\",\"displayName\":\"Schema two\"}",
            "meta/schema-2", NtlmodWorkspaceCodes.MetadataVersion);
        CheckInvalidMetadata("meta/schema-string",
            "{\"schemaVersion\":\"1\",\"workspaceId\":\"ws-schema-string\",\"displayName\":\"Schema string\"}",
            "meta/schema-string", NtlmodWorkspaceCodes.MetadataVersion);
        CheckInvalidMetadata("meta/schema-float",
            "{\"schemaVersion\":1.0,\"workspaceId\":\"ws-schema-float\",\"displayName\":\"Schema float\"}",
            "meta/schema-float", NtlmodWorkspaceCodes.MetadataVersion);
        CheckInvalidMetadata("meta/schema-missing",
            "{\"workspaceId\":\"ws-schema-missing\",\"displayName\":\"Schema missing\"}",
            "meta/schema-missing", NtlmodWorkspaceCodes.MetadataVersion);
        CheckInvalidMetadata("meta/root-array",
            "[\"schemaVersion\",1]",
            "meta/root-array", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/duplicate-keys",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-dup\",\"workspaceId\":\"ws-dup-2\",\"displayName\":\"Duplicate\"}",
            "meta/duplicate-keys", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/id-missing",
            "{\"schemaVersion\":1,\"displayName\":\"No id\"}",
            "meta/id-missing", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/id-type",
            "{\"schemaVersion\":1,\"workspaceId\":17,\"displayName\":\"Id type\"}",
            "meta/id-type", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/id-space",
            "{\"schemaVersion\":1,\"workspaceId\":\"bad id\",\"displayName\":\"Id space\"}",
            "meta/id-space", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/id-traversal",
            "{\"schemaVersion\":1,\"workspaceId\":\"..\",\"displayName\":\"Id traversal\"}",
            "meta/id-traversal", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/display-missing",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-display-missing\"}",
            "meta/display-missing", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/createdby-type",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-createdby\",\"displayName\":\"Created by\",\"createdBy\":5}",
            "meta/createdby-type", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/game-kind",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-game-kind\",\"displayName\":\"Game kind\",\"game\":{\"kind\":\"gog\"}}",
            "meta/game-kind", NtlmodWorkspaceCodes.MetadataInvalid);
        CheckInvalidMetadata("meta/game-relative",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-game-relative\",\"displayName\":\"Game relative\",\"game\":{\"kind\":\"custom\",\"gameRoot\":\"DELTARUNE\"}}",
            "meta/game-relative", NtlmodWorkspaceCodes.InvalidPath);

        // valid metadata with an empty mods directory
        var validRoot = MakeWorkspace("meta/valid", Meta("ws-valid", "Valid workspace"));
        var valid = NtlmodWorkspace.Open(validRoot);
        Check(valid.ExitCode == 0, "meta/valid open exit 0", Dump(valid));
        Check(valid.MetadataPresent && valid.StructureValid, "meta/valid metadata present and structure valid", Dump(valid));
        Check(valid.Diagnostics.Count == 0, "meta/valid has no diagnostics", Codes(valid));
        Check(valid.Metadata?.WorkspaceId == "ws-valid" && valid.Metadata.DisplayName == "Valid workspace",
            "meta/valid projects the metadata", Dump(valid));
        Check(valid.Mods.Count == 0 && valid.UnknownTopLevelEntries.Count == 0, "meta/valid is an empty workspace", Dump(valid));

        // unknown metadata fields survive an open
        MakeWorkspace("meta/unknown-field",
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-unknown-field\",\"displayName\":\"Unknown field\",\"future\":{\"a\":1},\"futureArray\":[1,2]}");
        var unknownField = NtlmodWorkspace.Open(P("meta/unknown-field"));
        Check(unknownField.ExitCode == 0 && unknownField.Metadata is not null,
            "meta/unknown-field open exit 0", Dump(unknownField));
        var futureRaw = UnknownValue(unknownField.Metadata, "future");
        Check(futureRaw == "{\"a\":1}", "meta/unknown-field preserves the raw JSON of an unknown field", futureRaw ?? "<missing>");
        Check(UnknownValue(unknownField.Metadata, "futureArray") == "[1,2]",
            "meta/unknown-field preserves an unknown array field", UnknownValue(unknownField.Metadata, "futureArray") ?? "<missing>");

        // a junction game reference is reported and never followed
        var gameTarget = NewDir("meta/game-target");
        var gameLink = P("meta/game-link");
        if (TryJunction(gameLink, gameTarget, out var gameJunctionMessage))
        {
            MakeWorkspace("meta/game-junction",
                "{\"schemaVersion\":1,\"workspaceId\":\"ws-game-junction\",\"displayName\":\"Game junction\",\"game\":{\"kind\":\"custom\",\"gameRoot\":" + J(gameLink) + "}}");
            var gameJunction = NtlmodWorkspace.Open(P("meta/game-junction"));
            Check(HasCode(gameJunction, NtlmodWorkspaceCodes.ReparsePoint), "meta/game-junction reports WS-REPARSE-POINT", Dump(gameJunction));
            Check(gameJunction.ExitCode == 3, "meta/game-junction exit 3", Dump(gameJunction));
        }
        else
        {
            Skip("meta/game-junction", "mklink /J failed: " + gameJunctionMessage);
        }
    }

    private static void CheckInvalidMetadata(string fixture, string metadataJson, string label, string expectedCode)
    {
        MakeWorkspace(fixture, metadataJson);
        var result = NtlmodWorkspace.Open(P(fixture));
        Check(result.ExitCode == 3, label + " exit 3", Dump(result));
        Check(HasCode(result, expectedCode), label + " reports " + expectedCode, Dump(result));
        Check(!result.StructureValid, label + " structure invalid", Dump(result));
    }

    // ------------------------------------------------------------------ mods

    private static void RunModsTests()
    {
        // missing mods directory: a warning, still usable
        MakeWorkspace("mods/missing", Meta("ws-mods-missing", "No mods"), withMods: false);
        var missingMods = NtlmodWorkspace.Open(P("mods/missing"));
        Check(missingMods.ExitCode == 2, "mods/missing open exit 2", Dump(missingMods));
        Check(HasCode(missingMods, NtlmodWorkspaceCodes.ModsDirectoryMissing), "mods/missing reports WS-MODS-DIRECTORY-MISSING", Dump(missingMods));
        Check(missingMods.StructureValid && missingMods.MetadataPresent, "mods/missing is usable", Dump(missingMods));
        Check(missingMods.Mods.Count == 0, "mods/missing lists no mods", Dump(missingMods));
        Check(missingMods.Diagnostics.All(d => d.Severity == NtlmodWorkspaceSeverity.Warning),
            "mods/missing reports only warnings", Codes(missingMods));
        Check(!Directory.Exists(P("mods/missing/mods")), "mods/missing open never creates mods");

        // mods is a plain file
        var modsFileRoot = NewDir("mods/file");
        WriteText(Path.Combine(modsFileRoot, "workspace.json"), Meta("ws-mods-file", "Mods file"));
        WriteText(Path.Combine(modsFileRoot, "mods"), "not a directory");
        var modsFile = NtlmodWorkspace.Open(modsFileRoot);
        Check(modsFile.ExitCode == 3 && HasCode(modsFile, NtlmodWorkspaceCodes.FileDirectoryConflict),
            "mods/file reports WS-FILE-DIRECTORY-CONFLICT", Dump(modsFile));
        Check(!modsFile.StructureValid && modsFile.Mods.Count == 0, "mods/file is unusable", Dump(modsFile));

        // mods is a junction: reported, never followed
        var modsJunctionTarget = NewDir("mods/junction-target");
        WriteText(Path.Combine(modsJunctionTarget, "inside.txt"), "must never be read");
        var modsJunctionRoot = NewDir("mods/junction");
        WriteText(Path.Combine(modsJunctionRoot, "workspace.json"), Meta("ws-mods-junction", "Mods junction"));
        if (TryJunction(Path.Combine(modsJunctionRoot, "mods"), modsJunctionTarget, out var modsJunctionMessage))
        {
            var modsJunction = NtlmodWorkspace.Open(modsJunctionRoot);
            Check(modsJunction.ExitCode == 3 && HasCode(modsJunction, NtlmodWorkspaceCodes.ModsDirectoryReparse),
                "mods/junction reports WS-MODS-DIRECTORY-REPARSE", Dump(modsJunction));
            Check(modsJunction.Mods.Count == 0, "mods/junction reads no mods", Dump(modsJunction));
            Check(!modsJunction.StructureValid, "mods/junction structure invalid", Dump(modsJunction));
            Check(modsJunction.Diagnostics.Count == 1, "mods/junction reports exactly one diagnostic", Codes(modsJunction));
        }
        else
        {
            Skip("mods/junction", "mklink /J failed: " + modsJunctionMessage);
        }

        // one mod directory is a junction: reported, manifest never read
        var modJunctionTarget = NewDir("mods/mod-junction-target");
        WriteText(Path.Combine(modJunctionTarget, "ntlmod.json"), ValidManifest);
        var modJunctionRoot = ValidWorkspace("mods/mod-junction");
        if (TryJunction(Path.Combine(modJunctionRoot, "mods", "linked"), modJunctionTarget, out var modJunctionMessage))
        {
            var modJunction = NtlmodWorkspace.Open(modJunctionRoot);
            Check(modJunction.ExitCode == 3 && HasCode(modJunction, NtlmodWorkspaceCodes.ModDirectoryReparse),
                "mods/mod-junction reports WS-MOD-DIRECTORY-REPARSE", Dump(modJunction));
            Check(modJunction.Mods.Count == 1 && !modJunction.Mods[0].Ok && modJunction.Mods[0].Manifest is null,
                "mods/mod-junction lists the mod without reading it", Dump(modJunction));
            Check(modJunction.Diagnostics.All(d => d.Code != NtlmodWorkspaceCodes.ModManifestMissing),
                "mods/mod-junction never reads through the link", Codes(modJunction));
        }
        else
        {
            Skip("mods/mod-junction", "mklink /J failed: " + modJunctionMessage);
        }

        // a plain file inside mods is not a mod directory
        var childFileRoot = ValidWorkspace("mods/child-file");
        WriteText(Path.Combine(childFileRoot, "mods", "stray.txt"), "not a mod");
        var childFile = NtlmodWorkspace.Open(childFileRoot);
        Check(childFile.ExitCode == 3 && HasCode(childFile, NtlmodWorkspaceCodes.ModDirectoryInvalid),
            "mods/child-file reports WS-MOD-DIRECTORY-INVALID", Dump(childFile));
        Check(childFile.Mods.Count == 0, "mods/child-file lists no mods", Dump(childFile));

        // a mod directory without ntlmod.json
        var missingManifestRoot = ValidWorkspace("mods/manifest-missing");
        MakeMod("mods/manifest-missing", "alpha", null);
        var missingManifest = NtlmodWorkspace.Open(missingManifestRoot);
        Check(missingManifest.ExitCode == 3 && HasCode(missingManifest, NtlmodWorkspaceCodes.ModManifestMissing),
            "mods/manifest-missing reports WS-MOD-MANIFEST-MISSING", Dump(missingManifest));
        Check(missingManifest.Mods.Count == 1 && !missingManifest.Mods[0].Ok && missingManifest.Mods[0].Manifest is null
            && missingManifest.Mods[0].ManifestResult is null,
            "mods/manifest-missing marks the mod unusable", Dump(missingManifest));

        // broken manifest JSON
        var manifestJsonRoot = ValidWorkspace("mods/manifest-json");
        MakeMod("mods/manifest-json", "alpha", "{ not json");
        var manifestJson = NtlmodWorkspace.Open(manifestJsonRoot);
        Check(manifestJson.ExitCode == 3 && HasCode(manifestJson, NtlmodWorkspaceCodes.ModManifestInvalid),
            "mods/manifest-json reports WS-MOD-MANIFEST-INVALID", Dump(manifestJson));
        Check(HasMessage(manifestJson, NtlmodWorkspaceCodes.ModManifestInvalid, "ntlmod-manifest-json-malformed"),
            "mods/manifest-json carries the manifest diagnostic code", Codes(manifestJson));
        Check(manifestJson.Mods.Count == 1 && manifestJson.Mods[0].ManifestResult is not null
            && !manifestJson.Mods[0].ManifestResult!.Ok,
            "mods/manifest-json keeps the failed manifest read result", Dump(manifestJson));

        // an incomplete version is rejected by the embedded schema
        var semanticRoot = ValidWorkspace("mods/manifest-semantic");
        MakeMod("mods/manifest-semantic", "alpha", Manifest("alpha-mod", "1.0"));
        var semantic = NtlmodWorkspace.Open(semanticRoot);
        Check(semantic.ExitCode == 3, "mods/manifest-semantic exit 3", Dump(semantic));
        Check(HasMessage(semantic, NtlmodWorkspaceCodes.ModManifestInvalid, "ntlmod-manifest-schema-violation"),
            "mods/manifest-semantic carries ntlmod-manifest-schema-violation", Messages(semantic, NtlmodWorkspaceCodes.ModManifestInvalid));

        // a schema-valid manifest with a semantic error (self dependency) reports the manifest code text
        var selfDepRoot = ValidWorkspace("mods/manifest-self-dep");
        MakeMod("mods/manifest-self-dep", "alpha",
            "{\"manifestVersion\":2,\"id\":\"alpha-mod\",\"name\":\"Mod alpha-mod\",\"version\":\"1.0.0\","
            + "\"dependencies\":[{\"id\":\"alpha-mod\",\"version\":\"\u003e=1.0.0\"}]}");
        var selfDep = NtlmodWorkspace.Open(selfDepRoot);
        Check(selfDep.ExitCode == 3 && HasCode(selfDep, NtlmodWorkspaceCodes.ModManifestInvalid),
            "mods/manifest-self-dep reports WS-MOD-MANIFEST-INVALID", Dump(selfDep));
        Check(HasMessage(selfDep, NtlmodWorkspaceCodes.ModManifestInvalid, "ntlmod-manifest-dependency-self"),
            "mods/manifest-self-dep carries ntlmod-manifest-dependency-self", Messages(selfDep, NtlmodWorkspaceCodes.ModManifestInvalid));
        Check(selfDep.Mods.Count == 1 && selfDep.Mods[0].Manifest is null
            && selfDep.Mods[0].ManifestResult is not null && selfDep.Mods[0].ManifestResult!.ExitCode == 2,
            "mods/manifest-self-dep keeps the semantic read result", Dump(selfDep));

        // schema violation: name is required
        var schemaRoot = ValidWorkspace("mods/manifest-schema");
        MakeMod("mods/manifest-schema", "alpha", "{\"manifestVersion\":2,\"id\":\"alpha-mod\",\"version\":\"1.0.0\"}");
        var schema = NtlmodWorkspace.Open(schemaRoot);
        Check(HasMessage(schema, NtlmodWorkspaceCodes.ModManifestInvalid, "ntlmod-manifest-schema-violation"),
            "mods/manifest-schema carries ntlmod-manifest-schema-violation", Codes(schema));

        // ntlmod.json is a directory
        var manifestDirRoot = ValidWorkspace("mods/manifest-dir");
        NewDir("mods/manifest-dir/mods/alpha/ntlmod.json");
        var manifestDir = NtlmodWorkspace.Open(manifestDirRoot);
        Check(HasMessage(manifestDir, NtlmodWorkspaceCodes.ModManifestInvalid, "is a directory"),
            "mods/manifest-dir reports a directory manifest", Codes(manifestDir));

        // duplicate manifest ids
        var duplicateRoot = ValidWorkspace("mods/duplicate-id");
        MakeMod("mods/duplicate-id", "one", Manifest("dup-mod", "1.0.0"));
        MakeMod("mods/duplicate-id", "two", Manifest("dup-mod", "2.0.0"));
        var duplicate = NtlmodWorkspace.Open(duplicateRoot);
        Check(duplicate.ExitCode == 3 && CountCode(duplicate, NtlmodWorkspaceCodes.ModIdDuplicate) == 1,
            "mods/duplicate-id reports WS-MOD-ID-DUPLICATE", Dump(duplicate));
        Check(duplicate.Mods.Count == 2 && duplicate.Mods.All(m => !m.Ok),
            "mods/duplicate-id marks both mods unusable", Dump(duplicate));
        Check(duplicate.Mods.All(m => m.Manifest is not null && m.Manifest.Id == "dup-mod"),
            "mods/duplicate-id keeps both manifests", Dump(duplicate));

        // two valid mods
        var twoRoot = ValidWorkspace("mods/two-valid");
        MakeMod("mods/two-valid", "beta", Manifest("beta-mod", "2.1.0"));
        MakeMod("mods/two-valid", "alpha", Manifest("alpha-mod", "1.2.3"));
        var two = NtlmodWorkspace.Open(twoRoot);
        Check(two.ExitCode == 0, "mods/two-valid exit 0", Dump(two));
        Check(two.Diagnostics.Count == 0, "mods/two-valid no diagnostics", Codes(two));
        Check(two.Mods.Count == 2, "mods/two-valid lists two mods", Dump(two));
        Check(two.Mods[0].DirectoryName == "mods/alpha" && two.Mods[1].DirectoryName == "mods/beta",
            "mods/two-valid orders mods ordinally", string.Join(",", two.Mods.Select(m => m.DirectoryName)));
        Check(two.Mods.All(m => m.Ok && m.Manifest is not null && m.ManifestResult is not null && m.ManifestResult.Ok),
            "mods/two-valid all mods usable", Dump(two));
        Check(two.Mods[0].Manifest?.Id == "alpha-mod" && two.Mods[0].Version == "1.2.3" && two.Mods[0].ParsedVersion is not null,
            "mods/two-valid projects the first mod", Dump(two));
        Check(two.Mods[1].Id == "beta-mod" && two.Mods[1].Version == "2.1.0" && two.Mods[1].Dependencies.Count == 0,
            "mods/two-valid projects the second mod", Dump(two));
        Check(two.Mods.All(m => NtlmodWorkspacePaths.IsWithinRoot(twoRoot, m.RootPath)
                && NtlmodWorkspacePaths.IsWithinRoot(twoRoot, m.ManifestPath)),
            "mods/two-valid keeps mod paths inside the root");
        Check(two.Mods[0].ManifestPath == Path.Combine(twoRoot, "mods", "alpha", "ntlmod.json"),
            "mods/two-valid manifest path", two.Mods[0].ManifestPath);

        // two mod directories differing only by letter case (real, or SKIP with the reason)
        var caseRoot = ValidWorkspace("mods/case-collision");
        var caseMods = Path.Combine(caseRoot, "mods");
        var caseToolExit = RunCmd("/c fsutil file setCaseSensitiveInfo " + Quote(caseMods) + " enable", out var caseToolOutput);
        Directory.CreateDirectory(Path.Combine(caseMods, "MixedCase"));
        Directory.CreateDirectory(Path.Combine(caseMods, "mixedcase"));
        var caseEntries = Directory.GetDirectories(caseMods);
        if (caseEntries.Length >= 2)
        {
            var caseOpen = NtlmodWorkspace.Open(caseRoot);
            Check(caseOpen.ExitCode == 3 && HasCode(caseOpen, NtlmodWorkspaceCodes.CaseCollision),
                "mods/case-collision reports WS-CASE-COLLISION", Dump(caseOpen));
            Check(CountCode(caseOpen, NtlmodWorkspaceCodes.CaseCollision) == 1,
                "mods/case-collision reports one collision", Codes(caseOpen));
            Observe("case-sensitive mods directory was created with fsutil exit=" + caseToolExit);
        }
        else
        {
            Skip("mods/case-collision",
                "NTFS kept a single entry for mods\\MixedCase/mods\\mixedcase (fsutil exit=" + caseToolExit
                + ", entries=" + caseEntries.Length + "); a case-only pair needs a case-sensitive directory or FSCTL and is not faked here");
        }
    }

    // ------------------------------------------------------------------ unknown entries

    private static void RunUnknownEntryTests()
    {
        var unknownRoot = ValidWorkspace("unknown/ws");
        NewDir("unknown/ws/reports");
        NewDir("unknown/ws/.ntl/cache");
        WriteText(Path.Combine(unknownRoot, "NOTES.txt"), "keep me\n");
        NewDir("unknown/ws/custom-folder");
        WriteText(Path.Combine(unknownRoot, "custom-folder", "nested.txt"), "nested\n");
        var notesSha = Sha(Path.Combine(unknownRoot, "NOTES.txt"));
        var before = Snapshot(unknownRoot);

        var open = NtlmodWorkspace.Open(unknownRoot);
        Check(open.ExitCode == 2, "unknown/ws open exit 2", Dump(open));
        Check(CountCode(open, NtlmodWorkspaceCodes.UnknownEntry) == 2, "unknown/ws reports two unknown entries", Codes(open));
        Check(open.UnknownTopLevelEntries.SequenceEqual(new[] { "NOTES.txt", "custom-folder" }),
            "unknown/ws lists unknown entries ordinally", string.Join(",", open.UnknownTopLevelEntries));
        Check(open.Diagnostics.Where(d => d.Code == NtlmodWorkspaceCodes.UnknownEntry)
                .All(d => d.Severity == NtlmodWorkspaceSeverity.Info),
            "unknown/ws unknown entries are informational", Codes(open));
        Check(open.StructureValid && open.MetadataPresent, "unknown/ws stays usable", Dump(open));
        Check(open.UnknownTopLevelEntries.All(name => name != "reports" && name != ".ntl"
                && name != "mods" && name != "workspace.json"),
            "unknown/ws never lists known entries", string.Join(",", open.UnknownTopLevelEntries));
        Check(Snapshot(unknownRoot) == before, "unknown/ws open writes nothing", Snapshot(unknownRoot));
        Check(Sha(Path.Combine(unknownRoot, "NOTES.txt")) == notesSha
            && File.ReadAllText(Path.Combine(unknownRoot, "NOTES.txt")) == "keep me\n",
            "unknown/ws keeps the unknown file byte-identical");

        var validate = NtlmodWorkspace.Validate(unknownRoot);
        Check(validate.ExitCode == open.ExitCode && validate.UnknownTopLevelEntries.SequenceEqual(open.UnknownTopLevelEntries)
            && Codes(validate) == Codes(open),
            "unknown/ws validate matches open", Dump(validate));
        Check(Snapshot(unknownRoot) == before, "unknown/ws validate writes nothing", Snapshot(unknownRoot));
    }

    // ------------------------------------------------------------------ read-only guarantees

    private static void RunReadOnlyTests()
    {
        var readOnlyRoot = ValidWorkspace("readonly/ws");
        MakeMod("readonly/ws", "alpha", ValidManifest);
        var before = Snapshot(readOnlyRoot);

        var open = NtlmodWorkspace.Open(readOnlyRoot);
        var validate = NtlmodWorkspace.Validate(readOnlyRoot);
        var handle = NtlmodWorkspace.Load(readOnlyRoot);
        var after = Snapshot(readOnlyRoot);

        Check(open.ExitCode == 0 && validate.ExitCode == 0, "readonly/ws open and validate exit 0", Dump(open) + " | " + Dump(validate));
        Check(!Directory.Exists(P("readonly/ws/.ntl")), "readonly/ws open never creates .ntl");
        Check(after == before, "readonly/ws open/validate/load write nothing", "before=" + before + "\nafter=" + after);
        Check(handle.RootPath == readOnlyRoot && handle.Mods.Count == 1 && handle.IsOpen,
            "readonly/ws load returns a live handle", Dump(handle.ToOpenResult()));
        Check(handle.Close(), "readonly/ws close reports the workspace was open");
        Check(!handle.IsOpen, "readonly/ws close marks the session closed");
        Check(!handle.Close(), "readonly/ws second close reports already closed");

        var bare = NewDir("readonly/bare");
        var bareValidate = NtlmodWorkspace.Validate(bare);
        Check(bareValidate.ExitCode == 3 && HasCode(bareValidate, NtlmodWorkspaceCodes.MetadataMissing),
            "readonly/bare validate reports missing metadata", Dump(bareValidate));
        Check(Snapshot(bare).Length == 0, "readonly/bare validate creates nothing", Snapshot(bare));
        Check(Directory.EnumerateFileSystemEntries(bare).Count() == 0, "readonly/bare stays empty");
        var bareHandle = NtlmodWorkspace.Load(bare);
        Check(!bareHandle.IsOpen && !bareHandle.Close(), "readonly/bare load is closed", Dump(bareHandle.ToOpenResult()));
    }

    // ------------------------------------------------------------------ cache and migration

    private static void RunCacheAndMigrationTests()
    {
        var noCacheRoot = ValidWorkspace("cache/no-ntl");
        MakeMod("cache/no-ntl", "alpha", ValidManifest);
        var noCache = NtlmodWorkspace.Open(noCacheRoot);
        Check(noCache.ExitCode == 0, "cache/no-ntl open exit 0", Dump(noCache));
        Check(!Directory.Exists(P("cache/no-ntl/.ntl")), "cache/no-ntl open stays read-only");

        var corruptRoot = ValidWorkspace("cache/corrupt-index");
        NewDir("cache/corrupt-index/.ntl/cache");
        var indexPath = Path.Combine(corruptRoot, ".ntl", "cache", "resource-index.json");
        WriteText(indexPath, "{ this is not a resource index");
        var indexSha = Sha(indexPath);
        var corruptBefore = Snapshot(corruptRoot);
        var corrupt = NtlmodWorkspace.Open(corruptRoot);
        Check(corrupt.ExitCode == 0, "cache/corrupt-index open exit 0", Dump(corrupt));
        Check(Sha(indexPath) == indexSha, "cache/corrupt-index leaves the corrupt index untouched");
        Check(Snapshot(corruptRoot) == corruptBefore, "cache/corrupt-index open writes nothing");
        Check(corrupt.Diagnostics.All(d => !d.Code.StartsWith("RES-", StringComparison.Ordinal)),
            "cache/corrupt-index never evaluates resources", Codes(corrupt));

        // metadata migration
        var migrateRoot = MakeWorkspace("migrate/ws", Meta("ws-migrate", "Migrate"), withMods: false);
        var handle = NtlmodWorkspace.Load(migrateRoot);
        Check(handle.ExitCode == 2 && handle.IsOpen, "migrate/ws handle is open with a warning", Codes(handle.ToOpenResult()));
        var migrateBefore = Snapshot(migrateRoot);
        var sameVersion = handle.TryMigrateMetadata(1);
        Check(sameVersion.ExitCode == handle.ExitCode && Codes(sameVersion) == Codes(handle.ToOpenResult()),
            "migrate/ws v1 is a no-op", Dump(sameVersion));
        var unavailable = handle.TryMigrateMetadata(2);
        Check(unavailable.ExitCode == 3, "migrate/ws v2 returns exit 3", Dump(unavailable));
        Check(HasCode(unavailable, NtlmodWorkspaceCodes.MigrationUnavailable),
            "migrate/ws v2 reports WS-MIGRATION-UNAVAILABLE", Dump(unavailable));
        Check(!unavailable.StructureValid, "migrate/ws v2 marks the structure unavailable", Dump(unavailable));
        Check(unavailable.Metadata is not null && unavailable.Metadata.WorkspaceId == "ws-migrate",
            "migrate/ws v2 keeps the metadata snapshot", Dump(unavailable));
        Check(unavailable.Diagnostics.Any(d => d.Code == NtlmodWorkspaceCodes.ModsDirectoryMissing
                && d.Severity == NtlmodWorkspaceSeverity.Warning),
            "migrate/ws v2 keeps the earlier warning", Codes(unavailable));
        Check(handle.IsOpen, "migrate/ws handle stays open after a refused migration");
        Check(Snapshot(migrateRoot) == migrateBefore, "migrate/ws v2 never writes", Snapshot(migrateRoot));
        Check(TemporaryFiles(migrateRoot).Length == 0, "migrate/ws leaves no temporary file", string.Join(",", TemporaryFiles(migrateRoot)));
        var unavailableZero = handle.TryMigrateMetadata(0);
        Check(unavailableZero.ExitCode == 3 && HasCode(unavailableZero, NtlmodWorkspaceCodes.MigrationUnavailable),
            "migrate/ws v0 is unavailable", Dump(unavailableZero));
        Check(Snapshot(migrateRoot) == migrateBefore, "migrate/ws v0 never writes");
        Check(File.ReadAllText(Path.Combine(migrateRoot, "workspace.json")).Contains("\"schemaVersion\":1", StringComparison.Ordinal),
            "migrate/ws keeps schemaVersion 1 on disk");
    }

    // ------------------------------------------------------------------ helpers

    private static string P(string relative)
        => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string NewDir(string relative)
    {
        var path = P(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteText(string path, string text) => File.WriteAllText(path, text, Utf8NoBom);

    private static string J(string text) => JsonSerializer.Serialize(text);

    private static string Meta(string id, string name, string? extra = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"schemaVersion\":1,\"workspaceId\":").Append(J(id))
            .Append(",\"displayName\":").Append(J(name));
        if (extra is not null) builder.Append(extra);
        builder.Append('}');
        return builder.ToString();
    }

    private static string Manifest(string id, string version, string? name = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\"manifestVersion\":2,\"id\":").Append(J(id))
            .Append(",\"name\":").Append(J(name ?? ("Mod " + id)))
            .Append(",\"version\":").Append(J(version)).Append('}');
        return builder.ToString();
    }

    private static string MakeWorkspace(string relative, string metadataJson, bool withMods = true)
    {
        var dir = NewDir(relative);
        WriteText(Path.Combine(dir, "workspace.json"), metadataJson);
        if (withMods) NewDir(relative + "/mods");
        return dir;
    }

    private static string ValidWorkspace(string relative, bool withMods = true)
        => MakeWorkspace(relative, Meta("ws-" + relative.Replace('/', '-'), "Workspace " + relative), withMods);

    private static string MakeMod(string workspaceRelative, string modName, string? manifestJson)
    {
        var dir = NewDir(workspaceRelative + "/mods/" + modName);
        if (manifestJson is not null) WriteText(Path.Combine(dir, "ntlmod.json"), manifestJson);
        return dir;
    }

    private static string? UnknownValue(NtlmodWorkspaceMetadata? metadata, string key)
    {
        if (metadata is null) return null;
        return metadata.UnknownFields.TryGetValue(key, out var value) ? value : null;
    }

    private static bool HasCode(NtlmodWorkspaceOpenResult result, string code)
        => result.Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static bool HasCode(NtlmodWorkspaceCreateResult result, string code) => HasCode(result.Open, code);

    private static int CountCode(NtlmodWorkspaceOpenResult result, string code)
        => result.Diagnostics.Count(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static bool HasMessage(NtlmodWorkspaceOpenResult result, string code, string fragment)
        => result.Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal)
            && d.Message.IndexOf(fragment, StringComparison.Ordinal) >= 0);

    private static string Codes(NtlmodWorkspaceOpenResult result)
        => string.Join(",", result.Diagnostics.Select(d => d.Code));

    private static string Messages(NtlmodWorkspaceOpenResult result, string code)
        => string.Join(" | ", result.Diagnostics.Where(d => string.Equals(d.Code, code, StringComparison.Ordinal)).Select(d => d.Message));

    private static string Dump(NtlmodWorkspaceOpenResult result)
        => "exit=" + result.ExitCode + " structureValid=" + result.StructureValid
           + " metadataPresent=" + result.MetadataPresent + " mods=" + result.Mods.Count
           + " codes=[" + Codes(result) + "]"
           + (result.Diagnostics.Count == 0
               ? ""
               : " msgs=[" + string.Join(" | ", result.Diagnostics.Select(d => d.Message)) + "]");

    private static string Dump(NtlmodWorkspaceCreateResult result)
        => "created=" + result.Created + " alreadyExisted=" + result.AlreadyExisted + " " + Dump(result.Open);

    private static string Sha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Snapshot(string root)
    {
        if (!Directory.Exists(root)) return "<missing>";
        var lines = new List<string>();
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", WalkOptions))
        {
            var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
            if (entry is DirectoryInfo)
            {
                lines.Add("D " + relative);
            }
            else
            {
                lines.Add("F " + relative + " " + ((FileInfo)entry).Length + " " + Sha(entry.FullName));
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    private static string[] TemporaryFiles(string root)
        => Directory.Exists(root)
            ? Directory.EnumerateFiles(root, NtlmodWorkspaceLayout.TemporaryFilePrefix + "*", SearchOption.TopDirectoryOnly).ToArray()
            : Array.Empty<string>();

    private static string[] TopLevel(string root)
        => Directory.Exists(root)
            ? Directory.EnumerateFileSystemEntries(root).Select(path => Path.GetFileName(path) ?? "")
                .OrderBy(name => name, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    private static string Quote(string path) => "\"" + path + "\"";

    private static int RunCmd(string arguments, out string output)
    {
        var startInfo = new ProcessStartInfo("cmd.exe", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(startInfo)!;
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        output = (standardOutput + " " + standardError).Trim();
        return process.ExitCode;
    }

    private static bool TryJunction(string linkPath, string targetPath, out string message)
    {
        var exit = RunCmd("/c mklink /J " + Quote(linkPath) + " " + Quote(targetPath), out message);
        return exit == 0 && Directory.Exists(linkPath);
    }
}

'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-workspace-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-workspace-test.dll'
    if (-not (Test-Path $dll)) {
        Write-Output "ERROR: build output not found at $dll"
        exit 2
    }

    $ErrorActionPreference = 'Continue'
    $runOutput = & $dotnetPath $dll $fixturesRoot 2>&1 | ForEach-Object { $_.ToString() }
    $runExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'

    $runOutput | ForEach-Object { Write-Output $_ }
    $passCount = (@($runOutput | Where-Object { $_ -like 'PASS *' })).Count
    $failCount = (@($runOutput | Where-Object { $_ -like 'FAIL *' })).Count
    $skipCount = (@($runOutput | Where-Object { $_ -like 'SKIP *' })).Count
    $resultLine = $runOutput | Where-Object { $_ -like 'RESULT: *' } | Select-Object -Last 1

    if (-not $resultLine) {
        Write-Output "RESULT: FAIL no-result-line pass=$passCount fail=$failCount skip=$skipCount"
        exit 1
    }
    Write-Output "EXIT=$runExit PASS=$passCount FAIL=$failCount SKIP=$skipCount"
    if ($runExit -ne 0) { exit 1 }
    exit 0
}
finally {
    if ($Keep) {
        Write-Output "kept: $tempRoot"
    }
    elseif (Test-Path $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
