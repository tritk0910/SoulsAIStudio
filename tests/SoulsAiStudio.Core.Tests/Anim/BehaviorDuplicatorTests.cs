using System.Text;
using SoulsAiStudio.Core.Anim.Behavior;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;
using Xunit.Abstractions;

namespace SoulsAiStudio.Core.Tests.Anim;

/// <summary>Ionian's SDT-HKB-Duplicator template files (test-data/external/SDT-HKB-Duplicator: c0000.xml, c9997.xml, txt, hks).</summary>
public sealed class RequiresHkbTemplatesFactAttribute : FactAttribute
{
    public RequiresHkbTemplatesFactAttribute()
    {
        if (BehaviorTestFiles.TemplateDir is not { } d || !File.Exists(Path.Combine(d, "c9997.xml")))
            Skip = "SDT-HKB-Duplicator templates not found in test-data/external/SDT-HKB-Duplicator.";
    }
}

internal static class BehaviorTestFiles
{
    public static string? TemplateDir => TestPaths.RepoRoot is { } r ? Path.Combine(r, "test-data", "external", "SDT-HKB-Duplicator") : null;

    public static byte[] Template(string name) => File.ReadAllBytes(Path.Combine(TemplateDir!, name));

    /// <summary>An uncompressed behbnd holding one behavior entry, like the game's (other entries kept as is by the writer).</summary>
    public static byte[] Behbnd(string entryName, byte[] behavior)
    {
        var bnd = new BND4();
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000300, @"N:\NTC\data\Target\INTERROOT_win64\action\c9999\Export\c9999.hkx", [1, 2, 3, 4]));
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000501, @"N:\NTC\data\Target\INTERROOT_win64\action\c9999\Export\Behaviors\" + entryName, behavior));
        return bnd.Write();
    }

    public static BehaviorInputs XmlInputs(string xml, bool hks = false) =>
        new(Behbnd(xml, Template(xml)), Template("eventnameid.txt"), Template("statenameid.txt"), hks ? Template("c0000_cmsg.hks") : null);

    /// <summary>The inputs for the next edit: the written outputs replace the files they change.</summary>
    public static BehaviorInputs After(this BehaviorInputs i, BehaviorEditResult r) =>
        new(r.Behbnd ?? i.Behbnd, r.EventIds ?? i.EventIds, r.StateIds ?? i.StateIds, r.Hks ?? i.Hks);

    public static HkbGraph Graph(this BehaviorInputs i) => BehaviorBinder.Read(i.Behbnd).LoadGraph();

    public static byte[] GameBehbnd(string chr)
    {
        OodleSupport.EnsureLoaded();
        return File.ReadAllBytes(Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".behbnd.dcx"));
    }

    public static IReadOnlyList<object> WildcardRecords(HkbGraph g, string state)
    {
        var d = new HkbDuplicator(g);
        object s = g.FindByName(state, HkbGraph.StateInfoType)[0];
        return g.Records(g.Pointer(d.StateMachineOf(s), "wildcardTransitions")!, "transitions");
    }

    public static List<string> ClipsOf(HkbGraph g, string state)
    {
        object s = g.FindByName(state, HkbGraph.StateInfoType)[0];
        return g.Pointers(g.Pointer(s, "generator")!, "generators").Select(c => g.NameOf(c!)).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }
}

/// <summary>
/// Ported from SDT-HKB-Duplicator's tests (tests/test_duplicator.py, MIT, (c) 2026 Dylan C.): every operation on the
/// hktagfile XML templates, checked the same way.
/// </summary>
public class BehaviorDuplicatorXmlTests
{
    [RequiresHkbTemplatesFact]
    public void Xml_SavesByteIdentical_WhenUnchanged()
    {
        foreach (string name in new[] { "c0000.xml", "c9997.xml" })
        {
            byte[] src = BehaviorTestFiles.Template(name);
            Assert.True(new HkbXmlGraph(src).ToBytes().AsSpan().SequenceEqual(src), name);
        }
    }

    [RequiresHkbTemplatesFact]
    public void TextFiles_SaveByteIdentical_WhenUnchanged()
    {
        foreach (string name in new[] { "eventnameid.txt", "statenameid.txt" })
        {
            byte[] src = BehaviorTestFiles.Template(name);
            Assert.Equal(src, new HkbIdMap(src).ToBytes());
        }
        byte[] hks = BehaviorTestFiles.Template("c0000_cmsg.hks");
        Assert.Equal(hks, new HkbHksScript(hks).ToBytes());
    }

