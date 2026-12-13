<#
.SYNOPSIS
    Task150 integration of the production Builder services and read-only GUI CLI.
    All packages, workspaces and fault fixtures live under a new temporary directory.
#>
[CmdletBinding()]
param([string] $RepoRoot, [switch] $Keep, [switch] $NoBuild)
$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (-not $IsWindows -or -not $env:NTL_UTMT_DIR -or -not (Test-Path -LiteralPath $dotnetPath)) {
    Write-Output 'BLOCKED: requires Windows, PowerShell 7, .NET SDK 9 and NTL_UTMT_DIR'
    exit 2
}
$gui = Join-Path $RepoRoot 'gui\bin\Debug\net9.0-windows\ntl-gui.dll'
if (-not $NoBuild) {
    & $dotnetPath build (Join-Path $RepoRoot 'gui\Neutraled.Gui.csproj') -c Debug --no-incremental --nologo
    if ($LASTEXITCODE -ne 0) { exit 2 }
}
if (-not (Test-Path -LiteralPath $gui)) { throw 'Missing Debug CLI' }
$work = [IO.Directory]::CreateTempSubdirectory('ntl-task150-').FullName
$project = Join-Path $work 'e2e.csproj'
$builder = [Security.SecurityElement]::Escape((Join-Path $RepoRoot 'builder\Neutraled.Builder.csproj'))
$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$builder" /></ItemGroup>
</Project>
"@
$program = @'
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Neutraled.Builder;
using Installer = Neutraled.Builder.NtlmodWorkspaceInstaller;

internal static class Integration
{
    private static int checks, failures;
    private static string temp = "", dotnet = "", gui = "";
    private const string Id = "demo.addon";
    private const string Resource = "assets/shared.txt";
    private const string Manifest = "ntlmod.json";
    private static readonly FieldInfo Fault = typeof(Installer).GetField("FaultInjectionHook", BindingFlags.Static | BindingFlags.NonPublic)!;

    public static int Main(string[] args)
    {
        if (args[0] == "interrupt")
        {
            SetFault(point => { if (point == "before-commit-replace") Environment.Exit(93); });
            Installer.Update(args[1], Id, args[2]);
            return 94;
        }
        (temp, dotnet, gui) = (args[0], args[1], args[2]);
        try
        {
            var core = Pack("base", "demo.base", "1.0.0", "foundation", "assets/base.txt");
            var one = Pack("v1", Id, "1.0.0", "first payload", Resource, "demo.base");
            var two = Pack("v2", Id, "2.0.0", "updated payload", Resource, "demo.base");
            var changed = Pack("changed", Id, "1.0.0", "changed payload", Resource, "demo.base");
            Lifecycle(core, one, two, changed);
            CorruptPackages(one);
            ConflictCases(one);
            Legacy();
        }
        catch (Exception ex) { Check(false, "unhandled " + ex); }
        Console.WriteLine($"RESULT: {(failures == 0 ? "OK" : "FAIL")} checks={checks} failures={failures} skips=0");
        return failures == 0 ? 0 : 1;
    }

    private static void Check(bool value, string message)
    {
        checks++;
        if (!value) failures++;
        Console.WriteLine((value ? "PASS " : "FAIL ") + message);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // Include directories (including empty ones), all file names, lengths and bytes.
    private static string Snapshot(string root) => string.Join("\n",
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => Path.GetRelativePath(root, p) + "|" +
                (Directory.Exists(p) ? "dir" : new FileInfo(p).Length + "|" + Hash(p))));

    private static string Workspace(string name)
    {
        var root = Path.Combine(temp, name);
        var result = NtlmodWorkspace.Create(root, new NtlmodWorkspaceMetadata
            { SchemaVersion = 1, WorkspaceId = "e2e-" + name, DisplayName = "Task150 " + name });
        Check(result.Created && result.Open.Ok && result.Open.StructureValid && result.Open.Mods.Count == 0,
            name + "/Workspace.Create exit=" + result.Open.ExitCode);
        return root;
    }

