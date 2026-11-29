using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-12: a one-line description for each menu item (what it does + when to use it).
/// Kept in one table instead of adding a parameter to every <see cref="Theme.Item"/> call: there are over a hundred menu items,
/// and scattered ToolTipText assignments make it hard both to spot gaps and to revise the wording. BuildMenu calls <see cref="Apply"/> once at the end, which spreads them recursively.
/// Items not in the table (dynamic text: undo/redo with the command name, the recently opened path, Chapter N) are set where they are created;
/// <see cref="Apply"/> does not overwrite an existing description.
/// </summary>
public static class MenuHelp
{
    /// <summary>Text -> description. The key is the menu text with the &amp; mnemonic removed.</summary>
    private static readonly Dictionary<string, string> Tips = new(StringComparer.Ordinal)
    {
        // ---- Menu header ------------------------------------------------
        ["文件(F)"] = "打开 / 保存 data.win，切换游戏章节，最近打开记录与退出。",
        ["编辑(E)"] = "撤销重做、选择、剪贴板，以及快捷键与撤销上限设置。",
        ["房间(R)"] = "新建 / 复制 / 重命名 / 删除房间，图层管理与导出房间图片。",
        ["视图(V)"] = "缩放、网格与吸附、辅助对象、自动拼接、图层批量显隐与锁定。",
        ["战斗(B)"] = "给实体挂战斗 / 对话 / 剧情，以及 mod 配置、生成与导出。",
        ["帮助(H)"] = "完整快捷键与操作说明，以及版本信息。",

        // ---- File -------------------------------------------------------
        ["打开 data.win…"] = "选择一个 data.win（或任意 .win）打开。编辑前确认它属于你要改的章节：游戏文件可保存，backup 里的原版基线是只读的。",
        ["最近打开"] = "最近成功打开的文件（最多 8 条）。打不开的条目会自动从列表移除，不会弹窗打断你。",
        ["保存"] = "把当前改动写回打开的 data.win（先自动备份，5 分钟内重复保存不再叠加备份）。基线文件会被拒绝。",
        ["另存为…"] = "把当前数据写到另一个文件，原文件不动。想把改动做成副本时用它。",
        ["重新载入"] = "丢弃未保存的改动，从磁盘重新读当前文件。有未保存改动时会先确认。",
        ["退出"] = "关闭编辑器。有未保存改动时会提示，不会静默丢改动。",

        // ---- Edit -------------------------------------------------------
        ["撤销"] = "回退上一步编辑（会显示具体的命令，例如「撤销 放置 12 块瓦片」）。打开房间不会清空撤销历史。",
        ["重做"] = "恢复刚撤销的那一步。做了新的编辑后重做历史会被清空。",
        ["删除选中"] = "删除画布上选中的实例（或选中的瓦片格）。可用撤销恢复。",
        ["全选实例"] = "选中当前房间所有实例（隐藏层与锁定层不参与），批量改属性前的常用起点。",
        ["反选实例"] = "把当前选择之外的所有可见实例选上；先选好要保留的再反选，适合批量排除。",
        ["取消选择"] = "清空当前实例 / 瓦片选择。Esc 同效。",
        ["剪切"] = "把选中的实例复制到剪贴板并从房间删除；粘贴时按新 ID 生成。",
        ["复制"] = "把选中的实例复制到内部剪贴板（不写系统剪贴板），可跨房间粘贴。",
        ["粘贴"] = "把内部剪贴板里的实例粘贴进当前房间，自动分配新的实例 ID。",
        ["再制"] = "原地复制选中的实例（偏移一点并选中副本），摆重复装饰时最省事。",
        ["编辑本房间原版对话（文本覆盖）…"] = "替换本房间的原版对话文本（不改剧情结构），常用于修错字或做本地化。",
    ["按台词搜索实体（原版对话反查）…"] = "输入游戏里看到的一句台词，反查它出自哪个对象的哪个事件、跳到放置它的房间并定位到该实体。",
        ["按剧本查看对话流（跨对象）…"] = "把本房间各对象事件里的命令流（c_speaker / c_msgsetloc / c_walk…）按代码顺序展开成卡片流：带头像，能连着通读一段剧情；左上角下拉按对象切换，双击卡片回到对话编辑器。",
        ["快捷键设置…"] = "改各个编辑命令绑定的按键。改完立即生效并写入 %APPDATA%\\Neutraled\\mapedit-keys.json。",
        ["撤销上限…"] = "设置最多保留多少步撤销（10–1000，默认 100）。改小会立刻丢掉多余的旧历史。",

        // ---- Room -------------------------------------------------------
        ["新建房间（复制当前）…"] = "以当前房间为模板新建一个房间（图层与实例都复制）。需要和现有房间布局接近时用它。",
        ["新建空白房间…"] = "新建一个只有基础图层与房间尺寸的空房间，从零开始摆。",
        ["复制当前房间"] = "直接复制当前房间并追加到房间列表（不弹对话框），快速做变体。",
        ["重命名房间…"] = "改房间在 data.win 里的资源名。注意：改名后别处（门、门链、代码里的 room 引用）仍指向旧名，会找不到房间——只想改显示效果就别改名。",
        ["删除房间"] = "删除当前房间时把它从玩家流程顺序里摘掉（保存进 mod 的 removeFromOrder）。其他房间的 doorRoom 可能仍指向它，删除前先确认门链。",
        ["恢复房间到流程顺序"] = "把被摘除的房间放回玩家流程顺序，恢复它原来的位置。",
        ["导出房间图片…"] = "把当前房间按 1× 原尺寸导出成 PNG（默认只导出干净画面；需要时可以勾上网格与辅助标记）。",
        ["图层"] = "新建 / 重命名 / 排序 / 删除图层。图层深度决定谁画在上面。",
        ["新建实例层"] = "加一个实例层（放对象实例）。新实体默认放进目标图层。",
        ["新建瓦片层"] = "加一个 GMS2 原生瓦片层（可直接画图块、参与自动拼接）。",
        ["重命名图层…"] = "改图层在 data.win 里的名字，会影响引用该层名的流程。",
        ["上移图层"] = "把当前图层往前移一层（更靠近玩家看到的表面）。",
        ["下移图层"] = "把当前图层往后移一层（更靠背景）。",
        ["删除图层"] = "删除当前图层以及层上的全部内容。删之前先确认里面没有还要用的实例或图块。",

        // ---- View -------------------------------------------------------
        ["适应窗口"] = "把视图缩放到刚好放下房间内容（有实体超出房间时按内容包围盒算）。F 同效。",
        ["实际大小"] = "缩放回到 100%（1 屏像素 = 1 房间像素），核对像素级位置时用。",
        ["放大"] = "放大视图（滚轮也可）。",
        ["缩小"] = "缩小视图（滚轮也可）。",
        ["显示网格"] = "叠加显示网格线，只为对齐方便，不会写进导出的图片。",
        ["吸附网格"] = "拖动 / 放置时按网格尺寸取整，摆规整布局时打开。",
        ["显示辅助对象"] = "显示对象定义里标为不可见的辅助实例（触发器、碰撞体等），排查交互时用。",
        ["自动拼接（落笔后按规则补邻域空格）"] = "打开后落笔（含拖动与油漆桶）会按规则补 8 邻域里的空格。默认关闭，也不会覆盖已有图块；规则在「瓦片调色板 → 设为拼接块…」配置。",
        ["从选区学习自动拼接规则…"] = "用当前房间的原生瓦片布局反推邻接规则：选中一块区域（不选 = 整层），把出现率高的邻接写成约束，存进 tileset 规则 JSON。",
        ["显示全部图块层"] = "在「全部显示 / 全部隐藏」之间切换当前房间的所有图块层（不影响锁定状态）。",
        ["显示全部实例层"] = "在「全部显示 / 全部隐藏」之间切换当前房间的所有实例层（不影响锁定状态）。",
        ["锁定全部图层"] = "把当前房间所有图层设为锁定：画布不再响应选择 / 拖动 / 擦除 / 放置。只是会话状态，不写 data.win、不进撤销。",
        ["解锁全部图层"] = "解除当前房间所有图层的锁定（锁定时被摘掉的选中不会自动恢复）。",
        ["重新渲染"] = "清掉房间渲染缓存重画一遍。画面没跟上编辑时点它。",
        ["房间按剧情流程排序"] = "房间列表按玩家流程顺序分组（主线 + 支线），关掉则按 data.win 里的资源顺序。",
        ["资源浏览器（只读）…"] = "浏览 data.win 里的对象 / 精灵 / 房间等资源（只读），查资源名与 ID 时用。",
        ["代码工作区（live 脚本）"] = "F8：中心区切到代码工作区，编辑 Neutraled 的 live 脚本（语法着色、行号、补全、dr-api.log 实时日志）。Ctrl+S 存脚本而不是 data.win。左树顶部的「原版代码（只读）」是当前 data.win 反编译出来的原版逻辑：点「导出原版」生成（后台，按章缓存到 %APPDATA%\\Neutraled\\mapedit\\vanilla），双击只读打开、Ctrl+S 不会写盘；过滤框按文件名筛选，「搜原版」搜全文并双击跳到行。",

        // ---- Battle -----------------------------------------------------
        ["编辑选中实体的战斗…"] = "给选中的实体挂战斗（敌人组、回合配置等）。没选中实体时会提示先选。",
        ["编辑选中实体的对话…"] = "给选中的实体挂对话（文本、说话人、选项）。",
        ["编辑选中实体的剧情…"] = "给选中的实体挂剧情脚本（事件序列）。",
        ["编辑本房间原版对话…"] = "替换本房间的原版对话文本（不改剧情结构）。",
        ["全部战斗…"] = "列出所有已配置的战斗，集中检查与修改。",
        ["全部对话…"] = "列出所有已配置的对话。",
        ["全部剧情…"] = "列出所有已配置的剧情脚本。",
        ["Mod 设置项…"] = "编辑 mod 的元信息（名称、作者、版本等），生成 mod 时写进清单。",
        ["保存时自动生成 Mod"] = "勾选后每次保存 data.win 都顺手重新生成 mod 包，省一次手动操作。",
        ["立即重新生成 Mod…"] = "立刻按当前配置重新生成 mod 包（不保存 data.win）。",
        ["mods 清单（mods.json）…"] = "查看 / 编辑 mods.json 里登记了哪些 mod 及启停顺序。",
        ["保存战斗配置（仅写 sidecar）"] = "只把战斗 / 对话 / 剧情配置写进 sidecar 文件，不写 data.win。",
        ["导出 .ntlmod…"] = "把当前配置打包成 .ntlmod 文件，便于分发或在别的机器上安装。",
        ["安装 .ntlmod 到 mods/…"] = "把 .ntlmod 包解到游戏的 mods/ 目录并登记到 mods.json。",

        // ---- Help -------------------------------------------------------
        ["快捷键…"] = "完整快捷键与操作说明（选择、瓦片、图层、战斗等）。",
        ["关于"] = "版本与实现说明。",
    };

