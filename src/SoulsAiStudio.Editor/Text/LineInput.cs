namespace SoulsAiStudio.Editor.Text;

/// <summary>
/// Single-line text field model used by the find / go-to bars. Fed from <c>IKeyInput</c> like the text
/// area (no native ImGui.InputText), fixed capacity, no allocation while typing.
/// Selection is the range between an anchor and the cursor (mouse drag, Shift+arrows, double-click, Ctrl+A).
/// </summary>
internal sealed class LineInput
{
    readonly char[] _chars;
    int _length;
    int _cursor;
    int _anchor;

    public LineInput(int capacity = 256, bool digitsOnly = false)
    {
        _chars = new char[capacity];
        DigitsOnly = digitsOnly;
    }

    public bool DigitsOnly { get; }
    public ReadOnlySpan<char> Text => _chars.AsSpan(0, _length);
    public int Cursor => _cursor;
    public int Capacity => _chars.Length;

    public bool HasSelection => _anchor != _cursor;
    public int SelectionStart => Math.Min(_anchor, _cursor);
    public int SelectionEnd => Math.Max(_anchor, _cursor);
    public ReadOnlySpan<char> SelectedText => _chars.AsSpan(SelectionStart, SelectionEnd - SelectionStart);

    /// <summary>The whole (non-empty) text is selected.</summary>
    public bool AllSelected => _length > 0 && SelectionStart == 0 && SelectionEnd == _length;

    /// <summary>Incremented whenever <see cref="Text"/> changes.</summary>
    public int Version { get; private set; }

    public void Clear()
    {
        if (_length != 0)
            Version++;
        _length = _cursor = _anchor = 0;
    }

    /// <summary>Replaces the content (truncated to capacity / first line), cursor at end, all selected.</summary>
    public void SetText(ReadOnlySpan<char> text)
    {
        int nl = text.IndexOfAny('\r', '\n');
        if (nl >= 0)
            text = text[..nl];
        text = text[..Math.Min(text.Length, _chars.Length)];
        if (!text.SequenceEqual(Text))
            Version++;
        text.CopyTo(_chars);
        _length = _cursor = text.Length;
        _anchor = 0;
    }

    public void SelectAll()
    {
        _anchor = 0;
        _cursor = _length;
    }

    bool DeleteSelectionIfAny()
    {
        if (!HasSelection)
            return false;
        int s = SelectionStart, e = SelectionEnd;
        Array.Copy(_chars, e, _chars, s, _length - e);
        _length -= e - s;
        _cursor = _anchor = s;
        Version++;
        return true;
    }

    /// <summary>Types one char (control chars and, for digit fields, non-digits are ignored).</summary>
    public bool Insert(char c)
    {
        if (c < 32 || c == 127 || (DigitsOnly && (c < '0' || c > '9')))
            return false;
        DeleteSelectionIfAny();
        if (_length >= _chars.Length)
            return false;
        Array.Copy(_chars, _cursor, _chars, _cursor + 1, _length - _cursor);
        _chars[_cursor++] = c;
        _anchor = _cursor;
        _length++;
        Version++;
        return true;
    }

    public void Insert(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c == '\r' || c == '\n')
                break;
            Insert(c);
        }
    }

    public void Backspace()
    {
        if (DeleteSelectionIfAny() || _cursor == 0)
            return;
        Array.Copy(_chars, _cursor, _chars, _cursor - 1, _length - _cursor);
        _cursor--;
        _anchor = _cursor;
        _length--;
        Version++;
    }

    public void Delete()
    {
        if (DeleteSelectionIfAny() || _cursor >= _length)
            return;
        Array.Copy(_chars, _cursor + 1, _chars, _cursor, _length - _cursor - 1);
        _length--;
        Version++;
    }

    /// <summary>Removes the selection and returns it (empty when nothing is selected).</summary>
    public string Cut()
    {
        string s = new(SelectedText);
        DeleteSelectionIfAny();
        return s;
    }

    public void MoveLeft(bool extend = false)
    {
        if (HasSelection && !extend)
            SetCursor(SelectionStart);
        else
            SetCursor(_cursor - 1, extend);
    }

    public void MoveRight(bool extend = false)
    {
        if (HasSelection && !extend)
            SetCursor(SelectionEnd);
        else
            SetCursor(_cursor + 1, extend);
    }

    public void Home(bool extend = false) => SetCursor(0, extend);

    public void End(bool extend = false) => SetCursor(_length, extend);

    /// <summary>Moves the cursor; with <paramref name="extend"/> the anchor stays, so the range is selected.</summary>
    public void SetCursor(int index, bool extend = false)
    {
        _cursor = Math.Clamp(index, 0, _length);
        if (!extend)
            _anchor = _cursor;
    }

    /// <summary>Selects the word (letters, digits, '_') around <paramref name="index"/> (double-click).</summary>
    public void SelectWord(int index)
    {
        index = Math.Clamp(index, 0, _length);
        static bool W(char c) => char.IsLetterOrDigit(c) || c == '_';
        int s = index, e = index;
        if ((s >= _length || !W(_chars[s])) && s > 0 && W(_chars[s - 1]))
            s = e = index - 1;
        if (s < _length && W(_chars[s]))
        {
            while (s > 0 && W(_chars[s - 1])) s--;
            while (e < _length && W(_chars[e])) e++;
        }
        _anchor = s;
        _cursor = e;
    }

    /// <summary>Parses the digits as a positive int (0 if empty/overflow).</summary>
    public int ParseInt()
    {
        int v = 0;
        foreach (var c in Text)
        {
            if (c < '0' || c > '9')
                continue;
            if (v > 100_000_000)
                return 0;
            v = v * 10 + (c - '0');
        }
        return v;
    }
}
