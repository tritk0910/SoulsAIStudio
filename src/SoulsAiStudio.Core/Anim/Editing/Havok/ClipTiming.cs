#nullable enable
using Havok;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SoulsAiStudio.Core.Anim.Editing;

/// <summary>
///     Times written into a clip, computed the way the game's own clips have them: the frame rate is a whole number
///     (30, 60) and a time is <c>frames / fps</c> worked out in double and rounded once to float (3.0, 8.5,
///     0.033333335). Multiplying the float frame duration instead can land one bit high (90 x 0.033333335 =
///     3.0000002): Sekiro then reads a frame past the end of the clip and crashes on load or on an in-game reload.
/// </summary>
public static class ClipTiming
{
    /// <summary>The clip's frame rate, snapped to the whole number its frame duration is meant to be</summary>
    public static double FramesPerSecond(float frameDuration)
    {
        if (frameDuration <= 0)
            return 30;

        var fps = 1.0 / frameDuration;
        var whole = Math.Round(fps);
        return whole > 0 && Math.Abs(fps - whole) < 1e-3 * fps ? whole : fps;
    }

    /// <summary>The frame duration as the game stores it (1/30f for a 30 fps clip)</summary>
    public static float FrameDuration(float frameDuration) => (float)(1.0 / FramesPerSecond(frameDuration));

    /// <summary>The time <paramref name="frames" /> frame steps take: the clip's duration for frameCount - 1</summary>
    public static float Span(int frames, float frameDuration) => (float)(Math.Max(frames, 0) / FramesPerSecond(frameDuration));

    /// <summary>1 / <see cref="Span" />, or 0 for an empty span</summary>
    public static float InverseSpan(int frames, float frameDuration) =>
        frames > 0 ? (float)(FramesPerSecond(frameDuration) / frames) : 0;

    /// <summary>
    ///     The clip's duration when it is not the game's exact one (a spline clip whose duration, or its root motion's,
    ///     is a bit off <c>(frames - 1) / fps</c>), else null. Files written by older tools (and by this app before
    ///     ClipTiming) can have 3.0000002 for 3, which crashes Sekiro.
    /// </summary>
    public static ClipTimingIssue? Check(ProjectType game, byte[] hkx, HavokCompendium? compendium) =>
        Inspect(Havok.Files.HavokFile.Read(Unpack(hkx), HavokAnimationReader.ProfileOf(game), compendium));

    /// <summary>
    ///     The file with its durations set to the exact ones (animation and root motion), or null when they already
    ///     are. The animation is not re-encoded: the duration floats are patched in place, so every other byte stays
    ///     as it was (a file another tool wrote keeps its layout). Only when a field can't be found for certain is the
    ///     file written out again (<paramref name="rewritten" />).
    /// </summary>
    public static byte[]? Fix(ProjectType game, byte[] hkx, HavokCompendium? compendium, out ClipTimingIssue? issue,
        out bool rewritten)
    {
        rewritten = false;
        var raw = Unpack(hkx);
        var document = Havok.Files.HavokFile.Read(raw, HavokAnimationReader.ProfileOf(game), compendium);
        issue = Inspect(document);
        if (issue == null)
            return null;

        var spline = document.Objects.First(IsSpline);
        var patched = PatchInPlace(raw, issue, GetInt(spline, "m_type"), GetInt(spline, "m_numberOfTransformTracks"));
        if (patched != null && Inspect(Havok.Files.HavokFile.Read(patched, HavokAnimationReader.ProfileOf(game), compendium)) == null)
            return patched;

        foreach (var o in document.Objects)
        {
            if (IsSpline(o) || IsReferenceFrame(o))
                SetFloat(o, "m_duration", issue.Expected);
        }

        rewritten = true;
        return Havok.Files.HavokFile.Write(document);
    }

    /// <summary>
    ///     Patches the duration floats inside the tagfile's DATA section: the animation's sits between its type
    ///     (m_type) and its transform track count, the root motion's right after its up and forward vectors. Some
    ///     exporters store the same object more than once: every copy is patched. Null when one of them isn't found.
    /// </summary>
    private static byte[]? PatchInPlace(byte[] raw, ClipTimingIssue issue, int animType, int trackCount)
    {
        if (!TryFindData(raw, out int start, out int end))
            return null;

        var result = (byte[])raw.Clone();
        var anims = FindAll(raw, start, end, issue.Duration, at =>
            ReadInt(raw, at - 4) == animType && ReadInt(raw, at + 4) == trackCount);
        if (anims.Count == 0)
            return null;
        anims.ForEach(at => WriteFloat(result, at, issue.Expected));

        if (issue.RootDuration is { } root)
        {
            var roots = FindAll(raw, start, end, root, at =>
                at - 32 >= start && ReadFloat(raw, at - 28) == 1f && ReadFloat(raw, at - 8) == 1f // up (0,1,0,0), forward (0,0,1,0)
                && ReadFloat(raw, at - 32) == 0f && ReadFloat(raw, at - 24) == 0f && ReadFloat(raw, at - 20) == 0f
                && ReadFloat(raw, at - 16) == 0f && ReadFloat(raw, at - 12) == 0f && ReadFloat(raw, at - 4) == 0f);
            if (roots.Count == 0)
                return null;
            roots.ForEach(at => WriteFloat(result, at, issue.Expected));
        }

        return result;
    }

