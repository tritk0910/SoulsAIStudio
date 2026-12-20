using System.Reflection;
using SoulsAiStudio.Core.Formats.Params;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Core.Tests.Formats;

public class ThrowRowTests(ITestOutputHelper output)
{
    private static string DefPath => Path.Combine(TestPaths.RepoRoot ?? "", "Resources", "Paramdex", "SDT", "Defs", "ThrowParam.xml");

    [Fact]
    public void Offsets_MatchParamdef()
    {
        var l = ParamLayout.FromXml(DefPath);
        Assert.Equal(SekiroParamOffsets.ThrowRowSize, l.RowSize);
        Assert.Equal(SekiroParamOffsets.ThrowAtkChrId, l.Require("AtkChrId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDefChrId, l.Require("DefChrId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDist, l.Require("Dist").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowTypeId, l.Require("throwTypeId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowAtkAnimId, l.Require("atkAnimId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDefAnimId, l.Require("defAnimId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDmyHasChrDirType, l.Require("dmyHasChrDirType").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowAtkSorbDmyId, l.Require("atkSorbDmyId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDefSorbDmyId, l.Require("defSorbDmyId").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowKind, l.Require("throwKind").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowAtkSpEffect, l.Require("additionalConditionSpecialEffect_forAtk").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDefSpEffect, l.Require("additionalConditionSpecialEffect_forDef").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowAtkAnimOffset, l.Require("atkAnimOffset").Offset);
        Assert.Equal(SekiroParamOffsets.ThrowDefAnimOffset, l.Require("defAnimOffset").Offset);
    }

    [Theory]
    [InlineData(242, 510000, 242_510000L)]
    [InlineData(0, 4100, 4100L)]
    [InlineData(221, 0, 0L)]
    public void FullAnim_IsCategoryTimesMillionPlusId(int offset, int anim, long expected)
    {
        var r = new ThrowRow(1, 0, 5400, 0, 0, anim, anim, offset, offset, 0, 0, 0, 0, -1, -1);
        Assert.Equal(expected, r.AtkFullAnim);
        Assert.Equal(expected, r.DefFullAnim);
    }

    [Fact]
    public void AnibndCandidates_PlayerThrow_StartsWithOpponentFile()
    {
        var c = ThrowRow.AnibndCandidates(0, 242_510000, 5400);
        Assert.Equal("c0000_c5400.anibnd.dcx", c[0]);
        Assert.Contains("c0000_a2xx.anibnd.dcx", c);
        Assert.Equal(5400, ThrowRow.ChrNumber("c5400"));
        Assert.Equal(0, ThrowRow.ChrNumber("c0000"));
        Assert.Null(ThrowRow.ChrNumber("m10"));
    }

    [Fact]
    public void AnibndCandidates_VariantOpponent_AlsoTriesTheBaseCharacter()
    {
        // ThrowParam 27110000: c0000 a227_600170 vs c7110 — the clip is in c0000_c7100 (no c0000_c7110 has it)
        var c = ThrowRow.AnibndCandidates(0, 227_600170, 7110);
        Assert.Equal(new[] { "c0000_c7110.anibnd.dcx", "c0000_c7100.anibnd.dcx" }, c.Take(2));
        var v = ThrowRow.AnibndCandidates(0, 227_600170, 5063);
        Assert.Equal(new[] { "c0000_c5063.anibnd.dcx", "c0000_c5060.anibnd.dcx", "c0000_c5000.anibnd.dcx" }, v.Take(3));
        Assert.Single(ThrowRow.AnibndCandidates(0, 227_600170, 5400), f => f.StartsWith("c0000_c"));
    }

    [RequiresSekiroInstallFact]
    public void Read_MatchesApplyParamdef_OnGameParam()
    {
        if (!OodleSupport.EnsureLoaded()) return;
        string bndPath = Path.Combine(TestPaths.SekiroInstallDir, "param", "gameparam", "gameparam.parambnd.dcx");
        if (!File.Exists(bndPath)) return;
        var file = BND4.Read(bndPath).Files.First(f => f.Name.EndsWith("\\ThrowParam.param", StringComparison.OrdinalIgnoreCase));
        byte[] raw = file.Bytes.ToArray();
        var param = PARAM.Read(raw);
        param.ApplyParamdef(PARAMDEF.XmlDeserialize(DefPath));
        var dataOffset = typeof(PARAM.Row).GetField("DataOffset", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var rows = new List<ThrowRow>();
        foreach (var row in param.Rows)
        {
            long start = (long)dataOffset.GetValue(row)!;
            var t = ThrowRow.Read(row.ID, raw.AsSpan((int)start, SekiroParamOffsets.ThrowRowSize));
            rows.Add(t);
            Assert.Equal((int)row["AtkChrId"].Value, t.AtkChrId);
            Assert.Equal((int)row["DefChrId"].Value, t.DefChrId);
            Assert.Equal((float)row["Dist"].Value, t.Dist);
            Assert.Equal((int)row["throwTypeId"].Value, t.ThrowTypeId);
            Assert.Equal((int)row["atkAnimId"].Value, t.AtkAnimId);
            Assert.Equal((int)row["defAnimId"].Value, t.DefAnimId);
            Assert.Equal((int)(ushort)row["atkAnimOffset"].Value, t.AtkAnimOffset);
            Assert.Equal((int)(ushort)row["defAnimOffset"].Value, t.DefAnimOffset);
            Assert.Equal((int)(short)row["atkSorbDmyId"].Value, t.AtkSorbDmyId);
            Assert.Equal((int)(short)row["defSorbDmyId"].Value, t.DefSorbDmyId);
            Assert.Equal((int)(byte)row["dmyHasChrDirType"].Value, t.DmyHasChrDirType);
            Assert.Equal((long)(uint)row["throwKind"].Value, t.ThrowKind);
            Assert.Equal((int)row["additionalConditionSpecialEffect_forAtk"].Value, t.AtkSpEffect);
            Assert.Equal((int)row["additionalConditionSpecialEffect_forDef"].Value, t.DefSpEffect);
        }
        // Inner Isshin: the player's deathblow plays a242_510000 on c0000 and a000_012000 on c5400
        var isshin = ThrowRow.Involving(rows, 5400);
        var r = Assert.Single(isshin, x => x.Id == 15400001);
        Assert.Equal(242_510000, r.AtkFullAnim);
        Assert.Equal(12000, r.DefFullAnim);
        Assert.Equal(266, r.AtkSorbDmyId);
        // Owl grabs the player: a000_004100 on c5060, a221_600110 on c0000, held at Owl's dummy 233
        var owl = Assert.Single(rows, x => x.Id == 25060000);
        Assert.Equal((5060, 0, 4100L, 221_600110L, 233), (owl.AtkChrId, owl.DefChrId, owl.AtkFullAnim, owl.DefFullAnim, owl.AtkSorbDmyId));
        output.WriteLine($"{rows.Count} rows, {isshin.Count} with c5400");
    }
}
