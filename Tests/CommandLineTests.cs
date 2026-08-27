using System.Collections.Concurrent;
using Lightspeed.CommandLine;
using Xunit;

namespace Lightspeed.Tests;

public sealed class CommandLineTests
{
    private sealed class FakeSession : IProcessSession
    {
        private readonly ConcurrentQueue<string> _chunks = new();

        public List<string> Writes { get; } = new();
        public bool HasExited { get; private set; }
        public int ExitCode { get; private set; }
        public bool Killed { get; private set; }
        public bool Disposed { get; private set; }

        public void Emit(string chunk) => _chunks.Enqueue(chunk);

        public void Exit(int code)
        {
            ExitCode = code;
            HasExited = true;
        }

        public void Write(string text) => Writes.Add(text);
        public bool TryRead(out string chunk) => _chunks.TryDequeue(out chunk!);

        public void Kill()
        {
            Killed = true;
            HasExited = true;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        public List<(string Shell, string Folder, FakeSession Session)> Started { get; } = new();
        public FakeSession Last => Started[^1].Session;

        public IProcessSession Start(string shell, string workingDirectory)
        {
            var session = new FakeSession();
            Started.Add((shell, workingDirectory, session));
            return session;
        }
    }

    private static (ShellTestUi ui, FakeLauncher launcher) Start(string? argument = null)
    {
        var launcher = new FakeLauncher();
        var ui = new ShellTestUi(CommandLineProgram.Create(launcher));
        ui.Spawn(CommandLineProgram.ProgramName, argument);
        return (ui, launcher);
    }

    [Fact]
    public void SpawningStartsTheShellAndLandsOnTheInput()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        ui.Expect("Command Line", "console input blank");
        var started = launcher.Started.Single();
        Assert.Equal(CommandLineSettings.DefaultShell, started.Shell);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), started.Folder);
    }

    [Fact]
    public void AFolderArgumentIsTheWorkingDirectory()
    {
        var folder = Path.GetTempPath().TrimEnd('\\');
        var (ui, launcher) = Start(folder);
        using var _ = ui;
        Assert.Equal(folder, launcher.Started.Single().Folder);
    }

    [Fact]
    public void AnExecutableArgumentRunsInItsOwnFolder()
    {
        var file = Path.Combine(Path.GetTempPath(), "lightspeed-commandline-test.bat");
        File.WriteAllText(file, "@echo off\r\necho ran\r\n");
        try
        {
            var (ui, launcher) = Start(file);
            using var _ = ui;
            Assert.Equal(Path.GetDirectoryName(file), launcher.Started.Single().Folder);
            Assert.Equal(new[] { $"\"{file}\"\n" }, launcher.Last.Writes);
            launcher.Last.Emit($"C:\\>\"{file}\"\r\nran\r\n");
            ui.Wait(1);
            ui.Expect("ran");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ACommandIsWrittenAndItsEchoIsSilentButKept()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        ui.Type("dir");
        ui.Press("enter");
        ui.ExpectNoSpeech();
        Assert.Equal(new[] { "dir\n" }, launcher.Last.Writes);

        launcher.Last.Emit("PS C:\\> dir\r\na.txt\r\nb.txt\r\n");
        ui.Wait(1);
        ui.Expect("a.txt", "b.txt");
        // The echo is in the transcript, read back line by line.
        ui.Press("tab");
        ui.Expect("output b.txt");
        ui.Press("up");
        ui.Expect("a.txt");
        ui.Press("up");
        ui.Expect("PS C:\\> dir");
    }

    [Fact]
    public void APromptWithNoNewlineIsSpokenOnceTheOutputGoesQuiet()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        launcher.Last.Emit("PS C:\\Users\\me> ");
        ui.Wait(1);
        ui.ExpectNoSpeech();
        ui.Wait(CommandLineProgram.IdleFlushMs);
        ui.Expect("PS C:\\Users\\me>");
    }

    [Fact]
    public void ALineSplitAcrossChunksArrivesWhole()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        launcher.Last.Emit("hel");
        ui.Wait(1);
        launcher.Last.Emit("lo\r\n");
        ui.Wait(1);
        ui.Expect("hello");
    }

    [Fact]
    public void ExitingIsReportedAndCommandsAfterItAreRefused()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        launcher.Last.Emit("bye\r\n");
        launcher.Last.Exit(3);
        ui.Wait(1);
        ui.Expect("bye", "Shell exited with code 3");
        Assert.True(launcher.Last.Disposed);
        ui.Type("dir");
        ui.Press("enter");
        ui.Expect("No shell running");
    }

    [Fact]
    public void ControlCKillsTheShellAndStartsAnother()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        var first = launcher.Last;
        ui.Press("ctrl+c");
        ui.Expect("Interrupted");
        Assert.True(first.Killed);
        Assert.True(first.Disposed);
        Assert.Equal(2, launcher.Started.Count);
        Assert.NotSame(first, launcher.Last);
    }

    [Fact]
    public void TheShellsOwnKeysStillReachIt()
    {
        var (ui, launcher) = Start();
        using var _ = ui;
        var hosted = ui.Shell.Active!;
        Assert.True(ui.Press("ctrl+w"));
        ui.Tick();
        Assert.True(hosted.IsClosed);
        Assert.True(launcher.Last.Disposed);
    }

    [Fact]
    public void ARealShellAnswers()
    {
        using var ui = new ShellTestUi(CommandLineProgram.Create());
        ui.Spawn(CommandLineProgram.ProgramName);
        ui.Type("echo hi");
        ui.Press("enter");
        ui.UntilHeard(u => u == "hi", "the shell's answer", timeoutMs: 20000);
    }
}
