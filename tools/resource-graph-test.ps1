# ResourceIdentity / ReferenceGraph candidate slice tests (Task119 / P2-R8).
# Links builder/ResourceIdentity.cs into an isolated console harness.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\resource-graph-test.ps1 [-Keep]
# Exit codes: 0 all checks passed, 1 failures, 2 environment not satisfied.

param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir
$src = Join-Path $repo 'builder\ResourceIdentity.cs'
if (-not (Test-Path -LiteralPath $src)) { Write-Host "missing source: $src"; exit 2 }

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $user = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $user) { $dotnet = $user }
}
if (-not $dotnet) {
    $machine = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $machine) { $dotnet = $machine }
}
if (-not $dotnet) { Write-Host 'dotnet not found'; exit 2 }

$work = Join-Path $env:TEMP ('ntl-resource-graph-test-' + $PID)
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null

$proj = Join-Path $work 'resource-graph-test.csproj'
$programPath = Join-Path $work 'Program.cs'

$csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>resource-graph-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__SRC__" Link="ResourceIdentity.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
$csproj = $csproj.Replace('__SRC__', $src)
Set-Content -LiteralPath $proj -Value $csproj -Encoding UTF8

$programText = @'
using System;
using System.Collections.Generic;
using System.Linq;
using Neutraled.Builder;

internal static class Program
{
    private static int checks;
    private static int failures;

