using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Havok;
using Havok.Files;
using Havok.hk2016;
using IHavokObject = Havok.IHavokObject;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>
/// A behavior graph read from a binary hk2016 tagfile (Sekiro's own <c>Behaviors\c9997.hkx</c> / <c>c0000.hkx</c>)
/// with the vendored Smithbox Havok library. Objects are the generated classes; fields are reached by name
/// (<c>m_</c> + Havok name). Objects deriving <see cref="hkReferencedObject"/> are pointer targets; every other class
/// value is an inline record. Writing keeps the file's own TYPE section, so an unchanged graph writes byte-identical.
/// </summary>
public sealed class HkbObjectGraph : HkbGraph
{
    private readonly HavokDocument _document;
    private readonly List<object> _objects = new();
    private readonly HashSet<object> _known = new(ReferenceEqualityComparer.Instance);
    /// <summary>Every object and inline record, for <see cref="AllInts"/>.</summary>
    private readonly List<object> _nodes = new();

    public override string FormatName => "hkx";

    public HkbObjectGraph(byte[] data)
    {
        try
        {
            _document = HavokFile.Read(data, HavokProfile.SDT);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or InvalidCastException)
        {
            throw new BehaviorException("The behavior .hkx can't be read: " + ex.Message);
        }
        if (_document.Sdk != HavokSdk.Hk2016)
            throw new BehaviorException($"Only Sekiro (hk2016) behavior files are supported; this one is {_document.Source}.");
        Walk(_document.Root);
    }

    public override IReadOnlyList<object> Objects => _objects;

    // ------------------------------------------------------------------ discovery

