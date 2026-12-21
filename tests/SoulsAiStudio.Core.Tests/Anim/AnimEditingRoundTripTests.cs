using System.Numerics;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Core.Tests.Anim;

/// <summary>
/// The ported Smithbox Havok stack on real Sekiro clips (game files, read only): read → write → read keeps the clip
/// within the encoder's tolerance, and a key on one bone changes only that bone.
/// </summary>
public class AnimEditingRoundTripTests(ITestOutputHelper output)
{
    // The encoder holds character bones within 1 mm and ~0.115°; re-encoding an already spline-fitted clip adds at most
    // about that again, so allow a little more than one tolerance.
    private const float PosTolerance = 0.003f;
    private const float RotToleranceDeg = 0.35f;

    private static readonly Dictionary<string, BND4> Binders = new();

    private static BND4 Anibnd(string chr)
    {
        lock (Binders)
        {
            if (!Binders.TryGetValue(chr, out var b))
            {
                OodleSupport.EnsureLoaded();
                Binders[chr] = b = BND4.Read(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx"));
            }
            return b;
        }
    }

    private static byte[] ClipFile(BND4 bnd, long animId) =>
        bnd.Files.First(f => f.ID == SekiroAnimSource.ClipBinderId(animId)).Bytes;

    [RequiresSekiroInstallFact]
    public void Owl_SkeletonAndClip_Read()
    {
        var bnd = Anibnd("c5060");
        var src = SekiroAnimSource.FromBinder(bnd);
        Assert.True(src.Skeleton.BoneCount > 50, $"{src.Skeleton.BoneCount} bones");
        Assert.NotNull(src.Compendium);

        var clip = src.ReadClip(ClipFile(bnd, 3000));
        Assert.NotNull(clip);
        Assert.True(clip!.FrameCount > 10);
        Assert.Equal(1f / 30f, clip.FrameDuration, 4);
        Assert.True(clip.TrackCount > 0 && clip.TrackCount <= src.Skeleton.BoneCount);
        Assert.NotNull(clip.RootMotion);
    }

    public static TheoryData<string, long> Clips => new()
    {
        { "c5060", 3000 }, { "c5060", 3001 }, { "c5060", 5400 }, { "c5060", 12000 }, { "c5060", 400000 },
        { "c5400", 3000 }, { "c5400", 3010 },
    };

    [RequiresSekiroInstallTheory]
    [MemberData(nameof(Clips))]
    public void RoundTrip_Unchanged_StaysWithinTolerance(string chr, long animId)
    {
        var bnd = Anibnd(chr);
        if (!bnd.Files.Any(f => f.ID == SekiroAnimSource.ClipBinderId(animId))) { output.WriteLine($"{chr} has no {animId}"); return; }
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, animId);
        var a = src.ReadClip(original)!;

        byte[] written = src.WriteClip(a, original, out var result);
        var b = src.ReadClip(written);
        Assert.NotNull(b);

        var diff = ClipDifference.Of(a, b!);
        output.WriteLine($"{chr} {animId}: {a.FrameCount} frames, {a.TrackCount} tracks, {original.Length} → {written.Length} bytes, " +
                         $"{result.Format}, worst {diff.MaxPosition * 1000:0.###} mm / {diff.MaxRotationDegrees:0.###}° (track {diff.WorstTrack}, frame {diff.WorstFrame})");
        Assert.Equal(a.FrameCount, b!.FrameCount);
        Assert.Equal(a.TrackCount, b.TrackCount);
        Assert.Equal(a.Duration, b.Duration, 4);
        Assert.Equal(a.TrackToBone, b.TrackToBone);
        Assert.True(diff.MaxPosition < PosTolerance, $"position error {diff.MaxPosition} m");
        Assert.True(diff.MaxRotationDegrees < RotToleranceDeg, $"rotation error {diff.MaxRotationDegrees}°");

        // Root motion is kept sample for sample (a clip without one stays without).
        Assert.Equal(a.RootMotion == null, b.RootMotion == null);
        if (a.RootMotion == null) return;
        Assert.Equal(a.RootMotion.Length, b.RootMotion!.Length);
        for (int i = 0; i < a.RootMotion.Length; i++)
            Assert.True(Vector4.Distance(a.RootMotion[i], b.RootMotion[i]) < 1e-3f, $"root sample {i}");
    }

    [RequiresSekiroInstallFact]
    public void KeyOnOneBone_ChangesOnlyThatBone()
    {
        var bnd = Anibnd("c5060");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, 3000);
        var clip = src.ReadClip(original)!;

