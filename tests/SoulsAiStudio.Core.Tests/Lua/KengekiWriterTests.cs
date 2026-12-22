using SoulsAiStudio.Core.Lua.Analysis;
using SoulsAiStudio.Core.Lua.Syntax;
using SoulsAiStudio.Core.Tests.TestSupport;

namespace SoulsAiStudio.Core.Tests.Lua;

public class KengekiWriterTests
{
    // Same shape as the game's battle scripts (506300_battle.lua): branch chain on the kengeki SpEffect, cooldowns, registrations.
    private const string Script =
        "Goal.Kengeki_Activate = function(arg0, arg1, arg2, arg3)\n" +    // 0
        "    local sp = ReturnKengekiSpecialEffect(arg1)\n" +              // 1
        "    if sp == 0 then\n" +                                          // 2
        "        return false\n" +                                         // 3
        "    end\n" +                                                      // 4
        "    local kengeki = {}\n" +                                       // 5
        "    local funcs = {}\n" +                                         // 6
        "    local prm = {}\n" +                                           // 7
        "    Common_Clear_Param(kengeki, funcs, prm)\n" +                  // 8
        "    local dist = arg1:GetDist(TARGET_ENE_0)\n" +                  // 9
        "    if arg1:GetNinsatsuNum() <= 1 then\n" +                       // 10
        "    elseif sp == 200210 then\n" +                                 // 11
        "        if dist >= 3 then\n" +                                    // 12
        "            kengeki[2] = 100\n" +                                 // 13
        "        else\n" +                                                 // 14
        "            kengeki[1] = 100\n" +                                 // 15
        "        end\n" +                                                  // 16
        "    elseif sp == 200211 then\n" +                                 // 17
        "        kengeki[1] = 50\n" +                                      // 18
        "        kengeki[5] = 50\n" +                                      // 19
        "    else\n" +                                                     // 20
        "        kengeki[2] = 100\n" +                                     // 21
        "    end\n" +                                                      // 22
        "    kengeki[1] = SetCoolTime(arg1, arg2, 3061, 10, kengeki[1], 1)\n" + // 23
        "    funcs[1] = REGIST_FUNC(arg1, arg2, arg0.Kengeki01)\n" +       // 24
        "    funcs[2] = REGIST_FUNC(arg1, arg2, arg0.Kengeki02)\n" +       // 25
        "    funcs[2] = REGIST_FUNC(arg1, arg2, arg0.NoAction)\n" +        // 26
        "    local after = REGIST_FUNC(arg1, arg2, arg0.ActAfter_AdjustSpace)\n" + // 27
        "    return Common_Kengeki_Activate(arg1, arg2, kengeki, funcs, after, prm)\n" + // 28
        "end\n" +                                                          // 29
        "\n" +
        "Goal.Kengeki01 = function(ai, goal, _)\n" +
        "    goal:ClearSubGoal()\n" +
        "    goal:AddSubGoal(GOAL_COMMON_ComboFinal, 1, 3061, TARGET_ENE_0, 9999, 0, 0)\n" +
        "end\n" +
        "\n" +
        "Goal.Kengeki02 = function(ai, goal, _)\n" +
        "    goal:ClearSubGoal()\n" +
        "end\n" +
        "\n" +
        "Goal.NoAction = function(ai, goal, _)\n" +
        "end\n";

    [Fact]
    public void Analyze_ReadsTablesBranchesAndProblems()
    {
        var k = KengekiWriter.Analyze(Script);
        Assert.Null(k.Error);
        Assert.Equal("sp", k.SpVar);
        Assert.Equal("kengeki", k.WeightTable);
        Assert.Equal("funcs", k.FunctionTable);
        Assert.Equal(new[] { 200210, 200211 }, k.Branches.Select(b => b.SpEffectIds.Single()));
        Assert.Equal(new[] { 1, 2 }, k.Branches[0].Slots.OrderBy(x => x));
        Assert.Equal(new[] { 1, 5 }, k.Branches[1].Slots.OrderBy(x => x));
        Assert.Equal("NoAction", k.BySlot[2].Function);
        Assert.Contains(k.Warnings, w => w.Contains("Slot 2") && w.Contains("Kengeki02") && w.Contains("never runs"));
        Assert.Contains(k.Warnings, w => w.Contains("Slot 5") && w.Contains("defAct05"));
        Assert.Equal(3, k.FirstFreeSlot);
    }

