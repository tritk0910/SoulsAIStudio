// The request flow follows SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/project.py: _validate, _register_names, _build).

using System.Globalization;
using System.Text.RegularExpressions;

namespace SoulsAiStudio.Core.Anim.Behavior;

public enum HkbEditMode
{
    /// <summary>A clip in the same CMSG (another aXXX offset of the same animation).</summary>
    Variation,
    /// <summary>A new CMSG + clip next to the existing ones in a selector.</summary>
    Branch,
    /// <summary>A copy of the whole state with its own W_ event and wildcard transition.</summary>
    NewState,
}

/// <param name="SourceClip">ClipGenerator name to copy (a000_003000_hkx_AutoSet_00, a050_300040).</param>
/// <param name="NewName">Branch name (Branch) or state name (NewState).</param>
/// <param name="ChainIndex">Which use of the clip, when several states use it.</param>
public sealed record HkbRequest(HkbEditMode Mode, string SourceClip, string NewClip, string AnimationName, string? NewName = null, bool EditHks = true, int ChainIndex = 0);

/// <summary>The files a behavior edit reads (null when the character / game has none).</summary>
public sealed record BehaviorInputs(byte[] Behbnd, byte[]? EventIds = null, byte[]? StateIds = null, byte[]? Hks = null);

/// <summary>New file contents (null = unchanged) and the log. Nothing is written by <see cref="BehaviorEdit"/>.</summary>
public sealed record BehaviorEditResult(List<string> Log, byte[]? Behbnd, byte[]? Behavior, byte[]? EventIds, byte[]? StateIds, byte[]? Hks)
{
    public bool Changed => Behbnd != null || EventIds != null || StateIds != null || Hks != null;
}

/// <summary>Runs an edit on fresh in-memory copies of the files and returns what to write (all of it, or nothing on error).</summary>
public static class BehaviorEdit
{
    private static readonly Regex NameRe = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    public static List<string> Validate(HkbRequest req)
    {
        var problems = new List<string>();
        foreach (var (label, value) in new[] { ("New clip name", req.NewClip), ("Animation name", req.AnimationName) })
        {
            if (string.IsNullOrEmpty(value)) problems.Add($"{label} is empty.");
            else if (!NameRe.IsMatch(value)) problems.Add($"{label} '{value}' should only use letters, numbers and _.");
        }
        if (req.Mode is HkbEditMode.Branch or HkbEditMode.NewState)
        {
            string label = req.Mode == HkbEditMode.Branch ? "Branch name" : "State name";
            if (string.IsNullOrEmpty(req.NewName)) problems.Add($"{label} is empty.");
            else if (!NameRe.IsMatch(req.NewName)) problems.Add($"{label} '{req.NewName}' should only use letters, numbers and _.");
        }
        return problems;
    }

    public static BehaviorEditResult Run(BehaviorInputs inputs, HkbRequest req)
    {
        if (Validate(req) is { Count: > 0 } problems) throw new BehaviorException(string.Join("\n", problems));
        return Run(inputs, (d, binder) =>
        {
            var chains = d.FindChains(req.SourceClip);
            if (req.ChainIndex < 0 || req.ChainIndex >= chains.Count) throw new BehaviorException("Pick which state the clip should be copied from.");
            var chain = chains[req.ChainIndex];
            d.Log.Add($"Source: {chain.Describe()}");
            switch (req.Mode)
            {
                case HkbEditMode.Variation:
                    d.AddVariation(chain, req.NewClip, req.AnimationName);
                    return [];
                case HkbEditMode.Branch:
                    d.AddBranch(chain, req.NewName!, req.NewClip, req.AnimationName);
                    return [];
                default:
                    var s = d.AddState(chain, req.NewName!, req.NewClip, req.AnimationName);
                    return [new NewStateInfo(s.StateName, s.EventName, s.SourceStateName, req.EditHks)];
            }
        });
    }

    public static BehaviorEditResult Run(BehaviorInputs inputs, HkbAttackRange spec) => RunBatch(inputs, d => spec.Run(d));

