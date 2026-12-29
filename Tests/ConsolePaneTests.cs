using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class ConsolePaneTests
{
    private static (TestApp ui, ConsolePane pane) Open()
    {
        var ui = new TestApp();
        var pane = new ConsolePane(ui.App);
        return (ui, pane);
    }

    [Fact]
    public void EnteringSpeaksTheConsoleOnceAndTheBoxesByRole()
    {
        var (ui, pane) = Open();
        _ = new Button(ui.App, "Clear");
        pane.Input.Focus();
        ui.Expect("console input blank");
        ui.Press("tab");
        ui.Expect("output blank");
        ui.Press("tab");
        ui.Expect("Clear button");
        ui.Press("shift+tab");
        ui.Expect("console output blank");
    }

    [Fact]
    public void EnterSubmitsClearsAndKeepsHistory()
    {
        var (ui, pane) = Open();
        var submitted = new List<string>();
        pane.Submitted += submitted.Add;
        pane.Input.Focus();
        ui.Drain();
        ui.Type("dir");
        ui.Press("enter");
        ui.ExpectNoSpeech();
        Assert.Equal(new[] { "dir" }, submitted);
        Assert.Equal("", pane.Input.Text);
        Assert.Equal(new[] { "dir" }, pane.History);
        Assert.Equal("", pane.Output.Text);
    }

    [Fact]
    public void AppendSpeaksEachLineAndFollowsOnlyFromTheLastLine()
    {
        var (ui, pane) = Open();
        pane.Output.Focus();
        ui.Drain();
        pane.Append("one\ntwo\n");
        ui.Expect("one", "two");
        Assert.Equal("one\ntwo", pane.Output.Text);
        Assert.Equal(pane.Output.Length, pane.Output.CursorPosition);

        // Anywhere on the last line follows, not only its end.
        pane.Output.CursorPosition = 4; // "one\nt|wo"
        ui.Drain();
        pane.Append("three");
        ui.Expect("three");
        Assert.Equal(pane.Output.Length, pane.Output.CursorPosition);

        // An earlier line is a place being read; it is kept.
        pane.Output.CursorPosition = 0;
        ui.Drain();
        pane.Append("four");
        ui.Expect("four");
        Assert.Equal(0, pane.Output.CursorPosition);
        Assert.Equal("one\ntwo\nthree\nfour", pane.Output.Text);
    }

    [Fact]
    public void AppendSeeksToTheEndWhileTheOutputIsNotFocused()
    {
        var (ui, pane) = Open();
        pane.Output.Focus();
        ui.Drain();
        pane.Append("one\ntwo");
        pane.Output.CursorPosition = 0;
        pane.Input.Focus();
        ui.Drain();

        pane.Append("three");
        ui.Expect("three");
        Assert.Equal(pane.Output.Length, pane.Output.CursorPosition);
    }

    [Fact]
    public void SilentAppendStaysInTheTranscript()
    {
        var (ui, pane) = Open();
        pane.Output.Focus();
        ui.Drain();
        pane.Append("> dir", speak: false);
        ui.ExpectNoSpeech();
        Assert.Equal("> dir", pane.Output.Text);
    }

    [Fact]
    public void StripsAnsiAndBlankLinesUnlessToldNotTo()
    {
        var (ui, pane) = Open();
        pane.Append("\x1B[32mgreen\x1B[0m\n\n\x1B]0;title\x07plain\r\n");
        ui.Expect("green", "plain");
        Assert.Equal("green\nplain", pane.Output.Text);

        pane.StripAnsi = false;
        pane.StripBlankLines = false;
        pane.Append("\n\x1B[1mbold");
        ui.Expect("\x1B[1mbold");
        Assert.Equal("green\nplain\n\n\x1B[1mbold", pane.Output.Text);
    }

    [Fact]
    public void TypingInTheOutputLandsInTheInputAndEchoesLikeTyping()
    {
        var (ui, pane) = Open();
        var submitted = new List<string>();
        pane.Submitted += submitted.Add;
        pane.Append("ready", speak: false);
        pane.Output.Focus();
        ui.Drain();
        ui.Type("dirx");
        ui.Expect("d", "i", "r", "x");
        ui.Press("backspace");
        ui.Expect("x");
        Assert.Equal("dir", pane.Input.Text);
        Assert.True(pane.Output.IsFocused);
        ui.Press("enter");
        ui.ExpectNoSpeech();
        Assert.Equal(new[] { "dir" }, submitted);
        Assert.True(pane.Output.IsFocused);

        // Backspace with nothing left is the input's own answer too.
        ui.Press("backspace");
        ui.Expect("Nothing to delete");
        Assert.True(pane.Output.IsFocused);
    }

    [Fact]
    public void UpAndDownRecallEnteredLinesAroundTheDraft()
    {
        var (ui, pane) = Open();
        pane.Input.Focus();
        ui.Drain();
        ui.Type("first");
        ui.Press("enter");
        ui.Type("second");
        ui.Press("enter");
        ui.Type("dra");
        ui.Drain();
        ui.Press("up");
        ui.Expect("second");
        ui.Press("up");
        ui.Expect("first");
        ui.Press("up");
        ui.Expect("Top, first");
        ui.Press("down");
        ui.Expect("second");
        ui.Press("down");
        ui.Expect("dra");
        ui.Press("down");
        ui.Expect("Bottom, dra");
        Assert.Equal("dra", pane.Input.Text);
    }

    [Fact]
    public void BlankLinesAreSubmittedButNotKeptInHistory()
    {
        var (ui, pane) = Open();
        var submitted = new List<string>();
        pane.Submitted += submitted.Add;
        pane.Input.Focus();
        ui.Drain();
        ui.Press("up");
        ui.Expect("Top, blank");
        ui.Press("enter");
        ui.Type("  ");
        ui.Press("enter");
        ui.Type("dir");
        ui.Press("enter");
        ui.Press("enter");
        ui.Drain();
        Assert.Equal(new[] { "", "  ", "dir", "" }, submitted);
        Assert.Equal(new[] { "dir" }, pane.History);
        ui.Press("up");
        ui.Expect("dir");
        ui.Press("up");
        ui.Expect("Top, dir");
        ui.Press("down");
        ui.Expect("blank");
        ui.Press("down");
        ui.Expect("Bottom, blank");
    }

    [Fact]
    public void ControlLettersAreTheEditorsOwnByDefaultAndUnclaimedOnesPassOn()
    {
        var (ui, pane) = Open();
        ui.App.SetClipboard(new MemoryClipboard());
        var raw = new List<InputEvent>();
        pane.RawInput += raw.Add;
        pane.Input.Focus();
        ui.Drain();
        ui.Type("abc");
        pane.Input.SelectAll();
        ui.Drain();
        ui.Press("ctrl+c");
        ui.Expect("Copy");
        ui.Press("end");
        ui.Drain();
        ui.Press("ctrl+v");
        Assert.Equal("abcabc", pane.Input.Text);
        // A combo neither box has a meaning for is not consumed.
        Assert.False(ui.Press("ctrl+q"));
        Assert.Empty(raw);
    }

    [Fact]
    public void InControlModeLettersGoToTheProgramAndShiftedOnesAreTheClipboard()
    {
        var (ui, pane) = Open();
        ui.App.SetClipboard(new MemoryClipboard());
        var raw = new List<InputEvent>();
        pane.RawInput += raw.Add;
        pane.ControlMode = true;
        pane.Input.Focus();
        ui.Drain();
        ui.Type("abc");
        ui.Press("ctrl+c");
        ui.ExpectNoSpeech();
        Assert.Single(raw);
        Assert.Equal(InputKind.Copy, raw[0].Kind);
        Assert.Equal("abc", pane.Input.Text);

        ui.Press("ctrl+q");
        Assert.Equal(2, raw.Count);
        Assert.Equal(KeyCombo.WithCtrl(Key.Char('q')), KeyCombo.FromInput(raw[1]));

        // Ctrl+A went to the program too, so Ctrl+Shift+A is the
        // input's select-all, like the shifted clipboard.
        ui.Press("ctrl+a");
        Assert.Equal(3, raw.Count);
        Assert.Equal(InputKind.SelectAll, raw[2].Kind);
        ui.Press("ctrl+shift+a");
        ui.Expect("abc selected");
        ui.Press("ctrl+shift+c");
        ui.Expect("Copy");
        ui.Press("end");
        ui.Drain();
        ui.Press("ctrl+shift+v");
        Assert.Equal("abcabc", pane.Input.Text);
        Assert.Equal(3, raw.Count);

        // The output keeps its own control letters: Ctrl+C there copies.
        pane.Append("a line");
        ui.Drain();
        ui.Press("tab");
        ui.Drain();
        pane.Output.SelectAll();
        ui.Drain();
        ui.Press("ctrl+c");
        ui.Expect("Copy");
        ui.Press("ctrl+q");
        Assert.Equal(3, raw.Count);
        // Nor does a modified key reach the input from the output:
        // Ctrl+Backspace there is the output's, not a word deleted.
        Assert.Equal("abcabc", pane.Input.Text);
        ui.Press("ctrl+backspace");
        Assert.Equal("abcabc", pane.Input.Text);
        Assert.Equal(3, raw.Count);

        // The same holds in raw mode.
        pane.RawMode = true;
        ui.Press("ctrl+c");
        ui.Expect("Copy");
        ui.Press("ctrl+q");
        Assert.Equal(3, raw.Count);
    }

    [Fact]
    public void KeysTheHostClaimsPassThroughInBothModes()
    {
        var (ui, pane) = Open();
        var raw = new List<InputEvent>();
        pane.RawInput += raw.Add;
        pane.ControlMode = true;
        pane.HostClaims = combo => combo == KeyCombo.WithCtrl(Key.Char('w'));
        pane.Input.Focus();
        ui.Drain();
        Assert.False(ui.Press("ctrl+w"));
        Assert.True(ui.Press("ctrl+q"));
        Assert.Single(raw);

        pane.RawMode = true;
        Assert.False(ui.Press("ctrl+w"));
        Assert.True(ui.Press("ctrl+q"));
        Assert.Equal(2, raw.Count);
    }

    [Fact]
    public void PastingLinesEntersEachAndKeepsTheLastAsTheDraft()
    {
        var (ui, pane) = Open();
        var clipboard = new MemoryClipboard();
        ui.App.SetClipboard(clipboard);
        var entered = new List<string>();
        pane.Submitted += entered.Add;
        pane.Input.Focus();
        ui.Drain();
        ui.Type("say ");
        clipboard.Write("one\r\ntwo\n\nthree");
        ui.Press("ctrl+v");
        ui.Drain();
        Assert.Equal(["say one", "two", ""], entered);
        Assert.Equal("three", pane.Input.Text);
        Assert.Equal(5, pane.Input.CursorPosition);

        clipboard.Write("four\n");
        ui.Press("ctrl+v");
        ui.Drain();
        Assert.Equal(["say one", "two", "", "threefour"], entered);
        Assert.Equal("", pane.Input.Text);

        clipboard.Write("plain");
        ui.Press("ctrl+v");
        ui.Drain();
        Assert.Equal("plain", pane.Input.Text);
        Assert.Equal(4, entered.Count);
    }

    internal sealed class MemoryClipboard : IClipboard
    {
        private string? _text;
        public string? Read() => _text;
        public void Write(string text) => _text = text;
    }

    [Fact]
    public void RawModeHandsEveryKeyOverAndTypesNothing()
    {
        var (ui, pane) = Open();
        var raw = new List<InputEvent>();
        pane.RawInput += raw.Add;
        pane.RawMode = true;
        pane.Input.Focus();
        ui.Drain();
        ui.Type("A");
        ui.Press("enter");
        ui.Press("up");
        ui.Press("ctrl+shift+v");
        ui.ExpectNoSpeech();
        Assert.Equal("", pane.Input.Text);
        Assert.Empty(pane.History);
        Assert.Equal(
            new[] { InputKind.TypeChar, InputKind.Activate, InputKind.MoveUp, InputKind.RawKey },
            raw.Select(r => r.Kind));
        Assert.Equal('A', (char)raw[0].Ch);

        // The output keeps its review keys and hands over typing.
        pane.Append("line one\nline two", speak: false);
        pane.Output.Focus();
        ui.Drain();
        ui.Press("up");
        ui.Expect("line one");
        ui.Type("x");
        ui.ExpectNoSpeech();
        Assert.Equal(5, raw.Count);
        Assert.Equal("", pane.Input.Text);
    }

    [Fact]
    public void RawModeCapturesTheFocusKeys()
    {
        var (ui, pane) = Open();
        _ = new Button(ui.App, "Clear");
        var raw = new List<InputEvent>();
        pane.RawInput += raw.Add;
        pane.RawMode = true;
        pane.Input.Focus();
        ui.Drain();
        ui.Press("tab");
        ui.Press("shift+tab");
        ui.Press("alt+up");
        ui.Press("escape");
        ui.ExpectNoSpeech();
        Assert.True(pane.Input.IsFocused);
        Assert.Equal(
            new[] { InputKind.NavigateNext, InputKind.NavigatePrev, InputKind.TreeUp, InputKind.Dismiss },
            raw.Select(r => r.Kind));
    }
}
