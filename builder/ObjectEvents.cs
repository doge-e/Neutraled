using UndertaleModLib.Models;

namespace Neutraled.Builder;

/// <summary>The **single** mapping table of event type names ↔ EventType + code entry naming convention.
/// Shared by three places (previously each had its own switch, prone to divergence):
///   1) Injector segment 2.6: create objects and bind event code per the objects declarations in mod.json;
///   2) LayerFromBase: write "new objects/new events" as objects declarations in mod.json;
///   3) --probe-object: print an object's event bindings for evidence/regression.
/// The naming convention comes from GameMaker itself: gml_Object_&lt;object name&gt;_&lt;event name&gt;_&lt;subtype&gt;
/// (object names may contain underscores, so parsing must split **right to left**).</summary>
public static class ObjectEvents
{
    /// <summary>Event name → EventType. Aliases (BeginStep/EndStep/DrawGUI) are just different subtype spellings of the same EventType.</summary>
    private static readonly (string Name, EventType Type)[] Table =
    {
        ("Create", EventType.Create),
        ("Destroy", EventType.Destroy),
        ("Alarm", EventType.Alarm),
        ("Step", EventType.Step),
        ("BeginStep", EventType.Step),      // Step subtype 1
        ("EndStep", EventType.Step),        // Step subtype 2
        ("Draw", EventType.Draw),
        ("DrawGUI", EventType.Draw),        // Draw subtype 64
        ("Collision", EventType.Collision),
        ("Keyboard", EventType.Keyboard),
        ("Mouse", EventType.Mouse),
        ("Other", EventType.Other),
        ("KeyPress", EventType.KeyPress),
        ("KeyRelease", EventType.KeyRelease),
        ("Trigger", EventType.Trigger),
        ("CleanUp", EventType.CleanUp),
        ("Gesture", EventType.Gesture),
        ("PreCreate", EventType.PreCreate),
    };

    /// <summary>Supported event names (for warning text).</summary>
    public static string Supported => string.Join("/", Table.Select(t => t.Name));

    /// <summary>Event name → EventType (case-insensitive). Unknown names return false (callers must warn loudly, do not guess).</summary>
    public static bool TryParse(string? name, out EventType type)
    {
        type = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var (n, t) in Table)
        {
            if (string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase)) { type = t; return true; }
        }
        return false;
    }

    /// <summary>EventType (+ subtype) → event name: for printing/evidence (reverse of TryParse; aliases resolve to the canonical name).</summary>
    public static string TypeName(EventType type, int subtype)
    {
        if (type == EventType.Step) return subtype == 1 ? "BeginStep" : subtype == 2 ? "EndStep" : "Step";
        if (type == EventType.Draw) return subtype == 64 ? "DrawGUI" : "Draw";
        foreach (var (n, t) in Table) if (t == type) return n;
        return type.ToString();
    }

    /// <summary>Code entry name (GameMaker convention).</summary>
    public static string CodeName(string objectName, string typeName, int subtype)
        => "gml_Object_" + objectName + "_" + typeName + "_" + subtype;

    /// <summary>
    /// gml_Object_&lt;object&gt;_&lt;event name&gt;_&lt;subtype&gt; → (object name, event name, subtype).
    /// ★ Split right to left: object names contain underscores themselves (obj_dojo_act_projectile); splitting from the left shreds the object name.
    /// Not an object event entry (e.g. gml_Script_*) or unknown event name → false.</summary>
    public static bool TrySplitCodeName(string codeName, out string objectName, out string typeName, out int subtype)
    {
        objectName = ""; typeName = ""; subtype = 0;
        const string prefix = "gml_Object_";
        if (string.IsNullOrEmpty(codeName) || !codeName.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var rest = codeName.Substring(prefix.Length);
        int i = rest.LastIndexOf('_');                       // Underscore before the subtype
        if (i <= 0 || i == rest.Length - 1) return false;
        if (!int.TryParse(rest.Substring(i + 1), out subtype)) return false;

        int j = rest.LastIndexOf('_', i - 1);                // Underscore before the event name
        int typeStart = j < 0 ? 0 : j + 1;
        typeName = rest.Substring(typeStart, i - typeStart);
        objectName = j < 0 ? "" : rest.Substring(0, j);
        if (objectName.Length == 0) return false;
        return TryParse(typeName, out _);
    }
}
