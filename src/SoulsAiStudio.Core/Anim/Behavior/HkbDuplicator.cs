// Ported from SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/behavior.py: Chain and the three duplicate operations).

using System.Text.RegularExpressions;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>Objects on the path from a StateInfo down to a clip, top to bottom.</summary>
public sealed class HkbChain(HkbGraph graph, IReadOnlyList<object> nodes)
{
    public IReadOnlyList<object> Nodes { get; } = nodes;
    public object StateInfo => Nodes[0];
    public object Clip => Nodes[^1];

    /// <summary>The CMSG directly above the clip, or null.</summary>
    public object? Cmsg => Nodes.Count >= 2 && graph.TypeOf(Nodes[^2]) == HkbGraph.CmsgType ? Nodes[^2] : null;

    /// <summary>The selector directly above the CMSG (where a new branch goes, e.g. HangMoveB next to HangMoveL/R), or null.</summary>
    public object? BranchSelector => Cmsg != null && Nodes.Count >= 3 && graph.TypeOf(Nodes[^3]) == HkbGraph.SelectorType ? Nodes[^3] : null;

    public string Describe(bool types = false) =>
        string.Join(" → ", Nodes.Select(n => types ? $"{(graph.NameOf(n) is { Length: > 0 } s ? s : "(unnamed)")} [{graph.TypeOf(n)}]" : graph.Describe(n)));
}

/// <summary>What <see cref="HkbDuplicator.AddState"/> made.</summary>
public sealed record HkbNewState(object State, string StateName, long StateId, string EventName, int EventIndex, bool EventReused, string SourceStateName);

/// <summary>
/// The duplicate operations of SDT-HKB-Duplicator on an <see cref="HkbGraph"/>: add a variation (a clip in the same
/// CMSG), add a branch (a CMSG + clip next to the existing ones in a selector), create a new state (a copy of the whole
/// StateInfo → … → clip path with its own <c>W_&lt;name&gt;</c> event and wildcard transition). Each appends lines to
/// <see cref="Log"/>. An operation that throws <see cref="BehaviorException"/> may have changed the graph: callers
/// work on a fresh graph and throw it away (nothing is written).
/// </summary>
public sealed class HkbDuplicator(HkbGraph graph)
{
    /// <summary>Containers whose children are alternatives (only one plays at a time): a copied state keeps only the copied branch.</summary>
    private static readonly HashSet<string> SelectorTypes = [HkbGraph.SelectorType, HkbGraph.CmsgType];

    public static readonly Regex AnimationNameRe = new(@"^(a\d+)_(\d+)$", RegexOptions.CultureInvariant);

    public HkbGraph Graph { get; } = graph;
    public List<string> Log { get; } = new();

    // ------------------------------------------------------------------ analysis

    /// <summary>All StateInfo → … → clip paths for a clip (a clip shared by several CMSGs gives several).</summary>
    public List<HkbChain> FindChains(string clipName)
    {
        var clips = Graph.FindByName(clipName, HkbGraph.ClipType);
        if (clips.Count == 0) throw new BehaviorException($"No ClipGenerator named '{clipName}' in this behavior.");
        var chains = new List<HkbChain>();
        var path = new List<object> { clips[0] };

        void Walk(object node)
        {
            if (Graph.TypeOf(node) == HkbGraph.StateInfoType)
            {
                chains.Add(new HkbChain(Graph, Enumerable.Reverse(path).ToList()));
                return;
            }
            foreach (object parent in Graph.ParentsOf(node))
            {
                if (path.Contains(parent)) continue;
                path.Add(parent);
                Walk(parent);
                path.RemoveAt(path.Count - 1);
            }
        }

        Walk(clips[0]);
        if (chains.Count == 0) throw new BehaviorException($"'{clipName}' isn't inside any state, so it can't be duplicated.");
        return chains;
    }

    /// <summary>The clips whose animationName is <paramref name="animationName"/> (a000_003000).</summary>
    public List<object> ClipsPlaying(string animationName) =>
        Graph.ObjectsOfType(HkbGraph.ClipType).Where(c => Graph.Get(c, "animationName") as string == animationName).ToList();

