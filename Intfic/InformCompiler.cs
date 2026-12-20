using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>Something wrong with a source: the line of story.ni it is
/// on, counted from 1, or null when it is not on one; and what the
/// compiler says, which may run to several lines.</summary>
internal sealed record Problem(int? Line, string Text)
{
    public override string ToString() => Line is { } line ? $"Line {line}: {Text}" : Text;
}

/// <summary>What to compile: a project, to play or to export to the
/// file named.</summary>
internal sealed record BuildRequest(string Project, InformSettings Settings, string? Export = null);

/// <summary>How a build went. One of the three is set: the story made;
/// the problems found; or why it could not be done at all.</summary>
internal sealed record BuildResult(string? Story, IReadOnlyList<Problem> Problems, string? Failure = null);

/// <summary>The compiler, as the game editor sees it. Tests fake it.</summary>
internal interface IInformCompiler
{
    /// <summary>Compile, on the caller's thread, which is never the app
    /// thread. Throws only for a cancel.</summary>
    BuildResult Build(BuildRequest request, CancellationToken cancel);
}

/// <summary>Our Inform 7, Inform 6, and inblorb, run one after another
/// (native\build-inform.ps1 brings them here). The index is never made:
/// nothing here shows it, and it is a third of the time on a small
/// project.</summary>
internal sealed partial class InformCompiler(string data) : IInformCompiler
{
    private static readonly object Unpacking = new();

    private static string Tools => Path.Combine(Path.GetDirectoryName(typeof(InformCompiler).Assembly.Location)!, "inform");

    /// <summary>The file a test build writes. The game being played is
    /// another, so a build that fails leaves it alone.</summary>
    internal static string Built(BuildRequest request) =>
        Path.Combine(request.Project, "Build", request.Settings.Glulx ? "next.ulx" : "next.z8");

    public BuildResult Build(BuildRequest request, CancellationToken cancel)
    {
        try { return Compile(request, cancel); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new BuildResult(null, [], e.Message);
        }
    }

    private BuildResult Compile(BuildRequest request, CancellationToken cancel)
    {
        var (project, settings, export) = request;
        InformProject.EnsureId(project);
        var build = Path.Combine(project, "Build");
        // What is here afterwards is this build's, never the last one's.
        var code = Path.Combine(build, "auto.inf");
        File.Delete(code);
        List<string> arguments = ["-internal", Library(), "-locale", "shell=utf-8", "-locale", "console=utf-8",
            "-no-progress", "-no-index", "-silence", settings.Glulx ? "-format=Inform6/32" : "-format=Inform6/16"];
        // Where the Inform apps put the extensions they install.
        var external = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inform");
        if (Directory.Exists(external)) arguments.AddRange(["-external", external]);
        if (export is null && settings.FixedRandom) arguments.Add("-rng");
        if (export is not null) arguments.Add("-release");
        var testing = export is null || settings.TestingCommands;
        if (export is not null && testing) arguments.Add("-debug");
        arguments.AddRange(["-project", project]);
        var (exit, said) = Run("inform7.exe", arguments, build, cancel);
        var problems = Problems(said);
        if (problems.Count > 0) return new BuildResult(null, problems);
        if (exit != 0 || !File.Exists(code)) return new BuildResult(null, [], Said("Inform 7", exit, said));

        // A blorb is made from the story where Release.blurb expects it.
        var story = export is null ? Built(request) : Path.Combine(build, settings.Glulx ? "output.ulx" : "output.z8");
        var switches = (testing ? "-E2wSD" : "-E2w~S~D") + (settings.Glulx ? "G" : "v8");
        File.Delete(story);
        (exit, said) = Run("inform6.exe", [switches, code, story], build, cancel);
        if (exit != 0 || !File.Exists(story))
        {
            var errors = said.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).ToList();
            return new BuildResult(null, [], errors.Count > 0 ? string.Join("\n", errors) : Said("Inform 6", exit, said));
        }
        if (export is null) return new BuildResult(story, []);
        if (!settings.Blorb) File.Copy(story, export, overwrite: true);
        else
        {
            // Made beside the build and copied once it is whole, so a
            // failure leaves the file being replaced as it was.
            var blorb = Path.Combine(build, "output" + settings.Extension);
            File.Delete(blorb);
            (exit, said) = Run("inblorb.exe", [Path.Combine(project, "Release.blurb"), blorb], build, cancel);
            if (exit != 0 || !File.Exists(blorb)) return new BuildResult(null, [], Said("inblorb", exit, said));
            File.Copy(blorb, export, overwrite: true);
        }
        return new BuildResult(export, []);
    }

    /// <summary>The last of what a tool said, when that is all there is
    /// to go on.</summary>
    private static string Said(string tool, int exit, string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return $"{tool} stopped, exit code {exit}." + string.Concat(lines.TakeLast(8).Select(l => "\n" + l));
    }

    private static (int Exit, string Output) Run(string tool, IEnumerable<string> arguments, string folder, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.Combine(Tools, tool))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"{tool} did not start.");
        using var stop = cancel.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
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
    internal static List<Problem> Problems(string output)
    {
        var problems = new List<Problem>();
        foreach (var line in Colour().Replace(output, "").ReplaceLineEndings("\n").Split('\n'))
        {
            if (ProblemLine().Match(line) is { Success: true } match)
            {
                var text = match.Groups["text"].Value.Trim();
                int? at = int.TryParse(match.Groups["line"].Value, out var number) ? number : null;
                if (at is not null && Path.GetFileName(match.Groups["path"].Value) is var file
                    && !file.Equals("story.ni", StringComparison.OrdinalIgnoreCase))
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
            Directory.Move(staging, folder);
            return library;
        }
    }
}
