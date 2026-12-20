#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DSAnimStudio;
using DSAnimStudio.TaeEditor;
using SoulsAssetPipeline.Animation;

namespace SoulsAiStudio.App
{
    /// <summary>
    /// "Beautify TAE": regroups the rows (action tracks) of one animation so every event of the same kind sits on one row,
    /// the top-most row that already had that kind. Kind = event type, and for ChrActionFlag (type 0 / 300) also the flag
    /// (DSAS names those rows "Flag 23: ..."). Rows end up in the order of their first row before (top stays top); rows
    /// left empty are removed. Events only move between rows of the same TrackType / TrackData, so for games where a
    /// track means something (ER/AC6 cutscene entity tracks) nothing changes meaning. Blocks never overlap on a row: an
    /// event that overlaps one already on its kind's row goes on the next row of that kind (added right below as needed).
    /// </summary>
    internal static class TaeBeautify
    {
        private readonly record struct Kind(bool HasTrack, int TrackType, TAE.ActionTrack.ActionTrackDataStruct Data, int Type, int Flag);

        private const float Touch = 0.0001f; // one block ending where the next starts is not an overlap

        /// <summary>The new rows and the row of each event, or null when the animation is already tidy.</summary>
        public sealed record Plan(List<DSAProj.ActionTrack> Tracks, Dictionary<DSAProj.Action, int> TrackOf);

        public static Plan? Make(DSAProj.Animation anim)
        {
            var tracks = anim.SAFE_GetActionTracks();
            var acts = anim.SAFE_GetActions();
            if (acts.Count == 0) return null;

            var info = acts.Select(a =>
            {
                var t = a.TrackIndex >= 0 && a.TrackIndex < tracks.Count ? tracks[a.TrackIndex] : null;
                return (Act: a, Track: t, Kind: KindOf(a, t));
            }).ToList();

            // what each existing row is "for": the kind of its first event in time
            var trackKind = new Dictionary<DSAProj.ActionTrack, Kind>();
            foreach (var g in info.Where(x => x.Track != null).GroupBy(x => x.Track!))
                trackKind[g.Key] = g.OrderBy(x => x.Act.StartTime).First().Kind;

            var groups = info.GroupBy(x => x.Kind)
                .OrderBy(g => g.Min(x => x.Track != null ? x.Act.TrackIndex : int.MaxValue))
                .ThenBy(g => g.Min(x => x.Act.StartTime));

            var newTracks = new List<DSAProj.ActionTrack>();
            var used = new HashSet<DSAProj.ActionTrack>();
            var trackOf = new Dictionary<DSAProj.Action, int>();
            foreach (var g in groups)
            {
                // rows that were already this kind keep their name / settings, top-most first
                var reusable = tracks.Where(t => trackKind.TryGetValue(t, out var k) && k == g.Key).ToList();
                var laneEnd = new List<float>(); // end time of the last block on each row of this kind
                var laneRow = new List<int>();
                foreach (var x in g.OrderBy(x => x.Act.StartTime).ThenBy(x => x.Act.TrackIndex))
                {
                    int lane = laneEnd.FindIndex(end => end <= x.Act.StartTime + Touch); // events come sorted by start
                    if (lane < 0)
                    {
                        laneEnd.Add(0);
                        lane = laneEnd.Count - 1;
                        var t = reusable.FirstOrDefault(r => !used.Contains(r)) ?? NewTrackLike(x.Track);
                        used.Add(t);
                        laneRow.Add(newTracks.Count);
                        newTracks.Add(t);
                    }
                    laneEnd[lane] = Math.Max(x.Act.EndTime, x.Act.StartTime + 2 * Touch); // a zero-length block still takes its spot
                    trackOf[x.Act] = laneRow[lane];
                }
            }

            bool same = newTracks.SequenceEqual(tracks) && acts.All(a => trackOf[a] == a.TrackIndex);
            return same ? null : new Plan(newTracks, trackOf);
        }

        /// <summary>Applies a plan made by <see cref="Make"/> (inside an undo action).</summary>
        public static void Apply(DSAProj.Animation anim, Plan plan, TAE.Template? template)
        {
            anim.SAFE_SetActionTracks(plan.Tracks);
            foreach (var (act, row) in plan.TrackOf)
                act.TrackIndex = row;
            anim.SAFE_GenerateTrackNames(template, overwriteExisting: false); // names only the new rows
        }

        private static Kind KindOf(DSAProj.Action a, DSAProj.ActionTrack? t)
        {
            int flag = 0;
            if (a.Type is 0 or 300)
            {
                try { flag = Convert.ToInt32(a.ReadInternalSimField("JumpTableID")); }
                catch { flag = 0; }
            }
            return new Kind(t != null, t?.TrackType ?? 0, t?.TrackData ?? default, a.Type, flag);
        }

        private static DSAProj.ActionTrack NewTrackLike(DSAProj.ActionTrack? src) => new()
        {
            Info = new DSAProj.EditorInfo(),
            TrackType = src?.TrackType ?? 0,
            TrackData = src?.TrackData ?? default,
        };
    }
}
