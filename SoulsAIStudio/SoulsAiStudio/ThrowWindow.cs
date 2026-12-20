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
    /// is put there). The held-at dummy poly can be moved / copied to a new one and saved to the mod (ThrowDummyEdits).
    /// </summary>
    public sealed class ThrowWindow
    {
        public const string WindowName = "Throws##sas_throws";

        private readonly SasApp _app;
        private readonly ThrowDummyEdits _edits;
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

        public ThrowWindow(SasApp app) { _app = app; _edits = new ThrowDummyEdits(app); }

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
            SyncRows();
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
        private int? _chrOfRow; // the character _row was picked for
        private readonly Dictionary<int, string> _rowIdOfChr = new(); // the row picked for each character, kept across tab switches
        private bool _restorePending; // pick that character's row again once its rows are listed
        private List<ThrowRow>? _rows; // rows of the loaded character (with the held-at edits), this frame
        private string? _rowsError;

        /// <summary>
        /// Another DSAS tab came to the front: the other character leaves the old tab's scene (each tab has its own, and
        /// keeps it), and the row picked earlier for the new tab's character, if any, is picked again there.
        /// </summary>
        private void FollowDocument()
        {
            var doc = _app.Bridge.CurrentDocumentKey;
            if (ReferenceEquals(doc, _doc)) return;
            Remember();
            EndPreview();
            _doc = doc;
            _row = null;
            _chrOfRow = null;
            _restorePending = true;
            _clipError = null;
        }

        private void Remember()
        {
            if (_chrOfRow is not int c) return;
            if (_row != null) _rowIdOfChr[c] = _row.Key;
            else _rowIdOfChr.Remove(c);
        }

        /// <summary>Lists the loaded character's rows and keeps <see cref="_row"/> on the same row ID (also after another character is loaded and back).</summary>
        private void SyncRows()
        {
            _rows = null;
            _rowsError = null;
            if (_app.Bridge.LoadedChrNumber is not int chr) return;
            var all = _app.Bridge.ThrowRows(out _rowsError);
            if (all == null) return;
            _rows = ThrowRow.Involving(all, chr).Select(_edits.Row)
                .SelectMany(r => ThrowRow.Variants(r, chr, _app.Bridge.ThrowAnimsWithSubId, _app.Bridge.ThrowStartCategories)).ToList();
            if (_chrOfRow is int c && c != chr)
            {
                // another character was loaded in this tab
                Remember();
                EndPreview();
                _row = null;
                _chrOfRow = null;
                _restorePending = true;
            }
            if (_restorePending)
            {
                _restorePending = false;
                if (_row == null && _rowIdOfChr.TryGetValue(chr, out string? key) && _rows.FirstOrDefault(x => x.Key == key) is { } again)
                    Pick(again, chr, onlyIfNotShown: true);
            }
            if (_row != null)
            {
                var same = _rows.FirstOrDefault(x => x.Key == _row.Key);
                if (same == null) { _row = null; EndPreview(); }
                else _row = same; // a new instance when the params were read again or the row was edited
            }
        }

        private static void Tip(string s) { if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.Replace("%", "%%")); }

        private void Draw()
        {
            if (_app.Bridge.LoadedChrNumber is not int chr) { ImGui.TextDisabled("Load a character first."); return; }
            if (_rows is not { } rows) { ImGui.TextColored(Theme.Warn, (_rowsError ?? "ThrowParam is not loaded.").Replace("%", "%%")); return; }

            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled($"{ThrowRow.ChrName(chr)}: {rows.Count} ThrowParam rows. Click one: {ThrowRow.ChrName(chr)} plays its side, the other character plays " +
                               "its side on the same clock (Space / the timeline), held at the dummy poly the row names. Character 0 is the player (c0000). " +
                               "An enemy side with no category of its own (a000 in the row) is listed once per category its TAE has the animation in (a000, a100 for a second phase); " +
                               "a thrower keeps the categories whose grab starts the row's throw type (hover the thrower anim).");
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
            int heldLines = _row != null && HolderDummy(_row) > 0 ? 5 : 0;
            DrawTable(rows, chr, 2 + Math.Max(1, messages.Count) + heldLines);
            foreach (string m in messages) ImGui.TextColored(Theme.Warn, m.Replace("%", "%%"));
            if (messages.Count == 0) ImGui.TextDisabled(_row == null ? "No row picked." : $"Row {_row.Id}: held at {HeldAt(_row)}.");
            if (heldLines > 0) DrawHeldAt(_row!, chr);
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
                if (_edits.RowChanged(r.Id)) held += " *";
                string kind = $"{r.ThrowKind} / {r.ThrowTypeId}";
                string range = $"{r.Dist:0.##} m";
                if (r.AtkSpEffect > 0) range += $", thrower has SpEffect {r.AtkSpEffect}";
                if (r.DefSpEffect > 0) range += $", receiver has SpEffect {r.DefSpEffect}";
                if (f.Length > 0 && !$"{r.Id} {atkAnim} {defAnim} {kind} {ThrowRow.ChrName(other)} {range}".Contains(f, StringComparison.OrdinalIgnoreCase)) continue;

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{r.Id}##thr{r.Key}", _row?.Key == r.Key, ImGuiSelectableFlags.SpanAllColumns)) Pick(r, chr);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(atk ? "throws" : "is thrown");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(ThrowRow.ChrName(other) + (other == 0 ? " (player)" : ""));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(atkAnim);
                if (atk && ImGui.IsItemHovered()) ThrowStartsTip(r.ThrowTypeId);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(defAnim);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(held);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(kind);
                Tip("throwKind (ThrowKindParam row) / throwTypeId (matched by the attack's AtkParam throw type)");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(range);
            }
            ImGui.EndTable();
        }

        private void ThrowStartsTip(int throwType)
        {
            var starts = _app.Bridge.ThrowStarts();
            ImGui.SetTooltip((starts == null
                ? "Which attacks start this throw is not known yet (params / NpcParam not loaded)."
                : starts.TryGetValue(throwType, out var anims) && anims.Count > 0
                    ? $"Throw type {throwType} is started by the grab hit in {string.Join(", ", anims.OrderBy(a => a).Take(12).Select(ThrowPartner.AnimName))}" +
                      $"{(anims.Count > 12 ? ", ..." : "")} (AtkParam_Npc throwFlag \"start throw\"). The row's animation plays in that category."
                    : $"No attack of this character starts throw type {throwType} (AtkParam_Npc throwFlag \"start throw\" + throwTypeId).").Replace("%", "%%"));
        }

        private static string HeldAt(ThrowRow r)
        {
            if (r.AtkSorbDmyId > 0) return $"{ThrowRow.ChrName(r.AtkChrId)} dmy {r.AtkSorbDmyId}";
            if (r.DefSorbDmyId > 0) return $"{ThrowRow.ChrName(r.DefChrId)} dmy {r.DefSorbDmyId}";
            return "roots";
        }

        // ---------------------------------------------------------------- held at: dummy poly editor

        private string _weaponsText = "";
        private int _newDummyId = -1;
        private string? _heldStatus;
        private bool _heldStatusWarn;

        private static int HolderDummy(ThrowRow r) => r.AtkSorbDmyId > 0 ? r.AtkSorbDmyId : r.DefSorbDmyId;
        private static int HolderChr(ThrowRow r) => r.AtkSorbDmyId > 0 ? r.AtkChrId : r.DefChrId;

        /// <summary>The DSAS model of the character that holds the other in row <paramref name="r"/> (the loaded one or the partner); null when it is not shown.</summary>
        private Model? HolderModel(ThrowRow r, int chr)
        {
            bool mainHolds = (r.AtkSorbDmyId > 0) == (r.AtkChrId == chr);
            if (mainHolds) return _app.Bridge.ViewerModel()?.Model;
            return _partner is { } p && p.IsAlive ? p.Main : null;
        }

        private void Status(string text, bool warn = false) { _heldStatus = text; _heldStatusWarn = warn; }

        /// <summary>Move a shared dummy itself (for every row that uses it) instead of copying it for the picked row.</summary>
        private bool _editSharedDummy;

        /// <summary>
        /// The edit a drag on row <paramref name="r"/>'s held-at dummy goes to: the dummy's own, or, when other rows use
        /// it too (and "all rows" is off), a new dummy copied from it that only this row is pointed at.
        /// </summary>
        private ThrowDummyEdits.Edit? EditForRow(ThrowRow r, Model model, int holder, short id, int others, ref ThrowDummyEdits.Edit? edit)
        {
            if (others == 0 || _editSharedDummy) return edit ??= _edits.Begin(model, holder, id);
            if (_newDummyId <= 0 || _newDummyId > short.MaxValue)
            {
                Status($"No free dummy poly ID to copy {id} to; tick \"all rows\" to move {id} itself.", true);
                return null;
            }
            var added = _edits.AddDummy(model, holder, id, (short)_newDummyId, r, out string? err);
            if (added == null) { Status(err ?? "Could not add it.", true); return null; }
            Status($"Row {r.Id} has its own dummy poly {_newDummyId} now (a copy of {id}; the other {others} row{(others == 1 ? "" : "s")} keep {id}). Not saved yet.");
            _anchor = null;
            if (_row?.Key == r.Key) _row = _edits.Row(_row); // held at the new dummy from the next drag frame on
            return edit = added;
        }

        /// <summary>
        /// The dummy poly the row holds the other character at: move / turn it (live in the viewport), copy it to a new
        /// dummy poly that only this row uses, and write both (chrbnd + ThrowParam row) to the mod folder.
        /// </summary>
        private void DrawHeldAt(ThrowRow r, int chr)
        {
            int holder = HolderChr(r);
            short id = (short)HolderDummy(r);
            string holderName = ThrowRow.ChrName(holder);
            var model = HolderModel(r, chr);
            var edit = _edits.Get(holder, id);
            var dummy = model != null ? ThrowDummyEdits.Dummy(model, id) : null;

            var sharing = (_app.Bridge.ThrowRows(out _) ?? new List<ThrowRow>()).Select(_edits.Row)
                .Where(x => HolderChr(x) == holder && HolderDummy(x) == id).Select(x => x.Id).Distinct().ToList();
            int users = sharing.Count;
            int others = sharing.Count(x => x != r.Id);
            ImGui.Separator();
            ImGui.AlignTextToFramePadding();
            string bone = edit?.ParentBone ?? (dummy != null && model != null ? ThrowDummyEdits.ParentBoneName(model, dummy) : "?");
            ImGui.TextUnformatted($"Held at {holderName} dummy poly {id}");
            ImGui.SameLine();
            ImGui.TextDisabled($"(on bone {bone}; {users} ThrowParam row{(users == 1 ? "" : "s")} use it{(edit?.CloneFrom is short f ? $"; new, copied from {f}" : "")})".Replace("%", "%%"));
            if (model == null || dummy == null)
            {
                ImGui.TextDisabled(model == null ? $"{holderName} is not shown yet." : $"{holderName} has no dummy poly {id}.");
                for (int i = 0; i < 3; i++) ImGui.NewLine();
                return;
            }

            if (_newDummyId < 0 || ThrowDummyEdits.Dummy(model, _newDummyId) != null)
                _newDummyId = SoulsAiStudio.Core.Formats.Chr.ChrbndDummies.FreeId(model.DummyPolyMan.DummyPolyByRefID.Keys, Math.Max(id + 1, 900)) ?? -1;

            // The fields belong to the row (not to the dummy): moving a dummy that other rows use copies it to a new one
            // for this row first, so each throw keeps its own place (unless "all rows" is ticked).
            ImGui.PushID("sas_held_" + r.Key);
            var placement = edit?.Placement ?? SoulsAiStudio.Core.Formats.Chr.DummyPlacement.Of(dummy);
            var pos = placement.Position;
            ImGui.SetNextItemWidth(260);
            if (ImGui.DragFloat3("Position", ref pos, 0.002f, -50, 50, "%.3f") && EditForRow(r, model, holder, id, others, ref edit) is { } pe)
            {
                _edits.SetPosition(pe, pos);
                _edits.ApplyTo(model, holder);
            }
            Tip("Where the dummy poly is, relative to its bone (meters). Drag, or Ctrl+click to type. The other character follows on the first frame.");
            ImGui.SameLine();
            var euler = edit?.Euler ?? default;
            ImGui.SetNextItemWidth(220);
            if (ImGui.DragFloat3("Turn°", ref euler, 0.5f, -360, 360, "%.1f") && EditForRow(r, model, holder, id, others, ref edit) is { } re)
            {
                _edits.SetEuler(re, euler);
                _edits.ApplyTo(model, holder);
            }
            Tip("Turns the dummy poly from where it was: yaw, pitch, roll in degrees. Only the yaw turns the other character (it stays upright).");
            if (others > 0)
            {
                ImGui.SameLine();
                ImGui.Checkbox($"All {users} rows", ref _editSharedDummy);
                Tip(_editSharedDummy
                    ? $"Moving it moves dummy poly {id} itself, for all {users} rows that use it."
                    : $"Off: moving it first copies dummy poly {id} to a new one ({_newDummyId}) that only row {r.Id} uses, so the other {others} row{(others == 1 ? "" : "s")} keep{(others == 1 ? "s" : "")} theirs.");
            }
            ImGui.PopID();

            // a new dummy poly, so the other rows that use this one keep it
            ImGui.SetNextItemWidth(90);
            ImGui.InputInt("##sas_held_newid", ref _newDummyId, 0);
            Tip("ID of the new dummy poly (free on this character).");
            ImGui.SameLine();
            bool taken = _newDummyId <= 0 || _newDummyId > short.MaxValue || ThrowDummyEdits.Dummy(model, _newDummyId) != null;
            if (taken) ImGui.BeginDisabled();
            if (ImGui.Button($"New dummy poly from {id}"))
            {
                var added = _edits.AddDummy(model, holder, id, (short)_newDummyId, r, out string? err);
                if (added == null) Status(err ?? "Could not add it.", true);
                else
                {
                    // the copy starts where this one was put; this one goes back to how it is in the file
                    if (edit is { Saved: false, CloneFrom: null }) { edit.Original.ApplyTo(dummy); edit.Placement = edit.Original; edit.Euler = default; edit.Saved = true; }
                    Status($"Row {r.Id} is held at the new dummy poly {_newDummyId} now (not saved yet).");
                    _anchor = null;
                }
            }
            if (taken) ImGui.EndDisabled();
            Tip($"Adds dummy poly {_newDummyId} to {holderName} (a copy of {id}, same bone) and points row {r.Id} at it, so the other rows that use {id} do not move.");
            ImGui.SameLine();
            ImGui.TextDisabled(taken ? "(that ID is taken)" : "");

            bool dirty = _edits.AnyUnsaved;
            if (!dirty) ImGui.BeginDisabled();
            if (ImGui.Button("Save to mod##sas_held_save"))
            {
                try
                {
                    var notes = _edits.Save();
                    Status(string.Join("; ", notes));
                }
                catch (Exception ex) { Status("Not saved: " + ex.GetBaseException().Message, true); }
            }
            Tip($"Writes the changed dummy polys into chr\\{holderName}.chrbnd.dcx and the changed rows into param\\gameparam\\gameparam.parambnd.dcx in the mod folder (backup first).");
            ImGui.SameLine();
            if (ImGui.Button("Revert##sas_held_revert")) { _edits.Revert(model, holder); _anchor = null; Status("Unsaved changes thrown away."); }
            Tip("Throws away the changes not saved yet.");
            if (!dirty) ImGui.EndDisabled();
            ImGui.SameLine();
            if (_edits.UndoDescription is { } undo)
            {
                if (ImGui.Button("Undo save##sas_held_undo"))
                {
                    try { Status(_edits.UndoSave()); }
                    catch (Exception ex) { Status("Not undone: " + ex.GetBaseException().Message, true); }
                }
                Tip($"Puts back {undo} as they were before the last save.");
                ImGui.SameLine();
            }
            if (_heldStatus != null)
            {
                if (_heldStatusWarn) ImGui.TextColored(Theme.Warn, _heldStatus.Replace("%", "%%"));
                else ImGui.TextDisabled(_heldStatus.Replace("%", "%%"));
            }
            else ImGui.NewLine();
        }

        private void DrawPlayerParts()
        {
            if (_partsText.Length == 0) _partsText = _app.Settings.ThrowPlayerParts;
            if (_weaponsText.Length == 0) _weaponsText = _app.Settings.ThrowPlayerWeapons;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Player (c0000) parts:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(200, ImGui.GetContentRegionAvail().X - 330));
            ImGui.InputText("##sas_throw_parts", ref _partsText, 256);
            Tip("partsbnd files in parts/ that make up the player's body (c0000.chrbnd only has the skeleton and dummy polys).");
            ImGui.SameLine();
            ImGui.TextUnformatted("Weapons:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(170);
            ImGui.InputText("##sas_throw_weapons", ref _weaponsText, 128);
            Tip("Weapon partsbnds in parts/, right hand then left (WP_A_0300 = the katana). Each is put at the dummy poly its " +
                "EquipParamWeapon row's WepAbsorpPosParam names, one-handed. Empty = no weapons.");
            ImGui.SameLine();
            if (ImGui.Button("Apply"))
            {
                _app.Settings.ThrowPlayerParts = _partsText.Trim();
                _app.Settings.ThrowPlayerWeapons = _weaponsText.Trim();
                _app.Settings.Save();
                if (_partner is { Chr: 0 }) { var row = _row; EndPreview(); _row = row; }
            }
        }

        private void Pick(ThrowRow r, int chr, bool onlyIfNotShown = false)
        {
            if (_row?.Key != r.Key) { _heldStatus = null; _newDummyId = -1; } // the held-at line is about the new row
            _row = r;
            _chrOfRow = chr;
            _anchor = null; // placed again on the new row's first frame
            _clipError = null;
            if (_partner == null) _partnerError = null; // try loading the other character again
            bool atk = r.AtkChrId == chr;
            long mine = atk ? r.AtkFullAnim : r.DefFullAnim;
            // picked again after a tab switch: the tab still shows that animation, keep its time
            if (onlyIfNotShown && _app.Bridge.SelectedAnimFullId == mine) return;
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
                var weapons = other == 0
                    ? _app.Settings.ThrowPlayerWeapons.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    : Array.Empty<string>();
                try { _partner = ThrowPartner.Load(other, parts, out _partnerError, weapons); }
                catch (Exception ex) { _partnerError = ex.GetBaseException().Message; }
                if (_partner == null) { _partnerError ??= "The other character could not be loaded."; return; }
            }

            _edits.ApplyTo(v.Model, chr);
            _edits.ApplyTo(_partner.Main, other);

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
            // root); after that it only moves by its own root motion, it does not follow the dummy's bone. Moving the
            // dummy poly in the held-at editor moves that place right away.
            float mainFrameDur = _app.Bridge.CurrentAnimData() is { } ad && ad.Data.FrameDuration > 0 ? ad.Data.FrameDuration : 1f / 30f;
            int holderDmy = HolderDummy(r);
            bool mainHolds = (r.AtkSorbDmyId > 0) == atk;
            if (_anchor == null || time < mainFrameDur || _anchorOffset != _offsetFrames || _anchorDmy != holderDmy)
            {
                _anchorBoneSpace = null;
                if (holderDmy > 0)
                {
                    if (!mainHolds) _partner.Pose(clip, frame, XMatrix.Identity);
                    _anchorBoneSpace = ThrowDummyEdits.BoneSpace(mainHolds ? v.Model : _partner.Main, holderDmy);
                    if (_anchorBoneSpace == null) _clipError ??= $"{ThrowRow.ChrName(HolderChr(r))} has no dummy poly {holderDmy}.";
                }
                _anchorRoot = mainRoot;
                _anchorFrame = frame;
                _anchorOffset = _offsetFrames;
                _anchorDmy = holderDmy;
            }
            _anchor = AnchorNow(r, mainHolds, mainHolds ? v.Model : _partner.Main) * _anchorRoot;
            var sinceStart = RootMotion(clip, frame) * XMatrix.Invert(RootMotion(clip, _anchorFrame));
            _partner.Pose(clip, frame, sinceStart * turn * _anchor.Value * start);
            _partner.Visible = true;
        }

        private XMatrix? _anchor;          // the other's root at the anchor frame, relative to the loaded character's root then
        private XMatrix? _anchorBoneSpace; // the holder's dummy bone space at the anchor frame (ThrowDummyEdits.BoneSpace)
        private XMatrix _anchorRoot;       // the loaded character's root motion at the anchor frame
        private float _anchorFrame;        // the other's clip frame when the anchor was taken
        private int _anchorOffset;
        private int _anchorDmy;

        /// <summary>
        /// Where the other character's root goes, relative to the loaded character's root at the anchor frame: the
        /// receiver at the thrower's dummy, the thrower placed so its dummy lands on the receiver's root, or root on root.
        /// The dummy is the bone pose of the anchor frame with the dummy poly's placement as it is now (edits included).
        /// </summary>
        private XMatrix AnchorNow(ThrowRow r, bool mainHolds, Model holderModel)
        {
            int id = HolderDummy(r);
            if (id <= 0 || _anchorBoneSpace is not { } space) return XMatrix.Identity;
            var placement = _edits.Get(HolderChr(r), (short)id)?.Placement
                            ?? (ThrowDummyEdits.Dummy(holderModel, id) is { } d ? SoulsAiStudio.Core.Formats.Chr.DummyPlacement.Of(d) : (SoulsAiStudio.Core.Formats.Chr.DummyPlacement?)null);
            if (placement is not { } p) return XMatrix.Identity;
            var dmy = Upright(ThrowDummyEdits.LocalMatrix(p) * space);
            return mainHolds ? dmy : XMatrix.Invert(dmy);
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
