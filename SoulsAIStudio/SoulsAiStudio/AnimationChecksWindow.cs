// Follows Smithbox 3.0.0 (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors,
// GPLv3): Editors/Animation Editor/GUI/AnimationExportCheck.cs and GUI/AnimationGravityWarning.cs.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DSAnimStudio;
using ImGuiNET;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Anim.Viewer;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Animation Checks": warnings about the loaded character's animations, the ones Smithbox lists before it writes
    /// clips: root motion that rises without the TAE turning gravity off, TAE events that start after the clip ends, and
    /// HKX clips no TAE entry uses. Run from the menu, and again when the anibnd is saved (a notification, never a block).
    /// Also clips whose duration is a float bit off the exact (frames - 1) / fps (Sekiro crashes on them, on load or
    /// on an in-game reload); those have a "Fix" button that patches the duration in place (one global undo step, Ctrl+S saves).
    /// And clips another tool stored with THREECOMP48 rotations (not the game's own): "Re-encode" writes them again as
    /// vanilla clips are (ClipEncoding). Other tools' clips can crash the game with nothing in the file to show it, so
    /// "Clips not from the game" lists every clip that differs from the game's copy, each with Re-encode.
    /// </summary>
    public sealed class AnimationChecksWindow
    {
        public const string WindowName = "Animation Checks##sas_animchecks";

        private readonly SasApp _app;
        public bool IsOpen;
        private List<AnimIssue>? _issues;
        // Clip check results per HKX byte array (the binder keeps the same array until the file is replaced).
        private readonly ConditionalWeakTable<byte[], StrongBox<ClipHealth?>> _health = new();
        private string? _ranFor;
        private string? _error;
        private DateTime _ranAt;
        private GravityFlag? _flag;
        private bool _flagRead;

        public AnimationChecksWindow(SasApp app) => _app = app;

        public void Open()
        {
            IsOpen = true;
            ImGui.SetWindowFocus(WindowName);
            Run(includeFile: true);
        }

        private GravityFlag? Flag()
        {
            if (_flagRead) return _flag;
            _flagRead = true;
            // Sekiro (CLAUDE.md §2); DS Anim Studio's own template is the source of the FlagType names.
            try { _flag = TaeGravityFlag.FromTemplateFile(Path.Combine(Main.Directory ?? AppContext.BaseDirectory, "Res", "TAE.Template.SDT.xml")); }
            catch (Exception) { _flag = null; }
            return _flag;
        }

        /// <summary>
        /// Runs the checks on the loaded character (in memory, so unsaved TAE edits count). <paramref name="includeFile"/>:
        /// also list HKX files of the anibnd on disk that no TAE entry uses. Returns the issues, or null when nothing is loaded.
        /// </summary>
        public List<AnimIssue>? Run(bool includeFile)
        {
            _error = null;
            if (_app.Bridge.ViewerModel() is not { } v) { _issues = null; _ranFor = null; return null; }
            try
            {
                var inputs = new List<AnimCheckInput>();
                var seen = new HashSet<long>();
                foreach (var category in v.Proj.SAFE_GetAllAnimCategories())
                {
                    var list = new List<DSAProj.Animation>();
                    category.SafeAccessAnimations(l => list.AddRange(l));
                    foreach (var anim in list)
                    {
                        if (anim.IS_DUMMY_ANIM) continue;
                        long id = anim.SplitID.GetFullID(v.Proj);
                        if (!seen.Add(id)) continue;
                        var data = _app.Bridge.AnimData(id);
                        if (data == null) continue;
                        var (positions, up) = DsasBridge.RootPositions(data);
                        var events = anim.SAFE_GetActions()
                            .Select(a => new CheckEvent(a.Type, a.StartTime, a.EndTime,
                                a.ParameterBytes is { Length: >= 4 } pb ? BitConverter.ToInt32(pb, 0) : 0))
                            .ToList();
                        inputs.Add(new AnimCheckInput(id, data.Duration, data.FrameDuration > 0 ? data.FrameDuration : 1 / 30f, positions, up, events));
                    }
                }
                var issues = AnimationChecks.Check(inputs, Flag());
                issues.AddRange(ClipIssues());
                string? anibnd = _app.Bridge.LoadedAnibnd;
                if (anibnd != _ranFor) _reencoded.Clear();
                _modded = ModdedClips();
                if (includeFile && anibnd != null && File.Exists(anibnd))
                    issues.AddRange(AnimationChecks.HkxWithoutTimeAct(anibnd));
                _issues = issues.OrderBy(i => i.AnimId).ThenBy(i => i.Kind).ToList();
                _ranFor = anibnd;
                _ranAt = DateTime.Now;
                return _issues;
            }
            catch (Exception ex)
            {
                _error = ex.GetBaseException().Message;
                return null;
            }
        }

        /// <summary>
        /// Clips of the loaded anibnd (in memory) whose duration is not the exact one, and clips another tool stored
        /// with THREECOMP48 rotations (vanilla clips, identical to the game's own file, are left out).
        /// </summary>
        private List<AnimIssue> ClipIssues()
        {
            var list = new List<AnimIssue>();
            var compendium = AnimEditBridge.Source()?.Compendium;
            var vanilla = VanillaHashes();
            foreach (int id in AnimSlotsBridge.HkxIds())
            {
                if (AnimSlotsBridge.CurrentHkx(id) is not { } bytes) continue;
                if (!_health.TryGetValue(bytes, out var box))
                {
                    ClipHealth? found;
                    try { found = ClipEncoding.Inspect(SekiroAnimSource.Game, bytes, compendium); }
                    catch (Exception) { found = null; } // a clip the reader can't load is neither
                    box = new StrongBox<ClipHealth?>(found);
                    _health.AddOrUpdate(bytes, box);
                }
                if (box.Value is not { } h) continue;
                if (h.Timing is { } t)
                    list.Add(new AnimIssue(id, AnimIssueKind.ClipTiming, t.Describe() + ". Sekiro can crash on this clip (on load or on an in-game reload)."));
                if (h.ThreeComp48Tracks > 0 && !(vanilla?.TryGetValue(id, out var hash) == true && hash.AsSpan().SequenceEqual(SHA256.HashData(bytes))))
                    list.Add(new AnimIssue(id, AnimIssueKind.ForeignEncoding,
                        $"{h.ThreeComp48Tracks} track(s) stored as THREECOMP48 by another tool{(vanilla == null ? " (the game's anibnd wasn't found to compare)" : "")}. "
                        + "Such clips crashed Sekiro on load or reload; Re-encode stores it as vanilla clips are (THREECOMP40, within ~0.12° and ~1.5 mm), exact timing included."));
            }
            return list;
        }

        /// <summary>SHA-256 of each HKX of the game's own copy of the loaded anibnd, by anim ID (cached), or null when it isn't found.</summary>
        private Dictionary<int, byte[]>? VanillaHashes()
        {
            string? loaded = _app.Bridge.LoadedAnibnd;
            string? gameDir = _app.Project?.GameDir ?? _app.Settings.LastGameDir;
            if (loaded == null || string.IsNullOrWhiteSpace(gameDir)) return null;
            string path = Path.Combine(gameDir, "chr", Path.GetFileName(loaded));
            if (!File.Exists(path)) return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_vanillaFor == path && _vanillaStamp == stamp) return _vanilla;
            _vanillaFor = path;
            _vanillaStamp = stamp;
            try
            {
                var bnd = SoulsFormats.BND4.Read(SoulsFormats.DCX.Decompress(path));
                _vanilla = bnd.Files.Where(f => f.ID >= AnimSlots.HkxBinderBase)
                    .GroupBy(f => f.ID - AnimSlots.HkxBinderBase)
                    .ToDictionary(g => g.Key, g => SHA256.HashData(g.First().Bytes.ToArray()));
            }
            catch (Exception) { _vanilla = null; }
            return _vanilla;
        }

        private Dictionary<int, byte[]>? _vanilla;
        private string? _vanillaFor;
        private DateTime _vanillaStamp;

        // Clips of the loaded anibnd that differ from (or are missing in) the game's copy; null when that copy isn't found.
        private List<int>? _modded;
        // Clips re-encoded in this window since the character was loaded (they stay "not from the game").
        private readonly HashSet<int> _reencoded = new();
        private readonly ConditionalWeakTable<byte[], byte[]> _sha = new();

        /// <summary>HKX IDs (in memory) whose bytes are not the game's own file for that ID; null when the game's anibnd isn't found.</summary>
        private List<int>? ModdedClips()
        {
            if (VanillaHashes() is not { } vanilla) return null;
            var list = new List<int>();
            foreach (int id in AnimSlotsBridge.HkxIds())
            {
                if (AnimSlotsBridge.CurrentHkx(id) is not { } bytes) continue;
                var hash = _sha.GetValue(bytes, b => SHA256.HashData(b));
                if (!(vanilla.TryGetValue(id, out var v) && v.AsSpan().SequenceEqual(hash))) list.Add(id);
            }
            list.Sort();
            return list;
        }

        /// <summary>
        /// Collapsed list of the clips that are not the game's own, each with Re-encode: a clip another tool wrote can
        /// crash Sekiro even when every check above passes (c5400 a100_003027, 2026-12-24), and nothing in the file shows it.
        /// </summary>
        private void ModdedSection()
        {
            if (_modded == null || _ranFor != _app.Bridge.LoadedAnibnd) return;
            if (!ImGui.CollapsingHeader($"Clips not from the game ({_modded.Count})##sas_chk_modded")) return;
            ImGui.Indent();
            ImGui.TextWrapped("Clips that differ from the game's own file: imported, edited or written by another tool. "
                              + "A clip another tool wrote can crash Sekiro on load even when every check passes; re-encoding it with this app "
                              + "fixed such a crash. If the game crashes after you added clips, re-encode the ones that came from another tool. "
                              + "Each re-encode moves the motion by up to ~0.12° / ~1.5 mm, so don't repeat it on clips this app already wrote.");
            if (_modded.Count > 0)
            {
                var pending = _modded.Where(id => !_reencoded.Contains(id)).ToList();
                if (pending.Count > 0 && ImGui.Button($"Re-encode all not yet re-encoded ({pending.Count})##sas_chk_modall"))
                    _fixStatus = ReEncode(pending.Select(id => (long)id).ToList());
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Decodes each clip and writes it again with this app's encoder (THREECOMP40, exact timing).\nBinding, annotations and root motion are kept. One undo step (Ctrl+Shift+Z); Ctrl+S saves.");
                float h = Math.Min(_modded.Count, 8) * ImGui.GetFrameHeightWithSpacing() + 4;
                if (ImGui.BeginChild("##sas_chk_modlist", new System.Numerics.Vector2(0, h), true))
                {
                    foreach (int id in _modded)
                    {
                        if (ImGui.SmallButton($"Re-encode##sas_chk_mod{id}")) { _fixStatus = ReEncode(new[] { (long)id }); break; }
                        ImGui.SameLine();
                        if (ImGui.Selectable($"{AnimationChecks.FormatId(id)}##sas_chk_modsel{id}", false, ImGuiSelectableFlags.AllowItemOverlap, new System.Numerics.Vector2(110, 0))) Select(id);
                        ImGui.SameLine();
                        ImGui.TextDisabled(_reencoded.Contains(id) ? "re-encoded (not saved until Ctrl+S)" : _vanilla?.ContainsKey(id) == true ? "differs from the game's clip" : "not in the game's anibnd");
                    }
                }
                ImGui.EndChild();
            }
            ImGui.Unindent();
            ImGui.Separator();
        }

        /// <summary>Patches the duration of these clips (one undo step). Returns a status line.</summary>
        private string FixTiming(IReadOnlyList<long> ids)
        {
            var compendium = AnimEditBridge.Source()?.Compendium;
            var fixedFiles = new List<(int, byte[])>();
            var failed = new List<string>();
            int rewritten = 0;
            foreach (long full in ids)
            {
                int id = (int)full;
                string name = AnimationChecks.FormatId(full);
                try
                {
                    if (AnimSlotsBridge.CurrentHkx(id) is not { } bytes) { failed.Add(name + " (no HKX)"); continue; }
                    var result = ClipTiming.Fix(SekiroAnimSource.Game, bytes, compendium, out _, out bool rw);
                    if (result == null) continue; // already exact
                    if (rw) rewritten++;
                    fixedFiles.Add((id, result));
                }
                catch (Exception ex) { failed.Add($"{name} ({ex.GetBaseException().Message})"); }
            }
            if (fixedFiles.Count > 0)
            {
                string what = fixedFiles.Count == 1 ? AnimationChecks.FormatId(fixedFiles[0].Item1) : $"{fixedFiles.Count} clips";
                AnimSlotsBridge.ApplyReplaceMany(fixedFiles, $"Fix timing of {what}");
                var done = fixedFiles.Select(f => (long)f.Item1).ToHashSet();
                _issues?.RemoveAll(i => i.Kind == AnimIssueKind.ClipTiming && done.Contains(i.AnimId));
            }
            string status = fixedFiles.Count == 0 ? "Nothing to fix." : $"Fixed the timing of {fixedFiles.Count} clip(s): {SaveUndoHint}";
            if (rewritten > 0) status += $" {rewritten} had to be written out again (fields not found for certain).";
            if (failed.Count > 0) status += " Could not fix: " + string.Join(", ", failed);
            return status;
        }

        /// <summary>
        /// Decodes these clips and writes them again with this app's encoder (THREECOMP40 rotations and exact timing,
        /// as vanilla clips), one undo step. The rest of each HKX (binding, annotations, root motion) is kept.
        /// </summary>
        private string ReEncode(IReadOnlyList<long> ids)
        {
            if (AnimEditBridge.Source() is not { } src) return "Can't read the character's skeleton: nothing re-encoded.";
            var files = new List<(int, byte[])>();
            var failed = new List<string>();
            foreach (long full in ids)
            {
                int id = (int)full;
                string name = AnimationChecks.FormatId(full);
                try
                {
                    if (AnimSlotsBridge.CurrentHkx(id) is not { } bytes) { failed.Add(name + " (no HKX)"); continue; }
                    if (src.ReadClip(bytes) is not { } clip) { failed.Add(name + " (can't decode)"); continue; }
                    files.Add((id, src.WriteClip(clip, bytes, out _)));
                }
                catch (Exception ex) { failed.Add($"{name} ({ex.GetBaseException().Message})"); }
            }
            if (files.Count > 0)
            {
                string what = files.Count == 1 ? AnimationChecks.FormatId(files[0].Item1) : $"{files.Count} clips";
                AnimSlotsBridge.ApplyReplaceMany(files, $"Re-encode {what}");
                foreach (var (fid, _) in files) _reencoded.Add(fid);
                var done = files.Select(f => (long)f.Item1).ToHashSet();
                _issues?.RemoveAll(i => i.Kind is AnimIssueKind.ForeignEncoding or AnimIssueKind.ClipTiming && done.Contains(i.AnimId));
            }
            string status = files.Count == 0 ? "Nothing re-encoded." : $"Re-encoded {files.Count} clip(s): {SaveUndoHint}";
            if (failed.Count > 0) status += " Could not re-encode: " + string.Join(", ", failed);
            return status;
        }

        /// <summary>
        /// For an HKX coming from outside the anibnd (Replace / Add): unless it is one of the game's own clips of this
        /// character, it is decoded and re-encoded with this app's encoder, which also makes its timing exact. Clips
        /// other tools wrote crashed Sekiro on load even when every check passed: THREECOMP48 ones (c7400, 2026-12),
        /// and a THREECOMP40 one with exact timing whose only difference from the re-encoded file was its spline data
        /// (Severance c5400 a100_003027, 2026-12-24: the re-encoded clip loaded). When the clip can't be decoded a
        /// duration that is off is still fixed. Returns the bytes to use (the input when nothing was needed or the file
        /// can't be handled) and a note for the user, or null when nothing changed.
        /// </summary>
        public byte[] PrepareImported(byte[] bytes, out string? note)
        {
            note = null;
            try
            {
                var src = AnimEditBridge.Source();
                var health = ClipEncoding.Inspect(SekiroAnimSource.Game, bytes, src?.Compendium);
                var hash = SHA256.HashData(bytes);
                if (VanillaHashes()?.Values.Any(v => v.AsSpan().SequenceEqual(hash)) == true)
                    return bytes; // the game's own clip: leave it as it is
                if (src?.ReadClip(bytes) is { } clip)
                {
                    var written = src.WriteClip(clip, bytes, out _);
                    note = "Re-encoded with this app's encoder (clips written by other tools can crash Sekiro even when every check passes)"
                           + (health.ThreeComp48Tracks > 0 ? $"; {health.ThreeComp48Tracks} track(s) were THREECOMP48" : "")
                           + (health.Timing != null ? "; its duration was off (now exact)." : ".");
                    return written;
                }
                if (health.ThreeComp48Tracks > 0)
                    note = "This clip uses THREECOMP48 rotations from another tool (can crash Sekiro) but couldn't be decoded to re-encode it.";
                else
                    note = "Couldn't decode this clip to re-encode it: it is used as it is (clips from other tools can crash Sekiro).";
                if (health.Timing is { } t && ClipTiming.Fix(SekiroAnimSource.Game, bytes, src?.Compendium, out _, out _) is { } fixedBytes)
                {
                    note = (note != null ? note + " " : "") + $"Fixed timing: {t.Describe()}.";
                    return fixedBytes;
                }
            }
            catch (Exception ex) { note = "Couldn't check the clip's timing and encoding: " + ex.GetBaseException().Message; }
            return bytes;
        }

        private const string SaveUndoHint = "Ctrl+S saves the anibnd; Edit → Undo [Global] Action (Ctrl+Shift+Z) undoes.";

        private string? _fixStatus;

        /// <summary>After the anibnd was saved: warn (notification) when the saved animations have issues. Never blocks the save.</summary>
        public void AfterAnibndSaved(string path)
        {
            try
            {
                var issues = Run(includeFile: false);
                if (issues is not { Count: > 0 }) return;
                int anims = issues.Select(i => i.AnimId).Distinct().Count();
                int timing = issues.Count(i => i.Kind == AnimIssueKind.ClipTiming);
                int encoding = issues.Count(i => i.Kind == AnimIssueKind.ForeignEncoding);
                _app.Notify($"Saved {Path.GetFileName(path)}. Animation checks: {issues.Count} warning(s) in {anims} animation(s)"
                            + (timing > 0 ? $", {timing} clip(s) with a duration that can crash the game (Fix timing)" : "")
                            + (encoding > 0 ? $", {encoding} clip(s) another tool encoded that can crash the game (Re-encode)" : "")
                            + " — Souls AI → Animation Checks.");
            }
            catch (Exception) { } // a check must never break saving
        }

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            if (!IsOpen) return false;
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0.5f, 0.5f));
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(760, 420), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (_app.Bridge.ViewerModel() == null) { ImGui.TextDisabled("Load a character first."); return focused; }
                if (ImGui.Button("Check again")) { _fixStatus = null; Run(includeFile: true); }
                if (_issues != null && _ranFor == _app.Bridge.LoadedAnibnd && _issues.Count(i => i.Kind == AnimIssueKind.ClipTiming) is var nTiming and > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.Button($"Fix timing of all ({nTiming})"))
                        _fixStatus = FixTiming(_issues.Where(i => i.Kind == AnimIssueKind.ClipTiming).Select(i => i.AnimId).ToList());
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Sets each clip's duration (and its root motion's) to the exact (frames - 1) / fps.\nOnly those floats change; the animation is not re-encoded. One undo step (Ctrl+Shift+Z); Ctrl+S saves.");
                }
                if (_issues != null && _ranFor == _app.Bridge.LoadedAnibnd && _issues.Count(i => i.Kind == AnimIssueKind.ForeignEncoding) is var nEnc and > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.Button($"Re-encode all ({nEnc})"))
                        _fixStatus = ReEncode(_issues.Where(i => i.Kind == AnimIssueKind.ForeignEncoding).Select(i => i.AnimId).ToList());
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Decodes each clip and writes it again as vanilla clips are stored (THREECOMP40 rotations, exact timing).\nThe motion stays within ~0.12° and ~1.5 mm; binding, annotations and root motion are kept.\nOne undo step (Ctrl+Shift+Z); Ctrl+S saves. Long clips take a moment.");
                }
                ImGui.SameLine();
                ImGui.TextDisabled(Flag() is { } f
                    ? $"gravity off = TAE event {f.EventType}, FlagType {f.Value} (from TAE.Template.SDT.xml)"
                    : "no gravity flag in the TAE template: gravity is not checked");
                Help();
                if (_error != null) { ImGui.TextColored(Theme.Error, "Could not run the checks: " + _error); return focused; }
                if (_fixStatus != null) ImGui.TextColored(Theme.Ok, _fixStatus);
                ModdedSection();
                if (_issues == null) return focused;
                if (_ranFor != _app.Bridge.LoadedAnibnd) { ImGui.TextColored(Theme.Warn, "Another character is loaded: check again."); return focused; }
                if (_issues.Count == 0) { ImGui.TextColored(Theme.Ok, $"No warnings ({_ranAt:HH:mm:ss})."); return focused; }
                ImGui.TextDisabled($"{_issues.Count} warning(s), {_ranAt:HH:mm:ss}. Click a row to select the animation. Unsaved TAE edits are included; HKX files are read from the anibnd on disk.");
                Table();
            }
            finally { ImGui.End(); }
            return focused;
        }

        /// <summary>What each check looks for and why it matters: the help section and the Check-column tooltips.</summary>
        private static (string Label, string Text) Describe(AnimIssueKind kind) => kind switch
        {
            AnimIssueKind.GravityNotDisabled => ("gravity",
                "The root bone rises (a jump, a leap, a climb) but no TAE event turns gravity off.\n" +
                "In game, gravity pulls the character back to the ground while the animation tries to lift it,\n" +
                "so the jump looks flat or the character snaps down. Add the gravity-off event over the suggested frames."),
            AnimIssueKind.GravityPartlyDisabled => ("gravity (part)",
                "The root bone rises and gravity is off, but only over part of the climb.\n" +
                "Outside that window the character is pulled down mid-air. Widen the gravity-off event to the suggested frames."),
            AnimIssueKind.RisesWithoutTimeAct => ("no TAE",
                "The root bone rises but the animation has no TAE entry at all, so nothing can turn gravity off\n" +
                "(and no attack, sound or other event plays). Usually a new HKX whose TAE entry was not added yet."),
            AnimIssueKind.EventsPastEnd => ("events past end",
                "TAE events start after the clip's last frame. The game moves on when the clip ends,\n" +
                "so those events never fire (an attack, SpEffect or cancel window silently missing).\n" +
                "Common after Trim or Speed on the clip without retiming the TAE."),
            AnimIssueKind.ClipTiming => ("timing",
                "The clip's duration is not exactly (frames - 1) / fps as the game computes it — often one float bit off.\n" +
                "Sekiro crashes (0xC0000005) on load or on entity hot reload with such a clip. Clips exported by other tools\n" +
                "are the usual cause. Fix timing changes only those duration floats; the motion stays untouched."),
            AnimIssueKind.ForeignEncoding => ("encoding",
                "The clip was written by another tool with THREECOMP48 rotations and is not a vanilla clip.\n" +
                "Clips like this crashed Sekiro on load or hot reload, while the same motion re-encoded did not.\n" +
                "Re-encode stores it the way vanilla clips are (THREECOMP40, exact timing), within ~0.12° and ~1.5 mm.\n" +
                "Vanilla clips that use THREECOMP48 are not flagged. Other tools' clips can crash even without THREECOMP48:\n" +
                "see \"Clips not from the game\" to re-encode those."),
            _ => ("unused HKX",
                "An HKX in the anibnd that no TAE entry uses and no animation imports.\n" +
                "The game never plays it: dead weight in the file, or a TAE entry with a wrong ID. Informational only."),
        };

        private static readonly AnimIssueKind[] HelpOrder =
        {
            AnimIssueKind.ClipTiming, AnimIssueKind.ForeignEncoding, AnimIssueKind.GravityNotDisabled, AnimIssueKind.GravityPartlyDisabled,
            AnimIssueKind.RisesWithoutTimeAct, AnimIssueKind.EventsPastEnd, AnimIssueKind.HkxWithoutTimeAct,
        };

        private static void Help()
        {
            if (!ImGui.CollapsingHeader("What is checked and why##sas_chk_help")) return;
            ImGui.Indent();
            ImGui.TextWrapped("Animation Checks looks for animation problems that the game does not report: some crash Sekiro "
                              + "(red), others make an animation play wrong in game. It runs on the loaded character: TAE edits count "
                              + "even before saving, HKX files are read from the anibnd. It also runs after each save and warns in a notification. "
                              + "Fixes are one undo step (Ctrl+Shift+Z) and are written with Ctrl+S.");
            ImGui.Spacing();
            foreach (var kind in HelpOrder)
            {
                var (label, text) = Describe(kind);
                ImGui.TextColored(kind is AnimIssueKind.ClipTiming or AnimIssueKind.ForeignEncoding or AnimIssueKind.GravityNotDisabled
                    ? Theme.Error : kind == AnimIssueKind.HkxWithoutTimeAct ? Theme.Dim : Theme.Warn, label);
                ImGui.Indent();
                ImGui.TextWrapped(text.Replace("\n", " "));
                ImGui.Unindent();
            }
            ImGui.Unindent();
            ImGui.Separator();
        }

        private void Table()
        {
            if (!ImGui.BeginTable("##sas_checks", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable,
                    ImGui.GetContentRegionAvail())) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Animation", ImGuiTableColumnFlags.WidthFixed, 110);
                ImGui.TableSetupColumn("Check", ImGuiTableColumnFlags.WidthFixed, 130);
                ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();
                for (int i = 0; i < _issues!.Count; i++)
                {
                    var issue = _issues[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{AnimationChecks.FormatId(issue.AnimId)}##sas_chk{i}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap)) Select(issue.AnimId);
                    ImGui.TableNextColumn();
                    var (label, color) = issue.Kind switch
                    {
                        AnimIssueKind.GravityNotDisabled => ("gravity", Theme.Error),
                        AnimIssueKind.GravityPartlyDisabled => ("gravity (part)", Theme.Warn),
                        AnimIssueKind.RisesWithoutTimeAct => ("no TAE", Theme.Warn),
                        AnimIssueKind.EventsPastEnd => ("events past end", Theme.Warn),
                        AnimIssueKind.ClipTiming => ("timing", Theme.Error),
                        AnimIssueKind.ForeignEncoding => ("encoding", Theme.Error),
                        _ => ("unused HKX", Theme.Dim),
                    };
                    ImGui.TextColored(color, label);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(Describe(issue.Kind).Text);
                    ImGui.TableNextColumn();
                    if (issue.Kind == AnimIssueKind.ClipTiming)
                    {
                        if (ImGui.SmallButton($"Fix timing##sas_fixt{i}"))
                        {
                            _fixStatus = FixTiming(new[] { issue.AnimId });
                            break; // the list changed
                        }
                        ImGui.SameLine();
                    }
                    else if (issue.Kind == AnimIssueKind.ForeignEncoding)
                    {
                        if (ImGui.SmallButton($"Re-encode##sas_reenc{i}"))
                        {
                            _fixStatus = ReEncode(new[] { issue.AnimId });
                            break; // the list changed
                        }
                        ImGui.SameLine();
                    }
                    ImGui.TextUnformatted(issue.Message);
                }
            }
            finally { ImGui.EndTable(); }
        }

        private static void Select(long fullId)
        {
            var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            var proj = screen?.Proj;
            if (screen == null || proj == null) return;
            var anim = proj.SAFE_GetFirstAnimationFromFullID(SplitAnimID.FromFullID(proj, fullId));
            if (anim == null) return;
            screen.RequestHighlightAnimCategory(anim.ParentCategory);
            screen.RequestHighlightAnimation(anim);
            screen.SelectNewAnimRef(anim.ParentCategory, anim);
        }
    }

    /// <summary>
    /// "Used only" filter of the animation list (Smithbox AnimationBehaviorUse): hides animations the character's behavior
    /// file (c####.behbnd.dcx, mod folder first, then the game's) never names. The selected animation always stays visible.
    /// </summary>
    public sealed class BehaviorUseFilter
    {
        private readonly SasApp _app;
        public bool Enabled;
        private string? _forAnibnd;
        private HashSet<long>? _used;
        public string? Status { get; private set; }

        public BehaviorUseFilter(SasApp app) => _app = app;

        /// <summary>True when the list should hide this animation (filter on, behavior read, name not in it).</summary>
        public bool Hide(DSAProj? proj, DSAProj.Animation anim, DSAProj.Animation? selected)
        {
            if (!Enabled || proj == null || anim.IS_DUMMY_ANIM || ReferenceEquals(anim, selected)) return false;
            var used = Used();
            if (used == null) return false;
            long id = anim.SplitID.GetFullID(proj);
            if (used.Contains(id)) return false;
            // An entry that plays another anim's HKX is used when that HKX's ID is.
            try { return !used.Contains(anim.GetHkxID(proj).GetFullID(proj)); }
            catch (Exception) { return true; }
        }

        private HashSet<long>? Used()
        {
            string? anibnd = _app.Bridge.LoadedAnibnd;
            if (anibnd == null) return null;
            if (string.Equals(anibnd, _forAnibnd, StringComparison.OrdinalIgnoreCase)) return _used;
            _forAnibnd = anibnd;
            _used = null;
            string chr = Path.GetFileName(anibnd).Split('.')[0];
            string? beh = BehbndPath(anibnd, chr);
            if (beh == null) { Status = $"no {chr}.behbnd.dcx found: filter off"; return null; }
            try
            {
                _used = BehaviorAnimUse.ReadBehbnd(beh);
                Status = $"{_used.Count} animations named in {Path.GetFileName(beh)}";
            }
            catch (Exception ex) { Status = "could not read the behavior file: " + ex.GetBaseException().Message; }
            return _used;
        }

        private string? BehbndPath(string anibnd, string chr)
        {
            var dirs = new List<string?> { Path.GetDirectoryName(anibnd) };
            if (_app.Project is { } p)
            {
                if (!string.IsNullOrWhiteSpace(p.ModDir)) dirs.Add(Path.Combine(p.ModDir, "chr"));
                dirs.Add(Path.Combine(p.GameDir, "chr"));
            }
            dirs.Add(string.IsNullOrWhiteSpace(_app.Settings.LastGameDir) ? null : Path.Combine(_app.Settings.LastGameDir, "chr"));
            dirs.Add(SasSettings.GuessGameDir() is { Length: > 0 } g ? Path.Combine(g, "chr") : null);
            return dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => Path.Combine(d!, chr + ".behbnd.dcx")).FirstOrDefault(File.Exists);
        }
    }
}
