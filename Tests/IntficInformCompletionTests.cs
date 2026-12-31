using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Completion in Inform 7, from the index of a real build.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficInformCompletionTests
{
    private const string Cave = """
        "Cave" by Viv Test

        A lamp is a kind of device. A lamp has a number called oil.

        The Hall is a room. "A grand hall." The brass lamp is a lamp in the Hall. The iron door is a door. It is north of the Hall and south of the Kitchen.

        Polishing is an action applying to one thing. Understand "polish [something]" as polishing.

        The glory is a number that varies.

        To dim (L - a lamp): decrease the oil of L by 1.


        """;

    private static readonly Completer Inform = new Inform7Language().Completer;
    private static readonly Lazy<GameIndex> Index = new(() =>
    {
        using var sandbox = new IndexSandbox();
        return Build(sandbox);
    });

    private static GameIndex Build(IndexSandbox sandbox)
    {
        var project = sandbox.Path("Cave.inform");
        InformProject.Write(project, Cave.ReplaceLineEndings("\n"));
        var build = Path.Combine(project, "Build");
        var result = new GameCompiler(sandbox.Path("data")).Build(new BuildRequest(project, new GameSettings(), build), CancellationToken.None);
        Assert.Equal((null, 0), (result.Failure, result.Problems.Count));
        return GameIndex.Load(BuildRequest.IndexIn(build))!;
    }

    private static CompletionRequest Request(string marked) =>
        new([new("story.ni", null, Cave.ReplaceLineEndings("\n") + marked.Replace("|", ""))], 0, Cave.ReplaceLineEndings("\n").Length + marked.IndexOf('|'), null, null, Index.Value);

    /// <summary>What is offered unasked at the "|", as it is said, the
    /// first few.</summary>
    private static string Offered(string marked)
    {
        var request = Request(marked);
        var text = request.Files[0].Text;
        var (start, end) = Inform.Target(text, request.Cursor);
        var typed = text[start..end];
        if (end != request.Cursor || !Inform.Worth(typed)) return "";
        return string.Join("; ", Inform.Offer(request).Where(i => Inform.Matches(i, typed)).OrderBy(i => Inform.Distance(i, typed)).Take(2).Select(i => i.Value));
    }

    /// <summary>The name put in at the "|", with what is then selected
    /// between angle brackets.</summary>
    private static string Put(string marked, string name)
    {
        var item = Assert.Single(Inform.Complete(Request(marked)), i => i.Name == name);
        var at = marked.IndexOf('|');
        var line = marked.Remove(at, 1);
        var put = Inform.Insert(item, line, Inform.Target(line, at).Start, at);
        var text = line[..put.From] + put.Text + line[put.To..];
        return text.Insert(put.SelectTo, ">").Insert(put.SelectFrom, "<");
    }

    [Theory]
    [InlineData("The rug is in the bra|", "brass lamp, lamp")]
    [InlineData("The rug is in the brass l|", "brass lamp, lamp")]
    [InlineData("The brass lamp is swi|", "switchable, property; switched off, adjective")]
    [InlineData("Instead of poli|", "polishing (something), action")]
    [InlineData("After jumping, now the glo|", "glory, variable, number")]
    [InlineData("After jumping, dec|", "decide no, phrase; decide on (value), phrase")]
    [InlineData("After jumping: di|", "")]
    [InlineData("After jumping: dim|", "")]
    [InlineData("After jumping: try waiting; stop th|", "stop the action, phrase; stop the game abruptly, phrase")]
    [InlineData("After jumping: try wai|", "waiting, action; waiting for a glk event, activity")]
    [InlineData("Ins|", "inside, direction")]
    [InlineData("After jumping, say \"[oil in wor|", "(number) in words, text substitution; (time) in words, text substitution")]
    // Nothing where it is prose, or another language.
    [InlineData("After jumping, say \"The bra|", "")]
    [InlineData("[The bra|", "")]
    [InlineData("Chapter 1 - The bra|", "")]
    [InlineData("Include (- [ bra|", "")]
    // Phrases are for rules, and those that do something for the start of a line.
    [InlineData("The rug is here. Dec|", "")]
    [InlineData("After jumping, now the incr|", "")]
    // The commonest words ask for nothing.
    [InlineData("The rug is on the|", "")]
    public void NamesAreOfferedWhereTheyCanBe(string marked, string said) => Assert.Equal(said, Offered(marked));

    [Theory]
    [InlineData("in the bra|", "brass lamp", "in the brass lamp<>")]
    [InlineData("in the Brass l|", "brass lamp", "in the Brass lamp<>")]
    [InlineData("in the |", "brass lamp", "in the brass lamp<>")]
    [InlineData("in the xyz|", "brass lamp", "in the brass lamp<>")]
    [InlineData("Instead of pol|", "polishing (something)", "Instead of polishing <(something)>")]
    [InlineData("After jumping: di|", "dim (lamp)", "After jumping: dim <(lamp)>")]
    [InlineData("After jumping: inc|", "increase (a stored value) by (value)", "After jumping: increase <(a stored value)> by (value)")]
    [InlineData("After jumping: increase the oil of the lamp b|", "increase (a stored value) by (value)", "After jumping: increase the oil of the lamp by <(value)>")]
    [InlineData("After jumping: if T is in up|", "if (text) is in upper case", "After jumping: if T is in upper case:<>")]
    [InlineData("After jumping, say \"[oil in wor|", "(number) in words", "After jumping, say \"[oil in words]<>")]
    [InlineData("After jumping, say \"[oil in wor|]\"", "(number) in words", "After jumping, say \"[oil in words<>]\"")]
    [InlineData("After jumping, say \"[|", "(number) in words", "After jumping, say \"[<(number)> in words]")]
    public void ANameGoesInAfterWhatIsTypedOfIt(string marked, string name, string put) => Assert.Equal(put, Put(marked, name));

    [Fact]
    public void ANameIsExplained()
    {
        string? At(string marked) => Inform.Explain(Request(marked));
        Assert.Equal("oil, property", At("After jumping: now the o|il of the brass lamp is 3."));
        Assert.StartsWith("brass lamp, lamp", At("After jumping: now the oil of the brass l|amp is 3."));
        Assert.StartsWith("now (a condition), phrase\nThis phrase makes the condition become true. Examples:\nnow the score is 100;\n", At("After jumping: n|ow the oil of the brass lamp is 3."));
        Assert.EndsWith("\nWriting with Inform, section 8.11, Now...", At("After jumping: n|ow the oil of the brass lamp is 3."));
        // A word that is nothing itself is in the phrase around it.
        Assert.StartsWith("now (a condition), phrase\n", At("After jumping: now the oil of the brass lamp i|s 3."));
        Assert.StartsWith("(number) in words, text substitution\n", At("After jumping: say \"There are [3 in w|ords] left.\"."));
        Assert.Null(At("After jumping: say \"There are o|il\"."));
        Assert.Null(At("After jumping: say \"There are 3\". |"));
    }

    private sealed class Story : IStoryProcess
    {
        public bool TryRead(out StoryEvent? item) { item = null; return false; }
        public void Send(string json) { }
        public void Dispose() { }
    }

    [Fact]
    public void ItIsOfferedAsItIsTyped()
    {
        using var sandbox = new IndexSandbox();
        Build(sandbox);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => new Story()));
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = true;
        ui.Spawn("Intfic", sandbox.Path("Cave.inform"));
        var source = (SourceBox)ui.Shell.Active!.App.FocusedWidget!;
        ui.Press("ctrl+end");
        ui.Press("ctrl+shift+space"); ui.Expect("Lock");
        ui.Type("Instead of po"); ui.Spoken();
        ui.Type("l"); ui.Expect("l", "polishing (something)");
        ui.Press("tab"); ui.Expect("polishing (something)");
        ui.Type("the br"); ui.Spoken();
        ui.Type("a"); ui.Expect("a", "ss lamp");
        ui.Press("tab"); ui.Expect("brass lamp");
        ui.Type(": incr"); ui.Press("tab"); ui.Spoken();
        ui.Type("the glory");
        Assert.EndsWith("Instead of polishing the brass lamp: increase the glory by (value)", source.Text);
    }

    [Fact]
    public void TheListHasThePhrasesOfThePlace()
    {
        using var sandbox = new IndexSandbox();
        Build(sandbox);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => new Story()));
        ui.Spawn("Intfic", sandbox.Path("Cave.inform"));
        var source = (SourceBox)ui.Shell.Active!.App.FocusedWidget!;
        ui.Press("ctrl+end");
        ui.Type("After jumping: decrea"); ui.Spoken();
        ui.Press("shift+space"); ui.Expect("list decrease (a stored value) by (value), phrase 1 of 21 filter decrea");
        ui.Press("f1"); ui.Expect("edit read only multi line decrease (a stored value) by (value), phrase");
        ui.Press("down"); ui.Expect("This phrase decreases the variable, table entry, list entry, or property by the given amount, which must be of a compatible kind. Example:");
        ui.Press("escape"); ui.Press("enter");
        Assert.EndsWith("After jumping: decrease (a stored value) by (value)", source.Text);
        Assert.Equal("(a stored value)", source.SelectedText);
    }
}
