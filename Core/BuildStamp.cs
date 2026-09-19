using System.Globalization;

namespace Lightspeed.Core;

/// <summary>When a build was made, read from the assemblies themselves:
/// the newest last-write time among them. Nothing is generated at
/// build time, so a project with nothing to compile stays up to date,
/// and a binary that did not change keeps the time it was made - which
/// is the true answer to "which build am I on?". A time means the same
/// on every machine, which a per-machine counter never did. The PE
/// header's timestamp is no use: a deterministic build writes a hash
/// there.</summary>
public static class BuildStamp
{
    /// <summary>The newest write time among the assemblies in a
    /// directory whose file names match any of the patterns; null when
    /// there are none, or the directory cannot be read.</summary>
    public static DateTime? Newest(string? directory, params string[] patterns)
    {
        if (directory is not { Length: > 0 } || !Directory.Exists(directory))
            return null;
        try
        {
            DateTime? newest = null;
            foreach (var pattern in patterns)
                foreach (var file in Directory.EnumerateFiles(directory, pattern))
                {
                    var written = File.GetLastWriteTime(file);
                    if (newest is null || written > newest)
                        newest = written;
                }
            return newest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The shell's own build: the executable's assemblies and
    /// the libraries every program shares, so a change in Core alone
    /// still moves it. Programs are stamped one by one
    /// (<see cref="OfProgram"/>).</summary>
    public static DateTime? OfShell() =>
        Newest(AppContext.BaseDirectory, "Lightspeed*.dll", "Srui*.dll");

    /// <summary>A loaded program's build, from its install directory.</summary>
    public static DateTime? OfProgram(string? directory) => Newest(directory, "*.dll");

    /// <summary>The words for a title bar or a list line: "19 Sep
    /// 14:32", local time. No year and no seconds - it is read aloud,
    /// and the question is "is this the build I just made?".</summary>
    public static string Format(DateTime local) =>
        local.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
}
