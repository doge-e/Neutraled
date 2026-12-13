// Isolated tests. All inputs are packed by NtlmodPack and installed into temporary Workspaces.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Neutraled.Builder;

internal static class RuntimeSuite
{
    private const RuntimeCapability All = RuntimeApi.Supported;
    private const string Formula = SourceFingerprintFormulas.DomainKeyTextSha256;
    private const string Version = "1.0.0", Script = "scripts/start.gml", UnitFile = "units/gml.json";
    private const string ProgramText = "var x = 1;";
    private const string UnitId = "builder.source:gml";
    private static int checks, failures;
    private static string root = "";

    private static int Main(string[] args)
    {
        root = Directory.CreateDirectory(Path.Combine(args.Single(), "fixtures")).FullName;
        foreach (var test in new Action[] { Api, Lifecycle, Failures, Permissions, Languages, Installation, Events, Stress })
        {
            try { test(); }
            catch (Exception ex) { Check(false, test.Method.Name + " exception " + ex); }
        }
        Console.WriteLine($"RESULT: {(failures == 0 ? "OK" : "FAIL")} checks={checks} failures={failures} skips=0");
        return failures == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string name)
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
    }

    private static T Good<T>(RuntimeResult<T> result)
    {
        if (!result.Ok) throw new InvalidOperationException(JsonSerializer.Serialize(result.Error));
        return result.Value!;
    }

    private static void Error<T>(RuntimeResult<T> result, string code, string name) =>
        Check(!result.Ok && result.Error?.Code == code, name + " " + JsonSerializer.Serialize(result.Error));

    private static string Workspace()
    {
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var created = NtlmodWorkspace.Create(path, new() { WorkspaceId = "rt", DisplayName = "Host fixtures" });
        if (!created.Created || !created.Open.Ok) throw new InvalidOperationException("workspace creation failed");
        return path;
    }

    private sealed record Asset(string Path, string Kind, string Content);
    private static string Pack(string id, Asset[] resources, string[]? dependencies = null, string version = Version,
        string requirement = ">=1.0.0", object? compatibility = null, object? environment = null)
    {
        var src = Directory.CreateDirectory(Path.Combine(root, "source-" + Guid.NewGuid().ToString("N"))).FullName;
        var manifest = new Dictionary<string, object>
        {
            ["manifestVersion"] = 2, ["id"] = id, ["name"] = id, ["version"] = version,
            ["resources"] = resources.Select(r => new { path = r.Path, kind = r.Kind }),
            ["dependencies"] = (dependencies ?? []).Select(d => new { id = d, version = requirement })
        };
        if (compatibility != null) manifest["compatibility"] = compatibility;
        if (environment != null) manifest["environment"] = environment;
        var json = Path.Combine(src, "ntlmod.json");
        File.WriteAllText(json, JsonSerializer.Serialize(manifest));
        foreach (var resource in resources)
        {
            var path = Path.Combine(src, resource.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, resource.Content);
        }
        var archive = src + ".ntlmod";
        var packed = NtlmodPack.Pack(src, json, archive);
        if (!packed.Ok || packed.Verification?.Ok != true || !NtlmodIntegrity.BuildFromPath(archive).Ok)
            throw new InvalidOperationException("pack " + JsonSerializer.Serialize(packed.Diagnostics));
        return archive;
    }

    private static void Install(string workspace, string archive)
    {
        var result = NtlmodWorkspaceInstaller.Install(workspace, archive);
        if (!result.Ok || !result.Changed)
            throw new InvalidOperationException("install " + JsonSerializer.Serialize(result.Diagnostics));
    }

    private static string Single(Asset[]? resources = null)
    {
        var ws = Workspace();
        Install(ws, Pack("one", resources ?? [new(Script, ResourceKinds.Script, ProgramText)]));
        return ws;
    }

    private sealed class Module : IRuntimeModule
    {
        public RuntimeModContext Context { get; private set; } = null!;
        public Action<RuntimeModContext>? Init;
        public Action? OnActivate;
        public Action? OnStop;
        public int Starts, Activations, Stops;
        public void Initialize(RuntimeModContext context) { Starts++; Context = context; Init?.Invoke(context); }
        public void Activate() { Activations++; OnActivate?.Invoke(); }
        public void Stop() { Stops++; OnStop?.Invoke(); }
    }

    private static Module Register(RuntimeHost host, string id = "one", RuntimeCapability requested = All,
        RuntimeCapability granted = All, RuntimeLanguageBinding[]? units = null, string api = "^1.0.0",
        string version = Version)
    {
        var module = new Module();
        Good(host.Register(new(id, version, api, requested, module, units), granted));
        return module;
    }

    private static void Start(RuntimeHost host)
    {
        Good(host.Initialize());
        Good(host.Activate());
    }

    private static void Api()
    {
        Check(RuntimeApi.Current == Paths.ApiVersion(), "api/reuse-host-api");
        Check(RuntimeApi.Check(">=1.0.0 <2.0.0").Ok, "api/semver-range");
        Error(RuntimeApi.Check(">=99.0.0"), "RT-API-INCOMPATIBLE", "api/unsupported");
        Error(RuntimeApi.Check(null), "RT-API-UNKNOWN", "api/required");
        Error(RuntimeApi.Check("1.x-invalid"), "RT-API-UNKNOWN", "api/unknown");
        Check(RuntimeApi.CheckLegacy("1", "1.1.0").Ok && RuntimeApi.CheckLegacy("1.0", "1.1.0").Ok,
            "api/legacy-major-explicit-input");
        Error(RuntimeApi.CheckLegacy("2", "1.1.0"), "RT-API-INCOMPATIBLE", "api/legacy-reject");
        Error(RuntimeApi.CheckLegacy("1.0", null), "RT-API-UNKNOWN", "api/no-game-inference");
        var ws = Single();
        using var host = new RuntimeHost(ws);
        Error(host.Register(new("../../bad", Version, "*")), "RT-REGISTRATION-INVALID", "api/unsafe-id");
        Error(host.Register(new("one", Version, "*", (RuntimeCapability)1024)), "RT-REGISTRATION-INVALID", "api/unknown-capability");
        Register(host, api: ">=9.0.0");
        var bad = host.Initialize();
        Check(bad.Error is { Fatal: true, Code: "RT-API-INCOMPATIBLE", ModId: "one", Stage: "api" }
            && host.State == RuntimeState.Faulted, "api/incompatible-refuses-load " + bad.Error);
        using var unbound = new RuntimeHost(ws);
        Register(unbound, api: "");
        Error(unbound.Initialize(), "RT-API-UNKNOWN", "api/empty-bound-requirement");
    }

    private static void Lifecycle()
    {
        var ws = Workspace();
        Install(ws, Pack("base", [new(Script, "script", ProgramText)]));
        Install(ws, Pack("extension", [new("data/extension.txt", "text", "extension")], ["base"]));
        var installed = NtlmodWorkspaceInstaller.Installed(ws);
        Check(installed.CanActivate && installed.LoadOrder.SequenceEqual(["base", "extension"]),
            "lifecycle/dependency-first-installation-order");
        using var host = new RuntimeHost(ws);
        Check(host.Session.GameChapter == null && host.Session.HostApi == Paths.ApiVersion() &&
            host.Session.ProductVersion == Paths.ProductVersion() && host.State == RuntimeState.Created,
            "lifecycle/no-synthetic-game-state");
        Error(host.Activate(), "RT-STATE", "lifecycle/no-early-activation");
        var log = new List<string>();
        var ext = Register(host, "extension");
        var dep = Register(host, "base");
        foreach (var m in new[] { ext, dep })
        {
            m.Init = c => log.Add($"{c.ModId}/{c.State}/{host.State}");
            m.OnActivate = () => log.Add(m.Context.ModId + "/active");
            m.OnStop = () => log.Add(m.Context.ModId + "/" + m.Context.State);
        }
        Error(host.Register(new("base", Version, "*")), "RT-REGISTRATION-DUPLICATE", "lifecycle/duplicate-id");
        Error(host.Register(new("third", Version, "*", Module: dep)), "RT-REGISTRATION-DUPLICATE", "lifecycle/no-shared-module-instance");
        var ready = Good(host.Initialize());
        Check(ready == new RuntimeTransition(2, 0) && host.State == RuntimeState.Initialized &&
            log.SequenceEqual(["base/Initializing/Initializing", "extension/Initializing/Initializing"]),
            "lifecycle/ordered-init " + string.Join(",", log));
        Check(Good(host.Query()).All(x => x.State == RuntimeState.Initialized && x.ManifestVersion == 2 && x.Version == Version),
            "lifecycle/query-version-axes");
        Error(host.Initialize(), "RT-STATE", "lifecycle/reinitialize-rejected");
        Error(host.Register(new("more", Version, "*")), "RT-STATE", "lifecycle/register-after-init");
        Check(Good(host.Activate()) == new RuntimeTransition(2, 0) && host.State == RuntimeState.Active &&
            log.TakeLast(2).SequenceEqual(["base/active", "extension/active"]), "lifecycle/activate");
        Error(host.Activate(), "RT-STATE", "lifecycle/duplicate-activation");
        Error(host.Deactivate("base"), "RT-DEPENDENTS-ACTIVE", "lifecycle/required-by-active-dependent");
        Check(Good(host.Stop()) == new RuntimeTransition(2, 0) && host.State == RuntimeState.Stopped &&
            log.TakeLast(2).SequenceEqual(["extension/Stopping", "base/Stopping"]), "lifecycle/reverse-cleanup");
        Error(host.Stop(), "RT-STATE", "lifecycle/no-second-stop");
        Error(host.Activate(), "RT-STATE", "lifecycle/no-reuse");
        Error(dep.Context.Read("base", Script), "RT-STATE", "lifecycle/context-revoked");
        using var another = new RuntimeHost(ws);
        Check(another.Session.Id != host.Session.Id && Good(another.Query()).Count == 0, "lifecycle/new-session");
    }

    private static void Failures()
    {
        var ws = Workspace();
        Install(ws, Pack("independent", []));
        Install(ws, Pack("parent", []));
        Install(ws, Pack("child", [], ["parent"]));
        foreach (bool failInit in new[] { true, false })
        {
            using var host = new RuntimeHost(ws);
            var good = Register(host, "independent");
            var parent = Register(host, "parent");
            var child = Register(host, "child");
            int leaked = 0;
            parent.Init = c =>
            {
                Good(c.Subscribe(RuntimeEventId.Pulse, _ => leaked++));
                if (failInit) throw new IOException("private sensitive /path");
            };
            parent.OnActivate = () => throw new IOException("private sensitive /other");
            var init = Good(host.Initialize());
            var result = Good(host.Activate());
            Check(init.Faulted == (failInit ? 2 : 0) && result == new RuntimeTransition(1, 2)
                && good.Context.State == RuntimeState.Active && parent.Stops == 1
                && child.Starts == (failInit ? 0 : 1) && child.Activations == 0, "isolation/partial-failure " + failInit);
            Check(host.Diagnostics.Any(d => d.Code == (failInit ? "RT-INITIALIZATION-FAILED" : "RT-ACTIVATION-FAILED")
                    && !d.Fatal && d.ModId == "parent" && d.ExceptionType == "IOException")
                && host.Diagnostics.Any(d => d.Code == "RT-DEPENDENCY-FAILED" && d.ModId == "child")
                && !JsonSerializer.Serialize(host.Diagnostics).Contains("private"), "isolation/sanitized-diagnostics " + failInit);
            Check(Good(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(1))).Delivered == 0 && leaked == 0
                && !parent.Context.Allows(All), "isolation/failed-owner-revocation " + failInit);
            Good(host.Stop());
            Check(good.Stops == 1 && child.Stops == (failInit ? 0 : 1) && parent.Stops == 1,
                "isolation/cleanup-called-once " + failInit);
        }
        using var broken = new RuntimeHost(Single());
        var only = Register(broken);
        only.Init = _ => throw new InvalidOperationException();
        var resultAll = broken.Initialize();
        Check(resultAll.Error is { Code: "RT-NO-HEALTHY-MODULES", Fatal: true } &&
              broken.State == RuntimeState.Faulted && only.Stops == 1, "isolation/no-startable-modules");
        using var cleanup = new RuntimeHost(Single());
        var owner = Register(cleanup);
        owner.OnStop = () => throw new IOException();
        Start(cleanup);
        var stopped = cleanup.Stop();
        Check(stopped.Error is { Code: "RT-SHUTDOWN-FAILED", Fatal: true } && stopped.Value?.Faulted == 1 &&
            cleanup.State == RuntimeState.Faulted &&
            cleanup.Diagnostics.Any(d => d.Code == "RT-CLEANUP-FAILED") && !owner.Context.Allows(All),
            "isolation/cleanup-fault-reported-and-revoked");
    }

    private static void Permissions()
    {
        var ws = Single();
        using (var denied = new RuntimeHost(ws))
        {
            var module = new Module();
            Good(denied.Register(new("one", Version, "*", All, module)));
            Start(denied);
            var c = module.Context;
            Check(!c.Allows(RuntimeCapability.ReadResources) && !c.Allows(RuntimeCapability.None), "security/default-deny");
            Error(c.Read("one", Script), "RT-PERMISSION-DENIED", "security/unauthorized-resource");
            Error(c.Execute(UnitId), "RT-PERMISSION-DENIED", "security/unauthorized-service");
            Error(c.Subscribe(RuntimeEventId.Pulse, _ => { }), "RT-PERMISSION-DENIED", "security/unauthorized-subscription");
        }
        using (var restricted = new RuntimeHost(ws, 2))
        {
            var m = Register(restricted, requested: RuntimeCapability.ReadResources);
            Start(restricted);
            Check(!m.Context.Allows(RuntimeCapability.ReadUnits) && m.Context.Allows(RuntimeCapability.ReadResources),
                "security/requested-intersection");
            Error(m.Context.Read("one", Script), "RT-RESOURCE-LIMIT", "security/read-limit");
        }

        Install(ws, Pack("two", [new("private.txt", "text", "secret")]));
        using var host = new RuntimeHost(ws);
        var own = Register(host);
        Register(host, "two");
        Start(host);
        var context = own.Context;
        var identity = new ResourceIdentity(ResourceKinds.Script, Script, ResourceSources.ForMod("one"));
        var foreign = new ResourceIdentity(ResourceKinds.Script, Script, ResourceSources.ForMod("two"));
        var meta = Good(context.Describe(identity));
        Check(meta.ModId == "one" && meta.Kind == "script" && meta.Path == Script && meta.Length == ProgramText.Length &&
            meta.Sha256 == Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ProgramText))), "resource/verified-metadata");
        Check(Encoding.UTF8.GetString(Good(context.Read(identity))) == ProgramText, "resource/read-by-identity");
        Check(Encoding.UTF8.GetString(Good(context.Read("one", Script, "script"))) == ProgramText, "resource/read-by-path");
        Error(context.Describe(foreign), "RT-PERMISSION-DENIED", "resource/foreign-metadata");
        Error(context.Read("two", "private.txt"), "RT-PERMISSION-DENIED", "resource/foreign-read");
        Error(context.Read(foreign), "RT-PERMISSION-DENIED", "resource/foreign-identity");
        Error(context.Read("one", Script, "object"), "RT-RESOURCE-TYPE", "resource/type-mismatch");
        Error(context.Read("one", "ntlmod.json"), "RT-RESOURCE-MISSING", "resource/undeclared-manifest");
        foreach (string path in new[] { "../two/private.txt", "/root", "a/b/../target", "C:/temp", "a:stream", @"\\server\share", "NUL.txt" })
            Error(context.Read("one", path), "RT-RESOURCE-PATH", "resource/invalid-path " + path);

        var file = Path.Combine(ws, "mods", "one", Script);
        using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Error(context.Read(identity), "RT-RESOURCE-UNREADABLE", "resource/locked");
        var receipt = Path.Combine(ws, ".ntl/installer/receipts/one.json");
        var receiptBytes = File.ReadAllBytes(receipt);
        File.AppendAllText(receipt, " ");
        Error(context.Read(identity), "RT-INSTALLATION-CHANGED", "resource/replaced-receipt");
        File.WriteAllBytes(receipt, receiptBytes);
        File.WriteAllText(file, ProgramText.Replace('1', '2'));
        Error(context.Read(identity), "RT-RESOURCE-CHANGED", "resource/equal-length-tamper");
        File.Delete(file);
        Error(context.Read(identity), "RT-RESOURCE-MISSING", "resource/removed");
        var parent = Path.GetDirectoryName(file)!;
        Directory.Delete(parent);
        var foreignDir = Directory.CreateDirectory(Path.Combine(ws, "external")).FullName;
        var external = Path.Combine(foreignDir, Path.GetFileName(file));
        File.WriteAllText(external, ProgramText);
        // The target has precisely the expected bytes. Path policy still rejects it.
        var proc = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = ws };
        foreach (var arg in new[] { "/d", "/c", "mklink", "/J", @"mods\one\scripts", "external" })
            proc.ArgumentList.Add(arg);
        using var junction = Process.Start(proc)!;
        junction.WaitForExit();
        if (junction.ExitCode != 0 || !File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("temporary junction setup failed");
        try
        {
            Error(context.Read(identity), "RT-RESOURCE-PATH", "resource/reparse-identical-bytes");
            Check(File.ReadAllText(external) == ProgramText, "resource/external-unchanged");
        }
        finally { Directory.Delete(parent, false); }
        Directory.CreateDirectory(parent);
        File.WriteAllText(file, ProgramText);
        var mark = Path.Combine(ws, ".ntl/installer/transactions/unknown");
        File.WriteAllText(mark, "keep");
        Error(context.Read(identity), "RT-RECOVERY-REQUIRED", "resource/block-pending");
        Check(File.ReadAllText(mark) == "keep", "resource/no-implicit-recover");
        File.Delete(mark);
        Good(host.Deactivate("one"));
        Error(context.Read(identity), "RT-STATE", "security/after-deactivate");
        Check(context.State == RuntimeState.Stopped && !context.Allows(RuntimeCapability.ReadResources),
            "security/revoked-capability");
    }

    private static Asset Unit(string key, string text, string? digestSource = null, string? path = null)
    {
        var id = new LanguageUnitId(LanguageUnitDomains.BuilderSource, key);
        var unit = new LanguageUnit
        {
            Id = id, SourceLocale = "en", SourceText = text,
            Fingerprint = SourceFingerprint.Compute(id.Domain, id.Key, digestSource ?? text, Formula),
            Context = new LanguageUnitContext { File = "source/" + key, Pointer = "/" }
        };
        return new(path ?? $"units/{key}.json", "language-unit", LanguageUnitJson.Serialize(unit));
    }

    private static string Ir(string text)
    {
        var input = new NlsSourceText(UnitFile, text, NlsLanguage.Gml);
        return NlsIrSerializer.Serialize(NlsIrMapper.Map(input, new NlsFrontendRegistry().Parse(input)));
    }

    // Only verifies adapter hand-off, failure isolation and cleanup. This is not a language engine.
    private sealed class Observer : IRuntimeAdapter
    {
        public NlsLanguage Language => NlsLanguage.Gml;
        public int Calls, Disposals;
        public bool Verified;
        public void Execute(RuntimeModContext c, RuntimeUnit unit, NlsIrDocument document)
        {
            Calls++;
            Verified = unit.ModId == c.ModId && unit.SourceText == document.SourceText
                && document.SourceFile == unit.UnitPath && document.Language == Language
                && document.IrVersion == NlsIrDocument.CurrentIrVersion && document.Units.Count > 0
                && c.Execute(unit.UnitId).Error?.Code == "RT-STATE";
            document.Units.Clear();
            throw new InvalidOperationException("test fault");
        }
        public void Dispose() => Disposals++;
    }

    private static void Languages()
    {
        var one = Unit("gml", ProgramText);
        var ir = new Asset("units/gml.ir.json", "nls-ir", Ir(ProgramText));
        var ws = Single([one, ir, Unit("lua", "local x = 1"), Unit("ntl", "log hello"), Unit("dialogue", "* hi")]);
        RuntimeLanguageBinding[] bindings = [new(UnitFile, "gml", Formula, ir.Path),
            new("units/lua.json", "lua", Formula), new("units/ntl.json", "ntl", Formula),
            new("units/dialogue.json", "dialogue", Formula)];
        using (var host = new RuntimeHost(ws))
        {
            var module = Register(host, units: bindings);
            Start(host);
            var c = module.Context;
            foreach (var binding in bindings)
            {
                var id = "builder.source:" + binding.Language;
                var unit = Good(c.Unit(id));
                Check(unit.ModId == "one" && unit.UnitId == id && unit.SchemaVersion == LanguageUnit.CurrentSchemaVersion &&
                    unit.IrVersion == NlsIrDocument.CurrentIrVersion && NlsLanguages.ToId(unit.Language) == binding.Language &&
                    unit.UnitPath == binding.UnitPath && unit.Fingerprint.Length == 64, "language/verified-front-end " + id);
                Error(c.Execute(id), "RT-ADAPTER-UNSUPPORTED", "language/no-fake-adapter " + id);
            }
            Error(c.Unit("not-present"), "RT-UNIT-MISSING", "language/unknown-id");
            var irPath = Path.Combine(ws, "mods", "one", ir.Path);
            File.WriteAllText(irPath, "{}");
            Error(c.Unit(UnitId), "RT-RESOURCE-CHANGED", "language/ir-changed");
            File.WriteAllText(irPath, ir.Content);
            Good(host.Stop());
            Error(c.Unit(UnitId), "RT-STATE", "language/after-stop");
        }
        using (var host = new RuntimeHost(ws))
        {
            var observer = new Observer();
            Good(host.RegisterAdapter(NlsLanguage.Gml, () => observer));
            Error(host.RegisterAdapter(NlsLanguage.Gml, () => observer), "RT-ADAPTER-INVALID", "adapter/no-duplicate");
            var module = Register(host, units: bindings);
            Start(host);
            Error(module.Context.Execute(UnitId), "RT-ADAPTER-FAILED", "adapter/exception-returned");
            Error(module.Context.Execute(UnitId), "RT-ADAPTER-FAILED", "adapter/second-fresh-document");
            Check(observer.Calls == 2 && observer.Verified && host.State == RuntimeState.Active &&
                host.Diagnostics.Any(d => d.Code == "RT-ADAPTER-EXCEPTION" && d.ModId == "one" && !d.Fatal),
                "adapter/real-ir-copy-and-error-isolation");
            Good(host.Stop());
            Check(observer.Disposals == 1, "adapter/disposed");
        }

        void Reject(string title, Asset[] resources, string expected, params RuntimeLanguageBinding[] declared)
        {
            using var broken = new RuntimeHost(Single(resources));
            var m = Register(broken, units: declared);
            var failure = broken.Initialize();
            Check(failure.Error is { Fatal: true, ModId: "one" } && failure.Error.Code == expected &&
                m.Starts == 0 && broken.State == RuntimeState.Faulted, "language/" + title + " " + failure.Error);
        }
        var good = new RuntimeLanguageBinding(UnitFile, "gml", Formula);
        Reject("unbound", [one], "RT-UNIT-UNBOUND");
        Reject("foreign", [one], "RT-UNIT-MISSING", good with { UnitPath = "../other/units/gml.json" });
        Reject("missing-fields", [one with { Content = "{}" }], "RT-UNIT-INVALID", good);
        Reject("wrong-schema", [one with { Content = one.Content.Replace(LanguageUnit.CurrentSchemaVersion, "future") }],
            "RT-UNIT-INVALID", good);
        Reject("bad-language", [one], "RT-LANGUAGE-UNSUPPORTED", good with { Language = "unknown" });
        Reject("kind", [one with { Kind = "image" }], "RT-RESOURCE-TYPE", good);
        Reject("fingerprint", [Unit("gml", ProgramText, "var bad = 0;")], "RT-UNIT-FINGERPRINT", good);
        Reject("unknown-formula", [one], "RT-UNIT-FINGERPRINT", good with { FingerprintFormula = "guess" });
        Reject("duplicate-file", [one], "RT-UNIT-DUPLICATE", good, good);
        Reject("duplicate-id", [one, one with { Path = "units/other.json" }], "RT-UNIT-DUPLICATE",
            good, good with { UnitPath = "units/other.json" });
        Reject("bad-front-end", [Unit("gml", "var x = @;")], "RT-FRONTEND-INVALID", good);
        Reject("bad-ir", [one, ir with { Content = "{}" }], "RT-IR-INVALID", bindings[0]);
        Reject("ir-other-source", [one, ir with { Content = Ir("var score = 12;") }], "RT-IR-INVALID", bindings[0]);
        Reject("ir-version", [one, ir with { Content = ir.Content.Replace("\"irVersion\": " + NlsIrDocument.CurrentIrVersion,
            "\"irVersion\": 999") }], "RT-IR-INVALID", bindings[0]);
        Reject("depth", [Unit("gml", "var a = " + string.Join(" + ", Enumerable.Repeat("a", 40)) + ";")],
            "RT-UNIT-LIMIT", good);
        var random = new byte[110000];
        new Random(42).NextBytes(random);
        Reject("oversized", [Unit("gml", Convert.ToBase64String(random))], "RT-UNIT-LIMIT", good);
    }

    private static void Installation()
    {
        void Reject(string path, string code, string name, params string[] ids)
        {
            using var host = new RuntimeHost(path);
            var modules = ids.Select(id => Register(host, id)).ToArray();
            var result = host.Initialize();
            Check(host.State == RuntimeState.Faulted && result.Error is { Fatal: true } &&
                result.Error.Code == code && modules.All(m => m.Starts == 0),
                "load/" + name + " " + result.Error);
        }

        var ws = Workspace();
        Install(ws, Pack("one", [], ["two"]));
        Reject(ws, "RT-DEPENDENCY", "missing", "one");
        Install(ws, Pack("two", [], ["one"]));
        Reject(ws, "RT-DEPENDENCY", "cycle", "one", "two");
        ws = Workspace();
        Install(ws, Pack("one", [], ["two"], requirement: ">=2.0.0"));
        Install(ws, Pack("two", []));
        Reject(ws, "RT-DEPENDENCY", "mismatch", "one", "two");
        ws = Single();
        Install(ws, Pack("two", [new(Script, "script", ProgramText)]));
        Reject(ws, "RT-NOT-ACTIVATABLE", "coexistence", "one", "two");
        ws = Single();
        Reject(ws, "RT-REGISTRATION-SET", "missing-registration");
        using (var stale = new RuntimeHost(ws))
        {
            Register(stale, version: "2.0.0");
            Error(stale.Initialize(), "RT-INSTALLATION-CHANGED", "load/registration-version");
        }
        var mod = Path.Combine(ws, "mods/one");
        var second = Directory.CreateDirectory(Path.Combine(ws, "mods/alias")).FullName;
        File.Copy(Path.Combine(mod, "ntlmod.json"), Path.Combine(second, "ntlmod.json"));
        Reject(ws, "RT-IDENTITY-DUPLICATE", "duplicate", "one");
        File.Delete(Path.Combine(second, "ntlmod.json"));
        Directory.Delete(second);
        var file = Path.Combine(mod, Script);
        var tombstone = Path.Combine(ws, ".ntl/installer/transactions/foreign");
        File.WriteAllText(tombstone, "untouched");
        Reject(ws, "RT-RECOVERY-REQUIRED", "blocked", "one");
        Check(File.ReadAllText(tombstone) == "untouched", "load/no-recovery");
        File.Delete(tombstone);
        using (var changed = new RuntimeHost(ws))
        {
            var m = Register(changed);
            Good(changed.Initialize());
            File.WriteAllText(file, ProgramText.Replace('1', '2'));
            Error(changed.Activate(), "RT-NOT-ACTIVATABLE", "load/revalidate-before-activation");
            Check(m.Activations == 0 && m.Stops == 1 && changed.State == RuntimeState.Faulted
                && !m.Context.Allows(All), "load/revocation-after-activation-rejected");
        }
        File.Delete(file);
        Reject(ws, "RT-NOT-ACTIVATABLE", "required-file-missing", "one");
        File.WriteAllText(file, ProgramText);
        var receipt = Path.Combine(ws, ".ntl/installer/receipts/one.json");
        File.Delete(receipt);
        Reject(ws, "RT-NOT-ACTIVATABLE", "no-adoption", "one");
        File.WriteAllText(Path.Combine(mod, "ntlmod.json"), "{}");
        Reject(ws, "RT-MANIFEST-INVALID", "bad-manifest", "one");
        ws = Workspace();
        Install(ws, Pack("one", [], compatibility: new { neutraled = new { min = "100.0.0" } }));
        Reject(ws, "RT-PRODUCT-INCOMPATIBLE", "product", "one");
        ws = Workspace();
        Install(ws, Pack("one", [], compatibility: new { game = new { appId = 1671210 } }));
        Reject(ws, "RT-GAME-UNBOUND", "unbound-game", "one");
        ws = Workspace();
        Install(ws, Pack("one", [], environment: new { os = new[] { "linux" } }));
        Reject(ws, "RT-ENVIRONMENT-UNSUPPORTED", "os", "one");
    }

    private static void Events()
    {
        var ws = Single();
        Install(ws, Pack("two", []));
        using var host = new RuntimeHost(ws);
        var first = Register(host);
        var second = Register(host, "two");
        Error(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(0)), "RT-STATE", "events/not-active");
        Start(host);
        var a = first.Context;
        var b = second.Context;
        var order = new List<string>();
        IDisposable? self = null;
        string? nested = null;
        Action<RuntimeEvent> handler = _ =>
        {
            order.Add("self");
            self!.Dispose();
            Good(a.Subscribe(RuntimeEventId.Pulse, _ => order.Add("late")));
            nested = host.Publish(RuntimeEventId.Pulse, new RuntimePulse(2)).Error?.Code;
        };
        self = Good(a.Subscribe(RuntimeEventId.Pulse, handler));
        Error(a.Subscribe(RuntimeEventId.Pulse, handler), "RT-EVENT-DUPLICATE", "events/duplicate");
        Error(a.Subscribe((RuntimeEventId)999, handler), "RT-EVENT-INVALID", "events/unknown-id");
        Error(a.Subscribe(RuntimeEventId.Pulse, null!), "RT-EVENT-INVALID", "events/null-handler");
        Error(host.Publish(RuntimeEventId.Pulse, new RuntimeNotification("wrong")), "RT-EVENT-INVALID", "events/mismatched-type");
        Error(host.Publish(RuntimeEventId.Notification, new RuntimeNotification(new string('x', 4097))), "RT-EVENT-INVALID", "events/oversized");
        Good(a.Subscribe(RuntimeEventId.Pulse, _ => { order.Add("fault"); throw new IOException("private"); }));
        Good(b.Subscribe(RuntimeEventId.Pulse, _ => order.Add("other")));
        var firstPulse = Good(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(0)));
        Check(order.SequenceEqual(["self", "fault", "other"]) && firstPulse == new RuntimeDispatch(2, 1) &&
            nested == "RT-EVENT-NESTED" && host.Diagnostics.Any(d => d.Code == "RT-HANDLER-FAILED" && d.ModId == "one"),
            "events/snapshot-ordered-unsubscribe-nested-isolated");
        order.Clear();
        Good(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(1)));
        Check(order.SequenceEqual(["fault", "other", "late"]), "events/new-subscription-next-dispatch");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var pause = Good(a.Subscribe(RuntimeEventId.Notification, _ =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        }));
        var dispatch = Task.Run(() => host.Publish(RuntimeEventId.Notification, new RuntimeNotification("gate")));
        try
        {
            if (!entered.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            Error(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(2)), "RT-BUSY", "events/concurrent-publish");
            Error(host.Stop(), "RT-BUSY", "events/concurrent-stop");
            Error(a.Subscribe(RuntimeEventId.Pulse, handler), "RT-BUSY", "events/concurrent-subscribe");
            pause.Dispose();
        }
        finally { release.Set(); }
        Check(Good(dispatch.GetAwaiter().GetResult()) == new RuntimeDispatch(1, 0), "events/no-deadlock");
        bool skipped = true;
        Good(b.Subscribe(RuntimeEventId.Notification, _ => Good(host.Deactivate("one"))));
        Good(a.Subscribe(RuntimeEventId.Notification, _ => skipped = false));
        Check(Good(host.Publish(RuntimeEventId.Notification, new RuntimeNotification("stop-one"))) == new RuntimeDispatch(1, 0)
            && skipped && a.State == RuntimeState.Stopped, "events/deactivation-during-dispatch");
        Error(a.Subscribe(RuntimeEventId.Pulse, handler), "RT-STATE", "events/revoked");
        Check(Good(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(3))) == new RuntimeDispatch(1, 0),
            "events/owner-cleaned");
        Good(host.Stop());
        Error(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(4)), "RT-STATE", "events/after-stop");
    }

    private static void Stress()
    {
        const int mods = 8, units = 128, repeats = 10, subscriptions = 1024, pulses = 1000;
        const int reads = 1024, queries = 20000, invalid = 10000;
        using var process = Process.GetCurrentProcess();
        int handlesBefore = process.HandleCount;
        var elapsed = Stopwatch.StartNew();
        var ws = Workspace();
        var assets = Enumerable.Range(0, units).Select(i => Unit("u" + i, "var x = " + i + ";")).ToArray();
        var bindings = assets.Select(a => new RuntimeLanguageBinding(a.Path, "gml", Formula)).ToArray();
        Install(ws, Pack("one", [.. assets, new(Script, "script", ProgramText)]));
        for (int i = 1; i < mods; i++) Install(ws, Pack("mod" + i, []));
        var prepared = elapsed.ElapsedMilliseconds;
        using (var host = new RuntimeHost(ws))
        {
            var owner = Register(host, units: bindings);
            for (int i = 1; i < mods; i++) Register(host, "mod" + i);
            Start(host);
            var c = owner.Context;
            Check(Good(host.Query()).Count == mods &&
                Enumerable.Range(0, units).All(i => c.Unit("builder.source:u" + i).Ok), "stress/mod-and-unit-load");
            var loaded = elapsed.ElapsedMilliseconds;
            bool valid = true;
            for (int i = 0; i < queries; i++) valid &= c.Describe("one", Script).Ok;
            for (int i = 0; i < reads; i++) valid &= Good(c.Read("one", Script)).Length == ProgramText.Length;
            Check(valid, "stress/resource-queries-and-reads");
            var resources = elapsed.ElapsedMilliseconds;
            var hits = new int[subscriptions];
            for (int i = 0; i < subscriptions; i++)
            {
                int slot = i;
                Good(c.Subscribe(RuntimeEventId.Pulse, _ => hits[slot]++));
            }
            Error(c.Subscribe(RuntimeEventId.Pulse, _ => { }), "RT-EVENT-LIMIT", "stress/subscription-bound");
            bool all = true;
            for (int i = 0; i < pulses; i++)
            {
                var result = Good(host.Publish(RuntimeEventId.Pulse, new RuntimePulse(i)));
                all &= result.Delivered == subscriptions && result.Failed == 0;
            }
            Check(all && hits.All(n => n == pulses), "stress/deterministic-delivery");
            var events = elapsed.ElapsedMilliseconds;
            var memory = GC.GetTotalAllocatedBytes(true);
            bool rejected = true;
            for (int i = 0; i < invalid; i++) rejected &= c.Read("one", "../outside").Error?.Code == "RT-RESOURCE-PATH";
            var allocated = GC.GetTotalAllocatedBytes(true) - memory;
            Check(rejected && host.Diagnostics.Count == 256, "stress/diagnostic-bound");
            var ended = Good(host.Stop());
            Check(ended == new RuntimeTransition(mods, 0) && !c.Allows(All), "stress/stop-and-revoke");
            Console.WriteLine($"METRIC mods={mods} units={units} prepared_ms={prepared} loaded_ms={loaded - prepared} " +
                $"queries={queries} reads={reads} resources_ms={resources - loaded} subscriptions={subscriptions} " +
                $"pulses={pulses} callbacks={subscriptions * pulses} dispatch_ms={events - resources} " +
                $"invalid={invalid} invalid_allocated_bytes={allocated}");
        }

        var fresh = Single();
        var sessions = new HashSet<Guid>();
        var loop = Stopwatch.StartNew();
        for (int i = 0; i < repeats; i++)
        {
            using var host = new RuntimeHost(fresh);
            var m = Register(host);
            Start(host);
            Good(m.Context.Read("one", Script));
            Good(host.Stop());
            if (m.Stops == 1) sessions.Add(host.Session.Id);
        }
        Check(sessions.Count == repeats, "stress/session-recreation");
        using (var exclusive = File.Open(Path.Combine(fresh, "mods/one", Script), FileMode.Open, FileAccess.Read, FileShare.None))
            Check(exclusive.Length == ProgramText.Length, "stress/exclusive-reopen");
        Check(NtlmodWorkspaceInstaller.Uninstall(fresh, "one").Ok && NtlmodWorkspaceInstaller.Uninstall(ws, "one").Ok,
            "stress/no-open-resources-block-uninstall");
        process.Refresh();
        Console.WriteLine($"METRIC sessions={repeats} sessions_and_uninstall_ms={loop.ElapsedMilliseconds} " +
            $"total_ms={elapsed.ElapsedMilliseconds} handles_before={handlesBefore} handles_after={process.HandleCount} " +
            $"peak_working_set_bytes={process.PeakWorkingSet64}");
    }
}
