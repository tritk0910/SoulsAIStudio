#nullable enable
// Root motion readout and viewport path: the viewing side of Smithbox 3.0.0's Root Motion tool and Configuration →
// Show Root Path (src/Smithbox.Program/Editors/Animation Editor/Tools/AnimationRootMotionTool.cs,
// AnimationConfigurationTool.cs, GUI/AnimationSkeletonOverlay.cs; https://github.com/vawser/Smithbox,
// Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md). Travel (moving the model along
// the path) is DS Anim Studio's own playback, so it is not re-implemented. The AI link (Lua success distances, rings) is ours.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Combo;
using SoulsAiStudio.Core.Lua.Analysis;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;
using XColor = Microsoft.Xna.Framework.Color;
using XVector3 = Microsoft.Xna.Framework.Vector3;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Root Motion" window: how far the playing clip moves the character (ground, forward, up/down, turn, speed, path), the
    /// travel up to each hitbox window / bullet / ComboAttack Queued cut, and the success distances the open Lua scripts pass
    /// with this anim to <c>AddSubGoal</c> (CLAUDE.md P1 #10). While the window is open the viewport shows the root path
    /// (markers at those frames) and rings around the clip's start: the Lua distances and the lunge up to the first hitbox.
    /// Read only.
    /// </summary>
    public sealed class RootMotionPanel
    {
        public const string WindowName = "Root Motion##sas_rootmotion";

        private static readonly System.Numerics.Vector4 PathColor = new(0.35f, 0.8f, 1f, 1f);
        private static readonly System.Numerics.Vector4 HitboxColor = new(1f, 0.35f, 0.3f, 1f);
        private static readonly System.Numerics.Vector4 BulletColor = new(1f, 0.6f, 1f, 1f);
        private static readonly System.Numerics.Vector4 CutColor = new(1f, 0.85f, 0.25f, 1f);
        private static readonly System.Numerics.Vector4 LuaRingColor = new(0.4f, 1f, 0.55f, 1f);

        private readonly SasApp _app;
        private readonly LuaEditorPanel _editor;
        public bool IsOpen;

        /// <summary>The playing clip, measured once per clip.</summary>
        private sealed record Clip(object Anim, RootMotionClip Root, RootMotionSummary Summary, float[] Ground, float[] Turn, float[] Speed);
        private Clip? _clip;

        /// <summary>Selected TAE anim: its markers and full id (re-read when the anim or its events change).</summary>
        private object? _markersFor;
        private int _markersFingerprint;
        private IReadOnlyList<RootMotionMarker> _markers = Array.Empty<RootMotionMarker>();
        private long _animFullId = -1;
        private string _animName = "";

        /// <summary>Lua uses of the selected anim, per open script text version.</summary>
        private readonly List<(OpenScript Script, AttackDistance Use)> _luaUses = new();
        private string _luaKey = "";

        public RootMotionPanel(SasApp app, LuaEditorPanel editor)
        {
            _app = app;
            _editor = editor;
        }

        public void Open()
        {
            IsOpen = true;
            ImGui.SetWindowFocus(WindowName);
        }

        // ---------- data ----------

        private static DSAnimStudio.TaeEditor.TaeEditorScreen? Screen => zzz_DocumentManager.CurrentDocument?.EditorScreen;

        private static Model? CurrentModel() => Screen?.Graph?.ViewportInteractor?.CurrentModel;

        /// <summary>The clip playing in the base slot and its root motion, or null.</summary>
        private Clip? UpdateClip(out NewHavokAnimation? anim)
        {
            anim = CurrentModel()?.AnimContainer?.CurrentAnimation;
            var rm = anim?.Data?.RootMotion;
            if (anim == null || rm == null || rm.Frames == null || rm.Frames.Length == 0) { _clip = null; return null; }
            if (_clip != null && ReferenceEquals(_clip.Anim, anim.Data)) return _clip;
            var root = new RootMotionClip(rm.Frames, rm.Duration,
                new NVector3(rm.Up.X, rm.Up.Y, rm.Up.Z)); // facing: FromSoft −Z (Havok m_forward is not the facing)
            _clip = new Clip(anim.Data, root, root.Summarize(), root.GroundCurve(), root.TurnCurve(), root.SpeedCurve());
            return _clip;
        }

        private void UpdateMarkers()
        {
            var screen = Screen;
            var proj = screen?.Proj;
            var sel = screen?.SelectedAnim;
            if (screen == null || proj == null || sel == null || sel.IS_DUMMY_ANIM)
            {
                _markersFor = null; _markers = Array.Empty<RootMotionMarker>(); _animFullId = -1; _animName = "";
                return;
            }
            var actions = sel.SAFE_GetActions();
            var h = new HashCode();
            foreach (var a in actions) { h.Add(a.Type); h.Add(a.StartTime); h.Add(a.EndTime); if (a.ParameterBytes != null) h.AddBytes(a.ParameterBytes); }
            int fp = h.ToHashCode();
            if (ReferenceEquals(sel, _markersFor) && fp == _markersFingerprint) return;
            _markersFor = sel;
            _markersFingerprint = fp;
            float snap = DSAnimStudio.TaeEditor.TaeExtensionMethods.GetCurrentSnapInterval();
            if (snap <= 0) snap = 1 / 30f;
            _markers = RootMotionMarkers.Find(actions.Where(a => a.ParameterBytes != null)
                .Select(a => new TaeEventData(a.Type, a.StartTime / snap, a.EndTime / snap, a.ParameterBytes)));
            _animFullId = sel.SplitID.GetFullID(proj);
            _animName = sel.SplitID.GetFormattedIDString(proj);
            _luaKey = ""; // the anim changed: find its Lua uses again
        }

        private void UpdateLuaUses()
        {
            string key = _animFullId + "|" + string.Join(",", _editor.OpenScripts.Select(o => $"{o.Script.Key}:{o.OutlineVersion}"));
            if (key == _luaKey) return;
            _luaKey = key;
            _luaUses.Clear();
            if (_animFullId < 0) return;
            foreach (var o in _editor.OpenScripts)
            {
                if (o.Doc == null) continue;
                foreach (var use in AttackDistances.Build(o.Editor.Text))
                    if (o.Script.ToTaeAnimId(use.AnimId) == _animFullId) _luaUses.Add((o, use));
            }
        }

        /// <summary>Distinct Lua success distances worth a ring (no 9999 "no check", no 0).</summary>
        private IEnumerable<double> LuaRings() =>
            _luaUses.Where(u => u.Use.Distance is > 0 && !u.Use.NoCheck).Select(u => u.Use.Distance!.Value).Distinct().OrderBy(d => d);

        private static float Snap()
        {
            float snap = DSAnimStudio.TaeEditor.TaeExtensionMethods.GetCurrentSnapInterval();
            return snap > 0 ? snap : 1 / 30f;
        }

        // ---------- window ----------

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            if (!IsOpen) return false;
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(460, 560), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (Screen is not { IsFileOpen: true }) { ImGui.TextDisabled("Load a character first."); return focused; }
                UpdateMarkers();
                UpdateLuaUses();
                var clip = UpdateClip(out var anim);
                Toggles();
                ImGui.Separator();
                if (clip == null || anim == null) { ImGui.TextDisabled("The playing animation has no root motion data."); return focused; }
                Figures(clip, anim);
                ImGui.Spacing();
                MarkersTable(clip);
                ImGui.Spacing();
                LuaSection(clip);
            }
            finally { ImGui.End(); }
            return focused;
        }

        private void Toggles()
        {
            var s = _app.Settings;
            bool path = s.ShowRootPath, rings = s.ShowDistanceRings;
            if (ImGui.Checkbox("Root path in viewport", ref path)) { s.ShowRootPath = path; s.Save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("While this window is open: the clip's root path from where it started, with markers at the hitbox (red), bullet (pink) and ComboAttack Queued (yellow) frames.");
            ImGui.SameLine();
            if (ImGui.Checkbox("Distance rings", ref rings)) { s.ShowDistanceRings = rings; s.Save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Rings on the ground around the clip's start: green = success distances the open Lua scripts pass with this anim,\n" +
                                                        "red = how far forward the root has moved when the first hitbox starts (the lunge; the hitbox's own reach is not added).");
        }

        private void Figures(Clip clip, NewHavokAnimation anim)
        {
            var s = clip.Summary;
            float snap = Snap();
            ImGui.Text(_animName.Length > 0 ? _animName : "Playing clip");
            ImGui.SameLine();
            ImGui.TextDisabled($"{s.Duration:0.00} s, {s.Duration / snap:0} frames");
            if (clip.Root.IsStill) { ImGui.TextDisabled("No root motion: the character stays in place."); return; }

            if (ImGui.BeginTable("##sas_rm_fig", 2, ImGuiTableFlags.SizingFixedFit))
            {
                Row("Ground (end)", $"{s.Ground:0.00} m", "Straight-line distance from the start to the end point, along the ground.");
                Row("Forward (end)", $"{s.Forward:+0.00;-0.00;0.00} m", "Along the way the character faced at the start (negative = backwards).");
                Row("Up / down (end)", $"{s.Vertical:+0.00;-0.00;0.00} m  (highest {s.HighestRise:0.00}, lowest {s.LowestDrop:0.00})", "");
                Row("Turn (end)", $"{s.TurnDegrees:+0.0;-0.0;0.0}°", "");
                Row("Speed", $"{s.Speed:0.00} m/s", "Ground (end) / duration.");
                Row("Path length", $"{s.PathLength:0.00} m  (farthest {s.Farthest:0.00} m)", "Length of the path along the ground; more than Ground when it curves or comes back.");
                var now = clip.Root.TravelAt(anim.CurrentTime);
                Row("Now", $"frame {anim.CurrentTime / snap:0}: {now.Forward:+0.00;-0.00;0.00} m forward, {now.Ground:0.00} m ground, {now.TurnDegrees:+0;-0;0}°", "At the playhead.");
                ImGui.EndTable();
            }
            float max = Math.Max(0.01f, clip.Ground.Max());
            ImGui.PlotLines("##sas_rm_ground", ref clip.Ground[0], clip.Ground.Length, 0, $"ground from start (max {max:0.00} m)", 0, max, new System.Numerics.Vector2(-1, 56));
            float sMax = Math.Max(0.01f, clip.Speed.Max());
            ImGui.PlotLines("##sas_rm_speed", ref clip.Speed[0], clip.Speed.Length, 0, $"ground speed (peak {sMax:0.0} m/s)", 0, sMax, new System.Numerics.Vector2(-1, 46));
            if (Math.Abs(s.TurnDegrees) > 0.5f || clip.Turn.Any(t => Math.Abs(t) > 0.5f))
            {
                float tMin = Math.Min(0, clip.Turn.Min()), tMax = Math.Max(0, clip.Turn.Max());
                ImGui.PlotLines("##sas_rm_turn", ref clip.Turn[0], clip.Turn.Length, 0, $"turn ({tMin:0}° … {tMax:0}°)", tMin, Math.Max(tMax, tMin + 1), new System.Numerics.Vector2(-1, 40));
            }

            static void Row(string name, string value, string tip)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextDisabled(name);
                ImGui.TableNextColumn(); ImGui.Text(value);
                if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            }
        }

        private void MarkersTable(Clip clip)
        {
            ImGui.Text("Travel to the attack frames");
            if (_markers.Count == 0) { ImGui.TextDisabled("No hitbox, bullet or ComboAttack Queued event in this animation's TAE."); return; }
            if (!ImGui.BeginTable("##sas_rm_marks", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp)) return;
            float snap = Snap();
            ImGui.TableSetupColumn("Event");
            ImGui.TableSetupColumn("Frames");
            ImGui.TableSetupColumn("Forward at start");
            ImGui.TableSetupColumn("Ground / turn");
            ImGui.TableHeadersRow();
            foreach (var m in _markers)
            {
                var at = clip.Root.TravelAt(m.Frame * snap);
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextColored(ColorOf(m.Kind), m.Label);
                ImGui.TableNextColumn(); ImGui.TextDisabled(m.EndFrame > m.Frame ? $"{m.Frame:0}–{m.EndFrame:0}" : $"{m.Frame:0}");
                ImGui.TableNextColumn(); ImGui.Text($"{at.Forward:+0.00;-0.00;0.00} m");
                ImGui.TableNextColumn(); ImGui.TextDisabled($"{at.Ground:0.00} m, {at.TurnDegrees:+0;-0;0}°");
            }
            ImGui.EndTable();
        }

        private void LuaSection(Clip clip)
        {
            ImGui.Text("Lua distances for this anim");
            if (_app.Session == null) { ImGui.TextDisabled("Open a project with AI scripts to compare with the Lua."); return; }
            if (_luaUses.Count == 0) { ImGui.TextDisabled("No open Lua script passes this anim to AddSubGoal (only open scripts are searched)."); return; }
            var firstHit = _markers.FirstOrDefault(m => m.Kind == RootMotionMarkerKind.Hitbox);
            float? lunge = firstHit != null ? clip.Root.TravelAt(firstHit.Frame * Snap()).Forward : null;
            for (int i = 0; i < _luaUses.Count; i++)
            {
                var (o, use) = _luaUses[i];
                string dist = use.NoCheck ? "no distance check (9999)"
                    : use.Distance is double d ? $"success distance {d.ToString("0.##", CultureInfo.InvariantCulture)} m" + (use.DistanceText != d.ToString(CultureInfo.InvariantCulture) ? $" ({use.DistanceText})" : "")
                    : use.DistanceText.Length > 0 ? $"success distance {use.DistanceText} (not a constant)" : "no distance argument";
                if (ImGui.Selectable($"{o.Script.FileName}:{use.Line + 1}  {Short(use.GoalType)}  {dist}##sas_rm_lua{i}"))
                {
                    _editor.Open(o.Script);
                    _editor.JumpTo(use.Line);
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click: go to this line.\nThe AI starts the attack once the target is within the success distance.");
            }
            if (lunge is float l && LuaRings().Any())
            {
                ImGui.TextDisabled($"Root moves {l:+0.00;-0.00;0.00} m forward before the first hitbox ({firstHit!.Frame:0}); " +
                                   "the target must also be within the hitbox's own reach from there.");
            }
        }

        private static string Short(string goalType) => goalType.StartsWith("GOAL_COMMON_", StringComparison.Ordinal) ? goalType["GOAL_COMMON_".Length..] : goalType;

        private static System.Numerics.Vector4 ColorOf(RootMotionMarkerKind k) => k switch
        {
            RootMotionMarkerKind.Hitbox => HitboxColor,
            RootMotionMarkerKind.Bullet => BulletColor,
            _ => CutColor,
        };

        // ---------- viewport ----------

        /// <summary>From <c>DBG.DrawPrimitives</c> (SasHooks.DrawRootMotionOverlay): root path, markers and rings, while the window is open.</summary>
        public void DrawOverlay()
        {
            if (!IsOpen || !(_app.Settings.ShowRootPath || _app.Settings.ShowDistanceRings)) return;
            var model = CurrentModel();
            var container = model?.AnimContainer;
            if (model == null || container == null) return;
            var clip = UpdateClip(out var anim);
            if (clip == null || anim == null || clip.Root.IsStill && !_app.Settings.ShowDistanceRings) return;

            // Where the clip started in DSAS's root motion space: the player puts sample S(t) at
            // start.xyz + rotY(start.w)·S(t).xyz, start.w + S(t).w (RootMotionDataPlayer.SetTransformToTimeWithinCurrentLoop).
            NVector4 now = container.RootMotionTransformVec;
            NVector4 st = clip.Root.Sample(anim.CurrentTime);
            float startW = now.W - st.W;
            var rot = System.Numerics.Matrix4x4.CreateRotationY(startW);
            var startXyz = new NVector3(now.X, now.Y, now.Z) - NVector3.Transform(new NVector3(st.X, st.Y, st.Z), rot);

            XVector3 World(NVector4 sample)
            {
                var p = startXyz + NVector3.Transform(new NVector3(sample.X, sample.Y, sample.Z), rot);
                var m = model.OriginOffsetMatrix * SoulsAssetPipeline.Animation.NewBlendableTransform
                    .FromRootMotionSample(new NVector4(p, startW + sample.W)).GetXnaMatrixFull();
                return XVector3.Transform(XVector3.Zero, m);
            }

            var frames = clip.Root.Frames;
            var origin = World(frames[0]);
            float snap = Snap();
            if (_app.Settings.ShowRootPath && !clip.Root.IsStill)
            {
                var path = ToXColor(PathColor);
                var prev = origin;
                for (int i = 1; i < frames.Count; i++)
                {
                    var p = World(frames[i]);
                    ImGuiDebugDrawer.DrawLine3D(prev, p, path, thickness: 2);
                    prev = p;
                }
                Cross(origin, 0.12f, ToXColor(PathColor));
                foreach (var m in _markers)
                {
                    var p = World(clip.Root.Sample(m.Frame * snap));
                    Cross(p, 0.18f, ToXColor(ColorOf(m.Kind)));
                    ImGuiDebugDrawer.DrawText3D($"{m.Frame:0}", p + XVector3.Up * 0.25f, ToXColor(ColorOf(m.Kind)));
                }
                Cross(World(clip.Root.Sample(anim.CurrentTime)), 0.08f, XColor.White);
            }

            if (_app.Settings.ShowDistanceRings)
            {
                foreach (double d in LuaRings())
                    Ring(origin, (float)d, ToXColor(LuaRingColor), $"Lua {d.ToString("0.##", CultureInfo.InvariantCulture)} m");
                if (_markers.FirstOrDefault(m => m.Kind == RootMotionMarkerKind.Hitbox) is { } hit)
                {
                    float f = clip.Root.TravelAt(hit.Frame * snap).Forward;
                    if (f > 0.05f) Ring(origin, f, ToXColor(HitboxColor), $"lunge {f:0.00} m @{hit.Frame:0}");
                }
            }
        }

        private static void Cross(XVector3 p, float size, XColor c)
        {
            ImGuiDebugDrawer.DrawLine3D(p - XVector3.UnitX * size, p + XVector3.UnitX * size, c, thickness: 2);
            ImGuiDebugDrawer.DrawLine3D(p - XVector3.UnitZ * size, p + XVector3.UnitZ * size, c, thickness: 2);
            ImGuiDebugDrawer.DrawLine3D(p, p + XVector3.UnitY * size, c, thickness: 2);
        }

        /// <summary>A circle on the ground plane (world Y up) around <paramref name="center"/>.</summary>
        private static void Ring(XVector3 center, float radius, XColor c, string label)
        {
            const int segments = 64;
            var prev = center + new XVector3(radius, 0, 0);
            for (int i = 1; i <= segments; i++)
            {
                float a = MathF.PI * 2 * i / segments;
                var p = center + new XVector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
                ImGuiDebugDrawer.DrawLine3D(prev, p, c);
                prev = p;
            }
            ImGuiDebugDrawer.DrawText3D(label, center + new XVector3(0, 0.05f, radius), c);
        }

        private static XColor ToXColor(System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z, v.W);
    }
}