    private static void Check(bool ok, string label, string detail = "")
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label + (detail.Length > 0 ? " | " + detail : ""));
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static int Main()
    {
        // 1. Identity equality and stable ToString.
        var a = new ResourceIdentity(ResourceKinds.Object, "obj_dark", ResourceSources.Vanilla);
        var b = new ResourceIdentity(ResourceKinds.Object, "obj_dark", ResourceSources.Vanilla);
        Check(a == b && a.Equals(b) && a.GetHashCode() == b.GetHashCode(), "identity-equality");
        Check(a.ToString() == "vanilla/object/obj_dark", "identity-to-string", a.ToString());
        Check(a.IsVanilla && a.ModId == null, "identity-vanilla-source");

        var modA = new ResourceIdentity(ResourceKinds.Sprite, "spr_hero", ResourceSources.ForMod("example.mod"));
        var modB = new ResourceIdentity(ResourceKinds.Sprite, "spr_hero", ResourceSources.ForMod("other.mod"));
        Check(modA != modB && modA.Source == "mod:example.mod" && modB.Source == "mod:other.mod", "identity-mod-distinct");
        Check(a != modA && a != new ResourceIdentity(ResourceKinds.Sprite, "obj_dark", ResourceSources.Vanilla), "identity-kind-and-name-distinct");
        Check(new ResourceIdentity(ResourceKinds.Object, "Obj_Dark", ResourceSources.Vanilla) != a, "identity-case-sensitive");

        // 2. Construction rejects unknown kind, empty name and invalid source.
        Check(Throws(() => new ResourceIdentity("bad-kind", "n", ResourceSources.Vanilla)), "kind-unknown-throws");
        Check(Throws(() => new ResourceIdentity(ResourceKinds.Object, "", ResourceSources.Vanilla)), "name-empty-throws");
        Check(Throws(() => new ResourceIdentity(ResourceKinds.Object, "n", "mod:")), "source-empty-mod-throws");
        Check(Throws(() => new ResourceIdentity(ResourceKinds.Object, "n", "Mod:Upper")), "source-invalid-throws");

        // 3. Source parsing.
        Check(ResourceSources.TryParse("vanilla", out string v) && v == "vanilla", "source-parse-vanilla");
        Check(ResourceSources.TryParse("mod:example.mod", out string m) && m == "mod:example.mod", "source-parse-mod");
        Check(!ResourceSources.TryParse("mod:Bad Mod", out _) && !ResourceSources.TryParse("", out _), "source-parse-invalid");
        Check(ResourceSources.IsValidModId("example.mod_1-2") && !ResourceSources.IsValidModId("example/mod"), "mod-id-validation");

        // 4. Graph node registration is duplicate-free.
        var graph = new ResourceReferenceGraph();
        Check(graph.AddNode(a) && !graph.AddNode(a) && graph.NodeCount == 1 && graph.HasNode(a), "graph-add-node-dedup");
        Check(Throws(() => graph.AddNode(default(ResourceIdentity))), "graph-default-node-throws");

        // 5. Edge insertion and both indexes.
        var sprite = new ResourceIdentity(ResourceKinds.Sprite, "spr_dark", ResourceSources.Vanilla);
        var room = new ResourceIdentity(ResourceKinds.Room, "room_forest", ResourceSources.Vanilla);
        graph.AddNode(sprite);
        graph.AddNode(room);
        var e1 = new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectToSprite);
        var e2 = new ResourceReferenceEdge(room, a, ResourceReferenceRelations.RoomInstanceToObject);
        Check(graph.AddEdge(e1) && graph.AddEdge(e2), "graph-add-edges");
        Check(graph.EdgeCount == 2 && graph.Outgoing(a).Count == 1 && graph.Incoming(a).Count == 1, "graph-index-both-directions");
        Check(graph.Outgoing(a)[0].Equals(e1) && graph.Incoming(a)[0].Equals(e2), "graph-index-content");
        Check(!graph.AddEdge(e1) && graph.EdgeCount == 2, "graph-duplicate-edge-rejected");

        // 6. Dangling targets are reported, not auto-registered.
        var code = new ResourceIdentity(ResourceKinds.Code, "gml_Object_obj_dark_Step_0", ResourceSources.Vanilla);
        graph.AddEdge(new ResourceReferenceEdge(a, code, ResourceReferenceRelations.ObjectEventToCode));
        Check(graph.NodeCount == 3 && graph.DanglingTargets().Count == 1 && graph.DanglingTargets()[0].To.Equals(code), "graph-dangling-target");

        // 7. Unknown relation rejected; self edge allowed but no cycle claim is made.
        Check(Throws(() => new ResourceReferenceEdge(a, sprite, "object-to-room")), "relation-unknown-throws");
        var selfGraph = new ResourceReferenceGraph();
        selfGraph.AddNode(a);
        Check(selfGraph.AddEdge(new ResourceReferenceEdge(a, a, ResourceReferenceRelations.ObjectToSprite)), "graph-self-edge-allowed");

        // 8. Empty-graph queries.
        var empty = new ResourceReferenceGraph();
        Check(empty.NodeCount == 0 && empty.EdgeCount == 0 && empty.Outgoing(a).Count == 0 && empty.Incoming(a).Count == 0 && empty.DanglingTargets().Count == 0, "graph-empty-queries");

        // 9. Multi-mod same-name resources stay distinct nodes (no override rule here).
        var multi = new ResourceReferenceGraph();
        multi.AddNode(modA);
        multi.AddNode(modB);
        Check(multi.NodeCount == 2 && multi.HasNode(modA) && multi.HasNode(modB), "graph-multimod-distinct");

        // 10. Scale smoke test: 1000 nodes / 999 edges, counts and one lookup.
        var big = new ResourceReferenceGraph();
        var objects = new List<ResourceIdentity>();
        for (int i = 0; i < 1000; i++)
        {
            var id = new ResourceIdentity(ResourceKinds.Object, "obj_" + i, ResourceSources.Vanilla);
            objects.Add(id);
            big.AddNode(id);
        }
        for (int i = 0; i < 999; i++)
            big.AddEdge(new ResourceReferenceEdge(objects[i], objects[i + 1], ResourceReferenceRelations.ObjectToSprite));
        Check(big.NodeCount == 1000 && big.EdgeCount == 999 && big.Outgoing(objects[0]).Count == 1 && big.DanglingTargets().Count == 0, "graph-scale-1000");

        // 11. Known sets are exposed read-only and non-empty.
        Check(ResourceKinds.KnownKinds.Count == 10 && ResourceReferenceRelations.KnownRelations.Count == 3, "known-sets-size");
        Check(ResourceKinds.IsKnown(ResourceKinds.Timeline) && !ResourceKinds.IsKnown("gameobject"), "known-kind-membership");

        // 12. Identity edge cases: whitespace names, normalization, kind case.
        Check(!Throws(() => new ResourceIdentity(ResourceKinds.Object, " ", ResourceSources.Vanilla)), "identity-whitespace-name-accepted");
        Check(new ResourceIdentity(ResourceKinds.Object, " obj ", ResourceSources.Vanilla).Name == " obj ", "identity-name-not-trimmed");
        Check(Throws(() => new ResourceIdentity("Object", "obj", ResourceSources.Vanilla)), "identity-kind-case-sensitive");
        Check(new ResourceIdentity(ResourceKinds.Object, "obj", ResourceSources.ForMod("m1")).Source == "mod:m1", "identity-for-mod-normalized");
        Check(Throws(() => new ResourceIdentity(ResourceKinds.Object, "obj", "vanilla ")), "identity-source-trailing-space-throws");

        // 13. Source/mod-id boundaries.
        Check(ResourceSources.IsValidModId(new string('a', 128)) && !ResourceSources.IsValidModId(new string('a', 129)), "mod-id-length-boundary");
        Check(ResourceSources.IsValidModId("0"), "mod-id-single-char");
        Check(!ResourceSources.IsValidModId("Upper") && !ResourceSources.IsValidModId("with space") && !ResourceSources.IsValidModId("mod:name"), "mod-id-invalid-chars");
        Check(ResourceSources.ForMod("example.mod") == "mod:example.mod" && modA.ModId == "example.mod" && modA.ToString() == "mod:example.mod/sprite/spr_hero", "mod-source-derivations");

        // 14. Edge equality is the full triple and null-safe.
        var eA = new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectToSprite);
        var eA2 = new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectToSprite);
        var eB = new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectEventToCode);
        Check(eA.Equals(eA2) && eA.GetHashCode() == eA2.GetHashCode() && eA == eA2, "edge-triple-equality");
        Check(eA != eB && !eA.Equals(null) && eA.Equals((object)eA2), "edge-relation-and-object-equality");
        Check(eA.ToString() == "object-to-sprite: vanilla/object/obj_dark -> vanilla/sprite/spr_dark", "edge-to-string", eA.ToString());

        // 15. Graph policy details: unregistered sources allowed, dangling until registered, snapshots, null edge.
        var policy = new ResourceReferenceGraph();
        var x = new ResourceIdentity(ResourceKinds.Object, "obj_x", ResourceSources.Vanilla);
        var y = new ResourceIdentity(ResourceKinds.Object, "obj_y", ResourceSources.Vanilla);
        var xy = new ResourceReferenceEdge(x, y, ResourceReferenceRelations.ObjectToSprite);
        Check(policy.AddEdge(xy) && policy.NodeCount == 0 && policy.EdgeCount == 1 && policy.Outgoing(x).Count == 1 && policy.Incoming(y).Count == 1, "graph-edge-without-nodes-allowed");
        Check(policy.DanglingTargets().Count == 1, "graph-dangling-before-registration");
        policy.AddNode(x);
        Check(policy.DanglingTargets().Count == 1, "graph-dangling-source-registered-only");
        policy.AddNode(y);
        Check(policy.DanglingTargets().Count == 0, "graph-dangling-cleared-after-target-registered");
        Check(Throws(() => policy.AddEdge(null!)), "graph-null-edge-throws");
        IReadOnlyList<ResourceReferenceEdge> edgesSnapshot = policy.Edges;
        policy.AddNode(new ResourceIdentity(ResourceKinds.Sprite, "spr_new", ResourceSources.Vanilla));
        Check(edgesSnapshot.Count == 1 && policy.NodeCount == 3, "graph-snapshot-isolation");

        // 16. Different relations and different sources are distinct edges.
        var relGraph = new ResourceReferenceGraph();
        Check(relGraph.AddEdge(new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectToSprite)) && relGraph.AddEdge(new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectEventToCode)), "graph-same-pair-different-relation");
        var srcGraph = new ResourceReferenceGraph();
        Check(srcGraph.AddEdge(new ResourceReferenceEdge(a, sprite, ResourceReferenceRelations.ObjectToSprite)) && srcGraph.AddEdge(new ResourceReferenceEdge(modA, sprite, ResourceReferenceRelations.ObjectToSprite)), "graph-same-name-different-source-edge");

        // 17. Fan-out scale: one object referencing 1000 sprites.
        var fan = new ResourceReferenceGraph();
        var fanObject = new ResourceIdentity(ResourceKinds.Object, "obj_fan", ResourceSources.Vanilla);
        for (int i = 0; i < 1000; i++)
            fan.AddEdge(new ResourceReferenceEdge(fanObject, new ResourceIdentity(ResourceKinds.Sprite, "spr_" + i, ResourceSources.Vanilla), ResourceReferenceRelations.ObjectToSprite));
        Check(fan.EdgeCount == 1000 && fan.Outgoing(fanObject).Count == 1000, "graph-fanout-1000-edges");

        Console.WriteLine("RESULT: " + (failures == 0 ? "OK" : "FAIL") + " checks=" + checks + " failures=" + failures);
        return failures == 0 ? 0 : 1;
    }
}

'@
Set-Content -LiteralPath $programPath -Value $programText -Encoding UTF8

Push-Location $work
try {
    & $dotnet run --project $proj -c Release --nologo
    $code = $LASTEXITCODE
} finally {
    Pop-Location
}

if (-not $Keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
else { Write-Host "kept: $work" }
if ($code -eq 0) { Write-Host 'PASSED'; exit 0 }
Write-Host ('FAILED exit=' + $code)
exit 1