    [Fact]
    public void HkbStateNames()
    {
        Assert.Equal("HKB_STATE_GROUND_ATTACK_COMBO_5", HkbHksScript.ToHkbState("GroundAttackCombo5"));
        Assert.Equal("HKB_STATE_HANG_MOVE", HkbHksScript.ToHkbState("HangMove"));
    }

    [RequiresHkbTemplatesFact]
    public void NewState_MatchesOriginalTool()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c0000.xml", hks: true);
        var r = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.NewState, "a050_300040", "a050_300050", "a050_300050", "GroundAttackCombo6"));
        var next = inputs.After(r);
        var b = next.Graph();
        var d = new HkbDuplicator(b);
        object oldState = b.FindByName("GroundAttackCombo5", HkbGraph.StateInfoType)[0];
        object newState = b.FindByName("GroundAttackCombo6", HkbGraph.StateInfoType)[0];
        object sm = d.StateMachineOf(oldState);

        // Registered in the same state machine with a fresh stateId.
        Assert.Contains(newState, b.Pointers(sm, "states"));
        long newId = b.Int(newState, "stateId");
        Assert.NotEqual(b.Int(oldState, "stateId"), newId);

        // Event name and info at the same index.
        int eventIndex = b.EventNames.ToList().IndexOf("W_GroundAttackCombo6");
        Assert.True(eventIndex >= 0);
        Assert.Equal(b.EventNames.Count, b.Records(b.GraphData, "eventInfos").Count);

        // Wildcard transition: a copy of the source's, pointed at the new event/state.
        var records = BehaviorTestFiles.WildcardRecords(b, "GroundAttackCombo5");
        object source = records.First(rec => b.Int(rec, "toStateId") == b.Int(oldState, "stateId"));
        var added = records.Where(rec => b.Int(rec, "toStateId") == newId).ToList();
        Assert.Single(added);
        Assert.Equal(eventIndex, b.Int(added[0], "eventId"));
        Assert.Same(b.Pointer(source, "transition"), b.Pointer(added[0], "transition"));
        Assert.Equal(b.Pointer(source, "condition"), b.Pointer(added[0], "condition"));
        Assert.Equal(b.Int(source, "flags"), b.Int(added[0], "flags"));
        Assert.Equal(b.Int(source, "priority"), b.Int(added[0], "priority"));

        // StateInfo -> CMSG -> clip, the CMSG holds only the new clip.
        var chain = d.FindChains("a050_300050")[0];
        Assert.Same(newState, chain.StateInfo);
        Assert.Equal("GroundAttackCombo6_CMSG", b.NameOf(chain.Cmsg!));
        Assert.Equal([chain.Clip], b.Pointers(chain.Cmsg!, "generators"));
        Assert.Equal(300050L, b.Get(chain.Cmsg!, "animId"));
        Assert.EndsWith(@"\c0000\hkx\a050\a050_300050.hkx", b.AnimationPaths[(int)b.Int(chain.Clip, "animationInternalId")]);

        // Text maps: entries added and Num kept in sync.
        foreach (var (file, entry) in new[] { (next.EventIds!, "W_GroundAttackCombo6"), (next.StateIds!, "GroundAttackCombo6") })
        {
            var m = new HkbIdMap(file);
            Assert.True(m.Contains(entry));
            string num = m.Lines.First(l => l.StartsWith("Num", StringComparison.Ordinal));
            Assert.EndsWith(m.Entries().Count().ToString(), num);
        }

        // HKS: constant, table entry, functions.
        var hks = new HkbHksScript(next.Hks!);
        Assert.Contains("HKB_STATE_GROUND_ATTACK_COMBO_6", hks.Constants().Keys);
        Assert.Equal("[HKB_STATE_GROUND_ATTACK_COMBO_6] = {1, 1, STYLE_TYPE_STAND, STATE_TYPE_ACTION_ATK}", hks.TableEntry("HKB_STATE_GROUND_ATTACK_COMBO_6"));
        Assert.Contains("UpdateState(HKB_STATE_GROUND_ATTACK_COMBO_6)", hks.Text);
    }

    [RequiresHkbTemplatesFact]
    public void NewState_DeepChain_CopiesPathAndPrunesSelector()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c0000.xml", hks: true);
        var b = inputs.After(BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.NewState, "a000_020202", "a000_020298", "a000_020298", "AltHangMove"))).Graph();
        var d = new HkbDuplicator(b);
        var chain = d.FindChains("a000_020298")[0];
        Assert.Equal(["AltHangMove", "AltHangMove Docking", "AltHangMove Selector-Dir", "AltHangMoveL_CMSG", "a000_020298"], chain.Nodes.Select(b.NameOf));
        object docking = chain.Nodes[1], selector = chain.Nodes[2], cmsg = chain.Nodes[3];
        Assert.Equal([cmsg], b.Pointers(selector, "generators"));
        Assert.Equal(0L, b.Get(selector, "selectedGeneratorIndex"));
        var old = d.FindChains("a000_020202")[0].Nodes;
        Assert.Same(b.Pointer(old[1], "variableBindingSet"), b.Pointer(docking, "variableBindingSet"));
        Assert.Same(b.Pointer(old[2], "variableBindingSet"), b.Pointer(selector, "variableBindingSet"));
        Assert.Same(b.Pointer(old[2], "generatorChangedTransitionEffect"), b.Pointer(selector, "generatorChangedTransitionEffect"));
        Assert.Equal(2, b.Pointers(old[2], "generators").Count); // original untouched
        Assert.NotEqual(b.Int(old[3], "userData"), b.Int(cmsg, "userData"));
        Assert.Equal(BehaviorTestFiles.WildcardRecords(b, "HangMove").Count, BehaviorTestFiles.WildcardRecords(b, "AltHangMove").Count);
    }

    [RequiresHkbTemplatesFact]
    public void NewState_ExistingName_IsRejected()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c0000.xml", hks: true);
        Assert.Throws<BehaviorException>(() => BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.NewState, "a050_300040", "a050_300050", "a050_300050", "HangMove")));
    }

    [RequiresHkbTemplatesFact]
    public void Branch_JoinsExistingSelector()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c0000.xml");
        var r = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.Branch, "a000_020202", "a000_020297", "a000_020297", "HangMoveB"));
        Assert.Null(r.EventIds);
        var b = inputs.After(r).Graph();
        object selector = b.FindByName("HangMove Selector-Dir")[0];
        var gens = b.Pointers(selector, "generators");
        Assert.Equal(3, gens.Count);
        Assert.Equal("HangMoveB_CMSG", b.NameOf(gens[^1]!));
        Assert.Equal(b.Int(gens[0]!, "userData"), b.Int(gens[^1]!, "userData"));
        Assert.Equal(["a000_020297"], b.Pointers(gens[^1]!, "generators").Select(g => b.NameOf(g!)));
        Assert.DoesNotContain("W_HangMoveB", b.EventNames);
        Assert.Throws<BehaviorException>(() => BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.Branch, "a050_300040", "a050_300099", "a050_300099", "X")));
    }

    [RequiresHkbTemplatesFact]
    public void Variation_AppendsToOwnCmsg_AndChecksDuplicates()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c0000.xml");
        var r = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.Variation, "a050_300040", "a106_300040", "a106_300040"));
        Assert.Null(r.EventIds);
        var b = inputs.After(r).Graph();
        Assert.Equal(["a050_300040", "a106_300040"], b.Pointers(b.FindByName("GroundAttackCombo5_CMSG")[0], "generators").Select(g => b.NameOf(g!)));

        Assert.Throws<BehaviorException>(() => BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.Variation, "a050_300040", "a050_300040_b", "a050_300040")));

        int before = inputs.Graph().AnimationPaths.Count;
        var reuse = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.Variation, "a050_300040", "a050_300040_copy", "a000_020202"));
        Assert.Equal(before, inputs.After(reuse).Graph().AnimationPaths.Count);
    }

    [RequiresHkbTemplatesFact]
    public void Npc_NewState_WithoutHks()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c9997.xml");
        var r = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.NewState, "a000_013800_hkx_AutoSet_00", "a000_013810_hkx_AutoSet_00", "a000_013810", "ThrowDef13810"));
        Assert.Null(r.Hks);
        var b = inputs.After(r).Graph();
        var chain = new HkbDuplicator(b).FindChains("a000_013810_hkx_AutoSet_00")[0];
        Assert.Equal("ThrowDef13810", b.NameOf(chain.StateInfo));
        Assert.EndsWith(@"\c9997\hkx\a000\a000_013810.hkx", b.AnimationPaths[^1]);
        Assert.Contains("W_ThrowDef13810", b.EventNames);
    }

    [RequiresHkbTemplatesFact]
    public void BatchAttacks_FillsRange_ReusesEvents_IsRepeatable()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c9997.xml");
        var before = inputs.Graph();
        var eventsBefore = before.EventNames.ToList();
        int wildcardBefore = BehaviorTestFiles.WildcardRecords(before, "Attack3000").Count;

        var r = BehaviorEdit.Run(inputs, new HkbAttackRange());
        Assert.True(r.Changed);
        var next = inputs.After(r);
        var b = next.Graph();
        for (int n = 3000; n < 3110; n++) Assert.NotEmpty(b.FindByName($"Attack{n}", HkbGraph.StateInfoType));
        Assert.Equal(["a000_003018_hkx_AutoSet_01", "a100_003018_hkx_AutoSet_01"], BehaviorTestFiles.ClipsOf(b, "Attack3018"));
        Assert.Equal(eventsBefore, b.EventNames);
        Assert.Equal(wildcardBefore + 64, BehaviorTestFiles.WildcardRecords(b, "Attack3018").Count);
        Assert.Contains("a100_003050_hkx_AutoSet_00", BehaviorTestFiles.ClipsOf(b, "Attack3050"));
        Assert.Contains("a000_003050_hkx_AutoSet_01", BehaviorTestFiles.ClipsOf(b, "Attack3050"));
        // Windows line endings kept for every line.
        string text = Encoding.UTF8.GetString(r.Behavior!);
        Assert.Equal(text.Count(c => c == '\n'), text.Split("\r\n").Length - 1);

        Assert.False(BehaviorEdit.Run(next, new HkbAttackRange()).Changed);
    }

    [RequiresHkbTemplatesFact]
    public void BatchAttacks_CustomOffsetsAndRange()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c9997.xml");
        var b = inputs.After(BehaviorEdit.Run(inputs, new HkbAttackRange(Start: 3018, End: 3019, Offsets: ["a000", "a100", "a101"]))).Graph();
        Assert.Equal(["a000_003019_hkx_AutoSet_01", "a100_003019_hkx_AutoSet_01", "a101_003019_hkx_AutoSet_01"], BehaviorTestFiles.ClipsOf(b, "Attack3019"));
        Assert.Empty(b.FindByName("Attack3021", HkbGraph.StateInfoType));
        Assert.Throws<BehaviorException>(() => BehaviorEdit.Run(inputs, new HkbAttackRange(Source: 2999)));
        Assert.Throws<BehaviorException>(() => BehaviorEdit.Run(inputs, new HkbAttackRange(Offsets: ["a000", "b100"])));
    }

    [RequiresHkbTemplatesFact]
    public void PlaybackSpeed_AddsVariable_BindsEveryAttackClip_IsRepeatable()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c9997.xml");
        Assert.DoesNotContain("AnimationPlaybackSpeed", inputs.Graph().VariableNames);
        var r = BehaviorEdit.Run(inputs, new HkbPlaybackSpeedBinding());
        Assert.True(r.Changed);
        var next = inputs.After(r);
        var b = next.Graph();
        int index = b.VariableNames.ToList().IndexOf("AnimationPlaybackSpeed");
        Assert.Equal(index + 1, b.Records(b.GraphData, "variableInfos").Count);
        Assert.Equal(4L, b.Int(b.Records(b.GraphData, "variableInfos")[index], "type"));
        Assert.Equal(999L, b.Int(b.Records(b.GraphData, "variableBounds")[index], "max.value"));
        Assert.Equal(1065353216L, b.Int(b.Records(b.Pointer(b.GraphData, "variableInitialValues")!, "wordVariableValues")[index], "value"));

        var d = new HkbDuplicator(b);
        var bindings = new HashSet<object?>();
        for (int n = 3000; n < 3110; n++)
            foreach (object s in b.FindByName($"Attack{n}", HkbGraph.StateInfoType))
                foreach (object c in d.ClipsUnder(s))
                    bindings.Add(b.Pointer(c, "variableBindingSet"));
        object binding = Assert.Single(bindings)!;
        object rec = b.Records(binding, "bindings")[0];
        Assert.Equal("playbackSpeed", b.Get(rec, "memberPath"));
        Assert.Equal((long)index, b.Get(rec, "variableIndex"));
        Assert.Null(b.Pointer(b.FindByName("a000_013800_hkx_AutoSet_00")[0], "variableBindingSet"));

        Assert.False(BehaviorEdit.Run(next, new HkbPlaybackSpeedBinding()).Changed);
        // Attacks added afterwards are copied from Attack3000, so they come out bound.
        var withAttacks = next.After(BehaviorEdit.Run(next, new HkbAttackRange()));
        Assert.False(BehaviorEdit.Run(withAttacks, new HkbPlaybackSpeedBinding()).Changed);
    }

    [RequiresHkbTemplatesFact]
    public void Behbnd_KeepsOtherEntries()
    {
        var inputs = BehaviorTestFiles.XmlInputs("c9997.xml");
        var r = BehaviorEdit.Run(inputs, new HkbAttackRange(Start: 3018, End: 3018));
        var bnd = BND4.Read(r.Behbnd!);
        Assert.Equal(2, bnd.Files.Count);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bnd.Files[0].Bytes);
        Assert.Equal(r.Behavior, bnd.Files[1].Bytes);
        Assert.EndsWith(@"Behaviors\c9997.xml", bnd.Files[1].Name);
    }
}

