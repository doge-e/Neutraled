using System;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// In-place refresh for the multi-selection bulk property boxes (task 20).
///
/// The bulk fields used to call RebuildInspector after every commit, which disposes and recreates the whole
/// property panel. The measurable consequences in the real editor were: after pressing Enter in X the focus
/// dropped to the form (Pane), and clicking the next field (Scale X) ended up focused on Y, because the box the
/// user had just clicked was destroyed by the deferred rebuild. Rolling the panel also snapped back to the top.
///
/// A bulk commit only changes the one field that was committed (EditorDocument.SetAll writes a single property),
/// so nothing else in the panel goes stale. The box is therefore updated in place: new text, placeholder cleared
/// (the value is uniform again), caret at the end so the user can keep typing.
/// </summary>
internal static class BulkFieldRefresh
{
    /// <summary>Same format as the box was prefilled with, so a committed value looks identical to a reloaded one.</summary>
    public static string ForInt(int value) => value.ToString();

    /// <summary>Matches <c>value.ToString("0.###")</c> used when the field is built (trailing zeros trimmed).</summary>
    public static string ForFloat(float value) => value.ToString("0.###");

    /// <summary>Matches the <c>#RRGGBB</c> form used when the field is built; alpha is not shown.</summary>
    public static string ForColor(uint argb) => "#" + (argb & 0xFFFFFFu).ToString("X6");

    /// <summary>
    /// Writes the committed value into a live box without rebuilding it. Clearing the placeholder matters:
    /// after the commit every selected instance shares the value, so "(multiple values)" would be a lie.
    /// The caret goes to the end so continued typing appends instead of replacing an invisible selection.
    /// </summary>
    public static void Apply(TextBox box, string text)
    {
        if (box == null) throw new ArgumentNullException(nameof(box));
        text ??= "";
        box.PlaceholderText = "";
        box.Text = text;
        box.SelectionStart = text.Length;
        box.SelectionLength = 0;
    }
}
