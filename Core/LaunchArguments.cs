namespace Lightspeed.Core;

/// <summary>Lightspeed's command line: paths to open, and optionally
/// the program to open them in.
///
///     Lightspeed.exe                          come forward
///     Lightspeed.exe a.txt b.txt              open each as Enter would
///     Lightspeed.exe --with "Editor" a.txt    open in that program
///
/// The same list whether it is this process's own or one a second
/// launch handed over (<see cref="SingleInstance"/>). <c>--with</c>
/// takes a program's name as Home lists it; the Windows registrations
/// write it (Files/WindowsRegistration.cs).</summary>
public sealed record LaunchArguments(string? Program, IReadOnlyList<string> Paths)
{
    public const string With = "--with";

    public static LaunchArguments Parse(IReadOnlyList<string> arguments)
    {
        string? program = null;
        var paths = new List<string>();
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == With && i + 1 < arguments.Count)
                program = arguments[++i];
            else if (arguments[i].Length > 0)
                paths.Add(arguments[i]);
        }
        return new LaunchArguments(program, paths);
    }

    /// <summary>Undo what a trailing backslash does to a quoted path.
    /// Windows fills <c>"%1"</c> in as written, so a drive root - or a
    /// folder typed with its last backslash - arrives as
    /// <c>"C:\"</c>, and a backslash before a quote escapes the quote:
    /// the argument is <c>C:"</c>, with anything after it on the
    /// command line run into it. No path holds a quote, so one marks
    /// the spot: what is before it is the path, and the backslash goes
    /// back.</summary>
    private static string Mended(string argument)
    {
        var quote = argument.IndexOf('"');
        return quote < 0 ? argument : argument[..quote] + '\\';
    }

    /// <summary>The arguments with every local path made absolute
    /// against this process's working directory, which the process
    /// they are handed to does not share. A remote path
    /// (<c>nas:/music</c>) is left alone: <c>GetFullPath</c> would
    /// resolve it as a relative one.</summary>
    public static IReadOnlyList<string> Absolute(IReadOnlyList<string> arguments)
    {
        var result = new List<string>(arguments.Count);
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = Mended(arguments[i]);
            if (argument == With && i + 1 < arguments.Count)
            {
                result.Add(argument);
                result.Add(arguments[++i]);
                continue;
            }
            try
            {
                result.Add(argument.Length > 0 && Drives.IsLocal(argument)
                    ? Path.GetFullPath(argument)
                    : argument);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                result.Add(argument);
            }
        }
        return result;
    }
}
