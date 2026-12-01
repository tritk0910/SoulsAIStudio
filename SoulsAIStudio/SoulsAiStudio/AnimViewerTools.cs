// Features follow Smithbox 3.0.0 (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox
// contributors, GPLv3): Editors/Animation Editor/Tools/AnimationTransitionTool.cs (transition preview, jump measure),
// GUI/AnimationSkeletonOverlay.cs + Tools/AnimationConfigurationTool.cs (onion skin, bone trail, selected bone, compare
// skeleton, mesh opacity). Re-implemented on DS Anim Studio's playback and decoder.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Anim.Viewer;
using SoulsAssetPipeline.Animation;
using Color = Microsoft.Xna.Framework.Color;
using XMatrix = Microsoft.Xna.Framework.Matrix;
using XVector3 = Microsoft.Xna.Framework.Vector3;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Animation Viewer" window: transition preview (the end of another clip crossfading into the selected one, played
    /// with DSAS's combo playback, plus the per-bone jump between the two), and skeleton overlays drawn over the viewport
    /// (onion skin, bone trail, selected bone axes, compare-with skeleton) and the mesh opacity. Preview only: nothing is
    /// written. Overlays are drawn from <see cref="DrawOverlays"/> (DBG.DrawPrimitives hook).
    /// </summary>
    public sealed class AnimViewerTools
    {
        public const string WindowName = "Animation Viewer##sas_animviewer";

        private readonly SasApp _app;
        public bool IsOpen;

        // transition
        private string _leadIn = "";
        private int _leadInFrames = 15;
        private int _crossfade = -1; // frames; -1 = the selected anim's TAE blend
        private string? _transitionInfo;
        private List<BoneJump>? _jumps;
        private string _jumpKey = "";
        private long? _lastSelected, _previousSelected;

        // overlays
        private bool _overlay;
        private bool _onion;
        private int _onionBefore = 2, _onionAfter = 2, _onionStep = 5;
        private bool _followRootMotion = true;
        private bool _trail;
        private bool _boneAxes;
        private int _bone = -1;
        private string _boneFilter = "";
        private bool _compare;
        private string _compareAnim = "";
        private bool _compareNormalized;
        private float _opacity = 1;

        // bone trail cache: positions in clip space (pose × root motion at that frame)
        private HavokAnimationData? _trailData;
        private int _trailBone = -1;
        private XVector3[]? _trailPoints;

        public AnimViewerTools(SasApp app) => _app = app;

        public void Open()
        {
            IsOpen = true;
            ImGui.SetWindowFocus(WindowName);
        }

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            TrackSelection();
            if (!IsOpen) return false;
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0.5f, 0.5f));
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(520, 600), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (_app.Bridge.ViewerModel() is not { } v) { ImGui.TextDisabled("Load a character first."); return focused; }
                if (ImGui.CollapsingHeader("Transition preview", ImGuiTreeNodeFlags.DefaultOpen)) Transition(v.Proj);
                if (ImGui.CollapsingHeader("Skeleton overlay", ImGuiTreeNodeFlags.DefaultOpen)) Overlay(v.Model);
            }
            catch (Exception ex) { _app.ReportError("Animation Viewer", ex); }
            finally { ImGui.End(); }
            return focused;
        }

        /// <summary>The anim selected before the current one: the default lead-in.</summary>
        private void TrackSelection()
        {
            var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            var proj = screen?.Proj;
            if (screen?.SelectedAnim is not { } anim || proj == null) return;
            long id = anim.SplitID.GetFullID(proj);
            if (id == _lastSelected) return;
            _previousSelected = _lastSelected;
            _lastSelected = id;
        }

        private static long? ParseAnim(string text)
        {
            string s = text.Trim().TrimStart('a', 'A');
            if (s.Length == 0) return null;
            int us = s.IndexOf('_');
            if (us >= 0)
                return long.TryParse(s[..us], NumberStyles.Integer, CultureInfo.InvariantCulture, out long c)
                       && long.TryParse(s[(us + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long sub) ? c * 1_000_000 + sub : null;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? id : null;
        }

        private static string Name(long id) => AnimationChecks.FormatId(id);

        // ---------- transition ----------

        private void Transition(DSAProj proj)
        {
            if (_lastSelected is not long target) { ImGui.TextDisabled("Select the animation to transition into."); return; }
            if (_leadIn.Length == 0 && _previousSelected is long prev) _leadIn = Name(prev);
            ImGui.TextWrapped($"Plays the end of a lead-in clip, then crossfades into {Name(target)} as the game blends one clip into the next, " +
                              "so a pop at its start shows before it is seen in game.");
            ImGui.SetNextItemWidth(140);
            ImGui.InputTextWithHint("Lead-in##sas_tr_lead", "a000_003001 or 3001", ref _leadIn, 24);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Defaults to the animation selected before this one.");
            ImGui.SetNextItemWidth(140);
            ImGui.SliderInt("Lead-in frames##sas_tr_frames", ref _leadInFrames, 1, 90);
            ImGui.SetNextItemWidth(140);
            ImGui.SliderInt("Crossfade frames##sas_tr_cf", ref _crossfade, -1, 30, _crossfade < 0 ? "TAE blend" : "%d");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("-1: the selected animation's own Blend event (what the game uses). 0: hard cut.");

            long? lead = ParseAnim(_leadIn);
            var leadData = lead is long l ? _app.Bridge.AnimData(l) : null;
            var targetData = _app.Bridge.AnimData(target);
            if (lead == null || leadData == null) { ImGui.TextColored(Theme.Warn, "Lead-in: no clip with that ID in this character."); return; }
            if (targetData == null) { ImGui.TextColored(Theme.Warn, $"{Name(target)} has no clip."); return; }

            if (ImGui.Button("▶ Play transition")) Play(proj, lead.Value, leadData, target);
            if (_transitionInfo != null) { ImGui.SameLine(); ImGui.TextDisabled(_transitionInfo); }

            Jumps(lead.Value, leadData, target, targetData);
        }

        private void Play(DSAProj proj, long lead, HavokAnimationData leadData, long target)
        {
            var interactor = zzz_DocumentManager.CurrentDocument?.EditorScreen?.Graph?.ViewportInteractor;
            var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            if (interactor == null || screen == null) return;
            float snap = DSAnimStudio.TaeEditor.TaeExtensionMethods.GetCurrentSnapInterval();
            if (snap <= 0) snap = 1 / 30f;
            float leadTotal = Math.Max(1, (float)Math.Round(leadData.Duration / snap));
            float start = Math.Max(0, leadTotal - _leadInFrames);
            var targetData = _app.Bridge.AnimData(target);
            float targetTotal = targetData == null ? 1 : Math.Max(1, (float)Math.Round(targetData.Duration / snap));
            var entries = new List<NewCombo.Entry>
            {
                new() { AnimationID = SplitAnimID.FromFullID(proj, lead), StartFrame = start, EndFrame = leadTotal, BlendDuration = -1, IsLoop = false },
                new() { AnimationID = SplitAnimID.FromFullID(proj, target), StartFrame = 0, EndFrame = targetTotal, BlendDuration = _crossfade, IsLoop = false },
            };
            if (screen.PlaybackCursor != null) screen.PlaybackCursor.IsPlaying = false;
            interactor.RequestCombo(entries);
            _transitionInfo = $"lead-in {Name(lead)} f{start:0}–{leadTotal:0} → {Name(target)} ({(_crossfade < 0 ? "TAE blend" : $"{_crossfade} f crossfade")})";
        }

        private void Jumps(long lead, HavokAnimationData leadData, long target, HavokAnimationData targetData)
        {
            if (_app.Bridge.SkeletonBones() is not { } sk) return;
            string key = $"{lead}|{target}|{leadData.GetHashCode()}|{targetData.GetHashCode()}";
            if (key != _jumpKey)
            {
                _jumpKey = key;
                var from = DsasBridge.SamplePose(leadData, sk.Parents.Length, leadData.FrameCount - 1);
                var to = DsasBridge.SamplePose(targetData, sk.Parents.Length, 0);
                _jumps = PoseMath.Jump(sk.Parents, sk.Names, from, to);
            }
            if (_jumps == null || _jumps.Count == 0) return;
            var worst = _jumps[0];
            float maxAngle = _jumps.Max(j => j.Angle);
            ImGui.Text($"Jump from {Name(lead)}'s last frame to {Name(target)}'s first: up to {worst.Distance * 100:0.#} cm, {maxAngle:0}°");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Without a crossfade the pose snaps by this much. Model space, so a turned root counts for every bone below it.");
            if (!ImGui.BeginTable("##sas_tr_jumps", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV,
                    new System.Numerics.Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 9))) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Bone", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Moves", ImGuiTableColumnFlags.WidthFixed, 80);
                ImGui.TableSetupColumn("Turns", ImGuiTableColumnFlags.WidthFixed, 60);
                ImGui.TableHeadersRow();
                foreach (var j in _jumps.Take(40))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{j.Name}##sas_trj{j.Bone}", j.Bone == _bone, ImGuiSelectableFlags.SpanAllColumns)) { _bone = j.Bone; _boneAxes = true; _overlay = true; }
                    ImGui.TableNextColumn(); ImGui.Text($"{j.Distance * 100:0.0} cm");
                    ImGui.TableNextColumn(); ImGui.Text($"{j.Angle:0.0}°");
                }
            }
            finally { ImGui.EndTable(); }
        }

        // ---------- overlays ----------

        private void Overlay(Model model)
        {
            ImGui.Checkbox("Draw overlays##sas_ov_on", ref _overlay);
            ImGui.BeginDisabled(!_overlay);
            ImGui.Checkbox("Onion skin##sas_ov_onion", ref _onion);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Ghost skeletons of earlier (blue) and later (orange) frames of the playing clip.");
            if (_onion)
            {
                ImGui.Indent();
                ImGui.SetNextItemWidth(100); ImGui.SliderInt("before##sas_ov_b", ref _onionBefore, 0, 8);
                ImGui.SameLine(); ImGui.SetNextItemWidth(100); ImGui.SliderInt("after##sas_ov_a", ref _onionAfter, 0, 8);
                ImGui.SetNextItemWidth(100); ImGui.SliderInt("every N frames##sas_ov_s", ref _onionStep, 1, 30);
                ImGui.Unindent();
            }
            ImGui.Checkbox("Ghosts follow root motion##sas_ov_rm", ref _followRootMotion);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: ghosts stand where the character stands now.");

            BonePicker();
            ImGui.Checkbox("Selected bone axes##sas_ov_axes", ref _boneAxes);
            ImGui.SameLine();
            ImGui.Checkbox("Bone trail##sas_ov_trail", ref _trail);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Path of the selected bone over the whole clip.");

            ImGui.Checkbox("Compare with##sas_ov_cmp", ref _compare);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120);
            ImGui.InputTextWithHint("##sas_ov_cmpanim", "a000_003001", ref _compareAnim, 24);
            ImGui.SameLine();
            ImGui.Checkbox("same % of clip##sas_ov_norm", ref _compareNormalized);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: the other clip at the same time. On: at the same share of its length.");
            if (_compare && (ParseAnim(_compareAnim) is not long cid || _app.Bridge.AnimData(cid) == null))
                ImGui.TextColored(Theme.Warn, "Compare: no clip with that ID.");
            ImGui.EndDisabled();

            ImGui.SetNextItemWidth(160);
            _opacity = model.Opacity;
            if (ImGui.SliderFloat("Mesh opacity##sas_ov_op", ref _opacity, 0, 1)) model.Opacity = _opacity;
        }

        private void BonePicker()
        {
            if (_app.Bridge.SkeletonBones() is not { } sk) return;
            string current = _bone >= 0 && _bone < sk.Names.Length ? sk.Names[_bone] : "(none)";
            ImGui.SetNextItemWidth(220);
            if (!ImGui.BeginCombo("Bone##sas_ov_bone", current)) return;
            try
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##sas_ov_bonefilter", "filter", ref _boneFilter, 32);
                for (int i = 0; i < sk.Names.Length; i++)
                {
                    if (_boneFilter.Length > 0 && !sk.Names[i].Contains(_boneFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ImGui.Selectable($"{sk.Names[i]}##sas_bone{i}", i == _bone)) _bone = i;
                }
            }
            finally { ImGui.EndCombo(); }
        }

        /// <summary>Viewport overlays; called from DSAS's primitive pass (UI thread, every frame).</summary>
        public void DrawOverlays()
        {
            if (!_overlay) return;
            if (_app.Bridge.ViewerModel() is not { } v || _app.Bridge.SkeletonBones() is not { } sk) return;
            if (_app.Bridge.CurrentAnimData() is not { } cur) return;
            var data = cur.Data;
            float fd = data.FrameDuration > 0 ? data.FrameDuration : 1 / 30f;
            float frame = cur.Time / fd;
            int n = sk.Parents.Length;

            if (_onion && _onionStep > 0)
            {
                for (int k = 1; k <= _onionBefore; k++) Ghost(v.Model, data, sk.Parents, frame - k * _onionStep, cur.Time, new Color(90, 150, 255, 200 - k * 18));
                for (int k = 1; k <= _onionAfter; k++) Ghost(v.Model, data, sk.Parents, frame + k * _onionStep, cur.Time, new Color(255, 150, 60, 200 - k * 18));
            }

            if (_compare && ParseAnim(_compareAnim) is long cid && _app.Bridge.AnimData(cid) is { } other)
            {
                float otherFrame = _compareNormalized && data.Duration > 0
                    ? cur.Time / data.Duration * other.Duration / Math.Max(other.FrameDuration, 1e-4f)
                    : cur.Time / Math.Max(other.FrameDuration, 1e-4f);
                var pose = DsasBridge.SamplePose(other, n, otherFrame);
                DrawPose(PoseMath.ModelSpace(sk.Parents, pose), sk.Parents, v.Model.CurrentTransform.WorldMatrix, new Color(200, 80, 255, 230));
            }

            if (_bone >= 0 && _bone < n)
            {
                var bones = v.Container.Skeleton.Bones;
                if (_boneAxes && _bone < bones.Count)
                {
                    var m = bones[_bone].FKMatrix * v.Model.CurrentTransform.WorldMatrix;
                    var o = m.Translation;
                    const float len = 0.15f;
                    ImGuiDebugDrawer.DrawLine3D(o, XVector3.Transform(XVector3.UnitX * len, m), Color.Red, thickness: 2);
                    ImGuiDebugDrawer.DrawLine3D(o, XVector3.Transform(XVector3.UnitY * len, m), Color.Lime, thickness: 2);
                    ImGuiDebugDrawer.DrawLine3D(o, XVector3.Transform(XVector3.UnitZ * len, m), Color.DeepSkyBlue, thickness: 2);
                }
                if (_trail) Trail(v.Model, data, sk.Parents, cur.Time);
            }
        }

        private void Ghost(Model model, HavokAnimationData data, short[] parents, float frame, float currentTime, Color color)
        {
            if (frame < 0 || frame > data.FrameCount - 1) return;
            var pose = DsasBridge.SamplePose(data, parents.Length, frame);
            var world = DsasBridge.GhostWorld(model, data, frame * data.FrameDuration, currentTime, _followRootMotion);
            DrawPose(PoseMath.ModelSpace(parents, pose), parents, world, color);
        }

        private static void DrawPose(System.Numerics.Matrix4x4[] fk, short[] parents, XMatrix world, Color color)
        {
            for (int i = 0; i < fk.Length; i++)
            {
                int p = parents[i];
                if (p < 0 || p >= fk.Length) continue;
                var a = XVector3.Transform(fk[i].Translation.ToXna(), world);
                var b = XVector3.Transform(fk[p].Translation.ToXna(), world);
                ImGuiDebugDrawer.DrawLine3D(a, b, color);
            }
        }

        /// <summary>The selected bone's path over the clip, cached per clip and bone, drawn relative to where the character is now.</summary>
        private void Trail(Model model, HavokAnimationData data, short[] parents, float currentTime)
        {
            if (!ReferenceEquals(data, _trailData) || _trailBone != _bone || _trailPoints == null)
            {
                _trailData = data;
                _trailBone = _bone;
                var points = new List<XVector3>();
                for (int f = 0; f < data.FrameCount; f++)
                {
                    var fk = PoseMath.ModelSpace(parents, DsasBridge.SamplePose(data, parents.Length, f));
                    points.Add(XVector3.Transform(fk[_bone].Translation.ToXna(), DsasBridge.RootMotionAt(data, f * data.FrameDuration)));
                }
                _trailPoints = points.ToArray();
            }
            var origin = model.OriginOffsetMatrix;
            var toWorld = _followRootMotion
                ? origin * XMatrix.Invert(DsasBridge.RootMotionAt(data, currentTime)) * XMatrix.Invert(origin) * model.CurrentTransform.WorldMatrix
                : model.CurrentTransform.WorldMatrix;
            if (!_followRootMotion)
            {
                // Without root motion: the bone's model-space path only.
                for (int f = 1; f < _trailPoints.Length; f++)
                {
                    var a = XVector3.Transform(_trailPoints[f - 1], XMatrix.Invert(DsasBridge.RootMotionAt(data, (f - 1) * data.FrameDuration)));
                    var b = XVector3.Transform(_trailPoints[f], XMatrix.Invert(DsasBridge.RootMotionAt(data, f * data.FrameDuration)));
                    ImGuiDebugDrawer.DrawLine3D(XVector3.Transform(a, toWorld), XVector3.Transform(b, toWorld), Color.Yellow);
                }
                return;
            }
            for (int f = 1; f < _trailPoints.Length; f++)
                ImGuiDebugDrawer.DrawLine3D(XVector3.Transform(_trailPoints[f - 1], toWorld), XVector3.Transform(_trailPoints[f], toWorld), Color.Yellow);
        }
    }
}
