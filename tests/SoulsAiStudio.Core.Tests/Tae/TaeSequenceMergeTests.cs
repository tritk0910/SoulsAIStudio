using SoulsAiStudio.Core.Tae;

namespace SoulsAiStudio.Core.Tests.Tae;

public class TaeSequenceMergeTests
{
    private const float F = 1 / 30f;
    private const int SpEffect = 67, Blend = 16, Flag = 0, Attack = 1;

    private static byte[] I32(params int[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
    private static SequenceEvent E(int type, float startFrame, float endFrame, params int[] values) =>
        new(type, startFrame * F, endFrame * F, I32(values.Length == 0 ? new[] { 0 } : values));
    private static SequenceEvent Queued(float startFrame, float endFrame) => E(Flag, startFrame, endFrame, 23, 0);
    private static SequenceStep Step(int id, float lengthFrames, float? cutFrame, params SequenceEvent[] events) =>
        new(id, lengthFrames * F, cutFrame * F, events);

    private static void Frames(MergedEvent e, float start, float end)
    {
        Assert.Equal(start, e.Start / F, 3);
        Assert.Equal(end, e.End / F, 3);
    }

    [Fact]
    public void Drops_JumpTable_122_of_all_but_the_last_animation()
    {
        // 3000 is cut at its 122 window (EndureAttack next); its early 122 window would let an EndureAttack cut the merged clip
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 28, E(Flag, 1, 16, 122, 0), E(Attack, 20, 24, 1), E(Flag, 28, 60, 122, 0)),
            Step(3003, 50, null, E(Flag, 0, 6, 122, 0), E(Flag, 30, 50, 122, 0)),
        });
        Assert.Equal(new[] { 28f, 58f }, r.Events.Where(e => e.Type == Flag).Select(e => (float)Math.Round(e.Start / F, 3)));
        Assert.Equal(2, r.DroppedComboQueued);
    }

    [Fact]
    public void Places_each_animation_where_the_one_before_was_cut()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 27, E(Attack, 10, 15, 100), Queued(27, 60)),
            Step(3001, 50, 31, E(Attack, 5, 9, 200), Queued(31, 50)),
            Step(3024, 70, null, E(Attack, 20, 25, 300), Queued(50, 70)),
        });
        Assert.Equal(27 + 31 + 70, r.Length / F, 3);
        Assert.Equal(new[] { 0f, 27f, 58f }, r.StepStarts.Select(s => (float)Math.Round(s / F, 3)));
        var attacks = r.Events.Where(e => e.Type == Attack).ToList();
        Frames(attacks[0], 10, 15);
        Frames(attacks[1], 32, 36);
        Frames(attacks[2], 78, 83);
        // only the last animation's ComboAttack Queued is kept, moved with it
        var q = Assert.Single(r.Events, e => e.Type == Flag);
        Frames(q, 108, 128);
        Assert.Equal(2, r.DroppedComboQueued);
    }

    [Fact]
    public void Drops_events_after_the_cut_and_trims_those_running_past_it()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(Attack, 10, 40, 1), E(Attack, 30, 35, 2), E(Attack, 45, 50, 3), Queued(30, 60)),
            Step(3001, 40, null),
        });
        var e = Assert.Single(r.Events);
        Frames(e, 10, 30);
        Assert.Equal(2, r.DroppedAfterCut);
        Assert.Equal(1, r.Trimmed);
    }

    [Fact]
    public void Keeps_only_the_first_animations_blend()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(Blend, 0, 5)),
            Step(3001, 60, 30, E(Blend, 0, 8)),
            Step(3024, 60, null, E(Blend, 0, 4)),
        });
        var b = Assert.Single(r.Events);
        Frames(b, 0, 5);
        Assert.Equal(2, r.DroppedBlends);
    }

    [Fact]
    public void Joins_a_block_that_continues_into_the_next_animation_with_the_same_values()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(SpEffect, 20, 60, 5060040)),
            Step(3001, 60, 25, E(SpEffect, 0, 40, 5060040)),
            Step(3024, 60, null, E(SpEffect, 0, 10, 5060040)),
        });
        var sp = Assert.Single(r.Events);
        Frames(sp, 20, 65);
        Assert.Equal(new[] { 0, 1, 2 }, sp.FromSteps);
        Assert.Equal(2, r.Joined);
    }

    [Fact]
    public void Keeps_same_kind_blocks_with_other_values_side_by_side()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(SpEffect, 20, 60, 111)),
            Step(3001, 60, null, E(SpEffect, 0, 10, 222)),
        });
        Assert.Equal(2, r.Events.Count);
        Frames(r.Events[0], 20, 30);
        Frames(r.Events[1], 30, 40);
        Assert.Equal(0, r.Joined);
    }

    [Fact]
    public void Does_not_join_a_block_that_ended_before_the_cut_or_one_that_starts_later()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(SpEffect, 10, 20, 7), E(SpEffect, 25, 60, 8)),
            Step(3001, 60, null, E(SpEffect, 0, 5, 7), E(SpEffect, 3, 9, 8)),
        });
        Assert.Equal(4, r.Events.Count);
        Assert.Equal(0, r.Joined);
    }

    [Fact]
    public void An_open_end_of_a_middle_animation_ends_at_its_cut_and_the_last_ones_stays_open()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, new SequenceEvent(Attack, 10 * F, float.MaxValue, I32(1))),
            Step(3001, 60, null, new SequenceEvent(Attack, 5 * F, 100f, I32(2))),
        });
        Frames(r.Events[0], 10, 30);
        Assert.Equal(35, r.Events[1].Start / F, 3);
        Assert.Equal(100f, r.Events[1].End);
    }

    [Fact]
    public void Without_a_cut_the_whole_clip_plays()
    {
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 40, null, E(Attack, 10, 15, 1)),
            Step(3001, 20, null, E(Attack, 2, 4, 2)),
        });
        Assert.Equal(60, r.Length / F, 3);
        Frames(r.Events[1], 42, 44);
    }

    [Fact]
    public void A_start_frame_drops_the_events_before_it_and_shifts_the_rest()
    {
        // 3000 f0–30, then 3001 from its f10: an event over f10 begins there, one ending by f10 is dropped
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(Attack, 20, 24, 1)),
            Step(3001, 50, null, E(Attack, 2, 8, 2), E(SpEffect, 5, 15, 777), E(Attack, 20, 25, 3)) with { Start = 10 * F },
        });
        Assert.Equal(70, r.Length / F, 3);
        Assert.Equal(new[] { 0f, 30f }, r.StepStarts.Select(s => (float)Math.Round(s / F, 3)));
        Assert.Equal(1, r.DroppedBeforeStart);
        Frames(r.Events.Single(e => e.Type == SpEffect), 30, 35);
        Frames(r.Events.Single(e => e.Type == Attack && e.Params[0] == 3), 40, 45);
    }

    [Fact]
    public void A_start_frame_in_the_middle_keeps_the_cut_after_it_and_joins_at_it()
    {
        // 3001 plays f12–40; its SpEffect at f0–20 has the same values as 3000's that ran up to the cut → one block
        var r = TaeSequenceMerge.Merge(new[]
        {
            Step(3000, 60, 30, E(SpEffect, 25, 60, 777)),
            Step(3001, 50, 40, E(SpEffect, 0, 20, 777)) with { Start = 12 * F },
            Step(3002, 20, null),
        });
        Assert.Equal(78, r.Length / F, 3);
        Frames(Assert.Single(r.Events), 25, 38);
        Assert.Equal(1, r.Joined);
    }
}
