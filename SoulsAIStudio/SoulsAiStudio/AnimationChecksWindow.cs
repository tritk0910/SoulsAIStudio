// Follows Smithbox 3.0.0 (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors,
// GPLv3): Editors/Animation Editor/GUI/AnimationExportCheck.cs and GUI/AnimationGravityWarning.cs.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Anim.Viewer;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Animation Checks": warnings about the loaded character's animations, the ones Smithbox lists before it writes
    /// clips: root motion that rises without the TAE turning gravity off, TAE events that start after the clip ends, and
    /// HKX clips no TAE entry uses. Run from the menu, and again when the anibnd is saved (a notification, never a block).
    /// </summary>
    public sealed class AnimationChecksWindow
    {
        public const string WindowName = "Animation Checks##sas_animchecks";

        private readonly SasApp _app;
        public bool IsOpen;
        private List<AnimIssue>? _issues;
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
                string? anibnd = _app.Bridge.LoadedAnibnd;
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

        /// <summary>After the anibnd was saved: warn (notification) when the saved animations have issues. Never blocks the save.</summary>
        public void AfterAnibndSaved(string path)
        {
            try
            {
                var issues = Run(includeFile: false);
                if (issues is not { Count: > 0 }) return;
                int anims = issues.Select(i => i.AnimId).Distinct().Count();
                _app.Notify($"Saved {Path.GetFileName(path)}. Animation checks: {issues.Count} warning(s) in {anims} animation(s) — Souls AI → Animation Checks.");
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
                if (ImGui.Button("Check again")) Run(includeFile: true);
                ImGui.SameLine();
                ImGui.TextDisabled(Flag() is { } f
                    ? $"gravity off = TAE event {f.EventType}, FlagType {f.Value} (from TAE.Template.SDT.xml)"
                    : "no gravity flag in the TAE template: gravity is not checked");
                if (_error != null) { ImGui.TextColored(Theme.Error, "Could not run the checks: " + _error); return focused; }
                if (_issues == null) return focused;
                if (_ranFor != _app.Bridge.LoadedAnibnd) { ImGui.TextColored(Theme.Warn, "Another character is loaded: check again."); return focused; }
                if (_issues.Count == 0) { ImGui.TextColored(Theme.Ok, $"No warnings ({_ranAt:HH:mm:ss})."); return focused; }
                ImGui.TextDisabled($"{_issues.Count} warning(s), {_ranAt:HH:mm:ss}. Click a row to select the animation. Unsaved TAE edits are included; HKX files are read from the anibnd on disk.");
                Table();
            }
            finally { ImGui.End(); }
            return focused;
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
                    if (ImGui.Selectable($"{AnimationChecks.FormatId(issue.AnimId)}##sas_chk{i}", false, ImGuiSelectableFlags.SpanAllColumns)) Select(issue.AnimId);
                    ImGui.TableNextColumn();
                    var (label, color) = issue.Kind switch
                    {
                        AnimIssueKind.GravityNotDisabled => ("gravity", Theme.Error),
                        AnimIssueKind.GravityPartlyDisabled => ("gravity (part)", Theme.Warn),
                        AnimIssueKind.RisesWithoutTimeAct => ("no TAE", Theme.Warn),
                        AnimIssueKind.EventsPastEnd => ("events past end", Theme.Warn),
                        _ => ("unused HKX", Theme.Dim),
                    };
                    ImGui.TextColored(color, label);
                    ImGui.TableNextColumn();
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
