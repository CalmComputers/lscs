using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Lightspeed.CommandLine;

/// <summary>A running shell behind pipes, read on the app thread.
/// Output arrives as chunks in whatever pieces the pipes delivered
/// them; the instance assembles lines. The one interface the program
/// has with a process, so a test can fake it and a pseudo-console
/// backend could replace it later.</summary>
public interface IProcessSession : IDisposable
{
    /// <summary>Send text to the process's input, as typed.</summary>
    void Write(string text);

    /// <summary>Take the next chunk of output the readers have landed,
    /// if any. Standard output and standard error share the queue in
    /// arrival order.</summary>
    bool TryRead(out string chunk);

    bool HasExited { get; }

    /// <summary>The exit code once <see cref="HasExited"/>.</summary>
    int ExitCode { get; }

    /// <summary>End the process and everything it started.</summary>
    void Kill();
}

/// <summary>Starts sessions. The program asks for one per shell it
/// runs; tests hand in a fake.</summary>
public interface IProcessLauncher
{
    IProcessSession Start(string shell, string workingDirectory);
}

public sealed class PipeProcessLauncher : IProcessLauncher
{
    public IProcessSession Start(string shell, string workingDirectory) =>
        new PipeProcessSession(shell, workingDirectory);
}

/// <summary>A process with its three standard streams redirected. Two
/// reader tasks decode output as it arrives - each stream's reader
/// keeps its own <see cref="Decoder"/> state, so a multibyte character
/// split across reads survives - and queue it for the app thread.</summary>
public sealed class PipeProcessSession : IProcessSession
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _chunks = new();
    private readonly StreamWriter _input;

    public PipeProcessSession(string shell, string workingDirectory)
    {
        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        _process = Process.Start(info)
            ?? throw new InvalidOperationException($"{shell} did not start");
        ChildJob.Assign(_process);
        _input = _process.StandardInput;
        _input.AutoFlush = true;
        // Dedicated threads, not ReadAsync: a process pipe on Windows is
        // not overlapped, so an "async" read parks a thread-pool thread
        // for the life of the shell, and two per shell starve the pool
        // that every other worker in the process shares.
        StartPump(_process.StandardOutput, "stdout");
        StartPump(_process.StandardError, "stderr");
    }

    private void StartPump(StreamReader reader, string name) =>
        new Thread(() => Pump(reader)) { IsBackground = true, Name = $"Command Line {name}" }.Start();

    private void Pump(StreamReader reader)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = reader.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    return;
                _chunks.Enqueue(new string(buffer, 0, read));
            }
        }
        catch (Exception)
        {
            // The process went away under the reader; the exit is
            // reported through HasExited.
        }
    }

    public void Write(string text)
    {
        try
        {
            _input.Write(text);
        }
        catch (IOException)
        {
            // Exited between the check and the write; HasExited says so.
        }
    }

    public bool TryRead(out string chunk) => _chunks.TryDequeue(out chunk!);

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }
}

/// <summary>One job object for the process, with kill-on-close: every
/// shell started here is assigned to it, so when Lightspeed ends -
/// closed, crashed, or killed - the operating system ends them too. A
/// child started with redirected pipes inherits handles from its
/// parent, and one left running would hold them open; this is the
/// guarantee that it cannot outlive us. The handle is never closed by
/// us: the process's exit closes it, which is the point.</summary>
internal static class ChildJob
{
    private static readonly Lazy<nint> Job = new(Create);

    public static void Assign(Process process)
    {
        var job = Job.Value;
        if (job == 0)
            return;
        // Fails when the process is already in a job that forbids
        // nesting; then the kill-on-close guarantee is that job's.
        _ = AssignProcessToJobObject(job, process.Handle);
    }

    private static nint Create()
    {
        var job = CreateJobObjectW(0, null);
        if (job == 0)
            return 0;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
        };
        unsafe
        {
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation,
                    &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
                return 0;
        }
        return job;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool SetInformationJobObject(nint job, int infoClass, void* info, uint length);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
}
