using System.Numerics;
using SoulsAiStudio.App;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsAssetPipeline.Animation;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Anim.Interop.Tests;

/// <summary>
/// DS Anim Studio's spline decoder reads the last frame of a multi-block clip from block 0 (see
/// <see cref="SasSplineAnimationData"/>). On every long vanilla clip of Owl and Isshin: the stock decoder is wrong there,
/// the app's one matches the Smithbox-derived reader on every frame, and its last frame continues the motion.
/// </summary>
public class LastFrameTests(ITestOutputHelper output)
{
    private const float PosTolerance = 0.001f;

    [RequiresSekiroInstallTheory]
    [InlineData("c5060")]
    [InlineData("c5400")]
    public void LongClips_LastFrame_FixedDecoderMatchesOurReader(string chr)
    {
        OodleSupport.EnsureLoaded();
        var bnd = BND4.Read(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx"));
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[]? compendium = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes;

        int longClips = 0, stockWrong = 0;
        float worstFixed = 0;
        foreach (var f in bnd.Files.Where(f => f.Name != null && f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) && f.ID > SekiroAnimSource.ClipBinderId(0) - 1))
        {
            var spline = HKX.GenFakeFromTagFile(f.Bytes, compendium).DataSection.Objects.OfType<HKX.HKASplineCompressedAnimation>().FirstOrDefault();
            if (spline == null || spline.BlockCount < 2) continue;
            var clip = src.ReadClip(f.Bytes)!;
            var stock = new HavokAnimationData_SplineCompressed(0, "stock", spline);
            var fixedData = new SasSplineAnimationData(0, "fixed", spline);
            longClips++;

            int last = clip.FrameCount - 1;
            float stockErr = 0;
            for (int t = 0; t < clip.TrackCount; t++)
                stockErr = MathF.Max(stockErr, Vector3.Distance(clip.Frames[last][t].Translation, stock.GetTransformOnFrame(t, last, false).Translation));
            if (stockErr > PosTolerance) stockWrong++;

            // every frame, the last one included
            for (int fr = 0; fr <= last; fr++)
                for (int t = 0; t < clip.TrackCount; t++)
                {
                    float d = Vector3.Distance(clip.Frames[fr][t].Translation, fixedData.GetTransformOnFrame(t, fr, false).Translation);
                    worstFixed = MathF.Max(worstFixed, d);
                    Assert.True(d < PosTolerance, $"{Path.GetFileName(f.Name)} frame {fr} track {t}: {d * 1000:0.##} mm");
                }
        }
        output.WriteLine($"{chr}: {longClips} multi-block clips; stock DSAS wrong on the last frame of {stockWrong}; fixed decoder worst {worstFixed * 1000:0.###} mm on any frame");
        Assert.True(longClips > 0);
        Assert.True(stockWrong > 0, "the stock decoder no longer shows the bug: the workaround may not be needed any more");
    }

    [Fact]
    public void ClampToLastFrame_OnlyMovesTheEnd()
    {
        Assert.Equal(0f, SasSplineAnimationData.ClampToLastFrame(0, 261));
        Assert.Equal(255f, SasSplineAnimationData.ClampToLastFrame(255, 261));
        Assert.Equal(259.5f, SasSplineAnimationData.ClampToLastFrame(259.5f, 261));
        Assert.Equal(260 - SasSplineAnimationData.LastFrameEpsilon, SasSplineAnimationData.ClampToLastFrame(260, 261));
        Assert.Equal(260 - SasSplineAnimationData.LastFrameEpsilon, SasSplineAnimationData.ClampToLastFrame(300, 261)); // past the end
        Assert.Equal(-3f, SasSplineAnimationData.ClampToLastFrame(-3, 261)); // DSAS wraps negative frames itself
        Assert.Equal(0f, SasSplineAnimationData.ClampToLastFrame(0, 1));
    }
}