    /// <summary>Number of entries in the table (for the self-test: ensures coverage was not accidentally deleted).</summary>
    public static int Count => Tips.Count;

    public static IReadOnlyDictionary<string, string> All => Tips;

    /// <summary>Strips the &amp; mnemonic to get text matching the table keys.</summary>
    public static string Normalize(string? text) => (text ?? string.Empty).Replace("&", string.Empty);

    public static bool TryTip(string? text, out string tip) => Tips.TryGetValue(Normalize(text), out tip!);

    /// <summary>
    /// Recursively spreads descriptions over menu items: written only when the item is in the table and has no description yet (never overwrites the more specific wording set where the item was created).
    /// Returns how many items were filled in, so callers can chase "a menu was added but the table forgot it".
    /// </summary>
    public static int Apply(ToolStripItemCollection? items)
    {
        if (items == null) return 0;
        int applied = 0;
        foreach (ToolStripItem item in items)
        {
            if (item is ToolStripSeparator) continue;
            if (string.IsNullOrEmpty(item.ToolTipText) && TryTip(item.Text, out var tip))
            {
                item.ToolTipText = tip;
                applied++;
            }
            if (item is ToolStripMenuItem mi && mi.DropDownItems.Count > 0)
                applied += Apply(mi.DropDownItems);
        }
        return applied;
    }
}
