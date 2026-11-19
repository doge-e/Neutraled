# 原版对话头像替换（faces/）

让**不重新打包 data.win** 就能换掉原版对话头像的图：游戏启动/进章时读
`Neutraled/faces/index.json`，把指定的 sprite 换成同目录下的 PNG。

## 机制

1. 部署期 `builder/Injector.cs` 的 `RedirectFaceDraw` 把 `gml_Object_obj_face_*` 里所有
   `draw_sprite_ext(...)` 改写成 `ntl_face_draw(...)`（部署日志：`头像绘制重定向: 1 个事件 / N 处调用`）。
2. 运行期 `api/ntl_face_scan.gml`（由 `ntl_live_init` 最先调用）读 `index.json`，
   对每个条目 `sprite_add` 一张 PNG，登记到 `global.ntl_face_swap`。
3. `api/ntl_face_draw.gml` 绘制时先查 `"<sprite名>#<sub>"`，再查 `"<sprite名>#-1"`；
   命中就用替换图，未命中按原样绘制。`fc == 0`（无名氏/无头像）本来就不画，不受影响。

所以：**换图不用重新部署**，只要改 `index.json` / 换 PNG，然后重进章节（或热重载）即可。
但**第一次启用**这套机制必须部署一次（`--deploy --chapter chapterN --force`）。

## faces/index.json

```json
{
  "version": 1,
  "swaps": [
    { "sprite": "spr_face_t5", "sub": -1, "file": "toriel_happy.png" },
    { "sprite": "spr_face_sans2", "sub": 0, "file": "sans_eye.png" }
  ]
}
```

| 字段 | 说明 |
|---|---|
| `sprite` | data.win 里的 sprite 名（见下面「怎么找名字」） |
| `sub` | `-1` = 整张 sprite 替换（推荐）；`N` = 只替换第 N 帧，其余帧保持原版 |
| `file` | `Neutraled/faces/` 下的 PNG 文件名 |

注意：
- 图建议与原图同尺寸（多数脸 48x48 左右，Toriel 的 `spr_face_t*` 是 44x40）。尺寸不同会按
  sprite 的 origin 直接画，可能位移。
- 只影响 **`obj_face` 画出来的对话头像**。sprite 图标的 YES/NO、菜单里的脸、战斗里的立绘都走别的绘制。
- 一个 `sprite` 在多章里同名 ≠ 同 id，但**按名字匹配**，所以跨章通用。

## 怎么找名字

- **MER**：对话编辑器「头像」列的 tooltip、或「改头像…」对话框里会显示 `\F<字符>`/`\E<字符>`；
  想查具体 sprite，看 `chapterN` 的 `assets.tsv`（dump 产物）或
  `builder/Program.cs --asset-guard`。
- **对象代码**：`obj_face` 的 Draw 事件按 `global.fc`（说话人）分支给 `face` 赋值，例如 ch2：
  ```
  if (global.fc == 4) { face = 556; if (global.fe == 5) face = 561; ... }
  ```
  556 → `spr_face_t0`、561 → `spr_face_t5`（Toriel 第 5 表情）。
- 现场读数：agent 模式 `eval gml.var_get("obj_face", "face")` 能直接看到当前在画哪个 sprite 索引，
  再用 assets.tsv 反查名字。

## 还原

删掉 `faces/index.json`（或把 `swaps` 置空）→ 重进章节。`ntl_face_scan` 读到 0 条就把
`global.ntl_face_on` 置 0，全部按原版绘制。

## 已知限制

- `fc == 0`（无头像说话人）不画脸，也不会被替换。
- ch5 的说话人由 `c_speaker` / `c_facenext` 命令流决定，但最终仍走 `obj_face` + `\F`/`\E`，
  所以替换同样生效。
- PNG 是 `sprite_add` 单帧载入，不支持动画；需要动画就做多张不同 sprite 的替换。
