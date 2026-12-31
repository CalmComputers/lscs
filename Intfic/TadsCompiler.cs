using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>The TADS 3 compiler, Michael Roberts' t3make, with its
/// library (native\build-t3make.ps1). It is given the makefile's options
/// on its command line rather than the makefile, so that what it makes
/// goes to our builds folder and not among the author's files.</summary>
internal static partial class TadsCompiler
{
    /// <summary>The TADS release in native\t3make, and the adv3Lite in
    /// native\tadslib. Compiled files are kept apart by them, since they
    /// outlast an update of Intfic.</summary>
    private const string Version = "3.1.3-2.2.3.3";

    private static string Home => Path.Combine(GameCompiler.Beside, "t3make");

    /// <summary>Libraries that do not come with TADS: adv3Lite
    /// (native\get-adv3lite.ps1).</summary>
    private static string Libraries => Path.Combine(GameCompiler.Beside, "tadslib");

    /// <summary>Where the sources of the libraries are, for completion.</summary>
    internal static string LibraryFolder => Path.Combine(Home, "lib");
    internal static string UserLibraryFolder => Libraries;
    internal static string IncludeFolder => Path.Combine(Home, "include");

    /// <summary>Where else a makefile's libraries and sources may be. One
    /// for adv3Lite may name it with its folder, or as Eric Eve's own
    /// games do, "-lib adv3Lite" and "-source fueled", from inside it.</summary>
    internal static List<string> LibraryFolders(TadsProject.Parts parts)
    {
        List<string> folders = [LibraryFolder, UserLibraryFolder];
        if (parts.Modules.Any(m => m.Library && Path.GetFileName(m.Name).StartsWith("adv3Lite", StringComparison.OrdinalIgnoreCase)))
            folders.AddRange(Adv3LiteFolders);
        return folders;
    }

