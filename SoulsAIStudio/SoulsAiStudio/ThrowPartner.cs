#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DSAnimStudio;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Formats.Params;
using SoulsFormats;
using XMatrix = Microsoft.Xna.Framework.Matrix;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// The other character of a throw (Throws window), drawn in DSAS's viewport next to the loaded one: its chrbnd model
    /// (for the player c0000 that model only has the skeleton and the dummy polys, so the body comes from the parts files
    /// listed in the window) posed every frame from one clip decoded with the Core Havok reader. DSAS only animates its main
    /// model; these have no clips of their own. DSAS disposes them when the scene is cleared (another character loaded),
    /// which <see cref="IsAlive"/> notices. UI thread only.
    /// </summary>
    public sealed class ThrowPartner : IDisposable
    {
        public int Chr { get; }
        private readonly zzz_DocumentIns _doc;
        private readonly SekiroAnimSource _source;
        private readonly List<(Model Model, int[] PoseIndexOfBone)> _models = new();
        private readonly Dictionary<long, (EditableClip? Clip, string? Error)> _clips = new();
        private SoulsAiStudio.Core.Anim.TaeHkxRedirects? _redirects;

        /// <summary>Main model: owns the dummy polys (the chrbnd's FLVER).</summary>
        public Model Main => _models[0].Model;

        /// <summary>Weapon models (the player's katana, ...), each placed at a dummy poly of <see cref="Main"/> (-1 = hidden).</summary>
        private readonly List<(Model Model, int Dummy)> _weapons = new();

        /// <summary>Parts that could not be loaded (shown in the window).</summary>
        public List<string> PartErrors { get; } = new();

        private ThrowPartner(int chr, zzz_DocumentIns doc, SekiroAnimSource source)
        {
            Chr = chr;
            _doc = doc;
            _source = source;
        }

        /// <summary>
        /// Loads character <paramref name="chr"/> (mod folder first) with the skeleton of its anibnd, plus <paramref name="parts"/>
        /// (partsbnd names in parts/, e.g. bd_m_9000) on the same skeleton. Null + reason when it cannot be shown.
        /// </summary>
        public static ThrowPartner? Load(int chr, IReadOnlyList<string> parts, out string? error, IReadOnlyList<string>? weapons = null)
        {
            error = null;
            var doc = zzz_DocumentManager.CurrentDocument;
            if (doc?.GameData == null || doc.Scene == null) { error = "No character is loaded."; return null; }
            string name = ThrowRow.ChrName(chr);
            var chrbnd = doc.GameData.ReadBinder($"/chr/{name}.chrbnd.dcx", warningOnFail: false);
            if (chrbnd == null) { error = $"{name}.chrbnd.dcx not found (mod or game chr folder)."; return null; }
            var anibnd = doc.GameData.ReadBinder($"/chr/{name}.anibnd.dcx", warningOnFail: false);
            if (anibnd == null) { error = $"{name}.anibnd.dcx not found: no skeleton."; return null; }

            SekiroAnimSource source;
            try { source = SekiroAnimSource.FromBinder(anibnd); }
            catch (Exception ex) { error = $"{name}: skeleton: {ex.Message}"; return null; }

            var skeletonOnly = new BND4();
            var skeletonFile = SekiroAnimSource.SkeletonFile(anibnd);
            foreach (var f in anibnd.Files.Where(f => ReferenceEquals(f, skeletonFile) || f.ID == SekiroAnimSource.CompendiumBinderId))
                // DSAS reads the skeleton at ID 1000000 (4000000 only in a "ver_0001" anibnd, which this copy is not)
                skeletonOnly.Files.Add(new BinderFile(f.Flags, ReferenceEquals(f, skeletonFile) ? SekiroAnimSource.SkeletonBinderId : f.ID, f.Name, f.Bytes));

            var redirects = SoulsAiStudio.Core.Anim.TaeHkxRedirects.FromBinder(anibnd);
            var partner = new ThrowPartner(chr, doc, source);
            partner._redirects = redirects;
            IBinder? texbnd = doc.GameData.FileExists($"/chr/{name}.texbnd.dcx") ? doc.GameData.ReadBinder($"/chr/{name}.texbnd.dcx", warningOnFail: false) : null;
            string extra = $"/chr/{name.Substring(0, 4)}9.texbnd.dcx";
            IBinder? extraTexbnd = doc.GameData.FileExists(extra) ? doc.GameData.ReadBinder(extra, warningOnFail: false) : null;
            if (!partner.Add(name, chrbnd, skeletonOnly, texbnd, extraTexbnd))
            {
                error = $"{name}: the model's skeleton could not be read.";
                return null;
            }
            foreach (string part in parts)
            {
                string path = $"/parts/{part}.partsbnd.dcx";
                try
                {
                    var bnd = doc.GameData.FileExists(path) ? doc.GameData.ReadBinder(path, warningOnFail: false) : null;
                    if (bnd == null) partner.PartErrors.Add($"{part}: not found");
                    else if (!bnd.Files.Any(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)))
                        partner.PartErrors.Add($"{part}: empty (no model in this partsbnd; mods do this to hide a part)");
                    else if (!partner.Add(part, bnd, skeletonOnly, null, null)) partner.PartErrors.Add($"{part}: no skeleton");
                }
                catch (Exception ex) { partner.PartErrors.Add($"{part}: {ex.GetBaseException().Message}"); }
            }
            if (weapons != null)
                for (int w = 0; w < weapons.Count && w < 2; w++)
                {
                    try { partner.AddWeapon(weapons[w], left: w == 1); }
                    catch (Exception ex) { partner.PartErrors.Add($"{weapons[w]}: {ex.GetBaseException().Message}"); }
                }
            return partner;
        }

        private bool Add(string name, IBinder bnd, IBinder skeletonOnly, IBinder? texbnd, IBinder? extraTexbnd)
        {
            var model = new Model(_doc, null, name, bnd, 0, skeletonOnly, texbnd, ignoreStaticTransforms: true, additionalTexbnd: extraTexbnd);
            var skel = model.AnimContainer?.Skeleton;
            if (skel == null || skel.Bones.Count == 0) { model.Dispose(); return false; }
            var byName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _source.Skeleton.BoneCount; i++) byName.TryAdd(_source.Skeleton.Names[i], i);
            var map = skel.Bones.Select(b => b.Name != null && byName.TryGetValue(b.Name, out int i) ? i : -1).ToArray();
            model.Name = $"{name} (throw partner)";
            lock (_doc.Scene._lock_ModelLoad_Draw)
                _doc.Scene.Models.Add(model);
            _models.Add((model, map));
            return true;
        }

        /// <summary>
        /// Adds weapon partsbnd <paramref name="name"/> (e.g. WP_A_0300) held in the right or left hand: its models 0–3, each
        /// at the dummy poly its EquipParamWeapon row's WepAbsorpPosParam names (one-handed), as DSAS's ChrAsm does.
        /// </summary>
        private void AddWeapon(string name, bool left)
        {
            name = name.Trim();
            if (name.EndsWith(".partsbnd.dcx", StringComparison.OrdinalIgnoreCase)) name = name[..^".partsbnd.dcx".Length];
            int us = name.LastIndexOf('_');
            if (us < 0 || !short.TryParse(name.AsSpan(us + 1), out short modelId)) { PartErrors.Add($"{name}: not a weapon partsbnd name (WP_A_0300)"); return; }
            var pm = _doc.ParamManager;
            var wpn = pm?.EquipParamWeapon?.Where(kv => kv.Value.EquipModelID == modelId).OrderBy(kv => kv.Key).Select(kv => kv.Value).FirstOrDefault();
            if (wpn == null) { PartErrors.Add($"{name}: no EquipParamWeapon row uses model {modelId}"); return; }
            ParamData.WepAbsorpPosParam? absorp = null;
            if (pm!.WepAbsorpPosParam != null && pm.WepAbsorpPosParam.TryGetValue(wpn.WepAbsorpPosID, out var a)) absorp = a;
            var type = left ? ParamData.WepAbsorpPosParam.NewWepAbsorpPosType.Left : ParamData.WepAbsorpPosParam.NewWepAbsorpPosType.Right;
            if (absorp == null || !absorp.NewAbsorpPos.TryGetValue(type, out var cluster)) { PartErrors.Add($"{name}: no WepAbsorpPosParam {wpn.WepAbsorpPosID}"); return; }
            int[] dummies = { cluster.Model0DummyPoly, cluster.Model1DummyPoly, cluster.Model2DummyPoly, cluster.Model3DummyPoly };

            string path = $"/parts/{name}.partsbnd.dcx";
            var bnd = _doc.GameData.FileExists(path) ? _doc.GameData.ReadBinder(path, warningOnFail: false) : null;
            if (bnd == null) { PartErrors.Add($"{name}: not found"); return; }
            for (int i = 0; i < 4; i++)
            {
                var model = new Model(_doc, null, name, bnd, modelIndex: i, null, ignoreStaticTransforms: true);
                if (model.AnimContainer == null) { model.Dispose(); continue; }
                model.Name = $"{name} #{i} (throw partner)";
                lock (_doc.Scene._lock_ModelLoad_Draw)
                    _doc.Scene.Models.Add(model);
                _weapons.Add((model, dummies[i]));
            }
        }

        /// <summary>False once DSAS cleared the scene (another character was loaded) or the document changed.</summary>
        public bool IsAlive
        {
            get
            {
                if (!ReferenceEquals(zzz_DocumentManager.CurrentDocument, _doc)) return false;
                lock (_doc.Scene._lock_ModelLoad_Draw)
                    return _doc.Scene.Models.Contains(Main);
            }
        }

        public bool Visible
        {
            set
            {
                foreach (var (m, _) in _models) m.IsVisibleByUser = value;
                foreach (var (m, _) in _weapons) m.IsVisibleByUser = value;
            }
        }

        /// <summary>
        /// The clip of animation <paramref name="fullAnim"/>, searched in the anibnds <see cref="ThrowRow.AnibndCandidates"/>
        /// lists (decoded once, then cached). Null + reason when it is not found.
        /// </summary>
        public EditableClip? Clip(long fullAnim, int? opponent, out string? error)
        {
            if (_clips.TryGetValue(fullAnim, out var c)) { error = c.Error; return c.Clip; }
            error = null;
            EditableClip? clip = null;
            long clipAnim = _redirects?.ClipOf(fullAnim) ?? fullAnim;
            long id = SekiroAnimSource.ClipBinderId(clipAnim);
            string via = clipAnim != fullAnim ? $" (plays {AnimName(clipAnim)})" : "";
            try
            {
                bool found = false;
                // the likely files first (cheap), then every anibnd of the character (the clip can be anywhere:
                // c0000's a241_511110 vs c7110 is in c0000_c1470)
                foreach (string file in ThrowRow.AnibndCandidates(Chr, clipAnim, opponent))
                    if (TryRead(file, id, fullAnim, via, ref clip, ref error)) { found = true; break; }
                if (!found)
                {
                    var scan = ScanAllAnibnds();
                    if (!scan.IsCompleted)
                    {
                        error = $"{AnimName(fullAnim)}{via}: searching every {ThrowRow.ChrName(Chr)} anibnd...";
                        return null; // not cached: asked again next frame
                    }
                    if (scan.Result.TryGetValue(id, out string? file) && TryRead(file, id, fullAnim, via, ref clip, ref error)) found = true;
                }
                if (!found) error = $"{AnimName(fullAnim)}{via} is not in any {ThrowRow.ChrName(Chr)} anibnd (mod or game chr folder).";
            }
            catch (Exception ex) { error = $"{AnimName(fullAnim)}: {ex.GetBaseException().Message}"; }
            _clips[fullAnim] = (clip, error);
            return clip;
        }

        /// <summary>Reads clip binder <paramref name="id"/> from chr/<paramref name="file"/> (mod first); false when that file does not have it.</summary>
        private bool TryRead(string file, long id, long fullAnim, string via, ref EditableClip? clip, ref string? error)
        {
            string path = "/chr/" + file;
            if (!_doc.GameData.FileExists(path)) return false;
            var bnd = _doc.GameData.ReadBinder(path, warningOnFail: false);
            var hkx = bnd?.Files.FirstOrDefault(f => f.ID == id);
            if (bnd == null || hkx == null) return false;
            var compFile = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId);
            var comp = compFile != null ? HavokAnimationReader.ReadCompendium(SekiroAnimSource.Game, compFile.Bytes) : _source.Compendium;
            clip = EditableClip.Read(SekiroAnimSource.Game, hkx.Bytes, comp, _source.Skeleton);
            if (clip == null) error = $"{file}: {AnimName(fullAnim)} could not be decoded{via}.";
            return true;
        }

        private static readonly Dictionary<string, System.Threading.Tasks.Task<Dictionary<long, string>>> _scans = new();

        /// <summary>
        /// Which file holds each binder ID, over every chr/cXXXX*.anibnd.dcx of this character (a mod file replaces the
        /// game's of the same name). Built once per game + mod folder, in the background (~44 files for c0000).
        /// </summary>
        private System.Threading.Tasks.Task<Dictionary<long, string>> ScanAllAnibnds()
        {
            string name = ThrowRow.ChrName(Chr);
            string? mod = _doc.GameData.ModengineRootPath, game = _doc.GameData.InterrootPath;
            string key = $"{name}|{game}|{mod}";
            lock (_scans)
            {
                if (!_scans.TryGetValue(key, out var task))
                    _scans[key] = task = System.Threading.Tasks.Task.Run(() => Scan(name, new[] { mod, game }));
                return task;
            }
        }

        private static Dictionary<long, string> Scan(string chrName, string?[] roots)
        {
            var where = new Dictionary<long, string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? root in roots)
            {
                string dir = root == null ? "" : System.IO.Path.Combine(root, "chr");
                if (!System.IO.Directory.Exists(dir)) continue;
                foreach (string path in System.IO.Directory.GetFiles(dir, chrName + "*.anibnd.dcx").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string file = System.IO.Path.GetFileName(path);
                    if (!seen.Add(file)) continue; // the mod's copy wins
                    try
                    {
                        foreach (var f in BND4.Read(path).Files)
                            where.TryAdd(f.ID, file);
                    }
                    catch (Exception) { } // unreadable file: skipped
                }
            }
            return where;
        }

        public static string AnimName(long full) => $"a{full / 1_000_000:D3}_{full % 1_000_000:D6}";

        /// <summary>Poses every model at <paramref name="frame"/> of <paramref name="clip"/> (null = reference pose), drawn at <paramref name="world"/>.</summary>
        public void Pose(EditableClip? clip, float frame, XMatrix world)
        {
            var skel = _source.Skeleton;
            var local = (HavokTransformData[])skel.ReferencePose.Clone();
            if (clip != null)
                for (int t = 0; t < clip.TrackCount; t++)
                {
                    int bone = clip.BoneOf(t);
                    if (bone >= 0 && bone < local.Length) local[bone] = clip.Sample(t, frame);
                }

            foreach (var (model, map) in _models)
            {
                var ms = model.AnimContainer?.Skeleton;
                if (ms == null || model.SkeletonFlver == null) continue;
                ms.CalculateFKFromLocalTransforms((i, _, _) =>
                {
                    int p = i < map.Length ? map[i] : -1;
                    if (p < 0 || p >= local.Length) return ms.Bones[i].ReferenceLocalTransform;
                    var x = local[p];
                    return new SoulsAssetPipeline.Animation.NewBlendableTransform(x.Translation, x.Scale, x.Rotation);
                });
                var flver = model.SkeletonFlver;
                lock (flver._lock_OtherSkeletonMapping)
                {
                    if (flver.OtherSkeletonThisIsMappedTo != ms) flver.MapToOtherSkeleton(ms);
                    // Bones the HKX skeleton has take its pose; bones only the FLVER has (a part's hair / cloth / extra
                    // bones) follow their parent with their reference transform. Copying only the mapped bones left those
                    // in the standing bind pose, floating where the head was.
                    flver.CalculateFKFromLocalTransforms((i, _, _) => flver.Bones[i].ReferenceLocalTransform);
                    for (int i = 0; i < flver.Bones.Count; i++) flver.CopyBoneToShaderMatrices(i);
                }
                model.CurrentTransform = model.StartTransform = new Transform(world);
            }

            // Weapons at their dummy polys, the way DSAS's ChrAsm places them for Sekiro / ER (flipped backwards).
            foreach (var (weapon, dmy) in _weapons)
            {
                var at = dmy >= 0 ? DummyLocal(Main, dmy) : null;
                var m = at is { } d ? XMatrix.CreateRotationY(MathF.PI) * d * world : XMatrix.CreateScale(0) * world;
                weapon.CurrentTransform = weapon.StartTransform = new Transform(m);
                // the weapon's own bones in their bind pose (DSAS animates them through ChrAsm, which this is not part of)
                if (weapon.SkeletonFlver is { } wf)
                    lock (wf._lock_OtherSkeletonMapping)
                    {
                        wf.CalculateFKFromLocalTransforms((i, _, _) => wf.Bones[i].ReferenceLocalTransform);
                        for (int i = 0; i < wf.Bones.Count; i++) wf.CopyBoneToShaderMatrices(i);
                    }
            }
        }

        /// <summary>Dummy poly <paramref name="id"/> relative to the character's root (after <see cref="Pose"/>); null when the model has none.</summary>
        public XMatrix? DummyLocal(int id) => DummyLocal(Main, id);

        /// <summary>Dummy poly <paramref name="id"/> of <paramref name="model"/> relative to its root; null when it has none.</summary>
        public static XMatrix? DummyLocal(Model model, int id)
        {
            var dm = model.DummyPolyMan;
            if (dm == null || !dm.NewCheckDummyPolyExists(id)) return null;
            var list = dm.GetDummyMatricesByID(id, getAbsoluteWorldPos: false);
            return list.Count > 0 ? list[0] : null;
        }

        private readonly List<Model> _toRelease = new();

        /// <summary>
        /// Takes the models out of the scene they were added to: the document they were loaded in, which may no longer be
        /// the one in front (another DSAS tab was opened or picked; that tab keeps its scene, so they must go). Their GPU
        /// resources are freed by <see cref="TryRelease"/>, which waits until that tab is in front again.
        /// </summary>
        public void Dispose()
        {
            var scene = _doc.Scene;
            foreach (var model in _models.Select(m => m.Model).Concat(_weapons.Select(w => w.Model)))
            {
                try
                {
                    bool removed = false;
                    if (scene != null)
                        lock (scene._lock_ModelLoad_Draw)
                            removed = scene.Models.Remove(model);
                    if (removed) _toRelease.Add(model);
                }
                catch (Exception) { } // a closed tab already disposed its scene and models
            }
            _models.Clear();
            _weapons.Clear();
            TryRelease();
        }

        /// <summary>
        /// Frees the removed models once that is safe; true when nothing is left. DSAS's material dispose keeps a texture
        /// only when it is in the <i>front</i> tab's texture pool: done while another tab is in front, it destroyed textures
        /// that this tab's pool still hands out, and the next load of the same parts drew nothing (only the head, whose
        /// textures come from elsewhere, was left).
        /// </summary>
        public bool TryRelease()
        {
            if (_toRelease.Count == 0) return true;
            if (!_doc.IsDisposed && !ReferenceEquals(zzz_DocumentManager.CurrentDocument, _doc)) return false;
            foreach (var model in _toRelease)
            {
                try { model.Dispose(); }
                catch (Exception) { } // the tab was closed: its pool already freed the shared textures
            }
            _toRelease.Clear();
            return true;
        }
    }
}
