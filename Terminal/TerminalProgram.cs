using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Lightspeed.Core;
using Srui;
using XtermTerminal = XTerm.Terminal;
using XTerm.Options;
using XKey = XTerm.Input.Key;
using XMods = XTerm.Input.KeyModifiers;

[assembly: ProgramAssembly(typeof(Lightspeed.Terminal.TerminalEntry))]

namespace Lightspeed.Terminal;

public sealed class TerminalEntry : IProgramEntry
{
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { TerminalProgram.Create() };
}

/// <summary>A terminal: a shell in a Windows pseudo-console, its screen
/// kept by an XTerm.NET buffer and read out as lines. The buffer does
/// what a pipe could not - Python and git and ssh see a real console, a
/// progress bar that rewrites its line is heard once at its final value,
/// and Ctrl+C interrupts the running command. Full-screen programs
/// (vim, htop) switch to the alternate screen, which is announced and
/// not read; everything line-oriented is.</summary>
public static class TerminalProgram
{
    public const string ProgramName = "Terminal";

    /// <summary>The pseudo-console size, which the screen buffer matches.
    /// Wide so ordinary output does not wrap into extra lines; tall
    /// enough that a screenful is rare. The window has no geometry of
    /// its own - this is a virtual console feeding a line reader.</summary>
    public const int Cols = 220;
    public const int Rows = 50;

    /// <summary>The quiet, on the app clock, after which the screen is
    /// read: the rows the cursor has left behind, then the row it rests
    /// on - a prompt, waiting for its command. Nothing is read while
    /// output is arriving, because the console draws a row in pieces -
    /// an absolute cursor move, part of the line, another move - and a
    /// row committed mid-draw is heard as a fragment of the command.</summary>
    public const int IdleFlushMs = 30;

