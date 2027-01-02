using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>Something wrong with a source: the line of it this is on,
/// counted from 1, or null when it is not on one; what the compiler
/// says, which may run to several lines; and which file, in full, when a
/// game may have several.</summary>
internal sealed record Problem(int? Line, string Text, string? File = null)
{
    public override string ToString() => Line is not { } line ? Text
        : File is null ? $"Line {line}: {Text}" : $"{Path.GetFileName(File)}, line {line}: {Text}";
}

/// <summary>What to compile: a project, to play or to export to the
/// file named, and the folder its builds go in.</summary>
internal sealed record BuildRequest(string Project, GameSettings Settings, string Folder, string? Export = null)
{
    /// <summary>The file a test build writes. The game being played is
    /// another, so a build that fails leaves it alone.</summary>
    public string Built => Path.Combine(Folder, "next" + (Settings with { Blorb = false, Web = false }).Extension);

    /// <summary>Whether the debug tools are up: a CalmAdventure game being
    /// tested keeps what play can't reach, for them to show, and a
    /// CalmDialog one is played by its evaluator.</summary>
    public bool Debug { get; init; }

    /// <summary>For an Inform 7 extension, the example to try it in, by
    /// its title, or null for the first.</summary>
    public string? Example { get; init; }

    /// <summary>For Inform 7, a folder with more extensions, or null.</summary>
    public string? Nest { get; init; }

    /// <summary>Where Inform 7 writes the index (<see cref="GameIndex"/>)
    /// of a test build. A build with problems leaves the last one.</summary>
    public string Index { get; init; } = IndexIn(Folder);

    public static string IndexIn(string folder) => Path.Combine(folder, "index.json");
}

/// <summary>How a build went: the story made, with any warnings; or the
/// problems that stopped it; or why it could not be done at all.</summary>
internal sealed record BuildResult(string? Story, IReadOnlyList<Problem> Problems, string? Failure = null);

/// <summary>The compiler, as the game editor sees it. Tests fake it.</summary>
internal interface IGameCompiler
{
    /// <summary>Compile, on the caller's thread, which is never the app
    /// thread. Throws only for a cancel.</summary>
    BuildResult Build(BuildRequest request, CancellationToken cancel);
}

/// <summary>Our Inform 7, Inform 6, and inblorb, run one after another
/// (native\build-inform.ps1 brings them here), or Inform 6 alone on a
/// source in it, with its library (native\get-inform6lib.ps1), or the
/// TADS 3 compiler (<see cref="TadsCompiler"/>), or Dialog's
/// (<see cref="DialogCompiler"/>), or CalmAdventure, which
/// is also what plays it, and so is found where the settings say. The
/// index is made as data and never as web pages, which are a third of the
/// time on a small project.</summary>
internal sealed partial class GameCompiler(string data, IntficSettings? settings = null) : IGameCompiler
{
    private readonly IntficSettings _settings = settings ?? new();

    private static readonly object Unpacking = new();

    internal static string Beside => Path.GetDirectoryName(typeof(GameCompiler).Assembly.Location)!;

    private static string Tools => Path.Combine(Beside, "inform");
    internal static string InformTools => Tools;

    /// <summary>The Inform 6 library. Only ever read, so it is used
    /// where it is installed.</summary>
    private static string Library6 => Path.Combine(Beside, "inform6lib");

    /// <summary>PunyInform (native\get-punyinform.ps1).</summary>
    private static string Puny => Path.Combine(Beside, "punyinform");

    /// <summary>The library an Inform 6 source is compiled with.</summary>
    internal static string Library6For(string source) => Inform6Language.IsPuny(source) ? Puny : Library6;

    /// <summary>Whether a path is one of our Inform 6 libraries, or in
    /// one.</summary>
    internal static bool IsOurs6(string path) =>
        path.StartsWith(Library6, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Puny, StringComparison.OrdinalIgnoreCase);

