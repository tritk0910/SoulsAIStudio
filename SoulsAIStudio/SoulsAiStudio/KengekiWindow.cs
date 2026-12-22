#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using SoulsAiStudio.Core.Lua.Analysis;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "New Act / Kengeki" (Souls AI menu, or right-click the Act / Kengeki group of the goal outline): adds an act
    /// (<c>Goal.ActNN</c>, picked by <c>Goal.Activate</c>) or a deflect-clash reaction (<c>Goal.KengekiNN</c>, picked by
    /// <c>Goal.Kengeki_Activate</c>) to the battle script open in the Lua editor in one undo step (<see cref="KengekiWriter"/>):
    /// the function (optionally walking up first with <c>Approach_Act_Flex</c>), its <c>REGIST_FUNC</c> slot, its weight in each
    /// chosen branch and an optional cooldown. Also lists what is already wrong with the table (slots overwritten, weights or
    /// registrations without a function).
    /// </summary>
    public sealed class KengekiWindow
    {
        public const string WindowName = "New Act / Kengeki##sas_kengeki";
        private static readonly string[] KengekiGoalTypes = { "Auto", "GOAL_COMMON_ComboFinal", "GOAL_COMMON_ComboRepeat", "GOAL_COMMON_ComboAttackTunableSpin" };
        private static readonly string[] ActGoalTypes = { "Auto", "GOAL_COMMON_AttackTunableSpin", "GOAL_COMMON_ComboAttackTunableSpin", "GOAL_COMMON_ComboRepeat", "GOAL_COMMON_ComboFinal", "GOAL_COMMON_Attack" };
        private string[] GoalTypes => _kind == GoalTableKind.Act ? ActGoalTypes : KengekiGoalTypes;
        private string Prefix => _kind == GoalTableKind.Act ? "Act" : "Kengeki";

        private readonly SasApp _app;
        private readonly LuaEditorPanel _editor;
        public bool IsOpen;

        private GoalTableKind _kind = GoalTableKind.Kengeki;
        private GoalTableKind _forKind;
        private OpenScript? _for;
        private long _version = -1;
        private DateTime _analyzedAt;
        private KengekiTable? _table;

        private int _slot = -1;
        private string _anims = "";
        private int _goalType;
        private int _cooldown;
        private int _anyWeight;
        private bool _anyOn;
        // Ticks/weights per existing arm, keyed by its condition + occurrence (stable while lines above it move).
        private readonly Dictionary<string, (bool On, int Weight)> _branch = new();
        private List<string> _keys = new();
        private readonly List<int> _extra = new(); // SpEffects without an arm yet
        private readonly Dictionary<int, int> _extraWeight = new();
        private string _extraText = "";
        private bool _approach;
        private float _stopDist = 3, _canRunDist = 3, _forceRunDist = 3, _walkLife = 2.5f, _runLife = 3;
        private int _runPct = 100, _guardPct;

        public KengekiWindow(SasApp app, LuaEditorPanel editor) { _app = app; _editor = editor; }

        public void Open(GoalTableKind kind = GoalTableKind.Kengeki)
        {
            IsOpen = true;
            _version = -1; // re-read and pick the first free slot again
            _slot = -1;
            SetKind(kind);
            ImGui.SetWindowFocus(WindowName);
        }

        public bool Build()
        {
            if (!IsOpen) return false;
            ImGui.SetNextWindowSize(new Vector2(470, 600), ImGuiCond.FirstUseEver);
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (!visible) return false;
                focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                Body();
            }
            catch (Exception ex) { _app.ReportError("New Kengeki", ex); }
            finally { ImGui.End(); }
            return focused;
        }

        private void Refresh(OpenScript o)
        {
            long v = o.Editor.Version;
            if (o == _for && v == _version && _forKind == _kind) return;
            if (o == _for && _forKind == _kind && _version >= 0 && (DateTime.UtcNow - _analyzedAt).TotalMilliseconds < 300) return; // typing in the editor: not every keystroke
            bool newScript = o != _for || _forKind != _kind;
            _forKind = _kind;
            _for = o;
            _version = v;
            _analyzedAt = DateTime.UtcNow;
            _table = KengekiWriter.Analyze(o.Editor.Text, _kind);
            if (newScript) { _branch.Clear(); _extra.Clear(); _extraWeight.Clear(); _goalType = 0; }
            if (_slot < 0 || newScript) _slot = _table.FirstFreeSlot;
            var seen = new Dictionary<string, int>();
            _keys = _table.Branches.Select(b =>
            {
                int n = seen.TryGetValue(b.Condition, out int c) ? c + 1 : 0;
                seen[b.Condition] = n;
                return $"{b.Condition}#{n}";
            }).ToList();
            foreach (var k in _keys) if (!_branch.ContainsKey(k)) _branch[k] = (false, 100);
            _extra.RemoveAll(id => _table.Branches.Any(b => b.SpEffectIds.Contains(id)));
        }

        private void SetKind(GoalTableKind kind)
        {
            if (kind == _kind && _for != null) return;
            _kind = kind;
            _version = -1;
            _slot = -1;
            _approach = kind == GoalTableKind.Act; // acts usually walk up first; kengeki reactions start at the clash
        }

        private string BranchLabel(KengekiBranch b)
        {
            if (_kind == GoalTableKind.Act) return b.Condition.StartsWith("else", StringComparison.Ordinal) ? b.Condition : "if " + b.Condition;
            string ids = string.Join(" / ", b.SpEffectIds.Select(id => $"{id} {_app.SpEffectDisplayName(id) ?? ""}".TrimEnd()));
            string onlyIds = string.Join(" or ", b.SpEffectIds.Select(id => $"{_table?.SpVar} == {id}"));
            return b.IsSimple || b.Condition == onlyIds ? ids : $"{ids}  [if {b.Condition}]";
        }

        private void Body()
        {
            bool act = _kind == GoalTableKind.Act;
            int k = act ? 0 : 1;
            if (ImGui.RadioButton("Act (Goal.Activate)##kg_kind_act", k == 0)) SetKind(GoalTableKind.Act);
            ImGui.SameLine();
            if (ImGui.RadioButton("Kengeki (Goal.Kengeki_Activate)##kg_kind_kg", k == 1)) SetKind(GoalTableKind.Kengeki);
            act = _kind == GoalTableKind.Act;
            var o = _editor.Active;
            if (o?.Doc == null) { ImGui.TextWrapped("Open a battle script (…_battle.lua) in the Lua editor."); return; }
            Refresh(o);
            var t = _table!;
            ImGui.TextUnformatted(o.Script.FileName);
            if (t.Error != null) { ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warn); ImGui.TextWrapped(t.Error); ImGui.PopStyleColor(); return; }
            ImGui.TextDisabled(act ? $"{t.BySlot.Count} act slots registered, {t.Branches.Count} branches setting act weights."
                                   : $"{t.BySlot.Count} kengeki slots registered, {t.Branches.Count} SpEffect branches.");

            if (t.Warnings.Count > 0 && ImGui.CollapsingHeader($"Problems in this script ({t.Warnings.Count})"))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warn);
                foreach (var w in t.Warnings) ImGui.TextWrapped("• " + w);
                ImGui.PopStyleColor();
            }
            ImGui.Separator();

            // ---- slot ----
            ImGui.SetNextItemWidth(110);
            ImGui.InputInt("Slot##kg_slot", ref _slot);
            ImGui.SameLine();
            if (ImGui.SmallButton("First free")) _slot = t.FirstFreeSlot;
            string fnName = $"{Prefix}{_slot:00}";
            string? slotProblem = _slot is < 1 or > KengekiWriter.MaxSlot ? $"Slots go from 1 to {KengekiWriter.MaxSlot} (aicommon reads no more)."
                : t.BySlot.TryGetValue(_slot, out var taken) ? $"Taken: slot {_slot} runs Goal.{taken.Function}."
                : o.Outline.Any(g => g.Name == fnName) ? $"Goal.{fnName} already exists."
                : null;
            if (slotProblem != null) { ImGui.PushStyleColor(ImGuiCol.Text, Theme.Error); ImGui.TextWrapped(slotProblem); ImGui.PopStyleColor(); }
            else ImGui.TextDisabled(t.UsedSlots.Contains(_slot)
                ? $"Goal.{fnName}. Slot {_slot} already has a weight somewhere: it will run this function from now on."
                : $"Creates Goal.{fnName}.");

            // ---- animations ----
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##kg_anims", "Animations, in order: e.g. 3002, 3016", ref _anims, 128);
            var anims = ParseIds(_anims);
            ImGui.SetNextItemWidth(300);
            _goalType = Math.Clamp(_goalType, 0, GoalTypes.Length - 1);
            ImGui.Combo("Goal type##kg_type", ref _goalType, GoalTypes, GoalTypes.Length);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(act
                ? "Auto: one animation = AttackTunableSpin; several = ComboAttackTunableSpin, then ComboRepeat, ComboFinal for the last."
                : "Auto: ComboRepeat for each animation but the last, ComboFinal for the last (one animation: ComboFinal).");
            ImGui.SetNextItemWidth(110);
            ImGui.InputInt("Cooldown (s)##kg_cool", ref _cooldown);
            _cooldown = Math.Max(0, _cooldown);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("0 = none. Otherwise SetCoolTime on the first animation: not picked again for that many seconds after it played.");

            // ---- approach ----
            ImGui.Checkbox("Approach first (Approach_Act_Flex)##kg_appr", ref _approach);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Walk / run to the player before attacking, as most acts do:\n" +
                                 "Approach_Act_Flex(ai, goal, stopDist, canRunDist, forceRunMinDist, runProbability, guardProbability, walkLife, runLife).\n" +
                                 "Distances are written as N - ai:GetMapHitRadius(TARGET_SELF).");
            if (_approach)
            {
                ImGui.Indent();
                Num("Stop at distance##kg_stop", ref _stopDist, "Stops approaching this close (m, minus its own radius): roughly the attack's reach.");
                Num("Run if farther than##kg_canrun", ref _canRunDist, "Can run when farther than this (m); closer it walks.");
                Num("Always run beyond##kg_forcerun", ref _forceRunDist, "Always runs when farther than this (m).");
                ImGui.SetNextItemWidth(110); ImGui.InputInt("Run %##kg_runpct", ref _runPct); _runPct = Math.Clamp(_runPct, 0, 100);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Chance to run (0–100) when it may run.");
                ImGui.SetNextItemWidth(110); ImGui.InputInt("Guard %##kg_guardpct", ref _guardPct); _guardPct = Math.Clamp(_guardPct, 0, 100);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Chance to walk with its guard up (0–100).");
                Num("Walk time limit (s)##kg_walklife", ref _walkLife, "Gives up walking after this many seconds.");
                Num("Run time limit (s)##kg_runlife", ref _runLife, "Gives up running after this many seconds.");
                ImGui.Unindent();
            }

            // ---- when ----
            ImGui.Separator();
            ImGui.TextUnformatted(act ? "When (branch of Goal.Activate) and weight" : "When (kengeki SpEffect) and weight");
            ImGui.TextDisabled(act ? "The weight is set at the top of the branch; the game picks one act at random by weight." : "The game picks one slot of the arm at random by weight.");
            if (ImGui.BeginTable("##kg_branches", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
                    new Vector2(0, Math.Min(act ? 320 : 260, 26 * (t.Branches.Count + _extra.Count + 2)))))
            {
                ImGui.TableSetupColumn(act ? "Branch" : "SpEffect", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Weight", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.WidthFixed, 110);
                for (int i = 0; i < t.Branches.Count; i++)
                {
                    var b = t.Branches[i];
                    var (on, w) = _branch[_keys[i]];
                    Row($"a{i}", BranchLabel(b), ref on, ref w, b.Slots.Count, $"line {b.Line + 1}",
                        act ? $"{b.Condition}  (line {b.Line + 1})\nSets: {string.Join(", ", b.Slots.Select(s => t.BySlot.TryGetValue(s, out var r) ? $"{s} ({r.Function})" : s.ToString()))}"
                            : b.IsSimple ? null : $"if {b.Condition}  (line {b.Line + 1})");
                    _branch[_keys[i]] = (on, w);
                }
                if (!act)
                    foreach (int id in _extra.ToList())
                    {
                        bool on = true; int w = _extraWeight.TryGetValue(id, out var e) ? e : 100;
                        Row($"x{id}", $"{id} {_app.SpEffectDisplayName(id) ?? ""} (new branch)", ref on, ref w, null, "", null);
                        if (!on) { _extra.Remove(id); _extraWeight.Remove(id); } else _extraWeight[id] = w;
                    }
                Row("any", act ? "Always (after the branches)" : "Every kengeki SpEffect", ref _anyOn, ref _anyWeight, null, "", act
                    ? "Set after the branches and the cooldowns are read: this act can be picked whatever branch ran."
                    : "Added after the SpEffect branches: this kengeki can be picked on any kengeki SpEffect, even where a branch picks nothing.");
                ImGui.EndTable();
            }
            if (!act)
            {
                ImGui.SetNextItemWidth(160);
                bool enter = ImGui.InputTextWithHint("##kg_extra", "Other SpEffect id", ref _extraText, 12,
                    ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.EnterReturnsTrue);
                ImGui.SameLine();
                bool okExtra = int.TryParse(_extraText.Trim(), out int extra) && extra > 0;
                ImGui.BeginDisabled(!okExtra);
                if (ImGui.Button("Add branch") || (enter && okExtra))
                {
                    int arm = t.Branches.ToList().FindIndex(b => b.SpEffectIds.Contains(extra));
                    if (arm >= 0) _branch[_keys[arm]] = (true, _branch[_keys[arm]].Weight); // it has a branch already: tick it
                    else if (!_extra.Contains(extra)) { _extra.Add(extra); _extraWeight[extra] = 100; }
                    _extraText = "";
                }
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("A kengeki SpEffect this script has no branch for yet: adds `elseif sp == id then` at the end of the chain.");
            }

            // ---- create ----
            var weights = new List<KengekiWeight>();
            for (int i = 0; i < t.Branches.Count; i++)
                if (_branch[_keys[i]] is { On: true } s) weights.Add(new KengekiWeight(t.Branches[i].SpEffectIds.FirstOrDefault(), s.Weight, t.Branches[i].Line));
            if (!act) weights.AddRange(_extra.Select(id => new KengekiWeight(id, _extraWeight[id])));
            if (_anyOn) weights.Add(new KengekiWeight(0, _anyWeight));
            string? why = slotProblem ?? (anims.Count == 0 ? "Type at least one animation id." : weights.Count == 0 ? (act ? "Tick at least one branch (or Always)." : "Tick at least one SpEffect.") :
                weights.Any(w => w.Weight <= 0) ? "Weights must be above 0." : o.Script.IsExternal || _app.Project?.IsReadOnly == true ? "This script is read-only here." : null);
            ImGui.Separator();
            ImGui.BeginDisabled(why != null);
            if (ImGui.Button($"Create Goal.{Prefix}{Math.Clamp(_slot, 0, 99):00}", new Vector2(-1, 0))) Create(o, anims, weights);
            ImGui.EndDisabled();
            if (why != null) ImGui.TextDisabled(why);
            else ImGui.TextDisabled($"Unsaved until Ctrl+S; Ctrl+Z in the editor undoes the whole {(act ? "act" : "kengeki")}.");
        }

        private void Row(string id, string label, ref bool on, ref int weight, int? slotsNow, string where, string? tooltip)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Checkbox($"{label}##kg_on{id}", ref on);
            if (tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip.Replace("%", "%%"));
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!on);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputInt($"##kg_w{id}", ref weight, 0);
            weight = Math.Max(0, weight);
            ImGui.EndDisabled();
            ImGui.TableNextColumn();
            if (slotsNow is { } n) ImGui.TextDisabled($"{n} slots, {where}");
        }

        private void Create(OpenScript o, List<int> anims, List<KengekiWeight> weights)
        {
            if (o.Editor.Version != _version) { _version = -1; _app.Notify("The script changed: check the branches and press Create again."); return; } // arm lines must match
            string old = o.Editor.Text;
            var edit = KengekiWriter.Add(old, new KengekiRequest(_slot, weights, anims,
                _goalType == 0 ? null : GoalTypes[_goalType], _cooldown,
                _approach ? new ApproachParams(_stopDist, _canRunDist, _forceRunDist, _runPct, _guardPct, _walkLife, _runLife) : null), _kind);
            if (edit.Error != null) { DSAnimStudio.ImguiOSD.DialogManager.DialogOK($"{Prefix} not added", edit.Error); return; }
            if (!SpEffectLuaLink.ApplyChangedLines(o, old, edit.Text)) { _app.Notify("The script is read-only here."); return; }
            if (edit.FunctionLine >= 0) o.Editor.GoToLine(edit.FunctionLine);
            _app.Layout.FocusEditorTabFrames = 10;
            _app.Notify($"Goal.{edit.FunctionName} added in slot {_slot} (unsaved).");
            _version = -1;
            _slot = -1; // next one: the next free slot
            _extra.Clear();
            _extraWeight.Clear();
            foreach (var k in _branch.Keys.ToList()) _branch[k] = (false, _branch[k].Weight);
            _anyOn = false;
        }

        private static void Num(string label, ref float v, string tip)
        {
            ImGui.SetNextItemWidth(110);
            ImGui.InputFloat(label, ref v, 0.1f, 1f, "%.2f");
            v = Math.Max(0, v);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }

        private static List<int> ParseIds(string s) =>
            s.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
             .Select(x => int.TryParse(x, out int v) ? v : -1).Where(v => v >= 0).ToList();
    }
}
