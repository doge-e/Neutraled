using System.Runtime.CompilerServices;

namespace NtlMapEdit;

/// <summary>
/// Run-time localization of the editor UI.
/// The sources keep English literals (the editor is developed in English); with the language set to Chinese
/// (the default) the strings recorded in <see cref="MerStrings.Zh"/> are swapped back when a form is shown.
/// Switching the language re-walks every open form, so no restart is needed.
/// Only presentation text is touched: Control.Text, ToolStripItem.Text/ToolTipText and column headers.
/// Nothing here reads or writes data.win, the document model or the undo history.
/// </summary>
internal static class MerLang
{
    public const string Chinese = "zh";
    public const string English = "en";
    public const string DefaultLanguage = Chinese;

    // The English text a control/menu item/column carried before we translated it. Keeping it lets the
    // language switch back without a restart, and lets us notice when code replaced the text later.
    private static readonly ConditionalWeakTable<Control, string> ControlSource = new();
    private static readonly ConditionalWeakTable<ToolStripItem, string> ItemTextSource = new();
    private static readonly ConditionalWeakTable<ToolStripItem, string> ItemTipSource = new();
    private static readonly ConditionalWeakTable<DataGridViewColumn, string> GridColumnSource = new();
    private static readonly ConditionalWeakTable<ColumnHeader, string> ListColumnSource = new();

    public static string Current { get; private set; } = DefaultLanguage;

    public static bool IsChinese => Current == Chinese;

    public static int StringCount => MerStrings.Zh.Count;

    /// <summary>Raised after the language actually changed (menus use it to refresh their check marks).</summary>
    public static event Action? Changed;

    /// <summary>
    /// Put this into a menu item's Tag to keep its text verbatim in both languages: a language picker must
    /// always read the same, whatever the active language is. Tooltips are still translated.
    /// </summary>
    public static readonly object SkipTag = new();

    public static string Normalize(string? code)
        => string.Equals(code, English, StringComparison.OrdinalIgnoreCase) ? English : Chinese;

    /// <summary>Set the active language without touching open forms (startup path).</summary>
    public static void Init(string? code) => Current = Normalize(code);

    /// <summary>Translate one English literal; unknown strings (paths, protocol words, data) come back unchanged.</summary>
    public static string T(string english)
    {
        if (english.Length == 0) return english;
        if (Current == Chinese && MerStrings.Zh.TryGetValue(english, out var zh)) return zh;
        return english;
    }

    public static string T(string english, params object?[] args) => string.Format(T(english), args);

    /// <summary>True when the string has a recorded Chinese form (used by the self-test and diagnostics).</summary>
    public static bool HasTranslation(string? english)
        => english != null && MerStrings.Zh.ContainsKey(english);

    /// <summary>Switch language, re-apply to every open form and remember the choice.</summary>
    public static void SetLanguage(string? code, bool persist = true)
    {
        var next = Normalize(code);
        if (next != Current)
        {
            Current = next;
            ApplyAll();
            Changed?.Invoke();
        }
        if (persist) SaveLanguage(next);
    }

    /// <summary>Persist the language into the editor settings file (leaves every other setting alone).</summary>
    public static void SaveLanguage(string? code)
    {
        try
        {
            var st = StartupSettings.Load();
            st.Language = Normalize(code);
            st.Save();
        }
        catch
        {
            // A read-only or broken settings file must never break the editor; the in-memory choice still works.
        }
    }

    /// <summary>Re-apply the current language to every open form (UI thread only).</summary>
    public static void ApplyAll()
    {
        foreach (Form form in Application.OpenForms)
        {
            ApplyLanguage(form);
        }
    }

    /// <summary>Localize (Chinese) or restore (English) one form and everything under it.</summary>
    public static void ApplyLanguage(Control root)
    {
        if (Current == Chinese) Localize(root);
        else Restore(root);
    }

    // ---- localization -------------------------------------------------------

    private static void Localize(Control c)
    {
        if (c is Form or GroupBox or Label or LinkLabel or Button or CheckBox or RadioButton or TabPage)
        {
            LocalizeControlText(c);
        }

        if (c is ToolStrip strip) LocalizeItems(strip.Items);

        if (c is ListView lv)
        {
            foreach (ColumnHeader h in lv.Columns) LocalizeListHeader(h);
        }

        if (c is DataGridView dg)
        {
            foreach (DataGridViewColumn col in dg.Columns) LocalizeGridColumn(col);
        }

        foreach (Control child in c.Controls) Localize(child);

        // Context menus hang off a property, not the control tree, so they need their own visit.
        if (c.ContextMenuStrip is { } cm) LocalizeItems(cm.Items);
    }

