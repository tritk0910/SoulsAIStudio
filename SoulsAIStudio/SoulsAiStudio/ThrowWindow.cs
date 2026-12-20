#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DSAnimStudio;
using ImGuiNET;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Formats.Params;
using XMatrix = Microsoft.Xna.Framework.Matrix;
using XVector3 = Microsoft.Xna.Framework.Vector3;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Throws" (Souls AI menu): every ThrowParam row the loaded character is part of (grabs, deathblows, mikiri, ... any
    /// throw kind). Picking one plays the loaded character's side in DSAS's viewport and adds the other character (the
    /// player c0000 or another chr) playing its side on the same clock, held at the dummy poly the row names:
    /// <c>atkSorbDmyId</c> on the thrower (the receiver is put there) or <c>defSorbDmyId</c> on the receiver (the thrower
    /// is put there). Read-only: nothing is written.
    /// </summary>
    public sealed class ThrowWindow
    {
        public const string WindowName = "Throws##sas_throws";

        private readonly SasApp _app;
        public bool IsOpen;
        private bool _focus;

        private string _filter = "";
        private ThrowRow? _row;
        private ThrowPartner? _partner;
        private readonly List<ThrowPartner> _retired = new(); // taken out of their scene, GPU resources not freed yet (ThrowPartner.TryRelease)
        private string? _partnerError;
        private string? _clipError;
        private string? _otherClipError; // the other character's clip, refreshed every frame (a search can still be running)
        private string _partsText = "";
        private int _offsetFrames; // the other character starts this many frames after (or before) the loaded one

        public ThrowWindow(SasApp app) { _app = app; }

        public void Open()
        {
            IsOpen = true;
            _focus = true;
        }

        public bool Build()
        {
            _retired.RemoveAll(p => p.TryRelease());
            if (!IsOpen)
            {
                if (_partner != null) EndPreview();
                return false;
            }
            FollowDocument();
            ImGui.SetNextWindowSize(new Vector2(760, 520), ImGuiCond.FirstUseEver);
            if (_focus) { ImGui.SetNextWindowFocus(); _focus = false; }
            bool focused = false;
            bool visible = Theme.BeginOpaque(WindowName, ref IsOpen, ImGuiWindowFlags.NoCollapse);
            try
            {
                if (visible)
                {
                    focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                    Draw();
                }
            }
            finally { ImGui.End(); }
            if (!IsOpen) EndPreview();
            else UpdatePreview(); // keep posing while the window is docked behind another tab
            return focused;
        }

        private object? _doc; // the DSAS tab _row / _partner belong to
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ThrowRow> _rowOfDoc = new();

        /// <summary>
        /// Another DSAS tab came to the front: the other character leaves the old tab's scene (each tab has its own, and
        /// keeps it), and the row picked earlier in the new tab, if any, is shown again there.
        /// </summary>
        private void FollowDocument()
        {
            var doc = _app.Bridge.CurrentDocumentKey;
            if (ReferenceEquals(doc, _doc)) return;
            if (_doc != null)
            {
                _rowOfDoc.Remove(_doc);
                if (_row != null) _rowOfDoc.Add(_doc, _row);
            }
            EndPreview();
            _doc = doc;
            _row = doc != null && _rowOfDoc.TryGetValue(doc, out var r) ? r : null;
            _clipError = null;
        }

        private static void Tip(string s) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.Replace("%", "%%")); }

        private void Draw()
        {
            if (_app.Bridge.LoadedChrNumber is not int chr) { ImGui.TextDisabled("Load a character first."); return; }
            var all = _app.Bridge.ThrowRows(out string? error);
            if (all == null) { ImGui.TextColored(Theme.Warn, (error ?? "ThrowParam is not loaded.").Replace("%", "%%")); return; }
            var rows = ThrowRow.Involving(all, chr);
            if (_row != null && !rows.Contains(_row)) { _row = null; EndPreview(); }

            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled($"{ThrowRow.ChrName(chr)}: {rows.Count} ThrowParam rows. Click one: {ThrowRow.ChrName(chr)} plays its side, the other character plays " +
                               "its side on the same clock (Space / the timeline), held at the dummy poly the row names. Character 0 is the player (c0000).");
            ImGui.PopTextWrapPos();

            ImGui.SetNextItemWidth(220);
            ImGui.InputTextWithHint("##sas_throw_filter", "Filter (id, anim, kind, chr)", ref _filter, 64);
            ImGui.SameLine();
            bool turn = _app.Settings.ThrowTurnPartner;
            if (ImGui.Checkbox("Turn other 180°", ref turn)) { _app.Settings.ThrowTurnPartner = turn; _app.Settings.Save(); }
            Tip("Turns the other character around its root, for a pair that faces the wrong way.");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            ImGui.InputInt("Other starts at frame", ref _offsetFrames);
            Tip("Delays (or, negative, advances) the other character's animation, in 30 fps frames, against the loaded one.");
            if (_partner != null)
            {
                ImGui.SameLine();
                if (ImGui.Button("Remove other character")) { _row = null; EndPreview(); }
            }

            // Messages go under the table, so the rows do not move when one appears (a click would land on another row).
            var messages = new List<string>();
            if (_partnerError != null) messages.Add(_partnerError);
            if (_clipError != null) messages.Add(_clipError);
            if (_otherClipError != null) messages.Add(_otherClipError);
            if (_partner is { PartErrors.Count: > 0 }) messages.Add("Parts: " + string.Join(", ", _partner.PartErrors));
            DrawTable(rows, chr, 1 + Math.Max(1, messages.Count));
            foreach (string m in messages) ImGui.TextColored(Theme.Warn, m.Replace("%", "%%"));
            if (messages.Count == 0) ImGui.TextDisabled(_row == null ? "No row picked." : $"Row {_row.Id}: held at {HeldAt(_row)}.");
            DrawPlayerParts();
        }

        private void DrawTable(List<ThrowRow> rows, int chr, int linesBelow)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit;
            float height = Math.Max(120, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * (linesBelow + 0.3f));
            if (!ImGui.BeginTable("##sas_throw_rows", 8, flags, new Vector2(0, height))) return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Row");
            ImGui.TableSetupColumn("Role");
            ImGui.TableSetupColumn("Other");
            ImGui.TableSetupColumn("Thrower anim");
            ImGui.TableSetupColumn("Receiver anim");
            ImGui.TableSetupColumn("Held at");
            ImGui.TableSetupColumn("Kind / type");
            ImGui.TableSetupColumn("Range / condition", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            string f = _filter.Trim();
            foreach (var r in rows)
            {
                bool atk = r.AtkChrId == chr;
                int other = atk ? r.DefChrId : r.AtkChrId;
                string atkAnim = r.AtkFullAnim > 0 ? $"{ThrowRow.ChrName(r.AtkChrId)} {ThrowPartner.AnimName(r.AtkFullAnim)}" : "—";
                string defAnim = r.DefFullAnim > 0 ? $"{ThrowRow.ChrName(r.DefChrId)} {ThrowPartner.AnimName(r.DefFullAnim)}" : "—";
                string held = HeldAt(r);
                string kind = $"{r.ThrowKind} / {r.ThrowTypeId}";
                string range = $"{r.Dist:0.##} m";
                if (r.AtkSpEffect > 0) range += $", thrower has SpEffect {r.AtkSpEffect}";
                if (r.DefSpEffect > 0) range += $", receiver has SpEffect {r.DefSpEffect}";
                if (f.Length > 0 && !$"{r.Id} {atkAnim} {defAnim} {kind} {ThrowRow.ChrName(other)} {range}".Contains(f, StringComparison.OrdinalIgnoreCase)) continue;

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{r.Id}##thr{r.Id}", ReferenceEquals(r, _row), ImGuiSelectableFlags.SpanAllColumns)) Pick(r, chr);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(atk ? "throws" : "is thrown");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(ThrowRow.ChrName(other) + (other == 0 ? " (player)" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(atkAnim);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(defAnim);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(held);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(kind);
                Tip("throwKind (ThrowKindParam row) / throwTypeId (matched by the attack's AtkParam throw type)");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(range);
            }
            ImGui.EndTable();
        }

        private static string HeldAt(ThrowRow r)
        {
            if (r.AtkSorbDmyId > 0) return $"{ThrowRow.ChrName(r.AtkChrId)} dmy {r.AtkSorbDmyId}";
            if (r.DefSorbDmyId > 0) return $"{ThrowRow.ChrName(r.DefChrId)} dmy {r.DefSorbDmyId}";
            return "roots";
        }

        private void DrawPlayerParts()
        {
            if (_partsText.Length == 0) _partsText = _app.Settings.ThrowPlayerParts;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Player (c0000) parts:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(200, ImGui.GetContentRegionAvail().X - 80));
            ImGui.InputText("##sas_throw_parts", ref _partsText, 256);
            Tip("partsbnd files in parts/ that make up the player's body (c0000.chrbnd only has the skeleton and dummy polys).");
            ImGui.SameLine();
            if (ImGui.Button("Apply"))
            {
                _app.Settings.ThrowPlayerParts = _partsText.Trim();
                _app.Settings.Save();
                if (_partner is { Chr: 0 }) { var row = _row; EndPreview(); _row = row; }
            }
        }

        private void Pick(ThrowRow r, int chr)
        {
            _row = r;
            _anchor = null; // placed again on the new row's first frame
            _clipError = null;
            if (_partner == null) _partnerError = null; // try loading the other character again
            bool atk = r.AtkChrId == chr;
            long mine = atk ? r.AtkFullAnim : r.DefFullAnim;
            if (mine > 0 && !_app.Bridge.GotoAnim(mine))
                _clipError = $"{ThrowRow.ChrName(chr)} has no {ThrowPartner.AnimName(mine)} in its TAE.";
        }

        private void EndPreview()
        {
            if (_partner != null)
            {
                _partner.Dispose();
                if (!_partner.TryRelease()) _retired.Add(_partner);
            }
            _partner = null;
            _partnerError = null;
            _anchor = null;
            _otherClipError = null;
        }

        /// <summary>Loads the other character when needed and poses it on the loaded animation's clock.</summary>
        private void UpdatePreview()
        {
            if (_row is not { } r || _app.Bridge.LoadedChrNumber is not int chr) { if (_partner != null) EndPreview(); return; }
            if (_app.Bridge.ViewerModel() is not { } v) return;
            bool atk = r.AtkChrId == chr;
            int other = atk ? r.DefChrId : r.AtkChrId;
            long otherAnim = atk ? r.DefFullAnim : r.AtkFullAnim;

            if (_partner != null && (!_partner.IsAlive || _partner.Chr != other)) EndPreview();
            if (_partner == null)
            {
                if (_partnerError != null) return; // failed for this row; picking another row tries again
                var parts = other == 0
                    ? _app.Settings.ThrowPlayerParts.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    : Array.Empty<string>();
                try { _partner = ThrowPartner.Load(other, parts, out _partnerError); }
                catch (Exception ex) { _partnerError = ex.GetBaseException().Message; }
                if (_partner == null) { _partnerError ??= "The other character could not be loaded."; return; }
            }

            EditableClip? clip = null;
            _otherClipError = null;
            if (otherAnim > 0)
            {
                clip = _partner.Clip(otherAnim, chr, out string? err);
                _otherClipError = err;
            }
            float time = _app.Bridge.CurrentAnimData()?.Time ?? 0;
            float frame = clip != null ? Math.Max(0, time / clip.FrameDuration - _offsetFrames * (1f / 30f) / clip.FrameDuration) : 0;

            var mainWorld = v.Model.CurrentTransform.WorldMatrix;
            var turn = _app.Settings.ThrowTurnPartner ? XMatrix.CreateRotationY(MathF.PI) : XMatrix.Identity;
            var mainRoot = v.Container.RootMotionTransform.GetXnaMatrixFull();
            var start = XMatrix.Invert(mainRoot) * mainWorld; // where the loaded character stands at frame 0

            // The other character is placed once, on the first frame (at the dummy poly the row names, or root on
            // root); after that it only moves by its own root motion, it does not follow the dummy.
            float mainFrameDur = _app.Bridge.CurrentAnimData() is { } ad && ad.Data.FrameDuration > 0 ? ad.Data.FrameDuration : 1f / 30f;
            if (_anchor == null || time < mainFrameDur || _anchorOffset != _offsetFrames)
            {
                int dmy = r.AtkSorbDmyId > 0 ? r.AtkSorbDmyId : r.DefSorbDmyId;
                var mainDmy = dmy > 0 ? ThrowPartner.DummyLocal(v.Model, dmy) : null;
                _anchor = Anchor(r, atk, chr, other, mainDmy, clip, frame) * mainRoot;
                _anchorFrame = frame;
                _anchorOffset = _offsetFrames;
            }
            var sinceStart = RootMotion(clip, frame) * XMatrix.Invert(RootMotion(clip, _anchorFrame));
            _partner.Pose(clip, frame, sinceStart * turn * _anchor.Value * start);
            _partner.Visible = true;
        }

        private XMatrix? _anchor;     // the other's root at the anchor frame, relative to the loaded character's root then
        private float _anchorFrame;   // the other's clip frame when the anchor was taken
        private int _anchorOffset;

        /// <summary>
        /// Where the other character's root goes, relative to the loaded character's root, on the current frame:
        /// the receiver at the thrower's dummy, the thrower placed so its dummy lands on the receiver's root, or root on root.
        /// </summary>
        private XMatrix Anchor(ThrowRow r, bool atk, int chr, int other, XMatrix? mainDmy, EditableClip? clip, float frame)
        {
            int holderDmy = r.AtkSorbDmyId > 0 ? r.AtkSorbDmyId : r.DefSorbDmyId;
            if (holderDmy <= 0) return XMatrix.Identity;
            bool mainHolds = (r.AtkSorbDmyId > 0) == atk;
            if (mainHolds)
            {
                // the dummy is model-local (it moves with the loaded character's root)
                if (mainDmy == null) _clipError ??= $"{ThrowRow.ChrName(chr)} has no dummy poly {holderDmy}.";
                return mainDmy is { } m ? Upright(m) : XMatrix.Identity;
            }
            _partner!.Pose(clip, frame, XMatrix.Identity);
            var pd = _partner.DummyLocal(holderDmy);
            if (pd == null) _clipError ??= $"{ThrowRow.ChrName(other)} has no dummy poly {holderDmy}.";
            return XMatrix.Invert(pd is { } pm ? Upright(pm) : XMatrix.Identity);
        }

        /// <summary>A dummy poly's position and its heading on the ground (characters stay upright).</summary>
        private static XMatrix Upright(XMatrix m)
        {
            var fwd = XVector3.TransformNormal(XVector3.Forward, m);
            float yaw = fwd.X * fwd.X + fwd.Z * fwd.Z > 1e-8f ? MathF.Atan2(-fwd.X, -fwd.Z) : 0;
            return XMatrix.CreateRotationY(yaw) * XMatrix.CreateTranslation(m.Translation);
        }

        private static XMatrix RootMotion(EditableClip? clip, float frame)
        {
            if (clip?.RootMotion is not { Length: > 0 } rm) return XMatrix.Identity;
            int i = Math.Clamp((int)frame, 0, rm.Length - 1);
            int j = Math.Min(i + 1, rm.Length - 1);
            var s = Vector4.Lerp(rm[i], rm[j], Math.Clamp(frame - i, 0, 1));
            return SoulsAssetPipeline.Animation.NewBlendableTransform.FromRootMotionSample(s).GetXnaMatrixFull();
        }
    }
}