    [Fact]
    public void Add_WritesFunctionRegistrationWeightsAndCooldown()
    {
        var r = KengekiWriter.Add(Script, new KengekiRequest(3,
            new[] { new KengekiWeight(200210, 200), new KengekiWeight(200226, 150) }, new[] { 3002, 3016 }, CooldownSeconds: 15));
        Assert.Null(r.Error);
        var l = r.Text.Split('\n');

        // existing arm: weight first in its body (outside the distance sub-branch)
        int arm = Array.IndexOf(l, "    elseif sp == 200210 then");
        Assert.Equal("        kengeki[3] = 200", l[arm + 1]);
        // new arm at the end of the chain, before its else
        int newArm = Array.IndexOf(l, "    elseif sp == 200226 then");
        Assert.True(newArm > arm);
        Assert.Equal("        kengeki[3] = 150", l[newArm + 1]);
        Assert.Equal("    else", l[newArm + 2]);
        // cooldown after the other cooldown, registration after the last one
        int cool = Array.IndexOf(l, "    kengeki[3] = SetCoolTime(arg1, arg2, 3002, 15, kengeki[3], 1)");
        Assert.Equal("    kengeki[1] = SetCoolTime(arg1, arg2, 3061, 10, kengeki[1], 1)", l[cool - 1]);
        int reg = Array.IndexOf(l, "    funcs[3] = REGIST_FUNC(arg1, arg2, arg0.Kengeki03)");
        Assert.Equal("    funcs[2] = REGIST_FUNC(arg1, arg2, arg0.NoAction)", l[reg - 1]);
        // function after the last Goal.Kengeki*, not after other goals
        Assert.Equal("Goal.Kengeki03 = function(ai, goal, _)", l[r.FunctionLine]);
        Assert.Equal("    goal:AddSubGoal(GOAL_COMMON_ComboRepeat, 10, 3002, TARGET_ENE_0, 9999, 0, 0)", l[r.FunctionLine + 2]);
        Assert.Equal("    goal:AddSubGoal(GOAL_COMMON_ComboFinal, 10, 3016, TARGET_ENE_0, 9999, 0, 0)", l[r.FunctionLine + 3]);
        Assert.True(r.FunctionLine < Array.IndexOf(l, "Goal.NoAction = function(ai, goal, _)"));

        Assert.Null(LuaSyntaxChecker.Check(r.Text));
        var after = KengekiWriter.Analyze(r.Text);
        Assert.Equal("Kengeki03", after.BySlot[3].Function);
        Assert.Contains(3, after.Branches.Single(b => b.SpEffectIds.Contains(200210)).Slots);
        Assert.Contains(3, after.Branches.Single(b => b.SpEffectIds.Contains(200226)).Slots);
        Assert.Equal(4, after.FirstFreeSlot);
    }

    [Fact]
    public void Add_EveryKengeki_GoesBeforeTheCooldown()
    {
        var r = KengekiWriter.Add(Script, new KengekiRequest(4, new[] { new KengekiWeight(0, 30) }, new[] { 3040 }, CooldownSeconds: 5));
        Assert.Null(r.Error);
        var l = r.Text.Split('\n');
        int w = Array.IndexOf(l, "    kengeki[4] = 30");
        Assert.True(w > Array.IndexOf(l, "    end", 20)); // after the branch chain
        Assert.Equal("    kengeki[4] = SetCoolTime(arg1, arg2, 3040, 5, kengeki[4], 1)", l[w + 1]);
        Assert.Null(LuaSyntaxChecker.Check(r.Text));
    }

    [Theory]
    [InlineData(2, "already runs Goal.NoAction")]
    [InlineData(51, "1–50")]
    [InlineData(0, "1–50")]
    public void Add_RefusesTakenOrOutOfRangeSlots(int slot, string why)
    {
        var r = KengekiWriter.Add(Script, new KengekiRequest(slot, new[] { new KengekiWeight(200210, 100) }, new[] { 3000 }));
        Assert.Contains(why, r.Error);
        Assert.Same(Script, r.Text);
    }

