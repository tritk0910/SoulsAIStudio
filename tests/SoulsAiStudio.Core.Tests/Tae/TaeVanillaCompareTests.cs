using SoulsAiStudio.Core.Tae;
using SoulsAiStudio.Core.Tests.TestSupport;

namespace SoulsAiStudio.Core.Tests.Tae;

public class TaeVanillaCompareTests
{
    private static TaeEvent Ev(int type, float start, float end, params byte[] p) => new(type, 0, start, end, p);
    private static TaeEvent SpEffect(int id, float start, float end) => Ev(67, start, end, BitConverter.GetBytes(id));

    private static readonly IReadOnlyList<TaeEvent> Game =
    [
        Ev(0, 0.0f, 1.0f, 23, 0, 0, 0),          // JumpTable 23
        SpEffect(5060040, 0.5f, 0.6f),
        Ev(1, 0.7f, 0.9f, 0, 0, 0, 0, 0, 0, 0, 0, 100, 0, 0, 0), // AttackBehavior judge 100
        Ev(16, 0.0f, 0.2f),                       // Blend
    ];

    [Fact]
    public void Identical_AllSame()
    {
        var m = TaeVanillaCompare.MatchEvents(Game, Game);
        Assert.False(m.AnyChange);
        Assert.All(Enumerable.Range(0, Game.Count), i => Assert.Equal(TaeVanillaStatus.Same, m.StatusOf(i)));
        Assert.Empty(m.Removed);
    }

    [Fact]
    public void ChangedSpEffectId_IsModified_PairedWithItsGameEvent()
    {
        var cur = Game.ToList();
        cur[1] = SpEffect(5060041, 0.5f, 0.6f);
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(TaeVanillaStatus.Modified, m.StatusOf(1));
        Assert.Equal(1, m.VanillaIndex[1]);
        Assert.Equal(1, m.ModifiedCount);
        Assert.Equal(0, m.AddedCount);
        Assert.Empty(m.Removed);

        var d = TaeVanillaCompare.Diff(cur[1], Game[1]);
        Assert.False(d.Start || d.End || d.Unk04);
        Assert.Equal([0], d.ParamWordOffsets);
    }

    [Fact]
    public void MovedStart_IsModified_WithStartFlag()
    {
        var cur = Game.ToList();
        cur[1] = SpEffect(5060040, 0.4f, 0.6f);
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(TaeVanillaStatus.Modified, m.StatusOf(1));
        var d = TaeVanillaCompare.Diff(cur[1], Game[1]);
        Assert.True(d.Start);
        Assert.False(d.End);
        Assert.Empty(d.ParamWordOffsets);
    }

    [Fact]
    public void AddedAndRemoved_AreReported()
    {
        var cur = Game.ToList();
        cur.RemoveAt(2);                        // attack removed
        cur.Add(SpEffect(3506000, 1.0f, 1.1f)); // new SpEffect
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        // The new SpEffect may pair with nothing: the game's only other SpEffect is matched identically.
        Assert.Equal(TaeVanillaStatus.Added, m.StatusOf(cur.Count - 1));
        Assert.Equal([2], m.Removed);
        Assert.Equal(1, m.AddedCount);
        Assert.Equal(0, m.ModifiedCount);
    }

    [Fact]
    public void EditedTwin_FindsItsOwnGameEvent()
    {
        // Two identical SpEffect events; the second is retimed. The first stays Same, the second is Modified (not Added + Removed).
        IReadOnlyList<TaeEvent> game = [SpEffect(100, 0.1f, 0.2f), Ev(16, 0, 0.2f), SpEffect(100, 0.1f, 0.2f)];
        var cur = game.ToList();
        cur[2] = SpEffect(100, 0.3f, 0.4f);
        var m = TaeVanillaCompare.MatchEvents(cur, game);
        Assert.Equal(TaeVanillaStatus.Same, m.StatusOf(0));
        Assert.Equal(TaeVanillaStatus.Modified, m.StatusOf(2));
        Assert.Empty(m.Removed);
    }