    private static string ManifestText(string id, string version, string resource, string? dependency = null,
        string constraint = ">=1.0.0", string? conflict = null) => JsonSerializer.Serialize(new
        {
            manifestVersion = 2, id, name = "Task150 " + id, version,
            resources = new[] { new { path = resource } },
            dependencies = dependency is null ? Array.Empty<object>() : new object[] { new { id = dependency, version = constraint } },
            conflicts = conflict is null ? Array.Empty<object>() : new object[] { new { id = conflict } }
        });

    private static void WriteMod(string root, string json, string path, string bytes)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(Path.Combine(root, Manifest), json);
        File.WriteAllText(file, bytes);
    }

    private sealed record Package(string Source, string Path, string Version, string Digest);

    private static Package Pack(string name, string id, string version, string bytes, string path, string? dependency = null)
    {
        var source = Path.Combine(temp, "source-" + name);
        WriteMod(source, ManifestText(id, version, path, dependency), path, bytes);
        var before = Snapshot(source);
        var output = Path.Combine(temp, name + ".ntlmod");
        var pack = NtlmodPack.Pack(source, Path.Combine(source, Manifest), output);
        Check(pack.Ok && pack.OutputCreated && pack.Verification is { Ok: true } && pack.Sha256 == Hash(output)
            && Snapshot(source) == before, name + "/Pack " + pack);
        var container = NtlmodContainerReader.Open(output);
        Check(container is { Ok: true, Opened: true, ManifestIsLegacy: false, Manifest.Ok: true }
            && container.Manifest.Manifest?.Id == id && container.Manifest.Manifest.Version == version
            && container.Entries.Count == 2, name + "/Reader exit=" + container.ExitCode);
        var integrity = NtlmodIntegrity.BuildFromPath(output);
        Check(integrity.Ok && integrity.Entries.Count == 2 && integrity.Snapshot is not null,
            name + "/Integrity " + integrity.FailuresToText());
        using (var stream = File.OpenRead(output))
        foreach (var entry in container.Entries)
        {
            var original = Path.Combine(source, entry.RawName);
            var actual = NtlmodContainerReader.ReadEntryData(stream, entry, 1024 * 1024, out var error);
            var item = integrity.Entries.Single(e => e.Path == entry.RawName);
            Check(actual != null && error == null && actual.SequenceEqual(File.ReadAllBytes(original)) && item.Verified
                && item.Crc32 == entry.Crc32 && item.UncompressedLength == actual.Length && item.Sha256 == Hash(original),
                name + "/verified " + entry.RawName + " sha256=" + item.Sha256);
        }
        var unpacked = Path.Combine(temp, "extracted-" + name);
        var extract = NtlmodExtract.Extract(output, temp, unpacked);
        Check(extract.Ok && extract.Published && extract.Files.Count == 2 && Snapshot(unpacked) == before,
            name + "/Extract " + extract);
        return new Package(source, output, version, Hash(output));
    }

    private static string Target(string root) => Path.Combine(root, "mods", Id);
    private static string Receipt(string root) => Path.Combine(root, ".ntl", "installer", "receipts", Id + ".json");
    private static string Transactions(string root) => Path.Combine(root, ".ntl", "installer", "transactions");

    private static void VerifyInstalled(string root, Package package, string label)
    {
        var target = Target(root);
        var opened = NtlmodWorkspace.Open(root);
        Check(opened.Ok && opened.Mods.Single(m => m.Id == Id).Version == package.Version
            && Snapshot(target) == Snapshot(package.Source) && Hash(package.Path) == package.Digest,
            label + "/manifest-and-tree");
        using var json = JsonDocument.Parse(File.ReadAllBytes(Receipt(root)));
        var receipt = json.RootElement;
        var records = receipt.GetProperty("files").EnumerateArray().ToArray();
        var content = NtlmodIntegrity.BuildFromPath(package.Path);
        Check(receipt.GetProperty("modId").GetString() == Id && receipt.GetProperty("version").GetString() == package.Version
            && receipt.GetProperty("directories").EnumerateArray().Single().GetString() == "assets"
            && records.Length == 2 && content.Ok && content.Entries.Count == records.Length,
            label + "/receipt-inventory");
        foreach (var item in content.Entries)
        {
            var record = records.Single(f => f.GetProperty("path").GetString() == item.Path);
            var path = Path.Combine(target, item.Path);
            Check(record.GetProperty("sha256").GetString() == item.Sha256 && item.Sha256 == Hash(path)
                && record.GetProperty("length").GetInt64() == item.UncompressedLength && item.UncompressedLength == new FileInfo(path).Length,
                label + "/receipt-length-and-hash " + item.Path);
        }
        Check(!Directory.EnumerateFileSystemEntries(Transactions(root)).Any(), label + "/no-transaction-left");
    }

    private static void SetFault(Action<string>? hook) => Fault.SetValue(null, hook);
    private static (int Exit, string Output) Child(params string[] arguments)
    {
        var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = temp };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000)) { process.Kill(true); throw new TimeoutException(arguments[0]); }
        if (error.Result.Length > 0) Console.WriteLine("stderr " + error.Result);
        return (process.ExitCode, output.Result);
    }

    private static void Cli(string root, string command, int exit, string? code = null)
    {
        var before = Snapshot(root);
        var result = Child(gui, "--workspace-" + command, root);
        using var json = JsonDocument.Parse(result.Output);
        var doc = json.RootElement;
        var codes = doc.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("code").GetString()).ToArray();
        Check(result.Exit == exit && doc.GetProperty("exitCode").GetInt32() == exit && doc.GetProperty("readOnly").GetBoolean()
            && doc.GetProperty("command").GetString() == command && (code is null || codes.Contains(code)),
            "CLI/" + command + " exit=" + result.Exit + " codes=" + string.Join(",", codes));
        Check(Snapshot(root) == before, "CLI/" + command + "/zero-write");
        if (command == "resources")
        {
            var resources = doc.GetProperty("resources");
            Check(!resources.GetProperty("cacheWritten").GetBoolean() &&
                resources.GetProperty("records").EnumerateArray().Any(r => r.GetProperty("path").GetString() == "mods/" + Id + "/" + Resource),
                "CLI/resources/from-live-tree");
        }
    }

    private static void Refuse(string root, Func<NtlmodWorkspaceInstallResult> action, string code, string label)
    {
        var before = Snapshot(root);
        var result = action();
        Check(result.ExitCode == 3 && !result.Changed && result.Diagnostics.Any(d => d.Code == code) && Snapshot(root) == before,
            label + " exit=" + result.ExitCode + " " + string.Join(",", result.Diagnostics.Select(d => d.Code)));
    }

    private static void Lifecycle(Package core, Package one, Package two, Package changed)
    {
        var root = Workspace("lifecycle");
        var foundation = Installer.Install(root, core.Path);
        Check(foundation.Ok && foundation.Changed, "base installed");
        var baseline = Snapshot(root);
        var first = Installer.Install(root, one.Path);
        Check(first.Ok && first.Changed && first.Conflicts.Count == 0, "Install exit=" + first.ExitCode);
        VerifyInstalled(root, one, "installed");
        var open = NtlmodWorkspace.Open(root);
        var resources = new NtlmodResourceManager(root, open);
        Check(!File.Exists(resources.IndexFilePath), "index/initially-absent");
        File.WriteAllText(resources.IndexFilePath, "not a valid index");
        var before = Snapshot(root);
        var index = resources.BuildIndex();
        var graph = NtlmodDependencyResolver.Resolve(open.Mods);
        Check(index.Records.Any(r => r.DeclaredByManifest && r.Path == "mods/" + Id + "/" + Resource)
            && graph.Ok && graph.ResolvedCount == 2 && graph.Graph!.TopologicalOrder()!.Count == 2
            && NtlmodWorkspaceCoexistenceAnalyzer.Analyze(open.Mods, index).Ok && Snapshot(root) == before,
            "index/derived-from-disk-and-dependency-resolved");
        Cli(root, "open", 0);
        Cli(root, "validate", 0);
        Cli(root, "config", 2, "CFG-ENV-UNCONFIGURED");
        Cli(root, "resources", 0);
        Cli(root, "dependencies", 0);
        Cli(root, "conflicts", 0);
        Check(Snapshot(root) == before, "CLI/all-preserve-corrupt-cache");
        File.Delete(resources.IndexFilePath);
        before = Snapshot(root);

        Refuse(root, () => Installer.Install(root, one.Path), "INST-TARGET-EXISTS", "duplicate");
        Refuse(root, () => Installer.Update(root, Id, core.Path), "INST-IDENTITY-MISMATCH", "identity");
        Refuse(root, () => Installer.Update(root, Id, changed.Path), "INST-SAME-VERSION-CHANGED", "same-version");
        var payload = Path.Combine(Target(root), Resource);
        var metadata = Path.Combine(root, "workspace.json");
        var bytes = File.ReadAllBytes(metadata);
        File.WriteAllText(metadata, "{}");
        Refuse(root, () => Installer.Update(root, Id, two.Path), "INST-WORKSPACE-INVALID", "metadata-changed");
        File.WriteAllBytes(metadata, bytes);
        File.WriteAllText(payload, "other payload");
        Refuse(root, () => Installer.Update(root, Id, two.Path), "INST-EXTERNAL-MODIFICATION", "same-length-edit");
        Refuse(root, () => Installer.Uninstall(root, Id), "INST-EXTERNAL-MODIFICATION", "preserve-edit");
        File.Copy(Path.Combine(one.Source, Resource), payload, true);
        using (var held = File.Open(payload, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var locked = Installer.Update(root, Id, two.Path);
            Check(locked.ExitCode == 3 && !locked.Changed && locked.Diagnostics.Any(d => d.Code == "INST-EXTERNAL-MODIFICATION"),
                "locked-file/refused");
        }
        Check(Snapshot(root) == before, "locked-file/old-tree-preserved");
        var link = Path.Combine(Target(root), "unexpected-link");
        var outside = Snapshot(two.Source);
        var mklink = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "/d", "/c", "mklink", "/J", link, two.Source } };
        using (var child = Process.Start(mklink)!)
        {
            child.WaitForExit();
            if (child.ExitCode != 0) throw new IOException("junction fixture unavailable");
        }
        try
        {
            var denied = Installer.Uninstall(root, Id);
            Check(denied.ExitCode == 3 && !denied.Changed && Directory.Exists(link)
                && Snapshot(two.Source) == outside && File.Exists(payload), "reparse/refused-and-outside-unchanged");
        }
        finally { Directory.Delete(link); }

        SetFault(p => { if (p == "entry-flush") throw new IOException("staging flush"); });
        try
        {
            Refuse(root, () => Installer.Update(root, Id, two.Path), "INST-IO-FAILURE", "flush/old-tree-and-receipt-preserved");
        }
        finally { SetFault(null); }

        var stopped = Child(Assembly.GetExecutingAssembly().Location, "interrupt", root, two.Path);
        Check(stopped.Exit == 93, "interruption/worker-exit=" + stopped.Exit);
        var tx = Directory.GetDirectories(Transactions(root)).Single();
        var journal = Path.Combine(tx, "journal.json");
        using (var document = JsonDocument.Parse(File.ReadAllBytes(journal)))
        using (var candidate = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(tx, "journal.json.tmp-*").Single())))
        {
            Check(document.RootElement.GetProperty("state").GetString() == "receipt-published"
                && candidate.RootElement.GetProperty("state").GetString() == "committed"
                && Snapshot(Path.Combine(tx, "old")) == Snapshot(one.Source) && Snapshot(Target(root)) == Snapshot(two.Source)
                && File.ReadAllText(Receipt(root)).Contains("2.0.0"), "interruption/published-vs-unpublished-journal-and-both-trees");
        }
        var recovered = Installer.Recover(root);
        Check(recovered.Ok && recovered.Recovered && Snapshot(root) == before, "restart/byte-exact-rollback exit=" + recovered.ExitCode);
        VerifyInstalled(root, one, "recovered");
        var update = Installer.Update(root, Id, two.Path);
        Check(update.Ok && update.Changed && File.ReadAllText(payload) == "updated payload", "Update exit=" + update.ExitCode);
        VerifyInstalled(root, two, "updated");
        Refuse(root, () => Installer.Update(root, Id, one.Path), "INST-DOWNGRADE-REFUSED", "downgrade");
        var uninstall = Installer.Uninstall(root, Id);
        Check(uninstall.Ok && uninstall.Changed && !Directory.Exists(Target(root)) && !File.Exists(Receipt(root))
            && Snapshot(root) == baseline, "Uninstall/only-managed-addon-removed exit=" + uninstall.ExitCode);
        var final = NtlmodWorkspace.Open(root);
        var validation = NtlmodWorkspace.Validate(root);
        var remaining = new NtlmodResourceManager(root, final).BuildIndex();
        Check(final.Ok && validation.Ok && final.Mods.Single().Id == "demo.base"
            && validation.Mods.Single().Id == "demo.base" && !remaining.Records.Any(r => r.Path.StartsWith("mods/" + Id + "/"))
            && NtlmodWorkspaceCoexistenceAnalyzer.Analyze(final.Mods, remaining).Ok && Snapshot(root) == baseline,
            "final/reopen-validate-reindex-and-diagnostics");
    }

    // Custom archives are used only for invalid inputs and the legacy v1 format.
    private static string Fixture(string name, params (string Name, string Text)[] entries)
    {
        var path = Path.Combine(temp, name + ".ntlmod");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry.Name).Open());
            writer.Write(entry.Text);
        }
        return path;
    }

    private static void CorruptPackages(Package good)
    {
        var root = Workspace("invalid");
        Check(Installer.Recover(root).Ok, "invalid/initialize-installer");
        void Invalid(string label, string file, string? expected = null)
        {
            var result = NtlmodContainerReader.Open(file);
            var integrity = NtlmodIntegrity.BuildFromPath(file);
            if (expected != null)
                Check(result.ExitCode == 3 && result.HasCode(expected) && !integrity.Ok,
                    label + "/rejected " + string.Join(",", result.Diagnostics.Select(d => d.Code)));
            else if (label == "payload")
            {
                using var stream = File.OpenRead(file);
                var data = NtlmodContainerReader.ReadEntryData(stream, result.Entries.Single(e => e.RawName == Resource),
                    1024 * 1024, out var error);
                Check(data == null && error != null && !integrity.Ok && integrity.Failures.Any(f => f.Code == "INT-CRC-MISMATCH"),
                    "payload/content-check " + integrity.FailuresToText());
            }
            Refuse(root, () => Installer.Install(root, file), "INST-PACKAGE-INVALID", label);
        }
        var valid = ManifestText(Id, good.Version, Resource);
        var invalidSources = new (string Label, string? Text, string Code)[]
        {
            ("missing", null, NtlmodArchiveCodes.PackManifestMissing),
            ("malformed", "{", NtlmodArchiveCodes.PackManifestInvalid),
            ("schema", valid.Replace("\"manifestVersion\":2", "\"manifestVersion\":99"), NtlmodArchiveCodes.PackManifestInvalid),
            ("missing-resource", valid, NtlmodArchiveCodes.PackResourceMissing),
            ("traversal", valid.Replace(Resource, "../outside"), NtlmodArchiveCodes.PackManifestInvalid),
            ("case", valid.Replace("{\"path\":\"assets/shared.txt\"}", "{\"path\":\"a.txt\"},{\"path\":\"A.txt\"}"),
                NtlmodArchiveCodes.PackManifestInvalid)
        };
        foreach (var (label, text, code) in invalidSources)
        {
            var source = Directory.CreateDirectory(Path.Combine(temp, "bad-" + label)).FullName;
            var file = Path.Combine(source, Manifest);
            if (text is not null) File.WriteAllText(file, text);
            var output = Path.Combine(temp, "invalid-" + label + ".ntlmod");
            var pack = NtlmodPack.Pack(source, file, output);
            Check(pack.ExitCode == 1 && !File.Exists(output) && pack.Diagnostics.Any(d => d.Code == code), "Pack/" + label + " " + pack);
        }
        Invalid("missing", Fixture("missing", ("payload", "x")), "CONT-MANIFEST-MISSING");
        Invalid("malformed", Fixture("malformed", (Manifest, "{")), "CONT-MANIFEST-JSON");
        Invalid("schema", Fixture("schema", (Manifest, invalidSources[2].Text!)), "CONT-MANIFEST-VERSION");
        Invalid("traversal", Fixture("traversal", (Manifest, valid), ("../outside", "x")), "CONT-NAME-TRAVERSAL");
        Invalid("case", Fixture("case", (Manifest, valid), (Resource, "a"), ("assets/SHARED.txt", "b")), "CONT-CASE-COLLISION");
        Invalid("missing-resource", Fixture("missing-resource", (Manifest, valid)));
        var bytes = File.ReadAllBytes(good.Path);
        var header = (int)NtlmodContainerReader.Open(good.Path).Entries.Single(e => e.RawName == Resource).LocalHeaderOffset;
        var dataOffset = header + 30 + BitConverter.ToUInt16(bytes, header + 26) + BitConverter.ToUInt16(bytes, header + 28);
        foreach (var (label, offset, code) in new[] {
            ("short-header", -1, "CONT-NOT-ZIP"), ("truncated", -2, "CONT-TRUNCATED"),
            ("payload", dataOffset, (string?)null),
            ("crc", header + 14, "CONT-CRC-MISMATCH"), ("length", header + 22, "CONT-SIZE-MISMATCH") })
        {
            // Keep the EOCD, remove the last byte of the directory and reduce its
            // declared span. The final central record now extends past that span.
            var copy = offset == -1 ? bytes[..12] : offset == -2 ? [..bytes[..^23], ..bytes[^22..]] : bytes.ToArray();
            if (offset == -2)
            {
                var size = BitConverter.ToInt32(copy, copy.Length - 10);
                BitConverter.GetBytes(size - 1).CopyTo(copy, copy.Length - 10);
            }
            if (offset >= 0) copy[offset] ^= 0x40;
            var damaged = Path.Combine(temp, label + ".ntlmod");
            File.WriteAllBytes(damaged, copy);
            Invalid(label, damaged, code);
            var destination = Path.Combine(temp, "unpack-" + label);
            var extract = NtlmodExtract.Extract(damaged, temp, destination);
            Check(extract.ExitCode == 1 && !extract.Published && !Directory.Exists(destination) && !extract.StagingCleanupFailed,
                label + "/Extract refused " + extract.ExitCode);
        }
        Check(Hash(good.Path) == good.Digest, "corruption/source-untouched");
    }

    private static void ConflictCases(Package one)
    {
        var root = Workspace("conflicts");
        void Add(string folder, string id, string resource, string? dep = null, string range = ">=1.0.0", string? conflict = null)
        {
            WriteMod(Path.Combine(root, "mods", folder), ManifestText(id, "1.0.0", resource, dep, range, conflict),
                resource, "fixture " + id);
        }
        Add("a", "a", Resource, "b", conflict: "b");
        Add("b", "b", Resource, "a");
        Add("c", "c", "missing.txt", "absent");
        Add("d", "d", "d.txt", "b", ">=2.0.0");
        File.Delete(Path.Combine(root, "mods", "c", "missing.txt"));
        var before = Snapshot(root);
        var open = NtlmodWorkspace.Open(root);
        var index = new NtlmodResourceManager(root, open).BuildIndex();
        var resolution = NtlmodDependencyResolver.Resolve(open.Mods);
        Check(open.Ok && resolution.ExitCode == 3 && resolution.Missing.ContainsKey("absent")
            && resolution.VersionMismatches.Count == 1 && resolution.Cycles.Count > 0
            && resolution.Graph!.TopologicalOrder() is null, "dependency/missing-version-and-cycle-no-order");
        var analysis = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(open.Mods, index);
        var reversed = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(open.Mods.Reverse().ToArray(), index);
        foreach (var code in new[] { "DEP-MISSING", "DEP-VERSION-MISMATCH", "DEP-CYCLE", "COEX-MANIFEST-CONFLICT",
            "COEX-RESOURCE-MISSING", "COEX-RESOURCE-CONFLICT" })
            Check(analysis.Diagnostics.Any(d => d.Code == code), "coexistence/" + code);
        Check(!analysis.Ok && analysis.Diagnostics.All(d => d.PriorityWinnerDirectory is null && d.PriorityLoserDirectory is null)
            && JsonSerializer.Serialize(analysis.Diagnostics) == JsonSerializer.Serialize(reversed.Diagnostics)
            && Snapshot(root) == before, "coexistence/stable-read-only-no-winner");
        Cli(root, "dependencies", 3, "DEP-CYCLE");
        Cli(root, "conflicts", 3, "COEX-RESOURCE-MISSING");

        var duplicateRoot = Workspace("duplicate");
        WriteMod(Path.Combine(duplicateRoot, "mods", "alias"), ManifestText(Id, one.Version, Resource), Resource, "unmanaged");
        Check(Installer.Recover(duplicateRoot).Ok, "duplicate/prepare");
        Refuse(duplicateRoot, () => Installer.Install(duplicateRoot, one.Path), "INST-TARGET-EXISTS", "duplicate/unmanaged-id");
        WriteMod(Path.Combine(duplicateRoot, "mods", "other"), ManifestText(Id, "2.0.0", Resource), Resource, "different");
        var duplicates = NtlmodWorkspace.Open(duplicateRoot);
        var evidence = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(duplicates.Mods);
        Check(duplicates.ExitCode == 3 && duplicates.Diagnostics.Any(d => d.Code == "WS-MOD-ID-DUPLICATE")
            && evidence.Diagnostics.Any(d => d.Code == "COEX-DUPLICATE-MOD-ID" && d.ModDirectories.Count == 2),
            "coexistence/duplicate-id-in-real-workspace");
    }

    private static void Legacy()
    {
        var source = Fixture("legacy", ("mod.json", """{"id":"demo.legacy","name":"Legacy","version":"1.0.0"}"""),
            ("data/file.txt", "legacy bytes"));
        var digest = Hash(source);
        var reader = NtlmodContainerReader.Open(source);
        var plan = NtlmodLegacyManifestMigrator.FromContainerFile(source);
        Check(reader.ManifestIsLegacy && reader.HasCode("CONT-LEGACY-MODJSON") && reader.Manifest == null
            && plan.IsAppliable && plan.CandidateBytes != null, "legacy/read-only-v1-and-candidate");
        var root = Workspace("legacy");
        Check(Installer.Recover(root).Ok, "legacy/prepare");
        Refuse(root, () => Installer.Install(root, source), "INST-PACKAGE-INVALID", "legacy/no-direct-install");
        var dir = Directory.CreateDirectory(Path.Combine(temp, "migrated")).FullName;
        var candidate = Path.Combine(dir, Manifest);
        var write = NtlmodLegacyManifestMigrator.WriteCandidate(plan, candidate);
        Check(write.Ok && File.ReadAllBytes(candidate).SequenceEqual(plan.CandidateBytes!)
            && NtlmodManifestReader.ReadFile(candidate).Manifest?.Id == "demo.legacy", "legacy/validated-output");
        Check(!NtlmodLegacyManifestMigrator.WriteCandidate(plan, source).Ok
            && !NtlmodLegacyManifestMigrator.WriteCandidate(plan, candidate).Ok && Hash(source) == digest
            && File.ReadAllBytes(candidate).SequenceEqual(plan.CandidateBytes!), "legacy/never-overwrite-input-or-candidate");
    }
}
'@
try {
    Write-Output "Task150 fixture root: $work"
    Set-Content -LiteralPath $project -Value $csproj -Encoding utf8
    Set-Content -LiteralPath (Join-Path $work 'Program.cs') -Value $program -Encoding utf8
    & $dotnetPath run --project $project -c Debug -- $work $dotnetPath $gui
    $runExit = $LASTEXITCODE
} finally {
    if ($Keep) { Write-Output "KEPT $work" }
    elseif ([IO.Path]::GetDirectoryName($work) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($work).StartsWith('ntl-task150-')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
exit $runExit
