using SoulsAiStudio.Core.Lua.Analysis;

namespace SoulsAiStudio.Core.Tests.Lua;

public class AttackDistancesTests
{
    private const string Src = """
        Goal.Act01 = function(ai, goal, _)
            local f_dist = 4.2
            goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10, 3000, TARGET_ENE_0, f_dist, 0, 0)
            goal:AddSubGoal(GOAL_COMMON_ComboRepeat, 10, 3001, TARGET_ENE_0, 9999, 0, 0)
            goal:AddSubGoal(GOAL_COMMON_ComboFinal, 10, 3002, TARGET_ENE_0, 2.5, 0, 0):TimingSetNumber(13, 0, AI_TIMING_SET__ACTIVATE)
            goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10, 3003, TARGET_ENE_0, f_dist + 1, 0, 0)
            goal:AddSubGoal(GOAL_COMMON_Wait, 1, TARGET_ENE_0, 0, 0, 0)
            goal:AddSubGoal(GOAL_COMMON_SpinStep, 5, 5211, TARGET_ENE_0, 0, AI_DIR_TYPE_B, 3)
        end
        """;

    [Fact]
    public void FindsDistances_LiteralLocalExpressionAndNoCheck()
    {
        var d = AttackDistances.Build(Src).ToDictionary(x => x.AnimId);
        Assert.Equal(4.2, d[3000].Distance!.Value, 6);
        Assert.Equal("f_dist", d[3000].DistanceText);
        Assert.Equal("TARGET_ENE_0", d[3000].Target);
        Assert.Equal("GOAL_COMMON_AttackTunableSpin", d[3000].GoalType);
        Assert.True(d[3001].NoCheck);
        Assert.Equal(2.5, d[3002].Distance!.Value, 6); // :TimingSetNumber chain after the call
        Assert.Null(d[3003].Distance);                  // expression: kept as text only
        Assert.Equal("f_dist + 1", d[3003].DistanceText);
        Assert.Equal(0, d[5211].Distance!.Value, 6);
        Assert.Equal(2, d[3000].Line);
    }

    [Fact]
    public void NonAnimFirstArgument_IsSkipped()
    {
        // GOAL_COMMON_Wait's third argument is a target, not an anim id.
        Assert.DoesNotContain(AttackDistances.Build(Src), x => x.GoalType == "GOAL_COMMON_Wait");
    }

    [Fact]
    public void SameAnimsAsAnimReferences()
    {
        var refs = AnimReferences.Build(Src).Select(r => (r.Line, r.AnimId)).ToHashSet();
        Assert.All(AttackDistances.Build(Src), x => Assert.Contains((x.Line, x.AnimId), refs));
    }

    [Fact]
    public void NegativeAndCommentedOut()
    {
        const string src = """
            -- goal:AddSubGoal(GOAL_COMMON_Attack, 10, 3000, TARGET_ENE_0, 1, 0, 0)
            goal:AddSubGoal(GOAL_COMMON_Attack, -1, 3010, TARGET_ENE_0, -1, 0, 0)
            """;
        var d = Assert.Single(AttackDistances.Build(src));
        Assert.Equal(3010, d.AnimId);
        Assert.Equal(-1, d.Distance!.Value, 6);
    }
}
