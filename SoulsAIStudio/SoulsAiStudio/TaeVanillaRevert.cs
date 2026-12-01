#nullable enable
// Revert to the game's TAE, after Smithbox 3.0's Time Act Editor (Framework/TimeActRevert.cs, TimeActRevertActions.cs;
// https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md).
using System;
using System.Collections.Generic;
using System.Linq;
using DSAnimStudio;
using DSAnimStudio.TaeEditor;
using SoulsAiStudio.Core.Tae;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// Puts events of the selected animation back as the game's anibnd has them (see <see cref="TaeVanilla"/>). Each call is
    /// one step of DSAS's per-animation undo (Ctrl+Z): <see cref="TaeUndoableAction_Anim"/> snapshots the whole animation
    /// before the change, so undo needs no code of its own. The animation is marked modified, so the normal (safe) save
    /// writes it. Only the animation shown in the graph can be changed: DSAS's undo records that one.
    /// </summary>
    public sealed class TaeVanillaRevert
    {
        private readonly SasApp _app;

        public TaeVanillaRevert(SasApp app) => _app = app;

        private TaeVanilla V => _app.Vanilla;

        /// <summary>The selected animation compared with the game, when it is also the one in the graph (else null).</summary>
        private (TaeEditorScreen Screen, DSAProj Proj, TaeVanilla.CurrentAnim Cur)? Target()
        {
            var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
            var proj = screen?.Proj;
            var cur = V.Current;
            if (screen == null || proj == null || cur == null || cur.Vanilla == null || cur.Match == null) return null;
            if (!ReferenceEquals(screen.SelectedAnim, cur.Anim) || !ReferenceEquals(screen.Graph?.AnimRef, cur.Anim)) return null;
            return (screen, proj, cur);
        }

        /// <summary>Index of <paramref name="act"/> in the compared event list, or -1.</summary>
        private static int IndexOf(TaeVanilla.CurrentAnim cur, DSAProj.Action act)
        {
            for (int i = 0; i < cur.Actions.Count; i++)
                if (ReferenceEquals(cur.Actions[i], act)) return i;
            return -1;
        }

        public TaeVanillaStatus? StatusOf(DSAProj.Action act)
        {
            var t = Target();
            if (t == null) return null;
            int i = IndexOf(t.Value.Cur, act);
            return i < 0 ? null : t.Value.Cur.Match!.StatusOf(i);
        }

        // ---------- modified events ----------

        /// <summary>Of <paramref name="acts"/>, the ones the game has in another form.</summary>
        public List<DSAProj.Action> Revertible(IEnumerable<DSAProj.Action> acts)
        {
            var t = Target();
            if (t == null) return new();
            var cur = t.Value.Cur;
            return acts.Where(a => IndexOf(cur, a) is int i && i >= 0 && cur.Match!.StatusOf(i) == TaeVanillaStatus.Modified).ToList();
        }

        /// <summary>Times, Unk04 and parameters of each modified event back to the game's (one undo step).</summary>
        public void RevertEvents(IEnumerable<DSAProj.Action> acts)
        {
            if (Target() is not { } t) return;
            var cur = t.Cur;
            var pairs = Revertible(acts).Select(a => (Act: a, Game: cur.Vanilla![cur.Match!.VanillaIndex[IndexOf(cur, a)]])).ToList();
            if (pairs.Count == 0) return;
            var anim = cur.Anim;
            t.Screen.CurrentAnimUndoMan.NewAction(() =>
            {
                foreach (var (act, game) in pairs) SetFrom(act, game, t.Proj);
                anim.SAFE_SetIsModified(true);
            }, () => { }, pairs.Count == 1 ? $"Revert {Name(pairs[0].Act)} to the game's" : $"Revert {pairs.Count} actions to the game's");
            _app.Notify(pairs.Count == 1 ? "Reverted 1 action to the game's version (Ctrl+Z to undo)." : $"Reverted {pairs.Count} actions to the game's version (Ctrl+Z to undo).");
        }

        // ---------- added events ----------

        /// <summary>Of <paramref name="acts"/>, the ones the game doesn't have.</summary>
        public List<DSAProj.Action> Added(IEnumerable<DSAProj.Action> acts)
        {
            var t = Target();
            if (t == null) return new();
            var cur = t.Value.Cur;
            return acts.Where(a => IndexOf(cur, a) is int i && i >= 0 && cur.Match!.StatusOf(i) == TaeVanillaStatus.Added).ToList();
        }

        /// <summary>Deletes events the game doesn't have (one undo step).</summary>
        public void RemoveAdded(IEnumerable<DSAProj.Action> acts)
        {
            if (Target() is not { } t) return;
            var remove = Added(acts);
            if (remove.Count == 0) return;
            var anim = t.Cur.Anim;
            t.Screen.CurrentAnimUndoMan.NewAction(() =>
            {
                foreach (var a in remove) anim.SAFE_RemoveAction(a);
                anim.SAFE_SetIsModified(true);
            }, () => { }, remove.Count == 1 ? $"Remove {Name(remove[0])} (not in the game)" : $"Remove {remove.Count} actions not in the game");
            t.Screen.NewSelectedActions = t.Screen.NewSelectedActions.Where(a => !remove.Contains(a)).ToList();
        }

        // ---------- removed events ----------

        /// <summary>Adds back the game's event <paramref name="vanillaIndex"/> where it was among the kept events (one undo step).</summary>
        public void RestoreRemoved(int vanillaIndex)
        {
            if (Target() is not { } t) return;
            var cur = t.Cur;
            if (!cur.Match!.Removed.Contains(vanillaIndex)) return;
            var game = cur.Vanilla![vanillaIndex];
            int at = TaeRevertPlan.RestoreIndex(cur.Match, vanillaIndex);
            var anim = cur.Anim;
            DSAProj.Action? added = null;
            t.Screen.CurrentAnimUndoMan.NewAction(() =>
            {
                added = NewAction(game, anim, t.Proj, preferredTrackOf: null);
                var list = anim.SAFE_GetActions();
                list.Insert(Math.Clamp(at, 0, list.Count), added);
                anim.SAFE_SetActions(list);
                TaeTrackTools.NameUnnamedTracks(anim, t.Proj);
                anim.SAFE_SetIsModified(true);
            }, () => { }, $"Restore {EventName(t.Proj, game.Type)} from the game");
            if (added != null) t.Screen.NewSelectedActions = new() { added };
        }

        // ---------- whole animation ----------

        /// <summary>
        /// The selected animation's events become the game's, in the game's order (one undo step). Events the game also has
        /// keep their action object and row; the others are removed or added; empty rows are dropped.
        /// </summary>
        public void RevertAnimation()
        {
            if (Target() is not { } t) return;
            var cur = t.Cur;
            if (!cur.Match!.AnyChange) return;
            var plan = TaeRevertPlan.RevertAnimation(cur.Match, cur.Vanilla!.Count);
            var anim = cur.Anim;
            var actions = cur.Actions;
            var vanilla = cur.Vanilla;
            t.Screen.CurrentAnimUndoMan.NewAction(() =>
            {
                var list = new List<DSAProj.Action>(plan.Count);
                foreach (var step in plan)
                {
                    var game = vanilla[step.VanillaIndex];
                    if (step.CurrentIndex is int i)
                    {
                        SetFrom(actions[i], game, t.Proj);
                        list.Add(actions[i]);
                    }
                    else list.Add(NewAction(game, anim, t.Proj, preferredTrackOf: list));
                }
                anim.SAFE_SetActions(list);
                TaeTrackTools.RemoveEmptyTracks(anim);
                TaeTrackTools.NameUnnamedTracks(anim, t.Proj);
                anim.SAFE_SetIsModified(true);
            }, () => { }, $"Revert {cur.Name} to the game's");
            t.Screen.NewSelectedActions = new();
            _app.Notify($"{cur.Name}: events reverted to the game's version (Ctrl+Z to undo).");
        }

        public bool CanRevertAnimation => Target() is { } t && t.Cur.Match!.AnyChange;

        // ---------- block right-click popup ----------

        private const string PopupId = "##sas_revert_popup";
        private DSAProj.Action? _popupFor;
        private bool _openPopup;

        /// <summary>Right-click on a graph block: offer the popup when the block differs from the game (else DSAS's click only).</summary>
        public void RequestPopup(DSAProj.Action act)
        {
            if (StatusOf(act) is not (TaeVanillaStatus.Modified or TaeVanillaStatus.Added)) return;
            _popupFor = act;
            _openPopup = true;
        }

        /// <summary>Every frame from SasApp.Build. Acts on the selection when the clicked block is part of it, else on that block.</summary>
        public void DrawPopup()
        {
            if (_openPopup) { ImGuiNET.ImGui.OpenPopup(PopupId); _openPopup = false; }
            if (!ImGuiNET.ImGui.BeginPopup(PopupId)) return;
            try
            {
                var screen = zzz_DocumentManager.CurrentDocument?.EditorScreen;
                if (_popupFor is not { } act || screen == null) { ImGuiNET.ImGui.CloseCurrentPopup(); return; }
                List<DSAProj.Action> targets = screen.NewSelectedActions is { } sel && sel.Contains(act) ? sel.ToList() : new() { act };
                var revertible = Revertible(targets);
                var added = Added(targets);
                ImGuiNET.ImGui.TextDisabled("Compared with the game's anibnd");
                if (revertible.Count > 0 && ImGuiNET.ImGui.MenuItem(revertible.Count == 1 ? "Revert to Game" : $"Revert {revertible.Count} Actions to Game"))
                    RevertEvents(revertible);
                if (ImGuiNET.ImGui.IsItemHovered()) ImGuiNET.ImGui.SetTooltip("Times and values back to the game's version. Ctrl+Z undoes it.");
                if (added.Count > 0 && ImGuiNET.ImGui.MenuItem(added.Count == 1 ? "Remove (not in the game)" : $"Remove {added.Count} Actions (not in the game)"))
                    RemoveAdded(added);
                if (revertible.Count == 0 && added.Count == 0) ImGuiNET.ImGui.TextDisabled("Same as the game.");
            }
            finally { ImGuiNET.ImGui.EndPopup(); }
        }

        // ---------- helpers ----------

        private static void SetFrom(DSAProj.Action act, TaeEvent game, DSAProj proj)
        {
            act.StartTime = game.Start;
            act.EndTime = game.End;
            act.Unk04 = game.Unk04;
            act.ParameterBytes = game.Params.ToArray();
            if (proj.Template != null && proj.Template.TryGetValue(act.Type, out var tmpl)) act.ApplyTemplate(tmpl);
            act.RequestUpdateText();
        }

        /// <summary>
        /// A DSAS action for a game event. Row: that of an event of the same type (in <paramref name="preferredTrackOf"/>
        /// first, then the animation), else a new row.
        /// </summary>
        private static DSAProj.Action NewAction(TaeEvent game, DSAProj.Animation anim, DSAProj proj, List<DSAProj.Action>? preferredTrackOf)
        {
            var act = DSAProj.Action.FromBinary(new SoulsAssetPipeline.Animation.TAE.Action(game.Start, game.End, game.Type, game.Unk04, game.Params.ToArray()));
            int track = preferredTrackOf?.FirstOrDefault(a => a.Type == game.Type && a.TrackIndex >= 0)?.TrackIndex
                        ?? anim.SAFE_GetActions().FirstOrDefault(a => a.Type == game.Type && a.TrackIndex >= 0)?.TrackIndex
                        ?? -1;
            if (track < 0)
            {
                track = anim.SAFE_GetActionTrackCount();
                anim.SAFE_EnsureMinimumActionTrackCount(track + 1);
            }
            act.TrackIndex = track;
            if (proj.Template != null && proj.Template.TryGetValue(act.Type, out var tmpl)) act.ApplyTemplate(tmpl);
            act.RequestUpdateText();
            return act;
        }

        private static string Name(DSAProj.Action act) => act.Template?.Name ?? $"Event {act.Type}";

        private static string EventName(DSAProj proj, int type) =>
            proj.Template != null && proj.Template.TryGetValue(type, out var t) && !string.IsNullOrEmpty(t.Name) ? t.Name : $"Event {type}";
    }
}
