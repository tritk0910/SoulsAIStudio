using System.Numerics;
using System.Text;
using SoulsAiStudio.Core.Anim.Viewer;
using SoulsAiStudio.Core.Tests.TestSupport;

namespace SoulsAiStudio.Core.Tests.Anim;

public class ViewerToolsTests
{
    // ---------- pose math / transition jump ----------

    private static LocalPose T(float x, float y, float z) => new(new Vector3(x, y, z), Quaternion.Identity, Vector3.One);

    [Fact]
    public void ModelSpace_ChainsParents()
    {
        short[] parents = [-1, 0, 1];
        var m = PoseMath.ModelSpace(parents, [T(0, 1, 0), T(0, 1, 0), T(1, 0, 0)]);
        Assert.Equal(new Vector3(0, 1, 0), m[0].Translation);
        Assert.Equal(new Vector3(0, 2, 0), m[1].Translation);
        Assert.Equal(new Vector3(1, 2, 0), m[2].Translation);
    }

    [Fact]
    public void ModelSpace_ParentRotationMovesChildren()
    {
        short[] parents = [-1, 0];
        var turn = new LocalPose(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Vector3.One);
        var m = PoseMath.ModelSpace(parents, [turn, T(1, 0, 0)]);
        Assert.Equal(0, m[1].Translation.X, 4);
        Assert.Equal(-1, m[1].Translation.Z, 4); // +X turned 90° about Y lands on -Z
    }

    [Fact]
    public void ModelSpace_ParentAfterChild_AndBadParent_DoNotThrow()
    {
        short[] parents = [1, -1, 7, 3]; // 0's parent comes after it; 2 points out of range; 3 is its own parent
        var m = PoseMath.ModelSpace(parents, [T(1, 0, 0), T(0, 1, 0), T(0, 0, 1), T(2, 0, 0)]);
        Assert.Equal(new Vector3(1, 1, 0), m[0].Translation);
        Assert.Equal(new Vector3(0, 0, 1), m[2].Translation);
        Assert.Equal(new Vector3(2, 0, 0), m[3].Translation);
    }

    [Fact]
    public void Jump_ReportsDistanceAndAngle_BiggestFirst()
    {
        short[] parents = [-1, 0];
        string[] names = ["Master", "Hand"];
        var from = new[] { T(0, 0, 0), T(1, 0, 0) };
        var to = new[] { new LocalPose(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Vector3.One), T(1, 0, 0) };
        var jumps = PoseMath.Jump(parents, names, from, to);
        Assert.Equal("Hand", jumps[0].Name);                  // the child moves √2 m because its parent turned
        Assert.Equal(MathF.Sqrt(2), jumps[0].Distance, 3);
        Assert.Equal(90, jumps[0].Angle, 1);
        Assert.Equal("Master", jumps[1].Name);
        Assert.Equal(0, jumps[1].Distance, 4);
        Assert.Equal(90, jumps[1].Angle, 1);
    }

    [Fact]
    public void Jump_SamePose_IsZero()
    {
        short[] parents = [-1, 0];
        var pose = new[] { T(0, 1, 0), T(0, 0.5f, 0) };
        Assert.All(PoseMath.Jump(parents, ["a", "b"], pose, pose), j => { Assert.Equal(0, j.Distance, 5); Assert.Equal(0, j.Angle, 2); });
    }

    // ---------- gravity ----------

    private static List<Vector3> Hop(int frames, float height) =>
        Enumerable.Range(0, frames).Select(f => new Vector3(0, height * MathF.Sin(MathF.PI * f / (frames - 1)), f * 0.05f)).ToList();

    [Fact]
    public void Gravity_FlatRoot_IsFine()
    {
        var flat = Enumerable.Range(0, 30).Select(f => new Vector3(0, 0.01f * (f % 2), f * 0.1f)).ToList();
        Assert.Equal(GravityResult.Fine, GravityCheck.Check(flat, Vector3.UnitY, 1 / 30f, [], out _));
        Assert.Null(GravityCheck.SuggestedWindow(flat, Vector3.UnitY));
    }

