// Behavior graph editing ported from SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/behavior.py). See THIRD_PARTY.md.

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>A problem the user can fix (bad input, unsupported structure…). Nothing has been written when it's thrown.</summary>
public sealed class BehaviorException(string message) : Exception(message);

/// <summary>
/// A Havok behavior graph (Sekiro <c>c0000</c> / <c>c9997</c>), the same edits for both forms it comes in: a binary
/// hk2016 tagfile (<see cref="HkbObjectGraph"/>) or the hktagfile XML that behavior converters write and Sekiro also
/// loads (<see cref="HkbXmlGraph"/>).
///
/// <para>Objects (pointer targets: states, generators, binding sets…) and inline records (array items such as
/// transitions, event infos, variable bounds) are opaque handles. Fields use the Havok names (<c>animationName</c>,
/// <c>stateId</c>); a dotted name reaches into a nested record (<c>triggerInterval.enterTime</c>). Values: integers,
/// enums and the userData are <see cref="long"/>, reals <see cref="double"/>, bools, strings, and an object handle (or
/// null) for a pointer.</para>
/// </summary>
public abstract class HkbGraph
{
    public const string StateInfoType = "hkbStateMachine::StateInfo";
    public const string StateMachineType = "hkbStateMachine";
    public const string CmsgType = "CustomManualSelectorGenerator";
    public const string ClipType = "hkbClipGenerator";
    public const string SelectorType = "hkbManualSelectorGenerator";
    public const string BindingSetType = "hkbVariableBindingSet";

    private Dictionary<object, List<object>>? _parents;

    /// <summary>Every object (pointer target) of the graph, in file order; new objects at the end.</summary>
    public abstract IReadOnlyList<object> Objects { get; }

    /// <summary>"xml" or "hkx", for messages.</summary>
    public abstract string FormatName { get; }

    public abstract string TypeOf(object obj);
    public abstract bool HasField(object node, string field);
    public abstract object? Get(object node, string field);
    public abstract void Set(object node, string field, object? value);

    /// <summary>The targets of an array of pointers (null entries kept).</summary>
    public abstract IReadOnlyList<object?> Pointers(object node, string field);
    /// <summary>Replaces an array of pointers with exactly <paramref name="targets"/>.</summary>
    public abstract void SetPointers(object node, string field, IReadOnlyList<object> targets);
    /// <summary>Appends a pointer to an array; returns its index.</summary>
    public abstract int AppendPointer(object node, string field, object target);

    /// <summary>The items of an array of inline records.</summary>
    public abstract IReadOnlyList<object> Records(object node, string field);
    /// <summary>A copy of an inline record, not yet in any array.</summary>
    public abstract object CopyRecord(object record);
    /// <summary>Appends a record from <see cref="CopyRecord"/> to an array; returns its index.</summary>
    public abstract int AppendRecord(object node, string field, object record);

    public abstract IReadOnlyList<string> Strings(object node, string field);
    public abstract int AppendString(object node, string field, string value);

    /// <summary>
    /// A new object copied from <paramref name="obj"/>: nested records are copied, pointers still point at the same
    /// objects (shared). It belongs to the graph (it is written once something points at it).
    /// </summary>
    public object CloneObject(object obj)
    {
        object copy = CloneObjectCore(obj);
        if (_parents != null)
            foreach (object target in PointerTargets(copy))
                AddParent(target, copy);
        return copy;
    }

    protected abstract object CloneObjectCore(object obj);

    /// <summary>Every object a node points at, anywhere inside it (nested records included).</summary>
    protected abstract IEnumerable<object> PointerTargets(object obj);

    /// <summary>Every object a node points at, anywhere inside it (nested records included).</summary>
    public IEnumerable<object> PointersIn(object obj) => PointerTargets(obj);

    /// <summary>Every pointer inside <paramref name="obj"/> (nested records included) that points at <paramref name="from"/> now points at <paramref name="to"/>.</summary>
    public void RetargetPointers(object obj, object from, object to)
    {
        if (RetargetPointersCore(obj, from, to)) AddParent(to, obj);
    }

    protected abstract bool RetargetPointersCore(object obj, object from, object to);

    /// <summary>Every value of an integer field with this name, anywhere in the graph (objects and nested records).</summary>
    public abstract IEnumerable<long> AllInts(string field);

    /// <summary>The file as it should go back into the behbnd.</summary>
    public abstract byte[] ToBytes();

    // ------------------------------------------------------------------ helpers

    public string NameOf(object obj) => HasField(obj, "name") && Get(obj, "name") is string s ? s : "";

    public long Int(object node, string field) => Get(node, field) switch
    {
        long l => l,
        bool b => b ? 1 : 0,
        double d => (long)d,
        var v => throw new BehaviorException($"{Describe(node)}: '{field}' isn't a number ({v ?? "null"}).")
    };

    public object? Pointer(object node, string field) => Get(node, field);

    public IEnumerable<object> ObjectsOfType(string type) => Objects.Where(o => TypeOf(o) == type);

    public List<object> FindByName(string name, string? type = null) =>
        Objects.Where(o => (type == null || TypeOf(o) == type) && NameOf(o) == name).ToList();

    public string Describe(object obj) => NameOf(obj) is { Length: > 0 } n ? n : $"({TypeOf(obj)})";

    /// <summary>Objects pointing at <paramref name="obj"/>.</summary>
    public IReadOnlyList<object> ParentsOf(object obj)
    {
        _parents ??= BuildParents();
        return _parents.TryGetValue(obj, out var list) ? list : (IReadOnlyList<object>)Array.Empty<object>();
    }

    /// <summary>Records that <paramref name="parent"/> now points at <paramref name="target"/>.</summary>
    protected void AddParent(object target, object parent)
    {
        if (_parents == null) return;
        if (!_parents.TryGetValue(target, out var list)) _parents[target] = list = new List<object>();
        if (!list.Contains(parent)) list.Add(parent);
    }

    private Dictionary<object, List<object>> BuildParents()
    {
        var map = new Dictionary<object, List<object>>(ReferenceEqualityComparer.Instance);
        _parents = map;
        foreach (object obj in Objects)
            foreach (object target in PointerTargets(obj))
                AddParent(target, obj);
        return map;
    }

    // ------------------------------------------------------- the string data / graph data

    private object? _stringData, _graphData;

    /// <summary>The hkbBehaviorGraphStringData (event, variable and animation names).</summary>
    public object StringData => _stringData ??= SingleWithField("eventNames");

    /// <summary>The hkbBehaviorGraphData (event infos, variable infos and bounds).</summary>
    public object GraphData => _graphData ??= SingleWithField("eventInfos");

    private object SingleWithField(string field) =>
        Objects.FirstOrDefault(o => HasField(o, field))
        ?? throw new BehaviorException($"This file has no '{field}' list. Is it a behavior file (c0000 / c9997)?");

    public IReadOnlyList<string> AnimationPaths => Strings(StringData, "animationNames");
    public IReadOnlyList<string> EventNames => Strings(StringData, "eventNames");
    public IReadOnlyList<string> VariableNames => Strings(StringData, "variableNames");

    public IEnumerable<string> ClipNames() => ObjectsOfType(ClipType).Select(NameOf).OrderBy(n => n, StringComparer.Ordinal);
}
