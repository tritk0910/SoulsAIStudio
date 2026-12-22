using SoulsAiStudio.Core.Combo;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Core.Tests.Combo;

public class ComboTimingTests(ITestOutputHelper output)
{
    private static TaeEventData Flag(int flag, float start, float end) => new(0, start, end, BitConverter.GetBytes(flag));
    private static TaeEventData Early(short flag, float start, float end) => new(300, start, end, [.. BitConverter.GetBytes(flag), 0, 0]);
    private static TaeEventData Blend(float start, float end) => new(16, start, end, []);

    [Fact]
    public void FindCancelAfterAttack_SkipsWindowBeforeTheHit()
    {
        // c1010 3000: 122 at f1–16 and f28–73, hitbox f20–24
        TaeEventData[] ev = [Flag(122, 1, 16), new(1, 20, 24, new byte[16]), Flag(122, 28, 73)];
        Assert.Equal(1f, ComboTiming.FindCancel(ev, 122).Normal);
        Assert.Equal(28f, ComboTiming.FindCancelAfterAttack(ev, 122).Normal);
        // no attack event: the first window
        Assert.Equal(5f, ComboTiming.FindCancelAfterAttack([Flag(122, 5, 30)], 122).Normal);
    }

    [Fact]
    public void FindCancel_WindowOnly()
    {
        var c = ComboTiming.FindCancel([Flag(86, 5, 10), Flag(23, 20, 40)], 23);
        Assert.Equal(20f, c.Normal);
        Assert.Null(c.Early);
        Assert.Equal(20f, c.Get(applyEarly: true));
        Assert.False(c.IsEarly(true));
    }

    [Fact]
    public void FindCancel_EarlyBeforeWindow_IsUsedWhenApplied()
    {
        var c = ComboTiming.FindCancel([Flag(23, 20, 40), Early(23, 14, 20)], 23);
        Assert.Equal(20f, c.Normal);
        Assert.Equal(14f, c.Early);
        Assert.Equal(14f, c.Get(applyEarly: true));
        Assert.Equal(20f, c.Get(applyEarly: false));
        Assert.True(c.IsEarly(true));
    }

    [Fact]
    public void FindCancel_EarlyAfterWindow_DoesNotCount()
    {
        var c = ComboTiming.FindCancel([Flag(23, 20, 40), Early(23, 25, 30)], 23);
        Assert.Null(c.Early);
        Assert.Equal(20f, c.Get(true));
    }

    [Fact]
    public void FindCancel_EarlyForOtherFlag_Ignored()
    {
        var c = ComboTiming.FindCancel([Flag(23, 20, 40), Early(86, 5, 10)], 23);
        Assert.Null(c.Early);
    }

    [Fact]
    public void FindCancel_FromFrame_SkipsClosedWindows_AndClampsOpenOnes()
    {
        TaeEventData[] events = [Flag(23, 10, 15), Flag(23, 30, 50)];
        Assert.Equal(10f, ComboTiming.FindCancel(events, 23, 0).Normal);
        Assert.Equal(30f, ComboTiming.FindCancel(events, 23, 20).Normal); // first window closed before frame 20
        Assert.Equal(35f, ComboTiming.FindCancel(events, 23, 35).Normal); // already open at 35: counts from 35
    }

    [Fact]
    public void FindCancel_InfiniteWindow_StillOpenLater()
    {
        var c = ComboTiming.FindCancel([Flag(23, 10, 3000)], 23, fromFrame: 500);
        Assert.Equal(500f, c.Normal);
    }

    [Fact]
    public void FindCancel_NoWindow_EarlyAlone_IsKept()
    {
        // As Smithbox: an early opening without the flag's own window still cuts (only an early at/after the window is dropped).
        var c = ComboTiming.FindCancel([Early(23, 12, 18)], 23);
        Assert.Null(c.Normal);
        Assert.Equal(12f, c.Get(true));
        Assert.Null(c.Get(false));
    }

    [Fact]
    public void BlendIn_FirstFiniteBlend()
    {
        Assert.Equal(6f, ComboTiming.BlendIn([Flag(23, 0, 3), Blend(0, 6), Blend(10, 20)]));
        Assert.Equal(0f, ComboTiming.BlendIn([Flag(23, 0, 3)]));
        Assert.Equal(4f, ComboTiming.BlendIn([Blend(0, 3000), Blend(2, 6)])); // infinite one skipped
    }

