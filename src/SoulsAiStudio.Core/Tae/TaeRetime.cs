// Event retiming after a clip time operation. The rules (map, round to whole frames, drop events that would never play,
// clamp a partly-before-0 event to 0, keep an open end) follow Smithbox 3.0.0's TimeActCommandQueue.RetimeAnimation
// (src/Smithbox.Program/Editors/Time Act Editor/Framework/TimeActCommandQueue.cs; https://github.com/vawser/Smithbox,
// Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md). Reversed timing is ours.
#nullable enable
using System;
using System.Collections.Generic;
using SoulsAiStudio.Core.Anim.Editing;

namespace SoulsAiStudio.Core.Tae;

/// <summary>Start and end of one TAE event, in seconds.</summary>
public readonly record struct TaeTiming(float Start, float End)
{
    /// <summary>An end that never comes (TAE stores <see cref="float.MaxValue"/>); it stays as it is.</summary>
    public bool IsOpenEnd => End >= OpenEndThreshold;

    internal const float OpenEndThreshold = 1e30f;
}

/// <summary>
/// What a retime does to an animation's events: the new times of each (null = removed), in the order given, and the counts.
/// </summary>
public sealed record TaeRetimePlan(IReadOnlyList<TaeTiming?> NewTimes, int Moved, int Removed)
{
    public bool IsEmpty => Moved == 0 && Removed == 0;
}

/// <summary>
/// Moves an animation's TAE events with its clip after Trim / Speed (a <see cref="TimeMap"/>) or Reverse, so attacks,
/// SpEffects and cancel windows stay on the motion they belong to.
/// </summary>
public static class TaeRetime
{
    /// <summary>
    /// Each event through <paramref name="map"/>, rounded to whole frames of <paramref name="frame"/> seconds. An event that
    /// then ends at or before 0, or starts after the clip's end (<paramref name="newDuration"/>), would never play and is
    /// removed; one partly before 0 starts at 0; an event keeps at least one frame.
    /// </summary>
    public static TaeRetimePlan Plan(IReadOnlyList<TaeTiming> events, TimeMap map, float newDuration, float frame)
    {
        if (frame <= 0) throw new ArgumentOutOfRangeException(nameof(frame));
        return Build(events, e => (map.Map(e.Start), e.IsOpenEnd ? e.End : map.Map(e.End)), newDuration, frame);
    }

    /// <summary>
    /// Events of a reversed clip: an event from s to e of a clip of <paramref name="duration"/> seconds runs from
    /// duration − e to duration − s, on the same frames of the motion. An open-ended event keeps its start's mirror and its
    /// open end.
    /// </summary>
    public static TaeRetimePlan PlanReverse(IReadOnlyList<TaeTiming> events, float duration, float frame)
    {
        if (frame <= 0) throw new ArgumentOutOfRangeException(nameof(frame));
        return Build(events, e => e.IsOpenEnd ? (duration - e.Start, e.End) : (duration - e.End, duration - e.Start), duration, frame);
    }

    private static TaeRetimePlan Build(IReadOnlyList<TaeTiming> events, Func<TaeTiming, (float Start, float End)> move,
        float newDuration, float frame)
    {
        float Round(float t) => MathF.Round(t / frame) * frame;
        var result = new TaeTiming?[events.Count];
        int moved = 0, removed = 0;
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var (s, en) = move(e);
            float start = Round(s);
            float end = e.IsOpenEnd ? e.End : Round(en);
            if (!e.IsOpenEnd && end <= 0 || start > newDuration + frame * 0.5f)
            {
                result[i] = null;
                removed++;
                continue;
            }
            start = MathF.Max(start, 0);
            if (!e.IsOpenEnd) end = MathF.Max(end, start + frame);
            var t = new TaeTiming(start, end);
            result[i] = t;
            if (!Same(t.Start, e.Start, frame) || !Same(t.End, e.End, frame)) moved++;
        }
        return new TaeRetimePlan(result, moved, removed);
    }

    private static bool Same(float a, float b, float frame) => MathF.Abs(a - b) < frame * 1e-3f;
}
