using System.Numerics;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsAssetPipeline.Animation;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Anim.Interop.Tests;

/// <summary>
/// DS Anim Studio plays Sekiro clips with SoulsAssetPipeline's tagfile reader + spline decoder. A clip written by
/// <see cref="SekiroAnimSource.WriteClip"/> must decode there to the same poses as in our editing model, so an edited
/// clip put back into the anibnd plays in the app (and, as the same hk2016 format, in the game).
/// </summary>
public class DsasReadsWrittenClipsTests(ITestOutputHelper output)
{
    private const float PosTolerance = 0.003f;
    private const float RotToleranceDeg = 0.35f;

    private static BND4 Anibnd(string chr)
    {
        OodleSupport.EnsureLoaded();
        return BND4.Read(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx"));
    }

    private static HavokAnimationData DsasDecode(byte[] hkx, byte[]? compendium)
    {
        var fake = HKX.GenFakeFromTagFile(hkx, compendium);
        foreach (var o in fake.DataSection.Objects)
        {
            if (o is HKX.HKASplineCompressedAnimation spline) return new HavokAnimationData_SplineCompressed(0, "test", spline);
            if (o is HKX.HKAInterleavedUncompressedAnimation inter) return new HavokAnimationData_InterleavedUncompressed(0, "test", inter);
        }
        throw new InvalidDataException("DSAS found no animation in the file.");
    }

    [RequiresSekiroInstallTheory]
    [InlineData("c5060", 3000, false)]
    [InlineData("c5060", 12000, false)]
    [InlineData("c5400", 3000, false)]
    [InlineData("c5060", 3000, true)]
    public void WrittenClip_DecodesInDsas_LikeOurModel(string chr, long animId, bool edit)
    {
        var bnd = Anibnd(chr);
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[]? compendium = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes;
        byte[] original = bnd.Files.First(f => f.ID == SekiroAnimSource.ClipBinderId(animId)).Bytes;
        var clip = src.ReadClip(original)!;
        if (edit)
            clip = clip.WithKey(clip.TrackCount / 2, new BoneOffsetKey(0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), new Vector3(0.02f, 0, 0), BoneOffsetEase.Hold)).Baked();

        byte[] written = src.WriteClip(clip, original, out var result);
        var dsas = DsasDecode(written, compendium);

        Assert.Equal(clip.FrameCount, dsas.FrameCount);
        Assert.Equal(clip.Duration, dsas.Duration, 3);

        float maxPos = 0, maxRot = 0;
        for (int f = 0; f < clip.FrameCount; f++)
            for (int t = 0; t < clip.TrackCount; t++)
            {
                var ours = clip.Frames[f][t];
                var theirs = dsas.GetTransformOnFrame(t, f, false);
                maxPos = MathF.Max(maxPos, Vector3.Distance(ours.Translation, theirs.Translation));
                float dot = MathF.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(ours.Rotation), Quaternion.Normalize(theirs.Rotation))));
                maxRot = MathF.Max(maxRot, 2 * MathF.Acos(dot) * 180 / MathF.PI);
            }
        output.WriteLine($"{chr} {animId} edit={edit}: {result.Format}, DSAS vs model worst {maxPos * 1000:0.###} mm / {maxRot:0.###}°");
        Assert.True(maxPos < PosTolerance, $"position {maxPos} m");
        Assert.True(maxRot < RotToleranceDeg, $"rotation {maxRot}°");
    }

    [RequiresSekiroInstallFact]
    public void OriginalClip_DsasAndOurReader_Agree()
    {
        // Sanity: on an untouched game clip, our reader and DSAS's decode the same poses (same decoder lineage).
        var bnd = Anibnd("c5060");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[]? compendium = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes;
        byte[] original = bnd.Files.First(f => f.ID == SekiroAnimSource.ClipBinderId(3000)).Bytes;
        var clip = src.ReadClip(original)!;
        var dsas = DsasDecode(original, compendium);
        Assert.Equal(clip.FrameCount, dsas.FrameCount);
        for (int f = 0; f < clip.FrameCount; f += 5)
            for (int t = 0; t < clip.TrackCount; t++)
                Assert.True(Vector3.Distance(clip.Frames[f][t].Translation, dsas.GetTransformOnFrame(t, f, false).Translation) < 1e-3f, $"frame {f} track {t}");
    }
}
