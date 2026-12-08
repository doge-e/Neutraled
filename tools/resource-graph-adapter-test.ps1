# ResourceGraphAdapter tests (Task119 / P2-R9).
# Links builder/ResourceIdentity.cs, builder/ResourceScanInput.cs and builder/ResourceGraphAdapter.cs
# into an isolated console harness. Fixture DTOs only: no data.win, no index/*.json.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\resource-graph-adapter-test.ps1 [-Keep]
# Exit codes: 0 all checks passed, 1 failures, 2 environment not satisfied.

param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir
$srcIdentity = Join-Path $repo 'builder\ResourceIdentity.cs'
$srcInput = Join-Path $repo 'builder\ResourceScanInput.cs'
$srcAdapter = Join-Path $repo 'builder\ResourceGraphAdapter.cs'
foreach ($f in @($srcIdentity, $srcInput, $srcAdapter)) {
    if (-not (Test-Path -LiteralPath $f)) { Write-Host "missing source: $f"; exit 2 }
}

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

$work = Join-Path $env:TEMP ('ntl-resource-graph-adapter-test-' + $PID)
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null

$proj = Join-Path $work 'resource-graph-adapter-test.csproj'
$programPath = Join-Path $work 'Program.cs'

$csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>resource-graph-adapter-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__IDENTITY__" Link="ResourceIdentity.cs" />
    <Compile Include="__INPUT__" Link="ResourceScanInput.cs" />
    <Compile Include="__ADAPTER__" Link="ResourceGraphAdapter.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
