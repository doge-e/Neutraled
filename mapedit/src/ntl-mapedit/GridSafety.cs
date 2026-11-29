using System;
using System.Linq;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Defensive layer for DataGridView.
///
/// Background (real-device defect, 2026-11-10): the enemy table's "object" column in battle editing is a DataGridViewComboBoxColumn,
/// and if a cell value is a string not in the drop-down list (an old sidecar storing another chapter's object name, or the self-test deliberately writing
/// obj_definitely_not_in_data_win), DataGridView throws System.ArgumentException: DataGridViewComboBoxCell value is not valid,
/// and with no DataError handler → WinForms pops its default error dialog and the whole battle becomes uneditable.
///
/// Principles:
///  1) Every grid gets a DataError handler: no default dialog, no exception, the error goes to Debug (visible with --selftest).
///  2) When writing a value to a combo cell, add it to Items if missing (keep the value, never silently rewrite user data).
/// </summary>
internal static class GridSafety
{
    /// <summary>Attaches a DataError handler to a grid so the default error dialog cannot interrupt editing.</summary>
    public static void Attach(DataGridView? grid)
    {
        if (grid == null) return;
        grid.DataError += (_, e) =>
        {
            // ThrowException=false is the documented way to replace the default dialog; the Value stays in the cell,
            // so users still see the original value, it is just absent from the list (the next SetComboValue adds it).
            e.ThrowException = false;
            System.Diagnostics.Debug.WriteLine(
                $"[grid] {e.Context}: {e.Exception?.GetType().Name}: {e.Exception?.Message}");
        };
    }

    /// <summary>
    /// Writes a value to a ComboBox cell: adds it to Items first if missing, then assigns.
    /// Used when loading sidecars / importing data, so old data or cross-chapter object names cannot break the grid.
    /// </summary>
    public static void SetComboValue(DataGridViewRow? row, int columnIndex, string? value)
    {
        if (row?.DataGridView == null || columnIndex < 0 || columnIndex >= row.Cells.Count) return;
        if (value == null) return;
        if (row.DataGridView.Columns[columnIndex] is DataGridViewComboBoxColumn col)
        {
            bool exists = col.Items.Cast<object?>().Any(it => string.Equals(it?.ToString(), value, StringComparison.Ordinal));
            if (!exists) col.Items.Add(value);
        }
        row.Cells[columnIndex].Value = value;
    }

    /// <summary>Writes a ComboBox value by column name (falls back to a plain assignment if the column is missing).</summary>
    public static void SetComboValue(DataGridViewRow? row, string columnName, string? value)
    {
        if (row?.DataGridView == null) return;
        var col = row.DataGridView.Columns[columnName];
        if (col == null) return;
        SetComboValue(row, col.Index, value);
    }
}
