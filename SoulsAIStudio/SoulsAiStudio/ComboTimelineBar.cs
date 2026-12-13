#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using SoulsAiStudio.Core.Combo;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// The planned combo baked into one continuous timeline (idea from Smithbox 3.0's Combo Viewer "Bake"): each step's clip
    /// range end to end, the crossfade from the previous step (its Blend event) shaded at its start, the cut marked at its
    /// end (orange when an ActivateJumpTableEarly opened the window early), and the playhead while the combo plays.
    /// Preview only: nothing is written.
    /// </summary>
    internal static class ComboTimelineBar
    {
        private static readonly uint[] SegmentColors =
        {
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.42f, 0.66f, 1f)),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.30f, 0.52f, 0.40f, 1f)),
        };
        private static readonly uint BlendColor = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.28f));
        private static readonly uint CutColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.9f, 0.9f, 0.9f, 1f));
        private static readonly uint EarlyCutColor = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.6f, 0.2f, 1f));
        private static readonly uint PlayheadColor = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.25f, 0.25f, 1f));
        private static readonly uint TextColor = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.95f));

        /// <summary>The "Early cancel windows" checkbox. True when it changed (callers re-plan).</summary>
        public const string EarlyCancelLabel = "Early cancels (event 300)";

        public static bool EarlyCancelToggle(SasApp app)
        {
            bool v = app.Settings.ComboApplyEarlyCancels;
            if (!ImGui.Checkbox(EarlyCancelLabel, ref v)) { Tip(); return false; }
            app.Settings.ComboApplyEarlyCancels = v;
            app.Bridge.ApplyEarlyCancels = v;
            app.Settings.Save();
            Tip();
            return true;

            static void Tip()
            {
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Cut a step where an ActivateJumpTableEarly event (TAE 300) opens its cancel window,\n" +
                                     "rather than where the window itself (e.g. JumpTable 23 \"ComboAttack Queued\") opens.\n" +
                                     "Vanilla Sekiro has none (checked: Owl, Isshin and the player c0000), so this only\n" +
                                     "matters for anims a mod gave an event 300.");
            }
        }

        public static void Draw(string id, IReadOnlyList<DsasBridge.ComboPlan> plans, DsasBridge bridge)
        {
            var steps = plans.Where(p => !p.Missing).ToList();
            var bake = DsasBridge.Bake(plans);
            if (bake.Segments.Count == 0 || bake.Length <= 0) return;

            float total = bake.Length;
            ImGui.TextDisabled(string.Create(CultureInfo.InvariantCulture,
                $"Baked: {bake.Segments.Count} steps, {total:0} frames ({total / 30f:0.00} s)"));
            ImGui.SameLine();
            if (ImGui.SmallButton($"Copy##{id}_copy")) ImGui.SetClipboardText(Describe(bake, steps));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Copy the baked timeline as text (one line per step).");

            var dl = ImGui.GetWindowDrawList();
            Vector2 p0 = ImGui.GetCursorScreenPos();
            float width = Math.Max(50, ImGui.GetContentRegionAvail().X);
            const float height = 22;
            float X(float frame) => p0.X + width * Math.Clamp(frame / total, 0, 1);

            for (int i = 0; i < bake.Segments.Count; i++)
            {
                var s = bake.Segments[i];
                float x0 = X(s.TimelineStart), x1 = X(s.TimelineEnd);
                dl.AddRectFilled(new Vector2(x0, p0.Y), new Vector2(x1, p0.Y + height), SegmentColors[i % 2]);
                if (s.BlendIn > 0)
                    dl.AddRectFilled(new Vector2(x0, p0.Y), new Vector2(X(s.BlendEnd), p0.Y + height), BlendColor);
                bool early = i < steps.Count && steps[i].EarlyCut;
                if (i < bake.Segments.Count - 1 || early)
                    dl.AddLine(new Vector2(x1, p0.Y - 2), new Vector2(x1, p0.Y + height + 2), early ? EarlyCutColor : CutColor, early ? 3 : 1.5f);
                string label = ComboScript.FormatAnimId(s.AnimId);
                var size = ImGui.CalcTextSize(label);
                if (size.X + 6 < x1 - x0)
                    dl.AddText(new Vector2(x0 + 4, p0.Y + (height - size.Y) / 2), TextColor, label);
            }

            if (bridge.ComboPosition is { } pos && pos.Index >= 0 && pos.Index < bake.Segments.Count)
            {
                var s = bake.Segments[pos.Index];
                float x = X(s.TimelineStart + Math.Clamp(pos.ClipFrame - s.ClipStart, 0, s.Length));
                dl.AddLine(new Vector2(x, p0.Y - 3), new Vector2(x, p0.Y + height + 3), PlayheadColor, 2);
            }

            ImGui.InvisibleButton($"##{id}_bar", new Vector2(width, height));
            if (ImGui.IsItemHovered())
            {
                float frame = (ImGui.GetMousePos().X - p0.X) / width * total;
                if (bake.At(frame) is { } hit)
                {
                    var s = hit.Segment;
                    var plan = s.Index < steps.Count ? steps[s.Index] : null;
                    bool inBlend = s.BlendIn > 0 && frame < s.BlendEnd;
                    ImGui.SetTooltip(
                        $"Step {s.Index + 1}: {ComboScript.FormatAnimId(s.AnimId)}\n" +
                        $"clip f{s.ClipStart:0}–{s.ClipEnd:0} (here f{hit.ClipFrame:0})\n" +
                        $"combo f{s.TimelineStart:0}–{s.TimelineEnd:0} (here f{frame:0}, {frame / 30f:0.00} s)\n" +
                        (s.BlendIn > 0 ? $"crossfades in over {s.BlendIn:0} frames (Blend event){(inBlend ? "  ← blending now" : "")}\n" : s.Index == 0 ? "" : "no Blend event: hard cut in\n") +
                        $"ends: {s.Reason}" + (plan?.EarlyCut == true ? "  (early)" : ""));
                }
            }
        }

        private static string Describe(ComboBake bake, IReadOnlyList<DsasBridge.ComboPlan> steps) =>
            string.Join(Environment.NewLine, bake.Segments.Select(s =>
                $"{s.Index + 1}\t{ComboScript.FormatAnimId(s.AnimId)}\tclip {s.ClipStart:0}-{s.ClipEnd:0}\tcombo {s.TimelineStart:0}-{s.TimelineEnd:0}\tblend-in {s.BlendIn:0}\t{s.Reason}" +
                (s.Index < steps.Count && steps[s.Index].EarlyCut ? " (early)" : "")))
            + Environment.NewLine + string.Create(CultureInfo.InvariantCulture, $"total\t{bake.Length:0} frames\t{bake.Length / 30f:0.00} s");
    }
}
