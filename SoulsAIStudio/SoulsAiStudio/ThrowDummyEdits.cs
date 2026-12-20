#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DSAnimStudio;
using SoulsAiStudio.Core.Formats.Chr;
using SoulsAiStudio.Core.Formats.Params;
using SoulsFormats;
using NVector3 = System.Numerics.Vector3;
using XMatrix = Microsoft.Xna.Framework.Matrix;
using XVector3 = Microsoft.Xna.Framework.Vector3;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// Changes to the "held at" dummy polys of throws (Throws window): a dummy moved or a new one copied from it on the
    /// character that holds the other (its chrbnd), and ThrowParam rows pointed at a new dummy. Shown live on DSAS's
    /// models (the loaded one and the throw partner) by changing their dummies in memory every frame; written to the
    /// mod folder only by <see cref="Save"/> (chr\cXXXX.chrbnd.dcx, param\gameparam\gameparam.parambnd.dcx), with a
    /// backup first and one level of undo. Kept per character, so switching DSAS tabs or reloading the partner keeps
    /// them. UI thread only.
    /// </summary>
    public sealed class ThrowDummyEdits
    {
        public sealed class Edit
        {
            public required int Chr { get; init; }
            public required short Id { get; init; }
            /// <summary>Set for a new dummy: copied from the first dummy with this ID.</summary>
            public required short? CloneFrom { get; init; }
            /// <summary>Where it was when editing started (for a new dummy: where its source is).</summary>
            public required DummyPlacement Original { get; init; }
            public DummyPlacement Placement { get; set; }
            /// <summary>Rotation on top of <see cref="Original"/>'s, degrees (yaw, pitch, roll in the dummy's own axes).</summary>
            public NVector3 Euler { get; set; }
            /// <summary>Written by the last save, not changed since.</summary>
            public bool Saved { get; set; }
            public string ParentBone { get; init; } = "";
        }

        private readonly SasApp _app;
        private readonly Dictionary<(int Chr, short Id), Edit> _edits = new();
        private readonly Dictionary<int, (ThrowRow Row, bool Saved)> _rows = new();
        private List<(string Path, byte[]? Old)>? _undo;
        private string _undoText = "";

        public ThrowDummyEdits(SasApp app) { _app = app; }

        public Edit? Get(int chr, short id) => _edits.TryGetValue((chr, id), out var e) ? e : null;

        public bool AnyUnsaved => _edits.Values.Any(e => !e.Saved) || _rows.Values.Any(r => !r.Saved);

        /// <summary>The row as edited (pointed at a new dummy), else <paramref name="row"/>.</summary>
        public ThrowRow Row(ThrowRow row) =>
            _rows.TryGetValue(row.Id, out var e) ? row with { AtkSorbDmyId = e.Row.AtkSorbDmyId, DefSorbDmyId = e.Row.DefSorbDmyId } : row;

        public bool RowChanged(int rowId) => _rows.ContainsKey(rowId);

        // ---------- DSAS models ----------

        private static NewDummyPolyInfo? Info(Model model, int id) =>
            model.DummyPolyMan is { } dm && dm.NewCheckDummyPolyExists(id) && dm.NewGetDummyPolyByRefID(id) is { Count: > 0 } l ? l[0] : null;

        /// <summary>The dummy <paramref name="id"/> of <paramref name="model"/> as the FLVER has it (null when there is none).</summary>
        public static FLVER.Dummy? Dummy(Model model, int id) => Info(model, id)?.dummy;

        /// <summary>Name of the bone a dummy's placement is relative to.</summary>
        public static string ParentBoneName(Model model, FLVER.Dummy d) =>
            d.ParentBoneIndex >= 0 && model.SkeletonFlver is { } s && d.ParentBoneIndex < s.Bones.Count ? s.Bones[d.ParentBoneIndex].Name : "(none)";

        /// <summary>Puts the edits of character <paramref name="chr"/> on <paramref name="model"/> (adds the new dummies it lacks).</summary>
        public void ApplyTo(Model model, int chr)
        {
            if (model.DummyPolyMan == null) return;
            foreach (var e in _edits.Values)
            {
                if (e.Chr != chr) continue;
                var d = Dummy(model, e.Id);
                if (d == null && e.CloneFrom is short src && Dummy(model, src) is { } from)
                {
                    d = new FLVER.Dummy(from) { ReferenceID = e.Id };
                    model.DummyPolyMan.AddDummyPoly(d);
                }
                if (d != null) e.Placement.ApplyTo(d);
            }
        }

        /// <summary>
        /// The matrix that takes the dummy's own placement (<see cref="LocalMatrix"/>) to where it is on the model now:
        /// its parent bone's pose and the attach bone's motion. With it the dummy can be moved without waiting for DSAS
        /// to update its matrices.
        /// </summary>
        public static XMatrix? BoneSpace(Model model, int id)
        {
            var info = Info(model, id);
            if (info == null || model.SkeletonFlver is not { } skel) return null;
            int parent = info.dummy.ParentBoneIndex;
            var parentFk = parent >= 0 && parent < skel.Bones.Count ? skel.Bones[parent].FKMatrix : XMatrix.Identity;
            return parentFk * info.AttachMatrix;
        }

        /// <summary>A placement as a matrix, the way DSAS builds a dummy's (forward, up or world up, then position).</summary>
        public static XMatrix LocalMatrix(DummyPlacement p)
        {
            var fwd = new XVector3(p.Forward.X, p.Forward.Y, p.Forward.Z);
            var up = p.UseUpwardVector ? new XVector3(p.Upward.X, p.Upward.Y, p.Upward.Z) : XVector3.Up;
            if (fwd.LengthSquared() < 1e-12f) fwd = XVector3.Forward;
            if (up.LengthSquared() < 1e-12f) up = XVector3.Up;
            return XMatrix.CreateWorld(XVector3.Zero, XVector3.Normalize(fwd), XVector3.Normalize(up))
                   * XMatrix.CreateTranslation(p.Position.X, p.Position.Y, p.Position.Z);
        }

        // ---------- editing ----------

        /// <summary>Starts (or returns) the edit of dummy <paramref name="id"/> of character <paramref name="chr"/>, read from <paramref name="model"/>.</summary>
        public Edit? Begin(Model model, int chr, short id)
        {
            if (Get(chr, id) is { } e) return e;
            var d = Dummy(model, id);
            if (d == null) return null;
            var p = DummyPlacement.Of(d);
            return _edits[(chr, id)] = new Edit { Chr = chr, Id = id, CloneFrom = null, Original = p, Placement = p, Saved = true, ParentBone = ParentBoneName(model, d) };
        }

        /// <summary>
        /// A new dummy <paramref name="newId"/> on character <paramref name="chr"/>, copied from <paramref name="from"/>,
        /// and row <paramref name="row"/> pointed at it (on the side that holds). Null + reason when it can't be done.
        /// </summary>
        public Edit? AddDummy(Model model, int chr, short from, short newId, ThrowRow row, out string? error)
        {
            error = null;
            var src = Dummy(model, from);
            if (src == null) { error = $"{ThrowRow.ChrName(chr)} has no dummy poly {from}."; return null; }
            if (Dummy(model, newId) != null || Get(chr, newId) != null) { error = $"{ThrowRow.ChrName(chr)} already has dummy poly {newId}."; return null; }
            // start where the source is now, with the edits made to it so far
            var p = Get(chr, from)?.Placement ?? DummyPlacement.Of(src);
            var e = _edits[(chr, newId)] = new Edit { Chr = chr, Id = newId, CloneFrom = from, Original = p, Placement = p, Saved = false, ParentBone = ParentBoneName(model, src) };
            bool thrower = row.AtkSorbDmyId > 0;
            var edited = thrower ? row with { AtkSorbDmyId = newId } : row with { DefSorbDmyId = newId };
            _rows[row.Id] = (edited, false);
            ApplyTo(model, chr);
            return e;
        }

        public void SetPosition(Edit e, NVector3 position)
        {
            e.Placement = e.Placement with { Position = position };
            e.Saved = false;
        }

        public void SetEuler(Edit e, NVector3 degrees)
        {
            e.Euler = degrees;
            var o = LocalMatrix(e.Original with { Position = NVector3.Zero });
            const float k = MathF.PI / 180;
            var r = XMatrix.CreateFromYawPitchRoll(degrees.X * k, degrees.Y * k, degrees.Z * k) * o;
            var f = r.Forward;
            var u = r.Up;
            e.Placement = e.Placement with { Forward = new NVector3(f.X, f.Y, f.Z), Upward = new NVector3(u.X, u.Y, u.Z), UseUpwardVector = true };
            e.Saved = false;
        }

        /// <summary>Throws away the unsaved edits of character <paramref name="chr"/> (put back on <paramref name="model"/>) and the unsaved rows.</summary>
        public void Revert(Model? model, int chr)
        {
            foreach (var e in _edits.Values.Where(e => e.Chr == chr && !e.Saved).ToList())
            {
                if (model != null && Dummy(model, e.Id) is { } d) e.Original.ApplyTo(d);
                if (e.CloneFrom != null) _edits.Remove((e.Chr, e.Id));
                else { e.Placement = e.Original; e.Euler = default; e.Saved = true; }
            }
            foreach (var id in _rows.Where(kv => !kv.Value.Saved).Select(kv => kv.Key).ToList()) _rows.Remove(id);
        }

        // ---------- files ----------

        private string? ModDir => _app.Project is { IsReadOnly: false } p && !string.IsNullOrWhiteSpace(p.ModDir) ? p.ModDir : null;

        /// <summary>The mod folder's copy of <paramref name="relative"/> when it has one, else the game's.</summary>
        private static string? Source(string? mod, string? game, string relative)
        {
            foreach (var root in new[] { mod, game })
                if (!string.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, relative))) return Path.Combine(root, relative);
            return null;
        }

        /// <summary>Writes the unsaved edits of every character and the edited rows to the mod folder. Returns the lines to show.</summary>
        public List<string> Save()
        {
            string mod = ModDir ?? throw new IOException("This project has no mod folder to write to.");
            var doc = zzz_DocumentManager.CurrentDocument;
            string? game = doc?.GameData?.InterrootPath ?? _app.Project?.GameDir;
            var outputs = new List<(string Path, byte[] Bytes)>();

            foreach (var chr in _edits.Values.Where(e => !e.Saved).Select(e => e.Chr).Distinct().ToList())
            {
                string rel = Path.Combine("chr", ThrowRow.ChrName(chr) + ".chrbnd.dcx");
                string src = Source(mod, game, rel) ?? throw new IOException($"{rel} was not found in the mod or game folder.");
                var file = ChrbndDummies.Read(File.ReadAllBytes(src));
                var changes = _edits.Values.Where(e => e.Chr == chr && !e.Saved)
                    // a new dummy saved before is in the file now: move it
                    .Select(e => new DummyChange(e.Id, e.CloneFrom is short f && !file.Has(e.Id) ? f : null, e.Placement));
                file.Apply(changes);
                outputs.Add((Path.Combine(mod, rel), file.Write()));
            }

            var rows = _rows.Where(kv => !kv.Value.Saved).ToList();
            if (rows.Count > 0)
            {
                string rel = Path.Combine("param", "gameparam", "gameparam.parambnd.dcx");
                string src = Source(mod, game, rel) ?? throw new IOException($"{rel} was not found in the mod or game folder.");
                byte[] bnd = File.ReadAllBytes(src);
                foreach (var (_, (row, _)) in rows)
                {
                    bool thrower = row.AtkSorbDmyId > 0;
                    bnd = ParamPatch.WithThrowSorbDummy(bnd, row.Id, thrower, (short)(thrower ? row.AtkSorbDmyId : row.DefSorbDmyId));
                }
                outputs.Add((Path.Combine(mod, rel), bnd));
            }
            if (outputs.Count == 0) return ["Nothing to save."];

            foreach (var (path, _) in outputs)
                if (_app.WhyWriteIsBlocked(path) is { } why) throw new IOException($"{Path.GetFileName(path)}: {why}");
            var undo = new List<(string, byte[]?)>();
            var notes = new List<string>();
            foreach (var (path, bytes) in outputs)
            {
                undo.Add((path, File.Exists(path) ? File.ReadAllBytes(path) : null));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                _app.BackupBeforeExternalWrite(path);
                using var own = SoulsAiStudio.Core.IO.OwnWriteTrackerExtensions.Track(_app.FileWatch, path);
                SoulsAiStudio.Core.IO.AtomicFile.WriteAllBytes(path, bytes);
                notes.Add("Wrote " + path);
            }
            _undo = undo;
            _undoText = string.Join(", ", outputs.Select(o => Path.GetFileName(o.Path)));
            foreach (var e in _edits.Values) e.Saved = true;
            foreach (var id in _rows.Keys.ToList()) _rows[id] = (_rows[id].Row, true);
            return notes;
        }

        public string? UndoDescription => _undo != null ? _undoText : null;

        /// <summary>Puts back the files of the last save (deleting the ones it created). The edits stay, unsaved again.</summary>
        public string UndoSave()
        {
            if (_undo == null) return "Nothing to undo.";
            foreach (var (path, _) in _undo)
                if (_app.WhyWriteIsBlocked(path) is { } why) throw new IOException($"{Path.GetFileName(path)}: {why}");
            foreach (var (path, old) in _undo)
            {
                using var own = SoulsAiStudio.Core.IO.OwnWriteTrackerExtensions.Track(_app.FileWatch, path);
                if (old == null) File.Delete(path);
                else SoulsAiStudio.Core.IO.AtomicFile.WriteAllBytes(path, old);
            }
            string text = $"Put back {_undoText} as they were before the save.";
            _undo = null;
            foreach (var e in _edits.Values.Where(e => e.CloneFrom != null || !e.Placement.Equals(e.Original))) e.Saved = false;
            foreach (var id in _rows.Keys.ToList()) _rows[id] = (_rows[id].Row, false);
            return text;
        }
    }
}
