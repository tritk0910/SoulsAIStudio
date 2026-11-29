#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DSAnimStudio;
using DSAnimStudio.TaeEditor;
using ImGuiNET;
using TAE = SoulsAssetPipeline.Animation.TAE;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// Parameters panel, 2+ TAE blocks selected: the fields every selected block has (same name and type, e.g. StateInfo),
    /// edited once for all of them. One change = one undo step on the animation's undo stack (DSAS's own per-block
    /// fields stay below, unchanged).
    /// </summary>
    public sealed class MassEditPanel
    {
        private sealed record Field(string Name, TAE.Template.ParamTypes Type, IReadOnlyList<(string Key, object Value)>? Enum);

        // Text typed into a field, kept until the edit is committed (Enter / focus leaves), keyed by field name.
        private readonly Dictionary<string, string> _typing = new();
        private bool _open = true;

        public void Draw(TaeEditorScreen? screen, ref bool anyFieldFocused)
        {
            var acts = screen?.NewSelectedActions;
            if (screen == null || acts == null || acts.Count < 2) { _typing.Clear(); return; }
            var fields = CommonFields(acts);

            ImGui.SetNextItemOpen(_open, ImGuiCond.Always);
            _open = ImGui.CollapsingHeader($"Edit {acts.Count} selected blocks together###sas_massedit");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fields every selected block has (same name and type). A change is written to all of them, as one undo step.");
            if (!_open) { ImGui.Separator(); return; }

            if (fields.Count == 0)
            {
                ImGui.TextDisabled("The selected blocks have no field in common.");
                ImGui.Separator();
                return;
            }

            ImGui.Indent();
            foreach (var f in fields)
            {
                var values = acts.Select(a => ValueOf(a, f.Name)).ToList();
                bool same = values.All(v => Equals(v, values[0]));
                ImGui.PushID(f.Name);
                try { DrawField(screen, acts, f, values, same, ref anyFieldFocused); }
                finally { ImGui.PopID(); }
            }
            ImGui.Unindent();
            ImGui.Separator();
            ImGui.Spacing();
        }

        private void DrawField(TaeEditorScreen screen, List<DSAProj.Action> acts, Field f, List<object?> values, bool same, ref bool anyFieldFocused)
        {
            string label = $"{f.Type} {f.Name}";
            ImGui.PushItemWidth(128);
            try
            {
                if (f.Type == TAE.Template.ParamTypes.b)
                {
                    bool v = same && Convert.ToByte(values[0]) == 1;
                    if (!same) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.6f);
                    bool changed = ImGui.Checkbox(label, ref v);
                    if (!same) ImGui.PopStyleVar();
                    if (changed) Apply(screen, acts, f, (byte)(v ? 1 : 0));
                }
                else if (f.Enum is { Count: > 0 } entries)
                {
                    int cur = same ? entries.ToList().FindIndex(e => ValuesEqual(e.Value, values[0])) : -1;
                    string preview = cur >= 0 ? entries[cur].Key : same ? Text(values[0]) : "(mixed)";
                    ImGui.PushItemWidth(220);
                    if (ImGui.BeginCombo(label, preview))
                    {
                        for (int i = 0; i < entries.Count; i++)
                            if (ImGui.Selectable($"{entries[i].Key}##{i}", i == cur)) Apply(screen, acts, f, entries[i].Value);
                        ImGui.EndCombo();
                    }
                    ImGui.PopItemWidth();
                }
                else if (IsInt(f.Type) || f.Type == TAE.Template.ParamTypes.f32)
                {
                    string key = f.Name;
                    string shown = _typing.TryGetValue(key, out var t) ? t : same ? Text(values[0]) : "";
                    var flags = ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll
                                | (f.Type == TAE.Template.ParamTypes.f32 ? ImGuiInputTextFlags.CharsScientific : ImGuiInputTextFlags.None);
                    bool enter = ImGui.InputTextWithHint(label, same ? "" : "(mixed)", ref shown, 64, flags);
                    bool active = ImGui.IsItemActive();
                    anyFieldFocused |= active;
                    if (active) _typing[key] = shown;
                    if (enter || ImGui.IsItemDeactivatedAfterEdit())
                    {
                        _typing.Remove(key);
                        if (Parse(f.Type, shown) is { } value) Apply(screen, acts, f, value);
                    }
                    else if (!active) _typing.Remove(key);
                    if (!same)
                    {
                        ImGui.SameLine();
                        ImGui.TextDisabled("mixed: " + string.Join(", ", values.Select(Text).Distinct().Take(4)) + (values.Select(Text).Distinct().Count() > 4 ? ", ..." : ""));
                    }
                }
                else
                {
                    ImGui.TextDisabled($"{label}: " + (same ? Text(values[0]) : "(mixed)") + "  (edit per block below)");
                }
                if (f.Name == "StateInfo" && same && IsInt(f.Type)) SasHooks.ParameterRowExtras(null, f.Name, -1, Convert.ToInt32(values[0]));
            }
            finally { ImGui.PopItemWidth(); }
        }

        // ------------------------------------------------------------------ data

        private static List<Field> CommonFields(List<DSAProj.Action> acts)
        {
            var first = acts[0].Parameters?.Template;
            if (first == null) return new List<Field>();
            var result = new List<Field>();
            foreach (var p in first)
            {
                if (p.ValueToAssert != null || string.IsNullOrEmpty(p.Name) || p.NameIsUnk) continue;
                bool all = acts.All(a => a.Parameters?.Template is { } t
                                         && t.Count(q => q.Name == p.Name) == 1
                                         && t.First(q => q.Name == p.Name) is var q2 && q2.ParamType == p.ParamType && q2.ValueToAssert == null
                                         && IndexOf(a, p.Name) is int i && i < a.Parameters.Values.Count);
                if (all && result.All(r => r.Name != p.Name))
                    result.Add(new Field(p.Name, p.ParamType, p.EnumEntries?.Select(e => (e.Key, e.Value)).ToList()));
            }
            return result;
        }

        private static int IndexOf(DSAProj.Action a, string name)
        {
            var t = a.Parameters.Template;
            for (int i = 0; i < t.Count; i++) if (t[i].Name == name) return i;
            return -1;
        }

        private static object? ValueOf(DSAProj.Action a, string name)
        {
            int i = IndexOf(a, name);
            return i >= 0 && i < a.Parameters.Values.Count ? a.Parameters[i] : null;
        }

        private static bool IsInt(TAE.Template.ParamTypes t) => t is TAE.Template.ParamTypes.u8 or TAE.Template.ParamTypes.x8 or TAE.Template.ParamTypes.s8
            or TAE.Template.ParamTypes.u16 or TAE.Template.ParamTypes.x16 or TAE.Template.ParamTypes.s16
            or TAE.Template.ParamTypes.u32 or TAE.Template.ParamTypes.x32 or TAE.Template.ParamTypes.s32
            or TAE.Template.ParamTypes.u64 or TAE.Template.ParamTypes.x64 or TAE.Template.ParamTypes.s64;

        private static bool IsHex(TAE.Template.ParamTypes t) => t is TAE.Template.ParamTypes.x8 or TAE.Template.ParamTypes.x16
            or TAE.Template.ParamTypes.x32 or TAE.Template.ParamTypes.x64;

        private static string Text(object? v) => v switch
        {
            null => "?",
            float f => f.ToString("0.#####", CultureInfo.InvariantCulture),
            IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "?",
        };

        private static bool ValuesEqual(object? a, object? b)
        {
            if (a == null || b == null) return a == b;
            try { return Convert.ToDecimal(a, CultureInfo.InvariantCulture) == Convert.ToDecimal(b, CultureInfo.InvariantCulture); }
            catch (Exception) { return Equals(a, b); }
        }

        /// <summary>Typed text → value of the field's type (clamped to its range), or null when it isn't a number.</summary>
        internal static object? Parse(TAE.Template.ParamTypes type, string text)
        {
            text = text.Trim();
            if (text.Length == 0) return null;
            if (type == TAE.Template.ParamTypes.f32)
                return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : null;
            long v;
            if (IsHex(type) || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                string h = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
                if (!long.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
            }
            else if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return null;
            return ToType(type, v);
        }

        internal static object ToType(TAE.Template.ParamTypes type, long v) => type switch
        {
            TAE.Template.ParamTypes.u8 or TAE.Template.ParamTypes.x8 or TAE.Template.ParamTypes.b => (byte)Math.Clamp(v, byte.MinValue, byte.MaxValue),
            TAE.Template.ParamTypes.s8 => (sbyte)Math.Clamp(v, sbyte.MinValue, sbyte.MaxValue),
            TAE.Template.ParamTypes.u16 or TAE.Template.ParamTypes.x16 => (ushort)Math.Clamp(v, ushort.MinValue, ushort.MaxValue),
            TAE.Template.ParamTypes.s16 => (short)Math.Clamp(v, short.MinValue, short.MaxValue),
            TAE.Template.ParamTypes.u32 or TAE.Template.ParamTypes.x32 => (uint)Math.Clamp(v, uint.MinValue, uint.MaxValue),
            TAE.Template.ParamTypes.s32 => (int)Math.Clamp(v, int.MinValue, int.MaxValue),
            TAE.Template.ParamTypes.u64 or TAE.Template.ParamTypes.x64 => (ulong)Math.Max(0, v),
            TAE.Template.ParamTypes.s64 => v,
            _ => throw new NotSupportedException($"Can't set a {type} field from a number."),
        };

        /// <summary>Writes <paramref name="value"/> (converted to the field's type) into every block, as one undo step.</summary>
        private static void Apply(TaeEditorScreen screen, List<DSAProj.Action> acts, Field f, object value)
        {
            try
            {
                object typed = f.Type == TAE.Template.ParamTypes.f32 ? Convert.ToSingle(value, CultureInfo.InvariantCulture)
                    : ToType(f.Type, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                var targets = acts.ToList();
                var old = targets.Select(a => ValueOf(a, f.Name)).ToList();
                if (old.All(o => Equals(o, typed))) return;
                var anim = screen.SelectedAnim;
                screen.CurrentAnimUndoMan.NewAction(
                    doAction: () =>
                    {
                        foreach (var a in targets) Set(a, f.Name, typed);
                        anim?.SAFE_SetIsModified(true);
                    },
                    undoAction: () =>
                    {
                        for (int i = 0; i < targets.Count; i++) if (old[i] != null) Set(targets[i], f.Name, old[i]!);
                        anim?.SAFE_SetIsModified(true);
                    },
                    actionDescription: $"Set '{f.Name}' to '{Text(typed)}' on {targets.Count} blocks");
            }
            catch (Exception ex) { SasHooks.App.ReportError("Edit selected blocks", ex); }
        }

        private static void Set(DSAProj.Action a, string name, object value)
        {
            int i = IndexOf(a, name);
            if (i < 0) return;
            a.Parameters[i] = value;
            a.NewSaveParamsToBytes();
        }
    }
}
