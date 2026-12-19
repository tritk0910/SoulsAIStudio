// Ported from SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/batch.py).

using System.Globalization;
using System.Text.RegularExpressions;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>What a batch job did: its log, the new (state, event) pairs that need .txt entries, and whether anything changed.</summary>
public sealed record HkbBatchResult(List<string> Log, List<(string State, string Event)> NewStates, bool Changed);

/// <summary>
/// "Batch: NPC Attacks": every <c>&lt;Prefix&gt;N</c> state in a range exists with one clip per offset (a000, a100…).
/// Missing states are copied from the source state (Attack3000 is on practically every enemy), reusing an event that
/// is already registered; existing states only get the offsets they're missing, so running it twice changes nothing.
/// </summary>
public sealed record HkbAttackRange(string Prefix = "Attack", int Source = 3000, int Start = 3000, int End = 3109, IReadOnlyList<string>? Offsets = null)
{
    private static readonly Regex OffsetRe = new(@"^a\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex ClipNameRe = new(@"^(a\d+)_(\d+)(.*)$", RegexOptions.CultureInvariant);

    public IReadOnlyList<string> OffsetList => Offsets is { Count: > 0 } o ? o : ["a000", "a100"];

    public List<string> Validate()
    {
        var problems = new List<string>();
        if (!Regex.IsMatch(Prefix, "^[A-Za-z_]+$")) problems.Add($"State prefix '{Prefix}' should only use letters and _.");
        if (Start > End) problems.Add($"The range {Start}-{End} is backwards.");
        if (End - Start > 999) problems.Add("That range is too large (more than 1000 states).");
        var bad = OffsetList.Where(o => !OffsetRe.IsMatch(o)).ToList();
        if (bad.Count > 0) problems.Add($"Offsets should look like a000 or a100, not: {string.Join(", ", bad)}");
        if (OffsetList.Distinct().Count() != OffsetList.Count) problems.Add("An offset is listed twice.");
        return problems;
    }

    public string Describe() => $"{Prefix}{Start}-{Prefix}{End} ({string.Join(", ", OffsetList)})";

    public HkbBatchResult Run(HkbDuplicator d)
    {
        if (Validate() is { Count: > 0 } problems) throw new BehaviorException(string.Join(" ", problems));
        var g = d.Graph;
        string sourceName = $"{Prefix}{Source}";
        object srcState = g.FindByName(sourceName, HkbGraph.StateInfoType).FirstOrDefault()
                          ?? throw new BehaviorException($"This behavior has no {sourceName} state to copy from.");
        object srcCmsg = g.Pointer(srcState, "generator") is { } c && g.TypeOf(c) == HkbGraph.CmsgType ? c
            : throw new BehaviorException($"{sourceName} isn't laid out as StateInfo → CMSG → clips, so it can't be batch-copied.");
        var srcClips = g.Pointers(srcCmsg, "generators").Where(x => x != null && g.TypeOf(x) == HkbGraph.ClipType).Cast<object>().ToList();
        if (srcClips.Count == 0) throw new BehaviorException($"{g.NameOf(srcCmsg)} has no clips to copy.");

        // Each offset is copied from the source clip with the same offset when there is one.
        var byOffset = new Dictionary<string, object>();
        foreach (object clip in srcClips)
            if (HkbDuplicator.AnimationNameRe.Match(g.Get(clip, "animationName") as string ?? "") is { Success: true } m)
                byOffset.TryAdd(m.Groups[1].Value, clip);
        object fallback = byOffset.GetValueOrDefault(OffsetList[0]) ?? srcClips[0];
        object SourceClip(string offset) => byOffset.GetValueOrDefault(offset) ?? fallback;

        // Clip name and animationName, following the source clip's naming (e.g. _hkx_AutoSet_01).
        (string Clip, string Anim) Names(string offset, int number)
        {
            object src = SourceClip(offset);
            var anim = HkbDuplicator.AnimationNameRe.Match(g.Get(src, "animationName") as string ?? "");
            int animWidth = anim.Success ? anim.Groups[2].Value.Length : 6;
            var m = ClipNameRe.Match(g.NameOf(src));
            int width = m.Success ? m.Groups[2].Value.Length : animWidth;
            string suffix = m.Success ? m.Groups[3].Value : "";
            string n = number.ToString(CultureInfo.InvariantCulture);
            return ($"{offset}_{n.PadLeft(width, '0')}{suffix}", $"{offset}_{n.PadLeft(animWidth, '0')}");
        }

        string? OffsetOf(object clip) =>
            HkbDuplicator.AnimationNameRe.Match(g.Get(clip, "animationName") as string ?? "") is { Success: true } m ? m.Groups[1].Value : null;

        int created = 0, extended = 0, complete = 0, skipped = 0;
        var detail = new List<string>();
        var newStates = new List<(string, string)>();

        for (int number = Start; number <= End; number++)
        {
            string name = $"{Prefix}{number}";
            var states = g.FindByName(name, HkbGraph.StateInfoType);
            if (states.Count > 0)
            {
                object state = states[0];
                if (g.Pointer(state, "generator") is not { } cmsg || g.TypeOf(cmsg) != HkbGraph.CmsgType)
                {
                    skipped++;
                    detail.Add($"{name}: skipped, it isn't laid out as StateInfo → CMSG → clips.");
                    continue;
                }
                var have = g.Pointers(cmsg, "generators").Where(x => x != null).Select(x => OffsetOf(x!)).ToHashSet();
                var missing = OffsetList.Where(o => !have.Contains(o)).ToList();
                if (missing.Count == 0) { complete++; continue; }
                var clashes = missing.Select(o => Names(o, number).Clip).Where(n => g.FindByName(n, HkbGraph.ClipType).Count > 0).ToList();
                if (clashes.Count > 0)
                {
                    skipped++;
                    detail.Add($"{name}: skipped, clip(s) already used elsewhere: {string.Join(", ", clashes)}.");
                    continue;
                }
                foreach (string offset in missing)
                {
                    var (clipName, anim) = Names(offset, number);
                    d.AddVariation(new HkbChain(g, [state, cmsg, SourceClip(offset)]), clipName, anim);
                }
                extended++;
                detail.Add($"{name}: added {string.Join(", ", missing)} to the existing state.");
                continue;
            }

            var taken = OffsetList.Select(o => Names(o, number).Clip).Append($"{name}_CMSG").Where(n => g.FindByName(n).Count > 0).ToList();
            if (taken.Count > 0)
            {
                skipped++;
                detail.Add($"{name}: skipped, name(s) already used: {string.Join(", ", taken)}.");
                continue;
            }
            int logStart = d.Log.Count;
            var (firstClip, firstAnim) = Names(OffsetList[0], number);
            var result = d.AddState(new HkbChain(g, [srcState, srcCmsg, SourceClip(OffsetList[0])]), name, firstClip, firstAnim);
            object newCmsg = g.Pointer(result.State, "generator")!;
            foreach (string offset in OffsetList.Skip(1))
            {
                var (clipName, anim) = Names(offset, number);
                d.AddVariation(new HkbChain(g, [result.State, newCmsg, SourceClip(offset)]), clipName, anim);
            }
            created++;
            newStates.Add((name, result.EventName));
            detail.Add($"{name}: new state (stateId {result.StateId}, {(result.EventReused ? "reused event" : "new event")} {result.EventName} #{result.EventIndex}) with {string.Join(", ", OffsetList)}.");
            detail.AddRange(d.Log.Skip(logStart).Where(l => l.Contains("WARNING", StringComparison.Ordinal)).Select(l => "  " + l));
        }

        var log = new List<string>
        {
            $"Batch {Describe()} from {sourceName}:",
            $"  {created} new states, {extended} existing states got missing offsets, {complete} already complete, {skipped} skipped.",
        };
        log.AddRange(detail);
        return new HkbBatchResult(log, newStates, created > 0 || extended > 0);
    }
}

/// <summary>Binds every attack clip's playbackSpeed to the AnimationPlaybackSpeed variable, so HKS can speed attacks up or slow them down.</summary>
public sealed record HkbPlaybackSpeedBinding(string Prefix = "Attack", int Start = 3000, int End = 3109, string Variable = "AnimationPlaybackSpeed", string Member = "playbackSpeed")
{
    /// <summary>Float variable type; 1.0f as its word (0x3F800000).</summary>
    public const long VariableTypeReal = 4, OneAsWord = 1065353216;