/// <summary>
/// The same operations on Sekiro's binary behaviors (game files, read only): the binary hk2016 tagfile backend must
/// give the same graph as the XML one, and its output must read back.
/// </summary>
public class BehaviorDuplicatorHkxTests(ITestOutputHelper output)
{
    private static readonly Lazy<byte[]> Owl = new(() => BehaviorTestFiles.GameBehbnd("c5060"));
    private static readonly Lazy<byte[]> Player = new(() => BehaviorTestFiles.GameBehbnd("c0000"));

    [RequiresSekiroInstallFact]
    public void Hkx_SavesByteIdentical_WhenUnchanged()
    {
        foreach (var bnd in new[] { Owl.Value, Player.Value })
        {
            var binder = BehaviorBinder.Read(bnd);
            Assert.False(binder.IsXml);
            var g = binder.LoadGraph();
            Assert.IsType<HkbObjectGraph>(g);
            Assert.True(g.ToBytes().AsSpan().SequenceEqual(binder.EntryBytes), binder.EntryName);
            output.WriteLine($"{binder.EntryFileName}: {g.Objects.Count} objects, {g.ObjectsOfType(HkbGraph.ClipType).Count()} clips, {binder.CompressionName}");
        }
    }

    /// <summary>
    /// A comparable summary: every named object (type, name, ids, the names of what it points at, its clip's animation
    /// path), the event / variable lists and every wildcard transition.
    /// </summary>
    private static List<string> Summary(HkbGraph g)
    {
        var lines = new List<string>();
        foreach (object o in g.Objects)
        {
            string name = g.NameOf(o);
            if (name.Length == 0) continue;
            var parts = new List<string> { g.TypeOf(o), name };
            foreach (string f in new[] { "userData", "animId", "stateId", "selectedGeneratorIndex", "animationName", "playbackSpeed" })
                if (g.HasField(o, f)) parts.Add($"{f}={g.Get(o, f)}");
            if (g.HasField(o, "animationInternalId")) parts.Add(g.AnimationPaths[(int)g.Int(o, "animationInternalId")]);
            parts.Add("-> " + string.Join(",", g.PointersIn(o).Select(t => g.Describe(t)).OrderBy(x => x, StringComparer.Ordinal)));
            lines.Add(string.Join(" ", parts));
        }
        lines.AddRange(g.EventNames.Select((e, i) => $"event {i} {e}"));
        lines.Add("eventInfos " + g.Records(g.GraphData, "eventInfos").Count);
        lines.AddRange(g.VariableNames.Select((v, i) => $"var {v} type={g.Int(g.Records(g.GraphData, "variableInfos")[i], "type")} max={g.Int(g.Records(g.GraphData, "variableBounds")[i], "max.value")}"));
        foreach (object sm in g.ObjectsOfType(HkbGraph.StateMachineType))
            if (g.Pointer(sm, "wildcardTransitions") is { } w)
                lines.AddRange(g.Records(w, "transitions").Select(r =>
                    $"wildcard {g.NameOf(sm)} {g.Int(r, "eventId")}>{g.Int(r, "toStateId")} flags={g.Int(r, "flags")} prio={g.Int(r, "priority")} effect={(g.Pointer(r, "transition") is { } e ? g.Describe(e) : "null")} enter={g.Int(r, "triggerInterval.enterEventId")}"));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>Without the numbers that depend on the rest of the file (next free userData / stateId / event index).</summary>
    private static string Normalize(string line) =>
        System.Text.RegularExpressions.Regex.Replace(line, @"(userData=|stateId=|wildcard \S+ |event )\d+|>\d+", "$1#");

    /// <summary>Lines added and removed between two summaries (as multisets).</summary>
    private static List<string> Delta(List<string> before, List<string> after)
    {
        var counts = new Dictionary<string, int>();
        foreach (string l in after) counts[l] = counts.GetValueOrDefault(l) + 1;
        foreach (string l in before) counts[l] = counts.GetValueOrDefault(l) - 1;
        return counts.Where(kv => kv.Value != 0).Select(kv => $"{kv.Value:+0;-0} {kv.Key}").OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The same edits on the game's binary behavior and on Ionian's XML template must change exactly the same things.
    /// The game's c0000.hkx is the template c0000.xml converted (identical summaries); c1020's c9997.hkx is the closest
    /// NPC file to the template c9997.xml, so for it the changes are compared.
    /// </summary>
    [RequiresSekiroInstallFact]
    public void Hkx_And_Xml_MakeTheSameChanges()
    {
        if (BehaviorTestFiles.TemplateDir is not { } dir || !File.Exists(Path.Combine(dir, "c9997.xml"))) return;
        var player = new Func<BehaviorInputs, BehaviorEditResult>[]
        {
            i => BehaviorEdit.Run(i, new HkbRequest(HkbEditMode.NewState, "a050_300040", "a050_300050", "a050_300050", "GroundAttackCombo6")),
            i => BehaviorEdit.Run(i, new HkbRequest(HkbEditMode.NewState, "a000_020202", "a000_020298", "a000_020298", "AltHangMove")),
            i => BehaviorEdit.Run(i, new HkbRequest(HkbEditMode.Branch, "a000_020202", "a000_020297", "a000_020297", "HangMoveB")),
            i => BehaviorEdit.Run(i, new HkbRequest(HkbEditMode.Variation, "a050_300040", "a106_300040", "a106_300040")),
        };
        var npc = new Func<BehaviorInputs, BehaviorEditResult>[]
        {
            // The template has two hand-made states (Attack3027, Attack3069) the game file hasn't: stay clear of them.
            i => BehaviorEdit.Run(i, new HkbAttackRange(Start: 3070, End: 3109)),
            i => BehaviorEdit.Run(i, new HkbPlaybackSpeedBinding(Start: 3070, End: 3109)),
            i => BehaviorEdit.Run(i, new HkbRequest(HkbEditMode.NewState, "a000_013800_hkx_AutoSet_00", "a000_013810_hkx_AutoSet_00", "a000_013810", "ThrowDef13810")),
        };
        foreach (var (xmlName, hkxBnd, edits, identical) in new[] { ("c0000.xml", Player.Value, player, true), ("c9997.xml", BehaviorTestFiles.GameBehbnd("c1020"), npc, false) })
        {
            var xml = BehaviorTestFiles.XmlInputs(xmlName);
            var hkx = new BehaviorInputs(hkxBnd, xml.EventIds, xml.StateIds);
            var sx = Summary(xml.Graph());
            var sh = Summary(hkx.Graph());
            if (identical) Assert.Equal(sx, sh);
            else foreach (string l in Delta(sx, sh)) output.WriteLine($"{xmlName} before: {l}");
            foreach (var edit in edits)
            {
                var rx = edit(xml);
                var rh = edit(hkx);
                xml = xml.After(rx);
                hkx = hkx.After(rh);
                var nx = Summary(xml.Graph());
                var nh = Summary(hkx.Graph());
                var dx = Delta(sx, nx);
                Assert.NotEmpty(dx);
                var dh = Delta(sh, nh);
                if (!identical)
                {
                    // The state machine lists the template's extra states too: its own line differs either way.
                    dx = dx.Where(l => !l[3..].StartsWith("hkbStateMachine ", StringComparison.Ordinal)).Select(Normalize).ToList();
                    dh = dh.Where(l => !l[3..].StartsWith("hkbStateMachine ", StringComparison.Ordinal)).Select(Normalize).ToList();
                }
                foreach (string l in dx.Except(dh).Take(6)) output.WriteLine("  xml only: " + l);
                foreach (string l in dh.Except(dx).Take(6)) output.WriteLine("  hkx only: " + l);
                Assert.Equal(dx, dh);
                if (identical) Assert.Equal(nx, nh);
                Assert.Equal(rx.EventIds, rh.EventIds);
                Assert.Equal(rx.StateIds, rh.StateIds);
                output.WriteLine($"{xmlName}: {rx.Log.FirstOrDefault(l => l.StartsWith("Source", StringComparison.Ordinal) || l.StartsWith("Batch", StringComparison.Ordinal))} → {dx.Count} changes, same on both");
                (sx, sh) = (nx, nh);
            }
        }
    }

    [RequiresSekiroInstallFact]
    public void Hkx_BatchAttacks_ReadsBack_AndIsRepeatable()
    {
        var inputs = new BehaviorInputs(Owl.Value, BehaviorTestFiles.Template("eventnameid.txt"), BehaviorTestFiles.Template("statenameid.txt"));
        var r = BehaviorEdit.Run(inputs, new HkbAttackRange());
        foreach (string line in r.Log.Take(3)) output.WriteLine(line);
        Assert.True(r.Changed);
        var next = inputs.After(r);
        var b = next.Graph();
        Assert.IsType<HkbObjectGraph>(b);
        for (int n = 3000; n < 3110; n++) Assert.NotEmpty(b.FindByName($"Attack{n}", HkbGraph.StateInfoType));
        Assert.Contains("a000_003018_hkx_AutoSet_01", BehaviorTestFiles.ClipsOf(b, "Attack3018"));
        Assert.False(BehaviorEdit.Run(next, new HkbAttackRange()).Changed);
        // Same KRAK compression as the game's file.
        Assert.Equal(BehaviorBinder.Read(Owl.Value).CompressionName, BehaviorBinder.Read(r.Behbnd!).CompressionName);
    }

    [RequiresSekiroInstallFact]
    public void Hkx_Player_NewState_DeepChain()
    {
        var inputs = new BehaviorInputs(Player.Value, BehaviorTestFiles.Template("eventnameid.txt"), BehaviorTestFiles.Template("statenameid.txt"),
            File.Exists(Path.Combine(TestPaths.SekiroInstallDir, "action", "script", "c0000_cmsg.hks")) ? File.ReadAllBytes(Path.Combine(TestPaths.SekiroInstallDir, "action", "script", "c0000_cmsg.hks")) : null);
        var r = BehaviorEdit.Run(inputs, new HkbRequest(HkbEditMode.NewState, "a000_020202", "a000_020298", "a000_020298", "AltHangMove"));
        var b = inputs.After(r).Graph();
        var chain = new HkbDuplicator(b).FindChains("a000_020298")[0];
        Assert.Equal(["AltHangMove", "AltHangMove Docking", "AltHangMove Selector-Dir", "AltHangMoveL_CMSG", "a000_020298"], chain.Nodes.Select(b.NameOf));
        Assert.Equal([chain.Nodes[3]], b.Pointers(chain.Nodes[2], "generators"));
        // The game's c0000_cmsg.hks is compiled: the edit warns instead of failing.
        if (inputs.Hks != null && HkbHksScript.IsBytecode(inputs.Hks)) Assert.Contains(r.Log, l => l.Contains("is compiled", StringComparison.Ordinal));
        else if (r.Hks != null) Assert.Contains("HKB_STATE_ALT_HANG_MOVE", new HkbHksScript(r.Hks).Constants().Keys);
    }

    [RequiresSekiroInstallFact]
    public void Plan_ForNewAnimSlots()
    {
        var g = BehaviorBinder.Read(Owl.Value).LoadGraph();
        // Already played.
        Assert.False(NewAnimBehaviorPlan.For(g, 3000, null).NeedsChange);
        // A state that plays the number under another offset gets a variation.
        var variation = NewAnimBehaviorPlan.For(g, 5_003000, null);
        output.WriteLine(variation.Summary);
        Assert.Equal(HkbEditMode.Variation, variation.Request!.Mode);
        Assert.Equal("a005_003000", variation.Request.AnimationName);
        // A new number: a state copied from the template's.
        var fromTemplate = NewAnimBehaviorPlan.For(g, 3120, 3005);
        output.WriteLine(fromTemplate.Summary);
        Assert.Equal(HkbEditMode.NewState, fromTemplate.Request!.Mode);
        Assert.Equal("Attack3120", fromTemplate.Request.NewName);
        Assert.Equal("a000_003120_hkx_AutoSet_01", fromTemplate.Request.NewClip);
        // No template: an attack id still gets Attack3000's layout.
        var attack = NewAnimBehaviorPlan.For(g, 3150, null);
        Assert.Equal("Attack3150", attack.Request!.NewName);

        // Applying the plan makes the next plan a no-op.
        var inputs = new BehaviorInputs(Owl.Value, BehaviorTestFiles.Template("eventnameid.txt"), BehaviorTestFiles.Template("statenameid.txt"));
        var next = inputs.After(BehaviorEdit.Run(inputs, fromTemplate.Request));
        var again = NewAnimBehaviorPlan.For(next.Graph(), 3120, 3005);
        Assert.False(again.NeedsChange, again.Summary);
        Assert.Contains("Attack3120", again.States);
        Assert.Contains("W_Attack3120", new HkbIdMap(next.EventIds!).Entries().Select(e => e.Name));
    }

    [Fact]
    public void Plan_Names()
    {
        Assert.Equal("a000_003120_hkx_AutoSet_01", NewAnimBehaviorPlan.RenameClip("a000_003005_hkx_AutoSet_01", "a000", 3120));
        Assert.Equal("a101_300050", NewAnimBehaviorPlan.RenameClip("a050_300040", "a101", 300050));
        Assert.Equal("Attack3120", NewAnimBehaviorPlan.StateName("Attack3005", 3005, 3120));
        Assert.Equal("ThrowDef13810", NewAnimBehaviorPlan.StateName("ThrowDef13800", 13800, 13810));
        Assert.Equal("GroundAttackCombo6", NewAnimBehaviorPlan.StateName("GroundAttackCombo5", 300040, 6));
        Assert.Equal("a005_003000", NewAnimBehaviorPlan.AnimationNameOf(5_003000));
    }
}

/// <summary>The user's mod (Severance-dev) keeps its behaviors as XML inside the behbnd: read only, never written.</summary>
public class BehaviorModXmlTests(ITestOutputHelper output)
{
    private const string ModChr = @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro\mods\Severance-dev\chr";

    [RequiresSekiroInstallFact]
    public void ModXmlBehbnd_ReadsAndEdits()
    {
        string path = Path.Combine(ModChr, "c5400.behbnd.dcx");
        if (!File.Exists(path)) return;
        OodleSupport.EnsureLoaded();
        byte[] bytes = File.ReadAllBytes(path);
        var binder = BehaviorBinder.Read(bytes);
        output.WriteLine($"{binder.EntryName} xml={binder.IsXml} {binder.CompressionName}");
        var g = binder.LoadGraph();
        Assert.True(g.ToBytes().AsSpan().SequenceEqual(binder.EntryBytes));
        var plan = NewAnimBehaviorPlan.For(g, 3180, 3005);
        output.WriteLine(plan.Summary);
        if (plan.Request == null) return;
        var r = BehaviorEdit.Run(new BehaviorInputs(bytes), plan.Request);
        foreach (string l in r.Log) output.WriteLine(l);
        Assert.False(NewAnimBehaviorPlan.For(BehaviorBinder.Read(r.Behbnd!).LoadGraph(), 3180, 3005).NeedsChange);
    }
}