        // A clearly visible offset: 30° about X and 5 cm up, on a track in the middle of the binding, from frame 0 on.
        int track = clip.TrackCount / 2;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6);
        var edited = clip.WithKey(track, new BoneOffsetKey(0, turn, new Vector3(0, 0.05f, 0), BoneOffsetEase.Hold));
        Assert.True(edited.HasOffsets);

        byte[] written = src.WriteClip(edited, original, out _);
        var back = src.ReadClip(written)!;

        var others = Enumerable.Range(0, clip.TrackCount).Where(t => t != track)
            .Select(t => ClipDifference.Of(clip, back, t)).ToList();
        float otherPos = others.Max(d => d.MaxPosition), otherRot = others.Max(d => d.MaxRotationDegrees);
        var mine = ClipDifference.Of(clip, back, track);
        output.WriteLine($"edited track {track}: {mine.MaxPosition * 100:0.##} cm / {mine.MaxRotationDegrees:0.#}°; others ≤ {otherPos * 1000:0.###} mm / {otherRot:0.###}°");

        Assert.True(otherPos < PosTolerance && otherRot < RotToleranceDeg, "other bones moved");
        Assert.InRange(mine.MaxRotationDegrees, 29f, 31f);
        Assert.InRange(mine.MaxPosition, 0.04f, 0.06f);
        // Every frame of the edited bone has the offset (Hold from frame 0).
        for (int f = 0; f < clip.FrameCount; f += Math.Max(1, clip.FrameCount / 7))
        {
            var expected = EditableClip.ApplyOffset(clip.Frames[f][track], new BoneOffsetKey(0, turn, new Vector3(0, 0.05f, 0)));
            var got = back.Frames[f][track];
            Assert.True(Vector3.Distance(expected.Translation, got.Translation) < PosTolerance, $"frame {f} translation");
            float dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(expected.Rotation), Quaternion.Normalize(got.Rotation)));
            Assert.True(2 * MathF.Acos(MathF.Min(1, dot)) * 180 / MathF.PI < RotToleranceDeg, $"frame {f} rotation");
        }
    }

    [RequiresSekiroInstallFact]
    public void Retime_HalfSpeed_DoublesFrames_AndWrites()
    {
        var bnd = Anibnd("c5060");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, 3000);
        var clip = src.ReadClip(original)!;
        var slow = EditableClipOperations.Speed(clip, 0.5f);
        Assert.InRange(slow.FrameCount, clip.FrameCount * 2 - 3, clip.FrameCount * 2 + 1);

        var back = src.ReadClip(src.WriteClip(slow, original, out _))!;
        Assert.Equal(slow.FrameCount, back.FrameCount);
        Assert.Equal(slow.Duration, back.Duration, 3);
        Assert.Equal(clip.Duration * 2, back.Duration, 1);
    }

    private static Havok.hk2016.hkaSplineCompressedAnimation Spline(SekiroAnimSource src, byte[] hkx) =>
        Havok.Files.HavokFile.Read(hkx, HavokAnimationReader.ProfileOf(ProjectType.SDT), src.Compendium)
            .Objects.OfType<Havok.hk2016.hkaSplineCompressedAnimation>().Single();

    [Fact]
    public void ClipTiming_MatchesGameValues()
    {
        // (frames - 1) x float frame duration lands one bit high here (3.0000002); the game has 3 and crashes on more
        Assert.Equal(3.0000002f, 90 * (1f / 30f));
        Assert.Equal(3f, ClipTiming.Span(90, 1f / 30f));
        Assert.Equal(8.5f, ClipTiming.Span(255, 1f / 30f));
        Assert.Equal(0.11764706f, ClipTiming.InverseSpan(255, 1f / 30f));
        Assert.Equal(1f / 30f, ClipTiming.FrameDuration(0.03333333f));
        Assert.Equal(6.6f, ClipTiming.Span(396, 0.016666666f));
        Assert.Equal(1f / 60f, ClipTiming.FrameDuration(0.016666668f));
    }

    [RequiresSekiroInstallFact]
    public void ClipTiming_ReproducesEveryVanillaDuration()
    {
        foreach (var chr in new[] { "c5060", "c5400" })
        {
            var bnd = Anibnd(chr);
            var src = SekiroAnimSource.FromBinder(bnd);
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".hkx") && !f.Name.EndsWith("skeleton.hkx")))
            {
                var a = Spline(src, f.Bytes);
                Assert.True(a.m_duration == ClipTiming.Span(a.m_numFrames - 1, a.m_frameDuration),
                    $"{chr} {Path.GetFileName(f.Name)}: {a.m_duration:R} vs {ClipTiming.Span(a.m_numFrames - 1, a.m_frameDuration):R}");
            }
        }
    }

    [RequiresSekiroInstallFact]
    public void Write_KeepsTheGamesExactTimes()
    {
        // c7400 a000_003000: 91 frames, 3 s. Written with a float product it became 3.0000002 and Sekiro crashed
        // loading the chr (and on in-game reload).
        var bnd = Anibnd("c7400");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, 3000);
        var before = Spline(src, original);
        var after = Spline(src, src.WriteClip(src.ReadClip(original)!, original, out _));

        Assert.Equal(before.m_numFrames, after.m_numFrames);
        Assert.True(before.m_duration == after.m_duration, $"duration {before.m_duration:R} -> {after.m_duration:R}");
        Assert.Equal(1f / 30f, after.m_frameDuration);
        Assert.Equal(ClipTiming.Span(after.m_maxFramesPerBlock - 1, after.m_frameDuration), after.m_blockDuration);
        var refFrame = Havok.Files.HavokFile.Read(src.WriteClip(src.ReadClip(original)!, original, out _),
            HavokAnimationReader.ProfileOf(ProjectType.SDT), src.Compendium).Objects
            .OfType<Havok.hk2016.hkaDefaultAnimatedReferenceFrame>().Single();
        Assert.True(refFrame.m_duration == before.m_duration, $"root motion duration {refFrame.m_duration:R}");
    }

    [RequiresSekiroInstallFact]
    public void ClipTimingFix_PatchesOnlyTheDurationFloats()
    {
        var bnd = Anibnd("c7400");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, 3000);
        Assert.Null(ClipTiming.Check(ProjectType.SDT, original, src.Compendium));
        Assert.Null(ClipTiming.Fix(ProjectType.SDT, original, src.Compendium, out _, out _));

        // What the old writer produced: 3.0000002 for 3 s, on the animation and on its root motion.
        var doc = Havok.Files.HavokFile.Read(original, HavokAnimationReader.ProfileOf(ProjectType.SDT), src.Compendium);
        doc.Objects.OfType<Havok.hk2016.hkaSplineCompressedAnimation>().Single().m_duration = 90 * (1f / 30f);
        doc.Objects.OfType<Havok.hk2016.hkaDefaultAnimatedReferenceFrame>().Single().m_duration = 90 * (1f / 30f);
        byte[] broken = Havok.Files.HavokFile.Write(doc);

        var issue = ClipTiming.Check(ProjectType.SDT, broken, src.Compendium);
        Assert.NotNull(issue);
        Assert.Equal(3f, issue!.Expected);
        Assert.Equal(3.0000002f, issue.Duration);

        byte[]? repaired = ClipTiming.Fix(ProjectType.SDT, broken, src.Compendium, out _, out bool rewritten);
        Assert.NotNull(repaired);
        Assert.False(rewritten);
        Assert.Equal(broken.Length, repaired!.Length);
        int changed = Enumerable.Range(0, broken.Length).Count(i => broken[i] != repaired[i]);
        Assert.InRange(changed, 1, 8); // two floats, nothing else
        Assert.Null(ClipTiming.Check(ProjectType.SDT, repaired, src.Compendium));
    }

    [RequiresSekiroInstallFact]
    public void ClipEncoding_FindsThreeComp48_AndReEncodingRemovesIt()
    {
        // c5400 a000_003011 is one of the few vanilla clips stored as THREECOMP48; c7400 a000_003000 is THREECOMP40
        var bnd = Anibnd("c5400");
        var src = SekiroAnimSource.FromBinder(bnd);
        byte[] original = ClipFile(bnd, 3011);
        var health = ClipEncoding.Inspect(ProjectType.SDT, original, src.Compendium);
        Assert.True(health.ThreeComp48Tracks > 0);
        Assert.Null(health.Timing);

        byte[] reEncoded = src.WriteClip(src.ReadClip(original)!, original, out _);
        var after = ClipEncoding.Inspect(ProjectType.SDT, reEncoded, src.Compendium);
        Assert.Equal(0, after.ThreeComp48Tracks);
        Assert.Null(after.Timing);

        var c7400 = Anibnd("c7400");
        Assert.Equal(0, ClipEncoding.Inspect(ProjectType.SDT, ClipFile(c7400, 3000), SekiroAnimSource.FromBinder(c7400).Compendium).ThreeComp48Tracks);
    }
}
