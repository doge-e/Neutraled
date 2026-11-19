# 原版代码改写（codeOverrides）

MER 里现在可以改写**原版游戏自己的 GML 代码**（对象事件 / 脚本 / 房间创建代码），
保存后记进 mod，部署时编译进 `data.win`。这一页说明它到底改了什么、存在哪、怎么生效、怎么撤销。

## 1. 链路（和战斗/对话/文本覆盖同构）

```
MER 里编辑代码
  → <data.win>.ntlbattle.json         sidecar，字段 codeOverrides[]
  → Neutraled/mods/<id>/<author>/<chapter>/
        mod.json  的 "codeOverrides": [{ "name": <code 条目名>, "file": "objects/code/<名>.gml" }]
        objects/code/<名>.gml          完整 GML 源
  → ntl-gui --deploy --chapter chapterN --force
        builder/Injector.cs  ApplyCodeOverrides()（阶段 2.7c）
        data.Code.ByName(名) → CodeImportGroup.QueueReplace(code, 源) → 重新编译
  → chapterN_windows/data.win
```

**MER 里点「保存代码改写」不碰 data.win**，只写 sidecar；界面会标「已改写（未部署）」。
要让游戏里真的变，还得 生成 mod → 部署该章。

## 2. 为什么走 mod 而不是直接改 data.win

- `--deploy --force` 是从原版备份重新生成的，直接改 data.win 会被下一次部署覆盖。改动必须记进 mod 才幂等。
- GML 编译后长度会变，**没法就地改字节**，只能整条 code entry 重新生成。
- 部署可逆（`--restore-chapter`），改动归属可见（哪条改动来自哪个 mod）。
- 走独立段而不是 `objects` 段：`objects` 是「新建对象/补挂事件」，对既有对象要连
  sprite/parent/depth/visible 一起声明，容易误伤；而且它按对象名找，改不了
  `gml_Script_*`、`gml_RoomCC_*` 这类不属于对象事件的条目。`codeOverrides` 只按 code entry 名定位。

## 3. 阶段顺序（为什么放在 2.7c）

`ApplyCodeOverrides` 在 `Injector` 的「2.7b 房间差分」之后、`group.Import(true)`（首次编译）之前。
之后的输入重定向（5.34 `RedirectInputFunctions`）、头像绘制重定向（5.36 `RedirectFaceDraw`）
反编译时看到的就是**你改过的代码**，增强补丁照样作用其上，不会出现「我们的改写盖掉你的改动」。

## 4. 找不到条目会怎样

`codeOverrides` 只改**已存在**的条目：名字写错、该章没有这个 code entry 时，
部署日志打 `[警告] ... data.win 里没有代码条目 <名>（只能改已存在的条目，不会新建）`，
计数进「条目不存在」。**不会**悄悄新建一条没人调用的死代码。

## 5. 语法错误在哪报

MER 不做编译校验（只记录源文件）。真正的编译在部署期，`CodeImportGroup` 编译失败会让部署
响亮失败并打印出错的条目与行；不会静默把旧代码留在产物里。

## 6. 在哪里编辑

- 画布右键实体 →「编辑此实体的原版交互（代码+对白）…」→ 右侧代码框，可编辑。
- 属性面板「原版交互」→ 同一入口。
- 侧栏「实例创建代码 / 预创建代码 / 房间创建代码」→ 同一个可编辑窗口。
- 菜单「编辑 → 按台词搜索实体…」跳进对话编辑器后，也能从这里改到对应对象的代码。

代码框：带行号、默认自动换行（`自动换行` 可关）、Tab 插 4 空格，
底部「保存代码改写」/「还原此条目」，右上角实时显示该条目是否已被改写。

## 7. 撤销

- 单条目：窗口里点「还原此条目」，或把代码改回原文再保存（内容与原版一致时会自动删除记录）。
- 整章：`ntl-gui --restore-chapter chapterN` 回到原版，再按需重新部署。

## 8. 自测

`mapedit mapedit-test` 里有 10 条 `codeover:` 断言（记录 / 归一 / 相同内容不重复写 / 撤销 / sidecar 往返）。
部署侧实测：往 `obj_debug_xy` 的 Create_0 塞一句 `show_debug_message("NTLOVERRIDE123")`，
部署后该字符串出现在 `chapter2_windows\data.win` 字节里，删掉 mod 重新部署后消失。
