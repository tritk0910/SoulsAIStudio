#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SoulsAiStudio.Core.Tae;

/// <summary>A TAE event of one animation of a sequence: times in seconds from that animation's start.</summary>
public sealed record SequenceEvent(int Type, float Start, float End, byte[] Params, int Unk04 = 0);

/// <summary>
/// One animation of a sequence: its events, how long its clip is, where the next animation takes over
/// (<paramref name="Cut"/>, seconds; null for the last one, which plays to its end) and where in its clip it starts
/// (<paramref name="Start"/>, seconds; 0 = from its first frame).
/// </summary>
public sealed record SequenceStep(int AnimId, float Length, float? Cut, IReadOnlyList<SequenceEvent> Events, float Start = 0);

/// <summary>An event of the merged animation (seconds from its start) and the steps it came from (more than one when joined).</summary>
public sealed record MergedEvent(int Type, float Start, float End, byte[] Params, int Unk04, IReadOnlyList<int> FromSteps);

/// <summary>The merged animation's events (by start), its length, and what was dropped, trimmed or joined.</summary>
public sealed record SequenceMergeResult(IReadOnlyList<MergedEvent> Events, float Length, IReadOnlyList<float> StepStarts,
    int DroppedAfterCut, int DroppedBlends, int DroppedComboQueued, int Trimmed, int Joined, int DroppedBeforeStart = 0);

/// <summary>
/// TAE event numbers the merge needs, per game (CLAUDE.md §4.3). Sekiro: Blend = 16; JumpTable / ChrActionFlag = 0 with
/// FlagType s32 @0x0, where the AI's next queued goal takes over: 23 = "End If AI ComboAttack Queued" (ComboRepeat etc.) and
/// 122 (GOAL_COMMON_EndureAttack, tested in game); ActivateJumpTableEarly = 300 (flag s16 @0x0); an end at or past 100 s
/// never comes.
/// </summary>
public sealed record SequenceMergeProfile(int BlendType, int ActionFlagType, IReadOnlyList<int> QueueFlags, int EarlyCancelType, float OpenEnd)
{
    public static readonly SequenceMergeProfile Sekiro = new(16, 0, new[] { 23, 122 }, 300, 100f);

    /// <summary>A window (or its ActivateJumpTableEarly) where the next queued goal takes over.</summary>
    public bool IsComboQueued(SequenceEvent e) =>
        (e.Type == ActionFlagType && e.Params.Length >= 4 && QueueFlags.Contains(BitConverter.ToInt32(e.Params, 0)))
        || (e.Type == EarlyCancelType && e.Params.Length >= 2 && QueueFlags.Contains(BitConverter.ToInt16(e.Params, 0)));

    public bool IsOpenEnd(float end) => end >= OpenEnd;
}

/// <summary>
/// Joins the TAE events of animations played one after another (a combo baked into one clip by another tool) into the
/// events of one animation. Each animation plays from its start frame (0 unless set) to its cut, and is placed where the
/// one before it was cut (hard cut, no overlap):
/// <list type="bullet">
/// <item>events of an animation that start at or after its cut are dropped; events running past it end at the cut;</item>
/// <item>events that end at or before its start are dropped; events running across it begin at the start;</item>
/// <item>Blend events are dropped except the first animation's;</item>
/// <item>"End If AI ComboAttack Queued" and JumpTable 122 (and their ActivateJumpTableEarly) are dropped except the last
/// animation's, so a queued ComboRepeat or EndureAttack can't cut in the middle of the merged animation;</item>
/// <item>an event that runs up to a cut and continues in the next animation (same type and same values, active at
/// that animation's start frame) becomes one event; same type with other values stays two events side by side.</item>
/// </list>
/// </summary>
public static class TaeSequenceMerge
{
    /// <summary>Two times this close (seconds) are the same: a cut and an event end, an event start and 0.</summary>
    public const float Epsilon = 0.0015f;

    public static SequenceMergeResult Merge(IReadOnlyList<SequenceStep> steps, SequenceMergeProfile? profile = null)
    {
        var p = profile ?? SequenceMergeProfile.Sekiro;
        var result = new List<Building>();
        var starts = new List<float>();
        List<Building> open = new(); // events that reach the previous cut, may continue
        int afterCut = 0, beforeStart = 0, blends = 0, queued = 0, trimmed = 0, joined = 0;
        float offset = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            bool last = i == steps.Count - 1;
            float length = Math.Max(step.Length, 0);
            float start = Math.Clamp(step.Start, 0, length);
            float cut = last ? length : Math.Clamp(step.Cut ?? length, start, length);
            starts.Add(offset);
            var reachingCut = new List<Building>();
            var continued = new HashSet<Building>();
            foreach (var e in step.Events.OrderBy(e => e.Start))
            {
                if (i > 0 && e.Type == p.BlendType) { blends++; continue; }
                if (!last && p.IsComboQueued(e)) { queued++; continue; }
                if (!last && e.Start >= cut - Epsilon) { afterCut++; continue; }
                float end = e.End;
                bool open_ = p.IsOpenEnd(end);
                if (start > Epsilon && !open_ && end <= start + Epsilon) { beforeStart++; continue; }
                if (!last && (open_ || end > cut + Epsilon)) { end = cut; open_ = false; trimmed++; }
                float from = Math.Max(e.Start, 0);
                if (from < start - Epsilon) { from = start; trimmed++; }
                float absStart = offset + Math.Max(from - start, 0);
                float absEnd = open_ ? e.End : offset + (end - start);

                // continues an event of the previous animation that ran up to the cut
                Building? prev = from <= start + Epsilon
                    ? open.FirstOrDefault(b => !continued.Contains(b) && b.Type == e.Type && b.Unk04 == e.Unk04 && b.Params.AsSpan().SequenceEqual(e.Params))
                    : null;
                Building b;
                if (prev != null)
                {
                    prev.End = absEnd;
                    prev.From.Add(i);
                    continued.Add(prev);
                    joined++;
                    b = prev;
                }
                else
                {
                    b = new Building(e.Type, absStart, absEnd, e.Params.ToArray(), e.Unk04, new List<int> { i });
                    result.Add(b);
                }
                if (!last && end >= cut - Epsilon) reachingCut.Add(b);
            }
            open = reachingCut;
            offset += cut - start;
        }
        var events = result.OrderBy(b => b.Start).ThenBy(b => b.Type)
            .Select(b => new MergedEvent(b.Type, b.Start, b.End, b.Params, b.Unk04, b.From)).ToList();
        return new SequenceMergeResult(events, offset, starts, afterCut, blends, queued, trimmed, joined, beforeStart);
    }

    private sealed class Building(int type, float start, float end, byte[] param, int unk04, List<int> from)
    {
        public int Type { get; } = type;
        public float Start { get; } = start;
        public float End { get; set; } = end;
        public byte[] Params { get; } = param;
        public int Unk04 { get; } = unk04;
        public List<int> From { get; } = from;
    }
}