    public BuildResult Build(BuildRequest request, CancellationToken cancel)
    {
        try
        {
            return TadsProject.IsProject(request.Project) ? TadsCompiler.Compile(request, cancel)
                : DialogProject.Of(request.Project) is { } dialog ? DialogCompiler.Compile(dialog, request, cancel)
                : CalmAdventureLanguage.IsSource(request.Project) ? CompileCalm(request, cancel)
                : Inform6Language.IsSource(request.Project) ? Compile6(request, cancel)
                : InformExtension.IsSource(request.Project) ? CompileExtension(request, cancel)
                : Compile(request, cancel, said => Problems(said, materials: InformProject.Materials(request.Project)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new BuildResult(null, [], e.Message);
        }
    }

    /// <summary>An Inform 7 extension, tried in a game made for it among
    /// its builds, with a copy of the extension in its materials: Inform
    /// takes that one over any other, whatever version is installed.</summary>
    private BuildResult CompileExtension(BuildRequest request, CancellationToken cancel)
    {
        var (path, settings, build, _) = request;
        var text = Inform7ExtensionLanguage.Instance.Read(path).ReplaceLineEndings("\n");
        if (InformExtension.TitleOf(text).Title.Length == 0)
            return new BuildResult(null, [new Problem(1, "An extension has to start with a line such as: Version 1 of My Title by My Name begins here.")]);
        var project = Path.Combine(build, "Test" + InformProject.Extension);
        var materials = Path.Combine(build, "Test.materials");
        // It may have had another title.
        if (Directory.Exists(materials)) Directory.Delete(materials, recursive: true);
        var copy = InformExtension.CopyTo(materials, path, text);
        var test = InformExtension.Test(text, request.Example);
        InformProject.Write(project, test.Source);
        return Compile(new BuildRequest(project, settings, Path.Combine(project, "Build")) { Nest = InformExtension.Nest(path), Index = request.Index }, cancel,
            said => Problems(said, copy, test.Lines));
    }

    private BuildResult Compile(BuildRequest request, CancellationToken cancel, Func<string, List<Problem>> read)
    {
        var (project, settings, build, export) = request;
        InformProject.EnsureId(project);
        // What is here afterwards is this build's, never the last one's.
        var code = Path.Combine(build, "auto.inf");
        File.Delete(code);
        List<string> arguments = ["-internal", Library(), "-locale", "shell=utf-8", "-locale", "console=utf-8",
            "-no-progress", "-no-index", "-silence", settings.Glulx ? "-format=Inform6/32" : "-format=Inform6/16"];
        if (request.Nest is { } nest) arguments.AddRange(["-nest", nest]);
        foreach (var folder in _settings.ExtensionFolders.Where(Directory.Exists)) arguments.AddRange(["-nest", folder]);
        if (Directory.Exists(InformExtension.Home)) arguments.AddRange(["-external", InformExtension.Home]);
        // Basic Inform alone: the project's metadata can say so too, but
        // it holds the title, and refuses a project whose title changed.
        if (settings.Basic) arguments.Add("-basic");
        if (export is null && settings.FixedRandom) arguments.Add("-rng");
        if (export is null) arguments.AddRange(["-index-data", request.Index]);
        if (export is not null) arguments.Add("-release");
        var testing = export is null || settings.TestingCommands;
        if (export is not null && testing) arguments.Add("-debug");
        arguments.AddRange(["-project", project]);
        var (exit, said) = Run("inform7.exe", arguments, build, cancel);
        var problems = read(said);
        if (problems.Count > 0) return new BuildResult(null, problems);
        if (exit != 0 || !File.Exists(code)) return new BuildResult(null, [], Said("Inform 7", exit, said));

        // A blorb is made from the story where Release.blurb expects it.
        var story = export is null ? request.Built : Path.Combine(build, settings.Glulx ? "output.ulx" : "output.z8");
        var switches = (testing ? "-E2wSD" : "-E2w~S~D") + (settings.Glulx ? "G" : "v8");
        File.Delete(story);
        GameNames.Clear(story);
        (exit, said) = Run("inform6.exe", [switches, .. export is null ? GameNames.Switches(story) : [], code, story], build, cancel);
        if (exit != 0 || !File.Exists(story))
        {
            var errors = said.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).ToList();
            return new BuildResult(null, [], errors.Count > 0 ? string.Join("\n", errors) : Said("Inform 6", exit, said));
        }
        if (export is null) GameNames.Write(story, code);
        var sounds = InformProject.Sounds(project);
        for (var i = 0; i < sounds.Count; i++)
        {
            var (number, path) = sounds[i];
            if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
            if (SoundFiles.Aiff(File.ReadAllBytes(path)) is not { } aiff)
                return new BuildResult(null, [], $"{Path.GetFileName(path)} is a kind of WAV that can't go in a game. Save it as an uncompressed WAV, or as Ogg Vorbis.");
            sounds[i] = (number, Path.Combine(build, $"sound-{number}.aiff"));
            File.WriteAllBytes(sounds[i].Path, aiff);
        }
        if (export is null)
        {
            // Only a blorb has sounds, and a test should have them too. It
            // keeps the name it was given: the interpreters look inside.
            if (sounds.Count > 0)
                File.WriteAllBytes(story, SoundFiles.MakeBlorb(File.ReadAllBytes(story), settings.Glulx, sounds));
            return new BuildResult(story, []);
        }
        if (!settings.Blorb) File.Copy(story, export, overwrite: true);
        else
        {
            // Made beside the build and copied once it is whole, so a
            // failure leaves the file being replaced as it was.
            var blorb = Path.Combine(build, "output" + (settings with { Web = false }).Extension);
            File.Delete(blorb);
            // Inform's list of what goes in, with our AIFFs for the WAVs.
            // They are where inblorb runs, so they need only their names.
            var list = File.ReadAllText(Path.Combine(project, "Release.blurb"), Encoding.Latin1);
            foreach (var (number, path) in sounds.Where(s => Path.GetDirectoryName(s.Path) == build))
                list = Regex.Replace(list, $"(?m)^sound {number} \"[^\"]*\"", $"sound {number} \"{Path.GetFileName(path)}\"");
            var blurb = Path.Combine(build, "Release.blurb");
            File.WriteAllText(blurb, list, Encoding.Latin1);
            (exit, said) = Run("inblorb.exe", [blurb, blorb], build, cancel);
            if (exit != 0 || !File.Exists(blorb)) return new BuildResult(null, [], Said("inblorb", exit, said));
            if (settings.Web)
            {
                var (title, author, _) = InformProject.TitleOf(File.ReadAllText(InformProject.SourceOf(project)).ReplaceLineEndings("\n"));
                var id = File.ReadAllText(Path.Combine(project, "uuid.txt")).Trim();
                InformProject.Replace(export, WebPage.Make(File.ReadAllBytes(blorb), title, author, id, sounds.Count > 0));
            }
            else File.Copy(blorb, export, overwrite: true);
        }
        return new BuildResult(export, []);
    }

    /// <summary>An Inform 6 source. The kind of story is not passed:
    /// the source's own switches decide it, and the settings were read
    /// from them.</summary>
    private static BuildResult Compile6(BuildRequest request, CancellationToken cancel)
    {
        var (source, settings, build, export) = request;
        Directory.CreateDirectory(build);
        var story = export is null ? request.Built : Path.Combine(build, "output" + settings.Extension);
        File.Delete(story);
        GameNames.Clear(story);
        // D is the debugging verbs. S, strict checking, is on unless
        // told otherwise, and is for testing too.
        List<string> arguments = [export is null ? "-E1D" : "-E1~S", .. export is null ? GameNames.Switches(story) : []];
        var bytes = File.ReadAllBytes(source);
        if (Inform6Language.IsUtf8(bytes)) arguments.Add("-Cu");
        var text = Inform6Language.Text(bytes);
        // The blank path is the folder it runs in: the source's.
        arguments.AddRange([$"+include_path=,{Library6For(text)}", @".\" + Path.GetFileName(source), story]);
        var (exit, said) = Run("inform6.exe", arguments, Path.GetDirectoryName(source)!, cancel);
        var problems = Problems6(said, source);
        if (exit != 0 || !File.Exists(story))
        {
            var errors = problems.Where(p => !p.Warning).Select(p => p.Problem).ToList();
            return new BuildResult(null, errors, errors.Count > 0 ? null : Said("Inform 6", exit, said));
        }
        if (export is null) GameNames.Write(story);
        else File.Copy(story, export, overwrite: true);
        return new BuildResult(export ?? story, [.. problems.Select(p => p.Problem)]);
    }

    /// <summary>A CalmAdventure source, exported without what is only for
    /// testing.</summary>
    private BuildResult CompileCalm(BuildRequest request, CancellationToken cancel)
    {
        var (source, _, build, export) = request;
        Directory.CreateDirectory(build);
        var story = export is null ? request.Built : Path.Combine(build, "output.cax");
        File.Delete(story);
        List<string> arguments = ["build", source, story];
        if (export is not null) arguments.Add("--release");
        else if (request.Debug) arguments.Add("--debug");
        var (exit, said) = CalmAdventureSession.Run(Interpreters.Locate(Interpreters.CalmAdventure, _settings), arguments, cancel);
        if (exit != 0 || !File.Exists(story))
        {
            var calm = new CalmAdventureLanguage();
            var problems = ProblemsCalm(said, Path.GetFileName(source), calm.Survey(source, calm.Read(source), _ => null, () => null).Files);
            return new BuildResult(null, problems, problems.Count > 0 ? null : Said("CalmAdventure", exit, said));
        }
        if (export is not null) File.Copy(story, export, overwrite: true);
        return new BuildResult(export ?? story, []);
    }

    /// <summary>Compile a CalmAdventure library to an image beside it,
    /// which a game that begins with the library starts from. What there
    /// is to say about it: the file made, why there was no need, or what
    /// is wrong.</summary>
    public static string CompileImage(string library, IntficSettings settings, CancellationToken cancel)
    {
        try
        {
            var (exit, said) = CalmAdventureSession.Run(Interpreters.Locate(Interpreters.CalmAdventure, settings), ["image", library], cancel);
            var image = Path.GetFileNameWithoutExtension(library) + ".image";
            if (exit == 0)
                return said.Contains("already up to date") ? $"{image} is already up to date."
                    : said.Contains("needs no image") ? $"{Path.GetFileName(library)} is the same as the one CalmAdventure comes with, which is compiled already."
                    : $"Compiled {image}.";
            var problems = ProblemsCalm(said, Path.GetFileName(library));
            return problems.Count > 0 ? string.Join("\n", problems) : Said("CalmAdventure", exit, said);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Couldn't compile the image: {e.Message}";
        }
    }

    /// <summary>What CalmAdventure found, "file:line: text", with any
    /// lines under it that are indented.</summary>
    /// <param name="files">The game's files. It names one without its
    /// folder, so it is one of these if only one has the name.</param>
    internal static List<Problem> ProblemsCalm(string output, string source, IReadOnlyList<string>? files = null)
    {
        var problems = new List<Problem>();
        foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
        {
            if (ProblemLineCalm().Match(line) is { Success: true } match)
            {
                var (file, text) = (match.Groups["file"].Value, match.Groups["text"].Value);
                int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
                string? path = null;
                if (at is not null && !file.Equals(source, StringComparison.OrdinalIgnoreCase))
                {
                    if (files?.Where(f => file.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)).ToList() is [var only]) path = only;
                    else (text, at) = ($"{file}, line {at}: {text}", null);
                }
                problems.Add(new Problem(at, text, path));
            }
            else if (problems.Count > 0 && line.StartsWith(' ') && !string.IsNullOrWhiteSpace(line))
                problems[^1] = problems[^1] with { Text = problems[^1].Text + "\n" + line.Trim() };
        }
        return problems;
    }

    [GeneratedRegex(@"^(?<file>[^\s:][^:]*):(?:(?<line>\d+):)? (?<text>.+)$")]
    private static partial Regex ProblemLineCalm();

    /// <summary>What Inform 6 found, "file(line): Error: text", with the
    /// source it was reading quoted under it. Among an object's
    /// properties the line it gives is an earlier one, where the last
    /// statement or the object began, so the quote is looked for from
    /// there on. One in the library names its file in the text, since
    /// there is nothing of the author's to go to.</summary>
    private static List<(Problem Problem, bool Warning)> Problems6(string output, string source)
    {
        var texts = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        string[] LinesOf(string path)
        {
            if (texts.TryGetValue(path, out var lines)) return lines;
            try { lines = Inform6Language.Text(File.ReadAllBytes(path)).ReplaceLineEndings("\n").Split('\n'); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lines = []; }
            return texts[path] = lines;
        }
        var problems = new List<(Problem, bool)>();
        var said = output.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < said.Length; i++)
        {
            if (ProblemLine6().Match(said[i]) is not { Success: true } match) continue;
            var warning = match.Groups["kind"].Value == "Warning";
            // It names the last place it looked, which is our library.
            var text = MissingFile().Replace(match.Groups["text"].Value.Trim(), m => $"Couldn't find the file {Path.GetFileName(m.Groups["path"].Value)}.");
            if (warning) text = $"Warning: {text}";
            int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
            var file = at is null ? null : GameFiles.Placed(Path.GetDirectoryName(source)!, match.Groups["path"].Value);
            if (file is not null && IsOurs6(file))
            {
                text = $"{Path.GetFileName(file)}, line {at}: {text}";
                (at, file) = (null, null);
            }
            if (at is { } from && i + 1 < said.Length && said[i + 1].StartsWith("> ") && said[i + 1][1..].Trim() is { Length: > 0 } quote)
            {
                var lines = LinesOf(file ?? source);
                var found = Array.FindIndex(lines, Math.Clamp(from - 1, 0, lines.Length), l => l.TrimStart().StartsWith(quote, StringComparison.Ordinal));
                if (found >= 0) at = found + 1;
            }
            problems.Add((new Problem(at, text, source.Equals(file, StringComparison.OrdinalIgnoreCase) ? null : file), warning));
        }
        return problems;
    }

    [GeneratedRegex(@"^(?:(?<path>.+)\((?<line>\d+)\):\s+)?(?<kind>Error|Warning|Fatal error):\s+(?<text>.*)$")]
    private static partial Regex ProblemLine6();

    [GeneratedRegex("""^Couldn't open source file "(?<path>[^"]+)".*$""")]
    private static partial Regex MissingFile();

    /// <summary>The last of what a tool said, when that is all there is
    /// to go on.</summary>
    internal static string Said(string tool, int exit, string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return $"{tool} stopped, exit code {exit}." + string.Concat(lines.TakeLast(8).Select(l => "\n" + l));
    }

    /// <summary>Run a tool to its end: one of Inform's by its name, or
    /// another by its path.</summary>
    internal static (int Exit, string Output) Run(string tool, IEnumerable<string> arguments, string folder, CancellationToken cancel,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.Combine(Tools, tool))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
        using var process = Process.Start(start) ?? throw new IOException($"{tool} did not start.");
        using var stop = cancel.Register(() =>
        {
            // With the Inform 6 that CalmDialog's compiler runs.
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        return (process.ExitCode, Colour().Replace(output + "\n" + errors.Result, "").ReplaceLineEndings("\n"));
    }

    /// <summary>The problems in what Inform 7 said under -silence: one
    /// a line, "path:line: problem: text", with any lines under it that
    /// are indented. One in an extension names the file instead of
    /// giving a line the source does not have.</summary>
    /// <param name="extension">The extension being written, where it was
    /// compiled, when it is one and not a game: its lines are the ones
    /// that have a place.</param>
    /// <param name="example">Where the lines of the game it is tried in
    /// are in it, from 0, if they are.</param>
    /// <param name="materials">A game's materials folder: a problem in a
    /// file there is in one of the game's own.</param>
    internal static List<Problem> Problems(string output, string? extension = null, IReadOnlyList<int?>? example = null, string? materials = null)
    {
        int? Placed(int line) => example is not null && line > 0 && line <= example.Count ? example[line - 1] + 1 : null;
        var problems = new List<Problem>();
        foreach (var line in Colour().Replace(output, "").ReplaceLineEndings("\n").Split('\n'))
        {
            // The part of the source that the next ones are in.
            if (ProblemPart().IsMatch(line)) continue;
            if (ProblemLine().Match(line) is { Success: true } match)
            {
                var text = match.Groups["text"].Value.Trim();
                int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
                var file = Path.GetFileName(match.Groups["path"].Value);
                var isStory = file.Equals("story.ni", StringComparison.OrdinalIgnoreCase);
                if (extension is not null)
                {
                    // Both are the one file to the author, so both are only lines.
                    text = SourceLine().Replace(text, m => Placed(int.Parse(m.Groups["line"].Value)) is { } there ? $" (line {there})" : "");
                    text = Regex.Replace(text, $@" \({Regex.Escape(extension)}, line (?<line>\d+)\)", " (line ${line})", RegexOptions.IgnoreCase);
                    if (isStory) at = Placed(number);
                    if (at is not null && (isStory || file.Equals(Path.GetFileName(extension), StringComparison.OrdinalIgnoreCase)))
                    {
                        problems.Add(new Problem(at, text.Replace($" (line {at})", "")));
                        continue;
                    }
                }
                // It puts the project's path in front of the file's.
                if (at is not null && materials is not null && match.Groups["path"].Value is var whole
                    && whole.LastIndexOf(materials + "\\", StringComparison.OrdinalIgnoreCase) is >= 0 and var start)
                {
                    var own = whole[start..];
                    text = text.Replace($" ({own}, line {at})", "", StringComparison.OrdinalIgnoreCase).Replace($" (source text, line {at})", "");
                    problems.Add(new Problem(at, text, own));
                    continue;
                }
                if (at is not null && !isStory)
                {
                    text = $"{file}, line {at}: {text}";
                    at = null;
                }
                // Said already, at the front.
                if (at is not null) text = text.Replace($" (source text, line {at})", "");
                problems.Add(new Problem(at, text));
            }
            else if (problems.Count > 0 && line.StartsWith(' ') && !string.IsNullOrWhiteSpace(line))
                problems[^1] = problems[^1] with { Text = problems[^1].Text + "\n" + line.Trim() };
        }
        return problems;
    }

    [GeneratedRegex(@"^\s*(?:(?<path>.+):(?<line>\d+):\s+)?problem:\s+(?<text>.*)$")]
    private static partial Regex ProblemLine();

    [GeneratedRegex(@"^ ?In (?:(?:.+ in )?the (?:main source text|extension .+)|(?:Volume|Book|Part|Chapter|Section)\b.*):$", RegexOptions.IgnoreCase)]
    private static partial Regex ProblemPart();

    [GeneratedRegex(@" \(source text, line (?<line>\d+)\)")]
    private static partial Regex SourceLine();

    [GeneratedRegex(@"\x1B\[[0-9;]*m")]
    private static partial Regex Colour();

    /// <summary>The compiler's Internal folder, unpacked to the data
    /// folder on the first build with it, under its hash so that a new
    /// one is another folder. It cannot be read in place: the compiler
    /// rebuilds a kit that looks older than its source, and writes it
    /// there, which in an installed program would be a damaged file. So
    /// the times are set here, every kit newer than every source.</summary>
    private string Library()
    {
        lock (Unpacking)
        {
            var zip = Path.Combine(Tools, "library.zip");
            string hash;
            using (var file = File.OpenRead(zip)) hash = Convert.ToHexString(SHA256.HashData(file))[..16];
            var folder = Path.Combine(data, "inform", hash);
            var library = Path.Combine(folder, "Internal");
            if (Directory.Exists(library)) return library;
            var staging = Path.Combine(data, "inform", ".unpacking");
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            ZipFile.ExtractToDirectory(zip, staging);
            var source = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            foreach (var path in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(path, path.EndsWith(".interb", StringComparison.OrdinalIgnoreCase) ? source.AddDays(1) : source);
            // A virus scanner may still have one of the new files open, and
            // then the folder can't be moved for a moment.
            for (var tries = 1; ; tries++)
            {
                try { Directory.Move(staging, folder); return library; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 50) { Thread.Sleep(100); }
            }
        }
    }
}
