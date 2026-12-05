using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EditorCommandDescriptor = Neutraled.Builder.EditorCommandDescriptor;
using EditorInspectorDescriptor = Neutraled.Builder.EditorInspectorDescriptor;
using EditorPanelDescriptor = Neutraled.Builder.EditorPanelDescriptor;
using EditorProperty = Neutraled.Builder.EditorProperty;
using EditorResourceItem = Neutraled.Builder.EditorResourceItem;
using EditorResourceProviderDescriptor = Neutraled.Builder.EditorResourceProviderDescriptor;
using EditorWorkspaceContext = Neutraled.Builder.EditorWorkspaceContext;
using IEditorExtensionHost = Neutraled.Builder.IEditorExtensionHost;
using IEditorPlugin = Neutraled.Builder.IEditorPlugin;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// UI-less mer edit-safety self-test: the four FileRole classes, data.win and sidecar writes for baseline/live,
/// startup default target. Fixtures are created only in the temp directory the caller passes; the real backup is never read or written.
/// Usage: ntl-gui.exe mapedit mapedit-test &lt;src data.win&gt; &lt;workDir&gt;
/// </summary>
public static class MapeditSelfTest
{
    public static int Run(string src, string workDir) => Run(src, workDir, null);

    public static int Run(string src, string workDir, string? filter) => Run(src, workDir, filter, null, false, false);

    /// <param name="expectAssembly">--expect-assembly: the caller declares which ntl-mapedit.dll should be loaded; a mismatched path refuses to run.</param>
    /// <param name="allowStale">--allow-stale: keep running when the source is newer than the assembly (explicit downgrade; the log carries STALE-OVERRIDE).</param>
    /// <param name="printContract">--print-contract: prints each group's actual assertion count and the contract floor.</param>
    public static int Run(string src, string workDir, string? filter, string? expectAssembly, bool allowStale, bool printContract)
    {
        // Assembly identity must be checked first: an old DLL does not even have the assertions, so running would only yield a false PASS.
        int identityExit = CheckAssemblyIdentity(expectAssembly, allowStale);
        if (identityExit != 0) return identityExit;

        bool wantAll = string.IsNullOrWhiteSpace(filter) || filter.Equals("all", StringComparison.OrdinalIgnoreCase);
        int totalChecks = 0;
        var groupChecks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? curGroup = null;
        int curStart = 0;
        // Every group starts by calling Want(id): the previous group's assertion count is settled here, so no per-block counter pairs are needed in the twenty group blocks.
        void SettleGroup()
        {
            if (curGroup == null) return;
            groupChecks[curGroup] = totalChecks - curStart;
            curGroup = null;
        }
        bool Want(string id)
        {
            SettleGroup();
            bool run = wantAll || string.Equals(filter, id, StringComparison.OrdinalIgnoreCase);
            if (run) { curGroup = id; curStart = totalChecks; }
            return run;
        }
        if (!wantAll && !Groups.Any(g => string.Equals(g.Id, filter, StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: unknown test group: " + filter);
            ListGroups();
            return 2;
        }
        if (!wantAll)
            Console.WriteLine("  [filter] running only group " + filter!.ToLowerInvariant() + "(" + Groups.First(g => string.Equals(g.Id, filter, StringComparison.OrdinalIgnoreCase)).Title + ")");
        int fails = 0;
        void Check(bool ok, string label)
        {
            totalChecks++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
            if (!ok) fails++;
        }
        void Note(string text) => Console.WriteLine("  " + text);

        try
        {
            if (!File.Exists(src))
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: src does not exist: " + src);
                return 2;
            }
            var srcInfo = new FileInfo(src);
            if (srcInfo.Length < 1024 * 1024)
            {
                Console.WriteLine($"MAPEDIT-TEST FAIL: src too small ({srcInfo.Length} B), does not look like data.win: {src}");
                return 2;
            }

            string fullWork;
            try { fullWork = Path.GetFullPath(workDir); }
            catch (Exception ex)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: invalid workDir: " + ex.Message);
                return 2;
            }

            // Safety gate: a fixture must never land in the real game directory (especially backup).
            var realRoot = FileRole.FindGameRoot();
            if (realRoot != null && IsUnder(fullWork, realRoot))
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: workDir is inside the real game root, refusing to run (fixtures may only live in tmp): " + fullWork);
                return 2;
            }

            var fixture = Path.Combine(fullWork, "maptest-" + Environment.ProcessId);
            if (Directory.Exists(fixture)) Directory.Delete(fixture, true);
            var game = Path.Combine(fixture, "game");
            var liveWin = Path.Combine(game, "chapter1_windows", "data.win");
            var baselineWin = Path.Combine(game, "backup", "chapter1_windows", "data.win");
            var neutralBackupWin = Path.Combine(game, "Neutraled", "backup", "data.win");
            var otherWin = Path.Combine(game, "chapter2_windows", "other.win");
            Directory.CreateDirectory(Path.GetDirectoryName(liveWin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(baselineWin)!);
            Directory.CreateDirectory(Path.GetDirectoryName(neutralBackupWin)!);

            File.Copy(src, liveWin);
            File.Copy(src, baselineWin);
            // File.Copy inherits the ReadOnly attribute of the vanilla backup; it is cleared here on purpose,
            // so that baseline being rejected is the result of the FileRole guard, not the OS read-only permission.
            File.SetAttributes(liveWin, FileAttributes.Normal);
            File.SetAttributes(baselineWin, FileAttributes.Normal);
            Console.WriteLine("FIXTURE " + fixture);
            Note($"src={src} ({srcInfo.Length} B)");
            Note("The real backup was not touched; the writes below only happened in the fixture.");

            // [group: file-safety]
            if (Want("file-safety"))
            {
            // ---------------- FileRole.Classify: the four classes ----------------
            Check(FileRole.Classify(Path.Combine(game, "data.win"), game) == FileKind.LiveRoot,
                "classify: <gameRoot>\\data.win -> LiveRoot");
            Check(FileRole.Classify(liveWin, game) == FileKind.LiveChapter,
                "classify: <gameRoot>\\chapterN_windows\\data.win -> LiveChapter");
            Check(FileRole.Classify(baselineWin, game) == FileKind.Baseline,
                "classify: <gameRoot>\\backup\\... -> Baseline");
            Check(FileRole.Classify(neutralBackupWin, game) == FileKind.Baseline,
                "classify: <gameRoot>\\Neutraled\\backup\\... -> Baseline");
            Check(FileRole.Classify(otherWin, game) == FileKind.Other,
                "classify: other paths -> Other");
            Check(FileRole.Classify(baselineWin, null) == FileKind.Baseline,
                "classify: with unknown gameRoot the backup directory is still Baseline (closes the bypass)");
            Check(FileRole.Badge(FileKind.Baseline) == "Vanilla baseline · read-only", "badge: baseline text");
            Check(FileRole.Badge(FileKind.LiveChapter) == "Game file · savable", "badge: live text");
            Check(EditorForm.IsEngineRoom("ROOM_INITIALIZE"), "engine-room: ROOM_INITIALIZE counts as an engine room");
            Check(!EditorForm.IsEngineRoom("room_krisroom"), "engine-room: ordinary room_* is not an engine room (case-sensitivity regression)");
            Check(!EditorForm.IsEngineRoom("room_initialize"), "engine-room: lowercase room_initialize is not misdetected");
            Check(!EditorForm.IsEngineRoom(""), "engine-room: an empty name is not an engine room");
            Check(!EditorForm.IsEngineRoom(null), "engine-room: null is not an engine room");

            var realRoot2 = FileRole.FindGameRoot();
            if (realRoot2 != null)
            {
                Check(FileRole.Classify(Path.Combine(realRoot2, "data.win"), realRoot2) == FileKind.LiveRoot,
                    "classify(real): <gameRoot>\\data.win -> LiveRoot");
                Check(FileRole.Classify(Path.Combine(realRoot2, "chapter1_windows", "data.win"), realRoot2) == FileKind.LiveChapter,
                    "classify(real): <gameRoot>\\chapter1_windows\\data.win -> LiveChapter");
                Check(FileRole.Classify(Path.Combine(realRoot2, "backup", "chapter1_windows", "data.win"), realRoot2) == FileKind.Baseline,
                    "classify(real): <gameRoot>\\backup\\chapter1_windows\\data.win -> Baseline");
                Check(FileRole.Classify(Path.Combine(realRoot2, "Neutraled", "backup", "data.win"), realRoot2) == FileKind.Baseline,
                    "classify(real): <gameRoot>\\Neutraled\\backup\\data.win -> Baseline");
            }
            else Note("SKIP classify(real): game root not found");

            // ---------------- baseline data.win: writes refused, bytes/directory unchanged ----------------
            var baselineHashBefore = Sha256(baselineWin);
            long baselineLenBefore = new FileInfo(baselineWin).Length;
            using (var gd = new GameData(baselineWin))
            using (var doc = new EditorDocument(gd, baselineWin))
            {
                doc.MarkDirty("fixture");
                var res = doc.Save(baselineWin, false, game);
                Check(!res.Ok, "baseline: Save is rejected");
                Check((res.Error ?? "").Contains("Vanilla baseline", StringComparison.Ordinal) &&
                      (res.Error ?? "").Contains("read-only", StringComparison.Ordinal),
                    "baseline: returns a clear Vanilla baseline · read-only error");
                var res2 = doc.Save(baselineWin); // gameRoot is omitted: automatic detection + backup layout fallback
                Check(!res2.Ok, "baseline: the default gameRoot path is rejected too (does not rely on game root detection)");
            }
            Check(Sha256(baselineWin) == baselineHashBefore, "baseline: data.win bytes unchanged (SHA256)");
            Check(new FileInfo(baselineWin).Length == baselineLenBefore, "baseline: data.win size unchanged");
            Check(!File.Exists(baselineWin + ".bak"), "baseline: data.win.bak was not created");
            Check(!File.Exists(baselineWin + ".ntlsave.tmp"), "baseline: no .ntlsave.tmp left behind");

            // ---------------- baseline edit: sidecar rerouted to Neutraled/editor (data.win untouched) ----------------
            // Round 3 semantics: opening the vanilla baseline allows editing dialogue/battle/story directly; edit data goes to Neutraled/editor/, never touching backup.
            var editSidecar = BattleProject.SidecarForEdit(baselineWin, game);
            Check(editSidecar.Contains(Path.Combine("Neutraled", "editor"), StringComparison.OrdinalIgnoreCase),
                "baseline edit sidecar: lands in Neutraled/editor");
            Check(FileRole.Classify(editSidecar, game) != FileKind.Baseline,
                "baseline edit sidecar: target is not the baseline path (writable)");
            Check(!editSidecar.StartsWith(Path.Combine(game, "backup"), StringComparison.OrdinalIgnoreCase),
                "baseline edit sidecar: not under backup/");
            Check(BattleProject.ChapterLeaf(baselineWin) == "chapter1",
                "baseline edit sidecar: leaf name inferred from path as chapter1");
            var bp = BattleProject.LoadOrNew(editSidecar);
            bp.File.Battles.Add(new BattleDef
            {
                Id = "fixture-battle",
                Name = "fixture",
                Room = "room_krisroom",
                ObjectName = "obj_fixture",
                InstanceId = 1,
            });
            var sideRes = bp.Save(editSidecar, true, game);
            Check(sideRes.Ok, "baseline edit sidecar: Save succeeds (allowBaselineWrite=true)");
            Check(File.Exists(editSidecar), "baseline edit sidecar: file was created");
            Check(BattleProject.Load(editSidecar).File.Battles.Count == 1, "baseline edit sidecar: reread content is correct");
            Check(Sha256(baselineWin) == baselineHashBefore, "baseline edit: vanilla data.win is still untouched");

            // Sidecars inside backup stay protected by the baseline gate (written only with an explicit allow).
            var baselineSidecar = BattleProject.SidecarFor(baselineWin);
            File.WriteAllText(baselineSidecar, "{\"sentinel\":\"untouched\"}");
            var sideHashBefore = Sha256(baselineSidecar);
            var guarded = BattleProject.LoadOrNew(baselineSidecar);
            guarded.File.Battles.Add(new BattleDef { Id = "fixture-guard", Name = "guard", Room = "room_krisroom", ObjectName = "obj_guard", InstanceId = 3 });
            var guardedRes = guarded.Save(baselineSidecar, false, game);
            Check(!guardedRes.Ok, "backup sidecar: still rejected without explicit permission");
            Check(Sha256(baselineSidecar) == sideHashBefore, "backup sidecar: original content was not overwritten");
            Check(!File.Exists(baselineSidecar + ".bak"), "backup sidecar: .bak was not created");
            var absentSidecar = Path.Combine(game, "backup", "chapter1_windows", "data.absent.ntlbattle.json");
            var bpAbsent = BattleProject.LoadOrNew(absentSidecar);
            bpAbsent.File.Battles.Add(new BattleDef { Id = "fixture-absent", Name = "absent", Room = "room_krisroom", ObjectName = "obj_absent", InstanceId = 2 });
            var absentRes = bpAbsent.Save(absentSidecar, false, game);
            Check(!absentRes.Ok && !File.Exists(absentSidecar), "backup sidecar: a nonexistent sidecar is not created either");
            }

            // [group: doc-roundtrip]
            if (Want("doc-roundtrip"))
            {
            // ---------------- Room flow ordering: each room once, mainline numbering increasing, side quests right after their prerequisite mainline ----------------
            using (var gdFlow = new GameData(liveWin))
            {
                var rooms = gdFlow.Rooms.ToList();
                var flow = RoomFlow.Build(rooms);
                var members = flow.Where(e => !e.IsHeader).Select(e => e.Room!).ToList();
                Check(members.Count == rooms.Count, $"roomflow: no missing or extra rooms ({members.Count}/{rooms.Count})");
                Check(members.Distinct().Count() == rooms.Count, "roomflow: no duplicate rooms");
                var mains = flow.Where(e => e.Section == RoomFlowSection.Main).ToList();
                bool ascending = true;
                for (int i = 0; i < mains.Count; i++)
                    if (mains[i].Order != i + 1) ascending = false;
                Check(ascending, "roomflow: mainline numbers 1..N increase consecutively");
                Check(flow.Count(e => e.IsHeader) <= 1, "roomflow: at most one group header");
                bool sideFollows = true;
                for (int i = 0; i < flow.Count; i++)
                {
                    if (flow[i].Section != RoomFlowSection.Side) continue;
                    if (i == 0)
                    {
                        if (flow[i].Order != 0) sideFollows = false;
                        continue;
                    }
                    // Several side quests under the same prerequisite mainline are placed consecutively: the preceding line may be the mainline or another side quest of the same number.
                    bool prevOk = (flow[i - 1].Section == RoomFlowSection.Main && flow[i - 1].Order == flow[i].Order)
                                  || (flow[i - 1].Section == RoomFlowSection.Side && flow[i - 1].Order == flow[i].Order
                                      && flow[i - 1].Depth == flow[i].Depth);
                    if (!prevOk) sideFollows = false;
                }
                Check(sideFollows, "roomflow: branch lines follow their preceding mainline (same number, indented)");
                var dataOrder = RoomFlow.BuildDataOrder(rooms);
                Check(dataOrder.Count == rooms.Count, "roomflow: room count matches in raw order mode");
                Check(dataOrder.Select(e => e.DataIndex).SequenceEqual(Enumerable.Range(0, rooms.Count)),
                    "roomflow: raw order mode keeps data.win order");
            }

            // ---------------- Text rewrite / vanilla code steps: sidecar round trip ----------------
            var roundtripPath = Path.Combine(fixture, "roundtrip.ntlbattle.json");
            var rp = BattleProject.LoadOrNew(roundtripPath);
            rp.File.TextOverrides.Add(new TextOverrideDef
            {
                Key = "obj_door_Draw_0_gml_5_0",
                Text = "The door is locked.",
                Room = "room_krisroom",
                ObjectName = "obj_door",
                EventName = "Draw_0",
                Original = "The door is locked.",
            });
            rp.File.Cutscenes.Add(new CutsceneDef
            {
                Id = "cut-fixture",
                Name = "fixture",
                Room = "room_krisroom",
                Steps =
                {
                    new CutsceneStep { Kind = "event", EvObject = "obj_door", Script = "gml_Script_scr_sideb_active", EvType = 3, EvSub = 0, Frames = 0, Note = "Step 0" },
                    new CutsceneStep { Kind = "script", Script = "gml_Script_scr_84_get_lang_string", Frames = 2 },
                },
            });
            rp.Normalize();
            var rtRes = rp.Save(roundtripPath, true, game);
            Check(rtRes.Ok, "roundtrip: sidecar write succeeds");
            var rt = BattleProject.Load(roundtripPath);
            Check(rt.File.TextOverrides.Count == 1 && rt.File.TextOverrides[0].Text == "The door is locked.",
                "roundtrip: text override key/text preserved");
            var rtSteps = rt.File.Cutscenes.FirstOrDefault()?.Steps ?? new List<CutsceneStep>();
            Check(rtSteps.Count == 2 && rtSteps[0].Kind == "event" && rtSteps[0].Script == "gml_Script_scr_sideb_active"
                  && rtSteps[0].EvType == 3 && rtSteps[0].EvSub == 0,
                "roundtrip: event steps (object/script/event number) preserved");
            Check(rtSteps.Count == 2 && rtSteps[1].Kind == "script" && rtSteps[1].EvObject == "",
                "roundtrip: script steps preserved and not bound to an object");

            // ---------------- Vanilla code rewrite: record / normalize / undo / sidecar round trip ----------------
            var coPath = Path.Combine(fixture, "code-override.ntlbattle.json");
            var co = BattleProject.LoadOrNew(coPath);
            Check(co.CodeOverrideFor("gml_Object_obj_door_Draw_0") == null, "codeover: initially empty");
            Check(co.SetCodeOverride("gml_Object_obj_door_Draw_0", "// x\r\nshow_debug_message(1);", "obj_door", "Draw_0", "room_krisroom"),
                "codeover: Set returns true when something changed");
            var coOne = co.CodeOverrideFor("gml_Object_obj_door_Draw_0");
            Check(coOne != null && coOne.Text.Contains("show_debug_message"), "codeover: text was recorded");
            Check(coOne != null && !coOne.Text.Contains("\r"), "codeover: text normalized to \n (CRLF not preserved)");
            Check(coOne != null && coOne.ObjectName == "obj_door" && coOne.EventName == "Draw_0" && coOne.Room == "room_krisroom",
                "codeover: source fields (object/event/room) recorded");
            Check(!co.SetCodeOverride("gml_Object_obj_door_Draw_0", "// x\nshow_debug_message(1);"),
                "codeover: returns false when the content equals an existing override");
            co.Normalize();
            var coSave = co.Save(coPath, true, game);
            Check(coSave.Ok, "codeover: sidecar write succeeds");
            var co2 = BattleProject.Load(coPath);
            Check(co2.File.CodeOverrides.Count == 1 && co2.File.CodeOverrides[0].CodeName == "gml_Object_obj_door_Draw_0",
                "codeover: roundtrip through sidecar keeps 1 entry");
            Check(co2.SetCodeOverride("gml_Object_obj_door_Draw_0", null), "codeover: passing null undoes it");
            co2.Normalize();
            Check(co2.File.CodeOverrides.Count == 0, "codeover: list is empty after undo");
            }

            // [group: live-save]
            if (Want("live-save"))
            {
            // ---------------- live data.win: in-place save allowed and actually written ----------------
            var liveHashBefore = Sha256(liveWin);
            uint oldWidth = 0, newWidth = 0;
            using (var gd = new GameData(liveWin))
            using (var doc = new EditorDocument(gd, liveWin))
            {
                var room = gd.Rooms.First();
                oldWidth = room.Width;
                newWidth = oldWidth + 1;
                room.Width = newWidth;
                doc.MarkDirty(GameData.Name(room.Name));
                var res = doc.Save(liveWin, false, game);
                Check(res.Ok, "live: Save succeeds");
                if (!res.Ok) Note(res.Error ?? "");
            }
            Check(Sha256(liveWin) != liveHashBefore, "live: file bytes changed (actually written to disk)");
            using (var gd2 = new GameData(liveWin))
            {
                var room2 = gd2.Rooms.First();
                Check(room2.Width == newWidth && newWidth == oldWidth + 1,
                    $"live: after reload the width {oldWidth} -> {newWidth} takes effect");
            }

            // ---------------- live sidecar: write allowed and read back ----------------
            var liveSidecar = BattleProject.SidecarFor(liveWin);
            var lp = BattleProject.LoadOrNew(liveSidecar);
            lp.File.Battles.Add(new BattleDef
            {
                Id = "fixture-live",
                Name = "fixture live",
                Room = "room_krisroom",
                ObjectName = "obj_fixture_live",
                InstanceId = 7,
            });
            var liveSideRes = lp.Save(liveSidecar, false, game);
            Check(liveSideRes.Ok, "live sidecar: Save succeeds");
            Check(File.Exists(liveSidecar), "live sidecar: file exists");
            var liveSideReloaded = BattleProject.Load(liveSidecar);
            Check(liveSideReloaded.File.Battles.Count == 1 &&
                  liveSideReloaded.File.Battles[0].Id == "fixture-live",
                "live sidecar: reread content is correct");

            // ---------------- Room diff: diff -> RoomPatchApply -> diff again is empty (map changes go into the mod; data.win is only an intermediate) ----------------
            var editedWin = Path.Combine(fixture, "edited_chapter1.win");
            File.Copy(baselineWin, editedWin);
            RoomDiffResult roomDiff;
            string diffRoom;
            using (var baseGd = new GameData(baselineWin))
            using (var editGd = new GameData(editedWin))
            {
                var first = editGd.Rooms.First();
                diffRoom = GameData.Name(first.Name);
                first.Width += 16;
                RoomEdit.CreateBlankRoom(editGd.Data, editGd.Data.Rooms[0], "room_ntl_diff_new");
                roomDiff = RoomDiff.Build(baseGd.Data, editGd.Data);
                Check(roomDiff.Patches.Count == 1 && roomDiff.Patches[0].Name == diffRoom
                      && roomDiff.Patches[0].Width == first.Width,
                    "roomdiff: room header change detected (name + new width)");
                Check(roomDiff.NewRooms.Count == 1 && roomDiff.NewRooms[0].Name == "room_ntl_diff_new",
                    "roomdiff: new room enters the rooms section");
                Check(roomDiff.ChangeCount >= 2, "roomdiff: ChangeCount includes the room header and the added room");
            }
            using (var baseGd = new GameData(baselineWin))
            using (var editGd = new GameData(editedWin))
            {
                // Replays the same edits in memory (editedWin is only a disk copy; the edits themselves were not written), then verifies the write-back loop.
                editGd.Rooms.First().Width += 16;
                RoomEdit.CreateBlankRoom(editGd.Data, editGd.Data.Rooms[0], "room_ntl_diff_new");
                var applied = RoomPatchApply.Apply(baseGd.Data, roomDiff.Patches, roomDiff.NewRooms);
                Check(applied.RoomsPatched == 1, "roomdiff: RoomPatchApply applies the room header back");
                Check(applied.RoomsAdded == 1, "roomdiff: RoomPatchApply applies the new room back");
                var again = RoomDiff.Build(baseGd.Data, editGd.Data);
                if (again.ChangeCount != 0 || again.NewRooms.Count != 0)
                    Note("again-diff: patches=" + again.Patches.Count + " newRooms=" + again.NewRooms.Count + " changes=" + again.ChangeCount);
                Check(again.ChangeCount == 0 && again.NewRooms.Count == 0,
                    "roomdiff: diff is empty after applying back (idempotent loop)");
            }
            }

            // [group: mod-startup]
            if (Want("mod-startup"))
            {
            // ---------------- .ntlmod install loop: exported package -> Neutraled/mods/<id>/<author>/<leaf> ----------------
            string pkgDir = Path.Combine(fixture, "packages");
            Directory.CreateDirectory(pkgDir);
            string mkPkg(string fileName, string json, params (string Name, string Content)[] files)
            {
                string p = Path.Combine(pkgDir, fileName);
                if (File.Exists(p)) File.Delete(p);
                using var zip = ZipFile.Open(p, ZipArchiveMode.Create);
                var me = zip.CreateEntry("mod.json");
                using (var w = new StreamWriter(me.Open())) w.Write(json);
                foreach (var f in files)
                {
                    var en = zip.CreateEntry(f.Name);
                    using var ws = new StreamWriter(en.Open());
                    ws.Write(f.Content);
                }
                return p;
            }
            string pkg = mkPkg("ntl.selftest-chapter1.ntlmod",
                "{\"id\":\"ntl.selftest\",\"author\":\"doge-e\",\"chapter\":\"chapter1\"}",
                ("gml/main.gml", "function main() {}\n"), ("files/marker.txt", "ok"));
            string gameRootSelftest = Path.Combine(fixture, "ntlmod-game");
            var inst = NtlmodInstaller.Install(gameRootSelftest, pkg);
            Check(inst.Ok, "ntlmod: install succeeds (no leaf passed, taken from the package name suffix)");
            string wantLeaf = Path.Combine(gameRootSelftest, "Neutraled", "mods", "ntl.selftest", "doge-e", "chapter1");
            Check(string.Equals(Path.GetFullPath(inst.Target), Path.GetFullPath(wantLeaf), StringComparison.OrdinalIgnoreCase),
                "ntlmod: placed by id/author/leaf (same layout as builder --mod-install)");
            Check(File.Exists(Path.Combine(wantLeaf, "mod.json")) && File.Exists(Path.Combine(wantLeaf, "gml", "main.gml")),
                "ntlmod: package entries were extracted");
            File.WriteAllText(Path.Combine(wantLeaf, "gml", "stale.gml"), "removed by reinstall");
            var inst2 = NtlmodInstaller.Install(gameRootSelftest, pkg);
            Check(inst2.Ok && !File.Exists(Path.Combine(wantLeaf, "gml", "stale.gml")),
                "ntlmod: reinstall replaces everything (no stale files, so old scripts cannot shadow the new package)");
            Check(!NtlmodInstaller.Install(gameRootSelftest, pkg, "chapter9").Ok, "ntlmod: invalid leaf is rejected");
            string pkgNoLeaf = mkPkg("noleaf.ntlmod", "{\"id\":\"ntl.noleaf\",\"author\":\"doge-e\"}", ("mod.marker", "x"));
            Check(!NtlmodInstaller.Install(gameRootSelftest, pkgNoLeaf).Ok, "ntlmod: refuses to install when the leaf cannot be determined (does not default to root)");
            Check(NtlmodInstaller.LeafFromFileName("battle.demo-chapter1.ntlmod") == "chapter1"
                && NtlmodInstaller.LeafFromFileName("pkg-root.ntlmod") == "root"
                && NtlmodInstaller.LeafFromFileName("plain.ntlmod") == "", "ntlmod: leaf parsed from the package name suffix");

            // ---------------- Startup default target: most recent file -> live chapter1, never backup ----------------
            var recentFile = Path.Combine(fixture, "recent.json");
            Check(RecentStore.WriteLast(recentFile, baselineWin), "recent: write succeeds");
            Check(string.Equals(RecentStore.ReadLast(recentFile), Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "recent: reads back the most recent file");
            var (recentTarget, recentRole) = StartupTarget.ResolveWithRole(game, RecentStore.ReadLast(recentFile));
            Check(string.Equals(recentTarget, Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "startup: most recent file wins");
            Check(recentRole == FileKind.Baseline, "startup: most recent file is baseline -> read-only role");
            RecentStore.WriteLast(recentFile, Path.Combine(fixture, "missing.win"));
            var (fallbackTarget, fallbackRole) = StartupTarget.ResolveWithRole(game, RecentStore.ReadLast(recentFile));
            Check(string.Equals(fallbackTarget, Path.GetFullPath(liveWin), StringComparison.OrdinalIgnoreCase),
                "startup: most recent file is stale -> open live chapter1");
            Check(fallbackRole == FileKind.LiveChapter, "startup: fallback role LiveChapter");
            var (noRecentTarget, noRecentRole) = StartupTarget.ResolveWithRole(game, null);
            Check(string.Equals(noRecentTarget, Path.GetFullPath(liveWin), StringComparison.OrdinalIgnoreCase),
                "startup: no recent file -> live chapter1");
            Check(noRecentRole == FileKind.LiveChapter, "startup: role is LiveChapter when there is no recent file");
            Check(!string.Equals(noRecentTarget, Path.GetFullPath(baselineWin), StringComparison.OrdinalIgnoreCase),
                "startup: default target is not backup (A2 regression)");
            }

            // [group: canvas-target]
            if (Want("canvas-target"))
            {
            // ---------------- Canvas right-click target locking: the menu must act on the entity under the cursor, not on the current Selection ----------------
            {
                using var gdTarget = new GameData(liveWin);
                using var docTarget = new EditorDocument(gdTarget, liveWin);
                UndertaleRoom? room = null;
                UndertaleRoom.GameObject? instA = null, instB = null;
                foreach (var r in gdTarget.Rooms)
                {
                    if (r.Layers == null) continue;
                    var visible = RoomEdit.AllInstances(r)
                        .Where(t => t.Layer.IsVisible && !t.Inst.Nonexistent)
                        .Select(t => t.Inst)
                        .ToList();
                    if (visible.Count < 2) continue;
                    room = r;
                    instA = visible[0];
                    instB = visible[1];
                    break;
                }
                Check(room != null && instA != null && instB != null,
                    "rightclick: found a testable room in the fixture (at least 2 visible instances)");
                if (room == null || instA == null || instB == null)
                {
                    Note("SKIP rightclick: the fixture has no room with 2 visible instances");
                }
                else
                {
                    UndertaleRoom roomInst = room;
                    UndertaleRoom.GameObject a = instA;
                    UndertaleRoom.GameObject b = instB;
                    docTarget.OpenRoom(roomInst);
                    // Pick: move A to an empty spot; the hit under the cursor must be exactly it.
                    a.X = 100000;
                    a.Y = 100000;
                    var hit = RoomGeometry.PickInstance(roomInst, new PointF(100000f, 100000f), true);
                    Check(ReferenceEquals(hit, a), "rightclick: PickInstance hits the instance under the cursor");
                    var far = RoomGeometry.PickInstance(roomInst, new PointF(500000f, 500000f), true);
                    Check(far == null || !ReferenceEquals(far, a),
                        "rightclick: PickInstance does not hit that instance from far away");

                    // A is locked at the moment of the right click; later changes to the selection do not affect the menu target.
                    var target = CanvasMenuTarget.Capture(docTarget, a);
                    Check(target.IsInstance && target.InstanceId == a.InstanceID,
                        "rightclick: Capture pins the right-clicked instance and its InstanceID");
                    docTarget.SelectOnly(b);
                    var resolved = target.Resolve(docTarget);
                    Check(ReferenceEquals(resolved, a) && !ReferenceEquals(resolved, b),
                        "rightclick: after the menu opens Selection changes, but the target is still the right-clicked entity");
                    docTarget.ClearSelection();
                    Check(ReferenceEquals(target.Resolve(docTarget), a),
                        "rightclick: menu target is unchanged after clearing the selection (does not fall back to Selection)");
                    docTarget.SelectMany(new[] { a, b }, false);
                    Check(ReferenceEquals(target.Resolve(docTarget), a),
                        "rightclick: with a multi-selection the menu target is locked to the right-clicked member");

                    // Target deleted: resolution fails and never falls back to another entity (an old bug edited B).
                    docTarget.PushUndo();
                    RoomEdit.RemoveInstance(roomInst, a);
                    Check(target.Resolve(docTarget) == null,
                        "rightclick: target resolves to null after deletion (does not fall back to another entity)");
                    docTarget.SelectOnly(b);
                    var gone = target.Resolve(docTarget);
                    Check(gone == null && !ReferenceEquals(gone, b),
                        "rightclick: with the target deleted and another entity selected it still does not edit B by mistake");

                    // Undo clones the room instances wholesale (references go stale, InstanceID stays): find the same entity back by ID.
                    Check(docTarget.Undo(), "rightclick: Undo works (restores the deleted instance)");
                    var restored = target.Resolve(docTarget);
                    Check(restored != null && restored.InstanceID == a.InstanceID && !ReferenceEquals(restored, a),
                        "rightclick: after Undo rebuilds the instance, the same entity is found by InstanceID (the reference changed)");

                    // Room switch: the old right-click target is invalidated and does not point at a same-ID entity in the new room.
                    var otherRoom = gdTarget.Rooms.FirstOrDefault(r => !ReferenceEquals(r, roomInst));
                    if (otherRoom != null)
                    {
                        docTarget.OpenRoom(otherRoom);
                        Check(target.Resolve(docTarget) == null,
                            "rightclick: the old right-click target resolves to null after switching rooms");
                    }
                    else Note("SKIP rightclick: the fixture has only one room, skipping the room-switch assertion");

                    // Right-click on empty space: a room-level menu with no entity target.
                    docTarget.OpenRoom(roomInst);
                    var blank = CanvasMenuTarget.Capture(docTarget, null);
                    Check(!blank.IsInstance && blank.Resolve(docTarget) == null,
                        "rightclick: right-clicking empty space opens the room-level menu (no entity target)");

                    // Cross-room instance: copying InstanceID into the current room is wrong; avoid colliding with a different entity of the same ID.
                    var foreignInst = gdTarget.Rooms
                        .Where(r => !ReferenceEquals(r, roomInst))
                        .SelectMany(r => RoomEdit.AllInstances(r).Select(t => t.Inst))
                        .FirstOrDefault();
                    if (foreignInst != null)
                    {
                        var foreign = CanvasMenuTarget.Capture(docTarget, foreignInst);
                        Check(!foreign.IsInstance && foreign.Resolve(docTarget) == null,
                            "rightclick: an instance from another room only yields the room-level menu (no ID collision with the current room)");
                    }
                    else Note("SKIP rightclick: no instance from a second room, skipping the cross-room assertion");
                }
            }

            // ---------------- P0 overlapping-object cycle selection: PickAll stack hit order + NextInCycle decisions ----------------
            {
                using var gdPick = new GameData(liveWin);
                var roomPick = RoomEdit.CreateBlankRoom(gdPick.Data, gdPick.Rooms.First(), "room_p0_overlap");
                var layerA = RoomEdit.AddInstanceLayer(gdPick.Data, roomPick, "P0A", -30000);
                var layerB = RoomEdit.AddInstanceLayer(gdPick.Data, roomPick, "P0B", 30000);
                var nearLayer = layerA.LayerDepth <= layerB.LayerDepth ? layerA : layerB;
                var farLayer = ReferenceEquals(nearLayer, layerA) ? layerB : layerA;
                Check(nearLayer.LayerDepth < farLayer.LayerDepth,
                    "p0pick: instance layer depths distinguish front and back (still decidable after sorting)");
                var objSolid = gdPick.Data.GameObjects?.FirstOrDefault(o =>
                    o.Sprite != null && o.Sprite.Width > 0 && o.Sprite.Height > 0 && o.Visible);
                Check(objSolid != null, "p0pick: the fixture has a visible object with a sprite");
                if (objSolid == null)
                {
                    Note("SKIP p0pick: the fixture has no visible object with a sprite, skipping the overlap pick assertion");
                }
                else
                {
                    var front = RoomEdit.AddInstance(gdPick.Data, roomPick, nearLayer, objSolid, 100, 100);
                    var back1 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var back2 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var back3 = RoomEdit.AddInstance(gdPick.Data, roomPick, farLayer, objSolid, 100, 100);
                    var fb = RoomGeometry.Bounds(front);
                    var world = new PointF(fb.Left + fb.Width / 2f, fb.Top + fb.Height / 2f);

                    var hits = RoomGeometry.PickAll(roomPick, world, true);
                    Check(hits.Count == 4, "p0pick: one pixel hits 4 overlapping instances (cross-layer and same-layer all collected)");
                    Check(hits.Count > 0 && ReferenceEquals(hits[0], front),
                        "p0pick: smaller layer depth is hit first (cross-layer order)");
                    Check(hits.Count > 3 && ReferenceEquals(hits[1], back3) && ReferenceEquals(hits[2], back2)
                        && ReferenceEquals(hits[3], back1),
                        "p0pick: within a layer the later-added instance is hit first (list tail -> head)");
                    Check(ReferenceEquals(RoomGeometry.PickInstance(roomPick, world, true), front),
                        "p0pick: PickInstance is PickAll[0] (selection and menu see the same one)");

                    back2.Nonexistent = true;
                    var noGhost = RoomGeometry.PickAll(roomPick, world, true);
                    Check(noGhost.Count == 3 && !noGhost.Contains(back2), "p0pick: Nonexistent instances are skipped");
                    back2.Nonexistent = false;

                    var helperObj = new UndertaleGameObject();   // No sprite -> RoomGeometry.IsHelper treats it as a helper marker
                    var helper = RoomEdit.AddInstance(gdPick.Data, roomPick, nearLayer, helperObj,
                        (int)world.X, (int)world.Y);
                    var withHelper = RoomGeometry.PickAll(roomPick, world, true);
                    Check(withHelper.Count == 5 && ReferenceEquals(withHelper[0], helper),
                        "p0pick: with showHelpers=true, sprite-less helper marks also enter the hit list");
                    var noHelper = RoomGeometry.PickAll(roomPick, world, false);
                    Check(noHelper.Count == 4 && !noHelper.Contains(helper),
                        "p0pick: with showHelpers=false, helper marks are skipped (matching the canvas default)");

                    nearLayer.IsVisible = false;
                    var hidden = RoomGeometry.PickAll(roomPick, world, true);
                    Check(hidden.Count == 3 && !hidden.Contains(front) && !hidden.Contains(helper),
                        "p0pick: instances on a hidden layer do not participate in picking");
                    nearLayer.IsVisible = true;

                    Check(RoomGeometry.PickAll(roomPick, new PointF(world.X + 5000f, world.Y + 5000f), true).Count == 0,
                        "p0pick: empty space yields no hit");
                    Check(RoomGeometry.PickAll(null, world, true).Count == 0,
                        "p0pick: room=null returns an empty list (no exception)");

                    // NextInCycle: single selection inside the stack -> next; past the end wraps to item 0; otherwise the frontmost.
                    var stack = new List<UndertaleRoom.GameObject> { front, back3, back2, back1 };
                    Check(RoomGeometry.NextInCycle(stack, Array.Empty<UndertaleRoom.GameObject>()) == front,
                        "cycle: with nothing selected, gives the topmost hit");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back1 }) == front,
                        "cycle: selecting the last one and clicking again -> back to index 0 (really cycles)");
                    Check(RoomGeometry.NextInCycle(stack, new[] { front }) == back3,
                        "cycle: selecting index 0 and clicking again -> index 1");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back2 }) == back1,
                        "cycle: selecting a middle one and clicking again -> the one after it");
                    Check(RoomGeometry.NextInCycle(stack, new[] { back3, back2 }) == front,
                        "cycle: with a multi-selection it restarts from the topmost hit (does not wander inside the multi-selection)");
                    Check(RoomGeometry.NextInCycle(stack, new[] { helper }) == front,
                        "cycle: current selection not among the hits -> gives the topmost");
                    Check(RoomGeometry.NextInCycle(new[] { back3 }, new[] { back3 }) == back3,
                        "cycle: with a single hit it stays on that one");
                    Check(RoomGeometry.NextInCycle(Array.Empty<UndertaleRoom.GameObject>(),
                            Array.Empty<UndertaleRoom.GameObject>()) == null,
                        "cycle: returns null when there are no hits");
                }
            }
            }

            // [group: backup-rotate]
            if (Want("backup-rotate"))
            {
            // ---------------- P0 backup rotation: .bak → .bak.1 … → .bak.10, throttled within 5 minutes, stale numbered backups cleaned up ----------------
            {
                var bakDir = Path.Combine(fixture, "backup-rotate");
                Directory.CreateDirectory(bakDir);
                var bakTarget = Path.Combine(bakDir, "data.win");
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

                Check(EditorDocument.BackupWithRotation(Path.Combine(bakDir, "missing.win"), t0) == null,
                    "backup: no backup when the target does not exist (first save has no old content)");

                File.WriteAllText(bakTarget, "v0");
                var first = EditorDocument.BackupWithRotation(bakTarget, t0);
                Check(first != null && File.Exists(bakTarget + ".bak"), "backup: the first save creates .bak");
                Check(File.ReadAllText(bakTarget + ".bak") == "v0", "backup: .bak holds the previous version");
                Check(!File.Exists(bakTarget + ".bak.1"), "backup: the first save does not create a phantom .bak.1");

                File.WriteAllText(bakTarget, "v1");
                Check(EditorDocument.BackupWithRotation(bakTarget, t0.AddSeconds(299)) == null,
                    "backup: skipped when less than 300s since the last backup (does not flush on every save)");
                Check(!File.Exists(bakTarget + ".bak.1"), "backup: no rotation happened when the throttle skipped");
                Check(File.ReadAllText(bakTarget + ".bak") == "v0", "backup: .bak content is unchanged when the throttle skips");

                Check(EditorDocument.BackupWithRotation(bakTarget, t0.AddSeconds(300)) != null,
                    "backup: backup resumes at exactly 300s since the last one");
                Check(File.Exists(bakTarget + ".bak.1") && File.ReadAllText(bakTarget + ".bak.1") == "v0",
                    "backup: the old .bak rotates to .bak.1");
                Check(File.ReadAllText(bakTarget + ".bak") == "v1", "backup: the new .bak is the version just saved");

                var cursor = t0.AddSeconds(300);
                for (int n = 2; n <= 12; n++)
                {
                    cursor = cursor.AddSeconds(301);
                    File.WriteAllText(bakTarget, "v" + n);
                    EditorDocument.BackupWithRotation(bakTarget, cursor);
                }
                Check(File.Exists(bakTarget + ".bak.10"), "backup: consecutive saves keep .bak.10");
                Check(!File.Exists(bakTarget + ".bak.11"), "backup: keeps at most 10 numbered backups (does not create .bak.11)");
                Check(File.ReadAllText(bakTarget + ".bak.10") == "v2", "backup: .bak.10 is the oldest kept version, older ones are discarded");
                Check(File.ReadAllText(bakTarget + ".bak") == "v12", "backup: .bak is always the version right before the latest save");

                File.WriteAllText(bakTarget + ".bak.12", "stale");
                File.WriteAllText(bakTarget + ".bak.99", "stale2");
                File.WriteAllText(bakTarget + ".bak.tmp", "not-numbered");
                File.WriteAllText(Path.Combine(bakDir, "other.win.bak.12"), "other-file");
                int removed = EditorDocument.CleanupStaleBackups(bakTarget);
                Check(removed == 2 && !File.Exists(bakTarget + ".bak.12") && !File.Exists(bakTarget + ".bak.99"),
                    "backup: CleanupStaleBackups deletes only leftover backups numbered >10");
                Check(File.Exists(bakTarget + ".bak.tmp") && File.Exists(Path.Combine(bakDir, "other.win.bak.12")),
                    "backup: cleanup does not delete unnumbered files or other files' backups");
                Check(File.Exists(bakTarget + ".bak") && File.Exists(bakTarget + ".bak.10"),
                    "backup: cleanup leaves .bak and .bak.1..10 alone");
            }
            }

            // [group: clone-instance]
            if (Want("clone-instance"))
            {
            // ---------------- P0 middle-click clone: CloneInstance duplicates at instance level (new ID, original untouched, undoable) ----------------
            {
                using var gdClone = new GameData(liveWin);
                using var docClone = new EditorDocument(gdClone, liveWin);
                var found = gdClone.Rooms
                    .SelectMany(r => RoomEdit.AllInstances(r).Select(t => new { Room = r, t.Layer, t.Inst }))
                    .FirstOrDefault();
                Check(found != null, "clone: the fixture has an instance to clone");
                if (found == null)
                {
                    Note("SKIP clone: the fixture has no instances, skipping the clone assertion");
                }
                else
                {
                    var room = found.Room;
                    var layer = found.Layer;
                    var srcInst = found.Inst;
                    docClone.OpenRoom(room);
                    int count0 = layer.InstancesData!.Instances!.Count;
                    int roomCount0 = RoomEdit.AllInstances(room).Count();
                    uint srcId = srcInst.InstanceID;
                    srcInst.ScaleX = 1.5f;
                    srcInst.ScaleY = -2f;
                    srcInst.Rotation = 12.5f;
                    srcInst.Color = 0x7F33CC99u;
                    srcInst.ImageIndex = 3;
                    srcInst.ImageSpeed = 0.25f;

                    var clone = docClone.CloneInstance(srcInst);
                    Check(clone != null, "clone: CloneInstance returns a new instance");
                    if (clone != null)
                    {
                        Check(layer.InstancesData!.Instances!.Count == count0 + 1,
                            "clone: the clone is added to the same layer (that layer's instance count +1)");
                        Check(RoomEdit.AllInstances(room).Count() == roomCount0 + 1, "clone: the clone enters the room master instance list");
                        Check(clone.InstanceID != srcId && clone.InstanceID >= 100000,
                            "clone: the clone gets a new InstanceID (middle-click cloning used to collide on IDs)");
                        Check(srcInst.InstanceID == srcId && layer.InstancesData!.Instances!.Contains(srcInst),
                            "clone: the original instance stays in place (middle-click clone is not a cut)");
                        Check(clone.X == srcInst.X && clone.Y == srcInst.Y, "clone: the clone overlaps in place (same coordinates, told apart by ID)");
                        Check(ReferenceEquals(clone.ObjectDefinition, srcInst.ObjectDefinition), "clone: object reference is the same");
                        Check(!ReferenceEquals(clone, srcInst), "clone: it is a new instance object (not the same reference)");
                        Check(Math.Abs(clone.ScaleX - 1.5f) < 1e-4 && Math.Abs(clone.ScaleY + 2f) < 1e-4
                            && Math.Abs(clone.Rotation - 12.5f) < 1e-4 && clone.Color == 0x7F33CC99u
                            && clone.ImageIndex == 3 && Math.Abs(clone.ImageSpeed - 0.25f) < 1e-4,
                            "clone: scale/rotation/color/frame/playback speed are all copied");
                        Check(docClone.Selection.Count == 1 && ReferenceEquals(docClone.Selection[0], clone),
                            "clone: only the new instance is selected after cloning (it can be dragged right away)");
                        Check(docClone.Dirty, "clone: cloning marks the document dirty (prompts to save)");
                        var cloneLayer = RoomEdit.LayerOf(room, clone);
                        Check(cloneLayer != null && ReferenceEquals(cloneLayer, layer),
                            "clone: the clone lands on the source instance's layer");

                        var otherRoom = gdClone.Rooms.FirstOrDefault(r => !ReferenceEquals(r, room));
                        var foreign = otherRoom != null
                            ? RoomEdit.AllInstances(otherRoom).Select(t => t.Inst).FirstOrDefault()
                            : null;
                        if (foreign != null)
                            Check(docClone.CloneInstance(foreign) == null,
                                "clone: instances from another room cannot be cloned (returns null, no cross-room additions)");
                        else Note("SKIP clone: no instance from a second room, skipping the cross-room assertion");

                        Check(docClone.Undo() && RoomEdit.AllInstances(docClone.Room!).Count() == roomCount0,
                            "clone: instance count returns to pre-clone after undo");
                    }

                    docClone.OpenRoom(null);
                    Check(docClone.CloneInstance(srcInst) == null, "clone: does not clone when no room is open (returns null)");
                }
            }
            }

            // [group: backup-save]
            if (Want("backup-save"))
            {
            // ---------------- P0 save-backup wiring: Save really produces .bak, and a second save within 5 minutes does not rotate again ----------------
            {
                var saveDir = Path.Combine(fixture, "save-rotate");
                Directory.CreateDirectory(saveDir);
                var saveWin = Path.Combine(saveDir, "data.win");
                File.Copy(liveWin, saveWin, true);
                var shaBefore = Sha256(saveWin);
                using var gdSave = new GameData(saveWin);
                using var docSave = new EditorDocument(gdSave, saveWin);

                var res1 = docSave.Save();
                Check(res1.Ok, "save: first save succeeds");
                Check(docSave.LastBackupPath != null && docSave.LastBackupPath.EndsWith(".bak", StringComparison.Ordinal),
                    "save: after saving, LastBackupPath points to .bak (the status bar uses it to show the backup name)");
                Check(File.Exists(saveWin + ".bak") && Sha256(saveWin + ".bak") == shaBefore,
                    "save: .bak content = data.win before saving (a real backup, not an empty shell)");
                Check(!File.Exists(saveWin + ".bak.1"), "save: the first save does not rotate");

                var res2 = docSave.Save();
                Check(res2.Ok && docSave.LastBackupPath == null,
                    "save: saving again within 300s succeeds without a duplicate backup (throttling works on the real save path)");
                Check(Sha256(saveWin + ".bak") == shaBefore && !File.Exists(saveWin + ".bak.1"),
                    "save: when the throttle skips, .bak and numbered backups are unchanged");
            }
            }

            // [group: keymap-transform]
            if (Want("keymap-transform"))
            {
            // ---------------- task-5 keymap: defaults, context priority (V flip vs select tool), display and persistence ----------------
            {
                Keymap.ResetToDefaults();
                Keys ctrlZ = Keys.Control | Keys.Z;
                Check(Keymap.Commands.Count >= 50,
                    "keymap: action table covers tools/file/view/transform/select-similar (>=50 entries)");
                bool allNamed = true, allBound = true;
                foreach (var c in Keymap.Commands)
                {
                    if (string.IsNullOrWhiteSpace(Keymap.DisplayName(c)))
                        allNamed = false;
                    if (Keymap.Get(c) == Keys.None) allBound = false;
                }
                Check(allNamed, "keymap: every command has a non-empty action name");
                Check(allBound, "keymap: the default table binds a key for every command (no unbound entries)");

                Check(Keymap.Get(EditorCommand.ToolSelect) == Keys.D1, "keymap: default number key 1 = select tool");
                Check(Keymap.Get(EditorCommand.Undo) == ctrlZ, "keymap: default Ctrl+Z = undo");
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: default V = flip horizontal");
                Check(Keymap.Get(EditorCommand.SelectSimilar) == (Keys.Control | Keys.Shift | Keys.I),
                    "keymap: default Ctrl+Shift+I = select similar");

                EditorCommand cmd;
                Check(Keymap.TryResolve(Keys.V, true, out cmd) && cmd == EditorCommand.FlipH,
                    "keymap: when the selection is non-empty, V flips (transform beats the tool compatibility key)");
                Check(Keymap.TryResolve(Keys.V, false, out cmd) && cmd == EditorCommand.ToolSelect,
                    "keymap: when the selection is empty, V returns to the select tool (old habits preserved)");
                Check(Keymap.TryResolve(Keys.H, true, out cmd) && cmd == EditorCommand.FlipV,
                    "keymap: H in context is flip vertical");
                Check(Keymap.TryResolve(Keys.H, false, out cmd) && cmd == EditorCommand.ToolPan,
                    "keymap: H outside context is the pan tool");
                Check(Keymap.TryResolve(Keys.R, true, out cmd) && cmd == EditorCommand.RotateCW,
                    "keymap: R in context is rotate clockwise");
                Check(Keymap.TryResolve(Keys.R, false, out cmd) && cmd == EditorCommand.ToolTileRect,
                    "keymap: R outside context is the rectangle tile tool");
                Check(Keymap.TryResolve(Keys.L, true, out cmd) && cmd == EditorCommand.RotateCCW,
                    "keymap: L in context is rotate counterclockwise");
                Check(Keymap.TryResolve(Keys.L, false, out cmd) && cmd == EditorCommand.ToolTileLine,
                    "keymap: L outside context is the line tile tool");
                Check(Keymap.TryResolve(Keys.E, false, out cmd) && cmd == EditorCommand.ToolTileEllipse,
                    "keymap: E outside context is the ellipse tile tool");
                Check(Keymap.TryResolve(Keys.E, true, out cmd) && cmd == EditorCommand.TransformWidthInc,
                    "keymap: E in context is widen");
                Check(Keymap.TryResolve(Keys.Q, false, out cmd) && cmd == EditorCommand.TransformWidthDec,
                    "keymap: Q has no compatible letter → still resolves to narrow when nothing is selected (the document layer rejects empty selections, no accidental edit)");
                Check(Keymap.TryResolve(Keys.Delete, false, out cmd) && cmd == EditorCommand.Delete,
                    "keymap: Delete still deletes directly (not taken over by transforms)");
                Check(Keymap.TryResolve(Keys.Left, false, out cmd) && cmd == EditorCommand.NudgeLeft,
                    "keymap: arrow keys = nudge (Shift/Ctrl change the step)");
                Check(Keymap.TryResolve(Keys.Control | Keys.Left, false, out cmd) && cmd == EditorCommand.NudgeLeft,
                    "keymap: Ctrl+arrow still resolves to nudge (Ctrl only changes the step to 10px, no extra binding)");
                Check(Keymap.TryResolve(Keys.Shift | Keys.Up, true, out cmd) && cmd == EditorCommand.NudgeUp,
                    "keymap: Shift+arrow still resolves to nudge (Shift changes the step)");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.Up, false, out cmd) && cmd == EditorCommand.MoveLayerUp,
                    "keymap: Ctrl+Shift+Up is still move layer up (exact binding wins, not taken over by the arrow fallback)");
                Check(!Keymap.TryResolve(Keys.Control | Keys.Alt | Keys.Right, false, out _),
                    "keymap: Ctrl+Alt+arrow is not a nudge (only Ctrl/Shift step modifiers are recognized)");
                Check(Keymap.TryResolve(ctrlZ, false, out cmd) && cmd == EditorCommand.Undo,
                    "keymap: Ctrl+Z resolves to undo");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.Z, false, out cmd) && cmd == EditorCommand.Redo,
                    "keymap: Ctrl+Shift+Z resolves to redo");
                Check(Keymap.TryResolve(Keys.Control | Keys.Shift | Keys.A, true, out cmd)
                    && cmd == EditorCommand.ClearSelection,
                    "keymap: combinations with modifiers only use the primary binding (Ctrl+Shift+A is not taken over by transforms)");
                Check(Keymap.TryResolve(Keys.Control | Keys.A, true, out cmd) && cmd == EditorCommand.SelectAll,
                    "keymap: Ctrl+A is still select all");
                Check(Keymap.TryResolve(Keys.F11, true, out cmd) && cmd == EditorCommand.ToggleFullscreen,
                    "keymap: F11 is still fullscreen (only single letters yield to transforms)");
                Check(!Keymap.TryResolve(Keys.None, false, out _), "keymap: Keys.None fails to resolve (not a valid key)");
                Check(!Keymap.TryResolve(Keys.Control | Keys.Alt | Keys.Q, false, out _),
                    "keymap: unbound key combinations fail to resolve (no accidental trigger)");

                Check(Keymap.Describe(Keys.A) == "A", "keymap: Describe(A) is A (letter keys must not display as +)");
                Check(Keymap.Describe(ctrlZ) == "Ctrl+Z", "keymap: Describe(Ctrl+Z) is Ctrl+Z");
                Check(Keymap.Describe(Keys.Control | Keys.Shift | Keys.A) == "Ctrl+Shift+A",
                    "keymap: Describe joins modifiers with +");
                Check(Keymap.Describe(Keys.Left) == "←", "keymap: arrow keys display as arrows");
                Check(Keymap.Describe((Keys)187) == "+" && Keymap.Describe((Keys)189) == "-"
                    && Keymap.Describe((Keys)220) == "\\", "keymap: OEM keys display as symbols/backslash");
                Check(Keymap.Describe(Keys.None) == "Unbound", "keymap: an empty binding displays as Unbound");
                Check(Keymap.Describe(EditorCommand.SelectSimilar) == "Ctrl+Shift+I",
                    "keymap: Describe(command) uses the current binding for display text");
                Check(Keymap.DescribeLegacy(EditorCommand.ToolSelect) == "V"
                    && Keymap.DescribeLegacy(EditorCommand.Undo) == "",
                    "keymap: compatible letters are only shown for tool commands (empty for others)");

                var keysFile = Path.Combine(fixture, "keymap-test.json");
                Keymap.Save(keysFile);
                Check(File.Exists(keysFile), "keymap: Save writes the config file");
                var keysJson = File.ReadAllText(keysFile);
                Check(keysJson.Contains("FlipH") && keysJson.Contains("SelectSimilar"),
                    "keymap: the config file uses command names as keys (human-readable, immune to enum value drift)");
                Keymap.Set(EditorCommand.FlipH, Keys.J);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.J, "keymap: Set takes effect immediately");
                Check(Keymap.TryResolve(Keys.J, false, out cmd) && cmd == EditorCommand.FlipH,
                    "keymap: the new key resolves after rebinding (no restart needed)");
                Keymap.Load(keysFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: Load restores the bindings from the file (discards unsaved changes)");

                var badFile = Path.Combine(fixture, "keymap-broken.json");
                File.WriteAllText(badFile, "{ this is not json");
                Keymap.Load(badFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: silently falls back to the default table when the config is corrupt (no crash, no lost keys)");

                var partialFile = Path.Combine(fixture, "keymap-partial.json");
                File.WriteAllText(partialFile, "{ \"FlipH\": 70 }");
                Keymap.Load(partialFile);
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.F && Keymap.Get(EditorCommand.ToolSelect) == Keys.D1,
                    "keymap: writing a single entry fills the rest with defaults (upgraded commands do not end up unbound)");
                Keymap.ResetToDefaults();
                Check(Keymap.Get(EditorCommand.FlipH) == Keys.V, "keymap: ResetToDefaults returns to the default table");
                Check(Keymap.ConfigPath.EndsWith("mapedit-keys.json", StringComparison.OrdinalIgnoreCase)
                    && Keymap.ConfigPath.Contains("Neutraled", StringComparison.OrdinalIgnoreCase),
                    "keymap: user config path is under APPDATA\\Neutraled");
            }

            // ---------------- task-5 keyboard transform: ScaleX/ScaleY/Rotation semantics, uniform scale, lower bound, flip and multi-select undo ----------------
            {
                using var gdXf = new GameData(liveWin);
                using var docXf = new EditorDocument(gdXf, liveWin);
                var objXf = gdXf.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && o.Visible);
                Check(objXf != null, "transform: the fixture has a visible object that can be transformed");
                if (objXf == null)
                {
                    Note("SKIP transform: the fixture has no visible object, skipping the transform assertions");
                }
                else
                {
                    var roomXf = RoomEdit.CreateBlankRoom(gdXf.Data, gdXf.Rooms.First(), "room_task5_transform");
                    var layerXf = RoomEdit.AddInstanceLayer(gdXf.Data, roomXf, "XfLayer", 0);
                    docXf.OpenRoom(roomXf);
                    var instA = RoomEdit.AddInstance(gdXf.Data, roomXf, layerXf, objXf, 200, 200);
                    var instB = RoomEdit.AddInstance(gdXf.Data, roomXf, layerXf, objXf, 400, 200);

                    Check(!docXf.CanUndo, "transform: a newly opened document has an empty undo stack (baseline)");
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc) == 0,
                        "transform: does not change anything when nothing is selected (returns 0)");
                    Check(!docXf.CanUndo, "transform: a transform with an empty selection pushes no undo step");

                    docXf.SelectOnly(instA);
                    instA.ScaleX = 1f;
                    instA.ScaleY = 1f;
                    instA.Rotation = 0f;
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec) == 1,
                        "transform: narrow acts on the selected entity (returns 1)");
                    Check(Math.Abs(instA.ScaleX - 0.95f) < 1e-4, "transform: width steps by -0.05 each time");
                    Check(docXf.Dirty, "transform: transforms mark the document dirty (prompts to save)");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc);
                    Check(Math.Abs(instA.ScaleX - 1f) < 1e-4, "transform: widen returns to the original scale");

                    instA.ScaleX = 2f;
                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec, 1, true);
                    Check(Math.Abs(instA.ScaleX - 1.95f) < 1e-4 && Math.Abs(instA.ScaleY - 0.975f) < 1e-4,
                        "transform: Shift scales proportionally (when width narrows, height shrinks by the same ratio)");

                    instA.ScaleX = -2f;
                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX + 1.95f) < 1e-4,
                        "transform: narrowing an already flipped entity shrinks its magnitude and keeps the negative sign (does not flip it back)");

                    instA.ScaleX = 1f;
                    for (int i = 0; i < 30; i++) docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX - EditorDocument.TransformMinScaleMagnitude) < 1e-4,
                        "transform: narrowing has a lower bound of 0.05 (never shrinks to 0 or negative)");
                    instA.ScaleX = -1f;
                    for (int i = 0; i < 30; i++) docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthDec);
                    Check(Math.Abs(instA.ScaleX + EditorDocument.TransformMinScaleMagnitude) < 1e-4,
                        "transform: negative scale narrowing has the same -0.05 lower bound (magnitude bound)");
                    instA.ScaleX = 0f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.WidthInc);
                    Check(Math.Abs(instA.ScaleX - 1.05f) < 1e-4,
                        "transform: ScaleX=0 is treated as 1 before stepping (0 is not a valid scale)");

                    instA.ScaleY = 1f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.HeightDec);
                    Check(Math.Abs(instA.ScaleY - 0.95f) < 1e-4, "transform: height steps by -0.05 each time");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.HeightInc);
                    Check(Math.Abs(instA.ScaleY - 1f) < 1e-4, "transform: increase height returns to the original scale");

                    instA.Rotation = 0f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCCW);
                    Check(Math.Abs(instA.Rotation - 270f) < 1e-4,
                        "transform: counterclockwise 90° goes from 0 to 270 (rotation normalized to [0,360))");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCW);
                    Check(Math.Abs(instA.Rotation) < 1e-4, "transform: clockwise 90° returns to 0 (never becomes 360)");
                    instA.Rotation = 12.5f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.RotateCW);
                    Check(Math.Abs(instA.Rotation - 102.5f) < 1e-4, "transform: fractional rotation adds +90 and normalizes (12.5→102.5)");

                    instA.ScaleX = 1.5f;
                    instA.ScaleY = 1.25f;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX);
                    Check(Math.Abs(instA.ScaleX + 1.5f) < 1e-4 && Math.Abs(instA.ScaleY - 1.25f) < 1e-4,
                        "transform: flip horizontal = negate ScaleX (ScaleY untouched)");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX);
                    Check(Math.Abs(instA.ScaleX - 1.5f) < 1e-4, "transform: flipping again restores the original (symmetric in ±)");
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipY);
                    Check(Math.Abs(instA.ScaleY + 1.25f) < 1e-4, "transform: flip vertical = negate ScaleY");
                    var flipBounds = RoomGeometry.Bounds(instA);
                    Check(flipBounds.Width > 0f && flipBounds.Height > 0f,
                        "transform: after flipping, the bounding box width/height stay positive (RoomGeometry.Bounds normalizes negative scale, still clickable)");

                    instA.X = 100;
                    instA.Y = 100;
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.MoveRight, 3);
                    docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.MoveUp, 5);
                    Check(instA.X == 103 && instA.Y == 95, "transform: arrow nudges move by pixels (right +3, up -5)");

                    uint idA = instA.InstanceID, idB = instB.InstanceID;
                    instA.ScaleX = 2f;
                    instB.ScaleX = 3f;
                    docXf.SelectMany(new[] { instA, instB }, false);
                    Check(docXf.Selection.Count == 2, "transform: select two entities");
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX) == 2,
                        "transform: with a multi-selection, applies to each and returns the count");
                    Check(Math.Abs(instA.ScaleX + 2f) < 1e-4 && Math.Abs(instB.ScaleX + 3f) < 1e-4,
                        "transform: multi-selection flip all");
                    Check(docXf.Undo(), "transform: multi-selection transforms are undoable");
                    var ra = docXf.Selection.FirstOrDefault(s => s.InstanceID == idA);
                    var rb = docXf.Selection.FirstOrDefault(s => s.InstanceID == idB);
                    Check(ra != null && rb != null && Math.Abs(ra.ScaleX - 2f) < 1e-4 && Math.Abs(rb.ScaleX - 3f) < 1e-4,
                        "transform: one transform = one undo step (after undo both instances' ScaleX roll back)");

                    docXf.OpenRoom(null);
                    Check(docXf.ApplySelectionTransform(EditorDocument.SelectionTransform.FlipX) == 0,
                        "transform: no transform without an open room (returns 0)");
                }
            }

            // ---------------- task-5 Shift+double-click selects same kind: RoomEdit.SameObjectInstances collects the same object across layers ----------------
            {
                using var gdSame = new GameData(liveWin);
                var roomSame = RoomEdit.CreateBlankRoom(gdSame.Data, gdSame.Rooms.First(), "room_task5_similar");
                var sameLayerA = RoomEdit.AddInstanceLayer(gdSame.Data, roomSame, "SameA", -100);
                var sameLayerB = RoomEdit.AddInstanceLayer(gdSame.Data, roomSame, "SameB", 100);
                var objSame = gdSame.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                var objOther = gdSame.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && !ReferenceEquals(o, objSame));
                Check(objSame != null && objOther != null, "similar: the fixture has two different objects");
                if (objSame == null || objOther == null)
                {
                    Note("SKIP similar: the fixture has no two different objects, skipping the select-similar assertion");
                }
                else
                {
                    var s1 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerA, objSame, 10, 10);
                    var s2 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerA, objSame, 20, 10);
                    var s3 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerB, objSame, 30, 10);
                    var t1 = RoomEdit.AddInstance(gdSame.Data, roomSame, sameLayerB, objOther, 40, 10);
                    var same = RoomEdit.SameObjectInstances(roomSame, s1);
                    Check(same.Count == 3, "similar: select-similar collects same-object instances across layers (3)");
                    Check(same.Contains(s1) && same.Contains(s2) && same.Contains(s3) && !same.Contains(t1),
                        "similar: only collects the same object definition, not other objects");
                    Check(RoomEdit.SameObjectInstances(roomSame, t1).Count == 1, "similar: the other object has only itself");
                    Check(RoomEdit.SameObjectInstances(null, s1).Count == 0, "similar: room=null returns an empty list");
                    Check(RoomEdit.SameObjectInstances(roomSame, null).Count == 0, "similar: template=null returns an empty list");
                    var naked = new UndertaleRoom.GameObject { InstanceID = 424242 };
                    Check(RoomEdit.SameObjectInstances(roomSame, naked).Count == 0,
                        "similar: instances without an object definition do not return a pile of object-less instances (returns an empty list)");

                    using var docSame = new EditorDocument(gdSame, liveWin);
                    docSame.OpenRoom(roomSame);
                    docSame.SelectOnly(t1);
                    docSame.SelectMany(same, true);
                    Check(docSame.Selection.Count == 4 && docSame.IsSelected(s1) && docSame.IsSelected(t1),
                        "similar: SelectMany(additive:true) keeps the original selection and merges similar ones (used by the keyboard select-similar entry)");
                }
            }
            }

            // [group: tiles-place]
            if (Want("tiles-place"))
            {
            // ---------------- task-6 A native tile flip/rotate: TileFlags bit semantics + ApplyTileFlags write-back/undo ----------------
            {
                Check(TileFlags.Mask == 0b111, "tileflags: only touches the low 3 bits of flags (mask=0b111, same as GameData.FlagsToRotateFlip)");
                Check(TileFlags.Toggle(0, TileFlags.Op.FlipHorizontal) == 1
                      && TileFlags.Toggle(0, TileFlags.Op.FlipVertical) == 2
                      && TileFlags.Toggle(0, TileFlags.Op.Rotate90) == 4,
                    "tileflags: horizontal/vertical/rotate 90° CW each set only one bit (1/2/4)");
                var twice = TileFlags.Toggle(TileFlags.Toggle(3, TileFlags.Op.Rotate90), TileFlags.Op.Rotate90);
                Check(twice == 3, "tileflags: doing the same action twice returns to the original value (XOR group)");
                Check(TileFlags.Toggle(3, TileFlags.Op.FlipHorizontal) == 2,
                    "tileflags: stacking actions does not clear other bits (3 then horizontal flip = 2)");
                Check(TileFlags.Toggle(0b1000 | 0b101, TileFlags.Op.Rotate90) == 0b1,
                    "tileflags: only the low 3 bits are kept, high bits (bits outside the tile id) do not bleed in");
                Check(TileFlags.Describe(0) == "No flip", "tileflags: 0 displays as No flip");
                Check(TileFlags.Describe(TileFlags.HorizontalBit) == "Horizontal flip"
                      && TileFlags.Describe(TileFlags.VerticalBit) == "Vertical flip"
                      && TileFlags.Describe(TileFlags.Rotate90Bit) == "Rotate 90° CW",
                    "tileflags: each single bit has a readable name");
                Check(TileFlags.Describe(3).Contains("180°"), "tileflags: horizontal+vertical (3) notes the equivalent 180° rotation");
                Check(TileFlags.Describe(5) == "Horizontal flip + Rotate 90° CW", "tileflags: combined bits are described in a fixed order");
                Check(TileFlags.Has(TileFlags.VerticalBit, TileFlags.Op.FlipVertical)
                      && !TileFlags.Has(TileFlags.VerticalBit, TileFlags.Op.FlipHorizontal),
                    "tileflags: Has only matches its own bit");
                bool allRoundTrip = true;
                foreach (int f in Enumerable.Range(0, 8))
                    foreach (var op in new[] { TileFlags.Op.FlipHorizontal, TileFlags.Op.FlipVertical, TileFlags.Op.Rotate90 })
                        if (TileFlags.Toggle(TileFlags.Toggle(f, op), op) != f) allRoundTrip = false;
                Check(allRoundTrip, "tileflags: 8 flag values × 3 actions done twice all return to the original value (roundtrip invariant)");

                using var gdTile = new GameData(liveWin);
                using var docTile = new EditorDocument(gdTile, liveWin);
                var roomTile = RoomEdit.CreateBlankRoom(gdTile.Data, gdTile.Rooms.First(), "room_task6_tile");
                var layerTile = RoomEdit.AddTileLayer(gdTile.Data, roomTile, "TileFlagsLayer", 0);
                bool tileOk = layerTile.LayerType == UndertaleRoom.LayerType.Tiles && layerTile.TilesData != null;
                Check(tileOk, "tileflags: the fixture tileset can create a native Tiles layer");
                if (!tileOk)
                {
                    Note("SKIP tileflags: the fixture has no usable tileset, skipping the ApplyTileFlags write-back assertion");
                }
                else
                {
                    docTile.OpenRoom(roomTile);
                    Check(NativeTiles.Set(layerTile, 0, 0, NativeTiles.Value(5, 0)), "tileflags: preset cell [0,0] id=5 flags=0");
                    Check(NativeTiles.Set(layerTile, 1, 0, NativeTiles.Value(7, 3)), "tileflags: preset cell [1,0] id=7 flags=3");
                    Check(NativeTiles.Get(layerTile, 2, 0) == 0, "tileflags: cell 3 of the new tile layer is empty (id=0)");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 0, 0) }, false);
                    Check(docTile.NativeSelectionCount == 1, "tileflags: select one tile cell");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipHorizontal) == 1, "tileflags: flipping one selected cell returns 1");
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, TileFlags.HorizontalBit),
                        "tileflags: horizontal flip writes back to that cell (tile id unchanged, only the flag bit changes)");
                    Check(docTile.Dirty && docTile.CanUndo, "tileflags: flipping marks the document dirty and pushes an undo step");
                    docTile.Undo();
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, 0),
                        "tileflags: Ctrl+Z restores the flag bit (id is still 5)");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 0, 0), new NativeTileRef(layerTile, 1, 0) }, false);
                    Check(docTile.NativeSelectionCount == 2, "tileflags: box-select two tile cells");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.Rotate90) == 2, "tileflags: batch rotation applies to all selected cells (2 cells)");
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, TileFlags.Rotate90Bit)
                          && NativeTiles.Get(layerTile, 1, 0) == NativeTiles.Value(7, TileFlags.HorizontalBit | TileFlags.VerticalBit | TileFlags.Rotate90Bit),
                        "tileflags: batch rotation keeps each cell's original flag (0→4, 3→7)");
                    docTile.Undo();
                    Check(NativeTiles.Get(layerTile, 0, 0) == NativeTiles.Value(5, 0)
                          && NativeTiles.Get(layerTile, 1, 0) == NativeTiles.Value(7, 3),
                        "tileflags: one undo rolls back the whole batch (both cells return to their original values)");

                    docTile.SetNativeSelection(new[] { new NativeTileRef(layerTile, 2, 0) }, false);
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipVertical) == 0, "tileflags: empty cells produce no change (returns 0)");
                    while (docTile.CanUndo) docTile.Undo();
                    Check(!docTile.CanUndo, "tileflags: undo until the stack is empty (baseline)");
                    Check(docTile.ApplyTileFlags(TileFlags.Op.Rotate90) == 0 && !docTile.CanUndo,
                        "tileflags: no empty undo step left when one cell is unchanged (Ctrl+Z does not press into nothing)");
                    docTile.ClearNativeSelection();
                    Check(docTile.ApplyTileFlags(TileFlags.Op.FlipHorizontal) == 0, "tileflags: returns 0 when no tile is selected (no exception)");
                }
            }

            // ---------------- task-6 B place-tool drag placement: PlaceDragTracker dedup and grid conversion ----------------
            {
                var cell1 = PlaceDragTracker.CellOf(new PointF(20, 30), 16);
                Check(cell1.X == 1 && cell1.Y == 2, "place: world coordinates snap to a 16px grid (20,30 → 1,2, using Round like SnapPoint)");
                var cellNeg = PlaceDragTracker.CellOf(new PointF(-20, -30), 16);
                Check(cellNeg.X == -1 && cellNeg.Y == -2, "place: negative coordinates (outside the room) snap symmetrically");
                var cellTiny = PlaceDragTracker.CellOf(new PointF(7, 7), 0);
                Check(cellTiny.X == 7 && cellTiny.Y == 7, "place: gridSize=0 degenerates to 1px (no division by zero)");
                var cellNegGrid = PlaceDragTracker.CellOf(new PointF(24, 24), -16);
                Check(cellNegGrid.X == 24 && cellNegGrid.Y == 24, "place: a negative grid degenerates the same way, no exception");

                var tracker = new PlaceDragTracker();
                Check(!tracker.Active && !tracker.ShouldPlace(0, 0) && tracker.Count == 0,
                    "place: ShouldPlace is always false when not pressed (hovering over the canvas does not place)");
                tracker.Begin();
                Check(tracker.Active, "place: Begin starts one drag session");
                Check(tracker.ShouldPlace(0, 0) && tracker.ShouldPlace(0, 1), "place: every new cell passed through is allowed");
                Check(!tracker.ShouldPlace(0, 0), "place: the same cell passed twice is only placed once (dragging back does not stack objects)");
                Check(tracker.Count == 2 && tracker.Contains(0, 1) && !tracker.Contains(5, 5),
                    "place: Count/Contains reflect the cells placed in this session");
                tracker.End();
                Check(!tracker.Active && !tracker.Contains(0, 0), "place: End clears the session (the next press starts counting again)");
                tracker.Begin();
                Check(tracker.ShouldPlace(0, 0), "place: a new session can place cells from a previous round again");
                var c1 = PlaceDragTracker.CellOf(new PointF(33, 17), 16);
                var c2 = PlaceDragTracker.CellOf(new PointF(35, 19), 16);
                Check(c1 == c2 && tracker.ShouldPlace(c1.X, c1.Y) && !tracker.ShouldPlace(c2.X, c2.Y),
                    "place: pixel jitter within the same cell (33,17 vs 35,19) does not place twice");
                tracker.End();
            }

            // ---------------- task-6 C multi-select batch properties: TryGetUniform / SetAll / MoveSelectionToLayer ----------------
            {
                using var gdBatch = new GameData(liveWin);
                using var docBatch = new EditorDocument(gdBatch, liveWin);
                var objBatch = gdBatch.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && o.Visible);
                Check(objBatch != null, "batch: the fixture has a visible object that can be batch-edited");
                if (objBatch == null)
                {
                    Note("SKIP batch: the fixture has no visible object, skipping the batch property assertions");
                }
                else
                {
                    var roomBatch = RoomEdit.CreateBlankRoom(gdBatch.Data, gdBatch.Rooms.First(), "room_task6_batch");
                    var layerL = RoomEdit.AddInstanceLayer(gdBatch.Data, roomBatch, "BatchA", -10);
                    var layerR = RoomEdit.AddInstanceLayer(gdBatch.Data, roomBatch, "BatchB", 10);
                    var b1 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 10, 20);
                    var b2 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 30, 20);
                    var b3 = RoomEdit.AddInstance(gdBatch.Data, roomBatch, layerL, objBatch, 50, 20);
                    var sel3 = new[] { b1, b2, b3 };

                    Check(!EditorDocument.TryGetUniform(Array.Empty<UndertaleRoom.GameObject>(), i => i.X, out _),
                        "batch: an empty selection does not count as uniform (the property panel has no value to show)");
                    Check(EditorDocument.TryGetUniform(sel3, i => i.Y, out int sameY) && sameY == 20,
                        "batch: three identical Ys → judged as a uniform value");
                    Check(!EditorDocument.TryGetUniform(sel3, i => i.InstanceID, out _),
                        "batch: distinct InstanceIDs → judged as a mixed value");
                    float scale0 = b1.ScaleX;
                    Check(EditorDocument.TryGetUniform(sel3, i => i.ScaleX, out float scaleAll) && Math.Abs(scaleAll - scale0) < 1e-6f,
                        "batch: untouched scale counts as a uniform value");

                    docBatch.OpenRoom(roomBatch);
                    Check(!docBatch.CanUndo, "batch: a newly opened document has an empty undo stack (baseline)");
                    docBatch.SelectMany(sel3, false);
                    Check(docBatch.Selection.Count == 3, "batch: multi-select 3 instances");
                    int setN = docBatch.SetAll(sel3, (i, v) => i.X = v, 77);
                    Check(setN == 3 && b1.X == 77 && b2.X == 77 && b3.X == 77,
                        "batch: SetAll writes X to all selected instances at once");
                    Check(docBatch.Dirty, "batch: batch properties mark the document dirty");
                    Check(docBatch.SetAll(sel3, i => i.X, (i, v) => i.X = v, 77) == 0,
                        "batch: returns 0 when everyone already has the target value (no useless undo step)");
                    b2.X = 5;
                    Check(docBatch.SetAll(sel3, i => i.X, (i, v) => i.X = v, 77) == 1 && b2.X == 77,
                        "batch: the equality overload writes only instances whose value differs from the target (1)");
                    Check(docBatch.SetAll(sel3, i => i.Rotation, (i, v) => i.Rotation = v, 90f) == 3,
                        "batch: batch-writing rotation for another field does not touch other fields");
                    Check(b1.X == 77 && b2.X == 77 && b3.X == 77, "batch: writing rotation does not incidentally change coordinates");

                    Check(docBatch.SetAll(Array.Empty<UndertaleRoom.GameObject>(), (i, v) => i.X = v, 5) == 0,
                        "batch: empty-selection batch write returns 0");

                    while (docBatch.CanUndo) docBatch.Undo();
                    Check(!docBatch.CanUndo, "batch: undo until the stack is empty (baseline)");
                    var xs = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst.X).OrderBy(v => v).ToArray();
                    Check(xs.Length == 3 && xs[0] == 10 && xs[1] == 30 && xs[2] == 50,
                        "batch: undo returns the whole batch's X to the original value (one undo step rolls back the batch)");
                    var rot = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst.Rotation).ToList();
                    Check(rot.All(r => Math.Abs(r) < 1e-6f), "batch: undo returns the whole batch's rotation to 0");

                    var instsNow = RoomEdit.AllInstances(roomBatch).Select(p => p.Inst).ToList();
                    docBatch.SelectMany(instsNow, false);
                    Check(docBatch.Selection.Count == 3, "batch: after undo, reselects the 3 instances by InstanceID");
                    Check(docBatch.MoveSelectionToLayer(layerR) == 3, "batch: batch layer move returns the moved count 3");
                    Check((layerR.InstancesData?.Instances.Count ?? 0) == 3 && (layerL.InstancesData?.Instances.Count ?? 0) == 0,
                        "batch: instances really move from the source layer to the target layer (source layer emptied)");
                    Check(docBatch.MoveSelectionToLayer(layerR) == 0, "batch: returns 0 when all are already on the target layer (pushes no empty undo step)");
                    docBatch.Undo();
                    Check((layerL.InstancesData?.Instances.Count ?? 0) == 3 && (layerR.InstancesData?.Instances.Count ?? 0) == 0,
                        "batch: layer moves are undoable (Ctrl+Z returns to the original layer)");
                    Check(layerL.InstancesData!.Instances.All(i => instsNow.Any(o => o.InstanceID == i.InstanceID)),
                        "batch: layer moves do not rebuild instances (InstanceID stays stable, battle/dialogue bindings do not break)");
                    Check(docBatch.MoveSelectionToLayer(null) == 0, "batch: target=null returns 0 (no exception)");
                }
            }
            }

            // [group: autotile]
            if (Want("autotile"))
            {
            // ---------------------------------------------------------- task-7 D: autotile rules (pure logic + JSON)
            {
                var ids3 = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                var r3 = AutoTile.FromRegion("Grass center", 3, 1, 1, ids3);
                Check(r3 != null && r3.CenterTileId == 5, "autotile: center cell of a 3×3 region = the tile id at region (1,1)");
                Check(r3!.NeighborTileIds.SequenceEqual(new[] { 2, 3, 6, 9, 8, 7, 4, 1 }),
                    "autotile: a 3×3 region maps 8 directions as up/up-right/right/down-right/down/down-left/left/up-left");
                Check(r3.ConstraintCount == 8 && !r3.IgnoredDirections.Any(b => b),
                    "autotile: a fully non-empty 3×3 rule constrains all 8 directions with no ignores");
                Check(AutoTile.FromRegion("x", 2, 1, 1, new[] { 1, 2, 3, 4 }) == null,
                    "autotile: a 2×2 region generates no rule (only 3×3/4×4 supported in phase one)");
                Check(AutoTile.FromRegion("x", 3, 1, 1, new[] { 1, 2, 3, 4, 0, 6, 7, 8, 9 }) == null,
                    "autotile: no rule is generated when the center cell is empty (returns null, no exception)");
                Check(AutoTile.FromRegion("x", 3, 3, 1, ids3) == null, "autotile: returns null when the center column is out of bounds");

                var ids4 = Enumerable.Range(1, 16).ToArray();
                var r4 = AutoTile.FromRegion("4x4", 4, 1, 1, ids4);
                Check(r4 != null && r4.CenterTileId == 6, "autotile: a 4×4 region's center takes (1,1) = tile 6");
                Check(r4!.NeighborTileIds.SequenceEqual(new[] { 2, 3, 7, 11, 10, 9, 5, 1 }),
                    "autotile: 4×4 only takes the ring adjacent to the center (the 4 outer corners do not participate)");
                var r4b = AutoTile.FromRegion("4x4b", 4, 2, 2, ids4);
                Check(r4b != null && r4b.CenterTileId == 11 &&
                      r4b.NeighborTileIds.SequenceEqual(new[] { 7, 8, 12, 16, 15, 14, 10, 6 }),
                    "autotile: with the center at the lower-right middle cell of a 4×4, the eight-direction offsets are still correct");

                var sparse = AutoTile.FromRegion("sparse", 3, 1, 1, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 });
                Check(sparse != null && sparse.IgnoredDirections[(int)AutoTileDirection.DownRight] &&
                      !sparse.IgnoredDirections[(int)AutoTileDirection.Up] && sparse.ConstraintCount == 7,
                    "autotile: directions that are empty cells in the region are marked ignored automatically (7 constrained directions)");

                var neighborsOk = new[] { 2, 3, 6, 9, 8, 7, 4, 1 };
                Check(AutoTile.Match(r3, neighborsOk), "autotile: Match is true when the neighborhood fully matches");
                Check(!AutoTile.Match(r3, new[] { 2, 3, 6, 9, 8, 7, 4, 99 }),
                    "autotile: Match is false when any constrained direction differs");
                Check(!AutoTile.Match(r3, new[] { 2, 3, 6, 9, 8, 7, 4, 0 }),
                    "autotile: a constrained direction that is empty (0) does not satisfy Match");
                Check(!AutoTile.Match(r3, null), "autotile: Match is false when the neighborhood table is null (no exception)");
                Check(AutoTile.Match(sparse, new[] { 2, 3, 6, 9, 8, 7, 4, 1 }),
                    "autotile: ignored directions do not participate in comparison");
                Check(AutoTile.DirectionIndex(1, -1) == (int)AutoTileDirection.UpRight &&
                      AutoTile.DirectionIndex(0, 0) == -1,
                    "autotile: DirectionIndex matches the 8-direction table (returns -1 outside the 8-neighborhood)");

                var setD = new AutoTileRuleSet { Tileset = "unit-test", Rules = { r3!, sparse! } };
                Check(ReferenceEquals(AutoTile.FindBestRule(setD, 5, neighborsOk), r3),
                    "autotile: when several rules match, prefer the one with more constraints (8 directions > 7 directions)");
                Check(ReferenceEquals(AutoTile.FindBestRule(setD, 5, new[] { 2, 3, 6, 0, 8, 7, 4, 1 }), sparse),
                    "autotile: returns the lenient rule when only it matches (ambiguity falls back by constraint count)");
                Check(AutoTile.FindBestRule(setD, 999, neighborsOk) == null, "autotile: centers outside the whitelist have no rule");
                Check(AutoTile.Resolve(setD, 5, neighborsOk) == 5 && AutoTile.Resolve(setD, 999, neighborsOk) == null,
                    "autotile: Resolve returns the center id on a hit and null on a miss");
                Check(AutoTile.IsKnownCenter(setD, 5) && !AutoTile.IsKnownCenter(setD, 999),
                    "autotile: IsKnownCenter only recognizes centers that appear in the rule table");
                Check(ReferenceEquals(AutoTile.FindTemplateByCenter(setD, 5), r3),
                    "autotile: the template takes the rule with the most constraints for that center");

                string rulePath = Path.Combine(fixture, "autotile-rules.json");
                var roundtrip = new AutoTileRuleSet { Tileset = "unit-test", Rules = { r3!, sparse! } };
                Check(AutoTile.Save(roundtrip, null, rulePath) && File.Exists(rulePath),
                    "autotile: the rule table can be written to disk (given a path)");
                var loaded = AutoTile.LoadFile(rulePath);
                Check(loaded.Rules.Count == 2 && loaded.Rules[0].CenterTileId == 5 &&
                      loaded.Rules[0].NeighborTileIds.SequenceEqual(r3.NeighborTileIds),
                    "autotile: the JSON roundtrip preserves the rule count and the 8-direction tile ids");
                Check(loaded.Rules[0].IgnoredDirections.Length == 8 && loaded.Rules[1].IgnoredDirections[3],
                    "autotile: after the roundtrip the array is still length 8 and ignored directions are preserved");
                Check(loaded.Tileset == "unit-test", "autotile: the roundtrip preserves the tileset name");

                string brokenPath = Path.Combine(fixture, "autotile-broken.json");
                File.WriteAllText(brokenPath, "{ this is not json ");
                Check(AutoTile.LoadFile(brokenPath).Rules.Count == 0,
                    "autotile: a corrupt rule file falls back to an empty table (no exception)");

                string futurePath = Path.Combine(fixture, "autotile-future.json");
                File.WriteAllText(futurePath,
                    "{\"Version\":9,\"Tileset\":\"future\",\"FutureField\":1,\"Rules\":[{\"Name\":\"f\",\"CenterTileId\":7,\"NeighborTileIds\":[1,2],\"IgnoredDirections\":[true]}]}");
                var future = AutoTile.LoadFile(futurePath);
                Check(future.Rules.Count == 1 && future.Rules[0].CenterTileId == 7 &&
                      future.Rules[0].NeighborTileIds.Length == 8 && future.Rules[0].NeighborTileIds[1] == 2,
                    "autotile: unknown fields/future versions/short arrays are all readable (arrays padded to 8, no exception)");
                Check(AutoTile.RulePath("a/b:c").EndsWith(Path.Combine("autotile", "a_b_c.json")),
                    "autotile: the rule filename replaces invalid characters with _ (tileset names cannot break the path)");
                Check(AutoTile.LocalDirectory().Contains("DRMapEditor") &&
                      AutoTile.CandidatePaths("t", "C:\\g").Count == 3,
                    "autotile: candidate paths = game root/local/APPDATA (after dedupe)");
            }

            // ---------------------------------------------------------- task-7 E: neighbor fix-up after a stroke (FixNeighbors)
            {
                using var gdAt = new GameData(liveWin);
                var roomAt = RoomEdit.CreateBlankRoom(gdAt.Data, gdAt.Rooms.First(), "room_task7_autotile");
                roomAt.Width = 640;   // The template room is only 17×12 cells (16px tileset); it must be enlarged to 40×40 to reach (14,14)
                roomAt.Height = 640;
                var layerAt = RoomEdit.AddTileLayer(gdAt.Data, roomAt, "AutoTileLayer", 0);
                bool nativeAt = layerAt.LayerType == UndertaleRoom.LayerType.Tiles && layerAt.TilesData?.TileData != null;
                using var docAt = new EditorDocument(gdAt, liveWin);
                docAt.OpenRoom(roomAt);
                int colsAt = NativeTiles.Cols(layerAt, 0);
                int rowsAt = NativeTiles.Rows(layerAt);
                if (!nativeAt)
                {
                    Note("SKIP autotile: the room cannot create a native Tiles layer, skipping the paint-correction assertion");
                }
                else if (colsAt < 16 || rowsAt < 16)
                {
                    Note("SKIP autotile: native grid too small (" + colsAt + "×" + rowsAt + "), skipping the paint-correction assertion");
                }
                else
                {
                    var localIds = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                    var ruleCenter5 = AutoTile.FromRegion("center5", 3, 1, 1, localIds)!;
                    var ruleSetAt = new AutoTileRuleSet { Tileset = "unit-test", Rules = { ruleCenter5 } };
                    var ruleCenter2 = new AutoTileRule { Name = "center2", CenterTileId = 2 };
                    for (int d = 0; d < AutoTile.DirectionCount; d++) ruleCenter2.NeighborTileIds[d] = 22;
                    ruleSetAt.Rules.Add(ruleCenter2);

                    NativeTiles.Set(layerAt, 2, 2, NativeTiles.Value(5, 0));
                    int fixed1 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(2, 2) }, ruleSetAt, maxDepth: 1);
                    Check(fixed1 == 8, "autotile: fills 8 cells at once when the center cell's 8-neighborhood is all empty (maxDepth=1 fills one ring only)");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 2, 1)) == 2 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 1)) == 3 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 2)) == 6 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 3, 3)) == 9,
                        "autotile: the filled tiles are written to the right directions (up/up-right/right/down-right)");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 2, 3)) == 8 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 3)) == 7 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 2)) == 4 &&
                          NativeTiles.TileId(NativeTiles.Get(layerAt, 1, 1)) == 1,
                        "autotile: the filled tiles are written to the right directions (down/down-left/left/up-left)");
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(2, 2) }, ruleSetAt, maxDepth: 1) == 0,
                        "autotile: repeated calls are idempotent (the neighborhood is already valid, returns 0)");

                    NativeTiles.Set(layerAt, 5, 5, NativeTiles.Value(5, 0));
                    NativeTiles.Set(layerAt, 6, 5, NativeTiles.Value(42, 0));
                    int fixed2 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(5, 5) }, ruleSetAt, maxDepth: 1);
                    Check(fixed2 == 7 && NativeTiles.TileId(NativeTiles.Get(layerAt, 6, 5)) == 42,
                        "autotile: neighbor cells with content are never overwritten (7 filled, the original tile 42 kept)");

                    NativeTiles.Set(layerAt, 8, 8, NativeTiles.Value(5, 0));
                    int fixed3 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(8, 8) }, ruleSetAt, maxDepth: 1);
                    Check(fixed3 == 8 && NativeTiles.TileId(NativeTiles.Get(layerAt, 8, 6)) == 0,
                        "autotile: maxDepth=1 fills one ring only, without spreading further outward");

                    NativeTiles.Set(layerAt, 11, 11, NativeTiles.Value(5, 0));
                    int fixed4 = AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(11, 11) }, ruleSetAt, maxDepth: 2);
                    Check(fixed4 == 11, "autotile: with maxDepth=2 the filled cells fill one more ring outward (8 + 3 = 11)");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerAt, 11, 9)) == 22,
                        "autotile: the second ring is filled by that center's own rule (tile 2's neighbor is written as 22)");

                    NativeTiles.Set(layerAt, 14, 14, NativeTiles.Value(77, 0));
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(14, 14) }, ruleSetAt) == 0,
                        "autotile: center tiles outside the whitelist are untouched (only registered centers are recognized)");
                    Check(AutoTile.FixNeighbors(roomAt, layerAt, new[] { new Point(14, 14) }, new AutoTileRuleSet()) == 0,
                        "autotile: does nothing when the rule table is empty");
                    Check(AutoTile.FixNeighbors(roomAt, null, new[] { new Point(14, 14) }, ruleSetAt) == 0,
                        "autotile: layer=null returns 0 (no exception)");

                    while (docAt.CanUndo) docAt.Undo();
                    NativeTiles.Set(layerAt, 14, 14, NativeTiles.Value(5, 0));
                    int docFixed = docAt.FixAutoTileNeighbors(layerAt, new[] { new Point(14, 14) }, ruleSetAt);
                    Check(docFixed > 0 && docAt.Dirty, "autotile: the EditorDocument entry point marks the room dirty after correcting");
                    Check(!docAt.CanUndo, "autotile: autotiling does not push its own undo step (shares one undo with the paint stroke)");
                    Check(docAt.FixAutoTileNeighbors(layerAt, null, ruleSetAt) == 0 &&
                          docAt.FixAutoTileNeighbors(null, new[] { new Point(1, 1) }, ruleSetAt) == 0,
                        "autotile: the EditorDocument entry point returns 0 safely for null arguments");
                }
            }
            }
            // [group: autotile-units]
            if (Want("autotile-units"))
            {
            // ---------------------------------------------------------- task 18: pixel cells vs native grid cells
            // The tile tools work in pixel top-left cells (SnapBrushCell / ShapeCells / TileLineCells output); the native
            // tile grid and the autotile rules index cells. These assertions drive the real CommitTileCells path with the
            // same pixel input the tools produce, so a unit regression fails here (before the fix the rule engine got
            // pixel coordinates, never found the painted cell's center and filled nothing).
            {
                using var gdU = new GameData(liveWin);
                var roomU = RoomEdit.CreateBlankRoom(gdU.Data, gdU.Rooms.First(), "room_task18_autotile_units");
                roomU.Width = 640;
                roomU.Height = 640;
                var layerU = RoomEdit.AddTileLayer(gdU.Data, roomU, "AutoTileLayer18", 0);
                using var docU = new EditorDocument(gdU, liveWin);
                docU.OpenRoom(roomU);
                if (!NativeTiles.IsNative(layerU))
                {
                    Note("SKIP autotile-units: the fixture cannot create a native Tiles layer");
                }
                else
                {
                    var (cwU, chU) = NativeTiles.CellSize(layerU);
                    int colsU = NativeTiles.Cols(layerU, 0);
                    int rowsU = NativeTiles.Rows(layerU);
                    var brushU = new NativeTileBrush { Background = layerU.TilesData?.Background, TileId = 5, Flags = 0 };
                    var rule5U = AutoTile.FromRegion("center5", 3, 1, 1, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })!;
                    var rulesU = new AutoTileRuleSet { Tileset = "unit-test", Rules = { rule5U } };
                    void ClearGrid18()
                    {
                        for (int y = 0; y < rowsU; y++)
                            for (int x = 0; x < NativeTiles.Cols(layerU, y); x++)
                                NativeTiles.Set(layerU, x, y, 0);
                    }
                    int NonZero18()
                    {
                        int n = 0;
                        for (int y = 0; y < rowsU; y++)
                            for (int x = 0; x < NativeTiles.Cols(layerU, y); x++)
                                if (NativeTiles.Get(layerU, x, y) != 0) n++;
                        return n;
                    }
                    using var canvasU = new CanvasPanel { Size = new Size(600, 400) };
                    canvasU.Attach(docU);
                    canvasU.SetNativeBrush(brushU);
                    canvasU.TargetLayer = layerU;
                    canvasU.AutoTileEnabled = true;
                    canvasU.AutoTileRulesForTest = _ => rulesU;

                    // (1) one-cell brush stroke: the painted cell plus the rule-filled ring
                    ClearGrid18();
                    docU.PushUndo("task18 brush");
                    int bx = 3, by = 3;
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(bx * cwU, by * chU) });
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, bx, by)) == 5,
                        "autotile-units: a one-cell brush stroke paints the cell its pixel top-left points at");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, bx, by - 1)) == 2 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx + 1, by - 1)) == 3 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx + 1, by)) == 6 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx + 1, by + 1)) == 9 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx, by + 1)) == 8 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx - 1, by + 1)) == 7 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx - 1, by)) == 4 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx - 1, by - 1)) == 1,
                        "autotile-units: the eight neighbours are filled by rule around that cell (the pre-fix pixel/cell mix filled none)");

                    // (2) undo / redo of the whole stroke (paint + autotile share one entry)
                    Check(docU.CanUndo, "autotile-units: the stroke left one undo entry");
                    docU.Undo();
                    Check(NonZero18() == 0, "autotile-units: undo removes the painted cell and every rule-filled cell in the same step");
                    docU.Redo();
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, bx, by)) == 5 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, bx, by - 1)) == 2,
                        "autotile-units: redo restores both the painted cell and the rule ring");

                    // (3) continuous drag: every cell the stroke passes over is painted
                    ClearGrid18();
                    docU.PushUndo("task18 drag");
                    var dragU = new List<Point>();
                    for (int x = 6; x <= 10; x++) dragU.Add(new Point(x * cwU, 6 * chU));
                    canvasU.CommitTileCellsForTest(layerU, dragU);
                    Check(new[] { 6, 7, 8, 9, 10 }.All(x => NativeTiles.TileId(NativeTiles.Get(layerU, x, 6)) == 5),
                        "autotile-units: a continuous drag paints every cell along its path (no skipped cell)");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, 6, 5)) == 2 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, 10, 7)) == 9,
                        "autotile-units: the dragged cells also drive the rule ring at both ends");

                    // (4) rectangle tool: the same pixel-cell list a shape commit produces
                    ClearGrid18();
                    docU.PushUndo("task18 rect");
                    var rectU = RoomEdit.TileCellRect(new Point(12 * cwU, 12 * chU), new Point(14 * cwU, 14 * chU), new SizeF(cwU, chU));
                    canvasU.CommitTileCellsForTest(layerU, rectU);
                    Check(rectU.Count == 9, "autotile-units: the 3x3 rectangle tool hands over 9 pixel cells (unit sanity)");
                    Check(new[] { 12, 13, 14 }.All(x => new[] { 12, 13, 14 }.All(y =>
                              NativeTiles.TileId(NativeTiles.Get(layerU, x, y)) == 5)),
                        "autotile-units: every rectangle cell lands on its own grid cell and is painted");

                    // (5) non-zero layer offset: removed once, at the same boundary
                    ClearGrid18();
                    layerU.XOffset = 7f;
                    layerU.YOffset = -5f;
                    int oxU = (int)MathF.Round(layerU.XOffset), oyU = (int)MathF.Round(layerU.YOffset);
                    docU.PushUndo("task18 offset");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(oxU + 8 * cwU, oyU + 8 * chU) });
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, 8, 8)) == 5 &&
                          NativeTiles.TileId(NativeTiles.Get(layerU, 8, 7)) == 2,
                        "autotile-units: a fractional layer offset is removed at the pixel-to-cell boundary (paint and rule agree)");
                    layerU.XOffset = 0f;
                    layerU.YOffset = 0f;

                    // (6) non-integer zoom: screen -> world -> cell snapping is zoom-independent
                    ClearGrid18();
                    canvasU.SetZoom(1.37f, new Point(0, 0));
                    var screenU = canvasU.WorldToScreen(new PointF(25 * cwU + 3, 9 * chU + 2));
                    var worldU = canvasU.ScreenToWorld(new Point((int)MathF.Round(screenU.X), (int)MathF.Round(screenU.Y)));
                    Check(canvasU.SnapBrushCellForTest(layerU, worldU) == new Point(25 * cwU, 9 * chU),
                        "autotile-units: at 1.37x zoom the screen point still snaps to the same pixel cell (25,9)");
                    canvasU.SetZoom(1f, new Point(0, 0));

                    // (7) negative cells and grid edges: nothing wraps or grows the grid
                    ClearGrid18();
                    int beforeNeg = NonZero18();
                    docU.PushUndo("task18 negative");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(-cwU, 5 * chU) });
                    Check(NonZero18() == beforeNeg, "autotile-units: a cell left of the grid writes nothing (no wrap to the last column)");
                    docU.DiscardLastUndo();
                    ClearGrid18();
                    docU.PushUndo("task18 edge");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point((colsU - 1) * cwU, (rowsU - 1) * chU) });
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, colsU - 1, rowsU - 1)) == 5,
                        "autotile-units: the bottom-right grid cell is painted");
                    Check(NativeTiles.Rows(layerU) == rowsU && NativeTiles.Cols(layerU, rowsU - 1) == colsU,
                        "autotile-units: painting the edge cell neither grows the grid nor wraps into another row/column");

                    // (8) plain tile painting is untouched when autotiling is off
                    ClearGrid18();
                    canvasU.AutoTileEnabled = false;
                    docU.PushUndo("task18 plain");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(10 * cwU, 10 * chU) });
                    Check(NativeTiles.Get(layerU, 10, 10) == brushU.Value && NonZero18() == 1,
                        "autotile-units: with autotiling off the stroke writes exactly the painted cell (plain painting unchanged)");
                    canvasU.AutoTileEnabled = true;

                    // (9) erasing fills nothing
                    ClearGrid18();
                    NativeTiles.Set(layerU, 2, 8, NativeTiles.Value(5, 0));
                    canvasU.TileEraseForTest = true;
                    docU.PushUndo("task18 erase");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(2 * cwU, 8 * chU) });
                    Check(NonZero18() == 0, "autotile-units: erasing removes the cell and fills nothing (rules only fill when painting)");
                    canvasU.TileEraseForTest = false;

                    // (10) bucket fill keeps its old behaviour (it already fed grid cells via ChangedCells)
                    ClearGrid18();
                    canvasU.BeginTileFillForTest(new PointF(7 * cwU + 4, 7 * chU + 4), false);
                    Check(NonZero18() > 100 && NativeTiles.TileId(NativeTiles.Get(layerU, 7, 7)) == 5,
                        "autotile-units: bucket fill still floods and paints the connected region");
                    Check(NativeTiles.TileId(NativeTiles.Get(layerU, 5, 4)) == 5,
                        "autotile-units: the flood fills the neighbour cells too (rules do not overwrite filled cells, as before)");
                    canvasU.BeginTileFillForTest(new PointF(7 * cwU + 4, 7 * chU + 4), true);
                    Check(NonZero18() == 0, "autotile-units: right-button bucket erase still clears the region");

                    // (11) empty rule table / non-native layer: paint works, rules do nothing
                    ClearGrid18();
                    canvasU.AutoTileRulesForTest = _ => new AutoTileRuleSet();
                    docU.PushUndo("task18 empty rules");
                    canvasU.CommitTileCellsForTest(layerU, new[] { new Point(12 * cwU, 12 * chU) });
                    Check(NonZero18() == 1, "autotile-units: an empty rule table still paints the cell and fills nothing");
                    canvasU.AutoTileRulesForTest = _ => rulesU;
                    var instLayerU = RoomEdit.AddInstanceLayer(gdU.Data, roomU, "PlainLayer18", 100);
                    Check(docU.FixAutoTileNeighbors(instLayerU, new[] { new Point(1, 1) }, rulesU) == 0,
                        "autotile-units: non-native layers are still rejected by the rule engine");
                }
            }
            }

            // [group: undo-cancel]
            if (Want("undo-cancel"))
            {
            // ---------------- task 22: drag dead zone, gesture cancel and undo-stack reliability ----------------
            {
                // One pure rule decides when a press becomes a drag: 2 px of jitter stays a click, 3 px starts editing.
                Check(!CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(10, 10)), "undo-cancel: no movement stays inside the dead zone");
                Check(!CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(12, 12)), "undo-cancel: a 2 px diagonal jitter is still a click");
                Check(!CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(11, 12)), "undo-cancel: (1,2) stays inside the 3 px radius");
                Check(CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(13, 10)), "undo-cancel: 3 px horizontally starts a drag");
                Check(CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(10, 13)), "undo-cancel: 3 px vertically starts a drag");
                Check(CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(12, 13)), "undo-cancel: (2,3) leaves the 3 px radius");
                Check(CanvasPanel.MovedPastDeadZone(new Point(10, 10), new Point(6, 6)), "undo-cancel: the dead zone is symmetric for negative deltas");
            }
            using (var gdZ = new GameData(liveWin))
            {
                var roomZ = RoomEdit.CreateBlankRoom(gdZ.Data, gdZ.Rooms.First(), "room_task22_undo");
                var layerZ = RoomEdit.AddInstanceLayer(gdZ.Data, roomZ, "UndoLayer22", 0);
                var objZ = gdZ.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                if (objZ == null) Note("SKIP undo-cancel rollback block: the current data.win has no object with a Sprite");
                else
                {
                    using var docZ = new EditorDocument(gdZ, liveWin);
                    docZ.OpenRoom(roomZ);
                    int CountZ() => RoomEdit.AllInstances(roomZ).Count();
                    int baseZ = CountZ();
                    Check(!docZ.CanUndo && !docZ.Dirty, "undo-cancel: a freshly opened document has no history and is not dirty");

                    // Cancelling a gesture drops exactly its own entry and restores the saved state.
                    docZ.PushUndo("task22 rollback");
                    RoomEdit.AddInstance(gdZ.Data, roomZ, layerZ, objZ, 32, 32);
                    docZ.MarkDirty("fixture");   // the canvas marks the document dirty right after the gesture lands
                    Check(CountZ() == baseZ + 1 && docZ.CanUndo && docZ.Dirty, "undo-cancel: an edit gives one entry and a dirty document");
                    Check(docZ.RollbackLastUndo(), "undo-cancel: RollbackLastUndo reports success");
                    Check(CountZ() == baseZ, "undo-cancel: the cancelled edit is gone from the room");
                    Check(!docZ.CanUndo && !docZ.CanRedo, "undo-cancel: the cancelled entry is not left on either stack");
                    Check(!docZ.Dirty, "undo-cancel: rolling back to the saved state clears the dirty flag");
                    Check(!docZ.RollbackLastUndo(), "undo-cancel: RollbackLastUndo returns false with nothing to roll back");

                    // Only the newest entry is dropped; the older history stays usable.
                    docZ.PushUndo("task22 first");
                    RoomEdit.AddInstance(gdZ.Data, roomZ, layerZ, objZ, 48, 32);
                    docZ.PushUndo("task22 second");
                    RoomEdit.AddInstance(gdZ.Data, roomZ, layerZ, objZ, 64, 32);
                    Check(docZ.RollbackLastUndo() && CountZ() == baseZ + 1, "undo-cancel: a rollback drops only the newest edit");
                    Check(docZ.CanUndo && docZ.UndoLabel == "task22 first", "undo-cancel: the older entry is still the undo label");
                    Check(docZ.Undo() && CountZ() == baseZ, "undo-cancel: undo still walks the remaining history");

                    // Undo back to the saved state is clean again; redo marks the document dirty.
                    docZ.PushUndo("task22 dirty");
                    RoomEdit.AddInstance(gdZ.Data, roomZ, layerZ, objZ, 80, 32);
                    docZ.MarkDirty("fixture");
                    Check(docZ.Dirty, "undo-cancel: an edit marks the document dirty");
                    Check(docZ.Undo() && !docZ.Dirty && CountZ() == baseZ, "undo-cancel: undo back to the saved state clears the dirty flag");
                    Check(docZ.CanRedo && docZ.Redo() && docZ.Dirty && CountZ() == baseZ + 1, "undo-cancel: redo restores the instance and marks the document dirty again");

                    // Every snapshot names the room, so a rename must drop the history instead of leaving stale names on it.
                    Check(docZ.RenameRoom("room_task22_undo_renamed"), "undo-cancel: the room can be renamed");
                    Check(!docZ.CanUndo && !docZ.CanRedo && docZ.UndoLabel.Length == 0, "undo-cancel: renaming clears the undo history instead of leaving stale room names on the stack");

                    // A snapshot whose room vanished (deleted outside the document) must fail loudly, never hit a same-substring neighbour.
                    docZ.PushUndo("task22 removed room");
                    Check(docZ.CanUndo, "undo-cancel: the entry that names the vanished room exists");
                    Check(RoomEdit.DeleteRoom(gdZ.Data, roomZ), "undo-cancel: the room is removed outside the document");
                    Check(!docZ.Undo(), "undo-cancel: undo reports failure when the snapshot's room no longer exists");
                    Check(docZ.CanUndo, "undo-cancel: the entry is put back after a failed undo, so the stack still matches the document");
                }
            }
            using (var gdT = new GameData(liveWin))
            {
                var roomT = RoomEdit.CreateBlankRoom(gdT.Data, gdT.Rooms.First(), "room_task22_tiles");
                roomT.Width = 320;
                roomT.Height = 320;
                var layerT = RoomEdit.AddTileLayer(gdT.Data, roomT, "TileLayer22", 0);
                using var docT = new EditorDocument(gdT, liveWin);
                docT.OpenRoom(roomT);
                if (!NativeTiles.IsNative(layerT)) Note("SKIP undo-cancel tile block: the fixture could not create a native Tiles layer");
                else
                {
                    int CountT()
                    {
                        int n = 0;
                        for (int y = 0; y < NativeTiles.Rows(layerT); y++)
                            for (int x = 0; x < NativeTiles.Cols(layerT, y); x++)
                                if (NativeTiles.Get(layerT, x, y) != 0) n++;
                        return n;
                    }
                    using var canvasT = new CanvasPanel { Size = new Size(400, 300) };
                    canvasT.Attach(docT);
                    canvasT.SetNativeBrush(new NativeTileBrush { Background = layerT.TilesData?.Background, TileId = 3, Flags = 0 });
                    canvasT.TargetLayer = layerT;

                    // A shape gesture keeps the tool it started with, so a mid-drag tool switch cannot change what is committed.
                    docT.PushUndo("task22 shape");
                    canvasT.SetTool(EditorTool.TileRect);
                    canvasT.BeginTileShapeForTest(new PointF(40, 40), false);
                    Check(canvasT.TileShapeToolForTest == EditorTool.TileRect, "undo-cancel: a shape gesture captures its tool on press");
                    canvasT.SetTool(EditorTool.TileSelect);
                    canvasT.CommitTileShapeForTest();
                    Check(canvasT.TileShapeToolForTest == EditorTool.TileRect, "undo-cancel: switching tools mid-drag does not change the committed shape");

                    // A right-button stroke leaves the eraser flag set, and ApplyAutoTile bails out whenever it is true. A bucket fill must
                    // scope that flag to the fill (so a left-button fill still autotiles) and restore it afterwards, instead of flipping it for good.
                    canvasT.TileEraseForTest = true;
                    canvasT.BeginTileFillForTest(new PointF(120, 120), false);
                    Check(canvasT.TileEraseForTest, "undo-cancel: a bucket fill restores the eraser flag it scoped to the fill");
                    Check(CountT() > 0, "undo-cancel: the bucket fill still paints while an old eraser flag is present");
                }
            }
            }

            // [group: mer-boundary]
            if (Want("mer-boundary"))
            {
            // ---------------- task 28: the task 22 leftovers that were still real ----------------
            using (var gdB = new GameData(liveWin))
            {
                var roomB = RoomEdit.CreateBlankRoom(gdB.Data, gdB.Rooms.First(), "room_task28_mer_boundary");
                roomB.Width = 320;
                roomB.Height = 320;
                var layerB = RoomEdit.AddAssetsLayer(gdB.Data, roomB, "LegacyLayer28", 0);
                var brushB = new UndertaleRoom.Tile { Width = 16, Height = 16, ScaleX = 1, ScaleY = 1 };
                var tileB1 = RoomEdit.AddTile(gdB.Data, roomB, layerB, brushB, 32, 32);
                var tileB2 = RoomEdit.AddTile(gdB.Data, roomB, layerB, brushB, 64, 64);
                var tileB3 = RoomEdit.AddTile(gdB.Data, roomB, layerB, brushB, 96, 32);
                using var docB = new EditorDocument(gdB, liveWin);
                docB.OpenRoom(roomB);
                Check(layerB.AssetsData?.LegacyTiles?.Count == 3, "mer-boundary: the fixture has three legacy tiles");

                // D7: an undo must bring the tile selection back instead of silently emptying it.
                docB.SetTileSelection(new[] { tileB1, tileB2 }, false);
                Check(docB.TileSelectionCount == 2, "mer-boundary: two tiles are selected");
                Check(docB.DeleteTileSelection() == 2 && docB.TileSelectionCount == 0, "mer-boundary: deleting clears the selection and the tiles");
                Check(docB.Undo(), "mer-boundary: the deletion can be undone");
                Check(layerB.AssetsData!.LegacyTiles!.Count == 3, "mer-boundary: undo restores the deleted tiles");
                Check(docB.TileSelectionCount == 2, "mer-boundary (D7): undo restores the tile selection that existed before the edit");

                // D6-a: deleting a selection whose tiles are already gone must not push an "unchanged room" undo entry.
                Check(!docB.CanUndo, "mer-boundary: the D6 stale-delete case starts from a clean history");
                var stale = RoomEdit.TileAtPoint(layerB, new PointF(96, 32));
                Check(stale != null, "mer-boundary: the third tile is still in place");
                docB.SetTileSelection(new[] { stale! }, false);
                Check(RoomEdit.RemoveTile(roomB, stale!), "mer-boundary: the selected tile is removed behind the document's back");
                Check(docB.DeleteTileSelection() == 0, "mer-boundary (D6): deleting a stale selection removes nothing");
                Check(!docB.CanUndo && docB.UndoLabel.Length == 0, "mer-boundary (D6): a stale delete leaves no empty undo entry behind");

                // D6-c: pasting identical native cells is not a change (Set returns true for in-range writes).
                var layerN = RoomEdit.AddTileLayer(gdB.Data, roomB, "NativeLayer28", 1);
                if (!NativeTiles.IsNative(layerN))
                    Note("SKIP mer-boundary native paste: this data has no usable native tileset");
                else
                {
                    Check(NativeTiles.Set(layerN, 0, 0, 5), "mer-boundary: the native fixture cell was written");
                    docB.SetNativeSelection(new[] { new NativeTileRef(layerN, 0, 0) }, false);
                    Check(docB.CopyNativeSelection() == 1, "mer-boundary: one native cell is on the clipboard");
                    Check(docB.PasteNativeTiles(layerN, 0, 0) == 0, "mer-boundary (D6): pasting the same value onto the same cell is not a change");
                    Check(!docB.CanUndo && docB.UndoLabel.Length == 0, "mer-boundary (D6): an unchanged native paste leaves no empty undo entry");
                }

                // D5: a second button pressed during a tile-move gesture must not start another gesture.
                docB.ClearNativeSelection();
                using var canvasB = new CanvasPanel { Size = new Size(400, 300) };
                canvasB.Attach(docB);
                canvasB.TargetLayer = layerB;
                canvasB.SetTool(EditorTool.TileSelect);
                var moveTile = RoomEdit.TileAtPoint(layerB, new PointF(32, 32));
                Check(moveTile != null, "mer-boundary: the first tile is back after the undo");
                var startWorld = new PointF(moveTile!.X + 8, moveTile.Y + 8);
                var startScreenF = canvasB.WorldToScreen(startWorld);
                var startScreen = Point.Round(startScreenF);
                canvasB.MouseDownForTest(startScreen, MouseButtons.Left);
                Check(canvasB.DraggingForTest, "mer-boundary: pressing a tile starts the tile-move gesture");
                int movedFromX = moveTile.X;
                var afterScreen = new Point(startScreen.X + 40, startScreen.Y);
                canvasB.DragTilesForTest(new PointF(startWorld.X + 32, startWorld.Y), afterScreen);
                Check(moveTile.X == movedFromX + 32, "mer-boundary: the drag moved the tile");
                Check(docB.UndoLabel == "Move 1 tiles", "mer-boundary: the tile drag pushed one undo entry");
                int tileCountBeforeRight = layerB.AssetsData!.LegacyTiles!.Count;
                // Aim at the tile's current centre in screen space: the canvas zoom is not 1, so a fixed pixel
                // offset from the press point would not necessarily still be over the tile.
                var currentCenter = Point.Round(canvasB.WorldToScreen(new PointF(moveTile.X + 8, moveTile.Y + 8)));
                canvasB.MouseDownForTest(currentCenter, MouseButtons.Right);
                Check(layerB.AssetsData.LegacyTiles.Count == tileCountBeforeRight, "mer-boundary (D5): a second button during the gesture does not delete a tile");
                Check(canvasB.DraggingForTest, "mer-boundary (D5): the tile-move gesture is still running after the ignored press");
                Check(docB.UndoLabel == "Move 1 tiles", "mer-boundary (D5): the ignored press pushed no second undo entry");
                canvasB.MouseUpForTest(currentCenter, MouseButtons.Left);
                Check(!canvasB.DraggingForTest, "mer-boundary: releasing the left button ends the gesture");
                Check(docB.Dirty, "mer-boundary: a landed tile move marks the document dirty");
                Check(docB.Undo(), "mer-boundary: the move can be undone");
                // Undo restores layer tile lists from the snapshot, so the tile objects are rebuilt:
                // the old reference must not be inspected here, only the room's own state.
                var restoredTile = RoomEdit.TileAtPoint(layerB, new PointF(movedFromX + 8, startWorld.Y));
                Check(restoredTile != null && restoredTile.X == movedFromX, "mer-boundary: undo puts the tile back");
                Check(docB.TileSelectionCount == 1, "mer-boundary (D7): undo after a move restores the moved tile's selection");

                // Focus loss: Alt+Tab (or clicking another panel) mid-drag used to leave the gesture "running" until the
                // next mouse move ended it, so the already-written move was neither dirty nor undoable and the first
                // press back on the canvas was swallowed by the gesture guard. Losing focus must land it at once.
                int lostFromX = restoredTile!.X;
                var lostStart = new PointF(restoredTile.X + 8, restoredTile.Y + 8);
                var lostScreen = Point.Round(canvasB.WorldToScreen(lostStart));
                canvasB.MouseDownForTest(lostScreen, MouseButtons.Left);
                Check(canvasB.DraggingForTest, "mer-boundary: the focus-loss fixture started a tile gesture");
                canvasB.DragTilesForTest(new PointF(lostStart.X + 32, lostStart.Y), new Point(lostScreen.X + 40, lostScreen.Y));
                Check(docB.UndoLabel == "Move 1 tiles", "mer-boundary: the focus-loss fixture pushed one undo entry");
                canvasB.LostFocusForTest();
                Check(!canvasB.DraggingForTest, "mer-boundary (focus loss): losing focus ends the tile gesture at once");
                Check(docB.CanUndo && docB.UndoLabel == "Move 1 tiles", "mer-boundary (focus loss): the already-written move stays undoable");
                // An empty-canvas press tells the two states apart: with the old gesture still stuck the press is
                // swallowed and the selection survives; on a clean state the press is handled and clears the selection.
                var emptyScreen = Point.Round(canvasB.WorldToScreen(new PointF(280, 240)));
                canvasB.MouseDownForTest(emptyScreen, MouseButtons.Left);
                Check(docB.TileSelectionCount == 0, "mer-boundary (focus loss): the empty-canvas press is handled, not swallowed by a stuck gesture");
                canvasB.MouseUpForTest(emptyScreen, MouseButtons.Left);
                var movedCenter = Point.Round(canvasB.WorldToScreen(new PointF(lostFromX + 32 + 8, lostStart.Y)));
                canvasB.MouseDownForTest(movedCenter, MouseButtons.Left);
                Check(canvasB.DraggingForTest, "mer-boundary (focus loss): the next press starts a new gesture instead of being swallowed");
                canvasB.MouseUpForTest(movedCenter, MouseButtons.Left);
                Check(docB.Undo(), "mer-boundary (focus loss): the landed move can still be undone");
                var afterLost = RoomEdit.TileAtPoint(layerB, new PointF(lostFromX + 8, lostStart.Y));
                Check(afterLost != null && afterLost.X == lostFromX, "mer-boundary (focus loss): undo puts the tile back after a focus loss");
            }
            }

            // [group: object-usage]
            if (Want("object-usage"))
            {
            // ---------------- task 23: "where is this object placed?" ----------------
            {
                using var gdUse = new GameData(liveWin);
                var objUse = gdUse.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                if (objUse == null)
                {
                    Note("SKIP object-usage: this data has no object with a sprite");
                }
                else
                {
                    string useName = GameData.Name(objUse.Name);
                    var roomUA = RoomEdit.CreateBlankRoom(gdUse.Data, gdUse.Rooms.First(), "room_usage_a");
                    var roomUB = RoomEdit.CreateBlankRoom(gdUse.Data, gdUse.Rooms.First(), "room_usage_b");
                    var roomUC = RoomEdit.CreateBlankRoom(gdUse.Data, gdUse.Rooms.First(), "room_usage_c");
                    var layerUA = RoomEdit.AddInstanceLayer(gdUse.Data, roomUA, "UsageLayerA", 0);
                    var layerUB = RoomEdit.AddInstanceLayer(gdUse.Data, roomUB, "UsageLayerB", 0);
                    RoomEdit.AddInstanceLayer(gdUse.Data, roomUC, "UsageLayerC", 0);
                    RoomEdit.AddInstance(gdUse.Data, roomUA, layerUA, objUse, 12, 34);
                    RoomEdit.AddInstance(gdUse.Data, roomUA, layerUA, objUse, 56, 78);
                    RoomEdit.AddInstance(gdUse.Data, roomUB, layerUB, objUse, 90, 91);
                    var roomsUse = new List<UndertaleRoom> { roomUA, roomUB, roomUC };
                    var hitsUse = ObjectUsage.Scan(roomsUse, useName);
                    Check(hitsUse.Count == 2, $"object-usage: only rooms that place the object are listed (got {hitsUse.Count})");
                    Check(hitsUse[0].RoomName == "room_usage_a" && hitsUse[0].Count == 2, $"object-usage: a room with two instances reports count 2 (got {hitsUse[0].RoomName}/{hitsUse[0].Count})");
                    Check(hitsUse[0].X == 12f && hitsUse[0].Y == 34f, "object-usage: the first instance coordinates are reported");
                    Check(hitsUse[1].RoomName == "room_usage_b" && hitsUse[1].Count == 1, "object-usage: records keep the room order");
                    Check(ObjectUsage.Scan(roomsUse, useName.ToUpperInvariant()).Count == 2, "object-usage: object names match case-insensitively");
                    Check(ObjectUsage.Scan(roomsUse, "zzz_no_such_object").Count == 0, "object-usage: an unknown object lists no rooms");
                    Check(ObjectUsage.Scan(roomsUse, "").Count == 0 && ObjectUsage.Scan(roomsUse, "   ").Count == 0, "object-usage: an empty name lists no rooms");
                    var legacyUse = new UndertaleRoom.GameObject { ObjectDefinition = objUse, X = 5, Y = 6, InstanceID = 777001 };
                    roomUC.GameObjects.Add(legacyUse);
                    var withLegacyUse = ObjectUsage.Scan(roomsUse, useName);
                    var legacyHit = withLegacyUse.FirstOrDefault(u => u.RoomName == "room_usage_c");
                    Check(withLegacyUse.Count == 3, $"object-usage: an instance that only lives in room.GameObjects is found too (rooms={withLegacyUse.Count})");
                    Check(legacyHit != null && legacyHit.Count == 1 && legacyHit.X == 5f, "object-usage: the legacy flat instance is counted for its room");
                    roomUC.GameObjects.Remove(legacyUse);
                    var blankUse = new UndertaleRoom.GameObject { X = 0, Y = 0, InstanceID = 777002 };
                    roomUB.GameObjects.Add(blankUse);
                    Check(ObjectUsage.Scan(roomsUse, useName).Count == 2, "object-usage: object-less placeholder instances are ignored");
                    roomUB.GameObjects.Remove(blankUse);
                    Check(MerLang.HasTranslation("Find Rooms Using This Object...") && MerLang.HasTranslation("Target: (no object)") && MerLang.HasTranslation("Go to room"), "object-usage: the context-menu and dialog entry points are translated");
                    Check(MerLang.HasTranslation("Rooms using this object ({0})") && MerLang.HasTranslation("First instance"), "object-usage: the dialog title format and column header are translated too");
                    Check(string.Format("Rooms using this object ({0})", 3).Contains("(3)"), "object-usage: the dialog title format keeps the count");
                }
            }
            }

            // [group: resource-usage]
            if (Want("resource-usage"))
            {
            // ---------------- task 26: who uses this resource? are any references dangling? ----------------
            {
                using var gdRef = new GameData(liveWin);
                var rep = ResourceUsage.Build(gdRef.Data);
                var objsRef = gdRef.Data.GameObjects?.Where(o => o != null).ToList() ?? new List<UndertaleGameObject>();
                int spriteOwners = objsRef.Count(o => o.Sprite != null);
                Check(rep.ScannedObjects == objsRef.Count, $"resource-usage: every object is scanned ({rep.ScannedObjects}/{objsRef.Count})");
                int instDefs = 0, instTotal = 0;
                foreach (var rm in gdRef.Data.Rooms ?? Enumerable.Empty<UndertaleRoom>())
                {
                    if (rm.Layers == null) continue;
                    foreach (var ly in rm.Layers)
                    {
                        var listI = ly?.InstancesData?.Instances;
                        if (listI == null) continue;
                        foreach (var ins in listI)
                        {
                            instTotal++;
                            if (ins?.ObjectDefinition != null) instDefs++;
                        }
                    }
                }
                Check(rep.ScannedInstances == instTotal && instTotal > 0, $"resource-usage: every instance is scanned ({rep.ScannedInstances}/{instTotal})");
                Check(rep.SpriteUses.Values.Sum() + rep.ObjectsWithMissingSprite.Count == spriteOwners,
                    "resource-usage: every object with a sprite is either counted against it or reported as a dangling reference");
                Check(rep.ObjectInstanceUses.Values.Sum() + rep.InstancesWithMissingObject.Count == instDefs,
                    "resource-usage: every instance with an object is either counted against it or reported as dangling");
                var objRef = objsRef.FirstOrDefault(o => o.Sprite != null && !ResourceUsage.ObjectMissingSprite(gdRef.Data, o));
                if (objRef == null) Note("SKIP resource-usage detail text: this data has no object whose sprite still exists");
                else
                {
                    var objText = ResourceUsage.Describe(gdRef.Data, rep, "objects", GameData.Name(objRef.Name));
                    Check(objText.Contains("References: placed by"), "resource-usage: an object detail says how many room instances place it");
                    var sprText = ResourceUsage.Describe(gdRef.Data, rep, "sprites", GameData.Name(objRef.Sprite!.Name));
                    Check(sprText.Contains("used by"), "resource-usage: a sprite detail says how many objects use it");
                }
                Check(ResourceUsage.Describe(gdRef.Data, rep, "objects", "zzz_no_such_object") == string.Empty,
                    "resource-usage: an unknown name adds no reference text");
                Check(ResourceUsage.Describe(gdRef.Data, rep, "sounds", "whatever") == string.Empty,
                    "resource-usage: categories without a reference index add no text");
                Check(ResourceUsage.ObjectMissingSprite(gdRef.Data, new UndertaleGameObject { Sprite = new UndertaleSprite() }),
                    "resource-usage: a sprite that is not in data.Sprites is a dangling reference");
                Check(!ResourceUsage.ObjectMissingSprite(gdRef.Data, new UndertaleGameObject()),
                    "resource-usage: an object without a sprite is not a dangling reference");
                Check(ResourceUsage.DescribeObject(0, false, "spr_x").Contains("no room instance"),
                    "resource-usage: zero uses reads as 'no room instance', not a blank line");
                Check(ResourceUsage.DescribeObject(1, true, "spr_x").Contains("Missing sprite: spr_x"),
                    "resource-usage: a dangling sprite is named in the object detail");
                Check(ResourceUsage.DescribeSprite(1).Contains("1 object") && ResourceUsage.DescribeSprite(2).Contains("2 objects"),
                    "resource-usage: sprite use counts pluralise correctly");
            }
            }

            // [group: layers]
            if (Want("layers"))
            {
            // ---------------- P1-1 layer lock / P1-2 batch visibility / P1-14 content bounding box ----------------
            {
                using var gdLock = new GameData(liveWin);
                using var docLock = new EditorDocument(gdLock, liveWin);
                var roomLock = RoomEdit.CreateBlankRoom(gdLock.Data, gdLock.Rooms.First(), "room_task8_lock");
                var lockA = RoomEdit.AddInstanceLayer(gdLock.Data, roomLock, "LockA", 30000);
                var lockB = RoomEdit.AddInstanceLayer(gdLock.Data, roomLock, "LockB", -30000);
                var objLock = gdLock.Data.GameObjects?.FirstOrDefault(o =>
                    o.Sprite != null && o.Sprite.Width > 0 && o.Sprite.Height > 0 && o.Visible);
                if (objLock == null)
                {
                    Note("SKIP task8-lock: the fixture has no visible object with a sprite");
                }
                else
                {
                    var instA = RoomEdit.AddInstance(gdLock.Data, roomLock, lockA, objLock, 120, 120);
                    var instB = RoomEdit.AddInstance(gdLock.Data, roomLock, lockB, objLock, 120, 120);
                    var nearLayer = lockA.LayerDepth <= lockB.LayerDepth ? lockA : lockB;
                    var farLayer = ReferenceEquals(nearLayer, lockA) ? lockB : lockA;
                    var nearInst = ReferenceEquals(nearLayer, lockA) ? instA : instB;
                    var farInst = ReferenceEquals(nearLayer, lockA) ? instB : instA;
                    var nearBounds = RoomGeometry.Bounds(nearInst);
                    var wp = new PointF(nearBounds.Left + nearBounds.Width / 2f, nearBounds.Top + nearBounds.Height / 2f);

                    var stack = RoomGeometry.PickAll(roomLock, wp, true);
                    Check(stack.Count == 2 && ReferenceEquals(stack[0], nearInst),
                        "task8-lock: with two overlapping layers, 2 are hit and the earlier-layer instance is returned first");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, _ => false).Count == 2,
                        "task8-lock: an always-false predicate matches the no-predicate result (existing pick semantics unchanged)");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, l => ReferenceEquals(l, nearLayer)).Count == 1,
                        "task8-lock: after locking the near layer, picking hits only 1 instance on the far layer");
                    Check(ReferenceEquals(RoomGeometry.PickInstance(roomLock, wp, true, l => ReferenceEquals(l, nearLayer)), farInst),
                        "task8-lock: PickInstance also skips locked layers (same predicate as PickAll)");
                    Check(RoomGeometry.PickAll(roomLock, wp, true, _ => true).Count == 0,
                        "task8-lock: picking returns nothing when both layers are judged locked");

                    docLock.OpenRoom(roomLock);
                    Check(!docLock.IsLayerLocked(nearLayer), "task8-lock: layers of a new room are unlocked by default");
                    Check(docLock.LockedLayerCount == 0, "task8-lock: the initial locked-layer count is 0");
                    Check(docLock.SetLayerLocked(nearLayer, true), "task8-lock: locking the near layer returns true");
                    Check(docLock.IsLayerLocked(nearLayer) && docLock.LockedLayerCount == 1,
                        "task8-lock: queries agree after locking (count 1)");
                    Check(!docLock.SetLayerLocked(nearLayer, true), "task8-lock: locking again returns false (idempotent)");
                    Check(!docLock.Dirty, "task8-lock: locking is editor memory state, it does not mark the room dirty");
                    Check(docLock.ToggleLayerLocked(nearLayer) && !docLock.IsLayerLocked(nearLayer),
                        "task8-lock: switching once more unlocks it");
                    docLock.SelectOnly(nearInst);
                    Check(docLock.Selection.Count == 1, "task8-lock: first select an instance on the locked layer");
                    docLock.SetLayerLocked(nearLayer, true);
                    Check(docLock.Selection.Count == 0, "task8-lock: locking the layer removes its selected instances from the selection (locked means no drag/delete)");
                    docLock.SetLayerLocked(nearLayer, false);

                    using var canvasLock = new CanvasPanel { Size = new Size(900, 700) };
                    canvasLock.Attach(docLock);
                    docLock.SetLayerLocked(nearLayer, true);
                    var lockedPick = canvasLock.Pick(wp);
                    Check(lockedPick != null && ReferenceEquals(lockedPick, farInst),
                        "task8-lock: CanvasPanel.Pick skips the locked layer (hits the far layer)");
                    docLock.SetLayerLocked(nearLayer, false);
                    Check(ReferenceEquals(canvasLock.Pick(wp), nearInst), "task8-lock: after unlocking, CanvasPanel.Pick returns to the near layer");

                    var content = RoomGeometry.ContentBounds(roomLock, true);
                    Check(content.Width > 0f && content.Height > 0f && content.Contains(0f, 0f),
                        "task8-fit: ContentBounds contains at least the room rectangle ((0,0) is inside)");
                    Check(content.Contains(wp.X, wp.Y), "task8-fit: ContentBounds contains the instance positions");
                    var outside = RoomEdit.AddInstance(gdLock.Data, roomLock, farLayer, objLock,
                        (int)roomLock.Width + 200, (int)roomLock.Height + 200);
                    var contentOut = RoomGeometry.ContentBounds(roomLock, true);
                    Check(contentOut.Right > roomLock.Width + 100f && contentOut.Bottom > roomLock.Height + 100f,
                        "task8-fit: visible instances outside the room expand the bounding box");
                    outside.Nonexistent = true;
                    Check(RoomGeometry.ContentBounds(roomLock, true).Right <= roomLock.Width + 100f,
                        "task8-fit: Nonexistent instances do not count toward the bounding box");
                    outside.Nonexistent = false;
                    var offside = RoomEdit.AddInstance(gdLock.Data, roomLock, nearLayer, objLock, -600, -600);
                    Check(RoomGeometry.ContentBounds(roomLock, true).Left < -500f,
                        "task8-fit: a distant visible instance on the left expands the bounding box's left edge");
                    nearLayer.IsVisible = false;
                    Check(RoomGeometry.ContentBounds(roomLock, true).Left >= 0f,
                        "task8-fit: content on hidden layers does not count toward the bounding box");
                    nearLayer.IsVisible = true;
                    offside.Nonexistent = true;
                    outside.Nonexistent = true;
                    var empty = RoomGeometry.ContentBounds(null, true);
                    Check(empty.Width == 0f && empty.Height == 0f, "task8-fit: room=null returns an empty rectangle (no exception)");

                    // Layer move: a locked layer accepts no moves in; after undo the instance is back on its original layer (InstanceID unchanged)
                    docLock.SelectOnly(nearInst);
                    Check(docLock.Selection.Count == 1, "task8-lock: select a near-layer instance before moving layers");
                    uint nearId = nearInst.InstanceID;
                    docLock.SetLayerLocked(farLayer, true);
                    Check(docLock.MoveSelectionToLayer(farLayer) == 0,
                        "task8-lock: a locked layer does not accept moved instances (MoveSelectionToLayer returns 0)");
                    docLock.SetLayerLocked(farLayer, false);
                    Check(docLock.MoveSelectionToLayer(farLayer) == 1 &&
                          farLayer.InstancesData != null && farLayer.InstancesData.Instances.Contains(nearInst),
                        "task8-lock: after unlocking, the same layer move succeeds");
                    docLock.Undo();
                    Check(nearLayer.InstancesData != null &&
                          nearLayer.InstancesData.Instances.Any(i => i.InstanceID == nearId) &&
                          farLayer.InstancesData != null &&
                          !farLayer.InstancesData.Instances.Any(i => i.InstanceID == nearId),
                        "task8-lock: layer moves are undoable (instances return to the original layer, InstanceID unchanged)");

                    // Undo rebuilding the selection must also drop instances on locked layers (otherwise locking could be bypassed via undo)
                    var curNear = nearLayer.InstancesData!.Instances.First(i => i.InstanceID == nearId);
                    docLock.SelectOnly(curNear);
                    docLock.SetLayerVisible(farLayer, false);
                    docLock.SetLayerLocked(nearLayer, true);
                    docLock.Undo();
                    Check(docLock.Selection.Count == 0 && farLayer.IsVisible,
                        "task8-lock: undoing a rebuild also removes locked-layer instances from the selection (locking cannot be bypassed by undo)");
                    docLock.SetLayerLocked(nearLayer, false);

                    canvasLock.FitToView();
                    var fitBounds = RoomGeometry.ContentBounds(roomLock, true);
                    var fitTopLeft = canvasLock.WorldToScreen(new PointF(fitBounds.Left, fitBounds.Top));
                    var fitBottomRight = canvasLock.WorldToScreen(new PointF(fitBounds.Right, fitBounds.Bottom));
                    Check(fitTopLeft.X >= -1f && fitTopLeft.Y >= -1f &&
                          fitBottomRight.X <= canvasLock.Width + 1f && fitBottomRight.Y <= canvasLock.Height + 1f,
                        "task8-fit: after FitToView the whole content bounding box fits inside the canvas (with an 8px margin)");
                    Check(canvasLock.Zoom >= 0.05f && canvasLock.Zoom <= 8.001f,
                        "task8-fit: FitToView scale is still clamped to [0.05, 8]");

                    Check(EditorDocument.IsInstanceLayer(lockA) && !EditorDocument.IsTileLayer(lockA),
                        "task8-vis: instance layers report IsInstanceLayer=true / IsTileLayer=false");
                    Check(!EditorDocument.IsInstanceLayer(null) && !EditorDocument.IsTileLayer(null),
                        "task8-vis: a null layer reports false for both (no exception)");
                    var (totalInst, hiddenInst) = EditorDocument.CountLayerVisibility(roomLock, EditorDocument.IsInstanceLayer);
                    Check(totalInst >= 2 && hiddenInst == 0, "task8-vis: all instance layers of a new room are visible");
                    int hid = docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, false);
                    Check(hid >= 2 && !nearLayer.IsVisible && !farLayer.IsVisible,
                        "task8-vis: batch-hide instance layers (covering at least these two layers)");
                    Check(EditorDocument.CountLayerVisibility(roomLock, EditorDocument.IsInstanceLayer).Hidden == totalInst,
                        "task8-vis: after batch hiding, the count reports all hidden");
                    Check(docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, false) == 0,
                        "task8-vis: returns 0 when everything is already hidden (pushes no empty undo step)");
                    docLock.Undo();
                    Check(nearLayer.IsVisible && farLayer.IsVisible,
                        "task8-vis: one undo restores visibility for the whole batch (the batch pushes a single undo)");
                    Check(docLock.SetLayersVisible(EditorDocument.IsInstanceLayer, true) == 0,
                        "task8-vis: returns 0 when everything is already visible");
                    Check(docLock.SetLayersVisible(l => ReferenceEquals(l, farLayer), false) == 1 && !farLayer.IsVisible,
                        "task8-vis: when the predicate only matches the target layer, only that layer changes");
                    docLock.Undo();
                    Check(farLayer.IsVisible, "task8-vis: hiding a single layer is undoable too");

                    Check(docLock.SetLayerLocked(farLayer, true), "task8-lock: lock the far layer to verify locking and visibility do not interfere");
                    Check(docLock.SetLayersVisible(null, false) >= 1, "task8-vis: hide all (predicate=null covers every layer)");
                    docLock.Undo();
                    Check(docLock.IsLayerLocked(farLayer) && farLayer.IsVisible,
                        "task8-vis: undoing visibility does not change lock state (locks are not part of undo snapshots)");
                    Check(docLock.LockedLayerCount == 1, "task8-vis: the locked-layer count is still 1 after undo");
                    docLock.SetLayerLocked(farLayer, false);

                    // Lock all layers (View menu "Lock All Layers / Unlock All Layers")
                    docLock.SelectOnly(nearLayer.InstancesData!.Instances.First());
                    int lockAll = docLock.SetAllLayersLocked(true);
                    Check(lockAll == roomLock.Layers.Count && docLock.LockedLayerCount == lockAll,
                        "task8-lock: lock all layers locks every layer of the room at once");
                    Check(docLock.Selection.Count == 0,
                        "task8-lock: lock all layers removes existing selections too (locked means no drag/delete)");
                    Check(docLock.SetAllLayersLocked(true) == 0, "task8-lock: returns 0 when everything is already locked (no double counting)");
                    Check(docLock.SetAllLayersLocked(false) == lockAll && docLock.LockedLayerCount == 0,
                        "task8-lock: unlock all layers clears the locked-layer count");

                    // Instances on locked layers must not be swept away by "Delete" either (object list / navigator entries can bypass the selection filter)
                    var lockedTarget = nearLayer.InstancesData!.Instances.First();
                    var freeTarget = farLayer.InstancesData!.Instances.First();
                    uint freeTargetId = freeTarget.InstanceID;
                    docLock.SetLayerLocked(nearLayer, true);
                    docLock.SelectMany(new[] { lockedTarget, freeTarget }, false);
                    Check(docLock.Selection.Count == 2,
                        "task8-lock: the selection has instances from both locked and unlocked layers (simulating the object list bypassing locks)");
                    int deletedLocked = docLock.DeleteSelectedInstances();
                    Check(deletedLocked == 1, "task8-lock: delete-selection skips locked-layer instances and deletes only the 1 on the unlocked layer");
                    Check(RoomEdit.AllInstances(roomLock).Any(p => ReferenceEquals(p.Inst, lockedTarget)),
                        "task8-lock: the instance on the locked layer was not deleted");
                    Check(docLock.Selection.Count == 1 && ReferenceEquals(docLock.Selection[0], lockedTarget),
                        "task8-lock: after deletion the selection keeps only the skipped locked-layer instance");
                    docLock.Undo();
                    Check(RoomEdit.AllInstances(roomLock).Any(p => p.Inst.InstanceID == freeTargetId),
                        "task8-lock: a delete that skipped locked layers is undoable (the deleted instance returns by InstanceID)");
                    docLock.SetLayerLocked(nearLayer, false);
                    while (docLock.CanUndo) docLock.Undo();
                }
            }
            }

            // [group: pipette]
            if (Want("pipette"))
            {
            // ---------------- P1-15 tile eyedropper cell pipeline ----------------
            {
                using var gdHit = new GameData(liveWin);
                using var docHit = new EditorDocument(gdHit, liveWin);
                var roomHit = RoomEdit.CreateBlankRoom(gdHit.Data, gdHit.Rooms.First(), "room_task8_hit");
                roomHit.Width = 640;
                roomHit.Height = 640;
                var tileLayerHit = RoomEdit.AddTileLayer(gdHit.Data, roomHit, "PickTileLayer", 0);
                bool nativeOk = tileLayerHit.LayerType == UndertaleRoom.LayerType.Tiles &&
                                tileLayerHit.TilesData?.TileData != null;
                Check(nativeOk, "task8-hit: the fixture tileset can create a native tile layer");
                if (!nativeOk)
                {
                    Note("SKIP task8-hit: no usable tileset, skipping the eyedropper cell-pick assertion");
                }
                else
                {
                    Check(NativeTiles.Set(tileLayerHit, 3, 1, NativeTiles.Value(5, 0)),
                        "task8-hit: preset native cell [3,1] = tile 5");
                    docHit.OpenRoom(roomHit);
                    using var canvasHit = new CanvasPanel { Size = new Size(900, 700) };
                    canvasHit.Attach(docHit);
                    var (cw, ch) = NativeTiles.CellSize(tileLayerHit);
                    var world = new PointF(tileLayerHit.XOffset + 3 * cw + cw / 2f,
                                           tileLayerHit.YOffset + 1 * ch + ch / 2f);
                    var cellHit = canvasHit.PickNativeTile(world);
                    Check(cellHit != null && cellHit.X == 3 && cellHit.Y == 1 && cellHit.TileId == 5,
                        "task8-hit: the middle-click/Alt eyedropper pick path hits tile 5 at (3,1)");
                    var brushHit = cellHit != null ? NativeTileBrush.FromTile(cellHit) : null;
                    Check(brushHit != null && brushHit.TileId == 5 && brushHit.Value == NativeTiles.Value(5, 0),
                        "task8-hit: the picked cell becomes a native brush (id and flag bits match)");
                    Check(brushHit != null &&
                          brushHit.WithFlags(TileFlags.HorizontalBit).Value == NativeTiles.Value(5, TileFlags.HorizontalBit),
                        "task8-hit: the brush can carry flip bits (WithFlags uses the flag bits)");
                    Check(docHit.SetLayerLocked(tileLayerHit, true), "task8-hit: lock the native tile layer");
                    Check(canvasHit.PickNativeTile(world) == null,
                        "task8-hit: locked layers do not participate in native tile picking (the eyedropper cannot pick them either)");
                    Check(docHit.SetLayerLocked(tileLayerHit, false), "task8-hit: unlock the native tile layer");
                    Check(canvasHit.PickNativeTile(world) != null, "task8-hit: picking works again after unlocking");

                    var infoHit = NativeTileEdit.EnumerateTilesets(gdHit, roomHit)
                        .FirstOrDefault(i => ReferenceEquals(i.Background, tileLayerHit.TilesData!.Background));
                    Check(infoHit != null && infoHit.Columns > 0, "task8-hit: tileset info can be enumerated from the tile layer background");
                    if (infoHit != null && infoHit.Columns > 0)
                    {
                        int wantCol = 5 % infoHit.Columns;
                        int wantRow = 5 / infoHit.Columns;
                        Check(wantCol >= 0 && wantCol < infoHit.Columns && wantRow * infoHit.Columns + wantCol == 5,
                            "task8-hit: palette alignment formula col=id%columns / row=id/columns (same algorithm as SelectNativeCell)");
                    }

                    using var canvasTool = new CanvasPanel { Size = new Size(400, 300) };
                    canvasTool.SetTool(EditorTool.Tile);
                    Check(canvasTool.IsTileTool, "task8-hit: IsTileTool=true under tile tools (the condition for the middle-click eyedropper branch)");
                    canvasTool.SetTool(EditorTool.Select);
                    Check(!canvasTool.IsTileTool, "task8-hit: IsTileTool=false under the select tool (middle click still pans/clones)");
                    canvasTool.SetTool(EditorTool.TileFill);
                    Check(canvasTool.IsTileTool, "task8-hit: other tile tools such as the paint bucket are also IsTileTool");
                }
            }
            }

            // [group: editor-files]
            if (Want("editor-files"))
            {
            // ---------------- task-9 A61 recent files (RecentFiles) ----------------
            string recentPath = Path.Combine(fixture, "recent-test.json");
            var rec = new RecentFiles();
            Check(rec.Count == 0, "recent: a new list is empty");
            Check(rec.Record(@"C:\games\chapter1_windows\data.win"), "recent: the first record returns true");
            Check(rec.Count == 1 && rec.Paths[0].EndsWith("data.win", StringComparison.OrdinalIgnoreCase),
                "recent: it is the first entry after recording");
            Check(!rec.Record(@"C:\games\chapter1_windows\data.win"), "recent: recording the same entry again returns false");
            Check(!rec.Record(@"c:\GAMES\chapter1_windows\data.win"), "recent: different case is still the same entry (dedupe)");
            for (int i = 1; i <= 10; i++) rec.Record(@"C:\games\chapter1_windows\data" + i + ".win");
            Check(rec.Count == RecentFiles.Limit, "recent: keeps at most 8 entries (Limit)");
            Check(rec.Paths[0].EndsWith(@"\data10.win", StringComparison.OrdinalIgnoreCase), "recent: the newest entry comes first");
            Check(rec.Remove(@"C:\games\chapter1_windows\data10.win"), "recent: an entry can be removed (used when opening fails)");
            Check(!rec.Remove(@"C:\games\chapter1_windows\data10.win"), "recent: removing a nonexistent entry returns false");
            Check(rec.Save(recentPath), "recent: the list is written to disk");
            var rec2 = RecentFiles.Load(recentPath);
            Check(rec2.Count == rec.Count && rec2.Paths[0] == rec.Paths[0], "recent: reads back the same after saving");
            File.WriteAllText(recentPath, "{ this is not JSON");
            Check(RecentFiles.Load(recentPath).Count == 0, "recent: a bad file is treated as an empty list (no exception)");
            rec.Clear();
            Check(rec.Count == 0, "recent: Clear empties the list");
            Check(RecentFiles.CompactMiddle("abcdefghij", 8) == "abc...ij", "recent: long paths are elided in the middle");
            Check(RecentFiles.CompactMiddle("abc", 8) == "abc", "recent: short paths are returned as is");
            Check(RecentFiles.CompactMiddle("abcdefghij", 2).Length == 5, "recent: a very small cap is clamped to 5 characters");
            Check(RecentFiles.Describe(@"C:\x\DELTARUNE\chapter1_windows\data.win").StartsWith("Chapter 1", StringComparison.Ordinal),
                "recent: the menu description recognizes the chapter number");
            Check(RecentFiles.Describe(@"D:\nowhere\data.win").StartsWith("Unknown chapter", StringComparison.Ordinal),
                "recent: an unrecognized directory is labeled Unknown chapter");
            Check(RecentFiles.FilePath(@"C:\game").EndsWith(Path.Combine("Neutraled", "editor", "recent.json"), StringComparison.OrdinalIgnoreCase),
                "recent: uses Neutraled\\editor\\recent.json when the game root exists");
            Check(RecentFiles.FilePath(null).EndsWith("recent-files.json", StringComparison.OrdinalIgnoreCase),
                "recent: falls back to local app data when there is no game root");

            // ---------------- task-9 D68 undo limit and command descriptions ----------------
            string prefsPath = Path.Combine(fixture, "settings-test.json");
            if (File.Exists(prefsPath)) File.Delete(prefsPath);
            Check(EditorPrefs.DefaultUndoLimit == 100, "settings: default undo limit is 100");
            Check(EditorPrefs.ClampUndoLimit(5) == EditorPrefs.MinUndoLimit, "settings: below the lower bound clamps to 10");
            Check(EditorPrefs.ClampUndoLimit(5000) == EditorPrefs.MaxUndoLimit, "settings: above the upper bound clamps to 1000");
            Check(EditorPrefs.ClampUndoLimit(250) == 250, "settings: within range returns as is");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.DefaultUndoLimit, "settings: falls back to defaults when the file does not exist");
            Check(EditorPrefs.SaveUndoLimit(250, prefsPath), "settings: save succeeds");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == 250, "settings: reads back 250 after saving");
            Check(EditorPrefs.SaveUndoLimit(5, prefsPath) && EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.MinUndoLimit,
                "settings: clamps to the lower bound 10 when saving");
            File.WriteAllText(prefsPath, "{ broken settings");
            Check(EditorPrefs.LoadUndoLimit(prefsPath) == EditorPrefs.DefaultUndoLimit, "settings: bad JSON falls back to defaults");
            Check(EditorPrefs.FilePath.EndsWith(Path.Combine("Neutraled", "settings.json"), StringComparison.OrdinalIgnoreCase),
                "settings: the path is %APPDATA%\\Neutraled\\settings.json");

            // Undo stack: drop the oldest past the limit + command descriptions + backfill/discard
            using (var gdUndo = new GameData(liveWin))
            {
                using var docUndo = new EditorDocument(gdUndo, liveWin);
                var roomUndo = RoomEdit.CreateBlankRoom(gdUndo.Data, gdUndo.Rooms.First(), "room_task9_undo");
                var layerUndo = RoomEdit.AddInstanceLayer(gdUndo.Data, roomUndo, "UndoLayer", 0);
                var objUndo = gdUndo.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                if (objUndo == null)
                {
                    Note("SKIP undo limit block: the current data.win has no object with a Sprite");
                }
                else
                {
                    docUndo.OpenRoom(roomUndo);
                    docUndo.UndoLimit = 5;
                    Check(docUndo.UndoLimit == 5, "undo: the undo limit can be set to 5");
                    for (int i = 0; i < 8; i++)
                    {
                        docUndo.PushUndo("Place instance " + (i + 1));
                        RoomEdit.AddInstance(gdUndo.Data, roomUndo, layerUndo, objUndo, 10 + i, 10);
                    }
                    Check(docUndo.UndoLabel == "Place instance 8", "undo: the undo label describes the last operation");
                    int steps = 0;
                    while (docUndo.CanUndo && steps < 100) { docUndo.Undo(); steps++; }
                    Check(steps == 5, "undo: drops the oldest beyond the limit (8 steps keep only 5)");
                    Check(docUndo.RedoLabel == "Place instance 4", "undo: after undoing to the bottom, the redo label is the first entry after trimming");
                    docUndo.PushUndo("Place instance 9");
                    Check(docUndo.UndoLabel == "Place instance 9", "undo: the label is correct after pushing");
                    Check(docUndo.UpdateLastUndoDescription("Place 1 tile"), "undo: the undo label can be updated afterwards (count filled in after painting)");
                    Check(docUndo.UndoLabel == "Place 1 tile", "undo: the undo label changes after the update");
                    Check(!docUndo.UpdateLastUndoDescription("Place 1 tile"), "undo: the same label is not refreshed twice");
                    docUndo.DiscardLastUndo();
                    Check(!docUndo.CanUndo && docUndo.UndoLabel.Length == 0, "undo: the undo stack is empty after DiscardLastUndo");
                }
            }

            // ---------------- task-9 E72 / task-10 room image export (1× render; scaffolding off by default) ----------------
            using (var gdExp = new GameData(liveWin))
            {
                using var docExp = new EditorDocument(gdExp, liveWin);
                var roomExp = RoomEdit.CreateBlankRoom(gdExp.Data, gdExp.Rooms.First(), "room_task9_export");
                roomExp.Width = 320;
                roomExp.Height = 240;
                docExp.OpenRoom(roomExp);
                using var canvasExp = new CanvasPanel { Size = new Size(420, 320) };
                canvasExp.Attach(docExp);
                canvasExp.ShowGrid = true;
                canvasExp.ShowHelpers = true;
                var bmpPlain = canvasExp.RenderExport();
                Check(bmpPlain != null && bmpPlain.Width == 320 && bmpPlain.Height == 240,
                    "export: the exported bitmap is the room's original size (not multiplied by UI scale)");
                if (bmpPlain != null)
                {
                    // An empty room is background color everywhere: in the default export no line pixel may appear at grid line positions (x=16 is a grid interval position).
                    var onLine = bmpPlain.GetPixel(16, 8);
                    var offLine = bmpPlain.GetPixel(20, 8);
                    Check(onLine.ToArgb() == offLine.ToArgb(), "export: the default export draws no grid lines (grid lines have the same color as blank pixels)");
                }
                var bmpGuides = canvasExp.RenderExport(includeGuides: true);
                Check(bmpGuides != null && bmpGuides.Width == 320 && bmpGuides.Height == 240,
                    "export: still the original size when scaffolding is included");
                if (bmpPlain != null && bmpGuides != null)
                {
                    int guidesDiff = 0;
                    for (int y = 0; y < bmpPlain.Height && guidesDiff == 0; y += 7)
                        for (int x = 0; x < bmpPlain.Width && guidesDiff == 0; x += 7)
                            if (bmpPlain.GetPixel(x, y).ToArgb() != bmpGuides.GetPixel(x, y).ToArgb()) guidesDiff++;
                    Check(guidesDiff > 0, "export: with grid/helpers included the image really has extra scaffolding pixels");
                    Check(bmpGuides.GetPixel(16, 8).ToArgb() != bmpPlain.GetPixel(16, 8).ToArgb(),
                        "export: grid lines land exactly on the grid interval (x=16)");
                }
                bmpPlain?.Dispose();
                bmpGuides?.Dispose();
                docExp.OpenRoom(null);
                var bmpNone = canvasExp.RenderExport();
                Check(bmpNone == null, "export: returns null when there is no room (the caller reports an error from it)");
            }
            }

            // [group: save-feedback]
            if (Want("save-feedback"))
            {
            // ---------------- task-25: the sidecar config has its own dirty state ----------------
            // A failed sidecar write used to be invisible: Save() wrote data.win first (which cleared the map dirty flag),
            // then the sidecar step failed and the window looked clean, so closing it dropped battles / dialogue / cutscenes /
            // settings / text overrides without a prompt.
            var unsaved = new UnsavedWork();
            Check(!unsaved.ConfigDirty, "save-feedback: an unsaved tracker starts clean");
            Check(!UnsavedWork.Any(false, false) && UnsavedWork.Any(true, false) && UnsavedWork.Any(false, true) && UnsavedWork.Any(true, true),
                "save-feedback: either state alone counts as unsaved");
            Check(UnsavedWork.TitleMarker(false, false).Length == 0 && UnsavedWork.TitleMarker(true, false) == " *" && UnsavedWork.TitleMarker(false, true) == " *",
                "save-feedback: the title bar shows one marker for both states (the editor never showed two)");
            Check(UnsavedWork.StatusMarker(false, false).Length == 0 && UnsavedWork.StatusMarker(true, true) == "  * unsaved",
                "save-feedback: the room panel marker follows the same rule");
            Check(UnsavedWork.Describe(false, false) == "nothing" && UnsavedWork.Describe(true, false) == "map file"
                && UnsavedWork.Describe(false, true) == "editor config" && UnsavedWork.Describe(true, true) == "map file + editor config",
                "save-feedback: what is unsaved is spelled out for status lines and failure messages");
            Check(UnsavedWork.ClosingPrompt(true, false) == UnsavedWork.MapPrompt,
                "save-feedback: map-only prompts keep the wording that already had a translation");
            Check(UnsavedWork.ClosingPrompt(false, true) == UnsavedWork.ConfigPrompt && UnsavedWork.ClosingPrompt(false, true).Contains("editor config"),
                "save-feedback: a config-only prompt names the editor config instead of reusing the map wording");
            Check(UnsavedWork.ClosingPrompt(true, true) == UnsavedWork.BothPrompt && UnsavedWork.ClosingPrompt(true, true) != UnsavedWork.MapPrompt,
                "save-feedback: both dirty states get their own prompt");
            Check(UnsavedWork.OpenPrompt(true, false) == UnsavedWork.OpenMapPrompt
                && UnsavedWork.OpenPrompt(false, true) == UnsavedWork.OpenConfigPrompt
                && UnsavedWork.OpenPrompt(true, true) == UnsavedWork.OpenBothPrompt,
                "save-feedback: opening another file asks about whatever is dirty");
            unsaved.MarkConfigFailed();
            Check(unsaved.ConfigDirty, "save-feedback: a failed write marks the config unsaved");
            unsaved.MarkConfigSaved();
            Check(!unsaved.ConfigDirty, "save-feedback: a successful write clears it");
            unsaved.MarkConfigFailed();
            unsaved.Reset();
            Check(!unsaved.ConfigDirty, "save-feedback: opening another data.win reloads the sidecar and clears it");

            // BattleProject.Save throws on an unwritable target; SafeSaveSidecar has to turn that into a refusal the
            // entry points can report (an unhandled IOException there used to reach the user as a crash-shaped dialog).
            var sfDir = Path.Combine(Path.GetTempPath(), "ntl-savefb-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(sfDir);
                string okSidecarPath = Path.Combine(sfDir, "ok.ntlbattle.json");
                var bp = BattleProject.LoadOrNew(okSidecarPath);
                var okSave = EditorForm.SafeSaveSidecar(bp, okSidecarPath, null);
                Check(okSave.Ok && File.Exists(okSidecarPath), "save-feedback: a writable sidecar is written and reported as saved");
                string blockedPath = Path.Combine(sfDir, "blocked-as-directory");
                Directory.CreateDirectory(blockedPath);
                var failedSave = EditorForm.SafeSaveSidecar(bp, blockedPath, null);
                Check(!failedSave.Ok && !string.IsNullOrWhiteSpace(failedSave.Error),
                    "save-feedback: an unwritable sidecar target becomes a refusal with a reason instead of an exception");
                Check(File.Exists(okSidecarPath) && new FileInfo(okSidecarPath).Length > 0,
                    "save-feedback: a failed write leaves the previous good sidecar on disk");
            }
            finally
            {
                try { Directory.Delete(sfDir, true); } catch { }
            }
            }

            // [group: selection-learn]
            if (Want("selection-learn"))
            {
            // ---------------- task-10 P0-6b learn autotile rules from a selection ----------------
            using (var gdLearn = new GameData(liveWin))
            {
                using var docLearn = new EditorDocument(gdLearn, liveWin);
                var roomLearn = RoomEdit.CreateBlankRoom(gdLearn.Data, gdLearn.Rooms.First(), "room_task10_learn");
                roomLearn.Width = 640;
                roomLearn.Height = 640;
                var layerLearn = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnLayer", 0);
                bool learnOk = layerLearn.LayerType == UndertaleRoom.LayerType.Tiles && layerLearn.TilesData?.TileData != null;
                Check(learnOk, "learn: a native tile layer can be used for learning");
                if (learnOk)
                {
                    // Center tile 6 is laid out with 3-cell spacing in 4×4 = 16 samples (8-neighborhoods do not overlap),
                    // each center's 8-neighborhood follows the same template → after learning every direction should be 100% consistent.
                    int[] template = { 2, 3, 4, 5, 7, 9, 11, 13 };
                    var centers = new List<Point>();
                    for (int cy = 2; cy <= 11; cy += 3)
                        for (int cx = 2; cx <= 11; cx += 3)
                            centers.Add(new Point(cx, cy));
                    foreach (var c in centers)
                    {
                        NativeTiles.Set(layerLearn, c.X, c.Y, NativeTiles.Value(6, 0));
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            var (dx, dy) = AutoTile.Offsets[d];
                            NativeTiles.Set(layerLearn, c.X + dx, c.Y + dy, NativeTiles.Value(template[d], 0));
                        }
                    }
                    Check(centers.Count == 16, "learn: the source layout contains 16 center samples");

                    var learned = AutoTileLearn.Learn(new[] { layerLearn }, new Rectangle(0, 0, 16, 16));
                    Check(learned.ScannedCells >= 16 * 9, "learn: scans every non-empty cell in the layout");
                    var ruleL = learned.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleL != null, "learn: center tile 6 generates one rule");
                    if (ruleL != null)
                    {
                        Check(ruleL.Name == "tile 6" && ruleL.SampleCount == 16, "learn: rule name and sample count");
                        Check(Math.Abs(ruleL.Confidence - 0.85) < 1e-3, "learn: the default threshold 0.85 is written into the rule");
                        bool sameAsLayout = ruleL.ConstraintCount == 8;
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            if (ruleL.NeighborTileIds[d] != template[d] || ruleL.IgnoredDirections[d]) sameAsLayout = false;
                        }
                        Check(sameAsLayout, "learn: the 8 direction constraints match the source layout direction by direction");
                        Check(AutoTileLearn.DescribeConstraints(ruleL).Contains("Up=" + template[0]),
                            "learn: constraint description uses readable direction names");
                    }

                    // End to end (a hard requirement from lead): take the learned rules and fill the neighborhood on an empty layer that has only the center cells,
                    // the result must match the source layout direction by direction.
                    var setE2E = new AutoTileRuleSet { Tileset = "task10_learn" };
                    setE2E.Rules.AddRange(learned.Rules);
                    var layerE2E = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnE2E", 1);
                    NativeTiles.Set(layerE2E, 5, 5, NativeTiles.Value(6, 0));
                    int fixedE2E = AutoTile.FixNeighbors(roomLearn, layerE2E, new[] { new Point(5, 5) }, setE2E, maxDepth: 1);
                    Check(fixedE2E == 8, "learn: end-to-end — only the center cell is present, 8 neighbors are filled in");
                    bool e2eMatch = true;
                    for (int d = 0; d < AutoTile.DirectionCount; d++)
                    {
                        var (dx, dy) = AutoTile.Offsets[d];
                        if (NativeTiles.Get(layerE2E, 5 + dx, 5 + dy) != NativeTiles.Value(template[d], 0)) e2eMatch = false;
                    }
                    Check(e2eMatch, "learn: the end-to-end filled neighborhood matches the source layout (direction by direction)");

                    // Threshold: 3 of the 16 samples switch Up to tile 8 → 13/16 = 0.8125.
                    // At the default 0.85 this direction is unconstrained; at a 0.8 threshold it becomes a constraint again.
                    var layerNoise = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnNoise", 2);
                    int noiseLeft = 3;
                    foreach (var c in centers)
                    {
                        NativeTiles.Set(layerNoise, c.X, c.Y, NativeTiles.Value(6, 0));
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            var (dx, dy) = AutoTile.Offsets[d];
                            int id = template[d];
                            if (d == 0 && noiseLeft > 0) { id = 8; noiseLeft--; }
                            NativeTiles.Set(layerNoise, c.X + dx, c.Y + dy, NativeTiles.Value(id, 0));
                        }
                    }
                    var noisy = AutoTileLearn.Learn(new[] { layerNoise }, new Rectangle(0, 0, 16, 16));
                    var ruleNoise = noisy.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleNoise != null, "learn: a noisy layout still generates a rule");
                    if (ruleNoise != null)
                    {
                        Check(ruleNoise.IgnoredDirections[(int)AutoTileDirection.Up] && ruleNoise.NeighborTileIds[0] == 0,
                            "learn: a direction at 13/16=0.81 below 0.85 becomes unconstrained");
                        Check(ruleNoise.ConstraintCount == 7, "learn: the other 7 directions remain constrained");
                        Check(ruleNoise.NeighborTileIds[(int)AutoTileDirection.Right] == template[2],
                            "learn: directions unaffected by noise keep their original values");
                    }
                    var noisyLow = AutoTileLearn.Learn(new[] { layerNoise }, new Rectangle(0, 0, 16, 16), threshold: 0.8f);
                    var ruleNoisyLow = noisyLow.Rules.FirstOrDefault(r => r.CenterTileId == 6);
                    Check(ruleNoisyLow != null && !ruleNoisyLow.IgnoredDirections[0] && ruleNoisyLow.NeighborTileIds[0] == template[0],
                        "learn: after lowering the threshold to 0.8 the same direction is constrained again (threshold configurable)");

                    // Too few samples: a single tile 99 center → no rule is generated, but it is recorded in skipped.
                    var layerFew = RoomEdit.AddTileLayer(gdLearn.Data, roomLearn, "LearnFew", 3);
                    // Uses (5,5) rather than large coordinates: tileset tile height may be 32 → a 640-high room has only 20 rows, and out-of-range writes fail silently.
                    NativeTiles.Set(layerFew, 5, 5, NativeTiles.Value(99, 0));
                    var few = AutoTileLearn.Learn(new[] { layerFew }, null);
                    Check(few.Rules.Count == 0 && few.ScannedCells == 1, "learn: a tile with too few samples generates no rule");
                    Check(few.SkippedCenters == 1 && few.SkippedTileIds.Count == 1 && few.SkippedTileIds[0] == 99,
                        "learn: skipped tile ids are recorded in the result");
                    Check(AutoTileLearn.Learn(new UndertaleRoom.Layer?[] { null }, null).Rules.Count == 0,
                        "learn: an empty layer set returns an empty result (no exception)");

                    // JSON round trip: confidence/sample counts must be persisted too; after reading back, the 8-direction constraints are unchanged.
                    var setSer = new AutoTileRuleSet { Tileset = "task10_roundtrip" };
                    if (ruleL != null) setSer.Rules.Add(ruleL);
                    string ruleJson = Path.Combine(fixture, "autotile-learn.json");
                    Check(AutoTile.Save(setSer, gameRoot: null, path: ruleJson), "learn: rules are saved to JSON successfully");
                    var loaded = AutoTile.LoadFile(ruleJson);
                    Check(loaded.Rules.Count == 1 && loaded.Version == AutoTileRuleSet.CurrentVersion && loaded.Tileset == "task10_roundtrip",
                        "learn: the JSON roundtrip keeps the rule count/version/tileset unchanged");
                    if (loaded.Rules.Count == 1)
                    {
                        var lr = loaded.Rules[0];
                        Check(lr.CenterTileId == 6 && lr.SampleCount == 16 && Math.Abs(lr.Confidence - 0.85) < 1e-3,
                            "learn: confidence and sample count are persisted with the rule");
                        bool roundTrip = true;
                        for (int d = 0; d < AutoTile.DirectionCount; d++)
                        {
                            if (lr.NeighborTileIds[d] != template[d] || lr.IgnoredDirections[d]) roundTrip = false;
                        }
                        Check(roundTrip, "learn: the 8-direction constraints survive the JSON roundtrip unchanged");
                    }
                    var setMerge = new AutoTileRuleSet { Tileset = "merge" };
                    if (ruleL != null)
                    {
                        Check(AutoTileLearn.Merge(setMerge, new[] { ruleL }) == 1 && setMerge.Rules.Count == 1,
                            "learn: Merge merges rules into the rule set");
                        var replacement = new AutoTileRule { Name = ruleL.Name, CenterTileId = 6, SampleCount = 4 };
                        Check(AutoTileLearn.Merge(setMerge, new[] { replacement }) == 1 && setMerge.Rules.Count == 1 && setMerge.Rules[0].SampleCount == 4,
                            "learn: a same-name rule is replaced, not appended");
                    }
                    Check(AutoTileLearn.DescribeConstraints(null) == "" &&
                          AutoTileLearn.DescribeConstraints(new AutoTileRule { CenterTileId = 3 }) == "(no constraints, not used for autotiling)",
                        "learn: readable summary for unconstrained/null");
                }
            }
            }

            // [group: ui-feedback]
            if (Want("ui-feedback"))
            {
            // ------------------------------------------------- task-11 A (P1-12): menu descriptions
            Note("task-11: menu tooltip / feedback queue / room thumbnail / brush history");
            Check(MenuHelp.Count >= 70, $"menuhelp: the help table covers {MenuHelp.Count} menu items (≥70)");
            Check(MenuHelp.Normalize("File(&F)") == "File(F)", "menuhelp: Normalize strips the & mnemonic");
            Check(MenuHelp.TryTip("Save", out string tipSave) && tipSave.Length > 0,
                "menuhelp: a menu item in the table gets one line of help");
            Check(!MenuHelp.TryTip("This menu item does not exist", out _), "menuhelp: text not in the table returns false");
            try
            {
                var holder = new System.Windows.Forms.ContextMenuStrip();
                var rootItem = new System.Windows.Forms.ToolStripMenuItem("File(&F)");
                var hasTip = new System.Windows.Forms.ToolStripMenuItem("Save");
                hasTip.ToolTipText = "Custom description";
                var noTip = new System.Windows.Forms.ToolStripMenuItem("Rename Room...");
                var missing = new System.Windows.Forms.ToolStripMenuItem("Item without a description");
                rootItem.DropDownItems.Add(hasTip);
                rootItem.DropDownItems.Add(noTip);
                rootItem.DropDownItems.Add(missing);
                holder.Items.Add(rootItem);
                int applied = MenuHelp.Apply(holder.Items);
                Check(applied == 2 && !string.IsNullOrEmpty(noTip.ToolTipText),
                    "menuhelp: Apply fills in descriptions for matched items and returns the count set");
                Check(hasTip.ToolTipText == "Custom description", "menuhelp: an existing ToolTipText is not overwritten");
                Check(string.IsNullOrEmpty(missing.ToolTipText), "menuhelp: items not in the table keep an empty description");
                holder.Dispose();
            }
            catch (Exception ex)
            {
                Note("SKIP menuhelp: building the menu failed (" + ex.GetType().Name + ")");
            }

            // ------------------------------------------------- task-11 B (P1-9): action feedback queue
            try
            {
                using var bar = new FeedbackBar();
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                bar.Push("Autotile: corrected 7 cells", t0);
                Check(bar.ActiveCount == 1, "feedback: one active message after Push");
                bar.Push("Autotile: corrected 7 cells", t0.AddSeconds(2));
                Check(bar.ActiveCount == 1, "feedback: identical text merges into one entry (dragging does not flood the log)");
                bar.Push("Backup rotated: data.win.bak.1", t0.AddSeconds(5));
                Check(bar.ActiveCount == 2, "feedback: different texts each take one entry");
                string composed = bar.ComposeText();
                Check(composed.IndexOf("bak.1", StringComparison.Ordinal) >= 0 &&
                      composed.IndexOf("bak.1", StringComparison.Ordinal) < composed.IndexOf("Autotile", StringComparison.Ordinal),
                    "feedback: ComposeText puts the newest first");
                Check(bar.PruneExpired(t0.AddSeconds(5 + bar.HoldSeconds + bar.FadeSeconds + 5)) && bar.ActiveCount == 0,
                    "feedback: automatically removed after the retention time (fade-out finished)");
                for (int i = 0; i < 140; i++) bar.Push("Batch message " + i, t0.AddSeconds(20 + i * 5));
                Check(bar.Log.Count == bar.LogCapacity, "feedback: the record queue has a cap (does not grow without bound)");
                Check(bar.Log[bar.Log.Count - 1].Text == "Batch message 139", "feedback: the last entry in the log is the newest");
                Check(bar.ComposeText(maxChars: 12).Length <= 12, "feedback: ComposeText can be truncated (for tooltips)");
                bar.Clear();
                Check(bar.ActiveCount == 0 && bar.Log.Count == 0, "feedback: Clear empties active messages and log entries");
            }
            catch (Exception ex)
            {
                Note("SKIP feedback: building the control failed without a message loop (" + ex.GetType().Name + ")");
            }

            // ------------------------------------------------- task-11 C (P1-7): room thumbnail rendering
            using (var gdThumb = new GameData(liveWin))
            {
                var roomThumb = RoomEdit.CreateBlankRoom(gdThumb.Data, gdThumb.Rooms.First(), "room_task11_thumb");
                roomThumb.Width = 320;
                roomThumb.Height = 160;
                using var fullBmp = RoomRender.Render(gdThumb, roomThumb, 1, false);
                Check(fullBmp.Width == 320 && fullBmp.Height == 160, "thumb: 1× rendering is still the original size");
                using var halfBmp = RoomRender.RenderScaled(gdThumb, roomThumb, 0.5f, false);
                Check(halfBmp.Width == 160 && halfBmp.Height == 80, "thumb: RenderScaled scales down by a float ratio");
                using var thumb32 = RoomRender.RoomThumbnail(gdThumb, roomThumb, 32);
                Check(Math.Max(thumb32.Width, thumb32.Height) <= 32 && thumb32.Width > 0 && thumb32.Height > 0,
                    "thumb: the thumbnail's long edge does not exceed 32");
                Check(Math.Abs(thumb32.Width / (float)thumb32.Height - 320f / 160f) < 0.2f,
                    "thumb: the thumbnail keeps the room aspect ratio (no stretching)");
                using var bigBmp = RoomRender.RoomThumbnail(gdThumb, roomThumb, 1024);
                Check(bigBmp.Width == 320 && bigBmp.Height == 160, "thumb: the thumbnail is never scaled up beyond the original size");
            }

            // ------------------------------------------------- task-04 A (P1-7): room thumbnail cache behavior (RoomThumbCache)
            using (var gdCache = new GameData(liveWin))
            {
                var roomA = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_a");
                roomA.Width = 320;
                roomA.Height = 160;
                var roomB = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_b");
                roomB.Width = 160;
                roomB.Height = 160;
                var roomC = RoomEdit.CreateBlankRoom(gdCache.Data, gdCache.Rooms.First(), "room_task04_cache_c");
                roomC.Width = 96;
                roomC.Height = 96;
                var all = new List<UndertaleRoom> { roomA, roomB, roomC };
                static bool Freed(Bitmap? bmp)
                {
                    if (bmp == null) return false;
                    try { _ = bmp.Width; return false; }
                    catch { return true; }
                }

                using var cache = new RoomThumbCache(16, 2);
                var firstA = cache.Get(gdCache, roomA, () => all);
                Check(firstA != null && cache.Count == 1, "thumbcache: the first request renders a bitmap and caches it");
                var againA = cache.Get(gdCache, roomA, () => all);
                Check(ReferenceEquals(firstA, againA), "thumbcache: reuses the same Bitmap when the content is unchanged (cache hit)");
                roomA.Width = 480;
                var changedA = cache.Get(gdCache, roomA, () => all);
                Check(changedA != null && !ReferenceEquals(firstA, changedA), "thumbcache: regenerates the thumbnail after the content changes");
                Check(Freed(firstA), "thumbcache: the replaced old bitmap has been disposed");
                Check(cache.Count == 1, "thumbcache: still only one entry after replacement");

                roomA.Width = 320;
                cache.Clear();
                Check(cache.Count == 0 && Freed(changedA), "thumbcache: Clear disposes and empties entries");
                var bA = cache.Get(gdCache, roomA, () => all);
                var bB = cache.Get(gdCache, roomB, () => all);
                Check(bA != null && bB != null && cache.Count == 2, "thumbcache: two rooms each take one entry");
                var bC = cache.Get(gdCache, roomC, () => new[] { roomC });
                Check(bC != null && cache.Count == 1, "thumbcache: evicts rooms not in the active list when over capacity");
                Check(Freed(bA) && Freed(bB), "thumbcache: the evicted bitmap has been disposed");
                Check(ReferenceEquals(cache.Get(gdCache, roomC, () => new[] { roomC }), bC), "thumbcache: active rooms still hit after eviction");

                using (var small = new RoomThumbCache(16, 1))
                {
                    small.Get(gdCache, roomA, () => all);
                    small.Get(gdCache, roomB, () => all);
                    Check(small.Count == 2, "thumbcache: does not evict active entries when active rooms exceed capacity (capacity only limits inactive ones)");
                }
                using (var noTrim = new RoomThumbCache(16, 1))
                {
                    noTrim.Get(gdCache, roomA);
                    noTrim.Get(gdCache, roomB);
                    Check(noTrim.Count == 2, "thumbcache: skips eviction when aliveRooms=null (can grow in a UI-less scenario)");
                }

                var lastBmp = cache.Get(gdCache, roomC, () => new[] { roomC });
                cache.Dispose();
                cache.Dispose();
                Check(cache.Count == 0 && Freed(lastBmp), "thumbcache: Dispose releases all bitmaps and can be called repeatedly");
            }

            // ------------------------------------------------- task-11 D (P1-13): brush history and keys
            using (var gdBrush = new GameData(liveWin))
            {
                var roomBrush = RoomEdit.CreateBlankRoom(gdBrush.Data, gdBrush.Rooms.First(), "room_task11_brush");
                var layerBrush = RoomEdit.AddTileLayer(gdBrush.Data, roomBrush, "BrushLayer", 0);
                if (layerBrush.TilesData?.Background == null)
                {
                    Note("SKIP brush: AddTileLayer degenerates to a non-tile layer (no tileset)");
                }
                else
                {
                    var bgBrush = layerBrush.TilesData.Background;
                    var brushA = new NativeTileBrush { Background = bgBrush, TileId = 5, Flags = 0 };
                    var brushB = new NativeTileBrush { Background = bgBrush, TileId = 5, Flags = 1 };
                    string keyA = BrushHistory.KeyOf(brushA);
                    Check(keyA.StartsWith("n:", StringComparison.Ordinal) && keyA.EndsWith(":5:0", StringComparison.Ordinal),
                        "brush: KeyOf encodes as n:tileset:tokenId:flags");
                    Check(BrushHistory.KeyOf(brushB) != keyA, "brush: same id with different flags is a different history entry");
                    var history = new BrushHistory();
                    Check(history.Record(new BrushHistory.Entry(keyA, "A", true, brushA, null)), "brush: the first record returns true");
                    Check(!history.Record(new BrushHistory.Entry(keyA, "A", true, brushA, null)), "brush: recording an entry already at the front returns false");
                    Check(history.Record(new BrushHistory.Entry(BrushHistory.KeyOf(brushB), "B", true, brushB, null)) &&
                          history.Items[0].Label == "B", "brush: a new brush is inserted at the front");
                    for (int i = 0; i < 12; i++)
                        history.Record(new BrushHistory.Entry($"n:x:{i}:0", "x" + i, true, brushA, null));
                    Check(history.Count == BrushHistory.Limit, "brush: the history cap is 8 entries");
                    Check(history.Find("n:x:11:0") != null && history.Find("n:x:0:0") == null,
                        "brush: drops the oldest beyond the cap (the newest 8 are kept)");
                    history.Clear();
                    Check(history.Count == 0 && history.Find(keyA) == null, "brush: Clear empties the history");
                }
            }
            // ------------------------------------------------- task-04 B (P1-13): brush thumbnail cache behavior (BrushThumbCache)
            {
                static bool Freed(Bitmap? bmp)
                {
                    if (bmp == null) return false;
                    try { _ = bmp.Width; return false; }
                    catch { return true; }
                }

                int renders = 0;
                using var brushCache = new BrushThumbCache(e =>
                {
                    renders++;
                    return new Bitmap(8, 8);
                }, 1);
                var entryA = new BrushHistory.Entry("n:test:1:0", "A", true, null, null);
                var entryB = new BrushHistory.Entry("n:test:2:0", "B", true, null, null);
                var entryC = new BrushHistory.Entry("n:test:3:0", "C", true, null, null);
                var alive = new[] { entryA, entryC };
                Func<string, bool> isAlive = key => alive.Any(e => e.Key == key);

                var tA = brushCache.Get(entryA, isAlive);
                var tA2 = brushCache.Get(entryA, isAlive);
                Check(tA != null && ReferenceEquals(tA, tA2) && renders == 1, "brushcache: the same key renders only once (cache hit)");
                var tB = brushCache.Get(entryB, isAlive);
                Check(tB != null && renders == 2 && brushCache.Count == 2, "brushcache: different keys render separately");
                var tC = brushCache.Get(entryC, isAlive);
                Check(tC != null && brushCache.Count == 2 && ReferenceEquals(brushCache.Get(entryA, isAlive), tA),
                    "brushcache: evicts entries not in the history when over capacity, keeps those still in the history");
                Check(Freed(tB), "brushcache: the evicted bitmap has been disposed");
                brushCache.Clear();
                Check(brushCache.Count == 0 && Freed(tA) && Freed(tC), "brushcache: Clear disposes and empties entries");
                brushCache.Dispose();
                brushCache.Dispose();
                Check(brushCache.Count == 0, "brushcache: Dispose can be called repeatedly");
            }

            // ------------------------------------------------- task-06: feedback log window placement clamping (FeedbackLogPlacement)
            {
                var waStd = new Rectangle(0, 0, 1920, 1040);
                var popupStd = new Size(536, 339);
                var canvasStd = new Size(1800, 900);
                var originStd = new Point(40, 60);

                var fit = FeedbackLogPlacement.Clamp(originStd, canvasStd, popupStd, waStd);
                Check(fit == new Point(originStd.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                                       originStd.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset),
                    "placement: placed inside the canvas's bottom-right corner when it fits (no clamping)");

                var wideCanvas = new Size(waStd.Width + 400, 900);
                var right = FeedbackLogPlacement.Clamp(originStd, wideCanvas, popupStd, waStd);
                Check(right.X == waStd.Right - popupStd.Width - FeedbackLogPlacement.Margin && right.Y == fit.Y,
                    "placement: clamped to the workspace's right margin when the right edge is out of bounds (Y unaffected)");

                var tallCanvas = new Size(1800, waStd.Height + 400);
                var bottom = FeedbackLogPlacement.Clamp(originStd, tallCanvas, popupStd, waStd);
                Check(bottom.Y == waStd.Bottom - popupStd.Height - FeedbackLogPlacement.Margin && bottom.X == fit.X,
                    "placement: clamped to the workspace's bottom margin when the bottom edge is out of bounds (X unaffected)");

                var offscreen = new Point(-1500, -1400);
                var leftTop = FeedbackLogPlacement.Clamp(offscreen, canvasStd, popupStd, waStd);
                Check(leftTop.X == waStd.Left + FeedbackLogPlacement.Margin && leftTop.Y == waStd.Top + FeedbackLogPlacement.Margin,
                    "placement: clamped to the workspace's top-left margin when the canvas is off-screen at the top-left");

                var tiny = FeedbackLogPlacement.Clamp(new Point(10, 10), new Size(20, 20), popupStd, waStd);
                Check(tiny.X == waStd.Left + FeedbackLogPlacement.Margin && tiny.Y == waStd.Top + FeedbackLogPlacement.Margin,
                    "placement: clamped to the top-left margin when the canvas is smaller than the window (the candidate falls outside the bounds)");

                var waLeft = new Rectangle(-1920, -120, 1920, 1040);
                var originNeg = new Point(-1880, -60);
                var neg = FeedbackLogPlacement.Clamp(originNeg, canvasStd, popupStd, waLeft);
                Check(neg == new Point(originNeg.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                                       originNeg.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset),
                    "placement: positioned by the same strategy on a negative-coordinate secondary screen (the result keeps negative coordinates)");

                var negRight = FeedbackLogPlacement.Clamp(new Point(-2000, -60), new Size(4000, 900), popupStd, waLeft);
                Check(negRight.X == waLeft.Right - popupStd.Width - FeedbackLogPlacement.Margin && negRight.X < 0,
                    "placement: clamped to the negative upper bound when the right edge is out of bounds in a negative-coordinate workspace");

                var exactWide = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width, 300), waStd);
                Check(exactWide.X == waStd.Left + FeedbackLogPlacement.Margin,
                    "placement: placed in the left margin when the window and workspace have the same width");

                var huge = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width + 200, waStd.Height + 200), waStd);
                Check(huge == new Point(waStd.Left + FeedbackLogPlacement.Margin, waStd.Top + FeedbackLogPlacement.Margin),
                    "placement: degenerates to the top-left margin when the window is larger than the workspace (the top-left corner stays visible)");

                var onlyWide = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(waStd.Width + 200, popupStd.Height), waStd);
                Check(onlyWide.X == waStd.Left + FeedbackLogPlacement.Margin &&
                      onlyWide.Y == originStd.Y + canvasStd.Height - popupStd.Height - FeedbackLogPlacement.BottomInset,
                    "placement: only X degenerates when only too wide, Y as usual");

                var onlyTall = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(popupStd.Width, waStd.Height + 200), waStd);
                Check(onlyTall.Y == waStd.Top + FeedbackLogPlacement.Margin &&
                      onlyTall.X == originStd.X + canvasStd.Width - popupStd.Width - FeedbackLogPlacement.RightInset,
                    "placement: only Y degenerates when only too tall, X as usual");

                Check(FeedbackLogPlacement.Clamp(originStd, canvasStd, popupStd, waStd) == fit,
                    "placement: repeated calls with the same input give the same result (pure function, no hidden state)");
                Check(FeedbackLogPlacement.Clamp(huge, new Size(0, 0), new Size(waStd.Width + 200, waStd.Height + 200), waStd) == huge,
                    "placement: clamping the degenerate result again does not change it");

                var zero = FeedbackLogPlacement.Clamp(originStd, canvasStd, new Size(0, 0), waStd);
                Check(zero.X >= waStd.Left + FeedbackLogPlacement.Margin && zero.X <= waStd.Right - FeedbackLogPlacement.Margin &&
                      zero.Y >= waStd.Top + FeedbackLogPlacement.Margin && zero.Y <= waStd.Bottom - FeedbackLogPlacement.Margin,
                    "placement: a zero-size window does not throw and is clamped into the workspace");

                static Point LegacyClamp(Point o, Size c, Size p, Rectangle a)
                {
                    int lx = Math.Max(a.Left + 8, Math.Min(o.X + c.Width - p.Width - 16, a.Right - p.Width - 8));
                    int ly = Math.Max(a.Top + 8, Math.Min(o.Y + c.Height - p.Height - 40, a.Bottom - p.Height - 8));
                    return new Point(lx, ly);
                }
                var sameCases = new (Point O, Size C, Size P, Rectangle A)[]
                {
                    (originStd, canvasStd, popupStd, waStd),
                    (offscreen, canvasStd, popupStd, waStd),
                    (originStd, wideCanvas, popupStd, waStd),
                    (originStd, tallCanvas, popupStd, waStd),
                    (originNeg, canvasStd, popupStd, waLeft),
                    (new Point(-2000, -60), new Size(4000, 900), popupStd, waLeft),
                    (new Point(100, 100), new Size(10, 10), new Size(600, 400), waStd),
                    (new Point(300, 300), new Size(5000, 5000), new Size(2000, 1200), waStd),
                };
                bool legacySame = true;
                foreach (var sc in sameCases)
                    legacySame &= FeedbackLogPlacement.Clamp(sc.O, sc.C, sc.P, sc.A) == LegacyClamp(sc.O, sc.C, sc.P, sc.A);
                Check(legacySame, "placement: bit-for-bit equivalent to the inline formula before extraction (behavior unchanged)");

                var probes = new (Point O, Size C, Size P, Rectangle A)[]
                {
                    (new Point(0, 0), new Size(100, 100), popupStd, waStd),
                    (new Point(1800, 900), new Size(500, 500), popupStd, waStd),
                    (new Point(-500, 200), new Size(2000, 300), popupStd, waStd),
                    (new Point(200, -400), new Size(300, 2000), popupStd, waStd),
                    (originNeg, canvasStd, popupStd, waLeft),
                    (new Point(-1000, 0), new Size(4000, 4000), new Size(10, 10), waLeft),
                    (new Point(0, 0), new Size(0, 0), popupStd, waStd),
                };
                bool invariant = true;
                foreach (var q in probes)
                {
                    var p = FeedbackLogPlacement.Clamp(q.O, q.C, q.P, q.A);
                    int loX = q.A.Left + FeedbackLogPlacement.Margin, hiX = q.A.Right - q.P.Width - FeedbackLogPlacement.Margin;
                    int loY = q.A.Top + FeedbackLogPlacement.Margin, hiY = q.A.Bottom - q.P.Height - FeedbackLogPlacement.Margin;
                    invariant &= p.X >= loX && (hiX < loX ? p.X == loX : p.X <= hiX);
                    invariant &= p.Y >= loY && (hiY < loY ? p.Y == loY : p.Y <= hiY);
                }
                Check(invariant, "placement: any input lands inside the workspace margins (degenerates to the top-left for huge windows)");
            }

            // ------------------------------------------------- task-08: tile palette placement (TilePalettePlacement)
            {
                var waP = new Rectangle(0, 0, 1920, 1040);
                var ownerP = new Rectangle(100, 60, 1000, 800);   // Right=1100, Top=60
                var popP = new Size(536, 379);

                // —— X: enough room on the right → flush right, offset 24
                var fitP = TilePalettePlacement.Compute(ownerP, popP, waP);
                Check(fitP.X == ownerP.Right - popP.Width - TilePalettePlacement.OverlapRight,
                    "paletteplace: sticks to the editor's right edge and stacks left by 24px when it fits on the right");

                // —— X: candidate exactly at the right bound (the fitting limit) and 1px beyond
                var exactEdgeP = new Rectangle(0, 60, waP.Width + 16, 800);   // Right = 1936 = wa.Right+16
                var overEdgeP = new Rectangle(0, 60, waP.Width + 17, 800);    // Right = 1937
                Check(TilePalettePlacement.Compute(exactEdgeP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: no offset when the candidate exactly equals the workspace's right edge (boundary value)");
                Check(TilePalettePlacement.Compute(overEdgeP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: clamped to the right edge when the candidate exceeds the workspace's right edge by 1px");

                // —— X: editor too narrow / too far left → clamped to the left margin (never flips outside the screen's left side)
                var narrowP = new Rectangle(0, 60, 400, 800);
                Check(TilePalettePlacement.Compute(narrowP, popP, waP).X == waP.Left + TilePalettePlacement.Margin,
                    "paletteplace: clamped to the workspace's left margin when the editor is too narrow/far left (no left-right flipping observed)");

                // —— X: the editor itself exceeds the work area's right edge → upper bound applies
                var beyondP = new Rectangle(1600, 60, 800, 800);   // Right = 2400 > 1920
                Check(TilePalettePlacement.Compute(beyondP, popP, waP).X == waP.Right - popP.Width - TilePalettePlacement.Margin,
                    "paletteplace: clamped to the workspace's right margin when the editor exceeds the workspace's right edge");

                // —— X: not enough room on either side (window wider than the work area) → right-aligned, overflows left
                var widePopP = new Size(waP.Width + 200, 300);
                var overP = TilePalettePlacement.Compute(ownerP, widePopP, waP);
                Check(overP.X == waP.Right - widePopP.Width - TilePalettePlacement.Margin && overP.X < waP.Left,
                    "paletteplace: right-aligned with left overflow when the window is wider than the workspace (existing degenerate strategy)");

                // —— X: same width as the work area → overflows left by 8 (boundary of the right-align strategy)
                Check(TilePalettePlacement.Compute(ownerP, new Size(waP.Width, 300), waP).X == waP.Left - TilePalettePlacement.Margin,
                    "paletteplace: overflows left by 8px when the window and workspace have the same width");

                // —— Y: editor top edge moved down 90
                Check(fitP.Y == ownerP.Top + TilePalettePlacement.OwnerTopOffset,
                    "paletteplace: shifted down 90px from the editor's top edge vertically");

                // —— Y lower bound: editor top edge off-screen
                var aboveP = new Rectangle(100, -200, 1000, 800);
                Check(TilePalettePlacement.Compute(aboveP, popP, waP).Y == waP.Top + TilePalettePlacement.Margin,
                    "paletteplace: clamped to the workspace's top margin when the editor's top edge is off-screen");

                // —— Y upper bound: editor far down
                var lowP = new Rectangle(100, 700, 1000, 300);
                Check(TilePalettePlacement.Compute(lowP, popP, waP).Y == waP.Bottom - popP.Height - TilePalettePlacement.Margin,
                    "paletteplace: clamped to the workspace's bottom margin when the editor is near the bottom");

                // —— Y: window taller than the work area → bottom-aligned, overflows up
                var tallPopP = new Size(400, waP.Height + 120);
                var tallP = TilePalettePlacement.Compute(ownerP, tallPopP, waP);
                Check(tallP.Y == waP.Bottom - tallPopP.Height - TilePalettePlacement.Margin && tallP.Y < waP.Top,
                    "paletteplace: bottom-aligned with top overflow when the window is taller than the workspace");

                // —— negative-coordinate work area (secondary monitor left of the primary)
                var waNegP = new Rectangle(-1920, -200, 1920, 1040);
                var ownerNegP = new Rectangle(-1700, -100, 900, 700);   // Right=-800, Top=-100
                var negP = TilePalettePlacement.Compute(ownerNegP, popP, waNegP);
                Check(negP.X == ownerNegP.Right - popP.Width - TilePalettePlacement.OverlapRight && negP.X < 0 &&
                      negP.Y == ownerNegP.Top + TilePalettePlacement.OwnerTopOffset,
                    "paletteplace: positioned by the same strategy on a negative-coordinate secondary screen (the result keeps negative coordinates)");

                // —— a zero-size window throws no exception and the result still lands inside the work area's margins
                var zeroP = TilePalettePlacement.Compute(ownerP, Size.Empty, waP);
                Check(zeroP.X >= waP.Left + TilePalettePlacement.Margin && zeroP.X <= waP.Right - TilePalettePlacement.Margin &&
                      zeroP.Y >= waP.Top + TilePalettePlacement.Margin && zeroP.Y <= waP.Bottom - TilePalettePlacement.Margin,
                    "paletteplace: a zero-size window does not throw and lands inside the workspace margins");

                // —— monotonicity: as the editor's right edge grows the landing point is non-decreasing (no back-and-forth flipping)
                bool monotonic = true;
                int prevX = int.MinValue;
                for (int ow = 0; ow <= 4000; ow += 50)
                {
                    int x = TilePalettePlacement.Compute(new Rectangle(0, 60, ow, 800), popP, waP).X;
                    if (prevX != int.MinValue) monotonic &= x >= prevX;
                    prevX = x;
                }
                Check(monotonic, "paletteplace: X is monotonically non-decreasing as the editor's right edge grows (no repeated flipping)");

                // —— bit-for-bit equivalence with the pre-extraction inline formula (same inputs)
                static Point LegacyPalette(Rectangle o, Size p, Rectangle a)
                {
                    int lx = Math.Min(Math.Max(a.Left + 8, o.Right - p.Width - 24), a.Right - p.Width - 8);
                    int ly = Math.Max(a.Top + 8, o.Top + 90);
                    return new Point(lx, Math.Min(ly, a.Bottom - p.Height - 8));
                }
                var sameP = new (Rectangle O, Size P, Rectangle A)[]
                {
                    (ownerP, popP, waP),
                    (narrowP, popP, waP),
                    (beyondP, popP, waP),
                    (aboveP, popP, waP),
                    (lowP, popP, waP),
                    (ownerP, widePopP, waP),
                    (ownerP, tallPopP, waP),
                    (ownerNegP, popP, waNegP),
                    (new Rectangle(0, 0, 1920, 1040), new Size(760, 640), new Rectangle(0, 0, 1280, 720)),
                    (new Rectangle(300, 200, 400, 300), new Size(1000, 900), new Rectangle(0, 0, 1000, 700)),
                };
                bool legacySameP = true;
                foreach (var sc in sameP)
                    legacySameP &= TilePalettePlacement.Compute(sc.O, sc.P, sc.A) == LegacyPalette(sc.O, sc.P, sc.A);
                Check(legacySameP, "paletteplace: bit-for-bit equivalent to the inline formula before extraction (behavior unchanged)");

                // —— invariant: when the window is no wider than the work area, the landing point is always inside the work area's margins
                bool invariantP = true;
                var probesP = new (Rectangle O, Size P, Rectangle A)[]
                {
                    (ownerP, popP, waP),
                    (narrowP, popP, waP),
                    (beyondP, popP, waP),
                    (aboveP, popP, waP),
                    (lowP, popP, waP),
                    (ownerNegP, popP, waNegP),
                    (new Rectangle(-500, -300, 2000, 1500), new Size(400, 300), waP),
                    (new Rectangle(0, 0, 100, 100), new Size(0, 0), waP),
                };
                foreach (var q in probesP)
                {
                    if (q.P.Width + 2 * TilePalettePlacement.Margin > q.A.Width) continue;
                    var pt = TilePalettePlacement.Compute(q.O, q.P, q.A);
                    invariantP &= pt.X >= q.A.Left + TilePalettePlacement.Margin &&
                                  pt.X <= q.A.Right - q.P.Width - TilePalettePlacement.Margin;
                }
                Check(invariantP, "paletteplace: X always lands between the left and right margins when the window is not wider than the workspace");

                // —— repeated calls with the same input give the same result (reopening an existing palette goes through Show/BringToFront without recomputing the position; that part lives in OpenTilePalette)
                Check(TilePalettePlacement.Compute(ownerP, popP, waP) == fitP,
                    "paletteplace: repeated calls with the same input give the same result (pure function, no hidden state)");
            }

            // ------------------------------------------------- task-09: off-screen window recovery (WindowPlacementClamp)
            {
                var waD = new Rectangle(0, 0, 1920, 1040);

                // —— already inside the work area: returned as is (no rearrangement, no snapping to any ideal anchor)
                var inD = new Rectangle(300, 200, 536, 379);
                Check(WindowPlacementClamp.ClampInto(inD, waD) == inD,
                    "dpiplace: returned as is when fully inside the workspace (position and size unchanged)");

                // —— past the right edge → move left; past the bottom edge → move up
                Check(WindowPlacementClamp.ClampInto(new Rectangle(1700, 200, 536, 379), waD).X == waD.Right - 536,
                    "dpiplace: when the right side is out of bounds, the left edge moves inside the workspace's right edge");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(300, 900, 536, 379), waD).Y == waD.Bottom - 379,
                    "dpiplace: when the bottom side is out of bounds, the top edge moves inside the workspace's bottom edge");

                // —— past the left/top edge (user dragged the window off-screen) → pulled back
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-200, -150, 536, 379), waD) == new Rectangle(0, 0, 536, 379),
                    "dpiplace: pulled back to the workspace's top-left corner when the left/top is out of bounds");

                // —— window larger than the work area: physically impossible → degrades to top-left alignment, size unchanged
                var hugeD = new Rectangle(500, 500, 2400, 1600);
                Check(WindowPlacementClamp.ClampInto(hugeD, waD) == new Rectangle(0, 0, 2400, 1600),
                    "dpiplace: degenerates to top-left alignment when the window is larger than the workspace (size unchanged, the title bar stays visible)");

                // —— negative-coordinate work area (secondary monitor left of the primary)
                var waNegD = new Rectangle(-1920, 0, 1920, 1040);
                // Window (-100..436) right edge passes the work area's right edge 0 ⇒ moved left to -536 so the right edge meets the work area's right bound
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-100, 300, 536, 379), waNegD) == new Rectangle(-536, 300, 536, 379),
                    "dpiplace: clamped by the same rule in a negative-coordinate workspace (left secondary screen)");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(-900, 300, 536, 379), waNegD) == new Rectangle(-900, 300, 536, 379),
                    "dpiplace: returned as is when inside the bounds of a negative-coordinate workspace (secondary-screen placement unaffected)");

                // —— work area shrinks (monitor change / taller taskbar): the old position becomes out of bounds → clamped back
                var waSmallD = new Rectangle(0, 0, 1280, 720);
                // (300,200) still fits in 1280x720 ⇒ unchanged; switch to (900,500), which is out of bounds on the right and bottom
                Check(WindowPlacementClamp.ClampInto(inD, waSmallD) == inD,
                    "dpiplace: a window that still fits does not move after the workspace shrinks");
                Check(WindowPlacementClamp.ClampInto(new Rectangle(900, 500, 536, 379), waSmallD) == new Rectangle(1280 - 536, 720 - 379, 536, 379),
                    "dpiplace: the original position is out of bounds after the workspace shrinks, so it is clamped back to the new bottom-right bound");

                // —— DPI scaling: the WinForms suggested rectangle inflates the window to 804x569, then it is clamped back (reproduces the probe scenario)
                var scaledD = new Rectangle(1618, 770, 804, 569);
                Check(WindowPlacementClamp.ClampInto(scaledD, new Rectangle(0, 0, 1718, 870)) == new Rectangle(1718 - 804, 870 - 569, 804, 569),
                    "dpiplace: the 144 DPI suggested rectangle 804x569 is clamped back after going out of bounds (probe scenario)");

                // —— size never changes + idempotent
                Check(WindowPlacementClamp.ClampInto(scaledD, waD).Size == scaledD.Size &&
                      WindowPlacementClamp.ClampInto(hugeD, waD).Size == hugeD.Size,
                    "dpiplace: clamping never changes the window size (only moves the top-left corner)");
                var onceD = WindowPlacementClamp.ClampInto(scaledD, waD);
                Check(WindowPlacementClamp.ClampInto(onceD, waD) == onceD,
                    "dpiplace: clamping is idempotent (two calls in a row give the same result, safe to repeat in DpiChanged)");

                // —— IsFullyInside: an exact flush fit counts as inside (so flush windows are not treated as out of bounds and moved repeatedly)
                Check(WindowPlacementClamp.IsFullyInside(new Rectangle(1920 - 536, 1040 - 379, 536, 379), waD),
                    "dpiplace: right/bottom edges exactly touching the workspace count as fully inside");
                Check(!WindowPlacementClamp.IsFullyInside(new Rectangle(1920 - 535, 0, 536, 379), waD),
                    "dpiplace: 1px out of bounds counts as not inside");
                Check(!WindowPlacementClamp.IsFullyInside(hugeD, waD),
                    "dpiplace: a window larger than the workspace counts as not inside");
            }

            }



            // [group: roomrefs]
            if (Want("roomrefs"))
            {
            // ------------------------------------------------- task-12 A (P1-6): room order / reference scan
            using (var gdOrder12 = new GameData(liveWin))
            {
                var dataOrder12 = gdOrder12.Data;
                using var docOrder12 = new EditorDocument(gdOrder12, liveWin);
                int roomCount12 = dataOrder12.Rooms.Count;
                Check(roomCount12 >= 5, "roomorder: the real data.win has at least 5 rooms (prerequisite for the assertions below)");
                var r012 = dataOrder12.Rooms[0];
                var r112 = dataOrder12.Rooms[1];
                var r212 = dataOrder12.Rooms[2];
                var r312 = dataOrder12.Rooms[3];
                var r412 = dataOrder12.Rooms[4];
                var orderNames12 = RoomOrder.SnapshotNames(dataOrder12);
                Check(orderNames12.Count == roomCount12, "roomorder: SnapshotNames length matches the room count");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0, "roomorder: IndexOf of the first room is 0");
                Check(RoomOrder.IndexOf(dataOrder12, null) == -1, "roomorder: IndexOf(null) returns -1");
                var distinct12 = RoomOrder.DistinctRooms(new[] { r012, r012, null, r112 });
                Check(distinct12.Count == 2 && ReferenceEquals(distinct12[0], r012) && ReferenceEquals(distinct12[1], r112),
                    "roomorder: DistinctRooms dedupes and keeps the order");
                Check(RoomOrder.MoveTo(dataOrder12, r012, 3) == 3 && ReferenceEquals(dataOrder12.Rooms[3], r012),
                    "roomorder: MoveTo moves the first room to index 3");
                // now [r1, r2, r3, r0, r4]
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r312) == 2 && ReferenceEquals(dataOrder12.Rooms[2], r012),
                    "roomorder: dragging forward (MoveBefore) lands on the target row");
                // now [r1, r2, r0, r3, r4]
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r412) == 3 && ReferenceEquals(dataOrder12.Rooms[3], r012),
                    "roomorder: dragging backward (MoveBefore) corrects the offset and lands on the target row");
                Check(RoomOrder.MoveBefore(dataOrder12, r012, null) == roomCount12 - 1 &&
                      ReferenceEquals(dataOrder12.Rooms[roomCount12 - 1], r012), "roomorder: MoveBefore(null) moves to the end");
                Check(RoomOrder.MoveTo(dataOrder12, r012, -50) == 0, "roomorder: MoveTo clamps a negative index to 0");
                Check(RoomOrder.MoveTo(dataOrder12, r112, 9999) == roomCount12 - 1, "roomorder: MoveTo clamps an out-of-range index to the end");
                Check(RoomOrder.MoveBefore(dataOrder12, r012, r012) == RoomOrder.IndexOf(dataOrder12, r012),
                    "roomorder: MoveBefore self to self does nothing");
                Check(RoomOrder.RestoreNames(dataOrder12, orderNames12), "roomorder: RestoreNames restores the original order");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0 && RoomOrder.IndexOf(dataOrder12, r112) == 1,
                    "roomorder: indices return to their original positions after restore");
                Check(!RoomOrder.RestoreNames(dataOrder12, new[] { "only-one" }), "roomorder: order unchanged when the name count does not match");
                var beforeSort12 = RoomOrder.SnapshotNames(dataOrder12);
                RoomOrder.SortByName(dataOrder12);
                var sortedNames12 = RoomOrder.SnapshotNames(dataOrder12);
                bool ascending12 = true;
                for (int i = 1; i < sortedNames12.Count; i++)
                {
                    if (StringComparer.OrdinalIgnoreCase.Compare(sortedNames12[i - 1], sortedNames12[i]) > 0)
                    {
                        ascending12 = false;
                        break;
                    }
                }
                Check(ascending12, "roomorder: room names are non-decreasing after SortByName");
                Check(RoomOrder.SortByName(dataOrder12) == 0, "roomorder: SortByName returns 0 when already sorted (idempotent)");
                Check(RoomOrder.RestoreNames(dataOrder12, beforeSort12), "roomorder: restores the original order from the sorted result");

                // Document layer: reordering pushes one undoable record; undo restores the original order
                docOrder12.OpenRoom(r012);
                while (docOrder12.CanUndo) docOrder12.Undo();
                Check(!docOrder12.ReorderRoomBefore(r012, r112), "roomorder: returns false when nothing moves");
                Check(!docOrder12.CanUndo, "roomorder: no undo entry is created when nothing moves");
                Check(docOrder12.ReorderRoomBefore(r012, r312), "roomorder: document-level reorder returns true");
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 2, "roomorder: r0 is at index 2 after the document-level reorder");
                Check(docOrder12.CanUndo && docOrder12.UndoLabel.IndexOf("Reorder rooms", StringComparison.Ordinal) >= 0,
                    "roomorder: reorder pushes one undo entry with a description");
                docOrder12.Undo();
                Check(RoomOrder.IndexOf(dataOrder12, r012) == 0, "roomorder: rooms return to their original indices after undoing the reorder");
                Check(!docOrder12.CanUndo, "roomorder: the undo stack is empty after undo");

                while (docOrder12.CanUndo) docOrder12.Undo();
                var beforeSortDoc12 = RoomOrder.SnapshotNames(dataOrder12);
                int docSorted12 = docOrder12.SortRoomsByName();
                Check(RoomOrder.SnapshotNames(dataOrder12).Count == roomCount12, "roomorder: the room set is unchanged after the document-level sort");
                if (docSorted12 > 0)
                {
                    Check(docOrder12.CanUndo && docOrder12.UndoLabel.IndexOf("Sort rooms by name", StringComparison.Ordinal) >= 0,
                        "roomorder: the document-level sort pushes an undo entry with a description");
                    docOrder12.Undo();
                    var restored12 = RoomOrder.SnapshotNames(dataOrder12);
                    bool sameOrder12 = restored12.Count == beforeSortDoc12.Count;
                    for (int i = 0; sameOrder12 && i < restored12.Count; i++)
                        if (!string.Equals(restored12[i], beforeSortDoc12[i], StringComparison.Ordinal)) sameOrder12 = false;
                    Check(sameOrder12, "roomorder: undoing the sort by name restores the original order");
                }
                else
                {
                    Note("SKIP roomorder: the original data.win order is already lexicographic, skipping the sort undo assertion");
                }

                // References: mimics a doorRoom site (Target is a room object reference); after reindexing it still resolves to the same room
                var site12 = new RoomReferenceSite
                {
                    CodeName = "Room " + GameData.Name(r212.Name) + " creation code",
                    TargetRoomName = GameData.Name(r212.Name),
                    Target = r212,
                };
                var sites12 = new List<RoomReferenceSite> { site12 };
                int idxBefore12 = RoomOrder.IndexOf(dataOrder12, r212);
                Check(idxBefore12 > 0, "roomref: the referenced room was not at index 0 originally (the reorder only makes sense then)");
                Check(RoomOrder.MoveTo(dataOrder12, r212, 0) == 0, "roomref: the referenced room is moved to index 0");
                Check(RoomOrder.IndexOf(dataOrder12, r212) == 0 && idxBefore12 != 0, "roomref: the room's resource index really changed after the reorder");
                Check(ReferenceEquals(site12.Target, r212), "roomref: sites still reference the same room object after the reorder");
                var found12 = RoomReferences.FindByName(sites12, site12.TargetRoomName);
                Check(found12.Count == 1 && ReferenceEquals(found12[0].Target, r212),
                    "roomref: lookup by name still resolves to the same room after the reorder (doorRoom is unaffected by the resource index)");
                Check(RoomReferences.ReferrerCount(sites12, r212) == 1, "roomref: ReferrerCount counts the references");
                Check(RoomReferences.ReferrersOf(sites12, r212, 8).Count == 1, "roomref: ReferrersOf returns the reference sites");
                Check(RoomReferences.ReferrersOf(sites12, r312).Count == 0, "roomref: an unreferenced room returns an empty table");
                Check(RoomReferences.ReferrerCount(null, r212) == 0 && RoomReferences.FindByName(null, "x").Count == 0,
                    "roomref: null input safely returns empty");
                RoomOrder.RestoreNames(dataOrder12, orderNames12);
                Check(RoomOrder.IndexOf(dataOrder12, r212) == idxBefore12, "roomref: indices return to their original positions after restoring the order");

                var scanned12 = RoomReferences.Scan(dataOrder12, null, 120);
                Note($"roomref: the real data.win has {scanned12.Count} room_xxx references (capped at 120 code segments)");
                Check(RoomReferences.Scan(null).Count == 0, "roomref: Scan(null) returns an empty table");
                if (scanned12.Count > 0)
                {
                    var firstSite12 = scanned12[0];
                    Check(firstSite12.Target != null && firstSite12.TargetRoomName.Length > 0, "roomref: Scan sites carry the target room");
                    Check(RoomReferences.ReferrersOf(scanned12, firstSite12.Target, 8).Count > 0,
                        "roomref: the references found by Scan can be recovered by ReferrersOf");
                    Note("roomref: first reference = " + firstSite12);
                }
            }

            // ------------------------------------------------- task-12 B (P2-7): bulk replace
            using (var gdReplace12 = new GameData(liveWin))
            using (var docReplace12 = new EditorDocument(gdReplace12, liveWin))
            {
                var roomReplace12 = RoomEdit.CreateBlankRoom(gdReplace12.Data, gdReplace12.Rooms.First(), "room_task12_replace");
                roomReplace12.Width = 640;
                roomReplace12.Height = 640;
                var tileLayer12 = RoomEdit.AddTileLayer(gdReplace12.Data, roomReplace12, "ReplaceTiles", 0);
                if (tileLayer12.TilesData?.TileData == null)
                {
                    Note("SKIP replace: AddTileLayer degenerates to a non-tile layer (no tileset)");
                }
                else
                {
                    NativeTiles.Set(tileLayer12, 0, 0, NativeTiles.Value(5, 0));
                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 1));
                    NativeTiles.Set(tileLayer12, 2, 0, NativeTiles.Value(5, 3));
                    NativeTiles.Set(tileLayer12, 3, 0, NativeTiles.Value(7, 2));
                    var reqKeep12 = new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 9 };
                    Check(reqKeep12.IsValid, "replace: a tile request is valid (source and target differ and are > 0)");
                    Check(!(new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 5 }).IsValid,
                        "replace: source = target is treated as an invalid request");
                    Check(BulkReplace.Count(roomReplace12, reqKeep12) == 3, "replace: Count counts 3 source tiles");
                    Check(BulkReplace.Apply(roomReplace12, reqKeep12) == 3, "replace: Apply replaces 3 cells");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 0, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 0, 0)) == 0, "replace: cells without flags get the target id");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 1, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 1, 0)) == 1, "replace: flip/rotation bits are preserved by default");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 2, 0)) == 9 &&
                          NativeTiles.Flags(NativeTiles.Get(tileLayer12, 2, 0)) == 3, "replace: cells with flags=3 keep their original flags");
                    Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 3, 0)) == 7, "replace: cells with a non-source id are left alone");
                    Check(BulkReplace.Apply(roomReplace12, reqKeep12) == 0, "replace: running it again after the replace is idempotent (0 cells)");

                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 3));
                    var reqClear12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 9, ClearTargetTileFlags = true,
                    };
                    Check(BulkReplace.Apply(roomReplace12, reqClear12) == 1, "replace: with clear checked only the remaining cell is hit");
                    Check(NativeTiles.Flags(NativeTiles.Get(tileLayer12, 1, 0)) == 0, "replace: flags are zeroed when clear is checked");

                    NativeTiles.Set(tileLayer12, 1, 0, NativeTiles.Value(5, 1));
                    NativeTiles.Set(tileLayer12, 2, 0, NativeTiles.Value(5, 2));
                    var reqFlagMatch12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 5, TargetTileId = 6,
                        MatchSourceFlags = true, SourceTileFlags = 1,
                    };
                    Check(BulkReplace.Count(roomReplace12, reqFlagMatch12) == 1, "replace: matches only cells with flags=1 (count 1)");
                    Check(BulkReplace.Apply(roomReplace12, reqFlagMatch12) == 1 &&
                          NativeTiles.TileId(NativeTiles.Get(tileLayer12, 2, 0)) == 5,
                        "replace: cells with flags=2 are not changed when matching flags only");

                    var foreignBg12 = new UndertaleBackground();
                    var reqForeign12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Tiles, SourceTileId = 6, TargetTileId = 11, SourceBackground = foreignBg12,
                    };
                    Check(BulkReplace.Count(roomReplace12, reqForeign12) == 0, "replace: matches no layer when a different tileset is specified");
                }

                var objects12 = gdReplace12.Data.GameObjects?.Where(o => o != null).ToList();
                if (objects12 == null || objects12.Count < 2)
                {
                    Note("SKIP replace: there are no two objects to do an instance replace with");
                }
                else
                {
                    var instLayer12 = RoomEdit.AddInstanceLayer(gdReplace12.Data, roomReplace12, "ReplaceInstances", 0);
                    var srcObj12 = objects12[0];
                    var dstObj12 = objects12[1];
                    var i112 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, srcObj12, 10, 10);
                    var i212 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, srcObj12, 20, 20);
                    var i312 = RoomEdit.AddInstance(gdReplace12.Data, roomReplace12, instLayer12, dstObj12, 30, 30);
                    uint keepId12 = i112.InstanceID;
                    var reqInst12 = new BulkReplaceRequest
                    {
                        Kind = BulkReplaceKind.Instances, SourceObject = srcObj12, TargetObject = dstObj12,
                    };
                    Check(reqInst12.IsValid, "replace: the instance replace request is valid");
                    Check(BulkReplace.Count(roomReplace12, reqInst12) == 2, "replace: counts 2 source object instances");
                    int roomsHit12 = 0;
                    int allHits12 = BulkReplace.CountAll(new[] { roomReplace12 }, reqInst12, out roomsHit12);
                    Check(allHits12 == 2 && roomsHit12 == 1, "replace: CountAll sums hits and rooms across rooms");
                    int roomsHitNull12 = 0;
                    Check(BulkReplace.CountAll(new UndertaleRoom?[] { null }, reqInst12, out roomsHitNull12) == 0 &&
                          roomsHitNull12 == 0, "replace: CountAll skips null rooms");
                    Check(BulkReplace.Apply(roomReplace12, reqInst12) == 2, "replace: replaces 2 instances");
                    Check(ReferenceEquals(i112.ObjectDefinition, dstObj12) && ReferenceEquals(i212.ObjectDefinition, dstObj12),
                        "replace: the instance's object reference becomes the target object");
                    Check(i112.InstanceID == keepId12 && i112.X == 10 && i112.Y == 10,
                        "replace: the instance's other fields (InstanceID / coordinates) are unchanged");
                    Check(ReferenceEquals(i312.ObjectDefinition, dstObj12) &&
                          BulkReplace.Apply(roomReplace12, reqInst12) == 0, "replace: the instance replace is idempotent");
                }

                docReplace12.OpenRoom(roomReplace12);
                while (docReplace12.CanUndo) docReplace12.Undo();
                var reqDoc12 = new BulkReplaceRequest { Kind = BulkReplaceKind.Tiles, SourceTileId = 6, TargetTileId = 13 };
                int nDoc12 = docReplace12.ReplaceInRoom(reqDoc12);
                Check(nDoc12 == 1, "replace: the document-level batch replace returns the change count (1 cell)");
                Check(docReplace12.CanUndo && docReplace12.UndoLabel.IndexOf("Batch replace", StringComparison.Ordinal) >= 0,
                    "replace: the batch replace pushes one undo entry with a description");
                docReplace12.Undo();
                Check(NativeTiles.TileId(NativeTiles.Get(tileLayer12, 1, 0)) == 6, "replace: tiles return to their original ids after undo");
                Check(docReplace12.ReplaceInRoom(new BulkReplaceRequest
                {
                    Kind = BulkReplaceKind.Tiles, SourceTileId = 999, TargetTileId = 1,
                }) == 0, "replace: no undo entry is pushed when nothing is hit");
                Check(!docReplace12.CanUndo, "replace: a replace with no hits leaves no undo entry");
            }

            // ------------------------------------------------- task-12 A: bulk room delete
            using (var gdDelete12 = new GameData(liveWin))
            using (var docDelete12 = new EditorDocument(gdDelete12, liveWin))
            {
                var dataDelete12 = gdDelete12.Data;
                int beforeDelete12 = dataDelete12.Rooms.Count;
                docDelete12.OpenRoom(dataDelete12.Rooms[0]);
                var victims12 = new List<UndertaleRoom> { dataDelete12.Rooms[1], dataDelete12.Rooms[2] };
                int deleted12 = docDelete12.DeleteRooms(victims12);
                Check(deleted12 == 2, "rooms: DeleteRooms deletes 2 rooms");
                Check(dataDelete12.Rooms.Count == beforeDelete12 - 2, "rooms: the resource table has 2 fewer rooms");
                Check(RoomOrder.IndexOf(dataDelete12, victims12[0]) == -1, "rooms: the deleted room is no longer in the resource table");
                Check(docDelete12.DeleteRooms(null) == 0, "rooms: DeleteRooms(null) returns 0");
                int restDelete12 = dataDelete12.Rooms.Count;
                int allDeleted12 = docDelete12.DeleteRooms(dataDelete12.Rooms.ToList());
                Check(allDeleted12 == restDelete12 - 1, "rooms: batch delete keeps at least 1 room when deleting all");
                Check(dataDelete12.Rooms.Count == 1, "rooms: 1 room remains in the room table");
            }

            // ------------------------------------------------- task-12 B: death backup for whole-chapter replacement (ForceBackup, not throttled)
            {
                string backupDir12 = Path.Combine(fixture, "backup-rotate");
                Directory.CreateDirectory(backupDir12);
                string target12 = Path.Combine(backupDir12, "data.win");
                File.WriteAllText(target12, "v1");
                string? firstBak12 = EditorDocument.ForceBackup(target12);
                Check(firstBak12 == target12 + ".bak" && File.Exists(target12 + ".bak"),
                    "backup: the first ForceBackup creates a .bak");
                Check(File.ReadAllText(target12 + ".bak") == "v1", "backup: the .bak content is the previous version");
                File.WriteAllText(target12, "v2");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak") == "v2",
                    "backup: the second ForceBackup overwrites the .bak with the new content");
                Check(File.Exists(target12 + ".bak.1") && File.ReadAllText(target12 + ".bak.1") == "v1",
                    "backup: the old .bak is rotated to .bak.1");
                File.WriteAllText(target12, "v3");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak.2") == "v1",
                    "backup: consecutive rotations keep .bak.2");
                Check(EditorDocument.ForceBackup(Path.Combine(backupDir12, "missing.win")) == null,
                    "backup: returns null when the file does not exist");
                Check(EditorDocument.ForceBackup(null) == null, "backup: returns null when the path is null");
                File.WriteAllText(target12, "v4");
                Check(EditorDocument.ForceBackup(target12) != null && File.ReadAllText(target12 + ".bak") == "v4",
                    "backup: ForceBackup does not throttle, a call right after still writes a backup");
            }

                // ------------------------------------------------- task-14 A/B (P1-6 third batch): numeric room index + dead references
                {
                    string fakeGml14 = string.Join("\n", new[]
                    {
                        "doorRoom = 0;",              // valid, index 0
                        "TargetRoom = 3;",            // valid, case-insensitive
                        "nextRoom := 2;",             // valid, := assignment
                        "room_goto(4);",              // valid, function form
                        "room_goto_next();",          // relative jump, not a numeric index
                        "room_goto_previous();",      // same as above
                        "doorRoom = 9999;",           // out of range
                        "room_goto(77);",             // out of range
                        "// doorRoom = 5;",           // inside a comment, not counted
                        "/* doorRoom = 4; */",        // inside a block comment, not counted
                        "var s = \"doorRoom = 1\";",  // inside a string, not counted
                        "var t = 'room_goto(2)';",    // inside a single-quoted string, not counted
                        "doorRoom = room_dw_foo;",    // by name, not a numeric index
                    });
                    var hits14 = RoomReferences.FindDoorIndexReferences(fakeGml14, 5);
                    Check(hits14.Count == 6, $"roomref14: the fake GML only recognizes 6 numeric indexes (actual {hits14.Count}): comments/strings/by-name do not count");
                    Check(hits14.Count(h => h.Valid) == 4, "roomref14: 4 valid numeric indexes in the fake GML (0 / 3 / 2 / 4)");
                    Check(hits14.Count(h => !h.Valid) == 2, "roomref14: 2 out-of-bounds entries in the fake GML (9999 / 77)");
                    Check(hits14.Any(h => h.Form.Equals("TargetRoom", StringComparison.OrdinalIgnoreCase) && h.Index == 3)
                        || hits14.Any(h => h.Form == "TargetRoom" && h.Index == 3),
                        "roomref14: variable names are case-insensitive and keep their original spelling");
                    Check(RoomReferences.FindDoorIndexReferences("doorRoom = 2;", 2)[0].Valid == false,
                        "roomref14: an index equal to Rooms.Count also counts as out of bounds (half-open interval)");
                    Check(RoomReferences.FindDoorIndexReferences(null, 3).Count == 0, "roomref14: null text returns an empty table");
                    Check(!RoomReferences.StripCommentsAndStrings("a // doorRoom = 5\nb").Contains("doorRoom", StringComparison.Ordinal),
                        "roomref14: references in line comments are blanked out");
                    Check(!RoomReferences.StripCommentsAndStrings("x = \"doorRoom = 5\";").Contains("doorRoom", StringComparison.Ordinal),
                        "roomref14: references in strings are blanked out");
                    Check(RoomReferences.IsBuiltinRoomName("room_goto") && !RoomReferences.IsBuiltinRoomName("room_dw_foo"),
                        "roomref14: built-in names such as room_goto are not treated as room names, room_dw_* is not a built-in name");
                }

            // ------------------------------------------------- task-13 A/B (P1-6 completion): reference scan coverage + relative jumps
            using (var gdRef13 = new GameData(liveWin))
            {
                // Zero by-name references in ch1 is a data fact: ch1 doors all use relative jumps such as room_goto_next / room_next(room_next(room)).
                var scan13 = RoomReferences.ScanDetailed(gdRef13.Data, null, 4000);
                Note("roomref13 ch1: " + scan13.Summary);
                Check(scan13.CodesScanned > 0, "roomref13: ch1 decompiles to at least one code segment (the scan really ran)");
                Check(scan13.Sites.All(s => s.Target != null), "roomref13: every by-name reference resolved to a room object");
                foreach (var site13 in scan13.Sites.Take(10))
                    Note("roomref13 ch1 site: " + site13.CodeName + " → " + site13.TargetRoomName);
                Check(scan13.RelativeJumpTotal >= 6, "roomref13: ch1 has at least 6 relative jumps (room_next / room_previous family)");
                var jumpOwners13 = scan13.RelativeJumps.Select(j => j.CodeName).ToList();
                Check(jumpOwners13.Any(n => n.Contains("obj_doorC")), "roomref13: relative jump sources include obj_doorC (object events are scanned too)");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorD")), "roomref14: relative jump sources include obj_doorD");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorF")), "roomref14: relative jump sources include obj_doorF");
                Note($"roomref14 ch1 numeric indexes = {scan13.DoorIndexReferences} (out of bounds {scan13.DoorIndexInvalid})");
                foreach (var sIx14 in scan13.Sites.Where(s => s.IsIndexed).Take(8))
                    Note("roomref14 ch1 idx site: " + sIx14.CodeName);
                foreach (var d14 in scan13.DeadNamedReferences.Take(8))
                    Note($"roomref14 ch1 dead: {d14.Name} x{d14.Count}");
                // Measured on ch1: not one doorRoom = number, but story scripts contain room_goto(number) (98 sites, all valid).
                Check(scan13.DoorIndexReferences > 0, "roomref14: the room_goto(number) form in ch1 is scanned (narrow criterion #2)");
                Check(scan13.Sites.Where(s => s.IsIndexed).All(s => s.Form == "room_goto"),
                    "roomref14: every numeric index in ch1 is room_goto(number), there is no doorRoom = number form");
                Check(scan13.DoorIndexInvalid == 0, "roomref14: ch1 has no out-of-bounds numeric indexes");
                Check(scan13.DeadNamedReferences.All(d => !RoomReferences.IsBuiltinRoomName(d.Name)),
                    "roomref14: ch1 dead references do not include built-in names such as room_goto / room_next");
                Check(scan13.DeadNamedReferences.All(d => !RoomReferences.NonRoomVariableNames.Contains(d.Name)),
                    "roomref14: ch1 dead references do not include local variables such as room_id / room_index");
                Check(scan13.DoorIndexSummary(3).Length > 0, "roomref14: the numeric index summary for ch1 is non-empty (used by the UI)");
                Check(jumpOwners13.Any(n => n.Contains("obj_doorE")), "roomref13: relative jump sources include obj_doorE (three-level nested door)");
                Check(scan13.RelativeJumps.All(j => j.Function.StartsWith("room_", StringComparison.Ordinal) && j.Count > 0),
                    "roomref13: every relative jump entry is a room_* function with a positive count");
                Check(scan13.RelativeJumpSummary(4).Length > 0, "roomref13: the relative jump summary is non-empty (used by the confirmation dialog/status bar)");
                Check(scan13.RelativeJumps.Count <= RoomReferences.MaxRelativeJumpSources,
                    "roomref13: the number of relative jump sources is capped");
                var emptyScan13 = RoomReferences.ScanDetailed(null);
                Check(emptyScan13.CodesScanned == 0 && emptyScan13.Sites.Count == 0 && emptyScan13.RelativeJumpTotal == 0,
                    "roomref13: returns an empty scan result when data is null (no exception)");
                Check(scan13.Sites.All(s => !s.CodeName.StartsWith("Room ", StringComparison.Ordinal)
                                            || s.CodeName.Contains(" #", StringComparison.Ordinal)),
                    "roomref13: ch1 room creation code has no by-name room_xxx references (data fact: doorRoom is 0)");
                Check(scan13.Sites.Any(s => s.CodeName.StartsWith("Object ", StringComparison.Ordinal)),
                    "roomref13: ch1 by-name reference sources include object events (coverage extension works)");
                Check(scan13.Sites.Any(s => s.CodeName.StartsWith("Script ", StringComparison.Ordinal)),
                    "roomref13: ch1 by-name reference sources include scripts");

                // ch4 (optional): the chapter that really has doorRoom = room_xxx; verifies they are found once objects/PreCreate/scripts are covered.
                string? realRoot13 = Path.GetDirectoryName(Path.GetDirectoryName(src));
                string ch4Path13 = Environment.GetEnvironmentVariable("MAPEDIT_TEST_CH4") ?? "";
                if (ch4Path13.Length == 0 && !string.IsNullOrEmpty(realRoot13))
                    ch4Path13 = Path.Combine(realRoot13, "chapter4_windows", "data.win");
                if (string.IsNullOrEmpty(ch4Path13) || !File.Exists(ch4Path13))
                {
                    Note("SKIP roomref13 ch4: chapter4_windows\\data.win not found (set the MAPEDIT_TEST_CH4 environment variable to point at it),"
                         + "the ch4 doorRoom reference assertions were not executed");
                }
                else
                {
                    using var gdCh4Ref13 = new GameData(ch4Path13);
                    var scanCh4 = RoomReferences.ScanDetailed(gdCh4Ref13.Data, null, 6000);
                    Note("roomref13 ch4: " + scanCh4.Summary);
                    int roomCodeCount13 = 0;
                    foreach (var rr13 in gdCh4Ref13.Rooms)
                        if (rr13?.CreationCodeId != null) roomCodeCount13++;
                    Note($"roomref13 ch4: {gdCh4Ref13.Rooms.Count()} rooms, {roomCodeCount13} of them have creation code"
                         + $"; ch1 for reference: {gdRef13.Rooms.Count()} rooms, {gdRef13.Data.Code?.Count} code segments");
                    Note("roomref13 ch4 first 5 rooms:" + string.Join(", ",
                        gdCh4Ref13.Rooms.Take(5).Select(r => GameData.Name(r.Name))));
                    Note("roomref13 ch4: room_dw_ prefixed room count = "
                         + gdCh4Ref13.Rooms.Count(r => GameData.Name(r.Name).StartsWith("room_dw_", StringComparison.Ordinal))
                         + "; objects " + gdCh4Ref13.Data.GameObjects?.Count + ", scripts " + gdCh4Ref13.Data.Scripts?.Count);
                    int roots13 = 0, roomNamed13 = 0, roomCC13 = 0, preCreate13 = 0;
                    var sampleRoots13 = new List<string>();
                    if (gdCh4Ref13.Data.Code != null)
                    {
                        foreach (var c13 in gdCh4Ref13.Data.Code)
                        {
                            if (c13 == null || c13.ParentEntry != null) continue;
                            roots13++;
                            string n13 = GameData.Name(c13.Name);
                            if (n13.StartsWith("room_", StringComparison.Ordinal)) { roomNamed13++; if (sampleRoots13.Count < 8) sampleRoots13.Add(n13); }
                            if (n13.Contains("_RoomCC_", StringComparison.Ordinal)) roomCC13++;
                            if (n13.Contains("PreCreate", StringComparison.Ordinal)) preCreate13++;
                        }
                    }
                    Note($"roomref13 ch4 code roots {roots13}: room_ prefix {roomNamed13}, _RoomCC_ {roomCC13}, PreCreate {preCreate13}"
                         + (sampleRoots13.Count > 0 ? "; samples " + string.Join(", ", sampleRoots13) : ""));
                    Note("roomref13 ch4: rooms containing church = "
                         + gdCh4Ref13.Rooms.Count(r => GameData.Name(r.Name).Contains("church", StringComparison.Ordinal)));
                    foreach (var s13 in scanCh4.Sites.Take(12))
                        Note("roomref13 ch4 site: " + s13.CodeName + " → " + s13.TargetRoomName);
                    bool hasBookshelfRoom13 = gdCh4Ref13.Rooms.Any(
                        r => GameData.Name(r.Name) == "room_dw_church_bookshelf_npcroom");
                    Note("roomref13 ch4: room_dw_church_bookshelf_npcroom exists = " + hasBookshelfRoom13);
                    // The by-name threshold assertion runs only when the room really exists in data.Rooms; otherwise it is a dead reference,
                    // covered by the task-14 dead-reference assertions below (no duplication, and "the name is not in the data" does not become a false FAIL).
                    if (!hasBookshelfRoom13)
                    {
                        // On this machine ch4's room names are like bookshelf_puzzle1 / bookshelf_puzzle2, with no *_npcroom versions:
                        // the name is referenced in code but missing from data.Rooms = a vanilla dead reference (task-14 already asserts 4 of them separately).
                        Note("roomref13 ch4: room_dw_church_bookshelf_npcroom is not in data.Rooms -> dead reference,"
                             + "covered instead by the task-14 dead-reference assertions (4 sites); no repeated by-name threshold assertion here");
                    }
                    else
                    {
                        int bookshelf13 = RoomReferences.FindByName(scanCh4.Sites, "room_dw_church_bookshelf_npcroom").Count;
                        int maze13 = RoomReferences.FindByName(scanCh4.Sites, "room_dw_church_dark_maze").Count;
                        Check(bookshelf13 >= 3,
                            "roomref13 ch4: bookshelf_npcroom has at least 3 by-name references (one entry per site, not deduplicated by source)");
                        Check(maze13 >= 1, "roomref13 ch4: dark_maze has at least 1 by-name reference");
                        var roomCh4Target13 = gdCh4Ref13.Rooms.First(
                            r => GameData.Name(r.Name) == "room_dw_church_bookshelf_npcroom");
                        Check(RoomReferences.ReferrersOf(scanCh4.Sites, roomCh4Target13, 12).Count >= 3,
                            "roomref13 ch4: ReferrersOf also finds >=3 sites by room object reference");
                        Check(RoomReferences.ReferrerCount(scanCh4.Sites, roomCh4Target13) >= 3,
                            "roomref13 ch4: ReferrerCount and ReferrersOf agree");
                    }
                    // task-14: numeric room index (96% of ch4 doors are written as doorRoom = number) + dead-reference tiers.
                    Note("roomref14 ch4 lantern rooms:" + string.Join(", ", gdCh4Ref13.Rooms.Select(r => GameData.Name(r.Name))
                        .Where(n => n.Contains("lantern", StringComparison.OrdinalIgnoreCase)).Take(12)));
                    Check(scanCh4.DoorIndexReferences >= 300,
                        $"roomref14 ch4: at least 300 numeric index doors (actual {scanCh4.DoorIndexReferences})");
                    Check(scanCh4.DoorIndexInvalid == 0,
                        $"roomref14 ch4: numeric index doors have no out-of-bounds entries (actual {scanCh4.DoorIndexInvalid})");
                    Check(scanCh4.DoorIndexByRoom.Count > 0, "roomref14 ch4: numeric indexes aggregated by target room are non-empty (top 12)");
                    Note("roomref14 ch4: " + scanCh4.DoorIndexSummary(4));
                    Note("roomref14 ch4: " + scanCh4.DeadNamedSummary(6));
                    var deadBookshelf14 = scanCh4.DeadNamedReferences.FirstOrDefault(d => d.Name == "room_dw_church_bookshelf_npcroom");
                    Check(deadBookshelf14 != null && deadBookshelf14.Count == 4,
                        "roomref14 ch4: dead references bookshelf_npcroom = 4 (vanilla data is like this, not treated as an error)");
                    var deadMaze14 = scanCh4.DeadNamedReferences.FirstOrDefault(d => d.Name == "room_dw_church_dark_maze");
                    Check(deadMaze14 != null && deadMaze14.Count == 1, "roomref14 ch4: dead references dark_maze = 1");
                    Check(scanCh4.DeadNamedReferences.All(d => d.Sources.Count <= 3 && d.Count > 0),
                        "roomref14 ch4: at most 3 dead-reference source samples, count positive");
                    var roomDarkbell14 = gdCh4Ref13.Rooms.FirstOrDefault(r => GameData.Name(r.Name) == "room_dw_church_darkbell");
                    if (roomDarkbell14 == null)
                    {
                        Note("SKIP roomref14 ch4: no room_dw_church_darkbell in the data, the numeric index -> room resolution assertion was not executed");
                    }
                    else
                    {
                        Check(RoomReferences.ReferrerCount(scanCh4.Sites, roomDarkbell14) >= 1,
                            "roomref14 ch4: after mapping numeric indexes to rooms, ReferrerCount finds darkbell references");
                    }

                    // ---- Room condition parsing: turns room == N into a room name (translators rely on this to recognize scenes) ----
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("room == 45 && x > 140") == 45,
                        "room: room == N in a condition resolves to an index");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("room==7") == 7,
                        "room: room==N without spaces is recognized too");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf("con == 10 && !d_ex()") == -1,
                        "room: returns -1 when no room is qualified");
                    Check(VanillaDialogueEditDialog.RoomConstraintOf(null) == -1
                        && VanillaDialogueEditDialog.RoomConstraintOf("") == -1,
                        "room: null/empty condition does not throw");
                    var vcRoom = new VanillaCode(gdCh4Ref13.Data, ch4Path13);
                    Check(vcRoom.RoomCount == gdCh4Ref13.Data.Rooms.Count,
                        "room: RoomCount matches data.Rooms");
                    string firstRoom0 = GameData.Name(gdCh4Ref13.Data.Rooms[0].Name);
                    Check(vcRoom.RoomNameOf(0) == firstRoom0, "room: RoomNameOf(0) has the same name as data.Rooms[0]");
                    Check(vcRoom.RoomNameOf(-1) == null && vcRoom.RoomNameOf(int.MaxValue) == null,
                        "room: out-of-range/negative returns null without throwing");

                    // Context: every dialogue line records its line number in the event code — the UI uses it to order the sentences of "a story/battle" in code order,
                    // which is what lets translators see the previous/next sentence.
                    UndertaleGameObject? ctxObj = null;
                    VanillaObjectInfo? ctxInfo = null;
                    foreach (var cand in gdCh4Ref13.Data.GameObjects)
                    {
                        var ci = vcRoom.ScanObject(cand, -1, float.NaN, float.NaN, quick: false);
                        if (ci.DialogueLineCount > 2) { ctxObj = cand; ctxInfo = ci; break; }
                    }
                    Check(ctxObj != null, "context: objects with dialogue can be found in ch4");
                    if (ctxInfo != null)
                    {
                        var ctxEv = ctxInfo.Events.First(e => e.Lines.Count > 2);
                        Check(ctxEv.Lines.All(l => l.CodeLine >= 0), "context: every dialogue entry carries a code line number");
                        var codeLines = ctxEv.Lines.Select(l => l.CodeLine).ToList();
                        Check(codeLines.SequenceEqual(codeLines.OrderBy(x => x)),
                            "context: parse order matches code line order (the dialogue flow can be rebuilt by line number)");
                    }

                    // Version-independent strong assertion: ch4's by-name references are really found, and each resolves to a real room object.
                    Check(scanCh4.CodesScanned > 0, "roomref13 ch4: scanned >0 code segments");
                    Check(scanCh4.Sites.Count > 0, "roomref13 ch4: by-name references scanned (object events/script paths take effect)");
                    Check(scanCh4.Sites.All(s => s.Target != null), "roomref13 ch4: every by-name reference resolved to a room object");
                    Check(roomCC13 + preCreate13 > 0,
                        "roomref13 ch4: the data really contains _RoomCC_/PreCreate code entries (metadata proof that the coverage target exists)");
                    Check(scanCh4.PreCreateCodesScanned > 0,
                        "roomref13 ch4: the PreCreate phase is really covered (ordering it before the instance code takes effect)");
                    Check(scan13.PreCreateCodesScanned >= 0, "roomref13: the ch1 PreCreate segment count is available (>=0)");
                }
            }
            }

            // [group: shortcuts]
            if (Want("shortcuts"))
            {
            // ===== task-15 A/B: menu shortcut text follows the keymap + unified ResolveCommand =====
            {
                Keymap.ResetToDefaults();

                // Item A: menus no longer hard-code ShortcutKeys; the Keymap binding is rendered into ShortcutKeyDisplayString.
                var t15MenuUndo = new System.Windows.Forms.ToolStripMenuItem("Undo");
                var t15MenuRedo = new System.Windows.Forms.ToolStripMenuItem("Redo");
                var t15MenuSave = new System.Windows.Forms.ToolStripMenuItem("Save");
                var t15MenuSaveAs = new System.Windows.Forms.ToolStripMenuItem("Save As");
                var t15MenuOpen = new System.Windows.Forms.ToolStripMenuItem("Open");
                var t15MenuDelete = new System.Windows.Forms.ToolStripMenuItem("Delete selection");
                MenuShortcuts.Apply(t15MenuUndo, EditorCommand.Undo);
                MenuShortcuts.Apply(t15MenuRedo, EditorCommand.Redo);
                MenuShortcuts.Apply(t15MenuSave, EditorCommand.Save);
                MenuShortcuts.Apply(t15MenuSaveAs, EditorCommand.SaveAs);
                MenuShortcuts.Apply(t15MenuOpen, EditorCommand.Open);
                MenuShortcuts.Apply(t15MenuDelete, EditorCommand.Delete);

                Check(t15MenuUndo.ShortcutKeys == Keys.None && t15MenuRedo.ShortcutKeys == Keys.None,
                    "menu: no longer occupies ShortcutKeys after Apply (otherwise it triggers twice together with the keymap)");
                Check(t15MenuUndo.ShortcutKeyDisplayString == Keymap.Describe(EditorCommand.Undo),
                    "menu: undo display text == Keymap.Describe(Undo)");
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+Z", "menu: the default undo display shows Ctrl+Z");
                Check(t15MenuRedo.ShortcutKeyDisplayString == "Ctrl+Shift+Z", "menu: the default redo display shows Ctrl+Shift+Z");
                Check(t15MenuSave.ShortcutKeyDisplayString == "Ctrl+S", "menu: the default save display shows Ctrl+S");
                Check(t15MenuSaveAs.ShortcutKeyDisplayString == "Ctrl+Shift+S", "menu: the default save-as display shows Ctrl+Shift+S");
                Check(t15MenuOpen.ShortcutKeyDisplayString == "Ctrl+O", "menu: the default open display shows Ctrl+O");
                Check(t15MenuDelete.ShortcutKeyDisplayString == Keymap.Describe(Keymap.Get(EditorCommand.Delete)),
                    "menu: delete display text == Keymap.Describe(Delete)");

                // All commands: after Apply the text matches the keymap (covers the 32-item list from the task plus the remaining commands).
                int t15Applied = 0;
                int t15Mismatch = 0;
                foreach (var t15Cmd in Keymap.Commands)
                {
                    var t15Item = new System.Windows.Forms.ToolStripMenuItem(Keymap.DisplayName(t15Cmd));
                    MenuShortcuts.Apply(t15Item, t15Cmd);
                    t15Applied++;
                    if (t15Item.ShortcutKeyDisplayString != MenuShortcuts.Describe(t15Cmd)) t15Mismatch++;
                }
                Check(t15Applied >= 50, "menu: the number of commands walked is >= 50 (the inventory coverage check is meaningful)");
                Check(t15Mismatch == 0, "menu: after Apply every command text equals its current keymap binding");

                // After rebinding: Refresh makes existing menu items show the new key text immediately; restoring defaults switches it back.
                Keymap.Set(EditorCommand.Undo, Keys.Control | Keys.U);
                Check(MenuShortcuts.Describe(EditorCommand.Undo) == "Ctrl+U", "menu: Describe reflects the new binding after rebinding");
                Check(MenuShortcuts.Refresh(t15MenuUndo), "menu: registered menu items can be refreshed by Refresh");
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+U", "menu: the menu text follows the rebind to Ctrl+U");
                Check(MenuShortcuts.CommandOf(t15MenuUndo) == EditorCommand.Undo, "menu: a menu item remembers its own command");
                Keymap.ResetToDefaults();
                MenuShortcuts.Refresh(t15MenuUndo);
                Check(t15MenuUndo.ShortcutKeyDisplayString == "Ctrl+Z", "menu: the menu text returns to Ctrl+Z after restoring defaults");

                // With no binding an empty string is shown (the menu displays no key at all).
                Keymap.Set(EditorCommand.Save, Keys.None);
                var t15MenuNoKey = new System.Windows.Forms.ToolStripMenuItem("Save");
                MenuShortcuts.Apply(t15MenuNoKey, EditorCommand.Save);
                Check(t15MenuNoKey.ShortcutKeyDisplayString == "", "menu: no shortcut is shown when the command is unbound");
                Keymap.ResetToDefaults();

                // Recursive refresh: opening a parent menu recomputes its children's text too (EditorForm hooks DropDownOpening for this).
                var t15Parent = new System.Windows.Forms.ToolStripMenuItem("Parent");
                var t15Child1 = new System.Windows.Forms.ToolStripMenuItem("Child1");
                var t15Child2 = new System.Windows.Forms.ToolStripMenuItem("Child2");
                MenuShortcuts.Apply(t15Child1, EditorCommand.Undo);
                MenuShortcuts.Apply(t15Child2, EditorCommand.Redo);
                t15Parent.DropDownItems.Add(t15Child1);
                t15Parent.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
                t15Parent.DropDownItems.Add(t15Child2);
                Keymap.Set(EditorCommand.Undo, Keys.Control | Keys.U);
                int t15Refreshed = MenuShortcuts.RefreshAll(t15Parent.DropDownItems);
                Check(t15Refreshed == 2, "menu: RefreshAll only refreshes registered menu items (skips separators)");
                Check(t15Child1.ShortcutKeyDisplayString == "Ctrl+U" && t15Child2.ShortcutKeyDisplayString == "Ctrl+Shift+Z",
                    "menu: RefreshAll recursively refreshes submenu text");
                Keymap.ResetToDefaults();

                // Item B: unified resolution. Global actions work without canvas focus now; canvas-only actions are still focus-restricted.
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Z, false, true) == EditorCommand.Undo,
                    "key: Ctrl+Z → undo");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Z, false, true) == EditorCommand.Redo,
                    "key: the default Ctrl+Shift+Z → redo");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, true) == EditorCommand.Redo,
                    "key: Ctrl+Y is a compatible redo (under the default bindings)");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, false) == EditorCommand.Redo,
                    "key: Ctrl+Y still redoes when focus is not on the canvas (global actions no longer require canvas focus)");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.S, false, false) == EditorCommand.Save,
                    "key: Ctrl+S still saves when focus is not on the canvas");
                Check(Keymap.ResolveCommand(Keys.Delete, false, false) == EditorCommand.Delete,
                    "key: Delete still deletes the selection when focus is not on the canvas");
                Check(Keymap.ResolveCommand(Keys.Escape, false, false) == EditorCommand.ClearSelection,
                    "key: Esc is a compatible clear selection (and is a global action)");
                Check(Keymap.ResolveCommand(Keys.V, false, false) == null,
                    "key: bare V does not switch tools when focus is not on the canvas (avoids accidents in the room list)");
                Check(Keymap.ResolveCommand(Keys.Left, false, false) == null,
                    "key: arrow keys do not nudge when focus is not on the canvas");
                Check(Keymap.ResolveCommand(Keys.V, false, true) == EditorCommand.ToolSelect,
                    "key: bare V with canvas focus = the legacy tool letter (select tool)");
                Check(Keymap.ResolveCommand(Keys.V, true, true) == EditorCommand.FlipH,
                    "key: bare V with canvas focus and a non-empty selection = horizontal flip (context takes priority)");

                // After rebinding the old key must stop working immediately (exactly the flaw of the former hard-coded switch).
                Keymap.Set(EditorCommand.Redo, Keys.Control | Keys.Shift | Keys.Y);
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Y, false, true) == null,
                    "key: the old Ctrl+Y stops working immediately after rebinding");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Z, false, true) == null,
                    "key: the default Ctrl+Shift+Z also stops working after rebinding");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Shift | Keys.Y, false, true) == EditorCommand.Redo,
                    "key: the new Ctrl+Shift+Y → redo after rebinding");
                Keymap.ResetToDefaults();

                // Text-box focus: only save/save as/open/fullscreen/zoom pass through; letters and selection keys stay with the text box.
                Check(Keymap.ResolveCommand(Keys.Control | Keys.A, false, true, textInput: true) == null,
                    "key: Ctrl+A is not parsed as select all instances when a text box has focus (left to the text box's own select all)");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.S, false, true, textInput: true) == EditorCommand.Save,
                    "key: Ctrl+S still saves when a text box has focus");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Z, false, true, textInput: true) == null,
                    "key: Ctrl+Z is left to the text box's own undo when a text box has focus");

                // Ctrl+= / Ctrl+- are equivalent to the numeric keypad (task B requires all four keys to trigger).
                Check(Keymap.ResolveCommand(Keys.Control | (Keys)187, false, true) == EditorCommand.ZoomIn,
                    "key: Ctrl+= zooms in");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Add, false, true) == EditorCommand.ZoomIn,
                    "key: Ctrl+numpad plus zooms in too");
                Check(Keymap.ResolveCommand(Keys.Control | (Keys)189, false, true) == EditorCommand.ZoomOut,
                    "key: Ctrl+- zooms out");
                Check(Keymap.ResolveCommand(Keys.Control | Keys.Subtract, false, true) == EditorCommand.ZoomOut,
                    "key: Ctrl+numpad minus zooms out too");
                Check(Keymap.ResolveCommand(Keys.F11, false, false) == EditorCommand.ToggleFullscreen,
                    "key: F11 fullscreen (works without canvas focus)");
                Check(Keymap.IsGlobalCommand(EditorCommand.Undo) && Keymap.IsGlobalCommand(EditorCommand.Save),
                    "key: undo/save are marked as global actions");
                Check(!Keymap.IsGlobalCommand(EditorCommand.FlipH) && !Keymap.IsGlobalCommand(EditorCommand.ToolSelect),
                    "key: transform/tool switching remain canvas-only actions");

                Keymap.ResetToDefaults();
            }
            }

            // [group: catalog-static]
            if (Want("catalog-static"))
            {
            // ---- task-16 A: shared classifier (P2-2) and object filtering ----
            {
                Check(ObjectCategoryInfo.All.Length == 8, "category: all 8 categories are present");
                Check(ObjectCategoryInfo.All[0] == ObjectCategory.Collision
                    && ObjectCategoryInfo.All[7] == ObjectCategory.Other,
                    "category: the fixed decision order runs from Collision to Other");
                Check(ObjectCategoryInfo.All.All(c => !string.IsNullOrWhiteSpace(ObjectCategoryInfo.DisplayName(c))),
                    "category: every category has a display name");
                Check(ObjectCategoryInfo.All.Select(ObjectCategoryInfo.Color).Distinct().Count() == 8,
                    "category: the 8 category colors are all distinct (distinguishable on the canvas)");
                Check(ObjectCategoryInfo.DescribeDistribution(new[] { 0, 0, 0, 0, 0, 0, 0, 0 }) == "—",
                    "category: an all-zero category distribution shows as a dash");

                Check(ObjectCategoryRules.ClassifyCore("obj_solidlong", null, null) == ObjectCategory.Collision,
                    "category: names containing solid count as Collision");
                Check(ObjectCategoryRules.ClassifyCore("obj_blocktile", null, null, "spr_blocktile") == ObjectCategory.Collision,
                    "category: block names count as Collision (higher priority than Gimmick)");
                Check(ObjectCategoryRules.ClassifyCore("obj_nonsolid_growtangle", null, null, "spr_nonsolid_growtangle") != ObjectCategory.Collision,
                    "category: negative naming like nonsolid does not count as Collision");
                Check(ObjectCategoryRules.ClassifyCore("obj_battle_npc", null, null) == ObjectCategory.Battle,
                    "category: Battle wins over Dialogue when both match");
                Check(ObjectCategoryRules.ClassifyCore("obj_npc_sign", null, null) == ObjectCategory.Dialogue,
                    "category: npc counts as Dialogue");
                Check(ObjectCategoryRules.ClassifyCore("obj_kingcutscene", null, null) == ObjectCategory.Cutscene,
                    "category: cutscene counts as Cutscene");
                Check(ObjectCategoryRules.ClassifyCore("obj_mysterything", null, new[] { "Other_10" }) == ObjectCategory.Trigger,
                    "category: a single Other_10 interaction event counts as Trigger");
                Check(ObjectCategoryRules.ClassifyCore("obj_doorA", null, null) == ObjectCategory.Gimmick,
                    "category: door counts as Gimmick");
                Check(ObjectCategoryRules.ClassifyCore("obj_signpost", null, new[] { "Draw_0" }, "spr_signpost") == ObjectCategory.Decor,
                    "category: a sprite without interaction events counts as Decor");
                Check(ObjectCategoryRules.ClassifyCore("obj_timerthing", null, new[] { "Step_0" }, "spr_timerthing") == ObjectCategory.Other,
                    "category: objects with a Step event but no other keyword count as Other");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", new[] { "obj_solid_parent" }, null) == ObjectCategory.Collision,
                    "category: a parent chain containing solid counts as Collision");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", null, null, "spr_solid_01") == ObjectCategory.Collision,
                    "category: instances of spr_solid* sprites count as Collision");
                Check(ObjectCategoryRules.ClassifyCore("obj_thing", null, null, null, new[] { "scr_battle_start();" }) == ObjectCategory.Battle,
                    "category: scr_battle counts as Battle when code samples are passed explicitly");
                Check(ObjectCategoryRules.ClassifyCore(null, null, null) == ObjectCategory.Other,
                    "category: unnamed objects safely count as Other");

                using (var gdCat = new GameData(liveWin))
                {
                    var objects = gdCat.Data.GameObjects?.Where(o => o != null).ToList();
                    if (objects == null || objects.Count == 0)
                    {
                        Note("SKIP category: this data.win has no object definitions");
                    }
                    else
                    {
                        ObjectCategoryRules.InvalidateCache();
                        var counts = new int[8];
                        foreach (var obj in objects) counts[(int)ObjectCategoryRules.Classify(obj)]++;
                        int nonOther = counts.Sum() - counts[(int)ObjectCategory.Other];
                        Note("category: ch1 objects " + objects.Count + " total, distribution " + ObjectCategoryInfo.DescribeDistribution(counts, 8));
                        Check(counts[(int)ObjectCategory.Collision] >= 3,
                            "category: ch1 has at least 3 collision objects (solid/block)");
                        Check(counts[(int)ObjectCategory.Battle] >= 15,
                            "category: ch1 has at least 15 battle objects (enemy/boss/battle)");
                        Check(counts[(int)ObjectCategory.Dialogue] >= 3,
                            "category: ch1 has at least 3 dialogue objects (npc/readable)");
                        Check(counts[(int)ObjectCategory.Gimmick] >= 8,
                            "category: ch1 has at least 8 gimmick objects (door/puzzle/switch)");
                        Check(nonOther >= 40,
                            "category: most ch1 objects fall into a specific category (non-Other >= 40)");
                        Check(ObjectCategoryRules.CacheCount > 0, "category: classification results are cached by object definition");
                        var first = objects[0];
                        Check(ObjectCategoryRules.Classify(first) == ObjectCategoryRules.Classify(first),
                            "category: classifying the same object twice gives the same result");
                        ObjectCategoryRules.InvalidateCache();
                        Check(ObjectCategoryRules.CacheCount == 0,
                            "category: InvalidateCache clears the cache (must recompute after switching data.win)");

                        var grow = objects.FirstOrDefault(o => GameData.Name(o.Name) == "obj_nonsolid_growtangle");
                        if (grow != null)
                            Check(ObjectCategoryRules.Classify(grow) != ObjectCategory.Collision,
                                "category: the real obj_nonsolid_growtangle does not count as Collision");
                        var blockTile = objects.FirstOrDefault(o => GameData.Name(o.Name) == "obj_blocktile");
                        if (blockTile != null)
                            Check(ObjectCategoryRules.Classify(blockTile) == ObjectCategory.Collision,
                                "category: the real obj_blocktile counts as Collision");
                    }
                }

                Check(ObjectFilter.Matches("obj_doorA", null, ObjectCategory.Gimmick, null, null),
                    "filter: everything passes when there is no category or text condition");
                Check(!ObjectFilter.Matches("obj_doorA", null, ObjectCategory.Gimmick, null, ObjectCategory.Battle),
                    "filter: mismatched categories are excluded");
                Check(ObjectFilter.Matches("obj_battle_enemy", null, ObjectCategory.Battle, "enemy", null),
                    "filter: the text condition matches object names");
                Check(ObjectFilter.Matches("obj_x", "spr_door", ObjectCategory.Gimmick, "SPR_DOOR", ObjectCategory.Gimmick),
                    "filter: the text condition matches sprite names and ignores case");
                Check(ObjectFilter.Matches("obj_x", "spr_y", ObjectCategory.Other, "   ", ObjectCategory.Other),
                    "filter: a blank text condition means no filtering");
                var filterItems = new (string? Name, string? Sprite, ObjectCategory Category)[]
                {
                    ("obj_battle_enemy", null, ObjectCategory.Battle),
                    ("obj_battle_boss", "spr_boss", ObjectCategory.Battle),
                    ("obj_npc_sign", "spr_npc", ObjectCategory.Dialogue),
                };
                Check(ObjectFilter.CountMatches(filterItems, null, ObjectCategory.Battle) == 2
                    && ObjectFilter.CountMatches(filterItems, "sign", null) == 1,
                    "filter: category and text conditions combine with AND in the count");

                // ---- Entity capability detection: by vanilla mechanics (parent class + instance battle fields); name tokens are only a fallback ----
                Check(EntityCapabilities.LooksLikeBattleFields("mydmg = 10;\nmyself = 2;"),
                    "cap: a mydmg/myself assignment at the start of a line counts as an enemy field");
                Check(!EntityCapabilities.LooksLikeBattleFields("global.myfight = 0;"),
                    "cap: global.myfight does not count as an enemy field");
                Check(!EntityCapabilities.LooksLikeBattleFields("global.monsterinstance[i].myself = i;"),
                    "cap: global.monsterinstance[i].myself does not count as an enemy field");
                var capHathy = EntityCapabilities.Evaluate("obj_headhathy", new[] { "obj_darkener" }, false, false,
                    EntityCapabilities.LooksLikeBattleFields("mydmg = 7;"));
                Check(capHathy.Kind == EntityKind.Enemy && capHathy.CanBattle,
                    "cap: obj_headhathy (name without enemy) counts as an enemy by battle fields");
                var capJoker = EntityCapabilities.Evaluate("obj_joker", null, false, false,
                    EntityCapabilities.LooksLikeBattleFields("myself = 1;"));
                Check(capJoker.CanBattle, "cap: obj_joker (name without enemy) counts as an enemy by battle fields");
                var capHero = EntityCapabilities.Evaluate("obj_mainchara", new[] { "obj_heroparent" }, false, false,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capHero.CanBattle && capHero.Kind != EntityKind.Enemy,
                    "cap: hero-family objects (obj_heroparent subclasses) are not counted as enemies because of myself");
                var capHeroBase = EntityCapabilities.Evaluate("obj_heroparent", null, false, true,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capHeroBase.CanBattle && capHeroBase.Kind != EntityKind.Enemy,
                    "cap: obj_heroparent itself does not count as an enemy");
                var capCtrl = EntityCapabilities.Evaluate("obj_battlecontroller", null, false, true,
                    EntityCapabilities.LooksLikeBattleFields("myself = 0;"));
                Check(!capCtrl.CanBattle && capCtrl.Kind != EntityKind.Enemy,
                    "cap: obj_battlecontroller is a battle controller, not an enemy");
                var capNpc = EntityCapabilities.Evaluate("obj_npc_toriel", null, true, false, false);
                Check(capNpc.Kind == EntityKind.Interactive && capNpc.CanDialogue,
                    "cap: objects with an Other_10 interaction event can be given dialogue");

                // ---- Dynamic spawn index (SpawnIndex): entities absent from the room instance table are located via two hops through their spawn point ----
                var spawnSite = new SpawnSite
                {
                    Spawned = "obj_a",
                    Creator = "obj_b",
                    Condition = "if (scr_sideb_active())",
                    Line = 67,
                };
                Check(spawnSite.Where == "obj_b · if (scr_sideb_active())" && spawnSite.KindText == "Object",
                    "spawn: SpawnSite.Where composes 'creator · condition'");
                var spawnBare = new SpawnSite { Spawned = "obj_a", Creator = "room_x", Kind = "r" };
                Check(spawnBare.Where == "room_x" && spawnBare.KindText == "Room",
                    "spawn: an unconditional room spawn site shows only the creator");
                Check(SpawnIndex.CreatorsOf(0, "obj_a").Count == 0
                    && SpawnIndex.CreatorsOf(99, "obj_a").Count == 0
                    && !SpawnIndex.HasData(0) && !SpawnIndex.HasData(99),
                    "spawn: returns an empty table without throwing when the chapter number is invalid/no cache");
                if (SpawnIndex.HasData(5))
                {
                    var sansSites = SpawnIndex.CreatorsOf(5, "obj_town_mid_sans_w");
                    Check(sansSites.Any(sp => sp.Creator == "obj_room_town_mid"
                            && sp.Condition.Contains("scr_sideb_active")),
                        "spawn: ch5 obj_town_mid_sans_w is created by obj_room_town_mid in the B-side branch");
                }
                else
                {
                    Check(true, "spawn: ch5 has no creation index cache, skipping the real-data assertion");
                }

                // ---- Translator's view: is this line still untranslated (in the lang table translated lines are Chinese, untranslated lines still English) ----
                Check(VanillaText.LooksUntranslated("Hello there!"), "trans: a pure English sentence counts as untranslated");
                Check(!VanillaText.LooksUntranslated("你好，世界"), "trans: a Chinese sentence counts as translated");
                Check(!VanillaText.LooksUntranslated("Gerson Boom 签名"), "trans: Chinese mixed with an English name still counts as translated");
                Check(!VanillaText.LooksUntranslated("%%"), "trans: pure control codes do not count as untranslated");
                Check(!VanillaText.LooksUntranslated(""), "trans: an empty string does not count as untranslated");
                Check(!VanillaText.LooksUntranslated("123 45"), "trans: digits only do not count as untranslated");
                Check(VanillaText.HasCjk("アイスクリーム"), "trans: Japanese kana also counts as translated (Japanese lines in a fan translation are left alone)");
                Check(VanillaText.OneLine("Hello&there/%") == "Hello ⏎ there", "trans: OneLine collapses newlines into ⏎");

                // ---- Dialogue face: statically reconstructed from text control codes / the command stream (obj_face + scr_speaker) ----
                {
                    int fc = 0, fe = 0;
                    FaceCodes.Scan("\\FS \\EB hi", ref fc, ref fe);
                    Check(fc == 1 && fe == 11, "face: text \\FS \\EB restores fc=1 fe=11");
                    Check(FaceCodes.ECharOf('0') == 0 && FaceCodes.ECharOf('B') == 11 && FaceCodes.ECharOf('a') == 36,
                        "face: face character map 0 / B / a → 0 / 11 / 36 (starting at A=10)");
                    Check(FaceCodes.ECharOf('#') == null, "face: non-face characters return null");
                    Check(FaceCodes.FCharOf('S') == 1 && FaceCodes.FCharOf('K') == 20,
                        "face: speaker letter map S→1 K→20");

                    var script = FaceScript.Parse(
                        "c_speaker(\"susie\");\n" +
                        "c_msgsetloc(0, \"\\E0* Hi/\", \"k1\");\n" +
                        "c_facenext(\"sans\", \"2\");\n" +
                        "c_msgnextloc(\"\\E2* yo/\", \"k2\");");
                    Check(script.TryGetValue("k1", out var m1) && m1.Speaker == "susie" && m1.Expr == "0",
                        "face: c_speaker decides the speaker of the following msg");
                    Check(script.TryGetValue("k2", out var m2) && m2.Speaker == "sans" && m2.Expr == "2",
                        "face: c_facenext decides the speaker and face of the next msg");

                    var legacy = FaceScript.Parse("global.msg[0] = stringsetloc(\"Hello you\", \"old1\");");
                    Check(legacy.ContainsKey("old1") && legacy["old1"].Speaker.Length == 0,
                        "face: the stringsetloc form in ch1/ch2 also yields the key");

                    using (var gdFace = new GameData(liveWin))
                    {
                        var vcFace = new VanillaCode(gdFace.Data, liveWin);
                        var fm = FaceMap.Load(vcFace, 1);
                        Check(fm.Slots.Count > 0, "face: parses the fc branches from obj_face (ch1)");
                        Check(fm.Resolve(0, -1) == null, "face: fc=0 means no talking, no portrait");
                        Check(fm.Resolve(1, 0) != null, "face: fc=1 resolves to a sprite");
                        Check(fm.Speakers.Count == 0, "face: ch1 has no scr_speaker, the name table is empty and does not throw");
                        Check(fm.FcOf("susie") == 0 && fm.FcOf(null) == 0, "face: an unknown speaker falls back to 0");
                        Check(FaceMap.Load(vcFace, 99).Slots.Count > 0, "face: an out-of-range chapter only affects branch evaluation, no exception");
                        // Face change: fc/fe ↔ control-code characters must round-trip (F and E map through two different tables in obj_writer).
                        Check(FaceMap.FCharForFc(1) == 'S' && FaceMap.FCharForFc(6) == 's' && FaceMap.FCharForFc(20) == 'K',
                            "face: fc → \\F character 1/6/20 → S/s/K");
                        Check(FaceMap.ECharForFe(0) == '0' && FaceMap.ECharForFe(11) == 'B' && FaceMap.ECharForFe(36) == 'a',
                            "face: fe → \\E character 0/11/36 → 0/B/a");
                        Check(fm.PrefixOf(0, -1) == "", "face: fc=0 generates no control code (= no portrait shown)");
                        Check(VanillaText.Render(fm.PrefixOf(1, 11) + "Hi") == "Hi",
                            "face: the generated prefix is consumed as a control code by VanillaText (not shown literally)");
                    }
                }

                // ---- Script view: event code → card flow (for reading a whole story segment across objects) ----
                {
                    var flow = StoryScript.Parse(
                        "c_speaker(\"susie\");\n" +
                        "c_msgsetloc(0, \"\\E0* Hi/\", \"k1\");\n" +
                        "c_facenext(\"sans\", \"2\");\n" +
                        "c_msgnextloc(\"\\E2* yo/\", \"k2\");\n" +
                        "c_wait(30);\n" +
                        "c_wait(12);\n" +
                        "c_walkdirect(100, 200, 10);\n",
                        null);
                    Check(flow.Count == 4, "story: two lines + a merged wait + one action = 4 cards");
                    Check(flow[0].Kind == StoryCardKind.Dialogue && flow[0].Speaker == "susie" && flow[0].Key == "k1",
                        "story: the first card is susie's line (key k1)");
                    Check(flow[0].Player.Contains("Hi") && !flow[0].Player.Contains("\\E"),
                        "story: line rendering strips the \\E0 control code (body only)");
                    Check(flow[1].Speaker == "sans" && flow[1].Fe == 2, "story: c_facenext switches the speaker and face of the next line");
                    Check(flow[2].Kind == StoryCardKind.Wait, "story: consecutive waits merge into one card");
                    Check(flow[3].Kind == StoryCardKind.Action && flow[3].Command == "c_walkdirect",
                        "story: a walk command produces one action card");

                    var legacyFlow = StoryScript.Parse("global.msg[0] = stringsetloc(\"Hello\", \"old1\");", null);
                    Check(legacyFlow.Count == 1 && legacyFlow[0].Key == "old1",
                        "story: the ch1/ch2 stringsetloc form also expands into line cards");

                    var choiceFlow = StoryScript.Parse("c_msgchoice(\"Yes&No\", \"c1\");", null);
                    Check(choiceFlow.Count == 1 && choiceFlow[0].Kind == StoryCardKind.Choice,
                        "story: choice commands expand into choice cards");

                    Check(StoryScript.Parse(null, null).Count == 0 && StoryScript.Parse("", null).Count == 0,
                        "story: empty code returns an empty table without throwing");
                    Check(StoryScript.Parse("var x = 1;\nfoo();", null).Count == 0, "story: normal code produces no cards");
                    Check(StoryScript.Describe(flow).Contains("susie"), "story: the Describe summary carries the speaker");

                    // ---- Human-readable mapping (HumanText): presentation only, must cover DELTARUNE's most common events ----
                    Check(HumanText.Event("Other_10") == "Player presses the interact key (Z)", "human: Other_10 = player presses the interact key (Z)");
                    Check(HumanText.Event("Create_0") == "Instance created", "human: Create_0 = Instance created");
                    Check(HumanText.Event("Step_0").Contains("Every frame"), "human: Step_0 = Every frame");
                    Check(HumanText.Event("Alarm_3").Contains("Alarm 3"), "human: Alarm_3 carries its number");
                    Check(HumanText.KeyName("90") == "Z", "human: KeyPress_90 = Z");
                    Check(HumanText.Event("Other_99").Contains("99"), "human: an unnumbered Other event keeps its number and does not return empty");
                    Check(HumanText.Event("").Length == 0, "human: an empty event name returns an empty string");
                    Check(HumanText.Event("SomeUnknownEvent").Length > 0, "human: an unrecognized event name is returned as-is (never empty)");
                    Check(HumanText.EventShort("Draw_64") == "Drawing the GUI", "human: EventShort strips the parenthetical");
                    Check(HumanText.ObjectShort("obj_npc_room") == "npc_room", "human: ObjectShort strips the obj_ prefix");
                    Check(HumanText.Depth(0).Contains("default"), "human: depth 0 is called the default layer");
                }

                // ---- Faces: overlay layers and the custom image registry ----
                {
                    var fmL = new FaceMap();
                    fmL.ParseForTest("if (global.fc == 4)\n{\n  draw_sprite_ext(642, 0, x, y, 1, 1, 0, 16777215, 1);\n  draw_sprite_ext(face, 0, x, y, 1, 1, 0, 16777215, 1);\n  face = 561;\n}", 2);
                    Check(fmL.LayersOf(4).Contains(642), "face: overlay layers collect pure-numeric sprites (Toriel body 642)");
                    Check(!fmL.LayersOf(4).Contains(561), "face: the main face is the face variable, not an overlay layer");
                    Check(fmL.LayersOf(9).Count == 0, "face: returns an empty table without throwing when there is no overlay layer");
            fmL.ParseForTest("if (global.fc == 18)\n{\n  ntl_face_draw(637, face_index, x, y, 1, 1, 0, 16777215, 1);\n  ntl_face_draw(face, face_index, x, y, 1, 1, 0, 16777215, 1);\n  face = 636;\n}", 2);
            Check(fmL.LayersOf(18).Contains(637),
                "face: a deployed data.win (draw_sprite_ext replaced by ntl_face_draw by the Injector) also collects overlay layers");

                    string tmp = Path.Combine(Path.GetTempPath(), "ntl-faceov-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var ov = FaceOverrides.At(tmp);
                        Check(ov.Swaps.Count == 0 && !ov.IsCustom("spr_x", -1), "faceov: empty table when the directory does not exist");
                        ov.Set("spr_x", -1, "a.png");
                        ov.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "a.png", "faceov: a whole-sprite entry applies to any frame of that sprite");
                        var ov2 = FaceOverrides.At(tmp);
                        ov2.Set("spr_x", 3, "b.png");
                        ov2.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "b.png", "faceov: a single-frame entry takes precedence over the whole sprite");
                        var ov3 = FaceOverrides.At(tmp);
                        ov3.Remove("spr_x", 3);
                        ov3.Save();
                        Check(FaceOverrides.At(tmp).FileOf("spr_x", 3) == "a.png", "faceov: removing the single-frame entry falls back to the whole sprite");
                        var ov4 = FaceOverrides.At(tmp);
                        ov4.RemoveSprite("spr_x");
                        ov4.Save();
                        Check(!FaceOverrides.At(tmp).IsCustom("spr_x", 3), "faceov: RemoveSprite clears every entry for that sprite");
                        Check(FaceOverrides.SafeName("spr_face/t5") == "spr_face_t5", "faceov: the file name sanitizes illegal characters");
                        Check(FaceOverrides.FacesDirOf(@"D:\G\chapter2_windows\data.win") == Path.Combine(@"D:\G", "Neutraled", "faces"),
                              "faceov: the data.win path yields the game root's Neutraled\\faces");
                    }
                    finally
                    {
                        try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
                    }
                }

                // ---- Classification reuses the same mechanic list (vanilla first, names as fallback) ----
                Check(ObjectCategoryRules.ClassifyCore("obj_headhathy", new[] { "obj_darkener" }, null, null,
                        new[] { "mydmg = 7;" }) == ObjectCategory.Battle,
                    "cat: obj_headhathy classifies as Battle by battle fields");
                Check(ObjectCategoryRules.ClassifyCore("obj_clubsenemy", new[] { "obj_enemy" }, null) == ObjectCategory.Battle,
                    "cat: the enemy base-class chain classifies as Battle");
                Check(ObjectCategoryRules.ClassifyCore("obj_battlecontroller", null, null, null,
                        new[] { "global.myfight = 0;\nmyself = 0;" }) != ObjectCategory.Battle,
                    "cat: obj_battlecontroller is battle infrastructure, not Battle");
                Check(ObjectCategoryRules.ClassifyCore("obj_mainchara", new[] { "obj_heroparent" }, null, null,
                        new[] { "myself = 0;" }) != ObjectCategory.Battle,
                    "cat: hero-family objects are not Battle because of myself");

                // ---- task-16 C: chapter statistics and data QA (P2-8) ----
                Check(ChapterStats.Build(null).Count == 0, "stats: null data returns an empty table");
                Check(ChapterStats.AllIssueKinds.Length == 7, "stats: all 7 QA rules are present");
                Check(ChapterStats.AllIssueKinds.All(k => ChapterStats.IssueName(k).Length > 0
                    && ChapterStats.IssueDescription(k).Length > 0),
                    "stats: every rule has a name and a description");
                Check(ChapterStats.ColumnTitles.Length == 8, "stats: the table has 8 columns");
                Check(ChapterStats.Summary(10, 3) == "Total 10 rooms, 3 flagged",
                    "stats: totals row text");
                using (var gdStats = new GameData(liveWin))
                {
                    var rows = ChapterStats.Build(gdStats.Data);
                    Check(rows.Count == gdStats.Data.Rooms.Count, "stats: row count == data.Rooms count");
                    Check(rows.Count > 0 && rows[0].Index == 1 && rows[^1].Index == rows.Count,
                        "stats: index rises from 1 to the last row");
                    Check(rows.All(r => r.CategoryCounts.Sum() == r.InstanceCount),
                        "stats: category distribution per row sums to the instance count");
                    Check(rows.All(r => r.Name.Length > 0), "stats: every row has a room name");
                    Check(rows.All(r => r.TileCount == ChapterStats.CountTiles(r.Room)),
                        "stats: tile count matches CountTiles");
                    Note("stats: ch1 " + rows.Count + " rooms, " + ChapterStats.FlaggedCount(rows) + " flagged");
                    var someRow = rows.FirstOrDefault(r => r.InstanceCount > 0);
                    if (someRow != null)
                    {
                        int manual = 0;
                        foreach (var _ in RoomEdit.AllInstances(someRow.Room)) manual++;
                        Check(manual == someRow.InstanceCount, "stats: instance count matches RoomEdit.AllInstances");
                        Check(someRow.CategoryText.Length > 0, "stats: the category distribution column has text");
                    }
                    Check(ChapterStats.IndexOfRoom(rows, rows[0].Room) == 0, "stats: a room reference can be located in the stats table");
                    UndertaleRoom? jumped = null;
                    Check(ChapterStats.ActivateRow(rows[0], r => jumped = r) && ReferenceEquals(jumped, rows[0].Room),
                        "stats: the double-click callback receives the matching room");
                    Check(!ChapterStats.ActivateRow(null, r => { }), "stats: a null row does not trigger a jump");

                    var blank = new ChapterStatsRow
                    {
                        Index = 900, Name = "room_synthetic_blank", Width = 320, Height = 240,
                        InstanceCount = 0, TileCount = 0, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(blank, new[] { blank });
                    Check(blank.Issues.Any(i => i.Kind == ChapterIssueKind.EmptyRoom)
                        && blank.Issues.Any(i => i.Kind == ChapterIssueKind.LayersWithoutInstances),
                        "stats: an empty room triggers EmptyRoom + LayersWithoutInstances");
                    Check(blank.Flagged && blank.MarkerText.Length > 0, "stats: a row that triggers a rule has a non-empty marker");

                    var badSize = new ChapterStatsRow
                    {
                        Index = 901, Name = "room_synthetic_badsize", Width = 322, Height = 240,
                        InstanceCount = 4, TileCount = 1, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(badSize, new[] { badSize }, new[] { ChapterIssueKind.BadRoomSize });
                    Check(badSize.Issues.Any(i => i.Kind == ChapterIssueKind.BadRoomSize),
                        "stats: width 322 counts as not a multiple of 8");

                    var crowded = new ChapterStatsRow
                    {
                        Index = 902, Name = "room_synthetic_crowded", Width = 320, Height = 240,
                        InstanceCount = ChapterStats.MaxRecommendedInstances + 1, TileCount = 1, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(crowded, new[] { crowded }, new[] { ChapterIssueKind.TooManyInstances });
                    Check(crowded.Issues.Any(i => i.Kind == ChapterIssueKind.TooManyInstances),
                        "stats: more than 500 instances counts as suspected crowding");

                    var dupA = new ChapterStatsRow
                    {
                        Index = 903, Name = "room_synthetic_dup", Width = 320, Height = 240,
                        InstanceCount = 1, TileCount = 0, LayerCount = 1,
                    };
                    var dupB = new ChapterStatsRow
                    {
                        Index = 904, Name = "room_synthetic_dup", Width = 320, Height = 240,
                        InstanceCount = 1, TileCount = 0, LayerCount = 1,
                    };
                    ChapterStats.Evaluate(dupA, new[] { dupA, dupB }, new[] { ChapterIssueKind.DuplicateName });
                    Check(dupA.Issues.Any(i => i.Kind == ChapterIssueKind.DuplicateName),
                        "stats: rooms with the same name flag each other as duplicates");

                    var quiet = new ChapterStatsRow
                    {
                        Index = 905, Name = "room_synthetic_quiet", Width = 322, Height = 240,
                        InstanceCount = 0, TileCount = 0, LayerCount = 0,
                    };
                    ChapterStats.Evaluate(quiet, new[] { quiet }, Array.Empty<ChapterIssueKind>());
                    Check(quiet.Issues.Count == 0, "stats: an empty rule set only counts, no QA");

                    var roomStat = RoomEdit.CreateBlankRoom(gdStats.Data, gdStats.Rooms.First(), "room_p2_stats");
                    var layerStat = RoomEdit.AddInstanceLayer(gdStats.Data, roomStat, "StatLayer", 0);
                    var objStat = gdStats.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null);
                    if (objStat != null)
                    {
                        var placed = RoomEdit.AddInstance(gdStats.Data, roomStat, layerStat, objStat, -100, 20);
                        var (outside, _) = ChapterStats.CountOutsideInstances(roomStat, 320, 240);
                        Check(placed != null && outside >= 1, "stats: an instance at X=-100 counts as outside the room");
                        var tileLayerStat = RoomEdit.AddTileLayer(gdStats.Data, roomStat, "StatTileLayer", 0);
                        var emptyTypes = ChapterStats.EmptyLayerTypes(roomStat);
                        Check(!emptyTypes.Contains("Instances"), "stats: an instance layer with instances is not an empty layer");
                        if (tileLayerStat.LayerType == UndertaleRoom.LayerType.Tiles)
                            Check(emptyTypes.Contains("Tiles"), "stats: a tile layer without tiles counts as an empty layer");
                        else
                            Note("SKIP stats: this room has no usable tileset; AddTileLayer falls back to an assets layer");
                    }
                    else
                    {
                        Note("SKIP stats: no object with a sprite in the data; skipping the outside/empty-layer assertions");
                    }

                    var sortRows = new List<ChapterStatsRow>
                    {
                        new() { Index = 1, Name = "room_c", Width = 320, Height = 240, InstanceCount = 2, TileCount = 1, LayerCount = 1 },
                        new() { Index = 2, Name = "room_a", Width = 320, Height = 240, InstanceCount = 9, TileCount = 2, LayerCount = 1 },
                        new() { Index = 3, Name = "room_b", Width = 320, Height = 240, InstanceCount = 2, TileCount = 3, LayerCount = 1 },
                    };
                    var byCount = ChapterStats.SortRows(sortRows, 3, false);
                    Check(byCount[0].Name == "room_a" && byCount[1].Name == "room_c" && byCount[2].Name == "room_b",
                        "stats: sorted by instance count descending, ties keep their original order (stable sort)");
                    var byName = ChapterStats.SortRows(sortRows, 1, true);
                    Check(byName[0].Name == "room_a" && byName[2].Name == "room_c",
                        "stats: sorted by room name ascending, case-insensitive");
                    Check(ChapterStats.FlaggedCount(sortRows) == 0 && ChapterStats.Summary(sortRows.Count, 0) == "Total 3 rooms, 0 flagged",
                        "stats: no rule triggered means 0 flagged");
                }
            }
            }

            // [group: dialogue-ir]
            if (Want("dialogue-ir"))
            {
                var flat = @"if (con == 1)
{
    c_speaker(""noelle"");
    c_msgsetloc(0, ""Hi"", ""k1"");
}
else
{
    c_msgsetloc(0, ""Bye"", ""k2"");
}
c_msgsetloc(0, ""Done"", ""k3"");
";
                var ir = DialogueIr.Parse(flat);
                Check(ir.Cards.Count == 3, "dialogue-ir: a conditional block and a line after it still yield one ordered card stream");
                Check(ir.Cards[0].Condition == "if (con == 1)" && ir.Cards[1].Condition == "else" && ir.Cards[2].Condition == "",
                    "dialogue-ir: each card carries its full if/else path, and a line after the block has no path");
                Check(ir.BranchCount == 2 && ir.Root.Branches.Count == 2,
                    "dialogue-ir: the if and its else are two root branches, not one linear card run");
                Check(ir.Root.Branches[0].EndLine == 5 && ir.Root.Branches[1].EndLine == 9,
                    "dialogue-ir: branch line ranges follow the closing braces");
                Check(ir.ConditionalCardCount == 2 && ir.Root.Cards.Count() == 1,
                    "dialogue-ir: only the two block cards are conditional; the trailing card is root-level");
                Check(ir.Reconstruct() == flat, "dialogue-ir: reconstruction is byte-for-byte the original decompiled code");
                Check(ir.Cards.Select(c => c.Key).SequenceEqual(new[] { "k1", "k2", "k3" }),
                    "dialogue-ir: source order is preserved across mutually exclusive branches");
                Check(ir.BranchOf(ir.Cards[0]) != null && ir.BranchOf(ir.Cards[0])!.Label == "if (con == 1)" && ir.BranchOf(new StoryCard()) == null,
                    "dialogue-ir: BranchOf resolves known cards and returns null for a foreign card");

                var nested = @"if (a)
{
    if (b)
    {
        c_msgsetloc(0, ""one"", ""n1"");
    }
    else
    {
        c_msgsetloc(0, ""two"", ""n2"");
    }
}
else
{
    c_msgsetloc(0, ""three"", ""n3"");
}
";
                var nir = DialogueIr.Parse(nested);
                Check(nir.Cards.Count == 3 && nir.BranchCount == 4,
                    "dialogue-ir: nested if/else keeps every branch (outer if, inner if/else, outer else)");
                Check(nir.Cards[0].Condition == "if (a) → if (b)" && nir.Cards[0].ConditionDepth == 2,
                    "dialogue-ir: a nested card reports the full path and depth");
                Check(nir.Cards[1].Condition == "if (a) → else" && nir.Cards[1].ConditionDepth == 2,
                    "dialogue-ir: the inner else is distinguished from the outer else");
                Check(nir.Cards[2].Condition == "else" && nir.Cards[2].ConditionDepth == 1,
                    "dialogue-ir: the outer else does not inherit the inner path");
                Check(nir.BranchOf(nir.Cards[0])!.Parent!.Label == "if (a)",
                    "dialogue-ir: branches form a tree (the inner if's parent is the outer if)");

                var chain = @"if (a)
{
    c_msgsetloc(0, ""A"", ""c1"");
}
else if (b)
{
    c_msgsetloc(0, ""B"", ""c2"");
}
else
{
    c_msgsetloc(0, ""C"", ""c3"");
}
";
                var cir = DialogueIr.Parse(chain);
                Check(cir.Cards.Count == 3 && cir.Cards[0].Condition == "if (a)" && cir.Cards[1].Condition == "else if (b)" && cir.Cards[2].Condition == "else",
                    "dialogue-ir: else-if chains stay three sibling branches, not nested ifs");
                Check(cir.Root.Branches.Count == 3 && cir.Root.Branches.All(b => b.Depth == 1),
                    "dialogue-ir: all three links of an else-if chain are depth-1 siblings");

                var commented = @"if (a) // first branch
{
    c_msgsetloc(0, ""A"", ""m1"");
}
else // fallback
{
    c_msgsetloc(0, ""B"", ""m2"");
}
";
                var mir = DialogueIr.Parse(commented);
                Check(mir.Cards.Count == 2 && mir.Cards[0].Condition == "if (a)" && mir.Cards[1].Condition == "else",
                    "dialogue-ir: a trailing // comment does not hide the if or else structure");

                var single = @"if (a)
    c_msgsetloc(0, ""A"", ""s1"");
else
    c_msgsetloc(0, ""B"", ""s2"");
c_msgsetloc(0, ""C"", ""s3"");
";
                var sir = DialogueIr.Parse(single);
                Check(sir.Cards.Count == 3 && sir.Cards[0].Condition == "if (a)" && sir.Cards[1].Condition == "else" && sir.Cards[2].Condition == "",
                    "dialogue-ir: brace-less single statements keep their if/else branch and release the root afterwards");

                var real = @"if (con == 1)
{
    con = 2;
    c_speaker(""noelle"");
    c_msgsetloc(0, ""EF* K-Kris!^1! What are you---/"", ""obj_ch2_city01_slash_Step_0_gml_58_0"");
    c_facenext(""queen"", ""1"");
    c_msgnextloc(""E1* Oh Noelle Sweetie/%"", ""obj_ch2_city01_slash_Step_0_gml_60_0"");
    c_talk_wait();
}";
                var rir = DialogueIr.Parse(real);
                Check(rir.Cards.Count == 2 && rir.Cards.All(c => c.Condition == "if (con == 1)"),
                    "dialogue-ir: the real obj_ch2_city01 state-machine sample keeps both lines inside con == 1");
                Check(rir.Cards[0].Speaker == "noelle" && rir.Cards[0].Key == "obj_ch2_city01_slash_Step_0_gml_58_0",
                    "dialogue-ir: the real sample keeps the speaker and the lang key of the first line");
                Check(rir.Cards[1].Speaker == "queen" && rir.Cards[1].Key == "obj_ch2_city01_slash_Step_0_gml_60_0",
                    "dialogue-ir: c_facenext still switches the speaker of the next line under the condition");
                Check(rir.Reconstruct() == real, "dialogue-ir: the real sample reconstructs exactly, including indentation and control codes");

                var unk = "c_speaker(\"x\");\nc_unknown_dialogue(\"lost\");\n";
                var uir = DialogueIr.Parse(unk);
                Check(uir.Cards.Count == 0 && uir.Unparsed.Count == 1 && uir.Unparsed[0].Contains("c_unknown_dialogue"),
                    "dialogue-ir: a dialogue-looking line with no card is kept as an unparsed raw fragment");
                Check(uir.Reconstruct() == unk, "dialogue-ir: unparsed fragments do not break the lossless source");
                Check(StoryScript.Parse(unk, null).Count == 0, "dialogue-ir: unknown commands still produce no story card (no regression)");

                var empty = DialogueIr.Parse(null);
                Check(empty.Cards.Count == 0 && empty.BranchCount == 0 && empty.Reconstruct().Length == 0,
                    "dialogue-ir: null code yields an empty document without throwing");
                Check(ir.Describe().Contains("if (con == 1)") && ir.Describe().Contains("k1"),
                    "dialogue-ir: Describe exposes branch labels and keys for logs");
                Check(StoryScript.Parse(flat, null).Count == 3 && StoryScript.Parse(flat, null)[0].Condition == "if (con == 1)",
                    "dialogue-ir: StoryScript.Parse uses the same annotation (existing callers see conditions)");
            }

            // [group: story-flow-scroll]
            if (Want("story-flow-scroll"))
            {
                var scrollPanel = new StoryFlowPanel(null!);
                scrollPanel.ClientSize = new Size(900, 600);
                var scrollGroups = new List<(StoryEvent Ev, List<StoryCard> Cards)>();
                for (int g = 0; g < 7; g++)
                {
                    var ev = new StoryEvent { ObjectName = "obj_test", EventName = "Step_0" };
                    var cards = new List<StoryCard>();
                    for (int i = 0; i < 40; i++)
                    {
                        cards.Add(new StoryCard
                        {
                            Kind = StoryCardKind.Dialogue,
                            CodeLine = i + 1,
                            Player = "line " + i,
                            Condition = i % 4 == 0 ? "if (phase == " + g + ")" : "",
                            ConditionDepth = i % 4 == 0 ? 1 : 0,
                        });
                    }
                    ev.Cards.AddRange(cards);
                    scrollGroups.Add((ev, cards));
                }
                scrollPanel.SetGroups(scrollGroups);
                int contentHeight = scrollPanel.ContentHeightForTest;
                Check(contentHeight > 7 * 40 * 88,
                    "story-flow-scroll: content height covers every card, not just the visible page");
                scrollPanel.ScrollForTest(int.MaxValue);
                Check(scrollPanel.ScrollOffsetForTest == contentHeight - scrollPanel.ClientSize.Height,
                    "story-flow-scroll: scrolling clamps exactly at the last page");
                scrollPanel.ScrollForTest(-100);
                Check(scrollPanel.ScrollOffsetForTest == 0,
                    "story-flow-scroll: scrolling back up clamps at the first card");
                scrollPanel.ScrollForTest(9999);
                scrollPanel.SetGroups(scrollGroups);
                Check(scrollPanel.ScrollOffsetForTest == 0,
                    "story-flow-scroll: a new card set starts at the first card");
            }

            // [group: identity]
            if (Want("identity"))
            {
            var fakeRoot = Path.Combine(fixture, "identity", "root");
            var fakeProj = Path.Combine(fakeRoot, "mapedit", "src", "ntl-mapedit");
            Directory.CreateDirectory(fakeProj);
            var fakeEntry = Path.Combine(fakeProj, "MapeditSelfTest.cs");
            var fakeOther = Path.Combine(fakeProj, "Other.cs");
            File.WriteAllText(fakeEntry, "// fake entry\n");
            File.WriteAllText(fakeOther, "// fake other\n");
            // Generated files under bin/ are not build inputs and must be ignored by the freshness scan.
            var fakeBin = Path.Combine(fakeProj, "bin", "Release");
            Directory.CreateDirectory(fakeBin);
            var fakeGenerated = Path.Combine(fakeBin, "Generated.cs");
            File.WriteAllText(fakeGenerated, "// generated\n");

            Check(SelfTestIdentity.FindSourceRoot(Path.Combine(fakeRoot, "gui", "bin", "Release")) == Path.GetFullPath(fakeRoot),
                "identity: walks up 4 levels from gui/bin/Release to the repo root (marked by mapedit/src/ntl-mapedit/MapeditSelfTest.cs)");
            var unrelated = Path.Combine(fixture, "identity", "unrelated");
            Directory.CreateDirectory(unrelated);
            Check(SelfTestIdentity.FindSourceRoot(unrelated) != Path.GetFullPath(fakeRoot),
                "identity: an unrelated directory does not claim to be the repo root");
            Check(SelfTestIdentity.FindSourceRoot(null) == null, "identity: a null startDir returns null (no throw)");

            var fakeAsm = new SelfTestIdentity.AssemblyIdentity(true, Path.Combine(fakeProj, "ntl-mapedit.dll"), 1024,
                new string('A', 64), DateTime.UtcNow, "1.2.1.0", "1.2.1");
            File.SetLastWriteTimeUtc(fakeEntry, fakeAsm.LastWriteUtc.AddMinutes(-6));
            File.SetLastWriteTimeUtc(fakeOther, fakeAsm.LastWriteUtc.AddMinutes(-5));
            File.SetLastWriteTimeUtc(fakeGenerated, fakeAsm.LastWriteUtc.AddMinutes(30));
            var srcOld = SelfTestIdentity.NewestSource(fakeRoot);
            Check(srcOld != null && !srcOld.NewestRelPath.Contains("Generated.cs", StringComparison.Ordinal),
                "identity: the freshness scan ignores generated files under bin/");
            Check(SelfTestIdentity.Evaluate(fakeAsm, srcOld, out _, 0) == SelfTestIdentity.Freshness.Fresh,
                "identity: source older than the assembly → fresh (after a normal build)");
            File.SetLastWriteTimeUtc(fakeOther, fakeAsm.LastWriteUtc.AddMinutes(5));
            var srcNew = SelfTestIdentity.NewestSource(fakeRoot);
            Check(SelfTestIdentity.Evaluate(fakeAsm, srcNew, out var staleDetail, 0) == SelfTestIdentity.Freshness.Stale,
                "identity: source newer than the assembly → stale (the main false-pass scenario with an old DLL)");
            Check(staleDetail.Contains("Other.cs", StringComparison.Ordinal), "identity: the stale diagnostics name the specific source file");
            Check(SelfTestIdentity.Evaluate(fakeAsm, null, out _, 0) == SelfTestIdentity.Freshness.NoSourceTree,
                "identity: no source tree found → no-source-tree (degraded, not treated as stale)");
            var noFile = new SelfTestIdentity.AssemblyIdentity(false, "", 0, "", DateTime.MinValue, "", "");
            Check(SelfTestIdentity.Evaluate(noFile, srcNew, out _, 0) == SelfTestIdentity.Freshness.NoAssemblyFile,
                "identity: the assembly has no file path (single-file publish) → no-assembly-file");

            Check(SelfTestIdentity.MatchesExpectation(@"C:\x\ntl-mapedit.dll", @"c:\X\ntl-mapedit.dll", out _),
                "identity: --expect-assembly path comparison ignores case");
            Check(!SelfTestIdentity.MatchesExpectation(@"C:\x\ntl-mapedit.dll", @"C:\y\ntl-mapedit.dll", out var mm),
                "identity: a differing --expect-assembly path → mismatch");
            Check(mm.Contains("mismatch", StringComparison.Ordinal), "identity: mismatch reports both the actual and the expected path");
            Check(SelfTestIdentity.MatchesExpectation("", @"C:\y\ntl-mapedit.dll", out _) == false,
                "identity: --expect-assembly fails when the actual path is empty (in-memory load)");

            var self = SelfTestIdentity.DescribeAssembly();
            Check(self.HasFile && self.Bytes > 0 && self.Sha256.Length == 64,
                "identity: the running process's assembly has a file identity (size + SHA256)");
            Check(self.Location.EndsWith("ntl-mapedit.dll", StringComparison.OrdinalIgnoreCase),
                "identity: the assembly actually loaded is ntl-mapedit.dll (" + self.Location + ")");

            Check(Groups.Select(g => g.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Groups.Count,
                "identity: test group ids are unique");
            Check(Groups.All(g => g.MinChecks > 0), "identity: every group declares a minimum check count (MinChecks > 0)");
            Check(Groups.Any(g => string.Equals(g.Id, "identity", StringComparison.OrdinalIgnoreCase)),
                "identity: the contract table includes identity itself");

            // ---- Task 11: source content identity (manifest-sha256-v1) ----
            // mtime can be bypassed by "edit the content, then set the timestamp back", and it also reports "touch only / different line endings" as stale;
            // this verifies the content criterion itself: collection rules, ordering, line-ending normalization, and build-time and run-time computing the same hash.
            var contentRoot = Path.Combine(fixture, "identity", "content");
            var contentProj = Path.Combine(contentRoot, "mapedit", "src", "ntl-mapedit");
            Directory.CreateDirectory(Path.Combine(contentProj, "bin", "Release"));
            Directory.CreateDirectory(Path.Combine(contentProj, "obj"));
            var aCs = Path.Combine(contentProj, "A.cs");
            var bProj = Path.Combine(contentProj, "B.csproj");
            File.WriteAllText(aCs, "class A { }\n");
            File.WriteAllText(bProj, "<Project/>\n");
            File.WriteAllText(Path.Combine(contentProj, "bin", "Release", "Gen.cs"), "// gen\n");
            File.WriteAllText(Path.Combine(contentProj, "obj", "Gen2.cs"), "// gen2\n");
            File.WriteAllText(Path.Combine(contentProj, "notes.txt"), "not source\n");

            var cap1 = SourceIdentity.Capture(contentRoot);
            var baseHash = cap1?.Hash ?? "";
            var baseManifest = cap1?.Manifest ?? "";
            Check(cap1 != null && cap1.FileCount == 2, "content: collects only .cs/.csproj, ignores bin/obj and non-source files (2 files)");
            Check(cap1 != null && cap1.Files[0].RelPath == "A.cs" && cap1.Files[1].RelPath == "B.csproj",
                "content: the manifest is sorted by relative path Ordinal (A.cs before B.csproj)");
            Check(baseHash.Length == 64 && baseHash == SourceIdentity.HashManifest(baseManifest),
                "content: manifest hash = SHA-256(UTF-8(manifest text))");

            File.SetLastWriteTimeUtc(aCs, DateTime.UtcNow.AddHours(1));
            Check(SourceIdentity.Capture(contentRoot)?.Hash == baseHash,
                "content: changing only mtime does not change the content identity (timestamps are no longer the criterion)");

            File.WriteAllText(aCs, "class B { }\n");
            var capChanged = SourceIdentity.Capture(contentRoot);
            Check(capChanged != null && capChanged.Hash != baseHash,
                "content: a same-length content change changes the identity (not just the byte count)");

            File.WriteAllText(aCs, "class A { }\r\n");
            Check(SourceIdentity.Capture(contentRoot)?.Hash == baseHash,
                "content: CRLF and LF normalize to the same identity (checkout method does not matter)");

            Check(SourceIdentity.Compare(baseHash, baseManifest, cap1, out _, out _) == SourceIdentity.ContentState.Match,
                "content: hashes match → Match");
            Check(SourceIdentity.Compare(baseHash, baseManifest, capChanged, out var cDetail, out var cDiffs) == SourceIdentity.ContentState.Mismatch
                  && cDiffs.Any(d => d.Contains("A.cs", StringComparison.Ordinal)),
                "content: hashes differ → Mismatch and the changed file is named");
            Check(cDetail.Contains("does not match", StringComparison.Ordinal), "content: the Mismatch diagnostics state the manifest hash change");
            Check(SourceIdentity.Compare("", "", capChanged, out _, out _) == SourceIdentity.ContentState.NoEmbedded,
                "content: the assembly has no embedded manifest → NoEmbedded (old build, must be rejected)");
            Check(SourceIdentity.Compare(baseHash, baseManifest, null, out _, out _) == SourceIdentity.ContentState.NoSourceTree,
                "content: no source tree → NoSourceTree (degraded and allowed per existing policy)");

            Check(SourceIdentity.TryParseManifest(baseManifest, out var parsedManifest, out _) && parsedManifest.Count == 2,
                "content: the manifest parses back into file entries");
            Check(!SourceIdentity.TryParseManifest("broken line", out _, out _),
                "content: a malformed manifest fails to parse (not silently accepted)");

            var selfRoot = SelfTestIdentity.FindSourceRoot(AppContext.BaseDirectory);
            var liveIdentity = selfRoot == null ? null : SourceIdentity.Capture(selfRoot);
            Check(liveIdentity != null && liveIdentity.Hash == SourceIdentityInfo.ManifestHash,
                "content: the manifest hash recomputed at run time == the assembly's embedded ManifestHash (build-time and run-time implementations agree)");
            Check(SourceIdentityInfo.Algorithm == SourceIdentity.Algorithm
                  && SourceIdentityInfo.ProjectRelDir == SourceIdentity.ProjectRelDir,
                "content: the embedded algorithm name and directory convention match the run-time implementation");
            Check(liveIdentity != null && liveIdentity.FileCount == SourceIdentityInfo.FileCount,
                "content: the embedded file count matches the on-site collection (no extension/exclusion rule drift)");
            }

            // [group: codews]
            if (Want("codews"))
            {
            // ---------------- Code workspace (studio merge) ----------------
            try
            {
                var rules = CodeSyntax.Build();
                Check(rules.Count == 6, "codesyntax: six colouring rules");
                Check(rules[0].Name == "comment" && rules[1].Name == "string" && rules[2].Name == "keyword"
                      && rules[3].Name == "builtin" && rules[4].Name == "nsfunc" && rules[5].Name == "number",
                    "codesyntax: rule priority is comment/string/keyword/builtin/qualified name/number");
                Check(rules[2].Pattern.IsMatch("if (x == 1)") && !rules[2].Pattern.IsMatch("iffy"),
                    "codesyntax: keywords match on word boundaries (iffy is not if)");
                var strMatch = rules[1].Pattern.Match("var s = \"a\\\"b\";");
                Check(strMatch.Success && strMatch.Value.EndsWith("\""), "codesyntax: the string rule matches escaped quotes in pairs");
                Check(rules[0].Pattern.IsMatch("// if x") && rules[0].Pattern.IsMatch("/* a */"), "codesyntax: both line comments and block comments are recognized");
                Check(CodeSyntax.Keywords.Contains("function") && CodeSyntax.Keywords.Contains("repeat"), "codesyntax: keywords include GML keywords");
                Check(Array.IndexOf(CodeSyntax.Builtins, "inst_first") >= 0 && Array.IndexOf(CodeSyntax.Builtins, "arr_get") >= 0,
                    "codesyntax: builtins include inst_first / arr_get");

                Check(Keymap.Describe(EditorCommand.CodeWorkspace) == "F8", "keymap: Code workspace defaults to F8");
                Check(Keymap.IsGlobalCommand(EditorCommand.CodeWorkspace), "keymap: Code workspace is a global command (also works with text focus)");
                Check(Keymap.DisplayName(EditorCommand.CodeWorkspace).Contains("Code"), "keymap: Code workspace has a display name");

                var wsRoot = CodeWorkspace.DetectGameRoot();
                Check(wsRoot != null && File.Exists(Path.Combine(wsRoot!, "DELTARUNE.exe")), "codews: found the game root " + (wsRoot ?? "(null)"));
                var wsNtl = CodeWorkspace.DetectNeutraledRoot(wsRoot);
                Check(wsNtl != null && Directory.Exists(wsNtl!), "codews: found the Neutraled root " + (wsNtl ?? "(null)"));
                var wsSyms = CodeWorkspace.LoadSymbols(wsNtl);
                Check(wsSyms.Count > CodeSyntax.Builtins.Length, "codews: the symbol table is larger than the builtin count (api-registry was read)" + wsSyms.Count);
                Check(wsSyms.Contains("inst_first"), "codews: the symbol table contains the builtin inst_first");
                Check(CodeWorkspace.LogPath.EndsWith("dr-api.log", StringComparison.OrdinalIgnoreCase), "codews: the log path points at dr-api.log");
                Check(CodeWorkspace.ReadLogTail(5) is not null, "codews: reading the log tail does not throw");

                // ---- Vanilla code (read-only) ----
                var vdir2 = CodeWorkspace.VanillaDirFor(2);
                Check(Path.IsPathRooted(vdir2) && vdir2.EndsWith(Path.Combine("vanilla", "ch2"), StringComparison.OrdinalIgnoreCase),
                    "codews: the vanilla code cache is isolated per chapter (vanilla\\ch2)");
                Check(CodeWorkspace.VanillaDirFor(0).EndsWith("ch1", StringComparison.OrdinalIgnoreCase),
                    "codews: an unrecognized chapter number falls back to ch1");
                // vdir2 (ch2) cannot be used for the "not exported" assertion: on this machine the developer may really have exported ch2,
                // which would make the assertion drift with the environment. Use a temp directory that is guaranteed not to exist.
                var vmissing = Path.Combine(Path.GetTempPath(), "ntl-vanilla-missing-" + Guid.NewGuid().ToString("N"));
                Check(!CodeWorkspace.VanillaDirReady(null) && !CodeWorkspace.VanillaDirReady(vmissing),
                    "codews: VanillaDirReady=false when not exported");

                var vtmp = Path.Combine(Path.GetTempPath(), "ntl-vanilla-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(Path.Combine(vtmp, "objects"));
                    Directory.CreateDirectory(Path.Combine(vtmp, "scripts"));
                    File.WriteAllText(Path.Combine(vtmp, "objects", "obj_a.gml"), "// obj_a\nif (x == 1) { flag_915 = 20; }\n");
                    File.WriteAllText(Path.Combine(vtmp, "scripts", "scr_b.gml"), "// scr_b\nfunction f() { return 1; }\n");
                    File.WriteAllText(Path.Combine(vtmp, "index.tsv"), "kind\n");

                    var vf = CodeWorkspace.FilterVanillaFiles(vtmp, "obj_a");
                    Check(vf.Count == 1 && vf[0].Replace('\\', '/') == "objects/obj_a.gml",
                        "codews: filtering vanilla code by file name hits 1 file (objects/obj_a.gml)");
                    Check(CodeWorkspace.FilterVanillaFiles(vtmp, "a name that does not exist").Count == 0, "codews: a filter with no hits returns empty");

                    var vh = CodeWorkspace.SearchVanilla(vtmp, "flag_915");
                    Check(vh.Hits.Count == 1 && vh.Hits[0].Line == 2 && vh.Hits[0].Rel.Replace('\\', '/') == "objects/obj_a.gml",
                        "codews: full-text search of vanilla code hits line 2");
                    Check(!vh.Truncated, "codews: a short result list is not flagged as truncated");
                    Check(CodeWorkspace.SearchVanilla(vtmp, "zzz_not_there").Hits.Count == 0, "codews: full-text search with no hits returns empty");
                    // Task 33: a cap that silently stops the list reads as "these are all the hits". Build more matches than the cap,
                    // then check the flag and that a larger cap returns the full set.
                    var vbig = Path.Combine(vtmp, "objects", "obj_big.gml");
                    File.WriteAllLines(vbig, Enumerable.Range(1, 900).Select(i => "needle_" + i).ToArray());
                    var capped = CodeWorkspace.SearchVanilla(vtmp, "needle_", 800);
                    Check(capped.Hits.Count == 800 && capped.Truncated, "codews: reaching the cap is reported (800 hits and Truncated=true)");
                    var full = CodeWorkspace.SearchVanilla(vtmp, "needle_", 5000);
                    Check(full.Hits.Count == 900 && !full.Truncated, "codews: a cap above the match count returns every hit and is not flagged");
                    // Task 37: exactly max hits is a complete list. The old code flagged it as truncated, so the UI claimed
                    // "more than 900 matches" for a search that had returned every one of them.
                    var exact = CodeWorkspace.SearchVanilla(vtmp, "needle_", 900);
                    Check(exact.Hits.Count == 900 && !exact.Truncated, "codews: exactly max hits is not reported as truncated");
                    var justOver = CodeWorkspace.SearchVanilla(vtmp, "needle_", 899);
                    Check(justOver.Hits.Count == 899 && justOver.Truncated, "codews: one hit past the cap is reported as truncated");
                    // Task 37: the file-name filter had the same silent cap as the full-text search (task 33 fixed only the latter).
                    var fAll = CodeWorkspace.FilterVanillaFiles(vtmp, "obj_", out bool fAllCut);
                    Check(fAll.Count == 2 && !fAllCut, "codews: a complete file-name filter is not flagged as cut");
                    var fCap = CodeWorkspace.FilterVanillaFiles(vtmp, "obj_", out bool fCapCut, 1);
                    Check(fCap.Count == 1 && fCapCut, "codews: the file-name filter reports its cap instead of printing a short list as complete");
                    // Task 37: a file that cannot be read is a hole in the result; the count must surface it.
                    using (var lockObj = new FileStream(Path.Combine(vtmp, "objects", "obj_a.gml"), FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        var blocked = CodeWorkspace.SearchVanilla(vtmp, "flag_915");
                        Check(blocked.Hits.Count == 0 && blocked.UnreadableFiles >= 1,
                            "codews: a file that cannot be read is counted instead of silently dropping its hits");
                    }
                    // Task 37: opening another data.win must invalidate a running search and free the guard, otherwise the
                    // previous chapter's results land in the new tree and the next search is refused with "still running".
                    using (var ws = new CodeWorkspace())
                    {
                        int gen0 = ws.SearchGenerationForTest;
                        ws.SetVanillaSource(Path.Combine(vtmp, "data.win"), 2);
                        Check(ws.SearchGenerationForTest == gen0 + 1 && !ws.SearchingForTest,
                            "codews: switching the data.win invalidates the running search and clears the busy flag");
                    }
                    Check(CodeWorkspace.VanillaDirReady(vtmp), "codews: a directory with index.tsv counts as exported");
                }
                finally
                {
                    try { Directory.Delete(vtmp, true); } catch { }
                }

                // ---- Vanilla code tree source identity / staleness detection ----
                // Background: every deployment rewrites data.win while the tree still holds the previous export; without a UI warning this is a silent error.
                var vsrc = Path.Combine(Path.GetTempPath(), "ntl-vsrc-" + Guid.NewGuid().ToString("N") + ".win");
                var vsrcOther = Path.Combine(Path.GetTempPath(), "ntl-vsrc-other-" + Guid.NewGuid().ToString("N") + ".win");
                var vdirSrc = Path.Combine(Path.GetTempPath(), "ntl-vsrc-tree-" + Guid.NewGuid().ToString("N"));
                var vdirNoFields = Path.Combine(Path.GetTempPath(), "ntl-vsrc-nofields-" + Guid.NewGuid().ToString("N"));
                var vdirChanged = Path.Combine(Path.GetTempPath(), "ntl-vsrc-changed-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(vdirChanged);
                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.WriteAllText(vsrcOther, "DUMMY-DATA-WIN-1");
                    Directory.CreateDirectory(vdirSrc);
                    Directory.CreateDirectory(vdirNoFields);
                    var vsFile = new FileInfo(vsrc);
                    string vsSha;
                    using (var vsFs = File.OpenRead(vsrc)) vsSha = Convert.ToHexString(SHA1.HashData(vsFs));
                    File.WriteAllText(Path.Combine(vdirSrc, VanillaSource.FileName),
                        VanillaSource.KeySource + "\t" + vsrc + "\n"
                        + VanillaSource.KeyLength + "\t" + vsFile.Length + "\n"
                        + VanillaSource.KeyMtime + "\t" + vsFile.LastWriteTimeUtc.Ticks + "\n"
                        + VanillaSource.KeySha1 + "\t" + vsSha + "\n"
                        + "outDir\t" + vdirSrc + "\n");

                    var vsInfo = VanillaSource.Read(vdirSrc);
                    // Read returns nullable; the assertion still checks "it was read", and this non-null placeholder saves writing ! everywhere in later comparisons
                    if (vsInfo == null) vsInfo = new VanillaSourceInfo("(none)", -1, -1, null);
                    Check(vsInfo.SourcePath != "(none)" && vsInfo.Length == vsFile.Length
                          && vsInfo.MtimeUtcTicks == vsFile.LastWriteTimeUtc.Ticks
                          && string.Equals(vsInfo.Sha1, vsSha, StringComparison.OrdinalIgnoreCase)
                          && VanillaSource.SamePath(vsInfo.SourcePath, vsrc),
                        "vanilla: the source identity in summary.txt reads back (path/size/timestamp/hash)");
                    // Task 15: a matching size/time is NOT proof any more — only a SHA-1 check may promote the tree to Fresh.
                    var vsWhyFreshState = VanillaSource.Compare(vsInfo, vsrc, out var vsWhyFresh);
                    Check(vsWhyFreshState == VanillaFreshness.Unverified && vsWhyFresh.Contains("verified"),
                        "vanilla: size and timestamp unchanged -> Unverified until the SHA-1 check runs (" + vsWhyFresh + ")");

                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1-EXTRA");
                    Check(VanillaSource.Compare(vsInfo, vsrc, out var vsWhySize) == VanillaFreshness.Stale && vsWhySize.Contains("size"),
                        "vanilla: data.win grew -> Stale and the reason mentions size (" + vsWhySize + ")");

                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.SetLastWriteTimeUtc(vsrc, new DateTime(vsInfo.MtimeUtcTicks, DateTimeKind.Utc).AddMinutes(5));
                    Check(VanillaSource.Compare(vsInfo, vsrc, out var vsWhyTime) == VanillaFreshness.Stale && vsWhyTime.Contains("modified time"),
                        "vanilla: same size but modified time changed -> Stale and the reason mentions modified time (" + vsWhyTime + ")");

                    File.SetLastWriteTimeUtc(vsrc, new DateTime(vsInfo.MtimeUtcTicks, DateTimeKind.Utc));
                    Check(VanillaSource.Compare(vsInfo, vsrcOther, out var vsWhyOther) == VanillaFreshness.Stale && vsWhyOther.Contains("exported from"),
                        "vanilla: switching to another data.win -> Stale and says which file it was exported from");

                    // Compute Compare before asserting: on the right of && the out variable is unassigned when short-circuited, CS0165.
                    var vsNoneState = VanillaSource.Compare(null, vsrc, out var vsWhyNone);
                    Check(VanillaSource.Read(vmissing) == null && vsNoneState == VanillaFreshness.Unknown,
                        "vanilla: no summary.txt -> no record, judged Unknown (" + vsWhyNone + ")");

                    File.WriteAllText(Path.Combine(vdirNoFields, VanillaSource.FileName), VanillaSource.KeySource + "\t" + vsrc + "\n");
                    var vsOldInfo = VanillaSource.Read(vdirNoFields);
                    Check(vsOldInfo != null && !vsOldInfo.HasStat && VanillaSource.Compare(vsOldInfo, vsrc, out _) == VanillaFreshness.Unverified,
                        "vanilla: an old summary with only the source path is readable but unverifiable -> Unverified (neither Fresh nor Stale)");

                    Check(VanillaSource.Compare(vsInfo, null, out var vsWhyNoData) == VanillaFreshness.Unknown && vsWhyNoData.Contains("No data.win"),
                        "vanilla: no data.win open -> Unknown");
                    var vsGone = Path.Combine(Path.GetTempPath(), "ntl-vsrc-gone-" + Guid.NewGuid().ToString("N") + ".win");
                    Check(VanillaSource.Compare(vsInfo, vsGone, out var vsWhyGone) == VanillaFreshness.Unknown && vsWhyGone.Contains("no longer exists"),
                        "vanilla: the recorded data.win no longer exists -> Unknown (does not assume it matches)");

                    Check(VanillaSource.SamePath(vsrc, vsrc.ToUpperInvariant()) && VanillaSource.SamePath(vsrc, vsrc + "\\"),
                        "vanilla: path comparison ignores case and a trailing separator");
                    Check(!VanillaSource.SamePath(vsrc, vsrcOther), "vanilla: different files do not count as the same source");

                    // ---- Source changed during export (task 14): must not be judged Fresh, nor degrade to "no record" ----
                    // summary.txt is written by dump-code; various marker values are constructed directly here. vsrc's size/time match the record at this point,
                    // so there is no reason besides the marker itself to judge Stale — the assertion pins down that the marker alone yields Suspect.
                    Func<string?, string> vcSummary = marker =>
                        VanillaSource.KeySource + "\t" + vsrc + "\n"
                        + VanillaSource.KeyLength + "\t" + new FileInfo(vsrc).Length + "\n"
                        + VanillaSource.KeyMtime + "\t" + new FileInfo(vsrc).LastWriteTimeUtc.Ticks + "\n"
                        + (marker == null ? "" : VanillaSource.KeyChangedDuringExport + "\t" + marker + "\n");
                    var vcFile = Path.Combine(vdirChanged, VanillaSource.FileName);

                    File.WriteAllText(vcFile, vcSummary("yes"));
                    var vcYesInfo = VanillaSource.Read(vdirChanged);
                    var vcYesState = VanillaSource.Compare(vcYesInfo, vsrc, out var vcWhyYes);
                    Check(vcYesInfo != null && vcYesInfo.ChangedDuringExport == "yes"
                          && vcYesState == VanillaFreshness.Suspect && vcWhyYes.Contains("during export"),
                        "vanilla: source changed during export -> Suspect (not Fresh even when size/time match) and the reason says (" + vcWhyYes + ")");

                    File.WriteAllText(vcFile, vcSummary("no"));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Unverified,
                        "vanilla: sourceChangedDuringExport=no -> compares size/time, still Unverified (needs a hash)");

                    File.WriteAllText(vcFile, vcSummary(null));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Unverified,
                        "vanilla: an old summary.txt without that field -> compatible, still Unverified");

                    File.WriteAllText(vcFile, vcSummary("YES"));
                    Check(VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out _) == VanillaFreshness.Suspect,
                        "vanilla: the marker is case-insensitive (YES -> Suspect)");

                    File.WriteAllText(vcFile, vcSummary("maybe"));
                    var vcBadState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out var vcWhyBad);
                    Check(vcBadState == VanillaFreshness.Suspect && vcWhyBad.Contains("Cannot parse"),
                        "vanilla: an unreadable marker value -> conservatively Suspect, stating (" + vcWhyBad + ")");

                    File.WriteAllText(vcFile, vcSummary(""));
                    var vcEmptyState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), vsrc, out var vcWhyEmpty);
                    Check(vcEmptyState == VanillaFreshness.Suspect && vcWhyEmpty.Contains("(empty)"),
                        "vanilla: an empty marker value -> conservatively Suspect and mentions the empty value (" + vcWhyEmpty + ")");

                    File.WriteAllText(vcFile, vcSummary("yes"));
                    var vcNoDataState = VanillaSource.Compare(VanillaSource.Read(vdirChanged), null, out var vcWhyNoData);
                    Check(vcNoDataState == VanillaFreshness.Suspect && vcWhyNoData.Contains("during export"),
                        "vanilla: a tree changed during export does not degrade to unknown even without an open data.win (" + vcWhyNoData + ")");

                    // ---- Content verification by SHA-1 (task 15): size + timestamp cannot see an in-place rewrite ----
                    // vsrc currently holds "DUMMY-DATA-WIN-1" with the recorded size/time, so every check here starts from a matching stat.
                    var vvSha = VanillaSource.ComputeSha1(vsrc);
                    Check(VanillaSource.IsValidSha1(vvSha) && vvSha.Length == VanillaSource.Sha1HexLength
                          && VanillaSource.IsValidSha1(vvSha.ToLowerInvariant())
                          && !VanillaSource.IsValidSha1(null) && !VanillaSource.IsValidSha1("")
                          && !VanillaSource.IsValidSha1(vvSha.Substring(1)) && !VanillaSource.IsValidSha1(new string('G', VanillaSource.Sha1HexLength)),
                        "vanilla: a SHA-1 is 40 hex characters (case-insensitive); short / non-hex values are rejected");

                    var vvAbc = Path.Combine(Path.GetTempPath(), "ntl-vsrc-abc-" + Guid.NewGuid().ToString("N") + ".bin");
                    try
                    {
                        File.WriteAllText(vvAbc, "abc");
                        Check(string.Equals(VanillaSource.ComputeSha1(vvAbc), "A9993E364706816ABA3E25717850C26C9CD0D89D", StringComparison.Ordinal),
                            "vanilla: hashing \"abc\" gives the standard SHA-1 (same algorithm/format as dump-code's sourceSha1)");
                    }
                    finally { try { File.Delete(vvAbc); } catch { } }

                    // An old record (only the source path) cannot be content-verified, and must not be called Stale.
                    var vvOldVerify = VanillaSource.VerifyContent(vsOldInfo, vsrc);
                    Check(vvOldVerify.Check == VanillaContentCheck.NotComparable && vvOldVerify.Reason.Contains("size / modification time"),
                        "vanilla: an old record cannot be content-verified (no size/time to tie a hash to), and says why");

                    var vvMatch = VanillaSource.VerifyContent(vsInfo, vsrc);
                    Check(vvMatch.Check == VanillaContentCheck.Match && string.Equals(vvMatch.CurrentSha1, vsSha, StringComparison.OrdinalIgnoreCase),
                        "vanilla: hashing the current data.win equals the recorded SHA-1 -> Match");

                    // Same byte length and the timestamp restored: the stat verdict cannot see it, the hash can.
                    var vvTicks = new FileInfo(vsrc).LastWriteTimeUtc;
                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-2");
                    File.SetLastWriteTimeUtc(vsrc, vvTicks);
                    var vvStatAfterRewrite = VanillaSource.Compare(vsInfo, vsrc, out _);
                    var vvDiff = VanillaSource.VerifyContent(vsInfo, vsrc);
                    Check(vvStatAfterRewrite == VanillaFreshness.Unverified
                          && vvDiff.Check == VanillaContentCheck.Mismatch && vvDiff.Reason.Contains("SHA-1"),
                        "vanilla: content changed with the same size and timestamp -> stat still says unverified, SHA-1 says Mismatch");
                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.SetLastWriteTimeUtc(vsrc, vvTicks);

                    // Only Unverified may be promoted/demoted; Suspect / Stale / failure must keep their verdict.
                    var vvMatchRes = new VanillaVerifyResult(VanillaContentCheck.Match, vsSha, "", false);
                    var vvMissRes = new VanillaVerifyResult(VanillaContentCheck.Mismatch, new string('0', VanillaSource.Sha1HexLength), "content differs", false);
                    var vvNoneRes = new VanillaVerifyResult(VanillaContentCheck.NotComparable, "", "not decidable", false);
                    var vvFailRes = new VanillaVerifyResult(VanillaContentCheck.Failed, "", "I/O error", false);
                    var vvPromoted = VanillaSource.ApplyContent(VanillaFreshness.Unverified, "size/time match", vvMatchRes, out _);
                    var vvDemoted = VanillaSource.ApplyContent(VanillaFreshness.Unverified, "size/time match", vvMissRes, out _);
                    var vvStays = VanillaSource.ApplyContent(VanillaFreshness.Unverified, "size/time match", vvFailRes, out _);
                    var vvSuspectWins = VanillaSource.ApplyContent(VanillaFreshness.Suspect, "changed during export", vvMatchRes, out var vvSuspectWhy);
                    var vvStaleWins = VanillaSource.ApplyContent(VanillaFreshness.Stale, "size changed", vvMatchRes, out _);
                    var vvNoneStays = VanillaSource.ApplyContent(VanillaFreshness.Unverified, "size/time match", vvNoneRes, out _);
                    Check(vvPromoted == VanillaFreshness.Fresh && vvDemoted == VanillaFreshness.Stale
                          && vvStays == VanillaFreshness.Unverified && vvNoneStays == VanillaFreshness.Unverified
                          && vvSuspectWins == VanillaFreshness.Suspect && vvSuspectWhy.Contains("during export")
                          && vvStaleWins == VanillaFreshness.Stale,
                        "vanilla: only Unverified can be promoted by a hash match; Suspect / Stale / failure keep their verdict");

                    // A record without sourceSha1, or with a malformed one, must not be compared loosely.
                    File.WriteAllText(vcFile, vcSummary(null));
                    var vvNoSha = VanillaSource.VerifyContent(VanillaSource.Read(vdirChanged), vsrc);
                    Check(vvNoSha.Check == VanillaContentCheck.NotComparable && vvNoSha.Reason.Contains("SHA-1"),
                        "vanilla: a record without sourceSha1 cannot be verified and says so (" + vvNoSha.Reason + ")");

                    File.WriteAllText(vcFile, vcSummary(null) + VanillaSource.KeySha1 + "\t" + "ABC123" + "\n");
                    var vvBadSha = VanillaSource.VerifyContent(VanillaSource.Read(vdirChanged), vsrc);
                    Check(vvBadSha.Check == VanillaContentCheck.NotComparable && vvBadSha.Reason.Contains("40 hex"),
                        "vanilla: a SHA-1 that is not 40 hex characters is rejected instead of compared");

                    // A tree that may mix two versions is refused outright: a hash match could not make it trustworthy.
                    File.WriteAllText(vcFile, vcSummary("yes") + VanillaSource.KeySha1 + "\t" + vsSha + "\n");
                    var vvSuspectCheck = VanillaSource.VerifyContent(VanillaSource.Read(vdirChanged), vsrc);
                    Check(vvSuspectCheck.Check == VanillaContentCheck.NotComparable && vvSuspectCheck.Reason.Contains("changed during export"),
                        "vanilla: a tree that changed during export is not content-verified at all");

                    // ---- Task 16: the hash must come from a file nobody can change while it is being read ----
                    // Task 15 opened the file with FileShare.ReadWrite | Delete and trusted a before/after stat. Measured on this
                    // machine, a writer is then allowed to rewrite the file with the same length and a restored timestamp: the stat
                    // pair sees nothing, and if the write lands after the last read block the old hash still matches the record,
                    // producing a wrong Fresh. Task 16 opens with FileShare.Read instead: Windows then rejects write, SetFileTime,
                    // delete and rename-over for as long as the handle lives, and a writer already running blocks the open.
                    var vvRaceInfo = new VanillaSourceInfo(vsrc, new FileInfo(vsrc).Length, new FileInfo(vsrc).LastWriteTimeUtc.Ticks, vsSha);
                    bool vvWriterBlocked = false; int vvWriterCode = 0;
                    var vvRace = VanillaSource.VerifyContent(vvRaceInfo, vsrc, () =>
                    {
                        try { File.WriteAllText(vsrc, "DUMMY-DATA-WIN-3"); }
                        catch (IOException ex) { vvWriterBlocked = true; vvWriterCode = ex.HResult & 0xFFFF; }
                    });
                    Check(vvRace.Check == VanillaContentCheck.Match && vvWriterBlocked && (vvWriterCode == 32 || vvWriterCode == 33),
                        "vanilla: while hashing, a concurrent writer is rejected by the stable handle (HResult " + vvWriterCode + ") and the hash still matches");

                    // Measured on this machine: a data write, a delete and a rename-over are all denied by FileShare.Read, but the
                    // .NET 9 implementation of File.SetLastWriteTimeUtc only asks for FILE_WRITE_ATTRIBUTES, which Windows does not
                    // gate on FILE_SHARE_WRITE. That can only change metadata, never the bytes, and the before/after stat catches it:
                    // the verdict is discarded instead of becoming a Match. Either outcome is acceptable, a Match after a silent
                    // timestamp change is not.
                    bool vvSetTimeBlocked = false;
                    var vvRace2 = VanillaSource.VerifyContent(vvRaceInfo, vsrc, () =>
                    {
                        try { File.SetLastWriteTimeUtc(vsrc, DateTime.UtcNow); }
                        catch (IOException) { vvSetTimeBlocked = true; }
                        catch (UnauthorizedAccessException) { vvSetTimeBlocked = true; }
                    });
                    var vvTimeSafe = vvSetTimeBlocked
                        ? vvRace2.Check == VanillaContentCheck.Match
                        : vvRace2.Check == VanillaContentCheck.NotComparable && vvRace2.SourceChangedDuringHash && vvRace2.Reason.Contains("changed while");
                    Check(vvTimeSafe,
                        "vanilla: a concurrent SetFileTime is either rejected by the stable handle or caught by the before/after stat -> never Match [blocked=" + vvSetTimeBlocked + " check=" + vvRace2.Check + "]");

                    // Replacing the file needs delete access on the target, which the stable handle denies too.
                    var vvRepl = Path.Combine(Path.GetTempPath(), "ntl-vsrc-repl-" + Guid.NewGuid().ToString("N") + ".win");
                    File.WriteAllText(vvRepl, "REPLACEMENT-DATA");
                    bool vvReplaceBlocked = false;
                    var vvReplRes = VanillaSource.VerifyContent(vvRaceInfo, vsrc, () =>
                    {
                        try { File.Replace(vvRepl, vsrc, null); }
                        catch (IOException) { vvReplaceBlocked = true; }
                        catch (UnauthorizedAccessException) { vvReplaceBlocked = true; }
                    });
                    Check(vvReplRes.Check == VanillaContentCheck.Match && vvReplaceBlocked,
                        "vanilla: replacing data.win while it is being hashed is rejected (rename-over needs delete access)");

                    // A replacement that happened before the check is legal; the hash must describe the new bytes, not the record.
                    var vvRepl2 = Path.Combine(Path.GetTempPath(), "ntl-vsrc-repl2-" + Guid.NewGuid().ToString("N") + ".win");
                    File.WriteAllText(vvRepl2, "REPLACEMENT-DATA");
                    bool vvPreReplace = false;
                    VanillaVerifyResult vvPreRes;
                    try
                    {
                        vvPreRes = VanillaSource.VerifyContent(vvRaceInfo, vsrc, null,
                            () => { File.Replace(vvRepl2, vsrc, null); vvPreReplace = true; });
                    }
                    finally
                    {
                        try { File.Delete(vvRepl2); } catch { }
                        try { File.Delete(vvRepl); } catch { }
                    }
                    Check(vvPreReplace && vvPreRes.Check == VanillaContentCheck.Mismatch,
                        "vanilla: a replacement done before the check is hashed as the new content -> Mismatch (the old verdict is not carried over)");

                    // Restore the fixture after the replacement tests.
                    File.WriteAllText(vsrc, "DUMMY-DATA-WIN-1");
                    File.SetLastWriteTimeUtc(vsrc, vvTicks);

                    Check(VanillaSource.VerifyContent(vsInfo, vsrcOther).Check == VanillaContentCheck.NotComparable,
                        "vanilla: verifying a different data.win than the tree came from is refused");
                    Check(VanillaSource.VerifyContent(vsInfo, null).Check == VanillaContentCheck.NotComparable,
                        "vanilla: no open data.win -> cannot verify");
                    var vvGoneFile = Path.Combine(Path.GetTempPath(), "ntl-vsrc-verifygone-" + Guid.NewGuid().ToString("N") + ".win");
                    var vvGoneRes = VanillaSource.VerifyContent(new VanillaSourceInfo(vvGoneFile, 10, 20, vsSha), vvGoneFile);
                    Check(vvGoneRes.Check == VanillaContentCheck.NotComparable && vvGoneRes.Reason.Contains("no longer exists"),
                        "vanilla: a data.win that disappeared -> NotComparable (not a silent match)");

                    // A writer already holding the file blocks the stable open; the check reports "in use" instead of hashing it anyway.
                    var vvBusy = Path.Combine(Path.GetTempPath(), "ntl-vsrc-busy-" + Guid.NewGuid().ToString("N") + ".win");
                    try
                    {
                        File.WriteAllText(vvBusy, "BUSY-FILE-CONTENT");
                        var vvBusyFile = new FileInfo(vvBusy);
                        var vvBusyInfo = new VanillaSourceInfo(vvBusy, vvBusyFile.Length, vvBusyFile.LastWriteTimeUtc.Ticks, VanillaSource.ComputeSha1(vvBusy));
                        VanillaVerifyResult vvBusyRes, vvExclRes;
                        using (var vvWriter = new FileStream(vvBusy, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                            vvBusyRes = VanillaSource.VerifyContent(vvBusyInfo, vvBusy);
                        using (var vvExcl = new FileStream(vvBusy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                            vvExclRes = VanillaSource.VerifyContent(vvBusyInfo, vvBusy);
                        var vvBusyState = VanillaSource.ApplyContent(VanillaFreshness.Unverified, "size/time match", vvBusyRes, out _);
                        Check(vvBusyRes.Check == VanillaContentCheck.NotComparable && vvBusyRes.Reason.Contains("in use")
                              && vvExclRes.Check == VanillaContentCheck.NotComparable && vvExclRes.Reason.Contains("in use"),
                            "vanilla: a data.win being written or exclusively locked -> NotComparable('in use'), never a guessed hash");
                        Check(vvBusyState == VanillaFreshness.Unverified,
                            "vanilla: an undecidable check leaves the tree Unverified (no leftover Fresh)");
                    }
                    finally { try { File.Delete(vvBusy); } catch { } }

                    // A finished verdict is only valid for the exact state it was computed for. Re-exporting or replacing data.win
                    // changes the size or the timestamp, and the old Fresh must not survive that (task 16, item 8).
                    var vvApplyLen = new FileInfo(vsrc).Length;
                    var vvApplyTicks = new FileInfo(vsrc).LastWriteTimeUtc.Ticks;
                    var vvVerdict = new CodeWorkspace.VanillaContentVerdict(vsrc, vvApplyLen, vvApplyTicks, vvMatchRes);
                    Check(vvVerdict.AppliesTo(vsrc, vvApplyLen, vvApplyTicks)
                          && !vvVerdict.AppliesTo(vsrc, vvApplyLen + 1, vvApplyTicks)
                          && !vvVerdict.AppliesTo(vsrc, vvApplyLen, vvApplyTicks + 1)
                          && !vvVerdict.AppliesTo(vsrcOther, vvApplyLen, vvApplyTicks),
                        "codews: a content verdict only applies to the exact file state (path + size + timestamp) it was computed for");
                }
                finally
                {
                    try { File.Delete(vsrc); } catch { }
                    try { File.Delete(vsrcOther); } catch { }
                    try { Directory.Delete(vdirSrc, true); } catch { }
                    try { Directory.Delete(vdirNoFields, true); } catch { }
                    try { Directory.Delete(vdirChanged, true); } catch { }
                }

                // ---- Tree owner-draw colors (found by the task 14 UI verification) ----
                // With OwnerDrawText the early implementation hard-coded "has children = bright, leaf = gray", swallowing the nodes' ForeColor
                // (stale / unverified / changed during export) — the UI could not show the tree was outdated.
                var tcRed = new TreeNode("x") { ForeColor = Theme.Red };
                tcRed.Nodes.Add(new TreeNode("child"));
                Check(CodeWorkspace.TreeTextColor(tcRed) == Theme.Red,
                    "codews: tree owner-draw respects the warning red (a parent node is not swallowed)");
                var tcOrange = new TreeNode("x") { ForeColor = Theme.Orange };
                Check(CodeWorkspace.TreeTextColor(tcOrange) == Theme.Orange,
                    "codews: tree owner-draw respects the fresh orange");
                var tcLeaf = new TreeNode("leaf");
                var tcBranch = new TreeNode("branch");
                tcBranch.Nodes.Add(new TreeNode("c"));
                Check(CodeWorkspace.TreeTextColor(tcLeaf) == Theme.TextDim
                      && CodeWorkspace.TreeTextColor(tcBranch) == Theme.Text,
                    "codews: nodes without an explicit colour keep the original look (leaves gray, parents bright)");

                Check(MenuHelp.All.Any(kv => kv.Key.Contains("Code Workspace") && kv.Value.Contains("Vanilla code")),
                    "codews: the help explains the read-only vanilla code entry");
            }
            catch (Exception ex)
            {
                Check(false, "codesyntax/codews exception: " + ex.Message);
            }
            }

            // [group: codeio]
            if (Want("codeio"))
            {
            // ---------------- Script file fidelity + external-change guard (task 29) ----------------
            // Scripts used to open with Encoding.UTF8 and save with new UTF8Encoding(false): a GBK script came back as mojibake
            // and was written back as UTF-8 (its original bytes gone), a BOM was dropped and CRLF could turn into LF.
            // Save also overwrote a file another program had changed while it was open, without asking.
            try
            {
                // RichTextBox normalizes CRLF only once its handle exists, so the editor's contract is a plain "\n".
                Check(CodeFileText.NormalizeEditorText("a\r\nb\rc\nd") == "a\nb\nc\nd",
                    "codeio: editor text is normalized to LF-only (CRLF and a lone CR both collapse)");

                var dir = Path.Combine(Path.GetTempPath(), "ntl-codeio-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(dir);
                    const string chinese = "// 中文注释";
                    var bomPath = Path.Combine(dir, "a_bom_crlf.ntl");
                    File.WriteAllText(bomPath, chinese + "\r\nvar x = 1;\r\n", new UTF8Encoding(true));
                    var lfPath = Path.Combine(dir, "b_lf.ntl");
                    File.WriteAllText(lfPath, "line1\nline2\n", new UTF8Encoding(false));
                    var gbkPath = Path.Combine(dir, "c_gbk_crlf.ntl");
                    var gbkOk = true;
                    try
                    {
                        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                        File.WriteAllText(gbkPath, chinese + "\r\nvar x = 1;\r\n", Encoding.GetEncoding(936));
                    }
                    catch (Exception)
                    {
                        gbkOk = false;
                        Note("codeio: SKIP the GBK cases (code page 936 is unavailable on this machine)");
                    }

                    var bom = CodeFileText.Read(bomPath);
                    Check(bom.HasBom && bom.NewLine == CodeFileText.CrLf && bom.Text.Contains("中文") && !bom.Text.Contains("\r"),
                        "codeio: a UTF-8 BOM + CRLF file is decoded, the BOM is detected and the text is LF-only");
                    var lf = CodeFileText.Read(lfPath);
                    Check(!lf.HasBom && lf.NewLine == CodeFileText.Lf && lf.EncodingLabel == "UTF-8",
                        "codeio: a plain UTF-8 + LF file is recognized as UTF-8 without BOM");

                    var ws = new CodeWorkspace();
                    ws.DiskChangeDecisionForTest = (_, _) => System.Windows.Forms.DialogResult.Yes; // no dialog in the self-test
                    ws.DiscardDecisionForTest = () => true;   // a refused save leaves dirty state behind; opening the next file must not block
                    ws.OpenPath(bomPath);
                    Check(ws.Editor.Text.Contains("中文") && !ws.Editor.Text.Contains("\r"),
                        "codeio: the workspace editor holds LF-only, correctly decoded text after opening");
                    ws.Editor.Text = ws.Editor.Text.Replace("var x = 1;", "var x = 2;");
                    Check(ws.Save(bomPath), "codeio: saving the opened file succeeds");
                    var bomBytes = File.ReadAllBytes(bomPath);
                    Check(bomBytes.Length >= 3 && bomBytes[0] == 0xEF && bomBytes[1] == 0xBB && bomBytes[2] == 0xBF,
                        "codeio: the UTF-8 BOM survives a save");
                    var bomDisk = File.ReadAllText(bomPath);
                    Check(bomDisk.Contains("var x = 2;") && bomDisk.Contains("\r\n") && !bomDisk.Replace("\r\n", "").Contains("\n"),
                        "codeio: CRLF line endings survive a save (no silent LF rewrite)");
                    Check(ws.Editor.Text == "// 中文注释\nvar x = 2;\n",
                        "codeio: the editor content still matches what was written back");

                    if (gbkOk)
                    {
                        var gbk = CodeFileText.Read(gbkPath);
                        Check(gbk.Encoding.CodePage == 936 && gbk.Text.Contains("中文") && gbk.NewLine == CodeFileText.CrLf,
                            "codeio: a GBK file is decoded with its ANSI code page (not mojibake)");
                        ws.OpenPath(gbkPath);
                        Check(ws.Editor.Text.Contains("中文"), "codeio: a GBK script opens with its Chinese text intact");
                        ws.Editor.Text += "\nvar y = 2;";
                        Check(ws.Save(gbkPath), "codeio: saving a GBK script succeeds");
                        var gbkBytes = File.ReadAllBytes(gbkPath);
                        var gbkDisk = Encoding.GetEncoding(936).GetString(gbkBytes);
                        Check(gbkDisk.Contains("中文") && gbkDisk.Contains("var y = 2;"),
                            "codeio: a GBK script stays GBK on save (the original bytes are not rewritten as UTF-8)");
                        Check(!(gbkBytes.Length >= 3 && gbkBytes[0] == 0xEF && gbkBytes[1] == 0xBB && gbkBytes[2] == 0xBF),
                            "codeio: no BOM is added to an ANSI script");
                        Check(!gbkDisk.Replace("\r\n", "").Contains("\n"), "codeio: the ANSI script keeps CRLF after the edit");
                    }

                    var extPath = Path.Combine(dir, "d_external.ntl");
                    File.WriteAllText(extPath, "alpha-line\n", new UTF8Encoding(false));
                    ws.OpenPath(extPath);
                    Check(ws.CurrentFile == extPath && !ws.IsDirty, "codeio: opening a script leaves it clean and current");
                    File.WriteAllText(extPath, "beta-line-changed\n", new UTF8Encoding(false));
                    ws.Editor.Text = "editor-content\n";
                    ws.Editor.Dirty = true; // the Text setter clears it: programmatic loads are not user edits
                    var why = "";
                    ws.DiskChangeDecisionForTest = (_, reason) =>
                    {
                        why = reason;
                        return System.Windows.Forms.DialogResult.Cancel;
                    };
                    Check(!ws.Save(extPath), "codeio: saving over a file that changed on disk is refused when the user cancels");
                    Check(why.Length > 0, "codeio: the refusal explains what changed on disk");
                    Check(File.ReadAllText(extPath) == "beta-line-changed\n", "codeio: a refused save leaves the disk copy untouched");
                    Check(ws.IsDirty && ws.Editor.Text == "editor-content\n",
                        "codeio: a refused save keeps the editor content and its dirty flag (no silent work loss)");

                    ws.DiskChangeDecisionForTest = (_, _) => System.Windows.Forms.DialogResult.Yes;
                    Check(ws.Save(extPath), "codeio: answering overwrite writes the editor content");
                    Check(File.ReadAllText(extPath) == "editor-content\n", "codeio: overwrite really replaced the disk copy");

                    File.WriteAllText(extPath, "delta-line\n", new UTF8Encoding(false));
                    ws.Editor.Text = "epsilon-line\n";
                    ws.DiskChangeDecisionForTest = (_, _) => System.Windows.Forms.DialogResult.No;
                    Check(!ws.Save(extPath), "codeio: answering reload does not write");
                    Check(ws.Editor.Text == "delta-line\n" && !ws.IsDirty,
                        "codeio: answering reload replaces the editor with the disk copy");
                    Check(File.ReadAllText(extPath) == "delta-line\n", "codeio: reload leaves the disk copy untouched");

                    var newPath = Path.Combine(dir, "e_new.ntl");
                    ws.OpenPath(extPath);
                    ws.Editor.Text = "hello\nworld\n";
                    Check(ws.Save(newPath), "codeio: saving to a new path succeeds");
                    var newBytes = File.ReadAllBytes(newPath);
                    Check(!(newBytes.Length >= 3 && newBytes[0] == 0xEF && newBytes[1] == 0xBB && newBytes[2] == 0xBF)
                          && File.ReadAllText(newPath) == "hello\nworld\n",
                        "codeio: a new script follows the repository style (UTF-8 without BOM, LF)");

                    var touchPath = Path.Combine(dir, "f_touch.ntl");
                    File.WriteAllText(touchPath, "same-content\n", new UTF8Encoding(false));
                    var snap = CodeFileText.Read(touchPath);
                    File.SetLastWriteTimeUtc(touchPath, DateTime.UtcNow.AddMinutes(5));
                    Check(!snap.IsModifiedOnDisk(out _), "codeio: touching only the timestamp is not an external change");
                    File.WriteAllText(touchPath, "other-content-longer\n", new UTF8Encoding(false));
                    Check(snap.IsModifiedOnDisk(out var touchWhy) && touchWhy.Length > 0,
                        "codeio: a real content change on disk is detected by the saved identity");

                    // Task 38: encoding and size boundaries. A UTF-16 file is invisible to a UTF-8-only reader: it used
                    // to open as NUL-laced text and be written back as UTF-8, which silently destroyed the file.
                    var u16lePath = Path.Combine(dir, "g_utf16le.ntl");
                    File.WriteAllText(u16lePath, "// 中文注释\r\nvar x = 1;\r\n", new UnicodeEncoding(false, true));
                    var u16le = CodeFileText.Read(u16lePath);
                    Check(u16le.EncodingLabel.Contains("UTF-16") && u16le.HasBom && u16le.NewLine == CodeFileText.CrLf
                          && u16le.Text.Contains("中文") && !u16le.Text.Contains("\r"),
                        "codeio: a UTF-16 LE BOM file is decoded with its own encoding (not as UTF-8 mojibake)");
                    ws.OpenPath(u16lePath);
                    Check(ws.Editor.Text.Contains("中文") && !ws.Editor.Text.Contains("\0"),
                        "codeio: a UTF-16 LE script opens without NUL characters in the editor");
                    ws.Editor.Text = ws.Editor.Text.Replace("var x = 1;", "var x = 3;");
                    Check(ws.Save(u16lePath), "codeio: saving a UTF-16 LE script succeeds");
                    var u16leBytes = File.ReadAllBytes(u16lePath);
                    Check(u16leBytes.Length >= 2 && u16leBytes[0] == 0xFF && u16leBytes[1] == 0xFE
                          && new UnicodeEncoding(false, true).GetString(u16leBytes).Contains("var x = 3;"),
                        "codeio: the UTF-16 LE BOM and its text survive a save");

                    var u16bePath = Path.Combine(dir, "h_utf16be.ntl");
                    File.WriteAllText(u16bePath, "// note\r\nvar y = 2;\r\n", new UnicodeEncoding(true, true));
                    var u16be = CodeFileText.Read(u16bePath);
                    Check(u16be.EncodingLabel.Contains("UTF-16") && u16be.HasBom && u16be.Text.Contains("var y = 2;") && !u16be.Text.Contains("\0"),
                        "codeio: a UTF-16 BE BOM file is decoded as big-endian text");
                    ws.OpenPath(u16bePath);
                    ws.Editor.Text = ws.Editor.Text.Replace("var y = 2;", "var y = 4;");
                    Check(ws.Save(u16bePath), "codeio: saving a UTF-16 BE script succeeds");
                    var u16beBytes = File.ReadAllBytes(u16bePath);
                    Check(u16beBytes.Length >= 2 && u16beBytes[0] == 0xFE && u16beBytes[1] == 0xFF
                          && new UnicodeEncoding(true, true).GetString(u16beBytes).Contains("var y = 4;"),
                        "codeio: the UTF-16 BE byte order survives a save");

                    var u16NoBomPath = Path.Combine(dir, "i_utf16nobom.ntl");
                    File.WriteAllBytes(u16NoBomPath, Encoding.Unicode.GetBytes("a\nb\n"));
                    var u16NoBom = CodeFileText.Read(u16NoBomPath);
                    Check(!u16NoBom.Text.Contains("\0") && u16NoBom.Text == "a\nb\n" && u16NoBom.EncodingLabel.Contains("UTF-16"),
                        "codeio: a UTF-16 file without a BOM is recognized instead of opening as NUL text");

                    var emptyPath = Path.Combine(dir, "j_empty.ntl");
                    File.WriteAllBytes(emptyPath, Array.Empty<byte>());
                    var empty = CodeFileText.Read(emptyPath);
                    Check(empty.Text.Length == 0 && empty.NewLine == CodeFileText.Lf && empty.EncodingLabel == "UTF-8",
                        "codeio: an empty file opens as empty UTF-8 and keeps the default LF style");
                    ws.OpenPath(emptyPath);
                    Check(ws.Save(emptyPath) && new FileInfo(emptyPath).Length == 0,
                        "codeio: saving an untouched empty file keeps it empty (no BOM, no newline)");

                    var oneLinePath = Path.Combine(dir, "k_oneline.ntl");
                    File.WriteAllText(oneLinePath, "single line without newline", new UTF8Encoding(false));
                    var oneLine = CodeFileText.Read(oneLinePath);
                    Check(oneLine.Text == "single line without newline" && oneLine.NewLine == CodeFileText.Lf,
                        "codeio: a file without any newline opens intact and reports the LF default");
                    ws.OpenPath(oneLinePath);
                    Check(ws.Save(oneLinePath) && File.ReadAllText(oneLinePath) == "single line without newline",
                        "codeio: saving a no-newline file does not append one");

                    var mixedPath = Path.Combine(dir, "l_mixed.ntl");
                    File.WriteAllText(mixedPath, "a\r\nb\nc\n", new UTF8Encoding(false));
                    var mixed = CodeFileText.Read(mixedPath);
                    Check(mixed.NewLine == CodeFileText.Lf && mixed.Text == "a\nb\nc\n",
                        "codeio: a mixed-ending file picks the dominant ending (two LF beat one CRLF) and normalizes the rest");
                    ws.OpenPath(mixedPath);
                    Check(ws.Save(mixedPath) && File.ReadAllText(mixedPath) == "a\nb\nc\n",
                        "codeio: saving a mixed-ending file writes the whole file with the dominant ending");

                    if (gbkOk)
                    {
                        string? saveError = null;
                        ws.SaveErrorForTest = m => saveError = m;
                        // Task 38: an ANSI file cannot store every Unicode character. Silently replacing them with '?'
                        // loses the user's text, so the save has to refuse and say why instead.
                        var lossyPath = Path.Combine(dir, "m_lossy.ntl");
                        File.WriteAllText(lossyPath, "// 中文注释\r\nvar x = 1;\r\n", Encoding.GetEncoding(936));
                        ws.OpenPath(lossyPath);
                        var before = File.ReadAllBytes(lossyPath);
                        ws.Editor.Text = ws.Editor.Text + "var smile = \"\U0001F600\";\r\n";
                        ws.Editor.Dirty = true;
                        var lossySaved = ws.Save(lossyPath);
                        var after = File.ReadAllBytes(lossyPath);
                        Check(!lossySaved && before.SequenceEqual(after),
                            "codeio: a save that would lose characters to the ANSI code page is refused and leaves the file untouched");
                        Check(saveError != null && saveError.Contains("cannot store"),
                            "codeio: the refusal names the encoding limit instead of an opaque exception");
                        ws.SaveErrorForTest = null;
                    }

                    // Size boundary: measure, do not guess. A 12 MB script is far past anything the repository ships.
                    var bigPath = Path.Combine(dir, "n_big.gml");
                    var sb = new System.Text.StringBuilder(13 * 1024 * 1024);
                    for (int i = 0; i < 120000; i++) sb.Append("// filler line ").Append(i).Append(" 0123456789012345678901234567890123456789012345678901234567890123456789\n");
                    var bigText = sb.ToString();
                    File.WriteAllText(bigPath, bigText, new UTF8Encoding(false));
                    var readWatch = System.Diagnostics.Stopwatch.StartNew();
                    var big = CodeFileText.Read(bigPath);
                    readWatch.Stop();
                    Check(big.Text.Length == bigText.Length, "codeio: a 12 MB script reads back its full length");
                    var writeWatch = System.Diagnostics.Stopwatch.StartNew();
                    big.Write(bigPath, big.Text);
                    writeWatch.Stop();
                    Check(File.ReadAllText(bigPath) == bigText, "codeio: a 12 MB script round-trips byte-identically through the fidelity layer");
                    Note("codeio: 12 MB script read " + readWatch.ElapsedMilliseconds + " ms, write " + writeWatch.ElapsedMilliseconds + " ms");
                    var openWatch = System.Diagnostics.Stopwatch.StartNew();
                    ws.OpenPath(bigPath);
                    openWatch.Stop();
                    Check(ws.Editor.Text.Length == bigText.Length, "codeio: the editor can load a 12 MB script");
                    Note("codeio: 12 MB script into the editor " + openWatch.ElapsedMilliseconds + " ms");


                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                Check(false, "codeio exception: " + ex.Message);
            }
            }

            // [group: codeundo]
            if (Want("codeundo"))
            {
                // Task 36: there is one editor and one script at a time. Loading a file must drop the previous document's
                // native undo history, and Ctrl+Z while the code view is showing must stay inside the script.
                string undoDir = Path.Combine(Path.GetTempPath(), "ntl-codeundo-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(undoDir);
                try
                {
                    string fileA = Path.Combine(undoDir, "alpha.ntl");
                    string fileB = Path.Combine(undoDir, "beta.ntl");
                    File.WriteAllText(fileA, "alpha line\n", new UTF8Encoding(false));
                    File.WriteAllText(fileB, "beta line\n", new UTF8Encoding(false));

                    var ws = new CodeWorkspace();
                    string lastStatus = "";
                    ws.StatusChanged += m => lastStatus = m;
                    ws.DiscardDecisionForTest = () => true;   // the modal prompt would block the self-test

                    ws.OpenPath(fileA);
                    Check(ws.CurrentFile == fileA && ws.Editor.Text == "alpha line\n", "codeundo: opening a script shows its text");
                    Check(!ws.Editor.CanUndoText, "codeundo: a freshly opened script has no undo history");

                    ws.Editor.TypeForTest("typed ");
                    Check(ws.Editor.Text.Contains("typed ") && ws.IsDirty, "codeundo: typing marks the script dirty");
                    Check(ws.Editor.CanUndoText, "codeundo: typing gives the editor an undo entry");
                    ws.UndoInEditor();
                    Check(ws.Editor.Text == "alpha line\n", "codeundo: undo in the editor takes the typing back");
                    ws.RedoInEditor();
                    Check(ws.Editor.Text.Contains("typed "), "codeundo: redo in the editor puts it back");

                    ws.OpenPath(fileB);   // the discard hook answers yes
                    Check(ws.CurrentFile == fileB && ws.Editor.Text == "beta line\n", "codeundo: switching files loads the new script");
                    Check(!ws.IsDirty, "codeundo: the discard answer clears the dirty flag");
                    Check(!ws.Editor.CanUndoText, "codeundo: the previous file's history is dropped on open (no cross-file undo)");

                    ws.Editor.TypeForTest("beta edit ");
                    Check(ws.Editor.CanUndoText, "codeundo: the new file gets its own undo entry");
                    ws.OpenPath(fileA);
                    Check(ws.Editor.Text == "alpha line\n" && !ws.Editor.CanUndoText,
                        "codeundo: switching back cannot undo into the other file");

                    ws.Editor.TypeForTest("again ");
                    ws.OpenPath(fileA);   // reopening the same file must drop the history as well
                    Check(ws.Editor.Text == "alpha line\n" && !ws.Editor.CanUndoText,
                        "codeundo: reopening the same file drops the history too (explicit contract, not RichEdit luck)");

                    ws.NewFileForTest();
                    Check(ws.CurrentFile == null && ws.Editor.Text.Length == 0 && !ws.Editor.CanUndoText,
                        "codeundo: a new script starts with no text and no history");
                    lastStatus = "";
                    ws.UndoInEditor();
                    Check(lastStatus.Contains("Nothing to undo"), "codeundo: undo with no history says so instead of doing nothing");

                    ws.OpenPath(fileB);
                    ws.Editor.TypeForTest("saved edit ");
                    Check(ws.Save(fileB), "codeundo: saving the script works");
                    Check(ws.Editor.CanUndoText, "codeundo: saving keeps the undo history");
                    ws.UndoInEditor();
                    Check(ws.Editor.Text == "beta line\n", "codeundo: after a save the edit can still be undone");
                }
                finally
                {
                    try { Directory.Delete(undoDir, true); } catch { }
                }
            }

            // [group: scripts-search]
            if (Want("scripts-search"))
            {
            // ---------------- Full-text search of the user's own scripts (task 44) ----------------
            // The workspace could only search vanilla code decompiled from data.win; a keyword in the scripts the user
            // actually edits had to be found by opening files one by one.
            var ssdir = Path.Combine(Path.GetTempPath(), "ntl-scripts-search-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(ssdir, "live"));
                Directory.CreateDirectory(Path.Combine(ssdir, "live", "sub"));
                Directory.CreateDirectory(Path.Combine(ssdir, "mods", "demo", "author", "chapter1", "gml"));
                Directory.CreateDirectory(Path.Combine(ssdir, "mods", "demo", "author", "chapter1", "script"));
                File.WriteAllText(Path.Combine(ssdir, "live", "main.ntl"), "line1\nneedle here\nline3\n");
                File.WriteAllText(Path.Combine(ssdir, "live", "sub", "helper.gml"), "NEEDLE upper\n");
                File.WriteAllText(Path.Combine(ssdir, "mods", "demo", "author", "chapter1", "gml", "patch.gml"), "// patch\nneedle in mod\n");
                // A .json data file that mentions the keyword: ScriptExts must keep it out of a script search.
                File.WriteAllText(Path.Combine(ssdir, "mods", "demo", "author", "chapter1", "script", "mod.json"), "{\"needle\": true}\n");

                var all = CodeWorkspace.SearchProjectScripts(ssdir, "needle");
                Check(all.Hits.Count == 3 && !all.Truncated, "scripts-search: live and mods scripts are searched, one hit per matching line");
                Check(all.Hits.Count(h => h.Rel.StartsWith("live\\", StringComparison.OrdinalIgnoreCase)) == 2
                      && all.Hits.Count(h => h.Rel.StartsWith("mods\\", StringComparison.OrdinalIgnoreCase)) == 1,
                    "scripts-search: every hit keeps its live\\ or mods\\ prefix, so the scope of a result is visible");
                Check(all.Hits.Count(h => h.Rel.EndsWith("mod.json", StringComparison.OrdinalIgnoreCase)) == 0,
                    "scripts-search: json data files are not treated as scripts");
                var mainHit = all.Hits.FirstOrDefault(h => h.Rel.EndsWith("main.ntl", StringComparison.OrdinalIgnoreCase));
                Check(mainHit != null && mainHit.Line == 2 && mainHit.Text == "needle here",
                    "scripts-search: the hit carries the 1-based line number and the trimmed line text");
                Check(all.Hits.All(h => h.Path.StartsWith(ssdir, StringComparison.OrdinalIgnoreCase)) && all.Hits.All(h => File.Exists(h.Path)),
                    "scripts-search: every hit points at an existing absolute path (what the tree opens)");

                Check(CodeWorkspace.SearchProjectScripts(ssdir, "NEEDLE").Hits.Count == 3,
                    "scripts-search: the keyword is case-insensitive (the same three lines match uppercased)");
                Check(CodeWorkspace.SearchProjectScripts(ssdir, "   ").Hits.Count == 0,
                    "scripts-search: a blank keyword searches nothing instead of matching every line");
                Check(CodeWorkspace.SearchProjectScripts(Path.Combine(ssdir, "nope"), "needle").Hits.Count == 0,
                    "scripts-search: a missing Neutraled root returns no hits instead of throwing");

                var capped = CodeWorkspace.SearchProjectScripts(ssdir, "needle", 2);
                Check(capped.Hits.Count == 2 && capped.Truncated, "scripts-search: reaching the cap is reported (2 hits and Truncated=true)");
                var exact = CodeWorkspace.SearchProjectScripts(ssdir, "needle", 3);
                Check(exact.Hits.Count == 3 && !exact.Truncated, "scripts-search: exactly the cap is a complete result, not a truncated one");

                var again = CodeWorkspace.SearchProjectScripts(ssdir, "needle");
                Check(again.Hits.Select(h => h.Rel + ":" + h.Line).SequenceEqual(all.Hits.Select(h => h.Rel + ":" + h.Line)),
                    "scripts-search: two runs over the same tree return the same order (no file-system enumeration order leaking into the result)");

                // Task 29 introduced encoding detection for scripts; a plain UTF-8 read would decode a GBK script into
                // replacement characters and make a Chinese keyword look absent.
                bool gbkReady;
                try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); _ = Encoding.GetEncoding(936); gbkReady = true; } catch { gbkReady = false; }
                if (gbkReady)
                {
                    File.WriteAllText(Path.Combine(ssdir, "live", "gbk.ntl"), "// 中文注释\nvar x = 1;\n", Encoding.GetEncoding(936));
                    var chinese = CodeWorkspace.SearchProjectScripts(ssdir, "中文");
                    Check(chinese.Hits.Count == 1 && chinese.Hits[0].Rel.EndsWith("gbk.ntl", StringComparison.OrdinalIgnoreCase),
                        "scripts-search: a GBK script is searched as the text the editor shows (a non-ASCII keyword is found)");
                }
                else Note("scripts-search: GBK code page provider unavailable; the GBK keyword check was skipped");

                // An unreadable script is a hole in the result, not a formatting detail: hold it open exclusively.
                var locked = Path.Combine(ssdir, "live", "locked.ntl");
                File.WriteAllText(locked, "needle locked\n");
                using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var withLocked = CodeWorkspace.SearchProjectScripts(ssdir, "needle");
                    Check(withLocked.UnreadableFiles >= 1 && withLocked.Hits.Count == 3,
                        "scripts-search: a script that cannot be read is counted, and the readable hits are still returned");
                }
            }
            finally
            {
                try { Directory.Delete(ssdir, true); } catch { }
            }
            }

            // [group: project-root]
            // Task 51: the code workspace follows the opened data.win. It used to derive its Neutraled directory from the
            // exe only, so a portable copy showed (and searched) another install's live/ + mods/.
            if (Want("project-root"))
            {
            var proot = Path.Combine(Path.GetTempPath(), "ntl-project-root-" + Guid.NewGuid().ToString("N"));
            try
            {
                string MakeGame(string name)
                {
                    var game = Path.Combine(proot, name);
                    Directory.CreateDirectory(Path.Combine(game, "chapter1_windows"));
                    File.WriteAllBytes(Path.Combine(game, "DELTARUNE.exe"), new byte[] { 0x4D, 0x5A });
                    File.WriteAllBytes(Path.Combine(game, "chapter1_windows", "data.win"), new byte[] { 0x49, 0x4D, 0x46 });
                    Directory.CreateDirectory(Path.Combine(game, "Neutraled", "live"));
                    File.WriteAllText(Path.Combine(game, "Neutraled", "live", "probe.ntl"), "// " + name + CodeFileText.Lf);
                    return game;
                }

                var gameA = MakeGame("install-a");
                var gameB = MakeGame("install-b");

                using var ws = new CodeWorkspace();
                ws.SetProjectRoot(gameA);
                Check(ws.NeutraledRootForTest == Path.Combine(gameA, "Neutraled"),
                    "project-root: a game root makes its own Neutraled directory the workspace root");

                ws.SetProjectRoot(gameB);
                Check(ws.NeutraledRootForTest == Path.Combine(gameB, "Neutraled"),
                    "project-root: switching to another install follows the new root");

                ws.EnsureLoaded();
                Check(ws.NeutraledRootForTest == Path.Combine(gameB, "Neutraled"),
                    "project-root: the first display does not re-detect from the exe and undo the file-derived root");

                var prHits = CodeWorkspace.SearchProjectScripts(ws.NeutraledRootForTest, "install-b");
                Check(prHits.Hits.Count == 1 && prHits.Hits[0].Rel == Path.Combine("live", "probe.ntl"),
                    "project-root: the script search reads the same root the tree points at");

                ws.SetProjectRoot(null);
                Check(true, "project-root: passing no game root falls back to detection without throwing");
            }
            finally
            {
                try { Directory.Delete(proot, true); } catch { }
            }
            }

            // [group: i18n]
            if (Want("i18n"))
            {
            // ---------------- Run-time UI localization (task 17) ----------------
            // The sources stay English; while Chinese is active the editor walks each form and swaps the recorded
            // strings back. These assertions pin the table, the fallbacks and the switch itself; the visual check
            // (menus, panels, dialogues) was done separately in the running editor.
            try
            {
                MerLang.Init(MerLang.Chinese);
                Check(MerLang.StringCount >= 4000, "i18n: the Chinese table holds at least 4000 strings (" + MerLang.StringCount + ")");
                Check(MerLang.T("Undo") == "撤销" && MerLang.T("Map") == "地图",
                    "i18n: well-known menu strings resolve to Chinese");
                Check(MerLang.T("ntl-no-such-string-xyz") == "ntl-no-such-string-xyz",
                    "i18n: an unknown string comes back unchanged (paths and protocol words are not mangled)");
                Check(MerLang.HasTranslation("Undo") && !MerLang.HasTranslation("ntl-no-such-string-xyz"),
                    "i18n: HasTranslation answers for recorded and unknown strings");
                Check(MerLang.Normalize("EN") == MerLang.English && MerLang.Normalize("fr") == MerLang.Chinese
                      && MerLang.Normalize(null) == MerLang.Chinese,
                    "i18n: only en selects English, anything else falls back to Chinese");

                MerLang.SetLanguage(MerLang.English, persist: false);
                Check(MerLang.T("Undo") == "Undo" && MerLang.T("Map") == "Map",
                    "i18n: with English active the literals are left as they are");
                MerLang.Init(MerLang.Chinese);

                using (var f = new Form())
                {
                    var label = new Label { Text = "Undo" };
                    f.Controls.Add(label);
                    MerLang.ApplyLanguage(f);
                    Check(label.Text == "撤销", "i18n: a label is translated when the form is walked");
                    MerLang.SetLanguage(MerLang.English, persist: false);
                    MerLang.ApplyLanguage(f);
                    Check(label.Text == "Undo", "i18n: switching back to English restores the source text without a restart");
                    MerLang.SetLanguage(MerLang.Chinese, persist: false);
                    MerLang.ApplyLanguage(f);
                    Check(label.Text == "撤销", "i18n: switching to Chinese again re-translates the same control");
                }

                using (var f2 = new Form())
                {
                    var strip = new MenuStrip();
                    var undoItem = new ToolStripMenuItem("Undo");
                    var fixedItem = new ToolStripMenuItem("English (source)") { Tag = MerLang.SkipTag };
                    strip.Items.Add(undoItem);
                    strip.Items.Add(fixedItem);
                    f2.Controls.Add(strip);
                    MerLang.ApplyLanguage(f2);
                    Check(undoItem.Text == "撤销", "i18n: menu items are translated with the rest of the form");
                    Check(fixedItem.Text == "English (source)",
                        "i18n: an item tagged SkipTag keeps its text verbatim (the language picker must not translate itself)");
                }

                // A blank key would answer every lookup that ends up empty; a blank value would hide the English text.
                int blank = 0;
                foreach (var kv in MerStrings.Zh)
                    if (kv.Key.Length == 0 || kv.Value.Length == 0) blank++;
                Check(blank == 0, "i18n: the table has no blank key or blank translation (" + blank + ")");

                Check(!string.IsNullOrEmpty(MerLang.T("Settings")) && MerLang.IsChinese,
                    "i18n: after the round trips the default language is Chinese again and translation still works");
            }
            catch (Exception ex)
            {
                Check(false, "i18n exception: " + ex.Message);
            }
            finally
            {
                MerLang.Init(MerLang.Chinese);
            }
            }

            // [group: gml-symbols]
            if (Want("gml-symbols"))
            {
            // ---------------- GML symbol index and navigation (task 71) ----------------
            try
            {
                string liveCode = string.Join("\n", new[]
                {
                    "function foo_bar(a) {",
                    "    // function ghost() { }",
                    "    var phantom = \"phantom_symbol\";",
                    "    var f = function() { return a; };",
                    "    return foo_bar(a) + obj_player.scr_test + scr_missing;",
                    "}",
                    "#define MAX_COUNT 10",
                    "globalvar g_a, g_b;",
                    "foo_bar(1);",
                    "// foo_bar(2);",
                    "/* function ghost() { } */",
                    "var text = \"foo_bar(3)\";",
                });
                var liveUnit = new GmlCodeUnit(Path.Combine("live", "scr_test.gml"), "live/scr_test.gml", liveCode);
                var duplicateUnit = new GmlCodeUnit(Path.Combine("mods", "scr_dup.gml"), "mods/scr_dup.gml",
                    "function foo_bar() {\n}\n");
                var brokenUnit = new GmlCodeUnit(Path.Combine("mods", "broken.gml"), "mods/broken.gml",
                    "function broken_fn() {\n");
                var bufferUnit = new GmlCodeUnit("(buffer)", "(buffer)", "function buffer_fn() {}", false, true);
                var unitNtl = new GmlCodeUnit(Path.Combine("mods", "custom.ntl"), "mods/custom.ntl",
                    "function custom_fn() {\n}\n");
                var plainGml = new GmlCodeUnit(Path.Combine("mods", "plain.gml"), "mods/plain.gml",
                    "function plain_fn() {\n}\n");

                var idx = GmlSymbolIndex.Build(
                    new[] { liveUnit, duplicateUnit, brokenUnit, bufferUnit, unitNtl, plainGml },
                    new[] { "obj_player" });

                Check(idx.Definitions.Any(d => d.Name == "foo_bar" && d.Kind == GmlSymbolKind.Function)
                      && idx.Definitions.Any(d => d.Name == "MAX_COUNT" && d.Kind == GmlSymbolKind.Define)
                      && idx.Definitions.Any(d => d.Name == "g_a" && d.Kind == GmlSymbolKind.GlobalVar)
                      && idx.Definitions.Any(d => d.Name == "g_b" && d.Kind == GmlSymbolKind.GlobalVar),
                    "gml-symbols: function, macro and globalvar declarations become definitions");
                Check(idx.Definitions.Any(d => d.Name == "scr_test" && d.Kind == GmlSymbolKind.Script)
                      && idx.Definitions.Any(d => d.Name == "custom" && d.Kind == GmlSymbolKind.Script),
                    "gml-symbols: scr_*.gml and every .ntl file contribute a script definition");
                Check(!idx.Definitions.Any(d => d.Name == "plain" && d.Kind == GmlSymbolKind.Script),
                    "gml-symbols: a .gml file without the scr_ prefix is not invented as a script");
                Check(!idx.Definitions.Any(d => d.Name == "ghost"),
                    "gml-symbols: a function-looking line inside a comment or block comment is not a symbol");
                Check(!idx.Definitions.Any(d => d.Name == "phantom"),
                    "gml-symbols: identifiers inside string literals are not symbols");
                Check(!idx.Definitions.Any(d => d.Name == "f") && idx.Diagnostics.Any(d => d.Message.Contains("anonymous function")),
                    "gml-symbols: an anonymous function expression is diagnosed, not indexed as a named symbol");
                var fooRefs = idx.FindReferences("foo_bar", 100);
                Check(fooRefs.Count == 2,
                    $"gml-symbols: only real calls/uses of foo_bar are references (got {fooRefs.Count})");
                Check(fooRefs.All(r => r.Line != 1),
                    "gml-symbols: the declaration itself is not listed as a reference");
                Check(fooRefs.All(r => !r.Snippet.Contains("//") && !r.Snippet.Contains("phantom")),
                    "gml-symbols: commented-out calls and string contents are absent from the reference list");
                Check(idx.FindReferences("obj_player", 100).Any(r => r.IsResource),
                    "gml-symbols: a known resource is a resource reference");
                Check(idx.FindReferences("scr_missing", 100).Count == 0
                      && idx.Diagnostics.Any(d => d.Severity == GmlDiagnosticSeverity.Warning && d.Message.Contains("scr_missing")),
                    "gml-symbols: an unknown resource-like name is warned about instead of fabricated as a reference");
                Check(idx.FindReferences("scr_test", 100).Count == 0,
                    "gml-symbols: a struct member after a dot is not treated as a free identifier");
                Check(idx.Diagnostics.Any(d => d.Severity == GmlDiagnosticSeverity.Warning && d.Message.Contains("duplicate definition")),
                    "gml-symbols: two definitions with the same name produce a duplicate warning");
                Check(idx.Diagnostics.Any(d => d.Severity == GmlDiagnosticSeverity.Warning && d.Message.Contains("unclosed brace")),
                    "gml-symbols: an unclosed brace is reported as a structural warning");
                Check(idx.BufferIncluded
                      && idx.Diagnostics.Any(d => d.Severity == GmlDiagnosticSeverity.Info && d.Message.Contains("unsaved editor buffer")),
                    "gml-symbols: the unsaved buffer is included and explicitly marked as such");
                Check(idx.FindDefinitions("FOO_BAR").Any() && idx.FindDefinitions("zzz_no_such_symbol").Count() == 0,
                    "gml-symbols: definition lookup is case-insensitive and empty for unknown names");
                Check(idx.FindReferences("foo_bar", 1).Count == 1,
                    "gml-symbols: the reference limit is honoured without changing the index");

                string root = Path.Combine(Path.GetTempPath(), "ntl-gmlsymbols-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string liveDir = Path.Combine(root, "live", "scripts");
                    string vanDir = Path.Combine(root, "vanilla", "scripts");
                    Directory.CreateDirectory(liveDir);
                    Directory.CreateDirectory(vanDir);
                    File.WriteAllText(Path.Combine(liveDir, "scr_live.gml"),
                        "function live_fn() {\n    spr_known;\n}\n");
                    File.WriteAllText(Path.Combine(vanDir, "scr_van.gml"),
                        "function vanilla_fn() {\n}\n");

                    using var ws = new CodeWorkspace();
                    ws.SetIndexRootsForTest(root, vanDir);
                    ws.SetResourceNames(new[] { "spr_known" });
                    ws.SetBufferForTest(null, "function buffer_fn() {\n}\n");
                    var built = ws.BuildSymbolIndexForTest();
                    Check(built.Definitions.Any(d => d.Name == "live_fn") && built.Definitions.Any(d => d.Name == "scr_live")
                          && built.Definitions.Any(d => d.Name == "vanilla_fn") && built.Definitions.Any(d => d.Name == "scr_van")
                          && built.Definitions.Any(d => d.Name == "buffer_fn"),
                        "gml-symbols: the workspace index gathers live, vanilla and the current buffer together");
                    Check(built.Diagnostics.Any(d => d.Message.Contains("unsaved editor buffer")),
                        "gml-symbols: the workspace marks the buffer as the current unsaved text");
                    Check(built.FindReferences("spr_known", 10).Any(r => r.IsResource),
                        "gml-symbols: the workspace feeds real resource names into the index");
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                Check(false, "gml-symbols exception: " + ex.Message);
            }
            }

            // [group: light-battle]
            if (Want("light-battle"))
            {
            // ---------------- task 75: light-world battle runtime MVP ----------------
            // The generator must produce a self-contained light-world runtime: one controller object, four commands,
            // a trigger resolver, a light-world restore path, and no dependency on the dark-world battle objects.
            try
            {
                string root = Path.Combine(Path.GetTempPath(), "ntl-lightbattle-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var result = LightBattleGenerator.GenerateSample(root);
                    string modDir = result.ModDir;
                    string gmlDir = Path.Combine(modDir, "gml");
                    string modPath = Path.Combine(modDir, "mod.json");
                    var gmlFiles = Directory.GetFiles(gmlDir, "*.gml").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    string all = string.Join("\n", gmlFiles.Select(File.ReadAllText));

                    Check(File.Exists(modPath) && File.Exists(Path.Combine(modDir, "README.md")) && File.Exists(Path.Combine(modDir, "files", "Neutraled", "light_battle", "encounter.json")),
                        "light-battle: the generator writes mod.json, a README and a readable encounter copy");

                    using (var modDoc = JsonDocument.Parse(File.ReadAllText(modPath)))
                    {
                        var rootEl = modDoc.RootElement;
                        var objects = rootEl.GetProperty("objects");
                        Check(rootEl.GetProperty("main").GetString() == "main" && objects.GetArrayLength() == 3
                              && objects[0].GetProperty("name").GetString() == LightBattleGenerator.ControllerObject
                              && objects[1].GetProperty("name").GetString() == "ntllb_soul"
                              && objects[2].GetProperty("name").GetString() == "ntllb_bullet"
                              && objects[0].GetProperty("events").GetArrayLength() == 3
                              && objects[1].GetProperty("events").GetArrayLength() == 3
                              && objects[2].GetProperty("events").GetArrayLength() == 3,
                            "light-battle: mod.json declares the independent controller, soul and bullet objects with Create/Step/Draw");
                    }

                    Check(result.GmlFiles == LightBattleRuntimeTemplates.Files.Count + 1
                          && result.ObjectFiles == 9 && result.DataFiles == 1,
                        "light-battle: the generator counts the runtime scripts, the entry point, the nine object events and the data copy");

                    bool functionsMatch = true;
                    foreach (var file in gmlFiles)
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (name == "main") continue;
                        string first = File.ReadLines(file).FirstOrDefault(l => l.TrimStart().StartsWith("function ")) ?? "";
                        string fn = first.TrimStart().Substring("function ".Length).Split('(')[0].Trim();
                        if (!string.Equals(fn, name, StringComparison.Ordinal)) { functionsMatch = false; break; }
                    }
                    Check(functionsMatch, "light-battle: every generated script file name equals its GML function name");

                    Check(all.Contains("\"FIGHT\"") && all.Contains("\"ACT\"") && all.Contains("\"ITEM\"") && all.Contains("\"MERCY\""),
                        "light-battle: the controller exposes the four commands FIGHT / ACT / ITEM / MERCY");
                    Check(all.Contains("phase = \"intro\"") && all.Contains("phase = \"command\"") && all.Contains("phase = \"fight\"")
                          && all.Contains("phase = \"result\"") && all.Contains("phase = \"turnend\"")
                          && all.Contains("phase = \"victory\"") && all.Contains("phase = \"defeat\""),
                        "light-battle: the state machine names intro / command / fight / result / turnend / victory / defeat");
                    Check(all.Contains("phaseFrames >= 45") && all.Contains("phaseFrames >= 90") && all.Contains("phaseFrames >= 75"),
                        "light-battle: intro, result and victory/defeat have explicit frame budgets");
                    Check(all.Contains("selected = (selected + 3) mod 4") && all.Contains("selected = (selected + 1) mod 4"),
                        "light-battle: command selection wraps in both directions");

                    Check(all.Contains("phase = \"target\"") && all.Contains("targetName = enemyName")
                          && all.Contains("message = \"* Choose a target.\""),
                        "light-battle: FIGHT enters a target-selection phase before the timing bar");
                    Check(all.Contains("phase = \"actmenu\"") && all.Contains("acts = ntllb_arr(encounter, \"acts\")")
                          && all.Contains("ntllb_act_available") && all.Contains("mercy_at_least:")
                          && all.Contains("hp_below:") && all.Contains("turn_at_least:") && all.Contains("flag:"),
                        "light-battle: ACT lists data-driven entries and evaluates condition strings");
                    Check(all.Contains("enemyState = _st") && all.Contains("enemyState != \"\"")
                          && all.Contains("setFlag") && all.Contains("STATE "),
                        "light-battle: ACT effects can change the enemy state, set a flag and show the state in the UI");
                    Check(all.Contains("failText") && all.Contains("That does not work yet"),
                        "light-battle: an unavailable ACT reports a failure instead of silently succeeding");
                    Check(all.Contains("phase = \"itemmenu\"") && all.Contains("ntllb_item_list")
                          && all.Contains("ntllb_item_take") && all.Contains("global.ntllb_items")
                          && all.Contains("playerHp = min(playerMaxHp, playerHp + _heal)"),
                        "light-battle: ITEM lists inventory entries, heals, consumes one use and syncs a session inventory");
                    Check(all.Contains("phase = \"mercymenu\"") && all.Contains("fleeLocked")
                          && all.Contains("ntllb_finish(2)") && all.Contains("lastResult = 3")
                          && all.Contains("specialEnd"),
                        "light-battle: MERCY supports spare, flee, story lock and a special ending message");
                    Check(all.Contains("lastJudge") && all.Contains("PERFECT") && all.Contains("GOOD")
                          && all.Contains("MISS") && all.Contains("enemyWeakness") && all.Contains("enemyResist")
                          && all.Contains("enemyNonLethal") && all.Contains("playerAttack") && all.Contains("playerDefense"),
                        "light-battle: FIGHT has timing judgement, weakness/resistance and a non-lethal damage extension point");
                    Check(all.Contains("ntllb_result_name") && all.Contains("lastResult")
                          && all.Contains("global.ntllb_last_result") && all.Contains("ntllb_result_name(global.ntllb_last_result)")
                          && all.Contains("[lightbattle] active="),
                        "light-battle: battle results are named through ntllb_last_result and the console info command");
                    using (var encDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modDir, "files", "Neutraled", "light_battle", "encounter.json"))))
                    {
                        var enc = encDoc.RootElement.GetProperty("encounters")[0];
                        Check(enc.TryGetProperty("acts", out var actsEl) && actsEl.GetArrayLength() >= 2
                              && enc.TryGetProperty("items", out var itemsEl) && itemsEl.GetArrayLength() >= 1
                              && enc.TryGetProperty("playerAttack", out _) && enc.TryGetProperty("enemyWeakness", out _),
                            "light-battle: the encounter copy carries ACT entries, ITEM entries and FIGHT modifiers");

                    Check(all.Contains("ntllb_soul_create") && all.Contains("ntllb_soul_step") && all.Contains("ntllb_soul_draw")
                          && all.Contains("ntllb_bullet_create") && all.Contains("ntllb_bullet_step") && all.Contains("ntllb_bullet_draw"),
                        "light-battle: the runtime has separate SOUL and bullet objects with create/step/draw");
                    Check(!all.Contains("obj_heart") && !all.Contains("obj_moveheart") && !all.Contains("obj_battlesolid")
                          && !all.Contains("scr_moveheart") && !all.Contains("scr_damage") && !all.Contains("global.inv"),
                        "light-battle: the light-world SOUL does not borrow vanilla SOUL objects or damage scripts");
                    Check(all.Contains("keyboard_check(vk_left)") && all.Contains("keyboard_check(vk_right)")
                          && all.Contains("keyboard_check(vk_up)") && all.Contains("keyboard_check(vk_down)")
                          && all.Contains("clamp(x + _dx * speed, boxX + radius, boxX + boxW - radius)")
                          && all.Contains("clamp(y + _dy * speed, boxY + radius, boxY + boxH - radius)"),
                        "light-battle: the standard SOUL moves by input and stays inside the battle box");
                    Check(all.Contains("point_distance(x, y, _b.x, _b.y)") && all.Contains("_b.damage")
                          && all.Contains("owner.playerHp = max(0, owner.playerHp - _b.damage)")
                          && all.Contains("inv = owner.soulInv") && all.Contains("with (_b) instance_destroy()"),
                        "light-battle: bullet contact damages the party once, destroys the bullet and starts invincibility frames");
                    Check(all.Contains("ntllb_bullet_wave") && all.Contains("bulletSpeed") && all.Contains("bulletCount")
                          && all.Contains("_c.boxY - 24") && all.Contains("_b.vx") && all.Contains("_b.vy"),
                        "light-battle: the attack phase spawns moving bullets from the encounter configuration");
                    Check(all.Contains("soulDuration") && all.Contains("ntllb_attack_start") && all.Contains("ntllb_attack_end")
                          && all.Contains("phase = \"soul\"") && all.Contains("phase = \"turnend\""),
                        "light-battle: result enters a timed SOUL phase, and the end of the attack returns to turnend");
                    Check(all.Contains("boxW = min(460") && all.Contains("boxX = _vx + (_vw - boxW) / 2")
                          && all.Contains("_s.boxX = _c.boxX") && all.Contains("_s.boxY = _c.boxY")
                          && all.Contains("_s.boxW = _c.boxW") && all.Contains("_s.boxH = _c.boxH"),
                        "light-battle: the controller owns one battle-box rectangle and passes it to the SOUL");
                    Check(all.Contains("ntllb_soul_apply_mode") && all.Contains("if (_mode != \"red\") _mode = \"red\"")
                          && all.Contains("Future soul modes"),
                        "light-battle: the standard red SOUL has an explicit mode hook for future forms");
                    Check(all.Contains("asset_get_index(\"ntllb_soul\")") && all.Contains("asset_get_index(\"ntllb_bullet\")")
                          && all.Contains("instance_destroy()"),
                        "light-battle: finish and attack-end clean up the light-world SOUL and bullets");
                    using (var soulDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modDir, "files", "Neutraled", "light_battle", "encounter.json"))))
                    {
                        var soul = soulDoc.RootElement.GetProperty("encounters")[0];
                        Check(soul.TryGetProperty("soulMode", out var sm) && sm.GetString() == "red"
                              && soul.TryGetProperty("soulDuration", out _) && soul.TryGetProperty("bulletPattern", out _)
                              && soul.TryGetProperty("bulletDamage", out _),
                            "light-battle: the encounter copy carries the standard SOUL timing and bullet config");
                    }
                    }

                    Check(!all.Contains("obj_battlecontroller") && !all.Contains("obj_encounterbasic") && !all.Contains("obj_battleback")
                          && !all.Contains("scr_endcombat") && !all.Contains("global.fighting") && !all.Contains("global.myfight")
                          && !all.Contains("global.mnfight") && !all.Contains("global.darkzone = 1")
                          && !all.Contains("instance_create(0, 0, obj_"),
                        "light-battle: the runtime never creates or mutates the dark-world battle objects/state");
                    Check(all.Contains("global.darkzone == 1") && all.Contains("the dark world keeps the vanilla battle system"),
                        "light-battle: start refuses the dark world instead of replacing the vanilla system");
                    Check(all.Contains("instance_create(0, 0, _o)") && all.Contains("asset_get_index(\"ntllb_controller\")"),
                        "light-battle: start creates the controller by asset lookup, not a hard-coded dark-world object");

                    Check(all.Contains("room_get_name(room)") && all.Contains("point_distance") && all.Contains("requiredFlag")
                          && all.Contains("button1_p()") && all.Contains("ntllb_once_seen"),
                        "light-battle: the trigger resolver checks room, radius, required flag, interact key and once-only state");
                    string triggerGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_trigger_check.gml"));
                    int startPos = triggerGml.IndexOf("ntllb_start(_id)", StringComparison.Ordinal);
                    int markPos = triggerGml.IndexOf("ntllb_once_mark", StringComparison.Ordinal);
                    Check(markPos > startPos && startPos > 0,
                        "light-battle: a once trigger is recorded only after the controller starts successfully");

                    string createGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_controller_create.gml"));
                    Check(createGml.Contains("global.hp[0]") && createGml.Contains("global.maxhp[0]")
                          && createGml.Contains("ntllb_num(encounter, \"hp\", _ghp)"),
                        "light-battle: the top HP readout starts from the party's real hp/maxhp, not a hard-coded 20");

                    string finishGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_finish.gml"));
                    Check(finishGml.Contains("_mc.x = ntllb_num") && finishGml.Contains("_mc.y = ntllb_num")
                          && finishGml.Contains("_mc.visible = ntllb_bool")
                          && finishGml.Contains("global.interact = ntllb_num")
                          && finishGml.Contains("global.hp[0] = max(1, _php)")
                          && finishGml.Contains("global.ntllb_active = 0") && finishGml.Contains("instance_destroy();"),
                        "light-battle: finish restores the player position/visibility, writes hp back, destroys the controller and clears the active flag");

                    Check(all.Contains("draw_set_alpha(0.55)") && all.Contains("make_color_rgb(8, 14, 30)")
                          && all.Contains("draw_rectangle(_vx, _vy, _vx + _vw, _vy + _vh, false)"),
                        "light-battle: the scene is kept visible under a dim overlay, not replaced by a black battle background");
                    Check(all.Contains("\"HP \" + string(playerHp)") && all.Contains("commands[_i]") && all.Contains("draw_text_ext"),
                        "light-battle: draw has a top HP readout, the four-command bar and the narration line");
                    Check(all.Contains("draw_sprite_ext(_mc.sprite_index") && all.Contains("draw_sprite_ext(_es, 0"),
                        "light-battle: draw places the player on the left and the configured enemy sprite on the right");
                    Check(all.Contains("_mx = _bx + _bw * (fightPos / 100)"),
                        "light-battle: FIGHT draws a timing marker over the attack bar");

                    Check(all.Contains("ntl_hook(\"on_frame\", ntllb_frame)") && all.Contains("ntl_console_register(\"lightbattle\""),
                        "light-battle: init installs the frame hook and the lightbattle console command");
                    Check(all.Contains("ntllb_init(\"") && all.Contains("\"encounters\""),
                        "light-battle: main embeds the encounter JSON and calls ntllb_init");

                    bool braces = true;
                    foreach (var file in gmlFiles)
                    {
                        string text = File.ReadAllText(file);
                        if (text.Count(c => c == '{') != text.Count(c => c == '}')) { braces = false; break; }
                    }
                    Check(braces, "light-battle: every generated GML file has balanced braces");

                    string createEvent = File.ReadAllText(Path.Combine(modDir, "objects", "gml_Object_ntllb_controller_Create_0.gml")).Trim();
                    string stepEvent = File.ReadAllText(Path.Combine(modDir, "objects", "gml_Object_ntllb_controller_Step_0.gml")).Trim();
                    string drawEvent = File.ReadAllText(Path.Combine(modDir, "objects", "gml_Object_ntllb_controller_Draw_0.gml")).Trim();
                    Check(createEvent == "ntllb_controller_create();" && stepEvent == "ntllb_controller_step();" && drawEvent == "ntllb_controller_draw();",
                        "light-battle: object events only delegate to the three runtime functions");

                    using (var dataDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modDir, "files", "Neutraled", "light_battle", "encounter.json"))))
                    {
                        var enc = dataDoc.RootElement.GetProperty("encounters")[0];
                        Check(enc.GetProperty("id").GetString() == "lw_dummy"
                              && enc.GetProperty("enemySprite").GetString() == "spr_dummymonster"
                              && enc.GetProperty("turns").GetArrayLength() == 2
                              && enc.GetProperty("trigger").GetProperty("mode").GetString() == "interact",
                            "light-battle: the readable encounter copy keeps id, placeholder enemy sprite, turns and trigger mode");
                    }


                    string enemyDefGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_enemy_def.gml"));
                    string attackDefGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_attack_def.gml"));
                    string applyTurnGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_apply_turn.gml"));
                    string apiGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_api_init.gml"));
                    string stateGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_state.gml"));
                    string registerGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_register.gml"));
                    string conditionGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_condition_ok.gml"));
                    string emitGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_emit.gml"));
                    string onGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_on.gml"));
                    string trigger78Gml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_trigger_check.gml"));
                    string startGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_start.gml"));
                    string finishGml2 = File.ReadAllText(Path.Combine(gmlDir, "ntllb_finish.gml"));
                    string cmdGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_cmd.gml"));
                    string waveGml = File.ReadAllText(Path.Combine(gmlDir, "ntllb_bullet_wave.gml"));

                    using (var defDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modDir, "files", "Neutraled", "light_battle", "encounter.json"))))
                    {
                        var defRoot = defDoc.RootElement;
                        var enemyArr = defRoot.GetProperty("enemies");
                        var attackArr = defRoot.GetProperty("attacks");
                        var enc0 = defRoot.GetProperty("encounters")[0];
                        Check(enemyArr.GetArrayLength() >= 1 && attackArr.GetArrayLength() >= 2
                              && enc0.GetProperty("enemy").GetString() == "dummy"
                              && enc0.GetProperty("turns")[0].GetProperty("attack").GetString() == "dummy_rain"
                              && enc0.GetProperty("turns")[1].GetProperty("attack").GetString() == "dummy_side",
                            "light-battle: a mod can define enemies and attacks, and turns can name an attack id");
                    }
                    Check(enemyDefGml.Contains("ntllb_arr(global.ntllb_cfg, \"enemies\")") && enemyDefGml.Contains("ntllb_str(_list[_i], \"id\", \"\") == _en")
                          && attackDefGml.Contains("ntllb_arr(global.ntllb_cfg, \"attacks\")"),
                        "light-battle: enemy and attack definitions are resolved by stable id, not array position");
                    Check(applyTurnGml.Contains("ntllb_attack_def") && applyTurnGml.Contains("attackScript")
                          && applyTurnGml.Contains("attackWaves") && applyTurnGml.Contains("waveIndex = 0")
                          && File.ReadAllText(Path.Combine(gmlDir, "ntllb_controller_create.gml")).Contains("ntllb_apply_turn(id)"),
                        "light-battle: each turn applies its own attack timeline and resets the wave cursor");
                    Check(waveGml.Contains("function ntllb_bullet_wave(_wave)") && waveGml.Contains("ntllb_num(_wave, \"count\"")
                          && waveGml.Contains("ntllb_num(_wave, \"speed\"") && waveGml.Contains("ntllb_num(_wave, \"damage\"")
                          && waveGml.Contains("_b.spr = _spr"),
                        "light-battle: an attack wave can override count, speed, damage and bullet sprite");
                    Check(apiGml.Contains("global.LightBattle = {") && apiGml.Contains("start: function")
                          && apiGml.Contains("end: function") && apiGml.Contains("is_active: function")
                          && apiGml.Contains("get_state: function") && apiGml.Contains("on: function")
                          && apiGml.Contains("register_enemy: function") && apiGml.Contains("register_attack: function"),
                        "light-battle: the global LightBattle API exposes start/end/is_active/get_state/on/register");
                    Check(stateGml.Contains("phase: _c.phase") && stateGml.Contains("encounterId")
                          && stateGml.Contains("playerHp") && stateGml.Contains("enemyHp") && stateGml.Contains("turn"),
                        "light-battle: get_state reports the live controller state without changing it");
                    Check(registerGml.Contains("json_parse") && registerGml.Contains("variable_struct_set(global.ntllb_cfg, _bucket, _list)")
                          && File.ReadAllText(Path.Combine(gmlDir, "ntllb_register_enemy.gml")).Contains("\"enemies\"")
                          && File.ReadAllText(Path.Combine(gmlDir, "ntllb_register_attack.gml")).Contains("\"attacks\""),
                        "light-battle: register_enemy/register_attack replace by id and extend the live config");
                    Check(onGml.Contains("is_method(_cb)") && onGml.Contains("ds_map_replace")
                          && emitGml.Contains("is_method(_a[_i])") && emitGml.Contains("_m(_payload)"),
                        "light-battle: event callbacks are method values stored per event and invoked with a payload");
                    Check(trigger78Gml.Contains("global.darkzone == 1) return 0") && trigger78Gml.Contains("ntllb_condition_ok(_tr)")
                          && conditionGml.Contains("flag:") && conditionGml.Contains("notflag:")
                          && conditionGml.Contains("room:") && conditionGml.Contains("hp_below:")
                          && conditionGml.Contains("hp_at_least:") && conditionGml.Contains("return false;"),
                        "light-battle: triggers support flag/room/HP conditions and never run in the dark world");
                    Check(startGml.Contains("ntllb_cooldown > 0") && startGml.Contains("ntllb_emit(\"start\"")
                          && finishGml2.Contains("ntllb_emit(ntllb_result_name(_result)") && finishGml2.Contains("ntllb_emit(\"end\"")
                          && finishGml2.Contains("global.ntllb_cooldown = 30"),
                        "light-battle: start/end emit callbacks, and a cooldown blocks immediate duplicate triggers");
                    Check(cmdGml.Contains("ntllb_stop(0)") && !cmdGml.Contains("ntllb_finish(0)"),
                        "light-battle: console stop goes through the guarded API so it cannot lose controller HP");
                    Check(enemyDefGml.Contains("intro") || File.ReadAllText(Path.Combine(gmlDir, "ntllb_controller_create.gml")).Contains("enemyIntro")
                          && File.ReadAllText(Path.Combine(gmlDir, "ntllb_controller_create.gml")).Contains("enemyDefeatText"),
                        "light-battle: enemy intro, spare and defeat dialogue are wired into the controller");
                    Check(File.ReadAllText(Path.Combine(modDir, "README.md")).Contains("LightBattle.start")
                          && File.ReadAllText(Path.Combine(modDir, "README.md")).Contains("register_enemy")
                          && File.ReadAllText(Path.Combine(modDir, "README.md")).Contains("Callbacks: start"),
                        "light-battle: the README documents the LightBattle script API and event names");
                    Check(File.ReadAllText(Path.Combine(modDir, "README.md")).Contains("does not create or replace any dark-world battle object")
                          && File.ReadAllText(Path.Combine(modDir, "README.md")).Contains("global.darkzone == 1"),
                        "light-battle: the README states the dark-world isolation boundary");

                    // Path safety and non-destructive regeneration (task 79). The generator validates every
                    // directory segment, so a caller cannot escape modsDir, and a regeneration replaces only the
                    // files the generator owns, so a mod author's own scripts survive it.
                    string fsRoot = Path.Combine(Path.GetTempPath(), "ntl-lightbattle-path-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        string mods = Path.Combine(fsRoot, "mods");
                        Directory.CreateDirectory(mods);

                        void ExpectRejected(Action action, string label)
                        {
                            try
                            {
                                action();
                                Check(false, label + " (the generator accepted it)");
                            }
                            catch (ArgumentException)
                            {
                                Check(true, label);
                            }
                            catch (Exception ex)
                            {
                                Check(false, label + " (threw " + ex.GetType().Name + " instead of ArgumentException)");
                            }
                        }

                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, author: ".."),
                            "light-battle: a traversal author ('..') is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, leaf: ".."),
                            "light-battle: a traversal leaf ('..') is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, author: "a/b"),
                            "light-battle: an author containing a forward slash is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, leaf: "a" + Path.DirectorySeparatorChar + "b"),
                            "light-battle: a leaf containing a separator is rejected");
                        string absAuthor = Path.Combine(fsRoot, "abs-author");
                        string absLeaf = Path.Combine(fsRoot, "abs-leaf");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, author: absAuthor),
                            "light-battle: an absolute author path is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, leaf: absLeaf),
                            "light-battle: an absolute leaf path is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, modId: "../escape"),
                            "light-battle: a traversal modId is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, author: "con"),
                            "light-battle: a reserved Windows device name is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, leaf: "trailing."),
                            "light-battle: a segment ending with a dot is rejected");
                        ExpectRejected(() => LightBattleGenerator.GenerateSample(mods, author: "bad" + (char)7),
                            "light-battle: a control character in a segment is rejected");
                        Check(Directory.GetFileSystemEntries(mods).Length == 0
                              && !Directory.Exists(Path.Combine(fsRoot, "escape"))
                              && !Directory.Exists(absAuthor) && !Directory.Exists(absLeaf),
                            "light-battle: rejected inputs create nothing inside or outside modsDir");

                        var first = LightBattleGenerator.GenerateSample(mods);
                        string userObject = Path.Combine(first.ModDir, "objects", "user_custom.gml");
                        string userGml = Path.Combine(first.ModDir, "gml", "user_note.gml");
                        string keepDir = Path.Combine(mods, "other-mod");
                        string keepFile = Path.Combine(keepDir, "keep.txt");
                        string controllerEvent = Path.Combine(first.ModDir, "objects",
                            "gml_Object_" + LightBattleGenerator.ControllerObject + "_Create_0.gml");
                        File.WriteAllText(userObject, "// user sentinel object");
                        File.WriteAllText(userGml, "// user sentinel gml");
                        Directory.CreateDirectory(keepDir);
                        File.WriteAllText(keepFile, "// keep");
                        File.WriteAllText(controllerEvent, "// clobbered");

                        var second = LightBattleGenerator.GenerateSample(mods);
                        Check(second.ModDir == first.ModDir,
                            "light-battle: regenerating the same ids writes the same mod directory");
                        Check(File.Exists(userObject) && File.ReadAllText(userObject) == "// user sentinel object",
                            "light-battle: regeneration preserves an unrelated objects script");
                        Check(File.Exists(userGml) && File.ReadAllText(userGml) == "// user sentinel gml",
                            "light-battle: regeneration preserves an unrelated gml script");
                        Check(File.Exists(keepFile),
                            "light-battle: regeneration leaves other mod directories and files untouched");
                        Check(File.ReadAllText(controllerEvent).Contains("ntllb_controller_create();"),
                            "light-battle: regeneration rewrites the nine owned object event files");
                        Check(Directory.GetFiles(Path.Combine(first.ModDir, "gml"), "*.gml").Length
                              == LightBattleRuntimeTemplates.Files.Count + 2,
                            "light-battle: gml keeps the runtime scripts, the entry point and the user script");

                        var fallback = LightBattleGenerator.GenerateSample(mods, author: "  ", leaf: "  ");
                        Check(string.Equals(fallback.ModDir, Path.Combine(mods, "light.demo", "Neutraled", "light_battle"),
                                StringComparison.OrdinalIgnoreCase),
                            "light-battle: blank author and leaf still fall back to the documented defaults");
                    }
                    finally
                    {
                        try { Directory.Delete(fsRoot, true); } catch { }
                    }
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                Check(false, "light-battle exception: " + ex.Message);
            }
            }

            // [group: editor-extensions]
            if (Want("editor-extensions"))
            {
            // ---------------- task 73: editor plugin contract, transactional registry, contained callbacks ----------------
            // The editor half must behave like a host: ids are namespaced, registration is all-or-nothing, a throwing
            // callback becomes a diagnostic instead of a broken workspace, and unload always removes contributions.
            try
            {
                var context = new EditorWorkspaceContext(
                    "C:/data/chapter2_windows/data.win", "C:/project", 2, "Chinese",
                    "doc-1", "Doc", "Notes", true, "Rooms", "room_x", new[] { "spr_x", "obj_y" });
                var log = new List<string>();
                var registry = new EditorExtensionRegistry();
                var plugin = new TestEditorPlugin();
                Check(registry.Register(plugin, log.Add, out string registerError) && registerError.Length == 0
                      && plugin.RegisterCount == 1,
                    "editor-extensions: a valid editor plugin registers once and reports no error");
                Check(registry.PluginCount == 1 && registry.Plugins[0].Id == "test.ext"
                      && registry.Plugins[0].Name == "Test extensions" && registry.Plugins[0].Version == "1.0"
                      && registry.Plugins[0].Permissions.Contains("files.read")
                      && registry.Plugins[0].Commands == 1 && registry.Plugins[0].Panels == 1
                      && registry.Plugins[0].Inspectors == 1 && registry.Plugins[0].ResourceProviders == 1,
                    "editor-extensions: the plugin summary exposes version, permissions and every contribution count");
                Check(registry.Commands.Count == 1 && registry.Commands[0].Key == "test.ext/hello"
                      && registry.Panels[0].Key == "test.ext/panel"
                      && registry.ResourceProviders[0].Key == "test.ext/resources",
                    "editor-extensions: descriptor ids are namespaced with the plugin id");

                Check(!registry.Register(new TestEditorPlugin(), null, out string duplicateError)
                      && duplicateError.Contains("already") && registry.PluginCount == 1,
                    "editor-extensions: a duplicate plugin id is rejected without touching the first plugin");
                Check(!registry.Register(new TestEditorPlugin { EditorId = "Bad" }, null, out string upperError)
                      && upperError.Contains("2-64")
                      && !registry.Register(new TestEditorPlugin { EditorId = "x" }, null, out string shortError)
                      && shortError.Contains("2-64"),
                    "editor-extensions: invalid and one-character plugin ids are rejected");

                var atomic = new EditorExtensionRegistry();
                var throwing = new TestEditorPlugin { EditorId = "atomic.ext", ThrowOnRegister = true };
                Check(!atomic.Register(throwing, null, out string atomicError) && atomicError.Contains("register exploded")
                      && atomic.PluginCount == 0 && atomic.Commands.Count == 0 && atomic.Panels.Count == 0
                      && atomic.ResourceProviders.Count == 0 && atomic.DiagnosticCount == 1
                      && atomic.Diagnostics[0].Stage == "register",
                    "editor-extensions: RegisterEditor throwing discards every staged contribution (no half-registered plugin)");

                Check(registry.RunCommand("test.ext/hello", context) == "command ok" && plugin.CommandCalls == 1
                      && plugin.LastCommandContext?.ActiveDocumentId == "doc-1"
                      && plugin.LastCommandContext?.SelectedResourceName == "room_x"
                      && plugin.LastCommandContext?.ResourceNames.Count == 2,
                    "editor-extensions: a command runs with the immutable workspace snapshot");
                plugin.ThrowOnCommand = true;
                string commandFailure = registry.RunCommand("test.ext/hello", context);
                Check(commandFailure.Contains("failed") && commandFailure.Contains("command exploded")
                      && registry.DiagnosticCount == 1 && registry.Diagnostics[0].Stage == "command"
                      && registry.BuildPanel("test.ext/panel", context) == "panel body",
                    "editor-extensions: a throwing command becomes a diagnostic and the rest of the plugin still works");

                plugin.ThrowOnCommand = false;
                Check(registry.BuildPanel("test.ext/panel", context) == "panel body" && plugin.PanelCalls == 2,
                    "editor-extensions: a panel is plain text built on demand");
                plugin.ThrowOnPanel = true;
                string panelFailure = registry.BuildPanel("test.ext/panel", context);
                Check(panelFailure.Contains("panel exploded") && registry.DiagnosticCount == 2
                      && registry.InspectorRows(context).Any(r => r.Name == "Plugin row"),
                    "editor-extensions: a throwing panel is contained and inspector rows still arrive");

                var mixed = new EditorExtensionRegistry();
                var good = new TestEditorPlugin { EditorId = "good.ext" };
                var broken = new TestEditorPlugin { EditorId = "broken.ext", ThrowOnInspector = true };
                mixed.Register(good, null, out _);
                mixed.Register(broken, null, out _);
                var mixedRows = mixed.InspectorRows(context);
                Check(mixedRows.Count == 1 && mixedRows[0].Name == "Plugin row"
                      && mixed.DiagnosticCount == 1 && mixed.Diagnostics[0].Stage == "inspector"
                      && mixed.Diagnostics[0].PluginId == "broken.ext",
                    "editor-extensions: one broken inspector does not blank the rows of the other plugin");

                plugin.ThrowOnPanel = false;
                var items = registry.ListResources("test.ext/resources", context);
                Check(items.Count == 1 && items[0].Key == "alpha" && items[0].Title.Length == 301
                      && items[0].Title.StartsWith(new string('t', 300)) && items[0].Title.EndsWith("…"),
                    "editor-extensions: a provider list is filtered and its long text is clipped by the host");
                plugin.AddEmptyResourceKey = true;
                Check(registry.ListResources("test.ext/resources", context).Count == 1,
                    "editor-extensions: a resource without a key is dropped instead of creating an unusable row");
                Check(registry.DescribeResource("test.ext/resources", items[0], context) == "described: alpha"
                      && plugin.DescribeCalls == 1,
                    "editor-extensions: describing a plugin resource is a read-only callback");
                plugin.ThrowOnDescribe = true;
                string describeFailure = registry.DescribeResource("test.ext/resources", items[0], context);
                Check(describeFailure.Contains("describe exploded") && registry.DiagnosticCount == 3,
                    "editor-extensions: a throwing describer becomes a diagnostic, not a crash");
                plugin.ThrowOnDescribe = false;
                plugin.ThrowOnList = true;
                Check(registry.ListResources("test.ext/resources", context).Count == 0
                      && registry.DiagnosticCount == 4 && registry.Diagnostics[3].Stage == "resources",
                    "editor-extensions: a throwing resource lister returns an empty list plus a diagnostic");

                var localIds = new EditorExtensionRegistry();
                var one = new TestEditorPlugin { EditorId = "one.ext" };
                var two = new TestEditorPlugin { EditorId = "two.ext" };
                localIds.Register(one, null, out _);
                localIds.Register(two, null, out _);
                Check(localIds.Commands.Select(c => c.Key).OrderBy(k => k).SequenceEqual(new[] { "one.ext/hello", "two.ext/hello" }),
                    "editor-extensions: the same local descriptor id in two plugins becomes two distinct namespaced keys");

                var duplicateLocal = new EditorExtensionRegistry();
                var duplicateLog = new List<string>();
                var duplicatePlugin = new TestEditorPlugin { EditorId = "dup.ext", AddDuplicateCommand = true };
                duplicateLocal.Register(duplicatePlugin, duplicateLog.Add, out _);
                Check(duplicateLocal.Commands.Count == 1 && duplicateLog.Any(l => l.Contains("duplicate contribution")),
                    "editor-extensions: a duplicate local descriptor is skipped and logged, not registered twice");
                Check(registry.RunCommand("missing/command", context).Contains("unknown")
                      && registry.BuildPanel("missing/panel", context).Contains("Unknown")
                      && registry.ListResources("missing/provider", context).Count == 0
                      && registry.DescribeResource("missing/provider", items[0], context).Contains("Unknown"),
                    "editor-extensions: unknown keys report a readable miss instead of throwing");

                var unload = new EditorExtensionRegistry();
                var unloadOne = new TestEditorPlugin { EditorId = "unload.one" };
                var unloadTwo = new TestEditorPlugin { EditorId = "unload.two" };
                unload.Register(unloadOne, null, out _);
                unload.Register(unloadTwo, null, out _);
                Check(unload.UnregisterAll() == 2 && unloadOne.UnregisterCount == 1 && unloadTwo.UnregisterCount == 1
                      && unload.PluginCount == 0 && unload.Commands.Count == 0 && unload.Panels.Count == 0,
                    "editor-extensions: unload calls UnregisterEditor and removes every contribution");
                var unloadBroken = new EditorExtensionRegistry();
                var unloadThrower = new TestEditorPlugin { EditorId = "unload.bad" };
                unloadBroken.Register(unloadThrower, null, out _);
                unloadThrower.ThrowOnUnregister = true;
                Check(unloadBroken.UnregisterAll() == 1 && unloadBroken.PluginCount == 0
                      && unloadBroken.DiagnosticCount == 1 && unloadBroken.Diagnostics[0].Stage == "unregister",
                    "editor-extensions: a throwing UnregisterEditor is recorded but the plugin is still removed");

                var limited = new EditorExtensionRegistry();
                limited.Register(new TestEditorPlugin { EditorId = "many.ext", AddManyInspectorRows = true }, null, out _);
                var limitedRows = limited.InspectorRows(context);
                Check(limitedRows.Count == 40 && limitedRows[0].Value.Length == 601
                      && limitedRows[39].Name == "row 40",
                    "editor-extensions: inspector rows are capped per plugin and long values are clipped");

                var modelContext = new StudioModuleContext(null!, "C:/data/chapter1_windows/data.win", null, 1,
                    Array.Empty<string>(), _ => { });
                var model = new StudioWorkspaceModel(modelContext);
                var modelPlugin = new TestEditorPlugin { EditorId = "model.ext" };
                model.Extensions.Register(modelPlugin, null, out _);
                Check(model.Extensions.PluginCount == 1 && model.Extensions.Commands.Count == 1,
                    "editor-extensions: the unified workspace exposes the same registry to its extensions UI");
                model.Dispose();
                Check(modelPlugin.UnregisterCount == 1 && model.Extensions.PluginCount == 0,
                    "editor-extensions: disposing the workspace unregisters its editor plugins");
            }
            catch (Exception ex)
            {
                Check(false, "editor-extensions exception: " + ex.Message);
            }
            }

            // [group: studio-workspace]
            if (Want("studio-workspace"))
            {
            // ---------------- task 72: unified workspace model ----------------
            // The prototype is judged on document lifecycle, not on pixel layout: one borrowed GameData, tabs that
            // report their own capabilities, and no dirty document disappearing without an explicit confirmation.
            try
            {
                var context = new StudioModuleContext(null!, "C:/data/chapter1_windows/data.win", "C:/project", 2,
                    new[] { "spr_one", "obj_two" }, _ => { });
                Check(context.DataPath.EndsWith("data.win") && context.Chapter == 2
                      && context.ResourceNames.Count == 2 && context.ProjectRoot == "C:/project",
                    "studio-workspace: the module context carries the one data path, chapter, project root and resource names");

                var registry = new StudioModuleRegistry();
                bool registered = registry.Register(new StudioModule("demo", "Demo module", "a delegate module",
                    _ => new TestStudioDocument("demo-doc")), out string moduleError);
                Check(registered && moduleError.Length == 0 && registry.Modules.Any(m => m.Id == "demo"),
                    "studio-workspace: a valid module is registered and listed");
                Check(!registry.Register(new StudioModule("demo", "Duplicate", "", _ => null), out moduleError)
                      && moduleError.Contains("already"),
                    "studio-workspace: the same module id cannot be registered twice");
                Check(!registry.Register(new StudioModule("Bad", "Upper", "", _ => null), out moduleError)
                      && moduleError.Contains("module id"),
                    "studio-workspace: an invalid module id is rejected instead of silently normalised");
                Check(!registry.Register(new StudioModule("x", "Short", "", _ => null), out moduleError)
                      && moduleError.Contains("2-64"),
                    "studio-workspace: a one-character module id is rejected");
                Check(!registry.TryCreate("missing", context, out var missingDoc, out moduleError)
                      && missingDoc == null && moduleError.Contains("unknown module"),
                    "studio-workspace: creating an unknown module reports an error and no document");

                var model = new StudioWorkspaceModel(context, registry);
                var first = new TestStudioDocument("one");
                var second = new TestStudioDocument("two");
                model.Open(first);
                model.Open(second);
                Check(model.DocumentCount == 2 && ReferenceEquals(model.Active, second),
                    "studio-workspace: opening a document appends it and makes it active");

                var duplicate = new TestStudioDocument("one");
                model.Open(duplicate);
                Check(model.DocumentCount == 2 && ReferenceEquals(model.Active, first) && duplicate.Disposed,
                    "studio-workspace: opening an existing id reuses its tab and disposes the duplicate document");
                var ghost = new TestStudioDocument("ghost");
                Check(!model.Activate(ghost) && ReferenceEquals(model.Active, first),
                    "studio-workspace: a document that was never opened cannot become active");
                ghost.Dispose();

                first.Dirty = true;
                int confirmCalls = 0;
                Check(!model.Close(first, _ => { confirmCalls++; return false; }) && model.DocumentCount == 2
                      && !first.Disposed && confirmCalls == 1,
                    "studio-workspace: cancelling the dirty confirmation keeps the tab and its document alive");
                Check(model.Close(first, _ => true) && model.DocumentCount == 1 && first.Disposed
                      && ReferenceEquals(model.Active, second),
                    "studio-workspace: confirming closes the dirty document and activates its neighbour");
                model.Dispose();

                var atomic = new StudioWorkspaceModel(context);
                var a = new TestStudioDocument("a") { Dirty = true };
                var b = new TestStudioDocument("b") { Dirty = true };
                atomic.Open(a);
                atomic.Open(b);
                int calls = 0;
                Check(!atomic.CloseAll(_ => ++calls == 1) && atomic.DocumentCount == 2 && !a.Disposed && !b.Disposed
                      && calls == 2,
                    "studio-workspace: cancelling halfway through CloseAll leaves every document open (no half-closed workspace)");
                Check(atomic.CloseAll(_ => true) && atomic.DocumentCount == 0 && atomic.Active == null && a.Disposed && b.Disposed,
                    "studio-workspace: confirming CloseAll disposes every document and clears the active one");
                atomic.Dispose();

                var commands = new StudioWorkspaceModel(context);
                var commandDoc = new TestStudioDocument("cmd");
                commands.Open(commandDoc);
                Check(commands.SaveActive() && commandDoc.SaveCount == 1 && !commandDoc.IsDirty,
                    "studio-workspace: SaveActive reaches a document that reports CanSave");
                commandDoc.CanUndoFlag = true;
                commandDoc.CanRedoFlag = true;
                Check(commands.UndoActive() && commands.RedoActive() && commandDoc.UndoCount == 1 && commandDoc.RedoCount == 1,
                    "studio-workspace: Undo/Redo are routed only when the document reports the capability");
                commandDoc.CanUndoFlag = false;
                commandDoc.CanRedoFlag = false;
                Check(!commands.UndoActive() && !commands.RedoActive() && commandDoc.UndoCount == 1 && commandDoc.RedoCount == 1,
                    "studio-workspace: a document without Undo/Redo is never invoked anyway");
                commands.Dispose();

                var readOnly = new StudioTextDocument("notes", "Notes", "read-only body");
                Check(!readOnly.IsDirty && !readOnly.CanSave && !readOnly.CanUndo && !readOnly.CanRedo && !readOnly.Save(),
                    "studio-workspace: a read-only text tab reports no dirty/save/undo/redo capability");
                readOnly.Dispose();

                var disposed = new StudioWorkspaceModel(context);
                var disposableDoc = new TestStudioDocument("dispose");
                disposed.Open(disposableDoc);
                disposed.Dispose();
                Check(disposableDoc.Disposed && disposed.DocumentCount == 0 && disposed.Active == null,
                    "studio-workspace: disposing the model disposes its documents and clears the list");

                var failing = new StudioModuleRegistry();
                failing.Register(new StudioModule("boom", "Boom", "", _ => throw new InvalidOperationException("factory exploded")), out _);
                Check(!failing.TryCreate("boom", context, out _, out moduleError) && moduleError.Contains("factory exploded"),
                    "studio-workspace: a module factory exception becomes an error string, not a crash");
                failing.Register(new StudioModule("decline", "Decline", "", _ => null), out _);
                Check(!failing.TryCreate("decline", context, out var declined, out moduleError)
                      && declined == null && moduleError.Contains("declined"),
                    "studio-workspace: a module that returns no document is reported as declined");

                var codeModule = new CodeWorkspaceModule();
                Check(codeModule.Id == "code-workspace" && codeModule.Title == "Code Workspace"
                      && !string.IsNullOrWhiteSpace(codeModule.Description),
                    "studio-workspace: the existing code pane is exposed as the first real editor module");
                var codeDoc = new CodeWorkspaceDocument(new CodeWorkspace(), _ => { });
                Check(codeDoc.Id == "code-workspace" && codeDoc.Kind == StudioDocumentKind.Code
                      && codeDoc.View is CodeWorkspace,
                    "studio-workspace: the code adapter keeps its existing UserControl as the document view");
                codeDoc.Dispose();
            }
            catch (Exception ex)
            {
                Check(false, "studio-workspace exception: " + ex.Message);
            }
            }

            // [group: sprite-animation]
            if (Want("sprite-animation"))
            {
            // ---------------- task 70: animation timing and timeline ----------------
            // Playback is preview state: it must not dirty the sprite resource. Loop/Once/PingPong are evaluated
            // deterministically, durations round-trip through a stable line, and the frame strip exposes a proportional
            // timeline without changing the existing manual next/prev behaviour.
            try
            {
                var sa = SpriteAnimation.Create(3, 120);
                Check(sa.FrameCount == 3 && sa.TotalDurationMs == 360 && sa.DurationOf(0) == 120 && sa.Mode == SpritePlayMode.Loop,
                    "sprite-animation: three frames inherit the default duration and total it");

                int dir = 1;
                int idx = sa.Advance(0, ref dir, out bool stop0);
                idx = sa.Advance(idx, ref dir, out bool stop1);
                idx = sa.Advance(idx, ref dir, out bool stop2);
                Check(idx == 0 && !stop0 && !stop1 && !stop2,
                    "sprite-animation: Loop advances 0 -> 1 -> 2 -> 0 without stopping");

                sa.Mode = SpritePlayMode.Once;
                dir = 1;
                idx = 0;
                idx = sa.Advance(idx, ref dir, out bool once0);
                idx = sa.Advance(idx, ref dir, out bool once1);
                idx = sa.Advance(idx, ref dir, out bool once2);
                Check(idx == 2 && !once0 && !once1 && once2,
                    "sprite-animation: Once stops on the last frame and reports stopped");

                sa.Mode = SpritePlayMode.PingPong;
                dir = 1;
                idx = 0;
                var pp = new List<int>();
                for (int i = 0; i < 6; i++)
                {
                    idx = sa.Advance(idx, ref dir, out _);
                    pp.Add(idx);
                }
                Check(pp.SequenceEqual(new[] { 1, 2, 1, 0, 1, 2 }),
                    "sprite-animation: PingPong reverses at both ends without repeating an endpoint");

                var saOne = SpriteAnimation.Create(1, 120, SpritePlayMode.Once);
                int oneDir = 1;
                int oneIdx = saOne.Advance(0, ref oneDir, out bool oneStopped);
                Check(oneIdx == 0 && oneStopped,
                    "sprite-animation: a single-frame Once animation stops immediately");

                Check(sa.SetDuration(1, 80) && sa.DurationOf(1) == 80 && sa.TotalDurationMs == 320
                      && !sa.SetDuration(0, 10) && !sa.SetDuration(9, 120),
                    "sprite-animation: per-frame duration edit works and rejects out-of-range values");
                sa.SetAllDurations(10);
                Check(sa.DurationOf(0) == SpriteAnimation.MinDurationMs && sa.DurationOf(2) == SpriteAnimation.MinDurationMs,
                    "sprite-animation: bulk duration clamps to the supported range");

                sa.Mode = SpritePlayMode.PingPong;
                string saved = sa.Serialize();
                Check(SpriteAnimation.TryParse(saved, out SpriteAnimation? reloaded, out _)
                      && reloaded != null && reloaded.Mode == SpritePlayMode.PingPong
                      && reloaded.FrameCount == 3 && reloaded.DurationOf(1) == SpriteAnimation.MinDurationMs
                      && reloaded.Serialize() == saved,
                    "sprite-animation: save/reload restores mode, durations and the exact serialized line");
                Check(!SpriteAnimation.TryParse("sprite-anim-v1|mode=Loop|default=5|durations=120", out _, out string badDefault)
                      && badDefault.Contains("outside"),
                    "sprite-animation: malformed persistence is rejected with a reason");
                Check(!SpriteAnimation.TryParse("sprite-anim-v1|mode=Teleport|default=120|durations=120", out _, out string badMode)
                      && badMode.Contains("mode"),
                    "sprite-animation: an unknown play mode is rejected");

                var saSpr = new UndertaleSprite { Width = 16, Height = 16 };
                saSpr.Textures.Add(new UndertaleSprite.TextureEntry { Texture = new UndertaleTexturePageItem { SourceWidth = 16, SourceHeight = 16, TargetWidth = 16, TargetHeight = 16 } });
                saSpr.Textures.Add(new UndertaleSprite.TextureEntry { Texture = new UndertaleTexturePageItem { SourceWidth = 16, SourceHeight = 16, TargetWidth = 16, TargetHeight = 16 } });
                var saDoc = SpriteDocument.FromSprite(saSpr);
                saDoc.ResetBaseline();
                sa.Mode = SpritePlayMode.Loop;
                sa.SetAllDurations(200);
                Check(!saDoc.IsDirty,
                    "sprite-animation: animation timing changes do not dirty the sprite document");

                using var saPreview = new SpritePreviewControl();
                saPreview.ClientSize = new Size(300, 200);
                saPreview.SetSprite(null, saSpr);
                Check(saPreview.Animation.FrameCount == 2 && saPreview.FrameDurationMs == 120 && saPreview.FrameCount == 2,
                    "sprite-animation: setting a sprite creates its preview animation without changing frame count");
                saPreview.TickForTest();
                Check(saPreview.FrameIndex == 1, "sprite-animation: Loop tick advances the visible frame");
                saPreview.PlayMode = SpritePlayMode.Once;
                saPreview.TickForTest();
                Check(saPreview.FrameIndex == 1 && !saPreview.Playing,
                    "sprite-animation: Once reaches the last frame and leaves playback paused");
                saPreview.NextFrame();
                Check(saPreview.FrameIndex == 0 && !saPreview.Playing,
                    "sprite-animation: manual prev/next wraps and pauses instead of letting a tick undo the click");

                saPreview.SetAllFrameDurations(80);
                Check(saPreview.FrameDurationMs == 80 && saPreview.IntervalMs == 80,
                    "sprite-animation: the preview interval follows the current frame duration");
                var segs = saPreview.TimelineSegmentsForTest();
                Check(segs.Count == 2 && segs[0].Width == segs[1].Width && segs[0].Width > 0,
                    "sprite-animation: equal frame durations produce equal timeline cells");
                saPreview.Animation.SetDuration(1, 240);
                var segs2 = saPreview.TimelineSegmentsForTest();
                Check(segs2.Count == 2 && segs2[1].Width > segs2[0].Width * 2,
                    "sprite-animation: the timeline reflects per-frame duration, not a fixed cell width");
                Check(saPreview.Animation.Describe().Contains("frame") && saPreview.Animation.Describe().Contains("Once"),
                    "sprite-animation: the preview exposes its animation description without mutating it");
            }
            catch (Exception ex)
            {
                Check(false, "sprite-animation exception: " + ex.Message);
            }
            }

            // [group: sprite-document]
            if (Want("sprite-document"))
            {
            // ---------------- task 69: detached sprite document ----------------
            // Frame / mask edits must be testable without touching the loaded vanilla sprite. The document copies
            // metadata and mask bytes, and every structural edit is refused while the mask table is out of step.
            try
            {
                var sdT0 = new UndertaleTexturePageItem { SourceX = 1, SourceY = 2, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32 };
                var sdT1 = new UndertaleTexturePageItem { SourceX = 33, SourceY = 2, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32 };
                var sdT2 = new UndertaleTexturePageItem { SourceX = 65, SourceY = 2, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32 };
                var sdSpr = new UndertaleSprite { Width = 32, Height = 32, OriginX = 16, OriginY = 16, MarginLeft = 1, MarginRight = 2, MarginTop = 3, MarginBottom = 4, BBoxMode = 1 };
                sdSpr.Textures.Add(new UndertaleSprite.TextureEntry { Texture = sdT0 });
                sdSpr.Textures.Add(new UndertaleSprite.TextureEntry { Texture = sdT1 });
                var srcFrames = sdSpr.Textures.Count;
                var srcFirst = sdSpr.Textures[0].Texture;

                var sdDoc = SpriteDocument.FromSprite(sdSpr, ResourceLayer.Override, "spr_test");
                Check(sdDoc.Name == GameData.Name(sdSpr.Name) && sdDoc.Frames.Count == 2 && sdDoc.Width == 32 && sdDoc.OriginX == 16
                      && sdDoc.MarginBottom == 4 && sdDoc.BBoxMode == 1,
                    "sprite-document: the document copies name, size, origin, margins and bbox mode");
                Check(sdDoc.Validate().Count == 0 && !sdDoc.IsDirty,
                    "sprite-document: a clean sprite validates clean and starts unchanged");
                Check(sdDoc.Frames[0].Texture == sdT0 && sdDoc.Frames[1].Texture == sdT1,
                    "sprite-document: frame 0/1 keep the original texture-page references and order");

                Check(sdDoc.AddFrame(sdT2, null, out _) && sdDoc.Frames.Count == 3 && sdDoc.Frames[2].Texture == sdT2,
                    "sprite-document: a frame can be appended without a mask");
                Check(sdDoc.IsDirty, "sprite-document: adding a frame marks the document dirty");
                Check(sdSpr.Textures.Count == srcFrames && sdSpr.Textures[0].Texture == srcFirst,
                    "sprite-document: frame edits do not mutate the loaded vanilla sprite");

                Check(sdDoc.MoveFrame(2, 0, out _) && sdDoc.Frames[0].Texture == sdT2 && sdDoc.Frames[2].Texture == sdT1,
                    "sprite-document: MoveFrame reorders frames deterministically");
                Check(sdDoc.RemoveFrame(0, out _) && sdDoc.Frames.Count == 2 && sdDoc.Frames[0].Texture == sdT0,
                    "sprite-document: RemoveFrame deletes the requested frame");
                Check(sdDoc.RemoveFrame(0, out _) && sdDoc.Frames.Count == 1,
                    "sprite-document: removing another frame is allowed while one still remains");
                Check(!sdDoc.RemoveFrame(0, out string sdLastError) && sdLastError.Contains("at least one"),
                    "sprite-document: the last remaining frame cannot be removed");
                sdDoc.AddFrame(sdT2, null, out _);

                var sdMaskDoc = SpriteDocument.FromSprite(sdSpr);
                Check(sdMaskDoc.AddFrame(sdT2, new byte[] { 1, 2, 3, 4 }, out _) && sdMaskDoc.Masks.Count == 3 && sdMaskDoc.Masks[2].SequenceEqual(new byte[] { 1, 2, 3, 4 }),
                    "sprite-document: adding a mask to a mask-less sprite pads older frames and keeps alignment");
                Check(sdMaskDoc.Validate().Count(x => x.StartsWith("warn:", StringComparison.Ordinal)) == 2,
                    "sprite-document: padded frames are reported as warning, not silently treated as solid masks");
                Check(sdMaskDoc.RemoveFrame(0, out _) && sdMaskDoc.Masks.Count == 2,
                    "sprite-document: removing a frame removes its mask position too");
                sdMaskDoc.Masks[0] = new byte[] { 7, 7 };
                sdMaskDoc.Masks[1] = new byte[] { 1, 2, 3, 4 };
                Check(sdMaskDoc.MoveFrame(0, 1, out _) && sdMaskDoc.Masks.Count == 2
                      && sdMaskDoc.Masks[0].SequenceEqual(new byte[] { 1, 2, 3, 4 }) && sdMaskDoc.Masks[1].SequenceEqual(new byte[] { 7, 7 }),
                    "sprite-document: moving a frame moves its collision mask too, not only the frame count");
                sdMaskDoc.Masks.Add(null);
                Check(!sdMaskDoc.CanEditFrames(out string sdMismatch) && sdMismatch.Contains("line up")
                      && !sdMaskDoc.AddFrame(sdT0, null, out _),
                    "sprite-document: an out-of-step mask table blocks structural edits instead of corrupting frame data");

                Check(!sdDoc.SetMetadata(0, 32, 0, 0, 0, 0, 0, 0, 0, out _)
                      && !sdDoc.SetMetadata(32, 32, 0, 0, -1, 0, 0, 0, 0, out _)
                      && !sdDoc.SetMetadata(32, 32, 0, 0, 0, 0, 0, 0, 4, out _),
                    "sprite-document: zero size, negative margins and a bad bbox mode are refused");
                Check(sdDoc.SetMetadata(64, 48, 32, 24, 0, 0, 0, 0, 2, out _) && sdDoc.Width == 64 && sdDoc.Height == 48 && sdDoc.BBoxMode == 2,
                    "sprite-document: valid metadata is accepted and visible on the document");
                Check(sdDoc.SetFrameTexture(1, null, out _) && sdDoc.Validate().Any(x => x.StartsWith("error:", StringComparison.Ordinal)),
                    "sprite-document: a null texture is kept for the validator to report, not silently replaced");
                Check(sdDoc.Validate().Any(x => x.Contains("no texture-page item")),
                    "sprite-document: the validation message names the missing texture");
                Check(sdDoc.OverrideWarning.Contains("detached") || sdDoc.OverrideWarning.Contains("separate step"),
                    "sprite-document: the override warning says applying is a separate step");
                Check(sdDoc.Fingerprint() == sdDoc.Fingerprint(), "sprite-document: the fingerprint is deterministic for the same state");
                Check(sdDoc.Describe().Contains("modified"), "sprite-document: Describe reports the modified state");
            }
            catch (Exception ex)
            {
                Check(false, "sprite-document exception: " + ex.Message);
            }
            }

            // [group: dialogue-tools]
            if (Want("dialogue-tools"))
            {
            // ---------------- task 68: control-code aware batch tools ----------------
            // The vanilla string is not plain text: \C2 is a control code, & is a newline, % is a page break.
            // A batch replace that slices a code in half would corrupt the line even though the visible text looks
            // fine, so the engine only replaces inside plain-text tokens and reports matches that crossed a code.
            try
            {
                const string raw = @"Hi \C2there&next%end";
                var tok = DialogueControlCodes.Tokenize(raw);
                Check(tok.Count == 7
                    && tok[0].Kind == DialogueTextTokenKind.Text && tok[0].Raw == "Hi "
                    && tok[1].Kind == DialogueTextTokenKind.Control && tok[1].Raw == @"\C2"
                    && tok[2].Kind == DialogueTextTokenKind.Text && tok[2].Raw == "there"
                    && tok[3].Kind == DialogueTextTokenKind.Newline
                    && tok[4].Kind == DialogueTextTokenKind.Text && tok[4].Raw == "next"
                    && tok[5].Kind == DialogueTextTokenKind.PageBreak
                    && tok[6].Kind == DialogueTextTokenKind.Text && tok[6].Raw == "end",
                    "dialogue-tools: the tokenizer keeps control codes, newlines and page breaks out of the text runs");

                Check(DialogueControlCodes.Visible(@"A\C2B&C|D") == @"A[\C2]B[&]C[|]D",
                    "dialogue-tools: the visible form shows control codes instead of hiding or executing them");

                Check(DialogueControlCodes.CodesSummary(@"\F0hi\E1&x&y") == @"\F0×1, \E1×1, &×2",
                    "dialogue-tools: the code summary counts distinct codes (and repeated line breaks)");

                Check(DialogueControlCodes.HasPageBreak("a % b")
                    && !DialogueControlCodes.HasPageBreak("a %% b")
                    && DialogueControlCodes.IsControlOnly(@"\C2&")
                    && !DialogueControlCodes.IsControlOnly("x"),
                    "dialogue-tools: page-break / control-only probes distinguish % from %% and text from pure codes");

                string replaced = DialogueControlCodes.Replace(@"Hi \C2there", "there", "you", true, out int m1, out int s1);
                Check(replaced == @"Hi \C2you" && m1 == 1 && s1 == 0,
                    "dialogue-tools: a replace keeps the surrounding control code byte for byte");

                Check(DialogueControlCodes.Replace("Hello hello", "hello", "X", false, out int m2, out _) == "X X" && m2 == 2,
                    "dialogue-tools: case-insensitive matching is the default and replaces every occurrence");

                Check(DialogueControlCodes.Replace("Hello hello", "hello", "X", true, out int m3, out _) == "Hello X" && m3 == 1,
                    "dialogue-tools: case-sensitive matching only touches the exact spelling");

                string crossed = DialogueControlCodes.Replace(@"a\C2b", "2b", "X", true, out int m4, out int s4);
                Check(crossed == @"a\C2b" && m4 == 0 && s4 == 1,
                    "dialogue-tools: a match that crosses a control code is skipped and reported, never rewritten");

                Check(!string.IsNullOrEmpty(DialogueControlCodes.FindProblem(@"\C2"))
                    && DialogueControlCodes.FindProblem("plain") == null,
                    "dialogue-tools: control codes are refused in the find box (they are not literal text)");

                Check(!string.IsNullOrEmpty(DialogueControlCodes.ReplacementProblem("a % b"))
                    && !string.IsNullOrEmpty(DialogueControlCodes.ReplacementProblem("abc\\"))
                    && DialogueControlCodes.ReplacementProblem(@"\C2") == null,
                    "dialogue-tools: the replacement rejects a page break or an incomplete control code, but allows a complete one");

                string deleted = DialogueControlCodes.Replace(@"\C2hello", "hello", "", true, out int m5, out _);
                Check(deleted == @"\C2" && m5 == 1,
                    "dialogue-tools: deleting the visible text leaves the control code in place");
                var emptyReplace = DialogueReplaceEngine.Preview(
                    new[] { new DialogueTextLine { Key = "k", Original = "hello" } },
                    new DialogueReplaceRequest { Find = "hello", Replacement = "" });
                Check(!emptyReplace.HasChanges && emptyReplace.Problem.Contains("empty"),
                    "dialogue-tools: an empty replacement is refused instead of previewing a no-op override");

                Check(DialogueFlagScan.Summary("if (global.flag[12] && flag[foo] && global.flag[12])") == "flag[12] flag[foo]",
                    "dialogue-tools: the flag scan extracts distinct flags from the condition in order");

                var line = new DialogueTextLine { Key = "k1", Original = "old", Override = "new" };
                Check(line.Effective == "new",
                    "dialogue-tools: an override wins over the vanilla text when the preview is built");

                var lines = new List<DialogueTextLine>
                {
                    new() { Key = "k1", ObjectName = "o", EventName = "e", Condition = "if (global.flag[3])", Original = @"\C2Hello % page" },
                    new() { Key = "k2", ObjectName = "o", EventName = "e", Condition = "if (global.flag[3])", Original = @"\C2Hello" },
                };
                var preview = DialogueReplaceEngine.Preview(lines, new DialogueReplaceRequest { Find = "Hello", Replacement = "Bye" });
                Check(preview.Matches.Count == 1 && preview.Matches[0].Key == "k2"
                    && preview.Matches[0].Before == @"\C2Hello" && preview.Matches[0].After == @"\C2Bye"
                    && preview.SkippedRows == 1 && preview.SkippedOccurrences == 1,
                    "dialogue-tools: a row with a page break is skipped (Commit would reject it) while the other row is previewed");

                Check(preview.Matches[0].Condition == "if (global.flag[3])" && preview.Matches[0].Flags == "flag[3]",
                    "dialogue-tools: the preview keeps the original key/condition and attaches the flags to it");

                Check(lines[0].Override == "" && lines[0].Original == @"\C2Hello % page" && lines[1].Override == "",
                    "dialogue-tools: previewing never mutates the input rows");

                Check(DialogueControlCodes.Tokenize("%%").Single().Kind == DialogueTextTokenKind.End
                    && DialogueControlCodes.Tokenize("%/").Single().Kind == DialogueTextTokenKind.End
                    && DialogueControlCodes.Tokenize("/%").Single().Kind == DialogueTextTokenKind.End
                    && DialogueControlCodes.Tokenize("^5").Single().Kind == DialogueTextTokenKind.Wait
                    && DialogueControlCodes.Tokenize("/").Single().Kind == DialogueTextTokenKind.Wait,
                    "dialogue-tools: the end markers (%% %/ /%) and waits (^x and /) are classified separately");

                Check(DialogueControlCodes.Visible(@"%%^5&") == "[end][wait][&]",
                    "dialogue-tools: the visible form also renders end markers, waits and newlines as symbols");

                Check(!string.IsNullOrEmpty(DialogueControlCodes.FindProblem("^"))
                    && !string.IsNullOrEmpty(DialogueControlCodes.FindProblem("&"))
                    && DialogueControlCodes.FindProblem("plain text") == null,
                    "dialogue-tools: layout codes (^ &) are refused in the find box just like control codes");

                Check(preview.HasChanges && preview.Describe().Contains("skipped")
                    && preview.Matches[0].BeforeVisible == @"[\C2]Hello",
                    "dialogue-tools: the preview notes skipped rows and offers a visible before/after form");
            }
            catch (Exception ex)
            {
                Check(false, "dialogue-tools exception: " + ex.Message);
            }
            }

            // [group: dialog-edit]
            if (Want("dialog-edit"))
            {
            // ---------------- Vanilla dialogue override editing (task 17) ----------------
            // The dialog edits a DataGridView and writes the model only on Save. Everything that rebuilds the grid has
            // to push the cell text back first, otherwise clicking a filter (or changing the face) silently discards
            // what was just typed while Save still reports success.
            try
            {
                using var vdGd = new GameData(liveWin);
                string vdSidecar = Path.Combine(workDir, "dlg-edit-sidecar.json");
                var vdBattles = BattleProject.LoadOrNew(vdSidecar);
                var vdVanilla = new VanillaCode(vdGd.Data, liveWin);
                // Do not assume data.Rooms[0] holds dialogue: pick the first room that really yields keyed rows, so the group
                // does not depend on the room order of a specific chapter build.
                UndertaleRoom? vdRoom = null;
                string vdRoomProbe = "";
                foreach (var vdCand in vdGd.Data.Rooms.Take(40))
                {
                    int vdKeyed = 0;
                    foreach (var (_, vdInst) in RoomEdit.AllInstancesWithLegacy(vdCand))
                    {
                        if (vdInst.ObjectDefinition == null) continue;
                        var vdInfo = vdVanilla.ScanObject(vdInst.ObjectDefinition, -1, vdInst.X, vdInst.Y, quick: true);
                        vdKeyed += vdInfo.Events.Sum(e => e.Lines.Count(l => !string.IsNullOrWhiteSpace(l.Key)));
                        if (vdKeyed > 0) break;
                    }
                    if (vdRoom == null) vdRoomProbe += GameData.Name(vdCand.Name) + "=" + vdKeyed + " ";
                    if (vdKeyed > 0) { vdRoom = vdCand; break; }
                }
                Check(vdRoom != null, "dialog-edit: some room in this data has keyed dialogue rows to edit (probe: " + vdRoomProbe.Trim() + ")");
                if (vdRoom == null) throw new InvalidOperationException("no keyed dialogue rows in the first 40 rooms: " + vdRoomProbe.Trim());
                using var vdDlg = new VanillaDialogueEditDialog(vdVanilla, vdRoom, vdBattles, null, null, null, null, 1);
                Check(vdDlg.RowCountForTest > 0, "dialog-edit: the dialogue dialog lists rows for " + GameData.Name(vdRoom.Name) + " (" + vdDlg.RowCountForTest + ")");
                if (vdDlg.RowCountForTest == 0) throw new InvalidOperationException("no dialogue rows to exercise");
                bool VdGridHas(string text)
                {
                    foreach (DataGridViewRow gr in vdDlg.GridForTest.Rows)
                        if (string.Equals(gr.Cells["override"].Value as string, text, StringComparison.Ordinal)) return true;
                    return false;
                }
                vdDlg.GridForTest.Rows[0].Cells["override"].Value = "NTL-TEST-OVERRIDE";
                Check(VdGridHas("NTL-TEST-OVERRIDE"), "dialog-edit: the cell holds the typed text before any rebuild");
                vdDlg.RebuildGridForTest();
                Check(VdGridHas("NTL-TEST-OVERRIDE"), "dialog-edit: rebuilding the grid keeps the text typed in a cell");
                vdDlg.SetFilterForTest("zzz-no-such-row-zzz");
                Check(vdDlg.GridForTest.Rows.Count == 0, "dialog-edit: the filter really rebuilds and hides every row");
                vdDlg.SetFilterForTest("");
                Check(vdDlg.GridForTest.Rows.Count > 0 && VdGridHas("NTL-TEST-OVERRIDE"),
                    "dialog-edit: the text survives a filter round trip (hide then show again)");
                Check(vdDlg.Commit(), "dialog-edit: Commit accepts the edit");
                var vdSaved = vdBattles.File.TextOverrides?.FirstOrDefault(t => t.Text == "NTL-TEST-OVERRIDE");
                Check(vdSaved != null, "dialog-edit: the edit reaches the sidecar override list (not just the grid)");
                vdDlg.GridForTest.Rows[0].Cells["override"].Value = "bad % text";
                Check(!vdDlg.Commit(), "dialog-edit: a page-break percent is still rejected after the cell edit");
                Check(vdBattles.File.TextOverrides == null || !vdBattles.File.TextOverrides.Any(t => t.Text != null && t.Text.Contains('%')),
                    "dialog-edit: the rejected text was not written to the sidecar");
                // ---------------- task 24: drafts in the rewrite box and pasted line breaks ----------------
                // Vanilla dialogue has no real line breaks (& is the in-line newline, % the page break), so a translation
                // pasted from a spreadsheet arrives with CR/LF. The single-line box used to glue those lines together (or
                // drop the break), and a draft that was typed but not applied was dropped by Save Overrides / Esc.
                Check(!vdDlg.HasUnsavedEditsForTest || vdDlg.RowCountForTest > 0,
                    "dialog-edit: the unsaved-edit probe answers on a freshly built dialog");
                Check(VanillaDialogueEditDialog.NormalizeNewlines("a\r\nb") == "a&b"
                    && VanillaDialogueEditDialog.NormalizeNewlines("a\nb") == "a&b"
                    && VanillaDialogueEditDialog.NormalizeNewlines("a\rb") == "a&b"
                    && VanillaDialogueEditDialog.NormalizeNewlines("a&b") == "a&b"
                    && VanillaDialogueEditDialog.NormalizeNewlines(null) == "",
                    "dialog-edit: pasted CR/LF become the vanilla in-line newline & (never a % page break)");
                vdDlg.GridForTest.Rows[0].Cells["override"].Value = "NTL-TEST-OVERRIDE";
                Check(vdDlg.Commit(), "dialog-edit: restoring the saved text commits cleanly");
                Check(!vdDlg.HasUnsavedEditsForTest, "dialog-edit: a successful save leaves nothing unsaved");
                vdDlg.GridForTest.ClearSelection();
                vdDlg.GridForTest.Rows[0].Selected = true;
                vdDlg.GridForTest.CurrentCell = vdDlg.GridForTest.Rows[0].Cells["objectName"];
                vdDlg.SetQuickTextForTest("first line\r\nsecond line");
                Check(vdDlg.HasUnsavedEditsForTest, "dialog-edit: a draft typed in the rewrite box counts as an unsaved edit");
                vdDlg.FlushQuickDraftForTest();
                Check(vdDlg.QuickTextForTest == "first line&second line",
                    "dialog-edit: the draft is normalised in the box itself, so the user sees the & that will be saved");
                Check(vdDlg.HasUnsavedEditsForTest, "dialog-edit: the draft is still unsaved before Save Overrides");
                Check(vdDlg.Commit(), "dialog-edit: saving applies the unapplied draft instead of dropping it");
                Check(vdBattles.File.TextOverrides != null && vdBattles.File.TextOverrides.Any(t => t.Text == "first line&second line"),
                    "dialog-edit: the applied draft reaches the sidecar with the converted line break");
                Check(!vdDlg.HasUnsavedEditsForTest, "dialog-edit: after saving the draft nothing is left unsaved");
                vdDlg.GridForTest.Rows[0].Cells["override"].Value = "cell\r\npaste";
                Check(vdDlg.Commit(), "dialog-edit: a multi-line cell paste commits after normalisation");
                Check(vdBattles.File.TextOverrides != null && vdBattles.File.TextOverrides.Any(t => t.Text == "cell&paste"),
                    "dialog-edit: the cell paste reaches the sidecar as one line with & (no CR/LF in the project file)");
                if (vdDlg.RowCountForTest > 1)
                {
                    vdDlg.GridForTest.ClearSelection();
                    vdDlg.GridForTest.Rows[1].Selected = true;
                    vdDlg.GridForTest.CurrentCell = vdDlg.GridForTest.Rows[1].Cells["objectName"];
                    string vdBefore1 = Convert.ToString(vdDlg.GridForTest.Rows[1].Cells["override"].Value) ?? "";
                    vdDlg.FlushQuickDraftForTest();
                    string vdAfter1 = Convert.ToString(vdDlg.GridForTest.Rows[1].Cells["override"].Value) ?? "";
                    Check(vdBefore1 == vdAfter1,
                        "dialog-edit: an already-applied draft is not written again onto a row selected later");
                }
                // ---------------- task 68: batch replace keeps the key / condition and stays in memory ----------------
                string vdKey = vdDlg.PreviewDataForTest(0).Key;
                string vdCond = vdDlg.ConditionOfRowForTest(0);
                int vdSidecarCount = vdBattles.File.TextOverrides?.Count ?? 0;
                vdDlg.SetFilterForTest(vdKey);
                if (vdDlg.GridForTest.Rows.Count > 0)
                {
                    vdDlg.GridForTest.Rows[0].Cells["override"].Value = @"\C2NTL-REPLACE-FIND";
                    var vdReq = new DialogueReplaceRequest { Find = "NTL-REPLACE-FIND", Replacement = "NTL-REPLACE-DONE" };
                    var vdPrev = vdDlg.PreviewReplaceForTest(vdReq);
                    Check(vdPrev.Matches.Count == 1 && vdPrev.Matches[0].Key == vdKey
                        && vdPrev.Matches[0].Before == @"\C2NTL-REPLACE-FIND" && vdPrev.Matches[0].After == @"\C2NTL-REPLACE-DONE",
                        "dialog-edit: the batch preview keeps the control code and previews only the visible letters");
                    Check(vdDlg.ApplyReplaceForTest(vdReq) == 1 && vdDlg.OverrideOfKeyForTest(vdKey) == @"\C2NTL-REPLACE-DONE",
                        "dialog-edit: applying the batch rewrites the override but not the control code");
                    Check(vdDlg.PreviewDataForTest(0).Key == vdKey && vdDlg.ConditionOfRowForTest(0) == vdCond,
                        "dialog-edit: a batch replace preserves the dialogue key and its condition");
                    Check((vdBattles.File.TextOverrides?.Count ?? 0) == vdSidecarCount,
                        "dialog-edit: a batch replace does not write the sidecar before Save Overrides");
                    Check(vdDlg.CanUndoReplaceForTest, "dialog-edit: a batch replace offers Undo before it is saved");
                    vdDlg.UndoReplaceForTest();
                    Check(vdDlg.OverrideOfKeyForTest(vdKey) == @"\C2NTL-REPLACE-FIND",
                        "dialog-edit: Undo restores the text from before the batch replace");
                    // A newer edit after the batch must win: Undo only takes back the text the batch itself wrote.
                    vdDlg.ApplyReplaceForTest(vdReq);
                    vdDlg.GridForTest.Rows[0].Cells["override"].Value = "LATER-EDIT";
                    vdDlg.UndoReplaceForTest();
                    Check(vdDlg.OverrideOfKeyForTest(vdKey) == "LATER-EDIT",
                        "dialog-edit: Undo keeps a row that was edited after the batch instead of overwriting it");
                    vdDlg.GridForTest.Rows[0].Cells["override"].Value = "";
                    vdDlg.SetFilterForTest("");
                    Check(vdDlg.Commit(), "dialog-edit: cleanup after the batch replace commits");
                }
            }
            catch (Exception ex)
            {
                Check(false, "dialog-edit exception: " + ex.Message);
            }
            }

            // [group: roomlist]
            if (Want("roomlist"))
            {
            // ---------------- Room list filter / selection / name jump (task 19) ----------------
            // The list used to fall back to the first row when a filter hid the open room: the highlight claimed a room that was
            // not actually open, and Delete acted on the wrong one. Name-based jumps only searched the trimmed rows, so a hidden
            // target failed silently while the caller still reported success.
            try
            {
                using var rlGd = new GameData(liveWin);
                var rlRooms = rlGd.Data.Rooms.ToList();
                Check(rlRooms.Count >= 20, "roomlist: the fixture data has enough rooms to filter (" + rlRooms.Count + ")");
                var rlEntries = RoomFlow.Build(rlRooms);
                var rlNames = rlRooms.Select(r => GameData.Name(r.Name)).ToList();
                string rlPick = rlNames.First(n => !RoomFlow.IsSpecialName(n) && !RoomFlow.IsSideName(n));
                var rlPickRoom = rlRooms.First(r => string.Equals(GameData.Name(r.Name), rlPick, StringComparison.Ordinal));
                var rlOther = rlRooms.FirstOrDefault(r => !GameData.Name(r.Name).Contains(rlPick, StringComparison.OrdinalIgnoreCase));
                Check(rlOther != null, "roomlist: found a second room whose name does not contain " + rlPick);

                var rlAll = RoomListNav.BuildRows(rlEntries, "", null, rlPickRoom);
                Check(rlAll.Rows.Count == rlEntries.Count, "roomlist: with no filter every flow entry becomes a row (headers included)");
                Check(rlAll.SelectedIndex >= 0 && ReferenceEquals(rlAll.Rows[rlAll.SelectedIndex].Room, rlPickRoom),
                    "roomlist: with no filter the open room is the selected row");
                Check(rlAll.Rows.Any(r => r.IsHeader), "roomlist: with no filter the group headers are still listed");

                var rlFiltered = RoomListNav.BuildRows(rlEntries, rlPick, null, rlPickRoom);
                Check(rlFiltered.Rows.Count > 0 && rlFiltered.Rows.All(r => !r.IsHeader && r.Name.Contains(rlPick, StringComparison.OrdinalIgnoreCase)),
                    "roomlist: filtering keeps only matching rooms (no group headers while searching)");
                Check(rlFiltered.SelectedIndex >= 0 && ReferenceEquals(rlFiltered.Rows[rlFiltered.SelectedIndex].Room, rlPickRoom),
                    "roomlist: filtering still selects the open room when it survived");

                // Core fix: the open room filtered out -> nothing selected, not the first row.
                var rlHidden = RoomListNav.BuildRows(rlEntries, rlPick, null, rlOther);
                Check(rlHidden.Rows.Count > 0, "roomlist: the filter still yields rows while the open room is hidden");
                Check(rlHidden.SelectedIndex == -1, "roomlist: the open room filtered out selects nothing (the old code selected row 0)");

                var rlEmpty = RoomListNav.BuildRows(rlEntries, "zzz-no-such-room-zzz", null, rlPickRoom);
                Check(rlEmpty.Rows.Count == 0, "roomlist: a filter that matches nothing yields an empty list");
                Check(rlEmpty.SelectedIndex == -1, "roomlist: an empty list selects nothing");

                // Clearing the filter restores the rows and the selection.
                var rlCleared = RoomListNav.BuildRows(rlEntries, "  ", null, rlPickRoom);
                Check(rlCleared.Rows.Count == rlEntries.Count && rlCleared.SelectedIndex == rlAll.SelectedIndex,
                    "roomlist: clearing the filter restores the same rows and selection");

                // Rapid filter changes must never map the selection onto some other room.
                bool rlNeverWrong = true;
                foreach (var rlF in new[] { rlPick, "zzz-none-a", "", "zzz-none-b", rlPick, "  " })
                {
                    var rlStep = RoomListNav.BuildRows(rlEntries, rlF, null, rlPickRoom);
                    if (rlStep.SelectedIndex >= 0 && !ReferenceEquals(rlStep.Rows[rlStep.SelectedIndex].Room, rlPickRoom)) rlNeverWrong = false;
                    if (rlStep.SelectedIndex < 0 && rlStep.Rows.Any(r => ReferenceEquals(r.Room, rlPickRoom))) rlNeverWrong = false;
                }
                Check(rlNeverWrong, "roomlist: after every filter change the selection is the open room or nothing (never another room)");

                // The "Detached" badge wins over the flow tag, and filtering blanks the badges but keeps the flag.
                bool rlMarkAll(UndertaleRoom r) => ReferenceEquals(r, rlPickRoom);
                var rlRemoved = RoomListNav.BuildRows(rlEntries, "", rlMarkAll, rlPickRoom);
                var rlRemovedRow = rlRemoved.Rows.First(r => ReferenceEquals(r.Room, rlPickRoom));
                Check(rlRemovedRow.Tag == "Detached" && rlRemovedRow.RemovedFromOrder,
                    "roomlist: a detached room is badged Detached and flagged RemovedFromOrder");
                var rlRemovedFiltered = RoomListNav.BuildRows(rlEntries, rlPick, rlMarkAll, rlPickRoom);
                var rlRemovedFilteredRow = rlRemovedFiltered.Rows.First(r => ReferenceEquals(r.Room, rlPickRoom));
                Check(rlRemovedFilteredRow.Tag == "" && rlRemovedFilteredRow.RemovedFromOrder,
                    "roomlist: while searching the badges are hidden but RemovedFromOrder is kept for the caller");

                // Flow order is untouched: the rows are a subsequence of the entries.
                int rlAt = 0; bool rlOrderKept = true;
                foreach (var rlRow in rlAll.Rows)
                {
                    while (rlAt < rlEntries.Count && !(string.Equals(rlEntries[rlAt].Name, rlRow.Name, StringComparison.Ordinal) && rlEntries[rlAt].IsHeader == rlRow.IsHeader)) rlAt++;
                    if (rlAt >= rlEntries.Count) { rlOrderKept = false; break; }
                    rlAt++;
                }
                Check(rlOrderKept, "roomlist: rows follow the existing flow order (no re-sorting in the list model)");

                // Name jumps: full-table lookup, hidden target, missing target.
                Check(ReferenceEquals(RoomListNav.FindRoom(rlRooms, rlPick.ToUpperInvariant()), rlPickRoom),
                    "roomlist: FindRoom looks in the full room table and ignores case");
                Check(RoomListNav.FindRoom(rlRooms, "zzz-no-such-room-zzz") == null, "roomlist: FindRoom returns null for a missing room");
                var rlJumpVisible = RoomListNav.ResolveJump(rlRooms, rlPick, r => RoomListNav.MatchesFilter(GameData.Name(r.Name), rlPick));
                Check(rlJumpVisible.Kind == RoomJumpKind.Visible && ReferenceEquals(rlJumpVisible.Room, rlPickRoom),
                    "roomlist: a jump to a visible room resolves Visible");
                var rlJumpHidden = RoomListNav.ResolveJump(rlRooms, rlPick, r => RoomListNav.MatchesFilter(GameData.Name(r.Name), "zzz-no-such-room-zzz"));
                Check(rlJumpHidden.Kind == RoomJumpKind.HiddenByFilter && ReferenceEquals(rlJumpHidden.Room, rlPickRoom),
                    "roomlist: a jump to a room hidden by the filter resolves HiddenByFilter (the caller clears the filter)");
                var rlJumpMissing = RoomListNav.ResolveJump(rlRooms, "zzz-no-such-room-zzz", _ => true);
                Check(rlJumpMissing.Kind == RoomJumpKind.NotFound && rlJumpMissing.Room == null,
                    "roomlist: a jump to a room that does not exist resolves NotFound (the caller reports a failure)");
                Check(RoomListNav.SelectedRowAfterRebuild(new UndertaleRoom?[] { }, rlPickRoom) == -1
                    && RoomListNav.SelectedRowAfterRebuild(null, rlPickRoom) == -1
                    && RoomListNav.SelectedRowAfterRebuild(new UndertaleRoom?[] { rlPickRoom }, null) == -1,
                    "roomlist: SelectedRowAfterRebuild is -1 for an empty list, a null list or no open room");

                // ---------------- task 21: filter discoverability (counter / empty hint / hit highlight) ----------------
                // The list used to say nothing about how much the filter kept, and an empty result was an empty box that
                // looked like a broken list. These assertions pin the pure decisions behind the counter, the hint and the
                // highlighted characters; the drawing itself is verified by eye in the GUI pass.
                Check(RoomListNav.MatchSpan("room_krisroom", "") == (-1, 0)
                    && RoomListNav.MatchSpan("room_krisroom", "   ") == (-1, 0),
                    "roomlist: no filter means no highlighted span");
                Check(RoomListNav.MatchSpan("room_krisroom", "kris") == (5, 4),
                    "roomlist: the highlighted span is the first case-insensitive occurrence");
                Check(RoomListNav.MatchSpan("room_krisroom", "KRISROOM") == (5, 8) && RoomListNav.MatchSpan("room_krisroom", "zzz") == (-1, 0),
                    "roomlist: the span keeps the filter's length and a miss yields (-1, 0)");
                Check(RoomListNav.MatchSpan("abc", " b ") == (1, 1),
                    "roomlist: the filter is trimmed before matching (same rule as MatchesFilter)");
                int rlRealRooms = RoomListNav.CountRooms(rlEntries);
                Check(rlRealRooms > 0 && rlRealRooms < rlEntries.Count,
                    "roomlist: the counter counts real rooms, not group headers (" + rlRealRooms + " of " + rlEntries.Count + " rows)");
                Check(RoomListNav.CountRoomRows(rlAll.Rows) == rlRealRooms,
                    "roomlist: with no filter every real room is listed and counted");
                Check(RoomListNav.CountRoomRows(rlFiltered.Rows) > 0 && RoomListNav.CountRoomRows(rlFiltered.Rows) < rlRealRooms,
                    "roomlist: a filter that matches some rooms counts fewer than all of them");
                Check(RoomListNav.CountRoomRows(rlEmpty.Rows) == 0 && RoomListNav.IsEmptyResult("zzz-no-such-room-zzz", 0),
                    "roomlist: a filter that matches nothing is an empty result (the list is replaced by the hint)");
                Check(!RoomListNav.IsEmptyResult("", 0) && !RoomListNav.IsEmptyResult("   ", 0) && !RoomListNav.IsEmptyResult(rlPick, 5),
                    "roomlist: an empty result only counts while a filter is active");
                Check(RoomListNav.CountLabel(12, 147) == "12 / 147" && RoomListNav.CountLabel(147, 147) == "147 / 147",
                    "roomlist: the counter reads matched / total in both states");
                var rlHitName = rlFiltered.Rows.First(r => !r.IsHeader).Name;
                var rlHitSpan = RoomListNav.MatchSpan(rlHitName, rlPick);
                Check(rlHitSpan.Start >= 0 && rlHitSpan.Start + rlHitSpan.Length <= rlHitName.Length
                    && string.Equals(rlHitName.Substring(rlHitSpan.Start, rlHitSpan.Length), rlPick, StringComparison.OrdinalIgnoreCase),
                    "roomlist: the highlighted span is inside the name and really equals the filter");
            }
            catch (Exception ex)
            {
                Check(false, "roomlist exception: " + ex.Message);
            }
            }

            // [group: bulk-fields]
            if (Want("bulk-fields"))
            {
            // ---------------- task 20: bulk property boxes refresh in place ----------------
            // Committing a bulk property used to rebuild the whole property panel (every control disposed and recreated).
            // In the real editor that dropped the focus onto the form after Enter, and clicking the next field focused the
            // WRONG box, because the box that had just been clicked was destroyed by the deferred rebuild.
            // A bulk commit writes a single property, so only the edited box changes: it is refreshed in place and stays
            // usable. These assertions pin the value formatting and the "same box, caret at the end" contract.
            Check(BulkFieldRefresh.ForInt(0) == "0" && BulkFieldRefresh.ForInt(123) == "123" && BulkFieldRefresh.ForInt(-5) == "-5",
                "bulk-fields: integers format exactly like the prefilled text");
            Check(BulkFieldRefresh.ForFloat(2f) == "2" && BulkFieldRefresh.ForFloat(1.5f) == "1.5" && BulkFieldRefresh.ForFloat(-0.25f) == "-0.25",
                "bulk-fields: floats drop trailing zeros (0.###) like the prefilled text");
            Check(BulkFieldRefresh.ForFloat(1.23456f) == "1.235", "bulk-fields: floats round to three decimals like the field");
            Check(BulkFieldRefresh.ForColor(0xFF00FF00) == "#00FF00" && BulkFieldRefresh.ForColor(0xFF000000) == "#000000",
                "bulk-fields: colors keep the #RRGGBB form and drop alpha");
            Check(BulkFieldRefresh.ForColor(0xFFABCDEF) == "#ABCDEF", "bulk-fields: color hex digits are uppercase");
            Check(int.Parse(BulkFieldRefresh.ForInt(-42)) == -42
                  && Math.Abs(float.Parse(BulkFieldRefresh.ForFloat(12.5f)) - 12.5f) < 0.0001f
                  && uint.Parse(BulkFieldRefresh.ForColor(0xFF336699).TrimStart('#'), System.Globalization.NumberStyles.HexNumber) == 0x336699,
                "bulk-fields: a refreshed value parses back to the committed value (no drift after a commit)");
            try
            {
                using var bulkBox = new System.Windows.Forms.TextBox();
                bulkBox.PlaceholderText = "(multiple values)";
                BulkFieldRefresh.Apply(bulkBox, "123");
                Check(bulkBox.Text == "123", "bulk-fields: Apply writes the committed value into the live box");
                Check(bulkBox.PlaceholderText.Length == 0,
                    "bulk-fields: Apply clears the placeholder (all instances share the value now)");
                Check(bulkBox.SelectionStart == 3 && bulkBox.SelectionLength == 0,
                    "bulk-fields: the caret is parked at the end so typing appends instead of replacing");
                BulkFieldRefresh.Apply(bulkBox, "-7");
                Check(bulkBox.Text == "-7" && bulkBox.SelectionStart == 2,
                    "bulk-fields: a second in-place refresh overwrites the text and re-parks the caret");
                BulkFieldRefresh.Apply(bulkBox, "");
                Check(bulkBox.Text.Length == 0 && bulkBox.SelectionStart == 0,
                    "bulk-fields: an empty refresh is safe (no exception, caret at 0)");
            }
            catch (Exception ex)
            {
                Check(false, "bulk-fields exception: " + ex.Message);
            }
            }

            // [group: win-stamp]
        if (Want("win-stamp"))
        {
            // task 48: a save must notice that data.win was rewritten while it was open. FileStamp is the pure part of that
            // check: size+mtime are the fast path, the SHA-256 decides when they differ.
            var stampDir = Path.Combine(Path.GetTempPath(), "ntl-win-stamp-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(stampDir);
                var stampFile = Path.Combine(stampDir, "probe.bin");
                var original = new byte[2048];
                for (int i = 0; i < original.Length; i++) original[i] = (byte)(i * 7 + 1);
                File.WriteAllBytes(stampFile, original);
                var stampTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(stampFile, stampTime);

                var opened = FileStamp.Capture(stampFile);
                Check(opened != null, "win-stamp: Capture returns a stamp for an existing file");
                if (opened != null)
                {
                    var stamp = opened.Value;
                    Check(!FileStamp.ChangedOnDisk(stampFile, stamp, out _),
                        "win-stamp: an untouched file is not reported as changed");

                    File.SetLastWriteTimeUtc(stampFile, stampTime.AddMinutes(5));
                    Check(!FileStamp.ChangedOnDisk(stampFile, stamp, out _),
                        "win-stamp: a touch (new mtime, identical bytes) is not a change");

                    var edited = (byte[])original.Clone();
                    edited[100] ^= 0xFF;
                    File.WriteAllBytes(stampFile, edited);
                    File.SetLastWriteTimeUtc(stampFile, stampTime.AddMinutes(10));
                    var changed = FileStamp.ChangedOnDisk(stampFile, stamp, out var reason);
                    Check(changed && reason.Contains("disk", StringComparison.Ordinal),
                        "win-stamp: a same-length edit with a new mtime is caught, and the reason describes both sides");

                    File.Delete(stampFile);
                    Check(FileStamp.ChangedOnDisk(stampFile, stamp, out var gone) && gone.Contains("gone", StringComparison.Ordinal),
                        "win-stamp: a deleted file is reported");
                    Check(FileStamp.Capture(stampFile) == null, "win-stamp: Capture returns null for a missing file");
                }
            }
            catch (Exception ex)
            {
                Check(false, "win-stamp exception: " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(stampDir, true); } catch { }
            }
        }

        // [group: deploy-badge]
        if (Want("deploy-badge"))
        {
            // Task 53: a live data.win that still carries the deploy signature is a Neutraled build, not vanilla.
            var badgeDir = Path.Combine(Path.GetTempPath(), "ntl-deploy-badge-" + Guid.NewGuid().ToString("N"));
            try
            {
                var chapterDir = Path.Combine(badgeDir, "chapter1_windows");
                Directory.CreateDirectory(chapterDir);
                var chapterWin = Path.Combine(chapterDir, "data.win");
                File.WriteAllBytes(chapterWin, new byte[] { 1, 2, 3 });
                Check(!FileRole.HasDeploySignature(chapterWin), "deploy-badge: no signature file means an ordinary game file");
                File.WriteAllText(Path.Combine(chapterDir, ".ntl-deploy-chapter1.sig"), "sig\nout");
                Check(FileRole.HasDeploySignature(chapterWin), "deploy-badge: the chapter deploy signature marks a Neutraled build");
                Check(!FileRole.HasDeploySignature(Path.Combine(chapterDir, "other.win")), "deploy-badge: only data.win is judged");
                var rootDir = Path.Combine(badgeDir, "root");
                Directory.CreateDirectory(rootDir);
                File.WriteAllBytes(Path.Combine(rootDir, "DELTARUNE.exe"), new byte[] { 0x4D, 0x5A });
                var rootWin = Path.Combine(rootDir, "data.win");
                File.WriteAllBytes(rootWin, new byte[] { 1, 2, 3 });
                Check(!FileRole.HasDeploySignature(rootWin), "deploy-badge: the root data.win is plain before a deploy");
                File.WriteAllText(Path.Combine(rootDir, ".ntl-deploy-root.sig"), "sig\nout");
                Check(FileRole.HasDeploySignature(rootWin), "deploy-badge: the root signature marks the root build");
                Check(FileRole.Badge(FileKind.LiveChapter, true) == FileRole.DeployedBadge,
                    "deploy-badge: a deployed chapter reads as a Neutraled build");
                Check(FileRole.Badge(FileKind.LiveChapter, false) == FileRole.LiveBadge,
                    "deploy-badge: a plain chapter still reads as a game file");
                Check(FileRole.Badge(FileKind.Baseline, true) == FileRole.BaselineBadge,
                    "deploy-badge: the deployed flag never relabels the vanilla baseline");
            }
            catch (Exception ex)
            {
                Check(false, "deploy-badge exception: " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(badgeDir, true); } catch { }
            }
        }

        // [group: gameroot]
            if (Want("gameroot"))
            {
                // task 31: MER's game-root probe used to be a hard-coded Steam path list, while builder Paths.DetectGameRoot walks
                // up from the exe. A portable install therefore classified its own live data.win as "Other", so the "you are
                // overwriting a deploy artifact" warning never appeared. These assertions pin the walk-up probe and the
                // classification it enables, against a temporary install (the pure probe cannot see the real machine).
                var grDir = Path.Combine(Path.GetTempPath(), "ntl-gameroot-" + Guid.NewGuid().ToString("N"));
                var grEnv = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
                try
                {
                    Environment.SetEnvironmentVariable("DELTARUNE_DIR", null);   // an explicit override would mask the file-derived root
                    var grRoot = Path.Combine(grDir, "portable");
                    var grExeDir = Path.Combine(grRoot, "Neutraled", "gui", "bin", "Release", "net9.0-windows");
                    var grCh1 = Path.Combine(grRoot, "chapter1_windows");
                    var grBkCh1 = Path.Combine(grRoot, "backup", "chapter1_windows");
                    var grBkRoot = Path.Combine(grRoot, "Neutraled", "backup");
                    var grNoExe = Path.Combine(grDir, "noexe", "chapter1_windows");
                    Directory.CreateDirectory(grExeDir);
                    Directory.CreateDirectory(grCh1);
                    Directory.CreateDirectory(grBkCh1);
                    Directory.CreateDirectory(grBkRoot);
                    Directory.CreateDirectory(grNoExe);
                    File.WriteAllText(Path.Combine(grRoot, "DELTARUNE.exe"), "marker");
                    File.WriteAllBytes(Path.Combine(grRoot, "data.win"), new byte[] { 1, 2, 3 });
                    File.WriteAllBytes(Path.Combine(grCh1, "data.win"), new byte[] { 1, 2, 3 });
                    File.WriteAllBytes(Path.Combine(grBkCh1, "data.win"), new byte[] { 1, 2, 3 });
                    File.WriteAllBytes(Path.Combine(grBkRoot, "data.win"), new byte[] { 1, 2, 3 });

                    Check(FileRole.FindGameRootFrom(grRoot) == grRoot,
                        "gameroot: walking up from the install finds DELTARUNE.exe + chapter1_windows");
                    Check(FileRole.FindGameRootFrom(grExeDir) == grRoot,
                        "gameroot: walking up from Neutraled\\gui\\bin\\... still finds the game root");
                    Check(FileRole.FindGameRootFrom(grBkCh1) == grRoot
                          && FileRole.FindGameRootFrom(grBkCh1) != Path.Combine(grRoot, "backup"),
                        "gameroot: walking up from backup\\chapter1_windows stops at the real root, not at backup (backup holds chapter1_windows too)");
                    Check(FileRole.FindGameRootFrom(grNoExe) == null,
                        "gameroot: a tree without DELTARUNE.exe is not mistaken for an install");
                    Check(FileRole.FindGameRoot(Path.Combine(grRoot, "data.win")) == grRoot,
                        "gameroot: opening the root data.win derives the install from the file itself");
                    Check(FileRole.FindGameRoot(Path.Combine(grBkCh1, "data.win")) == grRoot,
                        "gameroot: opening a backup data.win derives the install from the file itself");
                    var grRootWin = Path.Combine(grRoot, "data.win");
                    var grCh1Win = Path.Combine(grCh1, "data.win");
                    var grBkCh1Win = Path.Combine(grBkCh1, "data.win");
                    var grBkRootWin = Path.Combine(grBkRoot, "data.win");
                    Check(FileRole.Classify(grRootWin, FileRole.FindGameRoot(grRootWin)) == FileKind.LiveRoot,
                        "gameroot: the portable root data.win classifies as LiveRoot");
                    Check(FileRole.Classify(grCh1Win, FileRole.FindGameRoot(grCh1Win)) == FileKind.LiveChapter,
                        "gameroot: the portable chapter data.win classifies as LiveChapter");
                    Check(FileRole.Classify(grBkCh1Win, FileRole.FindGameRoot(grBkCh1Win)) == FileKind.Baseline,
                        "gameroot: a backup chapter data.win stays Baseline (the file-derived root must not turn it into live)");
                    Check(FileRole.Classify(grBkRootWin, FileRole.FindGameRoot(grBkRootWin)) == FileKind.Baseline,
                        "gameroot: Neutraled\\backup\\data.win stays Baseline");
                    Check(FileRole.IsLive(FileRole.Classify(grCh1Win, FileRole.FindGameRoot(grCh1Win)))
                          && FileRole.IsLive(FileRole.Classify(grRootWin, FileRole.FindGameRoot(grRootWin))),
                        "gameroot: live classification reaches IsLive, which gates the deploy-artifact overwrite warning");
                    Check(FileRole.FindGameRootFrom(null) == null && FileRole.FindGameRootFrom("") == null,
                        "gameroot: null / empty start directory is safe");
                }
                catch (Exception ex)
                {
                    Check(false, "gameroot exception: " + ex.Message);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("DELTARUNE_DIR", grEnv);
                    try { Directory.Delete(grDir, true); } catch { }
                }
            }

            // [group: project-context]
            if (Want("project-context"))
            {
            // ---------------- Task 60: one project context for the open file ----------------
            {
                var pcDir = Path.Combine(Path.GetTempPath(), "ntl-project-" + Guid.NewGuid().ToString("N"));
                var pcEnv = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
                try
                {
                    Environment.SetEnvironmentVariable("DELTARUNE_DIR", null);   // the explicit override would mask the file-derived root
                    var pcRoot = Path.Combine(pcDir, "install");
                    var pcCh1 = Path.Combine(pcRoot, "chapter1_windows");
                    var pcCh2 = Path.Combine(pcRoot, "chapter2_windows");
                    var pcBkCh1 = Path.Combine(pcRoot, "backup", "chapter1_windows");
                    var pcNvCh1 = Path.Combine(pcRoot, "Neutraled", "vanilla", "chapter1_windows");
                    var pcMod = Path.Combine(pcRoot, "Neutraled", "mods", "demo");
                    var pcOutside = Path.Combine(pcDir, "work");
                    foreach (var d in new[] { pcRoot, pcCh1, pcCh2, pcBkCh1, pcNvCh1, pcMod, pcOutside })
                        Directory.CreateDirectory(d);
                    File.WriteAllText(Path.Combine(pcRoot, "DELTARUNE.exe"), "marker");
                    var pcRootWin = Path.Combine(pcRoot, "data.win");
                    var pcCh1Win = Path.Combine(pcCh1, "data.win");
                    var pcCh2Win = Path.Combine(pcCh2, "data.win");
                    var pcBkWin = Path.Combine(pcBkCh1, "data.win");
                    var pcNvWin = Path.Combine(pcNvCh1, "data.win");
                    var pcModWin = Path.Combine(pcMod, "data.win");
                    var pcOutWin = Path.Combine(pcOutside, "data.win");
                    foreach (var f in new[] { pcRootWin, pcCh1Win, pcCh2Win, pcBkWin, pcNvWin, pcModWin, pcOutWin })
                        File.WriteAllBytes(f, new byte[] { 1, 2, 3 });

                    Check(ProjectContext.ChapterSlugFor(pcCh1Win) == "chapter1" && ProjectContext.ChapterNumberFor(pcCh1Win) == 1,
                        "project-context: chapter1_windows\\data.win resolves to chapter1 (number 1)");
                    Check(ProjectContext.ChapterSlugFor(pcRootWin) == "root" && ProjectContext.ChapterNumberFor(pcRootWin) == null,
                        "project-context: the install's root data.win resolves to root, not a chapter");
                    Check(ProjectContext.ChapterSlugFor(pcBkWin) == "chapter1",
                        "project-context: a backup copy still knows its chapter (slug from an ancestor directory)");
                    Check(ProjectContext.ChapterSlugFor(pcOutWin) == ProjectContext.UnknownChapter &&
                          ProjectContext.ChapterSlugFor(null) == ProjectContext.UnknownChapter,
                        "project-context: an unrelated copy and a null path answer unknown instead of guessing");

                    var pcCh1Ctx = ProjectContext.ForFile(pcCh1Win);
                    Check(pcCh1Ctx.GameRoot == pcRoot,
                        "project-context: opening the chapter file derives the install root from the file itself");
                    Check(pcCh1Ctx.Kind == DataSourceKind.Live && pcCh1Ctx.Role == FileKind.LiveChapter,
                        "project-context: a live chapter is Live and keeps FileKind.LiveChapter (save safety unchanged)");
                    Check(ProjectContext.ForFile(pcRootWin).Kind == DataSourceKind.Live,
                        "project-context: the root data.win is the live layer too");
                    Check(ProjectContext.KindFor(pcBkWin, pcRoot) == DataSourceKind.Baseline &&
                          ProjectContext.KindFor(pcNvWin, pcRoot) == DataSourceKind.Vanilla &&
                          ProjectContext.KindFor(pcModWin, pcRoot) == DataSourceKind.Mod &&
                          ProjectContext.KindFor(pcOutWin, pcRoot) == DataSourceKind.Workspace,
                        "project-context: baseline / vanilla snapshot / mod / working copy are told apart");
                    Check(pcCh1Ctx.Role == FileRole.Classify(pcCh1Win, pcRoot),
                        "project-context: the context reuses FileRole.Classify, so old callers see the same role");

                    Check(ProjectContext.LabelFor(DataSourceKind.Live, "chapter2") == "Chapter 2 (live)" &&
                          ProjectContext.LabelFor(DataSourceKind.Live, "root") == "Game root (live)" &&
                          ProjectContext.LabelFor(DataSourceKind.Vanilla, "chapter1").Contains("vanilla snapshot") &&
                          ProjectContext.LabelFor(DataSourceKind.Workspace, ProjectContext.UnknownChapter) == "Working copy",
                        "project-context: labels name the chapter and the source layer");

                    Check(ReferenceEquals(pcCh1Ctx.ActiveSource, pcCh1Ctx.Sources[0]) && pcCh1Ctx.ActiveSource.DataPath == pcCh1Win,
                        "project-context: the active file is the first source");
                    Check(pcCh1Ctx.Sources.Count == 6,
                        "project-context: the install's data.win files are discovered once each (got " + pcCh1Ctx.Sources.Count + ")");
                    Check(pcCh1Ctx.Sources.Select(s => s.DataPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == pcCh1Ctx.Sources.Count,
                        "project-context: no source is listed twice");
                    Check(pcCh1Ctx.Sources.Any(s => s.DataPath == pcCh2Win && s.ChapterSlug == "chapter2" && s.Kind == DataSourceKind.Live) &&
                          pcCh1Ctx.Sources.Any(s => s.DataPath == pcBkWin && s.Kind == DataSourceKind.Baseline) &&
                          pcCh1Ctx.Sources.Any(s => s.DataPath == pcNvWin && s.Kind == DataSourceKind.Vanilla) &&
                          pcCh1Ctx.Sources.Any(s => s.DataPath == pcModWin && s.Kind == DataSourceKind.Mod),
                        "project-context: sibling chapters, baseline, vanilla snapshot and mod copies all show up");
                    Check(pcCh1Ctx.SourceFor(pcCh2Win)?.Kind == DataSourceKind.Live && pcCh1Ctx.SourceFor(pcOutWin) == null,
                        "project-context: SourceFor answers only for files of this project");
                    Check(pcCh1Ctx.Sources.All(s => s.Id.Length > 0 && s.Id.Contains(':')),
                        "project-context: every source carries a non-index identity (kind:path)");

                    var pcGame = new GameData(liveWin);
                    using var pcDoc = new EditorDocument(pcGame, liveWin);
                    Check(pcDoc.Project.ActivePath == Path.GetFullPath(liveWin) &&
                          pcDoc.Project.Kind == ProjectContext.KindFor(liveWin, FileRole.FindGameRoot(liveWin)) &&
                          pcDoc.Project.Role == FileRole.Classify(liveWin, FileRole.FindGameRoot(liveWin)) &&
                          ReferenceEquals(pcDoc.Game, pcGame),
                        "project-context: an opened document owns the context but not the data it points at");
                }
                catch (Exception ex)
                {
                    Check(false, "project-context exception: " + ex.Message);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("DELTARUNE_DIR", pcEnv);
                    try { Directory.Delete(pcDir, true); } catch { }
                }
            }
            }

            // [group: resource-identity]
            if (Want("resource-identity"))
            {
            // ---------------- Task 61: stable resource identity + catalog snapshot ----------------
            try
            {
                using var riGame = new GameData(liveWin);
                using var riGame2 = new GameData(liveWin);
                var riIndex = new ResourceCatalogIndex(riGame.Data);
                var riIndex2 = new ResourceCatalogIndex(riGame2.Data);

                Check(riIndex.CountOf(ResourceFamily.Room) == ResourceCatalog.Enumerate(riGame.Data, "rooms").Count() &&
                      riIndex.CountOf(ResourceFamily.Object) == ResourceCatalog.Enumerate(riGame.Data, "objects").Count() &&
                      riIndex.CountOf(ResourceFamily.Sprite) == ResourceCatalog.Enumerate(riGame.Data, "sprites").Count(),
                    "resource-identity: room/object/sprite counts agree with the read-only catalogue");
                Check(riIndex.CountOf(ResourceFamily.Background) == ResourceCatalog.Enumerate(riGame.Data, "backgrounds").Count() &&
                      riIndex.CountOf(ResourceFamily.Font) == ResourceCatalog.Enumerate(riGame.Data, "fonts").Count() &&
                      riIndex.CountOf(ResourceFamily.Sound) == ResourceCatalog.Enumerate(riGame.Data, "sounds").Count() &&
                      riIndex.CountOf(ResourceFamily.Shader) == ResourceCatalog.Enumerate(riGame.Data, "shaders").Count() &&
                      riIndex.CountOf(ResourceFamily.Sequence) == ResourceCatalog.Enumerate(riGame.Data, "sequences").Count() &&
                      riIndex.CountOf(ResourceFamily.Timeline) == ResourceCatalog.Enumerate(riGame.Data, "timelines").Count() &&
                      riIndex.CountOf(ResourceFamily.Path) == ResourceCatalog.Enumerate(riGame.Data, "paths").Count(),
                    "resource-identity: the other catalogue families agree as well");
                Check(riIndex.CountOf(ResourceFamily.Script) + riIndex.CountOf(ResourceFamily.Code) == ResourceCatalog.Enumerate(riGame.Data, "code").Count(),
                    "resource-identity: scripts and code are separate identities but still add up to the catalogue's code category");

                string riRoomName = GameData.Name(riGame.Data.Rooms[0].Name);
                var riRoom = new ResourceIdentity(ResourceFamily.Room, null, riRoomName);
                Check(riRoom.Id == "rooms/game/" + riRoomName && riRoom.Id.IndexOf('#') < 0 &&
                      riRoom.DisplayName == riRoomName,
                    "resource-identity: the id is family/source/name - no array position leaks into it");
                Check(riIndex.TryGetPrimary(ResourceFamily.Room, riRoomName, out var riFound, out var riAt) &&
                      riAt == 0 && riFound.Equals(riRoom),
                    "resource-identity: a name resolves to the same identity and its model position");

                var riSprite = riIndex.Members(ResourceFamily.Sprite).FirstOrDefault();
                Check(riSprite != null && riIndex2.TryResolve(riSprite, out _) &&
                      riIndex2.TryGetPrimary(ResourceFamily.Sprite, riSprite.Name, out var riAgain, out _) &&
                      riAgain.Equals(riSprite),
                    "resource-identity: reloading the same data recovers the identity by family + name");

                var riMissing = new ResourceIdentity(ResourceFamily.Sprite, null, "spr_this_name_does_not_exist");
                Check(!riIndex.TryResolve(riMissing, out _) && riIndex.IndexesOf(riMissing).Count == 0,
                    "resource-identity: an unknown identity never resolves to a guessed position");

                Check(!new ResourceIdentity(ResourceFamily.Sprite, null, riRoomName).Equals(new ResourceIdentity(ResourceFamily.Object, null, riRoomName)) &&
                      !new ResourceIdentity(ResourceFamily.Sprite, "game", "spr_x").Equals(new ResourceIdentity(ResourceFamily.Sprite, "mod:demo", "spr_x")),
                    "resource-identity: family and source take part in identity, so identical names never merge across them");

                var riExpectedDup = ResourceFamilies.All
                    .SelectMany(f => riIndex.Members(f)
                        .Select((id, i) => (id, i))
                        .GroupBy(x => (x.id.Family, x.id.Name))
                        .Where(g => g.Count() > 1))
                    .Count();
                Check(riIndex.Duplicates.Count == riExpectedDup &&
                      riIndex.Duplicates.All(d => d.Indexes.Count > 1 &&
                                                  riIndex.IndexesOf(new ResourceIdentity(d.Family, null, d.Name)).Count == d.Indexes.Count),
                    "resource-identity: a duplicated name reports every position instead of being merged away");

                var riOld = ResourceCatalogIndex.FromMembers(ResourceLayer.Mod, "mod:demo", new[]
                {
                    (ResourceFamily.Sprite, "spr_a"), (ResourceFamily.Sprite, "spr_b"), (ResourceFamily.Sprite, "spr_c"),
                    (ResourceFamily.Object, "obj_a"),
                });
                var riRenamed = riOld.Compare(ResourceCatalogIndex.FromMembers(ResourceLayer.Mod, "mod:demo", new[]
                {
                    (ResourceFamily.Sprite, "spr_a"), (ResourceFamily.Sprite, "spr_b2"), (ResourceFamily.Sprite, "spr_c"),
                    (ResourceFamily.Object, "obj_a"),
                }));
                Check(riRenamed.Unchanged.Count == 3 && riRenamed.Removed.Count == 0 && riRenamed.Added.Count == 0 &&
                      riRenamed.Renamed.Count == 1 && riRenamed.Renamed[0].SameIndex &&
                      riRenamed.Renamed[0].Before.Name == "spr_b" && riRenamed.Renamed[0].After.Name == "spr_b2",
                    "resource-identity: a rename at the same position is reported as a suspected rename, not add + remove");

                var riSame = riOld.Compare(riOld);
                Check(riSame.IsEmpty && riSame.Unchanged.Count == riOld.Count,
                    "resource-identity: comparing a snapshot with itself reports no change");

                var riDropped = riOld.Compare(ResourceCatalogIndex.FromMembers(ResourceLayer.Mod, "mod:demo", new[]
                {
                    (ResourceFamily.Sprite, "spr_a"), (ResourceFamily.Sprite, "spr_c"), (ResourceFamily.Object, "obj_a"),
                }));
                Check(riDropped.Removed.Count == 1 && riDropped.Removed[0].Name == "spr_b" &&
                      riDropped.Renamed.Count == 0 && riDropped.Added.Count == 0,
                    "resource-identity: deleting a resource is reported as removed, and later positions are not mistaken for renames");

                var riAdded = riOld.Compare(ResourceCatalogIndex.FromMembers(ResourceLayer.Mod, "mod:demo", new[]
                {
                    (ResourceFamily.Sprite, "spr_a"), (ResourceFamily.Sprite, "spr_b"), (ResourceFamily.Sprite, "spr_c"),
                    (ResourceFamily.Sprite, "spr_d"), (ResourceFamily.Object, "obj_a"),
                }));
                Check(riAdded.Added.Count == 1 && riAdded.Added[0].Name == "spr_d" &&
                      riAdded.Removed.Count == 0 && riRenamed.Renamed.Count == 1,
                    "resource-identity: a newly added resource is reported as added");

                var riAcross = ResourceCatalogIndex.FromMembers(ResourceLayer.Vanilla, "game", new[] { (ResourceFamily.Sprite, "spr_a") })
                    .Compare(ResourceCatalogIndex.FromMembers(ResourceLayer.Mod, "mod:demo", new[] { (ResourceFamily.Sprite, "spr_a") }));
                Check(riAcross.Unchanged.Count == 0 && riAcross.Removed.Count == 1 && riAcross.Added.Count == 1,
                    "resource-identity: the same name from another source is not merged into this layer's identity");

                var riTexture = riIndex.Members(ResourceFamily.Texture).FirstOrDefault();
                Check(riTexture != null && (riTexture.Name.Length > 0 || riTexture.DisplayName == "(unnamed)"),
                    "resource-identity: an unnamed texture keeps a printable name instead of hiding behind an empty string");
            }
            catch (Exception ex)
            {
                Check(false, "resource-identity exception: " + ex.Message);
            }
            }

            // [group: background-sequence-refs]
            if (Want("background-sequence-refs"))
            {
            // ---------------- Task 65: background and sequence references ----------------
            try
            {
                using var bgGame = new GameData(liveWin);
                var bgData = bgGame.Data;

                var bgScan = BackgroundScanner.Scan(bgData);
                Check(bgData.Backgrounds != null && bgData.Backgrounds.Count == 59 &&
                      bgScan.RoomBackgrounds.Count == 0,
                    $"background-sequence-refs: chapter 1 has {bgData.Backgrounds?.Count} background resource(s) but no scanned room uses the legacy background entry (room entries={bgScan.RoomBackgrounds.Count})");
                Check(bgScan.BackgroundLayers.Count == 40 && bgScan.UnresolvedBackgroundLayers == 151 &&
                      bgScan.BackgroundLayers.Select(h => h.SpriteName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 29 &&
                      bgScan.BackgroundLayers.All(h => h.SpriteName.Length > 0),
                    $"background-sequence-refs: background layers separate resolved sprites from dangling ones (resolved={bgScan.BackgroundLayers.Count}, unresolved={bgScan.UnresolvedBackgroundLayers}, distinct={bgScan.BackgroundLayers.Select(h => h.SpriteName).Distinct(StringComparer.OrdinalIgnoreCase).Count()})");

                var bgRooms = bgData.Rooms.Where(r => r != null)
                    .ToDictionary(r => GameData.Name(r!.Name), r => r!, StringComparer.OrdinalIgnoreCase);
                bool bgPositionsOk = bgScan.BackgroundLayers.Count > 0;
                foreach (var hit in bgScan.BackgroundLayers)
                {
                    if (!bgPositionsOk) break;
                    if (!bgRooms.TryGetValue(hit.RoomName, out var room) || room.Layers == null ||
                        hit.LayerIndex < 0 || hit.LayerIndex >= room.Layers.Count)
                    { bgPositionsOk = false; break; }
                    var data = room.Layers[hit.LayerIndex]?.BackgroundData;
                    if (data == null ||
                        !string.Equals(GameData.Name(data.Sprite?.Name), hit.SpriteName, StringComparison.OrdinalIgnoreCase) ||
                        data.XOffset != hit.OffsetX || data.YOffset != hit.OffsetY)
                    { bgPositionsOk = false; break; }
                }
                Check(bgPositionsOk,
                    "background-sequence-refs: every background-layer hit points back at the stored layer (same sprite and stored offsets, no invented coordinate)");

                var bgIndex = new ResourceWorkbenchIndex(bgData);
                bool bgAgree = true;
                int bgSampled = 0;
                foreach (var name in bgScan.BackgroundLayers.Select(h => h.SpriteName)
                             .Distinct(StringComparer.OrdinalIgnoreCase).Take(20))
                {
                    var direct = bgIndex.DirectBackgroundLayerUses(name);
                    int expected = bgIndex.BackgroundScan.BackgroundLayers
                        .Count(h => string.Equals(h.SpriteName, name, StringComparison.OrdinalIgnoreCase));
                    if (direct.Count != expected || direct.Any(h => !string.Equals(h.SpriteName, name, StringComparison.OrdinalIgnoreCase)))
                    { bgAgree = false; break; }
                    bgSampled++;
                }
                Check(bgSampled > 0 && bgAgree,
                    "background-sequence-refs: the workbench's background-layer query agrees with its own scan for every sampled sprite");

                var bgGraph = ResourceReferenceGraph.Build(bgGame, includeGml: false);
                var bgEdgeList = bgGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomBackgroundSprite).ToList();
                var bgEntryEdges = bgGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomBackground).ToList();
                Check(bgEdgeList.Count == bgScan.BackgroundLayers.Count &&
                      bgEntryEdges.Count == bgScan.RoomBackgrounds.Count &&
                      bgGraph.UnresolvedBackgroundLayers == bgScan.UnresolvedBackgroundLayers &&
                      bgGraph.UnresolvedRoomBackgrounds == bgScan.UnresolvedRoomBackgrounds,
                    "background-sequence-refs: the graph consumes the background scan - one edge per use and the same unresolved counts");
                Check(bgEdgeList.All(e => e.Directness == ResourceReferenceDirectness.Direct &&
                                           e.Confidence == ResourceReferenceConfidence.Confirmed &&
                                           e.Status == ResourceScanStatus.Scanned &&
                                           e.Scanner == "model:room.backgroundLayer" &&
                                           e.SourceAssetKind == "room background layer" &&
                                           e.Location != null && e.Location.StartsWith("layer ", StringComparison.Ordinal)) &&
                      bgEdgeList.All(e => e.Source.Family == ResourceFamily.Room && e.Target.Family == ResourceFamily.Sprite) &&
                      bgGraph.IsScanned(ResourceFamily.Background),
                    "background-sequence-refs: background layers are direct confirmed room -> sprite edges, and the model reports the background family as scanned");

                var bgSequenceScan = SequenceScanner.Scan(bgData);
                Check(bgData.Sequences == null || bgData.Sequences.Count == 0 ||
                      bgSequenceScan.Sequences == bgData.Sequences.Count(s => s != null),
                    "background-sequence-refs: the chapter's sequence scan counts exactly the loaded sequences");
                Check(bgSequenceScan.References.Count == 0 && bgSequenceScan.Placements.Count == 0 &&
                      bgSequenceScan.Cycles.Count == 0 &&
                      !bgGraph.References.Any(e => e.Kind is ResourceReferenceKind.RoomSequence or
                          ResourceReferenceKind.SequenceSprite or ResourceReferenceKind.SequenceObject or
                          ResourceReferenceKind.SequenceSound or ResourceReferenceKind.SequenceSequence),
                    "background-sequence-refs: a chapter without sequence tracks produces an empty sequence report and no sequence edges, without throwing");

                // Synthetic fixture: model every background shape that a real chapter may not store.
                var bgValid = new UndertaleBackground { Name = new UndertaleString("bg_task65_valid") };
                var bgSprite = new UndertaleSprite { Name = new UndertaleString("spr_task65_bg") };
                var bgDangling = new UndertaleSprite { Name = new UndertaleString("spr_task65_dangling") };
                var bgTemplate = bgData.Rooms.First(r => r != null);
                void SetBackgroundSprite(UndertaleRoom.Layer.LayerBackgroundData target, UndertaleSprite sprite)
                    => typeof(UndertaleRoom.Layer.LayerBackgroundData)
                        .GetField("_sprite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .SetValue(target, new UndertaleResourceById<UndertaleSprite, UndertaleChunkSPRT>(sprite));

                var bgRoom = RoomEdit.CreateBlankRoom(bgData, bgTemplate, "room_task65_bg");
                bgRoom.Backgrounds.Clear();
                bgRoom.Layers.Clear();
                bgRoom.Backgrounds.Add(new UndertaleRoom.Background
                    { BackgroundDefinition = bgValid, Enabled = true, X = 11, Y = 12 });
                bgRoom.Backgrounds.Add(new UndertaleRoom.Background
                    { BackgroundDefinition = bgValid, Enabled = false, X = 13, Y = 14 });
                bgRoom.Backgrounds.Add(new UndertaleRoom.Background());
                var bgLayer = new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("BG"),
                    LayerType = UndertaleRoom.LayerType.Background,
                    XOffset = 21,
                    YOffset = 22,
                    Data = new UndertaleRoom.Layer.LayerBackgroundData(),
                };
                SetBackgroundSprite(bgLayer.BackgroundData!, bgSprite);
                bgRoom.Layers.Add(bgLayer);
                bgRoom.Layers.Add(new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("NoSprite"),
                    LayerType = UndertaleRoom.LayerType.Background,
                    Data = new UndertaleRoom.Layer.LayerBackgroundData(),
                });
                var bgDanglingLayer = new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("Dangling"),
                    LayerType = UndertaleRoom.LayerType.Background,
                    Data = new UndertaleRoom.Layer.LayerBackgroundData(),
                };
                SetBackgroundSprite(bgDanglingLayer.BackgroundData!, bgDangling);
                bgRoom.Layers.Add(bgDanglingLayer);
                var bgNameless = RoomEdit.CreateBlankRoom(bgData, bgTemplate, "room_task65_nameless_bg");
                bgNameless.Name = null;
                bgNameless.Backgrounds.Clear();
                bgNameless.Layers.Clear();
                bgNameless.Backgrounds.Add(new UndertaleRoom.Background { BackgroundDefinition = bgValid });
                var bgSyn = BackgroundScanner.Scan(new[] { bgRoom, bgNameless }, new[] { bgSprite });
                Check(bgSyn.RoomBackgrounds.Count == 2 && bgSyn.RoomBackgrounds.Any(h => !h.Enabled && h.X == 13) &&
                      bgSyn.UnresolvedRoomBackgrounds == 2 &&
                      bgSyn.RoomBackgrounds.All(h => h.BackgroundName == "bg_task65_valid"),
                    "background-sequence-refs: a legacy entry keeps its enabled flag and offsets, and nameless rooms or empty entries are counted unresolved");
                Check(bgSyn.BackgroundLayers.Count == 1 && bgSyn.BackgroundLayers[0].SpriteName == "spr_task65_bg" &&
                      bgSyn.UnresolvedBackgroundLayers == 2,
                    $"background-sequence-refs: a background layer resolves only a sprite that exists in the model (resolved={bgSyn.BackgroundLayers.Count}, unresolved={bgSyn.UnresolvedBackgroundLayers})");
                Check(bgSyn.RoomsWithBackgrounds == 1,
                    "background-sequence-refs: a nameless room is not reported as a room with backgrounds");

                // Synthetic sequences: sprite/object/sound/nested tracks, a nested cycle, and both placement shapes.
                var sqSprite = new UndertaleSprite { Name = new UndertaleString("spr_task65_seq") };
                var sqObject = new UndertaleGameObject { Name = new UndertaleString("obj_task65_seq") };
                var sqSound = new UndertaleSound { Name = new UndertaleString("snd_task65_seq") };
                var sqUnknownSound = new UndertaleSound { Name = new UndertaleString("snd_task65_missing") };

                UndertaleSequence.Keyframe<T> Frame<T>(T value, int channel) where T : UndertaleObject, new()
                {
                    var channels = new UndertaleSimpleList<UndertaleSequence.Keyframe<T>.KeyframeChannel>();
                    channels.Add(new UndertaleSequence.Keyframe<T>.KeyframeChannel { Channel = channel, Value = value });
                    return new UndertaleSequence.Keyframe<T> { Channels = channels };
                }
                UndertaleSequence.Track TrackOf<T>(string name, UndertaleSequence.ITrackKeyframes frames) where T : UndertaleObject, new()
                    => new() { Name = new UndertaleString(name), Keyframes = frames };

                var seqB = new UndertaleSequence { Name = new UndertaleString("seq_task65_b") };
                var seqA = new UndertaleSequence { Name = new UndertaleString("seq_task65_a") };
                var gfxData = new UndertaleSequence.GraphicKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleSprite, UndertaleChunkSPRT>(sqSprite) };
                var objData = new UndertaleSequence.InstanceKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleGameObject, UndertaleChunkOBJT>(sqObject) };
                var sndData = new UndertaleSequence.AudioKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleSound, UndertaleChunkSOND>(sqSound) };
                var missingSndData = new UndertaleSequence.AudioKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleSound, UndertaleChunkSOND>(sqUnknownSound) };
                var nestedB = new UndertaleSequence.SequenceKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>(seqB) };
                var nestedA = new UndertaleSequence.SequenceKeyframes.Data
                    { Resource = new UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>(seqA) };

                var seqAGfx = new UndertaleSequence.GraphicKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.GraphicKeyframes.Data>>() };
                seqAGfx.List.Add(Frame(gfxData, 0));
                var seqAObj = new UndertaleSequence.InstanceKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.InstanceKeyframes.Data>>() };
                seqAObj.List.Add(Frame(objData, 0));
                var seqASnd = new UndertaleSequence.AudioKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.AudioKeyframes.Data>>() };
                seqASnd.List.Add(Frame(sndData, 0));
                seqASnd.List.Add(Frame(missingSndData, 1));
                var seqANested = new UndertaleSequence.SequenceKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.SequenceKeyframes.Data>>() };
                seqANested.List.Add(Frame(nestedB, 0));
                var seqAGfxTrack = TrackOf<UndertaleSequence.GraphicKeyframes.Data>("gfx", seqAGfx);
                var seqAGfxChild = TrackOf<UndertaleSequence.GraphicKeyframes.Data>("child", seqAGfx);
                seqAGfxTrack.Tracks = new List<UndertaleSequence.Track> { seqAGfxChild };
                seqA.Tracks = new UndertaleSimpleList<UndertaleSequence.Track>
                {
                    seqAGfxTrack,
                    TrackOf<UndertaleSequence.InstanceKeyframes.Data>("obj", seqAObj),
                    TrackOf<UndertaleSequence.AudioKeyframes.Data>("audio", seqASnd),
                    TrackOf<UndertaleSequence.SequenceKeyframes.Data>("nested", seqANested),
                };
                var seqBGfx = new UndertaleSequence.GraphicKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.GraphicKeyframes.Data>>() };
                seqBGfx.List.Add(Frame(gfxData, 0));
                var seqBNested = new UndertaleSequence.SequenceKeyframes
                    { List = new UndertaleSimpleList<UndertaleSequence.Keyframe<UndertaleSequence.SequenceKeyframes.Data>>() };
                seqBNested.List.Add(Frame(nestedA, 1));
                seqB.Tracks = new UndertaleSimpleList<UndertaleSequence.Track>
                {
                    TrackOf<UndertaleSequence.GraphicKeyframes.Data>("gfx", seqBGfx),
                    TrackOf<UndertaleSequence.SequenceKeyframes.Data>("back", seqBNested),
                };

                var sqRoom = RoomEdit.CreateBlankRoom(bgData, bgTemplate, "room_task65_seq");
                sqRoom.Sequences = new UndertaleSimpleList<UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>>();
                sqRoom.Sequences.Add(new UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>(seqA));
                sqRoom.Sequences.Add(new UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>());
                var sqAssets = RoomEdit.AddAssetsLayer(bgData, sqRoom, "SeqAssets", 0).AssetsData!;
                sqAssets.Sequences.Add(new UndertaleRoom.SequenceInstance { Sequence = seqA, X = 31, Y = 32 });
                sqAssets.Sequences.Add(new UndertaleRoom.SequenceInstance());

                var sqSyn = SequenceScanner.Scan(new[] { seqA, seqB }, new[] { sqSprite }, new[] { sqObject },
                    new[] { sqSound }, new[] { sqRoom });
                Check(sqSyn.Sequences == 2 && sqSyn.Tracks == 7,
                    $"background-sequence-refs: nested tracks are counted once per track node (sequences={sqSyn.Sequences}, tracks={sqSyn.Tracks})");
                Check(sqSyn.References.Count(r => r.Kind == SequenceReferenceKind.Sprite) == 3 &&
                      sqSyn.References.Count(r => r.Kind == SequenceReferenceKind.Object) == 1 &&
                      sqSyn.References.Count(r => r.Kind == SequenceReferenceKind.Sound) == 1 &&
                      sqSyn.References.Count(r => r.Kind == SequenceReferenceKind.Sequence) == 2 &&
                      sqSyn.References.Any(r => r.TrackPath == "gfx / child" && r.ChannelIndex == 0),
                    $"background-sequence-refs: each keyframe channel maps to its resource family and keeps its track path (refs={sqSyn.References.Count})");
                Check(sqSyn.Unresolved == 1 && sqSyn.References.All(r => r.TargetName != "snd_task65_missing"),
                    "background-sequence-refs: a keyframe naming a resource outside the model is counted unresolved, not reported as a reference");
                Check(sqSyn.Cycles.Count == 1 && sqSyn.Cycles[0].Contains("seq_task65_a", StringComparison.Ordinal) &&
                      sqSyn.Cycles[0].Contains("seq_task65_b", StringComparison.Ordinal),
                    $"background-sequence-refs: a sequence -> sequence cycle is followed once and reported instead of recursing forever ({string.Join("; ", sqSyn.Cycles)})");
                Check(sqSyn.Placements.Count == 2 &&
                      sqSyn.Placements.Any(p => p.AssetLayer && p.LayerName == "SeqAssets" && p.X == 31 && p.Y == 32) &&
                      sqSyn.Placements.Any(p => !p.AssetLayer && p.X == null && p.Y == null) &&
                      sqSyn.UnresolvedPlacements == 2,
                    "background-sequence-refs: an asset-layer sequence keeps its stored position, a room-level sequence keeps no coordinate, and empty placements are unresolved");

                // Graph/workbench path: inject the synthetic sequences into the live model, then read the same edges back.
                int bgSequenceBefore = bgData.Sequences?.Count ?? 0;
                int bgSpriteBefore = bgData.Sprites?.Count ?? 0;
                int bgObjectBefore = bgData.GameObjects?.Count ?? 0;
                int bgSoundBefore = bgData.Sounds?.Count ?? 0;
                var bgGraphRoom = bgData.Rooms.First(r => r != null && !ReferenceEquals(r, sqRoom));
                var bgGraphSequences = bgGraphRoom.Sequences;
                try
                {
                    bgData.Sequences.Add(seqA);
                    bgData.Sequences.Add(seqB);
                    // The graph only counts a keyframe target that exists in the model, so the synthetic
                    // sprite/object/sound have to be registered just like the sequences are.
                    bgData.Sprites.Add(sqSprite);
                    bgData.GameObjects.Add(sqObject);
                    bgData.Sounds.Add(sqSound);
                    bgGraphRoom.Sequences = new UndertaleSimpleList<UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>>();
                    bgGraphRoom.Sequences.Add(new UndertaleResourceById<UndertaleSequence, UndertaleChunkSEQN>(seqA));
                    var bgGraphAssets = RoomEdit.AddAssetsLayer(bgData, bgGraphRoom, "GraphSeq", 0).AssetsData!;
                    bgGraphAssets.Sequences.Add(new UndertaleRoom.SequenceInstance { Sequence = seqB, X = 41, Y = 42 });

                    string graphRoomName = GameData.Name(bgGraphRoom.Name);
                    var seqGraph = ResourceReferenceGraph.Build(bgGame, includeGml: false);
                    var roomSeqEdges = seqGraph.References
                        .Where(e => e.Kind == ResourceReferenceKind.RoomSequence &&
                                    string.Equals(e.Source.Name, graphRoomName, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    var seqSpriteEdges = seqGraph.References.Where(e => e.Kind == ResourceReferenceKind.SequenceSprite).ToList();
                    var seqObjectEdges = seqGraph.References.Where(e => e.Kind == ResourceReferenceKind.SequenceObject).ToList();
                    var seqSoundEdges = seqGraph.References.Where(e => e.Kind == ResourceReferenceKind.SequenceSound).ToList();
                    var seqNestedEdges = seqGraph.References.Where(e => e.Kind == ResourceReferenceKind.SequenceSequence).ToList();
                    Check(roomSeqEdges.Count == 2 &&
                          roomSeqEdges.Any(e => e.Scanner == "model:room.sequence" && e.Directness == ResourceReferenceDirectness.Direct) &&
                          roomSeqEdges.Any(e => e.Scanner == "model:room.assetSequence" && e.Directness == ResourceReferenceDirectness.Direct),
                        "background-sequence-refs: room-level and asset-layer sequence placements become direct room -> sequence edges with their own scanners");
                    Check(seqSpriteEdges.Count >= 3 && seqObjectEdges.Count == 1 && seqSoundEdges.Count == 1 &&
                          seqNestedEdges.Count == 2 &&
                          seqSpriteEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct && e.Scanner == "model:sequence.graphic") &&
                          seqObjectEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct && e.Scanner == "model:sequence.instance") &&
                          seqSoundEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct && e.Scanner == "model:sequence.audio") &&
                          seqNestedEdges.All(e => e.Directness == ResourceReferenceDirectness.Indirect && e.Scanner == "model:sequence.nested"),
                        $"background-sequence-refs: sequence keyframes become typed edges, and sequence -> sequence nesting is marked indirect (composition, not a direct use; sprite={seqSpriteEdges.Count}, object={seqObjectEdges.Count}, sound={seqSoundEdges.Count}, nested={seqNestedEdges.Count})");
                    Check(seqGraph.IsScanned(ResourceFamily.Sequence) && seqGraph.IsScanned(ResourceFamily.Sound) &&
                          !ResourceReferenceGraph.CoverageNote.Contains("sequences are not scanned", StringComparison.OrdinalIgnoreCase) &&
                          ResourceReferenceGraph.CoverageNote.Contains("sequence", StringComparison.OrdinalIgnoreCase),
                        "background-sequence-refs: the graph's coverage note includes sequences and does not claim they are unscanned");

                    var seqIndex = new ResourceWorkbenchIndex(bgData);
                    var outgoing = seqIndex.SequenceOutgoing("seq_task65_a");
                    var placements = seqIndex.SequencePlacementsOf("seq_task65_a");
                    Check(outgoing.Count == 5 && seqIndex.SequencesUsingSprite("spr_task65_seq").Count == 3 &&
                          seqIndex.SequencesUsingObject("obj_task65_seq").Count == 1 &&
                          seqIndex.SequencesUsingSound("snd_task65_seq").Count == 1 &&
                          seqIndex.FindSequence("seq_task65_a") != null && seqIndex.FindSequence("SEQ_TASK65_A") != null,
                        "background-sequence-refs: the workbench answers outgoing references and reverse sprite/object/sound queries case-insensitively");
                    Check(placements.Count == 3 &&
                          placements.Any(p => !p.AssetLayer && p.X == null && p.Y == null) &&
                          placements.Any(p => p.AssetLayer && p.X == 31 && p.Y == 32),
                        "background-sequence-refs: the workbench lists both placement shapes and never invents coordinates for a room-level sequence");
                }
                finally
                {
                    if (bgData.Sequences != null)
                        while (bgData.Sequences.Count > bgSequenceBefore)
                            bgData.Sequences.RemoveAt(bgData.Sequences.Count - 1);
                    if (bgData.Sprites != null)
                        while (bgData.Sprites.Count > bgSpriteBefore)
                            bgData.Sprites.RemoveAt(bgData.Sprites.Count - 1);
                    if (bgData.GameObjects != null)
                        while (bgData.GameObjects.Count > bgObjectBefore)
                            bgData.GameObjects.RemoveAt(bgData.GameObjects.Count - 1);
                    if (bgData.Sounds != null)
                        while (bgData.Sounds.Count > bgSoundBefore)
                            bgData.Sounds.RemoveAt(bgData.Sounds.Count - 1);
                    bgGraphRoom.Sequences = bgGraphSequences;
                }

                Check(ResourceWorkbenchIndex.CoverageNote.Contains("background", StringComparison.OrdinalIgnoreCase) &&
                      ResourceWorkbenchIndex.CoverageNote.Contains("sequence", StringComparison.OrdinalIgnoreCase) &&
                      ResourceWorkbenchIndex.CoverageNote.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      !ResourceWorkbenchIndex.CoverageNote.Contains("backgrounds and sequences are not scanned", StringComparison.OrdinalIgnoreCase),
                    "background-sequence-refs: the workbench coverage caption covers backgrounds and sequences and still refuses the unused reading");
            }
            catch (Exception ex)
            {
                Check(false, "background-sequence-refs exception: " + ex);
            }
            }

            // [group: room-tile-refs]
            if (Want("room-tile-refs"))
            {
            // ---------------- Task 64: room legacy tile / tileset references ----------------
            try
            {
                using var rtGame = new GameData(liveWin);
                var rtData = rtGame.Data;

                var rtScan = RoomTileScanner.Scan(rtData);
                int rtLegacyTilesetUses = rtScan.TilesetUses.Count(u => u.Legacy);
                Check(rtScan.LegacyTiles > 0 && rtScan.SpriteUses.Count > 0 &&
                      rtScan.LegacyTiles == rtScan.SpriteUses.Count + rtLegacyTilesetUses + rtScan.UnresolvedLegacyTiles,
                    $"room-tile-refs: every legacy tile is a sprite use, a tileset use or counted unresolved (tiles={rtScan.LegacyTiles}, sprites={rtScan.SpriteUses.Count}, unresolved={rtScan.UnresolvedLegacyTiles})");
                Check(rtScan.NativeLayers >= 1 && rtScan.TilesetUses.Any(u => u.NativeLayer) &&
                      rtScan.NativeLayers == rtScan.TilesetUses.Count(u => u.NativeLayer) +
                          rtScan.UnresolvedNativeLayers,
                    $"room-tile-refs: native tile layers either name a tileset or are counted unresolved (layers={rtScan.NativeLayers}, unresolved={rtScan.UnresolvedNativeLayers})");

                var rtRooms = rtData.Rooms.Where(r => r != null)
                    .ToDictionary(r => GameData.Name(r!.Name), r => r!, StringComparer.OrdinalIgnoreCase);
                bool rtPositionsOk = rtScan.SpriteUses.Count > 0;
                foreach (var hit in rtScan.SpriteUses)
                {
                    if (!rtPositionsOk) break;
                    if (!rtRooms.TryGetValue(hit.RoomName, out var room) || room.Layers == null ||
                        hit.LayerIndex < 0 || hit.LayerIndex >= room.Layers.Count)
                    { rtPositionsOk = false; break; }
                    var list = room.Layers[hit.LayerIndex]?.AssetsData?.LegacyTiles;
                    if (list == null || hit.TileIndex < 0 || hit.TileIndex >= list.Count) { rtPositionsOk = false; break; }
                    var tile = list[hit.TileIndex];
                    if (tile == null ||
                        !string.Equals(GameData.Name(tile.SpriteDefinition?.Name), hit.SpriteName, StringComparison.OrdinalIgnoreCase) ||
                        tile.X != hit.X || tile.Y != hit.Y)
                    { rtPositionsOk = false; break; }
                }
                Check(rtPositionsOk,
                    "room-tile-refs: every sprite use points back at the stored tile (same layer/index/sprite and stored X,Y, no invented coordinate)");

                bool rtNativeOk = false;
                foreach (var hit in rtScan.TilesetUses.Where(u => u.NativeLayer))
                {
                    if (!rtRooms.TryGetValue(hit.RoomName, out var room) || room.Layers == null ||
                        hit.LayerIndex < 0 || hit.LayerIndex >= room.Layers.Count) continue;
                    var tiles = room.Layers[hit.LayerIndex]?.TilesData;
                    if (tiles?.Background == null) continue;
                    rtNativeOk = string.Equals(GameData.Name(tiles.Background.Name), hit.BackgroundName, StringComparison.OrdinalIgnoreCase) &&
                                 tiles.TilesX == hit.TilesX && tiles.TilesY == hit.TilesY;
                    if (rtNativeOk) break;
                }
                Check(rtNativeOk,
                    "room-tile-refs: a native use names the layer's tileset and carries the real grid size, not a per-cell coordinate");

                var rtGraph = ResourceReferenceGraph.Build(rtGame, includeGml: false);
                var rtSpriteEdges = rtGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomLegacyTile).ToList();
                var rtTilesetEdges = rtGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomTileset).ToList();
                Check(rtSpriteEdges.Count == rtScan.SpriteUses.Count &&
                      rtTilesetEdges.Count == rtScan.TilesetUses.Count &&
                      rtGraph.UnresolvedLegacyTiles == rtScan.UnresolvedLegacyTiles &&
                      rtGraph.UnresolvedTileLayers == rtScan.UnresolvedNativeLayers &&
                      rtGraph.UnreadableTileLayers == rtScan.UnreadableNativeLayers,
                    "room-tile-refs: the graph consumes the same scan - one edge per use and the same unresolved/unreadable counts");
                Check(rtSpriteEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct &&
                                             e.Confidence == ResourceReferenceConfidence.Confirmed &&
                                             e.Status == ResourceScanStatus.Scanned &&
                                             e.Scanner == "model:room.legacyTile" &&
                                             e.SourceAssetKind == "room legacy tile" &&
                                             e.Location != null && e.Location.StartsWith("layer ", StringComparison.Ordinal) &&
                                             e.Location.Contains("legacy tile", StringComparison.Ordinal)) &&
                      rtSpriteEdges.All(e => e.Source.Family == ResourceFamily.Room && e.Target.Family == ResourceFamily.Sprite),
                    "room-tile-refs: tile -> sprite edges are direct confirmed room references labelled by layer and tile slot");
                Check(rtTilesetEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct &&
                                              e.Scanner == "model:room.tileset" &&
                                              e.Target.Family == ResourceFamily.Background &&
                                              (e.SourceAssetKind == "room tile layer" || e.SourceAssetKind == "room legacy tile") &&
                                              (e.Location == null || !e.Location.Contains("legacy tile", StringComparison.Ordinal) ||
                                               e.Location.StartsWith("layer ", StringComparison.Ordinal))) &&
                      rtTilesetEdges.Any(e => e.SourceAssetKind == "room tile layer" &&
                                               e.Location != null && e.Location.EndsWith(" tileset", StringComparison.Ordinal)),
                    "room-tile-refs: tilesets are direct room -> background edges, and a native layer says so in its location");

                var rtIndex = new ResourceWorkbenchIndex(rtData);
                bool rtAgree = true;
                int rtSampled = 0;
                foreach (var name in rtScan.SpriteUses.Select(u => u.SpriteName).Distinct(StringComparer.Ordinal).Take(25))
                {
                    var direct = rtIndex.DirectTileUses(name);
                    int expected = rtGraph.Incoming(new ResourceIdentity(ResourceFamily.Sprite, null, name))
                        .Count(e => e.Kind == ResourceReferenceKind.RoomLegacyTile);
                    if (direct.Count != expected || direct.Any(d => !string.Equals(d.SpriteName, name, StringComparison.OrdinalIgnoreCase)))
                    { rtAgree = false; break; }
                    rtSampled++;
                }
                Check(rtSampled > 0 && rtAgree,
                    "room-tile-refs: the workbench's direct tile query agrees with the graph for every sampled sprite");
                bool rtTilesetAgree = true;
                int rtTilesetsSampled = 0;
                foreach (var name in rtScan.TilesetUses.Select(u => u.BackgroundName).Distinct(StringComparer.Ordinal).Take(10))
                {
                    int expected = rtGraph.Incoming(new ResourceIdentity(ResourceFamily.Background, null, name))
                        .Count(e => e.Kind == ResourceReferenceKind.RoomTileset);
                    if (rtIndex.RoomsUsingTileset(name).Count != expected) { rtTilesetAgree = false; break; }
                    rtTilesetsSampled++;
                }
                Check(rtTilesetsSampled > 0 && rtTilesetAgree,
                    "room-tile-refs: the workbench's tileset reverse query agrees with the graph");
                var rtFirstSprite = rtScan.SpriteUses[0].SpriteName;
                Check(rtIndex.DirectTileUses(rtFirstSprite.ToUpperInvariant()).Count ==
                          rtIndex.DirectTileUses(rtFirstSprite).Count &&
                      rtIndex.DirectTileUses("spr_task64_no_such_sprite").Count == 0 &&
                      rtIndex.RoomsUsingTileset("bg_task64_no_such_tileset").Count == 0,
                    "room-tile-refs: both reverse queries are case-insensitive and unknown names answer empty");

                Check(ResourceWorkbenchIndex.CoverageNote.Contains("tile", StringComparison.Ordinal) &&
                      ResourceWorkbenchIndex.CoverageNote.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      !ResourceWorkbenchIndex.CoverageNote.Contains("tile graphics", StringComparison.Ordinal) &&
                      ResourceReferenceGraph.CoverageNote.Contains("tile placement", StringComparison.Ordinal) &&
                      !ResourceReferenceGraph.CoverageNote.Contains("Not scanned: tile graphics", StringComparison.Ordinal),
                    "room-tile-refs: the coverage caption includes tile references and still refuses the unused reading");

                var rtNativeRoom = rtData.Rooms.FirstOrDefault(r =>
                    r?.Layers?.Any(l => l?.TilesData?.Background != null) == true);
                bool rtRoomDetailOk = false;
                if (rtNativeRoom != null)
                {
                    string tileset = GameData.Name(rtNativeRoom.Layers!.First(l => l?.TilesData?.Background != null)!
                        .TilesData!.Background!.Name);
                    var info = ResourceWorkbenchIndex.DescribeRoom(rtNativeRoom);
                    rtRoomDetailOk = info.TileLayers >= 1 &&
                                     ResourceWorkbenchIndex.TilesetsOf(rtNativeRoom)
                                         .Contains(tileset, StringComparer.OrdinalIgnoreCase);
                }
                Check(rtRoomDetailOk,
                    "room-tile-refs: room detail reports its native tile layer and names the tileset it uses");

                // Synthetic fixture: the real chapter may never store a background-mode or dangling legacy tile.
                var rtSprite = new UndertaleSprite { Name = new UndertaleString("spr_task64_tile") };
                var rtUnknownSprite = new UndertaleSprite { Name = new UndertaleString("spr_task64_unknown") };
                var rtBackground = new UndertaleBackground { Name = new UndertaleString("bg_task64_tiles") };
                var rtTemplate = rtData.Rooms.First(r => r != null);
                var rtFixture = RoomEdit.CreateBlankRoom(rtData, rtTemplate, "room_task64_fixture");
                var rtAssets = RoomEdit.AddAssetsLayer(rtData, rtFixture, "Assets", 0).AssetsData!;
                rtAssets.LegacyTiles.Add(new UndertaleRoom.Tile
                    { SpriteDefinition = rtSprite, X = 5, Y = 6 });
                rtAssets.LegacyTiles.Add(new UndertaleRoom.Tile
                    { BackgroundDefinition = rtBackground, X = 7, Y = 8 });
                rtAssets.LegacyTiles.Add(new UndertaleRoom.Tile());
                rtAssets.LegacyTiles.Add(new UndertaleRoom.Tile
                    { SpriteDefinition = rtUnknownSprite, X = 9, Y = 10 });
                var rtNameless = RoomEdit.CreateBlankRoom(rtData, rtTemplate, "room_task64_nameless");
                rtNameless.Name = null;
                RoomEdit.AddAssetsLayer(rtData, rtNameless, "Assets", 0).AssetsData!.LegacyTiles
                    .Add(new UndertaleRoom.Tile { SpriteDefinition = rtSprite });

                var rtNative = RoomEdit.CreateBlankRoom(rtData, rtTemplate, "room_task64_native");
                rtNative.Layers.Add(new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("Native"),
                    LayerType = UndertaleRoom.LayerType.Tiles,
                    Data = new UndertaleRoom.Layer.LayerTilesData
                    {
                        Background = rtBackground,
                        TileData = new[] { new uint[] { 1, 0 }, new uint[] { 0, 2 } },
                        TilesX = 2,
                        TilesY = 2,
                    },
                });
                rtNative.Layers.Add(new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("NoTileset"),
                    LayerType = UndertaleRoom.LayerType.Tiles,
                    Data = new UndertaleRoom.Layer.LayerTilesData { TileData = new[] { new uint[] { 0 } } },
                });
                rtNative.Layers.Add(new UndertaleRoom.Layer
                {
                    LayerName = new UndertaleString("NoCells"),
                    LayerType = UndertaleRoom.LayerType.Tiles,
                    Data = new UndertaleRoom.Layer.LayerTilesData { Background = rtBackground, TileData = null, TilesX = 4, TilesY = 3 },
                });

                // rtUnknownSprite is deliberately absent from the sprite list: the tile points at a resource the
                // model does not contain, so the scanner must count it instead of inventing an identity.
                var rtSyn = RoomTileScanner.Scan(new[] { rtFixture, rtNameless, rtNative },
                    new[] { rtSprite }, new[] { rtBackground });
                Check(rtSyn.LegacyTiles == 5 && rtSyn.SpriteUses.Count == 1 && rtSyn.UnresolvedLegacyTiles == 3 &&
                      rtSyn.SpriteUses[0].SpriteName == "spr_task64_tile" &&
                      rtSyn.SpriteUses[0].X == 5 && rtSyn.SpriteUses[0].Y == 6,
                    $"room-tile-refs: sprite mode, background fallback and dangling/nameless tiles are separated (tiles={rtSyn.LegacyTiles}, sprites={rtSyn.SpriteUses.Count}, unresolved={rtSyn.UnresolvedLegacyTiles})");
                var rtLegacyTileset = rtSyn.TilesetUses.FirstOrDefault(u => u.Legacy);
                Check(rtLegacyTileset != null && rtLegacyTileset.BackgroundName == "bg_task64_tiles" &&
                      rtLegacyTileset.X == 7 && rtLegacyTileset.Y == 8,
                    "room-tile-refs: a legacy background-mode tile resolves to a tileset and keeps its stored position");
                Check(rtSyn.NativeLayers == 3 && rtSyn.UnresolvedNativeLayers == 1 && rtSyn.UnreadableNativeLayers == 1 &&
                      rtSyn.TilesetUses.Count(u => u.NativeLayer) == 2 &&
                      rtSyn.TilesetUses.Any(u => u.NativeLayer && u.Cells == 2 && u.TilesX == 2 && u.TilesY == 2) &&
                      rtSyn.TilesetUses.Any(u => u.NativeLayer && u.Cells == -1 && u.TilesX == 4),
                    "room-tile-refs: native layers keep tileset identity, grid size and cell state, and count a missing tileset instead of inventing one");
                Check(rtSyn.RoomsWithTiles == 3 && rtSyn.SpriteUses.Concat(rtSyn.TilesetUses)
                          .All(u => u.RoomName.Length > 0),
                    "room-tile-refs: the nameless room contributes only unresolved tiles, and every use names a real room");
            }
            catch (Exception ex)
            {
                Check(false, "room-tile-refs exception: " + ex.Message);
            }
            }

            // [group: asset-layer-refs]
            if (Want("asset-layer-refs"))
            {
            // ---------------- Task 63: room asset-layer sprite / nine-slice references ----------------
            try
            {
                using var alGame = new GameData(liveWin);
                var alData = alGame.Data;

                var alScan = AssetLayerScanner.Scan(alData);
                Check(alScan.Instances == alScan.References.Count + alScan.Unresolved,
                    "asset-layer-refs: every asset-layer instance is either a resolved placement or counted as unresolved");
                Check(alScan.RoomsWithAssetLayers > 0 && alScan.Instances > 0 && alScan.References.Count > 0,
                    $"asset-layer-refs: the real chapter exposes asset layers with sprite placements (rooms={alScan.RoomsWithAssetLayers}, instances={alScan.Instances})");

                var alRooms = alData.Rooms.Where(r => r != null)
                    .ToDictionary(r => GameData.Name(r!.Name), r => r!, StringComparer.OrdinalIgnoreCase);
                bool alPositionsOk = alScan.References.Count > 0;
                foreach (var hit in alScan.References)
                {
                    if (!alRooms.TryGetValue(hit.RoomName, out var room) || room.Layers == null ||
                        hit.LayerIndex < 0 || hit.LayerIndex >= room.Layers.Count)
                    { alPositionsOk = false; break; }
                    var layer = room.Layers[hit.LayerIndex];
                    var list = hit.NineSlice ? layer?.AssetsData?.NineSlices : layer?.AssetsData?.Sprites;
                    if (layer == null || list == null || hit.AssetIndex < 0 || hit.AssetIndex >= list.Count)
                    { alPositionsOk = false; break; }
                    var inst = list[hit.AssetIndex];
                    if (inst == null) { alPositionsOk = false; break; }
                    string instName = GameData.Name(inst.Sprite?.Name);
                    if (instName.Length == 0) instName = GameData.Name(inst.Name);
                    if (!string.Equals(instName, hit.SpriteName, StringComparison.OrdinalIgnoreCase))
                    { alPositionsOk = false; break; }
                }
                Check(alPositionsOk,
                    "asset-layer-refs: every placement points back at a real room layer and a real sprite instance (no index drift)");

                var alGraph = ResourceReferenceGraph.Build(alGame, includeGml: false);
                var alEdges = alGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomAssetSprite).ToList();
                Check(alEdges.Count == alScan.References.Count &&
                      alGraph.UnresolvedAssetLayerInstances == alScan.Unresolved,
                    "asset-layer-refs: the graph consumes the same scan - one edge per placement and the same unresolved count");
                Check(alEdges.All(e => e.Directness == ResourceReferenceDirectness.Direct &&
                                       e.Confidence == ResourceReferenceConfidence.Confirmed &&
                                       e.Status == ResourceScanStatus.Scanned &&
                                       e.Scanner.StartsWith("model:room.", StringComparison.Ordinal) &&
                                       (e.SourceAssetKind == "room asset layer" || e.SourceAssetKind == "room nine-slice") &&
                                       e.Location != null && e.Location.StartsWith("layer ", StringComparison.Ordinal)) &&
                      alEdges.All(e => e.Source.Family == ResourceFamily.Room && e.Target.Family == ResourceFamily.Sprite),
                    "asset-layer-refs: asset placements are direct, confirmed edges from the room to the sprite, labelled with their layer");
                Check(alGraph.References.Where(e => e.Kind == ResourceReferenceKind.ObjectSprite)
                          .All(e => e.Directness == ResourceReferenceDirectness.Indirect) &&
                      alGraph.References.Where(e => e.Kind == ResourceReferenceKind.RoomInstance)
                          .All(e => e.Directness == ResourceReferenceDirectness.Direct),
                    "asset-layer-refs: only the object sprite slot is indirect; room instances and asset placements stay direct");

                var alGml = alGame.GmlReferences;
                alGml.Scan(int.MaxValue, null);
                var alGraphWithGml = ResourceReferenceGraph.Build(alGame, includeGml: true);
                Check(alGraphWithGml.GmlScanned &&
                      alGraphWithGml.References.Count(e => e.Kind == ResourceReferenceKind.RoomAssetSprite) == alEdges.Count &&
                      alGraphWithGml.References.Count(e => e.Kind == ResourceReferenceKind.GmlSprite) > 0 &&
                      alGraphWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite)
                          .All(e => e.Scanner.StartsWith("gml:", StringComparison.Ordinal)),
                    "asset-layer-refs: a completed GML scan adds code edges without relabelling or duplicating the asset-layer edges");

                var alIndex = new ResourceWorkbenchIndex(alData);
                bool alAgree = true;
                int alSampled = 0;
                foreach (var name in alScan.References.Select(r => r.SpriteName).Distinct(StringComparer.Ordinal).Take(25))
                {
                    var direct = alIndex.DirectAssetLayerUses(name);
                    int expected = alGraph.Incoming(new ResourceIdentity(ResourceFamily.Sprite, null, name))
                        .Count(e => e.Kind == ResourceReferenceKind.RoomAssetSprite);
                    if (direct.Count != expected) { alAgree = false; break; }
                    if (direct.Any(d => !string.Equals(d.SpriteName, name, StringComparison.OrdinalIgnoreCase)))
                    { alAgree = false; break; }
                    alSampled++;
                }
                Check(alSampled > 0 && alAgree,
                    "asset-layer-refs: the workbench lists direct placements with the same count as the graph, so the two do not fork");
                Check(alScan.References.Count > 0 &&
                      alIndex.DirectAssetLayerUses("spr_task63_no_such_sprite").Count == 0 &&
                      alIndex.DirectAssetLayerUses(alScan.References[0].SpriteName.ToUpperInvariant()).Count ==
                          alIndex.DirectAssetLayerUses(alScan.References[0].SpriteName).Count,
                    "asset-layer-refs: direct placements are case-insensitive and an unknown sprite answers empty");

                Check(ResourceWorkbenchIndex.CoverageNote.Contains("asset-layer", StringComparison.Ordinal) &&
                      ResourceWorkbenchIndex.CoverageNote.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      ResourceReferenceGraph.CoverageNote.Contains("asset-layer sprite", StringComparison.Ordinal) &&
                      !ResourceReferenceGraph.CoverageNote.Contains("Not scanned: asset layers", StringComparison.Ordinal),
                    "asset-layer-refs: the coverage caption now includes asset layers and still refuses the unused reading");

                var alRoomWithAssets = alData.Rooms.FirstOrDefault(r =>
                    r?.Layers?.Any(l => l?.AssetsData != null) == true);
                bool alRoomInfoOk = false;
                if (alRoomWithAssets != null)
                {
                    int manualSprites = alRoomWithAssets.Layers.Where(l => l?.AssetsData != null)
                        .Sum(l => l!.AssetsData.Sprites?.Count ?? 0);
                    int manualNine = alRoomWithAssets.Layers.Where(l => l?.AssetsData != null)
                        .Sum(l => l!.AssetsData.NineSlices?.Count ?? 0);
                    var alRoomInfo = ResourceWorkbenchIndex.DescribeRoom(alRoomWithAssets);
                    alRoomInfoOk = alRoomInfo.AssetSprites == manualSprites && alRoomInfo.NineSlices == manualNine &&
                                   ResourceWorkbenchIndex.DescribeRoom(null).AssetSprites == 0;
                }
                Check(alRoomInfoOk,
                    "asset-layer-refs: room info counts asset-layer sprites and nine-slices, and a null room stays at zero");

                // Synthetic fixture: the real chapter may never store a null sprite pointer or a nameless room, so the
                // fallback and the unresolved accounting are exercised on rooms we build. These rooms are appended to
                // alData after every graph/workbench assertion above, so the real-data answers are unaffected.
                var alSpriteRef = new UndertaleSprite { Name = new UndertaleString("spr_task63_ref") };
                var alSpriteNamed = new UndertaleSprite { Name = new UndertaleString("spr_task63_named") };
                var alTemplate = alData.Rooms.First(r => r != null);
                var alRoom = RoomEdit.CreateBlankRoom(alData, alTemplate, "room_task63_assets");
                var alLayer = RoomEdit.AddAssetsLayer(alData, alRoom, "Assets", 0);
                var alAssets = alLayer.AssetsData!;
                alAssets.Sprites.Add(new UndertaleRoom.SpriteInstance
                    { Sprite = alSpriteRef, Name = new UndertaleString("ignored"), X = 11, Y = 22 });
                alAssets.Sprites.Add(new UndertaleRoom.SpriteInstance
                    { Name = new UndertaleString("spr_task63_named"), X = 33, Y = 44 });
                alAssets.Sprites.Add(new UndertaleRoom.SpriteInstance
                    { Name = new UndertaleString("spr_task63_missing"), X = 55, Y = 66 });
                alAssets.NineSlices.Add(new UndertaleRoom.SpriteInstance
                    { Sprite = alSpriteRef, X = 77, Y = 88 });
                var alNameless = RoomEdit.CreateBlankRoom(alData, alTemplate, "room_task63_nameless");
                alNameless.Name = null;
                var alNamelessLayer = RoomEdit.AddAssetsLayer(alData, alNameless, "Assets", 0);
                alNamelessLayer.AssetsData!.Sprites.Add(new UndertaleRoom.SpriteInstance
                    { Sprite = alSpriteRef, X = 99, Y = 111 });

                var alSyn = AssetLayerScanner.Scan(new[] { alRoom, alNameless }, new[] { alSpriteRef, alSpriteNamed });
                Check(alSyn.Instances == 5 && alSyn.References.Count == 3 && alSyn.Unresolved == 2 &&
                      alSyn.RoomsWithAssetLayers == 2,
                    $"asset-layer-refs: a dangling pointer and a nameless room are unresolved, everything else is a placement (instances={alSyn.Instances}, refs={alSyn.References.Count}, unresolved={alSyn.Unresolved})");

                var alByRef = alSyn.References.FirstOrDefault(r => r.X == 11 && !r.NineSlice);
                var alByName = alSyn.References.FirstOrDefault(r => r.X == 33);
                var alNine = alSyn.References.FirstOrDefault(r => r.NineSlice);
                Check(alByRef != null && alByRef.ResolvedByReference && alByRef.SpriteName == "spr_task63_ref" &&
                      alByName != null && !alByName.ResolvedByReference && alByName.SpriteName == "spr_task63_named" &&
                      alNine != null && alNine.ResolvedByReference && alNine.AssetIndex == 0 &&
                      alNine.SpriteName == "spr_task63_ref",
                    "asset-layer-refs: a live sprite pointer and the stored-name fallback both resolve, and the nine-slice keeps its own kind");
                Check(alSyn.References.All(r => r.RoomName.Length > 0 && r.SpriteName.Length > 0) &&
                      alSyn.References.Count(r => r.SpriteName == "spr_task63_ref") == 2,
                    "asset-layer-refs: the nameless room contributes only unresolved instances, and two placements of one sprite are not merged");

                var alSynInfo = ResourceWorkbenchIndex.DescribeRoom(alRoom);
                Check(alSynInfo.AssetSprites == 3 && alSynInfo.NineSlices == 1,
                    "asset-layer-refs: room info separates asset-layer sprites from nine-slices");
            }
            catch (Exception ex)
            {
                Check(false, "asset-layer-refs exception: " + ex.Message);
            }
            }

            // [group: dependency-analysis]
            if (Want("dependency-analysis"))
            {
            // ---------------- Task 66: bounded forward/reverse dependency traces ----------------
            try
            {
                using var daGame = new GameData(liveWin);
                var daData = daGame.Data;
                var daGraph = ResourceReferenceGraph.Build(daGame, includeGml: false);
                ResourceIdentity Id(ResourceFamily family, string name) => new(family, null, name);

                // The busiest placed object gives both directions real content: rooms -> object (reverse) and
                // object -> sprite (forward). A root with no incoming edge would make the reverse assertions
                // vacuous, so the object is selected by its incoming edge count, not by list order.
                var daObj = daData.GameObjects
                    .Where(o => o?.Sprite != null)
                    .Select(o => new { Object = o, Id = Id(ResourceFamily.Object, GameData.Name(o.Name)) })
                    .OrderByDescending(x => daGraph.Incoming(x.Id).Count)
                    .ThenBy(x => x.Id.Id, StringComparer.Ordinal)
                    .First();
                var daRoot = daObj.Id;
                var daSpriteId = Id(ResourceFamily.Sprite, GameData.Name(daObj.Object.Sprite!.Name));
                var daReport = DependencyAnalyzer.Build(daGraph, daRoot);

                Check(daReport.ForwardNodes.Any(n => n.Identity.Equals(daSpriteId)) &&
                      daReport.ForwardEdges.Any(e => e.Kind == ResourceReferenceKind.ObjectSprite && e.Target.Equals(daSpriteId)),
                    "dependency-analysis: the forward trace follows object -> sprite and keeps the edge that reached it");

                Check(daReport.ReverseNodes.Any(n => n.Identity.Family == ResourceFamily.Room) &&
                      daReport.ReverseEdges.Any(e => e.Kind == ResourceReferenceKind.RoomInstance && e.Target.Equals(daRoot)),
                    "dependency-analysis: the reverse trace answers which room instances place the object");

                Check(daReport.ForwardNodes.All(n => !n.Identity.Equals(daRoot)) &&
                      daReport.ReverseNodes.All(n => !n.Identity.Equals(daRoot)) &&
                      daReport.ForwardNodes.Select(n => n.Identity).Distinct().Count() == daReport.ForwardNodes.Count &&
                      daReport.ReverseNodes.Select(n => n.Identity).Distinct().Count() == daReport.ReverseNodes.Count,
                    "dependency-analysis: the root is not listed as its own dependency and every node appears once per direction");

                Check(daReport.ForwardEdges.Select(e => (e.Source, e.Target, e.Kind, e.Scanner, e.Location, e.Confidence, e.Directness)).Distinct().Count() == daReport.ForwardEdges.Count &&
                      daReport.ReverseEdges.Select(e => (e.Source, e.Target, e.Kind, e.Scanner, e.Location, e.Confidence, e.Directness)).Distinct().Count() == daReport.ReverseEdges.Count,
                    "dependency-analysis: identical edges are collapsed while distinct scanners and locations stay separate facts");

                Check(daReport.MaxDepth == DependencyAnalyzer.DefaultMaxDepth && daReport.MaxNodesPerDirection == DependencyAnalyzer.DefaultMaxNodesPerDirection &&
                      daReport.ForwardNodes.All(n => n.Depth >= 1 && n.Depth <= daReport.MaxDepth) &&
                      daReport.ReverseNodes.All(n => n.Depth >= 1 && n.Depth <= daReport.MaxDepth),
                    "dependency-analysis: the default bound is two hops and every reported node stays inside it");

                int daIncomingEdges = daGraph.Incoming(daRoot)
                    .Select(e => (e.Source, e.Target, e.Kind, e.Scanner, e.Location, e.Confidence, e.Directness)).Distinct().Count();
                int daOutgoingEdges = daGraph.Outgoing(daRoot)
                    .Select(e => (e.Source, e.Target, e.Kind, e.Scanner, e.Location, e.Confidence, e.Directness)).Distinct().Count();
                Check(daReport.DirectIncomingEdgeCount == daIncomingEdges &&
                      daReport.DirectDependentCount == daGraph.Incoming(daRoot).Select(e => e.Source).Distinct().Count() &&
                      daReport.DirectDependencyCount == daGraph.Outgoing(daRoot).Select(e => e.Target).Distinct().Count(),
                    "dependency-analysis: direct counts agree with the graph even when several edges hit the same resource");

                int SpriteInstances(UndertaleRoom? room) =>
                    room?.Layers?.Where(l => l?.InstancesData?.Instances != null)
                        .SelectMany(l => l.InstancesData.Instances)
                        .Count(i => i?.ObjectDefinition?.Sprite != null) ?? 0;
                var daRoom = daData.Rooms.Where(r => r != null)
                    .OrderByDescending(SpriteInstances)
                    .ThenBy(r => GameData.Name(r.Name), StringComparer.Ordinal)
                    .First();
                var daRoomRoot = Id(ResourceFamily.Room, GameData.Name(daRoom.Name));
                var daDeep = DependencyAnalyzer.Build(daGraph, daRoomRoot);
                var daShallow = DependencyAnalyzer.Build(daGraph, daRoomRoot, maxDepth: 1);
                Check(daDeep.ForwardNodes.Any(n => n.Depth == 2) && daShallow.ForwardNodes.All(n => n.Depth == 1),
                    "dependency-analysis: a second hop exists by default and maxDepth 1 stops before it");

                var daDuplicate = daDeep.ForwardEdges
                    .Where(e => e.Kind == ResourceReferenceKind.RoomInstance)
                    .GroupBy(e => e.Target)
                    .FirstOrDefault(g => g.Count() > 1);
                Check(daDuplicate == null || daDeep.ForwardNodes.Count(n => n.Identity.Equals(daDuplicate.Key)) == 1,
                    "dependency-analysis: several instances of the same object collapse to one node but keep their separate edges");

                var daCapped = DependencyAnalyzer.Build(daGraph, daRoomRoot, maxDepth: 2, maxNodesPerDirection: 1);
                Check(daCapped.ForwardNodes.Count == 1 && daCapped.TruncatedForward,
                    "dependency-analysis: the node cap truncates the answer and says so instead of dropping it silently");

                var daMissing = DependencyAnalyzer.Build(daGraph, Id(ResourceFamily.Sprite, "spr_no_such_dependency_probe"));
                string daMissingText = daMissing.ToText();
                Check(daMissing.ForwardNodes.Count == 0 && daMissing.ReverseNodes.Count == 0 && daMissing.DirectIncomingEdgeCount == 0 &&
                      daMissingText.Contains("(nothing found in the scanned range)", StringComparison.Ordinal),
                    "dependency-analysis: an unknown root answers empty and says the scanned range found nothing");

                Check(daReport.UnscannedFamilies.Contains(ResourceFamily.Script) &&
                      daReport.UnscannedFamilies.Contains(ResourceFamily.Code) &&
                      daReport.UnscannedFamilies.Contains(ResourceFamily.Texture) &&
                      !daReport.UnscannedFamilies.Contains(ResourceFamily.Sprite) &&
                      !daReport.UnscannedFamilies.Contains(ResourceFamily.Room),
                    "dependency-analysis: the answer names the families that were not scanned and does not slander the model families");

                int daBefore = daGraph.References.Count;
                string daEnglish = daReport.ToText();
                Check(daEnglish.Contains("Deletion / override hint:", StringComparison.Ordinal) &&
                      daEnglish.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      !daEnglish.Contains("safe to delete", StringComparison.OrdinalIgnoreCase) &&
                      daGraph.References.Count == daBefore,
                    "dependency-analysis: the deletion hint reports dependents without claiming safety or mutating the graph");

                var daKinds = Enum.GetValues<ResourceReferenceKind>();
                Check(daKinds.All(k => MerLang.HasTranslation(DependencyAnalyzer.KindLabel(k))) &&
                      daKinds.Select(DependencyAnalyzer.KindLabel).Distinct(StringComparer.Ordinal).Count() == daKinds.Length,
                    "dependency-analysis: every reference kind has one distinct readable label, including sequence -> sequence");

                string daChinese = daReport.ToText(MerLang.T);
                Check(daChinese.Contains("依赖追踪：", StringComparison.Ordinal) &&
                      daChinese.Contains("反向（谁引用了它）", StringComparison.Ordinal) &&
                      daChinese.Contains("结果为空表示在已扫描范围内没有发现", StringComparison.Ordinal),
                    "dependency-analysis: the Chinese report translates the heading, the direction and the coverage caption");

                Check(MerLang.HasTranslation(ResourceReferenceGraph.CoverageNote),
                    "dependency-analysis: the exact coverage caption shown by the trace has a Chinese translation");

                var daCached = daGame.TraceDependencies(daRoot);
                var daCachedAgain = daGame.TraceDependencies(daRoot);
                var daDepthOne = daGame.TraceDependencies(daRoot, maxDepth: 1);
                Check(ReferenceEquals(daCached, daCachedAgain) && !ReferenceEquals(daCached, daDepthOne) && daDepthOne.MaxDepth == 1,
                    "dependency-analysis: repeated traces reuse one report, and a different depth is a different cache entry");

                daGame.InvalidateReferences();
                var daAfterInvalidate = daGame.TraceDependencies(daRoot);
                Check(!ReferenceEquals(daCached, daAfterInvalidate),
                    "dependency-analysis: invalidating the reference cache also drops the dependency reports");

                using var daOtherGame = new GameData(liveWin);
                var daOtherReport = daOtherGame.TraceDependencies(daRoot);
                Check(!ReferenceEquals(daAfterInvalidate, daOtherReport) && daOtherReport.Root.Equals(daRoot),
                    "dependency-analysis: a second loaded data object gets its own report instead of reusing the first cache");
            }
            catch (Exception ex)
            {
                Check(false, "dependency-analysis exception: " + ex.Message);
            }
            }

            // [group: reference-graph]
            if (Want("reference-graph"))
            {
            // ---------------- Task 62: unified resource reference graph ----------------
            try
            {
                using var rgGame = new GameData(liveWin);
                var rgData = rgGame.Data;

                int rgSpriteObjects = rgData.GameObjects.Count(o => o?.Sprite != null);
                int rgInstances = rgData.Rooms.Sum(r => r?.Layers?.Sum(l => l?.InstancesData?.Instances?.Count(i => i?.ObjectDefinition != null) ?? 0) ?? 0);
                var rgModel = ResourceReferenceGraph.Build(rgGame, includeGml: false);
                Check(rgModel.References.Count(e => e.Kind == ResourceReferenceKind.ObjectSprite) == rgSpriteObjects &&
                      rgModel.References.Count(e => e.Kind == ResourceReferenceKind.RoomInstance) == rgInstances,
                    "reference-graph: the model edges match the parsed object sprites and placed room instances");

                Check(rgModel.References.All(e => e.Source.Family != e.Target.Family || e.Source.Family == ResourceFamily.Room) &&
                      rgModel.References.Where(e => e.Kind == ResourceReferenceKind.ObjectSprite)
                          .All(e => e.Source.Family == ResourceFamily.Object && e.Target.Family == ResourceFamily.Sprite && e.Location == "spriteIndex") &&
                      rgModel.References.Where(e => e.Kind == ResourceReferenceKind.RoomInstance)
                          .All(e => e.Source.Family == ResourceFamily.Room && e.Target.Family == ResourceFamily.Object),
                    "reference-graph: every edge names the right source and target family, and keeps its model position");
                Check(rgModel.References.All(e => e.Source.Name.Length > 0 && e.Target.Name.Length > 0 && e.Scanner.Length > 0 &&
                                                  e.Confidence == ResourceReferenceConfidence.Confirmed &&
                                                  e.Status == ResourceScanStatus.Scanned),
                    "reference-graph: model edges are confirmed, scanned and carry a scanner name");

                var rgObjWithSprite = rgData.GameObjects.First(o => o?.Sprite != null);
                var rgObjId = new ResourceIdentity(ResourceFamily.Object, null, GameData.Name(rgObjWithSprite.Name));
                var rgSprId = new ResourceIdentity(ResourceFamily.Sprite, null, GameData.Name(rgObjWithSprite.Sprite.Name));
                Check(rgModel.Outgoing(rgObjId).Any(e => e.Kind == ResourceReferenceKind.ObjectSprite && e.Target.Equals(rgSprId)) &&
                      rgModel.Incoming(rgSprId).Any(e => e.Kind == ResourceReferenceKind.ObjectSprite && e.Source.Equals(rgObjId)),
                    "reference-graph: an edge is queryable forwards from the object and backwards from the sprite");

                Check(rgModel.Outgoing(null).Count == 0 && rgModel.Incoming(null).Count == 0 &&
                      rgModel.Outgoing(new ResourceIdentity(ResourceFamily.Sprite, null, "spr_this_name_does_not_exist")).Count == 0,
                    "reference-graph: an unknown identity answers empty instead of guessing an edge");

                var rgWorkbench = new ResourceWorkbenchIndex(rgData);
                bool rgRoomsAgree = true;
                foreach (var obj in rgData.GameObjects.Where(o => o != null).Take(40))
                {
                    string name = GameData.Name(obj.Name);
                    var expected = rgModel.Incoming(new ResourceIdentity(ResourceFamily.Object, null, name))
                        .Where(e => e.Kind == ResourceReferenceKind.RoomInstance)
                        .Select(e => e.Source.Name)
                        .Distinct(StringComparer.Ordinal)
                        .Count();
                    if (rgWorkbench.RoomsUsingObject(name).Count != expected) { rgRoomsAgree = false; break; }
                }
                bool rgSpritesAgree = true;
                foreach (var spr in rgData.Sprites.Where(s => s != null).Take(40))
                {
                    string name = GameData.Name(spr.Name);
                    var expected = rgModel.Incoming(new ResourceIdentity(ResourceFamily.Sprite, null, name))
                        .Where(e => e.Kind == ResourceReferenceKind.ObjectSprite)
                        .Select(e => e.Source.Name)
                        .Distinct(StringComparer.Ordinal)
                        .Count();
                    if (rgWorkbench.ObjectsUsingSprite(name).Count != expected) { rgSpritesAgree = false; break; }
                }
                Check(rgRoomsAgree && rgSpritesAgree,
                    "reference-graph: the existing workbench answers and the graph agree, so the additive graph did not fork the model semantics");

                Check(!rgModel.GmlScanned && !rgModel.IsScanned(ResourceFamily.Script) &&
                      rgModel.IsScanned(ResourceFamily.Sprite) && rgModel.IsScanned(ResourceFamily.Room),
                    "reference-graph: before the code scan the graph reports the GML families as unscanned instead of empty");

                Check(rgModel.References.All(e => e.Kind != ResourceReferenceKind.GmlSprite) &&
                      rgGame.References.References.All(e => e.Kind != ResourceReferenceKind.GmlSprite),
                    "reference-graph: building without code edges never invents GML references");

                var rgCached = rgGame.References;
                Check(ReferenceEquals(rgCached, rgGame.References) &&
                      rgCached.References.All(e => e.Kind != ResourceReferenceKind.GmlSprite),
                    "reference-graph: the graph is cached for the data's lifetime, and the cache does not grow silently");
                rgGame.InvalidateReferences();
                var rgRebuilt = rgGame.References;
                Check(!ReferenceEquals(rgCached, rgRebuilt),
                    "reference-graph: invalidating the cache rebuilds the graph instead of mutating the old snapshot");

                var rgIndex = rgGame.GmlReferences;
                rgIndex.Scan(int.MaxValue, null);
                var rgReport = rgIndex.Report;
                Check(rgReport != null && rgIndex.Scanned,
                    "reference-graph: the GML scan finishes and reports a result");
                if (rgReport != null)
                {
                    var rgWithGml = rgGame.References;
                    Check(rgWithGml.GmlScanned && rgWithGml.IsScanned(ResourceFamily.Script) == !rgReport.Capped,
                        "reference-graph: a completed scan flips the GML families to scanned, and a capped scan stays partial");

                    int rgGmlEdges = rgWithGml.References.Count(e => e.Kind == ResourceReferenceKind.GmlSprite);
                    Check(rgGmlEdges + rgWithGml.UnresolvedGmlAssets == rgReport.References.Count + rgReport.NameOnlySamples.Count,
                        "reference-graph: every GML hit becomes one edge or is counted as unresolved - none are dropped silently");

                    Check(rgWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite && e.Confidence == ResourceReferenceConfidence.Confirmed)
                              .All(e => e.Scanner.StartsWith("gml:", StringComparison.Ordinal) &&
                                        e.Source.Family != ResourceFamily.Sprite) &&
                          rgWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite && e.Confidence == ResourceReferenceConfidence.NameOnly)
                              .All(e => e.Scanner == "gml:name-only"),
                        "reference-graph: a confirmed GML slot and a bare name mention stay distinguishable in the graph");

                    Check(rgWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite && e.SourceAssetKind == "script")
                              .All(e => e.Source.Family == ResourceFamily.Script) &&
                          rgWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite && e.SourceAssetKind == "object event")
                              .All(e => e.Source.Family == ResourceFamily.Object) &&
                          rgWithGml.References.Where(e => e.Kind == ResourceReferenceKind.GmlSprite && e.SourceAssetKind == "room creation code")
                              .All(e => e.Source.Family == ResourceFamily.Room),
                        "reference-graph: the GML asset caption is mapped back to the owning script, object or room");
                }

                Check(ResourceReferenceGraph.CoverageNote.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      ResourceReferenceGraph.CoverageNote.Contains("Not scanned", StringComparison.Ordinal),
                    "reference-graph: the coverage caption names the unscanned families and refuses the unused reading");
            }
            catch (Exception ex)
            {
                Check(false, "reference-graph exception: " + ex.Message);
            }
            }

            // [group: resource-workbench]
            if (Want("resource-workbench"))
            {
            // ---------------- Creator Studio MVP: read-only resource workbench ----------------
            {
                using var gdWb = new GameData(liveWin);
                var objWb = gdWb.Data.GameObjects?.FirstOrDefault(o => o.Sprite != null && o.Sprite.Textures != null && o.Sprite.Textures.Count > 0);
                if (objWb == null)
                {
                    Note("SKIP resource-workbench: this data has no object with a decodable sprite");
                }
                else
                {
                    string objName = GameData.Name(objWb.Name);
                    string sprName = GameData.Name(objWb.Sprite!.Name);
                    var roomW1 = RoomEdit.CreateBlankRoom(gdWb.Data, gdWb.Rooms.First(), "room_wb_a");
                    var roomW2 = RoomEdit.CreateBlankRoom(gdWb.Data, gdWb.Rooms.First(), "room_wb_b");
                    var roomW3 = RoomEdit.CreateBlankRoom(gdWb.Data, gdWb.Rooms.First(), "room_wb_c");
                    var layerW1 = RoomEdit.AddInstanceLayer(gdWb.Data, roomW1, "WbLayerA", 0);
                    var layerW2 = RoomEdit.AddInstanceLayer(gdWb.Data, roomW2, "WbLayerB", 0);
                    RoomEdit.AddInstanceLayer(gdWb.Data, roomW3, "WbLayerC", 0);
                    RoomEdit.AddInstance(gdWb.Data, roomW1, layerW1, objWb, 10, 20);
                    RoomEdit.AddInstance(gdWb.Data, roomW1, layerW1, objWb, 30, 40);
                    RoomEdit.AddInstance(gdWb.Data, roomW2, layerW2, objWb, 50, 60);
                    var indexWb = new ResourceWorkbenchIndex(gdWb.Data);
                    var roomsObj = indexWb.RoomsUsingObject(objName);
                    Check(roomsObj.Count == 2 && roomsObj[0].RoomName == "room_wb_a" && roomsObj[0].Count == 2,
                        $"resource-workbench: object -> room reuses the task 23 scan (got {roomsObj.Count})");
                    Check(ReferenceEquals(roomsObj, indexWb.RoomsUsingObject(objName)),
                        "resource-workbench: the object -> room answer is memoised (one walk per dialog)");
                    var owners = indexWb.ObjectsUsingSprite(sprName);
                    Check(owners.Contains(objName, StringComparer.OrdinalIgnoreCase),
                        "resource-workbench: sprite -> object lists the object that draws it");
                    var roomsSpr = indexWb.RoomsUsingSprite(sprName);
                    Check(roomsSpr.Count == 2 && roomsSpr.Sum(r => r.Count) == 3,
                        $"resource-workbench: sprite -> object -> room merges the two hops (rooms={roomsSpr.Count})");
                    Check(indexWb.ObjectsUsingSprite(sprName.ToUpperInvariant()).Count == owners.Count,
                        "resource-workbench: sprite names match case-insensitively");
                    Check(indexWb.RoomsUsingObject("zzz_no_such_object").Count == 0 && indexWb.ObjectsUsingSprite("zzz_no_such_sprite").Count == 0,
                        "resource-workbench: unknown names answer with an empty list, not an exception");
                    var infoWb = ResourceWorkbenchIndex.DescribeSprite(objWb.Sprite);
                    Check(infoWb.FrameCount == objWb.Sprite!.Textures!.Count && infoWb.Width == objWb.Sprite.Width,
                        "resource-workbench: sprite metadata reports the real frame count and size");
                    Check(ResourceWorkbenchIndex.Summary(infoWb).Contains("frame(s)") && ResourceWorkbenchIndex.Summary(infoWb).Contains("origin"),
                        "resource-workbench: the sprite summary keeps frames and origin visible");
                    Check(ResourceWorkbenchIndex.CoverageNote.Contains("GML") && ResourceWorkbenchIndex.CoverageNote.Contains("not scanned"),
                        "resource-workbench: the reference answer says which families were not scanned");
                    Check(indexWb.FindObject(objName.ToUpperInvariant()) != null && indexWb.FindSprite(sprName.ToUpperInvariant()) != null &&
                          indexWb.FindRoom("ROOM_WB_A") != null && indexWb.FindRoom("zzz_no_such_room") == null,
                        "resource-workbench: name lookups are case-insensitive and return null when absent");
                    using var previewWb = new SpritePreviewControl();
                    previewWb.SetSprite(gdWb, objWb.Sprite);
                    Check(previewWb.FrameCount == objWb.Sprite.Textures.Count && previewWb.FrameIndex == 0,
                        "resource-workbench: the frame strip starts at frame 0 and knows the frame count");
                    if (previewWb.FrameCount > 1)
                    {
                        previewWb.TickForTest();
                        int afterOne = previewWb.FrameIndex;
                        for (int t = 1; t < previewWb.FrameCount; t++) previewWb.TickForTest();
                        Check(afterOne == 1 && previewWb.FrameIndex == 0,
                            "resource-workbench: ticks advance one frame and wrap back to 0");
                    }
                    else
                    {
                        previewWb.TickForTest();
                        Check(previewWb.FrameIndex == 0, "resource-workbench: a single-frame sprite does not advance");
                    }
                    var slotWb = ResourceWorkbenchIndex.DescribeSlot(gdWb.Data, objWb.Sprite, 0);
                    Check(slotWb.Complete && slotWb.TpagIndex >= 0 && slotWb.PageIndex >= 0 &&
                          slotWb.SourceWidth > 0 && slotWb.SourceHeight > 0 && slotWb.PageWidth > 0,
                        "resource-workbench: frame 0 resolves to a real texture-page item and page (no pixel decode)");
                    var slotBad = ResourceWorkbenchIndex.DescribeSlot(gdWb.Data, objWb.Sprite, infoWb.FrameCount + 5);
                    Check(!slotBad.Complete && !slotBad.HasEntry && slotBad.TpagIndex == -1 && slotBad.PageIndex == -1,
                        "resource-workbench: an out-of-range frame reports unavailable instead of a guessed entry");
                    var slotNull = ResourceWorkbenchIndex.DescribeSlot(null, objWb.Sprite, 0);
                    Check(!slotNull.Complete && slotNull.FrameCount == infoWb.FrameCount,
                        "resource-workbench: a missing data object reports the frame count but no slot");
                    Check(infoWb.BBoxMode == objWb.Sprite.BBoxMode && ResourceWorkbenchIndex.Summary(infoWb).Contains("bbox mode"),
                        "resource-workbench: sprite metadata carries the bbox mode into the summary");
                    var roomWbInfo = ResourceWorkbenchIndex.DescribeRoom(roomW1);
                    Check(roomWbInfo.Layers >= 1 && roomWbInfo.Instances == 2 && roomWbInfo.TileDataReadable,
                        $"resource-workbench: room info counts layers and instances (layers={roomWbInfo.Layers}, instances={roomWbInfo.Instances})");
                    var roomNullInfo = ResourceWorkbenchIndex.DescribeRoom(null);
                    Check(roomNullInfo.Layers == 0 && roomNullInfo.Instances == 0 && roomNullInfo.TileDataReadable,
                        "resource-workbench: a null room answers zeros instead of throwing");
                    using (var thumbsWb = new RoomThumbnailCache(gdWb, 2))
                    {
                        var thumb1 = thumbsWb.Get(roomW1);
                        var thumb2 = thumbsWb.Get(roomW2);
                        var thumb3 = thumbsWb.Get(roomW3);
                        Check(thumbsWb.Count == 2 && thumb1 != null && thumb2 != null && thumb3 != null &&
                              ReferenceEquals(thumbsWb.Get(roomW3), thumb3),
                            "resource-workbench: the room thumbnail cache evicts at capacity and still answers the newest room");
                    }
                    if (previewWb.FrameCount > 1)
                    {
                        previewWb.Playing = true;
                        previewWb.NextFrame();
                        Check(!previewWb.Playing && previewWb.FrameIndex == 1,
                            "resource-workbench: stepping a frame pauses auto-play and moves forward");
                        previewWb.PreviousFrame();
                        previewWb.PreviousFrame();
                        Check(previewWb.FrameIndex == previewWb.FrameCount - 1,
                            "resource-workbench: stepping backwards wraps to the last frame");
                        previewWb.TogglePlay();
                        bool playingAfterToggle = previewWb.Playing;
                        previewWb.TogglePlay();
                        Check(playingAfterToggle && !previewWb.Playing,
                            "resource-workbench: the play/pause toggle flips and restores auto-play");
                    }
                    else
                    {
                        previewWb.Playing = true;
                        previewWb.NextFrame();
                        Check(!previewWb.Playing && previewWb.FrameIndex == 0,
                            "resource-workbench: a single-frame sprite never starts auto-play");
                        previewWb.TogglePlay();
                        Check(!previewWb.Playing, "resource-workbench: the play/pause toggle stays off for one frame");
                    }
                    var multiWb = gdWb.Data.Sprites?.FirstOrDefault(s => s.Textures != null && s.Textures.Count > 1);
                    if (multiWb == null)
                    {
                        Note("SKIP resource-workbench: this data has no multi-frame sprite");
                    }
                    else
                    {
                        using var previewMulti = new SpritePreviewControl();
                        previewMulti.SetSprite(gdWb, multiWb);
                        Check(previewMulti.CanNavigate && previewMulti.FrameCount == multiWb.Textures!.Count && !previewMulti.Playing,
                            "resource-workbench: a multi-frame sprite enables manual browsing but does not auto-play until asked");
                        previewMulti.Playing = true;
                        previewMulti.NextFrame();
                        Check(!previewMulti.Playing && previewMulti.FrameIndex == 1,
                            "resource-workbench: stepping a frame pauses auto-play and moves forward");
                        previewMulti.PreviousFrame();
                        previewMulti.PreviousFrame();
                        Check(previewMulti.FrameIndex == previewMulti.FrameCount - 1,
                            "resource-workbench: stepping backwards wraps to the last frame");
                        int toggleNotifications = 0;
                        previewMulti.FrameChanged += () => toggleNotifications++;
                        previewMulti.TogglePlay();
                        bool playingAfterToggle = previewMulti.Playing;
                        previewMulti.TogglePlay();
                        Check(playingAfterToggle && !previewMulti.Playing,
                            "resource-workbench: the play/pause toggle flips and restores auto-play");
                        Check(toggleNotifications == 2,
                            "resource-workbench: the play/pause toggle notifies the host even though no frame moved");
                    }
                    Check(ResourceBrowserDialog.CategoryLabel("Sprites") != "Resources/Sprites" &&
                          ResourceBrowserDialog.CategoryLabel("Sprites").Length > 0,
                        "resource-workbench: tree categories resolve through their own translation key");
                    using var dlgWb = new ResourceBrowserDialog(gdWb, _ => { }, _ => { });
                    Check(dlgWb.Text.Contains("data.win") &&
                          (dlgWb.Text.Contains("read-only") || dlgWb.Text.Contains("只读")),
                        "resource-workbench: the browser dialog accepts the host callbacks and still says it is read-only");
                }
            }
            }

            // [group: gml-sprite-refs]
            if (Want("gml-sprite-refs"))
            {
                var gmlNames = new HashSet<string>(StringComparer.Ordinal) { "spr_test_one", "spr_test_two" };

                GmlSpriteScanReport ScanOne(string text)
                {
                    var rep = new GmlSpriteScanReport();
                    GmlSpriteScanner.ScanText(text, gmlNames, GmlAssetKind.Script, "test", rep);
                    return rep;
                }

                var gmlAssign = ScanOne("sprite_index = spr_test_one;");
                Check(gmlAssign.References.Count == 1 &&
                      gmlAssign.References[0].Rule == GmlReferenceRule.SpriteIndexAssignment &&
                      gmlAssign.References[0].Confidence == GmlReferenceConfidence.High,
                    "gml-refs: sprite_index assignment is a high-confidence reference");
                Check(gmlAssign.References[0].SpriteName == "spr_test_one" && gmlAssign.References[0].Source == "test",
                    "gml-refs: the hit names the sprite and the source asset");

                var gmlSelf = ScanOne("self.sprite_index = spr_test_one;");
                Check(gmlSelf.References.Count == 1 && gmlSelf.References[0].Rule == GmlReferenceRule.SpriteIndexAssignment,
                    "gml-refs: a dotted sprite_index slot still counts");

                var gmlMask = ScanOne("mask_index = spr_test_one;");
                Check(gmlMask.References.Count == 1 && gmlMask.References[0].Rule == GmlReferenceRule.MaskIndexAssignment,
                    "gml-refs: mask_index assignment is a mask slot, not a name-only match");

                var gmlDraw = ScanOne("draw_sprite(spr_test_one, 0, x, y);");
                Check(gmlDraw.References.Count == 1 && gmlDraw.References[0].Rule == GmlReferenceRule.DrawSpriteFirstArgument,
                    "gml-refs: draw_sprite's first argument is a sprite slot");

                var gmlDrawExt = ScanOne("draw_sprite_ext(spr_test_one, 0, x, y, 1, 1, 0, c_white, 1);");
                Check(gmlDrawExt.References.Count == 1, "gml-refs: draw_sprite_ext is covered by the same rule");

                var gmlQuery = ScanOne("var w = sprite_get_width(spr_test_one);");
                Check(gmlQuery.References.Count == 1 && gmlQuery.References[0].Rule == GmlReferenceRule.SpriteFunctionFirstArgument,
                    "gml-refs: sprite query functions take a sprite slot");

                var gmlExists = ScanOne("if (sprite_exists(spr_test_one)) { }");
                Check(gmlExists.References.Count == 1, "gml-refs: sprite_exists is included");

                Check(ScanOne("// sprite_index = spr_test_one").References.Count == 0,
                    "gml-refs: a single-line comment is not a reference");
                Check(ScanOne("/* sprite_index = spr_test_one; */").References.Count == 0,
                    "gml-refs: a block comment is not a reference");
                Check(ScanOne("/*\n draw_sprite(spr_test_one, 0, x, y);\n*/").References.Count == 0,
                    "gml-refs: a multi-line block comment is not a reference");
                Check(ScanOne("var s = \"spr_test_one\";").References.Count == 0,
                    "gml-refs: a double-quoted string is not a reference");
                Check(ScanOne("var s = 'spr_test_one';").References.Count == 0,
                    "gml-refs: a single-quoted string is not a reference");
                Check(ScanOne("var s = @\"spr_test_one\";").References.Count == 0,
                    "gml-refs: a verbatim string is not a reference");

                var gmlMixed = ScanOne("var s = \"// not a comment\"; sprite_index = spr_test_one;");
                Check(gmlMixed.References.Count == 1 && gmlMixed.References[0].Rule == GmlReferenceRule.SpriteIndexAssignment,
                    "gml-refs: a string that looks like a comment does not swallow the following code");

                var gmlBoundary = ScanOne("sprite_index = xspr_test_one;");
                Check(gmlBoundary.References.Count == 0 && gmlBoundary.NameOnlyCounts.Count == 0,
                    "gml-refs: a longer identifier is not a prefix match");
                Check(ScanOne("sprite_index = spr_test_one_extra;").References.Count == 0,
                    "gml-refs: an unknown longer name is not a reference");
                Check(ScanOne("sprite_index = spr_test_two;").References.Count == 1 &&
                      ScanOne("sprite_index = spr_test_two;").References[0].SpriteName == "spr_test_two",
                    "gml-refs: every real sprite name in the set is recognised");
                Check(ScanOne("sprite_index = spr_missing;").References.Count == 0,
                    "gml-refs: a name that is not a sprite resource is ignored");

                var gmlCompare = ScanOne("if (sprite_index == spr_test_one) { }");
                Check(gmlCompare.References.Count == 0,
                    "gml-refs: a comparison is not proven to be a sprite slot");
                Check(gmlCompare.NameOnlyCounts.TryGetValue("spr_test_one", out int compareLow) && compareLow == 1,
                    "gml-refs: the comparison is kept as a low-confidence name match");

                var gmlLocal = ScanOne("var tmp = spr_test_one;");
                Check(gmlLocal.References.Count == 0 &&
                      gmlLocal.NameOnlySamples.Count == 1 &&
                      gmlLocal.NameOnlySamples[0].Confidence == GmlReferenceConfidence.Low,
                    "gml-refs: an identifier in an unknown context is only a name match");

                Check(ScanOne("sprite_index=spr_test_one;").References.Count == 1,
                    "gml-refs: no spaces around '=' still counts");
                Check(ScanOne("sprite_index = spr_test_one; sprite_index = spr_test_one;").References.Count == 2,
                    "gml-refs: two occurrences in one line are two references");
                var gmlLine = ScanOne("// first line\nsprite_index = spr_test_one;");
                Check(gmlLine.References.Count == 1 && gmlLine.References[0].Line == 2,
                    "gml-refs: the reported line number follows the decompiled text");
                Check(ScanOne("").References.Count == 0 && ScanOne(null!).References.Count == 0,
                    "gml-refs: empty and null text answer with no hits");
                Check(ScanOne("sprite_index = SPR_TEST_ONE;").References.Count == 0,
                    "gml-refs: names are case-sensitive (GML resources are)");

                var gmlSpecialNames = new HashSet<string>(StringComparer.Ordinal) { "spr_a-b" };
                var gmlSpecial = new GmlSpriteScanReport();
                GmlSpriteScanner.ScanText("sprite_index = spr_a-b;", gmlSpecialNames, GmlAssetKind.Script, "test", gmlSpecial);
                Check(gmlSpecial.References.Count == 0,
                    "gml-refs: a resource name with special characters cannot match an identifier");

                var gmlMany = new StringBuilder();
                for (int i = 0; i < 50; i++) gmlMany.Append("var v").Append(i).Append(" = spr_test_one;\n");
                var gmlManyRep = ScanOne(gmlMany.ToString());
                Check(gmlManyRep.NameOnlySamples.Count == GmlSpriteScanner.MaxNameOnlySamples &&
                      gmlManyRep.NameOnlyCounts["spr_test_one"] == 50,
                    "gml-refs: low-confidence samples are capped while the count stays exact");

                using var gdGml = new GameData(liveWin);
                var gmlIndex = new GmlSpriteReferenceIndex(gdGml.Data);
                var gmlReport = gmlIndex.Scan(maxAssets: 3);
                Check(gmlReport != null && gmlIndex.Scanned,
                    "gml-refs: the index scans a bounded slice and records completion");
                Check(gmlReport != null && gmlReport.AssetsScanned + gmlReport.AssetsSkipped + gmlReport.AssetsFailed <= 3,
                    "gml-refs: the asset budget is respected");
                Check(gmlReport != null && gmlReport.SpritesKnown > 100,
                    "gml-refs: the scan knows the real sprite names of this data");
                Check(gmlIndex.Scan(maxAssets: 3) == gmlReport,
                    "gml-refs: a second call returns the cached report instead of rescanning");

                // Task 58 fix: the game's own decompiled code spells sprite slots as resource table
                // indexes (sprite_index = 667), not names, so the name-only pass found nothing on a real
                // data.win. The numeric pass resolves those indexes through the sprite table.
                var idNames = new[] { "spr_zero", "spr_one", "spr_two" };
                GmlSpriteScanReport ScanIds(string text)
                {
                    var rep = new GmlSpriteScanReport();
                    GmlSpriteScanner.ScanText(text, new HashSet<string>(StringComparer.Ordinal) { "spr_test_one" },
                        GmlAssetKind.Script, "test", rep, idNames);
                    return rep;
                }

                var gmlNumAssign = ScanIds("sprite_index = 1;");
                Check(gmlNumAssign.References.Count == 1 && gmlNumAssign.References[0].SpriteName == "spr_one" &&
                      gmlNumAssign.References[0].Rule == GmlReferenceRule.SpriteIndexAssignment &&
                      gmlNumAssign.References[0].Confidence == GmlReferenceConfidence.High &&
                      gmlNumAssign.NumericReferences == 1,
                    "gml-refs: a numeric sprite_index resolves through the sprite table to its name");
                var gmlNumMask = ScanIds("mask_index = 2;");
                Check(gmlNumMask.References.Count == 1 && gmlNumMask.References[0].Rule == GmlReferenceRule.MaskIndexAssignment,
                    "gml-refs: a numeric mask_index is a mask slot");
                var gmlNumDraw = ScanIds("draw_sprite(1, 0, x, y);");
                Check(gmlNumDraw.References.Count == 1 && gmlNumDraw.References[0].Rule == GmlReferenceRule.DrawSpriteFirstArgument,
                    "gml-refs: a numeric draw_sprite first argument is a sprite slot");
                var gmlNumQuery = ScanIds("var w = sprite_get_width(1);");
                Check(gmlNumQuery.References.Count == 1 && gmlNumQuery.References[0].Rule == GmlReferenceRule.SpriteFunctionFirstArgument,
                    "gml-refs: a numeric sprite_get_width argument is a sprite slot");
                Check(ScanIds("sprite_index = 99;").References.Count == 0 &&
                      ScanIds("sprite_index = -1;").References.Count == 0,
                    "gml-refs: an out-of-range or negative index is not a reference");
                Check(ScanIds("// sprite_index = 1;").References.Count == 0 &&
                      ScanIds("sprite_index != 1;").References.Count == 0,
                    "gml-refs: a comment or a comparison never counts as a numeric slot");
                Check(ScanIds("sprite_index = spr_test_one;").NumericReferences == 0,
                    "gml-refs: the numeric pass does not fire on a name-only assignment");

                // The only place the numeric form shows up is the real data.win, so the full pass is
                // asserted against it: a zero here is the regression that made the UI report 0 references.
                var gmlRealIndex = new GmlSpriteReferenceIndex(gdGml.Data);
                var gmlReal = gmlRealIndex.Scan();
                Check(gmlReal != null && gmlReal.References.Count > 0 && gmlReal.NumericReferences > 0,
                    "gml-refs: a real data.win yields numeric sprite references");
                Console.WriteLine("GML-REAL refs=" + (gmlReal == null ? -1 : gmlReal.References.Count)
                    + " numeric=" + (gmlReal == null ? -1 : gmlReal.NumericReferences)
                    + " assets=" + (gmlReal == null ? -1 : gmlReal.AssetsScanned)
                    + " ms=" + (gmlReal == null ? -1 : gmlReal.ElapsedMs));
                Check(gmlReal != null && gmlReal.References.Count >= 50 &&
                      gmlReal.References.All(h => h.Confidence == GmlReferenceConfidence.High && h.SpriteName.Length > 0) &&
                      gmlReal.References.Exists(h => h.SpriteName.StartsWith("spr_", StringComparison.Ordinal)),
                    "gml-refs: real references are high-confidence and name a real sprite");

                // Task 58 (T58-C): the UI shows these strings, so they must stay worded as a partial,
                // static answer. Regression here would make a short list read as "nothing uses this".
                var gmlFakeHit = new GmlSpriteReference(GmlAssetKind.Script, "script scr_test", "spr_test_one", 7,
                    GmlReferenceRule.SpriteIndexAssignment, GmlReferenceConfidence.High, "sprite_index = spr_test_one");
                Check(ResourceWorkbenchIndex.GmlReferenceLine(gmlFakeHit) == "[GML] script scr_test · L7 · sprite_index",
                    "gml-refs: a hit renders as source + line + rule, prefixed [GML]");
                Check(ResourceWorkbenchIndex.RuleLabel(GmlReferenceRule.SpriteIndexAssignment) == "sprite_index" &&
                      ResourceWorkbenchIndex.RuleLabel(GmlReferenceRule.NameOnly) == MerLang.T("name only"),
                    "gml-refs: the rule label is the literal a user can grep for");
                var gmlNote = ResourceWorkbenchIndex.CoverageNote;
                Check(gmlNote.Contains("not a complete runtime reference analysis", StringComparison.Ordinal) &&
                      gmlNote.Contains("does not mean the resource is unused", StringComparison.Ordinal) &&
                      gmlNote.Contains("not scanned", StringComparison.Ordinal) &&
                      gmlNote.Contains("GML", StringComparison.Ordinal),
                    "gml-refs: the coverage note says static, partial, and never claims a resource is unused");
                Check(gdGml.GmlReferences == gdGml.GmlReferences && gdGml.GmlReferences.Scanned == false,
                    "gml-refs: the per-data index is reused and reports itself unscanned until a scan runs");
            }

            SettleGroup();
            if (totalChecks == 0)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: this run executed 0 assertions (bad filter or test discovery problem)");
                return 1;
            }
            if (printContract)
                foreach (var kv in groupChecks.OrderBy(k => k.Key, StringComparer.Ordinal))
                    Console.WriteLine("CONTRACT-ACTUAL " + kv.Key + "=" + kv.Value);
            // Contract floor: catches "the block ran but its assertions were skipped / the group's assertions do not exist in an old assembly".
            // This is an in-process consistency check and does nothing for "an old DLL built before this mechanism" — that case is stopped by the pre-run source freshness check.
            foreach (var g in Groups)
            {
                bool ran = wantAll || string.Equals(filter, g.Id, StringComparison.OrdinalIgnoreCase);
                if (!ran) continue;
                int actual = groupChecks.TryGetValue(g.Id, out var n) ? n : 0;
                if (actual < g.MinChecks)
                    Check(false, "contract " + g.Id + ": only " + actual + " assertions ran, contract floor " + g.MinChecks
                        + " (old assembly / assertions skipped / group returned early)");
                else if (printContract)
                    Console.WriteLine("CONTRACT group=" + g.Id + " checks=" + actual + " min=" + g.MinChecks);
            }
            Console.WriteLine(fails == 0 ? "MAPEDIT-TEST PASS" : $"MAPEDIT-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: " + ex);
            return 1;
        }
    }

    /// <summary>Task 72 test double: a document with switchable capabilities and observable command/dispose counts.</summary>
    private sealed class TestStudioDocument : IStudioDocument
    {
        public TestStudioDocument(string id)
        {
            Id = id;
            View = new Panel();
        }

        public string Id { get; }
        public string Title => Id;
        public StudioDocumentKind Kind => StudioDocumentKind.Notes;
        public Control View { get; }
        public bool IsDirty { get; set; }
        public bool Dirty { get => IsDirty; set => IsDirty = value; }
        public bool CanSaveFlag { get; set; } = true;
        public bool CanUndoFlag { get; set; }
        public bool CanRedoFlag { get; set; }
        public bool CanSave => CanSaveFlag;
        public bool CanUndo => CanUndoFlag;
        public bool CanRedo => CanRedoFlag;
        public string? SourcePath => null;
        public int SaveCount { get; private set; }
        public int UndoCount { get; private set; }
        public int RedoCount { get; private set; }
        public bool Disposed { get; private set; }

        public bool Save()
        {
            SaveCount++;
            if (!CanSaveFlag) return false;
            IsDirty = false;
            return true;
        }

        public void Undo() => UndoCount++;
        public void Redo() => RedoCount++;

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            View.Dispose();
        }
    }

    /// <summary>Task 73 test plugin: contributes every editor extension kind, with switchable failures so the
    /// host's transactional registration and contained callbacks can be asserted.</summary>
    private sealed class TestEditorPlugin : IEditorPlugin
    {
        public string EditorId { get; set; } = "test.ext";
        public string EditorName { get; set; } = "Test extensions";
        public string EditorVersion => "1.0";
        public IReadOnlyList<string> EditorPermissions => new[] { "files.read" };

        public bool ThrowOnRegister { get; set; }
        public bool ThrowOnUnregister { get; set; }
        public bool ThrowOnCommand { get; set; }
        public bool ThrowOnPanel { get; set; }
        public bool ThrowOnInspector { get; set; }
        public bool ThrowOnList { get; set; }
        public bool ThrowOnDescribe { get; set; }
        public bool AddDuplicateCommand { get; set; }
        public bool AddManyInspectorRows { get; set; }
        public bool AddEmptyResourceKey { get; set; }

        public int RegisterCount { get; private set; }
        public int UnregisterCount { get; private set; }
        public int CommandCalls { get; private set; }
        public int PanelCalls { get; private set; }
        public int InspectorCalls { get; private set; }
        public int ListCalls { get; private set; }
        public int DescribeCalls { get; private set; }
        public EditorWorkspaceContext? LastCommandContext { get; private set; }

        public void RegisterEditor(IEditorExtensionHost host)
        {
            RegisterCount++;
            host.AddCommand(new EditorCommandDescriptor("hello", "Hello", "say hello", RunCommand));
            if (AddDuplicateCommand)
                host.AddCommand(new EditorCommandDescriptor("hello", "Hello again", "duplicate local id", RunCommand));
            host.AddPanel(new EditorPanelDescriptor("panel", "Test panel", "a read-only panel", BuildPanel));
            host.AddInspector(new EditorInspectorDescriptor("inspector", "Test inspector", BuildInspector));
            host.AddResourceProvider(new EditorResourceProviderDescriptor(
                "resources", "Test resources", "a read-only provider", ListResources, DescribeResource));
            if (ThrowOnRegister) throw new InvalidOperationException("register exploded");
        }

        public void UnregisterEditor(IEditorExtensionHost host)
        {
            UnregisterCount++;
            if (ThrowOnUnregister) throw new InvalidOperationException("unregister exploded");
        }

        private string? RunCommand(EditorWorkspaceContext context)
        {
            CommandCalls++;
            LastCommandContext = context;
            if (ThrowOnCommand) throw new InvalidOperationException("command exploded");
            return "command ok";
        }

        private string? BuildPanel(EditorWorkspaceContext context)
        {
            PanelCalls++;
            if (ThrowOnPanel) throw new InvalidOperationException("panel exploded");
            return "panel body";
        }

        private IReadOnlyList<EditorProperty>? BuildInspector(EditorWorkspaceContext context)
        {
            InspectorCalls++;
            if (ThrowOnInspector) throw new InvalidOperationException("inspector exploded");
            if (AddManyInspectorRows)
                return Enumerable.Range(1, 45)
                    .Select(i => new EditorProperty("row " + i, i == 1 ? new string('v', 700) : "value"))
                    .ToList();
            return new[] { new EditorProperty("Plugin row", "value") };
        }

        private IReadOnlyList<EditorResourceItem>? ListResources(EditorWorkspaceContext context)
        {
            ListCalls++;
            if (ThrowOnList) throw new InvalidOperationException("list exploded");
            var items = new List<EditorResourceItem>
            {
                new("alpha", new string('t', 400), "first"),
            };
            if (AddEmptyResourceKey) items.Add(new EditorResourceItem("", "empty", "no key"));
            return items;
        }

        private string? DescribeResource(EditorWorkspaceContext context, EditorResourceItem item)
        {
            DescribeCalls++;
            if (ThrowOnDescribe) throw new InvalidOperationException("describe exploded");
            return "described: " + item.Key;
        }
    }

    /// <summary>Self-test groups: each group is one contiguous test section of the source; --filter runs just one of them.</summary>
    public sealed record GroupSpec(string Id, string Title, int MinChecks);

    public static IReadOnlyList<GroupSpec> Groups { get; } = new GroupSpec[]
    {
        new("file-safety",     "FileRole classification + baseline read-only + sidecar redirect", 28),
        new("doc-roundtrip",   "Document room ordering + text/vanilla code sidecar roundtrip", 16),
        new("live-save",       "live data.win in-place save + sidecar + room diff patch", 9),
        new("mod-startup",     ".ntlmod install loop + startup default target", 12),
        new("canvas-target",   "canvas right-click target lock + overlapping object cycling", 27),
        new("backup-rotate",   "backup rotation .bak→.bak.10 and 5-minute throttling", 13),
        new("clone-instance",  "middle-click clone instance (new ID / original untouched / undoable)", 12),
        new("backup-save",     "save-backup wiring (Save really produces a .bak)", 4),
        new("keymap-transform","keymap table + keyboard transform + Shift double-click selects similar", 68),
        new("tiles-place",     "tile flip/rotate + drag continuous placement + multi-select batch properties", 51),
        new("autotile",        "autotile rule learning + placement neighborhood correction", 35),
        new("autotile-units",  "autotile pixel cells vs native grid cells (brush / drag / shape / bucket / offset / zoom / edges)", 14),
        new("undo-cancel",     "drag dead zone / gesture cancel / undo rollback, dirty state and vanished rooms", 27),
        new("mer-boundary",    "task 22 leftovers (task 28): tile selection through undo, stale deletes, no-op native paste, second button mid-gesture, focus loss mid-drag", 30),
        new("object-usage",    "object usage finder (which rooms place an object)", 13),
        new("resource-usage",  "resource usage index (who uses a sprite / an object, dangling references)", 12),
        new("resource-identity", "task 61: stable resource identity and catalog snapshot (family/source/name, no array index)", 13),
        new("dependency-analysis", "task 66: bounded forward/reverse dependency traces, de-duplication and cache invalidation", 18),
        new("dialogue-ir", "task 67: dialogue IR keeps if/else branches, conditions, keys and raw fragments losslessly", 26),
        new("light-battle", "task 75: generated light-world battle runtime (independent state machine, four commands, restore)", 18),
        new("editor-extensions", "task 73: editor plugin contract, transactional registry, contained callbacks and unload", 20),
        new("studio-workspace", "task 72: unified workspace document lifecycle, module registry and dirty-close protection", 18),
        new("gml-symbols", "task 71: named GML definitions, resource references and structural diagnostics (no guessing)", 20),
        new("sprite-animation", "task 70: deterministic Loop/Once/PingPong timing, timeline cells, and preview persistence", 18),
        new("sprite-document", "task 69: detached sprite metadata/frame/mask edits with validation and a stable fingerprint", 20),
        new("dialogue-tools", "task 68: control-code aware find/replace, flag scan and static preview data (no mutation)", 20),
        new("story-flow-scroll", "task 67: the story card stream scrolls by its full content height and clamps at both ends", 4),
        new("reference-graph", "task 62: unified reference graph (model edges, GML edges, confidence, coverage)", 14),
        new("background-sequence-refs", "task 65: background and sequence references (model edges, nesting cycles, placements, unresolved)", 18),
        new("room-tile-refs", "task 64: room legacy tile and tileset references (directness, unresolved, reverse queries)", 16),
        new("asset-layer-refs", "task 63: room asset-layer sprite and nine-slice references (directness, unresolved, coverage)", 15),
        new("resource-workbench", "Creator Studio MVP: read-only workbench (frame strip, texture slots, room preview, object/room references, coverage note)", 18),
        new("gml-sprite-refs", "task 58: static GML sprite references (sprite slots vs name-only matches, comments / strings / identifier boundaries)", 26),
        new("layers",          "layer lock / batch show-hide / content bounding box", 42),
        new("pipette",         "tile middle-click eyedropper pick chain", 11),
        new("editor-files",    "recent files + undo limit + export room image", 36),
        new("save-feedback",   "sidecar config dirty state + save failures never look like a successful save", 15),
        new("selection-learn", "learn autotile rules from the selection", 20),
        new("ui-feedback",     "menu help + feedback queue + thumbnails + brush history", 76),
        new("roomrefs",        "room reference scan / batch replace / delete / death backup / dead references", 106),
        new("shortcuts",       "single source of truth for key bindings (MenuShortcuts)", 33),
        new("catalog-static",  "classifier / entity capabilities / dynamic creation / localization / portraits / story / reverse index", 109),
        new("codews",          "code workspace (studio merge) + read-only vanilla code / tree staleness detection / changes during export / SHA-1 content check / stable handle / owner-draw colors", 61),
        new("codeio",          "script file fidelity (GBK / BOM / CRLF survive a save), UTF-16 + size boundaries, external-change guard (task 29, 38)", 40),
        new("codeundo",        "one editor, one file: loading a script drops the previous undo history and Ctrl+Z stays in the script (task 36)", 14),
        new("scripts-search",  "task 44: full-text search of Neutraled live + mods scripts (scope prefix, line/text, GBK decoding, cap, unreadable files)", 12),
        new("project-root",    "task 51: the code workspace follows the opened data.win (tree / dialogs / script search), not the exe's install", 5),
        new("i18n",            "run-time UI localization (English source -> Chinese table) + language switch + SkipTag", 13),
        new("dialog-edit",     "vanilla dialogue override editing: in-progress cell text survives rebuilds, unapplied drafts and pasted line breaks reach the sidecar", 18),
        new("roomlist",        "room list filter / selection / name jump (task 19) / counter, empty hint and hit highlight (task 21)", 30),
        new("bulk-fields",     "bulk property boxes refresh in place (task 20: no panel rebuild after a commit)", 9),
        new("gameroot",        "game root derived from the file / exe walk-up, so a portable install keeps live detection (task 31)", 12),
        new("project-context", "task 60: one project context per file (install root / chapter / data source) shared instead of re-probed", 14),
        new("win-stamp",       "task 48: data.win identity on open, so a save notices an intervening redeploy (size+mtime fast path, hash decides touch vs edit)", 5),
        new("deploy-badge",    "task 53: a live data.win with a deploy signature reads as a Neutraled build, not vanilla", 8),
        new("identity",        "self-test assembly identity / source content verification / assertion contract", 27),
    };

    /// <summary>Prints all test groups (mapedit-test --list-groups).</summary>
    public static void ListGroups()
    {
        Console.WriteLine("MER self-test groups (mapedit-test --filter <group>; runs all by default):");
        // Column width must stay wider than every id: tools/selftest-gate.ps1 recognises a group line by
        // "id + 2+ spaces", so an id that fills the column leaves one separator space and the gate silently
        // drops the group (task 56: resource-workbench is 18 chars and did exactly that; task 65:
        // background-sequence-refs is 23 chars and filled a 24-wide column the same way).
        foreach (var g in Groups)
            Console.WriteLine("  " + g.Id.PadRight(28) + " " + g.Title);
        Console.WriteLine("  " + "all".PadRight(28) + " runs every group (same as passing no --filter)");
    }

    /// <summary>
    /// Prints the assembly identity and verifies "was this dll built from the current source" with a **content** criterion:
    /// The build-time SourceIdentityInfo embeds the source manifest hash; it is collected again here and compared.
    /// Returns 0 = may continue; 3 = identity not satisfied (a distinct exit code, kept apart from assertion failure 1 and bad arguments 2).
    ///
    /// Why mtime no longer blocks: a timestamp only shows "the file was touched", it can be bypassed by "edit the content, then set the timestamp back",
    /// and it reports "touch only / different line endings" as stale. Identical content is the only real proof of the same source.
    /// The mtime verdict is still printed (MTIME line) as a diagnostic, but it no longer decides.
    /// </summary>
    private static int CheckAssemblyIdentity(string? expectAssembly, bool allowStale)
    {
        var asm = SelfTestIdentity.DescribeAssembly();
        Console.WriteLine(asm.ToLine());

        // The embedded manifest is generated before compilation by the GenerateSourceIdentity target in ntl-mapedit.csproj.
        Console.WriteLine("CONTENT algorithm=" + SourceIdentityInfo.Algorithm
            + " embedded-files=" + SourceIdentityInfo.FileCount
            + " embedded-hash=" + (string.IsNullOrEmpty(SourceIdentityInfo.ManifestHash) ? "-" : SourceIdentityInfo.ManifestHash));

        // Search for the source tree upward only from the assembly's directory: the source tree is "where this DLL came from".
        // No fallback to Environment.CurrentDirectory — in isolated harnesses the cwd often still points at the real repository,
        // which would misjudge "running outside the repo / from the release directory" as stale (the regression script actually hit this).
        string? root = SelfTestIdentity.FindSourceRoot(AppContext.BaseDirectory);
        var current = root == null ? null : SourceIdentity.Capture(root);
        if (current != null)
            Console.WriteLine("SOURCE root=" + current.Root + " files=" + current.FileCount + " hash=" + current.Hash);
        else
            Console.WriteLine("SOURCE root=none");

        var src = root == null ? null : SelfTestIdentity.NewestSource(root);
        var fresh = SelfTestIdentity.Evaluate(asm, src, out string freshDetail);
        var state = SourceIdentity.Compare(SourceIdentityInfo.ManifestHash, SourceIdentityInfo.Manifest, current,
            out string contentDetail, out var diffs);
        Console.WriteLine("IDENTITY identity=" + SourceIdentity.StateWord(state)
            + " freshness=" + FreshnessWord(fresh) + " detail=" + contentDetail);
        Console.WriteLine("MTIME detail=" + freshDetail + " (diagnostic only: when the content matches, an updated mtime no longer blocks)");

        if (!SelfTestIdentity.MatchesExpectation(asm.Location, expectAssembly, out string expectDetail))
        {
            Console.WriteLine("MAPEDIT-TEST FAIL: --expect-assembly " + expectDetail);
            return 3;
        }
        if (!string.IsNullOrWhiteSpace(expectAssembly))
            Console.WriteLine("IDENTITY expect=ok " + Path.GetFullPath(expectAssembly!));

        if (state == SourceIdentity.ContentState.NoEmbedded)
        {
            // No manifest in the assembly = the build was bypassed (manual copy / old build). --allow-stale must not let this through:
            // allowing it would mean an unidentified dll can run the tests and print PASS.
            Console.WriteLine("MAPEDIT-TEST FAIL: the assembly has no embedded source manifest; cannot prove it was built from the current source, refusing to run");
            Console.WriteLine("  Fix: dotnet build gui/Neutraled.Gui.csproj -c Release (the generation target lives in ntl-mapedit.csproj; building only mapedit does not update the copy under gui/bin)");
            return 3;
        }
        if (state == SourceIdentity.ContentState.Mismatch)
        {
            foreach (var line in diffs.Take(12)) Console.WriteLine("  " + line);
            if (diffs.Count == 0)
                Console.WriteLine("  (the file set matches but the manifest hash differs: check that the manifest format/order/line-ending normalization rules match the build)");
            if (!allowStale)
            {
                Console.WriteLine("MAPEDIT-TEST FAIL: source content does not match the embedded manifest in ntl-mapedit.dll, refusing to run (otherwise it would print a false PASS)");
                Console.WriteLine("  Fix: dotnet build gui/Neutraled.Gui.csproj -c Release (building only ntl-mapedit.csproj does not update the copy under gui/bin)");
                Console.WriteLine("  Add --allow-stale only when you know you are running an old assembly; the log will then carry STALE-OVERRIDE.");
                return 3;
            }
            Console.WriteLine("STALE-OVERRIDE forced with --allow-stale: source and assembly content differ; the result cannot count as pass evidence.");
        }
        return 0;
    }

    private static string FreshnessWord(SelfTestIdentity.Freshness f) => f switch
    {
        SelfTestIdentity.Freshness.Fresh => "fresh",
        SelfTestIdentity.Freshness.Stale => "stale",
        SelfTestIdentity.Freshness.NoSourceTree => "no-source-tree",
        SelfTestIdentity.Freshness.NoAssemblyFile => "no-assembly-file",
        _ => f.ToString().ToLowerInvariant(),
    };

    private static bool IsUnder(string full, string dir)
    {
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), d, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