$csproj = $csproj.Replace('__IDENTITY__', $srcIdentity).Replace('__INPUT__', $srcInput).Replace('__ADAPTER__', $srcAdapter)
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

    private const string V = ResourceSources.Vanilla;

    private static readonly ResourceIdentity Obj = new ResourceIdentity(ResourceKinds.Object, "obj_x", V);
    private static readonly ResourceIdentity Spr = new ResourceIdentity(ResourceKinds.Sprite, "spr_x", V);

    private static ResourceScanNode Node(string kind, string name, string source) =>
        new ResourceScanNode { Kind = kind, Name = name, Source = source };

    private static ResourceScanObject ScanObject(string name, string source) =>
        new ResourceScanObject { Name = name, Source = source };

    private static ResourceScanObjectSpriteEdge SpriteEdge(string objectName, string objectSource, string spriteName, string spriteSource) =>
        new ResourceScanObjectSpriteEdge { ObjectName = objectName, ObjectSource = objectSource, SpriteName = spriteName, SpriteSource = spriteSource };

    private static ResourceScanRoomInstanceEdge RoomEdge(string roomName, string roomSource, string objectName, string objectSource) =>
        new ResourceScanRoomInstanceEdge { RoomName = roomName, RoomSource = roomSource, ObjectName = objectName, ObjectSource = objectSource };

    private static ResourceScanObjectEventCodeEdge EventEdge(string objectName, string objectSource, string codeName, string codeSource, int? eventType = null, int? eventSubtype = null) =>
        new ResourceScanObjectEventCodeEdge { ObjectName = objectName, ObjectSource = objectSource, CodeName = codeName, CodeSource = codeSource, EventType = eventType, EventSubtype = eventSubtype };

    public static int Main()
    {
        // 1. Fail-fast validation: null input, null lists, null entries.
        ResourceGraphBuildResult nullInput = ResourceGraphAdapter.Build(null);
        Check(!nullInput.Ok && nullInput.ErrorCode == ResourceGraphAdapterErrorCodes.NullInput && nullInput.ErrorPath == "input" && nullInput.Graph == null, "adapter-null-input", nullInput.ErrorCode ?? "");

        ResourceGraphBuildResult nullNodes = ResourceGraphAdapter.Build(new ResourceScanInput { Nodes = null! });
        Check(!nullNodes.Ok && nullNodes.ErrorCode == ResourceGraphAdapterErrorCodes.NullList && nullNodes.ErrorPath == "nodes", "adapter-null-nodes-list", nullNodes.ErrorPath ?? "");

        ResourceGraphBuildResult nullSprites = ResourceGraphAdapter.Build(new ResourceScanInput { ObjectSprites = null! });
        Check(!nullSprites.Ok && nullSprites.ErrorCode == ResourceGraphAdapterErrorCodes.NullList && nullSprites.ErrorPath == "objectSprites", "adapter-null-objectsprites-list", nullSprites.ErrorPath ?? "");

        ResourceGraphBuildResult nullRooms = ResourceGraphAdapter.Build(new ResourceScanInput { RoomInstances = null! });
        Check(!nullRooms.Ok && nullRooms.ErrorCode == ResourceGraphAdapterErrorCodes.NullList && nullRooms.ErrorPath == "roomInstances", "adapter-null-roominstances-list", nullRooms.ErrorPath ?? "");

        ResourceGraphBuildResult nullNodeEntry = ResourceGraphAdapter.Build(new ResourceScanInput { Nodes = new ResourceScanNode[] { null! } });
        Check(!nullNodeEntry.Ok && nullNodeEntry.ErrorCode == ResourceGraphAdapterErrorCodes.NullEntry && nullNodeEntry.ErrorPath == "nodes[0]", "adapter-null-node-entry", nullNodeEntry.ErrorPath ?? "");

        ResourceGraphBuildResult nullEdgeEntry = ResourceGraphAdapter.Build(new ResourceScanInput { ObjectSprites = new ResourceScanObjectSpriteEdge[] { null! } });
        Check(!nullEdgeEntry.Ok && nullEdgeEntry.ErrorCode == ResourceGraphAdapterErrorCodes.NullEntry && nullEdgeEntry.ErrorPath == "objectSprites[0]", "adapter-null-edge-entry", nullEdgeEntry.ErrorPath ?? "");

        // 2. Identity validation with stable error paths.
        ResourceGraphBuildResult badKind = ResourceGraphAdapter.Build(new ResourceScanInput { Nodes = new[] { Node("bad-kind", "n", V) } });
        Check(!badKind.Ok && badKind.ErrorCode == ResourceGraphAdapterErrorCodes.KindUnknown && badKind.ErrorPath == "nodes[0].kind", "adapter-unknown-kind-path", badKind.ErrorPath ?? "");

        ResourceGraphBuildResult emptyName = ResourceGraphAdapter.Build(new ResourceScanInput { Objects = new[] { ScanObject("", V) } });
        Check(!emptyName.Ok && emptyName.ErrorCode == ResourceGraphAdapterErrorCodes.NameEmpty && emptyName.ErrorPath == "objects[0].name", "adapter-empty-name-path", emptyName.ErrorPath ?? "");

        ResourceGraphBuildResult blankName = ResourceGraphAdapter.Build(new ResourceScanInput { Objects = new[] { ScanObject("   ", V) } });
        Check(!blankName.Ok && blankName.ErrorCode == ResourceGraphAdapterErrorCodes.NameEmpty, "adapter-whitespace-name-rejected");

        ResourceGraphBuildResult nullName = ResourceGraphAdapter.Build(new ResourceScanInput { Nodes = new[] { Node(ResourceKinds.Object, null!, V) } });
        Check(!nullName.Ok && nullName.ErrorCode == ResourceGraphAdapterErrorCodes.NameEmpty && nullName.ErrorPath == "nodes[0].name", "adapter-null-name-rejected", nullName.ErrorPath ?? "");

        ResourceGraphBuildResult badSource = ResourceGraphAdapter.Build(new ResourceScanInput { Objects = new[] { ScanObject("obj_x", "mod:") } });
        Check(!badSource.Ok && badSource.ErrorCode == ResourceGraphAdapterErrorCodes.SourceInvalid && badSource.ErrorPath == "objects[0].source", "adapter-invalid-source-path", badSource.ErrorPath ?? "");

        // 3. Empty input is valid and empty.
        ResourceGraphBuildResult empty = ResourceGraphAdapter.Build(new ResourceScanInput());
        Check(empty.Ok && empty.NodeCount == 0 && empty.EdgeCount == 0 && empty.AutoRegisteredNodes == 0 && empty.DuplicateEdges == 0, "adapter-empty-input-ok");

        // 4. One edge per relation, with the expected shape.
        ResourceGraphBuildResult spriteResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Objects = new[] { ScanObject("obj_x", V) },
            ObjectSprites = new[] { SpriteEdge("obj_x", V, "spr_x", V) },
        });
        ResourceReferenceGraph? spriteGraph = spriteResult.Graph;
        Check(spriteResult.Ok && spriteGraph != null && spriteResult.EdgeCount == 1 && spriteResult.NodeCount == 2 && spriteResult.AutoRegisteredNodes == 1 && spriteGraph.HasNode(Obj) && spriteGraph.HasNode(Spr), "adapter-object-sprite-edge", spriteResult.ErrorCode ?? "");
        Check(spriteResult.Ok && spriteGraph != null && spriteGraph.Outgoing(Obj).Count == 1 && spriteGraph.Outgoing(Obj)[0].Relation == ResourceReferenceRelations.ObjectToSprite && spriteGraph.Outgoing(Obj)[0].To.Equals(Spr), "adapter-object-sprite-relation");

        var roomId = new ResourceIdentity(ResourceKinds.Room, "room_forest", V);
        ResourceGraphBuildResult roomResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            RoomInstances = new[] { RoomEdge("room_forest", V, "obj_x", V) },
        });
        ResourceReferenceGraph? roomGraph = roomResult.Graph;
        Check(roomResult.Ok && roomGraph != null && roomResult.NodeCount == 2 && roomResult.AutoRegisteredNodes == 2 && roomGraph.HasNode(roomId) && roomGraph.Outgoing(roomId).Count == 1 && roomGraph.Outgoing(roomId)[0].Relation == ResourceReferenceRelations.RoomInstanceToObject && roomGraph.Outgoing(roomId)[0].To.Equals(Obj), "adapter-room-instance-edge");

        var codeId = new ResourceIdentity(ResourceKinds.Code, "gml_Object_obj_x_Step_0", V);
        ResourceGraphBuildResult codeResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            ObjectEventCodes = new[]
            {
                EventEdge("obj_x", V, "gml_Object_obj_x_Step_0", V, 3, 0),
                EventEdge("obj_x", V, "gml_Object_obj_x_Step_0", V, 4, 0),
            },
        });
        ResourceReferenceGraph? codeGraph = codeResult.Graph;
        Check(codeResult.Ok && codeGraph != null && codeResult.EdgeCount == 1 && codeResult.DuplicateEdges == 1 && codeGraph.HasNode(codeId) && codeGraph.Outgoing(Obj).Count == 1 && codeGraph.Outgoing(Obj)[0].Relation == ResourceReferenceRelations.ObjectEventToCode, "adapter-object-event-code-edge-collapses-by-triple", codeResult.ErrorCode ?? "");

        // 5. Duplicate edges are dropped and counted.
        ResourceGraphBuildResult dupResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            ObjectSprites = new[] { SpriteEdge("obj_x", V, "spr_x", V), SpriteEdge("obj_x", V, "spr_x", V) },
        });
        Check(dupResult.Ok && dupResult.EdgeCount == 1 && dupResult.DuplicateEdges == 1, "adapter-duplicate-edges-deduped");

        // 6. Undeclared endpoints are auto-registered and counted.
        ResourceGraphBuildResult autoResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Nodes = new[] { Node(ResourceKinds.Object, "obj_x", V) },
            ObjectSprites = new[] { SpriteEdge("obj_x", V, "spr_x", V) },
        });
        Check(autoResult.Ok && autoResult.NodeCount == 2 && autoResult.AutoRegisteredNodes == 1, "adapter-auto-registered-nodes");

        // 7. Sources are part of identity: same names from vanilla and a mod stay distinct.
        var modObj = new ResourceIdentity(ResourceKinds.Object, "obj_x", ResourceSources.ForMod("m1"));
        var modSpr = new ResourceIdentity(ResourceKinds.Sprite, "spr_x", ResourceSources.ForMod("m1"));
        ResourceGraphBuildResult multiResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            ObjectSprites = new[]
            {
                SpriteEdge("obj_x", V, "spr_x", V),
                SpriteEdge("obj_x", "mod:m1", "spr_x", "mod:m1"),
            },
        });
        ResourceReferenceGraph? multiGraph = multiResult.Graph;
        Check(multiResult.Ok && multiGraph != null && multiResult.NodeCount == 4 && multiResult.EdgeCount == 2 && multiGraph.HasNode(Obj) && multiGraph.HasNode(Spr) && multiGraph.HasNode(modObj) && multiGraph.HasNode(modSpr), "adapter-multi-source-not-merged");

        ResourceGraphBuildResult crossResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            ObjectSprites = new[] { SpriteEdge("obj_x", "mod:m1", "spr_x", V) },
        });
        ResourceReferenceGraph? crossGraph = crossResult.Graph;
        Check(crossResult.Ok && crossGraph != null && crossGraph.Edges.Count == 1 && crossGraph.Edges[0].From.Source == "mod:m1" && crossGraph.Edges[0].From.Equals(modObj) && crossGraph.Edges[0].To.IsVanilla, "adapter-cross-source-endpoints");

        ResourceGraphBuildResult explicitDup = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Nodes = new[] { Node(ResourceKinds.Object, "obj_x", V), Node(ResourceKinds.Object, "obj_x", V) },
            Objects = new[] { ScanObject("obj_x", V) },
        });
        Check(explicitDup.Ok && explicitDup.NodeCount == 1 && explicitDup.AutoRegisteredNodes == 0, "adapter-explicit-nodes-deduped");

        // 8. A failing build exposes no partial graph.
        ResourceGraphBuildResult partial = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Objects = new[] { ScanObject("obj_x", V) },
            ObjectSprites = new[] { SpriteEdge("obj_x", V, "spr_x", V), SpriteEdge("", V, "spr_x", V) },
        });
        Check(!partial.Ok && partial.ErrorCode == ResourceGraphAdapterErrorCodes.NameEmpty && partial.ErrorPath == "objectSprites[1].from.name" && partial.Graph == null, "adapter-failure-exposes-no-partial-graph", partial.ErrorPath ?? "");

        // 9. Edge order follows input order.
        ResourceGraphBuildResult orderResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            ObjectSprites = new[] { SpriteEdge("obj_a", V, "spr_a", V), SpriteEdge("obj_b", V, "spr_b", V) },
        });
        ResourceReferenceGraph? orderGraph = orderResult.Graph;
        Check(orderResult.Ok && orderGraph != null && orderGraph.Edges.Count == 2 && orderGraph.Edges[0].From.Name == "obj_a" && orderGraph.Edges[1].From.Name == "obj_b", "adapter-edge-order-preserved");

        // 10. Scale smoke test: 1000 edges, 1001 nodes.
        var scaleEdges = new List<ResourceScanObjectSpriteEdge>();
        for (int i = 0; i < 1000; i++) scaleEdges.Add(SpriteEdge("obj_x", V, "spr_" + i, V));
        ResourceGraphBuildResult scaleResult = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Objects = new[] { ScanObject("obj_x", V) },
            ObjectSprites = scaleEdges,
        });
        Check(scaleResult.Ok && scaleResult.EdgeCount == 1000 && scaleResult.NodeCount == 1001 && scaleResult.AutoRegisteredNodes == 1000, "adapter-scale-1000-edges");

        // 11. All three relations can coexist in one build.
        ResourceGraphBuildResult combined = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Objects = new[] { ScanObject("obj_x", V) },
            ObjectSprites = new[] { SpriteEdge("obj_x", V, "spr_x", V) },
            RoomInstances = new[] { RoomEdge("room_forest", V, "obj_x", V) },
            ObjectEventCodes = new[] { EventEdge("obj_x", V, "gml_Object_obj_x_Step_0", V, 3, 0) },
        });
        ResourceReferenceGraph? combinedGraph = combined.Graph;
        Check(combined.Ok && combinedGraph != null && combined.EdgeCount == 3 && combined.NodeCount == 4 && combined.AutoRegisteredNodes == 3 && combinedGraph.Edges.Select(e => e.Relation).Distinct().Count() == 3, "adapter-three-relations-combined", combined.ErrorCode ?? "");

        ResourceGraphBuildResult twoSources = ResourceGraphAdapter.Build(new ResourceScanInput
        {
            Nodes = new[] { Node(ResourceKinds.Object, "obj_x", V), Node(ResourceKinds.Object, "obj_x", "mod:m1") },
        });
        Check(twoSources.Ok && twoSources.NodeCount == 2 && twoSources.AutoRegisteredNodes == 0, "adapter-vanilla-and-mod-same-name-distinct");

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
