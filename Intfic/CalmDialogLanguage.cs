using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>CalmDialog, our fork of Dialog, which has expressions,
/// compound assignment, and numbers below zero, and makes Glulx stories
/// alone. A game is kept as one of Dialog's is, in .cd files that a
/// calmdialog.json lists.</summary>
internal sealed partial class CalmDialogLanguage : DialogLanguage
{
    protected override DialogProject Project => DialogProject.Calm;

    /// <summary>Whether this Intfic has the compiler. It is private, so
    /// one that is published, or built without it, does not.</summary>
    public static bool IsHere { get; } = File.Exists(Path.Combine(DialogProject.Calm.Tools, "dialogc.exe"));

    public override string Name => "CalmDialog";
    public override string Argument => "ide:calmdialog";
    public override string CommandDescription =>
        "Write your own interactive fiction in CalmDialog, which is Dialog with arithmetic: you can write ($X = $Y * 2 + 1), or (now) (score $ += 5). You get a list of your game's files with an editor for each one, and the console beside it plays the game each time you press F5. A new game starts from a template: the standard library, or no library at all.";
    public override Completer Completer { get; } = new DialogCompleter(calm: true);

    // ── Settings ──

    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source) =>
    [
        new(Project.Defaults with { Dialog = "gblorb" }, "Glulx with cover and details, .gblorb"),
        new(Project.Defaults with { Dialog = "ulx" }, "Glulx, .ulx"),
    ];

    public override string FormatDescription =>
        "The kind of file Export creates. A .gblorb also holds your game's details, its pictures, and its cover, which is cover.png in your game's folder, and your source needs a story ifid for it. A .ulx is the game alone. "
        + "Your game is tested in the same one it is exported for.";

    /// <summary>A blorb has to have an IFID, and a few lines to try
    /// something out seldom do.</summary>
    protected override string? FormatFor(string source) => Ifid().IsMatch(source) ? null : "ulx";

    [GeneratedRegex(@"^\(story ifid\)", RegexOptions.Multiline)]
    private static partial Regex Ifid();

    // ── Templates ──
    // The games count the guesses, as the other languages' do, where
    // Dialog would need three lines to add one to a number.

    public override IReadOnlyList<GameTemplate> Templates =>
    [
        new("Standard library", Head(noun: true) + Standard) { Dialog = true },
        new("Standard library, guess the number", Head(noun: true) + LibraryGuess) { Dialog = true, Flat = Head(noun: true) + LibraryGuessFlat },
        new("No library, guess the number", Head(noun: false) + GuessTheNumber) { Flat = Head(noun: false) + GuessTheNumberFlat },
    ];

    private const string LibraryGuess = """
        (current player #player)

        #player
        (* is #in #study)

        #study
        (name *)	Study
        (room *)
        (look *)	Somebody here is thinking of a number between 1 and 100.

        (global variable (secret $))
        (global variable (guesses 0))

        (intro)
        	(random from 1 to 100 into $Secret)
        	(now) (secret $Secret)
        	(banner)
        	(try [look])

        (understand [$Number] as [guess $Number])
        	(number $Number)

        (understand [guess $Number] as [guess $Number])
        	(number $Number)

        (perform [guess $Number])
        	(now) (guesses $ += 1)
        	(secret $Secret)
        	(if) ($Number = $Secret) (then)
        		(guesses $Count)
        		(game over { That's it, in $Count (if) ($Count = 1) (then) guess (else) guesses (endif)! })
        	(elseif) ($Number < $Secret) (then)
        		Higher. (line)
        	(else)
        		Lower. (line)
        	(endif)

        """;

    private const string LibraryGuessFlat = """
        (current player #player)

        #player
        (* is #in #study)

        #study
        (name *)	Study
        (room *)
        (look *)	Somebody here is thinking of a number between 1 and 100.

        (global variable (secret $))
        (global variable (guesses 0))

        (intro) (random from 1 to 100 into $Secret) (now) (secret $Secret) (banner) (try [look])

        (understand [$Number] as [guess $Number]) (number $Number)
        (understand [guess $Number] as [guess $Number]) (number $Number)

        (perform [guess $Number]) (now) (guesses $ += 1) (secret $Secret) (answer $Number for $Secret)

        (answer $Secret for $Secret) (guesses $Count) (game over { That's it, in $Count (if) ($Count = 1) (then) guess (else) guesses (endif)! })
        (answer $Number for $Secret) ($Number < $Secret) Higher. (line)
        (answer $ for $) Lower. (line)

        """;

    private const string GuessTheNumber = """
        (global variable (guesses 0))

        (program entry point)
        	(story title) (line)
        	by (story author) (par)
        	(random from 1 to 100 into $Secret)
        	I'm thinking of a number between 1 and 100. (line)
        	*(repeat forever)
        	(par)
        	Your guess? (space)
        	(get input $Words)
        	(answer $Words for $Secret)

        (answer [$Number] for $Secret)
        	(number $Number) (just)
        	(now) (guesses $ += 1)
        	(if) ($Number < $Secret) (then)
        		Higher. (line)
        		(fail)
        	(elseif) ($Number > $Secret) (then)
        		Lower. (line)
        		(fail)
        	(endif)
        	(guesses $Count)
        	That's it, in $Count (if) ($Count = 1) (then) guess (else) guesses (endif)!

        (answer $ for $)
        	That isn't a number. (line)
        	(fail)

        """;

    private const string GuessTheNumberFlat = """
        (global variable (guesses 0))

        (program entry point) (story title) (line) by (story author) (par) (random from 1 to 100 into $Secret) (introduce) *(repeat forever) (par) Your guess? (space) (get input $Words) (answer $Words for $Secret)

        (introduce) I'm thinking of a number between 1 and 100. (line)

        (answer [$Number] for $Secret) (number $Number) (just) (now) (guesses $ += 1) (compare $Number with $Secret)
        (answer $ for $) That isn't a number. (line) (fail)

        (compare $Number with $Secret) ($Number < $Secret) Higher. (line) (fail)
        (compare $Number with $Secret) ($Number > $Secret) Lower. (line) (fail)
        (compare $Secret with $Secret) (guesses $Count) That's it, in $Count (if) ($Count = 1) (then) guess (else) guesses (endif)!

        """;
}
