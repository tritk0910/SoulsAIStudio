using System.Numerics;
using SoulsAiStudio.App;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsAssetPipeline.Animation;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Anim.Interop.Tests;

/// <summary>
/// The Clip Tools window's operations (Trim, Speed, Reverse, Mirror) on real Sekiro clips (game files, read only): the result
/// written back is a clip DS Anim Studio decodes to the same poses, and each operation does what it says.
/// </summary>
public class ClipToolsTests(ITestOutputHelper output)
{
    private const float PosTolerance = 0.003f;
    private const float RotToleranceDeg = 0.35f;

    // c5060 a000_003000 (one block); c5400 a100_003023 (321 frames, two blocks)
    public static TheoryData<string, long, string> Cases()
    {
        var d = new TheoryData<string, long, string>();
        foreach (var op in new[] { "trim", "speed2", "speed0.5", "reverse", "mirror" })
        {
            d.Add("c5060", 3000, op);
            d.Add("c5400", 100003023, op);
        }
        return d;
    }

    private static (SekiroAnimSource Src, byte[] Hkx, byte[]? Compendium) Load(string chr, long id)
    {
        OodleSupport.EnsureLoaded();
        var bnd = BND4.Read(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx"));
        return (SekiroAnimSource.FromBinder(bnd), bnd.Files.First(f => f.ID == SekiroAnimSource.ClipBinderId(id)).Bytes,
            bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes);
    }

    private static float Angle(Quaternion a, Quaternion b)
    {
        // atan2 of the difference rotation: exact near 0 (acos of a dot near 1 reads 0.06° for equal quaternions)
        var d = Quaternion.Normalize(Quaternion.Conjugate(Quaternion.Normalize(a)) * Quaternion.Normalize(b));
        return 2 * MathF.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), MathF.Abs(d.W)) * 180 / MathF.PI;
    }

    [RequiresSekiroInstallTheory]
    [MemberData(nameof(Cases))]
    public void Operation_WritesAClipDsasPlays(string chr, long id, string op)
    {
        var (src, hkx, compendium) = Load(chr, id);
        var clip = src.ReadClip(hkx)!.Baked();
        var result = op switch
        {
            "trim" => EditableClipOperations.Trim(clip, 10, clip.FrameCount - 11),
            "speed2" => EditableClipOperations.Speed(clip, 2),
            "speed0.5" => EditableClipOperations.Speed(clip, 0.5f),
            "reverse" => EditableClipOperations.Reverse(clip),
            "mirror" => EditableClipOperations.Mirror(clip, src.Skeleton),
            _ => throw new ArgumentException(op),
        };

        byte[] written = src.WriteClip(result, hkx, out var w);
        var fake = HKX.GenFakeFromTagFile(written, compendium);
        var spline = fake.DataSection.Objects.OfType<HKX.HKASplineCompressedAnimation>().FirstOrDefault();
        HavokAnimationData dsas = spline != null ? new SasSplineAnimationData(0, "t", spline)
            : new HavokAnimationData_InterleavedUncompressed(0, "t", fake.DataSection.Objects.OfType<HKX.HKAInterleavedUncompressedAnimation>().First());
        Assert.Equal(result.FrameCount, dsas.FrameCount);

        float maxPos = 0, maxRot = 0;
        for (int f = 0; f < result.FrameCount; f++)
            for (int t = 0; t < result.TrackCount; t++)
            {
                var theirs = dsas.GetTransformOnFrame(t, f, false);
                maxPos = MathF.Max(maxPos, Vector3.Distance(result.Frames[f][t].Translation, theirs.Translation));
                maxRot = MathF.Max(maxRot, Angle(result.Frames[f][t].Rotation, theirs.Rotation));
            }
        output.WriteLine($"{chr} {id} {op}: {clip.FrameCount} → {result.FrameCount} frames, {w.Format}, DSAS vs model {maxPos * 1000:0.##} mm / {maxRot:0.###}°");
        Assert.True(maxPos < PosTolerance, $"position {maxPos} m");
        Assert.True(maxRot < RotToleranceDeg, $"rotation {maxRot}°");
    }

    [RequiresSekiroInstallFact]
    public void Reverse_IsTheFramesBackwards_AndSpeed_KeepsTheEnds()
    {
        var (src, hkx, _) = Load("c5060", 3000);
        var clip = src.ReadClip(hkx)!.Baked();
        var rev = EditableClipOperations.Reverse(clip);
        int n = clip.FrameCount;
        for (int f = 0; f < n; f++)
            for (int t = 0; t < clip.TrackCount; t++)
            {
                float a = Angle(rev.Frames[f][t].Rotation, clip.Frames[n - 1 - f][t].Rotation);
                Assert.True(a < 0.01f, $"frame {f} track {t}: {a}° {rev.Frames[f][t].Rotation} vs {clip.Frames[n - 1 - f][t].Rotation}"); 
            }

        var fast = EditableClipOperations.Speed(clip, 2);
        Assert.InRange(fast.FrameCount, (n - 1) / 2, (n - 1) / 2 + 2);
        for (int t = 0; t < clip.TrackCount; t++)
        {
            Assert.True(Angle(fast.Frames[0][t].Rotation, clip.Frames[0][t].Rotation) < 0.01f);
            Assert.True(Angle(fast.Frames[^1][t].Rotation, clip.Frames[^1][t].Rotation) < 0.01f);
        }
    }

    [RequiresSekiroInstallFact]
    public void Mirror_PairsSekiroBones_AndTwiceIsTheOriginal()
    {
        var (src, hkx, _) = Load("c5060", 3000);
        var clip = src.ReadClip(hkx)!.Baked();
        var names = src.Skeleton.Names;
        int paired = names.Count(n => EditableClipOperations.MirrorBoneName(n) != n && names.Contains(EditableClipOperations.MirrorBoneName(n)));
        var unpaired = EditableClipOperations.MirrorUnpairedBones(clip, src.Skeleton);
        var twice = EditableClipOperations.Mirror(EditableClipOperations.Mirror(clip, src.Skeleton), src.Skeleton);

        float maxPos = 0, maxRot = 0;
        for (int f = 0; f < clip.FrameCount; f++)
            for (int t = 0; t < clip.TrackCount; t++)
            {
                maxPos = MathF.Max(maxPos, Vector3.Distance(twice.Frames[f][t].Translation, clip.Frames[f][t].Translation));
                maxRot = MathF.Max(maxRot, Angle(twice.Frames[f][t].Rotation, clip.Frames[f][t].Rotation));
            }
        output.WriteLine($"{names.Length} bones, {paired} with a mirror bone; unpaired in this clip: {unpaired.Count}; mirror twice vs original {maxPos * 1000:0.###} mm / {maxRot:0.###}°");
        Assert.True(paired > 20, "Sekiro's L_/R_ names should pair");
        Assert.True(maxPos < 0.001f && maxRot < 0.05f, $"mirror twice: {maxPos} m / {maxRot}°");
    }
}
