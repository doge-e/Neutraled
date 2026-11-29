// Second sample plugin: demonstrates "declared hooks + permission self-checks + config read/write".
// Difference from sample-hello: it is not developed inside plugins\ but packaged as a .ntlplugin file,
// installed with ntl-gui.exe --plugin-install <package> — which is also how third-party plugins are normally distributed.
using Neutraled.Builder;

namespace SampleClock;

public sealed class ClockPlugin : PluginBase
{
    public override string Id => "sample-clock";

    /// <summary>The 3 hooks this plugin actually handles; --plugin-hooks registers them as one register line.</summary>
    protected override IReadOnlyList<string> Hooks => new[]
    {
        PluginHooks.BeforeDeploy, PluginHooks.AfterDeploy, PluginHooks.BeforeExit
    };

    public override void OnInit(IPluginContext ctx)
    {
        // Permissions are declarative: HasPermission is false when plugin.json does not list files.read,
        // and calling ReadConfig then gets refused by the host, leaving a "missing permission" entry in the log.
        var last = ctx.HasPermission(PluginPermissions.FilesRead) ? ctx.ReadConfig("clock.last") : null;
        ctx.Log("Sample clock plugin loaded; last record=" + (last ?? "(none)"));
    }

    public override void OnShutdown(IPluginContext ctx) => ctx.Log("Sample clock plugin unloaded");

    public override int OnHook(string hook, IPluginContext ctx)
    {
        if (hook == PluginHooks.BeforeExit)
        {
            if (ctx.HasPermission(PluginPermissions.FilesWrite))
                ctx.WriteConfig("clock.last", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            ctx.Log("Exit hook: time recorded");
            return 0;   // non-zero = abort the exit
        }
        if (hook == PluginHooks.BeforeDeploy || hook == PluginHooks.AfterDeploy)
            ctx.Log(hook + " payload length=" + (ctx.Data?.Length ?? 0));
        return 0;
    }
}