    /// <summary>Adds an object and everything it reaches, in a stable depth-first order.</summary>
    private void Walk(object root)
    {
        var stack = new Stack<object>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            object obj = stack.Pop();
            if (!_known.Add(obj)) continue;
            _objects.Add(obj);
            var found = new List<object>();
            CollectNodes(obj, found);
            for (int i = found.Count - 1; i >= 0; i--)
                if (!_known.Contains(found[i])) stack.Push(found[i]);
        }
    }

    /// <summary>Registers <paramref name="node"/> and its inline records in <see cref="_nodes"/>; adds the objects it points at to <paramref name="pointers"/>.</summary>
    private void CollectNodes(object node, List<object> pointers)
    {
        _nodes.Add(node);
        foreach (var f in FieldsOf(node.GetType()))
            foreach (object v in Values(f.GetValue(node)))
            {
                if (v is hkReferencedObject) pointers.Add(v);
                else if (IsRecord(v)) CollectNodes(v, pointers);
            }
    }

    private static IEnumerable<object> Values(object? value)
    {
        if (value == null || value is string) yield break;
        if (value is IList list)
        {
            foreach (object? item in list)
                if (item != null) yield return item;
            yield break;
        }
        yield return value;
    }

    private static bool IsRecord(object v) => v is IHavokObject && v is not hkReferencedObject;

    protected override IEnumerable<object> PointerTargets(object obj)
    {
        var list = new List<object>();
        Targets(obj, list);
        return list;
    }

    private static void Targets(object node, List<object> list)
    {
        foreach (var f in FieldsOf(node.GetType()))
            foreach (object v in Values(f.GetValue(node)))
            {
                if (v is hkReferencedObject) list.Add(v);
                else if (IsRecord(v)) Targets(v, list);
            }
    }

    protected override bool RetargetPointersCore(object obj, object from, object to)
    {
        bool any = false;
        foreach (var f in FieldsOf(obj.GetType()))
        {
            object? v = f.GetValue(obj);
            if (ReferenceEquals(v, from)) { f.SetValue(obj, to); any = true; }
            else if (v is IList list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (ReferenceEquals(list[i], from)) { list[i] = to; any = true; }
                    else if (list[i] is { } item && IsRecord(item)) any |= RetargetPointersCore(item, from, to);
                }
            }
            else if (v != null && IsRecord(v)) any |= RetargetPointersCore(v, from, to);
        }
        return any;
    }

    // ------------------------------------------------------------------ types and fields

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldCache = new();
    private static readonly ConcurrentDictionary<Type, string> TypeNameCache = new();

    private static FieldInfo[] FieldsOf(Type t) => FieldCache.GetOrAdd(t, static type =>
        type.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => f.Name.StartsWith("m_", StringComparison.Ordinal)).ToArray());

    public override string TypeOf(object obj) => TypeNameCache.GetOrAdd(obj.GetType(), static t =>
    {
        string name = t.Name;
        for (Type? d = t.DeclaringType; d != null; d = d.DeclaringType) name = d.Name + "::" + name;
        return name;
    });

    private static FieldInfo? FieldOf(object node, string name) =>
        FieldsOf(node.GetType()).FirstOrDefault(f => f.Name.Length == name.Length + 2 && f.Name.EndsWith(name, StringComparison.Ordinal));

    /// <summary>The node owning the last part of a dotted name, and that part.</summary>
    private (object Owner, FieldInfo Field)? Resolve(object node, string name)
    {
        object owner = node;
        int dot;
        while ((dot = name.IndexOf('.')) >= 0)
        {
            if (FieldOf(owner, name[..dot])?.GetValue(owner) is not { } inner) return null;
            owner = inner;
            name = name[(dot + 1)..];
        }
        return FieldOf(owner, name) is { } f ? (owner, f) : null;
    }

    private (object Owner, FieldInfo Field) Require(object node, string name) =>
        Resolve(node, name) ?? throw new BehaviorException($"{Describe(node)} has no '{name}' field.");

    public override bool HasField(object node, string field) => Resolve(node, field) != null;

    public override object? Get(object node, string field)
    {
        if (Resolve(node, field) is not var (owner, f)) return null;
        object? v = f.GetValue(owner);
        return v switch
        {
            null => null,
            string s => s,
            bool b => b,
            float x => (double)x,
            double x => x,
            Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture),
            ulong u => unchecked((long)u),
            sbyte or byte or short or ushort or int or uint or long => Convert.ToInt64(v, CultureInfo.InvariantCulture),
            hkReferencedObject => v,
            _ => null,
        };
    }

    public override void Set(object node, string field, object? value)
    {
        var (owner, f) = Require(node, field);
        f.SetValue(owner, ConvertTo(value, f.FieldType, field));
        if (value is hkReferencedObject target && !ReferenceEquals(owner, target)) AddParent(target, node);
    }

    private static object? ConvertTo(object? value, Type type, string field)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        if (value == null) return null;
        if (t.IsInstanceOfType(value)) return value;
        if (t.IsEnum) return Enum.ToObject(t, System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (t == typeof(ulong)) return unchecked((ulong)System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (t.IsPrimitive || t == typeof(string)) return System.Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
        throw new BehaviorException($"Can't set '{field}' ({t.Name}) to a {value.GetType().Name}.");
    }

    // ------------------------------------------------------------------ arrays

    private IList ListOf(object node, string field)
    {
        var (owner, f) = Require(node, field);
        return f.GetValue(owner) as IList ?? throw new BehaviorException($"{Describe(node)}: '{field}' isn't an array.");
    }

    public override IReadOnlyList<object?> Pointers(object node, string field) => ListOf(node, field).Cast<object?>().ToList();

    public override void SetPointers(object node, string field, IReadOnlyList<object> targets)
    {
        var list = ListOf(node, field);
        list.Clear();
        foreach (var t in targets)
        {
            list.Add(t);
            AddParent(t, node);
        }
    }

    public override int AppendPointer(object node, string field, object target)
    {
        int index = ListOf(node, field).Add(target);
        AddParent(target, node);
        return index;
    }

    public override IReadOnlyList<object> Records(object node, string field) => ListOf(node, field).Cast<object>().ToList();

    public override object CopyRecord(object record) => DeepCopy(record);

    public override int AppendRecord(object node, string field, object record)
    {
        int index = ListOf(node, field).Add(record);
        var pointers = new List<object>();
        CollectNodes(record, pointers);
        foreach (var p in pointers) AddParent(p, node);
        return index;
    }

    public override IReadOnlyList<string> Strings(object node, string field) => ListOf(node, field).Cast<string?>().Select(s => s ?? "").ToList();

    public override int AppendString(object node, string field, string value) => ListOf(node, field).Add(value);

    // ------------------------------------------------------------------ objects

    protected override object CloneObjectCore(object obj)
    {
        object copy = DeepCopy(obj);
        _known.Add(copy);
        _objects.Add(copy);
        CollectNodes(copy, new List<object>());
        return copy;
    }

    /// <summary>A copy whose inline records and lists are new; pointers are shared.</summary>
    private static object DeepCopy(object src)
    {
        object dst = Activator.CreateInstance(src.GetType())
                     ?? throw new BehaviorException($"Can't copy a {src.GetType().Name}.");
        foreach (var f in FieldsOf(src.GetType()))
            f.SetValue(dst, CopyValue(f.GetValue(src)));
        return dst;
    }

    private static object? CopyValue(object? v)
    {
        switch (v)
        {
            case null: return null;
            case string or hkReferencedObject: return v;
            case Array a:
            {
                var copy = (Array)a.Clone();
                for (int i = 0; i < copy.Length; i++) copy.SetValue(CopyValue(copy.GetValue(i)), i);
                return copy;
            }
            case IList list:
            {
                var copy = (IList)(Activator.CreateInstance(list.GetType()) ?? throw new BehaviorException("Can't copy a list."));
                foreach (object? item in list) copy.Add(CopyValue(item));
                return copy;
            }
            case IHavokObject: return DeepCopy(v);
            default: return v; // value types (numbers, enums, vectors)
        }
    }

    public override IEnumerable<long> AllInts(string field)
    {
        string name = "m_" + field;
        foreach (object node in _nodes)
            foreach (var f in FieldsOf(node.GetType()))
                if (f.Name == name && f.GetValue(node) is { } v && v is not string && v is not IList && v is not IHavokObject && v is not float && v is not double)
                    yield return v is ulong u ? unchecked((long)u) : System.Convert.ToInt64(v, CultureInfo.InvariantCulture);
    }

    public override byte[] ToBytes() => HavokFile.Write(_document);
}