    /// <summary>Whether a file is in one of the libraries that come with
    /// Intfic, which nobody is to change.</summary>
    internal static bool IsOurs(string path) =>
        path.StartsWith(Home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Libraries + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string[] Adv3LiteFolders => [Path.Combine(Libraries, "adv3Lite"), Path.Combine(Libraries, "adv3Lite", "extensions")];

    /// <summary>What the game's start-up code writes when the compiler
    /// runs it: its title and the rest, from versionInfo.</summary>
    private const string GameInfo = "GameInfo.txt";

    /// <summary>The compiler takes its folders from here. The last is
    /// what it reads a source in that does not name a character set.</summary>
    private static Dictionary<string, string> Environment => new()
    {
        ["T3_INCDIR"] = Path.Combine(Home, "include"), ["T3_LIBDIR"] = Path.Combine(Home, "lib"),
        ["T3_RESDIR"] = Home, ["T3_USERLIBDIR"] = Libraries, ["LC_CTYPE"] = "utf-8",
    };

    public static BuildResult Compile(BuildRequest request, CancellationToken cancel)
    {
        var folder = Path.GetDirectoryName(request.Project)!;
        var parts = TadsProject.Read(TadsProject.ReadFile(request.Project));
        var objects = Path.Combine(request.Folder, $"{Version}-{(request.Export is null ? "debug" : "release")}");
        Directory.CreateDirectory(objects);
        var story = request.Export is null ? request.Built : Path.Combine(request.Folder, "output.t3");
        File.Delete(story);
        // It is written beside the story, and looked for in the project.
        // One the author keeps there stands unless the game writes its own.
        var info = Path.Combine(request.Folder, GameInfo);
        File.Delete(info);
        if (Path.Combine(folder, GameInfo) is var kept && File.Exists(kept)) File.Copy(kept, info);

        List<string> arguments = ["-q", "-quotefname", "-pre"];
        // Debugging is what puts files and lines in a running game's
        // errors. It leaves the resources out.
        if (request.Export is null) arguments.Add("-d");
        foreach (var (option, word, _, _) in parts.Options)
        {
            // What is ours to say: where things go, and what is printed.
            if (option is "-o" or "-Fy" or "-Fo" or "-FC" or "-f" or "-d" or "-a" or "-al" or "-c" or "-clean" or "-pre" or "-nopre"
                or "-P" or "-Pi" or "-q" or "-quotefname" or "-errnum" or "-v" or "-nobanner" or "-statprefix" or "-statpct" or "-help" or "-?") continue;
            arguments.Add(option);
            if (word is not null) arguments.Add(word);
        }
        // After the author's own. The first two it has from its environment.
        foreach (var place in LibraryFolders(parts).Skip(2)) arguments.AddRange(["-Fs", place]);
        arguments.AddRange(["-Fy", objects, "-Fo", objects, "-o", story]);
        arguments.AddRange(parts.ModuleWords);
        if (parts.Resources.Count > 0)
        {
            arguments.Add("-res");
            arguments.AddRange(parts.Resources.Select(r => r.Equals(GameInfo, StringComparison.OrdinalIgnoreCase) ? $"{info}={GameInfo}" : r));
        }
        var (exit, said) = GameCompiler.Run(Path.Combine(Home, "t3make.exe"), arguments, folder, cancel, Environment);
        var problems = Problems(said, folder);
        if (exit != 0 || !File.Exists(story))
        {
            var errors = problems.Where(p => !p.Warning).Select(p => p.Problem).ToList();
            return new BuildResult(null, errors, errors.Count > 0 ? null : GameCompiler.Said("The TADS compiler", exit, said));
        }
        if (request.Export is not null) File.Copy(story, request.Export, overwrite: true);
        return new BuildResult(request.Export ?? story, [.. problems.Select(p => p.Problem)]);
    }

    /// <summary>What t3make found: "file"(line): error: text, with the
    /// place left out when it is in none. A game whose start-up code fails
    /// says why, and where, on the lines before. One in the library names its file in the text,
    /// since there is nothing of the author's to go to.</summary>
    internal static List<(Problem Problem, bool Warning)> Problems(string output, string folder)
    {
        var problems = new List<(Problem Problem, bool Warning)>();
        var before = new List<string>();
        foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line) || Count().IsMatch(line)) continue;
            if (ProblemLine().Match(line) is { Success: true } match)
            {
                var warning = match.Groups["kind"].Value == "warning";
                var text = Sentence(match.Groups["text"].Value.Trim());
                if (warning) text = $"Warning: {text}";
                if (match.Groups["kind"].Value == "fatal error") text = string.Join("\n", before.Prepend(text));
                before.Clear();
                int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
                string? file = at is null ? null : Path.GetFullPath(Path.Combine(folder, match.Groups["path"].Value));
                if (file is not null && IsOurs(file))
                {
                    text = $"{Path.GetFileName(file)}, line {at}: {text}";
                    (at, file) = (null, null);
                }
                // Both of its passes may say the same thing.
                var problem = new Problem(at, text, file);
                if (!problems.Contains((problem, warning))) problems.Add((problem, warning));
            }
            // It calls this nothing, and stops as though it had not failed.
            else if (line.StartsWith("unable to open library file", StringComparison.Ordinal))
                problems.Add((new Problem(null, Sentence(line.Trim())), false));
            else if (line.Contains(": cannot open resource file", StringComparison.Ordinal))
                problems.Add((new Problem(null, $"Warning: Couldn't find the file {line[(line.LastIndexOf(" file ", StringComparison.Ordinal) + 6)..].Trim('"')} to include in the game."), true));
            else before.Add(line.Trim());
        }
        return problems;
    }

    private static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    [GeneratedRegex("""^(?:"(?<path>[^"]+)"\((?<line>\d+)\):\s+)?(?<kind>(?:fatal |internal )?error|warning)(?: \d+)?:\s+(?<text>.*)$""")]
    private static partial Regex ProblemLine();

    [GeneratedRegex(@"^(?:Errors|Warnings|Longest string|Longest list):\s")]
    private static partial Regex Count();
}
