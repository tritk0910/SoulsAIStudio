// Event matching ported from Smithbox 3.0.0, src/Smithbox.Program/Editors/Time Act Editor/Data/TimeActCompare.cs
// (https://github.com/vawser/Smithbox, Copyright (C) 2025-2026 Vawser and Smithbox contributors, GPLv3; see THIRD_PARTY.md).
// Changes: works on plain TaeEvent records (no SoulsFormats types), returns indices, and a paired event that is identical to
// its game event counts as unchanged even when it was not an LCS anchor, and events that were only retimed across an anchor
// are paired as modified (PairMoved) instead of added + removed.
using System.Globalization;

namespace SoulsAiStudio.Core.Tae;

/// <summary>One TAE event as stored: type, the unknown int after it, start/end in seconds, raw parameter bytes.</summary>
public sealed record TaeEvent(int Type, int Unk04, float Start, float End, byte[] Params);

/// <summary>How an event or animation compares with the game's own version.</summary>
public enum TaeVanillaStatus
{
    /// <summary>The same as the game's.</summary>
    Same,
    /// <summary>The game has it, in another form.</summary>
    Modified,
    /// <summary>The game does not have it.</summary>
    Added,
}

/// <summary>The events of one animation matched with the game's (indices into the two lists).</summary>
public sealed class TaeEventMatch
{
    internal TaeEventMatch(int[] vanillaIndex, bool[] same, List<int> removed)
    {
        VanillaIndex = vanillaIndex;
        IsSame = same;
        Removed = removed;
    }

    /// <summary>For each current event: the index of its game event, or -1 when it was added.</summary>
    public IReadOnlyList<int> VanillaIndex { get; }

    /// <summary>For each current event: matched and identical to its game event.</summary>
    public IReadOnlyList<bool> IsSame { get; }

    /// <summary>Indices of the game's events that have no match (removed in the mod).</summary>
    public IReadOnlyList<int> Removed { get; }

    public TaeVanillaStatus StatusOf(int current) =>
        VanillaIndex[current] < 0 ? TaeVanillaStatus.Added : IsSame[current] ? TaeVanillaStatus.Same : TaeVanillaStatus.Modified;

    public int AddedCount => VanillaIndex.Count(v => v < 0);
    public int ModifiedCount => Enumerable.Range(0, VanillaIndex.Count).Count(i => VanillaIndex[i] >= 0 && !IsSame[i]);
    public bool AnyChange => Removed.Count > 0 || Enumerable.Range(0, VanillaIndex.Count).Any(i => !IsSame[i]);
}

/// <summary>
/// Compares TAE events with the game's. Events have no ID, so they are lined up the way a diff of two lists is: the longest
/// run of identical events in order anchors the match, and between anchors the remaining events pair up with game events
/// of the same type, the most alike first. Those are the modified ones; events left over were added, and game events left
/// over were removed. Order matters as in the file (DSAS keeps the event order when it saves).
/// </summary>
public static class TaeVanillaCompare
{
    /// <summary>Same type, times, Unk04 and parameters (trailing zero padding ignored).</summary>
    public static bool EventsEqual(TaeEvent a, TaeEvent b) =>
        a.Type == b.Type && a.Start == b.Start && a.End == b.End && a.Unk04 == b.Unk04 && ParametersEqual(a.Params, b.Params);

    /// <summary>The lengths may differ by unused padding, which is always zero.</summary>
    public static bool ParametersEqual(byte[] a, byte[] b)
    {
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            if ((i < a.Length ? a[i] : 0) != (i < b.Length ? b[i] : 0)) return false;
        return true;
    }

