#nullable enable
using Havok;
using System;
using System.Collections;
using System.Linq;

namespace SoulsAiStudio.Core.Anim.Editing;

/// <summary>
///     How a spline clip's rotations are stored, read from its track masks alone (nothing is decoded). Sekiro's own
///     clips are THREECOMP40, a few THREECOMP48. Clips another tool wrote as THREECOMP48 crashed the game on load and
///     on an in-game reload (Severance c7400 a000_003009 and a000_003041, 2026-12), while the same motion re-encoded by
///     this app (THREECOMP40, as vanilla) played: such clips are worth re-encoding.
/// </summary>
public static class ClipEncoding
{
    /// <summary>RotationQuantizationType THREECOMP48 (bits 2-5 of a track mask's first byte)</summary>
    public const int ThreeComp48 = 2;

    /// <summary>Timing and rotation format of a clip, from one read of the file.</summary>
    public static ClipHealth Inspect(ProjectType game, byte[] hkx, HavokCompendium? compendium)
    {
        var document = Havok.Files.HavokFile.Read(ClipTiming.Unpack(hkx), HavokAnimationReader.ProfileOf(game), compendium);
        return new ClipHealth(ClipTiming.Inspect(document), RotationTracks(document, ThreeComp48));
    }

    /// <summary>
    ///     How many transform tracks (over every block) store rotations with <paramref name="quantization" />. A block
    ///     starts with one 4-byte mask per transform track: quantizations, then position, rotation and scale flags.
    /// </summary>
    public static int RotationTracks(HavokDocument document, int quantization)
    {
        var spline = document.Objects.FirstOrDefault(ClipTiming.IsSpline);
        if (spline == null)
            return 0;

        int tracks = ClipTiming.GetInt(spline, "m_numberOfTransformTracks");
        var data = Bytes(ClipTiming.Field(spline, "m_data").GetValue(spline));
        var offsets = ClipTiming.Field(spline, "m_blockOffsets").GetValue(spline) as IEnumerable;
        if (data == null || offsets == null)
            return 0;

        int count = 0;
        foreach (var o in offsets)
        {
            long start = Convert.ToInt64(o);
            for (int t = 0; t < tracks; t++)
            {
                long at = start + t * 4;
                if (at + 4 > data.Length)
                    break;
                byte quantizations = data[at];
                byte rotationFlags = data[at + 2];
                if (rotationFlags != 0 && ((quantizations >> 2) & 0xF) == quantization)
                    count++;
            }
        }

        return count;
    }

    private static byte[]? Bytes(object? value) => value switch
    {
        byte[] b => b,
        System.Collections.Generic.IEnumerable<byte> l => l.ToArray(),
        IEnumerable e => e.Cast<object>().Select(Convert.ToByte).ToArray(),
        _ => null
    };
}

/// <summary>What <see cref="ClipEncoding.Inspect" /> found.</summary>
/// <param name="Timing">The duration issue, or null when the durations are exact</param>
/// <param name="ThreeComp48Tracks">Tracks (over every block) whose rotations are THREECOMP48</param>
public sealed record ClipHealth(ClipTimingIssue? Timing, int ThreeComp48Tracks);