    [Fact]
    public void Add_RefusesScriptWithoutKengeki()
    {
        var r = KengekiWriter.Add("Goal.Activate = function(a, b, c)\nend\n", new KengekiRequest(1, new[] { new KengekiWeight(1, 1) }, new[] { 3000 }));
        Assert.Contains("Kengeki_Activate", r.Error);
    }

    [Fact]
    public void Add_KeepsCrlf()
    {
        string crlf = Script.Replace("\n", "\r\n");
        var r = KengekiWriter.Add(crlf, new KengekiRequest(3, new[] { new KengekiWeight(200211, 10) }, new[] { 3000 }));
        Assert.Null(r.Error);
        Assert.DoesNotContain("\n", r.Text.Replace("\r\n", ""));
    }

    [RequiresTestDataFact]
    public void Owl_FindsItsKengekiAndTheOverwrittenSlots()
    {
        string src = File.ReadAllText(Samples.OwlBattle);
        var k = KengekiWriter.Analyze(src);
        Assert.Null(k.Error);
        Assert.Equal("kengeki", k.WeightTable);
        Assert.Contains(k.Branches, b => b.SpEffectIds.Contains(200210));
        Assert.Equal("NoAction", k.BySlot[26].Function);      // f56_local2[26] = ...NoAction after ...Kengeki26
        Assert.Equal("Kengeki15", k.BySlot[14].Function);     // f56_local2[14] = ...Kengeki15 (typo for 15)
        Assert.Contains(k.Warnings, w => w.StartsWith("Slot 26:"));
        Assert.InRange(k.FirstFreeSlot, 1, 50);

        int slot = k.FirstFreeSlot;
        var r = KengekiWriter.Add(src, new KengekiRequest(slot, new[] { new KengekiWeight(200210, 100), new KengekiWeight(200999, 50) },
            new[] { 3002 }, CooldownSeconds: 10));
        Assert.Null(r.Error);
        Assert.Null(LuaSyntaxChecker.Check(r.Text));
        var after = KengekiWriter.Analyze(r.Text);
        Assert.Equal($"Kengeki{slot:00}", after.BySlot[slot].Function);
        Assert.Contains(slot, after.Branches.First(b => b.SpEffectIds.Contains(200210)).Slots);
        Assert.Contains(slot, after.Branches.Single(b => b.SpEffectIds.Contains(200999)).Slots);
        Assert.Contains(after.Warnings, w => w.StartsWith("Slot 26:"));
        // blank + function (4 lines), registration, cooldown, new arm (2), weight in the existing arm: nothing else changes
        Assert.Equal(src.Split('\n').Length + 5 + 1 + 1 + 2 + 1, r.Text.Split('\n').Length);
    }

    // Isshin / Genichiro / 740000 style: "sp == A or sp == B" arms, a chain nested in an else, a nested arm with "and".
    private const string OrScript =
        "Goal.Kengeki_Activate = function(arg0, arg1, arg2, arg3)\n" +        // 0
        "    local sp = ReturnKengekiSpecialEffect(arg1)\n" +                  // 1
        "    if sp == 0 then\n" +                                              // 2
        "        return false\n" +                                             // 3
        "    end\n" +                                                          // 4
        "    local kengeki = {}\n" +                                           // 5
        "    local funcs = {}\n" +                                             // 6
        "    Common_Clear_Param(kengeki, funcs, {})\n" +                       // 7
        "    if arg1:GetHpRate(TARGET_SELF) <= 0 then\n" +                     // 8
        "    else\n" +                                                         // 9
        "        if arg1:HasSpecialEffectId(TARGET_SELF, 200050) then\n" +     // 10
        "            kengeki[9] = 100\n" +                                     // 11
        "        elseif sp == 200205 or sp == 200200 then\n" +                 // 12
        "            kengeki[1] = 100\n" +                                     // 13
        "        elseif sp == 200206 or sp == 200201 then\n" +                 // 14
        "            if arg1:GetDist(TARGET_ENE_0) >= 4 then\n" +              // 15
        "                kengeki[2] = 100\n" +                                 // 16
        "            elseif sp == 200201 and arg1:GetNumber(5) >= 3 then\n" +  // 17
        "                kengeki[3] = 100\n" +                                 // 18
        "            end\n" +                                                  // 19
        "        end\n" +                                                      // 20
        "    end\n" +                                                          // 21
        "    funcs[1] = REGIST_FUNC(arg1, arg2, arg0.Kengeki01)\n" +           // 22
        "    funcs[2] = REGIST_FUNC(arg1, arg2, arg0.Kengeki02)\n" +           // 23
        "    funcs[3] = REGIST_FUNC(arg1, arg2, arg0.Kengeki03)\n" +           // 24
        "    funcs[9] = REGIST_FUNC(arg1, arg2, arg0.Kengeki09)\n" +           // 25
        "    return Common_Kengeki_Activate(arg1, arg2, kengeki, funcs, nil, {})\n" + // 26
        "end\n" +
        "\n" +
        "Goal.Kengeki01 = function(ai, goal, _)\nend\n" +
        "Goal.Kengeki02 = function(ai, goal, _)\nend\n" +
        "Goal.Kengeki03 = function(ai, goal, _)\nend\n" +
        "Goal.Kengeki09 = function(ai, goal, _)\nend\n";

