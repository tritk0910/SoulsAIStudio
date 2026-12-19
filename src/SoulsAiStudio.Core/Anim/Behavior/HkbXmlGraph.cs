// Ported from SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/behavior.py: the lxml model and its formatting-preserving save).

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>
/// A behavior graph in hktagfile XML (<c>&lt;hktagfile version="3"&gt;</c>): what behavior converters write, and
/// what Ionian's SDT-HKB-Duplicator edits. Sekiro loads it from the behbnd as is (<c>Behaviors\c9997.xml</c>).
/// An unchanged file saves byte-identical; changed and new lines follow the file's spelling and line endings.
/// </summary>
public sealed class HkbXmlGraph : HkbGraph
{
    private const string NullId = "object0";
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly XDocument _doc;
    private readonly XElement _root;
    private readonly Dictionary<string, string> _typeNames = new();
    private readonly Dictionary<string, XElement> _byId = new();
    private readonly List<object> _objects = new();
    private readonly Dictionary<string, List<XElement>> _fieldsByName = new();
    private int _nextObjectNumber;

    // formatting learned from the source (see LearnFormatting)
    private string? _declaration;
    private Dictionary<string, string> _fixups = new();
    private List<string> _trailing = new();
    private bool _crlf;

    public override string FormatName => "xml";

    public HkbXmlGraph(byte[] source)
    {
        string text = Encoding.UTF8.GetString(source);
        try
        {
            _doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new BehaviorException("The behavior XML can't be read: " + ex.Message);
        }
        _root = _doc.Root ?? throw new BehaviorException("The behavior XML is empty.");
        if (_root.Name.LocalName != "hktagfile")
            throw new BehaviorException($"Not a Havok tagfile XML (root <{_root.Name.LocalName}>).");

        foreach (var t in _root.Elements("type"))
            if (t.Attribute("id")?.Value is { } id)
                _typeNames[id] = t.Element("name")?.Attribute("value")?.Value ?? "?";
        int max = 0;
        foreach (var o in _root.Elements("object"))
        {
            string id = o.Attribute("id")?.Value ?? "";
            _byId[id] = o;
            _objects.Add(o);
            if (id.StartsWith("object", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int n)) max = Math.Max(max, n);
        }
        _nextObjectNumber = max + 1;
        IndexFields(_root);
        LearnFormatting(text);
    }

    public override IReadOnlyList<object> Objects => _objects;

    public override string TypeOf(object obj) =>
        _typeNames.TryGetValue(((XElement)obj).Attribute("typeid")?.Value ?? "", out var n) ? n : "?";

    // ------------------------------------------------------------------ fields

    /// <summary>The element holding a node's fields: an object's &lt;record&gt;, or the record itself.</summary>
    private static XElement? Fields(object node)
    {
        var e = (XElement)node;
        return e.Name.LocalName == "object" ? e.Element("record") : e;
    }

    private static XElement? FieldElement(object node, string name)
    {
        XElement? owner = Fields(node);
        int dot;
        while ((dot = name.IndexOf('.')) >= 0)
        {
            owner = Child(owner, name[..dot])?.Element("record");
            name = name[(dot + 1)..];
        }
        return Child(owner, name);
    }

    private static XElement? Child(XElement? owner, string name)
    {
        if (owner == null) return null;
        foreach (var f in owner.Elements("field"))
            if ((string?)f.Attribute("name") == name)
                return f;
        return null;
    }

    private XElement RequireField(object node, string name) =>
        FieldElement(node, name) ?? throw new BehaviorException($"{Describe(node)} has no '{name}' field.");

    private static XElement? ValueElement(XElement field) => field.Elements().FirstOrDefault();

    public override bool HasField(object node, string field) => FieldElement(node, field) != null;

    public override object? Get(object node, string field)
    {
        var f = FieldElement(node, field);
        if (f == null || ValueElement(f) is not { } el) return null;
        string? v = el.Attribute("value")?.Value;
        switch (el.Name.LocalName)
        {
            case "pointer":
            {
                string id = el.Attribute("id")?.Value ?? NullId;
                return id == NullId ? null : _byId.GetValueOrDefault(id);
            }
            case "integer": return long.Parse(v ?? "0", CultureInfo.InvariantCulture);
            case "bool": return v == "true";
            case "real": return double.Parse(el.Attribute("dec")?.Value ?? "0", CultureInfo.InvariantCulture);
            case "string": return v;
            default: return null;
        }
    }

