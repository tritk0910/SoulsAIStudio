using SoulsAiStudio.Core.Anim;
using SoulsAiStudio.Core.Anim.Editing;
using SoulsAiStudio.Core.Formats.Params;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Core.Tests.Anim;

/// <summary>The player's throw clips (Throws window), on the game's c0000 anibnds (read-only).</summary>
public class TaeHkxRedirectsTests(ITestOutputHelper output)
{
    private static string Chr(string name) => Path.Combine(TestPaths.SekiroInstallDir, "chr", name);

    [RequiresSekiroInstallFact]
    public void PlayerDeathblowOnIsshin_PlaysA228Clip_AndDecodes()
    {
        if (!OodleSupport.EnsureLoaded() || !File.Exists(Chr("c0000.anibnd.dcx"))) return;
        var main = BND4.Read(Chr("c0000.anibnd.dcx"));
        Assert.NotNull(SekiroAnimSource.SkeletonFile(main)); // at binder ID 4000000, not 1000000
        var source = SekiroAnimSource.FromBinder(main);
        Assert.True(source.Skeleton.BoneCount > 50);

        var redirects = TaeHkxRedirects.FromBinder(main);
        Assert.Equal(228_510000, redirects.ClipOf(242_510000)); // ImportOtherAnim
        Assert.Equal(221_500000, redirects.ClipOf(211_500000)); // ImportsHKX
        Assert.Equal(221_600110, redirects.ClipOf(221_600110)); // its own clip

        // a228_510000 is in one of the anibnds ThrowRow lists for that anim
        long clipId = redirects.ClipOf(242_510000);
        EditableClip? clip = null;
        foreach (string file in ThrowRow.AnibndCandidates(0, clipId, 5400))
        {
            if (!File.Exists(Chr(file))) continue;
            var bnd = BND4.Read(Chr(file));
            var hkx = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.ClipBinderId(clipId));
            if (hkx == null) continue;
            var compFile = bnd.Files.FirstOrDefault(f => f.ID == SekiroAnimSource.CompendiumBinderId);
            var comp = compFile != null ? HavokAnimationReader.ReadCompendium(SekiroAnimSource.Game, compFile.Bytes) : source.Compendium;
            clip = EditableClip.Read(SekiroAnimSource.Game, hkx.Bytes, comp, source.Skeleton);
            output.WriteLine($"{file}: {clip?.FrameCount} frames, {clip?.TrackCount} tracks");
            break;
        }
        Assert.NotNull(clip);
        Assert.True(clip!.FrameCount > 30);
    }
}
