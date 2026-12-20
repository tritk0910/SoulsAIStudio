#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DSAnimStudio;
using DSAnimStudio.TaeEditor;
using SoulsAiStudio.Core.Formats.Params;

namespace SoulsAiStudio.App
{
    /// <summary>ThrowParam rows from DSAS's loaded gameparam (raw row bytes at <see cref="SekiroParamOffsets"/>), for the Throws window. Sekiro only.</summary>
    public sealed partial class DsasBridge
    {
        private (object Param, List<ThrowRow> Rows)? _throwRows;

        /// <summary>Character number of the loaded anibnd (c5400.anibnd.dcx â†’ 5400), null when none.</summary>
        public int? LoadedChrNumber => LoadedAnibnd is { } p ? ThrowRow.ChrNumber(Path.GetFileName(p)) : null;

        /// <summary>The document (DSAS tab) in front, as an opaque key; each tab has its own scene.</summary>
        public object? CurrentDocumentKey => zzz_DocumentManager.CurrentDocument;

        private object? _throwAnimsKey;
        private Dictionary<int, List<long>> _animsBySub = new();
        private Dictionary<int, List<long>>? _throwStarts;

        /// <summary>Drops the per-TAE caches when another TAE or another set of params is in front.</summary>
        private bool ThrowAnimCaches(out DSAProj? proj, out zzz_DocumentIns? doc)
        {
            doc = zzz_DocumentManager.CurrentDocument;
            var screen = doc?.EditorScreen;
            proj = screen != null && screen.IsFileOpen ? screen.Proj : null;
            if (doc == null || proj == null) return false;
            var key = (proj, doc.ParamManager?.GetParam("AtkParam_Npc"));
            if (!Equals(key, _throwAnimsKey))
            {
                _throwAnimsKey = key;
                _animsBySub = new Dictionary<int, List<long>>();
                foreach (var cat in proj.SAFE_GetAllAnimCategories())
                    foreach (var a in cat.SAFE_GetAnimations())
                    {
                        if (a.IS_DUMMY_ANIM) continue;
                        long full = a.SplitID.GetFullID(proj);
                        int sub = (int)(full % 1_000_000);
                        if (!_animsBySub.TryGetValue(sub, out var list)) _animsBySub[sub] = list = new List<long>();
                        list.Add(full);
                    }
                _throwStarts = null;
            }
            return true;
        }

        /// <summary>Full IDs of the loaded TAE's animations with sub ID <paramref name="sub"/>, in any category (4100 â†’ a000_004100, a100_004100).</summary>
        public IReadOnlyList<long> ThrowAnimsWithSubId(int sub)
        {
            try { return ThrowAnimCaches(out _, out _) && _animsBySub.TryGetValue(sub, out var l) ? l : Array.Empty<long>(); }
            catch (Exception) { return Array.Empty<long>(); }
        }

