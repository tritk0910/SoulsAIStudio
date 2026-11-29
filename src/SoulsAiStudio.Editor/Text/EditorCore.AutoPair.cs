namespace SoulsAiStudio.Editor.Text;

// VS Code-style bracket / quote pairing for the single-caret case:
//  - typing ( [ { " ' inserts the closer too (not inside a string or a comment, and only before whitespace, a closer,
//    a comma, a semicolon or the end of the line), or wraps the selection;
//  - typing the closer right before a closer it auto-inserted steps over it;
//  - Backspace between an empty pair removes both.
internal sealed partial class EditorCore
{
    /// <summary>Auto-insert the closing bracket / quote (default on).</summary>
    public bool AutoClosePairs { get; set; } = true;

    // Closers auto-inserted on this line and not typed over yet (only these are stepped over, like VS Code).
    int _pendingCloseLine = -1;
    int _pendingCloseCount;

    static char CloserOf(char open) => open switch
    {
        '(' => ')',
        '[' => ']',
        '{' => '}',
        '"' => '"',
        '\'' => '\'',
        _ => '\0',
    };

    static bool IsCloser(char c) => c is ')' or ']' or '}' or '"' or '\'';

    /// <summary>Handles a typed char as part of a pair. True when it did (the caller types nothing more).</summary>
    bool TryTypePair(char c)
    {
        if (!AutoClosePairs || HasExtras)
            return false;
        var cur = _cursor;
        var line = Buffer.GetLineSpan(cur.Line);

        // Step over a closer we inserted.
        if (!HasSelection && IsCloser(c) && cur.Column < line.Length && line[cur.Column] == c
            && _pendingCloseLine == cur.Line && _pendingCloseCount > 0)
        {
            _pendingCloseCount--;
            var next = new Coordinates(cur.Line, cur.Column + 1);
            _anchor = _cursor = next;
            _preferredColumn = -1;
            ScrollToCursorRequested = true;
            return true;
        }

        char close = CloserOf(c);
        if (close == '\0')
            return false;

        // Wrap a selection: (selected text), the selection stays on the text inside.
        if (HasSelection)
        {
            var s = SelectionStart;
            var e = SelectionEnd;
            string inner = Buffer.GetText(s, e);
            var innerStart = new Coordinates(s.Line, s.Column + 1);
            var innerEnd = e.Line == s.Line ? new Coordinates(e.Line, e.Column + 1) : e;
            bool forward = _cursor >= _anchor;
            return ReplaceRange(s, e, c + inner + close,
                after: forward ? new SelectionState(innerStart, innerEnd) : new SelectionState(innerEnd, innerStart));
        }

        int col = cur.Column;
        if (InStringOrComment(line, col))
            return false;
        char after = col < line.Length ? line[col] : '\0';
        if (!(after == '\0' || char.IsWhiteSpace(after) || after is ')' or ']' or '}' or ',' or ';'))
            return false;
        if (c is '"' or '\'')
        {
            char before = col > 0 ? line[col - 1] : '\0';
            if (before != '\0' && (EditorCore.IsWordChar(before) || before == c))
                return false; // it's / ""…: no pairing next to a word or the same quote
        }

        var inside = new Coordinates(cur.Line, col + 1);
        bool ok = ReplaceRange(cur, cur, new string(new[] { c, close }), isTyping: true, after: new SelectionState(inside, inside));
        if (ok)
        {
            if (_pendingCloseLine != cur.Line)
                _pendingCloseCount = 0;
            _pendingCloseLine = cur.Line;
            _pendingCloseCount++;
        }
        return ok;
    }

    /// <summary>Backspace right between an empty pair (<c>(|)</c>, <c>"|"</c>): removes both. True when it did.</summary>
    bool TryBackspacePair()
    {
        if (!AutoClosePairs || HasExtras || HasSelection)
            return false;
        var cur = _cursor;
        var line = Buffer.GetLineSpan(cur.Line);
        int col = cur.Column;
        if (col == 0 || col >= line.Length)
            return false;
        char open = line[col - 1];
        if (CloserOf(open) is var close && (close == '\0' || line[col] != close))
            return false;
        if (InStringOrComment(line, col - 1))
            return false;
        bool ok = ReplaceRange(new Coordinates(cur.Line, col - 1), new Coordinates(cur.Line, col + 1), "");
        if (ok && _pendingCloseLine == cur.Line && _pendingCloseCount > 0)
            _pendingCloseCount--;
        return ok;
    }

    /// <summary>
    /// Whether <paramref name="col"/> is inside a string or after <c>--</c> on this line (single-line view: a long
    /// string or block comment opened on an earlier line is not seen).
    /// </summary>
    internal static bool InStringOrComment(ReadOnlySpan<char> line, int col)
    {
        char quote = '\0';
        for (int i = 0; i < col && i < line.Length; i++)
        {
            char ch = line[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch == '-' && i + 1 < line.Length && line[i + 1] == '-') return true;
        }
        return quote != '\0';
    }
}
