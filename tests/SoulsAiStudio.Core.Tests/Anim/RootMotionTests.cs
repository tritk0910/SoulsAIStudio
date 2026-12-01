using System.Numerics;
using SoulsAiStudio.Core.Anim;

namespace SoulsAiStudio.Core.Tests.Anim;

public class RootMotionTests
{
    private const float Eps = 1e-4f;

    /// <summary>31 samples over 1 s: forward 3 m (FromSoft characters face −Z), rising then landing, turning 90°.</summary>
    private static RootMotionClip Lunge()
    {
        var frames = new List<Vector4>();
        for (int i = 0; i <= 30; i++)
        {
            float t = i / 30f;
            frames.Add(new Vector4(0, MathF.Sin(t * MathF.PI) * 0.5f, -3 * t, MathF.PI / 2 * t));
        }
        return new RootMotionClip(frames, 1f);
    }

    [Fact]
    public void Summary_ForwardLunge()
    {
        var s = Lunge().Summarize();
        Assert.Equal(3f, s.Ground, Eps);
        Assert.Equal(3f, s.Forward, Eps);
        Assert.Equal(0f, s.Vertical, Eps);
        Assert.Equal(90f, s.TurnDegrees, 1e-3f);
        Assert.Equal(3f, s.Speed, Eps);
        Assert.Equal(3f, s.PathLength, 1e-3f);
        Assert.Equal(0.5f, s.HighestRise, 1e-3f);
        Assert.Equal(0f, s.LowestDrop, Eps);
        Assert.Equal(31, s.SampleCount);
    }

    [Fact]
    public void TravelAt_InterpolatesBetweenSamples_AndClamps()
    {
        var clip = Lunge();
        Assert.Equal(1.5f, clip.TravelAt(0.5f).Forward, 1e-3f);
        Assert.Equal(0.05f, clip.TravelAt(1 / 60f).Forward, 1e-3f); // half way between samples 0 and 1
        Assert.Equal(3f, clip.TravelAt(5f).Ground, Eps);              // past the end: clamped
        Assert.Equal(0f, clip.TravelAt(-1f).Ground, Eps);
    }

    [Fact]
    public void Backstep_HasNegativeForward_PositiveGround()
    {
        var clip = new RootMotionClip([Vector4.Zero, new Vector4(0, 0, 2, 0)], 0.5f); // +Z = backwards
        var s = clip.Summarize();
        Assert.Equal(2f, s.Ground, Eps);
        Assert.Equal(-2f, s.Forward, Eps);
    }

    [Fact]
    public void CurvedPath_PathLongerThanStraightDistance()
    {
        // Out 2 m and back 1 m: end 1 m away, path 3 m, farthest 2 m.
        var clip = new RootMotionClip([Vector4.Zero, new Vector4(0, 0, 2, 0), new Vector4(0, 0, 1, 0)], 1f);
        var s = clip.Summarize();
        Assert.Equal(1f, s.Ground, Eps);
        Assert.Equal(3f, s.PathLength, Eps);
        Assert.Equal(2f, s.Farthest, Eps);
    }

    [Fact]
    public void Sample_MatchesDsasGetSampleClamped()
    {
        // DSAS: frame = time / (Duration / (Frames.Length - 1)); lerp(floor, ceil, frame % 1).
        var clip = Lunge();
        foreach (float time in new[] { 0f, 0.01f, 0.333f, 0.5f, 0.999f, 1f })
        {
            var frames = clip.Frames;
            Vector4 expected;
            if (time <= 0) expected = frames[0];
            else if (time >= clip.Duration) expected = frames[^1];
            else
            {
                float f = time / (clip.Duration / (frames.Count - 1));
                expected = Vector4.Lerp(frames[(int)MathF.Floor(f)], frames[(int)MathF.Ceiling(f)], f % 1f);
            }
            var got = clip.Sample(time);
            Assert.True(Vector4.Distance(expected, got) < 1e-5f, $"t={time}: {expected} vs {got}");
        }
    }

    [Fact]
    public void StillClip_And_SingleSample()
    {
        Assert.True(new RootMotionClip([Vector4.Zero, Vector4.Zero], 1f).IsStill);
        var one = new RootMotionClip([Vector4.Zero], 0f);
        Assert.Equal(0f, one.Summarize().Ground);
        Assert.Equal(0f, one.Summarize().Speed);
    }

    [Fact]
    public void Curves_HaveOneValuePerSample()
    {
        var clip = Lunge();
        Assert.Equal(31, clip.GroundCurve().Length);
        Assert.Equal(90f, clip.TurnCurve()[^1], 1e-3f);
        Assert.Equal(0f, clip.SpeedCurve()[0]);
        Assert.Equal(3f, clip.SpeedCurve()[15], 1e-2f);
    }

    [Fact]
    public void Markers_HitboxBulletAndComboCut_SortedByFrame()
    {
        static byte[] Judge(int off, int id) { var b = new byte[16]; BitConverter.GetBytes(id).CopyTo(b, off); return b; }
        var events = new[]
        {
            new SoulsAiStudio.Core.Combo.TaeEventData(0, 30, 40, BitConverter.GetBytes(23)),  // ComboAttack Queued
            new SoulsAiStudio.Core.Combo.TaeEventData(0, 5, 10, BitConverter.GetBytes(86)),   // another flag: ignored
            new SoulsAiStudio.Core.Combo.TaeEventData(1, 17, 21, Judge(8, 100)),
            new SoulsAiStudio.Core.Combo.TaeEventData(2, 25, 26, Judge(8, 200)),
            new SoulsAiStudio.Core.Combo.TaeEventData(67, 1, 2, BitConverter.GetBytes(5060040)), // SpEffect: ignored
        };
        var m = RootMotionMarkers.Find(events);
        Assert.Equal([RootMotionMarkerKind.Hitbox, RootMotionMarkerKind.Bullet, RootMotionMarkerKind.ComboCut], m.Select(x => x.Kind));
        Assert.Equal(17, m[0].Frame);
        Assert.Contains("judge 100", m[0].Label);
        Assert.Equal(30, m[2].Frame);
    }

    [Fact]
    public void CustomUpAxis_IsRespected()
    {
        // Up = +Z: moving along Z is vertical, not ground.
        var clip = new RootMotionClip([Vector4.Zero, new Vector4(0, 0, 2, 0)], 1f, up: Vector3.UnitZ, facing: Vector3.UnitY);
        var s = clip.Summarize();
        Assert.Equal(0f, s.Ground, Eps);
        Assert.Equal(2f, s.Vertical, Eps);
    }
}