        /// <summary>
        /// The loaded TAE's animations with an attack that starts a throw (AtkParam_Npc <c>throwFlag</c> 1 / 3), by the
        /// throw type it starts (<c>throwTypeId</c>, matched with ThrowParam's): the grab hits. TAE judge ID â†’ BehaviorParam
        /// of the loaded NPC â†’ AtkParam_Npc, the way DSAS's hitbox simulation resolves AttackBehavior / CommonBehavior;
        /// the flag is read raw (DSAS's AtkParam reader skips it). Null while that can't be resolved (params, NpcParam).
        /// </summary>
        public IReadOnlyDictionary<int, List<long>>? ThrowStarts()
        {
            try
            {
                if (!ThrowAnimCaches(out var proj, out var doc) || proj == null || doc?.ParamManager is not { } pm) return null;
                if (_throwStarts != null) return _throwStarts;
                var npc = doc.EditorScreen?.Graph?.ViewportInteractor?.CurrentModel?.NpcParam;
                var atkParam = pm.GetParam("AtkParam_Npc");
                if (npc == null || atkParam == null || pm.BehaviorParam is not { IsEmpty: false }) return null;
                if (atkParam.DetectedSize >= 0 && atkParam.DetectedSize < SekiroParamOffsets.AtkRowSize) return null;
                var atkRows = new Dictionary<int, SoulsFormats.PARAM_Hack.Row>();
                foreach (var r in atkParam.Rows) atkRows.TryAdd(r.ID, r);
                var flagOf = new Dictionary<int, (int Flag, int Type)>();
                var starts = new Dictionary<int, List<long>>();
                foreach (var cat in proj.SAFE_GetAllAnimCategories())
                    foreach (var a in cat.SAFE_GetAnimations())
                    {
                        if (a.IS_DUMMY_ANIM) continue;
                        long full = a.SplitID.GetFullID(proj);
                        foreach (var e in a.SAFE_GetActions())
                        {
                            if (e.Type is not (1 or 5) || !e.HasInternalSimField("BehaviorJudgeID")) continue;
                            int judge = Convert.ToInt32(e.ReadInternalSimField("BehaviorJudgeID"));
                            long id = e.Type == 5 ? judge : 2_00000_000L + npc.BehaviorVariationID * 1_000L + judge;
                            if (!pm.BehaviorParam.TryGetValue(id, out var beh) || beh.RefType != ParamData.BehaviorParam.RefTypes.Attack) continue;
                            if (!flagOf.TryGetValue(beh.RefID, out var ft))
                            {
                                ft = (0, 0);
                                if (atkRows.TryGetValue(beh.RefID, out var row))
                                {
                                    var br = atkParam.GetRowReader(row);
                                    long start = br.Position;
                                    if (start + SekiroParamOffsets.AtkRowSize <= br.Length)
                                        ft = (br.GetByte(start + SekiroParamOffsets.AtkThrowFlag), br.GetUInt16(start + SekiroParamOffsets.AtkThrowTypeId));
                                }
                                flagOf[beh.RefID] = ft;
                            }
                            if (ft.Flag is not (1 or 3)) continue;
                            if (!starts.TryGetValue(ft.Type, out var list)) starts[ft.Type] = list = new List<long>();
                            if (!list.Contains(full)) list.Add(full);
                        }
                    }
                return _throwStarts = starts;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Categories (a100 â†’ 100) of the animations that start throw type <paramref name="throwType"/> (<see cref="ThrowStarts"/>); null when unknown.</summary>
        public IReadOnlySet<int>? ThrowStartCategories(int throwType) =>
            ThrowStarts() is { } s ? (s.TryGetValue(throwType, out var l) ? l.Select(a => (int)(a / 1_000_000)).ToHashSet() : new HashSet<int>()) : null;

        /// <summary>Every ThrowParam row; null + reason when the params are not there (not Sekiro, not loaded, another layout).</summary>
        public List<ThrowRow>? ThrowRows(out string? error)
        {
            error = null;
            try
            {
                var doc = zzz_DocumentManager.CurrentDocument;
                if (doc?.ParamManager == null) { error = "Load a character first."; return null; }
                if (doc.GameRoot.GameType != SoulsAssetPipeline.SoulsGames.SDT) { error = "ThrowParam is read for Sekiro only."; return null; }
                var param = doc.ParamManager.GetParam("ThrowParam");
                if (param == null) { error = "ThrowParam is not in the gameparam."; return null; }
                if (_throwRows is { } c && ReferenceEquals(c.Param, param)) return c.Rows;
                if (param.DetectedSize >= 0 && param.DetectedSize < SekiroParamOffsets.ThrowRowSize) { error = $"ThrowParam rows are {param.DetectedSize} bytes, not Sekiro's {SekiroParamOffsets.ThrowRowSize}."; return null; }
                var rows = new List<ThrowRow>();
                foreach (var r in param.Rows)
                {
                    var br = param.GetRowReader(r);
                    long start = br.Position;
                    if (start + SekiroParamOffsets.ThrowRowSize > br.Length) continue;
                    rows.Add(ThrowRow.Read(r.ID, br.GetBytes(start, SekiroParamOffsets.ThrowRowSize)));
                }
                _throwRows = (param, rows);
                return rows;
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; return null; }
        }
    }
}
