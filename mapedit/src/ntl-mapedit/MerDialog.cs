namespace NtlMapEdit;

/// <summary>
/// MessageBox.Show wrapper that runs the text and caption through <see cref="MerLang"/> first.
/// Call sites use this instead of MessageBox directly so dialogs follow the editor language;
/// the overload set mirrors the MessageBox.Show shapes the editor actually uses.
/// </summary>
internal static class MerDialog
{
    public static DialogResult Show(string text)
        => MessageBox.Show(MerLang.T(text));

    public static DialogResult Show(string text, string caption)
        => MessageBox.Show(MerLang.T(text), MerLang.T(caption));

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons)
        => MessageBox.Show(MerLang.T(text), MerLang.T(caption), buttons);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        => MessageBox.Show(MerLang.T(text), MerLang.T(caption), buttons, icon);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        => MessageBox.Show(MerLang.T(text), MerLang.T(caption), buttons, icon, defaultButton);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton, MessageBoxOptions options)
        => MessageBox.Show(MerLang.T(text), MerLang.T(caption), buttons, icon, defaultButton, options);

    public static DialogResult Show(IWin32Window? owner, string text)
        => MessageBox.Show(owner, MerLang.T(text));

    public static DialogResult Show(IWin32Window? owner, string text, string caption)
        => MessageBox.Show(owner, MerLang.T(text), MerLang.T(caption));

    public static DialogResult Show(IWin32Window? owner, string text, string caption, MessageBoxButtons buttons)
        => MessageBox.Show(owner, MerLang.T(text), MerLang.T(caption), buttons);

    public static DialogResult Show(IWin32Window? owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        => MessageBox.Show(owner, MerLang.T(text), MerLang.T(caption), buttons, icon);

    public static DialogResult Show(IWin32Window? owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        => MessageBox.Show(owner, MerLang.T(text), MerLang.T(caption), buttons, icon, defaultButton);

    public static DialogResult Show(IWin32Window? owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton, MessageBoxOptions options)
        => MessageBox.Show(owner, MerLang.T(text), MerLang.T(caption), buttons, icon, defaultButton, options);
}
