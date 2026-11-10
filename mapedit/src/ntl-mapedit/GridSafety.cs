using System;
using System.Linq;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// DataGridView 的防御层。
///
/// 背景（真机缺陷，2026-11-10）：战斗编辑里敌人表的「对象」是 DataGridViewComboBoxColumn，
/// 如果单元格值是下拉列表里不存在的字符串（旧 sidecar 里存了别的章节的对象名、或自检故意写的
/// obj_definitely_not_in_data_win），DataGridView 会抛 System.ArgumentException: DataGridViewComboBoxCell 值无效，
/// 且没有 DataError 处理器 → 弹 WinForms 默认错误框，整场战斗都编辑不了。
///
/// 处理原则：
///  1) 所有表格都挂 DataError：不弹默认框、不抛异常，把错误写进 Debug（--selftest 时能看到）。
///  2) 给下拉单元格写值时，值不在 Items 里就补进去（保留原值，不让用户的数据被静默改写）。
/// </summary>
internal static class GridSafety
{
    /// <summary>给表格挂上 DataError 处理器，避免默认错误对话框打断编辑。</summary>
    public static void Attach(DataGridView? grid)
    {
        if (grid == null) return;
        grid.DataError += (_, e) =>
        {
            // ThrowException=false 是官方推荐的"替换默认对话框"方式；Value 保留在单元格里，
            // 用户仍能看到原值，只是下拉列表里没有对应项（下一次 SetComboValue 会补进去）。
            e.ThrowException = false;
            System.Diagnostics.Debug.WriteLine(
                $"[grid] {e.Context}: {e.Exception?.GetType().Name}: {e.Exception?.Message}");
        };
    }

    /// <summary>
    /// 给 ComboBox 单元格写值：值不存在时先补进 Items，再赋值。
    /// 用于加载 sidecar / 导入数据，保证旧数据或跨章节对象名不会让表格崩掉。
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

    /// <summary>按列名写 ComboBox 值（列名不存在时退化为普通赋值）。</summary>
    public static void SetComboValue(DataGridViewRow? row, string columnName, string? value)
    {
        if (row?.DataGridView == null) return;
        var col = row.DataGridView.Columns[columnName];
        if (col == null) return;
        SetComboValue(row, col.Index, value);
    }
}
