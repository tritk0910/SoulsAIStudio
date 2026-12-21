// Ported from Smithbox 3.0.0 (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors,
// GPLv3): src/Smithbox.Program/Editors/Animation Editor/Data/AnimationGravityCheck.cs (rise threshold, climb coverage,
// suggested window) and GUI/AnimationExportCheck.cs (the warnings listed before export). Changes: plain data in, no
// Smithbox types; the gravity flag is read from DS Anim Studio's TAE template XML instead of Smithbox's Defs/Enums.
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SoulsFormats;

namespace SoulsAiStudio.Core.Anim.Viewer;

/// <summary>The TAE event that sets a character flag and the FlagType value that turns gravity off.</summary>
public readonly record struct GravityFlag(int EventType, int Value);

/// <summary>
/// Finds the "gravity off" flag in a DS Anim Studio TAE template (<c>Res/TAE.Template.SDT.xml</c>): the action whose first
/// field is an enum with an entry named like "SetNoGravity" / "Disable Gravity" (Sekiro: ChrActionFlag 0, FlagType 27).
/// </summary>
public static class TaeGravityFlag
{
    public static GravityFlag? FromTemplateXml(string xml)
    {
        var root = XDocument.Parse(xml).Root;
        if (root == null) return null;
        foreach (var action in root.Elements("action"))
        {
            var first = action.Elements().FirstOrDefault();
            if (first == null || !int.TryParse(action.Attribute("id")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)) continue;
            foreach (var entry in first.Elements("entry"))
            {
                string name = entry.Attribute("name")?.Value ?? "";
                bool gravityOff = name.Contains("NoGravity", StringComparison.OrdinalIgnoreCase)
                                  || name.Contains("Disable Gravity", StringComparison.OrdinalIgnoreCase);
                if (gravityOff && int.TryParse(entry.Attribute("value")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                    return new GravityFlag(type, value);
            }
        }
        return null;
    }

    public static GravityFlag? FromTemplateFile(string path) => File.Exists(path) ? FromTemplateXml(File.ReadAllText(path)) : null;
}

/// <summary>A TAE event as the checks need it: type, window in seconds and its first 4-byte field (FlagType for event 0).</summary>
public readonly record struct CheckEvent(int Type, float Start, float End, int FirstField);

public enum GravityResult
{
    /// <summary>Not checked (no flag in the template, no root motion) or the root doesn't rise, or gravity is off over the climb.</summary>
    Fine,
    /// <summary>The root rises but the animation has no TAE entry.</summary>
    NoTimeAct,
    /// <summary>Gravity is never off while the root climbs.</summary>
    NotDisabled,
    /// <summary>Gravity is off over part of the climb only.</summary>
    PartlyDisabled,
}

/// <summary>Rising root motion against the TAE's gravity-off windows (Smithbox AnimationGravityCheck).</summary>
public static class GravityCheck
{
    /// <summary>Metres the root has to rise above its first frame before it counts as lifting the character.</summary>
    public const float RiseThreshold = 0.15f;
    /// <summary>Below this share of the climb with gravity off, a partly covered climb is warned about.</summary>
    public const float CoveredShare = 0.75f;

    /// <summary>
    /// From the first frame the root is above its start to the highest frame (the climb), every frame should have gravity
    /// off; vanilla clips turn gravity back on shortly before landing, so the way down isn't required.
    /// <paramref name="windows"/>: gravity-off windows in seconds, or null when the animation has no TAE entry.
    /// </summary>
    public static GravityResult Check(IReadOnlyList<Vector3> rootPositions, Vector3 up, float frameDuration,
        IReadOnlyList<(float Start, float End)>? windows, out (int First, int Peak, float Height) rise)
    {
        rise = default;
        if (rootPositions.Count < 2 || frameDuration <= 0) return GravityResult.Fine;
        up = up.LengthSquared() > 0 ? Vector3.Normalize(up) : Vector3.UnitY;
        float start = Vector3.Dot(rootPositions[0], up);
        int first = -1, peak = 0;
        float height = 0;
        for (int f = 0; f < rootPositions.Count; f++)
        {
            float h = Vector3.Dot(rootPositions[f], up) - start;
            if (h > RiseThreshold && first < 0) first = f;
            if (h > height) { height = h; peak = f; }
        }
        if (first < 0) return GravityResult.Fine;
        rise = (first, peak, height);
        if (windows == null) return GravityResult.NoTimeAct;
        int covered = 0;
        for (int f = first; f <= peak; f++)
        {
            float time = f * frameDuration;
            if (windows.Any(w => time >= w.Start - 1e-3f && time <= w.End + 1e-3f)) covered++;
        }
        // Vanilla climbs can lose gravity-off a frame or two early, so only a clearly short window is warned about.
        return covered == 0 ? GravityResult.NotDisabled
            : covered < CoveredShare * (peak - first + 1) ? GravityResult.PartlyDisabled
            : GravityResult.Fine;
    }

    /// <summary>Frames a gravity-off event should cover, the way vanilla clips have it: 0 to the last risen frame; null when the root doesn't rise.</summary>
    public static (int Start, int End)? SuggestedWindow(IReadOnlyList<Vector3> rootPositions, Vector3 up)
    {
        if (rootPositions.Count < 2) return null;
        up = up.LengthSquared() > 0 ? Vector3.Normalize(up) : Vector3.UnitY;
        float start = Vector3.Dot(rootPositions[0], up);
        int last = -1;
        for (int f = 0; f < rootPositions.Count; f++)
            if (Vector3.Dot(rootPositions[f], up) - start > RiseThreshold) last = f;
        return last < 0 ? null : (0, last);
    }
}

public enum AnimIssueKind { GravityNotDisabled, GravityPartlyDisabled, RisesWithoutTimeAct, EventsPastEnd, HkxWithoutTimeAct, ClipTiming, ForeignEncoding }

/// <summary>One warning about an animation. <paramref name="AnimId"/>: full ID (category × 1,000,000 + sub ID).</summary>
public sealed record AnimIssue(long AnimId, AnimIssueKind Kind, string Message);

/// <summary>What the checks need to know about one animation.</summary>
/// <param name="RootPositions">Root motion per frame (may be empty).</param>
/// <param name="Events">TAE events, or null when the animation has no TAE entry.</param>
public sealed record AnimCheckInput(long AnimId, float Duration, float FrameDuration, IReadOnlyList<Vector3> RootPositions, Vector3 Up,
    IReadOnlyList<CheckEvent>? Events);

/// <summary>
/// The warnings Smithbox lists before writing animations (AnimationExportCheck), for one character: rising root motion
/// without gravity off, TAE events that start after the clip's last frame, and HKX clips no TAE entry uses.
/// </summary>
public static class AnimationChecks
{
    public static string FormatId(long id) =>
        string.Create(CultureInfo.InvariantCulture, $"a{id / 1_000_000:D3}_{id % 1_000_000:D6}");

    public static List<AnimIssue> Check(IEnumerable<AnimCheckInput> anims, GravityFlag? gravity)
    {
        var issues = new List<AnimIssue>();
        foreach (var a in anims)
        {
            if (gravity is { } flag && a.RootPositions.Count > 1)
            {
                var windows = a.Events?.Where(e => e.Type == flag.EventType && e.FirstField == flag.Value).Select(e => (e.Start, e.End)).ToList();
                var r = GravityCheck.Check(a.RootPositions, a.Up, a.FrameDuration, windows, out var rise);
                string what = $"the root rises {rise.Height:0.00} m (frames {rise.First}–{rise.Peak})";
                string fix = GravityCheck.SuggestedWindow(a.RootPositions, a.Up) is { } w ? $"; suggested gravity-off window: frames {w.Start}–{w.End}" : "";
                switch (r)
                {
                    case GravityResult.NotDisabled: issues.Add(new(a.AnimId, AnimIssueKind.GravityNotDisabled, $"{what} but gravity is never off{fix}")); break;
                    case GravityResult.PartlyDisabled: issues.Add(new(a.AnimId, AnimIssueKind.GravityPartlyDisabled, $"{what}, gravity is off over part of the climb only{fix}")); break;
                    case GravityResult.NoTimeAct: issues.Add(new(a.AnimId, AnimIssueKind.RisesWithoutTimeAct, $"{what} and the animation has no TAE entry")); break;
                }
            }
            if (a.Events != null && a.Duration > 0 && a.FrameDuration > 0)
            {
                // A small tolerance: events placed exactly on the last frame are fine.
                float last = a.Duration + a.FrameDuration * 0.5f;
                int past = a.Events.Count(e => e.Start > last);
                if (past > 0)
                {
                    float firstPast = a.Events.Where(e => e.Start > last).Min(e => e.Start);
                    issues.Add(new(a.AnimId, AnimIssueKind.EventsPastEnd,
                        $"{past} TAE event{(past == 1 ? "" : "s")} start after the clip's last frame (from frame {firstPast / a.FrameDuration:0}, clip ends at frame {a.Duration / a.FrameDuration:0})"));
                }
            }
        }
        return issues;
    }

    private static readonly Regex HkxName = new(@"a(\d{2,3})_(\d{4,6})\.(hkx|hkt)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// HKX clips of an anibnd that no TAE animation uses (neither as its own ID nor as an imported HKX / imported anim):
    /// the game never plays them by that ID with events. Reads only the binder's file list and TAE files.
    /// </summary>
    public static List<AnimIssue> HkxWithoutTimeAct(string anibndPath)
    {
        var bnd = BND4.Read(anibndPath);
        var hkx = new SortedSet<long>();
        foreach (var f in bnd.Files)
            if (f.Name != null && HkxName.Match(f.Name) is { Success: true } m)
                hkx.Add(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 1_000_000 + long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));

        var used = new HashSet<long>();
        bool ver0001 = bnd.Files.Any(f => f.ID == 9999999);
        int rootId = ver0001 ? 5000000 : 3000000;
        foreach (var f in bnd.Files)
        {
            if (f.ID < rootId || f.ID > rootId + 99999 || f.Bytes.Length < 4) continue;
            var tae = TAE.Read(f.Bytes);
            foreach (var anim in tae.Animations)
            {
                used.Add(anim.ID);
                switch (anim.MiniHeader)
                {
                    case TAE.Animation.AnimMiniHeader.Standard s when s.ImportsHKX: used.Add(s.ImportHKXSourceAnimID); break;
                    case TAE.Animation.AnimMiniHeader.ImportOtherAnim o: used.Add(o.ImportFromAnimID); break;
                }
            }
        }
        return hkx.Where(id => !used.Contains(id))
            .Select(id => new AnimIssue(id, AnimIssueKind.HkxWithoutTimeAct, $"{FormatId(id)}.hkx has no TAE entry and no animation imports it"))
            .ToList();
    }
}
