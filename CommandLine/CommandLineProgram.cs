using System.Text;
using System.Text.Json.Serialization;
using Lightspeed.Core;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.CommandLine.CommandLineEntry))]

namespace Lightspeed.CommandLine;

public sealed class CommandLineEntry : IProgramEntry
{
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { CommandLineProgram.Create() };
}

/// <summary>Runs commands and shows their output: a shell behind pipes
/// under a <see cref="ConsolePane"/>. Output is lines, input is a line,
/// and nothing redraws - which is what a reader wants from a command
/// line, and what programs that insist on a real console (full-screen
/// ones, password prompts) do not get here.</summary>
public static class CommandLineProgram
{
    public const string ProgramName = "Command Line";

    /// <summary>The longest gap, on the app clock, between the last
    /// output and flushing a line that has no newline yet - a prompt,
    /// waiting for its command.</summary>
    public const int IdleFlushMs = 5;

    public static ProgramDefinition Create(IProcessLauncher? launcher = null)
    {
        var processes = launcher ?? new PipeProcessLauncher();
        return new ProgramDefinition
        {
            Name = ProgramName,
            Tagline = "Runs commands and shows their output",
            SettingsKey = "commandline",
            Capabilities = new Capability[]
            {
                // Below Explorer, so a folder opens there by default and
                // here through Open With. An executable or a script runs
                // on activation as Windows would; here through Open With
                // it runs in a shell, its output read.
                new Capability.OpensFolders(Priority: -1),
                new Capability.OpensFiles("exe", "com", "bat", "cmd"),
                new Capability.DeclaresSettings(shell =>
                {
                    var s = shell.Settings.Get("commandline", CommandLineJsonContext.Default.CommandLineSettings);
                    return new SettingDescriptor[]
                    {
                        new SettingDescriptor.Text("Shell",
                            "The program each command line runs: an executable on the path, or a full path.",
                            Get: () => s.Shell,
                            Set: v =>
                            {
                                s.Shell = v.Trim().Length == 0 ? CommandLineSettings.DefaultShell : v.Trim();
                                return null;
                            })
                        {
                            Keywords = new[] { "powershell", "cmd", "pwsh", "terminal" },
                        },
                    };
                }),
            },
            Build = context => _ = new Instance(context, processes),
        };
    }

    private sealed class Instance
    {
        private readonly ProgramContext _context;
        private readonly IProcessLauncher _launcher;
        private readonly CommandLineSettings _settings;
        private readonly ConsolePane _pane;
        private readonly StringBuilder _tail = new();
        private IProcessSession? _session;
        private ulong _lastOutputAt;
        private string? _pendingEcho;

        private SruiApp App => _context.App;

        public Instance(ProgramContext context, IProcessLauncher launcher)
        {
            _context = context;
            _launcher = launcher;
            _settings = context.Settings(CommandLineJsonContext.Default.CommandLineSettings);
            _pane = new ConsolePane(App) { HostClaims = context.Shell.HostClaims };
            _pane.Submitted += OnSubmitted;
            _pane.RawInput += OnRawInput;
            App.StartTicker(1).Tick += OnTick;
            context.Hosted.Closed += () => _session?.Dispose();

            var argument = context.Argument is { Length: > 0 } a ? a : null;
            var file = argument is not null && File.Exists(argument) ? argument : null;
            var folder = argument is not null && Directory.Exists(argument) ? argument
                : file is not null ? Path.GetDirectoryName(file) ?? argument
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Start(folder);
            // Opened on an executable: run it, as the first command.
            if (file is not null)
                OnSubmitted($"\"{file}\"");
        }

        private void Start(string folder)
        {
            try
            {
                _session = _launcher.Start(_settings.Shell, folder);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _session = null;
                _pane.Append($"{_settings.Shell} did not start: {e.Message}");
            }
        }

        private void OnSubmitted(string line)
        {
            if (_session is null || _session.HasExited)
            {
                _pane.Append("No shell running");
                return;
            }
            // The shells echo the command line themselves; that echo is
            // the transcript's copy, appended silently when it arrives.
            _pendingEcho = line;
            _session.Write(line + "\n");
        }

        /// <summary>Ctrl+C: there is no interrupt over a pipe, so the
        /// shell and whatever it is running are killed and a fresh one
        /// started in the user's folder.</summary>
        private void OnRawInput(InputEvent input)
        {
            if (input.Kind != InputKind.Copy || _session is null)
                return;
            _session.Kill();
            _session.Dispose();
            _session = null;
            FlushTail();
            _pane.Append("Interrupted");
            Start(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        private void OnTick()
        {
            if (_session is null)
                return;
            var arrived = false;
            while (_session.TryRead(out var chunk))
            {
                arrived = true;
                _tail.Append(chunk);
            }
            if (arrived)
            {
                _lastOutputAt = App.Now;
                EmitCompleteLines();
            }
            else if (_tail.Length != 0 && App.Now - _lastOutputAt >= IdleFlushMs)
            {
                FlushTail();
            }
            if (_session.HasExited)
            {
                while (_session.TryRead(out var chunk))
                    _tail.Append(chunk);
                EmitCompleteLines();
                FlushTail();
                var code = _session.ExitCode;
                _session.Dispose();
                _session = null;
                _pane.Append(code == 0 ? "Shell exited" : $"Shell exited with code {code}");
            }
        }

        private void EmitCompleteLines()
        {
            int newline;
            while ((newline = IndexOfNewline(_tail)) >= 0)
            {
                var line = _tail.ToString(0, newline);
                _tail.Remove(0, newline + 1);
                Emit(line);
            }
        }

        private static int IndexOfNewline(StringBuilder text)
        {
            for (var i = 0; i < text.Length; i++)
                if (text[i] == '\n')
                    return i;
            return -1;
        }

        private void FlushTail()
        {
            if (_tail.Length == 0)
                return;
            var line = _tail.ToString();
            _tail.Clear();
            Emit(line);
        }

        private void Emit(string line)
        {
            line = line.TrimEnd('\r');
            if (_pendingEcho is { } echo && line.EndsWith(echo, StringComparison.Ordinal))
            {
                _pendingEcho = null;
                _pane.Append(line, speak: false);
                return;
            }
            _pane.Append(line);
        }
    }
}

public sealed class CommandLineSettings
{
    /// <summary>cmd: starts in tens of milliseconds where PowerShell
    /// takes a second, prints no banner into the transcript, and puts
    /// its prompt and the echoed command on one line. PowerShell's
    /// advantages are interactive ones a pipe never sees.</summary>
    public const string DefaultShell = "cmd.exe";

    public string Shell { get; set; } = DefaultShell;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CommandLineSettings))]
public sealed partial class CommandLineJsonContext : JsonSerializerContext
{
}