    public object StateMachineOf(object stateInfo)
    {
        foreach (object parent in Graph.ParentsOf(stateInfo))
            if (Graph.TypeOf(parent) == HkbGraph.StateMachineType && Graph.Pointers(parent, "states").Contains(stateInfo))
                return parent;
        throw new BehaviorException($"Couldn't find the state machine that owns state '{Graph.NameOf(stateInfo)}'.");
    }

    private long MaxInt(params string[] fields)
    {
        long best = -1;
        foreach (string f in fields)
            foreach (long v in Graph.AllInts(f))
                best = Math.Max(best, v);
        return best;
    }

    /// <summary>Every clip a state plays (not descending into nested state machines).</summary>
    public List<object> ClipsUnder(object stateInfo)
    {
        var found = new List<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>();
        if (Graph.Pointer(stateInfo, "generator") is { } g) stack.Push(g);
        while (stack.Count > 0)
        {
            object node = stack.Pop();
            if (!seen.Add(node)) continue;
            string type = Graph.TypeOf(node);
            if (type == HkbGraph.ClipType) found.Add(node);
            else if (type != HkbGraph.StateMachineType)
                foreach (object child in Graph.PointersIn(node))
                    stack.Push(child);
        }
        return found;
    }

    // ------------------------------------------------------------------ shared steps

    public static int? AnimNumber(string? animationName) =>
        AnimationNameRe.Match(animationName ?? "") is { Success: true } m ? int.Parse(m.Groups[2].Value) : null;

