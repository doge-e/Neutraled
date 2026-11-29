// Minimal Neutraled plugin sample — compile it to SampleHello.dll and drop it in this directory (plugin.json's entry points at it).
//
// Build (from the repository root):
//   dotnet build sdk\samples\SampleHello\SampleHello.csproj -c Release
//   the output is copied back here automatically: plugins\sample-hello\SampleHello.dll
//
// SDK referenced: sdk\Neutraled.PluginSdk\Neutraled.PluginSdk.csproj (output AssemblyName = ntl-builder).
// Base class: Neutraled.Builder.PluginBase (you can also implement Neutraled.Builder.INeutraledPlugin directly).
using System.Text.Json;
using Neutraled.Builder;

namespace SampleHello;

public sealed class HelloPlugin : PluginBase
{
    public override string Id => "sample-hello";

    /// <summary>Hooks this plugin actually handles (for display only; other hooks still reach OnHook, where the base class returns 0).</summary>
    protected override IReadOnlyList<string> Hooks => new[]
    {
        PluginHooks.BeforeDeploy, PluginHooks.AfterImport
    };

    public override void OnInit(IPluginContext ctx)
        => ctx.Log("Sample plugin loaded, language=" + ctx.Language);

    public override void OnShutdown(IPluginContext ctx)
        => ctx.Log("Sample plugin unloaded");

    public override int OnHook(string hook, IPluginContext ctx)
    {
        if (hook == PluginHooks.BeforeDeploy)
        {
            ctx.Log("Before deploy: payload = " + (ctx.Data ?? "(empty)"));
            ctx.SetResult(JsonSerializer.Serialize(new { ok = true, note = "the sample plugin does not veto deploy" }));
            return 0;   // non-zero = abort the deploy
        }
        if (hook == PluginHooks.AfterImport)
            ctx.Log("Import done: " + (ctx.Data ?? "(empty)"));
        return 0;
    }
}