    public override void Set(object node, string field, object? value)
    {
        var el = ValueElement(RequireField(node, field)) ?? throw new BehaviorException($"{Describe(node)}: '{field}' has no value.");
        switch (el.Name.LocalName)
        {
            case "pointer":
                el.SetAttributeValue("id", value == null ? NullId : IdOf(value));
                break;
            case "real":
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                el.SetAttributeValue("dec", d.ToString("R", CultureInfo.InvariantCulture));
                el.SetAttributeValue("hex", "#" + BitConverter.DoubleToInt64Bits(d).ToString("x", CultureInfo.InvariantCulture));
                break;
            case "bool":
                el.SetAttributeValue("value", Convert.ToBoolean(value) ? "true" : "false");
                break;
            default:
                el.SetAttributeValue("value", Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static string IdOf(object obj) => ((XElement)obj).Attribute("id")?.Value ?? throw new BehaviorException("Not an object.");

    // ------------------------------------------------------------------ arrays

    private XElement ArrayOf(object node, string field) =>
        RequireField(node, field).Element("array") ?? throw new BehaviorException($"{Describe(node)}: '{field}' isn't an array.");

    public override IReadOnlyList<object?> Pointers(object node, string field) =>
        ArrayOf(node, field).Elements("pointer").Select(p => p.Attribute("id")?.Value is { } id && id != NullId ? _byId.GetValueOrDefault(id) : null).ToList<object?>();

    public override void SetPointers(object node, string field, IReadOnlyList<object> targets)
    {
        var array = ArrayOf(node, field);
        var items = array.Elements().ToList();
        if (items.Count == 0)
        {
            foreach (var t in targets) AppendItem(array, NewPointer(t));
        }
        else
        {
            XNode? anchor = items[0].PreviousNode;
            string lead = anchor is XText tx ? tx.Value : "\n";
            // Remove the items and everything between them (indentation, comments).
            XNode? n = items[0];
            while (n != null)
            {
                XNode? next = n.NextNode;
                bool last = n == items[^1];
                n.Remove();
                if (last) break;
                n = next;
            }
            var nodes = new List<object>();
            for (int i = 0; i < targets.Count; i++)
            {
                if (i > 0) nodes.Add(new XText(lead));
                nodes.Add(NewPointer(targets[i]));
            }
            if (anchor != null) anchor.AddAfterSelf(nodes.ToArray());
            else array.AddFirst(nodes.ToArray());
            array.SetAttributeValue("count", array.Elements().Count().ToString(CultureInfo.InvariantCulture));
        }
        foreach (var t in targets) AddParent(t, node);
    }

    private static XElement NewPointer(object target) => new("pointer", new XAttribute("id", IdOf(target)));

    public override int AppendPointer(object node, string field, object target)
    {
        int index = AppendItem(ArrayOf(node, field), NewPointer(target));
        AddParent(target, node);
        return index;
    }

    public override IReadOnlyList<object> Records(object node, string field) => ArrayOf(node, field).Elements().ToList<object>();

    public override object CopyRecord(object record) => new XElement((XElement)record);

    public override int AppendRecord(object node, string field, object record)
    {
        var el = (XElement)record;
        int index = AppendItem(ArrayOf(node, field), el);
        IndexFields(el);
        return index;
    }

    public override IReadOnlyList<string> Strings(object node, string field) =>
        ArrayOf(node, field).Elements().Select(s => s.Attribute("value")?.Value ?? "").ToList();

    public override int AppendString(object node, string field, string value) =>
        AppendItem(ArrayOf(node, field), new XElement("string", new XAttribute("value", value)));

    /// <summary>Appends to an &lt;array&gt;, keeps its count right and matches its indentation.</summary>
    private static int AppendItem(XElement array, XElement element)
    {
        var items = array.Elements().ToList();
        if (items.Count > 0)
        {
            var last = items[^1];
            string indent = last.PreviousNode is XText t ? t.Value : "\n";
            last.AddAfterSelf(new XText(indent), element);
        }
        else if (array.LastNode is XText closing && closing.Value.Contains('\n'))
        {
            // "<array count="0" ...> <!-- ArrayOf ... -->\n        </array>"
            string close = closing.Value[closing.Value.LastIndexOf('\n')..];
            closing.Value += "  ";
            closing.AddAfterSelf(element, new XText(close));
        }
        else
        {
            array.Add(element);
        }
        int count = items.Count + 1;
        array.SetAttributeValue("count", count.ToString(CultureInfo.InvariantCulture));
        return count - 1;
    }

    // ------------------------------------------------------------------ objects

    protected override object CloneObjectCore(object obj)
    {
        var copy = new XElement((XElement)obj);
        string id = $"object{_nextObjectNumber++}";
        copy.SetAttributeValue("id", id);
        var lastObject = _root.Elements().Last();
        lastObject.AddAfterSelf(new XText("\n  "), copy);
        _byId[id] = copy;
        _objects.Add(copy);
        IndexFields(copy);
        return copy;
    }

    protected override IEnumerable<object> PointerTargets(object obj)
    {
        foreach (var p in ((XElement)obj).Descendants("pointer"))
            if (p.Attribute("id")?.Value is { } id && id != NullId && _byId.TryGetValue(id, out var target))
                yield return target;
    }

    protected override bool RetargetPointersCore(object obj, object from, object to)
    {
        string fromId = IdOf(from), toId = IdOf(to);
        bool any = false;
        foreach (var p in ((XElement)obj).Descendants("pointer"))
            if (p.Attribute("id")?.Value == fromId)
            {
                p.SetAttributeValue("id", toId);
                any = true;
            }
        return any;
    }

    private void IndexFields(XElement scope)
    {
        foreach (var f in scope.DescendantsAndSelf("field"))
        {
            string name = (string?)f.Attribute("name") ?? "";
            if (!_fieldsByName.TryGetValue(name, out var list)) _fieldsByName[name] = list = new List<XElement>();
            list.Add(f);
        }
    }

    public override IEnumerable<long> AllInts(string field)
    {
        if (!_fieldsByName.TryGetValue(field, out var list)) yield break;
        foreach (var f in list)
            if (f.Parent != null && ValueElement(f) is { Name.LocalName: "integer" } el &&
                long.TryParse(el.Attribute("value")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v))
                yield return v;
    }

    // ------------------------------------------------------------------ save

    private string[] Serialize()
    {
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.None, Indent = false };
        using (var w = XmlWriter.Create(sb, settings))
            _root.WriteTo(w);
        return sb.ToString().Split('\n');
    }

    /// <summary>
    /// Maps how this writer spells a line back to how the source file spelled it. Converters mix <c>" /&gt;"</c> and
    /// <c>"/&gt;"</c> and use CRLF, which the reader normalizes. Lines are only remembered when the unchanged round trip
    /// lines up, so this can never move content around.
    /// </summary>
    private void LearnFormatting(string source)
    {
        var lines = source.Split('\n').ToList();
        if (lines.Count > 0 && lines[0].TrimStart('﻿').StartsWith("<?xml", StringComparison.Ordinal))
        {
            _declaration = lines[0];
            lines.RemoveAt(0);
        }
        string[] ours = Serialize();
        if (ours.Length <= lines.Count)
            for (int i = 0; i < ours.Length; i++)
                _fixups.TryAdd(ours[i], lines[i]);
        _crlf = lines.Count(l => l.EndsWith('\r')) * 2 > lines.Count;
        _trailing = lines.Skip(ours.Length).ToList();
    }

    public override byte[] ToBytes()
    {
        var output = new List<string>();
        if (_declaration != null) output.Add(_declaration);
        foreach (string line in Serialize())
        {
            if (_fixups.TryGetValue(line, out var theirs)) output.Add(theirs);
            else output.Add(_crlf && !line.EndsWith('\r') ? line + "\r" : line);
        }
        output.AddRange(_trailing);
        return Utf8NoBom.GetBytes(string.Join("\n", output));
    }
}
