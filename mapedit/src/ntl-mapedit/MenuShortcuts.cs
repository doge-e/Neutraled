using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Menu shortcut display follows the keymap (P0-5/P1-5).
/// Menu items no longer hardcode <see cref="ToolStripMenuItem.ShortcutKeys"/> — that only displays a value and does not read the keymap,
/// so after the user rebinds, the text no longer matches reality (typical symptom: the Redo menu says Ctrl+Y while the keymap defaults to Ctrl+Shift+Z).
/// Instead this records "which command this menu item is" in its Tag, and computes the display string each time from <see cref="Keymap.Describe(EditorCommand)"/>:
/// Refreshed when a menu opens (EditorForm hooks DropDownOpening on every drop-down), and refreshed as a whole once the shortcut dialog's "Done" is clicked.
/// When a command is unbound it shows an empty string instead of stale text.
/// </summary>
public static class MenuShortcuts
{
    /// <summary>Marker on a menu item's Tag: remembers which command this item displays.</summary>
    private sealed class ShortcutTag
    {
        public ShortcutTag(EditorCommand command) => Command = command;
        public EditorCommand Command { get; }
    }

    /// <summary>Binds a command to a menu item: clears the hardcoded ShortcutKeys, shows only the keymap's current value.</summary>
    public static void Apply(ToolStripMenuItem? item, EditorCommand command)
    {
        if (item == null) return;
        item.ShortcutKeys = Keys.None;
        item.ShowShortcutKeys = true;
        item.Tag = new ShortcutTag(command);
        item.ShortcutKeyDisplayString = Describe(command);
    }

    /// <summary>Current displayable shortcut for a command; empty string when unbound (then the menu shows no shortcut at all).</summary>
    public static string Describe(EditorCommand command)
    {
        var key = Keymap.Get(command);
        return key == Keys.None ? string.Empty : Keymap.Describe(key);
    }

    /// <summary>Refreshes a single menu item (non-recursive). Returns false = this is not a keymap menu item.</summary>
    public static bool Refresh(ToolStripMenuItem? item)
    {
        if (item?.Tag is not ShortcutTag tag) return false;
        item.ShortcutKeyDisplayString = Describe(tag.Command);
        return true;
    }

    /// <summary>Recursively refreshes a batch of menu items; returns how many were actually refreshed.</summary>
    public static int RefreshAll(ToolStripItemCollection? items)
    {
        if (items == null) return 0;
        int refreshed = 0;
        foreach (ToolStripItem item in items)
        {
            if (item is not ToolStripMenuItem menu) continue;
            if (Refresh(menu)) refreshed++;
            refreshed += RefreshAll(menu.DropDownItems);
        }
        return refreshed;
    }

    /// <summary>Gets the command bound to a menu item (for self-test/debugging).</summary>
    public static EditorCommand? CommandOf(ToolStripMenuItem? item)
        => item?.Tag is ShortcutTag tag ? tag.Command : null;
}
