using System.Numerics;
using SoulsAiStudio.App;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsAssetPipeline.Animation;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Anim.Interop.Tests;

/// <summary>
/// Clips in a mod's anibnd are often written by other tools than Havok's own (the Havoc library of DS Anim Studio /
/// SoulsAssetPipeline): their own type section, the type count without the null type, "char*" for strings, other type
/// hashes, a "Resource Data" hkMemoryResourceContainer next to the animation. Our reader must read every clip DS Anim
/// Studio plays, to the same poses. Reads the Severance-dev mod under the Sekiro install (read only); without it the
/// tests only log that they had nothing to check.
/// </summary>
public class ModClipsTests(ITestOutputHelper output)
{
    private const float PosTolerance = 0.001f;
    private const float RotToleranceDeg = 0.12f;

    private static string ModAnibnd(string chr) =>
        Path.Combine(TestPaths.SekiroInstallDir, "mods", "Severance-dev", "chr", chr + ".anibnd.dcx");

    private static HavokAnimationData? TryDsasDecode(byte[] hkx, byte[]? compendium)
    {
        try
        {
            var fake = HKX.GenFakeFromTagFile(hkx, compendium);
            foreach (var o in fake.DataSection.Objects)
            {
                if (o is HKX.HKASplineCompressedAnimation spline) return new SasSplineAnimationData(0, "test", spline); // what the app plays
                if (o is HKX.HKAInterleavedUncompressedAnimation inter) return new HavokAnimationData_InterleavedUncompressed(0, "test", inter);
            }
        }
        catch (Exception) { }
        return null;
    }

    private static (float Pos, float RotDeg) Worst(EditableClip clip, HavokAnimationData dsas, int frameStep)
    {
        float maxPos = 0, maxRot = 0;
        for (int f = 0; f < clip.FrameCount; f += frameStep)
            for (int t = 0; t < clip.TrackCount; t++)
            {
                var ours = clip.Frames[f][t];
                var theirs = dsas.GetTransformOnFrame(t, f, false);
                maxPos = MathF.Max(maxPos, Vector3.Distance(ours.Translation, theirs.Translation));
                float dot = MathF.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(ours.Rotation), Quaternion.Normalize(theirs.Rotation))));
                maxRot = MathF.Max(maxRot, 2 * MathF.Acos(dot) * 180 / MathF.PI);
            }
        if ((clip.FrameCount - 1) % frameStep != 0) // the last frame, where DSAS's own decoder was wrong
            for (int t = 0; t < clip.TrackCount; t++)
            {
                var ours = clip.Frames[clip.FrameCount - 1][t];
                var theirs = dsas.GetTransformOnFrame(t, clip.FrameCount - 1, false);
                maxPos = MathF.Max(maxPos, Vector3.Distance(ours.Translation, theirs.Translation));
                float dot = MathF.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(ours.Rotation), Quaternion.Normalize(theirs.Rotation))));
                maxRot = MathF.Max(maxRot, 2 * MathF.Acos(dot) * 180 / MathF.PI);
            }
        return (maxPos, maxRot);
    }

    [RequiresSekiroInstallTheory]
    [InlineData("c5060")]
    [InlineData("c5400")]
    public void EveryClipDsasPlays_OurReaderReads_ToTheSamePoses(string chr)
    {
        string path = ModAnibnd(chr);
        if (!File.Exists(path)) { output.WriteLine($"{path} not found: nothing to check"); return; }
        OodleSupport.EnsureLoaded();
        var bnd = BND4.Read(path);
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[]? compendium = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes;

        int compared = 0, ownTypeSection = 0, refused32 = 0;
        var problems = new List<string>();
        foreach (var f in bnd.Files.Where(f => f.ID > SekiroAnimSource.ClipBinderId(0) - 1 && f.Name != null && f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)))
        {
            var dsas = TryDsasDecode(f.Bytes, compendium);
            if (dsas == null) continue; // not a clip DS Anim Studio plays either
            bool hasTypes = f.Bytes.AsSpan().IndexOf("TNA1"u8) >= 0;
            EditableClip? clip;
            try { clip = src.ReadClip(f.Bytes); }
            catch (Exception ex)
            {
                string msg = ex.GetBaseException().Message;
                if (msg.Contains("32-bit Havok file")) { refused32++; continue; } // documented limit
                problems.Add($"{Path.GetFileName(f.Name)}: {msg}");
                continue;
            }
            if (clip == null) { problems.Add($"{Path.GetFileName(f.Name)}: no clip"); continue; }
            if (hasTypes) ownTypeSection++;
            if (clip.FrameCount != dsas.FrameCount) { problems.Add($"{Path.GetFileName(f.Name)}: {clip.FrameCount} frames, DSAS {dsas.FrameCount}"); continue; }
            var (pos, rot) = Worst(clip, dsas, frameStep: 5);
            if (pos > PosTolerance || rot > RotToleranceDeg) problems.Add($"{Path.GetFileName(f.Name)}: {pos * 1000:0.##} mm / {rot:0.###}° from DSAS");
            compared++;
        }
        output.WriteLine($"{chr}: {compared} clips match DSAS ({ownTypeSection} with their own type section), {refused32} refused as 32-bit");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        Assert.True(compared > 0);
    }

    [RequiresSekiroInstallFact]
    public void HavocWrittenClip_EditAndWrite_DecodesInDsas()
    {
        string path = ModAnibnd("c5060");
        if (!File.Exists(path)) { output.WriteLine($"{path} not found: nothing to check"); return; }
        OodleSupport.EnsureLoaded();
        var bnd = BND4.Read(path);
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[]? compendium = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId)?.Bytes;
        // a000_003022: written by a Havoc-based tool (own TYPE section with "Resource Data"); unreadable before the fix.
        var file = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.ClipBinderId(3022));
        if (file == null || file.Bytes.AsSpan().IndexOf("TNA1"u8) < 0) { output.WriteLine("a000_003022 is no longer a Havoc-written clip in this mod: nothing to check"); return; }

        var clip = src.ReadClip(file.Bytes)!;
        clip = clip.WithKey(clip.TrackCount / 2, new BoneOffsetKey(0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), new Vector3(0.02f, 0, 0), BoneOffsetEase.Hold)).Baked();
        byte[] written = src.WriteClip(clip, file.Bytes, out var result);

        var dsas = TryDsasDecode(written, compendium);
        Assert.NotNull(dsas);
        Assert.Equal(clip.FrameCount, dsas!.FrameCount);
        var (pos, rot) = Worst(clip, dsas, frameStep: 1);
        output.WriteLine($"a000_003022 edited + written ({result.Format}): DSAS vs model worst {pos * 1000:0.###} mm / {rot:0.###}°");
        Assert.True(pos < 0.003f, $"position {pos} m");
        Assert.True(rot < 0.35f, $"rotation {rot}°");

        // and our own reader reads what we wrote
        Assert.NotNull(src.ReadClip(written));
    }
}
