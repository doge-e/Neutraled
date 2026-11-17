using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 菜单快捷键显示跟随键位表（P0-5/P1-5）。
/// 菜单项不再写死 <see cref="ToolStripMenuItem.ShortcutKeys"/> —— 那只是显示、不会读键位表，
/// 用户改绑之后文案就与事实不符（典型症状：重做菜单写 Ctrl+Y，键位表默认却是 Ctrl+Shift+Z）。
/// 这里把「这个菜单项是哪条命令」记在 Tag 里，显示字符串每次从 <see cref="Keymap.Describe(EditorCommand)"/> 现算：
/// 菜单展开时刷新（EditorForm 给每个下拉挂 DropDownOpening），快捷键对话框点「完成」后再整体刷新一次。
/// 命令被改成未绑定时显示空字符串，而不是残留旧文字。
/// </summary>
public static class MenuShortcuts
{
    /// <summary>菜单项 Tag 上的标记：记住这个项显示的是哪条命令。</summary>
    private sealed class ShortcutTag
    {
        public ShortcutTag(EditorCommand command) => Command = command;
        public EditorCommand Command { get; }
    }

    /// <summary>给菜单项绑定命令：清掉硬编码 ShortcutKeys，只显示键位表当前值。</summary>
    public static void Apply(ToolStripMenuItem? item, EditorCommand command)
    {
        if (item == null) return;
        item.ShortcutKeys = Keys.None;
        item.ShowShortcutKeys = true;
        item.Tag = new ShortcutTag(command);
        item.ShortcutKeyDisplayString = Describe(command);
    }

    /// <summary>命令当前的可显示快捷键；未绑定返回空串（菜单上就不显示快捷键了）。</summary>
    public static string Describe(EditorCommand command)
    {
        var key = Keymap.Get(command);
        return key == Keys.None ? string.Empty : Keymap.Describe(key);
    }

    /// <summary>刷新单个菜单项（不递归）。返回 false = 这不是键位菜单项。</summary>
    public static bool Refresh(ToolStripMenuItem? item)
    {
        if (item?.Tag is not ShortcutTag tag) return false;
        item.ShortcutKeyDisplayString = Describe(tag.Command);
        return true;
    }

    /// <summary>递归刷新一批菜单项，返回实际刷新的条数。</summary>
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

    /// <summary>取菜单项绑定的命令（自测/调试用）。</summary>
    public static EditorCommand? CommandOf(ToolStripMenuItem? item)
        => item?.Tag is ShortcutTag tag ? tag.Command : null;
}
