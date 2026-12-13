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
    /// "New Kengeki" (Souls AI menu, or right-click the Kengeki group of the goal outline): adds a deflect-clash reaction to
    /// the battle script open in the Lua editor in one undo step (<see cref="KengekiWriter"/>): <c>Goal.KengekiNN</c>, its
    /// <c>REGIST_FUNC</c> slot, its weight in the arm of each chosen kengeki SpEffect and an optional cooldown. Also lists
    /// what is already wrong with the script's kengeki table (slots overwritten, weights without a function).
    /// </summary>
    public sealed class KengekiWindow
    {
        public const string WindowName = "New Kengeki##sas_kengeki";
        private static readonly string[] GoalTypes = { "Auto", "GOAL_COMMON_ComboFinal", "GOAL_COMMON_ComboRepeat", "GOAL_COMMON_ComboAttackTunableSpin" };

        private readonly SasApp _app;
        private readonly LuaEditorPanel _editor;
        public bool IsOpen;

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

        public KengekiWindow(SasApp app, LuaEditorPanel editor) { _app = app; _editor = editor; }

        public void Open()
        {
            IsOpen = true;
            _version = -1; // re-read and pick the first free slot again
            _slot = -1;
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
            if (o == _for && v == _version) return;
            if (o == _for && _version >= 0 && (DateTime.UtcNow - _analyzedAt).TotalMilliseconds < 300) return; // typing in the editor: not every keystroke
            bool newScript = o != _for;
            _for = o;
            _version = v;
            _analyzedAt = DateTime.UtcNow;
            _table = KengekiWriter.Analyze(o.Editor.Text);
            if (newScript) { _branch.Clear(); _extra.Clear(); _extraWeight.Clear(); }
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

        /// <summary>"200200 Strong deflect (right) / 200205 …" plus the condition when it says more than sp == N.</summary>
        private string BranchLabel(KengekiBranch b)
        {
            string ids = string.Join(" / ", b.SpEffectIds.Select(id => $"{id} {_app.SpEffectDisplayName(id) ?? ""}".TrimEnd()));
            string onlyIds = string.Join(" or ", b.SpEffectIds.Select(id => $"{_table?.SpVar} == {id}"));
            return b.IsSimple || b.Condition == onlyIds ? ids : $"{ids}  [if {b.Condition}]";
        }

        private void Body()
        {
            var o = _editor.Active;
            if (o?.Doc == null) { ImGui.TextWrapped("Open a battle script (…_battle.lua) in the Lua editor."); return; }
            Refresh(o);
            var t = _table!;
            ImGui.TextUnformatted(o.Script.FileName);
            if (t.Error != null) { ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warn); ImGui.TextWrapped(t.Error); ImGui.PopStyleColor(); return; }
            ImGui.TextDisabled($"{t.BySlot.Count} kengeki slots registered, {t.Branches.Count} SpEffect branches.");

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
            string? slotProblem = _slot is < 1 or > KengekiWriter.MaxSlot ? $"Slots go from 1 to {KengekiWriter.MaxSlot} (aicommon reads no more)."
                : t.BySlot.TryGetValue(_slot, out var taken) ? $"Taken: slot {_slot} runs Goal.{taken.Function}."
                : o.Outline.Any(g => g.Name == $"Kengeki{_slot:00}") ? $"Goal.Kengeki{_slot:00} already exists."
                : null;
            if (slotProblem != null) { ImGui.PushStyleColor(ImGuiCol.Text, Theme.Error); ImGui.TextWrapped(slotProblem); ImGui.PopStyleColor(); }
            else ImGui.TextDisabled(t.UsedSlots.Contains(_slot)
                ? $"Goal.Kengeki{_slot:00}. Slot {_slot} already has a weight somewhere: it will run this function from now on."
                : $"Creates Goal.Kengeki{_slot:00}.");

            // ---- animations ----
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##kg_anims", "Animations, in order: e.g. 3002, 3016", ref _anims, 128);
            var anims = ParseIds(_anims);
            ImGui.SetNextItemWidth(260);
            ImGui.Combo("Goal type##kg_type", ref _goalType, GoalTypes, GoalTypes.Length);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Auto: ComboRepeat for each animation but the last, ComboFinal for the last (one animation: ComboFinal).");
            ImGui.SetNextItemWidth(110);
            ImGui.InputInt("Cooldown (s)##kg_cool", ref _cooldown);
            _cooldown = Math.Max(0, _cooldown);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("0 = none. Otherwise SetCoolTime on the first animation: not picked again for that many seconds after it played.");

            // ---- when ----
            ImGui.Separator();
            ImGui.TextUnformatted("When (kengeki SpEffect) and weight");
            ImGui.TextDisabled("The game picks one slot of the arm at random by weight.");
            if (ImGui.BeginTable("##kg_branches", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
                    new Vector2(0, Math.Min(260, 26 * (t.Branches.Count + _extra.Count + 2)))))
            {
                ImGui.TableSetupColumn("SpEffect", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Weight", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.WidthFixed, 110);
                for (int i = 0; i < t.Branches.Count; i++)
                {
                    var b = t.Branches[i];
                    var (on, w) = _branch[_keys[i]];
                    Row($"a{i}", BranchLabel(b), ref on, ref w, b.Slots.Count, $"line {b.Line + 1}",
                        b.IsSimple ? null : $"if {b.Condition}  (line {b.Line + 1})");
                    _branch[_keys[i]] = (on, w);
                }
                foreach (int id in _extra.ToList())
                {
                    bool on = true; int w = _extraWeight.TryGetValue(id, out var e) ? e : 100;
                    Row($"x{id}", $"{id} {_app.SpEffectDisplayName(id) ?? ""} (new branch)", ref on, ref w, null, "", null);
                    if (!on) { _extra.Remove(id); _extraWeight.Remove(id); } else _extraWeight[id] = w;
                }
                Row("any", "Every kengeki SpEffect", ref _anyOn, ref _anyWeight, null, "",
                    "Added after the SpEffect branches: this kengeki can be picked on any kengeki SpEffect, even where a branch picks nothing.");
                ImGui.EndTable();
            }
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

            // ---- create ----
            var weights = new List<KengekiWeight>();
            for (int i = 0; i < t.Branches.Count; i++)
                if (_branch[_keys[i]] is { On: true } s) weights.Add(new KengekiWeight(t.Branches[i].SpEffectIds[0], s.Weight, t.Branches[i].Line));
            weights.AddRange(_extra.Select(id => new KengekiWeight(id, _extraWeight[id])));
            if (_anyOn) weights.Add(new KengekiWeight(0, _anyWeight));
            string? why = slotProblem ?? (anims.Count == 0 ? "Type at least one animation id." : weights.Count == 0 ? "Tick at least one SpEffect." :
                weights.Any(w => w.Weight <= 0) ? "Weights must be above 0." : o.Script.IsExternal || _app.Project?.IsReadOnly == true ? "This script is read-only here." : null);
            ImGui.Separator();
            ImGui.BeginDisabled(why != null);
            if (ImGui.Button($"Create Goal.Kengeki{Math.Clamp(_slot, 0, 99):00}", new Vector2(-1, 0))) Create(o, anims, weights);
            ImGui.EndDisabled();
            if (why != null) ImGui.TextDisabled(why);
            else ImGui.TextDisabled("Unsaved until Ctrl+S; Ctrl+Z in the editor undoes the whole kengeki.");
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
                _goalType == 0 ? null : GoalTypes[_goalType], _cooldown));
            if (edit.Error != null) { DSAnimStudio.ImguiOSD.DialogManager.DialogOK("Kengeki not added", edit.Error); return; }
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

        private static List<int> ParseIds(string s) =>
            s.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
             .Select(x => int.TryParse(x, out int v) ? v : -1).Where(v => v >= 0).ToList();
    }
}
