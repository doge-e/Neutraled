namespace Neutraled.Builder;

/// <summary>Object event hooks — let a mod intercept **any event of any object** (Create / Step / Draw / Alarm / Other…).
///
/// Difference from function hooks:
///   function hooks intercept "script functions", whereas this mechanism intercepts "an object's event code".
///   Object events are not functions, so they cannot be renamed and wrapped — instead code is **inserted before and after**:
///
///     // Inserted at the start of the event code:
///     var _ntlOev = ntl_oev_run("obj_xxx", "Step_0", id, "pre");
///     if (_ntlOev[0] == 1) exit;          // override mode → skip the original event code
///
///     ... (original event code) ...
///
///     // Appended at the end:
///     ntl_oev_run("obj_xxx", "Step_0", id, "post");
///
/// mod.json declaration:
///   "object_hooks": [
///     { "object": "obj_kris", "event": "Step_0", "mode": "pre", "handler": "hooks/kris_step.lua" }
///   ]
/// </summary>
public static class ObjectHooks
{
    public sealed class Decl
    {
        public string Object = "";
        public string Event = "";
        public string Mode = "pre";
        public string Handler = "";
        public string ModId = "";
        public string ModDir = "";
    }

    public static List<Decl> Collect(List<ModEntry> mods)
    {
        var list = new List<Decl>();
        foreach (var m in mods)
        {
            var json = Path.Combine(m.Dir, "mod.json");
            if (!File.Exists(json)) continue;
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json),
                    new System.Text.Json.JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = System.Text.Json.JsonCommentHandling.Skip
                    });
                if (!doc.RootElement.TryGetProperty("object_hooks", out var arr)) continue;
                if (arr.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                foreach (var e in arr.EnumerateArray())
                {
                    var d = new Decl
                    {
                        ModId = m.Id,
                        ModDir = m.Dir,
                        Object = e.TryGetProperty("object", out var o) ? (o.GetString() ?? "") : "",
                        Event = e.TryGetProperty("event", out var ev) ? (ev.GetString() ?? "") : "",
                        Mode = e.TryGetProperty("mode", out var md) ? (md.GetString() ?? "pre") : "pre",
                        Handler = e.TryGetProperty("handler", out var h) ? (h.GetString() ?? "") : ""
                    };
                    if (d.Object != "" && d.Event != "") list.Add(d);
                }
            }
            catch { }
        }
        return list;
    }
}
