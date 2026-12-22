// Cancel-window and crossfade rules ported from Smithbox 3.0.0 (https://github.com/vawser/Smithbox,
// Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3): Time Act Editor/Tools/TimeActComboBuilderTool.cs
// (FindCancel, CancelPoint, ApplyEarlyCancels), Framework/TimeActSimulation.cs (GetBlendDuration) and
// Framework/TimeActComboBake.cs (steps with a clip range and a blend-in). Changes: works on plain TaeEventData in TAE
// frames, event numbers come from a profile instead of TAE template roles, and the bake is a timeline (no pose sampling).
namespace SoulsAiStudio.Core.Combo;

/// <summary>
/// TAE events that decide combo timing, per game (CLAUDE.md §4.3). Sekiro: JumpTable / ChrActionFlag (type 0, FlagType
/// s32 @0x0), ActivateJumpTableEarly (type 300, JumpTableID_ToActivateEarly s16 @0x0), Blend (type 16, no fields).
/// </summary>
/// <param name="InfiniteEndFrame">An event ending at or past this frame never ends (the 100 s placeholder).</param>
public sealed record ComboEventProfile(int ActionFlagType, int ActionFlagOffset, int EarlyCancelType, int EarlyCancelFlagOffset,
    int BlendType, float InfiniteEndFrame)
{
    public static readonly ComboEventProfile Sekiro = new(0, 0, 300, 0, 16, 100 * 30);

    public int? ActionFlag(TaeEventData e) =>
        e.Type == ActionFlagType && e.Params.Length >= ActionFlagOffset + 4 ? BitConverter.ToInt32(e.Params, ActionFlagOffset) : null;

    public int? EarlyCancelFlag(TaeEventData e) =>
        e.Type == EarlyCancelType && e.Params.Length >= EarlyCancelFlagOffset + 2 ? BitConverter.ToInt16(e.Params, EarlyCancelFlagOffset) : null;

    public bool IsInfinite(TaeEventData e) => e.EndFrame >= InfiniteEndFrame;

    /// <summary>Event types that start an attack: AttackBehavior 1, Bullet 2 / 4 (midair), CommonBehavior 5.</summary>
    public IReadOnlyList<int> AttackTypes { get; init; } = new[] { 1, 2, 4, 5 };
}

/// <summary>
/// Where an action flag's window opens in an animation (<paramref name="Normal"/>), and where an ActivateJumpTableEarly
/// event naming that flag opens it sooner (<paramref name="Early"/>, only when before Normal). Frames, null = none.
/// </summary>
public readonly record struct CancelPoint(float? Normal, float? Early)
{
    /// <summary>The cut: the early opening when applied and present, else the window's own start.</summary>
    public float? Get(bool applyEarly) => applyEarly && Early is { } e ? e : Normal;

    public bool IsEarly(bool applyEarly) => applyEarly && Early != null;
}

/// <summary>One step of a combo as played: clip frames ClipStart–ClipEnd of the anim, blending in over BlendIn frames.</summary>
public sealed record ComboBakeStep(int AnimId, float ClipStart, float ClipEnd, float BlendIn, string Reason);

/// <summary>A baked step placed on the combo's timeline (TAE frames from the combo start).</summary>
public sealed record ComboBakeSegment(int Index, int AnimId, float ClipStart, float ClipEnd, float TimelineStart, float BlendIn, string Reason)
{
    public float Length => ClipEnd - ClipStart;
    public float TimelineEnd => TimelineStart + Length;

    /// <summary>The crossfade from the previous step: TimelineStart to here (never past the segment).</summary>
    public float BlendEnd => TimelineStart + Math.Min(BlendIn, Length);
}

/// <summary>The combo as one continuous timeline: each step starts where the one before was cut.</summary>
public sealed record ComboBake(IReadOnlyList<ComboBakeSegment> Segments)
{
    public float Length => Segments.Count == 0 ? 0 : Segments[^1].TimelineEnd;

    /// <summary>The segment playing at a timeline frame and the clip frame it shows; null when outside.</summary>
    public (ComboBakeSegment Segment, float ClipFrame)? At(float frame)
    {
        if (Segments.Count == 0 || frame < 0 || frame > Length) return null;
        foreach (var s in Segments)
            if (frame < s.TimelineEnd || ReferenceEquals(s, Segments[^1]))
                return (s, s.ClipStart + Math.Min(frame - s.TimelineStart, s.Length));
        return null;
    }
}

public static class ComboTiming
{
    /// <summary>
    /// As <see cref="FindCancel"/>, but windows before the anim's first attack (from <paramref name="fromFrame"/> on) are
    /// skipped. For flags such as Sekiro's 122 (where a queued GOAL_COMMON_EndureAttack takes over, tested in game), which
    /// usually also open a short window at the start of the anim, before its hit. No attack event: from fromFrame.
    /// </summary>
    public static CancelPoint FindCancelAfterAttack(IEnumerable<TaeEventData> events, int flag, float fromFrame = 0, ComboEventProfile? profile = null)
    {
        var p = profile ?? ComboEventProfile.Sekiro;
        var list = events as IReadOnlyList<TaeEventData> ?? events.ToList();
        float? attack = null;
        foreach (var e in list)
            if (p.AttackTypes.Contains(e.Type) && e.Frame >= fromFrame) attack = Math.Min(attack ?? e.Frame, e.Frame);
        return FindCancel(list, flag, attack ?? fromFrame, p);
    }

    /// <summary>
    /// Where the window of <paramref name="flag"/> opens from <paramref name="fromFrame"/> on (a window already open by then
    /// counts from that frame), and where an ActivateJumpTableEarly event naming the flag opens it sooner. As Smithbox's
    /// Combo Viewer: the earliest of each; an early opening at or after the window's own start doesn't count.
    /// </summary>
    public static CancelPoint FindCancel(IEnumerable<TaeEventData> events, int flag, float fromFrame = 0, ComboEventProfile? profile = null)
    {
        var p = profile ?? ComboEventProfile.Sekiro;
        float? normal = null, early = null;
        foreach (var e in events)
        {
            if (!p.IsInfinite(e) && e.EndFrame <= fromFrame) continue; // closed before the step starts
            float start = Math.Max(e.Frame, fromFrame);
            if (p.ActionFlag(e) == flag) normal = Math.Min(normal ?? start, start);
            else if (p.EarlyCancelFlag(e) == flag) early = Math.Min(early ?? start, start);
        }
        if (early is { } x && normal is { } n && x >= n) early = null;
        return new CancelPoint(normal, early);
    }

    /// <summary>How long (frames) an anim crossfades from the one before it: its first finite Blend event's length, else 0.</summary>
    public static float BlendIn(IEnumerable<TaeEventData> events, ComboEventProfile? profile = null)
    {
        var p = profile ?? ComboEventProfile.Sekiro;
        foreach (var e in events)
            if (e.Type == p.BlendType && !p.IsInfinite(e))
                return Math.Max(e.EndFrame - e.Frame, 0);
        return 0;
    }

    /// <summary>Lays the steps end to end. The first step doesn't blend in (nothing before it).</summary>
    public static ComboBake Bake(IReadOnlyList<ComboBakeStep> steps)
    {
        var segments = new List<ComboBakeSegment>(steps.Count);
        float t = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            float end = Math.Max(s.ClipEnd, s.ClipStart);
            var seg = new ComboBakeSegment(i, s.AnimId, s.ClipStart, end, t, i == 0 ? 0 : Math.Max(0, s.BlendIn), s.Reason);
            segments.Add(seg);
            t = seg.TimelineEnd;
        }
        return new ComboBake(segments);
    }
}
