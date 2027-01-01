using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>The Dialog compiler, dialogc (native\build-dialog.ps1), or
/// CalmDialog's of the same name (native\build-calmdialog.ps1), which has
/// our Inform 6 finish its work. It is given the project's sources on its
/// command line, in order.</summary>
internal static partial class DialogCompiler
{
    /// <summary>The picture a blorb has for its cover, when there is one
    /// of this name beside the project.</summary>
    private const string Cover = "cover.png";

    public static BuildResult Compile(DialogProject language, BuildRequest request, CancellationToken cancel)
    {
        var folder = Path.GetDirectoryName(request.Project)!;
        var format = request.Settings.Dialog!;
        List<string> files, options;
        bool library;
        try { (files, options, library) = language.Build(request.Project, File.ReadAllText(request.Project), format, request.Export is null || request.Settings.TestingCommands); }
        catch (JsonException e) { return new BuildResult(null, [new Problem((int)(e.LineNumber ?? 0) + 1, language.Mistake(e), request.Project)]); }
        if (files.Count == 0) return new BuildResult(null, [], $"{language.FileName} names no source that is there.");
        Directory.CreateDirectory(request.Folder);
        var story = request.Export is null ? request.Built : Path.Combine(request.Folder, "output" + request.Settings.Extension);
        File.Delete(story);

        // The last of an option is the one it takes. A cover of the author's
        // choosing goes over ours, and the format and the place it goes to
        // are ours to say, over any of the author's.
        List<string> arguments = format is "zblorb" or "gblorb" && File.Exists(Path.Combine(folder, Cover)) ? ["-c", Cover] : [];
        arguments.AddRange(options);
        arguments.AddRange(["-t", format, "-o", story]);
        if (language == DialogProject.Calm) arguments.AddRange(["--inform", Path.Combine(GameCompiler.InformTools, "inform6.exe")]);
        // From its folder, which is how it names them in what it says.
        arguments.AddRange(files.Select(f => Path.GetRelativePath(folder, f)));
        var (exit, said) = GameCompiler.Run(Path.Combine(language.Tools, "dialogc.exe"), arguments, folder, cancel);
        var problems = Problems(said, folder, library);
        if (exit != 0 || !File.Exists(story))
        {
            var errors = problems.Where(p => !p.Warning).Select(p => p.Problem).ToList();
            return new BuildResult(null, errors, errors.Count > 0 ? null : GameCompiler.Said("The Dialog compiler", exit, said));
        }
        if (request.Export is not null) File.Copy(story, request.Export, overwrite: true);
        if (language == DialogProject.Calm && request is { Export: null, Debug: true }) story = Evaluated(language, request, story, options);
        return new BuildResult(request.Export ?? story, [.. problems.Select(p => p.Problem)]);
    }

    /// <summary>The start of the first line of what
    /// <see cref="Evaluated"/> writes, before the story's ID.</summary>
    internal const string StoryLine = "# ";

    /// <summary>For the debug tools, what CalmDialog's evaluator plays: a
    /// file with its arguments, one to a line, which are the sources
    /// themselves. The story made from them was to find any mistakes, and
    /// has the ID that the game's aliases are kept by.</summary>
    private static string Evaluated(DialogProject language, BuildRequest request, string story, List<string> options)
    {
        List<string> lines = [StoryLine + StoryId.Of(story)];
        // The one option that changes how a game runs.
        for (var i = 0; i < options.Count; i++)
        {
            if (options[i] is "-W" or "--word-seps" && i + 1 < options.Count) lines.AddRange([options[i], options[++i]]);
            else if (options[i].StartsWith("-W", StringComparison.Ordinal) || options[i].StartsWith("--word-seps=", StringComparison.Ordinal)) lines.Add(options[i]);
        }
        lines.AddRange(language.Build(request.Project, File.ReadAllText(request.Project), "dgdebug", debug: true).Files);
        var list = Path.ChangeExtension(story, Interpreters.CalmDialogRun);
        File.WriteAllLines(list, lines);
        return list;
    }

    /// <summary>What dialogc found: "Error: file, line N: text", with the
    /// place left out when it is in none. It goes on about a missing IFID
    /// for some lines more, each told as another error.</summary>
    /// <param name="library">Whether the project has a library. It is
    /// told that there is none, which is no mistake in one without.</param>
    internal static List<(Problem Problem, bool Warning)> Problems(string output, string folder, bool library)
    {
        var problems = new List<(Problem Problem, bool Warning)>();
        foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
        {
            if (ProblemLine().Match(line) is not { Success: true } match) continue;
            var warning = match.Groups["kind"].Value == "Warning";
            var text = match.Groups["text"].Value.Trim();
            if (!library && text.StartsWith("No library ", StringComparison.Ordinal)) continue;
            if (problems.Count > 0 && (text.StartsWith("For example, ", StringComparison.Ordinal) || text.StartsWith("(story ifid)", StringComparison.Ordinal)
                || text.StartsWith("Or get one at ", StringComparison.Ordinal)))
            {
                problems[^1] = (problems[^1].Problem with { Text = $"{problems[^1].Problem.Text}\n{text}" }, problems[^1].Warning);
                continue;
            }
            if (warning) text = $"Warning: {text}";
            int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
            var problem = new Problem(at, text, at is null ? null : GameFiles.Placed(folder, match.Groups["path"].Value));
            if (!problems.Contains((problem, warning))) problems.Add((problem, warning));
        }
        return problems;
    }

    [GeneratedRegex(@"^(?<kind>Error|Warning): (?:(?<path>[^\n]+?\.(?:dg|cd)), line (?<line>\d+): )?(?<text>.*)$")]
    private static partial Regex ProblemLine();
}