    /// <summary>Two event lists identical in order.</summary>
    public static bool EventListsEqual(IReadOnlyList<TaeEvent> a, IReadOnlyList<TaeEvent> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!EventsEqual(a[i], b[i])) return false;
        return true;
    }

    /// <summary>
    /// The events matched with the game's. Identical events (twins) leave the longest common run with ties; which twin
    /// anchors decides whether an edited twin finds its game event, so both ways of breaking ties are tried and the one
    /// pairing more events is kept (then the one with more identical pairs, then the first).
    /// </summary>
    public static TaeEventMatch MatchEvents(IReadOnlyList<TaeEvent> current, IReadOnlyList<TaeEvent> vanilla)
    {
        string[] ck = current.Select(Key).ToArray();
        string[] vk = vanilla.Select(Key).ToArray();
        var first = Match(current, vanilla, ck, vk, preferCurrent: true);
        if (first.AddedCount == 0 || first.Removed.Count == 0) return first; // nothing left over to pair differently
        var second = Match(current, vanilla, ck, vk, preferCurrent: false);
        int firstPaired = current.Count - first.AddedCount, secondPaired = current.Count - second.AddedCount;
        if (firstPaired != secondPaired) return secondPaired > firstPaired ? second : first;
        return second.IsSame.Count(s => s) > first.IsSame.Count(s => s) ? second : first;
    }

    private static TaeEventMatch Match(IReadOnlyList<TaeEvent> current, IReadOnlyList<TaeEvent> vanilla, string[] ck, string[] vk, bool preferCurrent)
    {
        int n = current.Count, m = vanilla.Count;
        var lengths = new int[n + 1, m + 1]; // longest common subsequence of identical events, filled from the end
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lengths[i, j] = ck[i] == vk[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

        var anchors = new List<(int C, int V)>();
        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (ck[i] == vk[j]) { anchors.Add((i, j)); i++; j++; }
            else if (preferCurrent ? lengths[i + 1, j] >= lengths[i, j + 1] : lengths[i + 1, j] > lengths[i, j + 1]) i++;
            else j++;
        }
        anchors.Add((n, m)); // the ends of the lists close off the last gap

        var vanillaOf = Enumerable.Repeat(-1, n).ToArray();
        var usedVanilla = new bool[m];
        int prevC = 0, prevV = 0;
        foreach (var (ac, av) in anchors)
        {
            PairGap(current, vanilla, prevC, ac, prevV, av, vanillaOf, usedVanilla);
            if (ac < n) { vanillaOf[ac] = av; usedVanilla[av] = true; }
            prevC = ac + 1;
            prevV = av + 1;
        }
        PairMoved(current, vanilla, vanillaOf, usedVanilla);

        var same = new bool[n];
        for (int i = 0; i < n; i++) same[i] = vanillaOf[i] >= 0 && EventsEqual(current[i], vanilla[vanillaOf[i]]);
        var removed = Enumerable.Range(0, m).Where(j => !usedVanilla[j]).ToList();
        return new TaeEventMatch(vanillaOf, same, removed);
    }

    /// <summary>
    /// The events between two anchors pair with game events of the same type between them, the most alike first: an edit
    /// usually changes one value, so the game event it came from shares the rest. Ties go to the closest position.
    /// </summary>
    private static void PairGap(IReadOnlyList<TaeEvent> current, IReadOnlyList<TaeEvent> vanilla, int cStart, int cEnd, int vStart, int vEnd,
        int[] vanillaOf, bool[] usedVanilla)
    {
        var candidates = new List<(int C, int V, double Score, int Distance)>();
        for (int i = cStart; i < cEnd; i++)
            for (int j = vStart; j < vEnd; j++)
                if (vanilla[j].Type == current[i].Type)
                    candidates.Add((i, j, Similarity(current[i], vanilla[j]), Math.Abs((i - cStart) - (j - vStart))));

        foreach (var (i, j, _, _) in candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Distance))
        {
            if (usedVanilla[j] || vanillaOf[i] >= 0) continue;
            vanillaOf[i] = j;
            usedVanilla[j] = true;
        }
    }

    /// <summary>
    /// (Not in Smithbox.) An event that was only retimed can cross an anchor (e.g. an attack moved before an unchanged
    /// flag), so the gaps leave it as added and its game event as removed. Leftovers anywhere in the lists are paired when
    /// type, Unk04 and parameters are identical (only the times differ), the closest start first. Anything else stays
    /// added / removed: pairing different values across the animation would be a guess.
    /// </summary>
    private static void PairMoved(IReadOnlyList<TaeEvent> current, IReadOnlyList<TaeEvent> vanilla, int[] vanillaOf, bool[] usedVanilla)
    {
        var candidates = new List<(int C, int V, float Distance)>();
        for (int i = 0; i < current.Count; i++)
        {
            if (vanillaOf[i] >= 0) continue;
            for (int j = 0; j < vanilla.Count; j++)
                if (!usedVanilla[j] && vanilla[j].Type == current[i].Type && vanilla[j].Unk04 == current[i].Unk04
                    && ParametersEqual(vanilla[j].Params, current[i].Params))
                    candidates.Add((i, j, Math.Abs(vanilla[j].Start - current[i].Start)));
        }
        foreach (var (i, j, _) in candidates.OrderBy(c => c.Distance).ThenBy(c => c.C))
        {
            if (usedVanilla[j] || vanillaOf[i] >= 0) continue;
            vanillaOf[i] = j;
            usedVanilla[j] = true;
        }
    }

    /// <summary>One point each for start, end and Unk04 that match, two for identical parameters, up to one more for the share of matching bytes.</summary>
    private static double Similarity(TaeEvent a, TaeEvent b)
    {
        double score = (a.Start == b.Start ? 1 : 0) + (a.End == b.End ? 1 : 0) + (a.Unk04 == b.Unk04 ? 1 : 0);
        int length = Math.Max(a.Params.Length, b.Params.Length);
        if (length == 0) return score + 3;
        int same = 0;
        for (int i = 0; i < length; i++)
            if ((i < a.Params.Length ? a.Params[i] : 0) == (i < b.Params.Length ? b.Params[i] : 0)) same++;
        return score + (same == length ? 2 : 0) + (double)same / length;
    }

    private static string Key(TaeEvent e)
    {
        int length = e.Params.Length;
        while (length > 0 && e.Params[length - 1] == 0) length--; // trailing zeros are padding
        return string.Create(CultureInfo.InvariantCulture,
            $"{e.Type}|{BitConverter.SingleToInt32Bits(e.Start)}|{BitConverter.SingleToInt32Bits(e.End)}|{e.Unk04}|{Convert.ToHexString(e.Params, 0, length)}");
    }

    /// <summary>
    /// What differs between an event and its game version: "start", "end", "unk04" and the byte offsets of changed parameter
    /// bytes, grouped in 4-byte words (most TAE fields are 4 bytes), e.g. [0x8].
    /// </summary>
    public static TaeEventDiff Diff(TaeEvent current, TaeEvent vanilla)
    {
        var words = new SortedSet<int>();
        for (int i = 0; i < Math.Max(current.Params.Length, vanilla.Params.Length); i++)
            if ((i < current.Params.Length ? current.Params[i] : 0) != (i < vanilla.Params.Length ? vanilla.Params[i] : 0))
                words.Add(i & ~3);
        return new TaeEventDiff(current.Start != vanilla.Start, current.End != vanilla.End, current.Unk04 != vanilla.Unk04, words.ToList());
    }
}

/// <summary>What changed in a modified event. <paramref name="ParamWordOffsets"/>: offsets (multiple of 4) of changed 4-byte words.</summary>
public sealed record TaeEventDiff(bool Start, bool End, bool Unk04, IReadOnlyList<int> ParamWordOffsets);
