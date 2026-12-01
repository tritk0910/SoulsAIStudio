using SoulsAiStudio.Core.Tae;
using SoulsAiStudio.Core.Tests.TestSupport;

namespace SoulsAiStudio.Core.Tests.Tae;

public class TaeRevertPlanTests
{
    private static TaeEvent Ev(int type, float start, float end, params byte[] p) => new(type, 0, start, end, p);
    private static TaeEvent Sp(int id, float start, float end) => Ev(67, start, end, BitConverter.GetBytes(id));

    private static readonly IReadOnlyList<TaeEvent> Game =
    [
        Ev(16, 0.0f, 0.2f),                 // 0 Blend
        Sp(100, 0.1f, 0.3f),                // 1
        Ev(0, 0.0f, 1.0f, 23, 0, 0, 0),     // 2 JumpTable 23
        Sp(200, 0.5f, 0.6f),                // 3
        Ev(1, 0.7f, 0.9f, 0, 0, 0, 0, 0, 0, 0, 0, 100, 0, 0, 0), // 4 attack
    ];

    /// <summary>What the app does with <see cref="TaeRevertPlan.RevertAnimation"/>: reuse (values reset) or add.</summary>
    private static List<TaeEvent> ApplyRevertAnimation(IReadOnlyList<TaeEvent> cur, IReadOnlyList<TaeEvent> game)
    {
        var plan = TaeRevertPlan.RevertAnimation(TaeVanillaCompare.MatchEvents(cur, game), game.Count);
        return plan.Select(s => game[s.VanillaIndex]).ToList();
    }

    [Fact]
    public void RevertAnimation_GivesTheGamesEventsInOrder_ReusingMatchedEvents()
    {
        var cur = Game.ToList();
        cur[3] = Sp(201, 0.5f, 0.6f);          // modified
        cur.RemoveAt(4);                        // attack removed
        cur.Insert(0, Sp(999, 1.0f, 1.1f));     // added
        var match = TaeVanillaCompare.MatchEvents(cur, Game);
        var plan = TaeRevertPlan.RevertAnimation(match, Game.Count);

        Assert.Equal(Game.Count, plan.Count);
        Assert.Equal(Enumerable.Range(0, Game.Count), plan.Select(s => s.VanillaIndex));
        Assert.Equal(4, plan[3].CurrentIndex);  // the modified SpEffect is kept (its object and row), values reset
        Assert.Null(plan[4].CurrentIndex);      // the removed attack is added back
        Assert.DoesNotContain(plan, s => s.CurrentIndex == 0); // the added event is dropped

        var reverted = ApplyRevertAnimation(cur, Game);
        Assert.False(TaeVanillaCompare.MatchEvents(reverted, Game).AnyChange);
        Assert.True(TaeVanillaCompare.EventListsEqual(reverted, Game));
    }

    [Fact]
    public void RevertibleEvents_AreTheModifiedOnes()
    {
        var cur = Game.ToList();
        cur[1] = Sp(100, 0.2f, 0.3f);
        cur[3] = Sp(201, 0.5f, 0.6f);
        cur.Add(Sp(999, 1.0f, 1.1f));
        var r = TaeRevertPlan.RevertibleEvents(TaeVanillaCompare.MatchEvents(cur, Game));
        Assert.Equal([(1, 1), (3, 3)], r);
    }

    [Fact]
    public void RestoreIndex_PutsRemovedEventsBackInGameOrder()
    {
        // Remove 1 and 4, then restore them one by one (re-matching after each, as the app does).
        var cur = new List<TaeEvent> { Game[0], Game[2], Game[3] };
        foreach (int j in new[] { 1, 4 })
        {
            var m = TaeVanillaCompare.MatchEvents(cur, Game);
            Assert.Contains(j, m.Removed);
            cur.Insert(TaeRevertPlan.RestoreIndex(m, j), Game[j]);
        }
        Assert.True(TaeVanillaCompare.EventListsEqual(cur, Game));
    }

    [Fact]
    public void RestoreIndex_FirstEventRemoved_GoesBeforeTheNextKeptOne()
    {
        var cur = Game.Skip(1).ToList();
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(0, TaeRevertPlan.RestoreIndex(m, 0));
    }

    [Fact]
    public void RestoreIndex_NothingKept_AppendsAtTheEnd()
    {
        var cur = new List<TaeEvent> { Sp(999, 1, 2) };
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(1, TaeRevertPlan.RestoreIndex(m, 2));
    }

    [RequiresSekiroInstallFact]
    public void RevertAnimation_OnRealGameEvents_RoundTrips()
    {
        OodleSupport.EnsureLoaded();
        var game = TaeAnibndReader.ReadEvents(Path.Combine(TestPaths.SekiroInstallDir, "chr", "c5060.anibnd.dcx"));
        foreach (var list in game.Values.Where(l => l.Count > 4).Take(40))
        {
            // Mangle: drop the first event, retime the second, add a stray one.
            var cur = list.Skip(1).ToList();
            cur[0] = cur[0] with { Start = cur[0].Start + 0.1f };
            cur.Add(new TaeEvent(67, 0, 0, 0.1f, BitConverter.GetBytes(123456)));
            Assert.True(TaeVanillaCompare.EventListsEqual(ApplyRevertAnimation(cur, list), list));
        }
    }
}