    [Fact]
    public void AttackMovedPastAnUnchangedEvent_IsModified_NotAddedAndRemoved()
    {
        // Game: [JumpTable, SpEffect, Attack, Blend]. Mod: the attack moved earlier, before the SpEffect.
        // The LCS anchors JumpTable / SpEffect / Blend, so the attack lands in another gap than its game event.
        var cur = new List<TaeEvent> { Game[0], Game[2] with { Start = 0.3f, End = 0.5f }, Game[1], Game[3] };
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(TaeVanillaStatus.Modified, m.StatusOf(1));
        Assert.Equal(2, m.VanillaIndex[1]);
        Assert.Equal(0, m.AddedCount);
        Assert.Empty(m.Removed);
    }

    [Fact]
    public void DifferentValuesAcrossAnchors_StayAddedAndRemoved()
    {
        // Same move, but the judge ID changed too: not paired across gaps (that would be a guess).
        var moved = Game[2] with { Start = 0.3f, End = 0.5f, Params = [0, 0, 0, 0, 0, 0, 0, 0, 101, 0, 0, 0] };
        var cur = new List<TaeEvent> { Game[0], moved, Game[1], Game[3] };
        var m = TaeVanillaCompare.MatchEvents(cur, Game);
        Assert.Equal(TaeVanillaStatus.Added, m.StatusOf(1));
        Assert.Equal([2], m.Removed);
    }

    [Fact]
    public void TrailingZeroPadding_IsNotAChange()
    {
        var padded = Game.Select(e => e with { Params = [.. e.Params, 0, 0, 0, 0] }).ToList();
        Assert.False(TaeVanillaCompare.MatchEvents(padded, Game).AnyChange);
        Assert.True(TaeVanillaCompare.EventListsEqual(padded, Game));
    }

    [Fact]
    public void EmptyLists()
    {
        Assert.False(TaeVanillaCompare.MatchEvents([], []).AnyChange);
        var allRemoved = TaeVanillaCompare.MatchEvents([], Game);
        Assert.Equal(Game.Count, allRemoved.Removed.Count);
        var allAdded = TaeVanillaCompare.MatchEvents(Game, []);
        Assert.Equal(Game.Count, allAdded.AddedCount);
    }

    // ---- real game file (read only) ----

    private static string GameAnibnd(string chr) => Path.Combine(TestPaths.SekiroInstallDir, "chr", chr + ".anibnd.dcx");

    [RequiresSekiroInstallFact]
    public void ReadEvents_OwlAnibnd_HasItsAttackAnims_AndMatchesItself()
    {
        OodleSupport.EnsureLoaded(); // in case the anibnd is DCX_KRAK
        var events = TaeAnibndReader.ReadEvents(GameAnibnd("c5060"));
        Assert.True(events.Count > 100, $"only {events.Count} anims");
        Assert.Contains(3000L, events.Keys); // a000_003000
        Assert.Contains(events.Values, l => l.Any(e => e.Type == 67)); // some SpEffect events

        foreach (var (id, list) in events)
            Assert.False(TaeVanillaCompare.MatchEvents(list, list).AnyChange, $"anim {id}");
    }

    [RequiresSekiroInstallFact]
    public void ReadEvents_OneEventEdited_OnlyThatAnimChanges()
    {
        var game = TaeAnibndReader.ReadEvents(GameAnibnd("c5060"));
        var list = game.Values.First(l => l.Count > 3);
        var edited = list.ToList();
        edited[2] = edited[2] with { Start = edited[2].Start + 1 / 30f };
        var m = TaeVanillaCompare.MatchEvents(edited, list);
        Assert.Equal(1, m.ModifiedCount);
        Assert.Equal(TaeVanillaStatus.Modified, m.StatusOf(2));
        Assert.Equal(0, m.AddedCount);
        Assert.Empty(m.Removed);
    }
}
