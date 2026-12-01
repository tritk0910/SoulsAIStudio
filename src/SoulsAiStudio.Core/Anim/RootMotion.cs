// Travel measures (ground / vertical / turn / speed) follow Smithbox 3.0.0,
// src/Smithbox.Program/Editors/Animation Editor/Tools/AnimationRootMotionTool.cs
// (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md).
// Sampling matches SoulsAssetPipeline RootMotionData.GetSampleClamped (DS Anim Studio), so the numbers agree with playback.
using System.Numerics;

namespace SoulsAiStudio.Core.Anim;

/// <summary>
/// A clip's root motion as Havok stores it (hkaDefaultAnimatedReferenceFrame): one cumulative sample per frame, XYZ =
/// translation from the clip's start in the clip's space, W = turn (radians, about the up axis). Read only.
/// </summary>
public sealed class RootMotionClip
{
    /// <summary>
    /// The way a FromSoftware character faces in its clip's root motion space: −Z. Checked on Sekiro: a000_405000 (walk
    /// front) moves −Z, a000_405001 (walk back) +Z. Havok's own <c>m_forward</c> field says +Z and is NOT the facing.
    /// </summary>
    public static readonly Vector3 FromSoftFacing = -Vector3.UnitZ;

    /// <param name="up">Havok's up axis (Sekiro: +Y).</param>
    /// <param name="facing">The character's facing at the clip's start; default <see cref="FromSoftFacing"/>.</param>
    public RootMotionClip(IReadOnlyList<Vector4> frames, float duration, Vector3? up = null, Vector3? facing = null)
    {
        if (frames.Count == 0) throw new ArgumentException("No root motion frames.", nameof(frames));
        Frames = frames;
        Duration = Math.Max(0, duration);
        Up = up is { } u && u.LengthSquared() > 1e-8f ? Vector3.Normalize(u) : Vector3.UnitY;
        var f = facing is { } fw && fw.LengthSquared() > 1e-8f ? Vector3.Normalize(fw) : FromSoftFacing;
        f -= Up * Vector3.Dot(f, Up); // kept on the ground plane
        Forward = f.LengthSquared() > 1e-8f ? Vector3.Normalize(f) : FromSoftFacing;
    }

    public IReadOnlyList<Vector4> Frames { get; }
    public float Duration { get; }
    public Vector3 Up { get; }
    /// <summary>The character's facing at the start, on the ground plane ("forward" travel is measured along it).</summary>
    public Vector3 Forward { get; }

    /// <summary>Seconds between two samples (0 for a single sample).</summary>
    public float SampleInterval => Frames.Count > 1 ? Duration / (Frames.Count - 1) : 0;

    /// <summary>True when the root never moves or turns (a clip without root motion stores zeros).</summary>
    public bool IsStill => Frames.All(f => MathF.Abs(f.X) < 1e-5f && MathF.Abs(f.Y) < 1e-5f && MathF.Abs(f.Z) < 1e-5f && MathF.Abs(f.W) < 1e-5f);

    /// <summary>The sample at <paramref name="time"/> seconds (clamped to the clip, linear between samples), as DSAS plays it.</summary>
    public Vector4 Sample(float time)
    {
        if (Frames.Count == 1 || time <= 0 || Duration <= 0) return Frames[0];
        if (time >= Duration) return Frames[^1];
        float frame = time / SampleInterval;
        int a = (int)MathF.Floor(frame);
        int b = Math.Min(a + 1, Frames.Count - 1);
        return Vector4.Lerp(Frames[a], Frames[b], frame - a);
    }

    /// <summary>The root moved from the clip's start to <paramref name="time"/>, split into ground / up / forward.</summary>
    public RootTravel TravelAt(float time)
    {
        var s = Sample(time) - Frames[0];
        var d = new Vector3(s.X, s.Y, s.Z);
        float up = Vector3.Dot(d, Up);
        var ground = d - Up * up;
        return new RootTravel(time, ground.Length(), up, Vector3.Dot(ground, Forward), s.W * 180f / MathF.PI);
    }

    /// <summary>Whole-clip figures (Smithbox's Travel section) plus the path length and the highest / lowest point.</summary>
    public RootMotionSummary Summarize()
    {
        var end = TravelAt(Duration);
        float path = 0, maxUp = 0, minUp = 0, farthest = 0;
        for (int i = 0; i < Frames.Count; i++)
        {
            var d = ToVector3(Frames[i] - Frames[0]);
            float up = Vector3.Dot(d, Up);
            maxUp = Math.Max(maxUp, up);
            minUp = Math.Min(minUp, up);
            farthest = Math.Max(farthest, (d - Up * up).Length());
            if (i > 0)
            {
                var step = ToVector3(Frames[i] - Frames[i - 1]);
                path += (step - Up * Vector3.Dot(step, Up)).Length();
            }
        }
        float speed = Duration > 0 ? end.Ground / Duration : 0;
        return new RootMotionSummary(Duration, Frames.Count, end.Ground, end.Forward, end.Vertical, end.TurnDegrees, speed, path, farthest, maxUp, minUp);
    }

    /// <summary>Per-sample ground distance from the start (for a curve).</summary>
    public float[] GroundCurve() => Frames.Select(f => Ground(ToVector3(f - Frames[0]))).ToArray();

    /// <summary>Per-sample turn from the start in degrees (for a curve).</summary>
    public float[] TurnCurve() => Frames.Select(f => (f.W - Frames[0].W) * 180f / MathF.PI).ToArray();

    /// <summary>Ground speed per sample interval (m/s), first sample 0 (where a lunge accelerates).</summary>
    public float[] SpeedCurve()
    {
        var r = new float[Frames.Count];
        float dt = SampleInterval;
        for (int i = 1; i < Frames.Count && dt > 0; i++) r[i] = Ground(ToVector3(Frames[i] - Frames[i - 1])) / dt;
        return r;
    }

    private float Ground(Vector3 d) => (d - Up * Vector3.Dot(d, Up)).Length();
    private static Vector3 ToVector3(Vector4 v) => new(v.X, v.Y, v.Z);
}

/// <param name="Time">Seconds from the clip's start.</param>
/// <param name="Ground">Straight-line distance along the ground from the start (m).</param>
/// <param name="Vertical">Up (+) or down (−) from the start (m).</param>
/// <param name="Forward">Ground travel along the direction the character faced at the start (m; negative = backwards).</param>
/// <param name="TurnDegrees">Turn from the start (degrees).</param>
public readonly record struct RootTravel(float Time, float Ground, float Vertical, float Forward, float TurnDegrees);

/// <param name="Ground">End point's distance along the ground from the start (m), as Smithbox shows it.</param>
/// <param name="Forward">End point's ground travel along the starting facing (m).</param>
/// <param name="Vertical">End point up/down (m).</param>
/// <param name="TurnDegrees">Total turn (degrees).</param>
/// <param name="Speed">Average ground speed (Ground / duration, m/s).</param>
/// <param name="PathLength">Length of the ground path (≥ Ground when the path curves or comes back).</param>
/// <param name="Farthest">Farthest ground distance from the start at any frame.</param>
/// <param name="HighestRise">Highest point above the start (m).</param>
/// <param name="LowestDrop">Lowest point below the start (m, ≤ 0).</param>
public sealed record RootMotionSummary(float Duration, int SampleCount, float Ground, float Forward, float Vertical, float TurnDegrees,
    float Speed, float PathLength, float Farthest, float HighestRise, float LowestDrop);