    private static List<int> FindAll(byte[] raw, int start, int end, float value, Func<int, bool> context)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        var found = new List<int>();
        for (int at = start + 4; at + 8 <= end; at += 4)
        {
            if (ReadInt(raw, at) == bits && context(at))
                found.Add(at);
        }

        return found;
    }

    /// <summary>The DATA section's payload in a TAG0 tagfile (sections: big-endian size with flags, then a 4-char tag)</summary>
    private static bool TryFindData(byte[] raw, out int start, out int end)
    {
        start = end = 0;
        if (raw.Length < 16 || raw[4] != 'T' || raw[5] != 'A' || raw[6] != 'G' || raw[7] != '0')
            return false;
        int at = 8;
        while (at + 8 <= raw.Length)
        {
            int size = (raw[at] & 0x3F) << 24 | raw[at + 1] << 16 | raw[at + 2] << 8 | raw[at + 3];
            if (size < 8 || at + size > raw.Length)
                return false;
            if (raw[at + 4] == 'D' && raw[at + 5] == 'A' && raw[at + 6] == 'T' && raw[at + 7] == 'A')
            {
                start = at + 8;
                end = at + size;
                return true;
            }

            at += size;
        }

        return false;
    }

    private static int ReadInt(byte[] b, int at) => at >= 0 && at + 4 <= b.Length ? BitConverter.ToInt32(b, at) : int.MinValue;
    private static float ReadFloat(byte[] b, int at) => at >= 0 && at + 4 <= b.Length ? BitConverter.ToSingle(b, at) : float.NaN;
    private static void WriteFloat(byte[] b, int at, float value) => BitConverter.TryWriteBytes(b.AsSpan(at, 4), value);

    internal static ClipTimingIssue? Inspect(Havok.HavokDocument document)
    {
        var spline = document.Objects.FirstOrDefault(IsSpline);
        if (spline == null)
            return null;

        int frames = GetInt(spline, "m_numFrames");
        float frameDuration = GetFloat(spline, "m_frameDuration");
        float duration = GetFloat(spline, "m_duration");
        float expected = Span(frames - 1, frameDuration);
        float? rootDuration = document.Objects.FirstOrDefault(IsReferenceFrame) is { } r ? GetFloat(r, "m_duration") : null;
        // Bitwise: the point is the last bit
        if (duration == expected && (rootDuration == null || rootDuration == expected))
            return null;
        return new ClipTimingIssue(frames, frameDuration, duration, rootDuration, expected);
    }

    internal static bool IsSpline(object o) => o.GetType().Name == "hkaSplineCompressedAnimation";
    private static bool IsReferenceFrame(object o) => o.GetType().Name == "hkaDefaultAnimatedReferenceFrame";

    internal static System.Reflection.FieldInfo Field(object o, string name) =>
        o.GetType().GetField(name) ?? throw new MissingFieldException(o.GetType().Name, name);

    private static float GetFloat(object o, string name) => Convert.ToSingle(Field(o, name).GetValue(o));
    internal static int GetInt(object o, string name) => Convert.ToInt32(Field(o, name).GetValue(o));
    private static void SetFloat(object o, string name, float value) => Field(o, name).SetValue(o, value);

    internal static byte[] Unpack(byte[] data) => SoulsFormats.DCX.Is(data) ? SoulsFormats.DCX.Decompress(data, out _) : data;
}

/// <summary>A clip whose duration is off the game's exact value (see <see cref="ClipTiming.Check" />).</summary>
/// <param name="RootDuration">Its root motion's duration, or null without root motion</param>
public sealed record ClipTimingIssue(int FrameCount, float FrameDuration, float Duration, float? RootDuration, float Expected)
{
    public string Describe() =>
        FormattableString.Invariant($"duration {Duration:R} s, should be {Expected:R} s ({FrameCount} frames at {Math.Round(ClipTiming.FramesPerSecond(FrameDuration))} fps)") +
        (RootDuration is { } r && r != Expected ? FormattableString.Invariant($"; root motion {r:R} s") : "");
}
