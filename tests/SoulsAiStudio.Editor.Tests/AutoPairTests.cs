using SoulsAiStudio.Editor.Input;
using SoulsAiStudio.Editor.Text;

namespace SoulsAiStudio.Editor.Tests;

public class AutoPairTests
{
    static (LuaCodeEditor E, FakeKeys K) Setup(string text = "")
    {
        var e = new LuaCodeEditor { Clipboard = new MemoryClipboard() };
        e.Text = text;
        return (e, new FakeKeys());
    }

    static void Type(LuaCodeEditor e, FakeKeys k, string s) => e.ProcessKeys(k.Frame(s), editorFocused: true, textFocused: true, pageLines: 20);
    static void Key(LuaCodeEditor e, FakeKeys k, EditorKey key) => e.ProcessKeys(k.Frame(keys: key), editorFocused: true, textFocused: true, pageLines: 20);

    [Fact]
    public void OpenParen_InsertsTheCloser_AndTypingItStepsOver()
    {
        var (e, k) = Setup();
        Type(e, k, "f(");
        Assert.Equal("f()", e.Text);
        Assert.Equal((0, 2), e.Cursor);
        Type(e, k, "a, b");
        Type(e, k, ")");
        Assert.Equal("f(a, b)", e.Text);
        Assert.Equal((0, 7), e.Cursor);
    }

    [Fact]
    public void NestedBrackets_AndQuotes()
    {
        var (e, k) = Setup();
        Type(e, k, "t = {f(\"x");
        Assert.Equal("t = {f(\"x\")}", e.Text);
        Type(e, k, "\")}");
        Assert.Equal("t = {f(\"x\")}", e.Text);
        Assert.Equal((0, 12), e.Cursor);
    }

    [Fact]
    public void BackspaceInsideEmptyPair_RemovesBoth()
    {
        var (e, k) = Setup();
        Type(e, k, "g(");
        Key(e, k, EditorKey.Backspace);
        Assert.Equal("g", e.Text);
    }

    [Fact]
    public void NoPairBeforeAWord_InAStringOrAComment_OrAfterAWordForQuotes()
    {
        var (e, k) = Setup("abc");
        e.SelectRange(0, 0, 0);
        Type(e, k, "(");
        Assert.Equal("(abc", e.Text);

        (e, k) = Setup("-- note ");
        e.SelectRange(0, 8, 8);
        Type(e, k, "(");
        Assert.Equal("-- note (", e.Text);

        (e, k) = Setup("s = \"a ");
        e.SelectRange(0, 7, 7);
        Type(e, k, "(");
        Assert.Equal("s = \"a (", e.Text);

        (e, k) = Setup("it");
        e.SelectRange(0, 2, 2);
        Type(e, k, "'");
        Assert.Equal("it'", e.Text);
    }

    [Fact]
    public void Selection_IsWrapped_AndUndoIsOneStep()
    {
        var (e, k) = Setup("x = a + b");
        e.SelectRange(0, 4, 9);
        Type(e, k, "(");
        Assert.Equal("x = (a + b)", e.Text);
        e.Undo();
        Assert.Equal("x = a + b", e.Text);
    }

    [Fact]
    public void TypedCloser_NotAutoInserted_IsTyped()
    {
        var (e, k) = Setup("f(x)");
        e.SelectRange(0, 3, 3); // before the existing ')', which the user typed earlier
        Type(e, k, ")");
        Assert.Equal("f(x))", e.Text);
    }
}
