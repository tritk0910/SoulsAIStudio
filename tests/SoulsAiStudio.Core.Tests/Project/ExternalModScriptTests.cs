using SoulsAiStudio.Core.Project;
using SoulsAiStudio.Core.Tests.TestSupport;

namespace SoulsAiStudio.Core.Tests.Project;

/// <summary>Scripts read from another mod folder: listed and opened from that mod, never saved anywhere.</summary>
public class ExternalModScriptTests
{
    private const string Map = "m10_00_00_00";

    [Fact]
    public void Key_Label_AndJson_TellExternalScriptsApart()
    {
        var own = new ProjectScript { Luabnd = Map, EntryPath = @"out\bin\506300_battle.lua" };
        var other = new ProjectScript { Luabnd = Map, EntryPath = @"out\bin\506300_battle.lua", SourceMod = @"C:\Sekiro\mods\OtherMod\" };
        Assert.False(own.IsExternal);
        Assert.True(other.IsExternal);
        Assert.NotEqual(own.Key, other.Key);
        Assert.Equal("OtherMod", other.SourceModName);
        Assert.EndsWith("[OtherMod]", other.Label);
        Assert.Equal("506300_battle.lua", own.Label);

        using var work = TempWorkDir.Create("extjson");
        string game = Path.Combine(work.Path, "game"), mod = Path.Combine(work.Path, "mod");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(mod);
        var p = SasProject.Create(Path.Combine(work.Path, "p", "p.sasproj"), "p", game, mod, [own, other]);
        string json = File.ReadAllText(p.FilePath);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "sourceMod")); // not written for the project's own script
        var loaded = SasProject.Load(p.FilePath);
        Assert.Equal([own.Key, other.Key], loaded.Scripts.Select(s => s.Key));
    }

    [RequiresTestDataFact]
    public async Task OpensFromTheOtherMod_ListsItsScripts_AndRefusesToSave()
    {
        using var work = TempWorkDir.Create("extmod");
        string game = Path.Combine(work.Path, "game"), mod = Path.Combine(work.Path, "mods", "Mine"), other = Path.Combine(work.Path, "mods", "Other");
        Directory.CreateDirectory(Path.Combine(game, "script"));
        Directory.CreateDirectory(Path.Combine(mod, "script"));
        Directory.CreateDirectory(Path.Combine(other, "script"));
        string otherLuabnd = Path.Combine(other, "script", Map + ".luabnd.dcx");
        File.Copy(Samples.LuabndPath(Map), otherLuabnd);
        byte[] before = File.ReadAllBytes(otherLuabnd);

        var project = SasProject.Create(Path.Combine(work.Path, "p", "p.sasproj"), "p", game, mod, []);
        var session = new ProjectSession(project, decompilerExe: "");

        // Not in the project's mod nor the game; the other mod's catalog lists it.
        Assert.Null(session.Catalog.Locate(Map));
        var (scripts, errors) = session.CatalogForMod(other).Scan();
        Assert.Empty(errors);
        var owl = scripts.Single(s => s.FileName == Samples.Owl + "_battle.lua");
        Assert.Equal(LuabndSource.ModPacked, owl.Source);

        var script = owl.ToProjectScript(sourceMod: other);
        project.Scripts.Add(script);
        var doc = await session.OpenAsync(script); // plain text in the sample: no decompiler needed
        Assert.Contains("Goal.", doc.SavedText);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(doc, doc.SavedText + "-- x\n"));
        Assert.Equal(before, File.ReadAllBytes(otherLuabnd));
        Assert.False(File.Exists(Path.Combine(mod, "script", Map + ".luabnd.dcx")));
    }
}
