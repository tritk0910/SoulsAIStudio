#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Tae;
using SoulsFormats;
using TaeTemplate = SoulsAssetPipeline.Animation.TAE.Template;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Changes vs Game" window (idea from Smithbox 3.0's Time Act Editor vanilla comparison): the selected animation's TAE
    /// events compared with the game's anibnd (modified with what changed field by field, added, removed), and every
    /// animation of the character that differs. Each difference can be put back as the game has it (Revert / Remove /
    /// Restore, or the whole animation) through <see cref="TaeVanillaRevert"/>: one DSAS undo step each, saved by the normal
    /// safe save. Modified / added blocks are also marked in the action graph (Action Graph menu → "Mark Changes vs Game"),
    /// and a right-click on such a block offers the same revert.
    /// </summary>
    public sealed class TaeVanillaPanel
    {
        public const string WindowName = "Changes vs Game##sas_vanilla";

        public static readonly Vector4 AddedColor = new(0.40f, 0.85f, 0.40f, 1f);
        public static readonly Vector4 ModifiedColor = new(1.00f, 0.60f, 0.20f, 1f);
        public static readonly Vector4 RemovedColor = new(0.95f, 0.40f, 0.40f, 1f);

        private readonly SasApp _app;
        public bool IsOpen;
        private bool _onlyChanged = true;
        private string _filter = "";

        public TaeVanillaPanel(SasApp app) => _app = app;

        private TaeVanilla V => _app.Vanilla;

        public void Open()
        {
            IsOpen = true;
            V.RequestSummary();
            ImGui.SetWindowFocus(WindowName);
        }

        /// <returns>True when the window has focus.</returns>
        public bool Build()
        {
            if (!IsOpen) return false;
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
            ImGui.SetNextWindowSize(new Vector2(760, 560), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                if (!Header()) return focused;
                var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
                if (screen == null) return focused;
                ThisAnimation(screen);
                ImGui.Spacing();
                AllAnimations(screen);
            }
            finally { ImGui.End(); }
            return focused;
        }

        /// <summary>Which files are compared; false when there is nothing to show yet.</summary>
        private bool Header()
        {
            switch (V.State)
            {
                case TaeVanilla.LoadState.NoCharacter: ImGui.TextDisabled("Load a character first."); return false;
                case TaeVanilla.LoadState.Loading: ImGui.TextDisabled("Reading the game's anibnd…"); return false;
                case TaeVanilla.LoadState.IsGameFile:
                    ImGui.TextDisabled("The loaded anibnd is the game's own file: there is nothing to compare.");
                    return false;
                case TaeVanilla.LoadState.NoGameFile:
                    ImGui.TextWrapped($"The game has no {Path.GetFileName(V.LoadedPath)} (looked in chr\\ of the project's Sekiro folder): " +
                                      "this character only exists in the mod.");
                    return false;
                case TaeVanilla.LoadState.Failed:
                    ImGui.TextColored(Theme.Error, "Could not read the game's anibnd: " + V.Error);
                    if (ImGui.SmallButton("Retry")) V.Reload();
                    return false;
            }
            ImGui.TextDisabled($"{Path.GetFileName(V.LoadedPath)} compared with the game's copy ({V.GamePath}).");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Loaded: {V.LoadedPath}\nGame:   {V.GamePath}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Reload")) V.Reload();
            ImGui.TextColored(ModifiedColor, "■"); ImGui.SameLine(); ImGui.TextDisabled("modified");
            ImGui.SameLine(); ImGui.TextColored(AddedColor, "■"); ImGui.SameLine(); ImGui.TextDisabled("added");
            ImGui.SameLine(); ImGui.TextColored(RemovedColor, "■"); ImGui.SameLine(); ImGui.TextDisabled("removed (only here, not in the graph)");
            bool mark = _app.Settings.GraphMarkVanillaChanges;
            ImGui.SameLine();
            if (ImGui.Checkbox("Mark in graph", ref mark)) { _app.Settings.GraphMarkVanillaChanges = mark; _app.Settings.Save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Colored strip on the left of modified (orange) and added (green) blocks of the action graph.");
            ImGui.Separator();
            return true;
        }

        // ---------- selected animation ----------

        private void ThisAnimation(DSAnimStudio.TaeEditor.TaeEditorScreen screen)
        {
            var cur = V.Current;
            if (cur == null) { ImGui.TextDisabled("Select an animation."); return; }
            var template = screen.Proj?.Template;
            float snap = DSAnimStudio.TaeEditor.TaeExtensionMethods.GetCurrentSnapInterval();
            if (snap <= 0) snap = 1 / 30f;

            ImGui.Text(cur.Name);
            ImGui.SameLine();
            if (cur.Vanilla == null) { ImGui.TextColored(AddedColor, "new: the game has no animation with this ID"); return; }
            var m = cur.Match!;
            if (!m.AnyChange) { ImGui.TextColored(Theme.Ok, "same as the game"); return; }
            ImGui.TextDisabled($"{m.ModifiedCount} modified · {m.AddedCount} added · {m.Removed.Count} removed (of {cur.Vanilla.Count} game events)");
            ImGui.SameLine();
            ImGui.BeginDisabled(!_app.Revert.CanRevertAnimation);
            if (ImGui.SmallButton("Revert Animation to Game")) _app.Revert.RevertAnimation();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Every event of this animation as the game has it (one undo step, Ctrl+Z).\nOnly the animation shown in the graph can be changed.");

            var rows = new List<(int Order, Vector4 Color, string Tag, int? Index, TaeEvent Ev, string What, int? Game)>();
            for (int i = 0; i < cur.Events.Count; i++)
            {
                var status = m.StatusOf(i);
                if (status == TaeVanillaStatus.Same) continue;
                var ev = cur.Events[i];
                string what = status == TaeVanillaStatus.Modified
                    ? DescribeChange(template, ev, cur.Vanilla[m.VanillaIndex[i]], snap)
                    : DescribeValues(template, ev);
                rows.Add((status == TaeVanillaStatus.Modified ? 0 : 1, status == TaeVanillaStatus.Modified ? ModifiedColor : AddedColor,
                    status == TaeVanillaStatus.Modified ? "modified" : "added", i, ev, what, null));
            }
            foreach (int j in m.Removed)
                rows.Add((2, RemovedColor, "removed", null, cur.Vanilla[j], DescribeValues(template, cur.Vanilla[j]), j));
            rows.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Ev.Start.CompareTo(b.Ev.Start));

            float height = Math.Min(ImGui.GetTextLineHeightWithSpacing() * (rows.Count + 1.5f), ImGui.GetContentRegionAvail().Y * 0.5f);
            if (!ImGui.BeginTable("##sas_vanilla_events", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV,
                    new Vector2(0, Math.Max(height, 80)))) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableSetupColumn("Frames", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableSetupColumn("Event", ImGuiTableColumnFlags.WidthFixed, 190);
                ImGui.TableSetupColumn("What changed / values", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 62);
                ImGui.TableHeadersRow();
                for (int r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (row.Index is int idx)
                    {
                        if (ImGui.Selectable($"##sas_vrow{r}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap)) Select(screen, cur.Anim, cur.Actions[idx]);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click: select this block in the graph");
                        ImGui.SameLine();
                    }
                    ImGui.TextColored(row.Color, row.Tag);
                    ImGui.TableNextColumn(); ImGui.TextDisabled($"{row.Ev.Start / snap:0}–{row.Ev.End / snap:0}");
                    ImGui.TableNextColumn(); ImGui.Text(EventName(template, row.Ev.Type));
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.What);
                    ImGui.TableNextColumn();
                    if (row.Index is int ci && row.Tag == "modified" && ImGui.SmallButton($"Revert##sas_vrev{r}")) _app.Revert.RevertEvents(new[] { cur.Actions[ci] });
                    else if (row.Index is int ai && row.Tag == "added" && ImGui.SmallButton($"Remove##sas_vrem{r}")) _app.Revert.RemoveAdded(new[] { cur.Actions[ai] });
                    else if (row.Game is int gi && ImGui.SmallButton($"Restore##sas_vres{r}")) _app.Revert.RestoreRemoved(gi);
                }
            }
            finally { ImGui.EndTable(); }
        }

        private static void Select(DSAnimStudio.TaeEditor.TaeEditorScreen screen, DSAProj.Animation anim, DSAProj.Action act)
        {
            if (!ReferenceEquals(screen.SelectedAnim, anim)) return; // the anim changed since this frame's list
            screen.RequestHighlightAction(act);
            screen.NewSelectedActions = new() { act };
            screen.Graph?.LayoutManager?.ScrollToAction(act);
        }

        // ---------- every animation ----------

        private unsafe void AllAnimations(DSAnimStudio.TaeEditor.TaeEditorScreen screen)
        {
            ImGui.Text("All animations");
            ImGui.SameLine();
            ImGui.Checkbox("Only changed", ref _onlyChanged);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140);
            ImGui.InputTextWithHint("##sas_vanilla_filter", "filter, e.g. a000_30", ref _filter, 32);
            ImGui.SameLine();
            if (ImGui.SmallButton("Refresh")) V.RequestSummary();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Compare every animation again (the selected one is always up to date).");

            var summary = V.Summary;
            if (summary == null) { ImGui.TextDisabled(V.SummaryBuilding ? "Comparing…" : ""); return; }
            int changed = summary.Count(r => r.Status != TaeVanillaStatus.Same);
            ImGui.SameLine();
            ImGui.TextDisabled($"{changed} of {summary.Count} differ" +
                               $" ({summary.Count(r => r.Status == TaeVanillaStatus.Modified)} modified, {summary.Count(r => r.Status == TaeVanillaStatus.Added)} new, {summary.Count(r => r.Status == null)} game-only)");

            string f = _filter.Trim();
            var rows = summary.Where(r => (!_onlyChanged || r.Status != TaeVanillaStatus.Same) && (f.Length == 0 || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
            if (!ImGui.BeginTable("##sas_vanilla_anims", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV, ImGui.GetContentRegionAvail())) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Animation", ImGuiTableColumnFlags.WidthFixed, 150);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 110);
                ImGui.TableSetupColumn("Events", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();
                var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
                clipper.Begin(rows.Count);
                while (clipper.Step())
                    for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var r = rows[i];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool selected = r.Anim != null && ReferenceEquals(screen.SelectedAnim, r.Anim);
                        if (r.Anim != null)
                        {
                            if (ImGui.Selectable($"{r.Name}##sas_va{i}", selected, ImGuiSelectableFlags.SpanAllColumns))
                            {
                                screen.RequestHighlightAnimCategory(r.Anim.ParentCategory);
                                screen.RequestHighlightAnimation(r.Anim);
                                screen.SelectNewAnimRef(r.Anim.ParentCategory, r.Anim);
                            }
                        }
                        else ImGui.TextDisabled(r.Name);
                        ImGui.TableNextColumn();
                        switch (r.Status)
                        {
                            case TaeVanillaStatus.Same: ImGui.TextDisabled("same"); break;
                            case TaeVanillaStatus.Modified: ImGui.TextColored(ModifiedColor, "modified"); break;
                            case TaeVanillaStatus.Added: ImGui.TextColored(AddedColor, "new"); break;
                            default:
                                ImGui.TextColored(RemovedColor, "game only");
                                if (ImGui.IsItemHovered()) ImGui.SetTooltip("The game's anibnd has this animation; the loaded one doesn't.");
                                break;
                        }
                        ImGui.TableNextColumn();
                        if (r.Status == TaeVanillaStatus.Modified)
                        {
                            Count(r.Modified, "~", ModifiedColor); Count(r.Added, "+", AddedColor); Count(r.Removed, "−", RemovedColor);
                        }
                        else if (r.Status == TaeVanillaStatus.Added) ImGui.TextDisabled($"{r.Added} events");
                        else if (r.Status == null) ImGui.TextDisabled($"{r.Removed} events");
                    }
                clipper.End();
                clipper.Destroy();
            }
            finally { ImGui.EndTable(); }
        }

        private static void Count(int n, string sign, Vector4 color)
        {
            if (n == 0) return;
            ImGui.TextColored(color, $"{sign}{n}");
            ImGui.SameLine();
        }

        // ---------- describing events with the DSAS TAE template ----------

        private static TaeTemplate.ActionTemplate? TemplateOf(TaeTemplate? template, int type) =>
            template != null && template.TryGetValue(type, out var t) ? t : null;

        private static string EventName(TaeTemplate? template, int type) =>
            TemplateOf(template, type)?.Name is { Length: > 0 } n ? n : $"Event {type}";

        /// <summary>The event's fields with their names and values (DSAS template), read by offset.</summary>
        private static List<(string Name, int Offset, string Value)> Fields(TaeTemplate.ActionTemplate t, byte[] bytes)
        {
            var list = new List<(string, int, string)>();
            int offset = 0;
            foreach (var p in t)
            {
                int n = p.GetByteCount();
                var buf = new byte[n];
                if (offset < bytes.Length) Array.Copy(bytes, offset, buf, 0, Math.Min(n, bytes.Length - offset));
                string value;
                try { value = p.ValueToString(p.ReadValue(new BinaryReaderEx(false, buf))); }
                catch (Exception) { value = Convert.ToHexString(buf); }
                list.Add((p.Name, offset, value));
                offset += n;
            }
            return list;
        }

        /// <summary>"start 10 → 12, SpEffectID 5060040 → 5060041": what differs from the game's event.</summary>
        private static string DescribeChange(TaeTemplate? template, TaeEvent cur, TaeEvent game, float snap)
        {
            var parts = new List<string>();
            if (cur.Start != game.Start) parts.Add($"start {game.Start / snap:0.#} → {cur.Start / snap:0.#}");
            if (cur.End != game.End) parts.Add($"end {game.End / snap:0.#} → {cur.End / snap:0.#}");
            if (cur.Unk04 != game.Unk04) parts.Add($"Unk04 {game.Unk04} → {cur.Unk04}");
            if (!TaeVanillaCompare.ParametersEqual(cur.Params, game.Params))
            {
                if (TemplateOf(template, cur.Type) is { } t)
                {
                    var a = Fields(t, game.Params);
                    var b = Fields(t, cur.Params);
                    for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
                        if (a[i].Value != b[i].Value) parts.Add($"{b[i].Name} {a[i].Value} → {b[i].Value}");
                }
                else
                    parts.AddRange(TaeVanillaCompare.Diff(cur, game).ParamWordOffsets.Select(o => $"bytes @0x{o:X}"));
            }
            return string.Join(", ", parts);
        }

        /// <summary>"SpEffectID = 5060040, …": the first few non-zero fields, for added and removed events.</summary>
        private static string DescribeValues(TaeTemplate? template, TaeEvent ev)
        {
            if (TemplateOf(template, ev.Type) is not { } t) return ev.Params.Length == 0 ? "" : Convert.ToHexString(ev.Params.Take(16).ToArray());
            var fields = Fields(t, ev.Params);
            var shown = fields.Where(f => f.Value is not ("0" or "0.0" or "False" or "00")).Take(4).Select(f => $"{f.Name} = {f.Value}").ToList();
            return shown.Count > 0 ? string.Join(", ", shown) : "(all fields 0)";
        }
    }
}
