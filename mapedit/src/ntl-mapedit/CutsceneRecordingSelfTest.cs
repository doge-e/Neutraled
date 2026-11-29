using System.Text;

namespace NtlMapEdit;

/// <summary>
/// Self-test for the "in-game recording → cutscene steps" import: parses the pipe-delimited text written by record stop,
/// checking the room header, move frame clamping, the face whitelist, action sprite/frame, | and \n escapes in text, and unknown-line warnings.
/// Pure in-memory parsing, no real game directory reads, no dependency on data.win.
/// </summary>
public static class CutsceneRecordingSelfTest
{
    private static int _fails;

    private static void Check(bool ok, string name)
    {
        if (!ok) _fails++;
        Console.WriteLine((ok ? "  [OK] " : "  [FAIL] ") + name);
    }

    public static int Run()
    {
        _fails = 0;
        Console.WriteLine("RECORD-TEST: 游戏内录制导入");
        try
        {
            // Build a sample in the same format as runtime ntlb_record_stop output (with blank and comment lines).
            // record stop writes with file_text_write_string, so newlines are CRLF; the parser tolerates both LF / CR.
            var sb = new StringBuilder();
            sb.AppendLine("#ntlb-record 1");
            sb.AppendLine();
            sb.AppendLine("room|room_krisroom");
            sb.AppendLine("move|player|0|120|240");
            sb.AppendLine("move|player|9999|-40|-60");
            sb.AppendLine("face|player|LEFT");
            sb.AppendLine("face|player|sideways");
            sb.AppendLine("action|player|spr_krisr_1|2");
            sb.AppendLine("text|第一行|第二行");
            sb.AppendLine("text|转义\\n换行");
            sb.AppendLine("wait|player|45");
            sb.AppendLine("mystery|player|1");
            sb.AppendLine("badline");
            var res = CutsceneRecording.Parse(sb.ToString());

            Check(res.Room == "room_krisroom", "room 头解析");
            Check(res.Steps.Count == 8, $"步骤数 = 8（实际 {res.Steps.Count}）");

            Check(res.Steps.Count > 0 && res.Steps[0].Kind == "move" && res.Steps[0].Frames == 1,
                "move 帧数下限钳制 0 → 1");
            Check(res.Steps.Count > 0 && Math.Abs(res.Steps[0].X - 120) < 0.001 && Math.Abs(res.Steps[0].Y - 240) < 0.001,
                "move 坐标保留");
            Check(res.Steps.Count > 1 && res.Steps[1].Frames == 600 && res.Steps[1].X < 0,
                "move 帧数上限钳制 9999 → 600 / 负坐标保留");
            Check(res.Steps.Count > 2 && res.Steps[2].Kind == "face" && res.Steps[2].Direction == "left",
                "face 小写化 left");
            Check(res.Steps.Count > 3 && res.Steps[3].Direction == "down",
                "face 非法方向退回 down");
            Check(res.Steps.Count > 4 && res.Steps[4].Kind == "action" && res.Steps[4].Sprite == "spr_krisr_1" &&
                  res.Steps[4].ImageIndex == 2, "action 精灵/帧解析");
            Check(res.Steps.Count > 5 && res.Steps[5].Kind == "dialogue" &&
                  res.Steps[5].Lines.Count == 1 && res.Steps[5].Lines[0] == "第一行|第二行",
                "text 的 | 转义还原为单个对话行");
            Check(res.Steps.Count > 6 && res.Steps[6].Lines.Count == 2 && res.Steps[6].Lines[1] == "换行",
                "text 的 \\n 拆成两行");
            Check(res.Steps.Count > 7 && res.Steps[7].Kind == "wait" && res.Steps[7].Frames == 45,
                "wait 帧数解析");
            Check(res.Warnings.Count == 2, $"未知/畸形行产生 2 条警告（实际 {res.Warnings.Count}）");

            // Header only: should not throw and should produce no steps.
            var empty = CutsceneRecording.Parse("#ntlb-record 1\nroom|room_a\n");
            Check(empty.Room == "room_a" && empty.Steps.Count == 0, "只有头 → 0 步且房间正确");

            // DefaultPath only depends on probing the game root and must return safely either way.
            DefaultPathSafe();

            Console.WriteLine(_fails == 0 ? "RECORD-TEST PASS" : $"RECORD-TEST FAIL ({_fails})");
            return _fails == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("RECORD-TEST FAIL: " + ex.Message);
            return 1;
        }
    }

    private static void DefaultPathSafe()
    {
        try
        {
            var p = CutsceneRecording.DefaultPath();
            Check(p == null || File.Exists(p), "DefaultPath 返回值要么为空、要么文件存在");
        }
        catch (Exception ex)
        {
            Check(false, "DefaultPath 抛异常: " + ex.Message);
        }
    }
}