    [Fact]
    public void Analyze_ReadsOrAndNestedArms()
    {
        var k = KengekiWriter.Analyze(OrScript);
        Assert.Null(k.Error);
        Assert.Equal(3, k.Branches.Count);
        Assert.Equal(new[] { 200205, 200200 }, k.Branches[0].SpEffectIds);
        Assert.Equal("sp == 200205 or sp == 200200", k.Branches[0].Condition);
        Assert.False(k.Branches[0].IsSimple);
        Assert.Equal(new[] { 200206, 200201 }, k.Branches[1].SpEffectIds);
        Assert.Equal(new[] { 2, 3 }, k.Branches[1].Slots.OrderBy(x => x));   // its nested arms count too
        Assert.Equal(new[] { 200201 }, k.Branches[2].SpEffectIds);
        Assert.Equal(17, k.Branches[2].Line);
        Assert.Equal(4, k.FirstFreeSlot);
    }

    [Fact]
    public void Add_IntoOrArm_ByIdOrByLine_AndNewArmJoinsTheNestedChain()
    {
        var r = KengekiWriter.Add(OrScript, new KengekiRequest(4, new[]
        {
            new KengekiWeight(200200, 100),               // first arm testing 200200: line 12
            new KengekiWeight(200201, 40, ArmLine: 17),   // the nested "and" arm, chosen by line
            new KengekiWeight(200210, 70),                // no arm yet: added at the end of the chain (inside the else)
        }, new[] { 3100 }));
        Assert.Null(r.Error);
        var l = r.Text.Split('\n');
        Assert.Equal("            kengeki[4] = 100", l[Array.IndexOf(l, "        elseif sp == 200205 or sp == 200200 then") + 1]);
        Assert.Equal("                kengeki[4] = 40", l[Array.IndexOf(l, "            elseif sp == 200201 and arg1:GetNumber(5) >= 3 then") + 1]);
        int arm = Array.IndexOf(l, "        elseif sp == 200210 then");
        Assert.True(arm > 0);
        Assert.Equal("            kengeki[4] = 70", l[arm + 1]);
        Assert.Equal("        end", l[arm + 2]);
        Assert.Null(LuaSyntaxChecker.Check(r.Text));
        var after = KengekiWriter.Analyze(r.Text);
        Assert.Contains(after.Branches, b => b.SpEffectIds.SequenceEqual(new[] { 200210 }) && b.Slots.Contains(4));
    }

    [Fact]
    public void Add_RefusesTheSameArmTwice()
    {
        var r = KengekiWriter.Add(OrScript, new KengekiRequest(4,
            new[] { new KengekiWeight(200200, 10), new KengekiWeight(200205, 10) }, new[] { 3100 }));
        Assert.Contains("twice", r.Error);
    }

