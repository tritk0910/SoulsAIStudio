#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ImGuiNET;
using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Combo;
using SoulsAiStudio.Core.Tae;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Merge Sequence TAE": for a clip another tool joined from several animations (e.g. 3000 + 3001 + 3024 → 3045), joins
    /// their TAE events into the target animation (<see cref="TaeSequenceMerge"/>). Each animation is cut where its "End If
    /// AI ComboAttack Queued" opens (as the Combo panel's baked timeline), the next one starts there at its start frame (0 unless typed). The
    /// target's events are replaced (or the entry is created), one global undo step.
    /// </summary>
    public sealed class MergeSequenceWindow
    {
        public const string WindowName = "Merge Sequence TAE##sas_mergetae";

        private readonly SasApp _app;
        public bool IsOpen;
        private string _sequence = "";
        private string _target = "";
        private readonly Dictionary<int, float> _cutOverride = new(); // step index → cut frame typed by the user
        private readonly Dictionary<int, float> _startOverride = new(); // step index → start frame typed by the user (default 0)
        private readonly HashSet<int> _endure = new(); // step index → the NEXT one is queued as GOAL_COMMON_EndureAttack (cut at JumpTable 122)
        private readonly Dictionary<int, string> _idEdit = new(); // step index → animation id being typed in the table
        private int? _mergedTarget; // merged into one of its own animations: that one now holds the merge
        private int _mergedSignature;
        private bool _clipFrames = true; // frames typed / shown in each clip's own HKX frames (as the DSAS frame counter, AutoRetargetter)
        private string? _status;
        private bool _confirmReplace;
        private string _hkxPath = "";
        private byte[]? _hkxBytes;
        private string? _hkxNote;

        private Preview? _preview;
        private string? _previewKey;

        /// <summary>Frames in TAE frames (30 fps for Sekiro). ClipScale: clip frames per TAE frame (2 for a 60 fps HKX).</summary>
        private sealed record StepRow(int AnimId, float TotalFrames, float StartFrame, float CutFrame, string Reason, bool Warn, bool Missing, int Events, float ClipScale = 1);

        private sealed record Preview(IReadOnlyList<StepRow> Rows, SequenceMergeResult? Result, string? Error, float Snap);

        public MergeSequenceWindow(SasApp app) => _app = app;

        public void Open()
        {
            IsOpen = true;
            ImGui.SetWindowFocus(WindowName);
            _previewKey = null;
        }

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            if (!IsOpen) return false;
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0.5f, 0.5f));
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(720, 520), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (_app.Bridge.LoadedAnibnd == null) { ImGui.TextDisabled("Load a character first."); return focused; }
                Body();
            }
            finally { ImGui.End(); }
            return focused;
        }

        private void Body()
        {
            ImGui.TextWrapped("For a clip joined from several animations in another tool (e.g. 3000 + 3001 + 3024 → 3045): joins their TAE events "
                              + "into the merged animation. Each animation plays from its start frame (0 unless typed) and is cut where the next one takes over (\"End If AI ComboAttack Queued\", or JumpTable 122 when the next one is an EndureAttack: see Cut by); "
                              + "the next one is placed right after it; the last one plays to its end.");
            ImGui.Spacing();

            ImGui.TextDisabled("Animations, in play order");
            ImGui.SetNextItemWidth(-130);
            if (ImGui.InputTextWithHint("##seq", "3000 3001 3024", ref _sequence, 256)) ClearOverrides();
            ImGui.SameLine();
            if (ImGui.Button("+ Selected##seq") && SelectedId() is int sel)
            {
                _sequence = (_sequence.Trim() + " " + AnimSlots.IdName(sel)).Trim();
                ClearOverrides();
            }
            ImGui.TextDisabled("Merged animation");
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputTextWithHint("##target", "3045", ref _target, 32)) _confirmReplace = false;
            ImGui.SameLine();
            if (ImGui.Button("Selected##target") && SelectedId() is int t) { _target = AnimSlots.IdName(t); _confirmReplace = false; }
            ImGui.SameLine(0, 30);
            ImGui.Checkbox("Frames in each clip's own fps", ref _clipFrames);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("On: Start / Cut frames count the clip's own HKX frames, like the DSAS frame counter and AutoRetargetter\n" +
                                 "(a 60 fps clip has twice as many). Off: TAE frames (30 fps), like the TAE timeline.");

            var ids = ParseIds(_sequence, out string? bad);
            if (bad != null) { ImGui.TextColored(Theme.Error, $"\"{bad}\" is not an animation id."); return; }
            if (ids.Count < 2) { ImGui.TextDisabled("Enter at least two animations."); return; }
            ImGui.PushTextWrapPos(0);
            try { PreviewAndMerge(ids); }
            finally { ImGui.PopTextWrapPos(); }
        }

        private void PreviewAndMerge(List<int> ids)
        {
            ComboScript.TryParseAnimId(_target.Trim(), out int target);
            bool hasTarget = _target.Trim().Length > 0 && ComboScript.TryParseAnimId(_target.Trim(), out _);
            // Merged into one of its own animations: that one's events are the merge now, so the table (which reads them)
            // stays locked until the merge is undone or the sequence / target changes.
            bool locked = _mergedTarget is int mt && hasTarget && mt == target && ids.Contains(mt) && Signature(mt) == _mergedSignature;
            if (!locked && _mergedTarget != null) { _mergedTarget = null; _status = null; } // undone: its message is stale
            var preview = GetPreview(ids);
            ImGui.Spacing();
            Table(preview, ids, locked);
            if (preview.Error != null) { ImGui.TextColored(Theme.Error, preview.Error); return; }
            var r = preview.Result!;
            float snap = preview.Snap;
            ImGui.TextDisabled(Inv($"Merged: {r.Events.Count} events, {r.Length / snap:0} frames ({r.Length:0.00} s)."));
            ImGui.SameLine();
            ImGui.BeginDisabled(locked);
            if (ImGui.SmallButton("Play sequence")) _app.Bridge.PlayCombo(Requests(ids));
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play the steps one after another in the viewport, as the table cuts them.");
            ImGui.TextWrapped(Inv($"Dropped: {r.DroppedBeforeStart} before a start frame, {r.DroppedAfterCut} after a cut, {r.DroppedBlends} Blend, {r.DroppedComboQueued} ComboAttack Queued / JumpTable 122 (only the last animation's are kept). Trimmed to a start / cut: {r.Trimmed}. Joined across a cut: {r.Joined}."));

            ImGui.Separator();
            if (!hasTarget) { ImGui.TextDisabled("Enter the merged animation's id."); return; }
            var existing = AnimSlotsBridge.TaeEvents(target);
            bool hasHkx = AnimSlotsBridge.CurrentHkx(target) != null;
            string name = AnimSlots.IdName(target);
            bool inPlace = ids.Contains(target);
            if (locked)
            {
                ImGui.TextColored(Theme.Ok, $"{name} now holds this merge (its own events included).");
                ImGui.TextDisabled("Undo (Ctrl+Shift+Z) to change the merge; the table is locked because it would read the merged events back.");
                if (hasHkx && ImGui.Button($"Play {name}")) _app.Bridge.PlayCombo(new[] { new DsasBridge.ComboRequest(target, ComboCut.NoCancel) });
                if (_status != null) ImGui.TextColored(Theme.Ok, _status);
                return;
            }
            if (inPlace)
                ImGui.TextColored(Theme.Warn, $"{name} is one of the steps: its own events (as they are now) are merged with the others' and then replaced by the merge.");
            else if (existing != null)
                ImGui.TextColored(existing.Count > 0 ? Theme.Warn : Theme.Dim, existing.Count > 0
                    ? $"{name} exists: its {existing.Count} event(s) will be replaced."
                    : $"{name} exists and has no events.");
            else ImGui.TextDisabled($"{name} has no TAE entry yet: it will be created.");

            if (hasHkx && _app.Bridge.AnimData(target) is { } data)
            {
                float hkxFrames = (float)Math.Round(data.Duration / snap);
                float merged = (float)Math.Round(r.Length / snap);
                if (Math.Abs(hkxFrames - merged) <= 1)
                    ImGui.TextColored(Theme.Ok, Inv($"{name}'s clip is {hkxFrames:0} frames: matches the merged length."));
                else
                    ImGui.TextColored(Theme.Warn, Inv($"{name}'s clip is {hkxFrames:0} frames but the merged sequence is {merged:0}: ")
                        + (inPlace ? "replace its HKX with the joined clip (Replace Animation HKX), or check the cut frames." : "the cuts may not be where the clip was joined. Type the right cut frames in the table."));
                ImGui.SameLine();
                if (ImGui.SmallButton($"Play {name}##playtarget")) _app.Bridge.PlayCombo(new[] { new DsasBridge.ComboRequest(target, ComboCut.NoCancel) });
            }
            else if (!hasHkx)
            {
                ImGui.TextColored(Theme.Warn, $"{name} has no HKX of its own in the anibnd. Pick the joined clip (optional; it can also be added later with Replace Animation HKX):");
                ImGui.SetNextItemWidth(-90);
                ImGui.InputText("##hkx", ref _hkxPath, 400, ImGuiInputTextFlags.ReadOnly);
                ImGui.SameLine();
                if (ImGui.Button("Browse...##hkx")) BrowseHkx();
                if (_hkxNote != null) ImGui.TextDisabled(_hkxNote);
            }

            if (existing is { Count: > 0 }) ImGui.Checkbox($"Replace the {existing.Count} event(s) of {name}", ref _confirmReplace);
            ImGui.BeginDisabled(existing is { Count: > 0 } && !_confirmReplace);
            if (ImGui.Button($"Merge into {name}")) Apply(target, r, hasHkx ? null : _hkxBytes, ids);
            ImGui.EndDisabled();
            ImGui.TextDisabled("One undo step: Edit → Undo [Global] Action (Ctrl+Shift+Z). Ctrl+S saves the anibnd.");
            if (_status != null) ImGui.TextColored(Theme.Ok, _status);
        }

        /// <summary>A hash of animation <paramref name="id"/>'s TAE events, to see whether they are still the merge written.</summary>
        private static int Signature(int id)
        {
            var events = AnimSlotsBridge.TaeEvents(id);
            if (events == null) return 0;
            var h = new HashCode();
            foreach (var e in events)
            {
                h.Add(e.Type); h.Add(e.Start); h.Add(e.End); h.Add(e.Unk04);
                foreach (byte b in e.Params) h.Add(b);
            }
            return h.ToHashCode();
        }

        private List<DsasBridge.ComboRequest> Requests(IReadOnlyList<int> ids) =>
            ids.Select((id, i) => new DsasBridge.ComboRequest(id,
                i >= ids.Count - 1 ? ComboCut.NoCancel
                : _endure.Contains(i) ? new ComboCut(ComboScript.EndureAttackFlag) : ComboCut.ComboAttackQueued,
                i < ids.Count - 1 && _cutOverride.TryGetValue(i, out float c) ? c : null, "manual",
                StartFrame: _startOverride.TryGetValue(i, out float s) ? s : null)).ToList();

        private void Table(Preview preview, List<int> ids, bool locked)
        {
            ImGui.PushTextWrapPos(-1); // no wrapping in the table: it would shrink the fit-to-content columns
            ImGui.BeginDisabled(locked);
            if (!ImGui.BeginTable("##sas_merge_steps", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit)) { ImGui.EndDisabled(); ImGui.PopTextWrapPos(); return; }
            int? remove = null, playRow = null;
            (int Row, int Id)? change = null;
            try
            {
                ImGui.TableSetupColumn("#");
                ImGui.TableSetupColumn("Animation", ImGuiTableColumnFlags.WidthFixed, 150);
                ImGui.TableSetupColumn("Clip");
                ImGui.TableSetupColumn("Start frame", ImGuiTableColumnFlags.WidthFixed, 110);
                ImGui.TableSetupColumn("Cut by", ImGuiTableColumnFlags.WidthFixed, 150);
                ImGui.TableSetupColumn("Cut at frame", ImGuiTableColumnFlags.WidthFixed, 110);
                ImGui.TableSetupColumn("Why", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##rowtools");
                ImGui.TableHeadersRow();
                for (int i = 0; i < preview.Rows.Count; i++)
                {
                    var row = preview.Rows[i];
                    bool last = i == preview.Rows.Count - 1;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((i + 1).ToString(CultureInfo.InvariantCulture));
                    ImGui.TableNextColumn();
                    // the animation of this step: type another id (Enter / click away) to put it in its place
                    if (!_idEdit.TryGetValue(i, out string? idText)) idText = AnimSlots.IdName(row.AnimId);
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputText($"##anim{i}", ref idText, 32)) _idEdit[i] = idText;
                    if (ImGui.IsItemDeactivated())
                    {
                        if (_idEdit.Remove(i, out string? typed) && ComboScript.TryParseAnimId(typed.Trim(), out int newId) && newId != row.AnimId)
                            change = (i, newId);
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Type another animation id to put it in this step's place.");
                    ImGui.TableNextColumn();
                    if (row.Missing)
                    {
                        ImGui.TextColored(Theme.Error, "not in this anibnd");
                        for (int c = 0; c < 4; c++) ImGui.TableNextColumn();
                    }
                    else
                    {
                        float k = _clipFrames ? row.ClipScale : 1; // table frames per TAE frame
                        ImGui.TextUnformatted(Inv($"{row.TotalFrames * k:0} f, {row.Events} ev") + (Math.Abs(row.ClipScale - 1) > 0.01f ? Inv($" ({row.ClipScale / preview.Snap:0} fps)") : ""));
                        if (ImGui.IsItemHovered() && Math.Abs(row.ClipScale - 1) > 0.01f)
                            ImGui.SetTooltip(Inv($"This clip's HKX runs at {row.ClipScale / preview.Snap:0} fps: {row.TotalFrames:0} TAE frames ({1 / preview.Snap:0} fps) = {row.TotalFrames * row.ClipScale:0} clip frames."));
                        ImGui.TableNextColumn();
                        float start = row.StartFrame * k;
                        ImGui.SetNextItemWidth(100);
                        if (ImGui.InputFloat($"##start{i}", ref start, 1, 5, "%.0f"))
                        {
                            start = Math.Clamp((float)Math.Round(start) / k, 0, Math.Max(0, row.TotalFrames - 1 / k));
                            if (start > 0) _startOverride[i] = start; else _startOverride.Remove(i);
                            _previewKey = null;
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Frame of this animation's clip where it starts playing in the merged clip (0 = its first frame).\n" +
                                             "Events that end before it are dropped; events running across it begin at it.\n" +
                                             "The cut (\"End If AI ComboAttack Queued\" / JumpTable 122) is searched from here on.");
                        ImGui.TableNextColumn();
                        bool manual = !last && _cutOverride.ContainsKey(i);
                        if (last) ImGui.TextDisabled("–");
                        else
                        {
                            int mode = manual ? 2 : _endure.Contains(i) ? 1 : 0;
                            ImGui.SetNextItemWidth(140);
                            if (ImGui.Combo($"##mode{i}", ref mode, "ComboRepeat (23)\0EndureAttack (122)\0Manual\0"))
                            {
                                if (mode == 2) _cutOverride[i] = row.CutFrame; // start from the frame it is cut at now
                                else
                                {
                                    _cutOverride.Remove(i);
                                    if (mode == 1) _endure.Add(i); else _endure.Remove(i);
                                }
                                _previewKey = null;
                            }
                            if (ImGui.IsItemHovered())
                                ImGui.SetTooltip("Where this animation is cut (the next one takes over):\n" +
                                                 "ComboRepeat (23): the next one is a ComboRepeat / ComboFinal / ...: at \"End If AI ComboAttack Queued\".\n" +
                                                 "EndureAttack (122): the next one is a GOAL_COMMON_EndureAttack: at JumpTable 122, the window after this animation's first hit.\n" +
                                                 "Manual: at the frame in Cut at frame (typing a frame there switches to Manual).");
                        }
                        ImGui.TableNextColumn();
                        if (last) ImGui.TextDisabled("to its end");
                        else
                        {
                            float cut = (manual ? _cutOverride[i] : row.CutFrame) * k;
                            ImGui.SetNextItemWidth(100);
                            if (ImGui.InputFloat($"##cut{i}", ref cut, 1, 5, "%.0f"))
                            {
                                _cutOverride[i] = Math.Max(0, (float)Math.Round(cut) / k); // Manual, in TAE frames; clamped to start..clip end when played
                                _previewKey = null;
                            }
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Typing a frame here switches Cut by to Manual.");
                        }
                        ImGui.TableNextColumn();
                        bool typedStart = _startOverride.ContainsKey(i);
                        string why = manual ? (Math.Abs(_cutOverride[i] - row.CutFrame) > 0.01f ? Inv($"manual, clamped to f{row.CutFrame * k:0}") : "manual")
                            : last ? (typedStart ? "" : "plays to its end") : row.Reason;
                        if (typedStart) why = Inv($"starts at f{row.StartFrame * k:0}") + (why.Length > 0 ? "; " + why : "");
                        ImGui.TextColored(row.Warn && !manual ? Theme.Warn : Theme.Dim, why);
                        if (typedStart)
                        {
                            ImGui.SameLine();
                            if (ImGui.SmallButton($"Reset start##startreset{i}")) { _startOverride.Remove(i); _previewKey = null; }
                        }
                    }
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(row.Missing);
                    if (ImGui.SmallButton($"Play##play{i}")) playRow = i;
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play this step in the viewport: its frames from start to cut.");
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"x##remove{i}")) remove = i;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this step.");
                }
            }
            finally { ImGui.EndTable(); ImGui.EndDisabled(); ImGui.PopTextWrapPos(); }

            if (playRow is int pr) PlayStep(preview.Rows[pr]);
            if (change is { } ch) { ids[ch.Row] = ch.Id; ForgetRow(ch.Row); SetSequence(ids); }
            if (remove is int rm)
            {
                ids.RemoveAt(rm);
                RemoveRow(rm);
                SetSequence(ids);
            }
        }

        private void PlayStep(StepRow row)
        {
            float? cut = row.TotalFrames > 0 && row.CutFrame < row.TotalFrames ? row.CutFrame : null;
            _app.Bridge.PlayCombo(new[] { new DsasBridge.ComboRequest(row.AnimId, ComboCut.NoCancel, cut, "cut", StartFrame: row.StartFrame) });
        }

        private void SetSequence(List<int> ids)
        {
            _sequence = string.Join(" ", ids.Select(AnimSlots.IdName));
            _idEdit.Clear();
            _previewKey = null;
        }

        /// <summary>The step at <paramref name="row"/> is another animation now: forget what was typed for it.</summary>
        private void ForgetRow(int row)
        {
            _cutOverride.Remove(row);
            _startOverride.Remove(row);
            _endure.Remove(row);
        }

        /// <summary>The step at <paramref name="row"/> was removed: drop what was typed for it, move the later ones up.</summary>
        private void RemoveRow(int row)
        {
            static Dictionary<int, float> Shift(Dictionary<int, float> d, int r) =>
                d.Where(k => k.Key != r).ToDictionary(k => k.Key > r ? k.Key - 1 : k.Key, k => k.Value);
            var cut = Shift(_cutOverride, row);
            var start = Shift(_startOverride, row);
            var endure = _endure.Where(k => k != row).Select(k => k > row ? k - 1 : k).ToList();
            ClearOverrides();
            foreach (var k in cut) _cutOverride[k.Key] = k.Value;
            foreach (var k in start) _startOverride[k.Key] = k.Value;
            foreach (var k in endure) _endure.Add(k);
        }

        private void ClearOverrides()
        {
            _cutOverride.Clear();
            _startOverride.Clear();
            _endure.Clear();
            _idEdit.Clear();
        }

        private Preview GetPreview(IReadOnlyList<int> ids)
        {
            string key = string.Join(",", ids) + "|" + string.Join(",", _cutOverride.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))
                         + "|e" + string.Join(",", _endure.OrderBy(k => k))
                         + "|s" + string.Join(",", _startOverride.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))
                         + "|" + _app.Bridge.LoadedAnibnd + "|" + _app.Bridge.ApplyEarlyCancels;
            if (_preview != null && _previewKey == key) return _preview;
            _previewKey = key;
            _preview = MakePreview(ids);
            return _preview;
        }

        private Preview MakePreview(IReadOnlyList<int> ids)
        {
            float snap = DSAnimStudio.TaeEditor.TaeExtensionMethods.GetCurrentSnapInterval();
            if (snap <= 0) snap = 1 / 30f;
            var requests = Requests(ids);
            var plans = _app.Bridge.PlayCombo(requests, play: false);
            if (plans == null) return new Preview(Array.Empty<StepRow>(), null, "No character loaded.", snap);
            var rows = new List<StepRow>();
            var steps = new List<SequenceStep>();
            string? error = null;
            for (int i = 0; i < plans.Count; i++)
            {
                var p = plans[i];
                var events = p.Missing ? null : AnimSlotsBridge.TaeEvents(p.AnimId);
                rows.Add(new StepRow(p.AnimId, p.TotalFrames, p.StartFrame, p.EndFrame, p.CutReason, p.Warn, p.Missing || events == null, events?.Count ?? 0,
                    ClipScale(p.AnimId, snap)));
                if (p.Missing || events == null) { error ??= $"{AnimSlots.IdName(p.AnimId)} is not in this anibnd (or has no clip)."; continue; }
                bool last = i == plans.Count - 1;
                steps.Add(new SequenceStep(p.AnimId, p.TotalFrames * snap, last ? null : p.EndFrame * snap, events, p.StartFrame * snap));
            }
            return error != null
                ? new Preview(rows, null, error, snap)
                : new Preview(rows, TaeSequenceMerge.Merge(steps), null, snap);
        }


        /// <summary>Clip frames per TAE frame of animation <paramref name="id"/>'s HKX: 2 for a 60 fps clip, 1 when unknown.</summary>
        private float ClipScale(int id, float snap)
        {
            var data = _app.Bridge.AnimData(id);
            if (data == null || data.FrameDuration <= 0) return 1;
            float k = snap / data.FrameDuration;
            return k is > 0.1f and < 10f ? (float)Math.Round(k, 2) : 1;
        }
        private void Apply(int target, SequenceMergeResult r, byte[]? hkx, IReadOnlyList<int> ids)
        {
            try
            {
                string what = string.Join(" + ", ids.Select(AnimSlots.IdName));
                AnimSlotsBridge.ApplyMergedEvents(target, r.Events, hkx, $"Merge TAE {what} → {AnimSlots.IdName(target)}");
                _status = $"{AnimSlots.IdName(target)}: {r.Events.Count} events from {what}." + (hkx != null ? " Clip added." : "")
                          + " Ctrl+S saves; Ctrl+Shift+Z undoes.";
                _app.Notify(_status);
                _confirmReplace = false;
                if (ids.Contains(target)) { _mergedTarget = target; _mergedSignature = Signature(target); } // keeps the pre-merge preview
                else _previewKey = null;
            }
            catch (Exception ex) { _app.ReportError("Merge sequence TAE", ex); }
        }

        private void BrowseHkx()
        {
            DSAnimStudio.Main.MainThreadLazyDispatch(() =>
            {
                using var dlg = new System.Windows.Forms.OpenFileDialog { Title = "Joined clip (.hkx)", Filter = "Havok animation (*.hkx)|*.hkx|All files (*.*)|*.*" };
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                _hkxPath = dlg.FileName;
                _hkxBytes = null;
                _hkxNote = null;
                try
                {
                    var bytes = File.ReadAllBytes(dlg.FileName);
                    _hkxBytes = _app.PrepareImportedHkx(bytes, out string? note);
                    _hkxNote = $"{bytes.Length / 1024.0:0.#} KB" + (note != null ? ". " + note : "");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _hkxNote = "Could not read the file: " + ex.Message; }
            });
        }

        private static int? SelectedId() => AnimSlotsBridge.Read() is { SelectedId: >= 0 } s ? s.SelectedId : null;

        private static List<int> ParseIds(string text, out string? bad)
        {
            bad = null;
            var ids = new List<int>();
            foreach (var part in text.Split(new[] { ' ', ',', ';', '+', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (ComboScript.TryParseAnimId(part, out int id)) ids.Add(id);
                else { bad = part; break; }
            }
            return ids;
        }

        private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    }
}