    public static BehaviorEditResult Run(BehaviorInputs inputs, HkbPlaybackSpeedBinding spec) => RunBatch(inputs, d => spec.Run(d));

    private static BehaviorEditResult RunBatch(BehaviorInputs inputs, Func<HkbDuplicator, HkbBatchResult> job)
    {
        bool changed = false;
        var result = Run(inputs, (d, _) =>
        {
            var r = job(d);
            d.Log.AddRange(r.Log);
            changed = r.Changed;
            return r.NewStates.Select(s => new NewStateInfo(s.State, s.Event, null, false)).ToList();
        });
        return changed ? result : result with { Behbnd = null, Behavior = null, EventIds = null, StateIds = null, Hks = null };
    }

    public sealed record NewStateInfo(string State, string Event, string? SourceState, bool EditHks);

    /// <summary>Loads the graph, runs <paramref name="edit"/> (which returns the new states), registers their names and builds every output.</summary>
    public static BehaviorEditResult Run(BehaviorInputs inputs, Func<HkbDuplicator, BehaviorBinder, List<NewStateInfo>> edit)
    {
        var binder = BehaviorBinder.Read(inputs.Behbnd);
        var graph = binder.LoadGraph();
        var d = new HkbDuplicator(graph);
        d.Log.Add($"Behavior: {binder.EntryName.Replace('/', '\\').Split('\\')[^1]} ({graph.FormatName}, {binder.CompressionName}).");
        var states = edit(d, binder);
        var log = d.Log;

        byte[]? eventIds = null, stateIds = null, hks = null;
        if (states.Count > 0)
        {
            eventIds = Register(inputs.EventIds, "eventnameid.txt", states.Select(s => s.Event), log);
            stateIds = Register(inputs.StateIds, "statenameid.txt", states.Select(s => s.State), log);
            if (binder.IsPlayer)
            {
                var forHks = states.Where(s => s.EditHks && s.SourceState != null).ToList();
                if (forHks.Count > 0 && inputs.Hks == null)
                    log.Add("WARNING: c0000_cmsg.hks wasn't found, so it wasn't updated: add the new state to it yourself.");
                else if (forHks.Count > 0 && HkbHksScript.IsBytecode(inputs.Hks!))
                    log.Add("WARNING: c0000_cmsg.hks is compiled (the game's own file), so it wasn't updated: put a decompiled, plain-text copy in your mod's action\\script folder, then add the state again or edit it yourself.");
                else if (forHks.Count > 0)
                {
                    var script = new HkbHksScript(inputs.Hks!);
                    foreach (var s in forHks) log.AddRange(script.AddState(s.State, s.SourceState!));
                    hks = script.ToBytes();
                }
                else if (states.Any(s => s.SourceState != null))
                    log.Add("HKS file not changed (update HKS was off).");
            }
        }

        byte[] behavior = graph.ToBytes();
        byte[]? behbnd = behavior.AsSpan().SequenceEqual(binder.EntryBytes) ? null : binder.WithBehavior(behavior);
        return new BehaviorEditResult(log, behbnd, behbnd != null ? behavior : null, eventIds, stateIds, hks);
    }

    /// <summary>Adds names missing from an id list; null when nothing was added.</summary>
    private static byte[]? Register(byte[]? file, string label, IEnumerable<string> names, List<string> log)
    {
        if (file == null)
        {
            log.Add($"WARNING: {label} wasn't found (game or mod action folder), so the new names weren't added to it.");
            return null;
        }
        var map = new HkbIdMap(file);
        var added = new List<string>();
        var present = new List<string>();
        foreach (string name in names.Distinct())
        {
            if (map.Contains(name)) present.Add(name);
            else added.Add($"{map.Append(name).ToString(CultureInfo.InvariantCulture)} = \"{name}\"");
        }
        if (present.Count > 0) log.Add($"{label} already has {(present.Count <= 3 ? string.Join(", ", present) : $"{present.Count} of them")}.");
        if (added.Count == 0) return null;
        log.Add($"{label}: added {string.Join(", ", added)}.");
        return map.ToBytes();
    }
}
