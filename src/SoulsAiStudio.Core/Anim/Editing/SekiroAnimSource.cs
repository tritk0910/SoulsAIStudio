using System.Numerics;
using Havok;
using SoulsFormats;

namespace SoulsAiStudio.Core.Anim.Editing;

/// <summary>
/// The Havok context of one Sekiro character's anibnd, for reading clips as editable frames and writing them back as
/// hk2016 tagfiles (the ported Smithbox 3.0 Havok stack: <see cref="EditableClip"/>, <see cref="HavokClipWriter"/>,
/// <see cref="SplineCompressedEncoder"/>). UI-free; the app bridge (SoulsAIStudio/SoulsAiStudio/AnimEditBridge.cs) gets
/// the bytes from DSAS's loaded binder and puts written clips back.
/// <para>
/// Sekiro anibnd layout (c5060): skeleton.hkx = binder ID 1000000, the type compendium (TCM0) = 7000000, each clip
/// aXXX_YYYYYY.hkx = 1000000000 + full animation ID (category × 1,000,000 + sub ID). All are tagfiles whose types
/// live in the compendium.
/// </para>
/// </summary>
public sealed class SekiroAnimSource
{
    public const ProjectType Game = ProjectType.SDT;
    public const int SkeletonBinderId = 1_000_000;
    public const int CompendiumBinderId = 7_000_000;
    public const long ClipBinderIdBase = 1_000_000_000;

    public HavokSkeletonData Skeleton { get; }
    public HavokCompendium? Compendium { get; }

    private SekiroAnimSource(HavokSkeletonData skeleton, HavokCompendium? compendium)
    {
        Skeleton = skeleton;
        Compendium = compendium;
    }

    /// <summary>From the skeleton and compendium files (DCX or not); <paramref name="compendium"/> may be null for files that carry their types.</summary>
    public static SekiroAnimSource FromFiles(byte[] skeletonHkx, byte[]? compendium)
    {
        var comp = HavokAnimationReader.ReadCompendium(Game, compendium);
        var skeleton = HavokAnimationReader.ReadSkeleton(Game, skeletonHkx, comp)
                       ?? throw new InvalidDataException("The skeleton file has no skeleton.");
        return new SekiroAnimSource(skeleton, comp);
    }

    /// <summary>
    /// From an anibnd's files (binder IDs <see cref="SkeletonBinderId"/> and <see cref="CompendiumBinderId"/>). The
    /// player's c0000.anibnd keeps its skeleton.hkx at another ID (4000000), so a file named skeleton.hkx is the fallback.
    /// </summary>
    public static SekiroAnimSource FromBinder(IBinder anibnd)
    {
        var skeleton = SkeletonFile(anibnd)
                       ?? throw new InvalidDataException("The anibnd has no skeleton.hkx (binder ID 1000000).");
        var compendium = anibnd.Files.FirstOrDefault(f => f.ID == CompendiumBinderId);
        return FromFiles(skeleton.Bytes, compendium?.Bytes);
    }

    /// <summary>The anibnd's skeleton.hkx: binder ID 1000000, else the file named skeleton.hkx; null when there is none.</summary>
    public static BinderFile? SkeletonFile(IBinder anibnd) =>
        anibnd.Files.FirstOrDefault(f => f.ID == SkeletonBinderId)
        ?? anibnd.Files.FirstOrDefault(f => f.Name.EndsWith("\\skeleton.hkx", StringComparison.OrdinalIgnoreCase)
                                            || f.Name.Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase));

    /// <summary>Binder ID of a clip: 1000000000 + full animation ID (a000_003000 → 1000003000).</summary>
    public static long ClipBinderId(long fullAnimId) => ClipBinderIdBase + fullAnimId;

    /// <summary>The clip of an HKX file as frames (one local pose per frame, by transform track). Null when it has no clip this reader decodes.</summary>
    public EditableClip? ReadClip(byte[] hkx) => EditableClip.Read(Game, hkx, Compendium, Skeleton);

    /// <summary>
    /// Writes <paramref name="clip"/> in place of the animation of <paramref name="baseHkx"/> (normally the clip's own
    /// file): binding, annotations and property bag are kept, so the result binds to the skeleton as before. Offset
    /// layers are baked. The result is an uncompressed hk2016 tagfile, as the anibnd stores clips.
    /// </summary>
    public byte[] WriteClip(EditableClip clip, byte[] baseHkx, out HavokClipWriteResult result,
        HavokClipFormat format = HavokClipFormat.Auto, SplineEncodeSettings? settings = null) =>
        clip.Write(Game, baseHkx, Compendium, out result, format, settings);

    /// <summary>Model-space pose of a clip at a frame (root motion not applied), by skeleton bone.</summary>
    public (Vector3 Position, Quaternion Rotation, Vector3 Scale)[] ModelPose(EditableClip clip, float frame) =>
        clip.ModelPose(Skeleton, frame);
}

/// <summary>How far two clips of the same binding differ: the largest per-track position (m) and rotation (degrees) gap over every frame.</summary>
public readonly record struct ClipDifference(float MaxPosition, float MaxRotationDegrees, int WorstTrack, int WorstFrame,
    int FrameCountA, int FrameCountB)
{
    public static ClipDifference Of(EditableClip a, EditableClip b, int? onlyTrack = null)
    {
        int frames = Math.Min(a.FrameCount, b.FrameCount);
        int tracks = Math.Min(a.TrackCount, b.TrackCount);
        float maxPos = 0, maxRot = 0;
        int worstTrack = -1, worstFrame = -1;
        for (int f = 0; f < frames; f++)
            for (int t = 0; t < tracks; t++)
            {
                if (onlyTrack is int only && t != only) continue;
                var x = a.Frames[f][t];
                var y = b.Frames[f][t];
                float pos = Vector3.Distance(x.Translation, y.Translation);
                float dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(x.Rotation), Quaternion.Normalize(y.Rotation))));
                float rot = 2 * MathF.Acos(dot) * 180 / MathF.PI;
                if (pos > maxPos || rot > maxRot) { worstTrack = t; worstFrame = f; }
                maxPos = MathF.Max(maxPos, pos);
                maxRot = MathF.Max(maxRot, rot);
            }
        return new ClipDifference(maxPos, maxRot, worstTrack, worstFrame, a.FrameCount, b.FrameCount);
    }
}
