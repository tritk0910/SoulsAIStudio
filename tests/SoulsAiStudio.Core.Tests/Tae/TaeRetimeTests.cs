using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tae;

namespace SoulsAiStudio.Core.Tests.Tae;

public class TaeRetimeTests
{
    private const float F = 1 / 30f;
    private static TaeTiming T(float startFrame, float endFrame) => new(startFrame * F, endFrame * F);
    private static void Frames(TaeTiming? t, float start, float end)
    {
        Assert.NotNull(t);
        Assert.Equal(start, t!.Value.Start / F, 3);
        Assert.Equal(end, t.Value.End / F, 3);
    }

    [Fact]
    public void Speed_ScalesTimes_RoundedToFrames()
    {
        // 61-frame clip at speed 2 → 31 frames: times halve
        var map = TimeMap.Affine(0.5f, 0);
        var plan = TaeRetime.Plan([T(0, 10), T(22, 31.2f), T(60, 60)], map, 30 * F, F);
        Frames(plan.NewTimes[0], 0, 5);
        Frames(plan.NewTimes[1], 11, 16);  // 15.6 → 16
        Frames(plan.NewTimes[2], 30, 31);  // on the last frame: kept, one frame long
        Assert.Equal(0, plan.Removed);
    }

    [Fact]
    public void Trim_ShiftsAndDropsEventsOutsideTheKeptFrames()
    {
        // keep frames 10..40 of a clip: t → t − 10 frames, new duration 30 frames
        var map = TimeMap.Affine(1, -10 * F);
        var plan = TaeRetime.Plan([T(0, 5), T(5, 15), T(20, 25), T(45, 50), T(0, 100)], map, 30 * F, F);
        Assert.Null(plan.NewTimes[0]);            // wholly before the cut
        Frames(plan.NewTimes[1], 0, 5);           // partly before: starts at 0
        Frames(plan.NewTimes[2], 10, 15);
        Assert.Null(plan.NewTimes[3]);            // after the new end
        Frames(plan.NewTimes[4], 0, 90);          // spans everything: kept, end past the clip is fine
        Assert.Equal(2, plan.Removed);
        Assert.Equal(3, plan.Moved);
    }

    [Fact]
    public void OpenEnd_StaysOpen()
    {
        var plan = TaeRetime.Plan([new TaeTiming(20 * F, float.MaxValue)], TimeMap.Affine(2, 0), 200 * F, F);
        Assert.Equal(40 * F, plan.NewTimes[0]!.Value.Start, 4);
        Assert.Equal(float.MaxValue, plan.NewTimes[0]!.Value.End);
    }

    [Fact]
    public void ShortEvent_KeepsOneFrame()
    {
        var plan = TaeRetime.Plan([T(10, 11)], TimeMap.Affine(0.25f, 0), 100 * F, F);
        var t = plan.NewTimes[0]!.Value;
        Assert.True(t.End - t.Start >= F * 0.999f);
    }

    [Fact]
    public void Reverse_MirrorsEachEventOnTheClip()
    {
        var plan = TaeRetime.PlanReverse([T(0, 5), T(10, 30), T(55, 60)], 60 * F, F);
        Frames(plan.NewTimes[0], 55, 60);
        Frames(plan.NewTimes[1], 30, 50);
        Frames(plan.NewTimes[2], 0, 5);
        Assert.Equal(0, plan.Removed);
    }

    [Fact]
    public void Identity_MovesNothing()
    {
        var plan = TaeRetime.Plan([T(3, 9), T(0, 1)], TimeMap.Identity, 30 * F, F);
        Assert.True(plan.IsEmpty);
    }
}
