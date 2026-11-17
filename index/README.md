# Neutraled 轻量索引（随包发布）

每章一个文件，内容：**房间 -> 对象 -> 对白 key 列表**（不含正文）。

用途：
- 编辑器（MER）快速知道"这个房间有哪些可交互对象、它们的文本 key 是什么"
- 运行时/第三方工具按 key 查文本（配合 `ntl_set_lang_string` / `scr_84_get_lang_string`）
- mod 作者定位要覆写的文本

**正文数据不在这个目录**（体积太大）。完整数据（含所有语言的正文、condition、事件位置）见单独的完整数据包，或用 `ntl-gui.exe mapedit vanilla-scan` / `p4/tools/build_room_index.py` 自行生成。

字段：
- `rooms[].name/idx/w/h`
- `rooms[].objects[].name/count`（count = 该房间该对象的实例数）
- `rooms[].objects[].keys[]`（该对象的对白 key，按源码顺序）
- `rooms[].objects[].inter`（其中 isInteraction=true 的条数，即玩家可主动触发的）

key 格式：`<对象或脚本名>_slash_<事件或函数>_gml_<源码行>_<该行第几个字符串>`。
详见 `docs/AGENT_PROTOCOL.md` 与 `docs/CHAPTER_DEV.md`。
