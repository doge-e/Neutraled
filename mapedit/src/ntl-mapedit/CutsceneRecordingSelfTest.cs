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
        Console.WriteLine("RECORD-TEST: in-game recording import");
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
            sb.AppendLine("text|first line|second line");
            sb.AppendLine("text|escaped\\nline break");
            sb.AppendLine("wait|player|45");
            sb.AppendLine("mystery|player|1");
            sb.AppendLine("badline");
            var res = CutsceneRecording.Parse(sb.ToString());

            Check(res.Room == "room_krisroom", "room header parse");
            Check(res.Steps.Count == 8, $"step count = 8 (actual {res.Steps.Count})");

            Check(res.Steps.Count > 0 && res.Steps[0].Kind == "move" && res.Steps[0].Frames == 1,
                "move frame count clamped up from 0 to 1");
            Check(res.Steps.Count > 0 && Math.Abs(res.Steps[0].X - 120) < 0.001 && Math.Abs(res.Steps[0].Y - 240) < 0.001,
                "move coordinates preserved");
            Check(res.Steps.Count > 1 && res.Steps[1].Frames == 600 && res.Steps[1].X < 0,
                "move frame count clamped from 9999 to 600 / negative coordinates preserved");
            Check(res.Steps.Count > 2 && res.Steps[2].Kind == "face" && res.Steps[2].Direction == "left",
                "face lowercased to left");
            Check(res.Steps.Count > 3 && res.Steps[3].Direction == "down",
                "face invalid direction falls back to down");
            Check(res.Steps.Count > 4 && res.Steps[4].Kind == "action" && res.Steps[4].Sprite == "spr_krisr_1" &&
                  res.Steps[4].ImageIndex == 2, "action sprite/frame parse");
            Check(res.Steps.Count > 5 && res.Steps[5].Kind == "dialogue" &&
                  res.Steps[5].Lines.Count == 1 && res.Steps[5].Lines[0] == "first line|second line",
                "text | escape restored as a single dialogue line");
            Check(res.Steps.Count > 6 && res.Steps[6].Lines.Count == 2 && res.Steps[6].Lines[1] == "line break",
                "text \\n split into two lines");
            Check(res.Steps.Count > 7 && res.Steps[7].Kind == "wait" && res.Steps[7].Frames == 45,
                "wait frame count parse");
            Check(res.Warnings.Count == 2, $"unknown/malformed lines produce 2 warnings (actual {res.Warnings.Count})");

            // Header only: should not throw and should produce no steps.
            var empty = CutsceneRecording.Parse("#ntlb-record 1\nroom|room_a\n");
            Check(empty.Room == "room_a" && empty.Steps.Count == 0, "header only -> 0 steps and correct room");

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
            Check(p == null || File.Exists(p), "DefaultPath returns either null or an existing file");
        }
        catch (Exception ex)
        {
            Check(false, "DefaultPath threw: " + ex.Message);
        }
    }
}