    /// <summary>
    /// Adds the .hkx path for <paramref name="animationName"/> and returns its index. The path is built from the source
    /// clip's own path, so the character folder (c0000, c9997…) is right. An already-listed path is reused.
    /// </summary>
    private (int Index, string Path, bool Added) RegisterAnimation(object sourceClip, string animationName)
    {
        var m = AnimationNameRe.Match(animationName);
        if (!m.Success) throw new BehaviorException($"Animation name '{animationName}' should look like a000_013810 (aXXX_number).");
        var paths = Graph.AnimationPaths;
        int sourceIndex = (int)Graph.Int(sourceClip, "animationInternalId");
        if (sourceIndex < 0 || sourceIndex >= paths.Count)
            throw new BehaviorException($"{Graph.NameOf(sourceClip)} has animationInternalId {sourceIndex}, outside the animation list ({paths.Count}).");
        string sourcePath = paths[sourceIndex];
        int cut = sourcePath.LastIndexOf("\\hkx\\", StringComparison.Ordinal);
        if (cut < 0) throw new BehaviorException($"Unexpected animation path format: {sourcePath}");
        string newPath = $"{sourcePath[..cut]}\\hkx\\{m.Groups[1].Value}\\{animationName}.hkx";
        int existing = IndexOf(paths, newPath);
        if (existing >= 0) return (existing, newPath, false);
        return (Graph.AppendString(Graph.StringData, "animationNames", newPath), newPath, true);
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == value) return i;
        return -1;
    }

    private object MakeClip(object sourceClip, string clipName, string animationName)
    {
        if (Graph.FindByName(clipName, HkbGraph.ClipType).Count > 0)
            throw new BehaviorException($"A ClipGenerator named '{clipName}' already exists.");
        var (index, path, added) = RegisterAnimation(sourceClip, animationName);
        object clip = Graph.CloneObject(sourceClip);
        Graph.Set(clip, "name", clipName);
        Graph.Set(clip, "animationName", animationName);
        Graph.Set(clip, "animationInternalId", (long)index);
        Log.Add(added ? $"Added animation path {path} (animationInternalId {index})." : $"Reused existing animation path {path} (animationInternalId {index}).");
        return clip;
    }

    private object NewCmsg(object sourceCmsg, object sourceClip, object newClip, string cmsgName, long userData)
    {
        if (Graph.FindByName(cmsgName).Count > 0) throw new BehaviorException($"An object named '{cmsgName}' already exists.");
        object cmsg = Graph.CloneObject(sourceCmsg);
        Graph.Set(cmsg, "name", cmsgName);
        Graph.Set(cmsg, "userData", userData);
        Graph.SetPointers(cmsg, "generators", [newClip]);
        // animId normally matches the clip's animation number; anything else is kept as is.
        int? sourceNumber = AnimNumber(Graph.Get(sourceClip, "animationName") as string);
        if (sourceNumber != null && Graph.Get(cmsg, "animId") is long animId && animId == sourceNumber
            && AnimNumber(Graph.Get(newClip, "animationName") as string) is int newNumber)
            Graph.Set(cmsg, "animId", (long)newNumber);
        return cmsg;
    }

    // ------------------------------------------------------------------ operations

    /// <summary>Mode 1: a clip in the source clip's own CMSG (another aXXX offset of the same animation).</summary>
    public object AddVariation(HkbChain chain, string clipName, string animationName)
    {
        object cmsg = chain.Cmsg ?? throw new BehaviorException("The source clip isn't directly inside a CMSG, so it can't get a variation.");
        foreach (object? sibling in Graph.Pointers(cmsg, "generators"))
            if (sibling != null && Graph.Get(sibling, "animationName") as string == animationName)
                throw new BehaviorException($"{Graph.NameOf(cmsg)} already plays {animationName}. Variations need a different aXXX offset (e.g. a000 → a106).");
        object clip = MakeClip(chain.Clip, clipName, animationName);
        Graph.AppendPointer(cmsg, "generators", clip);
        Log.Add($"Added clip {clipName} to {Graph.NameOf(cmsg)}.");
        return clip;
    }

    /// <summary>Mode 2: a new CMSG + clip next to the existing ones in a selector. Returns the branch's index in the selector.</summary>
    public int AddBranch(HkbChain chain, string branchName, string clipName, string animationName)
    {
        object selector = chain.BranchSelector ?? throw new BehaviorException("There's no selector above this clip's CMSG, so a new branch can't be added.");
        string cmsgName = $"{branchName}_CMSG";
        if (Graph.FindByName(cmsgName).Count > 0) throw new BehaviorException($"An object named '{cmsgName}' already exists.");
        object clip = MakeClip(chain.Clip, clipName, animationName);
        // CMSGs of the same state share its userData.
        long userData = Graph.Int(chain.Cmsg!, "userData");
        object cmsg = NewCmsg(chain.Cmsg!, chain.Clip, clip, cmsgName, userData);
        int index = Graph.AppendPointer(selector, "generators", cmsg);
        Log.Add($"Added {cmsgName} with clip {clipName} to {Graph.NameOf(selector)} as generator index {index}. Your HKS has to set the selector's variable to {index} to play it.");
        return index;
    }

    /// <summary>
    /// Mode 3: copies the whole path into a new state. Selectors on the path keep only the copied branch; other
    /// containers keep their other children (shared with the original). Binding sets, transition effects and other
    /// referenced objects are shared. Adds the <c>W_&lt;state&gt;</c> event (or reuses one no transition fires yet) and
    /// a wildcard transition copied from the source state's.
    /// </summary>
    public HkbNewState AddState(HkbChain chain, string stateName, string clipName, string animationName)
    {
        object oldState = chain.StateInfo;
        string oldStateName = Graph.NameOf(oldState);
        string eventName = $"W_{stateName}";
        if (Graph.FindByName(stateName, HkbGraph.StateInfoType).Count > 0)
            throw new BehaviorException($"A state named '{stateName}' already exists. Use a variation or a branch to add to it instead.");

        // An event can already be registered without a state behind it (common for NPC attacks): reuse it when no
        // transition fires it yet.
        var events = Graph.EventNames;
        int reused = IndexOf(events, eventName);
        if (reused >= 0 && Graph.AllInts("eventId").Contains(reused))
            throw new BehaviorException($"The event '{eventName}' already exists and is used by a transition.");
        object stateMachine = StateMachineOf(oldState);

        string Renamed(object node)
        {
            string name = Graph.NameOf(node);
            if (oldStateName.Length > 0 && name.Contains(oldStateName, StringComparison.Ordinal))
            {
                int at = name.IndexOf(oldStateName, StringComparison.Ordinal);
                return name[..at] + stateName + name[(at + oldStateName.Length)..];
            }
            return $"{stateName} {name}".Trim();
        }

        for (int i = 1; i < chain.Nodes.Count - 1; i++)
            if (Graph.HasField(chain.Nodes[i], "name") && Graph.FindByName(Renamed(chain.Nodes[i])).Count > 0)
                throw new BehaviorException($"An object named '{Renamed(chain.Nodes[i])}' already exists.");

        object clip = MakeClip(chain.Clip, clipName, animationName);
        long newUserData = MaxInt("userData") + 1;
        long newStateId = -1;

        // Copy bottom-up so each copy can point at the copy below it.
        object belowOld = chain.Clip, belowNew = clip;
        var created = new List<string> { clipName };
        for (int i = chain.Nodes.Count - 2; i >= 0; i--)
        {
            object node = chain.Nodes[i];
            object copy;
            if (node == chain.Cmsg)
            {
                copy = NewCmsg(node, chain.Clip, clip, Renamed(node), newUserData);
            }
            else
            {
                copy = Graph.CloneObject(node);
                if (node == oldState) Graph.Set(copy, "name", stateName);
                else if (Graph.HasField(copy, "name")) Graph.Set(copy, "name", Renamed(node));
                if (SelectorTypes.Contains(Graph.TypeOf(node)) && Graph.HasField(copy, "generators"))
                {
                    Graph.SetPointers(copy, "generators", [belowNew]);
                    if (Graph.HasField(copy, "selectedGeneratorIndex")) Graph.Set(copy, "selectedGeneratorIndex", 0L);
                }
                else
                {
                    Graph.RetargetPointers(copy, belowOld, belowNew);
                }
                if (node == oldState)
                {
                    newStateId = MaxInt("stateId", "toStateId") + 1;
                    Graph.Set(copy, "stateId", newStateId);
                }
            }
            created.Add(Graph.Describe(copy));
            belowOld = node;
            belowNew = copy;
        }
        object newState = belowNew;
        Graph.AppendPointer(stateMachine, "states", newState);

        int eventIndex;
        if (reused >= 0)
        {
            eventIndex = reused;
        }
        else
        {
            eventIndex = Graph.AppendString(Graph.StringData, "eventNames", eventName);
            var infos = Graph.Records(Graph.GraphData, "eventInfos");
            if (infos.Count == 0) throw new BehaviorException("This behavior has no event infos to copy.");
            object info = Graph.CopyRecord(infos[^1]);
            Graph.Set(info, "flags", 0L);
            int infoIndex = Graph.AppendRecord(Graph.GraphData, "eventInfos", info);
            if (infoIndex != eventIndex)
                throw new BehaviorException($"eventNames ({eventIndex}) and eventInfos ({infoIndex}) are out of sync in this behavior.");
        }

        Log.Add($"Created state {stateName} (stateId {newStateId}) in {Graph.NameOf(stateMachine)}.");
        foreach (string name in Enumerable.Reverse(created)) Log.Add($"  new object: {name}");
        Log.Add(reused >= 0 ? $"Reused existing event {eventName} (index {eventIndex}), which had no state yet." : $"Added event {eventName} (index {eventIndex}).");
        Log.Add(AddWildcardTransition(stateMachine, oldState, eventIndex, newStateId));
        return new HkbNewState(newState, stateName, newStateId, eventName, eventIndex, reused >= 0, oldStateName);
    }

    /// <summary>Lets <paramref name="eventIndex"/> jump to the new state from anywhere in the state machine.</summary>
    private string AddWildcardTransition(object stateMachine, object oldState, int eventIndex, long newStateId)
    {
        if (Graph.Pointer(stateMachine, "wildcardTransitions") is not { } wildcard)
            return $"WARNING: {Graph.NameOf(stateMachine)} has no wildcard transitions, so nothing fires the new state yet. Add a transition to it manually.";
        var records = Graph.Records(wildcard, "transitions");
        long oldStateId = Graph.Int(oldState, "stateId");
        object? source = records.FirstOrDefault(r => Graph.Int(r, "toStateId") == oldStateId);
        object record;
        string note;
        if (source != null)
        {
            record = Graph.CopyRecord(source);
            note = $"copied from {Graph.NameOf(oldState)}'s transition";
        }
        else
        {
            if (records.Count == 0) return "WARNING: the wildcard transition list is empty; add a transition manually.";
            // The standard record the original tool generated, with the most used transition effect.
            object? effect = records.Select(r => Graph.Pointer(r, "transition")).GroupBy(e => e).OrderByDescending(g => g.Count()).First().Key;
            record = Graph.CopyRecord(records[0]);
            foreach (string interval in new[] { "triggerInterval", "initiateInterval" })
            {
                Graph.Set(record, interval + ".enterEventId", -1L);
                Graph.Set(record, interval + ".exitEventId", -1L);
                Graph.Set(record, interval + ".enterTime", 0.0);
                Graph.Set(record, interval + ".exitTime", 0.0);
            }
            Graph.Set(record, "transition", effect);
            Graph.Set(record, "condition", null);
            Graph.Set(record, "fromNestedStateId", 0L);
            Graph.Set(record, "toNestedStateId", 0L);
            Graph.Set(record, "priority", 0L);
            Graph.Set(record, "flags", 3584L);
            note = "standard settings; the source state had no wildcard transition";
        }
        Graph.Set(record, "eventId", (long)eventIndex);
        Graph.Set(record, "toStateId", newStateId);
        Graph.AppendRecord(wildcard, "transitions", record);
        return $"Added wildcard transition: event {eventIndex} → stateId {newStateId} ({note}).";
    }

    // ------------------------------------------------------------------ variables / bindings

    /// <summary>Index of behavior variable <paramref name="name"/>, adding it (name, info, bounds, initial value) if missing.</summary>
    public (int Index, bool Created) EnsureVariable(string name, long type, long minimum, long maximum, long initialWord)
    {
        var names = Graph.VariableNames;
        var infos = Graph.Records(Graph.GraphData, "variableInfos");
        int existing = IndexOf(names, name);
        if (existing >= 0)
        {
            long existingType = Graph.Int(infos[existing], "type");
            if (existingType != type) throw new BehaviorException($"Variable '{name}' already exists but has type {existingType}, not {type}.");
            return (existing, false);
        }
        object valueSet = Graph.Pointer(Graph.GraphData, "variableInitialValues") ?? throw new BehaviorException("This behavior has no variable initial values.");
        var bounds = Graph.Records(Graph.GraphData, "variableBounds");
        var words = Graph.Records(valueSet, "wordVariableValues");
        if (names.Count != infos.Count || names.Count != bounds.Count || names.Count != words.Count || infos.Count == 0)
            throw new BehaviorException("The variable lists in this behavior are out of sync; add the variable manually.");

        object info = Graph.CopyRecord(infos[^1]);
        Graph.Set(info, "role.role", 0L);
        Graph.Set(info, "role.flags", 0L);
        Graph.Set(info, "type", type);
        object bound = Graph.CopyRecord(bounds[^1]);
        Graph.Set(bound, "min.value", minimum);
        Graph.Set(bound, "max.value", maximum);
        object word = Graph.CopyRecord(words[^1]);
        Graph.Set(word, "value", initialWord);
        int a = Graph.AppendString(Graph.StringData, "variableNames", name);
        int b = Graph.AppendRecord(Graph.GraphData, "variableInfos", info);
        int c = Graph.AppendRecord(Graph.GraphData, "variableBounds", bound);
        int d = Graph.AppendRecord(valueSet, "wordVariableValues", word);
        if (a != b || a != c || a != d) throw new BehaviorException("The variable lists went out of sync.");
        return (a, true);
    }

    /// <summary>A binding set that binds only <paramref name="memberPath"/> to the variable, reusing a matching one.</summary>
    public (object Set, bool Created) BindingSetFor(string memberPath, int variableIndex)
    {
        var sets = Graph.ObjectsOfType(HkbGraph.BindingSetType).ToList();
        foreach (object set in sets)
        {
            var records = Graph.Records(set, "bindings");
            if (records.Count == 1 && Graph.Get(records[0], "memberPath") as string == memberPath
                && Graph.Get(records[0], "variableIndex") is long vi && vi == variableIndex
                && Graph.Get(records[0], "bitIndex") is long bi && bi == -1
                && Graph.Get(records[0], "bindingType") is long bt && bt == 0)
                return (set, false);
        }
        object template = sets.FirstOrDefault(s => Graph.Records(s, "bindings").Count == 1)
                          ?? throw new BehaviorException("No variable binding set in this behavior to use as a template.");
        object copy = Graph.CloneObject(template);
        object binding = Graph.Records(copy, "bindings")[0];
        Graph.Set(binding, "memberPath", memberPath);
        Graph.Set(binding, "variableIndex", (long)variableIndex);
        Graph.Set(binding, "bitIndex", -1L);
        Graph.Set(binding, "bindingType", 0L);
        if (Graph.HasField(copy, "indexOfBindingToEnable")) Graph.Set(copy, "indexOfBindingToEnable", -1L);
        return (copy, true);
    }
}