    [Fact]
    public void Bake_LaysStepsEndToEnd_FirstHasNoBlend()
    {
        var bake = ComboTiming.Bake(
        [
            new(3000, 0, 20, 5, "ComboAttack Queued"),
            new(3001, 0, 15, 6, "ComboAttack Queued (early)"),
            new(3002, 4, 40, 3, "anim end"),
        ]);
        Assert.Equal(3, bake.Segments.Count);
        Assert.Equal(0f, bake.Segments[0].BlendIn);
        Assert.Equal(20f, bake.Segments[1].TimelineStart);
        Assert.Equal(26f, bake.Segments[1].BlendEnd);
        Assert.Equal(35f, bake.Segments[2].TimelineStart);
        Assert.Equal(71f, bake.Length);           // 20 + 15 + 36
        var at = bake.At(36)!.Value;
        Assert.Equal(3002, at.Segment.AnimId);
        Assert.Equal(5f, at.ClipFrame);           // clip starts at 4, 1 frame in
        Assert.Null(bake.At(80));
    }

    [Fact]
    public void Bake_BlendLongerThanStep_IsClipped()
    {
        var bake = ComboTiming.Bake([new(1, 0, 10, 0, ""), new(2, 0, 4, 9, "")]);
        Assert.Equal(14f, bake.Segments[1].BlendEnd);
    }

    // ---- real game anibnds (read only) ----

    private static Dictionary<long, List<TaeEventData>> ReadGameTae(string chr)
    {
        OodleSupport.EnsureLoaded();
        var bnd = BND4.Read(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx"));
        var result = new Dictionary<long, List<TaeEventData>>();
        foreach (var f in bnd.Files.Where(f => f.ID >= 3000000 && f.ID < 3100000 && f.Bytes.Length >= 4))
            foreach (var a in TAE.Read(f.Bytes).Animations)
                result.TryAdd(a.ID, a.Events.Select(e => new TaeEventData(e.Type, e.StartTime * 30, e.EndTime * 30, e.GetParameterBytes(false) ?? [])).ToList());
        return result;
    }

    [RequiresSekiroInstallFact]
    public void RealAnibnds_CancelPoints_AreConsistent()
    {
        foreach (var chr in new[] { "c5060", "c5400" })
        {
            var anims = ReadGameTae(chr);
            int withQueued = 0, withEarly = 0, withBlend = 0;
            foreach (var (id, events) in anims)
            {
                var c = ComboTiming.FindCancel(events, 23);
                if (c.Normal != null) withQueued++;
                if (c.Early is float e)
                {
                    withEarly++;
                    Assert.True(c.Normal == null || e < c.Normal, $"{chr} {id}: early {e} not before {c.Normal}");
                    Assert.Equal(e, c.Get(true));
                }
                if (c.Normal is float n) Assert.True(n >= 0, $"{chr} {id}");
                float blend = ComboTiming.BlendIn(events);
                Assert.True(blend >= 0 && blend < 3000, $"{chr} {id}: blend {blend}");
                if (blend > 0) withBlend++;
            }
            var earlyFlags = anims.Values.SelectMany(l => l).Select(e => ComboEventProfile.Sekiro.EarlyCancelFlag(e)).OfType<int>()
                .GroupBy(f => f).Select(g => $"{g.Key}×{g.Count()}");
            output.WriteLine($"{chr}: {anims.Count} anims, ComboAttack Queued in {withQueued}, early (event 300) for it in {withEarly}, Blend in {withBlend}; event 300 flags: {string.Join(", ", earlyFlags)}");
            Assert.True(withQueued > 10, $"{chr}: only {withQueued} anims with flag 23");
            Assert.True(withBlend > 10, $"{chr}: only {withBlend} anims with a Blend");
        }
    }

    [RequiresSekiroInstallFact]
    public void RealOwl_ComboAttack3000_HasQueuedWindow()
    {
        var anims = ReadGameTae("c5060");
        var c = ComboTiming.FindCancel(anims[3000], 23);
        Assert.NotNull(c.Normal);
        output.WriteLine($"Owl a000_003000: queued f{c.Normal}, early f{c.Early?.ToString() ?? "-"}, blend {ComboTiming.BlendIn(anims[3000])} f");
    }
}
