// Task150 integration, workspace coordination, differential package and preparation tests.
// The PS driver builds this file in a private temporary directory with the real Builder reference.
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Neutraled.Builder;
using I = Neutraled.Builder.NtlmodWorkspaceInstaller;

static class Closure
{
    static string temp = "";
    static int checks, failures;
    const string Manifest = "ntlmod.json";

    static void Check(bool ok, string label)
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
    }

    public static int Main(string[] args)
    {
        if (args.Length > 1) return Child(args[0], args[1]);
        temp = args.Single();
        foreach (var test in new Action[] { History, Differential, Coordination, Projection, Links, Stress })
        {
            try { test(); }
            catch (Exception ex) { Check(false, test.Method.Name + " " + ex); }
        }
        Console.WriteLine($"RESULT: {(failures == 0 ? "OK" : "FAIL")} checks={checks} failures={failures} skips=0");
        return failures == 0 ? 0 : 1;
    }

    static string Dir(string name) => Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(f));
    }
    static string Snapshot(string path) => string.Join("\n", Directory.EnumerateFileSystemEntries(path, "*",
        SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(p => Path.GetRelativePath(path, p)
        + (Directory.Exists(p) ? "/" : "=" + Hash(p))));
    static NtlmodWorkspaceMetadata Metadata(string name) => new() { WorkspaceId = "probe-" + Path.GetFileName(name), DisplayName = name };
    static string Workspace(string name)
    {
        string root = Path.GetFullPath(name, temp);
        var result = NtlmodWorkspace.Create(root, Metadata(name));
        if (!result.Created || !result.Open.Ok) throw new IOException("workspace " + name);
        return root;
    }
    static string Json(string id, int v, string[] paths, string[]? needs = null) => JsonSerializer.Serialize(new
    {
        manifestVersion = 2, id, name = id, version = $"{v}.0.0",
        resources = paths.Select(path => new { path }),
        dependencies = (needs ?? []).Select(dep => new { id = dep, version = ">=1.0.0" })
    });
    static string Pack(string id, int v, string[] paths, string[]? needs = null, int large = 0)
    {
        string src = Dir($"src-{id}-{v}");
        string manifest = Path.Combine(src, Manifest);
        File.WriteAllText(manifest, Json(id, v, paths, needs));
        foreach (var rel in paths)
        {
            var p = Path.Combine(src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            if (large > 0 && rel == paths[0]) File.WriteAllBytes(p, RandomNumberGenerator.GetBytes(large));
            else File.WriteAllText(p, $"{id}@{v} {rel}");
        }
        var package = src + ".ntlmod";
        var result = NtlmodPack.Pack(src, manifest, package);
        if (!result.Ok || result.Verification?.Ok != true || result.Sha256 != Hash(package))
            throw new IOException("Pack: " + result + string.Join(",", result.Diagnostics.Select(d => d.Code)));
        return package;
    }
    static void History()
    {
        var root = Workspace("history");
        Check(!ProjectDataProbe.FromWorkspace(root).Configured, "117/no-config-no-probe");
        var dir = Dir("synthetic-game");
        var data = Path.Combine(dir, "data.win");
        var config = new NtlmodWorkspaceConfig
        {
            Environment = new() { Kind = "custom", GameRoot = dir }, DisplayName = "custom"
        };
        Check(NtlmodWorkspaceConfigService.Save(root, config).Ok, "117/store-explicit-environment");
        Check(ProjectDataProbe.FromWorkspace(root) is { Configured:true, Available:false }, "117/no-data");
        File.WriteAllText(data, "fixture");
        var chapter = Directory.CreateDirectory(Path.Combine(dir, "chapter2_windows")).FullName;
        File.WriteAllText(Path.Combine(chapter, "data.win"), "fixture-two");
        var before = Snapshot(dir);
        var probe = ProjectDataProbe.FromWorkspace(root);
        Check(probe.Available && probe.Chapters.Single().Key == "chapter2_windows"
            && probe.DataWin == data && Snapshot(dir) == before, "117/root-and-chapter-readonly");
        using (var locked = File.Open(data, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(!ProjectDataProbe.Inspect(dir).Available, "117/locked-data");
        Check(!ProjectDataProbe.Inspect(data).Available && !ProjectDataProbe.Inspect("../missing").Available
            && !ProjectDataProbe.Inspect(null, data + ":stream.win").Available, "117/invalid-paths");
        Check(ProjectDataProbe.Inspect(null, data).Available, "117/custom-data-only");
        var source = Path.Combine(dir, "input.gml");
        const string text = "var x = 1;\n";
        File.WriteAllText(source, text);
        var preview = NlsCandidatePreparation.Capture(dir, "input.gml", NlsLanguage.Gml);
        var conversion = NlsConverter.Convert(NlsConversionRequest.FromSource("input.gml", NlsLanguage.Gml,
            NlsConversionTarget.Lua, text));
        var plan = NlsWritebackPlanner.Plan(preview.Source, conversion);
        var candidate = preview.Prepare(plan);
        Check(candidate.Code == "NLS-PREVIEW-READY" && Hash(candidate.CandidatePath!) == plan.OutputSha256Hex
            && File.ReadAllText(source) == text, "134/preview-only " + candidate.Code);
        if (candidate.CandidatePath is string output)
        {
            var parent = Path.GetDirectoryName(output)!;
            if (Path.GetDirectoryName(parent) != Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                || !Path.GetFileName(parent).StartsWith("ntl-nls-preview-")) throw new IOException("preview escaped");
            File.Delete(output);
            Directory.Delete(parent, false);
        }
        Check(preview.Prepare(null).CandidatePath == null, "134/invalid-plan");
        File.WriteAllText(source, text.Replace("1", "2"));
        Check(preview.Prepare(plan).Code == "NLS-PREVIEW-STALE", "134/stale-bytes");
        File.Move(source, source + ".bak");
        File.WriteAllText(source, text);
        Check(preview.Prepare(plan).Code == "NLS-PREVIEW-STALE", "134/replaced-identical-source");
        bool denied = false;
        try { NlsCandidatePreparation.Capture(dir, "../input.gml", NlsLanguage.Gml); }
        catch (InvalidDataException) { denied = true; }
        Check(denied, "134/traversal");
    }

    static byte[] Fixture(string[] names, string? declaration = null, bool ratio = false)
    {
        using var raw = new MemoryStream();
        using (var zip = new ZipArchive(raw, ZipArchiveMode.Create, true, new UTF8Encoding(false, true)))
        {
            void Add(string name, byte[] value)
            {
                var entry = zip.CreateEntry(name, ratio ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                entry.ExternalAttributes = 0;
                using var w = entry.Open();
                w.Write(value);
            }
            Add(Manifest, Encoding.UTF8.GetBytes(Json("diff", 1, declaration == null ? [] : [declaration])));
            foreach (var name in names) Add(name, name.EndsWith('/') ? [] : ratio ? new byte[131072] : [9, 8, 7]);
        }
        return raw.ToArray();
    }

    static void Differential()
    {
        var root = Workspace("diff");
        var package = Path.Combine(temp, "bad.ntlmod");
        var dest = Path.Combine(temp, "bad-unpacked");
        var first = I.Recover(root);
        if (!first.Ok) throw new IOException("initialize transaction directories");
        var before = Snapshot(root);
        void Reject(string name, byte[] bytes, bool structural = true)
        {
            File.WriteAllBytes(package, bytes);
            var read = NtlmodContainerReader.Open(package);
            var index = NtlmodResourceIndex.Build(read);
            var integrity = NtlmodIntegrity.BuildFromPath(package);
            var extract = NtlmodExtract.Extract(package, temp, dest);
            var check = I.Check(root, package);
            var install = I.Install(root, package);
            Console.WriteLine($"DIFF {name} reader={read.ExitCode} indexUsable={index.IsUsable} digest={integrity.Ok} " +
                $"extract={extract.ExitCode} preflight={check.ExitCode} install={install.ExitCode} " +
                string.Join(",", read.Diagnostics.Select(d => d.Code)));
            Check((!structural || (!read.Ok && !index.IsUsable && !integrity.Ok))
                && !extract.Ok && !extract.Published && !Directory.Exists(dest)
                && !check.Allowed && !install.Ok && !install.Changed && Snapshot(root) == before, "diff/" + name);
        }
        foreach (var bad in new[] { "a.", "a ", "nul.txt", "aux.bin", "a:b", "x\u0001.txt", "z\0x", "../escape" })
            Reject("bad-" + Convert.ToHexString(Encoding.UTF8.GetBytes(bad)), Fixture([bad]));
        Reject("file-dir", Fixture(["a", "a/"]));
        Reject("case", Fixture(["A", "a"]));
        Reject("parent", Fixture(["a", "a/b"]));
        Reject("parent-inverse", Fixture(["A/b", "a"]));
        Reject("declared-directory", Fixture(["x/", "x/y"], "x"), false);
        Reject("declared-implicit-directory", Fixture(["x/y"], "x"), false);
        Reject("missing", Fixture(["y"], "x"), false);
        var good = Fixture(["payload"], "payload");
        Reject("truncated", good[..^4]);
        var reader = NtlmodContainerReader.Open(new MemoryStream(good));
        int local = checked((int)reader.Entries.Single(e => e.RawName == "payload").LocalHeaderOffset);
        int central = good.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        var badUtf = good.ToArray();
        badUtf[central + 46] = badUtf[local + 30] = 0xff;
        Reject("utf8", badUtf);
        var badCrc = good.ToArray();
        badCrc[local + 37] ^= 2;
        Reject("crc", badCrc, false);
        Check(!NtlmodIntegrity.BuildFromPath(package).Ok, "diff/crc-integrity");
        var length = good.ToArray();
        length[local + 22] ^= 4;
        Reject("length", length);
        var huge = good.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(central + 24), 67108865);
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(local + 22), 67108865);
        Reject("over-entry-limit", huge);
        var zip64 = good.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(zip64.AsSpan(central + 24), uint.MaxValue);
        Reject("zip64-sentinel", zip64);
        Reject("count", Fixture(Enumerable.Range(0, 4096).Select(n => "a" + n).ToArray()));
        Reject("ratio", Fixture(["zeros"], "zeros", true));
        var valid = Pack("replace", 1, ["assets/a.bin"]);
        var old = Hash(valid);
        Check(I.Check(root, valid).Allowed && Hash(valid) == old, "diff/good-preflight");
        File.WriteAllBytes(valid, badCrc);
        Check(!I.Install(root, valid).Ok && Snapshot(root) == before, "diff/preflight-cannot-authorize-replacement");
    }

    static int Child(string root, string mode)
    {
        var rm = new NtlmodResourceManager(root, NtlmodWorkspace.Open(root));
        var snapshot = rm.BuildIndex();
        void Signal(string _)
        {
            Console.WriteLine("READY");
            Console.Out.Flush();
            if (Console.ReadLine() != "GO") throw new IOException("missing resume");
        }
        if (mode == "hold")
        {
            var hook = typeof(NtlmodResourceManager).GetProperty("OnBeforePublish",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            hook.SetValue(null, (Action<string>)Signal);
            return rm.AddFile("draft", "edited.bin", [1, 2, 3]).Ok ? 0 : 11;
        }
        Signal("");
        return snapshot.Find("mods/newmod/x") == null && rm.Refresh().Find("mods/newmod/x") != null
            && rm.DeleteFile("newmod", "x").HasCode("RES-INSTALLER-MANAGED") ? 0 : 12;
    }

    static void WithChild(string root, string mode, Action work)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(Closure).Assembly.Location, root, mode }
        };
        using var child = Process.Start(psi)!;
        try
        {
            if (child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult() != "READY")
                throw new Exception("child not ready");
            work();
            child.StandardInput.WriteLine("GO");
            child.StandardInput.Close();
            Check(child.WaitForExit(45000) && child.ExitCode == 0, "coord/" + mode + "-child");
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
    }
    static void Coordination()
    {
        var root = Workspace("coord");
        var draft = Directory.CreateDirectory(Path.Combine(root, "mods", "draft")).FullName;
        File.WriteAllText(Path.Combine(draft, Manifest), Json("draft", 1, []));
        var rm = new NtlmodResourceManager(root);
        var pkg = Pack("newmod", 1, ["x"]);
        var cfg = new NtlmodWorkspaceConfig { DisplayName = "saved" };
        var metadata = Metadata("coord");
        metadata.DisplayName = "migrated";
        WithChild(root, "hold", () =>
        {
            var tree = Snapshot(root);
            Check(I.Install(root + Path.DirectorySeparatorChar, pkg).Diagnostics.Any(d => d.Code == "INST-BUSY"),
                "coord/installer-busy");
            Check(!NtlmodWorkspaceConfigService.Save(root, cfg).Ok, "coord/config-busy");
            Check(!NtlmodMigrationWriter.Write(root, metadata, true).Ok, "coord/migration-busy");
            Check(!rm.AddFile("draft", "other.txt", [1]).Ok && rm.LoadOrRebuild().ErrorCount > 0,
                "coord/edit-and-cache-busy");
            Check(NtlmodWorkspace.Open(root).ExitCode == 3 && !I.Check(root, pkg).Ok
                && Snapshot(root) == tree, "coord/no-dirty-read-or-write");
        });
        Check(rm.MoveFile("draft", "edited.bin", "a.bin").Ok
            && rm.ReplaceFile("draft", "a.bin", [3]).Ok && rm.DeleteFile("draft", "a.bin").Ok,
            "coord/draft-edit");
        Check(NtlmodWorkspaceConfigService.Save(root, cfg).Ok &&
            NtlmodWorkspaceConfigService.Load(root).Config?.DisplayName == "saved", "coord/config-after");
        Check(NtlmodMigrationWriter.Write(root, metadata, true).Ok &&
            NtlmodWorkspace.Open(root).Metadata?.DisplayName == "migrated", "coord/migration-after");
        WithChild(root, "refresh", () => Check(I.Install(root, pkg).Changed, "coord/parent-install"));
        var baseline = Snapshot(root);
        var blocked = new[] { rm.AddFile("newmod", "new.txt", [0]), rm.DeleteFile("newmod", "x"),
            rm.ReplaceFile("newmod", "x", [5]), rm.MoveFile("newmod", "x", "bad.txt") };
        Check(blocked.All(b => !b.Ok && b.HasCode("RES-INSTALLER-MANAGED")) && Snapshot(root) == baseline,
            "coord/managed-read-only");
        string managed = Path.Combine(root, "mods", "newmod");
        Check(!NtlmodExtract.Extract(pkg, temp, Path.Combine(managed, "escape")).Ok
            && !NtlmodPack.Pack(draft, Path.Combine(draft, Manifest), Path.Combine(managed, "out.ntlmod")).Ok
            && !NtlmodWorkspaceConfigService.Save(managed, cfg).Ok
            && !NtlmodMigrationWriter.Write(managed, metadata).Ok
            && Snapshot(root) == baseline, "coord/no-import-bypass");
        // A valid nested layout must not give the child installer authority over its parent.
        var child = Workspace("nested");
        var nested = Path.Combine(managed, "nested");
        Directory.Move(child, nested);
        var nestedBaseline = Snapshot(root);
        Check(!I.Recover(nested).Ok && !I.Install(nested, pkg).Ok && !I.Check(nested, pkg).Ok
            && !I.Installed(nested).Ok && Snapshot(root) == nestedBaseline, "coord/nested-installer-refused");
        Directory.Move(nested, child);
        File.AppendAllText(Path.Combine(managed, "x"), "changed");
        Check(!I.Installed(root).Ok && !I.Uninstall(root, "newmod").Ok && File.Exists(Path.Combine(managed, "x")),
            "coord/external-edit-not-adopted");
    }
    static void Projection()
    {
        var root = Workspace("projection");
        var rm = new NtlmodResourceManager(root, NtlmodWorkspace.Open(root));
        var empty = rm.BuildIndex();
        var v1 = Pack("projected", 1, ["gone.txt"]);
        var v2 = Pack("projected", 2, ["shared.txt"]);
        var v3 = Pack("projected", 3, ["available.txt"]);
        var other = Pack("other", 1, ["shared.txt"]);
        var dependency = Pack("missingdep", 1, ["dependency.txt"], ["absent"]);
        var before = Snapshot(root);
        var missing = I.Check(root, dependency);
        Check(missing.Allowed && !missing.DependenciesSatisfied && !missing.CanActivate
            && missing.LoadOrder.Count == 0 && Snapshot(root) == before, "projection/dependency-blocks-activation-only");
        Check(I.Install(root, v1).Ok && I.Install(root, other).Ok && I.Installed(root).CanActivate,
            "projection/current-healthy");
        Check(empty.Count == 0 && rm.Refresh().Find("mods/projected/gone.txt") != null, "projection/refresh-after-install");
        var snapshot = Snapshot(root);
        var candidate = I.Check(root, v2, "projected");
        Check(candidate.Allowed && !candidate.CanActivate && candidate.Introduced.Any(d => d.Code == "COEX-RESOURCE-CONFLICT")
            && candidate.Conflicts.All(d => d.Code != "COEX-RESOURCE-MISSING" && d.PriorityWinnerDirectory == null)
            && Snapshot(root) == snapshot, "projection/candidate-new-conflict");
        var updated = I.Update(root, "projected", v2);
        Check(updated.Changed && updated.Conflicts.Any(c => c.Code == "COEX-RESOURCE-CONFLICT")
            && !I.Installed(root).CanActivate, "projection/stored-but-not-active");
        Check(rm.Refresh().Find("mods/projected/gone.txt") == null && rm.Index.Find("mods/projected/shared.txt") != null,
            "projection/old-records-disappear");
        var resolved = I.Check(root, v3, "projected");
        Check(resolved.CanActivate && resolved.Resolved.Any(d => d.Code == "COEX-RESOURCE-CONFLICT")
            && resolved.Conflicts.Count == 0, "projection/conflict-resolved-by-candidate");
        var hook = typeof(I).GetField("FaultInjectionHook", BindingFlags.Static | BindingFlags.NonPublic)!;
        hook.SetValue(null, (Action<string>)(point =>
        {
            if (point == "before-commit-replace") throw new IOException("fixture");
        }));
        try
        {
            var rolled = I.Update(root, "projected", v3);
            Check(!rolled.Ok && rolled.Recovered && !rolled.Changed && rm.Refresh().Find("mods/projected/shared.txt") != null
                && rm.Index.Find("mods/projected/available.txt") == null, "projection/restore-old-index");
        }
        finally { hook.SetValue(null, null); }
        Check(I.Update(root, "projected", v3).Ok && I.Installed(root).CanActivate, "projection/actual-repair");
        rm.LoadOrRebuild();
        File.WriteAllText(rm.IndexFilePath, "corrupt");
        Check(rm.LoadOrRebuild().Find("mods/projected/available.txt") != null
            && File.ReadAllText(rm.IndexFilePath) != "corrupt", "projection/rebuild-derived-index");
        Check(I.Uninstall(root, "projected").Ok && rm.Refresh().Find("mods/projected/available.txt") == null
            && I.Installed(root, "other").Managed.Single().Verified, "projection/uninstall-invalidates");
        var pending = Path.Combine(root, ".ntl", "installer", "transactions", "unrecognized");
        File.WriteAllText(pending, "foreign");
        var state = Snapshot(root);
        Check(I.Check(root, v1).RecoveryRequired && !I.Installed(root).CanActivate && Snapshot(root) == state,
            "projection/no-recover-on-read");
    }
    static void Junction(string path, string to, Action test)
    {
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "/d", "/c", "mklink", "/J", path, to } };
        using var child = Process.Start(psi)!;
        child.WaitForExit();
        if (child.ExitCode != 0 || !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"junction unavailable, mklink exit={child.ExitCode}");
        try { test(); }
        finally { Directory.Delete(path, false); }
    }
    static void Links()
    {
        var parent = Dir("linked");
        var root = Workspace("linked/ws");
        var pkg = Pack("linkpack", 1, ["assets/x"]);
        string original = Snapshot(root);
        var link = Path.Combine(temp, "junction");
        Junction(link, parent, () =>
        {
            var alias = Path.Combine(link, "ws");
            Check(!NtlmodWorkspace.Open(alias).Ok && !I.Install(alias, pkg).Ok &&
                !NtlmodWorkspaceConfigService.Save(alias, new()).Ok && Snapshot(root) == original, "links/workspace-parent");
            Check(!NtlmodExtract.Extract(pkg, temp, Path.Combine(link, "ws", "unsafe")).Ok
                && Snapshot(root) == original, "links/extract-parent");
            var internalLink = Path.Combine(root, "mods", "nested");
            Junction(internalLink, Path.Combine(temp, "src-linkpack-1"), () =>
            {
                var target = Path.Combine(alias, "mods", "nested");
                Check(!NtlmodPack.Pack(target, Path.Combine(target, Manifest), Path.Combine(temp, "forbidden.ntlmod")).Ok,
                    "links/nested-source");
                Check(new NtlmodResourceManager(root).BuildIndex().ErrorCount > 0, "links/resource-manager-reparse");
            });
        });
        Check(Snapshot(root) == original, "links/no-external-writes");
    }

    static void Stress()
    {
        var root = Workspace("stress");
        using var process = Process.GetCurrentProcess();
        int handles = process.HandleCount;
        var clock = Stopwatch.StartNew();
        long packageBytes = 0;
        var paths = Enumerable.Range(0, 512).Select(i => $"batch/item{i}.bin").ToArray();
        var large = Pack("bulk", 1, paths, large: 8 * 1024 * 1024);
        packageBytes += new FileInfo(large).Length;
        var read = NtlmodContainerReader.Open(large);
        var indexed = NtlmodResourceIndex.Build(read);
        var integrity = NtlmodIntegrity.BuildFromPath(large);
        var output = Path.Combine(temp, "bulk-unpack");
        var extracted = NtlmodExtract.Extract(large, temp, output);
        Check(indexed.IsUsable && indexed.FileCount == 513 && integrity.Ok && extracted.Ok
            && Snapshot(output) == Snapshot(Path.Combine(temp, "src-bulk-1")), "stress/pack-reader-index-integrity-extract");
        var result = I.Install(root, large);
        Check(result.Changed && result.Ok && Snapshot(output) == Snapshot(Path.Combine(root, "mods", "bulk")),
            "stress/installed-bytes-match " + string.Join(",", result.Diagnostics.Select(d => d.Code)));
        const int count = 32;
        var names = Enumerable.Range(0, count).Select(i => "lib" + i).ToArray();
        for (int i = 0; i < count; i++)
        {
            string name = names[i];
            string[] needs = i == 0 ? [] : i == count - 1 ? names[..i] : [names[i - 1]];
            string pkg = Pack(name, 1, [name + ".bin"], needs);
            packageBytes += new FileInfo(pkg).Length;
            if (!I.Install(root, pkg).Ok) throw new Exception("install " + name);
        }
        var rm = new NtlmodResourceManager(root);
        var all = rm.LoadOrRebuild();
        var status = I.Installed(root);
        Check(status.CanActivate && status.LoadOrder.Count == count + 1 && status.Managed.All(m => m.Verified)
            && status.LoadOrder.Where(n => n.StartsWith("lib", StringComparison.Ordinal)).SequenceEqual(names)
            && all.FileCount == 513 + 2 * count, "stress/wide-and-deep-dependencies");
        var cycle = Pack("lib0", 2, ["lib0.bin"], [names[^1]]);
        var proposal = I.Check(root, cycle, "lib0");
        Check(proposal.Allowed && !proposal.CanActivate && proposal.LoadOrder.Count == 0 &&
            proposal.Conflicts.Any(c => c.Code.Contains("CYCLE")), "stress/cycle-refused-for-activation");
        for (int v = 2; v <= 9; v++)
        {
            var next = Pack("bulk", v, ["v" + v + ".bin"]);
            packageBytes += new FileInfo(next).Length;
            if (!I.Update(root, "bulk", next).Changed || rm.Refresh().Find($"mods/bulk/v{v}.bin") == null)
                throw new Exception("update " + v);
            File.WriteAllText(rm.IndexFilePath, "not-json");
            if (rm.LoadOrRebuild().FileCount != 2 * (count + 1)) throw new Exception("stale cache");
        }
        foreach (var name in names.Reverse().Append("bulk"))
            if (!I.Uninstall(root, name).Changed) throw new Exception("uninstall " + name);
        for (int i = 0; i < 12; i++)
            if (I.Recover(root) is not { Ok: true, Recovered: false, Changed: false }) throw new Exception("recovery");
        int residual = Directory.EnumerateFileSystemEntries(Path.Combine(root, ".ntl", "installer", "transactions")).Count();
        Check(rm.Refresh().Count == 0 && residual == 0 && I.Installed(root).Managed.Count == 0, "stress/empty-final-state");
        using (File.Open(large, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (File.Open(Path.Combine(root, ".ntl", "installer", "workspace.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(true, "stress/exclusive-reopen-after-release");
        process.Refresh();
        Console.WriteLine($"METRIC P3 elapsedMs={clock.ElapsedMilliseconds} peakBytes={process.PeakWorkingSet64} " +
            $"handlesBefore={handles} handlesAfter={process.HandleCount} mods={count + 1} initialFiles={all.FileCount} " +
            $"declared={all.DeclaredCount} indexRecords={all.Count} bulkPackageBytes={new FileInfo(large).Length} " +
            $"installedPackageBytes={packageBytes} updates=8 recoveries=12 remainingTransactions={residual}");
    }
}
