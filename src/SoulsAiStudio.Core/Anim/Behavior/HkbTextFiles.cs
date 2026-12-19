// Ported from SDT-HKB-Duplicator by Ionian (Dylan C.), MIT License, (c) 2026 Dylan C.
// https://github.com/Ionian-SR/SDT-HKB-Duplicator (src/id_maps.py, src/hks_parser.py).

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SoulsAiStudio.Core.Anim.Behavior;

/// <summary>
/// <c>action\eventnameid.txt</c> / <c>statenameid.txt</c>: a Shift-JIS comment line, <c>Num = &lt;count&gt;</c>, then one
/// <c>&lt;id&gt; = "&lt;name&gt;"</c> line per entry. Read and written byte for byte (Latin-1 maps every byte to one
/// char), so the Japanese comment and any encoding survive; added names are ASCII.
/// </summary>
public sealed class HkbIdMap
{
    private static readonly Regex EntryRe = new("^\\s*(\\d+)\\s*=\\s*\"(.*)\"\\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex NumRe = new(@"^(Num\s*=\s*)(\d+)(.*)$", RegexOptions.CultureInvariant);

    private readonly string _newline;
    private readonly bool _trailingNewline;
    public List<string> Lines { get; }

    public HkbIdMap(byte[] data)
    {
        string text = Encoding.Latin1.GetString(data);
        _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        _trailingNewline = text.EndsWith('\n') || text.EndsWith('\r');
        Lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (_trailingNewline) Lines.RemoveAt(Lines.Count - 1);
    }

    public IEnumerable<(int Id, string Name)> Entries() =>
        Lines.Select(l => EntryRe.Match(l)).Where(m => m.Success).Select(m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value));

    public bool Contains(string name) => Entries().Any(e => e.Name == name);

    /// <summary>Adds <paramref name="name"/> with the next free id and updates the Num header. Returns the id.</summary>
    public int Append(string name)
    {
        if (name.Any(c => c > 0x7E || c < 0x20 || c == '"')) throw new BehaviorException($"'{name}' can't be written to the id list (ASCII only, no quotes).");
        var entries = Entries().ToList();
        int id = entries.Count == 0 ? 1 : entries.Max(e => e.Id) + 1;
        Lines.Add($"{id.ToString(CultureInfo.InvariantCulture),-4} = \"{name}\"");
        for (int i = 0; i < Lines.Count; i++)
            if (NumRe.Match(Lines[i]) is { Success: true } m)
            {
                Lines[i] = m.Groups[1].Value + (entries.Count + 1).ToString(CultureInfo.InvariantCulture) + m.Groups[3].Value;
                break;
            }
        return id;
    }

    public byte[] ToBytes() => Encoding.Latin1.GetBytes(string.Join(_newline, Lines) + (_trailingNewline ? _newline : ""));
}