    public List<string> Validate()
    {
        var problems = new List<string>();
        if (!Regex.IsMatch(Prefix, "^[A-Za-z_]+$")) problems.Add($"State prefix '{Prefix}' should only use letters and _.");
        if (Start > End) problems.Add($"The range {Start}-{End} is backwards.");
        if (!Regex.IsMatch(Variable, "^[A-Za-z_][A-Za-z0-9_]*$")) problems.Add($"Variable name '{Variable}' should only use letters, numbers and _.");
        return problems;
    }

    public string Describe() => $"{Member} → {Variable} on {Prefix}{Start}-{Prefix}{End}";

    public HkbBatchResult Run(HkbDuplicator d)
    {
        if (Validate() is { Count: > 0 } problems) throw new BehaviorException(string.Join(" ", problems));
        var g = d.Graph;
        var states = new List<object>();
        for (int n = Start; n <= End; n++)
            if (g.FindByName($"{Prefix}{n}", HkbGraph.StateInfoType).FirstOrDefault() is { } s)
                states.Add(s);
        if (states.Count == 0)
            return new HkbBatchResult([$"No {Prefix}{Start}-{End} states in this behavior; nothing to bind."], [], false);

        var log = new List<string> { $"Batch: bind {Describe()}:" };
        var (index, createdVar) = d.EnsureVariable(Variable, VariableTypeReal, 0, 999, OneAsWord);
        if (createdVar) log.Add($"  Added variable {Variable} (#{index}): float, 0-999, starts at 1.0.");
        var (binding, createdSet) = d.BindingSetFor(Member, index);

        var bound = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var already = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var conflicts = new List<string>();
        foreach (object state in states)
            foreach (object clip in d.ClipsUnder(state))
            {
                object? current = g.Pointer(clip, "variableBindingSet");
                if (ReferenceEquals(current, binding)) already.Add(clip);
                else if (current == null) { g.Set(clip, "variableBindingSet", binding); bound.Add(clip); }
                else conflicts.Add($"{g.NameOf(clip)} (uses {g.Describe(current)})");
            }
        if (createdSet) log.Add($"  Added binding set: {Member} → variable #{index}.");
        else if (bound.Count > 0) log.Add("  Using the existing binding set.");
        log.Add($"  {bound.Count} clips bound, {already.Count} already bound, {conflicts.Count} skipped, across {states.Count} states.");
        if (conflicts.Count > 0) log.Add("  WARNING: these clips already have a different binding set and were left alone: " + string.Join(", ", conflicts));
        if (bound.Count > 0) log.Add("  Bound: " + string.Join(", ", bound.Select(g.NameOf).Distinct().OrderBy(n => n, StringComparer.Ordinal)));
        return new HkbBatchResult(log, [], bound.Count > 0 || createdVar || createdSet);
    }
}