    public static ProgramDefinition Create(IProcessLauncher? launcher = null)
    {
        var processes = launcher ?? new PtyLauncher();
        return new ProgramDefinition
        {
            Name = ProgramName,
            Tagline = "console emulator for arbitrary TUI programs",
            SettingsKey = "terminal",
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
                    var s = shell.Settings.Get("terminal", TerminalJsonContext.Default.TerminalSettings);
                    return new SettingDescriptor[]
                    {
                        new SettingDescriptor.Text("Shell",
                            "The program each terminal runs: an executable on the path, or a full path.",
                            Get: () => s.Shell,
                            Set: v =>
                            {
                                s.Shell = v.Trim().Length == 0 ? TerminalSettings.DefaultShell : v.Trim();
                                return null;
                            })
                        {
                            Keywords = new[] { "powershell", "cmd", "pwsh", "console" },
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
        private readonly TerminalSettings _settings;
        private readonly ConsolePane _pane;
        private readonly XtermTerminal _screen;
        private IProcessSession? _session;
        private Command _lockCommand = null!;
        private bool _locked;
        private string _program = "";   // the command line the console runs: the shell, or an executable argument
        private int _emitted;          // lines already emitted, in current buffer coordinates
        private ulong _lastOutputAt;
        private string? _tailSpoken;    // the cursor row's text last spoken as a tail
        private string? _pendingEcho;   // a submitted command, silenced when the shell echoes it
        private bool _altAnnounced;
        private bool _harvested;        // the quiet screen has been read; nothing new since
        private string _title = "";     // the console title as last pushed into the task name

        private SruiApp App => _context.App;

        public Instance(ProgramContext context, IProcessLauncher launcher)
        {
            _context = context;
            _launcher = launcher;
            _settings = context.Settings(TerminalJsonContext.Default.TerminalSettings);
            _pane = new ConsolePane(App)
            {
                HostClaims = context.Shell.HostClaims,
                // The screen buffer consumes the escapes and a terminal
                // shows blank lines, so the pane strips neither.
                StripAnsi = false,
                StripBlankLines = false,
                // Control letters are the console's: Ctrl+C interrupts.
                ControlMode = true,
            };
            _pane.Submitted += OnSubmitted;
            _pane.RawInput += OnRawInput;

            _lockCommand = context.AppCommands.Add(new Command
            {
                Name = "Lock Keys",
                Category = "Terminal",
                Description = "Every key goes to the console, Tab and shortcuts included, until the combo releases it",
                Binding = KeyCombo.CtrlShift(Key.Space),
                Execute = ToggleLock,
                Enabled = () => _locked || _session is not null,
            });

            _screen = new XtermTerminal(new TerminalOptions
            {
                Cols = Cols,
                Rows = Rows,
                Scrollback = 5000,
            });
            _screen.Buffer.Trimmed += n => _emitted = Math.Max(0, _emitted - n);

            App.StartTicker(1).Tick += OnTick;
            context.Hosted.Closed += () => _session?.Dispose();

            var argument = context.Argument is { Length: > 0 } a ? a : null;
            var file = argument is not null && File.Exists(argument) ? argument : null;
            var folder = argument is not null && Directory.Exists(argument) ? argument
                : file is not null ? Path.GetDirectoryName(file) ?? argument
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            // Opened on an executable: it is the console's own program,
            // with no shell started underneath it - the session is that
            // program's, and ends when it does.
            _program = file ?? _settings.Shell;
            UpdateTaskName();
            Start(folder);
        }

        /// <summary>The task name is what the console says it is: the
        /// title (OSC 0/2) every shell and full-screen program sets,
        /// which is how Windows Terminal names its tabs too. Never
        /// spoken on change; the task switcher reads it. cmd's idle
        /// title is its own full path, so a title that is a path is
        /// shown as its file name.</summary>
        private void UpdateTaskName()
        {
            var title = Regex.Replace(_title.Trim(), @"\s+", " ");
            if (title.Length > 0 && (title.Contains('\\') || title.Contains('/'))
                && !title.Contains(' ') && Path.GetFileName(title) is { Length: > 0 } name)
                title = name;
            if (title.Length > MaxTitle)
                title = title[..MaxTitle];
            _context.Hosted.Name = $"{(title.Length > 0 ? title : ProgramLabel)}, {ProgramName}";
        }

        private const int MaxTitle = 60;

        private void Start(string folder)
        {
            try
            {
                _session = _launcher.Start(_program, folder, Cols, Rows);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _session = null;
                _pane.Append($"{ProgramLabel} did not start: {e.Message}");
            }
        }

        /// <summary>What the transcript calls the running program: the
        /// shell as configured, or an executable's file name.</summary>
        private string ProgramLabel =>
            _program == _settings.Shell ? _program : Path.GetFileName(_program);

        private void OnSubmitted(string line)
        {
            if (_session is null || _session.HasExited)
            {
                _pane.Append($"{ProgramLabel} is not running");
                return;
            }
            // The console echoes typed input; that echo is the
            // transcript's copy of the command, silenced when it lands.
            _pendingEcho = line;
            _session.Write(line + "\r");
        }

        /// <summary>A key the pane hands over - every key while locked,
        /// the control letters otherwise - encoded by the emulator's own
        /// keyboard layer, which owns the terminal's input modes
        /// (application cursor keys and their kin), and written to the
        /// console. Ctrl+C is a real interrupt this way: the 0x03 byte
        /// raises it in the running command, and at an idle prompt the
        /// shell just takes a new line.</summary>
        private void OnRawInput(InputEvent input)
        {
            if (_session is null)
                return;
            if (input.Kind == InputKind.TypeChar)
            {
                _session.Write(input.Ch > 0xFFFF
                    ? char.ConvertFromUtf32((int)input.Ch)
                    : _screen.GenerateCharInput((char)input.Ch, XMods.None));
                return;
            }
            if (KeyCombo.FromInput(input) is not { } combo || combo.Win)
                return;
            var mods = (combo.Ctrl ? XMods.Control : XMods.None)
                | (combo.Alt ? XMods.Alt : XMods.None)
                | (combo.Shift ? XMods.Shift : XMods.None);
            string encoded;
            if (SpecialKey(combo.Key) is { } special)
                encoded = _screen.GenerateKeyInput(special, mods);
            else if (combo.Key == Key.Space)
                encoded = _screen.GenerateCharInput(' ', mods);
            else if (combo.Key.IsChar(out var ch))
            {
                if (combo.Shift)
                {
                    ch = char.ToUpperInvariant(ch);
                    mods &= ~XMods.Shift;
                }
                encoded = _screen.GenerateCharInput(ch, mods);
            }
            else
            {
                return; // media keys and bare modifiers have no console form
            }
            if (encoded.Length != 0)
                _session.Write(encoded);
        }

        private static XKey? SpecialKey(Key key)
        {
            if (key.IsF(out var n) && n is >= 1 and <= 12)
                return (XKey)((int)XKey.F1 + n - 1);
            if (key == Key.Enter) return XKey.Enter;
            if (key == Key.Tab) return XKey.Tab;
            if (key == Key.Escape) return XKey.Escape;
            if (key == Key.Backspace) return XKey.Backspace;
            if (key == Key.Delete) return XKey.Delete;
            if (key == Key.Up) return XKey.UpArrow;
            if (key == Key.Down) return XKey.DownArrow;
            if (key == Key.Left) return XKey.LeftArrow;
            if (key == Key.Right) return XKey.RightArrow;
            if (key == Key.Home) return XKey.Home;
            if (key == Key.End) return XKey.End;
            if (key == Key.PageUp) return XKey.PageUp;
            if (key == Key.PageDown) return XKey.PageDown;
            return null;
        }

        // ── The lock ──
        // Locked, the console gets the real program whole: every key the
        // input receives - Tab, Ctrl+W, the palette combo - is forwarded,
        // and only the lock command's own combo is left for the shell,
        // so pressing it again is the release. The focus keys are
        // captured too, so the user cannot wander off the input while
        // locked; review lives in released mode.

        private void ToggleLock()
        {
            if (_locked)
                Release();
            else
                Lock();
        }

        private void Lock()
        {
            if (_locked || _session is null)
                return;
            _locked = true;
            _pane.Input.Focus();
            _pane.RawMode = true;
            _pane.HostClaims = combo => _lockCommand.Bindings.Contains(combo);
            App.Announce("Lock");
        }

        private void Release()
        {
            if (!_locked)
                return;
            _locked = false;
            _pane.RawMode = false;
            _pane.HostClaims = _context.Shell.HostClaims;
            App.Announce("Release");
        }

        private void OnTick()
        {
            if (_session is null)
                return;
            var arrived = false;
            while (_session.TryRead(out var chunk))
            {
                _screen.Write(chunk);
                arrived = true;
            }
            if (arrived)
            {
                _lastOutputAt = App.Now;
                _harvested = false;
                SyncTitle();
            }

            if (_screen.IsAlternateBufferActive)
            {
                if (!_altAnnounced)
                {
                    _altAnnounced = true;
                    _pane.Append("Full-screen");
                }
                CheckExit();
                return;
            }
            _altAnnounced = false;

            if (!_harvested && App.Now - _lastOutputAt >= IdleFlushMs)
            {
                _harvested = true;
                Harvest();
            }

            CheckExit();
        }

        /// <summary>Once the output is quiet: emit the lines the cursor
        /// has left behind since last time, then the row it now rests on
        /// - the prompt. A committed line reads its final cell content,
        /// so a carriage-return rewrite (a progress bar) is heard once,
        /// when it is done, not once per update.</summary>
        private void Harvest()
        {
            var buffer = _screen.Buffer;
            var cursor = buffer.BaseY + buffer.Y;
            for (var i = _emitted; i < cursor; i++)
                Emit(LineAt(i), committed: true);
            _emitted = cursor;

            if (_tailSpoken is null)
            {
                var tail = LineAt(cursor);
                if (tail.Length != 0)
                {
                    Emit(tail, committed: false);
                    _tailSpoken = tail;
                }
            }
        }

        private string LineAt(int index) =>
            _screen.Buffer.GetLine(index)?.TranslateToString(true, 0, -1) ?? "";

        private void Emit(string line, bool committed)
        {
            // A committed line the idle pass already spoke as a tail is
            // not spoken twice; the shell's echo of a command is not
            // spoken at all.
            if (committed && _tailSpoken is { } spoken && line == spoken)
            {
                _tailSpoken = null;
                _pane.Append(line, speak: false);
                return;
            }
            _tailSpoken = null;
            if (committed && _pendingEcho is { } echo && line.EndsWith(echo, StringComparison.Ordinal))
            {
                _pendingEcho = null;
                _pane.Append(line, speak: false);
                return;
            }
            _pane.Append(line);
        }

        private void SyncTitle()
        {
            var title = _screen.Title ?? "";
            if (title == _title)
                return;
            _title = title;
            UpdateTaskName();
        }

        private void CheckExit()
        {
            if (_session is null || !_session.HasExited)
                return;
            while (_session.TryRead(out var chunk))
                _screen.Write(chunk);
            if (!_screen.IsAlternateBufferActive)
                Harvest();
            var code = _session.ExitCode;
            _session.Dispose();
            _session = null;
            _title = "";
            UpdateTaskName();
            _pane.Append(code == 0 ? $"{ProgramLabel} exited" : $"{ProgramLabel} exited with code {code}");
            // A dead console must not keep eating the keyboard.
            Release();
        }
    }
}

public sealed class TerminalSettings
{
    /// <summary>cmd: over a console it starts in tens of milliseconds
    /// where PowerShell takes a second, and prints no banner. PowerShell
    /// is a field away; its interactive niceties (PSReadLine) are off
    /// under a screen reader anyway.</summary>
    public const string DefaultShell = "cmd.exe";

    public string Shell { get; set; } = DefaultShell;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TerminalSettings))]
public sealed partial class TerminalJsonContext : JsonSerializerContext
{
}