/// <summary><c>c0000_cmsg.hks</c>: registers a new player state as a copy of another (constant, g_paramHkbState entry, functions).</summary>
public sealed class HkbHksScript
{
    private static readonly Regex ConstRe = new(@"^(HKB_STATE_\w+)\s*=\s*(-?\d+)[ \t]*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly string[] FunctionKinds = ["onUpdate", "onActivate", "onDeactivate"];

    private readonly bool _bom;
    private readonly string _newline;
    public string Text { get; private set; }

    public HkbHksScript(byte[] data)
    {
        _bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        string text = Encoding.Latin1.GetString(data, _bom ? 3 : 0, data.Length - (_bom ? 3 : 0));
        _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        Text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Compiled HavokScript (the game's own files start with ESC "Lua").</summary>
    public static bool IsBytecode(byte[] data) => data.Length >= 4 && data[0] == 0x1B && data[1] == (byte)'L' && data[2] == (byte)'u' && data[3] == (byte)'a';

    public byte[] ToBytes()
    {
        byte[] body = Encoding.Latin1.GetBytes(Text.Replace("\n", _newline, StringComparison.Ordinal));
        return _bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    /// <summary>GroundAttackCombo5 → HKB_STATE_GROUND_ATTACK_COMBO_5 (FromSoftware's convention).</summary>
    public static string ToHkbState(string stateName)
    {
        string s = Regex.Replace(stateName, "(?<!^)(?=[A-Z])", "_");
        s = Regex.Replace(s, @"(\D)(\d)", "$1_$2");
        return "HKB_STATE_" + s.ToUpperInvariant();
    }

    public Dictionary<string, int> Constants()
    {
        var map = new Dictionary<string, int>();
        foreach (Match m in ConstRe.Matches(Text)) map[m.Groups[1].Value] = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return map;
    }

    /// <summary>(start, index of the closing brace) of <c>g_paramHkbState = { … }</c>.</summary>
    private (int Start, int End) TableSpan()
    {
        var m = Regex.Match(Text, @"^g_paramHkbState\s*=\s*\{", RegexOptions.Multiline);
        if (!m.Success) throw new BehaviorException("Couldn't find the g_paramHkbState table in the HKS file.");
        int depth = 0;
        for (int i = m.Index + m.Length - 1; i < Text.Length; i++)
        {
            if (Text[i] == '{') depth++;
            else if (Text[i] == '}' && --depth == 0) return (m.Index, i);
        }
        throw new BehaviorException("The g_paramHkbState table has unbalanced braces.");
    }

    public string? TableEntry(string constant)
    {
        var (start, end) = TableSpan();
        var m = Regex.Match(Text[start..end], @"\[\s*" + Regex.Escape(constant) + @"\s*\]\s*=\s*\{[^{}]*\}");
        return m.Success ? m.Value : null;
    }

    private string? Function(string stateName, string kind)
    {
        var m = Regex.Match(Text, $@"^function {Regex.Escape(stateName)}_{kind}\(\)\n.*?^end[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline);
        return m.Success ? m.Value : null;
    }

    /// <summary>Registers <paramref name="newState"/> as a copy of <paramref name="sourceState"/>. Returns log lines.</summary>
    public List<string> AddState(string newState, string sourceState)
    {
        string newConst = ToHkbState(newState), sourceConst = ToHkbState(sourceState);
        var constants = Constants();
        if (constants.ContainsKey(newConst)) throw new BehaviorException($"{newConst} already exists in the HKS file.");
        if (constants.Count == 0) throw new BehaviorException("No HKB_STATE_ constants found in the HKS file.");
        var log = new List<string>();

        // 1. Constant, right after the last one.
        int value = constants.Values.Max() + 1;
        var last = ConstRe.Matches(Text)[^1];
        int at = last.Index + last.Length;
        Text = Text[..at] + $"\n{newConst} = {value}" + Text[at..];
        log.Add($"HKS: added {newConst} = {value}.");

        // 2. g_paramHkbState entry, copied from the source state.
        string? entry = TableEntry(sourceConst);
        if (entry == null)
        {
            log.Add($"HKS WARNING: {sourceConst} has no g_paramHkbState entry to copy; add one for {newConst} manually.");
        }
        else
        {
            string newEntry = Regex.Replace(entry, @"^\[\s*" + Regex.Escape(sourceConst) + @"\s*\]", $"[{newConst}]");
            var (start, end) = TableSpan();
            string body = Text[start..end];
            string stripped = body.TrimEnd();
            bool needsComma = !(stripped.EndsWith(',') || stripped.EndsWith('{'));
            int insertAt = start + stripped.Length;
            string addition;
            if (body.Trim().Contains('\n'))
            {
                string lastLine = stripped[(stripped.LastIndexOf('\n') + 1)..];
                string indent = lastLine[..(lastLine.Length - lastLine.TrimStart().Length)];
                addition = (needsComma ? "," : "") + $"\n{indent}{newEntry}";
            }
            else
            {
                addition = (needsComma ? "," : "") + $" {newEntry}";
            }
            Text = Text[..insertAt] + addition + Text[insertAt..];
            log.Add($"HKS: added g_paramHkbState entry {newEntry}.");
        }

        // 3. Functions, copied from the source state (or a blank template).
        var blocks = new List<string>();
        int copied = 0;
        foreach (string kind in FunctionKinds)
        {
            string block;
            if (Function(sourceState, kind) is { } source)
            {
                copied++;
                block = ReplaceFirst(source, $"function {sourceState}_{kind}()", $"function {newState}_{kind}()");
                block = Regex.Replace(block, @"\b" + Regex.Escape(sourceConst) + @"\b", newConst);
            }
            else if (kind == "onUpdate")
            {
                block = $"function {newState}_{kind}()\n    UpdateState({newConst})\n    \nend";
            }
            else
            {
                block = $"function {newState}_{kind}()\n    return\n    \nend";
            }
            blocks.Add(block);
        }
        Text = Text.TrimEnd('\n') + "\n\n" + string.Join("\n\n", blocks) + "\n";
        log.Add(copied == FunctionKinds.Length
            ? $"HKS: added {newState}_onUpdate/onActivate/onDeactivate (copied from {sourceState})."
            : $"HKS: added {newState}_onUpdate/onActivate/onDeactivate.");
        return log;
    }

    private static string ReplaceFirst(string s, string find, string replace)
    {
        int i = s.IndexOf(find, StringComparison.Ordinal);
        return i < 0 ? s : s[..i] + replace + s[(i + find.Length)..];
    }
}