    private static void LocalizeControlText(Control c)
    {
        var current = c.Text;
        if (string.IsNullOrEmpty(current)) return;
        var source = Resolve(current, ControlSource.TryGetValue(c, out var prev) ? prev : null);
        ControlSource.Remove(c);
        ControlSource.Add(c, source);
        var translated = T(source);
        if (!string.Equals(translated, current, StringComparison.Ordinal)) c.Text = translated;
    }

    private static void LocalizeItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            LocalizeItem(item);
            if (item is ToolStripDropDownItem drop && drop.HasDropDownItems) LocalizeItems(drop.DropDownItems);
        }
    }

    private static void LocalizeItem(ToolStripItem item)
    {
        if (item is ToolStripSeparator) return;

        var text = item.Text;
        if (!string.IsNullOrEmpty(text) && !ReferenceEquals(item.Tag, SkipTag))
        {
            var source = Resolve(text, ItemTextSource.TryGetValue(item, out var prev) ? prev : null);
            ItemTextSource.Remove(item);
            ItemTextSource.Add(item, source);
            var translated = T(source);
            if (!string.Equals(translated, text, StringComparison.Ordinal)) item.Text = translated;
        }

        var tip = item.ToolTipText;
        if (!string.IsNullOrEmpty(tip))
        {
            var source = Resolve(tip, ItemTipSource.TryGetValue(item, out var prev) ? prev : null);
            ItemTipSource.Remove(item);
            ItemTipSource.Add(item, source);
            var translated = T(source);
            if (!string.Equals(translated, tip, StringComparison.Ordinal)) item.ToolTipText = translated;
        }
    }

    private static void LocalizeGridColumn(DataGridViewColumn col)
    {
        var current = col.HeaderText;
        if (string.IsNullOrEmpty(current)) return;
        var source = Resolve(current, GridColumnSource.TryGetValue(col, out var prev) ? prev : null);
        GridColumnSource.Remove(col);
        GridColumnSource.Add(col, source);
        var translated = T(source);
        if (!string.Equals(translated, current, StringComparison.Ordinal)) col.HeaderText = translated;
    }

    private static void LocalizeListHeader(ColumnHeader h)
    {
        var current = h.Text;
        if (string.IsNullOrEmpty(current)) return;
        var source = Resolve(current, ListColumnSource.TryGetValue(h, out var prev) ? prev : null);
        ListColumnSource.Remove(h);
        ListColumnSource.Add(h, source);
        var translated = T(source);
        if (!string.Equals(translated, current, StringComparison.Ordinal)) h.Text = translated;
    }

    /// <summary>
    /// Returns the English text a piece of UI should be translated from. If code replaced our translation
    /// since the last pass, the new text becomes the new source (otherwise a stale source would win).
    /// </summary>
    private static string Resolve(string current, string? previousSource)
    {
        if (previousSource == null) return current;
        return string.Equals(current, T(previousSource), StringComparison.Ordinal) ? previousSource : current;
    }

    // ---- restore (English) --------------------------------------------------

    private static void Restore(Control c)
    {
        if (c is Form or GroupBox or Label or LinkLabel or Button or CheckBox or RadioButton or TabPage)
        {
            if (ControlSource.TryGetValue(c, out var src) && !string.Equals(c.Text, src, StringComparison.Ordinal)) c.Text = src;
        }

        if (c is ToolStrip strip) RestoreItems(strip.Items);

        if (c is ListView lv)
        {
            foreach (ColumnHeader h in lv.Columns)
            {
                if (ListColumnSource.TryGetValue(h, out var src) && !string.Equals(h.Text, src, StringComparison.Ordinal)) h.Text = src;
            }
        }

        if (c is DataGridView dg)
        {
            foreach (DataGridViewColumn col in dg.Columns)
            {
                if (GridColumnSource.TryGetValue(col, out var src) && !string.Equals(col.HeaderText, src, StringComparison.Ordinal)) col.HeaderText = src;
            }
        }

        foreach (Control child in c.Controls) Restore(child);

        if (c.ContextMenuStrip is { } cm) RestoreItems(cm.Items);
    }

    private static void RestoreItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            if (item is ToolStripSeparator) continue;
            if (!ReferenceEquals(item.Tag, SkipTag) && ItemTextSource.TryGetValue(item, out var textSrc) && !string.Equals(item.Text, textSrc, StringComparison.Ordinal)) item.Text = textSrc;
            if (ItemTipSource.TryGetValue(item, out var tipSrc) && !string.Equals(item.ToolTipText, tipSrc, StringComparison.Ordinal)) item.ToolTipText = tipSrc;
            if (item is ToolStripDropDownItem drop && drop.HasDropDownItems) RestoreItems(drop.DropDownItems);
        }
    }
}