    [Fact]
    public void Gravity_Rise_NoWindow_NotDisabled_PartWindow_Partly_FullWindow_Fine()
    {
        var hop = Hop(31, 1.0f); // peak at frame 15
        float fd = 1 / 30f;
        Assert.Equal(GravityResult.NotDisabled, GravityCheck.Check(hop, Vector3.UnitY, fd, [], out var rise));
        Assert.Equal(15, rise.Peak);
        Assert.True(rise.First > 0 && rise.First < 5);
        Assert.Equal(GravityResult.PartlyDisabled, GravityCheck.Check(hop, Vector3.UnitY, fd, [(12 * fd, 20 * fd)], out _));
        Assert.Equal(GravityResult.Fine, GravityCheck.Check(hop, Vector3.UnitY, fd, [(0, 28 * fd)], out _));
        Assert.Equal(GravityResult.NoTimeAct, GravityCheck.Check(hop, Vector3.UnitY, fd, null, out _));
        var w = GravityCheck.SuggestedWindow(hop, Vector3.UnitY)!.Value;
        Assert.Equal(0, w.Start);
        Assert.True(w.End > 25 && w.End < 30);
    }

    [Fact]
    public void Checks_EventsPastEnd_AndGravity()
    {
        var flag = new GravityFlag(0, 27);
        var hop = Hop(31, 1.0f);
        float fd = 1 / 30f;
        var anims = new[]
        {
            new AnimCheckInput(3000, 1.0f, fd, hop, Vector3.UnitY, [new CheckEvent(0, 0, 0.1f, 27), new CheckEvent(67, 1.2f, 1.3f, 5060040)]),
            new AnimCheckInput(3001, 1.0f, fd, hop, Vector3.UnitY, [new CheckEvent(0, 0, 0.95f, 27), new CheckEvent(16, 1.0f, 1.0f, 0)]), // event exactly at the end: fine
        };
        var issues = AnimationChecks.Check(anims, flag);
        Assert.Contains(issues, i => i.AnimId == 3000 && i.Kind == AnimIssueKind.GravityPartlyDisabled);
        Assert.Contains(issues, i => i.AnimId == 3000 && i.Kind == AnimIssueKind.EventsPastEnd);
        Assert.DoesNotContain(issues, i => i.AnimId == 3001);
        Assert.DoesNotContain(AnimationChecks.Check(anims, null), i => i.Kind != AnimIssueKind.EventsPastEnd);
    }

    [Fact]
    public void GravityFlag_FromDsasSekiroTemplate()
    {
        string? root = TestPaths.RepoRoot;
        Assert.NotNull(root);
        var flag = TaeGravityFlag.FromTemplateFile(Path.Combine(root!, "SoulsAIStudio", "Res", "TAE.Template.SDT.xml"));
        Assert.Equal(new GravityFlag(0, 27), flag); // ChrActionFlag, "27: SetNoGravity"
    }

    [Fact]
    public void GravityFlag_DisableGravityName_AndMissing()
    {
        const string xml = """<action_template><action id="5" name="X"><s32 name="A"><entry name="2: Disable Gravity" value="2"/></s32></action></action_template>""";
        Assert.Equal(new GravityFlag(5, 2), TaeGravityFlag.FromTemplateXml(xml));
        Assert.Null(TaeGravityFlag.FromTemplateXml("<action_template><action id=\"0\"><s32 name=\"A\"><entry name=\"1: Other\" value=\"1\"/></s32></action></action_template>"));
    }

    // ---------- behavior names ----------

    [Fact]
    public void Scan_FindsAnimNames_NotGluedOnes()
    {
        var ids = new HashSet<long>();
        BehaviorAnimUse.Scan(Encoding.ASCII.GetBytes("x\0a000_003000\0a000_003001.hkx\0ba000_003002\0a000_0030033\0a101_000040\0a00_123456"), ids);
        Assert.Equal(new HashSet<long> { 3000, 3001, 101_000_040, 123_456 }, ids);
    }

    private static string Game(string file) => Path.Combine(TestPaths.SekiroInstallDir, "chr", file);

    [RequiresSekiroInstallFact]
    public void Behbnd_Owl_NamesItsAttackAnims()
    {
        OodleSupport.EnsureLoaded();
        var ids = BehaviorAnimUse.ReadBehbnd(Game("c5060.behbnd.dcx"));
        Assert.True(ids.Count > 50, $"only {ids.Count} names");
        Assert.Contains(3000L, ids);
    }

    [RequiresSekiroInstallFact]
    public void HkxWithoutTimeAct_GameAnibnds_ListsOnlyRealHkxIds()
    {
        OodleSupport.EnsureLoaded();
        foreach (var chr in new[] { "c5060", "c5400" })
        {
            var issues = AnimationChecks.HkxWithoutTimeAct(Game(chr + ".anibnd.dcx"));
            // The game's own files: few if any; every reported ID must be a well-formed full ID.
            Assert.All(issues, i => Assert.InRange(i.AnimId, 0, 999_999_999));
            Assert.True(issues.Count < 200, $"{chr}: {issues.Count}");
        }
    }
}
