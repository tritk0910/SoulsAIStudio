#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using SoulsAiStudio.Core.Combo;
using SoulsAiStudio.Core.Lua.Analysis;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Manual" tab of the Combo window: a typed combo script in DSAS 4.9.9 Combo Viewer syntax plus
    /// <c>SpEffect &lt;id&gt; &lt;anim&gt;</c> (see <see cref="ComboScript"/>). Each anim's cut frame is resolved from the TAE
    /// (no start/end frames to type) and shown in a live preview; selecting a preview row lists that anim's cut points
    /// (JumpTable flags, SpEffect events, [Interrupt] = handled by Goal.Interrupt) to insert with one click. Replaces DSAS's
    /// Combo Viewer window.
    /// </summary>
    public sealed class ComboScriptTab
    {
        private const string ExampleComboAttack =
            "# Combo script: one anim per line.\n" +
            "# The word before the anim id says how the PREVIOUS anim ends:\n" +
            "#   EnemyComboAtk   = at its \"End If AI ComboAttack Queued\" block (JumpTable 23),\n" +
            "#                     like GOAL_COMMON_ComboRepeat / ComboFinal in the Lua\n" +
            "#   EndureAttack    = at its JumpTable 122 block after its hit, like GOAL_COMMON_EndureAttack\n" +
            "#   SpEffect <id>   = at its SpEffect <id> event (Goal.Interrupt arm starting with AttackImmediateAction)\n" +
            "#   SpEffect <id> ComboRepeat / EndureAttack = arm starting with that goal: at the first block 23 / 122 after the SpEffect\n" +
            "#   NoCancel        = it plays to its end\n" +
            "# The last anim always plays to its end (with Loop: it is cut like line 1 and the combo restarts).\n" +
            "EnemyComboAtk 3000\n" +
            "EnemyComboAtk 3001\n" +
            "EnemyComboAtk 3002\n";

        private const string ExampleSpEffectStatic =
            "# SpEffect interrupt (Owl c5060 ids, change them for your character):\n" +
            "# 3048 has a SpEffect 5060030 event at frame 42. Goal.Interrupt handles 5060030 with\n" +
            "# ClearSubGoal + a new combo (3060 → 3061 → 3016), so 3048 is cut at frame 42.\n" +
            "EnemyComboAtk 3002\n" +
            "EnemyComboAtk 3048\n" +
            "SpEffect 5060030 3060\n" +
            "EnemyComboAtk 3061\n" +
            "EnemyComboAtk 3016\n";

        private readonly SasApp _app;
        private readonly Func<int, SpEffectHandler?> _handlerFor;
        private string _text;
        private ComboScriptResult _parsed;
        private List<DsasBridge.ComboPlan?> _preview = new(); // per parsed step
        private string? _previewKey;
        private int _previewAge;
        private int _selected = -1; // index into _parsed.Steps
        private bool _loop;
        private bool _looping; // Loop is on and the user has not pressed Stop
        private bool _showHelp;

        public ComboScriptTab(SasApp app, Func<int, SpEffectHandler?> handlerFor)
        {
            _app = app;
            _handlerFor = handlerFor;
            _text = app.Settings.ComboScript ?? ExampleComboAttack;
            _loop = app.Settings.ComboScriptLoop;
            _parsed = ComboScript.Parse(_text);
        }

        public void SetText(string text)
        {
            _text = text;
            _parsed = ComboScript.Parse(_text);
            _previewKey = null;
            _selected = -1;
            Save();
        }

        /// <summary>Another combo was started (From Lua tab): stop restarting this one.</summary>
        public void StopLooping() => _looping = false;

        /// <summary>Called every frame (even when the tab is hidden): restarts the combo for Loop.</summary>
        public void Tick()
        {
            if (_looping && _loop && _app.Bridge.ComboFinished) Play();
        }

        public void Build()
        {
            bool loaded = _app.Bridge.LoadedAnibnd != null;
            if (!loaded) ImGui.TextColored(Theme.Warn, "Load the character first (Project panel → Load model & anims, or click a character).");

            // Toolbar: each item goes on the same line while it fits, else wraps (narrow docked panel).
            if (ImGui.Button("▶ Play combo")) Play();
            string pause = _app.Bridge.ComboPaused ? "▶ Resume" : "|| Pause";
            ComboPanel.SameLineIfFits(ComboPanel.ButtonWidth(pause));
            if (ImGui.Button(pause)) _app.Bridge.ToggleComboPause();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Space also pauses/resumes the combo (when not typing)");
            ComboPanel.SameLineIfFits(ComboPanel.ButtonWidth("■ Stop"));
            if (ImGui.Button("■ Stop")) { _looping = false; _app.Bridge.StopCombo(); }
            ComboPanel.SameLineIfFits(ComboPanel.CheckboxWidth("Loop"));
            if (ImGui.Checkbox("Loop", ref _loop)) { _app.Settings.ComboScriptLoop = _loop; _app.Settings.Save(); if (!_loop) _looping = false; }
            ComboPanel.SameLineIfFits(ComboPanel.CheckboxWidth(ComboTimelineBar.EarlyCancelLabel));
            if (ComboTimelineBar.EarlyCancelToggle(_app)) _previewKey = null; // re-resolve the cuts
            ComboPanel.SameLineIfFits(150);
            ImGui.SetNextItemWidth(150);
            if (ImGui.BeginCombo("##sas_combo_examples", "Examples…"))
            {
                try
                {
                    if (ImGui.Selectable("ComboAttack chain (EnemyComboAtk)")) SetText(ExampleComboAttack);
                    if (ImGui.Selectable("SpEffect interrupt")) SetText(BuildSpEffectExample() ?? ExampleSpEffectStatic);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Built from the loaded character and the open Lua script when possible");
                }
                finally { ImGui.EndCombo(); }
            }
            ComboPanel.SameLineIfFits(ComboPanel.ButtonWidth("Hide help"));
            if (ImGui.SmallButton(_showHelp ? "Hide help" : "Help")) _showHelp = !_showHelp;
            if (_showHelp) DrawHelp();

            RefreshPreview();

            // Script editor and cut points side by side when the panel is wide, stacked when it is narrow.
            var avail = ImGui.GetContentRegionAvail();
            bool sideBySide = avail.X >= 520;
            float topH = Math.Max(120, avail.Y * 0.55f);
            float editorW = sideBySide ? Math.Max(220, avail.X * 0.45f) : -1;
            float editorH = sideBySide ? topH : Math.Max(90, topH * 0.5f);
            if (ImGui.InputTextMultiline("##sas_combo_script", ref _text, 64 * 1024, new Vector2(editorW, editorH), ImGuiInputTextFlags.AllowTabInput))
            {
                _parsed = ComboScript.Parse(_text);
                _previewKey = null;
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) Save();
            if (sideBySide) ImGui.SameLine();
            ImGui.BeginChild("##sas_combo_cuts", new Vector2(0, sideBySide ? topH : Math.Max(90, topH * 0.5f)), true);
            try { DrawCutOptions(); }
            finally { ImGui.EndChild(); }

            if (_preview.Count > 0 && _preview.All(p => p != null)) ComboTimelineBar.Draw("sas_combo_bake_manual", _preview!, _app.Bridge);
            DrawPreview();
        }

        private void Save()
        {
            _app.Settings.ComboScript = _text;
            _app.Settings.Save();
        }

        private void Play()
        {
            _parsed = ComboScript.Parse(_text);
            var plan = _app.Bridge.PlayCombo(Requests(), play: true);
            if (plan == null) { _app.Notify("Load the character first (Project panel → Load model & anims, or click a character)."); _looping = false; return; }
            if (_parsed.Steps.Count == 0) { _app.Notify("The combo script has no anim lines."); _looping = false; return; }
            _looping = _loop;
            _previewKey = null;
        }

        private List<DsasBridge.ComboRequest> Requests()
        {
            var cuts = _parsed.OwnCuts(_loop);
            return _parsed.Steps.Select((s, i) => new DsasBridge.ComboRequest(s.AnimId, cuts[i], StartFrame: s.StartFrame, EndFrame: s.EndFrame)).ToList();
        }

        /// <summary>Re-resolves cut frames when the script, the anibnd or the loop flag changes, and every ~0.5 s (TAE edits).</summary>
        private void RefreshPreview()
        {
            string key = $"{_text.GetHashCode()}|{_app.Bridge.LoadedAnibnd}|{_loop}";
            if (key == _previewKey && ++_previewAge < 30) return;
            _previewKey = key;
            _previewAge = 0;
            var plans = _app.Bridge.PlayCombo(Requests(), play: false);
            _preview = new List<DsasBridge.ComboPlan?>();
            for (int i = 0; i < _parsed.Steps.Count; i++) _preview.Add(plans != null && i < plans.Count ? plans[i] : null);
            if (_selected >= _parsed.Steps.Count) _selected = -1;
        }

        private void DrawPreview()
        {
            int playing = _app.Bridge.ComboIndex;
            ImGui.BeginChild("##sas_combo_preview", Vector2.Zero, false);
            try
            {
                if (ImGui.BeginTable("##sas_combo_preview_t", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY))
                {
                    ImGui.TableSetupColumn("Line", ImGuiTableColumnFlags.WidthFixed, 40);
                    ImGui.TableSetupColumn("Anim", ImGuiTableColumnFlags.WidthFixed, 90);
                    ImGui.TableSetupColumn("Frames", ImGuiTableColumnFlags.WidthFixed, 110);
                    ImGui.TableSetupColumn("Ends at", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableHeadersRow();
                    for (int i = 0; i < _parsed.Steps.Count; i++)
                    {
                        var s = _parsed.Steps[i];
                        var p = i < _preview.Count ? _preview[i] : null;
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool isPlaying = i == playing;
                        if (ImGui.Selectable($"{(isPlaying ? "▶" : " ")}{s.Line + 1}##row{i}", _selected == i, ImGuiSelectableFlags.SpanAllColumns))
                        {
                            _selected = i;
                            _app.PlayAnim(s.AnimId);
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click: select (cut points on the right) + play this anim alone");
                        ImGui.TableNextColumn();
                        ImGui.TextColored(isPlaying ? Theme.Ok : Theme.Accent, ComboScript.FormatAnimId(s.AnimId));
                        ImGui.TableNextColumn();
                        if (p == null) ImGui.TextDisabled("–");
                        else if (p.Missing) ImGui.TextColored(Theme.Error, "missing");
                        else ImGui.TextDisabled($"{p.StartFrame:0}–{p.EndFrame:0} / {p.TotalFrames:0}");
                        ImGui.TableNextColumn();
                        var disabled = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
                        if (p == null) ComboPanel.WrappedColored(disabled, "(character not loaded)");
                        else if (p.Missing) ComboPanel.WrappedColored(Theme.Error, p.CutReason);
                        else if (p.Warn) ComboPanel.WrappedColored(Theme.Warn, p.CutReason);
                        else
                        {
                            var reason = p.CutReason + (p.EndFrame < p.TotalFrames ? $"  (f{p.EndFrame:0}, {p.EndFrame / 30f:0.00} s)" : "");
                            ComboPanel.WrappedColored(p.EarlyCut ? Theme.Accent : ImGui.GetStyle().Colors[(int)ImGuiCol.Text], reason);
                            if (p.BlendIn > 0) ComboPanel.WrappedColored(disabled, $"· blends in {p.BlendIn:0} f");
                        }
                    }
                    foreach (var d in _parsed.Diagnostics)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextColored(d.IsError ? Theme.Error : Theme.Warn, $" {d.Line + 1}");
                        ImGui.TableNextColumn();
                        ImGui.TextColored(d.IsError ? Theme.Error : Theme.Warn, d.IsError ? "error" : "note");
                        ImGui.TableNextColumn();
                        ImGui.TableNextColumn();
                        ComboPanel.WrappedColored(d.IsError ? Theme.Error : Theme.Warn, d.Message);
                    }
                    ImGui.EndTable();
                }
            }
            finally { ImGui.EndChild(); }
        }

        /// <summary>Right pane: where the selected anim can be cut; click = set the NEXT line's keyword (or add a line).</summary>
        private void DrawCutOptions()
        {
            if (_selected < 0 || _selected >= _parsed.Steps.Count)
            {
                ImGui.TextWrapped("Select a row in the list below to see where that anim can be cut (blocks and SpEffects), then click one to use it.");
                return;
            }
            var step = _parsed.Steps[_selected];
            ImGui.TextColored(Theme.Accent, $"Anim {ComboScript.FormatAnimId(step.AnimId)} can end at:");
            ImGui.TextDisabled(_selected + 1 < _parsed.Steps.Count ? $"click = keyword of line {_parsed.Steps[_selected + 1].Line + 1}" : "click = add a next line");

            var jumps = _app.Bridge.GetJumpTableEvents(step.AnimId);
            var sps = _app.Bridge.GetSpEffectEvents(step.AnimId);
            if (jumps.Count == 0 && sps.Count == 0) ImGui.TextDisabled("no JumpTable / SpEffect events (or not loaded)");
            int k = 0;
            foreach (var (flag, frame) in jumps)
            {
                string kw = ComboScript.KeywordFor(new ComboCut(flag));
                if (ImGui.Selectable($"{kw}   f{frame:0}##j{k++}", false)) ApplyCut(kw);
            }
            foreach (var (sp, frame, endFrame) in sps)
            {
                var h = _handlerFor(sp);
                string label = $"SpEffect {_app.SpEffectText(sp)}   f{frame:0}–{endFrame:0}" + (h != null ? (h.DependsOnDistance ? "   [Interrupt, distance]" : "   [Interrupt]") : "");
                if (h != null) ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warn);
                bool click = ImGui.Selectable(label + $"##s{k++}", false);
                if (h != null) ImGui.PopStyleColor();
                _app.SpEffectLabelContextMenu($"##s_ctx{k}", sp);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip((h == null ? "Goal.Interrupt of the open script has no branch for this SpEffect"
                        : $"Goal.Interrupt line {h.Line + 1}: if {h.Condition}" + (ComboSequence.ContainsClear(h.Body) ? "\nClearSubGoal, then: " : "\nthen: ")
                          + string.Join(" → ", ComboSequence.Flatten(h.Body, _ => 0).Select(x => x.AnimId))
                          + (endFrame - frame >= 2 ? $"\n\nActive f{frame:0}–{endFrame:0}: click inserts SpEffect {sp} (cut at f{frame:0});\nwrite SpEffect {sp}@<frame> to cut later in that window." : "")) + "\nRight-click: set a label for this SpEffect");
                if (click) ApplyCut($"{ComboScript.SpEffectKeyword} {sp}");
            }
            // SpEffects applied by the anim's attacks (on hit) or behaviors: AtkParam / Bullet, not in the TAE itself.
            foreach (var b in BehaviorSpEffectsOf(step.AnimId))
            {
                if (sps.Any(x => x.SpEffectId == b.SpEffectId)) continue;
                var h = _handlerFor(b.SpEffectId);
                bool onHit = b.Kind == SoulsAiStudio.Core.Lua.Analysis.SpEffectSourceKind.OnHit;
                string label = $"SpEffect {_app.SpEffectText(b.SpEffectId)} {(onHit ? "on hit" : "(behavior)")}   f{b.Frame:0}–{b.EndFrame:0}" + (h != null ? "   [Interrupt]" : "");
                if (h != null) ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warn);
                bool click = ImGui.Selectable(label.Replace("%", "%%") + $"##b{k++}", false);
                if (h != null) ImGui.PopStyleColor();
                _app.SpEffectLabelContextMenu($"##b_ctx{k}", b.SpEffectId);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(((onHit ? "Applied to the target when this attack hits" : "Applied when this behavior runs")
                        + $" (frames {b.Frame:0}–{b.EndFrame:0}):\n{b.Chain}\n"
                        + (h == null ? "Goal.Interrupt of the open script has no branch for this SpEffect"
                            : $"Goal.Interrupt line {h.Line + 1}: if {h.Condition}")
                        + $"\nClick inserts SpEffect {b.SpEffectId}: the anim is cut where the hitbox starts (assumes the attack hits).").Replace("%", "%%"));
                if (click) ApplyCut($"{ComboScript.SpEffectKeyword} {b.SpEffectId}");
            }
            if (ImGui.Selectable($"NoCancel   (play to the end)##nc")) ApplyCut("NoCancel");
        }

        private readonly Dictionary<int, IReadOnlyList<SoulsAiStudio.Core.Combo.BehaviorSpEffect>> _behaviorCache = new();
        private DateTime _behaviorCacheTime;

        /// <summary>On-hit / behavior SpEffects of an anim, cached for a second (resolving walks the params).</summary>
        private IReadOnlyList<SoulsAiStudio.Core.Combo.BehaviorSpEffect> BehaviorSpEffectsOf(int animId)
        {
            if (DateTime.UtcNow - _behaviorCacheTime > TimeSpan.FromSeconds(1)) { _behaviorCache.Clear(); _behaviorCacheTime = DateTime.UtcNow; }
            if (_behaviorCache.TryGetValue(animId, out var list)) return list;
            var found = _app.Bridge.GetBehaviorSpEffects(animId);
            if (found == null) return Array.Empty<SoulsAiStudio.Core.Combo.BehaviorSpEffect>(); // not loaded yet: don't cache
            return _behaviorCache[animId] = found;
        }

        /// <summary>Replaces the keyword of the line after the selected step, or appends "keyword " as a new line.</summary>
        private void ApplyCut(string keyword)
        {
            var lines = _text.Replace("\r\n", "\n").Split('\n').ToList();
            if (_selected + 1 < _parsed.Steps.Count)
            {
                var next = _parsed.Steps[_selected + 1];
                string old = lines[next.Line];
                int indent = old.Length - old.TrimStart().Length;
                // The id may be typed "3001", "a000_003001" or "a100_003022": find whichever form the line uses.
                string idText = ComboScript.FormatAnimId(next.AnimId);
                int at = -1;
                foreach (string form in new[] { idText, SoulsAiStudio.Core.Project.AnimIds.Format(next.AnimId), next.AnimId.ToString() })
                    if ((at = old.IndexOf(" " + form, StringComparison.OrdinalIgnoreCase)) >= 0) break;
                string rest = at >= 0 ? old[(at + 1)..] : idText;
                lines[next.Line] = old[..indent] + keyword + " " + rest;
            }
            else
            {
                if (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
                lines.Add(keyword + " ");
                _app.Notify($"Added \"{keyword} \" — type the next anim id at the end of the script.");
            }
            int keep = _selected;
            SetText(string.Join("\n", lines));
            _selected = keep;
        }

        /// <summary>
        /// A real example for the loaded character: an anim referenced by the open script whose TAE has a SpEffect that
        /// Goal.Interrupt handles with a combo.
        /// </summary>
        private string? BuildSpEffectExample()
        {
            var text = _app.ActiveScriptText;
            if (text == null || _app.Bridge.LoadedAnibnd == null) return null;
            foreach (int luaAnim in AnimReferences.Build(text).Select(a => a.AnimId).Distinct())
            {
                int animId = _app.TaeAnimId(luaAnim); // script's Anim category (e.g. a100)
                string anim = ComboScript.FormatAnimId(animId);
                foreach (var (sp, frame, _) in _app.Bridge.GetSpEffectEvents(animId))
                {
                    var h = _handlerFor(sp);
                    if (h == null || h.DependsOnDistance) continue;
                    var steps = ComboSequence.Flatten(h.Body, _ => 0);
                    var chain = steps.Select(x => ComboScript.FormatAnimId(_app.TaeAnimId(x.AnimId))).ToList();
                    if (chain.Count == 0) continue;
                    // The keyword says how the previous anim ends: at its JumpTable 122 when this one is an EndureAttack.
                    string Kw(int i) => steps[i].IsEndureAttack ? "EndureAttack" : "EnemyComboAtk";
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"# SpEffect interrupt, from your files:\n");
                    sb.Append($"# {anim} has a SpEffect {_app.SpEffectText(sp)} event at frame {frame:0}. Goal.Interrupt (line {h.Line + 1}) handles it")
                      .Append(ComboSequence.ContainsClear(h.Body) ? " with ClearSubGoal + a new combo,\n" : " with a new combo,\n");
                    sb.Append($"# so {anim} is cut at frame {frame:0} and {string.Join(" → ", chain)} plays next.\n");
                    sb.Append($"EnemyComboAtk {anim}\n");
                    string mode = steps[0].InterruptCutFlag switch { ComboScript.EnemyComboAtkFlag => " ComboRepeat", ComboScript.EndureAttackFlag => " EndureAttack", _ => "" };
                    sb.Append($"SpEffect {sp}{mode} {chain[0]}\n");
                    for (int i = 1; i < chain.Count; i++) sb.Append($"{Kw(i)} {chain[i]}\n");
                    return sb.ToString();
                }
            }
            return null;
        }

        private static void DrawHelp()
        {
            ImGui.BeginChild("##sas_combo_help", new Vector2(0, 150), true);
            try
            {
                ImGui.TextWrapped("One anim per line:  <how the previous anim ends> <anim id> [start frame] [end frame]");
                // Keyword | what it does: the description wraps inside its column.
                if (ImGui.BeginTable("##sas_combo_help_t", 2, ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("kw", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("SpEffect 5060030 3060").X + 8);
                    ImGui.TableSetupColumn("what", ImGuiTableColumnFlags.WidthStretch);
                    var dim = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
                    foreach (var (kw, what) in new[]
                    {
                        ("EnemyComboAtk 3001", "previous anim is cut at its \"End If AI ComboAttack Queued\" block (JumpTable 23)"),
                        ("EndureAttack 3003", "previous anim is cut at its JumpTable 122 block, as GOAL_COMMON_EndureAttack (the short 122 window before the anim's first hit is skipped)"),
                        ("SpEffect 5060030 3060", "previous anim is cut where its SpEffect 5060030 event starts (Goal.Interrupt arm starting with AttackImmediateAction)"),
                        ("SpEffect 5358@30 3049", "same, but cut at frame 30 inside that SpEffect's active window (e.g. when a distance check passes)"),
                        ("SpEffect 3549793 EndureAttack 3052", "the arm starts with an EndureAttack: the previous anim goes on to its first JumpTable 122 from the SpEffect on (ComboRepeat: its first block 23 from the SpEffect on)"),
                        ("NoCancel 3016", "previous anim plays to its end"),
                        ("EnemyAtk / PlayerRH / … / JumpTable 86", "other JumpTable flags (DSAS 4.9.9 names)"),
                    })
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ComboPanel.WrappedColored(Theme.Accent, kw);
                        ImGui.TableNextColumn();
                        ComboPanel.WrappedColored(dim, what);
                    }
                    ImGui.EndTable();
                }
                ImGui.TextWrapped("The keyword on the FIRST line is only used with Loop (the last anim is cut that way before restarting). " +
                                  "Comments: #, -- or //. Anim ids: 3002 or a000_003002. Click a row below to see an anim's cut points.");
            }
            finally { ImGui.EndChild(); }
        }
    }
}