    [RequiresTestDataFact]
    public void Isshin_SeesTheOrArms()
    {
        var k = KengekiWriter.Analyze(File.ReadAllText(Samples.IsshinBattle));
        Assert.Null(k.Error);
        Assert.Contains(k.Branches, b => b.SpEffectIds.Contains(200200));
        Assert.Contains(k.Branches, b => b.SpEffectIds.Contains(200201));
    }

    // Same shape as 711000_battle.lua: distance arms with weights, cooldowns, registrations, acts with Approach_Act_Flex.
    private const string ActScript =
        "Goal.Activate = function (self, ai, goal)\n" +                                   // 0
        "    local probabilities = {}\n" +                                               // 1
        "    local acts = {}\n" +                                                        // 2
        "    local paramTbls = {}\n" +                                                   // 3
        "    Common_Clear_Param(probabilities, acts, paramTbls)\n" +                     // 4
        "    local distanceEnemy = ai:GetDist(TARGET_ENE_0)\n" +                         // 5
        "    if self.Kengeki_Activate(self, ai, goal) then\n" +                          // 6
        "        return\n" +                                                             // 7
        "    end\n" +                                                                    // 8
        "    if distanceEnemy >= 7 then\n" +                                             // 9
        "        probabilities[2] = 30\n" +                                              // 10
        "    elseif distanceEnemy > 3 then\n" +                                          // 11
        "        probabilities[1] = 5\n" +                                               // 12
        "    else\n" +                                                                   // 13
        "        probabilities[1] = 10\n" +                                              // 14
        "        probabilities[2] = 5\n" +                                               // 15
        "    end\n" +                                                                    // 16
        "    probabilities[1] = SetCoolTime(ai, goal, 3000, 15, probabilities[1], 1)\n" + // 17
        "    acts[1] = REGIST_FUNC(ai, goal, self.Act01)\n" +                            // 18
        "    acts[2] = REGIST_FUNC(ai, goal, self.Act02)\n" +                            // 19
        "    local actAfter = REGIST_FUNC(ai, goal, self.ActAfter_AdjustSpace)\n" +      // 20
        "    Common_Battle_Activate(ai, goal, probabilities, acts, actAfter, paramTbls)\n" + // 21
        "end\n" +                                                                        // 22
        "\n" +
        "Goal.Act01 = function (ai, goal, paramTbl)\n" +
        "    goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10, 3000, TARGET_ENE_0, 9999, 0, 0, 0, 0)\n" +
        "end\n" +
        "\n" +
        "Goal.Act02 = function (ai, goal, paramTbl)\n" +
        "    goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10, 3004, TARGET_ENE_0, 9999, 0, 0, 0, 0)\n" +
        "end\n" +
        "\n" +
        "Goal.ActAfter_AdjustSpace = function (ai, goal, paramTbl)\n" +
        "end\n" +
        "\n" +
        "Goal.Interrupt = function (self, ai, goal)\n" +
        "    return false\n" +
        "end\n";

    [Fact]
    public void Act_Analyze_SeesTheWeightedArmsOfActivate()
    {
        var t = KengekiWriter.Analyze(ActScript, GoalTableKind.Act);
        Assert.Null(t.Error);
        Assert.Equal("probabilities", t.WeightTable);
        Assert.Equal("acts", t.FunctionTable);
        Assert.Equal(new[] { 9, 11, 13 }, t.Branches.Select(b => b.Line));
        Assert.Equal("distanceEnemy >= 7", t.Branches[0].Condition);
        Assert.StartsWith("else", t.Branches[2].Condition);
        Assert.Equal(new[] { 1, 2 }, t.Branches[2].Slots.OrderBy(s => s));
        Assert.Equal(3, t.FirstFreeSlot);
    }

