#nullable enable
// Whole-clip time and direction edits: the Trim, Retime (speed / frame count), Reverse and Mirror sections of Smithbox
// 3.0.0's Animation Editor clip view (src/Smithbox.Program/Editors/Animation Editor/GUI/AnimationClipView.cs;
// https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md).
// The clip operations are Smithbox's (Core/Anim/Editing); the window, the TAE retime in the same undo step and the
// reversed event times are ours.
using System;
using System.Collections.Generic;
using System.Linq;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tae;
using TAE = SoulsAssetPipeline.Animation.TAE;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Clip Tools" window: trims, speeds up / slows down, reverses or mirrors the HKX the selected animation plays, and moves
    /// its TAE events with it. Each apply is one DSAS undo step (HKX and events together); nothing is written to disk until
    /// Ctrl+S (mod folder only, backup first).
    /// </summary>
    public sealed class ClipToolsPanel
    {
        public const string WindowName = "Clip Tools##sas_cliptools";

        private static readonly System.Numerics.Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);

        private readonly SasApp _app;
        public bool IsOpen;

        // the clip being edited, read once per HKX file version
        private int _hkxId = -1;
        private byte[]? _hkxBytes;
        private EditableClip? _clip;
        private string? _readError;
        private float _largestStep;
        private IReadOnlyList<string> _unpaired = Array.Empty<string>();

        // fields (reset when the clip changes)
        private int _trimFirst, _trimLast;
        private float _speed = 1;
        private int _frameCount;
        private bool _retimeEvents = true;
        private bool _retimeShared;
        private bool _reverseEvents;

        /// <summary>Clip edits made in this window, newest last, for "Undo last clip edit".</summary>
        private readonly List<(string Description, AnimSlotsBridge.SwapHandle Handle)> _history = new();

        public ClipToolsPanel(SasApp app) => _app = app;

        public void Open()
        {
            IsOpen = true;
            ImGui.SetWindowFocus(WindowName);
        }

        private static DSAnimStudio.TaeEditor.TaeEditorScreen? Screen => zzz_DocumentManager.CurrentDocument?.EditorScreen;

        // ---------- data ----------

        private void UpdateClip(int hkxId)
        {
            byte[]? bytes = hkxId >= 0 ? AnimSlotsBridge.CurrentHkx(hkxId) : null;
            if (hkxId == _hkxId && ReferenceEquals(bytes, _hkxBytes)) return;
            _hkxId = hkxId;
            _hkxBytes = bytes;
            _clip = null;
            _readError = null;
            _unpaired = Array.Empty<string>();
            if (bytes == null) return;
            try
            {
                _clip = AnimEditBridge.ReadClip(hkxId)?.Baked();
                if (_clip == null) { _readError = "This HKX has no animation this app can read."; return; }
                _largestStep = EditableClipOperations.LargestRotationStep(_clip);
                if (_clip.BlendMode == HavokBlendMode.Normal && AnimEditBridge.Source() is { } src)
                    _unpaired = EditableClipOperations.MirrorUnpairedBones(_clip, src.Skeleton);
            }
            catch (Exception ex) { _readError = ex.GetBaseException().Message; return; }
            _trimFirst = 0;
            _trimLast = _clip.FrameCount - 1;
            _frameCount = _clip.FrameCount;
            _speed = 1;
        }

        private (object? Sel, int Hkx, DateTime At, List<DSAProj.Animation> List) _shared;

        /// <summary>Other entries (owning their events) that play HKX <see cref="_hkxId"/>; rebuilt every 2 s or on a new selection.</summary>
        private List<DSAProj.Animation> Shared(DSAProj proj, DSAProj.Animation selected)
        {
            if (ReferenceEquals(_shared.Sel, selected) && _shared.Hkx == _hkxId && (DateTime.UtcNow - _shared.At).TotalSeconds < 2) return _shared.List;
            var list = new List<DSAProj.Animation>();
            foreach (var cat in proj.SAFE_GetAllAnimCategories())
                foreach (var a in cat.SAFE_GetAnimations())
                    if (!a.IS_DUMMY_ANIM && !ReferenceEquals(a, selected) && OwnsEvents(a)
                        && a.GetHkxID(proj) is { IsValid: true } h && h.GetFullID(proj) == _hkxId)
                        list.Add(a);
            _shared = (selected, _hkxId, DateTime.UtcNow, list);
            return list;
        }

        /// <summary>TAE entries whose events follow the clip: the selected one, plus (optionally) every other entry playing the same HKX.</summary>
        private List<DSAProj.Animation> EventTargets(DSAProj proj, DSAProj.Animation selected, bool shared)
        {
            var list = new List<DSAProj.Animation>();
            if (OwnsEvents(selected)) list.Add(selected);
            if (shared) list.AddRange(Shared(proj, selected));
            return list;
        }

        /// <summary>An ImportOtherAnim entry plays another entry's events: they belong to that one.</summary>
        private static bool OwnsEvents(DSAProj.Animation a) => a.SAFE_GetHeaderClone() is not TAE.Animation.AnimFileHeader.ImportOtherAnim;

        private int SharedCount(DSAProj proj, DSAProj.Animation selected) => Shared(proj, selected).Count;

        private static List<TaeTiming> Timings(DSAProj.Animation a) => a.SAFE_GetActions().Select(x => new TaeTiming(x.StartTime, x.EndTime)).ToList();

        // ---------- window ----------

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            if (!IsOpen) return false;
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(430, 560), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                Body();
            }
            catch (Exception ex) { _app.ReportError("Clip Tools", ex); }
            finally { ImGui.End(); }
            return focused;
        }

        private void Body()
        {
            var screen = Screen;
            if (screen is not { IsFileOpen: true } || screen.Proj is not { } proj) { ImGui.TextDisabled("Load a character first."); return; }
            if (screen.SelectedAnim is not { IS_DUMMY_ANIM: false } selected) { ImGui.TextDisabled("Select an animation."); return; }
            if (AnimEditBridge.WhyUnavailable(_app) is { } why) { ImGui.TextWrapped(why); return; }

            int hkxId = AnimEditBridge.PlayedHkxId();
            UpdateClip(hkxId);
            int selectedId = selected.SplitID.GetFullID(proj);
            ImGui.Text(selected.SplitID.GetFormattedIDString(proj));
            if (hkxId != selectedId && hkxId >= 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Warn, $"plays {AnimSlots.IdName(hkxId)}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("This entry plays another entry's HKX. Editing changes that HKX file, so every entry that plays it changes too.");
            }
            if (_hkxBytes == null) { ImGui.TextDisabled("This animation has no HKX file in this anibnd."); return; }
            if (_clip is not { } clip) { ImGui.TextColored(Warn, _readError ?? "Can't read this clip."); return; }
            ImGui.TextDisabled($"{clip.FrameCount} frames, {clip.Duration:0.00} s" + (clip.RootMotion != null ? ", root motion" : "") +
                               (clip.BlendMode != HavokBlendMode.Normal ? ", additive" : ""));

            ImGui.Separator();
            EventOptions(proj, selected);
            ImGui.Separator();
            Trim(proj, selected, clip);
            ImGui.Spacing(); ImGui.Separator();
            Speed(proj, selected, clip);
            ImGui.Spacing(); ImGui.Separator();
            ReverseMirror(proj, selected, clip);
            ImGui.Spacing(); ImGui.Separator();
            UndoSection();
        }

        private void EventOptions(DSAProj proj, DSAProj.Animation selected)
        {
            ImGui.Checkbox("Move TAE events with the clip", ref _retimeEvents);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Trim and Speed move the events to the same moment of the motion, rounded to whole frames.\n" +
                                 "Events that would end before the first frame or start after the last one are removed.");
            if (!OwnsEvents(selected)) ImGui.TextDisabled("This entry imports another entry's events: they are left alone.");
            int shared = SharedCount(proj, selected);
            if (shared > 0)
            {
                ImGui.BeginDisabled(!_retimeEvents);
                ImGui.Checkbox($"Also the {shared} other entr{(shared == 1 ? "y" : "ies")} playing this HKX", ref _retimeShared);
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Entries with an Override HKX pointing at this file play the same clip; their events can follow it too.");
            }
        }

        // ---------- trim ----------

        private void Trim(DSAProj proj, DSAProj.Animation selected, EditableClip clip)
        {
            ImGui.Text("Trim");
            ImGui.SameLine();
            ImGui.TextDisabled("keep a range of frames");
            int last = clip.FrameCount - 1;
            ImGui.SetNextItemWidth(110);
            ImGui.InputInt("First##sas_ct_first", ref _trimFirst);
            ImGui.SameLine();
            if (ImGui.SmallButton("Playhead##sas_ct_pf")) _trimFirst = PlayheadFrame(clip);
            ImGui.SetNextItemWidth(110);
            ImGui.InputInt("Last##sas_ct_last", ref _trimLast);
            ImGui.SameLine();
            if (ImGui.SmallButton("Playhead##sas_ct_pl")) _trimLast = PlayheadFrame(clip);
            _trimFirst = Math.Clamp(_trimFirst, 0, last);
            _trimLast = Math.Clamp(_trimLast, 0, last);

            bool valid = _trimLast - _trimFirst >= 1;
            bool changed = valid && !(_trimFirst == 0 && _trimLast == last);
            if (!valid) ImGui.TextColored(Warn, "Keep at least two frames.");
            var (first, lastKept) = (_trimFirst, _trimLast);
            var map = TimeMap.Affine(1, -first * clip.FrameDuration);
            float newDuration = (lastKept - first) * clip.FrameDuration;
            if (changed) EventPreview(proj, selected, ts => TaeRetime.Plan(ts, map, newDuration, clip.FrameDuration));
            ImGui.BeginDisabled(!changed);
            if (ImGui.Button($"Trim to frames {first}–{lastKept}##sas_ct_trim", new System.Numerics.Vector2(-1, 0)))
                Apply(proj, selected, $"Trim {AnimSlots.IdName(_hkxId)} to frames {first}–{lastKept}",
                    () => EditableClipOperations.Trim(clip, first, lastKept),
                    _retimeEvents ? ts => TaeRetime.Plan(ts, map, newDuration, clip.FrameDuration) : null);
            ImGui.EndDisabled();
        }

        private static int PlayheadFrame(EditableClip clip)
        {
            var anim = Screen?.Graph?.ViewportInteractor?.CurrentModel?.AnimContainer?.CurrentAnimation;
            return anim == null ? 0 : Math.Clamp((int)MathF.Round(anim.CurrentTime / clip.FrameDuration), 0, clip.FrameCount - 1);
        }

        // ---------- speed ----------

        private void Speed(DSAProj proj, DSAProj.Animation selected, EditableClip clip)
        {
            ImGui.Text("Speed");
            ImGui.SameLine();
            ImGui.TextDisabled("play the whole clip faster or slower");
            int span = Math.Max(clip.FrameCount - 1, 1);
            ImGui.SetNextItemWidth(140);
            if (ImGui.InputFloat("Speed##sas_ct_speed", ref _speed, 0.1f, 0.5f, "%.2f"))
            {
                _speed = Math.Clamp(_speed, 0.05f, 20f);
                _frameCount = Math.Max((int)MathF.Round(span / _speed) + 1, 2);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("2 = twice as fast (half the frames), 0.5 = half as fast. The frame rate stays 30 fps.");
            ImGui.SetNextItemWidth(140);
            if (ImGui.InputInt("Frames##sas_ct_frames", ref _frameCount))
            {
                _frameCount = Math.Clamp(_frameCount, 2, 100000);
                _speed = (float)span / (_frameCount - 1);
            }
            float speed = (float)span / Math.Max(_frameCount - 1, 1);
            if (_largestStep * speed > 180)
                ImGui.TextColored(Warn, $"A bone turns {_largestStep:0}° in one frame; at this speed that is {_largestStep * speed:0}°, past 180°: it would spin the short way round (backwards).");

            bool changed = _frameCount != clip.FrameCount;
            int count = _frameCount;
            float newDuration = (count - 1) * clip.FrameDuration;
            var map = TimeMap.Affine(clip.Duration > 0 ? newDuration / clip.Duration : 1, 0);
            if (changed) EventPreview(proj, selected, ts => TaeRetime.Plan(ts, map, newDuration, clip.FrameDuration));
            ImGui.BeginDisabled(!changed);
            if (ImGui.Button($"Retime to {count} frames (speed {speed:0.##})##sas_ct_speedgo", new System.Numerics.Vector2(-1, 0)))
                Apply(proj, selected, $"Retime {AnimSlots.IdName(_hkxId)} to {count} frames (speed {speed:0.##})",
                    () => EditableClipOperations.Retime(clip, count),
                    _retimeEvents ? ts => TaeRetime.Plan(ts, map, newDuration, clip.FrameDuration) : null);
            ImGui.EndDisabled();
        }

        // ---------- reverse / mirror ----------

        private void ReverseMirror(DSAProj proj, DSAProj.Animation selected, EditableClip clip)
        {
            ImGui.Text("Direction");
            ImGui.BeginDisabled(!_retimeEvents);
            ImGui.Checkbox("Reverse: flip event times too", ref _reverseEvents);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Off: events keep their times (a Blend or cancel window at the start stays at the start).\n" +
                                 "On: an event from s to e moves to (end − e) to (end − s), on the same frames of the motion (hitboxes follow the swing).");
            float duration = clip.Duration;
            if (_retimeEvents && _reverseEvents) EventPreview(proj, selected, ts => TaeRetime.PlanReverse(ts, duration, clip.FrameDuration));
            if (ImGui.Button("Reverse##sas_ct_rev", new System.Numerics.Vector2(-1, 0)))
                Apply(proj, selected, $"Reverse {AnimSlots.IdName(_hkxId)}", () => EditableClipOperations.Reverse(clip),
                    _retimeEvents && _reverseEvents ? ts => TaeRetime.PlanReverse(ts, duration, clip.FrameDuration) : null);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Plays the clip backwards; the root walks its path back from where the clip ended.");

            bool additive = clip.BlendMode != HavokBlendMode.Normal;
            ImGui.BeginDisabled(additive);
            if (ImGui.Button("Mirror left / right##sas_ct_mirror", new System.Numerics.Vector2(-1, 0)) && AnimEditBridge.Source() is { } src)
                Apply(proj, selected, $"Mirror {AnimSlots.IdName(_hkxId)}", () => EditableClipOperations.Mirror(clip, src.Skeleton), null);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(additive ? "An additive clip can't be mirrored."
                    : "Each L_/R_ bone takes its pair's motion, mirrored; the root turns the other way.\n" +
                      "TAE events are left as they are: attacks still use the same dummy polys (weapon / hand), so check the hitboxes.");
            if (_unpaired.Count > 0)
            {
                ImGui.TextColored(Warn, $"{_unpaired.Count} bone(s) move but their mirror bone has no track: they lose their motion.");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", _unpaired.Take(40)));
            }
        }

        // ---------- apply ----------

        private void EventPreview(DSAProj proj, DSAProj.Animation selected, Func<List<TaeTiming>, TaeRetimePlan> plan)
        {
            if (!_retimeEvents) return;
            int moved = 0, removed = 0;
            foreach (var a in EventTargets(proj, selected, _retimeShared))
            {
                var p = plan(Timings(a));
                moved += p.Moved;
                removed += p.Removed;
            }
            if (moved == 0 && removed == 0) { ImGui.TextDisabled("No TAE event moves."); return; }
            ImGui.TextDisabled($"TAE: {moved} event(s) move");
            if (removed > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Warn, $"{removed} removed (outside the new clip)");
            }
        }

        private void Apply(DSAProj proj, DSAProj.Animation selected, string description, Func<EditableClip> operation,
            Func<List<TaeTiming>, TaeRetimePlan>? plan)
        {
            EditableClip result;
            try { result = operation(); }
            catch (Exception ex) { _app.ReportError(description, ex); return; }

            // Plans by entry id, made now; applied inside the undo step to the entries found again by id there
            var plans = new List<(int Id, int EventCount, TaeRetimePlan Plan)>();
            if (plan != null)
                foreach (var a in EventTargets(proj, selected, _retimeShared))
                {
                    var timings = Timings(a);
                    var p = plan(timings);
                    if (!p.IsEmpty) plans.Add((a.SplitID.GetFullID(proj), timings.Count, p));
                }

            int moved = plans.Sum(p => p.Plan.Moved), removed = plans.Sum(p => p.Plan.Removed);
            int selectedId = selected.SplitID.GetFullID(proj);
            try
            {
                var r = AnimEditBridge.ApplyClip(_app, _hkxId, result, out var handle, description: description,
                    taeEdit: plans.Count == 0 ? null : p => RetimeEntries(p, plans), selectAfter: selectedId);
                _history.Add((description, handle));
                string events = plan == null ? "" : moved + removed == 0 ? " No TAE event moved." :
                    $" TAE: {moved} event(s) moved" + (removed > 0 ? $", {removed} removed" : "") + ".";
                _app.Notify($"{description}: {result.FrameCount} frames ({r.Format}).{events} Undo: \"Undo last clip edit\" in Clip Tools.");
            }
            catch (Exception ex) { _app.ReportError(description, ex); }
            _hkxBytes = null; // read the new clip next frame
        }

        private void UndoSection()
        {
            // drop edits that can never be undone alone any more (undone already, file reloaded)
            _history.RemoveAll(h => AnimSlotsBridge.WhyCantUndo(h.Handle) is { } w && (w.StartsWith("It is no longer") || w.StartsWith("The character")));
            if (_history.Count == 0)
            {
                ImGui.TextDisabled("Each apply is one undo step (HKX and events together). Ctrl+S saves the anibnd.");
                return;
            }
            var (description, handle) = _history[^1];
            string? why = AnimSlotsBridge.WhyCantUndo(handle);
            ImGui.BeginDisabled(why != null);
            if (ImGui.Button($"Undo last clip edit: {description}##sas_ct_undo", new System.Numerics.Vector2(-1, 0)))
            {
                try { AnimSlotsBridge.Undo(handle); _history.RemoveAt(_history.Count - 1); _hkxBytes = null; _app.Notify($"Undid: {description}"); }
                catch (Exception ex) { _app.ReportError("Undo clip edit", ex); }
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(why ?? "Puts the HKX and the TAE events back as they were before this edit.");
            if (why != null) ImGui.TextWrapped(why);
            ImGui.TextDisabled("Ctrl+Z alone undoes TAE edits, not clip edits: clip edits are [Global] actions (Ctrl+Shift+Z).");
        }

        private static void RetimeEntries(DSAProj proj, List<(int Id, int EventCount, TaeRetimePlan Plan)> plans)
        {
            foreach (var (id, count, plan) in plans)
            {
                var anim = proj.SAFE_GetAllAnimCategories().SelectMany(c => c.SAFE_GetAnimations())
                    .FirstOrDefault(a => !a.IS_DUMMY_ANIM && a.SplitID.GetFullID(proj) == id);
                if (anim == null) continue;
                var actions = anim.SAFE_GetActions();
                if (actions.Count != count) continue; // changed since the plan (shouldn't happen inside one step)
                for (int i = 0; i < actions.Count; i++)
                {
                    if (plan.NewTimes[i] is { } t) { actions[i].StartTime = t.Start; actions[i].EndTime = t.End; }
                    else anim.SAFE_RemoveAction(actions[i]);
                }
                anim.SAFE_SetIsModified(true);
            }
        }
    }
}