    [Fact]
    public void Act_Add_WritesActApproachWeightsCooldownAndRegistration()
    {
        var r = KengekiWriter.Add(ActScript, new KengekiRequest(3,
            new[] { new KengekiWeight(0, 20, ArmLine: 11), new KengekiWeight(0, 40, ArmLine: 13) }, new[] { 3010, 3011 },
            CooldownSeconds: 10, Approach: new ApproachParams(StopDist: 4.5f, RunProbability: 50)), GoalTableKind.Act);
        Assert.Null(r.Error);
        Assert.Equal("Act03", r.FunctionName);
        var l = r.Text.Split('\n');
        Assert.Equal("        probabilities[3] = 20", l[Array.IndexOf(l, "    elseif distanceEnemy > 3 then") + 1]);
        Assert.Equal("        probabilities[3] = 40", l[Array.IndexOf(l, "    else") + 1]);
        int cool = Array.IndexOf(l, "    probabilities[3] = SetCoolTime(ai, goal, 3010, 10, probabilities[3], 1)");
        Assert.Equal(cool - 1, Array.IndexOf(l, "    probabilities[1] = SetCoolTime(ai, goal, 3000, 15, probabilities[1], 1)"));
        Assert.Equal(Array.IndexOf(l, "    acts[2] = REGIST_FUNC(ai, goal, self.Act02)") + 1, Array.IndexOf(l, "    acts[3] = REGIST_FUNC(ai, goal, self.Act03)"));
        // after Act02, before ActAfter_AdjustSpace; spacing and parameters as the other acts
        int fn = Array.IndexOf(l, "Goal.Act03 = function (ai, goal, paramTbl)");
        Assert.Equal(fn, r.FunctionLine);
        Assert.True(fn > Array.IndexOf(l, "Goal.Act02 = function (ai, goal, paramTbl)") && fn < Array.IndexOf(l, "Goal.ActAfter_AdjustSpace = function (ai, goal, paramTbl)"));
        Assert.Equal(new[]
        {
            "    local stopDist = 4.5 - ai:GetMapHitRadius(TARGET_SELF)",
            "    local canRunDist = 3 - ai:GetMapHitRadius(TARGET_SELF)",
            "    local forceRunMinDist = 3 - ai:GetMapHitRadius(TARGET_SELF)",
            "    local runProbability = 50",
            "    local guardProbability = 0",
            "    local walkLife = 2.5",
            "    local runLife = 3",
            "    Approach_Act_Flex(ai, goal, stopDist, canRunDist, forceRunMinDist, runProbability, guardProbability, walkLife, runLife)",
            "    goal:AddSubGoal(GOAL_COMMON_ComboAttackTunableSpin, 10, 3010, TARGET_ENE_0, 9999, 0, 0, 0, 0)",
            "    goal:AddSubGoal(GOAL_COMMON_ComboFinal, 10, 3011, TARGET_ENE_0, 9999, 0, 0)",
            "    GetWellSpace_Odds = 100",
            "    return GetWellSpace_Odds",
            "end",
        }, l[(fn + 1)..(fn + 14)]);
        Assert.Null(LuaSyntaxChecker.Check(r.Text));
        var after = KengekiWriter.Analyze(r.Text, GoalTableKind.Act);
        Assert.Equal("Act03", after.BySlot[3].Function);
        Assert.Contains(after.Branches, b => b.Condition.StartsWith("else") && b.Slots.Contains(3)); // one line lower now
    }

    [Fact]
    public void Act_Add_AlwaysWeightGoesAfterTheArms()
    {
        var r = KengekiWriter.Add(ActScript, new KengekiRequest(3, new[] { new KengekiWeight(0, 15) }, new[] { 3010 }), GoalTableKind.Act);
        Assert.Null(r.Error);
        var l = r.Text.Split('\n');
        int w = Array.IndexOf(l, "    probabilities[3] = 15");
        Assert.True(w > Array.IndexOf(l, "    end") && w < Array.IndexOf(l, "    acts[1] = REGIST_FUNC(ai, goal, self.Act01)"));
        Assert.Contains("GOAL_COMMON_AttackTunableSpin, 10, 3010", r.Text);
    }

    [Fact]
    public void Kengeki_Add_CanApproachFirst()
    {
        var r = KengekiWriter.Add(Script, new KengekiRequest(4, new[] { new KengekiWeight(200211, 30) }, new[] { 3100 },
            Approach: new ApproachParams()));
        Assert.Null(r.Error);
        Assert.Contains("Approach_Act_Flex(ai, goal, stopDist, canRunDist, forceRunMinDist, runProbability, guardProbability, walkLife, runLife)", r.Text);
        Assert.Null(LuaSyntaxChecker.Check(r.Text));
    }
}
